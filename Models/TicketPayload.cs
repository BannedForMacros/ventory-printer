using System.Text.Json.Serialization;

namespace VentoryPrint.Models;

/// <summary>
/// Contrato del ticket que envía ventoryPOS (resources/js/lib/ticketPrinter.ts).
/// Los nombres JSON deben coincidir 1:1 con TicketPayload de TypeScript.
/// </summary>
public sealed class TicketPayload
{
    [JsonPropertyName("token")]
    public string? Token { get; set; }

    /// <summary>
    /// Impresora elegida por el cajero en el POS. Vacía = la principal. Debe
    /// estar habilitada en esta PC (ver SelectorImpresora).
    /// </summary>
    [JsonPropertyName("impresora")]
    public string? Impresora { get; set; }

    /// <summary>Documento del POS que se imprime (historial / reimprimir).</summary>
    [JsonPropertyName("referencia")]
    public Referencia? Referencia { get; set; }

    /// <summary>De qué empresa y caja es el token (POS dic-2026+).</summary>
    [JsonPropertyName("puntoVenta")]
    public PuntoVenta? PuntoVenta { get; set; }

    /// <summary>Quién imprime (nombre del usuario del POS), para el historial.</summary>
    [JsonPropertyName("usuario")]
    public string? Usuario { get; set; }

    /// <summary>
    /// true: si este mismo documento ya espera en la cola, no se vuelve a
    /// mandar (responde 409 «ya_en_cola») y el POS pregunta. Ver PrintServer.
    /// </summary>
    [JsonPropertyName("evitarDuplicado")]
    public bool EvitarDuplicado { get; set; }

    [JsonPropertyName("negocio")]
    public NegocioInfo? Negocio { get; set; }

    [JsonPropertyName("documento")]
    public DocumentoInfo? Documento { get; set; }

    [JsonPropertyName("cliente")]
    public ClienteInfo? Cliente { get; set; }

    [JsonPropertyName("items")]
    public List<TicketItem> Items { get; set; } = new();

    [JsonPropertyName("totales")]
    public TotalesInfo? Totales { get; set; }

    [JsonPropertyName("pago")]
    public PagoInfo? Pago { get; set; }

    [JsonPropertyName("pie")]
    public string? Pie { get; set; }

    /// <summary>
    /// Ticket por plantilla: si viene, el agente dibuja SOLO estos bloques, en
    /// orden, y no usa negocio/documento/cliente/items/totales/pago/pie/qr. El
    /// POS sigue mandando esos campos para los agentes anteriores a 1.3.0, que
    /// ignoran esta clave e imprimen el diseño de siempre.
    /// </summary>
    [JsonPropertyName("bloques")]
    public List<Bloque>? Bloques { get; set; }

    [JsonPropertyName("qr")]
    public string? Qr { get; set; }

    /// <summary>Logo del negocio como data URI base64 (data:image/png;base64,...). Opcional.</summary>
    [JsonPropertyName("logo")]
    public string? Logo { get; set; }

    /// <summary>
    /// Origen (URL base) del POS que envió el ticket, ej. "https://ventorypos.macsoftperu.com".
    /// El agente lo guarda para saber a qué servidor pedirle actualizaciones.
    /// </summary>
    [JsonPropertyName("origen")]
    public string? Origen { get; set; }

    [JsonPropertyName("abrirCajon")]
    public bool AbrirCajon { get; set; }

    [JsonPropertyName("copias")]
    public int Copias { get; set; } = 1;

    [JsonPropertyName("anchoPapelMm")]
    public int? AnchoPapelMm { get; set; }
}

public sealed class PuntoVenta
{
    [JsonPropertyName("empresa")] public string? Empresa { get; set; }
    [JsonPropertyName("caja")]    public string? Caja { get; set; }
}

