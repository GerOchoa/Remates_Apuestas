using System.Globalization;
using System.Text;

namespace Remates.Servidor;

/// <summary>
/// Formatea plata al estilo argentino ("$ 1.234.567,89") sin depender de
/// la configuración regional de la máquina.
///
/// La app corre con globalización invariante a propósito: así el ticket y
/// los mensajes salen idénticos en cualquier PC del hipódromo, y no se
/// repite la clase de error que hacía que un mismo importe se leyera
/// distinto según el separador configurado en Windows.
/// </summary>
public static class Plata
{
    /// <summary>Pesos siempre enteros (sin ",00"): así salen en tickets y reportes.</summary>
    public static string Pesos(decimal valor) => "$ " + ConSeparadores(valor, 0);

    public static string Porcentaje(decimal fraccion)
    {
        var texto = ConSeparadores(Math.Round(fraccion * 100, 2, MidpointRounding.AwayFromZero), 2);
        return (texto.EndsWith(",00", StringComparison.Ordinal) ? texto[..^3] : texto) + "%";
    }

    /// <summary>
    /// Para CSV/Excel: el número "pelado" (sin "$" ni separador de miles),
    /// pero con COMA como separador decimal — así Excel en español lo
    /// reconoce como número de una y se puede sumar/filtrar en la planilla,
    /// en vez de quedar como texto.
    /// </summary>
    public static string Numero(decimal valor) =>
        Math.Round(valor, 2, MidpointRounding.AwayFromZero).ToString("F2", CultureInfo.InvariantCulture).Replace('.', ',');

    public static string ConSeparadores(decimal valor, int decimales)
    {
        var redondeado = Math.Round(valor, decimales, MidpointRounding.AwayFromZero);
        var negativo = redondeado < 0;
        var partes = Math.Abs(redondeado).ToString("F" + decimales, CultureInfo.InvariantCulture).Split('.');

        var entera = partes[0];
        var conPuntos = new StringBuilder();
        for (var i = 0; i < entera.Length; i++)
        {
            if (i > 0 && (entera.Length - i) % 3 == 0) conPuntos.Append('.');
            conPuntos.Append(entera[i]);
        }

        var resultado = conPuntos.ToString();
        if (partes.Length > 1) resultado += "," + partes[1];
        return negativo ? "-" + resultado : resultado;
    }
}
