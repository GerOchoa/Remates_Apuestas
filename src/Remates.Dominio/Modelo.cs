using System.Text.Json.Serialization;

namespace Remates.Dominio;

// =====================================================================
// El modelo entero de la aplicación. Son clases simples (POCOs) porque
// TODO el estado se guarda y se lee como un único documento JSON — ver
// Remates.Almacen. Las reglas de negocio no viven acá adentro sino en
// los servicios (ServicioVenta, ServicioResultados, ...), que son los
// únicos que tienen permitido modificar este estado.
// =====================================================================

public enum EstadoCaballo
{
    /// <summary>Corre y se puede apostar.</summary>
    EnJuego,
    /// <summary>Retirado de la carrera: no se puede apostar y los boletos ya vendidos se reintegran al 100%.</summary>
    Retirado
}

public enum EstadoCarrera
{
    Programada,
    ConResultado,
    /// <summary>La carrera se anuló entera: no se vende más y todo lo apostado se devuelve (reintegro por el importe jugado).</summary>
    Anulada
}

public enum EstadoRemate
{
    /// <summary>Pozo grabado, esperando el resultado de la carrera.</summary>
    Vigente,
    /// <summary>Ya se cargó el sport y se calculó quién cobra.</summary>
    Liquidado,
    /// <summary>El pozo entero fue anulado.</summary>
    Cancelado
}

public enum EstadoBoleto
{
    Vendido,
    Ganador,
    Perdedor,
    Reintegro,
    Pagado,
    Cancelado
}

/// <summary>Por qué se reintegró un boleto — se imprime en el ticket y se ve en la pagadora.</summary>
public static class MotivoReintegro
{
    public const string CaballoRetirado = "CABALLO RETIRADO";
    public const string UnicoEnJuego = "UNICO EN JUEGO";
    /// <summary>Ninguno de los puestos cargados en el sport (1° a 6°) tenía boleto vendido en este pozo.</summary>
    public const string SinGanadorEnElPozo = "NINGUN PUESTO JUGADO EN ESTE POZO";
    /// <summary>Se anuló la carrera completa: se devuelve lo apostado, sin comisión.</summary>
    public const string CarreraAnulada = "CARRERA ANULADA";
}

public sealed class Caballo
{
    public int Numero { get; set; }
    public string Nombre { get; set; } = "";
    public EstadoCaballo Estado { get; set; } = EstadoCaballo.EnJuego;

    public bool EnJuego => Estado == EstadoCaballo.EnJuego;
}

public sealed class Carrera
{
    public long Id { get; set; }
    public int Numero { get; set; }
    public string Nombre { get; set; } = "";
    public EstadoCarrera Estado { get; set; } = EstadoCarrera.Programada;
    public List<Caballo> Caballos { get; set; } = new();

    /// <summary>
    /// Puestos oficiales ("sport"), hasta 6: el primer elemento es el que
    /// llegó 1°. Vacío mientras no se cargó el resultado. El pago no es
    /// necesariamente al 1°: cobra el boleto del mejor puesto que tenga
    /// jugada en cada pozo (ver ServicioResultados).
    /// </summary>
    public List<int> Puestos { get; set; } = new();

    /// <summary>
    /// Empate en el ganador: cuántos de los primeros <see cref="Puestos"/> llegaron EMPATADOS
    /// en 1° ("2.1" = el 2 y el 1 empatados → 2). 0 = sin empate. Los puestos que siguen
    /// (3°, 4°...) quedan después, en orden, como siempre.
    /// </summary>
    public int EmpateEnPrimero { get; set; }

    public DateTimeOffset? ResultadoCargadoEn { get; set; }

    /// <summary>
    /// Retención propia de la carrera (0.25 = 25%). Si es null se usa la
    /// retención por defecto de la configuración. La usan los remates
    /// nuevos de la carrera y se puede aplicar de una vez a todos los
    /// pozos ya vendidos (ver ServicioCarreras.ConfigurarRetencion).
    /// </summary>
    public decimal? Retencion { get; set; }

