using VentoryPrint.Printing;
using VentoryPrint.Services;
using Xunit;

namespace VentoryPrint.Tests;

/// <summary>Panel de impresión: estados de Windows en palabras e historial de esta PC.</summary>
public class PanelImpresionTests
{
    [Fact]
    public void La_impresora_sin_papel_o_desconectada_se_dice_en_palabras()
    {
        Assert.Empty(ColaWindows.DescribirImpresora(0, 0));
        Assert.Equal(new[] { "Sin papel", "Tapa abierta" }, ColaWindows.DescribirImpresora(0x10 | 0x400000, 0));
        Assert.Contains("Usando sin conexión (desactívalo en Windows)", ColaWindows.DescribirImpresora(0, 0x400));
        Assert.Equal(new[] { "En pausa", "Desconectada" }, ColaWindows.DescribirImpresora(0x1 | 0x80, 0x400));
    }

    [Fact]
    public void El_trabajo_con_problema_se_marca_aunque_la_ticketera_no_avise()
    {
        Assert.Equal(("Sin papel", true), ColaWindows.DescribirTrabajo(0x40 | 0x2, null));
        Assert.Equal(("Imprimiendo", false), ColaWindows.DescribirTrabajo(0x10, null));
        Assert.Equal(("En espera", false), ColaWindows.DescribirTrabajo(0, null));
        Assert.Equal(("Error de E/S", true), ColaWindows.DescribirTrabajo(0, " Error de E/S "));
    }

    private static string RutaTemporal() => Path.Combine(Path.GetTempPath(), $"vp-historial-{Guid.NewGuid():N}.json");

    [Fact]
    public void El_historial_guarda_lo_mas_reciente_primero_y_tiene_tope()
    {
        var ruta = RutaTemporal();
        try
        {
            var h = new HistorialImpresion(ruta);
            for (var i = 1; i <= HistorialImpresion.Maximo + 5; i++)
                h.Registrar(new RegistroImpresion { Documento = $"B001-{i}", Impresora = "Caja", Ok = true, Trabajos = { i } });

            var ultimos = h.Ultimos(3);
            Assert.Equal(new[] { "B001-1005", "B001-1004", "B001-1003" }, ultimos.Select(r => r.Documento));
            Assert.Equal(HistorialImpresion.Maximo, new HistorialImpresion(ruta).Ultimos(5000).Count);
        }
        finally { File.Delete(ruta); }
    }

    [Fact]
    public void Estado_de_cada_impresion_segun_la_cola_de_windows()
    {
        var ruta = RutaTemporal();
        try
        {
            var h = new HistorialImpresion(ruta);
            h.Registrar(new RegistroImpresion { Documento = "F001-1", Impresora = "Caja", Ok = true, Trabajos = { 10, 11 } });
            h.Registrar(new RegistroImpresion { Documento = "F001-2", Impresora = "Caja", Ok = true, Trabajos = { 12 } });
            h.Registrar(new RegistroImpresion { Documento = "F001-3", Impresora = "Caja", Ok = false, Error = "sin impresora" });
            h.MarcarCancelado("caja", 12);

            var enCola = new HashSet<int> { 11 };
            var r = h.Ultimos().ToDictionary(x => x.Documento, x => HistorialImpresion.EstadoDe(x, enCola));
            Assert.Equal("en_cola", r["F001-1"]);   // una copia sigue esperando
            Assert.Equal("cancelado", r["F001-2"]);
            Assert.Equal("error", r["F001-3"]);
            Assert.Equal("enviado", HistorialImpresion.EstadoDe(h.Ultimos().Single(x => x.Documento == "F001-1"), new HashSet<int>()));
        }
        finally { File.Delete(ruta); }
    }

    [Fact]
    public void Un_historial_danado_no_impide_imprimir()
    {
        var ruta = RutaTemporal();
        try
        {
            File.WriteAllText(ruta, "{esto no es json");
            var h = new HistorialImpresion(ruta);
            h.Registrar(new RegistroImpresion { Documento = "T-1", Impresora = "Caja", Ok = true });
            Assert.Single(h.Ultimos());
        }
        finally { File.Delete(ruta); }
    }
}
