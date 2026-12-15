using System.Globalization;
using System.Net;
using System.Text;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Los tickets se arman como una página HTML pensada para papel de 80mm
/// que se manda a imprimir sola al abrirse. Así funciona con cualquier
/// impresora que Windows tenga instalada (térmica o común), sin drivers
/// especiales ni código específico de impresora — y se puede ver en
/// pantalla antes de imprimir.
/// </summary>
public static class Tickets
{
    private static string Plata(decimal valor) => Servidor.Plata.Pesos(valor);
    private static string Porcentaje(decimal fraccion) => Servidor.Plata.Porcentaje(fraccion);

    public static string DelRemate(EstadoGeneral estado, long remateId)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        var boletos = estado.BoletosDelRemate(remateId).OrderBy(b => b.NumeroCaballo).ToList();
        ErrorDeNegocio.SiNo(boletos.Count > 0, "Ese remate no tiene boletos.");
        return Pagina(estado, remate, boletos);
    }

    public static string DeUnBoleto(EstadoGeneral estado, string numero)
    {
        var boleto = estado.BuscarBoleto(numero) ?? throw new ErrorDeNegocio($"No existe el boleto {numero}.");
        var remate = estado.BuscarRemate(boleto.RemateId) ?? throw new ErrorDeNegocio("El boleto no tiene remate asociado.");
        return Pagina(estado, remate, new List<Boleto> { boleto }, esReimpresion: true);
    }

    /// <summary>
    /// Comprobantes de un cobro de varios boletos: uno POR CADA boleto
    /// pagado (no hay un ticket con la suma), y cada uno por duplicado —
    /// original para el cliente y copia para el archivo.
    /// </summary>
    public static string ComprobanteDePagos(EstadoGeneral estado, IReadOnlyList<string> numeros) =>
        PaginaDePagos(estado, BoletosPagados(estado, numeros), numeros.Count > 1 ? "Comprobantes de pago" : "Comprobante de pago");

    internal static List<Boleto> BoletosPagados(EstadoGeneral estado, IReadOnlyList<string> numeros)
    {
        var boletos = numeros.Select(n => estado.BuscarBoleto(n.Trim()) ?? throw new ErrorDeNegocio($"No existe el boleto {n}.")).ToList();
        ErrorDeNegocio.SiNo(boletos.Count > 0, "No hay boletos.");
        foreach (var b in boletos) ErrorDeNegocio.SiNo(b.Estado == EstadoBoleto.Pagado, $"El boleto {b.Numero} todavía no está pagado.");
        return boletos;
    }

    /// <summary>
    /// Comprobante para el cajero de que un boleto se pagó — se imprime
    /// solo al confirmar el pago en la Pagadora, además del ticket
    /// original que ya se llevó el apostador. Por duplicado.
    /// </summary>
    public static string ComprobantePago(EstadoGeneral estado, string numero) =>
        ComprobanteDePagos(estado, new[] { numero });

    private static string PaginaDePagos(EstadoGeneral estado, List<Boleto> boletos, string titulo)
    {
        var html = new StringBuilder();
        html.Append($$"""
            <!doctype html><html lang="es"><head><meta charset="utf-8">
            <title>{{titulo}}</title>
            <style>
              @page { size: 80mm auto; margin: 4mm; }
              body { font-family: "Courier New", monospace; font-size: 12px; margin: 0; color: #000; }
              .ticket { width: 72mm; padding: 4px 0 10px; }
              .c { text-align: center; }
              .grande { font-size: 20px; font-weight: bold; letter-spacing: 1px; }
              .caballo { font-size: 26px; font-weight: bold; }
              .linea { border-top: 1px dashed #000; margin: 5px 0; }
              table { width: 100%; border-collapse: collapse; }
              td.d { text-align: right; }
              .aviso { font-size: 10px; margin-top: 6px; }
              .otra { break-before: page; margin-top: 14px; }
              .firma { margin-top: 22px; font-size: 11px; line-height: 2; }
              @media screen {
                body { background: #e5e7eb; padding: 20px; }
                .ticket { background: #fff; margin: 0 auto; padding: 14px; box-shadow: 0 1px 4px rgba(0,0,0,.25); }
                .barra { max-width: 72mm; margin: 0 auto 16px; text-align: center; }
                button { font-size: 15px; padding: 8px 18px; cursor: pointer; }
              }
              @media print { .barra { display: none; } }
            </style></head><body>
            <div class="barra"><button onclick="window.print()">Imprimir</button></div>
            """);

        var primero = true;
        foreach (var boleto in boletos)
        {
            var remate = estado.BuscarRemate(boleto.RemateId);
            var carrera = estado.BuscarCarrera(boleto.CarreraId);

            // Dos vías por boleto: original para el cliente y copia (con firma) para el archivo.
            for (var i = 0; i < TicketsTermicos.ViasDelComprobante.Length; i++)
            {
                html.Append(primero ? "<div class=\"ticket\">" : "<div class=\"ticket otra\">");
                primero = false;
                html.Append($"<div class=\"c grande\">{E(estado.Configuracion.Hipodromo)}</div>");
                html.Append("<div class=\"c\"><b>*** COMPROBANTE DE PAGO ***</b></div>");
                html.Append($"<div class=\"c\"><b>{TicketsTermicos.ViasDelComprobante[i]}</b></div>");
                html.Append($"<div class=\"c\">{E(Reportes.Jornada(estado.Configuracion))}</div>");
                html.Append("<div class=\"linea\"></div>");
                html.Append($"<div class=\"c\">BOLETO Nro</div><div class=\"c grande\">{E(boleto.Numero)}</div>");
                html.Append("<div class=\"linea\"></div>");
                html.Append("<table>");
                html.Append($"<tr><td>Carrera</td><td class=\"d\">{carrera?.Numero}</td></tr>");
                html.Append($"<tr><td>Remate</td><td class=\"d\">{remate?.Numero}</td></tr>");
                html.Append("</table>");
                html.Append("<div class=\"linea\"></div>");
                html.Append("<div class=\"c\">CABALLO</div>");
                html.Append($"<div class=\"c caballo\">{boleto.EtiquetaCaballo}</div>");
                if (!string.IsNullOrWhiteSpace(boleto.NombreParaTicket))
                    html.Append($"<div class=\"c\">{E(boleto.NombreParaTicket)}</div>");
                html.Append("<div class=\"linea\"></div>");
                html.Append("<table>");
                if (boleto.MotivoReintegro is not null)
                    html.Append($"<tr><td colspan=\"2\">{E(boleto.MotivoReintegro)}</td></tr>");
                html.Append($"<tr><td><b>Pagado</b></td><td class=\"d grande\"><b>{Plata(boleto.ImporteACobrar ?? 0m)}</b></td></tr>");
                html.Append($"<tr><td>Fecha y hora</td><td class=\"d\">{boleto.PagadoEn?.ToLocalTime():dd/MM/yyyy HH:mm}</td></tr>");
                html.Append($"<tr><td>Cajero</td><td class=\"d\">{E(boleto.PagadoPor)}</td></tr>");
                html.Append("</table>");
                html.Append("<div class=\"linea\"></div>");
                // Firma(html, i);
                html.Append("</div>");
            }
        }
        html.Append("<script>window.addEventListener('load',()=>{setTimeout(()=>window.print(),250);});</script>");
        html.Append("</body></html>");
        return html.ToString();
    }

    private static void Firma(StringBuilder html, int via)
    {
        if (via > 0) html.Append("<div class=\"firma\">Firma: ____________________<br>Aclaración: _________________</div>");
        html.Append("<div class=\"aviso c\">Comprobante interno</div>");
    }

    private static string Pagina(EstadoGeneral estado, Remate remate, List<Boleto> boletos, bool esReimpresion = false)
    {
        var carrera = estado.BuscarCarrera(remate.CarreraId);
        var vivos = estado.BoletosDelRemate(remate.Id).Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        // Si el pozo ya se liquidó, se muestra el pozo REAL con el que se
        // calculó el pago (sin la plata de los caballos retirados); si
        // todavía está vigente, lo vendido hasta ahora.
        var pozo = remate.PozoLiquidado ?? vivos.Sum(b => b.Importe);
        var alGanador = remate.ImporteAlGanador ?? (pozo > 0 ? Dinero.Repartir(pozo, remate.Retencion).alGanador : 0m);
        var caballosDelPozo = CaballosDelPozo(vivos);

        var html = new StringBuilder();
        html.Append("""
            <!doctype html><html lang="es"><head><meta charset="utf-8">
            <title>Tickets</title>
            <style>
              @page { size: 80mm auto; margin: 4mm; }
              body { font-family: "Courier New", monospace; font-size: 12px; margin: 0; color: #000; }
              .ticket { width: 72mm; padding: 4px 0 10px; page-break-after: always; }
              .ticket:last-child { page-break-after: auto; }
              .c { text-align: center; }
              .grande { font-size: 20px; font-weight: bold; letter-spacing: 1px; }
              .caballo { font-size: 30px; font-weight: bold; }
              .linea { border-top: 1px dashed #000; margin: 5px 0; }
              table { width: 100%; border-collapse: collapse; }
              td.d { text-align: right; }
              .aviso { font-size: 10px; margin-top: 6px; }
              @media screen {
                body { background: #e5e7eb; padding: 20px; }
                .ticket { background: #fff; margin: 0 auto 16px; padding: 14px; box-shadow: 0 1px 4px rgba(0,0,0,.25); }
                .barra { max-width: 72mm; margin: 0 auto 16px; text-align: center; }
                button { font-size: 15px; padding: 8px 18px; cursor: pointer; }
              }
              @media print { .barra { display: none; } }
            </style></head><body>
            <div class="barra"><button onclick="window.print()">Imprimir</button></div>
            """);

        foreach (var boleto in boletos)
        {
            var cancelado = boleto.Estado == EstadoBoleto.Cancelado;
            html.Append("<div class=\"ticket\">");
            html.Append($"<div class=\"c grande\">{E(estado.Configuracion.Hipodromo)}</div>");
            if (esReimpresion) html.Append("<div class=\"c\"><b>** REIMPRESION **</b></div>");
            if (cancelado) html.Append("<div class=\"c\"><b>*** BOLETO ANULADO ***</b></div>");
            html.Append("<div class=\"linea\"></div>");

            html.Append($"<div class=\"c\">BOLETO Nro</div><div class=\"c grande\">{E(boleto.Numero)}</div>");
            html.Append(Code128Svg.Dibujar(boleto.Numero));
            html.Append("<div class=\"linea\"></div>");
            html.Append("<table>");
            html.Append($"<tr><td>Carrera</td><td class=\"d\">{carrera?.Numero}</td></tr>");
            html.Append($"<tr><td>Remate</td><td class=\"d\">{remate.Numero}</td></tr>");
            html.Append($"<tr><td>Fecha</td><td class=\"d\">{boleto.CreadoEn.ToLocalTime():dd/MM/yyyy HH:mm}</td></tr>");
            html.Append($"<tr><td>Jornada</td><td class=\"d\">{E(estado.Configuracion.CodigoJornada)}</td></tr>");
            html.Append($"<tr><td>Casilla</td><td class=\"d\">{E(remate.Vendedor)}</td></tr>");
            html.Append("</table>");
            html.Append("<div class=\"linea\"></div>");

            html.Append($"<div class=\"caballo\">C{boleto.EtiquetaCaballo}{(string.IsNullOrWhiteSpace(boleto.NombreParaTicket) ? "" : " - " + E(boleto.NombreParaTicket))}</div>");
            html.Append($"<div class=\"c caballo\" style=\"margin-top:1.3em\">{Plata(boleto.Importe)}</div>");
            html.Append("<div class=\"linea\"></div>");

            html.Append("<table>");
            html.Append($"<tr><td>Pozo del remate</td><td class=\"d\">{Plata(pozo)}</td></tr>");
            html.Append($"<tr><td>Retención</td><td class=\"d\">{Porcentaje(remate.Retencion)}</td></tr>");
            html.Append($"<tr><td><b>A cobrar</b></td><td class=\"d\"><b>{Plata(alGanador)}</b></td></tr>");
            html.Append("</table>");

            if (caballosDelPozo.Count > 0)
            {
                html.Append("<div class=\"linea\"></div>");
                html.Append("<div>Participan:</div>");
                html.Append($"<div>{E(string.Join(", ", caballosDelPozo))}</div>");
            }

            if (boleto.ImporteACobrar is { } aCobrar && boleto.Estado != EstadoBoleto.Vendido)
            {
                html.Append("<div class=\"linea\"></div><table>");
                html.Append($"<tr><td>Resultado</td><td class=\"d\"><b>{boleto.Estado.ToString().ToUpperInvariant()}</b></td></tr>");
                if (boleto.MotivoReintegro is not null)
                    html.Append($"<tr><td colspan=\"2\">{E(boleto.MotivoReintegro)}</td></tr>");
                html.Append($"<tr><td>A cobrar</td><td class=\"d grande\">{Plata(aCobrar)}</td></tr>");
                html.Append("</table>");
            }

            html.Append("<div class=\"linea\"></div>");
            html.Append($"<div>Vendedor: {E(boleto.Vendedor)}</div>");
            html.Append("<div class=\"aviso c\">Conserve este ticket. Es el único comprobante para cobrar.</div>");
            if (!string.IsNullOrWhiteSpace(estado.Configuracion.TextoLegal))
            {
                html.Append("<div class=\"linea\"></div>");
                html.Append($"<div class=\"aviso c\">{E(estado.Configuracion.TextoLegal)}</div>");
            }
            html.Append("</div>");
        }

        html.Append("<script>window.addEventListener('load',()=>{setTimeout(()=>window.print(),250);});</script>");
        html.Append("</body></html>");
        return html.ToString();
    }

    private static string E(string? texto) => WebUtility.HtmlEncode(texto ?? "");

    /// <summary>
    /// Lista, en orden de número, los caballos que tienen boletos vivos
    /// en este remate/pozo — no sólo el que compró este boleto en
    /// particular. Un caballo retirado ya no tiene boletos "vivos" (los
    /// suyos quedan reintegrados aparte), así que no aparece más acá.
    /// </summary>
    private static List<string> CaballosDelPozo(List<Boleto> vivos) =>
        vivos.OrderBy(b => b.NumeroCaballo).Select(b => b.EtiquetaCaballo).Distinct().ToList();
}
