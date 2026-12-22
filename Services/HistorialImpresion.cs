using System.Text.Json;
using System.Text.Json.Serialization;

namespace VentoryPrint.Services;

/// <summary>Una impresión que pidió el POS en esta PC.</summary>
public sealed class RegistroImpresion
{
    [JsonPropertyName("id")]          public string Id { get; set; } = Guid.NewGuid().ToString("N");
    [JsonPropertyName("fecha")]       public DateTime Fecha { get; set; } = DateTime.Now;
    /// <summary>ticket | cierre_turno</summary>
    [JsonPropertyName("tipo")]        public string Tipo { get; set; } = "ticket";
    [JsonPropertyName("documento")]   public string Documento { get; set; } = "";
    [JsonPropertyName("impresora")]   public string Impresora { get; set; } = "";
    [JsonPropertyName("copias")]      public int Copias { get; set; } = 1;
    [JsonPropertyName("trabajos")]    public List<int> Trabajos { get; set; } = new();
    [JsonPropertyName("ok")]          public bool Ok { get; set; }
    [JsonPropertyName("error")]       public string? Error { get; set; }
    [JsonPropertyName("usuario")]     public string? Usuario { get; set; }
    [JsonPropertyName("referencia")]  public Models.Referencia? Referencia { get; set; }
    /// <summary>Huella de la caja que pidió la impresión (1.6.0+).</summary>
    [JsonPropertyName("caja")]        public string? Caja { get; set; }
    /// <summary>Trabajos cancelados desde el panel (se agregan después).</summary>
    [JsonPropertyName("cancelados")]  public List<int> Cancelados { get; set; } = new();
}

/// <summary>
/// Historial de impresiones de ESTA PC (%APPDATA%\VentoryPrint\historial.json):
/// lo que el POS mandó, a qué impresora, con qué número de trabajo de Windows,
/// y si salió con error. Guarda las últimas <see cref="Maximo"/>.
/// El POS además guarda su propio historial en el servidor (de todas las cajas).
/// </summary>
public sealed class HistorialImpresion
{
    public const int Maximo = 1000;

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly object _candado = new();
    private readonly string _ruta;

    public HistorialImpresion(string? ruta = null)
    {
        _ruta = ruta ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VentoryPrint", "historial.json");
    }

    public void Registrar(RegistroImpresion r)
    {
        lock (_candado)
        {
            var todos = Leer();
            todos.Add(r);
            if (todos.Count > Maximo) todos.RemoveRange(0, todos.Count - Maximo);
            Guardar(todos);
        }
    }

    /// <summary>Anota que un trabajo de Windows se canceló desde el panel.</summary>
    public void MarcarCancelado(string impresora, int jobId)
    {
        lock (_candado)
        {
            var todos = Leer();
            var r = todos.LastOrDefault(x => x.Trabajos.Contains(jobId)
                && string.Equals(x.Impresora, impresora, StringComparison.OrdinalIgnoreCase));
            if (r is null || r.Cancelados.Contains(jobId)) return;
            r.Cancelados.Add(jobId);
            Guardar(todos);
        }
    }

    /// <summary>Los más recientes primero.</summary>
    public List<RegistroImpresion> Ultimos(int cuantos = 200)
    {
        lock (_candado)
        {
            var todos = Leer();
            todos.Reverse();
            return todos.Take(Math.Clamp(cuantos, 1, Maximo)).ToList();
        }
    }

    private List<RegistroImpresion> Leer()
    {
        try
        {
            if (!File.Exists(_ruta)) return new();
            return JsonSerializer.Deserialize<List<RegistroImpresion>>(File.ReadAllText(_ruta), Json) ?? new();
        }
        catch
        {
            // Un historial dañado no debe impedir imprimir: se empieza de nuevo.
            return new();
        }
    }

    private void Guardar(List<RegistroImpresion> todos)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_ruta)!);
        var tmp = _ruta + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(todos, Json));
        File.Move(tmp, _ruta, overwrite: true);
    }

    /// <summary>
    /// Estado de una impresión: error · cancelado · en_cola (algún trabajo sigue
    /// en la cola de Windows) · enviado (ya salió de la cola: impreso).
    /// </summary>
    public static string EstadoDe(RegistroImpresion r, ISet<int> enCola)
    {
        if (!r.Ok) return "error";
        if (r.Trabajos.Count > 0 && r.Trabajos.All(r.Cancelados.Contains)) return "cancelado";
        if (r.Trabajos.Any(t => enCola.Contains(t) && !r.Cancelados.Contains(t))) return "en_cola";
        return "enviado";
    }
}
