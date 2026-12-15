using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Remates.Dominio;

namespace Remates.Almacen;

/// <summary>
/// Guarda el estado en archivos, sin motor de base de datos, UNA CARPETA
/// POR REUNIÓN más un índice:
///
///   datos/indice.json                       las reuniones (cuál está en curso, totales de cada una)
///   datos/reuniones/{id}/estado.json        el estado completo de esa reunión
///   datos/reuniones/{id}/bitacora.jsonl     una línea por operación (auditoría, append-only)
///   datos/reuniones/{id}/respaldos/*.json   copias manuales / de emergencia
///   datos/reuniones/{id}/reportes/*.html    reportes guardados (al cerrar la reunión, o a pedido)
///
/// Sólo la reunión EN CURSO está en memoria y se reescribe: sumar
/// reuniones nuevas no hace más lento vender en la actual, y las viejas
/// son archivos inmutables que se abren sólo cuando se pide un reporte.
/// Cada guardado es atómico (archivo temporal + reemplazo), así que un
/// corte de luz deja el archivo anterior intacto. Hay un solo proceso
/// escribiendo (el servidor) y las operaciones se serializan con un
/// candado. El día que haga falta escalar a PostgreSQL sólo cambia esta clase.
/// </summary>
public sealed class AlmacenDeDatos : IAlmacen
{
    public static readonly JsonSerializerOptions OpcionesJson = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(), new ConvertidorDeFecha() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Igual que <see cref="OpcionesJson"/> pero en una sola línea — para la bitácora .jsonl.</summary>
    private static readonly JsonSerializerOptions OpcionesJsonCompacto = new(OpcionesJson) { WriteIndented = false };

    private readonly SemaphoreSlim _candado = new(1, 1);
    private EstadoGeneral _estado;
    private IndiceDeReuniones _indice;

    /// <summary>Carpeta raíz de los datos ("datos/").</summary>
    public string Carpeta { get; }
    public string CarpetaReuniones => Path.Combine(Carpeta, "reuniones");
    public string RutaIndice => Path.Combine(Carpeta, "indice.json");

    /// <summary>Id de la reunión en curso.</summary>
    public string IdReunionActiva => _indice.Activa!;
    public string CarpetaActiva => CarpetaDe(IdReunionActiva);
    public string RutaEstado => Path.Combine(CarpetaActiva, "estado.json");
    public string RutaBitacora => Path.Combine(CarpetaActiva, "bitacora.jsonl");
    public string CarpetaRespaldos => Path.Combine(CarpetaActiva, "respaldos");
    public string CarpetaReportes => Path.Combine(CarpetaActiva, "reportes");

    private string CarpetaDe(string id) => Path.Combine(CarpetaReuniones, id);

    /// <summary>
    /// Al cerrar una reunión (<see cref="ReiniciarAsync"/>) se llama para
    /// armar los reportes que quedan guardados con ella: pares (nombre.html, contenido).
    /// Lo define el servidor, que es quien sabe armar los reportes.
    /// </summary>
    public Func<EstadoGeneral, IEnumerable<(string Nombre, string Contenido)>>? ReportesAlCerrar { get; set; }

    public AlmacenDeDatos(string carpeta)
    {
        Carpeta = carpeta;
        Directory.CreateDirectory(Carpeta);
        Directory.CreateDirectory(CarpetaReuniones);

        _indice = LeerIndice();
        if (!File.Exists(RutaIndice)) MigrarDelFormatoAnterior();

        if (_indice.Activa is null || !Directory.Exists(CarpetaDe(_indice.Activa)))
            CrearReunion(new Configuracion());

        Directory.CreateDirectory(CarpetaRespaldos);
        _estado = Cargar();
        AsegurarEntradaActiva();
        ActualizarResumenDeLaActiva(forzar: true);
    }

    // ------------------------------------------------------------ índice

    private IndiceDeReuniones LeerIndice()
    {
        if (!File.Exists(RutaIndice)) return new IndiceDeReuniones();
        try
        {
            return JsonSerializer.Deserialize<IndiceDeReuniones>(File.ReadAllText(RutaIndice, Encoding.UTF8), OpcionesJson)
                ?? new IndiceDeReuniones();
        }
        catch (JsonException)
        {
            // El índice se puede reconstruir recorriendo las carpetas: se aparta el roto y se rehace.
            File.Copy(RutaIndice, Path.Combine(Carpeta, $"indice-ilegible-{DateTime.Now:yyyyMMdd-HHmmss}.json"), overwrite: true);
            return ReconstruirIndice();
        }
    }

