using System.IO;
using System.Text.Json;

namespace VentoryPrint.Services;

/// <summary>
/// Memoria entre el programa que se cierra, el que lo reemplaza y el que vuelve
/// a abrir (%APPDATA%\VentoryPrint\actualizacion.json).
/// </summary>
public sealed class RegistroActualizaciones
{
    public sealed class Datos
    {
        /// <summary>Versión que ya arrancó bien en esta PC.</summary>
        public string Arranco { get; set; } = "";
        /// <summary>Versiones que no arrancaron y se deshicieron: no se reintentan solas.</summary>
        public List<string> Fallidas { get; set; } = new();
        /// <summary>Aviso para mostrar una vez al volver a abrir.</summary>
        public string Aviso { get; set; } = "";
    }

    private readonly string _ruta;

    public RegistroActualizaciones(string? carpeta = null) =>
        _ruta = Path.Combine(carpeta ?? CarpetaPorDefecto, "actualizacion.json");

    private static string CarpetaPorDefecto =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VentoryPrint");

    public Datos Leer()
    {
        try { return JsonSerializer.Deserialize<Datos>(File.ReadAllText(_ruta)) ?? new(); }
        catch { return new(); } // primera vez, o archivo dañado: se empieza de nuevo
    }

    public void Cambiar(Action<Datos> cambio)
    {
        try
        {
            var d = Leer();
            cambio(d);
            Directory.CreateDirectory(Path.GetDirectoryName(_ruta)!);
            var tmp = _ruta + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(d));
            File.Move(tmp, _ruta, overwrite: true);
        }
        catch (IOException) { /* sin este registro igual se puede imprimir */ }
        catch (UnauthorizedAccessException) { }
    }

    public bool Fallo(string version) => Leer().Fallidas.Contains(version);
}
