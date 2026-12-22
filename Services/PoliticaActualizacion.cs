using System.Security.Cryptography;
using System.Text;

namespace VentoryPrint.Services;

/// <summary>
/// Cuándo se instala sola una versión nueva. Dos cuidados: no interrumpir a un
/// cajero, y no llevar una versión mala a todas las cajas a la vez.
/// </summary>
public static class PoliticaActualizacion
{
    /// <summary>Sin imprimir durante este rato, se considera que la caja está libre.</summary>
    public static readonly TimeSpan Reposo = TimeSpan.FromMinutes(10);

    /// <summary>Las PC se reparten en estas horas desde que se publica la versión.</summary>
    public const int HorasDeReparto = 24;

    /// <summary>Hora que le toca a esta PC (0 a 23): siempre la misma para la misma versión.</summary>
    public static int TurnoDe(string pc, string version)
    {
        var h = SHA256.HashData(Encoding.UTF8.GetBytes($"{pc.ToUpperInvariant()}|{version}"));
        return (int)(BitConverter.ToUInt32(h, 0) % HorasDeReparto);
    }

    /// <summary>Desde cuándo puede instalarse sola en esta PC.</summary>
    public static DateTime DisponibleDesde(DateTime? publicadoUtc, bool urgente, string pc, string version) =>
        urgente || publicadoUtc is null ? DateTime.MinValue : publicadoUtc.Value.AddHours(TurnoDe(pc, version));

    public static bool PuedeInstalarse(DateTime ahoraUtc, DateTime disponibleDesde, DateTime ultimaImpresionUtc,
        bool ventanaAbierta, bool automatica, bool yaFallo) =>
        automatica && !yaFallo && !ventanaAbierta
        && ahoraUtc >= disponibleDesde
        && ahoraUtc - ultimaImpresionUtc >= Reposo;
}
