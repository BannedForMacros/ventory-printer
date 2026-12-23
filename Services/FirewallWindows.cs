using System.Runtime.Versioning;
using System.Security.Principal;

namespace VentoryPrint.Services;

/// <summary>Si el Firewall de Windows deja entrar a los celulares y tablets de la red.</summary>
public enum PermisoFirewall { Abierto, Falta, NoSeSabe }

/// <summary>
/// La regla que deja entrar a los equipos de la misma red.
///
/// El agente escucha por HTTP.sys, o sea por Windows mismo y no por este .exe. Por
/// eso Windows nunca pregunta «¿permitir esta app?» y una regla por programa no
/// serviría: tiene que ser por puerto. Vale también en redes «públicas», porque así
/// marca Windows 11 casi todo wifi nuevo, pero solo para la subred local.
/// </summary>
[SupportedOSPlatform("windows")]
public static class FirewallWindows
{
    public const string Regla = "VentoryPrint (red local)";
    private const int Tcp = 6, Entrada = 1, Permitir = 1, TodosLosPerfiles = 0x7FFFFFFF;

    public static bool EsAdministrador()
    {
        using var yo = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(yo).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>No necesita administrador. NoSeSabe: el servicio está apagado o lo maneja un antivirus.</summary>
    public static PermisoFirewall Estado(int puerto)
    {
        try
        {
            dynamic politica = Crear("HNetCfg.FwPolicy2");
            int perfiles = politica.CurrentProfileTypes;
            dynamic? r = Buscar((object)politica);
            if (r is not null && (bool)r.Enabled && (int)r.Action == Permitir && (int)r.Direction == Entrada
                && (string)r.LocalPorts == puerto.ToString() && ((int)r.Profiles & perfiles) == perfiles)
                return PermisoFirewall.Abierto;
            return ApagadoEn(politica, perfiles) ? PermisoFirewall.Abierto : PermisoFirewall.Falta;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "No se pudo leer el Firewall de Windows");
            return PermisoFirewall.NoSeSabe;
        }
    }

    /// <summary>
    /// Deja la regla como pide la configuración: con <paramref name="puerto"/>, solo ese;
    /// con null, ninguna. Necesita administrador. Lanza si Windows no lo permite.
    /// </summary>
    public static void Ajustar(int? puerto)
    {
        dynamic politica = Crear("HNetCfg.FwPolicy2");
        // Remove quita una por llamada y puede haber repetidas.
        for (var i = 0; i < 10 && Buscar((object)politica) is not null; i++) politica.Rules.Remove(Regla);
        if (puerto is not { } p) return;

        dynamic r = Crear("HNetCfg.FWRule");
        r.Name = Regla;
        r.Description = "Deja que los celulares y tablets de esta misma red impriman en esta PC. La crea VentoryPrint al encender «Imprimir desde tablets y otras PC».";
        r.Protocol = Tcp; // antes que el puerto: Windows lo exige en este orden
        r.LocalPorts = p.ToString();
        r.RemoteAddresses = "LocalSubnet";
        r.Direction = Entrada;
        r.Action = Permitir;
        r.Profiles = TodosLosPerfiles;
        r.Enabled = true;
        politica.Rules.Add(r);
    }

    private static object Crear(string clase) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(clase, throwOnError: true)!)!;

    private static object? Buscar(object politica)
    {
        try { return ((dynamic)politica).Rules.Item(Regla); }
        catch (FileNotFoundException) { return null; } // así responde Windows cuando no existe
    }

    private static bool ApagadoEn(dynamic politica, int perfiles)
    {
        foreach (var perfil in new[] { 1, 2, 4 }) // dominio, privada, pública
            if ((perfiles & perfil) != 0 && (bool)politica.FirewallEnabled[perfil]) return false;
        return true;
    }
}
