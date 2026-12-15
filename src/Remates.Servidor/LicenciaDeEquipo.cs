using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Remates.Dominio;

/// <summary>
/// Licencia atada a UN equipo puntual (archivo ".lic"), para distribuir a
/// clientes con la aplicación ofuscada. Reemplaza al <see cref="CodigoDeUso"/>
/// (que sigue andando, por compatibilidad con instalaciones ya activadas con
/// un código corto) con algo intransferible: el archivo lleva el "ID de
/// equipo" (ver <c>Remates.Servidor.IdDeEquipo</c>, calculado a partir del
/// MachineGuid de Windows) y sólo vale si coincide con el de la PC donde se
/// carga.
///
/// La firma es ECDSA (curva NIST P-256) sobre SHA-256, en formato "crudo"
/// r||s de 64 bytes (el que usa .NET por defecto, sin envoltorio ASN.1). Acá
/// sólo está la clave PÚBLICA — no alcanza para fabricar una licencia nueva,
/// sólo para comprobar una ya firmada. La clave PRIVADA la tiene sólo el
/// generador aparte, en Python (<c>herramientas/generador_licencias.py</c>),
/// que es quien no se distribuye con el sistema.
///
/// El archivo .lic es JSON: { "v": 1 o 2, "equipo": "...", "expira": "yyyy-MM-dd",
/// "serie": "...", "firma": "...(base64)...", "caracteristicas": "..." (sólo v2) }.
///
/// Lo que se firma, según la versión (tiene que coincidir EXACTO con lo que
/// arma el generador en Python):
///   v1: "v|equipo|expira|serie"
///   v2: "v|equipo|expira|serie|caracteristicas"
///
/// "v2" existe para sumar funciones vendibles aparte (hoy: "multicasilla")
/// sin tocar las licencias v1 ya entregadas: siguen firmadas y validando
/// igual que siempre, simplemente sin ninguna característica extra.
/// "caracteristicas" es una lista separada por comas (p.ej. "multicasilla"),
/// vacía si la licencia no agrega ninguna.
/// </summary>
public static class LicenciaDeEquipo
{
    /// <summary>Versiones de formato que esta versión de la aplicación sabe validar.</summary>
    private static readonly HashSet<int> VersionesAceptadas = new() { 1, 2 };

    // Clave pública del par de producción (generada una sola vez con
    // "generador_licencias.py generar-claves"). Cambiar esto invalida TODAS
    // las licencias ya entregadas — sólo se cambia si se perdió la clave
    // privada y hay que generar un par nuevo de cero.
    private const string ClavePublicaX = "97b8523ade7177a5b82f4be985da745e863332188c3604a651ce0900e4cb4aab";
    private const string ClavePublicaY = "549eab0e75a2c61c53832b331e9c512d9cdc54a5088035781c17ada662d67bf0";

    private static readonly JsonSerializerOptions OpcionesJson = new() { PropertyNameCaseInsensitive = true };

    /// <param name="Valido">La firma es correcta y el archivo está bien formado (no dice nada de PARA QUÉ equipo ni si venció).</param>
    /// <param name="EquipoCoincide">El "equipo" de la licencia es el de esta PC.</param>
    /// <param name="Caracteristicas">Lista separada por comas de las funciones extra que habilita (p.ej. "multicasilla"); vacía en una licencia v1 o sin ninguna.</param>
    public sealed record ResultadoLicenciaDeEquipo(bool Valido, bool EquipoCoincide, DateOnly? Expira, string Mensaje, string Caracteristicas = "")
    {
        public bool Vigente => Valido && EquipoCoincide && Expira is { } f && f >= DateOnly.FromDateTime(DateTime.Now);

