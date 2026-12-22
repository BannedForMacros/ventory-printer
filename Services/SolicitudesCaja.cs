namespace VentoryPrint.Services;

/// <summary>Una caja que quiso imprimir aquí y todavía no tiene permiso.</summary>
public sealed record SolicitudCaja(string Huella, string Token, string Empresa, string Caja, DateTime Desde, int Intentos);

/// <summary>
/// Cuando imprime una caja desconocida, en vez de solo rechazarla se pregunta en
/// esta PC «Transportes Sur · Caja Nueva quiere imprimir aquí» y se permite con un clic, sin
/// copiar tokens. Vive en memoria: si no se responde, se vuelve a preguntar al
/// siguiente intento.
/// </summary>
public sealed class SolicitudesCaja
{
    private const int Maximo = 10;
    private readonly object _candado = new();
    private readonly Dictionary<string, SolicitudCaja> _pendientes = new();
    private readonly HashSet<string> _rechazadas = new();

    /// <summary>Se dispara solo la primera vez que pregunta cada caja.</summary>
    public event Action<SolicitudCaja>? Nueva;

    /// <summary>
    /// Solo pregunta por páginas del POS. El navegador pone el Origin y una web
    /// cualquiera no puede falsificarlo: así ninguna otra página hace aparecer avisos.
    /// </summary>
    public static bool OrigenDelPos(string? origin)
    {
        if (!Uri.TryCreate(origin?.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.IsLoopback) return true;
        return u.Scheme == Uri.UriSchemeHttps
            && (u.Host == "macsoftperu.com" || u.Host.EndsWith(".macsoftperu.com", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Anota el intento. true si en esta PC quedó un aviso por responder.</summary>
    public bool Registrar(string? origin, string? token, string? empresa, string? caja)
    {
        token = token?.Trim() ?? "";
        if (token.Length is < 16 or > 100 || !token.All(char.IsLetterOrDigit) || !OrigenDelPos(origin)) return false;
        var nombre = SettingsService.Limpiar(empresa);
        if (nombre.Length == 0) return false; // sin nombre no se puede decidir con criterio

        var huella = SettingsService.HuellaDe(token);
        SolicitudCaja nueva;
        lock (_candado)
        {
            if (_rechazadas.Contains(huella)) return false;
            if (_pendientes.TryGetValue(huella, out var ya))
            {
                _pendientes[huella] = ya with { Intentos = ya.Intentos + 1 };
                return true;
            }
            if (_pendientes.Count >= Maximo) return false;
            nueva = new SolicitudCaja(huella, token, nombre, SettingsService.Limpiar(caja), DateTime.Now, 1);
            _pendientes[huella] = nueva;
        }
        Nueva?.Invoke(nueva);
        return true;
    }

    public List<SolicitudCaja> Pendientes()
    {
        lock (_candado) return _pendientes.Values.OrderBy(p => p.Desde).ToList();
    }

    /// <summary>La saca de pendientes para permitirla. null si ya no estaba.</summary>
    public SolicitudCaja? Tomar(string huella)
    {
        lock (_candado) return _pendientes.Remove(huella, out var s) ? s : null;
    }

    /// <summary>No volver a preguntar por esta caja hasta reiniciar VentoryPrint.</summary>
    public void Rechazar(string huella)
    {
        lock (_candado)
        {
            if (_pendientes.Remove(huella)) _rechazadas.Add(huella);
        }
    }
}
