using System.Net.Http;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VentoryPrint.Services;

/// <summary>
/// Actualización automática del agente. Pregunta al manifiesto version.json
/// publicado en GitHub Releases. Si hay versión más nueva descarga el nuevo
/// VentoryPrint.exe, verifica su SHA256 y lo aplica reiniciando.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class UpdateService
{
    /// <summary>Fallback mientras el agente aún no ha recibido su primer ticket.</summary>
    public const string DefaultBaseUrl = "https://ventorypos.macsoftperu.com";

    /// <summary>
    /// URL por defecto del manifiesto de actualizaciones (GitHub Releases, latest).
    /// </summary>
    public const string DefaultManifestUrl =
        "https://github.com/BannedForMacros/ventory-printer/releases/latest/download/version.json";

    /// <summary>Para el manifiesto (unos bytes): si no responde en 60 s, no hay red.</summary>
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <summary>
    /// Para el exe (~77 MB). Antes usaba el mismo límite de 60 s para TODA la
    /// descarga: con menos de ~10 Mbps nunca terminaba («HttpClient.Timeout of
    /// 60 seconds elapsing»). Ahora no hay tope total; lo que corta es quedarse
    /// sin recibir nada durante <see cref="SinDatos"/>.
    /// </summary>
    private static readonly HttpClient Descargas = new() { Timeout = Timeout.InfiniteTimeSpan };
    internal static TimeSpan SinDatos { get; set; } = TimeSpan.FromSeconds(60);

    private readonly SettingsService _settings;

    public UpdateService(SettingsService settings) => _settings = settings;

    public sealed class Manifest
    {
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("url")]     public string Url { get; set; } = "";
        [JsonPropertyName("sha256")]  public string Sha256 { get; set; } = "";
        [JsonPropertyName("notas")]   public string? Notas { get; set; }
        /// <summary>Cuándo se publicó (UTC): las PC se reparten en las horas siguientes.</summary>
        [JsonPropertyName("publicado")] public DateTimeOffset? Publicado { get; set; }
        /// <summary>true: todas las PC la instalan apenas estén libres, sin repartirse.</summary>
        [JsonPropertyName("urgente")] public bool Urgente { get; set; }
    }

    public string BaseUrl
    {
        get
        {
            var b = _settings.Load()?.UpdateBaseUrl;
            return string.IsNullOrWhiteSpace(b) ? DefaultBaseUrl : b.TrimEnd('/');
        }
    }

    /// <summary>Devuelve el manifiesto si hay una versión MÁS NUEVA que la actual; si no, null.</summary>
    public async Task<Manifest?> CheckAsync(string currentVersion)
    {
        var url = ManifestUrl();
        using var resp = await Http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return null;

        var json = await resp.Content.ReadAsStringAsync();
        var m = JsonSerializer.Deserialize<Manifest>(json);
        if (m is null || string.IsNullOrWhiteSpace(m.Version)) return null;

        return IsNewer(m.Version, currentVersion) ? m : null;
    }

    /// <summary>
    /// URL del manifiesto de actualizaciones. Usa <see cref="AgentSettings.UpdateManifestUrl"/>
    /// si esta configurada explicitamente; si no, usa <see cref="DefaultManifestUrl"/>.
    /// </summary>
    private string ManifestUrl()
    {
        var explicitUrl = _settings.Load()?.UpdateManifestUrl?.Trim();
        return string.IsNullOrWhiteSpace(explicitUrl) ? DefaultManifestUrl : explicitUrl!;
    }

    /// <summary>
    /// Descarga el exe nuevo a %TEMP% por partes (avisando el avance), valida
    /// SHA256 (si viene) y devuelve la ruta. Sin tope de tiempo total: solo
    /// corta si pasa <see cref="SinDatos"/> sin recibir nada.
    /// </summary>
    public async Task<string> DownloadAsync(Manifest m, IProgress<(long bajado, long? total)>? avance = null)
    {
        var url = m.Url;
        if (!url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            url = BaseUrl + "/" + url.TrimStart('/'); // url relativa → resuelve contra el POS

        // Se instala sola: solo por conexión segura y con su huella para comprobarla.
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback))
            throw new InvalidOperationException("La actualización no viene por una conexión segura (https). Cancelada.");
        if (string.IsNullOrWhiteSpace(m.Sha256))
            throw new InvalidOperationException("La actualización no trae su código de comprobación (SHA256). Cancelada.");

        var tmp = Path.Combine(Path.GetTempPath(), $"VentoryPrint.update.{Parse(m.Version)}.exe");
        if (await CoincideAsync(tmp, m)) return tmp; // ya estaba descargada
        using (var cortar = new CancellationTokenSource(SinDatos))
        {
            using var resp = await Descargas.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cortar.Token);
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength;

            await using var origen = await resp.Content.ReadAsStreamAsync(cortar.Token);
            await using var destino = File.Create(tmp);
            var buffer = new byte[81920];
            long bajado = 0;
            int leidos;
            try
            {
                while ((leidos = await origen.ReadAsync(buffer, cortar.Token)) > 0)
                {
                    cortar.CancelAfter(SinDatos); // llegó algo: se reinicia la espera
                    await destino.WriteAsync(buffer.AsMemory(0, leidos));
                    bajado += leidos;
                    avance?.Report((bajado, total));
                }
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(
                    $"La descarga se quedó sin recibir datos por {SinDatos.TotalSeconds:0} segundos. Revisa el internet de esta PC e inténtalo de nuevo.");
            }
            if (total is long t && bajado != t)
                throw new InvalidOperationException("La descarga quedó incompleta. Inténtalo de nuevo.");
        }

        if (!await CoincideAsync(tmp, m))
        {
            File.Delete(tmp);
            throw new InvalidOperationException(
                "El archivo descargado no coincide con el hash esperado (SHA256). Actualización cancelada.");
        }

        return tmp;
    }

    /// <summary>¿El archivo es exactamente el publicado? Se comprueba al bajarlo y otra vez al instalarlo.</summary>
    public static async Task<bool> CoincideAsync(string ruta, Manifest m)
    {
        if (!File.Exists(ruta) || string.IsNullOrWhiteSpace(m.Sha256)) return false;
        try
        {
            await using var f = File.OpenRead(ruta);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
            return string.Equals(hash, m.Sha256.Trim(), StringComparison.OrdinalIgnoreCase);
        }
        catch (IOException) { return false; }
    }

    /// <summary>
    /// Lanza el exe recién descargado en modo --apply-update: esperará a que ESTE proceso
    /// cierre, se copiará sobre el exe actual y relanzará el agente. Tras llamar a esto,
    /// el proceso actual debe salir.
    /// </summary>
    public static void LaunchApplier(string newExeTemp, string targetExe)
    {
        var psi = new System.Diagnostics.ProcessStartInfo
        {
            FileName = newExeTemp,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("--apply-update");
        psi.ArgumentList.Add(targetExe);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        System.Diagnostics.Process.Start(psi);
    }

    internal static bool IsNewer(string remote, string current) =>
        Parse(remote).CompareTo(Parse(current)) > 0;

    private static Version Parse(string v)
    {
        var clean = new string(v.Trim().TakeWhile(c => char.IsDigit(c) || c == '.').ToArray());
        return Version.TryParse(clean, out var ver) ? ver : new Version(0, 0, 0);
    }
}
