using System.Runtime.Versioning;
using VentoryPrint.Hosting;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

/// <summary>
/// El programa mientras está abierto: el ícono junto al reloj, el agente, su
/// vigilancia y la actualización. La ventana se crea al abrirla y se destruye al
/// cerrarla, así en segundo plano ocupa lo mínimo.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AgenteContexto : ApplicationContext
{
    private readonly SettingsService _settings = new();
    private readonly HistorialImpresion _historial = new();
    private readonly SolicitudesCaja _solicitudes = new();
    private readonly ActividadAgente _actividad = new();
    private readonly RegistroActualizaciones _registro = new();
    private readonly AgentRunner _runner;
    private readonly EntornoWindows _entorno;
    private readonly Actualizador _actualizador;
    private readonly Puente _puente;

    private readonly Control _hilo = new();
    private readonly Icon _icono = Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? SystemIcons.Application;
    private readonly NotifyIcon _bandeja;
    private readonly System.Windows.Forms.Timer _cadaMinuto = new() { Interval = 60_000 };
    private readonly RegisteredWaitHandle _pedidoMostrar;
    private Form? _ventana;
    private bool _revisando;
    private bool _arranqueAnotado;

    public AgenteContexto(bool enSegundoPlano, EventWaitHandle mostrar)
    {
        _ = _hilo.Handle; // para volver al hilo de la ventana desde otros

        _runner = new AgentRunner(_settings, _historial, _solicitudes, _actividad);
        _entorno = new EntornoWindows(_settings);
        _actualizador = new Actualizador(new UpdateService(_settings), _settings, _actividad, _registro, PrintServer.Version, ReemplazarAsync);
        _puente = new Puente(_settings, _historial, _solicitudes, _actualizador, _runner, _entorno, PrintServer.Version);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Abrir VentoryPrint", null, async (_, _) => await MostrarAsync());
        menu.Items.Add("Buscar actualización", null, async (_, _) => { await MostrarAsync(); await _actualizador.BuscarAsync(); });
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Salir (esta PC dejará de imprimir)", null, async (_, _) => await SalirAsync());
        _bandeja = new NotifyIcon { Icon = _icono, Text = "VentoryPrint", ContextMenuStrip = menu, Visible = true };
        _bandeja.DoubleClick += async (_, _) => await MostrarAsync();
        _bandeja.BalloonTipClicked += async (_, _) => await MostrarAsync();

        _solicitudes.Nueva += s => EnVentana(async () =>
        {
            Avisar($"{s.Empresa} · {s.Caja} quiere imprimir en esta PC. Ábrelo para permitirla.");
            await MostrarAsync();
        });
        _pedidoMostrar = ThreadPool.RegisterWaitForSingleObject(mostrar, (_, _) => EnVentana(MostrarAsync), null, Timeout.Infinite, false);

        _cadaMinuto.Tick += async (_, _) => await CadaMinutoAsync();
        EnVentana(() => EmpezarAsync(enSegundoPlano));
    }

    private async Task EmpezarAsync(bool enSegundoPlano)
    {
        var configurado = _settings.IsConfigured();
        // También al abrirlo a mano: antes quedaba «detenido» hasta pulsar Iniciar.
        if (configurado)
        {
            try { await _runner.StartAsync(); }
            catch (Exception ex) { Serilog.Log.Error(ex, "El agente no pudo iniciar; se reintenta cada minuto"); }
        }

        // Las PC que activaron la red con una versión que no abría el Firewall se arreglan solas.
        // Sin esperar de más: si Windows tarda en responder, no se demora la ventana.
        if (configurado) await Task.WhenAny(Task.Run(_entorno.AjustarFirewall), Task.Delay(TimeSpan.FromSeconds(5)));

        // Llegar hasta aquí es arrancar bien. Lo espera AplicadorActualizacion para no deshacer la versión.
        var aviso = "";
        if (!configurado || _runner.IsRunning) AnotarArranque();
        BorrarDescargasViejas();

        if (!enSegundoPlano || !configurado) await MostrarAsync();
        _cadaMinuto.Start();

        // El aviso lo escribe el actualizador un momento después de que esto arrancó.
        await Task.Delay(TimeSpan.FromSeconds(5));
        _registro.Cambiar(d => { aviso = d.Aviso; d.Aviso = ""; });
        if (aviso.Length > 0) Avisar(aviso);
    }

    private void AnotarArranque()
    {
        _arranqueAnotado = true;
        _registro.Cambiar(d => d.Arranco = PrintServer.Version);
    }

    private async Task CadaMinutoAsync()
    {
        if (_revisando) return;
        _revisando = true;
        try
        {
            await _runner.VigilarAsync();
            if (_runner.IsRunning && !_arranqueAnotado) AnotarArranque(); // levantó en el reintento
            await _actualizador.RevisarAsync(_ventana is { Visible: true });
        }
        catch (Exception ex) { Serilog.Log.Warning(ex, "Falló la revisión de cada minuto"); }
        finally { _revisando = false; }
    }

    private async Task MostrarAsync()
    {
        if (_ventana is { IsDisposed: false } abierta)
        {
            if (abierta.WindowState == FormWindowState.Minimized) abierta.WindowState = FormWindowState.Normal;
            abierta.Show();
            abierta.Activate();
            return;
        }

        if (VentanaWeb.Disponible())
        {
            var web = new VentanaWeb(_puente, _icono);
            Presentar(web);
            try { await web.PrepararAsync(); return; }
            catch (Exception ex)
            {
                Serilog.Log.Warning(ex, "WebView2 no abrió: se usa la ventana clásica");
                web.Close();
            }
        }
        Presentar(new MainForm(_settings, _runner, _actualizador) { Icon = _icono });
    }

    private void Presentar(Form f)
    {
        _ventana = f;
        // Cerrar la ventana no detiene la impresión: el programa sigue junto al reloj.
        f.FormClosed += (_, _) => { if (ReferenceEquals(_ventana, f)) _ventana = null; f.Dispose(); };
        f.Show();
        f.Activate();
    }

    private void Avisar(string texto) => _bandeja.ShowBalloonTip(7000, "VentoryPrint", texto, ToolTipIcon.Info);

    private void EnVentana(Func<Task> accion) => _hilo.BeginInvoke(async () =>
    {
        try { await accion(); }
        catch (Exception ex) { Serilog.Log.Error(ex, "Error en la ventana"); }
    });

    /// <summary>Abre la versión descargada, que espera a que este programa se cierre y lo reemplaza.</summary>
    private async Task ReemplazarAsync(string descargado)
    {
        UpdateService.LaunchApplier(descargado, Environment.ProcessPath!);
        await _runner.StopAsync();
        EnVentana(() => { Cerrar(); return Task.CompletedTask; });
    }

    private async Task SalirAsync()
    {
        if (MessageBox.Show("Si sales, esta PC dejará de imprimir los tickets del POS hasta que vuelvas a abrir VentoryPrint.",
                "Salir de VentoryPrint", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK) return;
        await _runner.StopAsync();
        Cerrar();
    }

    private void Cerrar()
    {
        _cadaMinuto.Stop();
        _pedidoMostrar.Unregister(null);
        _bandeja.Visible = false;
        _bandeja.Dispose();
        ExitThread();
    }

    private static void BorrarDescargasViejas()
    {
        try
        {
            foreach (var f in Directory.GetFiles(Path.GetTempPath(), "VentoryPrint.update.*.exe"))
                try { File.Delete(f); } catch { /* la que se acaba de instalar sigue en uso: se borra la próxima vez */ }
        }
        catch { /* sin acceso a la carpeta temporal no pasa nada */ }
    }
}
