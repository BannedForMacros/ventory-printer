using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using VentoryPrint.Models;
using VentoryPrint.Printing;
using VentoryPrint.Services;
using VentoryPrint.Ui;
using Xunit;

namespace VentoryPrint.Tests;

/// <summary>El servidor de verdad y la ventana, con una ticketera simulada: dos empresas en la misma PC.</summary>
[Collection("AgenteCompleto")]
public sealed class AgenteCompletoTests : IAsyncLifetime
{
    private const string Norte = "aaaaaaaaaaaaaaaaaaaaaaaa", Sur = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private readonly CarpetaTemporal _c = new();
    private readonly int _puerto = Red.PuertoLibre();
    private readonly List<(string impresora, byte[] bytes)> _impreso = new();
    private readonly SolicitudesCaja _solicitudes = new();
    private readonly EntornoDePrueba _entorno = new();
    private readonly HttpClient _http = new();
    private SettingsService _s = null!;
    private HistorialImpresion _historial = null!;
    private AgentRunner _agente = null!;
    private Puente _puente = null!;

    public async Task InitializeAsync()
    {
        RawPrinterHelper.Simulada = (i, b, _) => { _impreso.Add((i, b)); return _impreso.Count; };
        _s = new SettingsService(_c.Ruta, new CifradoDePrueba());
        _s.Save(new AgentSettings { PrinterName = "Caja", Port = _puerto });
        _s.PermitirCaja(Norte, "Norte", "Caja 1");
        _historial = new HistorialImpresion(_c.Archivo("historial.json"));
        var act = new ActividadAgente();
        _agente = new AgentRunner(_s, _historial, _solicitudes, act);
        _puente = new Puente(_s, _historial, _solicitudes,
            new Actualizador(new UpdateService(_s), _s, act, new RegistroActualizaciones(_c.Ruta), "1.6.0", _ => Task.CompletedTask), _agente, _entorno, "1.6.0");
        _http.BaseAddress = new Uri($"http://127.0.0.1:{_puerto}");
        _http.DefaultRequestHeaders.Add("Origin", "https://ventorypos.macsoftperu.com");
        await _agente.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _agente.StopAsync();
        RawPrinterHelper.Simulada = null;
        _c.Dispose();
    }

    private async Task<(HttpStatusCode, JsonElement)> ImprimirAsync(string token, string empresa, string caja, int copias = 1, bool cajon = false)
    {
        var r = await _http.PostAsJsonAsync("/print", new
        {
            token, copias, abrirCajon = cajon, puntoVenta = new { empresa, caja }, documento = new { numero = "V-0001" },
            items = new[] { new { cant = 1, desc = "Cemento", precio = 28.5, importe = 28.5 } }, totales = new { total = 28.5 },
        });
        return (r.StatusCode, await r.Content.ReadFromJsonAsync<JsonElement>());
    }

    private async Task<JsonElement> HacerAsync(string accion, object? datos = null)
    {
        var r = await _puente.AtenderAsync(JsonSerializer.Serialize(new { id = 7, accion, datos }));
        var j = JsonDocument.Parse(r).RootElement;
        Assert.Equal(7, j.GetProperty("id").GetInt32());
        return j;
    }

    [Fact]
    public async Task Una_caja_nueva_pide_permiso_y_con_un_clic_imprime_sin_afectar_a_la_otra()
    {
        var (estado, r) = await ImprimirAsync(Sur, "Sur", "Caja Nueva");
        Assert.Equal(HttpStatusCode.Forbidden, estado);
        Assert.Equal("pide_permiso", r.GetProperty("codigo").GetString());
        Assert.Empty(_impreso);

        var ventana = (await HacerAsync("estado")).GetProperty("datos");
        var s = ventana.GetProperty("solicitudes")[0];
        Assert.Equal("Sur", s.GetProperty("empresa").GetString());
        Assert.Equal("error", ventana.GetProperty("historial")[0].GetProperty("estado").GetString());
        Assert.DoesNotContain(Sur, ventana.GetRawText()); // el token nunca llega a la ventana

        Assert.True((await HacerAsync("cajas.permitir", new { huella = s.GetProperty("huella").GetString() })).GetProperty("ok").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, (await ImprimirAsync(Sur, "Sur", "Caja Nueva")).Item1);
        Assert.Equal(HttpStatusCode.OK, (await ImprimirAsync(Norte, "Norte", "Caja 1")).Item1);
        Assert.Equal(2, _impreso.Count);
    }

