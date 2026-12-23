using System.Net;
using System.Net.Sockets;
using VentoryPrint.Printing;
using VentoryPrint.Services;
using VentoryPrint.Ui;

namespace VentoryPrint.Tests;

/// <summary>Cifrado de mentira: no depende del usuario de Windows y permite simular tokens ilegibles.</summary>
internal sealed class CifradoDePrueba : ICifradoTokens
{
    public bool Roto { get; set; }
    public string Cifrar(string token) => "c:" + token;
    public string? Descifrar(string cifrado) => Roto || !cifrado.StartsWith("c:") ? null : cifrado[2..];
}

internal sealed class CarpetaTemporal : IDisposable
{
    public string Ruta { get; } = Directory.CreateTempSubdirectory("vp-").FullName;
    public string Archivo(string nombre) => Path.Combine(Ruta, nombre);
    public void Dispose() => Directory.Delete(Ruta, recursive: true);
}

internal static class Red
{
    public static int PuertoLibre()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }
}

internal sealed class EntornoDePrueba : IEntorno
{
    public List<string> Instaladas { get; } = new() { "Caja", "Almacen", "PDF" };
    public List<string> Probadas { get; } = new();
    public bool DaPermiso { get; set; } = true;
    public bool Inicio { get; set; }

    public List<string> ImpresorasInstaladas() => Instaladas;
    public EstadoImpresora Estado(string impresora) => new(impresora, true, true, new(), 0);
    /// <summary>Lo que «espera» en la cola de Windows simulada.</summary>
    public List<TrabajoEnCola> EnCola { get; } = new();
    public List<TrabajoEnCola> Cola(string impresora) => EnCola.Where(t => t.Impresora == impresora).ToList();
    public bool Cancelar(string impresora, int trabajo) => EnCola.RemoveAll(t => t.Impresora == impresora && t.Id == trabajo) > 0;
    public void Probar(string impresora) => Probadas.Add(impresora);
    public (bool Activo, bool ConAdmin) InicioConWindows() => (Inicio, false);
    public void ActivarInicio() => Inicio = true;
    public void DesactivarInicio() => Inicio = false;
    public bool PrepararRed() => DaPermiso;
    public void AbrirRegistros() { }
}

internal sealed class AgenteDePrueba : IAgente
{
    public bool IsRunning { get; set; } = true;
    public string Problema => "";
    public int Arranques { get; private set; }
    public Exception? FallaUnaVez { get; set; }

    public Task StartAsync()
    {
        if (FallaUnaVez is { } ex) { FallaUnaVez = null; throw ex; }
        IsRunning = true;
        Arranques++;
        return Task.CompletedTask;
    }
    public Task StopAsync() { IsRunning = false; return Task.CompletedTask; }
}