        /// <summary>Si la licencia vigente incluye esta característica (p.ej. "multicasilla"). Nunca true si no está vigente.</summary>
        public bool Habilita(string caracteristica) =>
            Vigente && Caracteristicas.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Contains(caracteristica, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Un texto es un archivo de licencia (JSON) y no un código corto si, limpio de espacios, empieza con "{".</summary>
    public static bool EsFormato(string? texto) => (texto ?? "").TrimStart().StartsWith('{');

    public static ResultadoLicenciaDeEquipo Validar(string? textoLic, string idDeEquipoActual)
    {
        if (string.IsNullOrWhiteSpace(textoLic))
            return new ResultadoLicenciaDeEquipo(false, false, null, "Hace falta un archivo de licencia.");

        Payload? datos;
        byte[] firma;
        try
        {
            datos = JsonSerializer.Deserialize<Payload>(textoLic, OpcionesJson);
            if (datos is null || !VersionesAceptadas.Contains(datos.V)
                || string.IsNullOrWhiteSpace(datos.Equipo) || string.IsNullOrWhiteSpace(datos.Expira)
                || string.IsNullOrWhiteSpace(datos.Serie) || string.IsNullOrWhiteSpace(datos.Firma))
                return new ResultadoLicenciaDeEquipo(false, false, null, "El archivo de licencia no es válido.");

            firma = Convert.FromBase64String(datos.Firma);
            if (firma.Length != 64) return new ResultadoLicenciaDeEquipo(false, false, null, "El archivo de licencia no es válido.");
        }
        catch (Exception ex) when (ex is JsonException or FormatException)
        {
            return new ResultadoLicenciaDeEquipo(false, false, null, "El archivo de licencia no es válido.");
        }

        if (!DateOnly.TryParseExact(datos.Expira, "yyyy-MM-dd", null, System.Globalization.DateTimeStyles.None, out var expira))
            return new ResultadoLicenciaDeEquipo(false, false, null, "El archivo de licencia no es válido.");

        var caracteristicas = (datos.Caracteristicas ?? "").Trim();
        var mensaje = datos.V == 1
            ? Encoding.UTF8.GetBytes($"{datos.V}|{datos.Equipo}|{datos.Expira}|{datos.Serie}")
            : Encoding.UTF8.GetBytes($"{datos.V}|{datos.Equipo}|{datos.Expira}|{datos.Serie}|{caracteristicas}");

        bool firmaOk;
        try
        {
            using var ecdsa = ECDsa.Create(new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                Q = new ECPoint { X = Convert.FromHexString(ClavePublicaX), Y = Convert.FromHexString(ClavePublicaY) },
            });
            firmaOk = ecdsa.VerifyData(mensaje, firma, HashAlgorithmName.SHA256);
        }
        catch (CryptographicException)
        {
            firmaOk = false;
        }

        if (!firmaOk) return new ResultadoLicenciaDeEquipo(false, false, null, "El archivo de licencia no es válido.");

        var equipoCoincide = string.Equals(Normalizar(datos.Equipo), Normalizar(idDeEquipoActual), StringComparison.Ordinal);
        if (!equipoCoincide) return new ResultadoLicenciaDeEquipo(true, false, expira, "Esta licencia es para otro equipo.", caracteristicas);

        if (expira < DateOnly.FromDateTime(DateTime.Now))
            return new ResultadoLicenciaDeEquipo(true, true, expira, $"La licencia venció el {expira:dd/MM/yyyy}.", caracteristicas);

        return new ResultadoLicenciaDeEquipo(true, true, expira, $"Licencia válida hasta el {expira:dd/MM/yyyy}.", caracteristicas);
    }

    private static string Normalizar(string texto) => texto.Trim().ToUpperInvariant();

    private sealed record Payload([property: JsonPropertyName("v")] int V,
        [property: JsonPropertyName("equipo")] string Equipo,
        [property: JsonPropertyName("expira")] string Expira,
        [property: JsonPropertyName("serie")] string Serie,
        [property: JsonPropertyName("firma")] string Firma,
        [property: JsonPropertyName("caracteristicas")] string? Caracteristicas = null);
}
