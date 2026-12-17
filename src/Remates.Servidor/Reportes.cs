using System.Net;
using System.Text;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Reportes imprimibles: de una reunión (jornada) completa o de una
/// carrera puntual. Sirven tanto para la jornada actual como para
/// cualquiera archivada — el llamador decide qué <see cref="EstadoGeneral"/>
/// pasar (el estado en vivo, o uno leído de un respaldo viejo con
/// <c>AlmacenDeDatos.LeerRespaldoAsync</c>). Página A4 normal (no ticket
/// de 80mm), pensada para imprimir o guardar como PDF desde el navegador.
///
/// El de la reunión (<see cref="DeReunion"/>) es de totales por carrera,
/// para tener un resumen de toda la jornada y respaldarlo/imprimirlo en
/// A4. El de una carrera puntual (<see cref="DeCarrera"/> y su versión en
/// formato ticket, <see cref="DeCarreraTicket"/>) sí trae el detalle de
/// caballos, remates y boletos de esa carrera — para eso está pensado:
/// revisar/auditar una carrera en particular. El que sale por la
/// impresora térmica (<see cref="ReportesTermicos.DeCarrera"/>) es
/// aparte y sólo trae los totales (carrera | pozo | comisión | a pagar),
/// porque ahí el papel es corto y no da para el detalle.
/// </summary>
public static class Reportes
{
    private static string Plata(decimal valor) => Servidor.Plata.Pesos(valor);
    private static string E(string? texto) => WebUtility.HtmlEncode(texto ?? "");

    public static string DeReunion(EstadoGeneral estado)
    {
        var carreras = Vistas.Carreras(estado);
        var caja = Vistas.ResumenDeCaja(estado);

        var html = new StringBuilder();
        Encabezado(html, estado, "Reporte de la reunión");

        TablaDeCarreras(html, estado, carreras, mostrarTotalJornada: true);
        // Cada carrera puede tener su propio % de rematador (si no, usa el
        // global): el total de la jornada suma lo de cada una por separado.
        var rematadorTotal = carreras.Sum(c =>
            Math.Round(c.PozoVendido * (c.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador), 2, MidpointRounding.AwayFromZero));
        ResumenDeCaja(html, caja, carreras.Sum(c => c.Comision), estado.Configuracion.PorcentajeRematador, rematadorTotal);
        Pie(html);
        return html.ToString();
    }

    public static string DeCarrera(EstadoGeneral estado, long carreraId)
    {
        var carrera = Vistas.Carrera(estado, carreraId);
        var remates = Vistas.Remates(estado, carreraId);
        var boletos = estado.Boletos.Where(b => b.CarreraId == carreraId).OrderBy(b => b.Numero).Select(Vistas.Boleto).ToList();

        var html = new StringBuilder();
        var titulo = "Reporte de la carrera " + carrera.Numero + (string.IsNullOrWhiteSpace(carrera.Nombre) ? "" : " — " + carrera.Nombre);
        Encabezado(html, estado, titulo);

        TablaDeCaballos(html, carrera);
        TablaDeRemates(html, remates);
        TablaDeBoletos(html, boletos);
        CierreDeCarrera(html, Vistas.ResumenDeCarrera(estado, carreraId));
        Pie(html);
        return html.ToString();
    }

