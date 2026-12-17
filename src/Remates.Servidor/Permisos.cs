using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Remates.Almacen;

namespace Remates.Servidor;

/// <summary>
/// Quién puede hacer qué. La PC donde corre el sistema es siempre
/// Administrador. Quien se conecta por red es Pagadora (solo esa pestaña)
/// salvo que escriba el código de otro rol; y si la pagadora tiene su
/// propio código configurado, sin él no ve nada (rol Ninguno).
/// </summary>
public enum Rol { Ninguno, Pagadora, Vendedor, Jerarquico, Administrador }

/// <summary>
/// Lo que da un código de acceso: el rol, y si es un Vendedor o una
/// Pagadora con casilla propia, cuál (para forzarla en cada venta o
/// restringir qué boletos ve/cobra, sin confiar en lo que mande la
/// pantalla). Null = sin restricción de casilla.
/// </summary>
public sealed record AccesoResuelto(Rol Rol, string? Casilla);

public static class Permisos
{
    // Lo que usa la pestaña Pagadora.
    private static readonly (string Metodo, Regex Ruta)[] DePagadora =
    {
        ("GET",  new(@"^/api/boletos/[^/]+$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/boletos/[^/]+/pagar$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/boletos/[^/]+/comprobante-pago$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/boletos/[^/]+/comprobante-pago-termico$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/pagos/lote$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/pagos/lote/comprobante$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/pagos/lote/comprobante-termico$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/admin/impresoras$", RegexOptions.IgnoreCase)),
    };

    // Lo que usan las pestañas Venta y Boletos.
    private static readonly (string Metodo, Regex Ruta)[] DeVendedor =
    {
        ("GET",  new(@"^/api/carreras(/\d+)?$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/resumen$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/remates$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/remates$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/remates/\d+/cancelar$", RegexOptions.IgnoreCase)),
        ("PUT",  new(@"^/api/remates/\d+/retencion$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/remates/\d+/tickets$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/remates/\d+/ticket-termico(-por-caja)?$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/boletos$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/boletos/[^/]+$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/boletos/[^/]+/ticket$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/boletos/[^/]+/ticket-termico(-por-caja)?$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/boletos/[^/]+/cancelar$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/admin/impresoras$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/reportes(/.*)?$", RegexOptions.IgnoreCase)),
    };

    // Para todos (incluso sin rol): saber qué rol se tiene, entrar con un código, salir.
    private static readonly (string Metodo, Regex Ruta)[] ParaTodos =
    {
        ("GET",  new(@"^/api/acceso$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/acceso$", RegexOptions.IgnoreCase)),
        ("POST", new(@"^/api/acceso/salir$", RegexOptions.IgnoreCase)),
        ("GET",  new(@"^/api/licencia$", RegexOptions.IgnoreCase)),
    };

    // Lo básico que la pantalla necesita para arrancar, con cualquier rol.
    private static readonly (string Metodo, Regex Ruta)[] Basico =
    {
        ("GET", new(@"^/api/estado$", RegexOptions.IgnoreCase)),
        ("GET", new(@"^/api/configuracion$", RegexOptions.IgnoreCase)),
    };

    // Lo que ve el rol Jerárquico: sólo lectura, pizarra y reportes.
    private static readonly (string Metodo, Regex Ruta)[] DeJerarquico =
    {
        ("GET", new(@"^/api/pizarra$", RegexOptions.IgnoreCase)),
        ("GET", new(@"^/api/carreras(/\d+)?$", RegexOptions.IgnoreCase)),
        ("GET", new(@"^/api/reportes(/.*)?$", RegexOptions.IgnoreCase)),
    };

