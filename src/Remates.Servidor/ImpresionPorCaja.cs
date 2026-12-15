using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Reparte la impresión térmica de un remate entre hasta 3 impresoras —
/// una por caja/vendedor — según qué caballo jugó cada boleto, para que
/// cada vendedora imprima en SU propia impresora sólo los boletos que le
/// corresponden, en vez de que todo un pozo con varios caballos salga
/// amontonado por una sola impresora.
/// </summary>
public static class ImpresionPorCaja
{
    public const int CantidadDeCajas = 3;

    /// <summary>Caballo 1, 4, 7, 10, 13... → caja 1; 2, 5, 8, 11... → caja 2; 3, 6, 9, 12... → caja 3.</summary>
    public static int CajaDelCaballo(int numeroCaballo) =>
        ((Math.Max(numeroCaballo, 1) - 1) % CantidadDeCajas) + 1;

    /// <summary>
    /// El nombre de impresora configurado para una caja de una casilla — o,
    /// si hay una impresora de emergencia activada (de esa casilla, o si no
    /// tiene, la global de Configuración), siempre esa, sin importar la caja
    /// pedida (para cuando las otras dos fallan y hay que seguir vendiendo
    /// igual por la que quedó andando).
    ///
    /// Si la casilla no tiene sus propias impresoras configuradas (o no se
    /// opera multicasilla: <paramref name="casilla"/> es null o no está en
    /// el catálogo), se usan las impresoras globales de Configuración —
    /// así una instalación de un solo puesto sigue funcionando igual.
    /// </summary>
    public static string? ImpresoraDeLaCaja(Configuracion config, string? casilla, int caja)
    {
        var dela = string.IsNullOrWhiteSpace(casilla)
            ? null
            : config.Casillas.FirstOrDefault(c => string.Equals(c.Nombre, casilla, StringComparison.Ordinal));

        var efectiva = dela?.ImpresoraDeEmergencia ?? config.ImpresoraDeEmergencia ?? caja;

        string? DeLaCasilla(int n) => n switch
        {
            1 => dela?.ImpresoraCaja1,
            2 => dela?.ImpresoraCaja2,
            3 => dela?.ImpresoraCaja3,
            _ => null
        };
        string? Global(int n) => n switch
        {
            1 => config.ImpresoraCaja1,
            2 => config.ImpresoraCaja2,
            3 => config.ImpresoraCaja3,
            _ => null
        };

        return DeLaCasilla(efectiva) ?? Global(efectiva);
    }

    /// <summary>Agrupa boletos por caja, según el caballo de cada uno, ordenado por número de caja.</summary>
    public static List<IGrouping<int, Boleto>> AgruparPorCaja(IEnumerable<Boleto> boletos) =>
        boletos.GroupBy(b => CajaDelCaballo(b.NumeroCaballo)).OrderBy(g => g.Key).ToList();
}
