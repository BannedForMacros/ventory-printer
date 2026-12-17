using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using VentoryPrint.Services;
using Xunit;

namespace VentoryPrint.Tests;

/// <summary>
/// La actualización descargaba el exe (~77 MB) con un tope de 60 s para TODO:
/// con internet lento fallaba con «HttpClient.Timeout of 60 seconds elapsing».
/// Ahora no hay tope total; solo corta si deja de llegar información.
/// </summary>
[Collection("DescargaActualizacion")]
public class DescargaActualizacionTests
{
    private static int PuertoLibre()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    /// <summary>Sirve $partes trozos de 1 KB, esperando $pausa entre uno y otro (y se cuelga si $colgarTras).</summary>
    private static (string url, HttpListener l) Servidor(byte[] datos, int trozo, TimeSpan pausa, int? colgarTras = null)
    {
        var puerto = PuertoLibre();
        var l = new HttpListener();
        l.Prefixes.Add($"http://127.0.0.1:{puerto}/");
        l.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                var ctx = await l.GetContextAsync();
                ctx.Response.ContentLength64 = datos.Length;
                var o = ctx.Response.OutputStream;
                for (int i = 0, n = 0; i < datos.Length; i += trozo, n++)
                {
                    if (colgarTras is int c && n >= c) { await Task.Delay(Timeout.Infinite); }
                    await o.WriteAsync(datos.AsMemory(i, Math.Min(trozo, datos.Length - i)));
                    await o.FlushAsync();
                    await Task.Delay(pausa);
                }
                o.Close();
            }
            catch { /* el test cerró el servidor */ }
        });
        return ($"http://127.0.0.1:{puerto}/VentoryPrint.exe", l);
    }

    private static UpdateService.Manifest Manifiesto(string url, byte[] datos, string version) => new()
    {
        Version = version, Url = url, Sha256 = Convert.ToHexString(SHA256.HashData(datos)),
    };

    [Fact]
    public async Task Una_descarga_lenta_pero_constante_termina_aunque_dure_mas_que_el_limite()
    {
        UpdateService.SinDatos = TimeSpan.FromSeconds(1);
        try
        {
            var datos = RandomNumberGenerator.GetBytes(10 * 1024);
            var (url, l) = Servidor(datos, 1024, TimeSpan.FromMilliseconds(300)); // ~3 s en total
            using var _ = l;
            var avances = new List<long>();
            var tmp = await new UpdateService(new SettingsService())
                .DownloadAsync(Manifiesto(url, datos, "9.9.1"), new SyncProgress(p => avances.Add(p.bajado)));

            Assert.Equal(datos, await File.ReadAllBytesAsync(tmp));
            Assert.Equal(datos.Length, avances[^1]);
            File.Delete(tmp);
        }
        finally { UpdateService.SinDatos = TimeSpan.FromSeconds(60); }
    }

    [Fact]
    public async Task Si_deja_de_llegar_informacion_corta_con_un_mensaje_claro()
    {
        UpdateService.SinDatos = TimeSpan.FromSeconds(1);
        try
        {
            var datos = RandomNumberGenerator.GetBytes(10 * 1024);
            var (url, l) = Servidor(datos, 1024, TimeSpan.Zero, colgarTras: 3);
            using var _ = l;
            var e = await Assert.ThrowsAsync<TimeoutException>(() =>
                new UpdateService(new SettingsService()).DownloadAsync(Manifiesto(url, datos, "9.9.2")));
            Assert.Contains("sin recibir datos", e.Message);
        }
        finally { UpdateService.SinDatos = TimeSpan.FromSeconds(60); }
    }

    [Fact]
    public async Task Un_archivo_con_otro_hash_no_se_aplica()
    {
        var datos = RandomNumberGenerator.GetBytes(4 * 1024);
        var (url, l) = Servidor(datos, 4096, TimeSpan.Zero);
        using var _ = l;
        var m = Manifiesto(url, datos, "9.9.3");
        m.Sha256 = new string('0', 64);
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UpdateService(new SettingsService()).DownloadAsync(m));
        Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "VentoryPrint.update.9.9.3.exe")));
    }

    /// <summary>Progress&lt;T&gt; avisa en otro hilo y tarde; este avisa en el acto.</summary>
    private sealed class SyncProgress(Action<(long bajado, long? total)> f) : IProgress<(long bajado, long? total)>
    {
        public void Report((long bajado, long? total) v) => f(v);
    }
}
