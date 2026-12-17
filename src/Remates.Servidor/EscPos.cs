using System.Globalization;
using System.Text;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Arma los bytes ESC/POS de los tickets (venta, reimpresión, comprobante
/// de pago) para mandar RAW a una impresora térmica — la misma
/// información que ya se imprime por el navegador en <see cref="Tickets"/>,
/// pero como comandos de la impresora en vez de HTML.
///
/// No depende de nada de Windows: sólo arma un <c>byte[]</c>. Quien
/// manda esos bytes a la impresora física es <see cref="ImpresoraTermica"/>.
///
/// El texto se pasa a ASCII llano (sin tildes ni "ñ") porque cada
/// impresora/firmware ESC/POS trae su propia página de códigos para
/// acentos, y sin poder instalar un paquete de NuGet para códigos de
/// página no hay forma confiable de acertarle a la de cada impresora.
/// Así imprime bien en cualquiera, al costo de perder los acentos.
/// </summary>
public sealed class EscPos
{
    // Los anchos usuales de impresora térmica: 32 columnas (58mm) y
    // 42-48 columnas (80mm). 32 es el mínimo común, así que es un valor
    // seguro por defecto si no se especifica nada.
    public int Columnas { get; }

    private readonly List<byte> _bytes = new();

    public EscPos(int columnas = 32)
    {
        Columnas = columnas is >= 24 and <= 64 ? columnas : 32;
        _bytes.AddRange(new byte[] { 0x1B, 0x40 }); // ESC @ — inicializa la impresora
    }

    public EscPos Centrado(bool activar)
    {
        _bytes.AddRange(new byte[] { 0x1B, 0x61, (byte)(activar ? 1 : 0) }); // ESC a n
        return this;
    }

    public EscPos Negrita(bool activar)
    {
        _bytes.AddRange(new byte[] { 0x1B, 0x45, (byte)(activar ? 1 : 0) }); // ESC E n
        return this;
    }

    public EscPos TamanoDoble(bool activar)
    {
        _bytes.AddRange(new byte[] { 0x1D, 0x21, (byte)(activar ? 0x11 : 0x00) }); // GS ! n (doble alto y ancho)
        return this;
    }

    /// <summary>
    /// Sólo el doble de ALTO, sin duplicar el ancho — a diferencia de
    /// <see cref="TamanoDoble"/>, que duplica los dos y por lo tanto
    /// reduce a la mitad cuántos caracteres entran por línea. Se usa para
    /// una fila "a dos columnas" (<see cref="Dos"/>) que tiene que
    /// resaltar sin arriesgarse a que un importe largo no entre en el
    /// ancho del papel.
    /// </summary>
    public EscPos AltoDoble(bool activar)
    {
        _bytes.AddRange(new byte[] { 0x1D, 0x21, (byte)(activar ? 0x10 : 0x00) }); // GS ! n (sólo doble alto)
        return this;
    }

    /// <summary>Más grande que <see cref="TamanoDoble"/>: doble de ancho y triple de alto (mismo ancho de línea, letra más alta).</summary>
    public EscPos TamanoGrande(bool activar)
    {
        _bytes.AddRange(new byte[] { 0x1D, 0x21, (byte)(activar ? 0x12 : 0x00) }); // GS ! n (ancho x2, alto x3)
        return this;
    }

    public EscPos Texto(string texto)
    {
        _bytes.AddRange(Ascii(texto));
        return this;
    }

    public EscPos Linea(string texto = "")
    {
        Texto(texto);
        _bytes.Add(0x0A); // LF
        return this;
    }

    /// <summary>Una línea con algo a la izquierda y algo a la derecha, alineado al ancho del papel.</summary>
    public EscPos Dos(string izquierda, string derecha)
    {
        izquierda ??= "";
        derecha ??= "";
        var espacio = Columnas - izquierda.Length - derecha.Length;
        var linea = espacio > 0 ? izquierda + new string(' ', espacio) + derecha : izquierda + " " + derecha;
        return Linea(linea);
    }

    public EscPos Separador(char c = '-') => Linea(new string(c, Columnas));

    /// <summary>
    /// Un texto largo (p.ej. la lista de caballos del pozo, o un texto
    /// legal) partido en varias líneas que entran en el ancho del
    /// papel, cortando por palabra entera — no todas las impresoras/
    /// firmwares envuelven solas una línea que se pasa del ancho.
    /// </summary>
    public EscPos Parrafo(string texto)
    {
        texto ??= "";
        var linea = new StringBuilder();
        foreach (var palabra in texto.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (linea.Length > 0 && linea.Length + 1 + palabra.Length > Columnas)
            {
                Linea(linea.ToString());
                linea.Clear();
            }
            if (linea.Length > 0) linea.Append(' ');
            linea.Append(palabra);
        }
        if (linea.Length > 0) Linea(linea.ToString());
        return this;
    }

    public EscPos SaltosDeLinea(int cantidad = 1)
    {
        for (var i = 0; i < cantidad; i++) _bytes.Add(0x0A);
        return this;
    }

    /// <summary>
    /// Corte de papel (parcial: deja un puente de papel — la mayoría de
    /// las térmicas lo soportan). Antes de cortar alimenta unas líneas en
    /// blanco a propósito: si no se deja ese margen, la cuchilla cae
    /// encima de la última línea de texto que el cabezal recién terminó
    /// de imprimir y el ticket sale con esa línea cortada a la mitad —
    /// probado con una impresora Seiton real. 5 líneas es un margen
    /// conservador que cubre la distancia típica entre el cabezal y la
    /// cuchilla en una térmica de recibo.
    /// </summary>
    public EscPos Corte(int lineasDeMargen = 5)
    {
        SaltosDeLinea(Math.Max(lineasDeMargen, 0));
        _bytes.AddRange(new byte[] { 0x1D, 0x56, 0x01 }); // GS V 1
        return this;
    }

    /// <summary>
    /// Código de barras CODE128 del texto dado — pensado para el número
    /// de boleto, así se puede escanear en la pagadora en vez de
    /// tipearlo a mano.
    ///
    /// NO usa el comando nativo de la impresora para dibujar el código
    /// (el viejo "GS k" con el prefijo "{B"): en una impresora real
    /// (Seiton) se encontró que, con números de boleto como
    /// "192-000001", el firmware auto-detectaba la corrida larga de
    /// dígitos y cambiaba de subconjunto (B→C) por su cuenta — mal,
    /// corriendo el resto del símbolo y haciendo que el guion se leyera
    /// como un apóstrofo al escanearlo. En vez de depender de esa
    /// lógica de la impresora (que varía de firmware en firmware),
    /// <see cref="Code128"/> arma acá mismo el patrón de barras (siempre
    /// en Code Set B, sin cambiar nunca de subconjunto) y esta función
    /// lo manda como una imagen rasterizada (comando "GS v 0", el más
    /// básico y mejor soportado de ESC/POS) — la impresora sólo tiene
    /// que pintar los puntos que se le mandan, no "interpretar" nada.
    /// </summary>
    public EscPos CodigoDeBarras(string datos)
    {
        var anchos = Code128.AnchosDe(datos ?? "");
        var totalModulos = anchos.Sum() + Code128.MargenModulos * 2;

        // Puntos por módulo: 2 es un ancho de barra angosta cómodo para
        // escanear: si con eso el código no entra en el ancho de papel
        // disponible (58mm ~ 384 puntos a 203dpi; 80mm ~ 576), se cae a
        // 1 punto por módulo antes que cortar el código.
        var anchoDisponible = Columnas <= 32 ? 384 : 576;
        var puntosPorModulo = totalModulos * 2 <= anchoDisponible ? 2 : 1;

        const int altoPuntos = 56;
        var anchoPuntos = totalModulos * puntosPorModulo;
        var bytesPorFila = (anchoPuntos + 7) / 8;

        var buffer = new byte[bytesPorFila * altoPuntos];
        var x = Code128.MargenModulos * puntosPorModulo;
        var esBarra = true;
        foreach (var ancho in anchos)
        {
            var anchoEnPuntos = ancho * puntosPorModulo;
            if (esBarra)
            {
                for (var dx = 0; dx < anchoEnPuntos; dx++)
                {
                    var px = x + dx;
                    if (px >= anchoPuntos) break;
                    for (var fila = 0; fila < altoPuntos; fila++)
                        buffer[fila * bytesPorFila + px / 8] |= (byte)(1 << (7 - px % 8));
                }
            }
            x += anchoEnPuntos;
            esBarra = !esBarra;
        }

        _bytes.AddRange(new byte[] { 0x1D, 0x76, 0x30, 0x00 }); // GS v 0 m — imagen raster, modo normal
        _bytes.Add((byte)(bytesPorFila & 0xFF));
        _bytes.Add((byte)((bytesPorFila >> 8) & 0xFF));
        _bytes.Add((byte)(altoPuntos & 0xFF));
        _bytes.Add((byte)((altoPuntos >> 8) & 0xFF));
        _bytes.AddRange(buffer);
        return this;
    }

    public byte[] ABytes() => _bytes.ToArray();

    /// <summary>
    /// Pasa el texto a ASCII llano: saca tildes/diéresis/eñe y descarta
    /// cualquier otro carácter que no entre en 7 bits, para no depender
    /// de qué página de códigos tenga cargada la impresora.
    /// </summary>
    private static byte[] Ascii(string texto)
    {
        var normalizado = (texto ?? "").Normalize(NormalizationForm.FormD);
        var limpio = new StringBuilder();
        foreach (var c in normalizado)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            limpio.Append(c switch
            {
                'ñ' => 'n',
                'Ñ' => 'N',
                _ when c < 128 => c,
                _ => '?'
            });
        }
        return Encoding.ASCII.GetBytes(limpio.ToString());
    }
}