    private IndiceDeReuniones ReconstruirIndice()
    {
        var indice = new IndiceDeReuniones();
        foreach (var dir in Directory.GetDirectories(CarpetaReuniones).OrderBy(d => Directory.GetCreationTime(d)))
        {
            var ruta = Path.Combine(dir, "estado.json");
            if (!File.Exists(ruta)) continue;
            try
            {
                var e = JsonSerializer.Deserialize<EstadoGeneral>(File.ReadAllText(ruta, Encoding.UTF8), OpcionesJson);
                if (e is null) continue;
                var r = ResumenDe(Path.GetFileName(dir), e, File.GetCreationTime(ruta));
                r.CerradaEn = null;
                indice.Reuniones.Add(r);
            }
            catch (JsonException) { /* una carpeta ilegible no impide reconstruir el resto */ }
        }
        // La más nueva queda como activa; las demás se consideran cerradas.
        var ultima = indice.Reuniones.OrderBy(r => r.CreadaEn).LastOrDefault();
        indice.Activa = ultima?.Id;
        foreach (var r in indice.Reuniones.Where(r => r != ultima))
            r.CerradaEn = File.GetLastWriteTime(Path.Combine(CarpetaDe(r.Id), "estado.json"));
        return indice;
    }

    private static ReunionIndexada ResumenDe(string id, EstadoGeneral e, DateTimeOffset creadaEn)
    {
        var vivos = e.Boletos.Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        return new ReunionIndexada
        {
            Id = id,
            Hipodromo = e.Configuracion.Hipodromo,
            CodigoJornada = e.Configuracion.CodigoJornada,
            Casilla = e.Configuracion.ResumenCasillas,
            Fecha = e.Configuracion.Fecha,
            CreadaEn = creadaEn,
            Carreras = e.Carreras.Count,
            Boletos = vivos.Count,
            Vendido = vivos.Sum(b => b.Importe),
        };
    }

    private void EscribirIndice()
    {
        var temporal = RutaIndice + ".tmp";
        File.WriteAllText(temporal, JsonSerializer.Serialize(_indice, OpcionesJson), new UTF8Encoding(false));
        File.Move(temporal, RutaIndice, overwrite: true);
    }

    private void AsegurarEntradaActiva()
    {
        if (_indice.Reuniones.Any(r => r.Id == _indice.Activa)) return;
        _indice.Reuniones.Add(ResumenDe(_indice.Activa!, _estado, DateTimeOffset.Now));
        EscribirIndice();
    }

    /// <summary>Refresca los totales de la reunión en curso en el índice (sólo reescribe si cambió algo).</summary>
    private void ActualizarResumenDeLaActiva(bool forzar = false)
    {
        var entrada = _indice.Reuniones.FirstOrDefault(r => r.Id == _indice.Activa);
        if (entrada is null) return;

        var nueva = ResumenDe(entrada.Id, _estado, entrada.CreadaEn);
        var cambio = nueva.Hipodromo != entrada.Hipodromo || nueva.CodigoJornada != entrada.CodigoJornada
            || nueva.Casilla != entrada.Casilla || nueva.Fecha != entrada.Fecha || nueva.Carreras != entrada.Carreras
            || nueva.Boletos != entrada.Boletos || nueva.Vendido != entrada.Vendido;
        if (!cambio && !forzar) return;

        entrada.Hipodromo = nueva.Hipodromo; entrada.CodigoJornada = nueva.CodigoJornada; entrada.Casilla = nueva.Casilla;
        entrada.Fecha = nueva.Fecha; entrada.Carreras = nueva.Carreras; entrada.Boletos = nueva.Boletos; entrada.Vendido = nueva.Vendido;
        EscribirIndice();
    }

    private string IdNuevo(Configuracion c, string? ignorar = null)
    {
        var codigo = new string((c.CodigoJornada ?? "").Where(char.IsLetterOrDigit).ToArray());
        if (codigo.Length == 0) codigo = "000";
        var baseId = $"{c.Fecha:yyyyMMdd}-{codigo}";
        var id = baseId;
        for (var n = 2; id != ignorar && (_indice.Reuniones.Any(r => r.Id == id) || Directory.Exists(CarpetaDe(id))); n++)
            id = $"{baseId}-{n}";
        return id;
    }

