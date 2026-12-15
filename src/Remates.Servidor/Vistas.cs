using Remates.Dominio;

namespace Remates.Servidor;

// Modelos de lectura: lo que la pantalla necesita ver, ya calculado del
// lado del servidor. La UI no hace cuentas de plata — sólo muestra.

public sealed record VistaCaballo(int Numero, string Nombre, string Estado, bool EnJuego, decimal Jugado, bool Gano);

public sealed record VistaCarrera(
    long Id, int Numero, string Nombre, string Estado, bool TieneSport,
    List<int> Puestos, List<VistaCaballo> Caballos,
    int CantidadRemates, int CantidadBoletos, decimal PozoVendido, decimal ComisionLiquidada,
    decimal Comision, decimal Apostador, int BoletosAPagar, bool Bloqueada, bool ConPagos,
    bool Anulada = false, decimal? Retencion = null, string? MotivoAnulacion = null, int EmpateEnPrimero = 0,
    decimal? PorcentajeRematadorPropio = null);

public sealed record VistaRemate(
    long Id, long Numero, long CarreraId, int NumeroCarrera, string Estado, decimal Retencion,
    int CantidadBoletos, decimal Pozo, decimal Comision, decimal AlGanador,
    string? BoletoGanador, string Vendedor, DateTimeOffset CreadoEn, string? CanceladoMotivo);

public sealed record VistaBoleto(
    string Numero, long RemateId, long CarreraId, int NumeroCaballo, string NombreCaballo,
    decimal Importe, decimal Retencion, string Estado, decimal? ImporteACobrar, string? MotivoReintegro,
    string Vendedor, DateTimeOffset CreadoEn, DateTimeOffset? PagadoEn, string? PagadoPor, string? CanceladoMotivo,
    List<int>? OtrosCaballos = null, string EtiquetaCaballo = "");

public sealed record VistaBoletoConPago(VistaBoleto Boleto, bool Cobra, decimal Importe, string Explicacion, long NumeroRemate, int NumeroCarrera);

public sealed record VistaResumenDeCaja(
    decimal Vendido, decimal Comision, decimal APagarGanadores, decimal AReintegrar,
    decimal Pagado, decimal PendienteDePago, decimal Cancelado,
    int Boletos, int Remates, int Carreras, int CarrerasConSport);

public sealed record VistaCompetidor(int NumeroCaballo, string Nombre, decimal Importe, decimal Descuento, decimal Neto, List<int>? OtrosCaballos = null)
{
    /// <summary>"3" para un caballo suelto, "3+5" o "1+2+3+4" para una yunta.</summary>
    public string Etiqueta => string.Join("+", new[] { NumeroCaballo }.Concat(OtrosCaballos ?? new List<int>()));
}

/// <summary>Un pozo (remate) resumido: cada competidor con su importe, descuento (retención) y neto a pagar.</summary>
public sealed record VistaResumenDePozo(
    int NumeroCarrera, long NumeroRemate, decimal Retencion, List<VistaCompetidor> Competidores,
    decimal Pozo, decimal Descuento, decimal Neto, int BoletosAPagar);

/// <summary>Un renglón por remate (pozo) del reporte de la carrera.</summary>
public sealed record VistaRemateDeCarrera(long Numero, int Caballos, decimal Importe, decimal APagar);

/// <summary>
/// Cierre de una carrera: remates hechos, importe bruto, neto a los
/// apostadores, utilidad (bruto - neto = comisión) y, de esa utilidad, lo
/// que se lleva el rematador (un % del BRUTO) y el saldo que le queda al hipódromo.
/// </summary>
public sealed record VistaResumenDeCarrera(
    List<VistaRemateDeCarrera> Remates, int TotalRemates, decimal Bruto, decimal Neto, decimal Utilidad,
    decimal PorcentajeRematador, decimal Rematador, decimal SaldoHipodromo, int BoletosAPagar);

public sealed record VistaPanorama(Configuracion Configuracion, List<VistaCarrera> Carreras, VistaResumenDeCaja Caja);

/// <summary>Una casilla, dentro de una carrera o del total de la jornada: pozo bruto, retención efectiva y utilidad.</summary>
public sealed record VistaPizarraCasilla(
    string Casilla, decimal PozoBruto, decimal RetencionEfectiva, decimal Utilidad, bool UtilidadReal, int Remates, int Boletos);

public sealed record VistaPizarraCarrera(
    long CarreraId, int Numero, string Nombre, string Estado, List<VistaPizarraCasilla> Casillas, decimal PozoBruto, decimal Utilidad);

