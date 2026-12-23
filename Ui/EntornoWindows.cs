using System.Diagnostics;
using System.Drawing.Printing;
using System.Runtime.Versioning;
using VentoryPrint.Cli;
using VentoryPrint.Printing;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

[SupportedOSPlatform("windows")]
public sealed class EntornoWindows : IEntorno
{
    private readonly SettingsService _settings;

    public EntornoWindows(SettingsService settings) => _settings = settings;

    public List<string> ImpresorasInstaladas()
    {
        try { return PrinterSettings.InstalledPrinters.Cast<string>().ToList(); }
        catch { return new(); } // el servicio de impresión de Windows está detenido
    }

    public EstadoImpresora Estado(string impresora) => ColaWindows.Estado(impresora);

    public List<TrabajoEnCola> Cola(string impresora) => ColaWindows.Trabajos(impresora);
    public bool Cancelar(string impresora, int trabajo) => ColaWindows.Cancelar(impresora, trabajo);

    public void Probar(string impresora) =>
        RawPrinterHelper.SendBytesToPrinter(impresora, new TicketRenderer(_settings).Render(TestPrintCli.SamplePayload(), impresora), "Ventory Prueba");

    public (bool Activo, bool ConAdmin) InicioConWindows()
    {
        var admin = AutostartCli.IsElevatedTaskInstalled();
        return (admin || AutostartCli.IsHkcuInstalled(), admin);
    }

    public void ActivarInicio()
    {
        if (AutostartCli.Install() != 0) PrepararRed();
    }

    public void DesactivarInicio() => AutostartCli.Uninstall();

    public bool PrepararRed()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo
            {
                FileName = Environment.ProcessPath!,
                Arguments = "--install-autostart-elevated",
                Verb = "runas",
                UseShellExecute = true,
            });
            if (p is null) return false;
            p.WaitForExit();
            return p.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // canceló el permiso
    }

    public void AbrirRegistros()
    {
        Directory.CreateDirectory(SettingsService.LogsDir);
        Process.Start(new ProcessStartInfo(SettingsService.LogsDir) { UseShellExecute = true });
    }
}
