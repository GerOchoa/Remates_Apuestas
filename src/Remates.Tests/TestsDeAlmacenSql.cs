using System.Text.Json;
using Remates.Almacen;
using Remates.Dominio;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Las mismas garantías que el almacén de archivos, pero contra SQLite (tablas relacionales).</summary>
public static class TestsDeAlmacenSql
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static string CarpetaTemporal()
    {
        var carpeta = Path.Combine(Path.GetTempPath(), "remates-sql-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(carpeta);
        return carpeta;
    }

    private static T Esperar<T>(Task<T> tarea) => tarea.GetAwaiter().GetResult();

    private static string Json(object o) => JsonSerializer.Serialize(o, AlmacenDeDatos.OpcionesJson);

    /// <summary>Corre el caso con un almacén SQL nuevo y limpia la carpeta al terminar (cerrando la base antes).</summary>
    private static void ConAlmacen(Action<AlmacenSql, string> prueba)
    {
        var carpeta = CarpetaTemporal();
        AlmacenSql? almacen = null;
        try
        {
            almacen = new AlmacenSql(carpeta);
            prueba(almacen, carpeta);
        }
        finally
        {
            almacen?.Dispose();
            Directory.Delete(carpeta, true);
        }
    }

    private static void Carreras(EstadoGeneral e, int cuantos = 1)
    {
        for (var i = 1; i <= cuantos; i++)
            ServicioCarreras.Crear(e, i, $"Carrera {i}", Enumerable.Range(1, 6).Select(n => new Caballo { Numero = n, Nombre = $"Caballo {n}" }));
    }

    public static void Ejecutar()
    {
        Grupo("Almacén de datos (SQLite)");

        Caso("Lo que se graba se vuelve a leer igual después de reiniciar la app", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                using (var almacen = new AlmacenSql(carpeta))
                {
                    Esperar(almacen.EscribirAsync("PRUEBA", estado =>
                    {
                        estado.Configuracion.Hipodromo = "Hipódromo de Prueba";
                        estado.Configuracion.CodigoJornada = "192";
                        ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                        return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                            new[] { new Jugada(1, 5000m), new Jugada(2, 3000m) }, 0.30m, "Vendedor 1", Ahora);
                    }));
                }

                using var recargado = new AlmacenSql(carpeta);
                var leido = Esperar(recargado.LeerAsync(e => e));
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

        Caso("Un ciclo completo (yunta, sport, pagos, retiro, anulación, cancelación) vuelve idéntico de la base", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                string antes;
                using (var almacen = new AlmacenSql(carpeta))
                {
                    Esperar(almacen.EscribirAsync("ALTA", e =>
                    {
                        e.Configuracion.Hipodromo = "Mi Hipódromo ñandú";
                        e.Configuracion.CodigoJornada = "192";
                        e.Configuracion.Fichas = new List<decimal> { 500m, 1500.50m };
                        e.Configuracion.TextoLegal = "Aviso 'legal' con \"comillas\" y\nsalto de línea";
                        e.Configuracion.ImpresoraCaja2 = "Térmica 2";
                        e.Configuracion.ImpresoraDeEmergencia = 2;
                        Carreras(e, 3);
                        return 0;
                    }));
                    var ids = Esperar(almacen.LeerAsync(e => e.Carreras.Select(c => c.Id).ToList()));

                    // Carrera 1: remate con yunta de 4, sport y pagos.
                    Esperar(almacen.EscribirAsync("VENTA", e =>
                        ServicioVenta.GrabarRemate(e, ids[0],
                            new[] { new Jugada(5, 1234.56m, new[] { 2, 4, 6 }), new Jugada(1, 1000m), new Jugada(3, 750.25m) },
                            0.30m, "Vendedor 1", Ahora)));
                    Esperar(almacen.EscribirAsync("SPORT", e => ServicioResultados.CargarSport(e, ids[0], new[] { 3, 1 }, Ahora)));
                    Esperar(almacen.EscribirAsync("PAGA", e => ServicioPagos.Pagar(e, "192-000003", "Pagadora 1", Ahora.AddMinutes(5))));

                    // Carrera 2: caballo retirado (reintegro) y un boleto cancelado.
                    Esperar(almacen.EscribirAsync("VENTA", e =>
                        ServicioVenta.GrabarRemate(e, ids[1], new[] { new Jugada(1, 2000m), new Jugada(2, 2000m) }, 0.25m, "Vendedor 2", Ahora)));
                    Esperar(almacen.EscribirAsync("RETIRO", e => ServicioCarreras.Retirar(e, ids[1], 2, Ahora)));
                    Esperar(almacen.EscribirAsync("CANCELA", e => ServicioCorrecciones.CancelarBoleto(e, "192-000005", "error", "admin", Ahora)));

                    // Carrera 4: sport con empate en el ganador.
                    Esperar(almacen.EscribirAsync("ALTA4", e => { ServicioCarreras.Crear(e, 4, "Con empate", Enumerable.Range(1, 6).Select(n => new Caballo { Numero = n, Nombre = $"Caballo {n}" })); return 0; }));
                    var id4 = Esperar(almacen.LeerAsync(e => e.Carreras.Last().Id));
                    Esperar(almacen.EscribirAsync("VENTA", e =>
                        ServicioVenta.GrabarRemate(e, id4, new[] { new Jugada(1, 1000m), new Jugada(2, 1000m), new Jugada(3, 1000m) }, 0.30m, "V", Ahora)));
                    Esperar(almacen.EscribirAsync("SPORT", e => ServicioResultados.CargarSport(e, id4, new[] { 2, 1, 3 }, Ahora, empateEnPrimero: 2)));

                    // Carrera 3: anulada, con retención propia.
                    Esperar(almacen.EscribirAsync("RET", e => ServicioCarreras.ConfigurarRetencion(e, ids[2], 0.2m, false)));
                    Esperar(almacen.EscribirAsync("ANULA", e => ServicioCorrecciones.AnularCarrera(e, ids[2], "lluvia", Ahora)));

                    antes = Json(Esperar(almacen.LeerAsync(e => e)));
                }

                using var reabierto = new AlmacenSql(carpeta);
                var despues = Json(Esperar(reabierto.LeerAsync(e => e)));
                AreEqual(antes, despues, "el estado completo es idéntico después de reabrir");
                AreEqual(antes, Json(Esperar(reabierto.LeerReunionAsync("actual"))), "y también leído con LeerReunionAsync");
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Una base de la versión anterior del esquema se actualiza sola y conserva el empate", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                using (var bd = new BaseSqlite(Path.Combine(carpeta, "remates.db")))
                {
                    AlmacenSql.CrearEsquemaV1(bd);
                    bd.Ejecutar("PRAGMA user_version = 1");
                }

                using (var almacen = new AlmacenSql(carpeta))
                {
                    Esperar(almacen.EscribirAsync("ALTA", e =>
                    {
                        Carreras(e);
                        ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, 1000m), new Jugada(2, 1000m) }, 0.30m, "V", Ahora);
                        return ServicioResultados.CargarSport(e, e.Carreras[0].Id, new[] { 2, 1 }, Ahora, empateEnPrimero: 2);
                    }));
                }

                using var reabierto = new AlmacenSql(carpeta);
                var carrera = Esperar(reabierto.LeerAsync(e => e.Carreras[0]));
                AreEqual(2, carrera.EmpateEnPrimero);
                AreEqual("2.1", carrera.SportTexto);
                AreEqual(700m, Esperar(reabierto.LeerAsync(e => e.Boletos[0].ImporteACobrar!.Value)));
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Los datos viven en tablas relacionales (se puede consultar con SQL)", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e =>
            {
                Carreras(e);
                return ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, 1000m), new Jugada(2, 2000m, 3) }, 0.30m, "V", Ahora);
            }));
            using var bd = new BaseSqlite(almacen.RutaBase);
            AreEqual(2L, bd.Escalar("SELECT COUNT(*) FROM boletos"));
            AreEqual(6L, bd.Escalar("SELECT COUNT(*) FROM caballos"));
            AreEqual(1L, bd.Escalar("SELECT COUNT(*) FROM remates"));
            AreEqual("3", bd.Consultar("SELECT otros_caballos FROM boletos WHERE numero_caballo = 2", f => f.Texto(0)).Single());
            AreEqual("2000", bd.Consultar("SELECT importe FROM boletos WHERE numero_caballo = 2", f => f.Texto(0)).Single());
        }));

        Caso("Una venta sólo escribe lo que cambió: el resto de las filas no se toca", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e => { Carreras(e, 2); return 0; }));
            var carreraId = Esperar(almacen.LeerAsync(e => e.Carreras[0].Id));
            Esperar(almacen.EscribirAsync("VENTA", e => ServicioVenta.GrabarRemate(e, carreraId, new[] { new Jugada(1, 1000m), new Jugada(2, 1000m) }, 0.30m, "V", Ahora)));

            // Se "marca" a mano la fila del primer boleto en la base; si la segunda venta la reescribiera, la marca desaparecería.
            using (var bd = new BaseSqlite(almacen.RutaBase))
                bd.Ejecutar("UPDATE boletos SET vendedor = 'MARCA' WHERE numero = '001-000001'");

            Esperar(almacen.EscribirAsync("VENTA", e => ServicioVenta.GrabarRemate(e, carreraId, new[] { new Jugada(3, 500m) }, 0.30m, "V", Ahora)));

            using var bd2 = new BaseSqlite(almacen.RutaBase);
            AreEqual("MARCA", bd2.Consultar("SELECT vendedor FROM boletos WHERE numero = '001-000001'", f => f.Texto(0)).Single());
            AreEqual(3L, bd2.Escalar("SELECT COUNT(*) FROM boletos"));
        }));

        Caso("Borrar una carrera borra también sus filas de la base", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e => { Carreras(e, 2); return 0; }));
            var id = Esperar(almacen.LeerAsync(e => e.Carreras[1].Id));
            Esperar(almacen.EscribirAsync("BORRA", e => { ServicioCarreras.Borrar(e, id); return 0; }));

            using var bd = new BaseSqlite(almacen.RutaBase);
            AreEqual(1L, bd.Escalar("SELECT COUNT(*) FROM carreras"));
            AreEqual(6L, bd.Escalar("SELECT COUNT(*) FROM caballos"), "se fueron también los 6 caballos de esa carrera");
        }));

        Caso("Si la operación falla, no queda nada a medio grabar", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                using var almacen = new AlmacenSql(carpeta);
                Esperar(almacen.EscribirAsync("ALTA", estado =>
                    ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } })));

                Lanza<ErrorDeNegocio>(() => Esperar(almacen.EscribirAsync("VENTA", estado =>
                    ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                        new[] { new Jugada(1, 5000m), new Jugada(9, 3000m) }, 0.30m, "Vendedor 1", Ahora))));

                // Ni en memoria ni en la base.
                AreEqual(0, Esperar(almacen.LeerAsync(e => e.Boletos.Count)));
                using var bd = new BaseSqlite(almacen.RutaBase);
                AreEqual(0L, bd.Escalar("SELECT COUNT(*) FROM boletos"));
                AreEqual(0L, bd.Escalar("SELECT COUNT(*) FROM remates"));
                AreEqual(1L, bd.Escalar("SELECT COUNT(*) FROM carreras"));
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Si falla el guardado en la base, el estado en memoria vuelve a lo grabado", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e => { Carreras(e); return 0; }));
            var carreraId = Esperar(almacen.LeerAsync(e => e.Carreras[0].Id));

            // Se simula que la base no se puede escribir: otra conexión retiene la escritura.
            almacen.EsperaDeBloqueoMs(100);
            using var bloqueo = new BaseSqlite(almacen.RutaBase);
            bloqueo.Ejecutar("BEGIN IMMEDIATE");
            try
            {
                Lanza<ErrorDeSqlite>(() => Esperar(almacen.EscribirAsync("VENTA", e =>
                    ServicioVenta.GrabarRemate(e, carreraId, new[] { new Jugada(1, 1000m) }, 0.30m, "V", Ahora))));
            }
            finally { bloqueo.Ejecutar("ROLLBACK"); }

            AreEqual(0, Esperar(almacen.LeerAsync(e => e.Boletos.Count)), "no quedó el boleto fantasma en memoria");

            // Y el almacén sigue andando.
            Esperar(almacen.EscribirAsync("VENTA", e => ServicioVenta.GrabarRemate(e, carreraId, new[] { new Jugada(1, 1000m) }, 0.30m, "V", Ahora)));
            AreEqual(1, Esperar(almacen.LeerAsync(e => e.Boletos.Count)));
            AreEqual("001-000001", Esperar(almacen.LeerAsync(e => e.Boletos[0].Numero)), "el número de boleto no se quemó");
        }));

        Caso("Reiniciar datos deja todo en cero y deja la reunión anterior archivada", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", estado =>
            {
                estado.Configuracion.Hipodromo = "Mi Hipódromo";
                ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                    new[] { new Jugada(1, 5000m), new Jugada(2, 3000m) }, 0.30m, "V1", Ahora);
            }));

            almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();

            var leido = Esperar(almacen.LeerAsync(e => e));
            AreEqual(0, leido.Boletos.Count);
            AreEqual(0, leido.Remates.Count);
            AreEqual(0, leido.Carreras.Count);
            AreEqual(1L, leido.ProximoNumeroBoleto);
            AreEqual("Mi Hipódromo", leido.Configuracion.Hipodromo);

            var cerradas = Esperar(almacen.ListarReunionesAsync());
            AreEqual(1, cerradas.Count, "la reunión anterior quedó archivada");
            AreEqual(2, cerradas[0].Boletos);
            AreEqual(8000m, cerradas[0].Vendido);
            AreEqual(2, Esperar(almacen.LeerReunionAsync(cerradas[0].Id)).Boletos.Count, "y se puede abrir con todo su contenido");
        }));

        Caso("Cada operación deja su rastro en la bitácora", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA_CARRERA", estado =>
                ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 } }),
                c => new { carrera = c.Numero }));

            var bitacora = Esperar(almacen.LeerBitacoraAsync());
            AreEqual(1, bitacora.Count);
            AreEqual("ALTA_CARRERA", bitacora[0].Operacion);
            IsTrue(bitacora[0].Detalle!.Contains("\"carrera\":1"), "con el detalle");
        }));

        Caso("Escrituras en paralelo no se pisan: los números de boleto salen todos distintos", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", estado =>
                ServicioCarreras.Crear(estado, 1, "Primera", Enumerable.Range(1, 10).Select(n => new Caballo { Numero = n }))));
            var carreraId = Esperar(almacen.LeerAsync(e => e.Carreras[0].Id));

            var tareas = Enumerable.Range(0, 20).Select(_ => almacen.EscribirAsync("VENTA", estado =>
                ServicioVenta.GrabarRemate(estado, carreraId,
                    new[] { new Jugada(1, 1000m), new Jugada(2, 2000m) }, 0.30m, "V", Ahora))).ToArray();
            Task.WaitAll(tareas.Cast<Task>().ToArray());

            var leido = Esperar(almacen.LeerAsync(e => e));
            AreEqual(40, leido.Boletos.Count);
            AreEqual(40, leido.Boletos.Select(b => b.Numero).Distinct().Count(), "no puede haber números repetidos");
            AreEqual(20, leido.Remates.Select(r => r.Numero).Distinct().Count());

            using var bd = new BaseSqlite(almacen.RutaBase);
            AreEqual(40L, bd.Escalar("SELECT COUNT(*) FROM boletos"));
        }));

        Caso("Cada reunión queda en la base y el índice las lista, la más reciente primero", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                string idActiva;
                using (var almacen = new AlmacenSql(carpeta))
                {
                    for (var jornada = 1; jornada <= 3; jornada++)
                    {
                        Esperar(almacen.EscribirAsync("ALTA", estado =>
                        {
                            estado.Configuracion.CodigoJornada = $"19{jornada}";
                            estado.Configuracion.Fecha = new DateOnly(2026, 9, 8 + jornada);
                            ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                            return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                                new[] { new Jugada(1, 1000m * jornada), new Jugada(2, 500m) }, 0.30m, "V1", Ahora);
                        }));
                        almacen.ReiniciarAsync(conservarConfiguracion: false).GetAwaiter().GetResult();
                    }

                    var cerradas = Esperar(almacen.ListarReunionesAsync());
                    AreEqual(3, cerradas.Count);
                    AreEqual("193", cerradas[0].CodigoJornada);
                    AreEqual("20260911-193", cerradas[0].Id, "se renombra con el código y la fecha definitivos");
                    AreEqual(3500m, cerradas[0].Vendido);
                    AreEqual(4, Esperar(almacen.ListarReunionesAsync(incluirActiva: true)).Count);

                    var segunda = Esperar(almacen.LeerReunionAsync(cerradas[1].Id));
                    AreEqual("192", segunda.Configuracion.CodigoJornada);
                    AreEqual(2500m, segunda.Boletos.Sum(b => b.Importe));
                    AreEqual(0, Esperar(almacen.LeerReunionAsync("actual")).Boletos.Count);

                    Lanza<ErrorDeNegocio>(() => Esperar(almacen.LeerReunionAsync("..")));
                    Lanza<ErrorDeNegocio>(() => Esperar(almacen.LeerReunionAsync("no-existe")));
                    idActiva = almacen.IdReunionActiva;
                }

                using var reabierto = new AlmacenSql(carpeta);
                AreEqual(3, Esperar(reabierto.ListarReunionesAsync()).Count);
                AreEqual(idActiva, reabierto.IdReunionActiva);
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Cerrar con la misma configuración no choca de nombre: la nueva reunión toma '-2'", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e => { e.Configuracion.CodigoJornada = "192"; e.Configuracion.Fecha = new DateOnly(2026, 9, 9); Carreras(e); return 0; }));
            almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();
            AreEqual("20260909-192-2", almacen.IdReunionActiva);
            AreEqual("20260909-192", Esperar(almacen.ListarReunionesAsync()).Single().Id);
        }));

        Caso("Reiniciar con la reunión vacía no crea una reunión archivada de más", () => ConAlmacen((almacen, carpeta) =>
        {
            var id = almacen.IdReunionActiva;
            almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();
            AreEqual(0, Esperar(almacen.ListarReunionesAsync()).Count);
            AreEqual(id, almacen.IdReunionActiva);
        }));

        Caso("Al cerrar una reunión sus reportes quedan guardados con ella, y se pueden guardar más a pedido", () => ConAlmacen((almacen, carpeta) =>
        {
            almacen.ReportesAlCerrar = estado => new[] { ("jornada-20260909-150000.html", $"<html>{estado.Boletos.Count} boletos ñ</html>") };
            Esperar(almacen.EscribirAsync("ALTA", estado =>
            {
                ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1 }, new Caballo { Numero = 2 } });
                return ServicioVenta.GrabarRemate(estado, estado.Carreras[0].Id,
                    new[] { new Jugada(1, 1000m), new Jugada(2, 1000m) }, 0.30m, "V1", Ahora);
            }));

            almacen.GuardarReporteAsync("actual", "jornada-20260909-120000.html", "<html>parcial</html>").GetAwaiter().GetResult();
            AreEqual(1, Esperar(almacen.ListarReportesGuardadosAsync("actual")).Count);

            var idCerrada = almacen.IdReunionActiva;
            almacen.ReiniciarAsync(conservarConfiguracion: true).GetAwaiter().GetResult();

            // La cerrada se renombra: el id viejo ya no sirve, se busca por el índice.
            var cerrada = Esperar(almacen.ListarReunionesAsync()).Single();
            var guardados = Esperar(almacen.ListarReportesGuardadosAsync(cerrada.Id));
            AreEqual(2, guardados.Count, "el parcial y el de cierre");
            AreEqual("<html>2 boletos ñ</html>", Esperar(almacen.LeerReporteGuardadoAsync(cerrada.Id, "jornada-20260909-150000.html")));
            IsTrue(guardados.All(g => g.Bytes > 0));
            AreEqual("<html>2 boletos ñ</html>".Length + 1, (int)guardados.Single(g => g.Nombre.StartsWith("jornada-20260909-15")).Bytes, "los bytes son UTF-8 (la ñ ocupa 2)");
            AreEqual(0, Esperar(almacen.ListarReportesGuardadosAsync("actual")).Count, "la reunión nueva arranca sin reportes");

            Lanza<ErrorDeNegocio>(() => almacen.GuardarReporteAsync("actual", "../escape.html", "x").GetAwaiter().GetResult());
            Lanza<ErrorDeNegocio>(() => almacen.GuardarReporteAsync("actual", "malo.exe", "x").GetAwaiter().GetResult());
            Lanza<ErrorDeNegocio>(() => Esperar(almacen.LeerReporteGuardadoAsync(cerrada.Id, "no-esta.html")));
        }));

        Caso("Si falla armar los reportes de cierre, la reunión se cierra igual", () => ConAlmacen((almacen, carpeta) =>
        {
            almacen.ReportesAlCerrar = _ => throw new InvalidOperationException("falla de prueba");
            Esperar(almacen.EscribirAsync("ALTA", e => { Carreras(e); return ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, 100m) }, 0.3m, "V", Ahora); }));
            almacen.ReiniciarAsync(conservarConfiguracion: false).GetAwaiter().GetResult();
            var cerrada = Esperar(almacen.ListarReunionesAsync()).Single();
            AreEqual(0, Esperar(almacen.ListarReportesGuardadosAsync(cerrada.Id)).Count);
            IsTrue(Esperar(almacen.LeerBitacoraAsync(cerrada.Id)).Any(l => l.Operacion == "ERROR_REPORTES_DE_CIERRE"), "queda anotado");
        }));

        Caso("El respaldo manual deja una copia JSON legible fuera de la base", () => ConAlmacen((almacen, carpeta) =>
        {
            Esperar(almacen.EscribirAsync("ALTA", e => { Carreras(e); return 0; }));
            var ruta = Esperar(almacen.RespaldarAsync("manual"));
            IsTrue(File.Exists(ruta), "el archivo existe");
            IsTrue(ruta.EndsWith("-manual.json"));
            var copia = JsonSerializer.Deserialize<EstadoGeneral>(File.ReadAllText(ruta), AlmacenDeDatos.OpcionesJson)!;
            AreEqual(1, copia.Carreras.Count);
            var otra = Esperar(almacen.RespaldarAsync("manual"));
            IsTrue(otra != ruta, "dos respaldos seguidos no se pisan");
        }));

        Caso("Los datos de archivos se importan solos la primera vez, con reuniones, reportes y bitácora", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                // Se arman datos con el almacén de archivos: una reunión cerrada (con reporte) y una en curso.
                string estadoActivo;
                {
                    var archivos = new AlmacenDeDatos(carpeta)
                    {
                        ReportesAlCerrar = e => new[] { ("cierre.html", "<html>cierre</html>") }
                    };
                    archivos.EscribirAsync("ALTA", e =>
                    {
                        e.Configuracion.CodigoJornada = "150"; e.Configuracion.Fecha = new DateOnly(2026, 9, 10);
                        Carreras(e);
                        return ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, 400m, new[] { 2 }), new Jugada(3, 100m) }, 0.30m, "V1", Ahora);
                    }).GetAwaiter().GetResult();
                    archivos.ReiniciarAsync(conservarConfiguracion: false).GetAwaiter().GetResult();
                    archivos.EscribirAsync("ALTA2", e =>
                    {
                        e.Configuracion.CodigoJornada = "151"; e.Configuracion.Fecha = new DateOnly(2026, 9, 11);
                        Carreras(e, 2);
                        return ServicioVenta.GrabarRemate(e, e.Carreras[1].Id, new[] { new Jugada(2, 700m), new Jugada(4, 300m) }, 0.30m, "V2", Ahora);
                    }).GetAwaiter().GetResult();
                    estadoActivo = Json(archivos.LeerAsync(e => e).GetAwaiter().GetResult());
                }

                using (var sql = new AlmacenSql(carpeta))
                {
                    AreEqual(estadoActivo, Json(Esperar(sql.LeerAsync(e => e))), "la reunión en curso pasó entera");
                    var cerradas = Esperar(sql.ListarReunionesAsync());
                    AreEqual(1, cerradas.Count);
                    AreEqual("20260910-150", cerradas[0].Id);
                    AreEqual(500m, cerradas[0].Vendido);
                    AreEqual("<html>cierre</html>", Esperar(sql.LeerReporteGuardadoAsync(cerradas[0].Id, "cierre.html")));
                    IsTrue(Esperar(sql.LeerBitacoraAsync(cerradas[0].Id)).Any(l => l.Operacion == "ALTA"), "la bitácora vieja se importó");
                    var yunta = Esperar(sql.LeerReunionAsync(cerradas[0].Id)).Boletos.Single(b => b.EsYunta);
                    AreEqual("1+2", yunta.EtiquetaCaballo);

                    // Seguir vendiendo sobre lo importado funciona.
                    Esperar(sql.EscribirAsync("VENTA", e => ServicioVenta.GrabarRemate(e, e.Carreras[0].Id, new[] { new Jugada(1, 50m) }, 0.30m, "V", Ahora)));
                }

                // Reabrir no vuelve a importar ni duplica.
                using var reabierto = new AlmacenSql(carpeta);
                AreEqual(1, Esperar(reabierto.ListarReunionesAsync()).Count);
                AreEqual(3, Esperar(reabierto.LeerAsync(e => e.Boletos.Count)), "los 2 de la importación + el que se vendió después");
                AreEqual(2, Esperar(reabierto.ListarReunionesAsync(incluirActiva: true)).Count);

                IsTrue(File.Exists(Path.Combine(carpeta, "indice.json")), "los archivos originales quedan como estaban");
            }
            finally { Directory.Delete(carpeta, true); }
        });

        Caso("Una base creada por una versión más nueva del programa no se abre (no se pisa)", () =>
        {
            var carpeta = CarpetaTemporal();
            try
            {
                new AlmacenSql(carpeta).Dispose();
                using (var bd = new BaseSqlite(Path.Combine(carpeta, "remates.db")))
                    bd.Ejecutar("PRAGMA user_version = 99");
                Lanza<InvalidOperationException>(() => new AlmacenSql(carpeta));
            }
            finally { Directory.Delete(carpeta, true); }
        });
    }
}