    /// <summary>
    /// Una reunión se crea con el código y la fecha que había en ese momento,
    /// pero el operador los suele cambiar después. Al cerrarla, su carpeta
    /// pasa a llamarse con los datos definitivos ("20260911-193"). Si no se
    /// puede renombrar (archivo abierto por otro programa) conserva su nombre.
    /// </summary>
    private void RenombrarSegunConfiguracion(ReunionIndexada entrada, Configuracion configuracion)
    {
        var nuevo = IdNuevo(configuracion, ignorar: entrada.Id);
        if (nuevo == entrada.Id) return;
        try
        {
            Directory.Move(CarpetaDe(entrada.Id), CarpetaDe(nuevo));
            entrada.Id = nuevo;
            _indice.Activa = nuevo;
        }
        catch (IOException) { /* se queda con el nombre original */ }
    }

    /// <summary>Crea la carpeta y la entrada de una reunión nueva y la deja como la activa (no guarda el estado).</summary>
    private string CrearReunion(Configuracion configuracion)
    {
        var id = IdNuevo(configuracion);
        Directory.CreateDirectory(CarpetaDe(id));
        _indice.Reuniones.Add(new ReunionIndexada
        {
            Id = id,
            Hipodromo = configuracion.Hipodromo,
            CodigoJornada = configuracion.CodigoJornada,
            Casilla = configuracion.ResumenCasillas,
            Fecha = configuracion.Fecha,
            CreadaEn = DateTimeOffset.Now,
        });
        _indice.Activa = id;
        EscribirIndice();
        return id;
    }

    // ---------------------------------------------- formato anterior (un solo estado.json)

    /// <summary>
    /// Datos del formato viejo (datos/estado.json + datos/respaldos/): el
    /// estado vigente pasa a ser la reunión en curso y cada respaldo
    /// "antes-de-reiniciar" (las jornadas ya cerradas) pasa a ser una
    /// reunión cerrada del índice. Los demás respaldos (manuales) quedan
    /// con la reunión en curso. Nada se borra: los archivos se mueven.
    /// </summary>
    private void MigrarDelFormatoAnterior()
    {
        var estadoViejo = Path.Combine(Carpeta, "estado.json");
        var bitacoraVieja = Path.Combine(Carpeta, "bitacora.jsonl");
        var respaldosViejos = Path.Combine(Carpeta, "respaldos");

        var restantes = new List<string>();
        if (Directory.Exists(respaldosViejos))
        {
            foreach (var archivo in Directory.GetFiles(respaldosViejos, "*.json").OrderBy(File.GetLastWriteTime))
            {
                if (!Path.GetFileName(archivo).Contains("antes-de-reiniciar", StringComparison.OrdinalIgnoreCase)
                    || !TryLeerEstado(archivo, out var cerrado)
                    || (cerrado.Carreras.Count == 0 && cerrado.Boletos.Count == 0))
                {
                    restantes.Add(archivo);
                    continue;
                }

                var id = IdNuevo(cerrado.Configuracion);
                Directory.CreateDirectory(CarpetaDe(id));
                File.Move(archivo, Path.Combine(CarpetaDe(id), "estado.json"));
                var cerradaEn = new DateTimeOffset(File.GetLastWriteTime(Path.Combine(CarpetaDe(id), "estado.json")));
                var primero = cerrado.Boletos.Select(b => (DateTimeOffset?)b.CreadoEn).Min() ?? cerradaEn;
                var resumen = ResumenDe(id, cerrado, primero);
                resumen.CerradaEn = cerradaEn;
                _indice.Reuniones.Add(resumen);
            }
        }

        // La reunión en curso: el estado.json viejo (o una vacía si no había).
        var config = File.Exists(estadoViejo) && TryLeerEstado(estadoViejo, out var vigente) ? vigente.Configuracion : new Configuracion();
        var idActiva = CrearReunion(config);
        var carpetaActiva = CarpetaDe(idActiva);
        if (File.Exists(estadoViejo)) File.Move(estadoViejo, Path.Combine(carpetaActiva, "estado.json"));
        if (File.Exists(bitacoraVieja)) File.Move(bitacoraVieja, Path.Combine(carpetaActiva, "bitacora.jsonl"));
        if (restantes.Count > 0)
        {
            var destino = Path.Combine(carpetaActiva, "respaldos");
            Directory.CreateDirectory(destino);
            foreach (var archivo in restantes) File.Move(archivo, Path.Combine(destino, Path.GetFileName(archivo)), overwrite: true);
        }
        try { if (Directory.Exists(respaldosViejos) && !Directory.EnumerateFileSystemEntries(respaldosViejos).Any()) Directory.Delete(respaldosViejos); }
        catch (IOException) { /* si no se puede borrar la carpeta vacía, no importa */ }

        EscribirIndice();
    }

