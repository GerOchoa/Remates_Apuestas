using System.Globalization;
using System.Text;

namespace Remates.Servidor;

/// <summary>
/// Dibuja un código de barras CODE128 (<see cref="Code128"/>) como SVG
/// puro, sin ninguna librería externa — pensado para el ticket que se
/// imprime por el navegador (<see cref="Tickets"/>). En HTML no hay
/// ninguna impresora que "entienda" códigos de barras: lo que se ve en
/// la página es lo que sale impreso, así que el dibujo lo tiene que
/// hacer esta clase.
/// </summary>
public static class Code128Svg
{
    /// <summary>
    /// Arma el SVG (como string, para insertar directo en el HTML del
    /// ticket) del código de barras de <paramref name="texto"/>.
    /// </summary>
    public static string Dibujar(string texto, double anchoModuloMm = 0.33, double altoMm = 13)
    {
        var anchos = Code128.AnchosDe(texto);
        var totalModulos = anchos.Sum() + Code128.MargenModulos * 2;
        var anchoMm = (totalModulos * anchoModuloMm).ToString("0.##", CultureInfo.InvariantCulture);
        var altoMmTexto = altoMm.ToString("0.##", CultureInfo.InvariantCulture);

        var svg = new StringBuilder();
        svg.Append(CultureInfo.InvariantCulture, $"<svg viewBox=\"0 0 {totalModulos} 10\" preserveAspectRatio=\"none\" ");
        svg.Append($"style=\"width:{anchoMm}mm;height:{altoMmTexto}mm;max-width:100%;display:block;margin:2px auto;\">");
        svg.Append("<rect width=\"100%\" height=\"100%\" fill=\"#fff\"/>");

        var x = Code128.MargenModulos;
        var esBarra = true;
        foreach (var ancho in anchos)
        {
            if (esBarra && ancho > 0)
                svg.Append(CultureInfo.InvariantCulture, $"<rect x=\"{x}\" y=\"0\" width=\"{ancho}\" height=\"10\" fill=\"#000\"/>");
            x += ancho;
            esBarra = !esBarra;
        }

        svg.Append("</svg>");
        return svg.ToString();
    }
}
