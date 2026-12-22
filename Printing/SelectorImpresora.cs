using VentoryPrint.Models;

namespace VentoryPrint.Printing;

/// <summary>
/// Decide en qué impresora sale cada impresión. El POS puede pedir una
/// ("impresora" en el payload) para que el cajero cambie de impresora al
/// imprimir; solo se aceptan las que esta PC habilitó en VentoryPrint (la
/// principal + las marcadas como «otras impresoras»). Sin pedido, la principal,
/// como siempre.
/// </summary>
public static class SelectorImpresora
{
    /// <summary>Principal primero, luego las otras habilitadas; sin vacías ni repetidas.</summary>
    public static List<string> Habilitadas(AgentSettings s) =>
        new[] { s.PrinterName }
            .Concat(s.ImpresorasExtra ?? new List<string>())
            .Select(p => (p ?? "").Trim())
            .Where(p => p.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// La impresora propia de una caja, o null si usa la principal. Si esa
    /// impresora se deshabilitó, vuelve a la principal en vez de dejar de imprimir.
    /// </summary>
    public static string? DeCaja(AgentSettings s, string? huellaCaja)
    {
        var propia = (s.Cajas.FirstOrDefault(c => c.Huella == huellaCaja)?.Impresora ?? "").Trim();
        return propia.Length == 0 ? null
            : Habilitadas(s).FirstOrDefault(p => string.Equals(p, propia, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Devuelve la impresora donde imprimir, o null con <paramref name="error"/>
    /// si el POS pidió una que esta PC no tiene habilitada (no se imprime en
    /// otra: el ticket saldría donde el cajero no lo espera).
    /// </summary>
    public static string? Elegir(AgentSettings s, string? pedida, out string? error, string? huellaCaja = null)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(pedida)) return DeCaja(s, huellaCaja) ?? s.PrinterName;

        var nombre = pedida.Trim();
        var encontrada = Habilitadas(s).FirstOrDefault(p => string.Equals(p, nombre, StringComparison.OrdinalIgnoreCase));
        if (encontrada is null)
            error = $"La impresora '{nombre}' no está habilitada en esta PC. Ábrela en VentoryPrint y márcala en «Otras impresoras».";
        return encontrada;
    }
}
