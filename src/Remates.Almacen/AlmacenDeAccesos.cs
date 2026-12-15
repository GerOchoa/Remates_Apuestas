using System.Text;
using System.Text.Json;

namespace Remates.Almacen;

/// <summary>
/// Códigos de acceso por rol para quien se conecta por red
/// ("datos/accesos.json"). Van en un archivo aparte, y NO en la
/// configuración, porque la configuración la puede leer cualquier
/// terminal. Un código vacío (o una lista vacía) significa "ese rol no se
/// puede pedir por red".
/// </summary>
public sealed class AlmacenDeAccesos
{
    private readonly SemaphoreSlim _candado = new(1, 1);
    private readonly string _ruta;

    public AlmacenDeAccesos(string carpetaDatos)
    {
        Directory.CreateDirectory(carpetaDatos);
        _ruta = Path.Combine(carpetaDatos, "accesos.json");
    }

    public async Task<CodigosDeAcceso> LeerAsync()
    {
        await _candado.WaitAsync();
        try
        {
            if (!File.Exists(_ruta)) return new CodigosDeAcceso();
            var contenido = await File.ReadAllTextAsync(_ruta, Encoding.UTF8);
            return Interpretar(contenido);
        }
        finally
        {
            _candado.Release();
        }
    }

    public async Task GuardarAsync(CodigosDeAcceso codigos)
    {
        await _candado.WaitAsync();
        try
        {
            var temporal = _ruta + ".tmp";
            await File.WriteAllTextAsync(temporal, JsonSerializer.Serialize(codigos), Encoding.UTF8);
            File.Move(temporal, _ruta, overwrite: true);
        }
        finally
        {
            _candado.Release();
        }
    }

    /// <summary>
    /// Entiende tanto el formato nuevo (listas de vendedores por casilla y de
    /// pagadoras) como el viejo (un solo código de texto por rol, de antes de
    /// la multicasilla) — así una carpeta de datos vieja no pierde sus
    /// códigos (ni el de Administrador) al actualizar. Un JSON ilegible
    /// vuelve en blanco, igual que antes.
    /// </summary>
    internal static CodigosDeAcceso Interpretar(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var raiz = doc.RootElement;
            var codigos = new CodigosDeAcceso
            {
                Administrador = Texto(raiz, "Administrador"),
                Jerarquico = Texto(raiz, "Jerarquico"),
            };

            if (raiz.ValueKind == JsonValueKind.Object && raiz.TryGetProperty("Vendedores", out var vendedores) && vendedores.ValueKind == JsonValueKind.Array)
            {
                codigos.Vendedores = vendedores.EnumerateArray()
                    .Select(e => new CodigoDeCasilla { Casilla = Texto(e, "Casilla") ?? "", Codigo = Texto(e, "Codigo") ?? "" })
                    .Where(v => v.Codigo.Length > 0)
                    .ToList();
            }
            else
            {
                var viejo = Texto(raiz, "Vendedor");
                if (!string.IsNullOrWhiteSpace(viejo)) codigos.Vendedores.Add(new CodigoDeCasilla { Casilla = "1", Codigo = viejo });
            }

            if (raiz.ValueKind == JsonValueKind.Object && raiz.TryGetProperty("Pagadoras", out var pagadoras) && pagadoras.ValueKind == JsonValueKind.Array)
            {
                // Entiende tanto el formato nuevo (objetos Casilla+Codigo) como el
                // anterior a esto (un array de códigos de texto sueltos, sin
                // casilla — quedan con Casilla "" = "ve todo", como siempre veían).
                codigos.Pagadoras = pagadoras.EnumerateArray()
                    .Select(e => e.ValueKind == JsonValueKind.Object
                        ? new CodigoDeCasilla { Casilla = Texto(e, "Casilla") ?? "", Codigo = Texto(e, "Codigo") ?? "" }
                        : new CodigoDeCasilla { Casilla = "", Codigo = e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "" })
                    .Where(p => p.Codigo.Length > 0)
                    .ToList();
            }
            else
            {
                var viejo = Texto(raiz, "Pagadora");
                if (!string.IsNullOrWhiteSpace(viejo)) codigos.Pagadoras.Add(new CodigoDeCasilla { Casilla = "", Codigo = viejo });
            }

            return codigos;
        }
        catch (JsonException)
        {
            return new CodigosDeAcceso();
        }

        static string? Texto(JsonElement el, string propiedad) =>
            el.ValueKind == JsonValueKind.Object && el.TryGetProperty(propiedad, out var valor) && valor.ValueKind == JsonValueKind.String
                ? valor.GetString()
                : null;
    }
}

/// <summary>El código de acceso de una casilla (vendedor) puntual.</summary>
public sealed class CodigoDeCasilla
{
    public string Casilla { get; set; } = "";
    public string Codigo { get; set; } = "";
}

public sealed class CodigosDeAcceso
{
    /// <summary>Habilita todo (incluida la configuración) desde otra terminal.</summary>
    public string? Administrador { get; set; }
    /// <summary>Sólo ve la pizarra y los reportes, de sólo lectura.</summary>
    public string? Jerarquico { get; set; }
    /// <summary>
    /// Si están, quien entra por red tiene que escribir uno para ver siquiera
    /// la Pagadora. Con casilla en blanco ve los boletos de todas; con una
    /// casilla puntual (multicasilla), sólo ve/cobra los de la suya.
    /// </summary>
    public List<CodigoDeCasilla> Pagadoras { get; set; } = new();
    /// <summary>Habilita Venta y Boletos desde otra terminal, atado a una casilla puntual.</summary>
    public List<CodigoDeCasilla> Vendedores { get; set; } = new();
}