    /// <summary>
    /// % del rematador propio de ESTA carrera (0.04 = 4%). Si es null se usa
    /// <see cref="Configuracion.PorcentajeRematador"/>. No afecta lo que
    /// cobra cada boleto (eso sale de la retención): es sólo cómo se reparte
    /// la comisión del hipódromo entre él y el rematador.
    /// </summary>
    public decimal? PorcentajeRematador { get; set; }

    public DateTimeOffset? AnuladaEn { get; set; }
    public string? MotivoAnulacion { get; set; }

    public bool Anulada => Estado == EstadoCarrera.Anulada;

    public Caballo? BuscarCaballo(int numero) => Caballos.FirstOrDefault(c => c.Numero == numero);
    public int? NumeroGanador => Puestos.Count > 0 ? Puestos[0] : null;

    [JsonIgnore] public bool HayEmpate => EmpateEnPrimero >= 2 && Puestos.Count >= EmpateEnPrimero;

    /// <summary>Los caballos que ganaron: el 1°, o todos los empatados en 1° si hubo empate.</summary>
    [JsonIgnore]
    public IReadOnlyList<int> Ganadores =>
        Puestos.Count == 0 ? new List<int>()
        : HayEmpate ? Puestos.Take(EmpateEnPrimero).ToList()
        : new List<int> { Puestos[0] };

    /// <summary>El sport como se anota: "2.1-3-4" (el punto une a los empatados en 1°).</summary>
    [JsonIgnore] public string SportTexto => Sport.Texto(Puestos, EmpateEnPrimero);
}

public sealed class Remate
{
    public long Id { get; set; }
    public long CarreraId { get; set; }
    /// <summary>Número correlativo global que se le muestra al operador (nunca se reinicia).</summary>
    public long Numero { get; set; }
    public decimal Retencion { get; set; }
    public EstadoRemate Estado { get; set; } = EstadoRemate.Vigente;
    public string Vendedor { get; set; } = "";
    public DateTimeOffset CreadoEn { get; set; }

    // Snapshot de la liquidación (se completa al cargar el sport).
    public decimal? PozoLiquidado { get; set; }
    public decimal? ComisionHipodromo { get; set; }
    public decimal? ImporteAlGanador { get; set; }
    public DateTimeOffset? LiquidadoEn { get; set; }

    public DateTimeOffset? CanceladoEn { get; set; }
    public string? CanceladoMotivo { get; set; }
}

public sealed class Boleto
{
    /// <summary>Lo que se imprime y lo que el apostador dice en la ventanilla, p.ej. "192-000042".</summary>
    public string Numero { get; set; } = "";
    public long RemateId { get; set; }
    public long CarreraId { get; set; }
    public int NumeroCaballo { get; set; }
    /// <summary>
    /// Los otros caballos de una YUNTA: hasta 3 más (4 en total, "1+2+3+4")
    /// que compiten "a medias" y se rematan juntos como un solo
    /// competidor. El boleto cobra si gana cualquiera de ellos. Vacío =
    /// caballo suelto. Siempre ordenados y mayores que <see cref="NumeroCaballo"/>.
    /// </summary>
    public List<int> OtrosCaballos { get; set; } = new();