    private static bool TryLeerEstado(string ruta, out EstadoGeneral estado)
    {
        try
        {
            estado = JsonSerializer.Deserialize<EstadoGeneral>(File.ReadAllText(ruta, Encoding.UTF8), OpcionesJson)!;
            return estado is not null;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            estado = null!;
            return false;
        }
    }

    // --------------------------------------------------- estado en curso

    private EstadoGeneral Cargar()
    {
        if (!File.Exists(RutaEstado)) return new EstadoGeneral();

        var contenido = File.ReadAllText(RutaEstado, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(contenido)) return new EstadoGeneral();

        try
        {
            return JsonSerializer.Deserialize<EstadoGeneral>(contenido, OpcionesJson) ?? new EstadoGeneral();
        }
        catch (JsonException ex)
        {
            // Nunca arrancar pisando datos que no se entendieron: se
            // aparta el archivo ilegible con su fecha y se avisa fuerte.
            Directory.CreateDirectory(CarpetaRespaldos);
            var apartado = Path.Combine(CarpetaRespaldos, $"ilegible-{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(RutaEstado, apartado, overwrite: true);
            throw new InvalidOperationException(
                $"El archivo de datos {RutaEstado} no se pudo leer ({ex.Message}). " +
                $"Se guardó una copia en {apartado}. Restaurá un respaldo de la carpeta 'respaldos' o " +
                "usá 'Reiniciar datos' para empezar de cero.", ex);
        }
    }

    /// <summary>
    /// Ejecuta una operación de lectura/escritura sobre el estado con el
    /// candado tomado, y si la operación termina bien, guarda. Si lanza,
    /// se recarga el estado desde el disco: nada a medio aplicar queda
    /// en memoria.
    /// </summary>
    public async Task<T> EscribirAsync<T>(string operacion, Func<EstadoGeneral, T> accion, Func<T, object?>? detalleBitacora = null)
    {
        await _candado.WaitAsync();
        try
        {
            T resultado;
            try
            {
                resultado = accion(_estado);
            }
            catch
            {
                _estado = Cargar();
                throw;
            }

            GuardarSinCandado();
            EscribirBitacora(operacion, detalleBitacora?.Invoke(resultado));
            return resultado;
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>Lectura consistente: nadie puede estar escribiendo mientras se arma la respuesta.</summary>
    public async Task<T> LeerAsync<T>(Func<EstadoGeneral, T> consulta)
    {
        await _candado.WaitAsync();
        try
        {
            return consulta(_estado);
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>
    /// Cierra la reunión en curso y arranca una nueva, vacía. La cerrada
    /// queda archivada para siempre en su carpeta (con su estado, su
    /// bitácora y los reportes de la jornada ya guardados) y figura en el
    /// índice; no se borra nada. Si la reunión en curso estaba vacía no
    /// hay nada que archivar y simplemente se reinicia en el lugar.
    /// </summary>
    public async Task ReiniciarAsync(bool conservarConfiguracion)
    {
        await _candado.WaitAsync();
        try
        {
            var configuracion = conservarConfiguracion ? _estado.Configuracion : new Configuracion();
            var vacia = _estado.Carreras.Count == 0 && _estado.Boletos.Count == 0;

            if (!vacia)
            {
                GuardarSinCandado();                                // el archivo de la reunión que se cierra queda al día
                GuardarReportesDeCierre();
                EscribirBitacora("CIERRE_DE_REUNION", new { conservarConfiguracion });

                var entrada = _indice.Reuniones.First(r => r.Id == _indice.Activa);
                entrada.CerradaEn = DateTimeOffset.Now;
                RenombrarSegunConfiguracion(entrada, _estado.Configuracion);
                _estado = new EstadoGeneral { Configuracion = configuracion };
                CrearReunion(configuracion);                        // escribe el índice con la nueva activa
                Directory.CreateDirectory(CarpetaRespaldos);
                GuardarSinCandado();
                EscribirBitacora("INICIO_DE_REUNION", new { conservarConfiguracion });
            }
            else
            {
                _estado = new EstadoGeneral { Configuracion = configuracion };
                GuardarSinCandado();
                EscribirBitacora("REINICIAR_DATOS", new { conservarConfiguracion });
            }
        }
        finally
        {
            _candado.Release();
        }
    }

    private void GuardarReportesDeCierre()
    {
        if (ReportesAlCerrar is null) return;
        try
        {
            Directory.CreateDirectory(CarpetaReportes);
            foreach (var (nombre, contenido) in ReportesAlCerrar(_estado))
                File.WriteAllText(Path.Combine(CarpetaReportes, nombre), contenido, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            // Los reportes se pueden volver a armar desde el estado: si fallan no se frena el cierre.
            EscribirBitacora("ERROR_REPORTES_DE_CIERRE", new { ex.Message });
        }
    }

    public async Task<string> RespaldarAsync(string etiqueta)
    {
        await _candado.WaitAsync();
        try
        {
            return Respaldar(etiqueta);
        }
        finally
        {
            _candado.Release();
        }
    }

    private string Respaldar(string etiqueta)
    {
        var limpia = new string((etiqueta ?? "respaldo").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
        Directory.CreateDirectory(CarpetaRespaldos);

        // Con sólo segundos en el nombre, dos respaldos dentro del mismo
        // segundo se pisaban en silencio. Los milisegundos alcanzan en la
        // práctica, pero por las dudas se agrega un sufijo si ya existiera.
        var baseNombre = $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{limpia}";
        var destino = Path.Combine(CarpetaRespaldos, $"{baseNombre}.json");
        for (var intento = 2; File.Exists(destino); intento++)
            destino = Path.Combine(CarpetaRespaldos, $"{baseNombre}-{intento}.json");

        File.WriteAllText(destino, JsonSerializer.Serialize(_estado, OpcionesJson), Encoding.UTF8);
        return destino;
    }

    // ------------------------------------------------- reuniones archivadas

    /// <summary>
    /// Las reuniones cerradas, la más reciente primero — directo del
    /// índice, sin abrir ningún estado.json. Con <paramref name="incluirActiva"/>
    /// también la que está en curso.
    /// </summary>
    public async Task<List<ReunionIndexada>> ListarReunionesAsync(bool incluirActiva = false)
    {
        await _candado.WaitAsync();
        try
        {
            return _indice.Reuniones
                .Where(r => incluirActiva || r.CerradaEn is not null)
                .OrderByDescending(r => r.CerradaEn ?? r.CreadaEn)
                .Select(r => r.Copia())
                .ToList();
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>
    /// Lee el estado de una reunión por su id ("actual" = la que está en
    /// curso). Las cerradas son archivos ya escritos e inmutables, así que
    /// no se toma el candado ni se toca el estado en memoria.
    /// </summary>
    public async Task<EstadoGeneral> LeerReunionAsync(string id)
    {
        var real = await ResolverIdAsync(id);
        if (real == IdReunionActiva)
        {
            await _candado.WaitAsync();
            try { return Deserializar(File.ReadAllText(RutaEstado, Encoding.UTF8), real); }
            finally { _candado.Release(); }
        }
        return Deserializar(await File.ReadAllTextAsync(Path.Combine(CarpetaDe(real), "estado.json"), Encoding.UTF8), real);
    }

    private static EstadoGeneral Deserializar(string contenido, string id)
    {
        try
        {
            return JsonSerializer.Deserialize<EstadoGeneral>(contenido, OpcionesJson) ?? new EstadoGeneral();
        }
        catch (JsonException ex)
        {
            throw new ErrorDeNegocio($"La reunión '{id}' no se pudo leer: {ex.Message}");
        }
    }

    private async Task<string> ResolverIdAsync(string? id)
    {
        await _candado.WaitAsync();
        try
        {
            if (string.Equals(id, "actual", StringComparison.OrdinalIgnoreCase)) return _indice.Activa!;
            ErrorDeNegocio.SiNo(
                !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'),
                "Nombre de reunión inválido.");
            ErrorDeNegocio.SiNo(_indice.Reuniones.Any(r => r.Id == id) && File.Exists(Path.Combine(CarpetaDe(id!), "estado.json")),
                $"No existe la reunión '{id}'.");
            return id!;
        }
        finally
        {
            _candado.Release();
        }
    }

    // --------------------------------------------------- reportes guardados

    private static void ValidarNombreDeReporte(string? nombre) =>
        ErrorDeNegocio.SiNo(
            !string.IsNullOrWhiteSpace(nombre)
            && !nombre.Contains("..")
            && nombre.EndsWith(".html", StringComparison.OrdinalIgnoreCase)
            && nombre.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.'),
            "Nombre de reporte inválido.");

    /// <summary>Guarda un reporte en la carpeta de la reunión (tal cual se vio: queda fijo aunque cambie el formato del sistema).</summary>
    public async Task GuardarReporteAsync(string idReunion, string nombre, string contenido)
    {
        ValidarNombreDeReporte(nombre);
        var id = await ResolverIdAsync(idReunion);
        var carpeta = Path.Combine(CarpetaDe(id), "reportes");
        Directory.CreateDirectory(carpeta);
        await File.WriteAllTextAsync(Path.Combine(carpeta, nombre), contenido, new UTF8Encoding(false));
    }

    public async Task<List<ReporteGuardado>> ListarReportesGuardadosAsync(string idReunion)
    {
        var id = await ResolverIdAsync(idReunion);
        var carpeta = Path.Combine(CarpetaDe(id), "reportes");
        if (!Directory.Exists(carpeta)) return new List<ReporteGuardado>();
        return Directory.GetFiles(carpeta, "*.html")
            .Select(f => new FileInfo(f))
            .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(f => new ReporteGuardado(f.Name, f.LastWriteTime, f.Length))
            .ToList();
    }

    public async Task<string> LeerReporteGuardadoAsync(string idReunion, string nombre)
    {
        ValidarNombreDeReporte(nombre);
        var id = await ResolverIdAsync(idReunion);
        var ruta = Path.Combine(CarpetaDe(id), "reportes", nombre);
        ErrorDeNegocio.SiNo(File.Exists(ruta), $"No existe el reporte '{nombre}'.");
        return await File.ReadAllTextAsync(ruta, Encoding.UTF8);
    }

    /// <summary>
    /// Guardado atómico: primero a un archivo temporal, y recién cuando
    /// está completo en disco se reemplaza el definitivo con un rename
    /// (que el sistema operativo hace de una sola vez).
    /// </summary>
    private void GuardarSinCandado()
    {
        var temporal = RutaEstado + ".tmp";
        using (var archivo = new FileStream(temporal, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var escritor = new StreamWriter(archivo, new UTF8Encoding(false)))
        {
            escritor.Write(JsonSerializer.Serialize(_estado, OpcionesJson));
            escritor.Flush();
            archivo.Flush(flushToDisk: true);
        }

        File.Move(temporal, RutaEstado, overwrite: true);
        ActualizarResumenDeLaActiva();
    }

    private void EscribirBitacora(string operacion, object? detalle)
    {
        try
        {
            var linea = JsonSerializer.Serialize(new
            {
                momento = DateTimeOffset.Now,
                operacion,
                detalle
            }, OpcionesJsonCompacto);

            File.AppendAllText(RutaBitacora, linea + Environment.NewLine, Encoding.UTF8);
        }
        catch
        {
            // La bitácora es auditoría, no puede tumbar una venta ya grabada.
        }
    }
}

/// <summary>DateOnly no viene soportado por System.Text.Json en net8 con formato propio; se serializa como "yyyy-MM-dd".</summary>
public sealed class ConvertidorDeFecha : JsonConverter<DateOnly>
{
    public override DateOnly Read(ref Utf8JsonReader lector, Type tipo, JsonSerializerOptions opciones)
    {
        var texto = lector.GetString();
        return string.IsNullOrWhiteSpace(texto)
            ? DateOnly.FromDateTime(DateTime.Today)
            : DateOnly.ParseExact(texto, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
    }

    public override void Write(Utf8JsonWriter escritor, DateOnly valor, JsonSerializerOptions opciones) =>
        escritor.WriteStringValue(valor.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
}