    public static bool Permite(Rol rol, string metodo, string ruta)
    {
        if (rol == Rol.Administrador) return true;
        ruta = ruta.Length > 1 ? ruta.TrimEnd('/') : ruta;
        if (Coincide(ParaTodos, metodo, ruta)) return true;
        return rol switch
        {
            Rol.Pagadora => Coincide(Basico, metodo, ruta) || Coincide(DePagadora, metodo, ruta),
            Rol.Vendedor => Coincide(Basico, metodo, ruta) || Coincide(DeVendedor, metodo, ruta),
            Rol.Jerarquico => Coincide(Basico, metodo, ruta) || Coincide(DeJerarquico, metodo, ruta),
            _ => false,
        };
    }

    private static bool Coincide((string Metodo, Regex Ruta)[] reglas, string metodo, string ruta) =>
        reglas.Any(r => string.Equals(r.Metodo, metodo, StringComparison.OrdinalIgnoreCase) && r.Ruta.IsMatch(ruta));

    /// <summary>Las pestañas (data-seccion) que ve cada rol, en orden.</summary>
    public static string[] Pestanas(Rol rol) => rol switch
    {
        Rol.Administrador => new[] { "venta", "boletos", "carreras", "pagadora", "reportes", "pizarra", "configuracion" },
        Rol.Vendedor => new[] { "venta", "boletos", "reportes" },
        Rol.Pagadora => new[] { "pagadora" },
        Rol.Jerarquico => new[] { "pizarra", "reportes" },
        _ => Array.Empty<string>(),
    };

    public static string Nombre(Rol rol) => rol.ToString().ToLowerInvariant();

    /// <summary>Qué da un código (rol, y casilla si es un Vendedor). Compara a tiempo constante; un código vacío no habilita nada.</summary>
    public static AccesoResuelto? Resolver(CodigosDeAcceso codigos, string? ingresado)
    {
        ingresado = (ingresado ?? "").Trim();
        if (ingresado.Length == 0) return null;
        if (Igual(codigos.Administrador, ingresado)) return new(Rol.Administrador, null);
        if (Igual(codigos.Jerarquico, ingresado)) return new(Rol.Jerarquico, null);
        var casilla = codigos.Vendedores.FirstOrDefault(v => Igual(v.Codigo, ingresado));
        if (casilla is not null) return new(Rol.Vendedor, casilla.Casilla);
        var casillaPagadora = codigos.Pagadoras.FirstOrDefault(p => Igual(p.Codigo, ingresado));
        if (casillaPagadora is not null) return new(Rol.Pagadora, string.IsNullOrWhiteSpace(casillaPagadora.Casilla) ? null : casillaPagadora.Casilla);
        return null;
    }

    private static bool Igual(string? guardado, string ingresado)
    {
        guardado = (guardado ?? "").Trim();
        if (guardado.Length == 0) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(guardado), Encoding.UTF8.GetBytes(ingresado));
    }

    /// <summary>El acceso de quien no escribió ningún código: Pagadora, salvo que la pagadora tenga su propio código.</summary>
    public static AccesoResuelto AccesoPorDefectoEnRed(CodigosDeAcceso codigos) =>
        codigos.Pagadoras.Count == 0 ? new(Rol.Pagadora, null) : new(Rol.Ninguno, null);
}

/// <summary>Sesiones de quienes entraron con un código: token al azar en una cookie → acceso. Viven en memoria.</summary>
public sealed class SesionesDeAcceso
{
    private readonly Dictionary<string, AccesoResuelto> _sesiones = new();
    private readonly object _candado = new();

    public string Crear(AccesoResuelto acceso)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        lock (_candado) _sesiones[token] = acceso;
        return token;
    }

    public AccesoResuelto? Buscar(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        lock (_candado) return _sesiones.TryGetValue(token, out var acceso) ? acceso : null;
    }

    public void Cerrar(string? token)
    {
        if (string.IsNullOrEmpty(token)) return;
        lock (_candado) _sesiones.Remove(token);
    }

    /// <summary>Al cambiar los códigos, todos los que entraron por red tienen que volver a identificarse.</summary>
    public void CerrarTodas()
    {
        lock (_candado) _sesiones.Clear();
    }
}