    /// <summary>Sólo para leer datos viejos, que guardaban una yunta de dos caballos como "numeroCaballo2".</summary>
    [JsonPropertyName("numeroCaballo2")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NumeroCaballo2Antiguo
    {
        get => null;
        set { if (value is { } n && !OtrosCaballos.Contains(n)) OtrosCaballos.Add(n); }
    }

    /// <summary>Nombre del caballo; en una yunta, los nombres separados por " / ".</summary>
    public string NombreCaballo { get; set; } = "";
    public decimal Importe { get; set; }
    public decimal Retencion { get; set; }
    public EstadoBoleto Estado { get; set; } = EstadoBoleto.Vendido;
    public string Vendedor { get; set; } = "";
    public DateTimeOffset CreadoEn { get; set; }

    /// <summary>Cuánto cobra este boleto (se calcula al cargar el sport). 0 = no cobra.</summary>
    public decimal? ImporteACobrar { get; set; }
    public string? MotivoReintegro { get; set; }

    public DateTimeOffset? PagadoEn { get; set; }
    public string? PagadoPor { get; set; }

    public DateTimeOffset? CanceladoEn { get; set; }
    public string? CanceladoMotivo { get; set; }

    [JsonIgnore] public bool EsYunta => OtrosCaballos.Count > 0;
    /// <summary>Los caballos de este boleto: uno, o de dos a cuatro si es una yunta.</summary>
    [JsonIgnore] public IEnumerable<int> Caballos => new[] { NumeroCaballo }.Concat(OtrosCaballos.OrderBy(n => n));
    /// <summary>El nombre para imprimir: en una yunta va vacío (sólo los números), para que el ticket no se alargue con 2 a 4 nombres.</summary>
    [JsonIgnore] public string NombreParaTicket => EsYunta ? "" : NombreCaballo;
    public bool Incluye(int numeroCaballo) => NumeroCaballo == numeroCaballo || OtrosCaballos.Contains(numeroCaballo);
    /// <summary>"3" para un caballo suelto, "3+5" o "1+2+3+4" para una yunta — lo que se imprime y se muestra.</summary>
    [JsonIgnore] public string EtiquetaCaballo => string.Join("+", Caballos);

    public bool EstaVivo => Estado is EstadoBoleto.Vendido or EstadoBoleto.Ganador or EstadoBoleto.Perdedor or EstadoBoleto.Reintegro or EstadoBoleto.Pagado;
}

public sealed class Configuracion
{
    public string Hipodromo { get; set; } = "Hipódromo";
    /// <summary>Código de la jornada — es el prefijo del número de boleto (p.ej. "192" -> "192-000001").</summary>
    public string CodigoJornada { get; set; } = "001";
    public DateOnly Fecha { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    /// <summary>Retención por defecto del hipódromo (0.30 = 30%). Se puede ajustar remate por remate.</summary>
    public decimal RetencionPorDefecto { get; set; } = 0.30m;
    /// <summary>
    /// Lo que gana el rematador, como fracción del TOTAL BRUTO rematado
    /// (0.04 = 4%). No se le descuenta al apostador: sale de la comisión del
    /// hipódromo (comisión - rematador = lo que le queda al hipódromo).
    /// </summary>
    public decimal PorcentajeRematador { get; set; } = 0.04m;
    /// <summary>Denominaciones de las fichas de carga rápida.</summary>
    public List<decimal> Fichas { get; set; } = new() { 1000m, 2000m, 5000m, 10000m };
    public string NombreVendedor { get; set; } = "Vendedor 1";

    /// <summary>
    /// Impresión térmica agrupada por caja/vendedor (hasta 3): el ticket
    /// de cada boleto sale por la impresora de SU caja según el caballo
    /// jugado (caballo 1,4,7,... → caja 1; 2,5,8,... → caja 2;
    /// 3,6,9,... → caja 3 — ver <c>Remates.Servidor.ImpresionPorCaja</c>),
    /// en vez de que todos los boletos de un pozo salgan amontonados por
    /// una sola impresora.
    /// </summary>
    public string? ImpresoraCaja1 { get; set; }
    public string? ImpresoraCaja2 { get; set; }
    public string? ImpresoraCaja3 { get; set; }

    /// <summary>
    /// Si tiene un número de caja (1, 2 ó 3), TODA la impresión por caja
    /// se manda a la impresora de esa caja, sin importar el caballo —
    /// para cuando las otras impresoras fallan y hay que seguir
    /// vendiendo igual por la que quedó andando.
    /// </summary>
    public int? ImpresoraDeEmergencia { get; set; }

    /// <summary>
    /// Texto legal a pie del ticket de venta (p.ej. términos, aviso de
    /// juego responsable, datos de la habilitación) — todavía sin
    /// definir cuál es; queda en blanco por defecto y se arma el espacio
    /// para escribirlo el día que se decida qué va. Si está vacío, el
    /// ticket no muestra nada en ese lugar.
    /// </summary>
    public string? TextoLegal { get; set; }

    /// <summary>
    /// Catálogo de casillas (puestos de venta) cuando se opera multicasilla:
    /// cada una es, ni más ni menos, el "Vendedor" que ya se graba en cada
    /// remate/boleto — acá sólo se la da de alta con nombre, retención
    /// propia opcional e impresoras por caja propias. Vacío = modo de un
    /// solo puesto (como siempre), usando <see cref="NombreVendedor"/> y las
    /// impresoras globales de arriba.
    /// </summary>
    public List<Casilla> Casillas { get; set; } = new();

    /// <summary>Nombres de las casillas configuradas, juntos — sólo para los índices/reportes de reuniones archivadas.</summary>
    [JsonIgnore] public string ResumenCasillas => string.Join(", ", Casillas.Select(c => c.Nombre));
}

/// <summary>
/// Un puesto de venta cuando se opera multicasilla. Es el mismo texto que
/// <see cref="Remate.Vendedor"/>/<see cref="Boleto.Vendedor"/>: dar de alta
/// una casilla acá es sólo para que tenga su propia retención por defecto y
/// sus propias impresoras por caja — no cambia cómo se graba la venta.
/// </summary>
public sealed class Casilla
{
    public string Nombre { get; set; } = "";

