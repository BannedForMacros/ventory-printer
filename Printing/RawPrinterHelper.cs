using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VentoryPrint.Printing;

/// <summary>
/// Envía bytes crudos (RAW) al spooler de Windows vía winspool.drv.
/// Funciona con ticketeras USB, seriales o de red instaladas como impresora.
/// </summary>
[SupportedOSPlatform("windows")]
public static class RawPrinterHelper
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DOCINFOW
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string pDocName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? pOutputFile;
        [MarshalAs(UnmanagedType.LPWStr)] public string pDataType;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string szPrinter, out IntPtr hPrinter, IntPtr pd);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern int StartDocPrinter(IntPtr hPrinter, int level, ref DOCINFOW pDI);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, IntPtr pBytes, int dwCount, out int dwWritten);

    /// <summary>Solo en pruebas: recibe lo que iría a la impresora (así se prueba sin ticketera ni Windows).</summary>
    internal static Func<string, byte[], string, int>? Simulada { get; set; }

    /// <summary>Envía el documento y devuelve su número de trabajo en la cola de Windows.</summary>
    public static int SendBytesToPrinter(string printerName, byte[] bytes, string docName = "Ventory Ticket")
    {
        if (Simulada is { } s) return s(printerName, bytes, docName);
        if (!OpenPrinter(printerName, out var hPrinter, IntPtr.Zero))
            throw new InvalidOperationException($"No se pudo abrir la impresora '{printerName}' (Win32: {Marshal.GetLastWin32Error()})");

        try
        {
            var di = new DOCINFOW
            {
                pDocName = docName,
                pOutputFile = null,
                pDataType = "RAW",
            };

            var jobId = StartDocPrinter(hPrinter, 1, ref di);
            if (jobId == 0)
                throw new InvalidOperationException($"StartDocPrinter falló (Win32: {Marshal.GetLastWin32Error()})");

            try
            {
                if (!StartPagePrinter(hPrinter))
                    throw new InvalidOperationException($"StartPagePrinter falló (Win32: {Marshal.GetLastWin32Error()})");

                var unmanagedBytes = Marshal.AllocCoTaskMem(bytes.Length);
                try
                {
                    Marshal.Copy(bytes, 0, unmanagedBytes, bytes.Length);
                    if (!WritePrinter(hPrinter, unmanagedBytes, bytes.Length, out var written) || written != bytes.Length)
                        throw new InvalidOperationException($"WritePrinter incompleto: {written}/{bytes.Length} bytes");
                }
                finally
                {
                    Marshal.FreeCoTaskMem(unmanagedBytes);
                }

                EndPagePrinter(hPrinter);
            }
            finally
            {
                EndDocPrinter(hPrinter);
            }

            return jobId;
        }
        finally
        {
            ClosePrinter(hPrinter);
        }
    }
}
