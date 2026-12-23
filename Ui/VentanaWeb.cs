using System.Runtime.Versioning;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

/// <summary>
/// La ventana de VentoryPrint: una página incluida en el programa (Ui/Web/ventana.html)
/// que habla con <see cref="Puente"/>. No sale a internet ni se puede abrir desde el navegador.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VentanaWeb : Form
{
    private readonly Puente _puente;
    private readonly WebView2 _web = new() { Dock = DockStyle.Fill };

    public VentanaWeb(Puente puente, Icon icono)
    {
        _puente = puente;
        Text = "VentoryPrint";
        Icon = icono;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(LogicalToDeviceUnits(980), LogicalToDeviceUnits(680));
        MinimumSize = new Size(LogicalToDeviceUnits(720), LogicalToDeviceUnits(520));
        BackColor = Color.FromArgb(0xF4, 0xF6, 0xF9);
        Controls.Add(_web);
    }

    /// <summary>¿Este Windows puede abrirla? Windows 11 y casi todos los 10 ya traen WebView2.</summary>
    public static bool Disponible()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch { return false; }
    }

    /// <summary>Lanza si WebView2 no puede iniciar: quien la abre usa entonces la ventana clásica.</summary>
    public async Task PrepararAsync()
    {
        var datos = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VentoryPrint", "ventana");
        await _web.EnsureCoreWebView2Async(await CoreWebView2Environment.CreateAsync(null, datos));

        var c = _web.CoreWebView2;
        c.Settings.AreDevToolsEnabled = false;
        c.Settings.AreDefaultContextMenusEnabled = false;
        c.Settings.IsStatusBarEnabled = false;
        c.Settings.IsZoomControlEnabled = true;
        c.Settings.AreBrowserAcceleratorKeysEnabled = false;
        c.NewWindowRequested += (_, e) => e.Handled = true;
        // Solo la página propia: nada puede llevar esta ventana a otro sitio.
        var cargada = false;
        c.NavigationStarting += (_, e) => { if (cargada) e.Cancel = true; cargada = true; };
        c.WebMessageReceived += async (_, e) =>
        {
            var mensaje = e.TryGetWebMessageAsString();
            // Fuera del hilo de la ventana: una impresora en red puede tardar en contestar.
            var respuesta = await Task.Run(() => _puente.AtenderAsync(mensaje));
            if (!IsDisposed) c.PostWebMessageAsString(respuesta);
        };
        c.NavigateToString(PaginaVentana.Html());
    }
}
