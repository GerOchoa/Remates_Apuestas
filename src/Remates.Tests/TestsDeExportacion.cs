using System.Text;
using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Pruebas de la exportación a CSV (Exportacion.cs).</summary>
public static class TestsDeExportacion
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static EstadoGeneral ArmarEstadoConVenta()
    {
        var estado = new EstadoGeneral();
        estado.Configuracion.Hipodromo = "Hipódromo San Ramón";
        estado.Configuracion.CodigoJornada = "192";
        estado.Configuracion.RetencionPorDefecto = 0.30m;

        var caballos = new[] { new Caballo { Numero = 1, Nombre = "Ñandú" }, new Caballo { Numero = 2, Nombre = "Trueno" } };
        var carrera = ServicioCarreras.Crear(estado, 1, "Primera", caballos);
        ServicioVenta.GrabarRemate(estado, carrera.Id, new List<Jugada> { new(1, 1234.5m), new(2, 500m) }, 0.30m, "Vendedor 1", Ahora);
        return estado;
    }

    private static string ComoTexto(byte[] bytes) => new UTF8Encoding(false).GetString(bytes).TrimStart('﻿');

    public static void Ejecutar()
    {
        Grupo("Exportación CSV (Reportes)");

        Caso("El CSV de la reunión trae un encabezado con BOM UTF-8 y una fila por boleto", () =>
        {
            var estado = ArmarEstadoConVenta();
            var bytes = Exportacion.BoletosDeReunion(estado);

            IsTrue(bytes.Length > 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "tiene que empezar con el BOM UTF-8");

            var lineas = ComoTexto(bytes).TrimEnd().Split("\r\n");
            AreEqual(3, lineas.Length, "encabezado + 2 boletos");
            IsTrue(lineas[0].StartsWith("Boleto;Carrera;Remate"));
        });

        Caso("Los importes van con coma decimal y sin separador de miles, sin '$'", () =>
        {
            var estado = ArmarEstadoConVenta();
            var texto = ComoTexto(Exportacion.BoletosDeReunion(estado));
            IsTrue(texto.Contains("1234,50"), "1234.5 tiene que quedar '1234,50', no '1.234,50' ni '$ 1.234,50'");
            IsFalse(texto.Contains("$"));
        });

        Caso("Un nombre de caballo con ';' queda entre comillas (no rompe las columnas)", () =>
        {
            var estado = new EstadoGeneral();
            estado.Configuracion.CodigoJornada = "192";
            var carrera = ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1, Nombre = "Rayo; Veloz" } });
            ServicioVenta.GrabarRemate(estado, carrera.Id, new List<Jugada> { new(1, 100m) }, 0.30m, "Vendedor 1", Ahora);

            var texto = ComoTexto(Exportacion.BoletosDeReunion(estado));
            IsTrue(texto.Contains("\"Rayo; Veloz\""));
        });

        Caso("Exportar de una carrera puntual sólo trae sus boletos", () =>
        {
            var estado = ArmarEstadoConVenta();
            var otraCarrera = ServicioCarreras.Crear(estado, 2, "Segunda", new[] { new Caballo { Numero = 1, Nombre = "Otro" } });
            ServicioVenta.GrabarRemate(estado, otraCarrera.Id, new List<Jugada> { new(1, 100m) }, 0.30m, "Vendedor 1", Ahora);

            var bytes = Exportacion.BoletosDeCarrera(estado, estado.Carreras[0].Id);
            var lineas = ComoTexto(bytes).TrimEnd().Split("\r\n");
            AreEqual(3, lineas.Length, "encabezado + los 2 boletos de la primera carrera, ninguno de la segunda");
        });

        Caso("Exportar una carrera que no existe da un error claro", () =>
        {
            var estado = ArmarEstadoConVenta();
            Lanza<ErrorDeNegocio>(() => Exportacion.BoletosDeCarrera(estado, 9999));
        });
    }
}
