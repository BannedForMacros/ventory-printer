namespace VentoryPrint.Ui;

/// <summary>El HTML de la ventana, incluido en el exe.</summary>
public static class PaginaVentana
{
    public static string Html()
    {
        using var s = typeof(PaginaVentana).Assembly.GetManifestResourceStream("VentoryPrint.ventana.html")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}