    /// <summary>
    /// El total de la carrera sola (pozo, comisión, a pagar) en formato
    /// de ticket angosto (80mm) en vez de página A4 — para imprimirla
    /// por el navegador en una impresora de recibo, como ya se hace con
    /// los boletos (<see cref="Tickets"/>). A propósito NO trae el
    /// detalle por remate ni el boleto ganador de cada uno (para eso
    /// está <see cref="DeCarrera"/>, la versión A4): lo que se manda a
    /// imprimir en ticket es nomás el total, igual que por la térmica
    /// (<see cref="ReportesTermicos.DeCarrera"/>).
    /// </summary>
    public static string DeCarreraTicket(EstadoGeneral estado, long carreraId)
    {
        var carrera = Vistas.Carrera(estado, carreraId);

        var html = new StringBuilder();
        html.Append("""
            <!doctype html><html lang="es"><head><meta charset="utf-8">
            <style>
              @page { size: 80mm auto; margin: 4mm; }
              body { font-family: "Courier New", monospace; font-size: 12px; margin: 0; color: #000; }
              .ticket { width: 72mm; padding: 4px 0 10px; }
              .c { text-align: center; }
              .grande { font-size: 16px; font-weight: bold; }
              .linea { border-top: 1px dashed #000; margin: 5px 0; }
              .fila { display: flex; justify-content: space-between; gap: 6px; }
              .fila span:last-child { text-align: right; white-space: nowrap; }
              @media screen {
                body { background: #e5e7eb; padding: 20px; }
                .ticket { background: #fff; margin: 0 auto; padding: 14px; box-shadow: 0 1px 4px rgba(0,0,0,.25); }
                .barra { max-width: 72mm; margin: 0 auto 16px; text-align: center; }
                button { font-size: 15px; padding: 8px 18px; cursor: pointer; }
              }
              @media print { .barra { display: none; } }
            </style></head><body>
            <div class="barra"><button onclick="window.print()">Imprimir</button></div>
            <div class="ticket">
            """);

        html.Append($"<title>Reporte carrera {carrera.Numero}</title>");
        html.Append($"<div class=\"c grande\">{E(estado.Configuracion.Hipodromo)}</div>");
        var titulo = "REPORTE CARRERA " + carrera.Numero + (string.IsNullOrWhiteSpace(carrera.Nombre) ? "" : " - " + carrera.Nombre) + (carrera.Anulada ? " - ANULADA" : "");
        html.Append($"<div class=\"c\">{E(titulo)}</div>");
        html.Append($"<div class=\"c\">{E(Jornada(estado.Configuracion))} - {estado.Configuracion.Fecha:dd/MM/yyyy}</div>");
        html.Append("<div class=\"linea\"></div>");

        var resumen = Vistas.ResumenDeCarrera(estado, carreraId);

        // Remates (pozos) de la carrera: número | caballos | importe | a pagar al apostador.
        html.Append("<div class=\"fila\"><span><b>Remate | Cab.</b></span><span><b>Importe | A pagar</b></span></div>");
        foreach (var f in resumen.Remates)
            html.Append($"<div class=\"fila\"><span>{f.Numero} | {f.Caballos}</span><span>{Servidor.Plata.ConSeparadores(f.Importe, 0)} | {Servidor.Plata.ConSeparadores(f.APagar, 0)}</span></div>");
        if (resumen.Remates.Count == 0) html.Append("<div>Sin remates.</div>");
        html.Append("<div class=\"linea\"></div>");

        // Cierre de la carrera.
        html.Append($"<div class=\"fila\"><span>Remates (tickets)</span><span>{resumen.TotalRemates}</span></div>");
        html.Append($"<div class=\"fila\"><span>Importe bruto</span><span>{Plata(resumen.Bruto)}</span></div>");
        html.Append($"<div class=\"fila\"><span>Neto apostadores</span><span>{Plata(resumen.Neto)}</span></div>");
        html.Append($"<div class=\"fila\"><span>Utilidad</span><span>{Plata(resumen.Utilidad)}</span></div>");
        html.Append($"<div class=\"fila\"><span>Rematador</span><span>{Plata(resumen.Rematador)}</span></div>");
        html.Append($"<div class=\"fila\"><span><b>Saldo hipódromo</b></span><span><b>{Plata(resumen.SaldoHipodromo)}</b></span></div>");
        html.Append("<div class=\"linea\"></div>");

        html.Append($"<div class=\"c\">Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</div>");
        html.Append("</div></body></html>");
        return html.ToString();
    }

