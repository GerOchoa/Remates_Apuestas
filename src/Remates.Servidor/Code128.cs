namespace Remates.Servidor;

/// <summary>
/// Implementación propia de la codificación CODE128 (Code Set B), sin
/// depender de ninguna librería externa — ni de que la impresora
/// "entienda" el símbolo ella sola. Dado un texto, calcula la secuencia
/// de anchos de módulo (alternando barra/espacio, siempre empezando en
/// barra) que lo representa.
///
/// Las anchuras de cada símbolo (tabla de 107 valores) son el estándar
/// público CODE128 (ISO/IEC 15417) — no es contenido de terceros con
/// derechos de autor, es una tabla de codificación técnica (la misma
/// que se puede consultar, por ejemplo, en el artículo de Wikipedia
/// sobre Code 128). El resultado se verificó decodificándolo con un
/// lector real (pyzbar) antes de usarlo acá.
///
/// Por qué una implementación propia en vez de mandarle el texto crudo
/// a la impresora térmica (como hacía antes, con el comando nativo
/// <c>GS k</c> + el prefijo "{B"): en una impresora real (Seiton) se
/// encontró que el firmware, al auto-detectar corridas largas de
/// dígitos (como "000001"), cambiaba de subconjunto (B→C) por su
/// cuenta — y lo hacía mal, corriendo el resto del símbolo y haciendo
/// que el guion del número de boleto se leyera como un apóstrofo al
/// escanearlo. Calculando acá mismo los códigos (siempre en Code Set
/// B, sin cambios de subconjunto) y mandándolos como una imagen rasterizada
/// (<see cref="EscPos.CodigoDeBarras"/>) en vez de dejar que la
/// impresora "interprete" el símbolo, se evita por completo esa lógica
/// de auto-detección — y el mismo cálculo sirve también para dibujar el
/// código como SVG en el ticket que se imprime por el navegador
/// (<see cref="Code128Svg"/>).
/// </summary>
public static class Code128
{
    // Value -> ancho de sus 6 módulos (barra,espacio,barra,espacio,barra,espacio),
    // salvo el último valor (106 = Stop) que tiene 7 (termina en una barra extra).
    private static readonly string[] Anchos =
    {
        "212222", "222122", "222221", "121223", "121322", "131222", "122213", "122312", "132212", "221213",
        "221312", "231212", "112232", "122132", "122231", "113222", "123122", "123221", "223211", "221132",
        "221231", "213212", "223112", "312131", "311222", "321122", "321221", "312212", "322112", "322211",
        "212123", "212321", "232121", "111323", "131123", "131321", "112313", "132113", "132311", "211313",
        "231113", "231311", "112133", "112331", "132131", "113123", "113321", "133121", "313121", "211331",
        "231131", "213113", "213311", "213131", "311123", "311321", "331121", "312113", "312311", "332111",
        "314111", "221411", "431111", "111224", "111422", "121124", "121421", "141122", "141221", "112214",
        "112412", "122114", "122411", "142112", "142211", "241211", "221114", "413111", "241112", "134111",
        "111242", "121142", "121241", "114212", "124112", "124211", "411212", "421112", "421211", "212141",
        "214121", "412121", "111143", "111341", "131141", "114113", "114311", "411113", "411311", "113141",
        "114131", "311141", "411131", "211412", "211214", "211232", "2331112",
    };

    private const int StartB = 104;
    private const int Stop = 106;

    /// <summary>
    /// Zona de silencio mínima a cada lado del código, en módulos — la
    /// exige el estándar para que el lector lo distinga del resto del
    /// ticket.
    /// </summary>
    public const int MargenModulos = 10;

    /// <summary>
    /// Calcula la secuencia de anchos de módulo de las barras/espacios
    /// del símbolo (SIN el margen/zona de silencio — eso lo agrega cada
    /// dibujante aparte, con <see cref="MargenModulos"/>) para
    /// <paramref name="texto"/>, codificado siempre en Code Set B —
    /// nunca cambia de subconjunto, a propósito (ver la nota de la
    /// clase). El primer ancho de la lista siempre es una barra, el
    /// segundo un espacio, y así alternando. Sólo admite ASCII
    /// imprimible (32-126); cualquier otro carácter se reemplaza por
    /// "?" en vez de romper la impresión.
    /// </summary>
    public static List<int> AnchosDe(string texto)
    {
        texto ??= "";

        var codigos = new List<int> { StartB };
        foreach (var c in texto)
            codigos.Add(c is >= (char)32 and <= (char)126 ? c - 32 : '?' - 32);

        var checksum = 0;
        for (var i = 1; i < codigos.Count; i++) checksum += codigos[i] * i;
        checksum = (codigos[0] + checksum) % 103;
        codigos.Add(checksum);
        codigos.Add(Stop);

        var anchos = new List<int>();
        foreach (var codigo in codigos)
            foreach (var d in Anchos[codigo])
                anchos.Add(d - '0');

        return anchos;
    }
}
