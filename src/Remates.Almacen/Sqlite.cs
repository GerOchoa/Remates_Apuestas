using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Text;

[assembly: InternalsVisibleTo("Remates.Tests")]

namespace Remates.Almacen;

// =====================================================================
// Envoltorio mínimo de SQLite por P/Invoke, SIN paquetes NuGet.
//
// Usa la librería SQLite que ya trae el sistema operativo:
//   Windows 10/11 -> winsqlite3.dll (viene con Windows)
//   Linux         -> libsqlite3.so.0
//   macOS         -> libsqlite3.dylib
// Se puede forzar otra con la variable REMATES_SQLITE (ruta completa) o
// dejando un sqlite3.dll junto al ejecutable. Si algún día se prefiere
// Microsoft.Data.Sqlite, sólo hay que reemplazar esta clase.
// Sólo se usan funciones antiguas de SQLite (sin UPSERT ni RETURNING)
// para funcionar también con el winsqlite3 de Windows 10 viejos.
// =====================================================================

internal sealed class ErrorDeSqlite : Exception
{
    public int Codigo { get; }
    public ErrorDeSqlite(int codigo, string mensaje) : base($"SQLite ({codigo}): {mensaje}") => Codigo = codigo;
}

internal static class SqliteNativo
{
    private const string Biblioteca = "sqlite3";
    private static IntPtr _cargada;

    static SqliteNativo()
    {
        try { NativeLibrary.SetDllImportResolver(typeof(SqliteNativo).Assembly, Resolver); }
        catch (InvalidOperationException) { /* ya estaba definido */ }
    }

    private static IntPtr Resolver(string nombre, Assembly ensamblado, DllImportSearchPath? ruta)
    {
        if (nombre != Biblioteca) return IntPtr.Zero;
        if (_cargada != IntPtr.Zero) return _cargada;

        var candidatos = new List<string>();
        var manual = Environment.GetEnvironmentVariable("REMATES_SQLITE");
        if (!string.IsNullOrWhiteSpace(manual)) candidatos.Add(manual);

        if (OperatingSystem.IsWindows())
        {
            candidatos.Add(Path.Combine(AppContext.BaseDirectory, "sqlite3.dll"));
            candidatos.Add("winsqlite3");
            candidatos.Add("sqlite3");
        }
        else if (OperatingSystem.IsMacOS())
        {
            candidatos.Add("/usr/lib/libsqlite3.dylib");
            candidatos.Add("libsqlite3.dylib");
        }
        else
        {
            candidatos.Add("libsqlite3.so.0");
            candidatos.Add("libsqlite3.so");
            candidatos.Add("sqlite3");
        }

        foreach (var candidato in candidatos)
            if (NativeLibrary.TryLoad(candidato, out var manejador))
                return _cargada = manejador;

        throw new DllNotFoundException(
            "No se encontró la librería SQLite del sistema (se buscó: " + string.Join(", ", candidatos) + "). " +
            "En Windows 10/11 debería estar winsqlite3.dll; si no, copiá sqlite3.dll junto al ejecutable " +
            "o indicá su ruta en la variable de entorno REMATES_SQLITE.");
    }

