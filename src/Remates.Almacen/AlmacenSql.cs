using System.Globalization;
using System.Text;
using System.Text.Json;
using Remates.Dominio;

namespace Remates.Almacen;

/// <summary>
/// Guarda el estado en UNA base SQLite (datos/remates.db) con tablas
/// relacionales: reuniones, carreras, caballos, remates, boletos,
/// bitacora y reportes. Mismo contrato que <see cref="AlmacenDeDatos"/>.
///
/// Sólo la reunión EN CURSO está en memoria. Después de cada operación se
/// compara cada fila contra lo que ya estaba grabado y se escriben SÓLO las
/// que cambiaron (una venta = unos pocos INSERT, no se reescribe todo), todo
/// dentro de una transacción junto con la línea de bitácora: o queda todo
/// o no queda nada, y un corte de luz no deja datos a medias.
///
/// Los importes y porcentajes se guardan como TEXTO decimal exacto (no REAL)
/// para no perder centavos; las fechas, como ISO 8601 con su zona horaria.
/// Si la base está vacía y en la carpeta hay datos del almacén de archivos,
/// se importan solos la primera vez (los archivos no se tocan ni se borran).
/// </summary>
public sealed class AlmacenSql : IAlmacen, IDisposable
{
    private const int VersionDelEsquema = 2;

    private static readonly JsonSerializerOptions Json = new(AlmacenDeDatos.OpcionesJson) { WriteIndented = false };

    private readonly SemaphoreSlim _candado = new(1, 1);
    private readonly BaseSqlite _bd;
    private EstadoGeneral _estado = new();
    private Dictionary<string, string> _firmas = new();
    private long _n;
    private string _idActiva = "";

    public string Carpeta { get; }
    public string RutaBase => Path.Combine(Carpeta, "remates.db");
    public string CarpetaRespaldos => Path.Combine(Carpeta, "respaldos");

    /// <summary>Id de la reunión en curso ("20260909-192").</summary>
    public string IdReunionActiva => _idActiva;

    public Func<EstadoGeneral, IEnumerable<(string Nombre, string Contenido)>>? ReportesAlCerrar { get; set; }

    public AlmacenSql(string carpeta)
    {
        Carpeta = carpeta;
        Directory.CreateDirectory(Carpeta);
        _bd = new BaseSqlite(RutaBase);
        try
        {
            _bd.Ejecutar("PRAGMA journal_mode=WAL");
            _bd.Ejecutar("PRAGMA synchronous=FULL");      // una venta confirmada no se pierde por un corte de luz
            _bd.Ejecutar("PRAGMA foreign_keys=ON");
            CrearOActualizarEsquema();

            if (_bd.Escalar("SELECT COUNT(*) FROM reuniones") == 0 && HayDatosDeArchivos())
                ImportarDesdeArchivos();

            var activa = _bd.Consultar("SELECT n, id FROM reuniones WHERE activa = 1", f => (N: f.Entero(0), Id: f.Texto(1)!)).ToList();
            if (activa.Count == 0)
            {
                _bd.Transaccion(() =>
                {
                    var (n, id) = InsertarReunion(new Configuracion(), activa: true);
                    Sincronizar(n, new EstadoGeneral(), new Dictionary<string, string>());
                });
                activa = _bd.Consultar("SELECT n, id FROM reuniones WHERE activa = 1", f => (N: f.Entero(0), Id: f.Texto(1)!)).ToList();
            }
            _n = activa[0].N;
            _idActiva = activa[0].Id;
            Recargar();
        }
        catch
        {
            _bd.Dispose();
            throw;
        }
    }

    /// <summary>Cuánto espera una escritura si otra conexión tiene la base bloqueada (por defecto 5 s). Para pruebas.</summary>
    internal void EsperaDeBloqueoMs(int milisegundos) => _bd.Ejecutar($"PRAGMA busy_timeout = {milisegundos}");

    public void Dispose()
    {
        _candado.Wait();
        try { _bd.Dispose(); }
        finally { _candado.Release(); }
    }

    // ------------------------------------------------------------- esquema

    private void CrearOActualizarEsquema()
    {
        var version = (int)_bd.Escalar("PRAGMA user_version");
        if (version > VersionDelEsquema)
            throw new InvalidOperationException(
                $"La base de datos es de una versión más nueva del programa (esquema {version}, este programa entiende hasta {VersionDelEsquema}).");
        if (version == VersionDelEsquema) return;

        _bd.Transaccion(() =>
        {
            if (version < 1) CrearEsquemaV1(_bd);
            // Versión 2: empate en el ganador (cuántos de los primeros puestos están empatados en 1°).
            if (version < 2) _bd.Ejecutar("ALTER TABLE carreras ADD COLUMN empate_en_primero INTEGER NOT NULL DEFAULT 0");
            _bd.Ejecutar($"PRAGMA user_version = {VersionDelEsquema}");
        });
    }

