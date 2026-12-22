using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace VentoryPrint.Services;

/// <summary>Cómo se guardan los tokens en disco. Aparte para poder probar sin Windows.</summary>
public interface ICifradoTokens
{
    string Cifrar(string token);
    /// <summary>null si no se puede leer (otro usuario de Windows o archivo dañado).</summary>
    string? Descifrar(string cifrado);
}

/// <summary>DPAPI: solo el usuario de Windows que guardó el token puede leerlo.</summary>
[SupportedOSPlatform("windows")]
public sealed class CifradoWindows : ICifradoTokens
{
    public string Cifrar(string token) => Convert.ToBase64String(
        ProtectedData.Protect(Encoding.UTF8.GetBytes(token), null, DataProtectionScope.CurrentUser));

    public string? Descifrar(string cifrado)
    {
        try
        {
            return Encoding.UTF8.GetString(
                ProtectedData.Unprotect(Convert.FromBase64String(cifrado), null, DataProtectionScope.CurrentUser));
        }
        catch { return null; }
    }
}
