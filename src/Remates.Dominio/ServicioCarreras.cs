namespace Remates.Dominio;

/// <summary>Alta y edición de carreras y caballos, y el retiro/reingreso de un caballo del juego.</summary>
public static class ServicioCarreras
{
    public static Carrera Crear(EstadoGeneral estado, int numero, string nombre, IEnumerable<Caballo> caballos)
    {
        ErrorDeNegocio.SiNo(numero > 0, "El número de carrera tiene que ser mayor a cero.");
        ErrorDeNegocio.SiNo(!estado.Carreras.Any(c => c.Numero == numero), $"Ya existe la carrera {numero}.");

        var carrera = new Carrera
        {
            Id = estado.ProximoIdCarrera++,
            Numero = numero,
            Nombre = (nombre ?? "").Trim(),
        };
        ReemplazarCaballos(carrera, caballos);
        estado.Carreras.Add(carrera);
        estado.Carreras.Sort((a, b) => a.Numero.CompareTo(b.Numero));
        return carrera;
    }

    public static Carrera Editar(EstadoGeneral estado, long carreraId, int numero, string nombre, IEnumerable<Caballo> caballos)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        VerificarEditable(estado, carrera);
        ErrorDeNegocio.SiNo(numero > 0, "El número de carrera tiene que ser mayor a cero.");
        ErrorDeNegocio.SiNo(!estado.Carreras.Any(c => c.Numero == numero && c.Id != carreraId), $"Ya existe otra carrera con el número {numero}.");

        var nuevos = Normalizar(caballos);

        // No se puede borrar un caballo que ya tiene boletos vendidos: el
        // boleto quedaría huérfano y nadie podría cobrarlo.
        var conBoletos = estado.Boletos
            .Where(b => b.CarreraId == carreraId && b.Estado != EstadoBoleto.Cancelado)
            .SelectMany(b => b.Caballos)
            .Distinct();
        foreach (var numeroCaballo in conBoletos)
            ErrorDeNegocio.SiNo(nuevos.Any(c => c.Numero == numeroCaballo),
                $"No se puede sacar de la lista al caballo {numeroCaballo}: ya tiene boletos vendidos en esta carrera. " +
                "Si no corre, retiralo del juego (se reintegra el 100%) en vez de borrarlo.");

        // Se conserva el estado (en juego / retirado) de los caballos que ya existían.
        foreach (var nuevo in nuevos)
        {
            var anterior = carrera.BuscarCaballo(nuevo.Numero);
            if (anterior is not null) nuevo.Estado = anterior.Estado;
        }

