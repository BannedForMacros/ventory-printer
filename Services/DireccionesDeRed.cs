using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace VentoryPrint.Services;

/// <summary>La dirección de esta PC en el wifi o cable del local, para escribirla en el celular si no la encuentra solo.</summary>
public static class DireccionesDeRed
{
    public static List<string> Locales()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up
                    && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Ppp))
                .Select(n => n.GetIPProperties())
                // Con puerta de enlace: descarta las redes virtuales de Windows (Hyper-V, WSL).
                .Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(System.Net.IPAddress.Any)))
                .SelectMany(p => p.UnicastAddresses)
                .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork && EsLocal(a.Address.GetAddressBytes()))
                .Select(a => a.Address.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return new(); }
    }

    internal static bool EsLocal(byte[] b) =>
        b[0] == 10 || (b[0] == 192 && b[1] == 168) || (b[0] == 172 && b[1] is >= 16 and <= 31);
}
