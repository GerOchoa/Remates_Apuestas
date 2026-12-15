namespace Remates.Dominio;

public sealed record ResultadoCancelacionDeRemate(Remate Remate, IReadOnlyList<Boleto> Cancelados, IReadOnlyList<string> NoSePudieron);

/// <summary>Anulaciones: un boleto suelto (me equivoqué de precio) o el pozo entero (se armó mal / se suspendió la carrera).</summary>
public static class ServicioCorrecciones
{
    /// <summary>Un boleto ya pagado en ventanilla nunca se puede cancelar: la plata ya salió.</summary>
    public static Boleto CancelarBoleto(EstadoGeneral estado, string numeroBoleto, string motivo, string usuario, DateTimeOffset ahora)
    {
        var boleto = estado.BuscarBoleto(numeroBoleto)
            ?? throw new ErrorDeNegocio($"No existe el boleto {numeroBoleto}.");

        ErrorDeNegocio.SiNo(boleto.Estado != EstadoBoleto.Pagado, $"El boleto {boleto.Numero} ya fue pagado: no se puede cancelar.");
        ErrorDeNegocio.SiNo(boleto.Estado != EstadoBoleto.Cancelado, $"El boleto {boleto.Numero} ya estaba cancelado.");
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(motivo), "Escribí el motivo de la cancelación.");