    [Fact]
    public async Task Los_cambios_rigen_sin_detener_el_agente()
    {
        var huella = SettingsService.HuellaDe(Norte);
        await HacerAsync("cajas.impresora", new { huella, impresora = "Almacen" });
        await ImprimirAsync(Norte, "Norte", "Caja 1");
        Assert.Equal("Almacen", _impreso[^1].impresora);

        var status = await _http.GetFromJsonAsync<JsonElement>("/status");
        Assert.Equal("Almacen", status.GetProperty("impresoraPorCaja").GetProperty(huella).GetString());
        Assert.Equal(new[] { "Caja", "Almacen" }, status.GetProperty("impresoras").EnumerateArray().Select(x => x.GetString()));

        var ancho80 = _impreso[^1].bytes.Length;
        await HacerAsync("impresoras.columnas", new { impresora = "Almacen", columnas = 32 });
        await ImprimirAsync(Norte, "Norte", "Caja 1");
        Assert.True(_impreso[^1].bytes.Length < ancho80);

        await HacerAsync("impresoras.habilitar", new { impresora = "Almacen", habilitada = false });
        await ImprimirAsync(Norte, "Norte", "Caja 1");
        Assert.Equal("Caja", _impreso[^1].impresora);
    }

    [Fact]
    public async Task Dos_copias_salen_juntas_y_la_gaveta_se_abre_una_vez()
    {
        await ImprimirAsync(Norte, "Norte", "Caja 1", copias: 2, cajon: true);
        Assert.Equal(2, _impreso.Count);
        var pulso = new byte[] { 0x1B, 0x70 };
        Assert.True(_impreso[0].bytes.AsSpan().IndexOf(pulso) >= 0);
        Assert.True(_impreso[1].bytes.AsSpan().IndexOf(pulso) < 0);
        Assert.Equal(2, Assert.Single(_historial.Ultimos()).Copias);
    }

    [Fact]
    public async Task La_ventana_explica_lo_que_no_se_puede_hacer()
    {
        async Task Falla(string accion, object datos, string dice)
        {
            var r = await HacerAsync(accion, datos);
            Assert.False(r.GetProperty("ok").GetBoolean());
            Assert.Contains(dice, r.GetProperty("error").GetString());
        }
        await Falla("cajas.quitar", new { huella = SettingsService.HuellaDe(Norte) }, "única caja");
        await Falla("cajas.agregar", new { token = "corto" }, "no parece válido");
        await Falla("impresoras.principal", new { impresora = "Fantasma" }, "no está instalada");
        await Falla("impresoras.columnas", new { impresora = "Caja", columnas = 5 }, "columnas");
        await Falla("ajustes.puerto", new { puerto = 80 }, "9111");
        _entorno.DaPermiso = false;
        await Falla("ajustes.red", new { activo = true }, "administrador");
        Assert.Equal("127.0.0.1", _s.Load()!.Host);
        await Falla("no.existe", new { }, "desconocida");
    }

    [Fact]
    public async Task Cambiar_el_puerto_reabre_el_agente_y_si_esta_ocupado_vuelve_al_anterior()
    {
        var otro = Red.PuertoLibre();
        Assert.True((await HacerAsync("ajustes.puerto", new { puerto = otro })).GetProperty("ok").GetBoolean());
        Assert.True((await _http.GetAsync($"http://127.0.0.1:{otro}/status")).IsSuccessStatusCode);

        var ocupado = Red.PuertoLibre();
        using var l = new HttpListener();
        l.Prefixes.Add($"http://127.0.0.1:{ocupado}/");
        l.Start();
        Assert.False((await HacerAsync("ajustes.puerto", new { puerto = ocupado })).GetProperty("ok").GetBoolean());
        Assert.Equal(otro, _s.Load()!.Port);
        Assert.True((await _http.GetAsync($"http://127.0.0.1:{otro}/status")).IsSuccessStatusCode);
    }

    private async Task<JsonElement> AjustesAsync() => (await HacerAsync("estado")).GetProperty("datos").GetProperty("ajustes");

    [Fact]
    public async Task Encender_la_red_deja_todo_listo_con_un_solo_permiso()
    {
        Assert.False((await AjustesAsync()).GetProperty("faltaFirewall").GetBoolean()); // apagada no avisa nada

        var r = await HacerAsync("ajustes.red", new { activo = true });
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        var a = r.GetProperty("datos").GetProperty("ajustes");
        Assert.True(a.GetProperty("red").GetBoolean());
        Assert.False(a.GetProperty("faltaFirewall").GetBoolean());
        Assert.Equal(1, _entorno.VecesQuePidio);
        Assert.True((await _http.GetAsync("/status")).IsSuccessStatusCode);

        // El permiso es por puerto: cambiarlo con la red encendida lo vuelve a pedir.
        var otro = Red.PuertoLibre();
        Assert.True((await HacerAsync("ajustes.puerto", new { puerto = otro })).GetProperty("ok").GetBoolean());
        Assert.Equal(2, _entorno.VecesQuePidio);
        _entorno.DaPermiso = false;
        Assert.False((await HacerAsync("ajustes.puerto", new { puerto = Red.PuertoLibre() })).GetProperty("ok").GetBoolean());
        Assert.Equal(otro, _s.Load()!.PuertoEnRed);

        await HacerAsync("ajustes.red", new { activo = false });
        Assert.Null(_s.Load()!.PuertoEnRed);
        Assert.Equal(1, _entorno.VecesQueAjusto); // al apagarla se retira la regla
    }

