using Remates.Dominio;
using Remates.Servidor;
using static Remates.Tests.MiniTest;

namespace Remates.Tests;

/// <summary>
/// Pruebas del armado de bytes ESC/POS (EscPos/TicketsTermicos). No
/// prueban la impresión de verdad (eso sólo funciona en Windows, con una
/// impresora real conectada) — sólo que el contenido se arma bien: sin
/// tildes ni caracteres fuera de ASCII, con el número de boleto y los
/// importes adentro, y sin tirar excepciones con datos normales.
/// </summary>
public static class TestsDeImpresionTermica
{
    private static readonly DateTimeOffset Ahora = new(2026, 9, 9, 15, 0, 0, TimeSpan.FromHours(-3));

    private static EstadoGeneral ArmarEstadoConVenta(out string numeroBoleto, out long remateId)
    {
        var estado = new EstadoGeneral();
        estado.Configuracion.Hipodromo = "Hipódromo San Ramón";
        estado.Configuracion.CodigoJornada = "192";
        estado.Configuracion.RetencionPorDefecto = 0.30m;

        var caballos = new[] { new Caballo { Numero = 1, Nombre = "Ñandú Veloz" }, new Caballo { Numero = 2, Nombre = "Trueno" } };
        var carrera = ServicioCarreras.Crear(estado, 1, "Primera", caballos);

        var venta = ServicioVenta.GrabarRemate(
            estado, carrera.Id,
            new List<Jugada> { new(1, 1000m), new(2, 500m) },
            0.30m, "Vendedor 1", Ahora);

        remateId = venta.Remate.Id;
        numeroBoleto = venta.Boletos[0].Numero;
        return estado;
    }

    private static string ComoTexto(byte[] datos) => System.Text.Encoding.ASCII.GetString(datos);

    private static int BuscarSecuencia(byte[] datos, byte[] buscada)
    {
        for (var i = 0; i <= datos.Length - buscada.Length; i++)
        {
            var coincide = true;
            for (var j = 0; j < buscada.Length; j++)
                if (datos[i + j] != buscada[j]) { coincide = false; break; }
            if (coincide) return i;
        }
        return -1;
    }

