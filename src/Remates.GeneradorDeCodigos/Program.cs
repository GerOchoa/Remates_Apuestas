using Remates.Dominio;

// ===========================================================================
// Herramienta APARTE para generar códigos de uso — NO se distribuye con el
// sistema (no la copia "publicar-windows.bat" ni "iniciar.bat"; ver el
// comentario en Remates.Dominio.CodigoDeUso). La usa sólo el desarrollador
// para entregarle un código a cada cliente.
//
// Uso:
//   dotnet run --project src/Remates.GeneradorDeCodigos -- 30
//     → genera un código válido por 30 días desde hoy.
//
//   dotnet run --project src/Remates.GeneradorDeCodigos -- 2026-12-31
//     → genera un código válido hasta esa fecha (inclusive).
//
//   dotnet run --project src/Remates.GeneradorDeCodigos
//     → modo interactivo, pregunta la cantidad de días.
//
// Cada código sale distinto (aunque sea para la misma fecha) y sirve UNA
// sola vez: la aplicación no deja activar de nuevo uno ya usado.
// ===========================================================================

DateOnly expira;

if (args.Length > 0)
{
    expira = InterpretarArgumento(args[0]);
}
else
{
    Console.WriteLine("Generador de códigos de uso — Remates");
    Console.WriteLine();
    Console.Write("¿Cuántos días de vigencia (desde hoy)? ");
    var texto = Console.ReadLine();
    expira = InterpretarArgumento(texto ?? "");
}

var codigo = CodigoDeUso.Generar(expira);

Console.WriteLine();
Console.WriteLine($"  Código:  {codigo}");
Console.WriteLine($"  Válido hasta el {expira:dd/MM/yyyy} (inclusive) — de un solo uso");
Console.WriteLine();

static DateOnly InterpretarArgumento(string texto)
{
    texto = texto.Trim();

    if (DateOnly.TryParse(texto, out var fecha)) return fecha;

    if (int.TryParse(texto, out var dias) && dias > 0)
        return DateOnly.FromDateTime(DateTime.Now).AddDays(dias);

    throw new ArgumentException(
        $"No entendí '{texto}'. Escribí una cantidad de días (por ejemplo 30) o una fecha (por ejemplo 2026-12-31).");
}
