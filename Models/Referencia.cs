using System.Text.Json.Serialization;

namespace VentoryPrint.Models;

/// <summary>Qué documento del POS se imprime (para el historial y reimprimir).</summary>
public sealed class Referencia
{
    /// <summary>venta | cotizacion | anticipo | despacho | cierre_turno …</summary>
    [JsonPropertyName("tipo")] public string? Tipo { get; set; }
    [JsonPropertyName("id")]   public long? Id { get; set; }
}