public sealed class NegocioInfo
{
    [JsonPropertyName("nombre")]      public string? Nombre { get; set; }
    [JsonPropertyName("ruc")]         public string? Ruc { get; set; }
    [JsonPropertyName("direccion")]   public string? Direccion { get; set; }
    [JsonPropertyName("telefono")]    public string? Telefono { get; set; }
    /// <summary>El POS puede pedir ocultar el RUC del negocio en el ticket.</summary>
    [JsonPropertyName("mostrarRuc")]  public bool MostrarRuc { get; set; } = true;
    /// <summary>El POS puede pedir ocultar el desglose de IGV en el ticket.</summary>
    [JsonPropertyName("mostrarIgv")]  public bool MostrarIgv { get; set; } = false;
    /// <summary>Escala del logo en % (10-200). 100 = ancho máximo del papel.</summary>
    [JsonPropertyName("logoEscala")]  public int LogoEscala { get; set; } = 100;
}

public sealed class DocumentoInfo
{
    [JsonPropertyName("tipo")]     public string? Tipo { get; set; }
    [JsonPropertyName("serie")]    public string? Serie { get; set; }
    [JsonPropertyName("numero")]   public string? Numero { get; set; }
    [JsonPropertyName("fecha")]    public string? Fecha { get; set; }
    [JsonPropertyName("vendedor")] public string? Vendedor { get; set; }
    [JsonPropertyName("caja")]     public string? Caja { get; set; }

    /// <summary>Comprobante electrónico SUNAT (boleta/factura emitida): usa el
    /// diseño de comprobante (cantidad x precio en su línea, Op. Gravada/IGV/Total,
    /// importe en letras). Lo manda el POS; si falta, se infiere del tipo.</summary>
    [JsonPropertyName("electronico")] public bool Electronico { get; set; }

    /// <summary>Líneas adicionales ya formateadas por el POS; se imprimen tal cual
    /// al final de la sección. Permite agregar datos sin recompilar el agente.</summary>
    [JsonPropertyName("extra")]    public List<string>? Extra { get; set; }
}

public sealed class ClienteInfo
{
    [JsonPropertyName("nombre")]    public string? Nombre { get; set; }
    [JsonPropertyName("doc")]       public string? Doc { get; set; }
    [JsonPropertyName("direccion")] public string? Direccion { get; set; }
    [JsonPropertyName("telefono")]  public string? Telefono { get; set; }

    /// <summary>Líneas adicionales ya formateadas por el POS; se imprimen tal cual
    /// al final de la sección. Permite agregar datos sin recompilar el agente.</summary>
    [JsonPropertyName("extra")]     public List<string>? Extra { get; set; }
}

public sealed class TicketItem
{
    [JsonPropertyName("cant")]    public decimal Cant { get; set; }
    [JsonPropertyName("desc")]    public string Desc { get; set; } = "";
    [JsonPropertyName("precio")]  public decimal Precio { get; set; }
    [JsonPropertyName("importe")] public decimal Importe { get; set; }
    [JsonPropertyName("unidad")]  public string? Unidad { get; set; }
}

public sealed class TotalesInfo
{
    [JsonPropertyName("subtotal")]  public decimal? Subtotal { get; set; }
    [JsonPropertyName("igv")]       public decimal? Igv { get; set; }
    [JsonPropertyName("descuento")] public decimal? Descuento { get; set; }
    [JsonPropertyName("total")]     public decimal Total { get; set; }
    [JsonPropertyName("moneda")]    public string? Moneda { get; set; }

    // Desglose SUNAT; solo viaja con comprobante electrónico (POS 2026-09-27+).
    [JsonPropertyName("gravada")]   public decimal? Gravada { get; set; }
    [JsonPropertyName("exonerada")] public decimal? Exonerada { get; set; }
    [JsonPropertyName("inafecta")]  public decimal? Inafecta { get; set; }
    /// <summary>Tasa de IGV en % (18). Para rotular "IGV (18%)".</summary>
    [JsonPropertyName("igvTasa")]   public decimal? IgvTasa { get; set; }
    /// <summary>"SON: DOS MIL NOVECIENTOS CON 00/100 SOLES".</summary>
    [JsonPropertyName("enLetras")]  public string? EnLetras { get; set; }
}

public sealed class PagoInfo
{
    [JsonPropertyName("metodo")]   public string? Metodo { get; set; }
    [JsonPropertyName("recibido")] public decimal? Recibido { get; set; }
    [JsonPropertyName("vuelto")]   public decimal? Vuelto { get; set; }
}
