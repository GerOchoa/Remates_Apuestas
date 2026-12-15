using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Empate en el ganador ("2.1"): el pozo se reparte en partes iguales entre los empatados que tienen boleto.</summary>
public static class TestsDeEmpate
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static EstadoGeneral ArmarEstado()
    {
        var estado = new EstadoGeneral();
        estado.Configuracion.CodigoJornada = "192";
        ServicioCarreras.Crear(estado, 1, "Primera", Enumerable.Range(1, 5).Select(n => new Caballo { Numero = n, Nombre = $"Caballo {n}" }));
        return estado;
    }

    private static long Carrera(EstadoGeneral e) => e.Carreras[0].Id;

    private static ResultadoVenta Vender(EstadoGeneral e, decimal retencion, params Jugada[] jugadas) =>
        ServicioVenta.GrabarRemate(e, Carrera(e), jugadas.ToList(), retencion, "V1", Ahora);

    private static Boleto DelCaballo(EstadoGeneral e, int n) => e.Boletos.Single(b => b.NumeroCaballo == n);

    public static void Ejecutar()
    {
        Grupo("Empate en el ganador");

        Caso("Con empate 2.1 el pozo (sin comisión) se divide a la mitad entre los boletos del 2 y del 1", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);

            AreEqual(EstadoBoleto.Ganador, DelCaballo(e, 1).Estado);
            AreEqual(EstadoBoleto.Ganador, DelCaballo(e, 2).Estado);
            AreEqual(EstadoBoleto.Perdedor, DelCaballo(e, 3).Estado);
            AreEqual(1050m, DelCaballo(e, 1).ImporteACobrar);
            AreEqual(1050m, DelCaballo(e, 2).ImporteACobrar);
            AreEqual(2100m, e.Remates[0].ImporteAlGanador, "el total al ganador no cambia: 3000 - 30%");
            IsTrue(e.Carreras[0].HayEmpate);
            AreEqual("2.1", e.Carreras[0].SportTexto);
        });

        Caso("Si de los empatados sólo uno tiene boleto en el pozo, cobra todo", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(1, 1000m), new Jugada(3, 1000m), new Jugada(4, 1000m));   // el 2 no jugó
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);

            AreEqual(2100m, DelCaballo(e, 1).ImporteACobrar);
            AreEqual(EstadoBoleto.Perdedor, DelCaballo(e, 3).Estado);
        });

        Caso("Si ningún empatado jugó el pozo, se paga al siguiente puesto con boleto", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(3, 1000m), new Jugada(4, 1000m), new Jugada(5, 1000m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1, 4, 3 }, Ahora, empateEnPrimero: 2);

            AreEqual(EstadoBoleto.Ganador, DelCaballo(e, 4).Estado);
            AreEqual(2100m, DelCaballo(e, 4).ImporteACobrar);
        });

        Caso("Empate de tres con centavos que sobran: lo que sobra va al caballo de número más bajo y la suma da el total exacto", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m), new Jugada(4, 1001m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 3, 2, 1 }, Ahora, empateEnPrimero: 3);

            AreEqual(1333.68m, DelCaballo(e, 1).ImporteACobrar);
            AreEqual(1333.66m, DelCaballo(e, 2).ImporteACobrar);
            AreEqual(1333.66m, DelCaballo(e, 3).ImporteACobrar);
            AreEqual(4001m, e.Boletos.Sum(b => b.ImporteACobrar ?? 0m));
        });

        Caso("Una yunta con los DOS empatados cobra las dos partes; con uno solo, una", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.25m, new Jugada(1, 2000m, new[] { 2 }), new Jugada(3, 1000m), new Jugada(4, 1000m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);
            AreEqual(3000m, DelCaballo(e, 1).ImporteACobrar, "la yunta 1+2 se lleva todo");
            AreEqual(EstadoBoleto.Perdedor, DelCaballo(e, 3).Estado);

            var f = ArmarEstado();
            Vender(f, 0.25m, new Jugada(1, 2000m, new[] { 3 }), new Jugada(2, 1000m), new Jugada(4, 1000m));
            ServicioResultados.CargarSport(f, Carrera(f), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);
            AreEqual(1500m, DelCaballo(f, 1).ImporteACobrar, "la yunta 1+3 sólo tiene al 1");
            AreEqual(1500m, DelCaballo(f, 2).ImporteACobrar);
        });

        Caso("Sin empate todo sigue igual: un solo ganador cobra todo", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora);
            AreEqual(2100m, DelCaballo(e, 2).ImporteACobrar);
            AreEqual(EstadoBoleto.Perdedor, DelCaballo(e, 1).Estado);
            IsFalse(e.Carreras[0].HayEmpate);
            AreEqual("2-1", e.Carreras[0].SportTexto);
        });

        Caso("El empate se valida: de 2 o más caballos entre los puestos cargados", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 1));
            Lanza<ErrorDeNegocio>(() => ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 3));
            AreEqual(EstadoCarrera.Programada, e.Carreras[0].Estado, "no quedó nada a medias");
        });

        Caso("Los empatados se pagan cada uno por su boleto y la caja cuadra; borrar el sport quita el empate", () =>
        {
            var e = ArmarEstado();
            Vender(e, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m));
            ServicioResultados.CargarSport(e, Carrera(e), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);

            var vista = Vistas.Carrera(e, Carrera(e));
            AreEqual(2, vista.EmpateEnPrimero);
            AreEqual(2, vista.Caballos.Count(c => c.Gano), "los dos empatados figuran como ganadores");

            ServicioPagos.Pagar(e, DelCaballo(e, 1).Numero, "Pagadora", Ahora);
            ServicioPagos.Pagar(e, DelCaballo(e, 2).Numero, "Pagadora", Ahora);
            AreEqual(2100m, e.Boletos.Where(b => b.Estado == EstadoBoleto.Pagado).Sum(b => b.ImporteACobrar ?? 0m));

            var otra = ArmarEstado();
            Vender(otra, 0.30m, new Jugada(1, 1000m), new Jugada(2, 1000m));
            ServicioResultados.CargarSport(otra, Carrera(otra), new[] { 2, 1 }, Ahora, empateEnPrimero: 2);
            ServicioResultados.BorrarSport(otra, Carrera(otra));
            AreEqual(0, otra.Carreras[0].EmpateEnPrimero);
            AreEqual("", otra.Carreras[0].SportTexto);
        });

        Caso("El sport con empate se muestra como '2.1-3-4'", () =>
        {
            AreEqual("2.1-3-4", Sport.Texto(new[] { 2, 1, 3, 4 }, 2));
            AreEqual("2-1-3", Sport.Texto(new[] { 2, 1, 3 }, 0));
            AreEqual("3.2.1", Sport.Texto(new[] { 3, 2, 1 }, 3));
        });
    }
}
