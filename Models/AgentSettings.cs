using System.Text.Json.Serialization;

namespace VentoryPrint.Models;

/// <summary>
/// Configuración persistida en %APPDATA%\VentoryPrint\config.json.
/// Los tokens se guardan cifrados con DPAPI (solo el usuario de Windows los lee).
/// </summary>
public sealed class AgentSettings
{
    public string PrinterName { get; set; } = "";
    public int Port { get; set; } = 9111;

    /// <summary>
    /// Host donde escucha el agente. Default 127.0.0.1 (solo esta PC).
    /// Usar "+" para escuchar en todas las interfaces de red (necesita netsh).
    /// </summary>
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>El puerto abierto a los celulares y otras PC, o null si solo imprime esta.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int? PuertoEnRed => string.IsNullOrWhiteSpace(Host) || Host.Trim() is "127.0.0.1" or "localhost" ? null : Port;

    /// <summary>Tokens de caja permitidos (cifrados). Puede haber varios.</summary>
    public List<string> TokensProtectedBase64 { get; set; } = new();

    /// <summary>
    /// Compatibilidad con config.json antiguo que tenía un solo token.
    /// Al deserializar se migra automáticamente a <see cref="TokensProtectedBase64"/>.
    /// </summary>
    [JsonPropertyName("tokenProtectedBase64")]
    public string? LegacyTokenProtectedBase64
    {
        get => null;
        set
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!TokensProtectedBase64.Contains(value))
                TokensProtectedBase64.Insert(0, value);
        }
    }

    /// <summary>
    /// Otras impresoras de esta PC que el POS puede elegir al imprimir, además
    /// de <see cref="PrinterName"/> (la principal). Vacía = solo la principal,
    /// y el POS no muestra selector.
    /// </summary>
    public List<string> ImpresorasExtra { get; set; } = new();

    /// <summary>
    /// Nombre, impresora y demás datos de cada caja permitida. El token sigue en
    /// <see cref="TokensProtectedBase64"/> (así un agente anterior lee este mismo
    /// archivo sin perder nada); aquí solo va su huella.
    /// </summary>
    public List<CajaPermitida> Cajas { get; set; } = new();

    /// <summary>
    /// true: sin cajas en la lista no imprime ninguna (pregunta). Se activa al
    /// configurar una PC nueva; en las de antes sigue en false: aceptan todas.
    /// </summary>
    public bool SoloCajasPermitidas { get; set; } = false;

    /// <summary>Columnas de cada impresora. La que no está usa el ancho general.</summary>
    public Dictionary<string, int> ColumnasPorImpresora { get; set; } = new();

    /// <summary>Nombre visible de la caja (referencial, sale en /status).</summary>
    public string CajaNombre { get; set; } = "";

    // Anchos de columna del ticket. Total = ColName + ColQty + ColPu + ColSub.
    // 80mm típico = 48 cols (26+5+8+9). 58mm típico = 32 cols (14+4+6+8).
    public int ColName { get; set; } = 26;
    public int ColQty  { get; set; } = 5;
    public int ColPu   { get; set; } = 8;
    public int ColSub  { get; set; } = 9;

    /// <summary>Abrir gaveta en cada impresión aunque el POS no lo pida.</summary>
    public bool AbrirCajonSiempre { get; set; } = false;

    /// <summary>No abrir la gaveta nunca, aunque el POS lo pida (cobro en efectivo).</summary>
    public bool AbrirCajonNunca { get; set; } = false;

    /// <summary>Instalar solo las versiones nuevas cuando nadie está imprimiendo.</summary>
    public bool ActualizarSolo { get; set; } = true;

    /// <summary>
    /// URL base del servidor del POS (se auto-descubre desde los tickets que llegan).
    /// El agente le pide aqui /agent/version.json para las actualizaciones.
    /// </summary>
    public string UpdateBaseUrl { get; set; } = "";

    /// <summary>
    /// URL completa del manifiesto version.json para actualizaciones automaticas.
    /// Si se configura, tiene prioridad sobre <see cref="UpdateBaseUrl"/>.
    /// Ejemplo: https://github.com/usuario/repo/releases/latest/download/version.json
    /// </summary>
    public string UpdateManifestUrl { get; set; } = "";


    public int TotalCols => ColName + ColQty + ColPu + ColSub;

    public const int ColumnasMinimas = 28;
    public const int ColumnasMaximas = 80;

    /// <summary>Reparto (producto, cantidad, P.U., importe) de una impresora, o el general.</summary>
    public (int Name, int Qty, int Pu, int Sub) ColumnasDe(string? impresora)
    {
        var propia = ColumnasPorImpresora
            .FirstOrDefault(c => string.Equals(c.Key, impresora?.Trim(), StringComparison.OrdinalIgnoreCase));
        return propia.Key is null ? (ColName, ColQty, ColPu, ColSub) : Repartir(propia.Value);
    }

    /// <summary>
    /// Reparte un ancho total en (producto, cantidad, P.U., importe) usando la
    /// proporción del preset de 80 mm.
    /// </summary>
    public static (int Name, int Qty, int Pu, int Sub) Repartir(int total)
    {
        total = Math.Clamp(total, ColumnasMinimas, ColumnasMaximas);
        var qty = Math.Max(4, (int)Math.Round(total * 5.0 / 48.0));
        var pu  = Math.Max(6, (int)Math.Round(total * 8.0 / 48.0));
        var sub = Math.Max(8, (int)Math.Round(total * 9.0 / 48.0));
        return (Math.Max(10, total - qty - pu - sub), qty, pu, sub);
    }
}

/// <summary>Una caja del POS que esta PC deja imprimir.</summary>
public sealed class CajaPermitida
{
    /// <summary>Huella del token (no permite recuperarlo). Ver SettingsService.HuellaDe.</summary>
    public string Huella { get; set; } = "";
    public string Empresa { get; set; } = "";
    public string Caja { get; set; } = "";
    /// <summary>Impresora propia de la caja. Vacía = la principal.</summary>
    public string Impresora { get; set; } = "";
}
