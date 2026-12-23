using VentoryPrint.Printing;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

/// <summary>El servidor que recibe los tickets, visto desde la ventana.</summary>
public interface IAgente
{
    bool IsRunning { get; }
    /// <summary>Por qué no está corriendo, o "" si todo va bien.</summary>
    string Problema { get; }
    Task StartAsync();
    Task StopAsync();
}

/// <summary>Lo que la ventana necesita de Windows. Aparte para poder probarla sin Windows.</summary>
public interface IEntorno
{
    List<string> ImpresorasInstaladas();
    EstadoImpresora Estado(string impresora);
    /// <summary>Lo que espera en la cola de Windows, de cualquier programa.</summary>
    List<TrabajoEnCola> Cola(string impresora);
    /// <summary>false si el trabajo ya había salido.</summary>
    bool Cancelar(string impresora, int trabajo);
    void Probar(string impresora);

    (bool Activo, bool ConAdmin) InicioConWindows();
    void ActivarInicio();
    void DesactivarInicio();
    /// <summary>Pide permiso de administrador para escuchar en toda la red y abrir el Firewall. false = canceló o falló.</summary>
    bool PrepararRed();
    PermisoFirewall Firewall(int puerto);
    /// <summary>Deja el Firewall como pide la configuración, sin preguntar nada: solo si ya se tiene administrador.</summary>
    void AjustarFirewall();
    List<string> Direcciones();
    void AbrirRegistros();
}
