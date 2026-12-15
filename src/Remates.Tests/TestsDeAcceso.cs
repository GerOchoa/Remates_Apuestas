using Remates.Almacen;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>Roles de acceso por red: qué puede hacer cada uno y cómo se entra con un código.</summary>
public static class TestsDeAcceso
{
    public static void Ejecutar()
    {
        Grupo("Acceso por rol");

        Caso("El administrador puede todo; la pagadora solo cobrar; el vendedor, vender y ver boletos", () =>
        {
            IsTrue(Permisos.Permite(Rol.Administrador, "PUT", "/api/configuracion"));
            IsTrue(Permisos.Permite(Rol.Pagadora, "POST", "/api/boletos/192-000001/pagar"));
            IsTrue(Permisos.Permite(Rol.Pagadora, "POST", "/api/pagos/lote"));
            IsFalse(Permisos.Permite(Rol.Pagadora, "POST", "/api/remates"));
            IsFalse(Permisos.Permite(Rol.Pagadora, "GET", "/api/boletos"));
            IsFalse(Permisos.Permite(Rol.Pagadora, "POST", "/api/boletos/192-000001/cancelar"));
            IsFalse(Permisos.Permite(Rol.Pagadora, "POST", "/api/admin/reiniciar"));
            IsTrue(Permisos.Permite(Rol.Vendedor, "POST", "/api/remates"));
            IsTrue(Permisos.Permite(Rol.Vendedor, "GET", "/api/boletos"));
            IsFalse(Permisos.Permite(Rol.Vendedor, "POST", "/api/boletos/192-000001/pagar"));
            IsFalse(Permisos.Permite(Rol.Vendedor, "PUT", "/api/configuracion"));
            IsFalse(Permisos.Permite(Rol.Vendedor, "GET", "/api/acceso/codigos"));
        });

        Caso("El jerárquico sólo lee pizarra y reportes; nada de ventas ni configuración", () =>
        {
            IsTrue(Permisos.Permite(Rol.Jerarquico, "GET", "/api/pizarra"));
            IsTrue(Permisos.Permite(Rol.Jerarquico, "GET", "/api/reportes/actual/exportar.csv"));
            IsTrue(Permisos.Permite(Rol.Jerarquico, "GET", "/api/carreras"));
            IsTrue(Permisos.Permite(Rol.Jerarquico, "GET", "/api/estado"));
            IsFalse(Permisos.Permite(Rol.Jerarquico, "POST", "/api/remates"));
            IsFalse(Permisos.Permite(Rol.Jerarquico, "POST", "/api/reportes/actual/imprimir-termico"));
            IsFalse(Permisos.Permite(Rol.Jerarquico, "PUT", "/api/configuracion"));
            IsFalse(Permisos.Permite(Rol.Jerarquico, "GET", "/api/boletos"));
        });

        Caso("Sin rol solo se puede consultar el acceso y entrar con un código", () =>
        {
            IsTrue(Permisos.Permite(Rol.Ninguno, "GET", "/api/acceso"));
            IsTrue(Permisos.Permite(Rol.Ninguno, "POST", "/api/acceso"));
            IsFalse(Permisos.Permite(Rol.Ninguno, "GET", "/api/estado"));
            IsFalse(Permisos.Permite(Rol.Pagadora, "POST", "/api/licencia"));
        });

        Caso("Un código da su rol (y, si es vendedor, su casilla); vacío o desconocido no da nada; sin código de pagadora la red entra como pagadora", () =>
        {
            var c = new CodigosDeAcceso
            {
                Administrador = "admin-1",
                Vendedores = new List<CodigoDeCasilla> { new() { Casilla = "Casilla Norte", Codigo = "vend-1" } },
            };
            AreEqual(new AccesoResuelto(Rol.Vendedor, "Casilla Norte"), Permisos.Resolver(c, " vend-1 "));
            AreEqual(new AccesoResuelto(Rol.Administrador, null), Permisos.Resolver(c, "admin-1"));
            IsTrue(Permisos.Resolver(c, "otro") is null);
            IsTrue(Permisos.Resolver(c, "") is null);
            IsTrue(Permisos.Resolver(new CodigosDeAcceso(), "") is null);
            AreEqual(new AccesoResuelto(Rol.Pagadora, null), Permisos.AccesoPorDefectoEnRed(c));
            c.Pagadoras.Add(new CodigoDeCasilla { Codigo = "pag-1" });
            AreEqual(new AccesoResuelto(Rol.Ninguno, null), Permisos.AccesoPorDefectoEnRed(c));
            AreEqual(new AccesoResuelto(Rol.Pagadora, null), Permisos.Resolver(c, "pag-1"), "sin casilla propia: ve todo, como siempre");
            c.Pagadoras.Add(new CodigoDeCasilla { Casilla = "Casilla Norte", Codigo = "pag-2" });
            AreEqual(new AccesoResuelto(Rol.Pagadora, "Casilla Norte"), Permisos.Resolver(c, "pag-2"), "con casilla propia, sólo la suya");
        });

        Caso("Una carpeta de datos vieja (un solo código de texto por rol) no pierde sus códigos al leerla con el formato nuevo", () =>
        {
            var viejo = """{"Pagadora":"pag-1","Vendedor":"vend-1","Administrador":"admin-1"}""";
            var codigos = AlmacenDeAccesos.Interpretar(viejo);
            AreEqual("admin-1", codigos.Administrador);
            AreEqual(1, codigos.Pagadoras.Count);
            AreEqual("pag-1", codigos.Pagadoras[0].Codigo);
            AreEqual("", codigos.Pagadoras[0].Casilla);
            AreEqual(1, codigos.Vendedores.Count);
            AreEqual("vend-1", codigos.Vendedores[0].Codigo);
            AreEqual("1", codigos.Vendedores[0].Casilla);
        });

        Caso("Las sesiones se crean, se cierran y se limpian todas juntas", () =>
        {
            var s = new SesionesDeAcceso();
            var t1 = s.Crear(new AccesoResuelto(Rol.Vendedor, "Casilla Norte")); var t2 = s.Crear(new AccesoResuelto(Rol.Administrador, null));
            AreEqual(new AccesoResuelto(Rol.Vendedor, "Casilla Norte"), s.Buscar(t1));
            s.Cerrar(t1);
            IsTrue(s.Buscar(t1) is null);
            s.CerrarTodas();
            IsTrue(s.Buscar(t2) is null);
            IsTrue(s.Buscar("inventado") is null);
        });
    }
}
