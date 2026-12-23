using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VentoryPrint.Models;
using VentoryPrint.Services;
using Xunit;

namespace VentoryPrint.Tests;

[Collection("DescargaActualizacion")]
public class ActualizacionAutomaticaTests
{
    private static readonly DateTime Ahora = new(2026, 12, 22, 15, 0, 0, DateTimeKind.Utc);
    private static bool Puede(int minutosLibre = 30, bool ventana = false, bool auto = true, bool fallo = false, DateTime? desde = null) =>
        PoliticaActualizacion.PuedeInstalarse(Ahora, desde ?? DateTime.MinValue, Ahora.AddMinutes(-minutosLibre), ventana, auto, fallo);

    [Fact]
    public void Solo_se_instala_sola_cuando_no_molesta_a_nadie()
    {
        Assert.True(Puede());
        Assert.False(Puede(minutosLibre: 5));   // acaban de imprimir
        Assert.False(Puede(ventana: true));     // alguien la está mirando
        Assert.False(Puede(auto: false));
        Assert.False(Puede(fallo: true));       // ya falló en esta PC
        Assert.False(Puede(desde: Ahora.AddHours(1)));
    }

    [Fact]
    public void Las_pc_se_reparten_en_24_horas_salvo_que_sea_urgente()
    {
        var turnos = Enumerable.Range(1, 300).Select(i => PoliticaActualizacion.TurnoDe($"CAJA-{i}", "1.6.1")).ToList();
        Assert.All(turnos, t => Assert.InRange(t, 0, 23));
        Assert.True(turnos.Distinct().Count() > 18);
        Assert.Equal(PoliticaActualizacion.TurnoDe("caja-1", "1.6.1"), PoliticaActualizacion.TurnoDe("CAJA-1", "1.6.1"));
        Assert.Equal(DateTime.MinValue, PoliticaActualizacion.DisponibleDesde(Ahora, true, "CAJA-1", "1.6.1"));
        Assert.True(PoliticaActualizacion.DisponibleDesde(Ahora, false, "CAJA-1", "1.6.1") < Ahora.AddHours(24));
    }

    private sealed class Programa(Action cerrar) : AplicadorActualizacion.IProgramaAbierto
    {
        public void Cerrar() => cerrar();
    }

    private static AplicadorActualizacion Aplicador(RegistroActualizaciones r, Func<string, AplicadorActualizacion.IProgramaAbierto?> abrir) =>
        new(r, abrir, TimeSpan.FromMilliseconds(300), TimeSpan.FromMilliseconds(10));

    [Fact]
    public void Si_la_version_nueva_arranca_queda_instalada_y_se_guarda_la_anterior()
    {
        using var c = new CarpetaTemporal();
        File.WriteAllText(c.Archivo("VentoryPrint.exe"), "vieja");
        File.WriteAllText(c.Archivo("nueva.exe"), "nueva");
        var r = new RegistroActualizaciones(c.Ruta);
        r.Cambiar(d => d.Arranco = "1.6.1"); // un registro viejo no cuenta como arranque

        Assert.True(Aplicador(r, _ => { r.Cambiar(d => d.Arranco = "1.6.1"); return new Programa(() => { }); })
            .Aplicar(c.Archivo("nueva.exe"), c.Archivo("VentoryPrint.exe"), "1.6.1"));
        Assert.Equal("nueva", File.ReadAllText(c.Archivo("VentoryPrint.exe")));
        Assert.Equal("vieja", File.ReadAllText(c.Archivo("VentoryPrint.anterior.exe")));
        Assert.Contains("1.6.1", r.Leer().Aviso);
    }

    [Theory]
    [InlineData(true)]   // abre pero nunca queda lista
    [InlineData(false)]  // ni siquiera abre
    public void Si_no_arranca_vuelve_sola_a_la_anterior_y_no_lo_reintenta(bool abre)
    {
        using var c = new CarpetaTemporal();
        File.WriteAllText(c.Archivo("VentoryPrint.exe"), "vieja");
        File.WriteAllText(c.Archivo("nueva.exe"), "mala");
        var r = new RegistroActualizaciones(c.Ruta);
        var abiertas = new List<string>();
        var cerrada = false;

        Assert.False(Aplicador(r, exe =>
        {
            abiertas.Add(File.ReadAllText(exe));
            if (!abre && abiertas.Count == 1) throw new InvalidOperationException("no abre");
            return new Programa(() => cerrada = true);
        }).Aplicar(c.Archivo("nueva.exe"), c.Archivo("VentoryPrint.exe"), "1.6.1"));

        Assert.Equal(new[] { "mala", "vieja" }, abiertas);
        Assert.Equal(abre, cerrada);
        Assert.Equal("vieja", File.ReadAllText(c.Archivo("VentoryPrint.exe")));
        Assert.True(r.Fallo("1.6.1"));
        Assert.False(r.Fallo("1.6.2"));
    }

