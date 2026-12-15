using System.Runtime.InteropServices;
using Remates.Dominio;

namespace Remates.Servidor;

/// <summary>
/// Manda bytes RAW (ya armados por <see cref="EscPos"/>/<see cref="TicketsTermicos"/>)
/// directo a una impresora instalada en Windows, sin pasar por el diálogo
/// de impresión del navegador. Es el patrón clásico de Microsoft para
/// esto (KB Q322091, "RawPrinterHelper"): abrir la impresora con
/// <c>OpenPrinter</c>, avisarle con <c>StartDocPrinter</c> que lo que
/// viene es un documento de tipo "RAW" (los bytes se mandan tal cual,
/// sin que Windows los reinterprete como si fueran texto o un
/// documento), escribir con <c>WritePrinter</c> y cerrar prolijo.
///
/// <c>OpenPrinter</c> acepta tanto el nombre de una impresora instalada
/// en esta PC ("Impresora térmica") como el de una compartida por red
/// con formato UNC ("\\OTRAPC\ImpresoraTermica"), de forma transparente
/// — así que esto funciona igual con una sola impresora en el servidor
/// o con una impresora por terminal, sin tener que elegir de antemano
/// entre esos dos esquemas.
///
/// Sólo funciona en Windows (usa winspool.dll de la API de Win32). En
/// cualquier otro sistema operativo (por ejemplo, este mismo código
/// corriendo en Linux durante el desarrollo) tira un error de negocio
/// claro en vez de fallar feo.
/// </summary>
public static class ImpresoraTermica
{
    public static void Imprimir(string nombreImpresora, byte[] datos)
    {
        ErrorDeNegocio.SiNo(OperatingSystem.IsWindows(),
            "La impresión térmica RAW sólo está disponible en Windows.");
        ErrorDeNegocio.SiNo(!string.IsNullOrWhiteSpace(nombreImpresora),
            "Falta indicar el nombre de la impresora térmica (se configura en Configuración de esta terminal).");

        ImprimirEnWindows(nombreImpresora, datos);
    }

    /// <summary>Nombres de las impresoras instaladas en esta PC (locales y conexiones de red ya agregadas). Vacío fuera de Windows.</summary>
    public static List<string> Listar()
    {
        if (!OperatingSystem.IsWindows()) return new List<string>();
        return ListarEnWindows();
    }

    // ----------------------------------------------------- implementación Windows
    // Aislado en métodos aparte (en vez de estar inline arriba) para que
    // el JIT sólo intente resolver los P/Invoke de winspool.dll cuando
    // realmente se llaman, nunca al cargar la clase en otro sistema
    // operativo.

    private static void ImprimirEnWindows(string nombreImpresora, byte[] datos)
    {
        if (!Win32.OpenPrinter(nombreImpresora, out var hPrinter, IntPtr.Zero))
            throw new ErrorDeNegocio($"No se pudo abrir la impresora '{nombreImpresora}'. Revisá el nombre en Windows (Configuración → Impresoras).");

        try
        {
            var info = new Win32.DOCINFOA
            {
                pDocName = "Ticket Remates",
                pDataType = "RAW",
            };

            if (!Win32.StartDocPrinter(hPrinter, 1, ref info))
                throw new ErrorDeNegocio($"No se pudo empezar el documento en la impresora '{nombreImpresora}'.");

            try
            {
                if (!Win32.StartPagePrinter(hPrinter))
                    throw new ErrorDeNegocio($"No se pudo empezar la página en la impresora '{nombreImpresora}'.");

                try
                {
                    if (!Win32.WritePrinter(hPrinter, datos, datos.Length, out var escritos) || escritos != datos.Length)
                        throw new ErrorDeNegocio($"No se pudo mandar el ticket completo a la impresora '{nombreImpresora}'.");
                }
                finally
                {
                    Win32.EndPagePrinter(hPrinter);
                }
            }
            finally
            {
                Win32.EndDocPrinter(hPrinter);
            }
        }
        finally
        {
            Win32.ClosePrinter(hPrinter);
        }
    }

    private static List<string> ListarEnWindows()
    {
        const uint PRINTER_ENUM_LOCAL = 0x00000002;
        const uint PRINTER_ENUM_CONNECTIONS = 0x00000004;
        const uint NIVEL = 4; // PRINTER_INFO_4: liviana, sólo trae el nombre.

        Win32.EnumPrinters(PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS, null, NIVEL, IntPtr.Zero, 0, out var necesarios, out _);
        if (necesarios == 0) return new List<string>();

        var buffer = Marshal.AllocHGlobal((int)necesarios);
        try
        {
            if (!Win32.EnumPrinters(PRINTER_ENUM_LOCAL | PRINTER_ENUM_CONNECTIONS, null, NIVEL, buffer, necesarios, out _, out var cantidad))
                return new List<string>();

            var nombres = new List<string>();
            var tamanoEntrada = Marshal.SizeOf<Win32.PRINTER_INFO_4>();
            for (var i = 0; i < cantidad; i++)
            {
                var entrada = Marshal.PtrToStructure<Win32.PRINTER_INFO_4>(buffer + i * tamanoEntrada);
                if (!string.IsNullOrWhiteSpace(entrada.pPrinterName)) nombres.Add(entrada.pPrinterName);
            }
            return nombres;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static class Win32
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
        public struct DOCINFOA
        {
            public string pDocName;
            public string? pOutputFile;
            public string pDataType;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PRINTER_INFO_4
        {
            public string pPrinterName;
            public string? pServerName;
            public uint Attributes;
        }

        [DllImport("winspool.drv", EntryPoint = "OpenPrinterA", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
        public static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

        [DllImport("winspool.drv", EntryPoint = "ClosePrinter", SetLastError = true, ExactSpelling = true)]
        public static extern bool ClosePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "StartDocPrinterA", SetLastError = true, CharSet = CharSet.Ansi, ExactSpelling = true)]
        public static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In] ref DOCINFOA di);

        [DllImport("winspool.drv", EntryPoint = "EndDocPrinter", SetLastError = true, ExactSpelling = true)]
        public static extern bool EndDocPrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "StartPagePrinter", SetLastError = true, ExactSpelling = true)]
        public static extern bool StartPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "EndPagePrinter", SetLastError = true, ExactSpelling = true)]
        public static extern bool EndPagePrinter(IntPtr hPrinter);

        [DllImport("winspool.drv", EntryPoint = "WritePrinter", SetLastError = true, ExactSpelling = true)]
        public static extern bool WritePrinter(IntPtr hPrinter, byte[] pBytes, int dwCount, out int dwWritten);

        [DllImport("winspool.drv", EntryPoint = "EnumPrintersW", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
        public static extern bool EnumPrinters(uint flags, string? name, uint level, IntPtr pPrinterEnum, uint cbBuf, out uint pcbNeeded, out uint pcReturned);
    }
}