/// <summary>
/// Arma los tickets concretos del sistema (venta, reimpresión, comprobante
/// de pago) en ESC/POS, con el mismo contenido que las versiones HTML de
/// <see cref="Tickets"/>.
/// </summary>
public static class TicketsTermicos
{
    private static string Plata(decimal valor) => Servidor.Plata.Pesos(valor);
    private static string Porcentaje(decimal fraccion) => Servidor.Plata.Porcentaje(fraccion);

    public static byte[] DelRemate(EstadoGeneral estado, long remateId, int columnas)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        var boletos = estado.BoletosDelRemate(remateId).OrderBy(b => b.NumeroCaballo).ToList();
        ErrorDeNegocio.SiNo(boletos.Count > 0, "Ese remate no tiene boletos.");
        return Armar(estado, remate, boletos, columnas);
    }

    /// <summary>
    /// Igual que <see cref="DelRemate"/> pero sólo con el subconjunto de
    /// boletos que se le pase — lo usa la impresión por caja
    /// (<see cref="ImpresionPorCaja"/>) para armar, de un mismo remate,
    /// un ticket aparte por cada caja/impresora.
    /// </summary>
    public static byte[] DeBoletos(EstadoGeneral estado, long remateId, IReadOnlyList<Boleto> boletos, int columnas)
    {
        var remate = estado.BuscarRemate(remateId) ?? throw new ErrorDeNegocio("No existe ese remate.");
        ErrorDeNegocio.SiNo(boletos.Count > 0, "No hay boletos para imprimir en ese grupo.");
        return Armar(estado, remate, boletos.OrderBy(b => b.NumeroCaballo).ToList(), columnas);
    }

    public static byte[] DeUnBoleto(EstadoGeneral estado, string numero, int columnas)
    {
        var boleto = estado.BuscarBoleto(numero) ?? throw new ErrorDeNegocio($"No existe el boleto {numero}.");
        var remate = estado.BuscarRemate(boleto.RemateId) ?? throw new ErrorDeNegocio("El boleto no tiene remate asociado.");
        return Armar(estado, remate, new List<Boleto> { boleto }, columnas, esReimpresion: true);
    }

    /// <summary>Las dos vías de un comprobante de pago: la del cliente y la de archivo (con renglón de firma).</summary>
    public static readonly string[] ViasDelComprobante = { "ORIGINAL - CLIENTE", "COPIA - ARCHIVO" };

    /// <summary>
    /// Comprobantes (ESC/POS) de un cobro de varios boletos: uno POR CADA
    /// boleto pagado (sin ticket de suma), cada uno por duplicado —
    /// original para el cliente y copia para el archivo — con su corte.
    /// </summary>
    public static byte[] ComprobanteDePagos(EstadoGeneral estado, IReadOnlyList<string> numeros, int columnas)
    {
        var boletos = Tickets.BoletosPagados(estado, numeros);   // valida todos antes de imprimir alguno
        return boletos.SelectMany(b => ComprobantePago(estado, b.Numero, columnas)).ToArray();
    }

    private static void FirmaYAviso(EscPos t, string via)
    {
        if (via != ViasDelComprobante[0])
        {
            t.Centrado(false).SaltosDeLinea(2);
            t.Linea("Firma: ____________________");
            t.Linea("Aclaracion: _________________");
            t.SaltosDeLinea(1);
        }
        t.Centrado(true).Linea("Comprobante interno");
    }

    /// <summary>Comprobante (ESC/POS) de pago de un boleto, por duplicado (cliente + archivo).</summary>
    public static byte[] ComprobantePago(EstadoGeneral estado, string numero, int columnas)
    {
        var boleto = estado.BuscarBoleto(numero) ?? throw new ErrorDeNegocio($"No existe el boleto {numero}.");
        ErrorDeNegocio.SiNo(boleto.Estado == EstadoBoleto.Pagado, $"El boleto {numero} todavía no está pagado.");
        var remate = estado.BuscarRemate(boleto.RemateId);
        var carrera = estado.BuscarCarrera(boleto.CarreraId);

        var t = new EscPos(columnas);
        foreach (var via in ViasDelComprobante)
        {
            t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false);
            t.Linea("*** COMPROBANTE DE PAGO ***");
            t.Linea(via).Negrita(false);
            t.Linea(Reportes.Jornada(estado.Configuracion));
            t.Separador();
            t.Linea("BOLETO Nro");
            t.TamanoDoble(true).Linea(boleto.Numero).TamanoDoble(false);
            t.CodigoDeBarras(boleto.Numero).SaltosDeLinea(1);
            t.Separador();
            t.Centrado(false);
            t.Dos("Carrera", carrera?.Numero.ToString() ?? "");
            t.Dos("Remate", remate?.Numero.ToString() ?? "");
            t.Separador();
            t.Centrado(true).Linea("CABALLO");
            t.TamanoDoble(true).Linea(boleto.EtiquetaCaballo).TamanoDoble(false);
            if (!string.IsNullOrWhiteSpace(boleto.NombreParaTicket)) t.Linea(boleto.NombreParaTicket);
            t.Separador();
            t.Centrado(false);
            if (boleto.MotivoReintegro is not null) t.Linea(boleto.MotivoReintegro);
            t.Negrita(true).Dos("Pagado", Plata(boleto.ImporteACobrar ?? 0m)).Negrita(false);
            t.Dos("Fecha y hora", boleto.PagadoEn?.ToLocalTime().ToString("dd/MM/yyyy HH:mm") ?? "");
            t.Dos("Cajero", boleto.PagadoPor ?? "");
            t.Separador();
            FirmaYAviso(t, via);
            t.Corte();
        }
        return t.ABytes();
    }

    private static byte[] Armar(EstadoGeneral estado, Remate remate, List<Boleto> boletos, int columnas, bool esReimpresion = false)
    {
        var carrera = estado.BuscarCarrera(remate.CarreraId);
        var vivos = estado.BoletosDelRemate(remate.Id).Where(b => b.Estado != EstadoBoleto.Cancelado).ToList();
        var pozo = remate.PozoLiquidado ?? vivos.Sum(b => b.Importe);
        var alGanador = remate.ImporteAlGanador ?? (pozo > 0 ? Dinero.Repartir(pozo, remate.Retencion).alGanador : 0m);
        var caballosDelPozo = CaballosDelPozo(vivos);

        var t = new EscPos(columnas);

        foreach (var boleto in boletos)
        {
            var cancelado = boleto.Estado == EstadoBoleto.Cancelado;

            t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false).Negrita(false);
            if (esReimpresion) t.Negrita(true).Linea("** REIMPRESION **").Negrita(false);
            if (cancelado) t.Negrita(true).Linea("*** BOLETO ANULADO ***").Negrita(false);
            t.Separador();

            t.Linea("BOLETO Nro");
            t.TamanoDoble(true).Linea(boleto.Numero).TamanoDoble(false);
            t.CodigoDeBarras(boleto.Numero).SaltosDeLinea(1);
            t.Separador();

            t.Centrado(false);
            t.Dos("Carrera", carrera?.Numero.ToString() ?? "");
            t.Dos("Remate", remate.Numero.ToString());
            t.Dos("Fecha", boleto.CreadoEn.ToLocalTime().ToString("dd/MM/yyyy HH:mm"));
            t.Dos("Jornada", estado.Configuracion.CodigoJornada);
            t.Dos("Casilla", remate.Vendedor);
            t.Separador();

            t.Centrado(false);
            // Caballo e importe con la misma fuente que el número de boleto (doble). Si el
            // nombre es largo, la impresora lo sigue en la línea de abajo.
            t.Negrita(true).TamanoGrande(true).Linea($"C {boleto.EtiquetaCaballo}" + (string.IsNullOrWhiteSpace(boleto.NombreParaTicket) ? "" : " - " + boleto.NombreParaTicket)).TamanoGrande(false).Negrita(false);
            t.SaltosDeLinea(1); // una línea de espacio entre el caballo y el importe
            // El importe va debajo, centrado, en negrita y del mismo tamaño que el
            // caballo (ancho x2, alto x3). Si el importe es tan largo que con ese ancho
            // no entra en el papel, sale en tamaño doble o normal para no cortarse.
            var largo = Plata(boleto.Importe).Length;
            var cabeGrande = largo * 2 <= columnas;
            t.Centrado(true).Negrita(true).TamanoGrande(cabeGrande).Linea(Plata(boleto.Importe)).TamanoGrande(false).Negrita(false);
            t.Centrado(false);
            t.Separador();

            t.Dos("Pozo del remate", Plata(pozo));
            t.Dos("Retencion", Porcentaje(remate.Retencion));
            t.Negrita(true).Dos("A cobrar", Plata(alGanador)).Negrita(false);

            if (caballosDelPozo.Count > 0)
            {
                t.Separador();
                t.Linea("Participan:");
                t.Parrafo(string.Join(", ", caballosDelPozo));
            }

            if (boleto.ImporteACobrar is { } aCobrar && boleto.Estado != EstadoBoleto.Vendido)
            {
                t.Separador();
                t.Negrita(true).Dos("Resultado", boleto.Estado.ToString().ToUpperInvariant()).Negrita(false);
                if (boleto.MotivoReintegro is not null) t.Linea(boleto.MotivoReintegro);
                t.Dos("A cobrar", Plata(aCobrar));
            }

            t.Separador();
            t.Linea("Vendedor: " + boleto.Vendedor);
            t.Centrado(true).Linea("Conserve este ticket.");
            t.Linea("Es el unico comprobante para cobrar.");
            if (!string.IsNullOrWhiteSpace(estado.Configuracion.TextoLegal))
            {
                t.Separador();
                t.Parrafo(estado.Configuracion.TextoLegal);
            }
            t.Centrado(false);
            t.Corte();
        }

        return t.ABytes();
    }

    /// <summary>Igual que <see cref="Tickets"/>: la lista de caballos con boletos vivos en el pozo, no sólo el del boleto actual.</summary>
    private static List<string> CaballosDelPozo(List<Boleto> vivos) =>
        vivos.OrderBy(b => b.NumeroCaballo).Select(b => b.EtiquetaCaballo).Distinct().ToList();
}

