namespace VentoryPrint.Services;

/// <summary>Cuándo fue la última impresión: la actualización automática espera a que no se use.</summary>
public sealed class ActividadAgente
{
    private long _ultima = DateTime.UtcNow.Ticks;

    public DateTime UltimaUtc => new(Interlocked.Read(ref _ultima), DateTimeKind.Utc);
    public void Marcar() => Interlocked.Exchange(ref _ultima, DateTime.UtcNow.Ticks);
}
