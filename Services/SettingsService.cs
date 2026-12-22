using System.IO;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VentoryPrint.Models;

namespace VentoryPrint.Services;

/// <summary>Qué hacer con un token que llega del POS.</summary>
public enum AccesoCaja
{
    Permitida,
    /// <summary>La caja no está en la lista de esta PC.</summary>
    NoPermitida,
    /// <summary>Hay cajas guardadas pero Windows no deja leerlas: se bloquea, no se abre a todos.</summary>
    Ilegible,
}

/// <summary>
/// Persiste la configuración en %APPDATA%\VentoryPrint\config.json. Se lee en
/// cada impresión, así que los cambios de la ventana rigen sin reiniciar.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

    /// <summary>La ventana y el servidor comparten el archivo: un solo cambio a la vez.</summary>
    private static readonly object Candado = new();

    private readonly string _ruta;
    private readonly ICifradoTokens _cifrado;

    public SettingsService(string? carpeta = null, ICifradoTokens? cifrado = null)
    {
        _ruta = Path.Combine(carpeta ?? CarpetaDatos, "config.json");
        _cifrado = cifrado ?? new CifradoWindows();
    }

    public static string CarpetaDatos =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VentoryPrint");

    private string RutaRespaldo => _ruta + ".bak";

    public bool IsConfigured()
    {
        var s = Load();
        return s is not null && !string.IsNullOrWhiteSpace(s.PrinterName);
    }

    /// <summary>La configuración, o la última copia buena si el archivo se dañó. null = nunca se configuró.</summary>
    public AgentSettings? Load()
    {
        lock (Candado) return Leer(_ruta) ?? Leer(RutaRespaldo);
    }

    private static AgentSettings? Leer(string ruta)
    {
        if (!File.Exists(ruta)) return null;
        try
        {
            var s = JsonSerializer.Deserialize<AgentSettings>(File.ReadAllText(ruta));
            if (s is null) return null;
            if (s.Port is < 1024 or > 65535) s.Port = 9111;
            if (string.IsNullOrWhiteSpace(s.Host)) s.Host = "127.0.0.1";
            if (s.ColName <= 0) s.ColName = 26;
            if (s.ColQty  <= 0) s.ColQty  = 5;
            if (s.ColPu   <= 0) s.ColPu   = 8;
            if (s.ColSub  <= 0) s.ColSub  = 9;
            s.TokensProtectedBase64 ??= new();
            s.ImpresorasExtra ??= new();
            s.Cajas ??= new();
            s.ColumnasPorImpresora ??= new();
            return s;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Guarda sin que un corte de luz a mitad de escritura borre la impresora y
    /// los tokens: se escribe aparte y se reemplaza; la versión previa queda de respaldo.
    /// </summary>
    public void Save(AgentSettings settings)
    {
        lock (Candado)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_ruta)!);
            var tmp = _ruta + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOpts));
            // Solo se respalda un archivo sano: uno dañado taparía la copia buena.
            if (Leer(_ruta) is not null) File.Copy(_ruta, RutaRespaldo, overwrite: true);
            File.Move(tmp, _ruta, overwrite: true);
        }
    }

    /// <summary>Lee, cambia y guarda sin pisar lo que otro hilo esté guardando.</summary>
    public AgentSettings Cambiar(Action<AgentSettings> cambio)
    {
        lock (Candado)
        {
            var s = Load() ?? new AgentSettings();
            cambio(s);
            Save(s);
            return s;
        }
    }

    // ── Cajas permitidas ────────────────────────────────────────────────────

    /// <summary>Identifica un token sin revelarlo (16 caracteres de su SHA-256).</summary>
    public static string HuellaDe(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))[..16].ToLowerInvariant();

    /// <summary>¿Este token puede imprimir en esta PC? Sin ninguna guardada se acepta todo, salvo en una PC configurada desde la 1.6.</summary>
    public AccesoCaja Acceso(string? token)
    {
        var s = Load();
        // Hay archivo pero no se entiende: bloquear es más seguro que abrir la impresora a cualquiera.
        if (s is null) return File.Exists(_ruta) ? AccesoCaja.Ilegible : AccesoCaja.Permitida;

        var guardados = s.TokensProtectedBase64.Where(t => !string.IsNullOrEmpty(t)).ToList();
        if (guardados.Count == 0) return s.SoloCajasPermitidas ? AccesoCaja.NoPermitida : AccesoCaja.Permitida;

        var claros = guardados.Select(_cifrado.Descifrar).ToList();
        if (claros.Contains(token ?? "", StringComparer.Ordinal)) return AccesoCaja.Permitida;
        return claros.All(c => c is null) ? AccesoCaja.Ilegible : AccesoCaja.NoPermitida;
    }

    /// <summary>Agrega un token de caja (si ya está, no lo duplica).</summary>
    public void SetToken(AgentSettings settings, string plainToken)
    {
        if (string.IsNullOrWhiteSpace(plainToken) || GetTokensPlain(settings).Contains(plainToken)) return;
        settings.TokensProtectedBase64.Add(_cifrado.Cifrar(plainToken));
    }

    /// <summary>Quita una caja: su token y sus datos.</summary>
    public void QuitarCaja(string huella) => Cambiar(s =>
    {
        s.TokensProtectedBase64.RemoveAll(t => _cifrado.Descifrar(t) is { } claro && HuellaDe(claro) == huella);
        s.Cajas.RemoveAll(c => c.Huella == huella);
    });

    /// <summary>Permite una caja y recuerda cómo se llama.</summary>
    public void PermitirCaja(string token, string? empresa, string? caja) => Cambiar(s =>
    {
        // Lo que ya no se puede leer no sirve y haría creer que hay cajas ilegibles.
        s.TokensProtectedBase64.RemoveAll(t => _cifrado.Descifrar(t) is null);
        SetToken(s, token);
        Nombrar(s, HuellaDe(token), empresa, caja);
    });

    /// <summary>
    /// Las cajas guardadas antes de 1.6.0 no tienen nombre: se aprende del primer
    /// ticket. Solo escribe si algo cambió, no en cada impresión.
    /// </summary>
    public void AprenderCaja(string? token, string? empresa, string? caja)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrWhiteSpace(empresa)) return;
        var huella = HuellaDe(token);
        lock (Candado)
        {
            var s = Load();
            if (s is null || !GetTokensPlain(s).Contains(token)) return;
            var antes = s.Cajas.FirstOrDefault(c => c.Huella == huella);
            if (antes is not null && antes.Empresa == Limpiar(empresa)
                && (string.IsNullOrWhiteSpace(caja) || antes.Caja == Limpiar(caja))) return;
            Nombrar(s, huella, empresa, caja);
            Save(s);
        }
    }

    private static void Nombrar(AgentSettings s, string huella, string? empresa, string? caja)
    {
        var c = s.Cajas.FirstOrDefault(x => x.Huella == huella);
        if (c is null) s.Cajas.Add(c = new CajaPermitida { Huella = huella });
        if (!string.IsNullOrWhiteSpace(empresa)) c.Empresa = Limpiar(empresa);
        if (!string.IsNullOrWhiteSpace(caja)) c.Caja = Limpiar(caja);
    }

    /// <summary>Nombres que llegan de afuera: una línea y sin caracteres de control.</summary>
    internal static string Limpiar(string? texto)
    {
        var t = new string((texto ?? "").Where(ch => !char.IsControl(ch)).ToArray()).Trim();
        return t.Length > 80 ? t[..80] : t;
    }

    /// <summary>Todas las cajas permitidas, con o sin nombre, en el orden en que se agregaron.</summary>
    public List<CajaPermitida> CajasPermitidas(AgentSettings? settings = null)
    {
        var s = settings ?? Load();
        if (s is null) return new();
        return GetTokensPlain(s).Select(HuellaDe).Distinct()
            .Select(h => s.Cajas.FirstOrDefault(c => c.Huella == h) ?? new CajaPermitida { Huella = h })
            .ToList();
    }

    /// <summary>Todos los tokens legibles, en claro.</summary>
    public List<string> GetTokensPlain(AgentSettings? settings = null)
    {
        var s = settings ?? Load();
        return s is null ? new() : s.TokensProtectedBase64
            .Where(t => !string.IsNullOrEmpty(t))
            .Select(_cifrado.Descifrar).OfType<string>().ToList();
    }

    public static string LogsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VentoryPrint", "logs");
}
