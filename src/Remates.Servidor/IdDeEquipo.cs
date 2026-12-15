using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace Remates.Servidor;

/// <summary>
/// Identificador de ESTA PC para atar una licencia (ver
/// <c>Remates.Dominio.LicenciaDeEquipo</c>) a un equipo puntual, de forma
/// intransferible — copiar la carpeta de datos o la licencia a otra PC no
/// sirve, porque ahí el ID da distinto.
///
/// En Windows se calcula a partir del "MachineGuid" (un identificador que
/// Windows genera solo en la instalación, en el registro, y que no cambia
/// mientras no se reinstale). Se lee sin ningún paquete NuGet, con P/Invoke
/// directo a advapi32.dll — es una clave que cualquier usuario puede leer
/// (no hace falta ser administrador).
///
/// Si no se puede leer (no es Windows, o la clave no está) se usa, en su
/// lugar, un identificador propio que se genera una sola vez y se guarda en
/// "datos/id-equipo.txt": sigue siendo estable entre reinicios, aunque ya no
/// esté atado al propio Windows.
///
/// El ID que se muestra es sólo un hash corto (SHA-256, acortado y en
/// Base32 "de Crockford") — no expone el MachineGuid real.
/// </summary>
public static class IdDeEquipo
{
    // Mismo alfabeto que Remates.Dominio.CodigoDeUso: sin I, L, O, U (se confunden tipeando).
    private const string Alfabeto = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private static string? _cache;

    public static string Obtener(string carpetaDatos)
    {
        if (_cache is not null) return _cache;

        var semilla = LeerMachineGuid() ?? LeerOCrearFallback(carpetaDatos);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(semilla));
        return _cache = FormatearId(hash);
    }

    /// <summary>"97B8-523A-DE71-7A5B" — 16 caracteres de un hash, agrupados cada 4 para que sea más fácil de leer y copiar.</summary>
    private static string FormatearId(byte[] hash)
    {
        var codigo = CodificarBase32(hash)[..16];
        return string.Join("-", Enumerable.Range(0, 4).Select(i => codigo.Substring(i * 4, 4)));
    }

    private static string CodificarBase32(byte[] datos)
    {
        var salida = new StringBuilder();
        long buffer = 0;
        int bitsEnBuffer = 0;
        foreach (var b in datos)
        {
            buffer = (buffer << 8) | b;
            bitsEnBuffer += 8;
            while (bitsEnBuffer >= 5)
            {
                bitsEnBuffer -= 5;
                salida.Append(Alfabeto[(int)(buffer >> bitsEnBuffer) & 0b11111]);
            }
        }
        if (bitsEnBuffer > 0) salida.Append(Alfabeto[(int)(buffer << (5 - bitsEnBuffer)) & 0b11111]);
        return salida.ToString();
    }

    private static string? LeerMachineGuid()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            if (RegOpenKeyEx(HKEY_LOCAL_MACHINE, @"SOFTWARE\Microsoft\Cryptography", 0, KEY_READ | KEY_WOW64_64KEY, out var llave) != 0)
                return null;
            try
            {
                var buffer = new byte[256];
                var tamano = buffer.Length;
                if (RegQueryValueEx(llave, "MachineGuid", IntPtr.Zero, out var tipo, buffer, ref tamano) != 0 || tipo != REG_SZ)
                    return null;
                // REG_SZ viene en UTF-16, terminado en \0.
                var texto = Encoding.Unicode.GetString(buffer, 0, tamano).TrimEnd('\0');
                return string.IsNullOrWhiteSpace(texto) ? null : texto;
            }
            finally
            {
                RegCloseKey(llave);
            }
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Equipos sin MachineGuid legible (Linux/macOS, o un Windows raro): un id propio, generado una vez y guardado.</summary>
    private static string LeerOCrearFallback(string carpetaDatos)
    {
        Directory.CreateDirectory(carpetaDatos);
        var ruta = Path.Combine(carpetaDatos, "id-equipo.txt");
        try
        {
            if (File.Exists(ruta))
            {
                var guardado = File.ReadAllText(ruta).Trim();
                if (!string.IsNullOrWhiteSpace(guardado)) return guardado;
            }
        }
        catch (IOException) { /* se genera uno nuevo si no se pudo leer */ }

        var nuevo = Guid.NewGuid().ToString();
        try { File.WriteAllText(ruta, nuevo); } catch (IOException) { /* queda sólo en memoria para esta corrida */ }
        return nuevo;
    }

    // ----------------------------------------------------------- P/Invoke

    private static readonly IntPtr HKEY_LOCAL_MACHINE = unchecked((IntPtr)0x80000002);
    private const int KEY_READ = 0x20019;
    private const int KEY_WOW64_64KEY = 0x0100;
    private const int REG_SZ = 1;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyEx(IntPtr hKey, string subKey, int ulOptions, int samDesired, out IntPtr hkResult);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueEx(IntPtr hKey, string valueName, IntPtr reserved, out int type, byte[] data, ref int dataSize);

    [DllImport("advapi32.dll")]
    private static extern int RegCloseKey(IntPtr hKey);
}
