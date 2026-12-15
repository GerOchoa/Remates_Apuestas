using System.Net;
using System.Text;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>Lo vendido/pagado de una carrera dentro de una caja (registradora).</summary>
public sealed record VistaCarreraDeCaja(int Carrera, int Boletos, decimal Vendido, decimal Cancelado, decimal ACobrar, decimal Pagado, decimal Pendiente);

/// <summary>
/// Rendición de una CAJA (registradora/impresora): los boletos de los
/// caballos que le tocan (1, 4, 7... caja 1; 2, 5, 8... caja 2; etc.).
/// </summary>
public sealed record VistaRendicionDeCaja(
    int Caja, string Caballos, int Boletos,
    decimal Vendido, decimal Cancelado, decimal APagarGanadores, decimal AReintegrar, decimal Pagado, decimal Pendiente,
    List<VistaCarreraDeCaja> Carreras);

/// <summary>Un boleto que todavía hay que pagar (ganador o reintegro) y cuánto cobra.</summary>
public sealed record VistaBoletoAPagar(string Numero, int Carrera, decimal Importe, bool Reintegro);

/// <summary>
/// Cálculo y formato (ticket HTML 80mm y ESC/POS) de la rendición por
/// caja y de la lista de boletos "a pagar". Se calcula una sola vez y
/// los dos formatos arman sus renglones desde la misma lista.
/// </summary>
public static class ReportesDeCaja
{
    private static string Plata(decimal valor) => Servidor.Plata.Pesos(valor);
    private static string E(string? texto) => WebUtility.HtmlEncode(texto ?? "");

    // ------------------------------------------------------------------
    // Rendición por caja
    // ------------------------------------------------------------------

    /// <summary>
    /// Una rendición por caja. Con <paramref name="caja"/> = null salen las
    /// cajas que tuvieron boletos; con una caja explícita sale esa aunque
    /// no haya vendido nada. <paramref name="carreraId"/> limita a una carrera.
    /// </summary>
    public static List<VistaRendicionDeCaja> RendicionPorCaja(EstadoGeneral estado, int? caja = null, long? carreraId = null)
    {
        if (caja is { } c)
            ErrorDeNegocio.SiNo(c >= 1 && c <= ImpresionPorCaja.CantidadDeCajas, $"La caja debe ser de 1 a {ImpresionPorCaja.CantidadDeCajas}.");
        if (carreraId is { } cid) _ = estado.BuscarCarrera(cid) ?? throw new ErrorDeNegocio("No existe esa carrera.");

        var boletos = estado.Boletos.Where(b => carreraId is null || b.CarreraId == carreraId).ToList();
        var carreras = estado.Carreras.Where(x => carreraId is null || x.Id == carreraId).OrderBy(x => x.Numero).ToList();

        var cajas = caja is { } uno
            ? new List<int> { uno }
            : boletos.Select(b => ImpresionPorCaja.CajaDelCaballo(b.NumeroCaballo)).Distinct().OrderBy(x => x).ToList();

        return cajas.Select(n => RendicionDeUnaCaja(estado, n, boletos, carreras)).ToList();
    }

    private static VistaRendicionDeCaja RendicionDeUnaCaja(EstadoGeneral estado, int caja, List<Boleto> todos, List<Carrera> carreras)
    {
        var propios = todos.Where(b => ImpresionPorCaja.CajaDelCaballo(b.NumeroCaballo) == caja).ToList();
        var vivos = propios.Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        var aCobrar = vivos.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro or EstadoBoleto.Pagado).ToList();

        var numeros = carreras.SelectMany(x => x.Caballos.Select(h => h.Numero))
            .Concat(propios.Select(b => b.NumeroCaballo))
            .Where(n => ImpresionPorCaja.CajaDelCaballo(n) == caja)
            .Distinct().OrderBy(n => n).ToList();

