using System.Security.Cryptography;
using System.Text;

namespace Remates.Dominio;

/// <summary>
/// Código de uso por tiempo — el "MVP" antes de tener login de verdad.
/// No hay usuarios ni contraseñas: un único código habilita la
/// aplicación entera hasta una fecha de vencimiento. El código se valida
/// sin necesitar internet (la fecha y una firma van adentro del propio
/// código), así que encaja con el resto del sistema, que ya funciona
/// sin depender de la red.
///
/// LIMITACIÓN A PROPÓSITO, para que quede clara: la firma es simétrica
/// (HMAC con un secreto adentro del propio programa). Alguien que
/// desarme el ejecutable podría encontrar el secreto y generar códigos
/// propios. Para esta etapa (fricción para un uso de prueba con tiempo,
/// no seguridad fuerte tipo licencia comercial) alcanza; el día que haga
/// falta más, esto se reemplaza por un login de verdad.
///
/// Cada código es ÚNICO (lleva un número al azar, así que generar dos
/// veces para la misma fecha da dos códigos distintos) y de UN SOLO USO:
/// la aplicación recuerda la "serie" de cada código que activó y no deja
/// activarlo de nuevo. Los códigos de la versión anterior (sin esa serie)
/// ya no sirven.
///
/// El código lo genera SÓLO la herramienta separada
/// <c>src/Remates.GeneradorDeCodigos</c> — no se expone ningún endpoint
/// ni pantalla para generar códigos dentro de la aplicación que se le
/// entrega al cliente.
/// </summary>
public static class CodigoDeUso
{
    // Cambiar este secreto invalida todos los códigos ya generados. Si
    // se cambia, hay que volver a generar y entregar códigos nuevos.
    private const string Secreto = "Remates-Calcuta-Codigo-De-Uso-2026-v2";

    private const int LargoPayload = 5;

    private static readonly DateOnly Epoca = new(2026, 1, 1);

    // Alfabeto de Crockford (32 caracteres, para que cada grupo de 5 bits
    // tenga siempre un carácter): saca I, L, O y U porque se confunden
    // tipeando (con 1, con 0, entre sí), pero mantiene 0 y 1.
    private const string Alfabeto = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    /// <param name="Serie">Identificador único del código (fecha + número al azar): sirve para saber si ya se usó.</param>
    public sealed record ResultadoValidacion(bool Valido, DateOnly? Expira, string Mensaje, string? Serie = null)
    {
        public bool Vigente => Valido && Expira is { } f && f >= DateOnly.FromDateTime(DateTime.Now);
    }

    /// <summary>Genera un código válido hasta el final del día indicado (inclusive).</summary>
    public static string Generar(DateOnly expira)
    {
        var dias = expira.DayNumber - Epoca.DayNumber;
        ErrorDeNegocio.SiNo(dias is >= 0 and <= ushort.MaxValue, "La fecha de vencimiento está fuera de rango.");

        // 2 bytes de fecha + 3 bytes al azar (la serie), y 3 de firma.
        var payload = new byte[LargoPayload];
        payload[0] = (byte)(dias >> 8);
        payload[1] = (byte)dias;
        RandomNumberGenerator.Fill(payload.AsSpan(2));

        var mac = Mac(payload);
        var paquete = new byte[LargoPayload + 3];
        Array.Copy(payload, paquete, LargoPayload);
        Array.Copy(mac, 0, paquete, LargoPayload, 3);

        var codigo = CodificarBase32(paquete);
        return codigo[..4] + "-" + codigo[4..8] + "-" + codigo[8..];
    }

    /// <summary>Valida un código escrito a mano: acepta mayúsculas/minúsculas, espacios y guiones de más.</summary>
    public static ResultadoValidacion Validar(string? codigoIngresado)
    {
        var limpio = new string((codigoIngresado ?? "")
            .Where(c => !char.IsWhiteSpace(c) && c != '-')
            .Select(char.ToUpperInvariant)
            .ToArray());

        if (limpio.Length == 0) return new ResultadoValidacion(false, null, "Escribí el código de uso.");

        byte[] paquete;
        try
        {
            paquete = DecodificarBase32(limpio);
        }
        catch
        {
            return new ResultadoValidacion(false, null, "El código no es válido.");
        }

        if (paquete.Length != LargoPayload + 3) return new ResultadoValidacion(false, null, "El código no es válido.");

        var payload = paquete[..LargoPayload];
        var macRecibido = paquete[LargoPayload..];
        var macEsperado = Mac(payload)[..3];

        if (!CryptographicOperations.FixedTimeEquals(macRecibido, macEsperado))
            return new ResultadoValidacion(false, null, "El código no es válido.");

        var dias = (payload[0] << 8) | payload[1];
        var expira = Epoca.AddDays(dias);
        var serie = Convert.ToHexString(payload);

        if (expira < DateOnly.FromDateTime(DateTime.Now))
            return new ResultadoValidacion(true, expira, $"El código venció el {expira:dd/MM/yyyy}.", serie);

        return new ResultadoValidacion(true, expira, $"Código válido hasta el {expira:dd/MM/yyyy}.", serie);
    }

    private static byte[] Mac(byte[] payload)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(Secreto));
        return hmac.ComputeHash(payload);
    }

    private static string CodificarBase32(byte[] datos)
    {
        // "buffer" tiene que aguantar hasta 5 bytes (40 bits) enteros antes
        // de vaciarse de a 5 bits, así que un int de 32 bits se queda
        // corto (se pierden los bits de más arriba al desbordar).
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

    private static byte[] DecodificarBase32(string texto)
    {
        var bits = new List<bool>();
        foreach (var c in texto)
        {
            var indice = Alfabeto.IndexOf(c);
            if (indice < 0) throw new FormatException($"Carácter inválido: {c}");
            for (var i = 4; i >= 0; i--) bits.Add(((indice >> i) & 1) == 1);
        }

        var bytesCompletos = bits.Count / 8;
        var resultado = new byte[bytesCompletos];
        for (var i = 0; i < bytesCompletos; i++)
        {
            int valor = 0;
            for (var j = 0; j < 8; j++) valor = (valor << 1) | (bits[i * 8 + j] ? 1 : 0);
            resultado[i] = (byte)valor;
        }
        return resultado;
    }
}
