using System.Text;
using System.Text.Json;

namespace Remates.Almacen;

/// <summary>
/// Guarda el código de uso cargado en un archivo aparte
/// ("datos/licencia.json"), separado del estado de la jornada: así no se
/// pierde cuando se hace "Reiniciar datos" para arrancar una jornada
/// nueva (el código de uso es de la instalación, no de la jornada).
///
/// Esta clase no valida nada — sólo guarda y devuelve el texto tal cual
/// se cargó. La validación (firma, vencimiento) la hace
/// Remates.Dominio.CodigoDeUso cada vez que hace falta, en el servidor.
/// </summary>
public sealed class AlmacenDeLicencia
{
    private readonly SemaphoreSlim _candado = new(1, 1);

    public string RutaLicencia { get; }

    public AlmacenDeLicencia(string carpetaDatos)
    {
        Directory.CreateDirectory(carpetaDatos);
        RutaLicencia = Path.Combine(carpetaDatos, "licencia.json");
    }

    public async Task<string?> LeerCodigoAsync()
    {
        await _candado.WaitAsync();
        try
        {
            if (!File.Exists(RutaLicencia)) return null;

            var contenido = await File.ReadAllTextAsync(RutaLicencia, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(contenido)) return null;

            try
            {
                return JsonSerializer.Deserialize<DatosLicencia>(contenido)?.Codigo;
            }
            catch (JsonException)
            {
                return null;
            }
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>
    /// Activa un código — pero sólo si su serie nunca se usó antes en esta
    /// instalación. Devuelve false (y no cambia nada) si ya se había usado.
    /// La serie queda anotada para siempre, aunque después se cargue otro
    /// código: así un código viejo no se puede volver a activar.
    /// </summary>
    public async Task<bool> ActivarAsync(string codigo, string serie)
    {
        await _candado.WaitAsync();
        try
        {
            var usadas = LeerDatos().Usadas ?? new List<string>();
            if (usadas.Contains(serie, StringComparer.OrdinalIgnoreCase)) return false;
            usadas.Add(serie);
            Escribir(new DatosLicencia(codigo, usadas));
            return true;
        }
        finally
        {
            _candado.Release();
        }
    }

    private DatosLicencia LeerDatos()
    {
        if (!File.Exists(RutaLicencia)) return new DatosLicencia("", null);
        try
        {
            return JsonSerializer.Deserialize<DatosLicencia>(File.ReadAllText(RutaLicencia, Encoding.UTF8)) ?? new DatosLicencia("", null);
        }
        catch (JsonException)
        {
            return new DatosLicencia("", null);
        }
    }

    public async Task GuardarCodigoAsync(string codigo)
    {
        await _candado.WaitAsync();
        try
        {
            Escribir(new DatosLicencia(codigo, LeerDatos().Usadas));
        }
        finally
        {
            _candado.Release();
        }
    }

    private void Escribir(DatosLicencia datos)
    {
        {
            var temporal = RutaLicencia + ".tmp";
            var json = JsonSerializer.Serialize(datos, new JsonSerializerOptions { WriteIndented = true });

            using (var archivo = new FileStream(temporal, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var escritor = new StreamWriter(archivo, new UTF8Encoding(false)))
            {
                escritor.Write(json);
                escritor.Flush();
                archivo.Flush(flushToDisk: true);
            }

            File.Move(temporal, RutaLicencia, overwrite: true);
        }
    }

    private sealed record DatosLicencia(string Codigo, List<string>? Usadas);
}