        carrera.Numero = numero;
        carrera.Nombre = (nombre ?? "").Trim();
        carrera.Caballos = nuevos;
        estado.Carreras.Sort((a, b) => a.Numero.CompareTo(b.Numero));
        return carrera;
    }

    public static void Borrar(EstadoGeneral estado, long carreraId)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        var tieneBoletos = estado.Boletos.Any(b => b.CarreraId == carreraId);
        ErrorDeNegocio.SiNo(!tieneBoletos, "No se puede borrar una carrera que ya tiene boletos vendidos.");
        estado.Carreras.Remove(carrera);
    }

    /// <summary>
    /// Retira un caballo del juego: deja de estar disponible para nuevas
    /// jugadas y todo boleto ya vendido sobre él, en pozos todavía sin
    /// liquidar, pasa a reintegro del 100% sin comisión — la regla
    /// "RETIRADOS" del sistema anterior. Es reversible con
    /// <see cref="Reingresar"/>.
    /// </summary>
    public static IReadOnlyList<Boleto> Retirar(EstadoGeneral estado, long carreraId, int numeroCaballo, DateTimeOffset ahora)
    {
        var (carrera, caballo) = Ubicar(estado, carreraId, numeroCaballo);
        caballo.Estado = EstadoCaballo.Retirado;

        var reintegrados = new List<Boleto>();
        foreach (var boleto in BoletosAfectados(estado, carrera, numeroCaballo))
        {
            if (boleto.Estado != EstadoBoleto.Vendido) continue;
            // Una yunta sólo se reintegra si sus dos caballos están retirados.
            if (!boleto.Caballos.All(n => carrera.BuscarCaballo(n) is not { EnJuego: true })) continue;
            boleto.Estado = EstadoBoleto.Reintegro;
            boleto.MotivoReintegro = Dominio.MotivoReintegro.CaballoRetirado;
            boleto.ImporteACobrar = boleto.Importe;
            reintegrados.Add(boleto);
        }
        return reintegrados;
    }

    /// <summary>
    /// Vuelve a poner en juego un caballo retirado, y deshace los
    /// reintegros que ese retiro había generado (sólo los de pozos
    /// todavía sin liquidar y boletos todavía sin pagar — lo que ya se
    /// pagó en ventanilla no se toca nunca).
    /// </summary>
    public static IReadOnlyList<Boleto> Reingresar(EstadoGeneral estado, long carreraId, int numeroCaballo)
    {
        var (carrera, caballo) = Ubicar(estado, carreraId, numeroCaballo);
        caballo.Estado = EstadoCaballo.EnJuego;

        var restituidos = new List<Boleto>();
        foreach (var boleto in BoletosAfectados(estado, carrera, numeroCaballo))
        {
            if (boleto.Estado != EstadoBoleto.Reintegro) continue;
            if (boleto.MotivoReintegro != Dominio.MotivoReintegro.CaballoRetirado) continue;

            boleto.Estado = EstadoBoleto.Vendido;
            boleto.MotivoReintegro = null;
            boleto.ImporteACobrar = null;
            restituidos.Add(boleto);
        }
        return restituidos;
    }

    /// <summary>
    /// Fija la retención de TODA la carrera: la usan los remates nuevos y,
    /// con <paramref name="aplicarATodos"/>, se aplica también a todos los
    /// pozos ya vendidos que todavía no se liquidaron. Con null vuelve a
    /// usar la retención por defecto de la configuración. Devuelve cuántos
    /// remates ya vendidos se actualizaron.
    /// </summary>
    public static int ConfigurarRetencion(EstadoGeneral estado, long carreraId, decimal? retencion, bool aplicarATodos)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.Anulada, $"La carrera {carrera.Numero} está anulada.");
        ErrorDeNegocio.SiNo(retencion is null || retencion is >= 0 and <= 1, "La retención tiene que estar entre 0% y 100%.");
        if (aplicarATodos)
        {
            ErrorDeNegocio.SiNo(retencion is not null, "Para aplicarla a los pozos ya vendidos indicá el porcentaje.");
            ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.ConResultado,
                $"La carrera {carrera.Numero} tiene el sport cargado: los pozos ya están liquidados y no se les puede cambiar la retención.");
        }

        carrera.Retencion = retencion;
        if (!aplicarATodos) return 0;

        var cambiados = 0;
        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado == EstadoRemate.Vigente))
        {
            remate.Retencion = retencion!.Value;
            foreach (var boleto in estado.BoletosDelRemate(remate.Id)) boleto.Retencion = retencion.Value;
            cambiados++;
        }
        return cambiados;
    }

    /// <summary>
    /// Fija el % del rematador propio de ESTA carrera. Con null vuelve a
    /// usar el % global de la configuración. No toca ningún boleto ni
    /// remate ya vendido (el rematador no se calcula ni se graba por
    /// remate, sólo al mostrar/reportar), así que se puede cambiar en
    /// cualquier momento, incluso con la carrera ya cerrada o anulada.
    /// </summary>
    public static Carrera ConfigurarPorcentajeRematador(EstadoGeneral estado, long carreraId, decimal? porcentaje)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(porcentaje is null || porcentaje is >= 0 and <= 1, "El porcentaje del rematador tiene que estar entre 0% y 100%.");
        carrera.PorcentajeRematador = porcentaje;
        return carrera;
    }

    private static (Carrera, Caballo) Ubicar(EstadoGeneral estado, long carreraId, int numeroCaballo)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        VerificarEditable(estado, carrera);
        var caballo = carrera.BuscarCaballo(numeroCaballo)
            ?? throw new ErrorDeNegocio($"El caballo {numeroCaballo} no existe en la carrera {carrera.Numero}.");
        return (carrera, caballo);
    }

    /// <summary>
    /// Con el sport cargado la carrera queda bloqueada: ni se edita (nombre,
    /// caballos), ni se retira/reingresa un caballo. Para tocarla hay que
    /// borrar el sport (<see cref="ServicioResultados.BorrarSport"/>), corregir
    /// y volver a cargarlo — y eso sólo se puede hasta que se paga el primer
    /// boleto: con un pago hecho, el cierre queda firme.
    /// </summary>
    private static void VerificarEditable(EstadoGeneral estado, Carrera carrera)
    {
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.Anulada,
            $"La carrera {carrera.Numero} está anulada: no se puede modificar. Para tocarla, primero deshacé la anulación.");
        if (carrera.Estado != EstadoCarrera.ConResultado) return;
        var hayPagados = estado.Boletos.Any(b => b.CarreraId == carrera.Id && b.Estado == EstadoBoleto.Pagado);
        throw new ErrorDeNegocio(hayPagados
            ? "Esta carrera ya cerró y tiene boletos pagados: no se puede modificar (ni los caballos, ni retirar/reingresar)."
            : "Esta carrera tiene el sport cargado: no se puede modificar (ni los caballos, ni retirar/reingresar). Para cambiarla, primero borrá el sport.");
    }

    /// <summary>Boletos de ese caballo que todavía se pueden mover: pozos vigentes (sin sport cargado) y boletos sin pagar.</summary>
    private static IEnumerable<Boleto> BoletosAfectados(EstadoGeneral estado, Carrera carrera, int numeroCaballo)
    {
        foreach (var boleto in estado.Boletos.Where(b => b.CarreraId == carrera.Id && b.Incluye(numeroCaballo)))
        {
            var remate = estado.BuscarRemate(boleto.RemateId);
            if (remate is null || remate.Estado != EstadoRemate.Vigente) continue;
            yield return boleto;
        }
    }

    private static void ReemplazarCaballos(Carrera carrera, IEnumerable<Caballo> caballos) =>
        carrera.Caballos = Normalizar(caballos);

    private static List<Caballo> Normalizar(IEnumerable<Caballo> caballos)
    {
        var lista = (caballos ?? Enumerable.Empty<Caballo>())
            .Where(c => c is not null)
            .Select(c => new Caballo { Numero = c.Numero, Nombre = (c.Nombre ?? "").Trim(), Estado = c.Estado })
            .OrderBy(c => c.Numero)
            .ToList();

        ErrorDeNegocio.SiNo(lista.Count > 0, "La carrera necesita al menos un caballo.");
        foreach (var caballo in lista)
            ErrorDeNegocio.SiNo(caballo.Numero > 0, "Los números de caballo tienen que ser mayores a cero.");
        ErrorDeNegocio.SiNo(lista.Select(c => c.Numero).Distinct().Count() == lista.Count,
            "Hay números de caballo repetidos en la carrera.");

        return lista;
    }
}
