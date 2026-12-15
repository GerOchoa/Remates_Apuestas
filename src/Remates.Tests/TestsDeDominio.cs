using Remates.Dominio;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

public static class TestsDeDominio
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    /// <summary>Estado de prueba: una carrera con los caballos que se pidan, todos en juego.</summary>
    private static EstadoGeneral ArmarEstado(params int[] numerosDeCaballo)
    {
        var estado = new EstadoGeneral();
        estado.Configuracion.CodigoJornada = "192";
        estado.Configuracion.RetencionPorDefecto = 0.30m;

        var caballos = numerosDeCaballo.Select(n => new Caballo { Numero = n, Nombre = $"Caballo {n}" });
        ServicioCarreras.Crear(estado, 1, "Primera", caballos);
        return estado;
    }

    private static long CarreraId(EstadoGeneral estado) => estado.Carreras[0].Id;

    private static ResultadoVenta Vender(EstadoGeneral estado, decimal retencion, params (int caballo, decimal importe)[] jugadas) =>
        ServicioVenta.GrabarRemate(
            estado, CarreraId(estado),
            jugadas.Select(j => new Jugada(j.caballo, j.importe)).ToList(),
            retencion, "Vendedor 1", Ahora);

    public static void Ejecutar()
    {
        Grupo("Aritmética del pozo (el problema de las sumas)");

        Caso("Comisión y pago al ganador suman SIEMPRE el pozo exacto", () =>
        {
            foreach (var pozo in new[] { 10000m, 33333.33m, 0.03m, 7m, 123456.78m, 999999.99m })
            foreach (var retencion in new[] { 0m, 0.15m, 0.2m, 0.25m, 0.3m, 1m })
            {
                var (comision, alGanador) = Dinero.Repartir(pozo, retencion);
                AreEqual(pozo, comision + alGanador, $"pozo {pozo} con retención {retencion}");
            }
        });

        Caso("Un pozo de 10.000 con 30% deja 3.000 de comisión y 7.000 al ganador", () =>
        {
            var (comision, alGanador) = Dinero.Repartir(10000m, 0.30m);
            AreEqual(3000m, comision);
            AreEqual(7000m, alGanador);
        });

        Caso("Dos fichas de 5.000 suman 10.000 (no 505.000)", () =>
        {
            // El bug viejo venía de convertir el importe a texto y volver a
            // leerlo con otra configuración regional. Acá el dinero nunca
            // deja de ser un número.
            decimal acumulado = 0m;
            acumulado += 5000m;
            acumulado += 5000m;
            AreEqual(10000m, acumulado);

            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, acumulado), (2, 5000m));
            AreEqual(15000m, venta.Pozo);
        });

        Caso("Un pozo en cero o negativo se rechaza", () =>
        {
            Lanza<ErrorDeNegocio>(() => Dinero.Repartir(0m, 0.30m));
            Lanza<ErrorDeNegocio>(() => Dinero.Repartir(-100m, 0.30m));
        });

        Grupo("Venta del remate (Calcuta: el pozo entero de una vez)");

        Caso("Grabar un remate de 3 caballos numera los 3 boletos y calcula el pozo", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));

            AreEqual(3, venta.Boletos.Count);
            AreEqual(10000m, venta.Pozo);
            AreEqual(3000m, venta.Comision);
            AreEqual(7000m, venta.AlGanador);
            AreEqual("192-000001", venta.Boletos[0].Numero);
            AreEqual("192-000002", venta.Boletos[1].Numero);
            AreEqual("192-000003", venta.Boletos[2].Numero);
            AreEqual(1L, venta.Remate.Numero);
        });

        Caso("Los números de boleto y de remate siguen corriendo entre remates, sin repetirse", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 1000m), (2, 1000m));
            var segundo = Vender(estado, 0.30m, (1, 1000m), (2, 1000m));

            AreEqual("192-000003", segundo.Boletos[0].Numero);
            AreEqual("192-000004", segundo.Boletos[1].Numero);
            AreEqual(2L, segundo.Remate.Numero);
            AreEqual(4, estado.Boletos.Count);
        });

        Caso("El mismo caballo se puede volver a jugar en el remate SIGUIENTE (son pozos distintos)", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 1000m), (2, 1000m));
            var segundo = Vender(estado, 0.30m, (1, 4000m), (2, 4000m));
            AreEqual(8000m, segundo.Pozo);
        });

        Caso("El mismo caballo dos veces en el MISMO remate se rechaza", () =>
        {
            var estado = ArmarEstado(1, 2);
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, (1, 1000m), (1, 2000m)));
            AreEqual(0, estado.Boletos.Count);
        });

        Caso("Un remate vacío, un precio en cero o un caballo inexistente se rechazan sin grabar nada", () =>
        {
            var estado = ArmarEstado(1, 2);
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, (1, 0m)));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, (9, 1000m)));
            Lanza<ErrorDeNegocio>(() => Vender(estado, 1.5m, (1, 1000m)));
            AreEqual(0, estado.Boletos.Count);
            AreEqual(0, estado.Remates.Count);
        });

        Caso("Cada remate puede tener su propia retención", () =>
        {
            var estado = ArmarEstado(1, 2);
            var primero = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            var segundo = Vender(estado, 0.20m, (1, 5000m), (2, 5000m));
            AreEqual(3000m, primero.Comision);
            AreEqual(2000m, segundo.Comision);
        });

        Grupo("Retirar y reingresar caballos");

        Caso("Retirar un caballo reintegra el 100% de su boleto, sin comisión", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));

            var reintegrados = ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);

            AreEqual(1, reintegrados.Count);
            var boleto = reintegrados[0];
            AreEqual(EstadoBoleto.Reintegro, boleto.Estado);
            AreEqual(3000m, boleto.ImporteACobrar);
            AreEqual(MotivoReintegro.CaballoRetirado, boleto.MotivoReintegro);
            AreEqual(EstadoCaballo.Retirado, estado.Carreras[0].BuscarCaballo(2)!.Estado);
        });

        Caso("Un caballo retirado no se puede volver a jugar", () =>
        {
            var estado = ArmarEstado(1, 2);
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);
            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, (1, 1000m), (2, 1000m)));
        });

        Caso("Reingresar el caballo lo vuelve a poner en juego y deshace el reintegro", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);

            var restituidos = ServicioCarreras.Reingresar(estado, CarreraId(estado), 2);

            AreEqual(1, restituidos.Count);
            AreEqual(EstadoBoleto.Vendido, restituidos[0].Estado);
            AreEqual(null, restituidos[0].ImporteACobrar);
            AreEqual(EstadoCaballo.EnJuego, estado.Carreras[0].BuscarCaballo(2)!.Estado);

            // y se puede volver a vender
            var venta = Vender(estado, 0.30m, (2, 1000m), (1, 1000m));
            AreEqual(2000m, venta.Pozo);
        });

        Caso("Reingresar NO toca un boleto ya pagado", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);
            var boleto = estado.Boletos.First(b => b.NumeroCaballo == 2);
            ServicioPagos.Pagar(estado, boleto.Numero, "Pagadora", Ahora);

            ServicioCarreras.Reingresar(estado, CarreraId(estado), 2);

            AreEqual(EstadoBoleto.Pagado, boleto.Estado);
            AreEqual(3000m, boleto.ImporteACobrar);
        });

        Caso("No se puede borrar de la lista un caballo que ya tiene boletos vendidos", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 1000m), (2, 1000m), (3, 1000m));

            var soloDos = new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 3 } };
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Editar(estado, CarreraId(estado), 1, "Primera", soloDos));
        });

        Grupo("Una carrera con el sport cargado queda bloqueada");

        Caso("Con sport cargado (aunque no haya pagos) no se puede retirar/reingresar/editar; borrando el sport vuelve a poderse", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 1000m), (2, 1000m), (3, 1000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Reingresar(estado, CarreraId(estado), 2));
            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Editar(estado, CarreraId(estado), 1, "Otra", estado.Carreras[0].Caballos));

            ServicioResultados.BorrarSport(estado, CarreraId(estado));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);
            ServicioCarreras.Reingresar(estado, CarreraId(estado), 2);
            ServicioCarreras.Editar(estado, CarreraId(estado), 1, "Primera (renombrada)", estado.Carreras[0].Caballos);
        });

        Caso("Con sport cargado y algún boleto ya pagado, no se puede retirar un caballo", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 1000m), (2, 1000m), (3, 1000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var ganador = venta.Boletos.First(b => b.NumeroCaballo == 1);
            ServicioPagos.Pagar(estado, ganador.Numero, "Pagadora", Ahora);

            var error = Lanza<ErrorDeNegocio>(() => ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora));
            IsTrue(error.Message.Contains("cerró") && error.Message.Contains("pagados"), error.Message);
        });

        Caso("Con sport cargado y algún boleto ya pagado, no se puede reingresar un caballo retirado antes", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 1000m), (2, 1000m), (3, 1000m));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 3, Ahora);
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var ganador = venta.Boletos.First(b => b.NumeroCaballo == 1);
            ServicioPagos.Pagar(estado, ganador.Numero, "Pagadora", Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Reingresar(estado, CarreraId(estado), 3));
        });

        Caso("Con sport cargado y algún boleto ya pagado, no se puede editar la carrera", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 1000m), (2, 1000m), (3, 1000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var ganador = venta.Boletos.First(b => b.NumeroCaballo == 1);
            ServicioPagos.Pagar(estado, ganador.Numero, "Pagadora", Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioCarreras.Editar(estado, CarreraId(estado), 1, "Otro nombre", estado.Carreras[0].Caballos));
        });

        Grupo("Sport y liquidación");

        Caso("Caso normal: el boleto del ganador cobra pozo menos comisión, el resto pierde", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 2 }, Ahora);

            AreEqual(1, liquidacion.Remates.Count);
            AreEqual(10000m, liquidacion.Remates[0].Pozo);
            AreEqual(3000m, liquidacion.Remates[0].Comision);
            AreEqual(7000m, liquidacion.Remates[0].AlGanador);

            var ganador = estado.Boletos.First(b => b.NumeroCaballo == 2);
            AreEqual(EstadoBoleto.Ganador, ganador.Estado);
            AreEqual(7000m, ganador.ImporteACobrar);

            foreach (var perdedor in estado.Boletos.Where(b => b.NumeroCaballo != 2))
            {
                AreEqual(EstadoBoleto.Perdedor, perdedor.Estado);
                AreEqual(0m, perdedor.ImporteACobrar);
            }
        });

        Caso("La plata de un caballo retirado sale del pozo: el ganador cobra sobre lo que quedó", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 3, Ahora);   // salen 2000 del pozo

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 2 }, Ahora);

            AreEqual(8000m, liquidacion.Remates[0].Pozo);
            AreEqual(2400m, liquidacion.Remates[0].Comision);
            AreEqual(5600m, liquidacion.Remates[0].AlGanador);
            AreEqual(2000m, liquidacion.ImporteReintegrado);

            AreEqual(5600m, estado.Boletos.First(b => b.NumeroCaballo == 2).ImporteACobrar);
            AreEqual(2000m, estado.Boletos.First(b => b.NumeroCaballo == 3).ImporteACobrar);
        });

        Caso("Si queda un solo caballo en juego, ese boleto cobra el 100% sin comisión", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);
            ServicioCarreras.Retirar(estado, CarreraId(estado), 3, Ahora);

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            var unico = estado.Boletos.First(b => b.NumeroCaballo == 1);
            AreEqual(EstadoBoleto.Reintegro, unico.Estado);
            AreEqual(5000m, unico.ImporteACobrar);
            AreEqual(MotivoReintegro.UnicoEnJuego, unico.MotivoReintegro);
            AreEqual(0m, liquidacion.Remates[0].Comision);
        });

        Caso("Si el caballo ganador no se jugó en ese pozo, se reintegra todo sin comisión", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m));   // nadie compró el 4

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 4 }, Ahora);

            AreEqual(0m, liquidacion.Remates[0].Comision);
            AreEqual(8000m, liquidacion.ImporteReintegrado);
            foreach (var boleto in estado.Boletos)
            {
                AreEqual(EstadoBoleto.Reintegro, boleto.Estado);
                AreEqual(boleto.Importe, boleto.ImporteACobrar);
            }
        });

        Caso("Paga al mejor puesto jugado aunque no haya boleto sobre el 1°", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4);
            Vender(estado, 0.30m, (1, 5000m), (3, 3000m));   // nadie jugó al 4 (1°) ni al 2 (2°)

            // Sport: 1°=4, 2°=2, 3°=3 — ninguno de los dos primeros puestos
            // tiene boleto en este pozo, pero el 3° (caballo 3) sí.
            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 4, 2, 3 }, Ahora);

            AreEqual(8000m, liquidacion.Remates[0].Pozo);
            AreEqual(2400m, liquidacion.Remates[0].Comision);
            AreEqual(5600m, liquidacion.Remates[0].AlGanador);

            var ganador = estado.Boletos.First(b => b.NumeroCaballo == 3);
            AreEqual(EstadoBoleto.Ganador, ganador.Estado);
            AreEqual(5600m, ganador.ImporteACobrar);

            var perdedor = estado.Boletos.First(b => b.NumeroCaballo == 1);
            AreEqual(EstadoBoleto.Perdedor, perdedor.Estado);
        });

        Caso("El sport admite hasta 6 puestos, ni uno más", () =>
        {
            var estado = ArmarEstado(1, 2, 3, 4, 5, 6, 7);
            Vender(estado, 0.30m, (1, 1000m));
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1, 2, 3, 4, 5, 6, 7 }, Ahora));
        });

        Caso("Varios pozos de la misma carrera se liquidan cada uno por su cuenta", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            Vender(estado, 0.20m, (1, 1000m), (2, 1000m));

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            AreEqual(2, liquidacion.Remates.Count);
            AreEqual(7000m, liquidacion.Remates[0].AlGanador);
            AreEqual(1600m, liquidacion.Remates[1].AlGanador);
            AreEqual(12000m, liquidacion.TotalPozos);
            AreEqual(3400m, liquidacion.TotalComision);   // 3.000 del primer pozo (30%) + 400 del segundo (20%)
        });

        Caso("Un remate cancelado no entra en la liquidación", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioCorrecciones.CancelarRemate(estado, venta.Remate.Id, "Se armó mal", "Vendedor 1", Ahora);

            var liquidacion = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            AreEqual(0, liquidacion.Remates.Count);
        });

        Caso("Con el sport cargado ya no se pueden vender más remates de esa carrera", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 1000m), (2, 1000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            Lanza<ErrorDeNegocio>(() => Vender(estado, 0.30m, (1, 1000m), (2, 1000m)));
        });

        Caso("Un sport mal cargado se puede borrar y volver a cargar, si todavía no se pagó nada", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            ServicioResultados.BorrarSport(estado, CarreraId(estado));
            IsTrue(estado.Boletos.All(b => b.Estado == EstadoBoleto.Vendido));

            var corregida = ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 3 }, Ahora);
            AreEqual(7000m, corregida.Remates[0].AlGanador);
            AreEqual(EstadoBoleto.Ganador, estado.Boletos.First(b => b.NumeroCaballo == 3).Estado);
        });

        Caso("Con un boleto ya pagado, el sport no se puede borrar ni recargar", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            ServicioPagos.Pagar(estado, estado.Boletos.First(b => b.NumeroCaballo == 1).Numero, "Pagadora", Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioResultados.BorrarSport(estado, CarreraId(estado)));
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 2 }, Ahora));
        });

        Caso("Un caballo retirado no puede figurar en el sport", () =>
        {
            var estado = ArmarEstado(1, 2);
            ServicioCarreras.Retirar(estado, CarreraId(estado), 2, Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 2 }, Ahora));
        });

        Grupo("Cancelaciones");

        Caso("Cancelar un boleto suelto lo deja anulado con motivo y fecha", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            var numero = venta.Boletos[0].Numero;

            var boleto = ServicioCorrecciones.CancelarBoleto(estado, numero, "Precio equivocado", "Vendedor 1", Ahora);

            AreEqual(EstadoBoleto.Cancelado, boleto.Estado);
            IsTrue(boleto.CanceladoMotivo!.Contains("Precio equivocado"));
            IsTrue(boleto.CanceladoEn.HasValue);
        });

        Caso("Cancelar el pozo entero anula todos sus boletos", () =>
        {
            var estado = ArmarEstado(1, 2, 3);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 3000m), (3, 2000m));

            var resultado = ServicioCorrecciones.CancelarRemate(estado, venta.Remate.Id, "Carrera suspendida", "Vendedor 1", Ahora);

            AreEqual(3, resultado.Cancelados.Count);
            AreEqual(0, resultado.NoSePudieron.Count);
            AreEqual(EstadoRemate.Cancelado, resultado.Remate.Estado);
            IsTrue(estado.Boletos.All(b => b.Estado == EstadoBoleto.Cancelado));
        });

        Caso("Al cancelar un pozo, un boleto ya pagado se respeta y se informa", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var pagado = estado.Boletos.First(b => b.NumeroCaballo == 1);
            ServicioPagos.Pagar(estado, pagado.Numero, "Pagadora", Ahora);

            var resultado = ServicioCorrecciones.CancelarRemate(estado, venta.Remate.Id, "Error", "Vendedor 1", Ahora);

            AreEqual(1, resultado.Cancelados.Count);
            AreEqual(1, resultado.NoSePudieron.Count);
            AreEqual(EstadoBoleto.Pagado, pagado.Estado);
        });

        Caso("Un boleto pagado no se puede cancelar, y uno cancelado no se puede pagar", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            var ganador = estado.Boletos.First(b => b.NumeroCaballo == 1);
            ServicioPagos.Pagar(estado, ganador.Numero, "Pagadora", Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.CancelarBoleto(estado, ganador.Numero, "x", "y", Ahora));

            var perdedor = estado.Boletos.First(b => b.NumeroCaballo == 2);
            ServicioCorrecciones.CancelarBoleto(estado, perdedor.Numero, "x", "y", Ahora);
            Lanza<ErrorDeNegocio>(() => ServicioPagos.Pagar(estado, perdedor.Numero, "Pagadora", Ahora));
        });

        Caso("Cancelar sin motivo se rechaza", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.CancelarBoleto(estado, venta.Boletos[0].Numero, "   ", "Vendedor", Ahora));
            AreEqual(EstadoBoleto.Vendido, venta.Boletos[0].Estado);
        });

        Grupo("Corregir la retención de un remate ya vendido");

        Caso("Se puede corregir la retención de un remate vigente, y se propaga a sus boletos", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));

            var remate = ServicioCorrecciones.ModificarRetencion(estado, venta.Remate.Id, 0.20m);

            AreEqual(0.20m, remate.Retencion);
            IsTrue(estado.BoletosDelRemate(venta.Remate.Id).All(b => b.Retencion == 0.20m), "la retención corregida se tiene que ver en cada boleto (CSV/auditoría)");
        });

        Caso("No se puede corregir la retención de un remate que ya liquidó el sport", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.ModificarRetencion(estado, venta.Remate.Id, 0.20m));
        });

        Caso("No se puede corregir la retención de un remate anulado", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioCorrecciones.CancelarRemate(estado, venta.Remate.Id, "Error", "Vendedor 1", Ahora);

            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.ModificarRetencion(estado, venta.Remate.Id, 0.20m));
        });

        Caso("La retención corregida tiene que estar entre 0% y 100%", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.ModificarRetencion(estado, venta.Remate.Id, 1.5m));
            Lanza<ErrorDeNegocio>(() => ServicioCorrecciones.ModificarRetencion(estado, venta.Remate.Id, -0.1m));
        });

        Grupo("Pagos");

        Caso("Cobro conjunto: varios boletos ganadores de remates distintos se pagan juntos", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var numeros = estado.Boletos.Where(b => b.NumeroCaballo == 1).Select(b => b.Numero).ToList();

            var pagados = ServicioPagos.PagarVarios(estado, numeros, "Pagadora 1", Ahora);

            AreEqual(2, pagados.Count);
            AreEqual(14000m, pagados.Sum(b => b.ImporteACobrar ?? 0m));
            IsTrue(pagados.All(b => b.Estado == EstadoBoleto.Pagado));
        });

        Caso("Cobro conjunto: si uno de los boletos no cobra, no se paga ninguno", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var ganador = estado.Boletos.First(b => b.NumeroCaballo == 1).Numero;
            var perdedor = estado.Boletos.First(b => b.NumeroCaballo == 2).Numero;

            Lanza<ErrorDeNegocio>(() => ServicioPagos.PagarVarios(estado, new[] { ganador, perdedor }, "Pagadora 1", Ahora));
            Lanza<ErrorDeNegocio>(() => ServicioPagos.PagarVarios(estado, new[] { ganador, ganador }, "Pagadora 1", Ahora));
            AreEqual(EstadoBoleto.Ganador, estado.BuscarBoleto(ganador)!.Estado);
        });

        Caso("Un boleto ganador se paga una sola vez", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var numero = estado.Boletos.First(b => b.NumeroCaballo == 1).Numero;

            var pagado = ServicioPagos.Pagar(estado, numero, "Pagadora 1", Ahora);
            AreEqual(EstadoBoleto.Pagado, pagado.Estado);
            AreEqual(7000m, pagado.ImporteACobrar);

            var segundoIntento = Lanza<ErrorDeNegocio>(() => ServicioPagos.Pagar(estado, numero, "Pagadora 1", Ahora));
            IsTrue(segundoIntento.Message.Contains("YA FUE PAGADO"));
        });

        Caso("Un boleto perdedor no se paga", () =>
        {
            var estado = ArmarEstado(1, 2);
            Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            ServicioResultados.CargarSport(estado, CarreraId(estado), new[] { 1 }, Ahora);
            var perdedor = estado.Boletos.First(b => b.NumeroCaballo == 2).Numero;

            Lanza<ErrorDeNegocio>(() => ServicioPagos.Pagar(estado, perdedor, "Pagadora", Ahora));
        });

        Caso("Sin sport cargado, la consulta avisa que todavía no se puede pagar", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));

            var consulta = ServicioPagos.Consultar(estado, venta.Boletos[0].Numero);
            IsFalse(consulta.Cobra);
            IsTrue(consulta.Explicacion.Contains("sport"));
        });

        Caso("Buscar un boleto que no existe da un error claro", () =>
        {
            var estado = ArmarEstado(1, 2);
            var error = Lanza<ErrorDeNegocio>(() => ServicioPagos.Consultar(estado, "192-999999"));
            IsTrue(error.Message.Contains("192-999999"));
        });

        Caso("El número de boleto se busca sin distinguir mayúsculas ni espacios", () =>
        {
            var estado = ArmarEstado(1, 2);
            var venta = Vender(estado, 0.30m, (1, 5000m), (2, 5000m));
            var encontrado = estado.BuscarBoleto(venta.Boletos[0].Numero.ToLowerInvariant());
            IsTrue(encontrado is not null);
        });

        Grupo("Código de uso por tiempo");

        Caso("Un código recién generado con fecha futura es válido y vigente", () =>
        {
            var codigo = CodigoDeUso.Generar(DateOnly.FromDateTime(DateTime.Now).AddDays(30));
            var resultado = CodigoDeUso.Validar(codigo);
            IsTrue(resultado.Valido);
            IsTrue(resultado.Vigente);
        });

        Caso("El código se puede escribir con minúsculas, espacios y sin los guiones", () =>
        {
            var codigo = CodigoDeUso.Generar(DateOnly.FromDateTime(DateTime.Now).AddDays(10));
            var reescrito = " " + codigo.ToLowerInvariant().Replace("-", " ") + " ";
            IsTrue(CodigoDeUso.Validar(reescrito).Vigente);
        });

        Caso("Un código con fecha pasada es válido pero no está vigente", () =>
        {
            var codigo = CodigoDeUso.Generar(DateOnly.FromDateTime(DateTime.Now).AddDays(-30));
            var resultado = CodigoDeUso.Validar(codigo);
            IsTrue(resultado.Valido, "la firma es correcta");
            IsFalse(resultado.Vigente, "pero ya venció");
            IsTrue(resultado.Mensaje.Contains("venció"));
        });

        Caso("Cambiar un solo carácter del código lo invalida (no se puede forjar a mano)", () =>
        {
            var codigo = CodigoDeUso.Generar(DateOnly.FromDateTime(DateTime.Now).AddDays(30));
            var alterado = codigo[0] == 'A' ? 'B' + codigo[1..] : 'A' + codigo[1..];
            IsFalse(CodigoDeUso.Validar(alterado).Valido);
        });

        Caso("Cada código generado es único, aunque sea para la misma fecha", () =>
        {
            var fecha = DateOnly.FromDateTime(DateTime.Now).AddDays(30);
            var codigos = Enumerable.Range(0, 50).Select(_ => CodigoDeUso.Generar(fecha)).ToList();
            AreEqual(50, codigos.Distinct().Count());
            AreEqual(50, codigos.Select(c => CodigoDeUso.Validar(c).Serie).Distinct().Count());
        });

        Caso("La serie de un código no cambia por cómo se escribe (ni alterando el relleno final)", () =>
        {
            var codigo = CodigoDeUso.Generar(DateOnly.FromDateTime(DateTime.Now).AddDays(30));
            var serie = CodigoDeUso.Validar(codigo).Serie;
            AreEqual(serie, CodigoDeUso.Validar(codigo.ToLowerInvariant().Replace("-", " ")).Serie);

            // El último carácter trae un bit de relleno: cambiarlo no debe dar una "serie nueva".
            var alfabeto = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
            var ultimo = alfabeto.IndexOf(codigo[^1]);
            var alias = codigo[..^1] + alfabeto[ultimo ^ 1];
            var validado = CodigoDeUso.Validar(alias);
            IsTrue(!validado.Valido || validado.Serie == serie, "un alias del mismo código no puede pasar por uno distinto");
        });

        Caso("Los códigos de la versión anterior (8 caracteres, sin serie) ya no sirven", () =>
        {
            IsFalse(CodigoDeUso.Validar("04QW-0CA4").Valido);
        });

        Caso("Un código vacío o con basura da un mensaje claro, no una excepción", () =>
        {
            IsFalse(CodigoDeUso.Validar("").Valido);
            IsFalse(CodigoDeUso.Validar("no es un código").Valido);
        });
    }
}
