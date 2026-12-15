using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Yunta (dos caballos a medias), retención de toda la carrera y anulación de la carrera completa.</summary>
public static class TestsDeYuntaYAnulacion
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static EstadoGeneral ArmarEstado(params int[] caballos)
    {
        var estado = new EstadoGeneral();
        estado.Configuracion.CodigoJornada = "192";
        ServicioCarreras.Crear(estado, 1, "Primera", caballos.Select(n => new Caballo { Numero = n, Nombre = $"Caballo {n}" }));
        return estado;
    }

    private static long Carrera(EstadoGeneral e) => e.Carreras[0].Id;

    private static ResultadoVenta Vender(EstadoGeneral e, decimal retencion, params Jugada[] jugadas) =>
        ServicioVenta.GrabarRemate(e, Carrera(e), jugadas.ToList(), retencion, "Vendedor 1", Ahora);

    public static void Ejecutar()
    {
        Grupo("Yunta: dos caballos que compiten a medias");

        Caso("Una yunta es UN boleto con dos caballos, con los dos nombres y la etiqueta '3+5'", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 5);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(5, 2000m, 3));   // cargada al revés: 5+3

            AreEqual(2, venta.Boletos.Count);
            var yunta = venta.Boletos.Single(b => b.EsYunta);
            AreEqual(3, yunta.NumeroCaballo);
            AreEqual(5, yunta.OtrosCaballos.Single());
            AreEqual("3+5", yunta.EtiquetaCaballo);
            AreEqual("Caballo 3 / Caballo 5", yunta.NombreCaballo);
            AreEqual(3000m, venta.Pozo);
        });

        Caso("Una yunta puede sumar hasta 4 caballos (1+2+3+4): cobra si gana cualquiera, y con 5 se rechaza", () =>
        {
            foreach (var ganador in new[] { 1, 4, 6 })
            {
                var estado = ArmarEstado(1, 2, 3, 4, 5, 6);
                var venta = Vender(estado, 0.30m, new Jugada(4, 1000m, new[] { 3, 1, 2 }), new Jugada(5, 1000m), new Jugada(6, 1000m));
                var yunta = venta.Boletos.Single(b => b.EsYunta);
                AreEqual("1+2+3+4", yunta.EtiquetaCaballo);
                AreEqual("Caballo 1 / Caballo 2 / Caballo 3 / Caballo 4", yunta.NombreCaballo);

                ServicioResultados.CargarSport(estado, Carrera(estado), new[] { ganador }, Ahora);
                AreEqual(ganador == 6 ? EstadoBoleto.Perdedor : EstadoBoleto.Ganador, yunta.Estado, $"gana el {ganador}");
            }

            var e2 = ArmarEstado(1, 2, 3, 4, 5, 6);
            Lanza<ErrorDeNegocio>(() => Vender(e2, 0.30m, new Jugada(1, 1000m, new[] { 2, 3, 4, 5 })));
            Lanza<ErrorDeNegocio>(() => Vender(e2, 0.30m, new Jugada(1, 1000m, new[] { 2, 2 })));
            Lanza<ErrorDeNegocio>(() => Vender(e2, 0.30m, new Jugada(1, 1000m, new[] { 2, 3 }), new Jugada(3, 1000m)));
        });

        Caso("Una yunta de 4 se reintegra sólo cuando los 4 caballos están retirados; los datos viejos (numeroCaballo2) se leen", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4, 5);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m, new[] { 2, 3, 4 }), new Jugada(5, 1000m));
            var yunta = venta.Boletos.Single(b => b.EsYunta);
            foreach (var n in new[] { 1, 2, 3 })
            {
                ServicioCarreras.Retirar(estado, Carrera(estado), n, Ahora);
                AreEqual(EstadoBoleto.Vendido, yunta.Estado, $"con el {n} retirado todavía quedan caballos");
            }
            ServicioCarreras.Retirar(estado, Carrera(estado), 4, Ahora);
            AreEqual(EstadoBoleto.Reintegro, yunta.Estado);

            var viejo = System.Text.Json.JsonSerializer.Deserialize<Boleto>("{\"numero\":\"1\",\"numeroCaballo\":3,\"numeroCaballo2\":5}", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
            AreEqual("3+5", viejo.EtiquetaCaballo);
            var ida = System.Text.Json.JsonSerializer.Serialize(viejo, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            IsFalse(ida.Contains("numeroCaballo2"), "al guardar usa el formato nuevo");
            AreEqual("3+5", System.Text.Json.JsonSerializer.Deserialize<Boleto>(ida, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!.EtiquetaCaballo);
        });

        Caso("El ticket de una yunta lleva sólo los números (sin nombres) para no alargarse; el de un caballo suelto sí lleva el nombre", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m, new[] { 2, 3 }), new Jugada(4, 500m));
            var yunta = venta.Boletos.Single(b => b.EsYunta);
            var suelto = venta.Boletos.Single(b => !b.EsYunta);

            var html = Tickets.DeUnBoleto(estado, yunta.Numero);
            IsTrue(html.Contains("C1+2+3") && !html.Contains("Caballo 1"), "html: la yunta sin nombres");
            var termico = System.Text.Encoding.ASCII.GetString(TicketsTermicos.DeUnBoleto(estado, yunta.Numero, 32));
            IsTrue(termico.Contains("C 1+2+3") && !termico.Contains("Caballo"), "térmica: la yunta sin nombres");

            IsTrue(Tickets.DeUnBoleto(estado, suelto.Numero).Contains("Caballo 4"), "html: el suelto conserva el nombre");
            IsTrue(System.Text.Encoding.ASCII.GetString(TicketsTermicos.DeUnBoleto(estado, suelto.Numero, 32)).Contains("C 4 - Caballo 4"), "térmica: el suelto conserva el nombre");
        });

        Caso("La yunta cobra el pozo si gana CUALQUIERA de sus dos caballos", () =>
        {
            foreach (var ganador in new[] { 3, 5 })
            {
                var estado = ArmarEstado(1, 2, 3, 5);
                var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 2000m, 5));
                ServicioResultados.CargarSport(estado, Carrera(estado), new[] { ganador }, Ahora);

                var yunta = venta.Boletos.Single(b => b.EsYunta);
                AreEqual(EstadoBoleto.Ganador, yunta.Estado, $"gana el {ganador}");
                AreEqual(2800m, yunta.ImporteACobrar);   // 4.000 de pozo - 30%
                IsTrue(venta.Boletos.Where(b => !b.EsYunta).All(b => b.Estado == EstadoBoleto.Perdedor), "los demás pierden");
            }
        });

        Caso("Si el ganador del sport no jugó, se paga al mejor puesto jugado — también con yunta", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 5);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(3, 1000m, 5));
            ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 2, 5, 1 }, Ahora);   // el 2 no jugó; el 5 está en la yunta

            AreEqual(EstadoBoleto.Ganador, venta.Boletos.Single(b => b.EsYunta).Estado);
            AreEqual(EstadoBoleto.Perdedor, venta.Boletos.Single(b => !b.EsYunta).Estado);
        });

        Caso("Un caballo no puede estar dos veces en el mismo remate (suelto y en yunta, o en dos yuntas)", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(1, 1000m, 2)));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(1, 1000m, 2), new Jugada(2, 1000m, 3)));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(3, 1000m, 3)));
            AreEqual(0, estado.Boletos.Count, "no quedó nada grabado");
            Vender(estado, 0.30m, new Jugada(1, 1000m, 2), new Jugada(3, 1000m, 4));   // dos yuntas distintas, bien
        });

        Caso("No se puede armar una yunta con un caballo retirado o inexistente", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            ServicioCarreras.Retirar(estado, Carrera(estado), 2, Ahora);
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(1, 1000m, 2)));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(1, 1000m, 9)));
        });

        Caso("Si se retira UN caballo de la yunta sigue jugando con el otro; con los DOS retirados se reintegra", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(3, 1500m, 4));
            var yunta = venta.Boletos.Single(b => b.EsYunta);

            ServicioCarreras.Retirar(estado, Carrera(estado), 3, Ahora);
            AreEqual(EstadoBoleto.Vendido, yunta.Estado, "con un caballo retirado sigue en juego");

            ServicioCarreras.Retirar(estado, Carrera(estado), 4, Ahora);
            AreEqual(EstadoBoleto.Reintegro, yunta.Estado, "con los dos retirados se reintegra");
            AreEqual(1500m, yunta.ImporteACobrar);

            ServicioCarreras.Reingresar(estado, Carrera(estado), 4);
            AreEqual(EstadoBoleto.Vendido, yunta.Estado, "al reingresar uno, vuelve a jugar");
        });

        Caso("Al liquidar, una yunta con un solo caballo retirado compite y puede ganar", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(3, 1000m, 4));
            ServicioCarreras.Retirar(estado, Carrera(estado), 3, Ahora);
            ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 4 }, Ahora);
            AreEqual(EstadoBoleto.Ganador, venta.Boletos.Single(b => b.EsYunta).Estado);
        });

        Caso("No se puede sacar de la carrera un caballo que está dentro de una yunta vendida", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m, 3));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Editar(estado, Carrera(estado), 1, "Primera",
                new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } }));
        });

        Caso("Los tickets (HTML y térmica) muestran la yunta como 'C 3+5' sin nombres", () =>
        {
            var estado = ArmarEstado(1, 3, 5);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(3, 2000m, 5));

            var termico = System.Text.Encoding.ASCII.GetString(TicketsTermicos.DelRemate(estado, venta.Remate.Id, 32));
            IsTrue(termico.Contains("C 3+5") && !termico.Contains("Caballo 3 / Caballo 5"), "ticket térmico");
            IsTrue(termico.Contains("Participan:") && termico.Contains("1, 3+5"), "los que participan");

            var html = Tickets.DelRemate(estado, venta.Remate.Id);
            IsTrue(html.Contains("C3+5") && !html.Contains("Caballo 3 / Caballo 5"), "ticket HTML");

            var pozo = Reportes.DePozoTicket(estado, venta.Remate.Id);
            IsTrue(pozo.Contains("C 3+5") && !pozo.Contains("Caballo 3 / Caballo 5"), "reporte por pozo");
            AreEqual("3+5", Vistas.ResumenDePozo(estado, venta.Remate.Id).Competidores.Last().Etiqueta);
        });

        Grupo("Retención para toda la carrera");

        Caso("La retención de la carrera se aplica a todos los pozos ya vendidos (y a sus boletos) y queda para los nuevos", () =>
        {
            var estado = ArmarEstado(1, 2);
            var a = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            var b = Vender(estado, 0.20m, new Jugada(1, 500m), new Jugada(2, 500m));

            var cambiados = ServicioCarreras.ConfigurarRetencion(estado, Carrera(estado), 0.25m, aplicarATodos: true);

            AreEqual(2, cambiados);
            AreEqual(0.25m, estado.Carreras[0].Retencion);
            AreEqual(0.25m, a.Remate.Retencion);
            AreEqual(0.25m, b.Remate.Retencion);
            IsTrue(a.Boletos.Concat(b.Boletos).All(x => x.Retencion == 0.25m), "los boletos también");
        });

        Caso("Sin 'aplicar a todos' sólo cambia el valor para los remates nuevos; null vuelve a la configuración", () =>
        {
            var estado = ArmarEstado(1, 2);
            var a = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            AreEqual(0, ServicioCarreras.ConfigurarRetencion(estado, Carrera(estado), 0.15m, aplicarATodos: false));
            AreEqual(0.30m, a.Remate.Retencion);
            AreEqual(0.15m, estado.Carreras[0].Retencion);
            ServicioCarreras.ConfigurarRetencion(estado, Carrera(estado), null, aplicarATodos: false);
            IsTrue(estado.Carreras[0].Retencion is null);
        });

        Caso("Con el sport cargado no se puede cambiar la retención de los pozos; un valor fuera de rango se rechaza", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.ConfigurarRetencion(estado, Carrera(estado), 1.5m, aplicarATodos: true));
            ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 1 }, Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.ConfigurarRetencion(estado, Carrera(estado), 0.25m, aplicarATodos: true));
        });

        Grupo("Anular la carrera completa");

        Caso("Anular: todos los boletos pasan a reintegro por lo apostado, sin comisión, y la pagadora los devuelve", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var a = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1500m), new Jugada(3, 700m));
            var b = Vender(estado, 0.20m, new Jugada(1, 400m), new Jugada(2, 600m, 3));

            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), "Lluvia", Ahora);

            AreEqual(EstadoCarrera.Anulada, estado.Carreras[0].Estado);
            foreach (var boleto in a.Boletos.Concat(b.Boletos))
            {
                AreEqual(EstadoBoleto.Reintegro, boleto.Estado);
                AreEqual(boleto.Importe, boleto.ImporteACobrar);
                AreEqual(MotivoReintegro.CarreraAnulada, boleto.MotivoReintegro);

                var consulta = ServicioPagos.Consultar(estado, boleto.Numero);
                IsTrue(consulta.Cobra, "cobra");
                AreEqual(boleto.Importe, consulta.Importe);
            }
            IsTrue(estado.Remates.All(r => r.Estado == EstadoRemate.Liquidado && r.ComisionHipodromo == 0m), "pozos sin comisión");

            var pagado = ServicioPagos.Pagar(estado, a.Boletos[0].Numero, "Pagadora", Ahora);
            AreEqual(EstadoBoleto.Pagado, pagado.Estado);
            AreEqual(1000m, pagado.ImporteACobrar);
        });

        Caso("En una carrera anulada no se vende, no se carga sport, no se edita ni se retira", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora);

            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m)));
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 1 }, Ahora));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Retirar(estado, Carrera(estado), 1, Ahora));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Editar(estado, Carrera(estado), 1, "x", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } }));
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora));
        });

        Caso("Se puede anular una carrera con el sport ya cargado (mientras no se haya pagado nada): el sport se descarta", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 1 }, Ahora);
            AreEqual(EstadoBoleto.Ganador, venta.Boletos[0].Estado);

            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora);
            AreEqual(0, estado.Carreras[0].Puestos.Count);
            IsTrue(venta.Boletos.All(b => b.Estado == EstadoBoleto.Reintegro && b.ImporteACobrar == b.Importe), "todos devuelven lo apostado, también el ganador");
        });

        Caso("Con un boleto ya pagado no se puede anular la carrera", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            ServicioResultados.CargarSport(estado, Carrera(estado), new[] { 1 }, Ahora);
            ServicioPagos.Pagar(estado, venta.Boletos[0].Numero, "Pagadora", Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora));
        });

        Caso("Deshacer la anulación devuelve la carrera, los pozos y los boletos al estado de venta — salvo que ya se pagó un reintegro", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m));
            ServicioCarreras.Retirar(estado, Carrera(estado), 3, Ahora);   // reintegro por caballo retirado
            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora);

            ServicioCorrecciones.DeshacerAnulacionDeCarrera(estado, Carrera(estado));
            AreEqual(EstadoCarrera.Programada, estado.Carreras[0].Estado);
            AreEqual(EstadoRemate.Vigente, venta.Remate.Estado);
            AreEqual(EstadoBoleto.Vendido, venta.Boletos[0].Estado);
            AreEqual(EstadoBoleto.Reintegro, venta.Boletos[2].Estado, "el del caballo retirado sigue reintegrado");
            Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));   // se puede volver a vender

            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora);
            ServicioPagos.Pagar(estado, venta.Boletos[0].Numero, "Pagadora", Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.DeshacerAnulacionDeCarrera(estado, Carrera(estado)));
        });

        Caso("En los reportes la carrera anulada figura ANULADA, sin pozo, comisión ni rematador", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            ServicioCorrecciones.AnularCarrera(estado, Carrera(estado), null, Ahora);

            var carrera = Vistas.Carrera(estado, Carrera(estado));
            IsTrue(carrera.Anulada && carrera.Bloqueada);
            AreEqual(0m, carrera.PozoVendido);
            AreEqual(0m, carrera.Comision);

            var resumen = Vistas.ResumenDeCarrera(estado, Carrera(estado));
            AreEqual(0m, resumen.Rematador);
            AreEqual(0m, resumen.Utilidad);

            IsTrue(Reportes.DeCarreraTicket(estado, Carrera(estado)).Contains("ANULADA"), "ticket del reporte de carrera");
            IsTrue(System.Text.Encoding.ASCII.GetString(ReportesTermicos.DeCarrera(estado, Carrera(estado), 32)).Contains("ANULADA"), "térmico");
            IsTrue(Reportes.DeReunion(estado).Contains("ANULADA"), "reporte de la jornada");

            var caja = Vistas.ResumenDeCaja(estado);
            AreEqual(2000m, caja.AReintegrar);
            AreEqual(2000m, caja.PendienteDePago);
        });
    }
}
