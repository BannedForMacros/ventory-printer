using System.IO;

namespace VentoryPrint.Services;

/// <summary>
/// Reemplaza el programa por la versión nueva y comprueba que abra. Si no abre,
/// vuelve a poner la anterior: una actualización mala no debe dejar a una caja
/// sin imprimir. Lo ejecuta la copia nueva, desde la carpeta temporal.
/// </summary>
public sealed class AplicadorActualizacion
{
    private readonly RegistroActualizaciones _registro;
    private readonly Func<string, IProgramaAbierto?> _abrir;
    private readonly TimeSpan _esperaArranque;
    private readonly TimeSpan _pausa;

    /// <summary>El programa que se acaba de abrir (para cerrarlo si no responde).</summary>
    public interface IProgramaAbierto
    {
        void Cerrar();
    }

    /// <param name="abrir">Abre el exe indicado;</param>
    public AplicadorActualizacion(RegistroActualizaciones registro, Func<string, IProgramaAbierto?> abrir,
        TimeSpan? esperaArranque = null, TimeSpan? pausa = null)
    {
        _registro = registro;
        _abrir = abrir;
        _esperaArranque = esperaArranque ?? TimeSpan.FromSeconds(90);
        _pausa = pausa ?? TimeSpan.FromMilliseconds(500);
    }

    public static string RutaAnterior(string destino) => Path.Combine(
        Path.GetDirectoryName(destino) ?? "", Path.GetFileNameWithoutExtension(destino) + ".anterior.exe");

    /// <summary>true si quedó la versión nueva funcionando.</summary>
    public bool Aplicar(string nuevo, string destino, string version)
    {
        var anterior = RutaAnterior(destino);

        // Sin copia para volver atrás no se toca nada.
        if (!Copiar(destino, anterior) || !Copiar(nuevo, destino))
        {
            // El destino pudo quedar a medio escribir: se repone antes de abrirlo.
            if (File.Exists(anterior) && !MismoContenido(anterior, destino)) Copiar(anterior, destino);
            _registro.Cambiar(d => d.Aviso = "No se pudo actualizar VentoryPrint: Windows no dejó reemplazar el programa. Sigue la versión de antes.");
            _abrir(destino);
            return false;
        }

        _registro.Cambiar(d => d.Arranco = "");
        IProgramaAbierto? programa = null;
        try { programa = _abrir(destino); } catch { /* no abrió: se deshace abajo */ }

        if (programa is not null && EsperarArranque(version))
        {
            _registro.Cambiar(d => d.Aviso = $"VentoryPrint se actualizó a la versión {version}.");
            return true;
        }

        try { programa?.Cerrar(); } catch { /* ya estaba cerrado */ }
        Copiar(anterior, destino);
        _registro.Cambiar(d =>
        {
            if (!d.Fallidas.Contains(version)) d.Fallidas.Add(version);
            d.Aviso = $"La versión {version} no arrancó en esta PC y se volvió a la anterior. Puedes seguir imprimiendo.";
        });
        _abrir(destino);
        return false;
    }

    private bool EsperarArranque(string version)
    {
        var limite = DateTime.UtcNow + _esperaArranque;
        while (DateTime.UtcNow < limite)
        {
            if (_registro.Leer().Arranco == version) return true;
            Thread.Sleep(_pausa);
        }
        return false;
    }

    /// <summary>Reintenta: Windows o el antivirus pueden tardar en soltar el archivo.</summary>
    private bool Copiar(string origen, string destino)
    {
        for (var i = 0; i < 20; i++)
        {
            try { File.Copy(origen, destino, overwrite: true); return true; }
            catch (IOException) { Thread.Sleep(_pausa); }
            catch (UnauthorizedAccessException) { Thread.Sleep(_pausa); }
        }
        return false;
    }

    private static bool MismoContenido(string a, string b)
    {
        try { return File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)); }
        catch { return false; }
    }
}