        var porCarrera = new List<VistaCarreraDeCaja>();
        foreach (var grupo in propios.GroupBy(b => b.CarreraId))
        {
            var numeroCarrera = estado.BuscarCarrera(grupo.Key)?.Numero ?? 0;
            var v = grupo.Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
            porCarrera.Add(new VistaCarreraDeCaja(
                numeroCarrera, v.Count, v.Sum(b => b.Importe),
                grupo.Where(b => b.Estado == EstadoBoleto.Cancelado).Sum(b => b.Importe),
                v.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro or EstadoBoleto.Pagado).Sum(b => b.ImporteACobrar ?? 0m),
                v.Where(b => b.Estado == EstadoBoleto.Pagado).Sum(b => b.ImporteACobrar ?? 0m),
                v.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro).Sum(b => b.ImporteACobrar ?? 0m)));
        }
        porCarrera = porCarrera.OrderBy(x => x.Carrera).ToList();

        return new VistaRendicionDeCaja(
            caja, string.Join(", ", numeros), vivos.Count,
            vivos.Sum(b => b.Importe),
            propios.Where(b => b.Estado == EstadoBoleto.Cancelado).Sum(b => b.Importe),
            aCobrar.Where(b => b.MotivoReintegro is null).Sum(b => b.ImporteACobrar ?? 0m),
            aCobrar.Where(b => b.MotivoReintegro is not null).Sum(b => b.ImporteACobrar ?? 0m),
            vivos.Where(b => b.Estado == EstadoBoleto.Pagado).Sum(b => b.ImporteACobrar ?? 0m),
            vivos.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro).Sum(b => b.ImporteACobrar ?? 0m),
            porCarrera);
    }

    private sealed record Renglon(string Izquierda, string Derecha = "", bool Negrita = false, bool Separador = false, bool Texto = false);

    /// <summary>Renglones de la rendición de una caja (mismos para HTML y ESC/POS).</summary>
    private static List<Renglon> Renglones(VistaRendicionDeCaja r)
    {
        var l = new List<Renglon> { new($"CAJA {r.Caja}", Negrita: true) };
        if (r.Caballos.Length > 0) l.Add(new("Caballos: " + r.Caballos, Texto: true));
        l.Add(new("", Separador: true));
        foreach (var c in r.Carreras)
            l.Add(new($"C{c.Carrera} ({c.Boletos} bol.)", Plata(c.Vendido)));
        if (r.Carreras.Count > 0) l.Add(new("", Separador: true));
        l.Add(new("Vendido", Plata(r.Vendido), Negrita: true));
        if (r.Cancelado > 0) l.Add(new("Cancelado", Plata(r.Cancelado)));
        l.Add(new("A pagar ganadores", Plata(r.APagarGanadores)));
        l.Add(new("A reintegrar", Plata(r.AReintegrar)));
        l.Add(new("Pagado", Plata(r.Pagado)));
        l.Add(new("Pendiente", Plata(r.Pendiente), Negrita: true));
        l.Add(new("Boletos", r.Boletos.ToString()));
        return l;
    }

    private static List<Renglon> RenglonesDeTotal(List<VistaRendicionDeCaja> cajas) => new()
    {
        new("TOTAL " + string.Join("+", cajas.Select(c => c.Caja)), Negrita: true),
        new("", Separador: true),
        new("Vendido", Plata(cajas.Sum(c => c.Vendido)), Negrita: true),
        new("Pagado", Plata(cajas.Sum(c => c.Pagado))),
        new("Pendiente", Plata(cajas.Sum(c => c.Pendiente)), Negrita: true),
        new("Boletos", cajas.Sum(c => c.Boletos).ToString()),
    };

    private static string Alcance(EstadoGeneral estado, long? carreraId) =>
        carreraId is { } id ? "Carrera " + (estado.BuscarCarrera(id)?.Numero ?? 0) : "Toda la jornada";

    public static string RendicionPorCajaTicket(EstadoGeneral estado, int? caja = null, long? carreraId = null)
    {
        var cajas = RendicionPorCaja(estado, caja, carreraId);
        var html = new StringBuilder();
        InicioHtml(html, "Rendición por caja");
        if (cajas.Count == 0)
        {
            html.Append("<div class=\"ticket\">");
            CabeceraHtml(html, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            html.Append("<div>Sin ventas todavía.</div></div>");
        }
        for (var i = 0; i < cajas.Count; i++)
        {
            html.Append(i == 0 ? "<div class=\"ticket\">" : "<div class=\"ticket otra\">");
            CabeceraHtml(html, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            RenglonesHtml(html, Renglones(cajas[i]));
            html.Append($"<div class=\"c\">Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</div></div>");
        }
        if (cajas.Count > 1)
        {
            html.Append("<div class=\"ticket otra\">");
            CabeceraHtml(html, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            RenglonesHtml(html, RenglonesDeTotal(cajas));
            html.Append($"<div class=\"c\">Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</div></div>");
        }
        html.Append("</body></html>");
        return html.ToString();
    }

    public static byte[] RendicionPorCajaTermico(EstadoGeneral estado, int columnas, int? caja = null, long? carreraId = null)
    {
        var cajas = RendicionPorCaja(estado, caja, carreraId);
        var t = new EscPos(columnas);
        if (cajas.Count == 0)
        {
            CabeceraTermica(t, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            t.Linea("Sin ventas todavia.");
            t.Corte();
        }
        foreach (var c in cajas)
        {
            CabeceraTermica(t, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            RenglonesTermicos(t, Renglones(c));
            t.Separador();
            t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
            t.Corte();
        }
        if (cajas.Count > 1)
        {
            CabeceraTermica(t, estado, "RENDICION POR CAJA", Alcance(estado, carreraId));
            RenglonesTermicos(t, RenglonesDeTotal(cajas));
            t.Separador();
            t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
            t.Corte();
        }
        return t.ABytes();
    }

    // ------------------------------------------------------------------
    // Boletos a pagar
    // ------------------------------------------------------------------

    /// <summary>
    /// Los boletos ganadores o de reintegro que todavía no se pagaron,
    /// por carrera y número de boleto — de una carrera o de toda la jornada.
    /// </summary>
    public static List<VistaBoletoAPagar> BoletosAPagar(EstadoGeneral estado, long? carreraId = null)
    {
        if (carreraId is { } cid) _ = estado.BuscarCarrera(cid) ?? throw new ErrorDeNegocio("No existe esa carrera.");
        return estado.Boletos
            .Where(b => (carreraId is null || b.CarreraId == carreraId) && b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro)
            .Select(b => new VistaBoletoAPagar(b.Numero, estado.BuscarCarrera(b.CarreraId)?.Numero ?? 0, b.ImporteACobrar ?? 0m, b.MotivoReintegro is not null || b.Estado == EstadoBoleto.Reintegro))
            .OrderBy(b => b.Carrera).ThenBy(b => b.Numero, StringComparer.Ordinal)
            .ToList();
    }

    public static string BoletosAPagarTicket(EstadoGeneral estado, long? carreraId = null)
    {
        var lista = BoletosAPagar(estado, carreraId);
        var html = new StringBuilder();
        InicioHtml(html, "Boletos a pagar");
        html.Append("<div class=\"ticket\">");
        CabeceraHtml(html, estado, "BOLETOS A PAGAR", Alcance(estado, carreraId));
        if (lista.Count == 0) html.Append("<div>No hay boletos a pagar.</div>");

        foreach (var grupo in lista.GroupBy(b => b.Carrera))
        {
            html.Append($"<div class=\"fila\"><span><b>Carrera {grupo.Key}</b></span><span></span></div>");
            foreach (var b in grupo)
                html.Append($"<div class=\"fila\"><span>Boleto N° {E(b.Numero)}{(b.Reintegro ? " R" : "")}</span><span>{Plata(b.Importe)}</span></div>");
            if (carreraId is null)
                html.Append($"<div class=\"fila\"><span>Subtotal C{grupo.Key} ({grupo.Count()})</span><span>{Plata(grupo.Sum(b => b.Importe))}</span></div><div class=\"linea\"></div>");
        }
        if (lista.Count > 0)
        {
            if (carreraId is not null) html.Append("<div class=\"linea\"></div>");
            html.Append($"<div class=\"fila total\"><span>TOTAL ({lista.Count} boletos)</span><span>{Plata(lista.Sum(b => b.Importe))}</span></div>");
            if (lista.Any(b => b.Reintegro)) html.Append("<div>R = reintegro</div>");
        }
        html.Append("<div class=\"linea\"></div>");
        html.Append($"<div class=\"c\">Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}</div></div></body></html>");
        return html.ToString();
    }

    public static byte[] BoletosAPagarTermico(EstadoGeneral estado, int columnas, long? carreraId = null)
    {
        var lista = BoletosAPagar(estado, carreraId);
        var t = new EscPos(columnas);
        CabeceraTermica(t, estado, "BOLETOS A PAGAR", Alcance(estado, carreraId));
        if (lista.Count == 0) t.Linea("No hay boletos a pagar.");

        foreach (var grupo in lista.GroupBy(b => b.Carrera))
        {
            t.Negrita(true).Linea($"Carrera {grupo.Key}").Negrita(false);
            foreach (var b in grupo)
                t.Dos($"Boleto Nro {b.Numero}{(b.Reintegro ? " R" : "")}", Plata(b.Importe));
            if (carreraId is null)
            {
                t.Dos($"Subtotal C{grupo.Key} ({grupo.Count()})", Plata(grupo.Sum(b => b.Importe)));
                t.Separador();
            }
        }
        if (lista.Count > 0)
        {
            if (carreraId is not null) t.Separador();
            t.Negrita(true).Dos($"TOTAL ({lista.Count} boletos)", Plata(lista.Sum(b => b.Importe))).Negrita(false);
            if (lista.Any(b => b.Reintegro)) t.Linea("R = reintegro");
        }
        t.Separador();
        t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
        t.Corte();
        return t.ABytes();
    }

    // ------------------------------------------------------------------
    // Piezas comunes
    // ------------------------------------------------------------------

    private static void InicioHtml(StringBuilder html, string titulo)
    {
        html.Append($$"""
            <!doctype html><html lang="es"><head><meta charset="utf-8"><title>{{titulo}}</title>
            <style>
              @page { size: 80mm auto; margin: 4mm; }
              body { font-family: "Courier New", monospace; font-size: 12px; margin: 0; color: #000; }
              .ticket { width: 72mm; padding: 4px 0 10px; }
              .otra { break-before: page; margin-top: 14px; }
              .c { text-align: center; }
              .grande { font-size: 16px; font-weight: bold; }
              .linea { border-top: 1px dashed #000; margin: 5px 0; }
              .fila { display: flex; justify-content: space-between; gap: 6px; }
              .fila span:last-child { text-align: right; white-space: nowrap; }
              .total { font-size: 15px; font-weight: bold; }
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
    }

    private static void CabeceraHtml(StringBuilder html, EstadoGeneral estado, string titulo, string alcance)
    {
        html.Append($"<div class=\"c grande\">{E(estado.Configuracion.Hipodromo)}</div>");
        html.Append($"<div class=\"c\"><b>{titulo}</b></div>");
        html.Append($"<div class=\"c\">{E(Reportes.Jornada(estado.Configuracion))} - {estado.Configuracion.Fecha:dd/MM/yyyy}</div>");
        html.Append($"<div class=\"c\"><b>{E(alcance)}</b></div>");
        html.Append("<div class=\"linea\"></div>");
    }

    private static void RenglonesHtml(StringBuilder html, List<Renglon> renglones)
    {
        foreach (var r in renglones)
        {
            if (r.Separador) html.Append("<div class=\"linea\"></div>");
            else if (r.Texto) html.Append($"<div>{E(r.Izquierda)}</div>");
            else
            {
                var i = r.Negrita ? $"<b>{E(r.Izquierda)}</b>" : E(r.Izquierda);
                var d = r.Negrita && r.Derecha.Length > 0 ? $"<b>{E(r.Derecha)}</b>" : E(r.Derecha);
                html.Append($"<div class=\"fila\"><span>{i}</span><span>{d}</span></div>");
            }
        }
        html.Append("<div class=\"linea\"></div>");
    }

    private static void CabeceraTermica(EscPos t, EstadoGeneral estado, string titulo, string alcance)
    {
        t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false);
        t.Linea(titulo);
        t.Linea(Reportes.Jornada(estado.Configuracion)).Linea($"{estado.Configuracion.Fecha:dd/MM/yyyy}");
        t.Linea(alcance).Negrita(false);
        t.Separador();
        t.Centrado(false);
    }

    private static void RenglonesTermicos(EscPos t, List<Renglon> renglones)
    {
        foreach (var r in renglones)
        {
            if (r.Separador) t.Separador();
            else if (r.Texto) t.Parrafo(r.Izquierda);
            else t.Negrita(r.Negrita).Dos(r.Izquierda, r.Derecha).Negrita(false);
        }
    }
}