/// <summary>
/// La misma información que <see cref="Reportes.DeCarrera"/> /
/// <see cref="Reportes.DeCarreraTicket"/>, pero como ESC/POS para mandar
/// RAW a una impresora térmica — para el que quiere el reporte de una
/// carrera puntual directo en papel de recibo, sin pasar por el
/// navegador.
/// </summary>
public static class ReportesTermicos
{
    private static string Plata(decimal valor) => Servidor.Plata.Pesos(valor);

    /// <summary>
    /// Totales de la carrera (pozo, comisión, apostador) — sin detalle de
    /// caballos, remates ni boletos; para eso está la pantalla de Boletos
    /// y el CSV, o el reporte A4/ticket de <see cref="Reportes.DeCarrera"/>.
    /// El papel térmico es corto y no da para el detalle.
    /// </summary>
    public static byte[] DeCarrera(EstadoGeneral estado, long carreraId, int columnas)
    {
        var carrera = Vistas.Carrera(estado, carreraId);

        var t = new EscPos(columnas);
        t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false);
        var titulo = "REPORTE CARRERA " + carrera.Numero + (string.IsNullOrWhiteSpace(carrera.Nombre) ? "" : " - " + carrera.Nombre) + (carrera.Anulada ? " - ANULADA" : "");
        t.Linea(titulo).Negrita(false);
        t.Linea(Reportes.Jornada(estado.Configuracion)).Linea($"{estado.Configuracion.Fecha:dd/MM/yyyy}");
        t.Separador();

