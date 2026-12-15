using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>
/// Multicasilla: catálogo de casillas (retención propia, impresoras
/// propias) y la pizarra en vivo (pozo bruto, retención efectiva y
/// utilidad por casilla, carrera por carrera y en el total de la jornada).
/// </summary>
public static class TestsDeMulticasilla
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static Carrera NuevaCarrera(EstadoGeneral e, int numero, int caballos) =>
        ServicioCarreras.Crear(e, numero, "Carrera " + numero, Enumerable.Range(1, caballos).Select(n => new Caballo { Numero = n, Nombre = "Cab" + n }));

    public static void Ejecutar()
    {
        Grupo("Multicasilla");

        Caso("La pizarra agrupa por casilla (vendedor), carrera por carrera y en el total de la jornada", () =>
        {
            var e = new EstadoGeneral();
            var c1 = NuevaCarrera(e, 1, 5);
            var c2 = NuevaCarrera(e, 2, 5);

            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 700m), new(2, 300m) }, 0.30m, "Norte", Ahora);
            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, 0.20m, "Sur", Ahora);
            ServicioVenta.GrabarRemate(e, c2.Id, new List<Jugada> { new(1, 500m) }, 0.30m, "Norte", Ahora);

            var pizarra = Vistas.Pizarra(e);
            AreEqual(2, pizarra.Carreras.Count);

            var carrera1 = pizarra.Carreras[0];
            AreEqual(2, carrera1.Casillas.Count);
            var norteC1 = carrera1.Casillas.Single(x => x.Casilla == "Norte");
            AreEqual(1000m, norteC1.PozoBruto);
            AreEqual(300m, norteC1.Utilidad);          // 1000 * 30%
            IsFalse(norteC1.UtilidadReal, "todavía no se cargó el sport: es estimada");
            var surC1 = carrera1.Casillas.Single(x => x.Casilla == "Sur");
            AreEqual(1000m, surC1.PozoBruto);
            AreEqual(200m, surC1.Utilidad);            // 1000 * 20%

            AreEqual(2, pizarra.TotalPorCasilla.Count);
            var norteTotal = pizarra.TotalPorCasilla.Single(x => x.Casilla == "Norte");
            AreEqual(1500m, norteTotal.PozoBruto);      // 1000 (carrera 1) + 500 (carrera 2)
            AreEqual(450m, norteTotal.Utilidad);        // 300 + 150

            AreEqual(2500m, pizarra.TotalJornada.PozoBruto);   // 1000 + 1000 + 500
            AreEqual(650m, pizarra.TotalJornada.Utilidad);     // 300 + 200 + 150
        });

        Caso("La utilidad de una casilla es 'real' sólo cuando TODOS sus remates ya liquidaron", () =>
        {
            var e = new EstadoGeneral();
            var c1 = NuevaCarrera(e, 1, 3);
            var c2 = NuevaCarrera(e, 2, 3);
            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, 0.30m, "Norte", Ahora);
            ServicioVenta.GrabarRemate(e, c2.Id, new List<Jugada> { new(1, 1000m) }, 0.30m, "Norte", Ahora);

            ServicioResultados.CargarSport(e, c1.Id, new[] { 1 }, Ahora);
            // Liquidó la carrera 1, pero la carrera 2 (misma casilla) sigue vigente: en el total de la jornada sigue siendo estimada.
            var pizarra = Vistas.Pizarra(e);
            IsTrue(pizarra.Carreras[0].Casillas.Single(x => x.Casilla == "Norte").UtilidadReal, "la de la carrera 1 ya liquidó");
            IsFalse(pizarra.Carreras[1].Casillas.Single(x => x.Casilla == "Norte").UtilidadReal, "la de la carrera 2 sigue vigente");
            IsFalse(pizarra.TotalPorCasilla.Single(x => x.Casilla == "Norte").UtilidadReal, "en el total de la jornada, no TODOS liquidaron");
        });

        Caso("Un remate anulado no entra en la pizarra", () =>
        {
            var e = new EstadoGeneral();
            var c1 = NuevaCarrera(e, 1, 3);
            var venta = ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, 0.30m, "Norte", Ahora);
            ServicioCorrecciones.CancelarRemate(e, venta.Remate.Id, "error de carga", "Admin", Ahora);

            var pizarra = Vistas.Pizarra(e);
            AreEqual(0, pizarra.Carreras[0].Casillas.Count);
            AreEqual(0, pizarra.TotalPorCasilla.Count);
        });

        Caso("Una casilla con retención propia la usa como default del remate, salvo que el remate la pise", () =>
        {
            var e = new EstadoGeneral();
            e.Configuracion.RetencionPorDefecto = 0.30m;
            e.Configuracion.Casillas.Add(new Casilla { Nombre = "Norte", RetencionPorDefecto = 0.25m });
            var c1 = NuevaCarrera(e, 1, 3);

            var casilla = e.Configuracion.Casillas.First(x => x.Nombre == "Norte");
            var retencionEfectiva = casilla.RetencionPorDefecto ?? e.Configuracion.RetencionPorDefecto;
            AreEqual(0.25m, retencionEfectiva);

            var venta = ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, retencionEfectiva, "Norte", Ahora);
            AreEqual(250m, venta.Comision);
        });

        Caso("Impresoras por casilla: la que tiene impresoras propias usa las suyas; sin ellas, cae a las globales (ImpresionPorCaja)", () =>
        {
            var config = new Configuracion { ImpresoraCaja1 = "Global1" };
            config.Casillas.Add(new Casilla { Nombre = "Norte", ImpresoraCaja1 = "Norte1" });
            AreEqual("Norte1", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Norte", 1));
            AreEqual("Global1", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Sur", 1));
        });

        Caso("El % del rematador se puede pisar por carrera; sin pisarlo usa el global", () =>
        {
            var e = new EstadoGeneral();
            e.Configuracion.PorcentajeRematador = 0.04m;
            var c1 = NuevaCarrera(e, 1, 3);
            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, 0.30m, "Norte", Ahora);

            var sinPisar = Vistas.Carrera(e, c1.Id);
            IsTrue(sinPisar.PorcentajeRematadorPropio is null);
            var resumenGlobal = Vistas.ResumenDeCarrera(e, c1.Id);
            AreEqual(0.04m, resumenGlobal.PorcentajeRematador);
            AreEqual(40m, resumenGlobal.Rematador);   // 1000 * 4%

            ServicioCarreras.ConfigurarPorcentajeRematador(e, c1.Id, 0.10m);
            var pisado = Vistas.Carrera(e, c1.Id);
            AreEqual(0.10m, pisado.PorcentajeRematadorPropio);
            var resumenPropio = Vistas.ResumenDeCarrera(e, c1.Id);
            AreEqual(0.10m, resumenPropio.PorcentajeRematador);
            AreEqual(100m, resumenPropio.Rematador);  // 1000 * 10%

            ServicioCarreras.ConfigurarPorcentajeRematador(e, c1.Id, null);
            AreEqual(0.04m, Vistas.ResumenDeCarrera(e, c1.Id).PorcentajeRematador, "null vuelve a usar el global");

            Lanza<ErrorDeNegocio>(() => ServicioCarreras.ConfigurarPorcentajeRematador(e, c1.Id, 1.5m));
        });

        Caso("GET de boletos: con una casilla de sesión, sólo trae los boletos de esa casilla", () =>
        {
            var e = new EstadoGeneral();
            var c1 = NuevaCarrera(e, 1, 5);
            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(1, 1000m) }, 0.30m, "Norte", Ahora);
            ServicioVenta.GrabarRemate(e, c1.Id, new List<Jugada> { new(2, 500m) }, 0.30m, "Sur", Ahora);

            var todos = Vistas.Boletos(e, null, null, null, 200);
            AreEqual(2, todos.Count);

            var deNorte = Vistas.Boletos(e, null, null, null, 200, "Norte");
            AreEqual(1, deNorte.Count);
            AreEqual("Norte", deNorte[0].Vendedor);

            var sinCasillaAsignada = Vistas.Boletos(e, null, null, null, 200, "");
            AreEqual(2, sinCasillaAsignada.Count, "casilla en blanco = sin restricción");
        });
    }
}
