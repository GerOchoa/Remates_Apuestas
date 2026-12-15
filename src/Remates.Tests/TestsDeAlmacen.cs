using Remates.Almacen;
using Remates.Dominio;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

public static class TestsDeAlmacen
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static string CarpetaTemporal()
    {
        var carpeta = Path.Combine(Path.GetTempPath(), "remates-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(carpeta);
        return carpeta;
    }

    public static void Ejecutar()
    {
        Grupo("Almacén de datos (archivos)");

        Caso("Lo que se graba se vuelve a leer igual después de reiniciar la app", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                almacen.EscribirAsync("PRUEBA", estado =>
                {
                    estado.Configuracion.Hipodromo = "Hipódromo de Prueba";
                    estado.Configuracion.CodigoJornada = "192";
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                    return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                        new[] { new Jugada(1, 5000m), new Jugada(2, 3000m) }, 0.30m, "Vendedor 1", Ahora);
                }).GetAwaiter().GetResult();

                // Simula cerrar y volver a abrir la aplicación.
                var recargado = new AlmacenDeDatos(carpeta);
                var leido = recargado.LeerAsync(e => e).GetAwaiter().GetResult();

                AreEqual("Hipódromo de Prueba", leido.Configuracion.Hipodromo);
                AreEqual(1, leido.Carreras.Count);
                AreEqual(2, leido.Boletos.Count);
                AreEqual(8000m, leido.Boletos.Sum(b => b.Importe));
                AreEqual("192-000001", leido.Boletos[0].Numero);
                AreEqual(EstadoBoleto.Vendido, leido.Boletos[0].Estado);
                AreEqual(3L, leido.ProximoNumeroBoleto);
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Si la operación falla, no queda nada a medio grabar", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                almacen.EscribirAsync("ALTA", estado =>
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } })
                ).GetAwaiter().GetResult();

                // Venta inválida: el caballo 9 no existe.
                Lanza<ErrorDeNegocio>(() => almacen.EscribirAsync("VENTA", estado =>
                    ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                        new[] { new Jugada(1, 5000m), new Jugada(9, 3000m) }, 0.30m, "Vendedor 1", Ahora)
                ).GetAwaiter().GetResult());

                var leido = new AlmacenDeDatos(carpeta).LeerAsync(e => e).GetAwaiter().GetResult();
                AreEqual(0, leido.Boletos.Count);
                AreEqual(0, leido.Remates.Count);
                AreEqual(1, leido.Carreras.Count);
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Reiniciar datos deja todo en cero y deja la reunión anterior archivada en su carpeta", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                almacen.EscribirAsync("ALTA", estado =>
                {
                    estado.Configuracion.Hipodromo = "Mi Hipódromo";
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                    return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                        new[] { new Jugada(1, 5000m), new Jugada(2, 3000m) }, 0.30m, "V1", Ahora);
                }).GetAwaiter().GetResult();

                almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();

                var leido = almacen.LeerAsync(e => e).GetAwaiter().GetResult();
                AreEqual(0, leido.Boletos.Count);
                AreEqual(0, leido.Remates.Count);
                AreEqual(0, leido.Carreras.Count);
                AreEqual(1L, leido.ProximoNumeroBoleto);
                AreEqual("Mi Hipódromo", leido.Configuracion.Hipodromo);

                var cerradas = almacen.ListarReunionesAsync().GetAwaiter().GetResult();
                AreEqual(1, cerradas.Count, "la reunión anterior quedó archivada");
                AreEqual(2, cerradas[0].Boletos);
                AreEqual(8000m, cerradas[0].Vendido);
                IsTrue(File.Exists(Path.Combine(carpeta, "reuniones", cerradas[0].Id, "estado.json")), "con su propio estado.json");
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Cada operación deja su rastro en la bitácora", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                almacen.EscribirAsync("ALTA_CARRERA", estado =>
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 } })
                ).GetAwaiter().GetResult();

                var bitacora = File.ReadAllLines(almacen.RutaBitacora);
                AreEqual(1, bitacora.Length);
                IsTrue(bitacora[0].Contains("ALTA_CARRERA"));
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Escrituras en paralelo no se pisan: los números de boleto salen todos distintos", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                almacen.EscribirAsync("ALTA", estado =>
                    ServicioCarreras.Crear(estado, 1, "Primera",
                        Enumerable.Range(1, 10).Select(n => new Caballo { Numero = n }))
                ).GetAwaiter().GetResult();

                var carreraId = almacen.LeerAsync(e => e.Carreras[0].Id).GetAwaiter().GetResult();

                // 20 ventas simultáneas, como 3 terminales vendiendo a la vez.
                var tareas = Enumerable.Range(0, 20).Select(_ => almacen.EscribirAsync("VENTA", estado =>
                    ServicioVenta.GrabarRemate(estado, carreraId,
                        new[] { new Jugada(1, 1000m), new Jugada(2, 2000m) }, 0.30m, "V", Ahora))).ToArray();
                Task.WaitAll(tareas.Cast<Task>().ToArray());

                var leido = almacen.LeerAsync(e => e).GetAwaiter().GetResult();
                AreEqual(40, leido.Boletos.Count);
                AreEqual(40, leido.Boletos.Select(b => b.Numero).Distinct().Count(), "no puede haber números repetidos");
                AreEqual(20, leido.Remates.Select(r => r.Numero).Distinct().Count());
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Cada reunión tiene su carpeta y el índice las lista sin abrir los archivos", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                IsTrue(File.Exists(Path.Combine(carpeta, "indice.json")), "hay índice");
                IsTrue(Directory.Exists(Path.Combine(carpeta, "reuniones", almacen.IdReunionActiva)), "y carpeta de la reunión en curso");

                for (var jornada = 1; jornada <= 3; jornada++)
                {
                    almacen.EscribirAsync("ALTA", estado =>
                    {
                        estado.Configuracion.CodigoJornada = $"19{jornada}";
                        estado.Configuracion.Fecha = new DateOnly(2026, 9, 8 + jornada);
                        ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                        return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                            new[] { new Jugada(1, 1000m * jornada), new Jugada(2, 500m) }, 0.30m, "V1", Ahora);
                    }).GetAwaiter().GetResult();
                    almacen.ReiniciarAsync(conservarConfiguracion: false).GetAwaiter().GetResult();
                }

                var cerradas = almacen.ListarReunionesAsync().GetAwaiter().GetResult();
                AreEqual(3, cerradas.Count);
                AreEqual("193", cerradas[0].CodigoJornada);              // la más reciente primero
                AreEqual("20260911-193", cerradas[0].Id);
                AreEqual(3500m, cerradas[0].Vendido);
                AreEqual(4, almacen.ListarReunionesAsync(incluirActiva: true).GetAwaiter().GetResult().Count);

                // Cada una se abre por su id, con su propio contenido; la actual sigue vacía.
                var segunda = almacen.LeerReunionAsync(cerradas[1].Id).GetAwaiter().GetResult();
                AreEqual("192", segunda.Configuracion.CodigoJornada);
                AreEqual(2500m, segunda.Boletos.Sum(b => b.Importe));
                AreEqual(0, almacen.LeerReunionAsync("actual").GetAwaiter().GetResult().Boletos.Count);

                // El índice sobrevive a reabrir.
                var reabierto = new AlmacenDeDatos(carpeta);
                AreEqual(3, reabierto.ListarReunionesAsync().GetAwaiter().GetResult().Count);
                AreEqual(almacen.IdReunionActiva, reabierto.IdReunionActiva);

                Lanza<ErrorDeNegocio>(() => almacen.LeerReunionAsync("..").GetAwaiter().GetResult());
                Lanza<ErrorDeNegocio>(() => almacen.LeerReunionAsync("no-existe").GetAwaiter().GetResult());
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Reiniciar con la reunión vacía no crea una reunión archivada de más", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta);
                var id = almacen.IdReunionActiva;
                almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();
                AreEqual(0, almacen.ListarReunionesAsync().GetAwaiter().GetResult().Count);
                AreEqual(id, almacen.IdReunionActiva);
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Al cerrar una reunión sus reportes quedan guardados con ella, y se pueden guardar más a pedido", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                var almacen = new AlmacenDeDatos(carpeta)
                {
                    ReportesAlCerrar = estado => new[] { ("jornada-20260909-150000.html", $"<html>{estado.Boletos.Count} boletos</html>") }
                };
                almacen.EscribirAsync("ALTA", estado =>
                {
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                    return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                        new[] { new Jugada(1, 1000m), new Jugada(2, 1000m) }, 0.30m, "V1", Ahora);
                }).GetAwaiter().GetResult();

                almacen.GuardarReporteAsync("actual", "jornada-20260909-120000.html", "<html>parcial</html>").GetAwaiter().GetResult();
                AreEqual(1, almacen.ListarReportesGuardadosAsync("actual").GetAwaiter().GetResult().Count);

                var idCerrada = almacen.IdReunionActiva;
                almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();

                var guardados = almacen.ListarReportesGuardadosAsync(idCerrada).GetAwaiter().GetResult();
                AreEqual(2, guardados.Count, "el parcial y el de cierre");
                AreEqual("<html>2 boletos</html>", almacen.LeerReporteGuardadoAsync(idCerrada, "jornada-20260909-150000.html").GetAwaiter().GetResult());
                AreEqual(0, almacen.ListarReportesGuardadosAsync("actual").GetAwaiter().GetResult().Count, "la reunión nueva arranca sin reportes");

                Lanza<ErrorDeNegocio>(() => almacen.GuardarReporteAsync("actual", "../escape.html", "x").GetAwaiter().GetResult());
                Lanza<ErrorDeNegocio>(() => almacen.GuardarReporteAsync("actual", "malo.exe", "x").GetAwaiter().GetResult());
                Lanza<ErrorDeNegocio>(() => almacen.LeerReporteGuardadoAsync(idCerrada, "no-esta.html").GetAwaiter().GetResult());
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Los datos del formato anterior (un solo estado.json + respaldos) se migran sin perder nada", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                // Se arma a mano el formato viejo: estado vigente, bitácora, un respaldo de jornada cerrada y uno manual.
                var opciones = AlmacenDeDatos.OpcionesJson;
                EstadoGeneral ConVenta(string codigo, DateOnly fecha, decimal importe)
                {
                    var e = new EstadoGeneral();
                    e.Configuracion.CodigoJornada = codigo; e.Configuracion.Fecha = fecha;
                    ServicioCarreras.Crear(e, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                    ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, importe), new Jugada(2, importe) }, 0.30m, "V1", Ahora);
                    return e;
                }
                Directory.CreateDirectory(Path.Combine(carpeta, "respaldos"));
                File.WriteAllText(Path.Combine(carpeta, "estado.json"), System.Text.Json.JsonSerializer.Serialize(ConVenta("200", new DateOnly(2026, 9, 12), 700m), opciones));
                File.WriteAllText(Path.Combine(carpeta, "bitacora.jsonl"), "{\"operacion\":\"VIEJA\"}\n");
                File.WriteAllText(Path.Combine(carpeta, "respaldos", "20260910-210000-000-antes-de-reiniciar.json"),
                    System.Text.Json.JsonSerializer.Serialize(ConVenta("150", new DateOnly(2026, 9, 10), 400m), opciones));
                File.WriteAllText(Path.Combine(carpeta, "respaldos", "20260911-100000-000-manual.json"),
                    System.Text.Json.JsonSerializer.Serialize(ConVenta("160", new DateOnly(2026, 9, 11), 100m), opciones));

                var almacen = new AlmacenDeDatos(carpeta);

                var actual = almacen.LeerAsync(e => e).GetAwaiter().GetResult();
                AreEqual("200", actual.Configuracion.CodigoJornada);
                AreEqual(2, actual.Boletos.Count);
                IsTrue(File.ReadAllText(almacen.RutaBitacora).Contains("VIEJA"), "la bitácora vieja se conserva");
                IsTrue(File.Exists(Path.Combine(almacen.CarpetaRespaldos, "20260911-100000-000-manual.json")), "el respaldo manual queda con la reunión en curso");

                var cerradas = almacen.ListarReunionesAsync().GetAwaiter().GetResult();
                AreEqual(1, cerradas.Count);
                AreEqual("150", cerradas[0].CodigoJornada);
                AreEqual(800m, cerradas[0].Vendido);
                AreEqual("150", almacen.LeerReunionAsync(cerradas[0].Id).GetAwaiter().GetResult().Configuracion.CodigoJornada);

                IsFalse(File.Exists(Path.Combine(carpeta, "estado.json")), "ya no queda el estado.json suelto");
                IsFalse(Directory.Exists(Path.Combine(carpeta, "respaldos")), "ni la carpeta de respaldos vieja");

                // Reabrir no vuelve a migrar ni duplica nada.
                var reabierto = new AlmacenDeDatos(carpeta);
                AreEqual(1, reabierto.ListarReunionesAsync().GetAwaiter().GetResult().Count);
                AreEqual(2, reabierto.LeerAsync(e => e.Boletos.Count).GetAwaiter().GetResult());
            }
            finally { Directory.Delete(carpeta, true); }
        });
    }
}