        t.Centrado(false);
        var resumen = Vistas.ResumenDeCarrera(estado, carreraId);

        // Remates (pozos): numero | caballos | importe | a pagar al apostador.
        t.Negrita(true).Dos("Remate | Cab.", "Importe | A pagar").Negrita(false);
        foreach (var f in resumen.Remates)
            t.Dos($"{f.Numero} | {f.Caballos}", $"{Servidor.Plata.ConSeparadores(f.Importe, 0)} | {Servidor.Plata.ConSeparadores(f.APagar, 0)}");
        if (resumen.Remates.Count == 0) t.Linea("Sin remates.");
        t.Separador();

        // Cierre de la carrera.
        t.Dos("Remates (tickets)", resumen.TotalRemates.ToString());
        t.Dos("Importe bruto", Plata(resumen.Bruto));
        t.Dos("Neto apostadores", Plata(resumen.Neto));
        t.Dos("Utilidad", Plata(resumen.Utilidad));
        t.Dos("Rematador", Plata(resumen.Rematador));
        t.Negrita(true).Dos("Saldo hipodromo", Plata(resumen.SaldoHipodromo)).Negrita(false);
        t.Separador();
        t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
        t.Corte();

        return t.ABytes();
    }

    /// <summary>
    /// Igual lógica que <see cref="DeCarrera"/> pero de toda la reunión:
    /// una fila de totales (pozo, comisión, apostador) por cada carrera, y
    /// el total de la jornada entera al final — mismo criterio que la
    /// tabla de <see cref="Reportes.DeReunion"/> (A4), acá en ESC/POS
    /// para mandar RAW a la impresora térmica.
    /// </summary>
    public static byte[] DeReunion(EstadoGeneral estado, int columnas)
    {
        var carreras = Vistas.Carreras(estado);

        var t = new EscPos(columnas);
        t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false);
        t.Linea("REPORTE DE LA REUNION").Negrita(false);
        t.Linea(Reportes.Jornada(estado.Configuracion)).Linea($"{estado.Configuracion.Fecha:dd/MM/yyyy}");
        t.Separador();

        t.Centrado(false);
        if (carreras.Count == 0) t.Linea("Sin carreras cargadas.");
        foreach (var c in carreras)
        {
            var titulo = "Carrera " + c.Numero + (string.IsNullOrWhiteSpace(c.Nombre) ? "" : " " + c.Nombre);
            t.Negrita(true).Linea(titulo).Negrita(false);
            t.Dos("  Pozo", Plata(c.PozoVendido));
            t.Dos("  Comision", Plata(c.Comision));
            var rematadorC = Math.Round(c.PozoVendido * (c.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador), 2, MidpointRounding.AwayFromZero);
            t.Dos("  Rematador", Plata(rematadorC));
            t.Dos("  Saldo hipodromo", Plata(c.Comision - rematadorC));
            t.Dos("  Apostador", Plata(c.Apostador));
        }
        t.Separador();

        t.Negrita(true);
        t.Dos("Total Pozo", Plata(carreras.Sum(c => c.PozoVendido)));
        var rematadorTotal = carreras.Sum(c =>
            Math.Round(c.PozoVendido * (c.PorcentajeRematadorPropio ?? estado.Configuracion.PorcentajeRematador), 2, MidpointRounding.AwayFromZero));
        t.Dos("Total Comision", Plata(carreras.Sum(c => c.Comision)));
        t.Dos("Total Rematador", Plata(rematadorTotal));
        t.Dos("Total Saldo hipodromo", Plata(carreras.Sum(c => c.Comision) - rematadorTotal));
        t.Dos("Total Apostador", Plata(carreras.Sum(c => c.Apostador)));
        t.Negrita(false);
        t.Separador();
        t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
        t.Corte();

        return t.ABytes();
    }

    /// <summary>Un reporte por pozo (ESC/POS): carrera, remate, competidores con importe, descuento y neto, y totales.</summary>
    public static byte[] DePozo(EstadoGeneral estado, long remateId, int columnas) =>
        Pozos(estado, new List<long> { remateId }, columnas);

    /// <summary>Un reporte por cada pozo de la carrera, uno tras otro (cada uno con su corte).</summary>
    public static byte[] DePozosDeCarrera(EstadoGeneral estado, long carreraId, int columnas)
    {
        var ids = Vistas.IdsDeRematesVivos(estado, carreraId);
        ErrorDeNegocio.SiNo(ids.Count > 0, "Esa carrera todavia no tiene remates.");
        return Pozos(estado, ids, columnas);
    }

    private static byte[] Pozos(EstadoGeneral estado, List<long> remateIds, int columnas)
    {
        var t = new EscPos(columnas);
        foreach (var id in remateIds)
        {
            var p = Vistas.ResumenDePozo(estado, id);

            t.Centrado(true).Negrita(true).TamanoDoble(true).Linea(estado.Configuracion.Hipodromo).TamanoDoble(false);
            t.Linea("REPORTE POR POZO").Negrita(false);
            t.Linea(Reportes.Jornada(estado.Configuracion)).Linea($"{estado.Configuracion.Fecha:dd/MM/yyyy}");
            t.Separador();

            t.Centrado(false);
            t.Negrita(true).Dos($"Carrera {p.NumeroCarrera}", $"Remate {p.NumeroRemate}").Negrita(false);
            t.Linea($"Total competidores: {p.Competidores.Count}");
            t.Separador();

            // Una línea por caballo: "C N - Nombre ........ importe".
            foreach (var c in p.Competidores)
                t.Dos($"C {c.Etiqueta}" + (string.IsNullOrWhiteSpace(c.Nombre) ? "" : " - " + c.Nombre), Plata(c.Importe));

            // Abajo de todo: el total, el descuento (% y valor) y el neto a pagar.
            t.Separador();
            t.Dos("Total", Plata(p.Pozo));
            t.Dos($"Descuento {Servidor.Plata.Porcentaje(p.Retencion)}", Plata(p.Descuento));
            t.Negrita(true).Dos("Neto a pagar", Plata(p.Neto)).Negrita(false);
            t.Separador();
            t.Centrado(true).Linea($"Generado {DateTimeOffset.Now:dd/MM/yyyy HH:mm}");
            t.Corte();
        }
        return t.ABytes();
    }
}
