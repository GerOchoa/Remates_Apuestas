namespace Remates.Almacen;

/// <summary>
/// Una línea del índice de reuniones (datos/indice.json): lo justo para
/// listar las reuniones, y buscar una vieja, SIN abrir el estado.json de
/// cada una. Los totales de una reunión cerrada quedan fijos al cerrarla;
/// los de la activa se actualizan con cada operación.
/// </summary>
public sealed class ReunionIndexada
{
    /// <summary>Nombre de su carpeta: "20260909-192" (fecha + código de jornada; "-2", "-3"... si se repite).</summary>
    public string Id { get; set; } = "";
    public string Hipodromo { get; set; } = "";
    public string CodigoJornada { get; set; } = "";
    /// <summary>Nombres de las casillas configuradas al cerrar la reunión, juntos (vacío si no se operó multicasilla).</summary>
    public string Casilla { get; set; } = "";
    public DateOnly Fecha { get; set; }
    public DateTimeOffset CreadaEn { get; set; }
    /// <summary>Null mientras la reunión está en curso.</summary>
    public DateTimeOffset? CerradaEn { get; set; }
    public int Carreras { get; set; }
    /// <summary>Boletos vivos (sin contar los cancelados).</summary>
    public int Boletos { get; set; }
    public decimal Vendido { get; set; }

    public ReunionIndexada Copia() => (ReunionIndexada)MemberwiseClone();
}

public sealed class IndiceDeReuniones
{
    public int Version { get; set; } = 1;
    /// <summary>Id de la reunión en curso: la única que se mantiene en memoria y se escribe.</summary>
    public string? Activa { get; set; }
    public List<ReunionIndexada> Reuniones { get; set; } = new();
}

/// <summary>Un reporte guardado en la carpeta de una reunión (datos/reuniones/{id}/reportes/).</summary>
public sealed record ReporteGuardado(string Nombre, DateTime CreadoEn, long Bytes);
