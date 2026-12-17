using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace VentoryPrint.Printing;

/// <summary>Un trabajo que sigue en la cola de Windows de una impresora.</summary>
public sealed record TrabajoEnCola(
    int Id,
    string Impresora,
    string Documento,
    string Usuario,
    DateTime? Enviado,
    string Estado,
    bool ConProblema,
    bool EsDeVentory);

/// <summary>Cómo está una impresora según Windows.</summary>
public sealed record EstadoImpresora(
    string Nombre,
    bool Existe,
    bool Lista,
    List<string> Problemas,
    int Pendientes);

/// <summary>
/// Lee y cancela la cola de impresión de Windows (winspool.drv): los tickets
/// que esperan porque la impresora falló (sin papel, apagada, atascada).
///
/// OJO: muchas ticketeras USB no le informan a Windows que se quedaron sin
/// papel o con la tapa abierta; en ese caso la impresora figura «lista» pero
/// sus trabajos se acumulan con error o sin avanzar. Por eso el estado se arma
/// con lo que dice la impresora Y con lo que dicen sus trabajos.
/// </summary>
[SupportedOSPlatform("windows")]
public static class ColaWindows
{
    // ── Estados (winspool.h) ─────────────────────────────────────────────
    private static readonly (uint bit, string texto)[] ProblemasImpresora =
    {
        (0x00000001, "En pausa"),
        (0x00000002, "Con error"),
        (0x00000008, "Papel atascado"),
        (0x00000010, "Sin papel"),
        (0x00000040, "Problema con el papel"),
        (0x00000080, "Desconectada"),
        (0x00000800, "Bandeja de salida llena"),
        (0x00001000, "No disponible"),
        (0x00100000, "Necesita atención"),
        (0x00200000, "Sin memoria"),
        (0x00400000, "Tapa abierta"),
        (0x00040000, "Sin tinta / tóner"),
    };

    private const uint AtributoTrabajarSinConexion = 0x00000400;

    private static readonly (uint bit, string texto, bool problema)[] EstadosTrabajo =
    {
        (0x00000040, "Sin papel", true),
        (0x00000020, "Impresora desconectada", true),
        (0x00000002, "Con error", true),
        (0x00000400, "Necesita atención", true),
        (0x00000200, "Bloqueado", true),
        (0x00000001, "En pausa", true),
        (0x00000004, "Cancelándose", false),
        (0x00000010, "Imprimiendo", false),
        (0x00000008, "Preparándose", false),
        (0x00000080, "Impreso", false),
    };

    /// <summary>Problemas de una impresora según su Status y Attributes (vacía = lista).</summary>
    public static List<string> DescribirImpresora(uint status, uint attributes)
    {
        var r = ProblemasImpresora.Where(p => (status & p.bit) != 0).Select(p => p.texto).ToList();
        if ((attributes & AtributoTrabajarSinConexion) != 0 && !r.Contains("Desconectada"))
            r.Add("Usando sin conexión (desactívalo en Windows)");
        return r;
    }

    /// <summary>Estado legible de un trabajo y si es un problema.</summary>
    public static (string estado, bool problema) DescribirTrabajo(uint status, string? textoDriver)
    {
        foreach (var (bit, texto, problema) in EstadosTrabajo)
            if ((status & bit) != 0) return (texto, problema);
        // Algunos drivers solo informan con texto (pStatus).
        if (!string.IsNullOrWhiteSpace(textoDriver)) return (textoDriver.Trim(), true);
        return ("En espera", false);
    }

