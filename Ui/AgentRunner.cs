using System.IO;
using System.Net.Http;
using System.Runtime.Versioning;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using VentoryPrint.Hosting;
using VentoryPrint.Printing;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

/// <summary>
/// Envuelve el IHost del agente para que la UI pueda Start/Stop sin bloquear.
/// Una sola instancia por proceso.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class AgentRunner : IAgente
{
    private readonly SettingsService _settings;
    private readonly HistorialImpresion _historial;
    private readonly SolicitudesCaja _solicitudes;
    private readonly ActividadAgente _actividad;

    public AgentRunner(SettingsService settings, HistorialImpresion historial, SolicitudesCaja solicitudes, ActividadAgente actividad)
    {
        _settings = settings;
        _historial = historial;
        _solicitudes = solicitudes;
        _actividad = actividad;
    }

    public string Problema { get; private set; } = "";

    /// <summary>true salvo que la persona lo haya detenido: si se cae, se vuelve a levantar solo.</summary>
    public bool DebeCorrer { get; private set; }

    private IHost? _host;
    private readonly object _gate = new();

    public bool IsRunning { get; private set; }

    public event Action<string>? StatusChanged;
    public event Action<bool>? RunningChanged;

    public async Task StartAsync()
    {
        IHost local;
        lock (_gate)
        {
            DebeCorrer = true;
            if (IsRunning || _host is not null) return;
            _host = BuildHost(_settings, _historial, _solicitudes, _actividad);
            local = _host;
        }

        Notify("Iniciando agente...");
        try
        {
            await local.StartAsync();
            IsRunning = true;
            Problema = "";
            RunningChanged?.Invoke(true);
            var settings = _settings.Load();
            var port = settings?.Port ?? 9111;
            var host = string.IsNullOrWhiteSpace(settings?.Host) ? "127.0.0.1" : settings.Host;
            Notify($"Agente escuchando en http://{host}:{port}/");
        }
        catch (Exception ex)
        {
            Problema = ex.Message;
            Notify("Fallo al iniciar: " + ex.Message);
            try { await local.StopAsync(); } catch { /* ignore */ }
            local.Dispose();
            lock (_gate) _host = null;
            throw;
        }
    }

    /// <summary>Detener a pedido de la persona: no se levanta solo.</summary>
    public Task StopAsync()
    {
        DebeCorrer = false;
        return ApagarAsync();
    }

    /// <summary>
    /// Se llama cada minuto: levanta el agente si se cayó o si al abrir Windows
    /// el puerto aún estaba ocupado, y lo reinicia si dejó de responder.
    /// </summary>
    public async Task VigilarAsync()
    {
        if (!DebeCorrer || !_settings.IsConfigured()) return;
        if (IsRunning)
        {
            if (await RespondeAsync() || await RespondeAsync()) return;
            Log.Warning("El agente no responde: se reinicia");
            await ApagarAsync();
        }
        try { await StartAsync(); }
        catch { /* Problema ya dice por qué; se reintenta en un minuto */ }
    }

    private async Task<bool> RespondeAsync()
    {
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            using var r = await http.GetAsync($"http://127.0.0.1:{_settings.Load()?.Port ?? 9111}/status");
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    private async Task ApagarAsync()
    {
        IHost? local;
        lock (_gate)
        {
            if (!IsRunning || _host is null) return;
            local = _host;
        }

        Notify("Deteniendo agente...");
        try
        {
            await local.StopAsync(TimeSpan.FromSeconds(5));
        }
        catch (Exception ex)
        {
            Notify("Error al detener: " + ex.Message);
        }
        finally
        {
            local.Dispose();
            lock (_gate) { _host = null; IsRunning = false; }
            RunningChanged?.Invoke(false);
            Notify("Agente detenido");
        }
    }

    public static IHost BuildHost(SettingsService settings, HistorialImpresion historial, SolicitudesCaja solicitudes, ActividadAgente actividad)
    {
        return Host.CreateDefaultBuilder()
            .UseSerilog()
            .ConfigureServices(services =>
            {
                services.AddSingleton(settings);
                services.AddSingleton(historial);
                services.AddSingleton(solicitudes);
                services.AddSingleton(actividad);
                services.AddSingleton<TicketRenderer>();
                services.AddSingleton<ShiftClosureRenderer>();
                services.AddHostedService<PrintServer>();
            })
            .Build();
    }

    public static void ConfigureLogger()
    {
        Directory.CreateDirectory(SettingsService.LogsDir);

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console()
            .WriteTo.File(
                Path.Combine(SettingsService.LogsDir, "agent-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                shared: true)
            .CreateLogger();
    }

    private void Notify(string msg) => StatusChanged?.Invoke(msg);
}