    [Fact]
    public void Si_no_se_puede_reemplazar_la_pc_no_se_queda_sin_agente()
    {
        using var c = new CarpetaTemporal();
        File.WriteAllText(c.Archivo("VentoryPrint.exe"), "vieja");
        var abiertas = new List<string>();
        var r = new RegistroActualizaciones(c.Ruta);
        Assert.False(Aplicador(r, exe => { abiertas.Add(File.ReadAllText(exe)); return null; })
            .Aplicar(c.Archivo("no-existe.exe"), c.Archivo("VentoryPrint.exe"), "1.6.1"));
        Assert.Equal(new[] { "vieja" }, abiertas);
    }

    /// <summary>GitHub de mentira: sirve version.json y el exe.</summary>
    private static HttpListener Publicar(int puerto, byte[] exe, object manifiesto)
    {
        var l = new HttpListener();
        l.Prefixes.Add($"http://127.0.0.1:{puerto}/");
        l.Start();
        _ = Task.Run(async () =>
        {
            while (l.IsListening)
            {
                try
                {
                    var ctx = await l.GetContextAsync();
                    var b = ctx.Request.Url!.AbsolutePath.EndsWith(".json") ? Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifiesto)) : exe;
                    ctx.Response.ContentLength64 = b.Length;
                    await ctx.Response.OutputStream.WriteAsync(b);
                    ctx.Response.Close();
                }
                catch { return; }
            }
        });
        return l;
    }

    private static (Actualizador a, List<string> instaladas, ActividadAgente act, RegistroActualizaciones r) Armar(
        CarpetaTemporal c, int puerto, bool automatica = true)
    {
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());
        s.Save(new AgentSettings { PrinterName = "Caja", ActualizarSolo = automatica, UpdateManifestUrl = $"http://127.0.0.1:{puerto}/version.json" });
        var instaladas = new List<string>();
        var act = new ActividadAgente();
        var r = new RegistroActualizaciones(c.Ruta);
        return (new Actualizador(new UpdateService(s), s, act, r, "1.6.0", t => { instaladas.Add(t); return Task.CompletedTask; }), instaladas, act, r);
    }

    private static object Manifiesto(int puerto, byte[] exe, string version, string? sha = null) => new
    {
        version, url = $"http://127.0.0.1:{puerto}/VentoryPrint.exe", sha256 = sha ?? Convert.ToHexString(SHA256.HashData(exe)), urgente = true,
    };

    [Fact]
    public async Task Descarga_en_silencio_y_espera_a_que_la_caja_este_libre()
    {
        using var c = new CarpetaTemporal();
        var puerto = Red.PuertoLibre();
        var exe = RandomNumberGenerator.GetBytes(2048);
        using var l = Publicar(puerto, exe, Manifiesto(puerto, exe, "9.8.1"));
        var (a, instaladas, act, _) = Armar(c, puerto);
        act.Marcar(); // acaban de imprimir

        await a.RevisarAsync(ventanaAbierta: false);
        Assert.Equal(FaseActualizacion.Lista, a.Estado.Fase);
        Assert.Empty(instaladas);

        await a.InstalarAhoraAsync(); // el botón no espera
        Assert.Equal(exe, File.ReadAllBytes(Assert.Single(instaladas)));
        File.Delete(instaladas[0]);
    }

    [Fact]
    public async Task Con_la_actualizacion_automatica_apagada_solo_avisa()
    {
        using var c = new CarpetaTemporal();
        var puerto = Red.PuertoLibre();
        var exe = RandomNumberGenerator.GetBytes(64);
        using var l = Publicar(puerto, exe, Manifiesto(puerto, exe, "9.8.2"));
        var (a, instaladas, _, _) = Armar(c, puerto, automatica: false);
        await a.RevisarAsync(false);
        Assert.Equal((FaseActualizacion.Disponible, "9.8.2"), (a.Estado.Fase, a.Estado.Version));
        Assert.Empty(instaladas);
    }

    [Fact]
    public async Task Un_archivo_alterado_o_sin_comprobacion_nunca_se_ejecuta()
    {
        using var c = new CarpetaTemporal();
        foreach (var sha in new[] { new string('0', 64), "" })
        {
            var puerto = Red.PuertoLibre();
            var exe = RandomNumberGenerator.GetBytes(64);
            using var l = Publicar(puerto, exe, Manifiesto(puerto, exe, "9.8.3", sha));
            var (a, instaladas, _, _) = Armar(c, puerto);
            await a.InstalarAhoraAsync();
            Assert.Equal(FaseActualizacion.Error, a.Estado.Fase);
            Assert.Empty(instaladas);
        }
    }

    [Fact]
    public async Task No_acepta_una_descarga_sin_https()
    {
        var m = new UpdateService.Manifest { Version = "9.8.4", Url = "http://example.com/x.exe", Sha256 = new string('0', 64) };
        await Assert.ThrowsAsync<InvalidOperationException>(() => new UpdateService(new SettingsService()).DownloadAsync(m));
    }

    [Fact]
    public async Task Sin_internet_no_molesta_ni_se_cae()
    {
        using var c = new CarpetaTemporal();
        var (a, instaladas, _, _) = Armar(c, Red.PuertoLibre());
        await a.RevisarAsync(false);
        Assert.Equal(FaseActualizacion.Error, a.Estado.Fase);
        Assert.Empty(instaladas);
    }
}
