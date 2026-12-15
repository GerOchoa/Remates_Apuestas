namespace Remates.Tests;

/// <summary>
/// Corredor de tests mínimo y sin dependencias: este entorno de
/// desarrollo tiene bloqueado nuget.org, así que xUnit/NUnit no se
/// pueden usar. Cada test es un Caso("qué prueba", () => { ... }) y
/// migrarlo a xUnit el día que haga falta es mecánico.
/// </summary>
public static class MiniTest
{
    private static int _ok, _fallidos;
    private static string _grupo = "";

    public static void Grupo(string nombre)
    {
        _grupo = nombre;
        Console.WriteLine();
        Console.WriteLine(nombre);
    }

    public static void Caso(string descripcion, Action prueba)
    {
        try
        {
            prueba();
            _ok++;
            Console.WriteLine($"  OK   {descripcion}");
        }
        catch (Exception ex)
        {
            _fallidos++;
            Console.WriteLine($"  FALLA {descripcion}");
            Console.WriteLine($"         {ex.GetType().Name}: {ex.Message}");
            if (ex.StackTrace is { } stack)
            {
                var linea = stack.Split('\n').FirstOrDefault(l => l.Contains("Tests"))?.Trim();
                if (linea is not null) Console.WriteLine($"         {linea}");
            }
        }
    }

    public static void AreEqual<T>(T esperado, T obtenido, string? detalle = null)
    {
        if (!EqualityComparer<T>.Default.Equals(esperado, obtenido))
            throw new Exception($"Esperaba <{esperado}> y obtuve <{obtenido}>{(detalle is null ? "" : $" — {detalle}")}");
    }

    public static void IsTrue(bool condicion, string? detalle = null)
    {
        if (!condicion) throw new Exception($"Esperaba que fuera verdadero{(detalle is null ? "" : $" — {detalle}")}");
    }

    public static void IsFalse(bool condicion, string? detalle = null) => IsTrue(!condicion, detalle);

    public static TExcepcion Lanza<TExcepcion>(Action accion) where TExcepcion : Exception
    {
        try
        {
            accion();
        }
        catch (TExcepcion ex)
        {
            return ex;
        }
        catch (Exception otra)
        {
            throw new Exception($"Esperaba {typeof(TExcepcion).Name} pero salió {otra.GetType().Name}: {otra.Message}");
        }
        throw new Exception($"Esperaba que lanzara {typeof(TExcepcion).Name} y no lanzó nada.");
    }

    public static int Resumen()
    {
        Console.WriteLine();
        Console.WriteLine(new string('=', 60));
        Console.WriteLine($"Total: {_ok + _fallidos}   OK: {_ok}   Fallidos: {_fallidos}");
        return _fallidos == 0 ? 0 : 1;
    }
}