    /// <summary>
    /// Reporte de UN pozo (remate) en formato ticket de 80mm: carrera,
    /// remate, total de competidores y, por cada uno, número - nombre con
    /// su importe, descuento (retención) y neto a pagar; más los totales
    /// y la cantidad de boletos a pagar.
    /// </summary>
    public static string DePozoTicket(EstadoGeneral estado, long remateId) => PozosTicket(estado, new List<long> { remateId });

    /// <summary>Un reporte por cada pozo de la carrera (cada uno en su ticket).</summary>
    public static string DePozosDeCarreraTicket(EstadoGeneral estado, long carreraId)
    {
        var ids = Vistas.IdsDeRematesVivos(estado, carreraId);
        ErrorDeNegocio.SiNo(ids.Count > 0, "Esa carrera todavía no tiene remates.");
        return PozosTicket(estado, ids);
    }

    private static string PozosTicket(EstadoGeneral estado, List<long> remateIds)
    {
        var html = new StringBuilder();
        html.Append("""
            <!doctype html><html lang="es"><head><meta charset="utf-8"><title>Reporte por pozo</title>
            <style>
              @page { size: 80mm auto; margin: 4mm; }
              body { font-family: "Courier New", monospace; font-size: 12px; margin: 0; color: #000; }
              .ticket { width: 72mm; padding: 4px 0 10px; page-break-after: always; }
              .ticket:last-child { page-break-after: auto; }
              .c { text-align: center; }
              .grande { font-size: 16px; font-weight: bold; }
              .linea { border-top: 1px dashed #000; margin: 5px 0; }
              .fila { display: flex; justify-content: space-between; gap: 6px; }
              .fila span:last-child { text-align: right; white-space: nowrap; }
              .chico { font-size: 10px; }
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

        foreach (var id in remateIds)
        {
            var p = Vistas.ResumenDePozo(estado, id);
            html.Append("<div class=\"ticket\">");
            html.Append($"<div class=\"c grande\">{E(estado.Configuracion.Hipodromo)}</div>");
            html.Append("<div class=\"c\">REPORTE POR POZO</div>");
            html.Append($"<div class=\"c\">{E(Jornada(estado.Configuracion))} - {estado.Configuracion.Fecha:dd/MM/yyyy}</div>");
            html.Append("<div class=\"linea\"></div>");
            html.Append($"<div class=\"fila\"><span><b>Carrera {p.NumeroCarrera}</b></span><span><b>Remate {p.NumeroRemate}</b></span></div>");
            html.Append($"<div>Total competidores: {p.Competidores.Count}</div>");
            html.Append("<div class=\"linea\"></div>");

            // Una línea por caballo: "C N - Nombre ........ importe".
            foreach (var c in p.Competidores)
                html.Append($"<div class=\"fila\"><span>C {c.Etiqueta}{(string.IsNullOrWhiteSpace(c.Nombre) ? "" : " - " + E(c.Nombre))}</span><span>{Plata(c.Importe)}</span></div>");

            // Abajo de todo: el total, el descuento (% y valor) y el neto a pagar.
            html.Append("<div class=\"linea\"></div>");
            html.Append($"<div class=\"fila\"><span>Total</span><span>{Plata(p.Pozo)}</span></div>");
            html.Append($"<div class=\"fila\"><span>Descuento {Servidor.Plata.Porcentaje(p.Retencion)}</span><span>{Plata(p.Descuento)}</span></div>");
            html.Append($"<div class=\"fila\"><span><b>Neto a pagar</b></span><span><b>{Plata(p.Neto)}</b></span></div>");
            html.Append("<div class=\"linea\"></div>");
            html.Append($"<div class=\"c chico\">Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</div>");
            html.Append("</div>");
        }

        html.Append("</body></html>");
        return html.ToString();
    }

    /// <summary>Cierre de la carrera (A4): remates, bruto, neto, utilidad, rematador y saldo del hipódromo.</summary>
    /// <summary>"Jornada 001": va en la cabecera de los tickets y reportes (la casilla ya no es una sola: ver Pizarra).</summary>
    internal static string Jornada(Configuracion c) => $"Jornada {c.CodigoJornada}";

    private static void CierreDeCarrera(StringBuilder html, VistaResumenDeCarrera c)
    {
        html.Append("<h3>Cierre de la carrera</h3><table class=\"t\"><tbody>");
        html.Append($"<tr><td>Remates (tickets)</td><td class=\"d\">{c.TotalRemates}</td></tr>");
        html.Append($"<tr><td>Importe bruto</td><td class=\"d\">{Plata(c.Bruto)}</td></tr>");
        html.Append($"<tr><td>Neto apostadores</td><td class=\"d\">{Plata(c.Neto)}</td></tr>");
        html.Append($"<tr><td>Utilidad</td><td class=\"d\">{Plata(c.Utilidad)}</td></tr>");
        html.Append($"<tr><td>Rematador</td><td class=\"d\">{Plata(c.Rematador)}</td></tr>");
        html.Append($"<tr><td><b>Saldo hipódromo</b></td><td class=\"d\"><b>{Plata(c.SaldoHipodromo)}</b></td></tr>");
        html.Append("</tbody></table>");
    }

    private static void TablaDeCaballos(StringBuilder html, VistaCarrera carrera)
    {
        html.Append("<h3>Caballos</h3><table class=\"t\"><thead><tr>");
        html.Append("<th>Caballo</th><th class=\"d\">Puesto / estado</th><th class=\"d\">Jugado</th>");
        html.Append("</tr></thead><tbody>");

        foreach (var c in carrera.Caballos)
        {
            var puesto = carrera.Puestos.IndexOf(c.Numero);
            var empatado = puesto >= 0 && puesto < carrera.EmpateEnPrimero;
            html.Append("<tr>");
            html.Append($"<td>{c.Numero} {E(c.Nombre)}</td>");
            html.Append($"<td class=\"d\">{E(empatado ? "Puesto 1 (empate)" : puesto >= 0 ? "Puesto " + (puesto + 1) : c.Estado)}</td>");
            html.Append($"<td class=\"d\">{Plata(c.Jugado)}</td>");
            html.Append("</tr>");
        }
        if (carrera.Caballos.Count == 0) html.Append("<tr><td colspan=\"3\">Sin caballos.</td></tr>");

        html.Append("</tbody></table>");
    }

    private static void TablaDeRemates(StringBuilder html, List<VistaRemate> remates)
    {
        html.Append("<h3>Remates</h3><table class=\"t\"><thead><tr>");
        html.Append("<th>Remate</th><th>Estado</th><th class=\"d\">Pozo</th><th class=\"d\">Comisión</th><th class=\"d\">Al ganador</th><th>Boleto ganador</th>");
        html.Append("</tr></thead><tbody>");

        foreach (var r in remates)
        {
            html.Append("<tr>");
            html.Append($"<td>{r.Numero}</td><td>{E(r.Estado)}</td>");
            html.Append($"<td class=\"d\">{Plata(r.Pozo)}</td><td class=\"d\">{Plata(r.Comision)}</td><td class=\"d\">{Plata(r.AlGanador)}</td>");
            html.Append($"<td>{E(r.BoletoGanador ?? "")}</td>");
            html.Append("</tr>");
        }
        if (remates.Count == 0) html.Append("<tr><td colspan=\"6\">Sin remates.</td></tr>");

        html.Append("</tbody></table>");
    }

    private static void TablaDeBoletos(StringBuilder html, List<VistaBoleto> boletos)
    {
        html.Append("<h3>Boletos</h3><table class=\"t\"><thead><tr>");
        html.Append("<th>Boleto</th><th class=\"d\">Caballo</th><th class=\"d\">Importe</th><th>Estado</th><th class=\"d\">A cobrar</th>");
        html.Append("</tr></thead><tbody>");

        foreach (var b in boletos)
        {
            html.Append("<tr>");
            html.Append($"<td>{E(b.Numero)}</td><td class=\"d\">{b.EtiquetaCaballo}</td><td class=\"d\">{Plata(b.Importe)}</td><td>{E(b.Estado)}</td>");
            html.Append($"<td class=\"d\">{(b.ImporteACobrar is { } ac ? Plata(ac) : "")}</td>");
            html.Append("</tr>");
        }
        if (boletos.Count == 0) html.Append("<tr><td colspan=\"5\">Sin boletos.</td></tr>");

        html.Append("</tbody></table>");
    }

    /// <summary>
    /// Tabla de totales por carrera: carrera | pozo | comisión | a pagar.
    /// Con <paramref name="mostrarTotalJornada"/> agrega al final una
    /// fila con el total sumado de todas las carreras de la lista (la
    /// jornada entera, viva o archivada — el llamador ya filtró qué
    /// estado pasar).
    /// </summary>
    private static void TablaDeCarreras(StringBuilder html, EstadoGeneral estado, List<VistaCarrera> carreras, bool mostrarTotalJornada)
    {
        html.Append("<h3>Carreras</h3><table class=\"t\"><thead><tr>");
        html.Append($"<th>Carrera</th><th>Sport</th><th class=\"d\">Pozo</th><th class=\"d\">Comisión</th><th class=\"d\">Rematador</th><th class=\"d\">Saldo hipódromo</th><th class=\"d\">Apostador</th>");
        html.Append("</tr></thead><tbody>");

        foreach (var c in carreras)
        {
            html.Append("<tr>");
            html.Append($"<td>{c.Numero}{(string.IsNullOrWhiteSpace(c.Nombre) ? "" : " — " + E(c.Nombre))}</td>");
            html.Append($"<td>{E(OrdenDeLlegada(c))}</td>");
            html.Append($"<td class=\"d\">{Plata(c.PozoVendido)}</td>");
            html.Append($"<td class=\"d\">{Plata(c.Comision)}</td>");
            var rematadorC = Math.Round(c.PozoVendido * (c.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador), 2, MidpointRounding.AwayFromZero);
            html.Append($"<td class=\"d\">{Plata(rematadorC)}</td>");
            html.Append($"<td class=\"d\">{Plata(c.Comision - rematadorC)}</td>");
            html.Append($"<td class=\"d\">{Plata(c.Apostador)}</td>");
            html.Append("</tr>");
        }

        if (carreras.Count == 0)
        {
            html.Append("<tr><td colspan=\"7\">Sin carreras cargadas.</td></tr>");
        }
        else if (mostrarTotalJornada)
        {
            html.Append("<tr>");
            html.Append("<td><b>Total jornada</b></td>");
            html.Append("<td></td>");
            html.Append($"<td class=\"d\"><b>{Plata(carreras.Sum(c => c.PozoVendido))}</b></td>");
            var rematadorTotal = carreras.Sum(c =>
                Math.Round(c.PozoVendido * (c.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador), 2, MidpointRounding.AwayFromZero));
            html.Append($"<td class=\"d\"><b>{Plata(carreras.Sum(c => c.Comision))}</b></td>");
            html.Append($"<td class=\"d\"><b>{Plata(rematadorTotal)}</b></td>");
            html.Append($"<td class=\"d\"><b>{Plata(carreras.Sum(c => c.Comision) - rematadorTotal)}</b></td>");
            html.Append($"<td class=\"d\"><b>{Plata(carreras.Sum(c => c.Apostador))}</b></td>");
            html.Append("</tr>");
        }

        html.Append("</tbody></table>");
    }

    /// <summary>
    /// Orden de llegada de una carrera para la columna "Sport" del
    /// reporte de jornada: sólo números de caballo separados por guión
    /// (ej. "1-2-3"), sin nombres — para que de un vistazo, al imprimir
    /// toda la reunión, se sepa cómo llegó cada carrera. Vacío si todavía
    /// no se cargó el sport.
    /// </summary>
    private static string OrdenDeLlegada(VistaCarrera carrera) =>
        carrera.Anulada ? "ANULADA" : carrera.Puestos.Count == 0 ? "" : Sport.Texto(carrera.Puestos, carrera.EmpateEnPrimero);

    private static void Encabezado(StringBuilder html, EstadoGeneral estado, string titulo)
    {
        html.Append("""
            <!doctype html><html lang="es"><head><meta charset="utf-8">
            <style>
              @page { size: A4; margin: 14mm; }
              body { font-family: Arial, Helvetica, sans-serif; font-size: 13px; color: #111; margin: 0; }
              h1 { font-size: 19px; margin: 0 0 2px; }
              h2 { font-size: 13px; font-weight: normal; color: #555; margin: 0 0 14px; }
              h3 { font-size: 14px; margin: 22px 0 6px; }
              table.t { width: 100%; border-collapse: collapse; margin-bottom: 10px; }
              table.t th, table.t td { border: 1px solid #ccc; padding: 4px 7px; text-align: left; }
              table.t th { background: #f0f0f0; }
              td.d, th.d { text-align: right; }
              .barra { margin-bottom: 16px; }
              @media print { .barra { display: none; } }
              button { font-size: 14px; padding: 7px 16px; cursor: pointer; }
            </style></head><body>
            <div class="barra"><button onclick="window.print()">Imprimir</button></div>
            """);
        html.Append($"<title>{E(titulo)}</title>");
        html.Append($"<h1>{E(estado.Configuracion.Hipodromo)}</h1>");
        html.Append($"<h2>{E(titulo)} — {E(Jornada(estado.Configuracion).ToLowerInvariant())} · " +
                     $"{estado.Configuracion.Fecha:dd/MM/yyyy} · generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</h2>");
    }

    private static void ResumenDeCaja(StringBuilder html, VistaResumenDeCaja caja, decimal comision, decimal pctRematador, decimal rematador)
    {
        html.Append("<h3>Resumen de caja</h3><table class=\"t\"><tbody>");
        html.Append($"<tr><td>Vendido (pozos)</td><td class=\"d\">{Plata(caja.Vendido)}</td></tr>");
        html.Append($"<tr><td>Comisión del hipódromo</td><td class=\"d\">{Plata(comision)}</td></tr>");
        html.Append($"<tr><td>Rematador</td><td class=\"d\">{Plata(rematador)}</td></tr>");
        html.Append($"<tr><td><b>Saldo hipódromo</b></td><td class=\"d\"><b>{Plata(comision - rematador)}</b></td></tr>");
        html.Append($"<tr><td>A pagar a ganadores</td><td class=\"d\">{Plata(caja.APagarGanadores)}</td></tr>");
        html.Append($"<tr><td>A reintegrar</td><td class=\"d\">{Plata(caja.AReintegrar)}</td></tr>");
        html.Append($"<tr><td>Ya pagado en ventanilla</td><td class=\"d\">{Plata(caja.Pagado)}</td></tr>");
        html.Append($"<tr><td><b>Pendiente de pago</b></td><td class=\"d\"><b>{Plata(caja.PendienteDePago)}</b></td></tr>");
        html.Append($"<tr><td>Anulado</td><td class=\"d\">{Plata(caja.Cancelado)}</td></tr>");
        html.Append($"<tr><td>Boletos / remates / carreras</td><td class=\"d\">{caja.Boletos} / {caja.Remates} / {caja.Carreras}</td></tr>");
        html.Append("</tbody></table>");
    }

    private static void Pie(StringBuilder html) => html.Append("</body></html>");
}