/// <summary>
/// Pizarra en vivo: todas las carreras corridas hasta ahora, cada una con
/// su desglose por casilla, más un bloque fijo con el total de la
/// jornada (por casilla y general). "Real" la utilidad del remate ya
/// liquidado (sport cargado); "estimada" mientras el remate sigue
/// vigente, calculada a la retención de cada uno.
/// </summary>
public sealed record VistaPizarra(
    string Hipodromo, string CodigoJornada, List<VistaPizarraCarrera> Carreras,
    List<VistaPizarraCasilla> TotalPorCasilla, VistaPizarraCasilla TotalJornada);

public static class Vistas
{
    public static VistaPanorama Panorama(EstadoGeneral estado) =>
        new(estado.Configuracion, Carreras(estado), ResumenDeCaja(estado));

    public static List<VistaCarrera> Carreras(EstadoGeneral estado) =>
        estado.Carreras.OrderBy(c => c.Numero).Select(c => ArmarCarrera(estado, c)).ToList();

    public static VistaCarrera Carrera(EstadoGeneral estado, long carreraId)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        return ArmarCarrera(estado, carrera);
    }

    private static VistaCarrera ArmarCarrera(EstadoGeneral estado, Carrera carrera)
    {
        var boletos = estado.Boletos.Where(b => b.CarreraId == carrera.Id && b.Estado != EstadoBoleto.Cancelado).ToList();
        var remates = estado.RematesDeLaCarrera(carrera.Id).Where(r => r.Estado != EstadoRemate.Cancelado).ToList();
        var ganadores = carrera.Ganadores;

        var caballos = carrera.Caballos.OrderBy(c => c.Numero).Select(c => new VistaCaballo(
            c.Numero,
            c.Nombre,
            c.Estado.ToString(),
            c.EnJuego,
            // Un boleto de yunta se cuenta en sus dos caballos.
            boletos.Where(b => b.Incluye(c.Numero)).Sum(b => b.Importe),
            ganadores.Contains(c.Numero))).ToList();

        var tieneSport = carrera.Estado == EstadoCarrera.ConResultado;
        var anulada = carrera.Estado == EstadoCarrera.Anulada;
        var conPagos = (tieneSport || anulada) && estado.Boletos.Any(b => b.CarreraId == carrera.Id && b.Estado == EstadoBoleto.Pagado);

        // Comisión real si el pozo ya se liquidó; estimada (según la retención del remate) si todavía no.
        var comisionDeLaCarrera = remates.Sum(r => Remate(estado, r).Comision);

        // Una carrera anulada no tiene pozo ni comisión: todo lo apostado se devuelve.
        var pozoVendido = anulada ? 0m : boletos.Sum(b => b.Importe);

        return new VistaCarrera(
            carrera.Id, carrera.Numero, carrera.Nombre, carrera.Estado.ToString(),
            tieneSport,
            carrera.Puestos.ToList(),
            caballos,
            remates.Count,
            boletos.Count,
            pozoVendido,
            remates.Sum(r => r.ComisionHipodromo ?? 0m),
            anulada ? 0m : comisionDeLaCarrera,
            anulada ? 0m : boletos.Sum(b => b.Importe) - comisionDeLaCarrera,
            boletos.Count(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro or EstadoBoleto.Pagado),
            tieneSport || anulada, conPagos,
            anulada, carrera.Retencion, carrera.MotivoAnulacion, carrera.HayEmpate ? carrera.EmpateEnPrimero : 0,
            carrera.PorcentajeRematador);
    }

    public static List<VistaRemate> Remates(EstadoGeneral estado, long? carreraId)
    {
        var remates = estado.Remates.AsEnumerable();
        if (carreraId is not null) remates = remates.Where(r => r.CarreraId == carreraId);
        return remates.OrderByDescending(r => r.Numero).Select(r => Remate(estado, r)).ToList();
    }

    public static VistaRemate Remate(EstadoGeneral estado, Remate remate)
    {
        var boletos = estado.BoletosDelRemate(remate.Id).Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        var carrera = estado.BuscarCarrera(remate.CarreraId);
        var pozoVivo = boletos.Sum(b => b.Importe);
        var pozo = remate.PozoLiquidado ?? pozoVivo;
        var (comision, alGanador) = remate.Estado == EstadoRemate.Liquidado
            ? (remate.ComisionHipodromo ?? 0m, remate.ImporteAlGanador ?? 0m)
            : pozoVivo > 0 ? Dinero.Repartir(pozoVivo, remate.Retencion) : (0m, 0m);

        return new VistaRemate(
            remate.Id, remate.Numero, remate.CarreraId, carrera?.Numero ?? 0, remate.Estado.ToString(), remate.Retencion,
            boletos.Count, pozo, comision, alGanador,
            boletos.FirstOrDefault(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Pagado && b.ImporteACobrar > 0)?.Numero,
            remate.Vendedor, remate.CreadoEn, remate.CanceladoMotivo);
    }

    public static VistaBoleto Boleto(Boleto boleto) => new(
        boleto.Numero, boleto.RemateId, boleto.CarreraId, boleto.NumeroCaballo, boleto.NombreCaballo,
        boleto.Importe, boleto.Retencion, boleto.Estado.ToString(), boleto.ImporteACobrar, boleto.MotivoReintegro,
        boleto.Vendedor, boleto.CreadoEn, boleto.PagadoEn, boleto.PagadoPor, boleto.CanceladoMotivo,
        boleto.OtrosCaballos.ToList(), boleto.EtiquetaCaballo);

    public static VistaBoletoConPago BoletoConPago(EstadoGeneral estado, ConsultaDePago consulta)
    {
        var remate = estado.BuscarRemate(consulta.Boleto.RemateId);
        var carrera = estado.BuscarCarrera(consulta.Boleto.CarreraId);
        return new VistaBoletoConPago(
            Boleto(consulta.Boleto), consulta.Cobra, consulta.Importe, consulta.Explicacion,
            remate?.Numero ?? 0, carrera?.Numero ?? 0);
    }

    public static List<VistaBoleto> Boletos(EstadoGeneral estado, long? carreraId, long? remateId, string? texto, int limite, string? casillaDeSesion = null)
    {
        var boletos = estado.Boletos.AsEnumerable();
        if (carreraId is not null) boletos = boletos.Where(b => b.CarreraId == carreraId);
        if (remateId is not null) boletos = boletos.Where(b => b.RemateId == remateId);
        // Una sesión atada a una casilla puntual (vendedor o pagadora con
        // código propio) sólo ve los boletos de la suya — igual que ya se
        // le fuerza la casilla al vender, sin confiar en lo que mande la
        // pantalla.
        if (!string.IsNullOrWhiteSpace(casillaDeSesion)) boletos = boletos.Where(b => b.Vendedor == casillaDeSesion);

        if (!string.IsNullOrWhiteSpace(texto))
        {
            var buscado = texto.Trim();
            boletos = boletos.Where(b =>
                b.Numero.Contains(buscado, StringComparison.OrdinalIgnoreCase) ||
                b.NombreCaballo.Contains(buscado, StringComparison.OrdinalIgnoreCase) ||
                b.EtiquetaCaballo == buscado ||
                b.Caballos.Any(n => n.ToString() == buscado));
        }

        return boletos
            .OrderByDescending(b => b.CreadoEn).ThenByDescending(b => b.Numero)
            .Take(Math.Clamp(limite, 1, 2000))
            .Select(Boleto)
            .ToList();
    }

    public static VistaResumenDeCaja ResumenDeCaja(EstadoGeneral estado)
    {
        var vivos = estado.Boletos.Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        var aCobrar = vivos.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro or EstadoBoleto.Pagado).ToList();

        return new VistaResumenDeCaja(
            Vendido: vivos.Sum(b => b.Importe),
            Comision: estado.Remates.Where(r => r.Estado == EstadoRemate.Liquidado).Sum(r => r.ComisionHipodromo ?? 0m),
            APagarGanadores: aCobrar.Where(b => b.MotivoReintegro is null).Sum(b => b.ImporteACobrar ?? 0m),
            AReintegrar: aCobrar.Where(b => b.MotivoReintegro is not null).Sum(b => b.ImporteACobrar ?? 0m),
            Pagado: vivos.Where(b => b.Estado == EstadoBoleto.Pagado).Sum(b => b.ImporteACobrar ?? 0m),
            PendienteDePago: vivos.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro).Sum(b => b.ImporteACobrar ?? 0m),
            Cancelado: estado.Boletos.Where(b => b.Estado == EstadoBoleto.Cancelado).Sum(b => b.Importe),
            Boletos: vivos.Count,
            Remates: estado.Remates.Count(r => r.Estado != EstadoRemate.Cancelado),
            Carreras: estado.Carreras.Count,
            CarrerasConSport: estado.Carreras.Count(c => c.Estado == EstadoCarrera.ConResultado));
    }

    /// <summary>
    /// Resumen de un pozo: un renglón por boleto vivo (competidor) con su
    /// importe, el descuento (la retención) y el neto. Un boleto en
    /// reintegro (caballo retirado) no paga retención.
    /// </summary>
    public static VistaResumenDePozo ResumenDePozo(EstadoGeneral estado, long remateId)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        ErrorDeNegocio.SiNo(remate.Estado != EstadoRemate.Cancelado, $"El remate {remate.Numero} está cancelado.");
        var carrera = estado.BuscarCarrera(remate.CarreraId);

        var boletos = estado.BoletosDelRemate(remate.Id)
            .Where(b => b.Estado != EstadoBoleto.Cancelado).OrderBy(b => b.NumeroCaballo).ToList();

        var competidores = boletos.Select(b =>
        {
            var descuento = b.Estado == EstadoBoleto.Reintegro ? 0m : Math.Round(b.Importe * remate.Retencion, 2, MidpointRounding.AwayFromZero);
            return new VistaCompetidor(b.NumeroCaballo, b.NombreParaTicket ?? "", b.Importe, descuento, b.Importe - descuento, b.OtrosCaballos.ToList());
        }).ToList();

        return new VistaResumenDePozo(
            carrera?.Numero ?? 0, remate.Numero, remate.Retencion, competidores,
            competidores.Sum(c => c.Importe), competidores.Sum(c => c.Descuento), competidores.Sum(c => c.Neto),
            boletos.Count(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro or EstadoBoleto.Pagado));
    }

    /// <summary>Los remates vivos (no cancelados) de una carrera, en orden de número.</summary>
    public static List<long> IdsDeRematesVivos(EstadoGeneral estado, long carreraId)
    {
        _ = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        return estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado != EstadoRemate.Cancelado).OrderBy(r => r.Numero).Select(r => r.Id).ToList();
    }

    /// <summary>Lo que gana el rematador sobre un total bruto: el % configurado de la venta.</summary>
    public static decimal ImporteRematador(EstadoGeneral estado, decimal bruto) =>
        Math.Round(bruto * estado.Configuracion.PorcentajeRematador, 2, MidpointRounding.AwayFromZero);

    public static VistaResumenDeCarrera ResumenDeCarrera(EstadoGeneral estado, long carreraId)
    {
        var carrera = Carrera(estado, carreraId);
        var filas = new List<VistaRemateDeCarrera>();

        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado != EstadoRemate.Cancelado).OrderBy(r => r.Numero))
        {
            var boletos = estado.BoletosDelRemate(remate.Id).Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
            var importe = boletos.Sum(b => b.Importe);
            filas.Add(new VistaRemateDeCarrera(remate.Numero, boletos.Select(b => b.NumeroCaballo).Distinct().Count(), importe, importe - Remate(estado, remate).Comision));
        }

        var bruto = filas.Sum(f => f.Importe);
        var neto = filas.Sum(f => f.APagar);
        var utilidad = bruto - neto;
        // El % puede ser el propio de la carrera o, si no tiene, el global.
        var porcentajeRematador = carrera.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador;
        // Una carrera anulada no se vendió: no hay rematador.
        var rematador = carrera.Anulada ? 0m : Math.Round(bruto * porcentajeRematador, 2, MidpointRounding.AwayFromZero);
        return new VistaResumenDeCarrera(
            filas, filas.Count, bruto, neto, utilidad,
            porcentajeRematador, rematador, utilidad - rematador, carrera.BoletosAPagar);
    }

    public static VistaPizarra Pizarra(EstadoGeneral estado)
    {
        var carreras = estado.Carreras.OrderBy(c => c.Numero).Select(c =>
        {
            var vistas = estado.RematesDeLaCarrera(c.Id).Where(r => r.Estado != EstadoRemate.Cancelado)
                .Select(r => Remate(estado, r)).ToList();
            var porCasilla = PorCasilla(vistas);
            return new VistaPizarraCarrera(
                c.Id, c.Numero, c.Nombre, c.Estado.ToString(), porCasilla,
                porCasilla.Sum(x => x.PozoBruto), porCasilla.Sum(x => x.Utilidad));
        }).ToList();

        var todas = estado.Remates.Where(r => r.Estado != EstadoRemate.Cancelado).Select(r => Remate(estado, r)).ToList();
        var totalPorCasilla = PorCasilla(todas);
        var totalJornada = ArmarCasilla("Total jornada", todas);

        return new VistaPizarra(estado.Configuracion.Hipodromo, estado.Configuracion.CodigoJornada, carreras, totalPorCasilla, totalJornada);
    }

    private static List<VistaPizarraCasilla> PorCasilla(List<VistaRemate> remates) =>
        remates.GroupBy(v => string.IsNullOrWhiteSpace(v.Vendedor) ? "(sin casilla)" : v.Vendedor)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => ArmarCasilla(g.Key, g.ToList()))
            .ToList();

    private static VistaPizarraCasilla ArmarCasilla(string casilla, List<VistaRemate> remates)
    {
        var pozo = remates.Sum(r => r.Pozo);
        var utilidad = remates.Sum(r => r.Comision);
        // "Real" sólo si TODOS los remates de la casilla (en esa carrera o en la jornada) ya liquidaron.
        var real = remates.Count > 0 && remates.All(r => r.Estado == nameof(EstadoRemate.Liquidado));
        var retencionEfectiva = pozo > 0 ? utilidad / pozo : 0m;
        return new VistaPizarraCasilla(casilla, pozo, retencionEfectiva, utilidad, real, remates.Count, remates.Sum(r => r.CantidadBoletos));
    }
}
