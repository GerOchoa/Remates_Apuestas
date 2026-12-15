using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Rendición por caja, ticket de boletos a pagar y comprobante de pago por duplicado.</summary>
public static class TestsDeCajaYAPagar
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static string Texto(byte[] b) => System.Text.Encoding.ASCII.GetString(b);

    private static int Veces(string texto, string buscado)
    {
        var n = 0; var i = 0;
        while ((i = texto.IndexOf(buscado, i, StringComparison.Ordinal)) >= 0) { n++; i += buscado.Length; }
        return n;
    }

    private static Carrera NuevaCarrera(EstadoGeneral e, int numero, int caballos) =>
        ServicioCarreras.Crear(e, numero, "Carrera " + numero, Enumerable.Range(1, caballos).Select(n => new Caballo { Numero = n, Nombre = "Cab" + n }));

    private static EstadoGeneral Armar()
    {
        var e = new EstadoGeneral();
        e.Configuracion.Hipodromo = "Hipodromo Test";
        e.Configuracion.CodigoJornada = "192";
        var c1 = NuevaCarrera(e, 1, 9);
        // Un pozo con los 9 caballos (1000 c/u) y otro pozo donde sólo juegan el 1 y el 2.
        ServicioVenta.GrabarRemate(e, c1.Id, Enumerable.Range(1, 9).Select(n => new Jugada(n, 1000m)).ToList(), 0.30m, "Vendedor 1", Ahora);
        ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 500m), new(2, 500m) }, 0.30m, "Vendedor 1", Ahora);
        return e;
    }

    public static void Ejecutar()
    {
        Grupo("Rendición por caja");

        Caso("Cada caja suma los caballos que le tocan: 1,4,7 / 2,5,8 / 3,6,9", () =>
        {
            var e = Armar();
            var cajas = ReportesDeCaja.RendicionPorCaja(e);

            AreEqual(3, cajas.Count);
            AreEqual("1, 4, 7", cajas[0].Caballos);
            AreEqual("2, 5, 8", cajas[1].Caballos);
            AreEqual("3, 6, 9", cajas[2].Caballos);
            AreEqual(4, cajas[0].Boletos);   // caballos 1,4,7 del pozo 1 + el 1 del pozo 2
            AreEqual(3500m, cajas[0].Vendido);  // 3 x 1000 (caballos 1, 4, 7) + 500 (caballo 1 del 2do pozo)
        });

        Caso("Con una caja puntual sale sólo esa; con una carrera, sólo lo de esa carrera", () =>
        {
            var e = Armar();
            AreEqual(1, ReportesDeCaja.RendicionPorCaja(e, caja: 2).Count);
            Lanza<ErrorDeNegocio>(() => ReportesDeCaja.RendicionPorCaja(e, caja: 4));
            var c2 = NuevaCarrera(e, 2, 3);
            AreEqual(0, ReportesDeCaja.RendicionPorCaja(e, null, c2.Id).Count);
        });

        Caso("La rendición separa pagado y pendiente por caja", () =>
        {
            var e = Armar();
            ServicioResultados.CargarSport(e, e.Carreras[0].Id, new[] { 1 }, Ahora);
            var ganador = e.Boletos.First(b => b.Estado == EstadoBoleto.Ganador);
            ServicioPagos.Pagar(e, ganador.Numero, "Pagadora", Ahora);

            var caja1 = ReportesDeCaja.RendicionPorCaja(e, 1).Single();
            IsTrue(caja1.Pagado > 0m, "pagó un ganador de la caja 1");
            IsTrue(caja1.Pendiente > 0m, "queda el ganador del otro pozo");
            var ticket = ReportesDeCaja.RendicionPorCajaTicket(e);
            IsTrue(ticket.Contains("CAJA 1") && ticket.Contains("CAJA 3") && ticket.Contains("Jornada 192"), "ticket con cajas y jornada");
            var termico = Texto(ReportesDeCaja.RendicionPorCajaTermico(e, 32));
            IsTrue(termico.Contains("CAJA 2") && termico.Contains("Caballos: 2, 5, 8"), "térmica con caballos de la caja");
        });

        Grupo("Boletos a pagar");

        Caso("El ticket lista carrera, cada boleto con su importe a cobrar y el total", () =>
        {
            var e = Armar();
            var c2 = NuevaCarrera(e, 2, 3);
            ServicioVenta.GrabarRemate(e, c2.Id, new List<Jugada> { new(1, 700m), new(2, 300m) }, 0.30m, "Vendedor 1", Ahora);
            ServicioResultados.CargarSport(e, e.Carreras[0].Id, new[] { 1 }, Ahora);
            ServicioCorrecciones.AnularCarrera(e, c2.Id, null, Ahora);

            var lista = ReportesDeCaja.BoletosAPagar(e);
            var esperado = e.Boletos.Where(b => b.Estado is EstadoBoleto.Ganador or EstadoBoleto.Reintegro).Sum(b => b.ImporteACobrar ?? 0m);
            AreEqual(lista.Sum(b => b.Importe), esperado);
            IsTrue(lista.Any(b => b.Carrera == 1) && lista.Any(b => b.Carrera == 2 && b.Reintegro), "ganadores de C1 y reintegros de C2");
            AreEqual(1, ReportesDeCaja.BoletosAPagar(e, c2.Id).Select(b => b.Carrera).Distinct().Count());

            var html = ReportesDeCaja.BoletosAPagarTicket(e);
            IsTrue(html.Contains("Jornada 192") && html.Contains("Carrera 1") && html.Contains("Carrera 2") && html.Contains("Boleto N°") && html.Contains($"TOTAL ({lista.Count} boletos)"), "html completo");
            var t = Texto(ReportesDeCaja.BoletosAPagarTermico(e, 32, c2.Id));
            IsTrue(t.Contains("Carrera 2") && !t.Contains("Carrera 1") && t.Contains("Boleto Nro") && t.Contains("TOTAL (2 boletos)"), "térmica sólo de la carrera pedida");
        });

        Caso("Un boleto ya pagado ya no aparece; sin nada pendiente avisa que no hay", () =>
        {
            var e = Armar();
            ServicioResultados.CargarSport(e, e.Carreras[0].Id, new[] { 1 }, Ahora);
            foreach (var b in e.Boletos.Where(b => b.Estado == EstadoBoleto.Ganador).ToList()) ServicioPagos.Pagar(e, b.Numero, "P", Ahora);
            IsTrue(ReportesDeCaja.BoletosAPagarTicket(e).Contains("No hay boletos a pagar."), "html vacío");
            IsTrue(Texto(ReportesDeCaja.BoletosAPagarTermico(e, 32)).Contains("No hay boletos a pagar."), "térmica vacía");
        });

        Grupo("Comprobante de pago por duplicado");

        Caso("Cada boleto pagado tiene su propio comprobante por duplicado (original cliente + copia archivo), sin ticket de suma", () =>
        {
            var e = Armar();
            ServicioResultados.CargarSport(e, e.Carreras[0].Id, new[] { 1 }, Ahora);
            var numeros = e.Boletos.Where(b => b.Estado == EstadoBoleto.Ganador).Select(b => b.Numero).ToList();
            ServicioPagos.PagarVarios(e, numeros, "Pagadora", Ahora);

            var lote = Texto(TicketsTermicos.ComprobanteDePagos(e, numeros, 32));
            AreEqual(2, numeros.Count);
            AreEqual(2, Veces(lote, "ORIGINAL - CLIENTE"));
            AreEqual(2, Veces(lote, "COPIA - ARCHIVO"));
            AreEqual(4, Veces(lote, "BOLETO Nro"));
            AreEqual(0, Veces(lote, "TOTAL"));
            foreach (var n in numeros) AreEqual(2, Veces(lote, n), "el boleto " + n + " sale en sus dos vías");
            IsTrue(lote.Contains("Firma:"), "la copia lleva renglón de firma");

            var unico = Texto(TicketsTermicos.ComprobantePago(e, numeros[0], 32));
            AreEqual(1, Veces(unico, "ORIGINAL - CLIENTE"));
            AreEqual(1, Veces(unico, "COPIA - ARCHIVO"));
            AreEqual(2, Veces(unico, "BOLETO Nro"));

            var h1 = Tickets.ComprobanteDePagos(e, numeros);
            var h2 = Tickets.ComprobantePago(e, numeros[0]);
            AreEqual(4, Veces(h1, "class=\"ticket"));
            AreEqual(2, Veces(h2, "class=\"ticket"));
            IsFalse(h1.Contains("TOTAL"), "html sin ticket de suma");
            IsTrue(h1.Contains("ORIGINAL - CLIENTE") && h1.Contains("COPIA - ARCHIVO") && h2.Contains("COPIA - ARCHIVO"), "las dos vías en HTML");
        });
    }
}