    /// <summary>Las tablas de la versión 1 del esquema (internal: las pruebas la usan para armar una base "vieja").</summary>
    internal static void CrearEsquemaV1(BaseSqlite _bd)
    {
        {
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS reuniones (
                    n                   INTEGER PRIMARY KEY AUTOINCREMENT,
                    id                  TEXT NOT NULL UNIQUE,
                    hipodromo           TEXT NOT NULL DEFAULT '',
                    codigo_jornada      TEXT NOT NULL DEFAULT '',
                    casilla             TEXT NOT NULL DEFAULT '',
                    fecha               TEXT NOT NULL DEFAULT '',
                    creada_en           TEXT NOT NULL,
                    cerrada_en          TEXT,
                    activa              INTEGER NOT NULL DEFAULT 0,
                    carreras            INTEGER NOT NULL DEFAULT 0,
                    boletos             INTEGER NOT NULL DEFAULT 0,
                    vendido             TEXT NOT NULL DEFAULT '0',
                    configuracion       TEXT NOT NULL,
                    prox_id_carrera     INTEGER NOT NULL DEFAULT 1,
                    prox_id_remate      INTEGER NOT NULL DEFAULT 1,
                    prox_numero_remate  INTEGER NOT NULL DEFAULT 1,
                    prox_numero_boleto  INTEGER NOT NULL DEFAULT 1
                )
                """);
            // Una sola reunión puede estar activa.
            _bd.Ejecutar("CREATE UNIQUE INDEX IF NOT EXISTS ix_reuniones_activa ON reuniones(activa) WHERE activa = 1");

            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS carreras (
                    reunion              INTEGER NOT NULL REFERENCES reuniones(n),
                    id                   INTEGER NOT NULL,
                    numero               INTEGER NOT NULL,
                    nombre               TEXT NOT NULL,
                    estado               TEXT NOT NULL,
                    puestos              TEXT NOT NULL DEFAULT '',
                    resultado_cargado_en TEXT,
                    retencion            TEXT,
                    anulada_en           TEXT,
                    motivo_anulacion     TEXT,
                    pos                  INTEGER NOT NULL,
                    PRIMARY KEY (reunion, id)
                )
                """);
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS caballos (
                    reunion    INTEGER NOT NULL REFERENCES reuniones(n),
                    carrera_id INTEGER NOT NULL,
                    numero     INTEGER NOT NULL,
                    nombre     TEXT NOT NULL,
                    estado     TEXT NOT NULL,
                    pos        INTEGER NOT NULL,
                    PRIMARY KEY (reunion, carrera_id, numero)
                )
                """);
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS remates (
                    reunion             INTEGER NOT NULL REFERENCES reuniones(n),
                    id                  INTEGER NOT NULL,
                    carrera_id          INTEGER NOT NULL,
                    numero              INTEGER NOT NULL,
                    retencion           TEXT NOT NULL,
                    estado              TEXT NOT NULL,
                    vendedor            TEXT NOT NULL,
                    creado_en           TEXT NOT NULL,
                    pozo_liquidado      TEXT,
                    comision_hipodromo  TEXT,
                    importe_al_ganador  TEXT,
                    liquidado_en        TEXT,
                    cancelado_en        TEXT,
                    cancelado_motivo    TEXT,
                    pos                 INTEGER NOT NULL,
                    PRIMARY KEY (reunion, id)
                )
                """);
            _bd.Ejecutar("CREATE INDEX IF NOT EXISTS ix_remates_carrera ON remates(reunion, carrera_id)");
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS boletos (
                    reunion          INTEGER NOT NULL REFERENCES reuniones(n),
                    numero           TEXT NOT NULL,
                    remate_id        INTEGER NOT NULL,
                    carrera_id       INTEGER NOT NULL,
                    numero_caballo   INTEGER NOT NULL,
                    otros_caballos   TEXT NOT NULL DEFAULT '',
                    nombre_caballo   TEXT NOT NULL,
                    importe          TEXT NOT NULL,
                    retencion        TEXT NOT NULL,
                    estado           TEXT NOT NULL,
                    vendedor         TEXT NOT NULL,
                    creado_en        TEXT NOT NULL,
                    importe_a_cobrar TEXT,
                    motivo_reintegro TEXT,
                    pagado_en        TEXT,
                    pagado_por       TEXT,
                    cancelado_en     TEXT,
                    cancelado_motivo TEXT,
                    pos              INTEGER NOT NULL,
                    PRIMARY KEY (reunion, numero)
                )
                """);
            _bd.Ejecutar("CREATE INDEX IF NOT EXISTS ix_boletos_remate ON boletos(reunion, remate_id)");
            _bd.Ejecutar("CREATE INDEX IF NOT EXISTS ix_boletos_carrera ON boletos(reunion, carrera_id)");
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS bitacora (
                    id        INTEGER PRIMARY KEY AUTOINCREMENT,
                    reunion   INTEGER NOT NULL REFERENCES reuniones(n),
                    momento   TEXT NOT NULL,
                    operacion TEXT NOT NULL,
                    detalle   TEXT
                )
                """);
            _bd.Ejecutar("CREATE INDEX IF NOT EXISTS ix_bitacora_reunion ON bitacora(reunion, id)");
            _bd.Ejecutar("""
                CREATE TABLE IF NOT EXISTS reportes (
                    reunion   INTEGER NOT NULL REFERENCES reuniones(n),
                    nombre    TEXT NOT NULL,
                    contenido TEXT NOT NULL,
                    creado_en TEXT NOT NULL,
                    PRIMARY KEY (reunion, nombre)
                )
                """);
        }
    }

    // ----------------------------------------------- reuniones (altas e índice)

    private static string Serializar(object valor) => JsonSerializer.Serialize(valor, Json);

    private string IdNuevo(Configuracion c, string? ignorar = null)
    {
        var codigo = new string((c.CodigoJornada ?? "").Where(char.IsLetterOrDigit).ToArray());
        if (codigo.Length == 0) codigo = "000";
        var baseId = $"{c.Fecha:yyyyMMdd}-{codigo}";
        var id = baseId;
        for (var n = 2; id != ignorar && _bd.Escalar("SELECT COUNT(*) FROM reuniones WHERE id = ?", id) > 0; n++)
            id = $"{baseId}-{n}";
        return id;
    }

    /// <summary>Alta de la fila de una reunión (sin sus datos: eso lo hace <see cref="Sincronizar"/>).</summary>
    private (long N, string Id) InsertarReunion(Configuracion configuracion, bool activa,
        DateTimeOffset? creadaEn = null, DateTimeOffset? cerradaEn = null, string? id = null)
    {
        id ??= IdNuevo(configuracion);
        _bd.Ejecutar(
            "INSERT INTO reuniones (id, creada_en, cerrada_en, activa, configuracion) VALUES (?, ?, ?, ?, ?)",
            id, creadaEn ?? DateTimeOffset.Now, cerradaEn, activa ? 1 : 0, Serializar(configuracion));
        return (_bd.UltimoId(), id);
    }

    private static (int Carreras, int Boletos, decimal Vendido) Resumen(EstadoGeneral e)
    {
        var vivos = e.Boletos.Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        return (e.Carreras.Count, vivos.Count, vivos.Sum(b => b.Importe));
    }

    // -------------------------------------------- guardado por diferencias

    private static string Firma(object entidad, int posicion) => Serializar(entidad) + "|" + posicion;

    private static string Lista(IEnumerable<int> numeros) => string.Join(",", numeros);

    private static List<int> ListaDe(string? texto) =>
        string.IsNullOrEmpty(texto) ? new List<int>() : texto.Split(',').Select(int.Parse).ToList();

    /// <summary>
    /// Deja la base igual a <paramref name="e"/> escribiendo sólo lo que
    /// cambió respecto de <paramref name="previas"/> (las firmas de lo ya
    /// grabado). Devuelve las firmas nuevas. Con <paramref name="previas"/>
    /// en null no escribe nada: sólo calcula las firmas.
    /// </summary>
    private Dictionary<string, string> Sincronizar(long n, EstadoGeneral e, Dictionary<string, string>? previas)
    {
        var escribir = previas is not null;
        var nuevas = new Dictionary<string, string>();

        void Visto(string clave, string firma, Action grabar)
        {
            nuevas[clave] = firma;
            if (escribir && (!previas!.TryGetValue(clave, out var anterior) || anterior != firma)) grabar();
        }

        var posCarrera = 0;
        foreach (var c in e.Carreras)
        {
            var pos = posCarrera++;
            var carrera = c;
            Visto($"c|{c.Id}", Firma(c, pos), () => _bd.Ejecutar(
                "INSERT OR REPLACE INTO carreras (reunion, id, numero, nombre, estado, puestos, resultado_cargado_en, retencion, anulada_en, motivo_anulacion, pos, empate_en_primero) VALUES (?,?,?,?,?,?,?,?,?,?,?,?)",
                n, carrera.Id, carrera.Numero, carrera.Nombre, carrera.Estado, Lista(carrera.Puestos),
                carrera.ResultadoCargadoEn, carrera.Retencion, carrera.AnuladaEn, carrera.MotivoAnulacion, pos, carrera.EmpateEnPrimero));

            var posCaballo = 0;
            foreach (var k in c.Caballos)
            {
                var p = posCaballo++;
                var caballo = k;
                Visto($"k|{c.Id}|{k.Numero}", Firma(k, p), () => _bd.Ejecutar(
                    "INSERT OR REPLACE INTO caballos (reunion, carrera_id, numero, nombre, estado, pos) VALUES (?,?,?,?,?,?)",
                    n, carrera.Id, caballo.Numero, caballo.Nombre, caballo.Estado, p));
            }
        }

        var posRemate = 0;
        foreach (var r in e.Remates)
        {
            var pos = posRemate++;
            var remate = r;
            Visto($"r|{r.Id}", Firma(r, pos), () => _bd.Ejecutar(
                "INSERT OR REPLACE INTO remates (reunion, id, carrera_id, numero, retencion, estado, vendedor, creado_en, pozo_liquidado, comision_hipodromo, importe_al_ganador, liquidado_en, cancelado_en, cancelado_motivo, pos) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                n, remate.Id, remate.CarreraId, remate.Numero, remate.Retencion, remate.Estado, remate.Vendedor, remate.CreadoEn,
                remate.PozoLiquidado, remate.ComisionHipodromo, remate.ImporteAlGanador, remate.LiquidadoEn,
                remate.CanceladoEn, remate.CanceladoMotivo, pos));
        }

        var posBoleto = 0;
        foreach (var b in e.Boletos)
        {
            var pos = posBoleto++;
            var boleto = b;
            Visto($"b|{b.Numero}", Firma(b, pos), () => _bd.Ejecutar(
                "INSERT OR REPLACE INTO boletos (reunion, numero, remate_id, carrera_id, numero_caballo, otros_caballos, nombre_caballo, importe, retencion, estado, vendedor, creado_en, importe_a_cobrar, motivo_reintegro, pagado_en, pagado_por, cancelado_en, cancelado_motivo, pos) VALUES (?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?,?)",
                n, boleto.Numero, boleto.RemateId, boleto.CarreraId, boleto.NumeroCaballo, Lista(boleto.OtrosCaballos),
                boleto.NombreCaballo, boleto.Importe, boleto.Retencion, boleto.Estado, boleto.Vendedor, boleto.CreadoEn,
                boleto.ImporteACobrar, boleto.MotivoReintegro, boleto.PagadoEn, boleto.PagadoPor,
                boleto.CanceladoEn, boleto.CanceladoMotivo, pos));
        }

        // La fila de la reunión: configuración, correlativos y totales para el índice.
        var (carreras, boletos, vendido) = Resumen(e);
        var meta = Serializar(e.Configuracion) + $"|{e.ProximoIdCarrera}|{e.ProximoIdRemate}|{e.ProximoNumeroRemate}|{e.ProximoNumeroBoleto}|{carreras}|{boletos}|{vendido.ToString(CultureInfo.InvariantCulture)}";
        Visto("m", meta, () => _bd.Ejecutar(
            "UPDATE reuniones SET hipodromo = ?, codigo_jornada = ?, casilla = ?, fecha = ?, configuracion = ?, prox_id_carrera = ?, prox_id_remate = ?, prox_numero_remate = ?, prox_numero_boleto = ?, carreras = ?, boletos = ?, vendido = ? WHERE n = ?",
            e.Configuracion.Hipodromo, e.Configuracion.CodigoJornada, e.Configuracion.ResumenCasillas, e.Configuracion.Fecha,
            Serializar(e.Configuracion), e.ProximoIdCarrera, e.ProximoIdRemate, e.ProximoNumeroRemate, e.ProximoNumeroBoleto,
            carreras, boletos, vendido, n));

        if (escribir)
        {
            foreach (var clave in previas!.Keys)
            {
                if (nuevas.ContainsKey(clave)) continue;
                var partes = clave.Split('|', 3);
                switch (partes[0])
                {
                    case "c": _bd.Ejecutar("DELETE FROM carreras WHERE reunion = ? AND id = ?", n, long.Parse(partes[1])); break;
                    case "k": _bd.Ejecutar("DELETE FROM caballos WHERE reunion = ? AND carrera_id = ? AND numero = ?", n, long.Parse(partes[1]), long.Parse(partes[2])); break;
                    case "r": _bd.Ejecutar("DELETE FROM remates WHERE reunion = ? AND id = ?", n, long.Parse(partes[1])); break;
                    case "b": _bd.Ejecutar("DELETE FROM boletos WHERE reunion = ? AND numero = ?", n, partes[1]); break;
                }
            }
        }
        return nuevas;
    }

    // ---------------------------------------------------------- lectura

    private EstadoGeneral CargarEstado(long n)
    {
        var meta = _bd.Consultar(
            "SELECT configuracion, prox_id_carrera, prox_id_remate, prox_numero_remate, prox_numero_boleto FROM reuniones WHERE n = ?",
            f => (Config: f.Texto(0)!, f.Entero(1), f.Entero(2), f.Entero(3), f.Entero(4)), n).FirstOrDefault();
        if (meta.Config is null) throw new InvalidOperationException($"No existe la reunión número {n} en la base.");

        var estado = new EstadoGeneral
        {
            Configuracion = JsonSerializer.Deserialize<Configuracion>(meta.Config, Json) ?? new Configuracion(),
            ProximoIdCarrera = meta.Item2,
            ProximoIdRemate = meta.Item3,
            ProximoNumeroRemate = meta.Item4,
            ProximoNumeroBoleto = meta.Item5,
        };

        var porId = new Dictionary<long, Carrera>();
        foreach (var c in _bd.Consultar(
            "SELECT id, numero, nombre, estado, puestos, resultado_cargado_en, retencion, anulada_en, motivo_anulacion, empate_en_primero FROM carreras WHERE reunion = ? ORDER BY pos",
            f => new Carrera
            {
                Id = f.Entero(0), Numero = (int)f.Entero(1), Nombre = f.Texto(2)!,
                Estado = Enum.Parse<EstadoCarrera>(f.Texto(3)!), Puestos = ListaDe(f.Texto(4)),
                ResultadoCargadoEn = f.FechaONula(5), Retencion = f.DecimalONulo(6),
                AnuladaEn = f.FechaONula(7), MotivoAnulacion = f.Texto(8), EmpateEnPrimero = (int)f.Entero(9),
            }, n))
        {
            estado.Carreras.Add(c);
            porId[c.Id] = c;
        }

        foreach (var (carreraId, caballo) in _bd.Consultar(
            "SELECT carrera_id, numero, nombre, estado FROM caballos WHERE reunion = ? ORDER BY carrera_id, pos",
            f => (f.Entero(0), new Caballo { Numero = (int)f.Entero(1), Nombre = f.Texto(2)!, Estado = Enum.Parse<EstadoCaballo>(f.Texto(3)!) }), n))
            if (porId.TryGetValue(carreraId, out var carrera)) carrera.Caballos.Add(caballo);

        estado.Remates.AddRange(_bd.Consultar(
            "SELECT id, carrera_id, numero, retencion, estado, vendedor, creado_en, pozo_liquidado, comision_hipodromo, importe_al_ganador, liquidado_en, cancelado_en, cancelado_motivo FROM remates WHERE reunion = ? ORDER BY pos",
            f => new Remate
            {
                Id = f.Entero(0), CarreraId = f.Entero(1), Numero = f.Entero(2), Retencion = f.Decimal(3),
                Estado = Enum.Parse<EstadoRemate>(f.Texto(4)!), Vendedor = f.Texto(5)!, CreadoEn = f.Fecha(6),
                PozoLiquidado = f.DecimalONulo(7), ComisionHipodromo = f.DecimalONulo(8), ImporteAlGanador = f.DecimalONulo(9),
                LiquidadoEn = f.FechaONula(10), CanceladoEn = f.FechaONula(11), CanceladoMotivo = f.Texto(12),
            }, n));

        estado.Boletos.AddRange(_bd.Consultar(
            "SELECT numero, remate_id, carrera_id, numero_caballo, otros_caballos, nombre_caballo, importe, retencion, estado, vendedor, creado_en, importe_a_cobrar, motivo_reintegro, pagado_en, pagado_por, cancelado_en, cancelado_motivo FROM boletos WHERE reunion = ? ORDER BY pos",
            f => new Boleto
            {
                Numero = f.Texto(0)!, RemateId = f.Entero(1), CarreraId = f.Entero(2), NumeroCaballo = (int)f.Entero(3),
                OtrosCaballos = ListaDe(f.Texto(4)), NombreCaballo = f.Texto(5)!, Importe = f.Decimal(6), Retencion = f.Decimal(7),
                Estado = Enum.Parse<EstadoBoleto>(f.Texto(8)!), Vendedor = f.Texto(9)!, CreadoEn = f.Fecha(10),
                ImporteACobrar = f.DecimalONulo(11), MotivoReintegro = f.Texto(12), PagadoEn = f.FechaONula(13), PagadoPor = f.Texto(14),
                CanceladoEn = f.FechaONula(15), CanceladoMotivo = f.Texto(16),
            }, n));

        return estado;
    }

    /// <summary>Vuelve a leer la reunión activa desde la base (después de un error: nada a medio aplicar queda en memoria).</summary>
    private void Recargar()
    {
        _estado = CargarEstado(_n);
        _firmas = Sincronizar(_n, _estado, null);
    }

    // ---------------------------------------------------- reunión activa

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
                Recargar();
                throw;
            }

            object? detalle = null;
            try { detalle = detalleBitacora?.Invoke(resultado); } catch { /* la bitácora no puede tumbar una venta */ }

            try
            {
                _bd.Transaccion(() =>
                {
                    _firmas = Sincronizar(_n, _estado, _firmas);
                    EscribirBitacora(_n, operacion, detalle);
                });
            }
            catch
            {
                Recargar();
                throw;
            }
            return resultado;
        }
        finally
        {
            _candado.Release();
        }
    }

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

    private void EscribirBitacora(long reunion, string operacion, object? detalle)
    {
        try
        {
            _bd.Ejecutar("INSERT INTO bitacora (reunion, momento, operacion, detalle) VALUES (?, ?, ?, ?)",
                reunion, DateTimeOffset.Now, operacion, detalle is null ? null : Serializar(detalle));
        }
        catch
        {
            // La bitácora es auditoría, no puede tumbar una operación ya hecha.
        }
    }

    /// <summary>Las líneas de la bitácora de una reunión (más viejas primero): para auditoría y para las pruebas.</summary>
    public async Task<List<(DateTimeOffset Momento, string Operacion, string? Detalle)>> LeerBitacoraAsync(string idReunion = "actual")
    {
        var n = await ResolverIdAsync(idReunion);
        await _candado.WaitAsync();
        try
        {
            return _bd.Consultar("SELECT momento, operacion, detalle FROM bitacora WHERE reunion = ? ORDER BY id",
                f => (f.Fecha(0), f.Texto(1)!, f.Texto(2)), n);
        }
        finally
        {
            _candado.Release();
        }
    }

    // ------------------------------------------------ cierre de reunión

    /// <summary>
    /// Cierra la reunión en curso y arranca una nueva, vacía. La cerrada
    /// queda en la base para siempre (con su bitácora y sus reportes) y
    /// figura en el índice; no se borra nada. Si la reunión en curso estaba
    /// vacía no hay nada que archivar y simplemente se reinicia en el lugar.
    /// Todo ocurre en una sola transacción.
    /// </summary>
    public async Task ReiniciarAsync(bool conservarConfiguracion)
    {
        await _candado.WaitAsync();
        try
        {
            var configuracion = conservarConfiguracion ? _estado.Configuracion : new Configuracion();
            var vacia = _estado.Carreras.Count == 0 && _estado.Boletos.Count == 0;
            var nuevoEstado = new EstadoGeneral { Configuracion = configuracion };
            var nuevaN = _n;
            var nuevoId = _idActiva;

            try
            {
                _bd.Transaccion(() =>
                {
                    if (vacia)
                    {
                        _firmas = Sincronizar(_n, nuevoEstado, _firmas);
                        EscribirBitacora(_n, "REINICIAR_DATOS", new { conservarConfiguracion });
                        return;
                    }

                    _firmas = Sincronizar(_n, _estado, _firmas);
                    GuardarReportesDeCierre();
                    EscribirBitacora(_n, "CIERRE_DE_REUNION", new { conservarConfiguracion });

                    // Se cierra y se renombra con los datos definitivos ("20260911-193").
                    var idCerrada = IdNuevo(_estado.Configuracion, ignorar: _idActiva);
                    _bd.Ejecutar("UPDATE reuniones SET cerrada_en = ?, activa = 0, id = ? WHERE n = ?", DateTimeOffset.Now, idCerrada, _n);

                    (nuevaN, nuevoId) = InsertarReunion(configuracion, activa: true);
                    Sincronizar(nuevaN, nuevoEstado, new Dictionary<string, string>());
                    EscribirBitacora(nuevaN, "INICIO_DE_REUNION", new { conservarConfiguracion });
                });
            }
            catch
            {
                Recargar();
                throw;
            }

            _n = nuevaN;
            _idActiva = nuevoId;
            _estado = nuevoEstado;
            _firmas = Sincronizar(_n, _estado, null);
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
            foreach (var (nombre, contenido) in ReportesAlCerrar(_estado))
                _bd.Ejecutar("INSERT OR REPLACE INTO reportes (reunion, nombre, contenido, creado_en) VALUES (?, ?, ?, ?)",
                    _n, nombre, contenido, DateTimeOffset.Now);
        }
        catch (Exception ex)
        {
            // Los reportes se pueden volver a armar desde el estado: si fallan no se frena el cierre.
            EscribirBitacora(_n, "ERROR_REPORTES_DE_CIERRE", new { ex.Message });
        }
    }

    /// <summary>
    /// Respaldo manual: una copia JSON del estado de la reunión en curso en
    /// datos/respaldos/, FUERA de la base (para tener algo a mano si la
    /// base misma se dañara).
    /// </summary>
    public async Task<string> RespaldarAsync(string etiqueta)
    {
        await _candado.WaitAsync();
        try
        {
            var limpia = new string((etiqueta ?? "respaldo").Where(c => char.IsLetterOrDigit(c) || c is '-' or '_').ToArray());
            Directory.CreateDirectory(CarpetaRespaldos);
            var baseNombre = $"{_idActiva}-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{limpia}";
            var destino = Path.Combine(CarpetaRespaldos, $"{baseNombre}.json");
            for (var intento = 2; File.Exists(destino); intento++)
                destino = Path.Combine(CarpetaRespaldos, $"{baseNombre}-{intento}.json");
            File.WriteAllText(destino, JsonSerializer.Serialize(_estado, AlmacenDeDatos.OpcionesJson), Encoding.UTF8);
            return destino;
        }
        finally
        {
            _candado.Release();
        }
    }

    // ------------------------------------------------- reuniones archivadas

    public async Task<List<ReunionIndexada>> ListarReunionesAsync(bool incluirActiva = false)
    {
        await _candado.WaitAsync();
        try
        {
            return _bd.Consultar(
                    "SELECT id, hipodromo, codigo_jornada, casilla, fecha, creada_en, cerrada_en, carreras, boletos, vendido FROM reuniones" +
                    (incluirActiva ? "" : " WHERE cerrada_en IS NOT NULL"),
                    f => new ReunionIndexada
                    {
                        Id = f.Texto(0)!, Hipodromo = f.Texto(1)!, CodigoJornada = f.Texto(2)!, Casilla = f.Texto(3)!,
                        Fecha = DateOnly.ParseExact(f.Texto(4)!, "yyyy-MM-dd", CultureInfo.InvariantCulture),
                        CreadaEn = f.Fecha(5), CerradaEn = f.FechaONula(6),
                        Carreras = (int)f.Entero(7), Boletos = (int)f.Entero(8), Vendido = f.Decimal(9),
                    })
                .OrderByDescending(r => r.CerradaEn ?? r.CreadaEn)
                .ToList();
        }
        finally
        {
            _candado.Release();
        }
    }

    public async Task<EstadoGeneral> LeerReunionAsync(string id)
    {
        var n = await ResolverIdAsync(id);
        await _candado.WaitAsync();
        try
        {
            // Siempre un objeto nuevo leído de la base: quien lo reciba no puede tocar el estado en memoria.
            return CargarEstado(n);
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>Id de texto ("actual" o "20260909-192") -> número interno de la reunión.</summary>
    private async Task<long> ResolverIdAsync(string? id)
    {
        await _candado.WaitAsync();
        try
        {
            if (string.Equals(id, "actual", StringComparison.OrdinalIgnoreCase)) return _n;
            ErrorDeNegocio.SiNo(
                !string.IsNullOrWhiteSpace(id) && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_'),
                "Nombre de reunión inválido.");
            var n = _bd.Consultar("SELECT n FROM reuniones WHERE id = ?", f => f.Entero(0), id!).Cast<long?>().FirstOrDefault();
            ErrorDeNegocio.SiNo(n is not null, $"No existe la reunión '{id}'.");
            return n!.Value;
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

    public async Task GuardarReporteAsync(string idReunion, string nombre, string contenido)
    {
        ValidarNombreDeReporte(nombre);
        var n = await ResolverIdAsync(idReunion);
        await _candado.WaitAsync();
        try
        {
            _bd.Ejecutar("INSERT OR REPLACE INTO reportes (reunion, nombre, contenido, creado_en) VALUES (?, ?, ?, ?)",
                n, nombre, contenido, DateTimeOffset.Now);
        }
        finally
        {
            _candado.Release();
        }
    }

    public async Task<List<ReporteGuardado>> ListarReportesGuardadosAsync(string idReunion)
    {
        var n = await ResolverIdAsync(idReunion);
        await _candado.WaitAsync();
        try
        {
            return _bd.Consultar(
                "SELECT nombre, creado_en, length(CAST(contenido AS BLOB)) FROM reportes WHERE reunion = ? ORDER BY nombre COLLATE NOCASE",
                f => new ReporteGuardado(f.Texto(0)!, f.Fecha(1).LocalDateTime, f.Entero(2)), n);
        }
        finally
        {
            _candado.Release();
        }
    }

    public async Task<string> LeerReporteGuardadoAsync(string idReunion, string nombre)
    {
        ValidarNombreDeReporte(nombre);
        var n = await ResolverIdAsync(idReunion);
        await _candado.WaitAsync();
        try
        {
            var contenido = _bd.Consultar("SELECT contenido FROM reportes WHERE reunion = ? AND nombre = ?", f => f.Texto(0), n, nombre).FirstOrDefault();
            ErrorDeNegocio.SiNo(contenido is not null, $"No existe el reporte '{nombre}'.");
            return contenido!;
        }
        finally
        {
            _candado.Release();
        }
    }

    // ------------------------------------------ importación de los archivos

    private bool HayDatosDeArchivos() =>
        File.Exists(Path.Combine(Carpeta, "indice.json"))
        || File.Exists(Path.Combine(Carpeta, "estado.json"))
        || (Directory.Exists(Path.Combine(Carpeta, "reuniones")) && Directory.EnumerateDirectories(Path.Combine(Carpeta, "reuniones")).Any());

    /// <summary>
    /// Pasa a la base todo lo que haya en la carpeta del almacén de
    /// archivos: cada reunión (cerradas y la activa) con su estado, su
    /// bitácora y sus reportes. Los archivos quedan como estaban. Sólo corre
    /// automáticamente cuando la base está recién creada y vacía.
    /// </summary>
    private void ImportarDesdeArchivos()
    {
        var origen = new AlmacenDeDatos(Carpeta);       // también migra el formato viejo, si hiciera falta
        var reuniones = origen.ListarReunionesAsync(incluirActiva: true).GetAwaiter().GetResult()
            .OrderBy(r => r.CreadaEn).ToList();

        _bd.Transaccion(() =>
        {
            foreach (var r in reuniones)
            {
                var estado = origen.LeerReunionAsync(r.Id).GetAwaiter().GetResult();
                var esActiva = r.Id == origen.IdReunionActiva;
                var (n, _) = InsertarReunion(estado.Configuracion, esActiva, r.CreadaEn, esActiva ? null : r.CerradaEn ?? r.CreadaEn, r.Id);
                Sincronizar(n, estado, new Dictionary<string, string>());

                foreach (var rep in origen.ListarReportesGuardadosAsync(r.Id).GetAwaiter().GetResult())
                    _bd.Ejecutar("INSERT OR REPLACE INTO reportes (reunion, nombre, contenido, creado_en) VALUES (?, ?, ?, ?)",
                        n, rep.Nombre, origen.LeerReporteGuardadoAsync(r.Id, rep.Nombre).GetAwaiter().GetResult(),
                        new DateTimeOffset(rep.CreadoEn));

                var bitacora = Path.Combine(Carpeta, "reuniones", r.Id, "bitacora.jsonl");
                if (File.Exists(bitacora))
                    foreach (var linea in File.ReadLines(bitacora, Encoding.UTF8).Where(l => !string.IsNullOrWhiteSpace(l)))
                        ImportarLineaDeBitacora(n, linea);

                if (esActiva) EscribirBitacora(n, "IMPORTADO_DE_ARCHIVOS", new { reuniones = reuniones.Count });
            }
        });
    }

    private void ImportarLineaDeBitacora(long reunion, string linea)
    {
        try
        {
            using var doc = JsonDocument.Parse(linea);
            var raiz = doc.RootElement;
            var momento = raiz.TryGetProperty("momento", out var m) && m.ValueKind == JsonValueKind.String
                && DateTimeOffset.TryParse(m.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.None, out var f)
                ? f : DateTimeOffset.Now;
            var operacion = raiz.TryGetProperty("operacion", out var o) ? o.GetString() ?? "?" : "?";
            string? detalle = raiz.TryGetProperty("detalle", out var d) && d.ValueKind != JsonValueKind.Null ? d.GetRawText() : null;
            _bd.Ejecutar("INSERT INTO bitacora (reunion, momento, operacion, detalle) VALUES (?, ?, ?, ?)", reunion, momento, operacion, detalle);
        }
        catch (JsonException)
        {
            _bd.Ejecutar("INSERT INTO bitacora (reunion, momento, operacion, detalle) VALUES (?, ?, ?, ?)",
                reunion, DateTimeOffset.Now, "LINEA_ILEGIBLE", linea);
        }
    }
}
