using System.Text.Json;
using VentoryPrint.Models;
using VentoryPrint.Printing;
using Xunit;

namespace VentoryPrint.Tests;

public class SelectorImpresoraTests
{
    private static AgentSettings Config() => new()
    {
        PrinterName = "Ticketera Caja",
        ImpresorasExtra = new() { "Ticketera Almacen", " ", "ticketera caja" },
    };

    [Fact]
    public void Sin_pedido_imprime_en_la_principal_como_siempre()
    {
        Assert.Equal("Ticketera Caja", SelectorImpresora.Elegir(Config(), null, out var e1));
        Assert.Null(e1);
        Assert.Equal("Ticketera Caja", SelectorImpresora.Elegir(Config(), "  ", out _));
    }

    [Fact]
    public void Imprime_en_la_otra_impresora_si_esta_habilitada()
    {
        Assert.Equal("Ticketera Almacen", SelectorImpresora.Elegir(Config(), "ticketera almacen ", out var e));
        Assert.Null(e);
    }

    [Fact]
    public void Rechaza_una_impresora_no_habilitada_en_vez_de_imprimir_en_otra()
    {
        Assert.Null(SelectorImpresora.Elegir(Config(), "Microsoft Print to PDF", out var e));
        Assert.Contains("no está habilitada", e);
    }

    [Fact]
    public void Lista_la_principal_primero_sin_vacias_ni_repetidas()
    {
        Assert.Equal(new[] { "Ticketera Caja", "Ticketera Almacen" }, SelectorImpresora.Habilitadas(Config()));
        Assert.Equal(new[] { "Unica" }, SelectorImpresora.Habilitadas(new AgentSettings { PrinterName = "Unica" }));
    }

    [Fact]
    public void Config_antigua_sin_otras_impresoras_sigue_funcionando()
    {
        var s = JsonSerializer.Deserialize<AgentSettings>("{\"PrinterName\":\"EPSON\",\"Port\":9111}")!;
        Assert.Empty(s.ImpresorasExtra);
        Assert.Equal(new[] { "EPSON" }, SelectorImpresora.Habilitadas(s));
    }

    [Fact]
    public void El_ticket_trae_la_impresora_elegida_en_el_pos()
    {
        var t = JsonSerializer.Deserialize<TicketPayload>("{\"impresora\":\"Ticketera Almacen\",\"items\":[]}", TicketJson.Options)!;
        Assert.Equal("Ticketera Almacen", t.Impresora);
        var c = JsonSerializer.Deserialize<ShiftClosurePayload>("{\"impresora\":\"X\"}", TicketJson.Options)!;
        Assert.Equal("X", c.Impresora);
    }
}
