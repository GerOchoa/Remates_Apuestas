namespace Remates.Dominio;

/// <summary>
/// Un error que el operador puede entender y corregir ("el caballo 5 ya
/// está cargado en este remate"), a diferencia de un error técnico. El
/// servidor los traduce a HTTP 400 con el mensaje tal cual, así la
/// pantalla siempre muestra algo en castellano y no un stack trace.
/// </summary>
public sealed class ErrorDeNegocio : Exception
{
    public ErrorDeNegocio(string mensaje) : base(mensaje) { }

    public static void SiNo(bool condicion, string mensaje)
    {
        if (!condicion) throw new ErrorDeNegocio(mensaje);
    }
}

/// <summary>Redondeo de dinero, en un solo lugar: 2 decimales, medio hacia arriba.</summary>
public static class Dinero
{
    public static decimal Redondear(decimal valor) => Math.Round(valor, 2, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Reparte un pozo entre comisión del hipódromo y lo que cobra el
    /// ganador. La comisión se redondea y el resto va entero al ganador,
    /// así la suma de las dos partes da SIEMPRE el pozo exacto — nunca
    /// se pierde ni se inventa un peso por redondeo.
    /// </summary>
    public static (decimal comision, decimal alGanador) Repartir(decimal pozo, decimal retencion)
    {
        ErrorDeNegocio.SiNo(pozo > 0, "El pozo tiene que ser mayor a cero.");
        ErrorDeNegocio.SiNo(retencion >= 0 && retencion <= 1, "La retención tiene que estar entre 0% y 100%.");

        var comision = Redondear(pozo * retencion);
        return (comision, pozo - comision);
    }
}