    public const int Fila = 100, Hecho = 101;
    public const int AbrirLeerEscribir = 0x2, AbrirCrear = 0x4, AbrirMutexCompleto = 0x10000;

    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_open_v2(byte[] nombre, out IntPtr bd, int opciones, IntPtr vfs);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_close_v2(IntPtr bd);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_busy_timeout(IntPtr bd, int milisegundos);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr sqlite3_errmsg(IntPtr bd);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_exec(IntPtr bd, byte[] sql, IntPtr callback, IntPtr argumento, IntPtr mensaje);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern long sqlite3_last_insert_rowid(IntPtr bd);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_prepare_v2(IntPtr bd, byte[] sql, int bytes, out IntPtr sentencia, IntPtr resto);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_step(IntPtr sentencia);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_reset(IntPtr sentencia);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_clear_bindings(IntPtr sentencia);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_finalize(IntPtr sentencia);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_bind_text(IntPtr sentencia, int indice, byte[] texto, int bytes, IntPtr destructor);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_bind_int64(IntPtr sentencia, int indice, long valor);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_bind_null(IntPtr sentencia, int indice);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_column_type(IntPtr sentencia, int columna);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern long sqlite3_column_int64(IntPtr sentencia, int columna);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern IntPtr sqlite3_column_text(IntPtr sentencia, int columna);
    [DllImport(Biblioteca, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sqlite3_column_bytes(IntPtr sentencia, int columna);
}

/// <summary>
/// Una conexión. NO es segura entre hilos: quien la use (AlmacenSql) tiene
/// que serializar los accesos con su propio candado.
/// </summary>
internal sealed class BaseSqlite : IDisposable
{
    private IntPtr _bd;
    private readonly Dictionary<string, Sentencia> _sentencias = new();

    public BaseSqlite(string ruta)
    {
        var rc = SqliteNativo.sqlite3_open_v2(Utf8(ruta), out _bd,
            SqliteNativo.AbrirLeerEscribir | SqliteNativo.AbrirCrear | SqliteNativo.AbrirMutexCompleto, IntPtr.Zero);
        if (rc != 0)
        {
            var mensaje = _bd != IntPtr.Zero ? MensajeDeError() : "no se pudo abrir la base";
            if (_bd != IntPtr.Zero) SqliteNativo.sqlite3_close_v2(_bd);
            _bd = IntPtr.Zero;
            throw new ErrorDeSqlite(rc, $"{mensaje} ({ruta})");
        }
        SqliteNativo.sqlite3_busy_timeout(_bd, 5000);
    }

    internal IntPtr Manejador => _bd;

    internal static byte[] Utf8(string texto) => Encoding.UTF8.GetBytes(texto + "\0");

    internal string MensajeDeError() => Marshal.PtrToStringUTF8(SqliteNativo.sqlite3_errmsg(_bd)) ?? "error desconocido";

    internal ErrorDeSqlite Error(int codigo) => new(codigo, MensajeDeError());

    /// <summary>Ejecuta SQL sin parámetros (pragmas, DDL, BEGIN/COMMIT...).</summary>
    public void Ejecutar(string sql)
    {
        var rc = SqliteNativo.sqlite3_exec(_bd, Utf8(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        if (rc != 0) throw Error(rc);
    }

    private Sentencia Preparada(string sql)
    {
        if (!_sentencias.TryGetValue(sql, out var s))
            _sentencias[sql] = s = new Sentencia(this, sql);
        return s;
    }

    /// <summary>Ejecuta un INSERT/UPDATE/DELETE con parámetros posicionales (?).</summary>
    public void Ejecutar(string sql, params object?[] parametros)
    {
        var s = Preparada(sql);
        try
        {
            s.Atar(parametros);
            while (s.Siguiente()) { }
        }
        finally { s.Reiniciar(); }
    }

    /// <summary>Lee todas las filas de una consulta.</summary>
    public List<T> Consultar<T>(string sql, Func<Sentencia, T> leer, params object?[] parametros)
    {
        var s = Preparada(sql);
        var resultado = new List<T>();
        try
        {
            s.Atar(parametros);
            while (s.Siguiente()) resultado.Add(leer(s));
        }
        finally { s.Reiniciar(); }
        return resultado;
    }

    public long Escalar(string sql, params object?[] parametros) =>
        Consultar(sql, f => f.Entero(0), parametros).FirstOrDefault();

    public long UltimoId() => SqliteNativo.sqlite3_last_insert_rowid(_bd);

    /// <summary>Todo o nada: si la acción tira, se deshace lo que hizo.</summary>
    public void Transaccion(Action accion)
    {
        Ejecutar("BEGIN IMMEDIATE");
        try
        {
            accion();
            Ejecutar("COMMIT");
        }
        catch
        {
            try { Ejecutar("ROLLBACK"); } catch { /* la transacción ya pudo haberse deshecho sola */ }
            throw;
        }
    }

    public void Dispose()
    {
        foreach (var s in _sentencias.Values) s.Dispose();
        _sentencias.Clear();
        if (_bd != IntPtr.Zero)
        {
            SqliteNativo.sqlite3_close_v2(_bd);
            _bd = IntPtr.Zero;
        }
    }
}

internal sealed class Sentencia : IDisposable
{
    private static readonly IntPtr Transitorio = new(-1);   // SQLITE_TRANSIENT: SQLite copia el texto
    private readonly BaseSqlite _bd;
    private IntPtr _h;

    public Sentencia(BaseSqlite bd, string sql)
    {
        _bd = bd;
        var rc = SqliteNativo.sqlite3_prepare_v2(bd.Manejador, BaseSqlite.Utf8(sql), -1, out _h, IntPtr.Zero);
        if (rc != 0) throw new ErrorDeSqlite(rc, $"{bd.MensajeDeError()} en: {sql}");
    }

    public void Reiniciar()
    {
        if (_h == IntPtr.Zero) return;
        SqliteNativo.sqlite3_reset(_h);
        SqliteNativo.sqlite3_clear_bindings(_h);
    }

    /// <summary>
    /// Ata los parámetros. Texto, números, bool, decimal (como texto, sin
    /// perder decimales), fechas (ISO) y enums (por nombre); null = NULL.
    /// </summary>
    public void Atar(object?[] parametros)
    {
        for (var i = 0; i < parametros.Length; i++)
        {
            var indice = i + 1;
            var rc = parametros[i] switch
            {
                null => SqliteNativo.sqlite3_bind_null(_h, indice),
                string t => Texto(indice, t),
                int n => SqliteNativo.sqlite3_bind_int64(_h, indice, n),
                long n => SqliteNativo.sqlite3_bind_int64(_h, indice, n),
                bool b => SqliteNativo.sqlite3_bind_int64(_h, indice, b ? 1 : 0),
                decimal d => Texto(indice, d.ToString(CultureInfo.InvariantCulture)),
                DateTimeOffset f => Texto(indice, f.ToString("o", CultureInfo.InvariantCulture)),
                DateOnly f => Texto(indice, f.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
                Enum e => Texto(indice, e.ToString()),
                var otro => throw new ArgumentException($"Tipo de parámetro no soportado: {otro.GetType().Name}"),
            };
            if (rc != 0) throw _bd.Error(rc);
        }
    }

    private int Texto(int indice, string texto)
    {
        var bytes = Encoding.UTF8.GetBytes(texto);
        // Un arreglo vacío puede pasar como puntero nulo (= NULL en SQLite): se manda uno de 1 byte con largo 0.
        return SqliteNativo.sqlite3_bind_text(_h, indice, bytes.Length == 0 ? new byte[1] : bytes, bytes.Length, Transitorio);
    }

    /// <summary>Avanza una fila. true = hay fila; false = terminó.</summary>
    public bool Siguiente()
    {
        var rc = SqliteNativo.sqlite3_step(_h);
        if (rc == SqliteNativo.Fila) return true;
        if (rc == SqliteNativo.Hecho) return false;
        throw _bd.Error(rc);
    }

    public bool EsNulo(int columna) => SqliteNativo.sqlite3_column_type(_h, columna) == 5;

    public long Entero(int columna) => SqliteNativo.sqlite3_column_int64(_h, columna);

    public string? Texto(int columna)
    {
        if (EsNulo(columna)) return null;
        var puntero = SqliteNativo.sqlite3_column_text(_h, columna);
        var largo = SqliteNativo.sqlite3_column_bytes(_h, columna);
        return puntero == IntPtr.Zero ? "" : Marshal.PtrToStringUTF8(puntero, largo);
    }

    public decimal Decimal(int columna) =>
        Texto(columna) is { Length: > 0 } t ? decimal.Parse(t, NumberStyles.Number, CultureInfo.InvariantCulture) : 0m;

    public decimal? DecimalONulo(int columna) => EsNulo(columna) ? null : Decimal(columna);

    public DateTimeOffset Fecha(int columna) => DateTimeOffset.Parse(Texto(columna)!, CultureInfo.InvariantCulture);

    public DateTimeOffset? FechaONula(int columna) => EsNulo(columna) ? null : Fecha(columna);

    public void Dispose()
    {
        if (_h == IntPtr.Zero) return;
        SqliteNativo.sqlite3_finalize(_h);
        _h = IntPtr.Zero;
    }
}