        boleto.Estado = EstadoBoleto.Cancelado;
        boleto.ImporteACobrar = null;
        boleto.MotivoReintegro = null;
        boleto.CanceladoEn = ahora;
        boleto.CanceladoMotivo = $"{motivo.Trim()} ({usuario})";
        return boleto;
    }

    /// <summary>
    /// Cancela el pozo completo. Los boletos que no se pueden anular
    /// (los ya pagados) se informan en vez de hacer fallar todo — el
    /// operador tiene que poder ver "se anularon 9 de 10, el otro ya
    /// estaba cobrado" y decidir qué hace.
    /// </summary>
    public static ResultadoCancelacionDeRemate CancelarRemate(EstadoGeneral estado, long remateId, string motivo, string usuario, DateTimeOffset ahora)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        ErrorDeNegocio.SiNo(remate.Estado != EstadoRemate.Cancelado, $"El remate {remate.Numero} ya estaba cancelado.");
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(motivo), "Escribí el motivo de la cancelación.");

        var cancelados = new List<Boleto>();
        var noSePudieron = new List<string>();

        foreach (var boleto in estado.BoletosDelRemate(remateId).ToList())
        {
            if (boleto.Estado == EstadoBoleto.Cancelado) continue;
            if (boleto.Estado == EstadoBoleto.Pagado)
            {
                noSePudieron.Add($"{boleto.Numero} ya fue pagado");
                continue;
            }
            cancelados.Add(CancelarBoleto(estado, boleto.Numero, motivo, usuario, ahora));
        }

        remate.Estado = EstadoRemate.Cancelado;
        remate.CanceladoEn = ahora;
        remate.CanceladoMotivo = $"{motivo.Trim()} ({usuario})";
        return new ResultadoCancelacionDeRemate(remate, cancelados, noSePudieron);
    }

    /// <summary>
    /// Anula la carrera COMPLETA (se suspendió, se corrió mal...): se
    /// anulan todos sus pozos y cada boleto pasa a REINTEGRO por lo que
    /// se jugó — la pagadora devuelve la postura, sin comisión ni
    /// rematador. Si la carrera tenía el sport cargado, se descarta.
    /// Sólo se puede mientras no se haya pagado ningún boleto de la
    /// carrera; hasta ese momento se puede deshacer con
    /// <see cref="DeshacerAnulacionDeCarrera"/>.
    /// </summary>
    public static Carrera AnularCarrera(EstadoGeneral estado, long carreraId, string? motivo, DateTimeOffset ahora)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado != EstadoCarrera.Anulada, $"La carrera {carrera.Numero} ya estaba anulada.");
        ErrorDeNegocio.SiNo(!estado.Boletos.Any(b => b.CarreraId == carreraId && b.Estado == EstadoBoleto.Pagado),
            $"La carrera {carrera.Numero} ya tiene boletos pagados: no se puede anular.");

        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado != EstadoRemate.Cancelado))
        {
            // El pozo queda "liquidado en cero": sin comisión y sin ganador.
            remate.Estado = EstadoRemate.Liquidado;
            remate.PozoLiquidado = 0m;
            remate.ComisionHipodromo = 0m;
            remate.ImporteAlGanador = 0m;
            remate.LiquidadoEn = ahora;
        }

        foreach (var boleto in estado.Boletos.Where(b => b.CarreraId == carreraId))
        {
            if (boleto.Estado is EstadoBoleto.Cancelado or EstadoBoleto.Pagado or EstadoBoleto.Reintegro) continue;
            boleto.Estado = EstadoBoleto.Reintegro;
            boleto.MotivoReintegro = MotivoReintegro.CarreraAnulada;
            boleto.ImporteACobrar = boleto.Importe;
        }

        carrera.Puestos = new List<int>();
        carrera.EmpateEnPrimero = 0;
        carrera.ResultadoCargadoEn = null;
        carrera.Estado = EstadoCarrera.Anulada;
        carrera.AnuladaEn = ahora;
        carrera.MotivoAnulacion = string.IsNullOrWhiteSpace(motivo) ? null : motivo.Trim();
        return carrera;
    }

    /// <summary>
    /// Deshace la anulación de la carrera: vuelve a estar programada, sus
    /// pozos vuelven a estar vigentes y los boletos a VENDIDO (los que
    /// estaban reintegrados por caballo retirado siguen así). Sólo si no
    /// se pagó nada todavía.
    /// </summary>
    public static Carrera DeshacerAnulacionDeCarrera(EstadoGeneral estado, long carreraId)
    {
        var carrera = estado.BuscarCarrera(carreraId) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        ErrorDeNegocio.SiNo(carrera.Estado == EstadoCarrera.Anulada, $"La carrera {carrera.Numero} no está anulada.");
        ErrorDeNegocio.SiNo(!estado.Boletos.Any(b => b.CarreraId == carreraId && b.Estado == EstadoBoleto.Pagado),
            $"La carrera {carrera.Numero} ya tiene boletos pagados como reintegro: la anulación es definitiva.");

        foreach (var remate in estado.RematesDeLaCarrera(carreraId).Where(r => r.Estado == EstadoRemate.Liquidado))
        {
            remate.Estado = EstadoRemate.Vigente;
            remate.PozoLiquidado = remate.ComisionHipodromo = remate.ImporteAlGanador = null;
            remate.LiquidadoEn = null;
        }

        foreach (var boleto in estado.Boletos.Where(b => b.CarreraId == carreraId && b.Estado == EstadoBoleto.Reintegro && b.MotivoReintegro == MotivoReintegro.CarreraAnulada))
        {
            boleto.Estado = EstadoBoleto.Vendido;
            boleto.MotivoReintegro = null;
            boleto.ImporteACobrar = null;
        }

        carrera.Estado = EstadoCarrera.Programada;
        carrera.AnuladaEn = null;
        carrera.MotivoAnulacion = null;
        return carrera;
    }

    /// <summary>
    /// Corrige el porcentaje de retención de un remate ya grabado (no
    /// sólo al momento de venderlo) — por ejemplo si se cargó mal y ya
    /// se vendieron boletos con la retención equivocada. Se propaga a
    /// cada boleto del remate (el campo que queda en el CSV/auditoría),
    /// pero sólo mientras el remate esté VIGENTE: una vez que se cargó
    /// el sport, la comisión y lo que cobra cada boleto ya quedaron
    /// liquidados (y puede haber boletos ya pagados en ventanilla), así
    /// que no se puede tocar más.
    /// </summary>
    public static Remate ModificarRetencion(EstadoGeneral estado, long remateId, decimal nuevaRetencion)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        ErrorDeNegocio.SiNo(remate.Estado == EstadoRemate.Vigente,
            $"El remate {remate.Numero} ya no está vigente ({remate.Estado}): no se puede modificar la retención.");
        ErrorDeNegocio.SiNo(nuevaRetencion >= 0 && nuevaRetencion <= 1, "La retención tiene que estar entre 0% y 100%.");

        remate.Retencion = nuevaRetencion;
        foreach (var boleto in estado.BoletosDelRemate(remateId))
            boleto.Retencion = nuevaRetencion;

        return remate;
    }
}