    // ── winspool ─────────────────────────────────────────────────────────
    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear, wMonth, wDayOfWeek, wDay, wHour, wMinute, wSecond, wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct JOB_INFO_1
    {
        public uint JobId;
        public string pPrinterName;
        public string pMachineName;
        public string pUserName;
        public string pDocument;
        public string pDatatype;
        public string pStatus;
        public uint Status;
        public uint Priority;
        public uint Position;
        public uint TotalPages;
        public uint PagesPrinted;
        public SYSTEMTIME Submitted;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PRINTER_INFO_2
    {
        public string pServerName, pPrinterName, pShareName, pPortName, pDriverName, pComment, pLocation;
        public IntPtr pDevMode;
        public string pSepFile, pPrintProcessor, pDatatype, pParameters;
        public IntPtr pSecurityDescriptor;
        public uint Attributes, Priority, DefaultPriority, StartTime, UntilTime, Status, cJobs, AveragePPM;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);

    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool EnumJobs(IntPtr hPrinter, uint firstJob, uint noJobs, uint level, IntPtr pJob, uint cbBuf, out uint pcbNeeded, out uint pcReturned);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetPrinter(IntPtr hPrinter, uint level, IntPtr pPrinter, uint cbBuf, out uint pcbNeeded);

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetJob(IntPtr hPrinter, uint jobId, uint level, IntPtr pJob, uint command);

    private const uint JOB_CONTROL_DELETE = 5;

    private static T ConImpresora<T>(string impresora, Func<IntPtr, T> f)
    {
        if (!OpenPrinter(impresora, out var h, IntPtr.Zero))
            throw new InvalidOperationException($"No se pudo abrir la impresora '{impresora}' (Win32: {Marshal.GetLastWin32Error()})");
        try { return f(h); }
        finally { ClosePrinter(h); }
    }

    /// <summary>Trabajos que siguen en la cola de la impresora (más antiguo primero).</summary>
    public static List<TrabajoEnCola> Trabajos(string impresora) => ConImpresora(impresora, h =>
    {
        EnumJobs(h, 0, 1000, 1, IntPtr.Zero, 0, out var necesita, out _);
        var lista = new List<TrabajoEnCola>();
        if (necesita == 0) return lista;

        var buf = Marshal.AllocHGlobal((int)necesita);
        try
        {
            if (!EnumJobs(h, 0, 1000, 1, buf, necesita, out _, out var n))
                throw new InvalidOperationException($"No se pudo leer la cola de '{impresora}' (Win32: {Marshal.GetLastWin32Error()})");
            var tam = Marshal.SizeOf<JOB_INFO_1>();
            for (var i = 0; i < n; i++)
            {
                var j = Marshal.PtrToStructure<JOB_INFO_1>(buf + i * tam);
                var (estado, problema) = DescribirTrabajo(j.Status, j.pStatus);
                DateTime? enviado = null;
                try
                {
                    var st = j.Submitted;
                    enviado = new DateTime(st.wYear, st.wMonth, st.wDay, st.wHour, st.wMinute, st.wSecond, DateTimeKind.Utc).ToLocalTime();
                }
                catch { /* fecha inválida del driver */ }
                lista.Add(new TrabajoEnCola((int)j.JobId, impresora, j.pDocument ?? "", j.pUserName ?? "", enviado,
                    estado, problema, (j.pDocument ?? "").StartsWith("Ventory", StringComparison.OrdinalIgnoreCase)));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }

        return lista.OrderBy(t => t.Enviado ?? DateTime.MaxValue).ThenBy(t => t.Id).ToList();
    });

    /// <summary>Estado de la impresora (y de sus trabajos) según Windows.</summary>
    public static EstadoImpresora Estado(string impresora)
    {
        try
        {
            var (status, attrs) = ConImpresora(impresora, h =>
            {
                GetPrinter(h, 2, IntPtr.Zero, 0, out var necesita);
                if (necesita == 0) return (0u, 0u);
                var buf = Marshal.AllocHGlobal((int)necesita);
                try
                {
                    if (!GetPrinter(h, 2, buf, necesita, out _)) return (0u, 0u);
                    var p = Marshal.PtrToStructure<PRINTER_INFO_2>(buf);
                    return (p.Status, p.Attributes);
                }
                finally { Marshal.FreeHGlobal(buf); }
            });
            var trabajos = Trabajos(impresora);
            var problemas = DescribirImpresora(status, attrs);
            // La ticketera no avisa, pero sus trabajos sí: «Sin papel», «Con error»…
            foreach (var t in trabajos.Where(t => t.ConProblema).Select(t => t.Estado).Distinct())
                if (!problemas.Contains(t)) problemas.Add(t);
            return new EstadoImpresora(impresora, true, problemas.Count == 0, problemas, trabajos.Count);
        }
        catch (InvalidOperationException)
        {
            return new EstadoImpresora(impresora, false, false, new() { "No está instalada en esta PC" }, 0);
        }
    }

    /// <summary>Cancela un trabajo de la cola. false si ya no estaba.</summary>
    public static bool Cancelar(string impresora, int jobId) => ConImpresora(impresora, h =>
    {
        if (SetJob(h, (uint)jobId, 0, IntPtr.Zero, JOB_CONTROL_DELETE)) return true;
        var err = Marshal.GetLastWin32Error();
        if (err == 87) return false; // ERROR_INVALID_PARAMETER: el trabajo ya no existe
        throw new InvalidOperationException(err == 5
            ? "Windows no deja cancelar ese trabajo (lo envió otro usuario). Cancélalo desde la cola de Windows como administrador."
            : $"No se pudo cancelar el trabajo {jobId} (Win32: {err})");
    });
}
