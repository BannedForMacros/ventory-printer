using VentoryPrint.Models;
using VentoryPrint.Printing;
using VentoryPrint.Services;
using Xunit;

namespace VentoryPrint.Tests;

public class CajasPermitidasTests
{
    private const string TokenNorte = "aaaaaaaaaaaaaaaaaaaaaaaa";
    private const string TokenSur = "bbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Pos = "https://ventorypos.macsoftperu.com";

    [Fact]
    public void La_configuracion_de_la_1_5_sigue_valiendo_con_sus_tokens_e_impresora()
    {
        using var c = new CarpetaTemporal();
        File.WriteAllText(c.Archivo("config.json"),
            $$"""{"PrinterName":"EPSON","Port":9111,"TokensProtectedBase64":["c:{{TokenNorte}}"],"ImpresorasExtra":["Almacen"],"ColName":14,"ColQty":4,"ColPu":6,"ColSub":8,"AbrirCajonSiempre":true}""");
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());

        Assert.Equal(AccesoCaja.Permitida, s.Acceso(TokenNorte));
        Assert.Equal(AccesoCaja.NoPermitida, s.Acceso(TokenSur));
        Assert.Equal((14, 4, 6, 8), s.Load()!.ColumnasDe("EPSON"));
        Assert.True(s.Load()!.ActualizarSolo);
        Assert.Single(s.CajasPermitidas());
    }

    [Fact]
    public void Sin_cajas_guardadas_acepta_todas_como_siempre()
    {
        using var c = new CarpetaTemporal();
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());
        Assert.Equal(AccesoCaja.Permitida, s.Acceso("x"));
        s.Save(new AgentSettings { PrinterName = "EPSON" });
        Assert.Equal(AccesoCaja.Permitida, s.Acceso(null));
    }

    [Fact]
    public void Si_windows_no_deja_leer_los_tokens_se_bloquea_en_vez_de_aceptar_a_cualquiera()
    {
        using var c = new CarpetaTemporal();
        var cifrado = new CifradoDePrueba();
        var s = new SettingsService(c.Ruta, cifrado);
        s.PermitirCaja(TokenNorte, "Norte", "Caja 1");
        cifrado.Roto = true;
        Assert.Equal(AccesoCaja.Ilegible, s.Acceso(TokenNorte));
        Assert.Equal(AccesoCaja.Ilegible, s.Acceso("cualquiera"));
    }

    [Fact]
    public void Dos_empresas_conviven_en_la_misma_pc_y_quitar_una_no_toca_a_la_otra()
    {
        using var c = new CarpetaTemporal();
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());
        s.PermitirCaja(TokenNorte, "Norte", "Caja 1");
        s.PermitirCaja(TokenSur, "Sur", "Caja Nueva");
        s.PermitirCaja(TokenSur, "Sur", "Caja Nueva");
        Assert.Equal(new[] { "Norte", "Sur" }, s.CajasPermitidas().Select(x => x.Empresa));

        s.QuitarCaja(SettingsService.HuellaDe(TokenSur));
        Assert.Equal(AccesoCaja.Permitida, s.Acceso(TokenNorte));
        Assert.Equal(AccesoCaja.NoPermitida, s.Acceso(TokenSur));
    }

    [Fact]
    public void Un_archivo_danado_se_recupera_de_la_copia_buena()
    {
        using var c = new CarpetaTemporal();
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());
        s.Save(new AgentSettings { PrinterName = "EPSON" });
        s.PermitirCaja(TokenNorte, "Norte", "Caja 1");
        s.Cambiar(x => x.CajaNombre = "otra"); // la copia ya incluye la caja
        File.WriteAllText(c.Archivo("config.json"), "{\"Printer");

        Assert.Equal("EPSON", s.Load()!.PrinterName);
        Assert.Equal(AccesoCaja.Permitida, s.Acceso(TokenNorte));
        Assert.Equal(AccesoCaja.NoPermitida, s.Acceso(TokenSur));
    }

    [Fact]
    public void Una_caja_vieja_aprende_su_nombre_del_primer_ticket_pero_una_ajena_no()
    {
        using var c = new CarpetaTemporal();
        var s = new SettingsService(c.Ruta, new CifradoDePrueba());
        s.PermitirCaja(TokenNorte, null, null);
        s.AprenderCaja(TokenNorte, "Norte\n", "Caja 1");
        s.AprenderCaja(TokenSur, "Sur", "Caja");
        var unica = Assert.Single(s.Load()!.Cajas);
        Assert.Equal(("Norte", "Caja 1"), (unica.Empresa, unica.Caja));
    }

    [Theory]
    [InlineData(Pos, true)]
    [InlineData("http://127.0.0.1:8020", true)]
    [InlineData("https://macsoftperu.com.otro.com", false)]
    [InlineData("https://malmacsoftperu.com", false)]
    [InlineData("http://ventorypos.macsoftperu.com", false)]
    [InlineData("null", false)]
    [InlineData(null, false)]
    public void Solo_el_pos_puede_hacer_aparecer_un_aviso(string? origen, bool esperado) =>
        Assert.Equal(esperado, new SolicitudesCaja().Registrar(origen, TokenSur, "Sur", "Caja"));

    [Fact]
    public void Pregunta_una_vez_por_caja_y_no_insiste_si_se_rechazo()
    {
        var s = new SolicitudesCaja();
        var avisos = 0;
        s.Nueva += _ => avisos++;
        for (var i = 0; i < 42; i++) Assert.True(s.Registrar(Pos, TokenSur, "Sur", "Caja Nueva"));
        Assert.Equal(1, avisos);
        Assert.Equal(42, Assert.Single(s.Pendientes()).Intentos);

        s.Rechazar(SettingsService.HuellaDe(TokenSur));
        Assert.False(s.Registrar(Pos, TokenSur, "Sur", "Caja Nueva"));
        Assert.Empty(s.Pendientes());
    }

    [Fact]
    public void Cada_caja_sale_en_su_impresora_y_si_se_deshabilita_vuelve_a_la_principal()
    {
        var s = new AgentSettings { PrinterName = "Caja", ImpresorasExtra = { "Almacen" }, Cajas = { new() { Huella = "sur", Impresora = "almacen" } } };
        Assert.Equal("Almacen", SelectorImpresora.Elegir(s, null, out _, "sur"));
        Assert.Equal("Caja", SelectorImpresora.Elegir(s, null, out _, "norte"));
        Assert.Equal("Caja", SelectorImpresora.Elegir(s, "Caja", out _, "sur")); // manda lo que eligió el cajero
        s.ImpresorasExtra.Clear();
        Assert.Equal("Caja", SelectorImpresora.Elegir(s, null, out _, "sur"));
    }

    [Fact]
    public void Cada_impresora_puede_tener_su_ancho_de_papel()
    {
        var s = new AgentSettings { ColumnasPorImpresora = { ["Almacen"] = 32 } };
        Assert.Equal((14, 4, 6, 8), s.ColumnasDe("ALMACEN"));
        Assert.Equal((26, 5, 8, 9), s.ColumnasDe("Caja"));
        Assert.Equal((26, 5, 8, 9), AgentSettings.Repartir(48));
    }

    [Theory]
    [InlineData(false, false, true, true, true)]   // lo pide el POS
    [InlineData(false, false, false, true, false)]
    [InlineData(true, false, false, true, true)]   // siempre
    [InlineData(true, false, true, false, false)]  // la segunda copia no la vuelve a abrir
    [InlineData(false, true, true, true, false)]   // nunca
    public void La_gaveta_respeta_el_ajuste_de_la_pc(bool siempre, bool nunca, bool pide, bool primera, bool abre) =>
        Assert.Equal(abre, TicketRenderer.AbreCajon(new() { AbrirCajonSiempre = siempre, AbrirCajonNunca = nunca }, pide, primera));
}