    [Fact]
    public async Task Una_red_encendida_sin_Firewall_se_avisa_y_se_arregla_con_un_boton()
    {
        _s.Cambiar(s => s.Host = "+"); // así quedaron las PC con la 1.6
        Assert.True((await AjustesAsync()).GetProperty("faltaFirewall").GetBoolean());
        var r = await HacerAsync("red.permitir");
        Assert.True(r.GetProperty("ok").GetBoolean(), r.ToString());
        Assert.False((await AjustesAsync()).GetProperty("faltaFirewall").GetBoolean());
        Assert.Equal("+", _s.Load()!.Host);
    }

    [Theory]
    [InlineData("192.168.1.20", true)]
    [InlineData("10.0.0.5", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("172.32.0.1", false)]
    [InlineData("169.254.3.4", false)]
    [InlineData("8.8.8.8", false)]
    public void Solo_se_muestran_direcciones_del_local(string ip, bool si) =>
        Assert.Equal(si, DireccionesDeRed.EsLocal(IPAddress.Parse(ip).GetAddressBytes()));

    [Fact]
    public async Task Si_la_persona_lo_detiene_no_se_levanta_solo()
    {
        await HacerAsync("agente.detener");
        await _agente.VigilarAsync();
        Assert.False(_agente.IsRunning);
        await HacerAsync("agente.iniciar");
        Assert.True(_agente.IsRunning);
    }

    [Fact]
    public void La_ventana_viaja_dentro_del_programa_y_no_carga_nada_de_internet()
    {
        var html = PaginaVentana.Html();
        Assert.Contains("default-src 'none'", html);
        Assert.DoesNotContain("__FUENTE__", html);
        Assert.DoesNotContain("https://", html);
    }

    [Fact]
    public async Task Se_cancela_un_ticket_en_espera_o_todos_sin_tocar_los_de_otros_programas()
    {
        for (var i = 0; i < 3; i++) await ImprimirAsync(Norte, "Norte", "Caja 1");
        foreach (var id in new[] { 1, 2, 3 }) _entorno.EnCola.Add(new(id, "Caja", "Ventory V-0001", "", null, "Sin papel", true, true));
        _entorno.EnCola.Add(new(9, "Caja", "Informe.docx", "", null, "En espera", false, false));

        var cola = (await HacerAsync("estado")).GetProperty("datos").GetProperty("cola");
        Assert.Equal(3, cola.GetArrayLength());
        Assert.Equal("V-0001", cola[0].GetProperty("documento").GetString());

        Assert.True((await HacerAsync("cola.cancelar", new { impresora = "Caja", trabajo = 2 })).GetProperty("ok").GetBoolean());
        Assert.False((await HacerAsync("cola.cancelar", new { impresora = "Caja", trabajo = 2 })).GetProperty("ok").GetBoolean());
        await HacerAsync("cola.vaciar");
        Assert.Equal(9, Assert.Single(_entorno.EnCola).Id);
        // El POS lee de aquí lo cancelado para su historial.
        Assert.All(_historial.Ultimos(), r => Assert.Equal("cancelado", HistorialImpresion.EstadoDe(r, new HashSet<int>())));
    }

    [Fact]
    public async Task Una_pc_nueva_queda_lista_eligiendo_la_ticketera_y_pregunta_antes_de_aceptar_una_caja()
    {
        File.Delete(_c.Archivo("config.json"));
        File.Delete(_c.Archivo("config.json.bak"));
        _entorno.Instaladas.Add("XP-58");
        _s.Save(new AgentSettings { Port = _puerto });

        await HacerAsync("impresoras.principal", new { impresora = "XP-58" });
        Assert.True(_entorno.Inicio);
        Assert.Equal((14, 4, 6, 8), _s.Load()!.ColumnasDe("XP-58"));
        Assert.Equal("pide_permiso", (await ImprimirAsync(Sur, "Sur", "Caja Nueva")).Item2.GetProperty("codigo").GetString());
        Assert.True((await HacerAsync("estado")).GetProperty("datos").GetProperty("sinCajas").GetBoolean());

        await HacerAsync("cajas.permitir", new { huella = SettingsService.HuellaDe(Sur) });
        Assert.Equal(HttpStatusCode.OK, (await ImprimirAsync(Sur, "Sur", "Caja Nueva")).Item1);
    }

    [Fact]
    public async Task Cambiar_de_ticketera_en_una_pc_ya_configurada_no_cambia_sus_reglas()
    {
        _entorno.Inicio = false;
        await HacerAsync("impresoras.principal", new { impresora = "Almacen" });
        Assert.False(_s.Load()!.SoloCajasPermitidas);
        Assert.False(_entorno.Inicio);
    }
}
