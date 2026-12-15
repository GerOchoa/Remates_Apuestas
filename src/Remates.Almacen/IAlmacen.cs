using Remates.Dominio;

namespace Remates.Almacen;

/// <summary>
/// Lo que el servidor necesita de "dónde se guardan los datos". Hoy lo
/// cumple <see cref="AlmacenDeDatos"/> (archivos JSON por reunión); la idea
/// es que una base SQL pueda reemplazarlo implementando esta misma
/// interfaz, sin tocar el dominio ni las pantallas.
///
/// Reglas que cualquier implementación tiene que respetar:
///  - <see cref="EscribirAsync"/> es una transacción: corre la acción sobre
///    el estado de la reunión activa y, si no tira excepción, lo guarda
///    (y deja registro de la operación en la bitácora). Si la acción falla,
///    no se guarda nada.
///  - <see cref="LeerAsync"/> nunca modifica nada.
///  - Una sola reunión está activa; las cerradas sólo se leen.
///  - Los reportes guardados quedan fijos, tal cual se emitieron.
/// </summary>
public interface IAlmacen
{
    /// <summary>Al cerrar una reunión arma los reportes que se guardan con ella (nombre, contenido). Lo define el servidor.</summary>
    Func<EstadoGeneral, IEnumerable<(string Nombre, string Contenido)>>? ReportesAlCerrar { get; set; }

    // ---- reunión activa
    Task<T> EscribirAsync<T>(string operacion, Func<EstadoGeneral, T> accion, Func<T, object?>? detalleBitacora = null);
    Task<T> LeerAsync<T>(Func<EstadoGeneral, T> consulta);

    /// <summary>Cierra la reunión activa (queda archivada con sus reportes) y arranca una nueva.</summary>
    Task ReiniciarAsync(bool conservarConfiguracion);

    /// <summary>Punto de respaldo manual de la reunión activa; devuelve dónde quedó (ruta, nombre...).</summary>
    Task<string> RespaldarAsync(string etiqueta);

    // ---- reuniones archivadas
    Task<List<ReunionIndexada>> ListarReunionesAsync(bool incluirActiva = false);

    /// <summary>El estado de una reunión por su id ("actual" = la activa).</summary>
    Task<EstadoGeneral> LeerReunionAsync(string id);

    // ---- reportes guardados
    Task GuardarReporteAsync(string idReunion, string nombre, string contenido);
    Task<List<ReporteGuardado>> ListarReportesGuardadosAsync(string idReunion);
    Task<string> LeerReporteGuardadoAsync(string idReunion, string nombre);
}