    /// <summary>Si es null, se usa <see cref="Configuracion.RetencionPorDefecto"/>; igual se puede pisar remate por remate.</summary>
    public decimal? RetencionPorDefecto { get; set; }

    public string? ImpresoraCaja1 { get; set; }
    public string? ImpresoraCaja2 { get; set; }
    public string? ImpresoraCaja3 { get; set; }
    public int? ImpresoraDeEmergencia { get; set; }
}

/// <summary>Todo el estado de la aplicación, tal como se persiste.</summary>
public sealed class EstadoGeneral
{
    public Configuracion Configuracion { get; set; } = new();
    public List<Carrera> Carreras { get; set; } = new();
    public List<Remate> Remates { get; set; } = new();
    public List<Boleto> Boletos { get; set; } = new();

    // Correlativos: nunca se reinician solos (el reset explícito de datos
    // es lo único que los vuelve a cero, y eso lo pide el operador a mano).
    public long ProximoIdCarrera { get; set; } = 1;
    public long ProximoIdRemate { get; set; } = 1;
    public long ProximoNumeroRemate { get; set; } = 1;
    public long ProximoNumeroBoleto { get; set; } = 1;

    public Carrera? BuscarCarrera(long id) => Carreras.FirstOrDefault(c => c.Id == id);
    public Remate? BuscarRemate(long id) => Remates.FirstOrDefault(r => r.Id == id);
    public Boleto? BuscarBoleto(string numero) =>
        Boletos.FirstOrDefault(b => string.Equals(b.Numero, numero, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<Boleto> BoletosDelRemate(long remateId) => Boletos.Where(b => b.RemateId == remateId);
    public IEnumerable<Remate> RematesDeLaCarrera(long carreraId) => Remates.Where(r => r.CarreraId == carreraId);
}

/// <summary>Cómo se anota y se muestra el sport: "2.1-3-4" — el punto une a los caballos empatados en el 1°.</summary>
public static class Sport
{
    public static string Texto(IReadOnlyList<int> puestos, int empateEnPrimero)
    {
        if (puestos.Count == 0) return "";
        var empatados = empateEnPrimero >= 2 && puestos.Count >= empateEnPrimero ? empateEnPrimero : 1;
        var primero = string.Join(".", puestos.Take(empatados));
        return string.Join("-", new[] { primero }.Concat(puestos.Skip(empatados).Select(p => p.ToString())));
    }
}
