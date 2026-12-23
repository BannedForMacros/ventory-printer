using System.Runtime.Versioning;

namespace VentoryPrint.Services;

public enum FaseActualizacion { AlDia, Buscando, Disponible, Descargando, Lista, Instalando, Error }

/// <summary>Lo que la ventana muestra de la actualización.</summary>
public sealed record EstadoActualizacion(FaseActualizacion Fase, string Version = "", int Progreso = 0, string Mensaje = "");

/// <summary>
/// Mantiene el programa al día sin que nadie haga nada: busca, descarga en
/// silencio y reemplaza cuando la caja está libre. Las reglas de «cuándo» están
/// en <see cref="PoliticaActualizacion"/> y la vuelta atrás en <see cref="AplicadorActualizacion"/>.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Actualizador
{
    private static readonly TimeSpan CadaCuanto = TimeSpan.FromHours(3);

    private readonly UpdateService _servicio;
    private readonly SettingsService _settings;
    private readonly ActividadAgente _actividad;
    private readonly RegistroActualizaciones _registro;
    private readonly string _versionActual;
    private readonly Func<string, Task> _reemplazar;
    private readonly SemaphoreSlim _turno = new(1, 1);

    private UpdateService.Manifest? _pendiente;
    private string? _descargado;
    private DateTime _ultimaBusqueda = DateTime.MinValue;

    public EstadoActualizacion Estado { get; private set; } = new(FaseActualizacion.AlDia);

    /// <param name="reemplazar">Cierra el agente y abre el exe descargado para que lo reemplace.</param>
    public Actualizador(UpdateService servicio, SettingsService settings, ActividadAgente actividad,
        RegistroActualizaciones registro, string versionActual, Func<string, Task> reemplazar)
    {
        _servicio = servicio;
        _settings = settings;
        _actividad = actividad;
        _registro = registro;
        _versionActual = versionActual;
        _reemplazar = reemplazar;
    }

    private bool Automatica => _settings.Load()?.ActualizarSolo ?? true;

    /// <summary>Se llama cada minuto. Nunca lanza: sin internet se intenta más tarde.</summary>
    public async Task RevisarAsync(bool ventanaAbierta)
    {
        if (!await _turno.WaitAsync(0)) return;
        try
        {
            if (DateTime.UtcNow - _ultimaBusqueda >= CadaCuanto) await BuscarSinTurnoAsync();
            if (_pendiente is not { } m || !Automatica || _registro.Fallo(m.Version)) return;

            var desde = PoliticaActualizacion.DisponibleDesde(m.Publicado?.UtcDateTime, m.Urgente, Environment.MachineName, m.Version);
            if (DateTime.UtcNow < desde) return;
            if (_descargado is null) await DescargarSinTurnoAsync(m);
            if (PoliticaActualizacion.PuedeInstalarse(DateTime.UtcNow, desde, _actividad.UltimaUtc, ventanaAbierta, true, false))
                await InstalarSinTurnoAsync(m);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "La actualización automática se intentará más tarde");
            Estado = new(FaseActualizacion.Error, _pendiente?.Version ?? "", Mensaje: "No se pudo actualizar ahora. Se intentará más tarde.");
        }
        finally { _turno.Release(); }
    }

    /// <summary>El botón «Buscar actualización».</summary>
    public async Task BuscarAsync()
    {
        await _turno.WaitAsync();
        try { await BuscarSinTurnoAsync(); }
        catch (Exception ex)
        {
            Estado = new(FaseActualizacion.Error, Mensaje: "No se pudo buscar. Revisa el internet de esta PC.");
            Serilog.Log.Warning(ex, "No se pudo buscar actualizaciones");
        }
        finally { _turno.Release(); }
    }

    /// <summary>El botón «Actualizar ahora»: no espera a que la caja esté libre ni su turno.</summary>
    public async Task InstalarAhoraAsync()
    {
        await _turno.WaitAsync();
        try
        {
            if (_pendiente is null) await BuscarSinTurnoAsync();
            if (_pendiente is not { } m) return;
            await DescargarSinTurnoAsync(m);
            await InstalarSinTurnoAsync(m);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "No se pudo actualizar");
            Estado = new(FaseActualizacion.Error, _pendiente?.Version ?? "", Mensaje: ex.Message);
        }
        finally { _turno.Release(); }
    }

    private async Task BuscarSinTurnoAsync()
    {
        Estado = new(FaseActualizacion.Buscando);
        _ultimaBusqueda = DateTime.UtcNow; // también si falla: sin internet no se insiste cada minuto
        var m = await _servicio.CheckAsync(_versionActual);
        if (m?.Version != _pendiente?.Version) _descargado = null;
        _pendiente = m;
        Estado = m is null
            ? new(FaseActualizacion.AlDia)
            : new(_descargado is null ? FaseActualizacion.Disponible : FaseActualizacion.Lista, m.Version, Mensaje: _registro.Fallo(m.Version)
                ? "Esta versión no arrancó en esta PC. No se instalará sola."
                : m.Notas ?? "");
    }

    private async Task DescargarSinTurnoAsync(UpdateService.Manifest m)
    {
        Estado = new(FaseActualizacion.Descargando, m.Version);
        _descargado = await _servicio.DownloadAsync(m, new Progress<(long bajado, long? total)>(p =>
        {
            if (Estado.Fase == FaseActualizacion.Descargando && p.total is > 0)
                Estado = Estado with { Progreso = (int)(p.bajado * 100 / p.total.Value) };
        }));
        Estado = new(FaseActualizacion.Lista, m.Version, 100, "Se instalará cuando la caja esté libre.");
    }

    private async Task InstalarSinTurnoAsync(UpdateService.Manifest m)
    {
        // Pudo pasar tiempo desde la descarga: se comprueba otra vez antes de ejecutarlo.
        if (_descargado is null || !await UpdateService.CoincideAsync(_descargado, m))
        {
            _descargado = null;
            throw new InvalidOperationException("El archivo descargado cambió. Se volverá a descargar.");
        }
        Estado = new(FaseActualizacion.Instalando, m.Version);
        await _reemplazar(_descargado);
    }
}