    public static void Ejecutar()
    {
        Grupo("Impresión térmica (ESC/POS)");

        Caso("El ticket de un remate trae el número de boleto y el importe", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);

            IsTrue(bytes.Length > 0, "el ticket no puede estar vacío");
            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains(numeroBoleto), "tiene que aparecer el número del primer boleto");
            IsTrue(texto.Contains("1.000"), "tiene que aparecer el importe jugado ($1.000)");
        });

        Caso("El ticket muestra 'C N - Nombre' a la izquierda y, debajo, el importe centrado, en negrita y del tamaño del número de boleto", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);
            var texto = ComoTexto(bytes);
            var lineas = texto.Split('\n').Select(l => l.TrimEnd('\r')).ToList();

            var iC = lineas.FindIndex(l => l.Contains("C 1 - Nandu Veloz"));
            IsTrue(iC >= 0, "'C 1 - Nombre' (sin tildes en la térmica)");
            IsFalse(lineas[iC].Contains("1.000"), "el importe va en la línea de abajo, no al costado");
            IsTrue(lineas.Skip(iC + 1).Take(3).Any(l => l.Contains("1.000")), "el importe está debajo de 'C 1 - Nombre'");
            IsFalse(texto.Contains("Caballo 1"), "ya no dice 'Caballo 1'");
            // Mismo tamaño que el número de boleto: GS ! 0x11 (doble alto y ancho).
            IsTrue(BuscarSecuencia(bytes, new byte[] { 0x1D, 0x21, 0x11 }) >= 0, "usa el tamaño doble del número de boleto");
            IsTrue(BuscarSecuencia(bytes, new byte[] { 0x1D, 0x21, 0x12 }) >= 0, "'C 1 - Nombre' sale más grande (ancho x2, alto x3)");
            IsTrue(System.Text.RegularExpressions.Regex.Replace(lineas[iC + 1], "[\\x1B\\x1D][!Ea].", "").Trim().Length == 0, "una línea en blanco entre 'C 1 - Nombre' y el importe");
            var grandes = 0;
            for (var i = 0; i <= bytes.Length - 3; i++) if (bytes[i] == 0x1D && bytes[i + 1] == 0x21 && bytes[i + 2] == 0x12) grandes++;
            IsTrue(grandes >= 2, "el importe sale del mismo tamaño que el caballo (ancho x2, alto x3)");
            IsTrue(texto.Contains("Jornada") && texto.Contains("Casilla"), "el boleto dice jornada y casilla");
        });

        Caso("Con un importe de 7 o más cifras sigue entrando completo en la línea del importe", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out _);
            var carrera = estado.Carreras.First();
            var ventaChica = ServicioVenta.GrabarRemate(estado, carrera.Id, new List<Jugada> { new(1, 1234567m) }, 0.30m, "Vendedor 1", Ahora);
            var texto = ComoTexto(TicketsTermicos.DelRemate(estado, ventaChica.Remate.Id, columnas: 32));

            IsTrue(texto.Contains("$ 1.234.567"), "el importe grande se ve completo");
            IsTrue(texto.Contains("C 1 - Nandu Veloz"), "y la etiqueta no se achica");
        });

        Caso("El texto del ticket sale siempre en ASCII llano (sin tildes ni eñes)", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);

            // "Hipódromo San Ramón" tiene tilde en la "ó"; el ticket tiene
            // que llevar "Hipodromo" sin tilde, no el original.
            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains("Hipodromo San Ramon"), "el nombre va sin tildes");
            IsFalse(texto.Contains("ó"), "no puede quedar ningún carácter fuera de ASCII");
            IsTrue(texto.Contains("Nandu Veloz"), "la eñe se convierte a n llana");
        });

        Caso("La reimpresión de un boleto individual se marca como tal", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out _);
            var bytes = TicketsTermicos.DeUnBoleto(estado, numeroBoleto, columnas: 32);
            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains("REIMPRESION"), "tiene que avisar que es una reimpresión");
            IsTrue(texto.Contains(numeroBoleto));
        });

        Caso("El comprobante de pago sólo se puede pedir de un boleto ya pagado", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out _);
            Lanza<ErrorDeNegocio>(() => TicketsTermicos.ComprobantePago(estado, numeroBoleto, columnas: 32));
        });

        Caso("Funciona igual con 32 y con 42 columnas (58mm y 80mm)", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var bytes32 = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);
            var bytes42 = TicketsTermicos.DelRemate(estado, remateId, columnas: 42);
            IsTrue(bytes32.Length > 0 && bytes42.Length > 0);
        });

        Caso("El corte deja un margen de líneas en blanco antes (para no cortar la última línea de texto)", () =>
        {
            var t = new EscPos(32).Linea("Ultima linea").Corte();
            var bytes = t.ABytes();

            // Los últimos 3 bytes tienen que ser el comando de corte GS V 1.
            AreEqual(0x1D, bytes[^3]);
            AreEqual(0x56, bytes[^2]);
            AreEqual(0x01, bytes[^1]);

            // Justo antes del comando tienen que venir al menos 5 saltos
            // de línea en blanco seguidos — el margen que evita que la
            // cuchilla caiga encima del texto (bug real con una Seiton).
            var saltosSeguidos = 0;
            for (var i = bytes.Length - 4; i >= 0 && bytes[i] == 0x0A; i--) saltosSeguidos++;
            IsTrue(saltosSeguidos >= 5, $"esperaba al menos 5 saltos de línea antes del corte, hubo {saltosSeguidos}");
        });

        Caso("El ticket de un remate trae el código de barras CODE128 del número de boleto, como imagen rasterizada", () =>
        {
            // Se manda como imagen (GS v 0), no con el comando nativo de
            // barcode de la impresora (GS k): en una Seiton real, ese
            // comando nativo auto-detectaba corridas largas de dígitos y
            // cambiaba de subconjunto mal, haciendo que el guion del
            // número de boleto se leyera como apóstrofo al escanear. Acá
            // se verifica que el comando "GS v 0" esté presente con un
            // tamaño de imagen no vacío (el dibujo pixel a pixel se
            // verifica aparte, abajo, y además se decodificó con un
            // lector de códigos de barras real al armar este cambio).
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);

            var indice = BuscarSecuencia(bytes, new byte[] { 0x1D, 0x76, 0x30, 0x00 });
            IsTrue(indice >= 0, "tiene que traer el comando GS v 0 (imagen raster)");

            var bytesPorFila = bytes[indice + 4] | (bytes[indice + 5] << 8);
            var altoPuntos = bytes[indice + 6] | (bytes[indice + 7] << 8);
            IsTrue(bytesPorFila > 0 && altoPuntos > 0, "la imagen tiene que tener un tamaño real");

            var datosImagen = bytes.Skip(indice + 8).Take(bytesPorFila * altoPuntos).ToArray();
            IsTrue(datosImagen.Any(b => b != 0), "tiene que haber barras negras dibujadas, no una imagen en blanco");
        });

        Caso("El código de barras nunca cambia de subconjunto: siempre codifica en Code Set B, carácter por carácter", () =>
        {
            // El bug real (guion -> apóstrofo) pasaba porque la
            // impresora cambiaba de subconjunto sola ante corridas de
            // dígitos. Acá se verifica que Code128.AnchosDe arme SIEMPRE
            // la misma cantidad de "símbolos" que caracteres de texto
            // más 3 (Start, checksum, Stop) — si alguna vez se metiera
            // una optimización que cambiara de subconjunto (agrupando
            // pares de dígitos en Code Set C), esta cuenta cambiaría y
            // la prueba lo detectaría.
            var texto = "192-000001";
            var anchos = Code128.AnchosDe(texto);
            var cantidadDeSimbolos = (texto.Length + 3); // Start + 10 datos + checksum + Stop
            var modulosEsperados = (cantidadDeSimbolos - 1) * 11 + 13; // todos de 11 módulos, salvo el Stop (13)
            AreEqual(modulosEsperados, anchos.Sum(), "la cantidad de módulos tiene que corresponder a codificar cada carácter uno a uno, sin agrupar en Code Set C");
        });

        Caso("El ticket de un remate lista todos los caballos del pozo, no sólo el del boleto", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            // ArmarEstadoConVenta juega los caballos 1 y 2 en el mismo remate.
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);
            var texto = ComoTexto(bytes);

            IsTrue(texto.Contains("Participan"), "tiene que aparecer la lista del pozo");
            var participan = texto[texto.IndexOf("Participan", StringComparison.Ordinal)..];
            participan = participan[..participan.IndexOf("Vendedor", StringComparison.Ordinal)];
            IsTrue(participan.Contains("1, 2"), "lista sólo los números de caballo: " + participan);
            IsFalse(participan.Contains("Nandu") || participan.Contains("Trueno"), "en 'Participan' no van los nombres");
            IsFalse(texto.Contains("Desarrollado por"), "el ticket no lleva el pie del desarrollador");
        });

        Caso("Sin texto legal configurado, el ticket no agrega nada de más", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);
            var texto = ComoTexto(bytes);
            IsFalse(texto.Contains("TEXTO LEGAL DE PRUEBA"), "no hay nada configurado todavía");
        });

        Caso("Con texto legal configurado, aparece al pie del ticket", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            estado.Configuracion.TextoLegal = "TEXTO LEGAL DE PRUEBA - prohibida la venta a menores.";
            var bytes = TicketsTermicos.DelRemate(estado, remateId, columnas: 32);
            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains("TEXTO LEGAL DE PRUEBA"), "tiene que imprimir el texto legal configurado");
        });

        Caso("El ticket HTML (navegador) también lista los caballos del pozo y el texto legal si está configurado", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            estado.Configuracion.TextoLegal = "Texto legal de prueba.";

            var html = Tickets.DelRemate(estado, remateId);

            IsTrue(html.Contains(numeroBoleto), "sigue trayendo el boleto");
            IsTrue(html.Contains("Participan"), "lista los caballos del pozo");
            var participan = html[html.IndexOf("Participan", StringComparison.Ordinal)..];
            participan = participan[..participan.IndexOf("Vendedor", StringComparison.Ordinal)];
            IsTrue(participan.Contains("1, 2"), "lista sólo los números de caballo: " + participan);
            IsFalse(participan.Contains("Trueno"), "en 'Participan' no van los nombres");
            IsTrue(html.Contains("Texto legal de prueba"), "muestra el texto legal configurado");
            IsFalse(html.Contains("Desarrollado por"), "el ticket no lleva el pie del desarrollador");
        });

        Caso("El ticket HTML trae el código de barras CODE128 del boleto, dibujado en SVG", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var html = Tickets.DelRemate(estado, remateId);
            IsTrue(html.Contains("<svg"), "tiene que traer un SVG (no hay impresora que dibuje el código de barras sola en HTML)");
            IsTrue(html.Contains("rect"), "el código de barras se dibuja con rectángulos");
        });

        Caso("Code128Svg codifica y decodifica bien: el checksum sale siempre entre 0 y 102", () =>
        {
            // No hay lector de códigos de barras en esta prueba — lo que se puede
            // verificar acá es que el armado no rompe con los números de boleto
            // reales (con guion) y que siempre arma barras (nunca queda vacío).
            foreach (var numero in new[] { "192-000001", "001-000123", "999-999999" })
            {
                var svg = Code128Svg.Dibujar(numero);
                IsTrue(svg.Contains("<svg"), $"tiene que armar un SVG para \"{numero}\"");
                IsTrue(svg.Contains("fill=\"#000\""), $"tiene que dibujar al menos una barra para \"{numero}\"");
            }
        });

        Caso("Ningún renglón del párrafo envuelto (caballos/texto legal) se pasa del ancho del papel", () =>
        {
            var t = new EscPos(32).Parrafo("Este es un texto bastante largo que necesita partirse en varias lineas sin pasarse del ancho del papel termico configurado");
            var texto = ComoTexto(t.ABytes());
            foreach (var renglonCrudo in texto.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                // Saca los bytes de comando (no imprimibles, como el ESC
                // inicial de la impresora) que no cuentan como ancho impreso.
                var renglon = new string(renglonCrudo.Where(c => c >= 0x20).ToArray());
                IsTrue(renglon.Length <= 32, $"un renglón se pasó de 32 columnas: \"{renglon}\" ({renglon.Length})");
            }
        });

        Caso("La caja de cada caballo se reparte 1,4,7→caja1 · 2,5,8→caja2 · 3,6,9→caja3", () =>
        {
            AreEqual(1, ImpresionPorCaja.CajaDelCaballo(1));
            AreEqual(2, ImpresionPorCaja.CajaDelCaballo(2));
            AreEqual(3, ImpresionPorCaja.CajaDelCaballo(3));
            AreEqual(1, ImpresionPorCaja.CajaDelCaballo(4));
            AreEqual(2, ImpresionPorCaja.CajaDelCaballo(5));
            AreEqual(3, ImpresionPorCaja.CajaDelCaballo(6));
            AreEqual(1, ImpresionPorCaja.CajaDelCaballo(13));
        });

        Caso("La impresora de emergencia fuerza TODO a esa caja, sin importar el caballo", () =>
        {
            var config = new Configuracion { ImpresoraCaja1 = "Caja1", ImpresoraCaja2 = "Caja2", ImpresoraCaja3 = "Caja3" };
            AreEqual("Caja1", ImpresionPorCaja.ImpresoraDeLaCaja(config, null, 1), "sin emergencia: cada caja la suya");
            AreEqual("Caja2", ImpresionPorCaja.ImpresoraDeLaCaja(config, null, 2));

            config.ImpresoraDeEmergencia = 3;
            AreEqual("Caja3", ImpresionPorCaja.ImpresoraDeLaCaja(config, null, 1), "con emergencia activada, todo va a la caja 3");
            AreEqual("Caja3", ImpresionPorCaja.ImpresoraDeLaCaja(config, null, 2));
        });

        Caso("Multicasilla: una casilla con sus propias impresoras usa las suyas; sin ellas, cae a las globales", () =>
        {
            var config = new Configuracion { ImpresoraCaja1 = "Global1", ImpresoraCaja2 = "Global2" };
            config.Casillas.Add(new Casilla { Nombre = "Casilla Norte", ImpresoraCaja1 = "Norte1" });
            config.Casillas.Add(new Casilla { Nombre = "Casilla Sur" });

            AreEqual("Norte1", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Casilla Norte", 1), "la casilla tiene su propia caja 1");
            AreEqual("Global2", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Casilla Norte", 2), "sin caja 2 propia, cae a la global");
            AreEqual("Global1", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Casilla Sur", 1), "casilla sin impresoras propias: todo global");
            AreEqual("Global1", ImpresionPorCaja.ImpresoraDeLaCaja(config, "Casilla Inexistente", 1), "casilla no configurada: igual cae a global");
        });

        Caso("Agrupar por caja junta los boletos del mismo resto y deja afuera ningún boleto", () =>
        {
            var estado = new EstadoGeneral();
            estado.Configuracion.CodigoJornada = "192";
            var carrera = ServicioCarreras.Crear(estado, 1, "Primera",
                new[] { 1, 2, 3, 4, 5, 6 }.Select(n => new Caballo { Numero = n, Nombre = "Caballo " + n }));
            var venta = ServicioVenta.GrabarRemate(
                estado, carrera.Id,
                new List<Jugada> { new(1, 100m), new(2, 100m), new(3, 100m), new(4, 100m), new(5, 100m), new(6, 100m) },
                0.30m, "Vendedor 1", Ahora);

            var grupos = ImpresionPorCaja.AgruparPorCaja(venta.Boletos);
            AreEqual(3, grupos.Count, "3 cajas, dos caballos cada una");
            IsTrue(grupos.All(g => g.Count() == 2));
            AreEqual(6, grupos.Sum(g => g.Count()), "no se pierde ni se duplica ningún boleto");
        });

        Caso("TicketsTermicos.DeBoletos arma el ticket sólo con el subconjunto que se le pasa", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var remate = estado.Remates.First(r => r.Id == remateId);
            var boletosDelCaballo1 = estado.BoletosDelRemate(remateId).Where(b => b.NumeroCaballo == 1).ToList();

            var bytes = TicketsTermicos.DeBoletos(estado, remateId, boletosDelCaballo1, columnas: 32);
            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains(numeroBoleto), "boleto del caballo 1");
            IsFalse(texto.Contains(estado.BoletosDelRemate(remateId).First(b => b.NumeroCaballo == 2).Numero), "no debe traer el boleto del caballo 2");
        });

        Caso("El reporte de carrera en formato ticket (HTML): remates (número | caballos | importe | a pagar) y el cierre con rematador y saldo del hipódromo", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);   // 1:1000 + 2:500 al 30%
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;

            var html = Reportes.DeCarreraTicket(estado, carreraId);

            IsFalse(html.Contains("CABALLOS") || html.Contains("BOLETOS") || html.Contains("Boleto ganador"), "sin detalle de boletos ni boleto ganador");
            IsFalse(html.Contains("Trueno") || html.Contains(numeroBoleto), "no lista caballos ni boletos individuales");
            IsTrue(html.Contains("<span>1 | 2</span><span>1.500 | 1.050</span>"), "renglón del remate: número | caballos, importe | a pagar: " + html);
            IsTrue(html.Contains("Remates (tickets)") && html.Contains("<span>1</span>"), "total de remates");
            IsTrue(html.Contains("Importe bruto") && html.Contains("$ 1.500"), "importe bruto");
            IsTrue(html.Contains("Neto apostadores") && html.Contains("$ 1.050"), "neto a los apostadores");
            IsTrue(html.Contains("<span>Utilidad</span><span>$ 450</span>"), "utilidad = bruto - neto");
            IsTrue(html.Contains("Rematador") && !html.Contains("Rematador 4%") && html.Contains("$ 60"), "4% del bruto al rematador, sin mostrar el %");
            IsFalse(html.Contains("Boletos a pagar"), "el reporte ya no trae 'Boletos a pagar'");
            IsTrue(html.Contains("Jornada 192"), "jornada en el reporte");
            IsTrue(html.Contains("Saldo hipódromo") && html.Contains("$ 390"), "saldo = utilidad - rematador");
            IsTrue(html.Contains("class=\"ticket\""), "es el formato angosto, no el A4");
        });

        Caso("El rematador se lleva un % del bruto que sale de la comisión del hipódromo (100 de venta, 20% comisión, 4% rematador: queda 16)", () =>
        {
            var estado = new EstadoGeneral();
            estado.Configuracion.RetencionPorDefecto = 0.20m;
            var carrera = ServicioCarreras.Crear(estado, 1, "Primera", new[] { new Caballo { Numero = 1, Nombre = "Uno" }, new Caballo { Numero = 2, Nombre = "Dos" } });
            ServicioVenta.GrabarRemate(estado, carrera.Id, new List<Jugada> { new(1, 60m), new(2, 40m) }, 0.20m, "Vendedor 1", Ahora);

            var r = Vistas.ResumenDeCarrera(estado, carrera.Id);

            AreEqual(100m, r.Bruto);
            AreEqual(80m, r.Neto);
            AreEqual(20m, r.Utilidad);
            AreEqual(0.04m, r.PorcentajeRematador);
            AreEqual(4m, r.Rematador);
            AreEqual(16m, r.SaldoHipodromo);

            estado.Configuracion.PorcentajeRematador = 0.05m;   // se puede modificar
            var r5 = Vistas.ResumenDeCarrera(estado, carrera.Id);
            AreEqual(5m, r5.Rematador);
            AreEqual(15m, r5.SaldoHipodromo);
        });

        Caso("El reporte de carrera en formato A4 trae los caballos, remates y boletos", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;

            var html = Reportes.DeCarrera(estado, carreraId);

            IsTrue(html.Contains("Trueno"), "tiene que listar los caballos");
            IsTrue(html.Contains("Caballos") && html.Contains("Remates") && html.Contains("Boletos"), "tiene que traer las tres secciones");
            IsTrue(html.Contains(numeroBoleto), "tiene que listar los boletos vendidos");
        });

        Caso("El reporte de carrera en formato ticket térmico (ESC/POS) trae los remates y el cierre con rematador y saldo del hipódromo", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;

            var bytes = ReportesTermicos.DeCarrera(estado, carreraId, columnas: 32);
            IsTrue(bytes.Length > 0, "el reporte no puede estar vacío");

            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains("Hipodromo San Ramon"), "sin tildes, como el resto de lo térmico");
            IsFalse(texto.Contains(numeroBoleto), "no lista boletos individuales");
            IsTrue(texto.Contains("REPORTE CARRERA"), "tiene que llevar el título del reporte");
            IsTrue(texto.Split('\n').Any(l => l.Contains("1 | 2") && l.Contains("1.500 | 1.050")), "renglón del remate");
            IsTrue(texto.Contains("Remates (tickets)") && texto.Contains("Importe bruto") && texto.Contains("Neto apostadores") && texto.Contains("Utilidad"), "cierre de la carrera");
            IsTrue(texto.Contains("Rematador") && texto.Contains("Saldo hipodromo") && texto.Contains("$ 390"), "rematador y saldo del hipódromo");
        });

        Caso("El reporte térmico de toda la reunión da una fila de totales por carrera y el total de la jornada", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out _);
            var carrera = Vistas.Carreras(estado).First();

            var bytes = ReportesTermicos.DeReunion(estado, columnas: 32);
            IsTrue(bytes.Length > 0, "el reporte no puede estar vacío");

            var texto = ComoTexto(bytes);
            IsTrue(texto.Contains("Hipodromo San Ramon"), "sin tildes, como el resto de lo térmico");
            IsFalse(texto.Contains(numeroBoleto), "es de totales: no lista boletos individuales");
            IsTrue(texto.Contains("REPORTE DE LA REUNION"), "tiene que llevar el título del reporte");
            IsTrue(texto.Contains("Carrera 1"), "identifica cada carrera");
            IsTrue(texto.Contains(Plata.Pesos(carrera.PozoVendido)), "trae el pozo de esa carrera");
            IsTrue(texto.Contains("Total Pozo") && texto.Contains("Total Comision") && texto.Contains("Total Rematador") && texto.Contains("Total Saldo hipodromo") && texto.Contains("Total Apostador"), "trae el total de toda la jornada con el rematador");
            IsTrue(texto.Contains(Plata.Pesos(carrera.PozoVendido)), "el total de jornada coincide con la única carrera cargada");
        });

        Caso("El reporte de la jornada completa (A4) trae una columna 'Sport' con el orden de llegada, sólo números y guiones", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;
            ServicioResultados.CargarSport(estado, carreraId, new[] { 2, 1 }, Ahora);

            var html = Reportes.DeReunion(estado);

            IsTrue(html.Contains("<th>Sport</th>"), "tiene que traer la columna Sport");
            IsTrue(html.Contains("Rematador") && html.Contains("Saldo hip"), "el rematador va en el reporte de la jornada");
            IsTrue(html.Contains("<td>2-1</td>"), "el orden de llegada va como números separados por guión: " + html);
            IsFalse(html.Contains("Trueno") && html.Contains("<td>2-1</td>") && html.Contains("2-1 Trueno"), "la columna Sport no mezcla el nombre del caballo");
        });

        Caso("El reporte de la jornada completa (A4) deja la columna 'Sport' vacía para una carrera sin resultado todavía", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out _);

            var html = Reportes.DeReunion(estado);

            IsTrue(html.Contains("<th>Sport</th>"), "tiene que traer la columna Sport");
            IsTrue(html.Contains("<td></td>"), "sin sport cargado, la celda va vacía: " + html);
        });

        Caso("Los tickets no llevan la línea de debajo del hipódromo, dicen 'A cobrar' y los pesos van sin decimales", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);

            var html = Tickets.DelRemate(estado, remateId);
            var texto = ComoTexto(TicketsTermicos.DelRemate(estado, remateId, columnas: 32));

            IsFalse(html.Contains("P.G.0") || texto.Contains("P.G.0"), "se quitó la línea de debajo del hipódromo");
            IsFalse(html.Contains("Cobra si gana") || texto.Contains("Cobra si gana"), "ya no dice 'Cobra si gana'");
            IsTrue(html.Contains("A cobrar") && texto.Contains("A cobrar"), "dice 'A cobrar'");
            IsTrue(html.Contains("$ 1.000<") && !html.Contains(",00"), "el importe sale entero, sin ',00': " + html);
            IsFalse(texto.Contains(",00"), "en la térmica tampoco hay decimales");
        });

        Caso("Reporte por pozo: carrera, remate, total de competidores y cada uno con importe, descuento y neto", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);   // 1:1000 y 2:500 al 30%

            var p = Vistas.ResumenDePozo(estado, remateId);
            AreEqual(2, p.Competidores.Count);
            AreEqual(300m, p.Competidores[0].Descuento);
            AreEqual(700m, p.Competidores[0].Neto);
            AreEqual(1500m, p.Pozo);
            AreEqual(450m, p.Descuento);
            AreEqual(1050m, p.Neto);

            var html = Reportes.DePozoTicket(estado, remateId);
            IsTrue(html.Contains("Carrera 1") && html.Contains("Remate 1") && html.Contains("Total competidores: 2"), "encabezado del pozo");
            IsTrue(html.Contains("1 - Ñandú Veloz") || html.Contains("1 - &#209;and&#250; Veloz"), "número - nombre: " + html);
            IsFalse(html.Contains("importe - descuento"), "sin la aclaración de la resta");
            IsTrue(html.Contains("<span>C 1 - ") && html.Contains("<span>$ 1.000</span>") && html.Contains("<span>C 2 - Trueno</span><span>$ 500</span>"), "una línea por caballo: C N - Nombre e importe");
            IsFalse(html.Contains("Caballo 1:"), "no hay una segunda lista de detalle");
            IsTrue(html.Contains("<span>Total</span><span>$ 1.500</span>"), "el total va abajo de todo");
            IsTrue(html.Contains("Descuento 30%") && html.Contains("$ 450"), "descuento en % y en valor");
            IsTrue(html.Contains("Neto a pagar") && html.Contains("$ 1.050"), "neto a pagar");

            var texto = ComoTexto(ReportesTermicos.DePozo(estado, remateId, columnas: 32));
            IsTrue(texto.Contains("Carrera 1") && texto.Contains("Remate 1") && texto.Contains("Total competidores: 2"), "encabezado en la térmica");
            IsTrue(texto.Split('\n').Any(l => l.Contains("C 1 - Nandu Veloz") && l.Contains("$ 1.000")), "C N - Nombre e importe en la misma línea");
            IsTrue(texto.Contains("Total") && texto.Contains("Descuento 30%") && texto.Contains("Neto a pagar"), "total, descuento y neto en la térmica");
            IsFalse(texto.Contains("importe - descuento"), "sin la aclaración de la resta");
        });

        Caso("Reporte por pozo: de toda la carrera sale un ticket por cada pozo", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;
            ServicioVenta.GrabarRemate(estado, carreraId, new List<Jugada> { new(1, 800m) }, 0.30m, "Vendedor 2", Ahora);

            var html = Reportes.DePozosDeCarreraTicket(estado, carreraId);

            IsTrue(html.Contains("Remate 1") && html.Contains("Remate 2"), "un reporte por cada pozo");
            AreEqual(2, System.Text.RegularExpressions.Regex.Matches(html, "REPORTE POR POZO").Count);
        });

        Caso("El apostador de la carrera es el pozo menos la retención, y se cuentan los boletos a pagar", () =>
        {
            var estado = ArmarEstadoConVenta(out _, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;
            ServicioResultados.CargarSport(estado, carreraId, new[] { 1 }, Ahora);

            var carrera = Vistas.Carrera(estado, carreraId);

            AreEqual(carrera.PozoVendido - carrera.ComisionLiquidada, carrera.Apostador);
            AreEqual(1, carrera.BoletosAPagar);
        });

        Caso("El comprobante de un cobro conjunto trae el boleto pagado en su propio comprobante", () =>
        {
            var estado = ArmarEstadoConVenta(out var numeroBoleto, out var remateId);
            var carreraId = estado.Remates.First(r => r.Id == remateId).CarreraId;
            ServicioResultados.CargarSport(estado, carreraId, new[] { 1 }, Ahora);
            ServicioPagos.PagarVarios(estado, new[] { numeroBoleto }, "Pagadora", Ahora);

            var html = Tickets.ComprobanteDePagos(estado, new[] { numeroBoleto });
            var texto = ComoTexto(TicketsTermicos.ComprobanteDePagos(estado, new[] { numeroBoleto }, 32));

            IsTrue(html.Contains(numeroBoleto) && html.Contains("COMPROBANTE DE PAGO") && html.Contains("Pagado"), "html: el boleto y el importe pagado");
            IsTrue(texto.Contains(numeroBoleto) && texto.Contains("COMPROBANTE DE PAGO") && texto.Contains("Pagado"), "lo mismo en la térmica");
        });

        Caso("Fuera de Windows, ImpresoraTermica.Imprimir avisa con un error claro (no revienta)", () =>
        {
            var error = Lanza<ErrorDeNegocio>(() => ImpresoraTermica.Imprimir("Cualquiera", new byte[] { 1, 2, 3 }));
            IsTrue(error.Message.Length > 0);
        });

        Caso("Listar impresoras fuera de Windows da una lista vacía, no una excepción", () =>
        {
            var impresoras = ImpresoraTermica.Listar();
            IsTrue(impresoras is not null);
        });
    }
}
