using System.Net;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VentoryPrint.Models;
using VentoryPrint.Printing;
using VentoryPrint.Services;

namespace VentoryPrint.Hosting;

/// <summary>
/// Servidor HTTP local en 127.0.0.1:{puerto}. El navegador del POS (ventoryPOS)
/// le manda los tickets directamente:
///   GET  /status              → ¿agente vivo? (lo usa agenteActivo() del frontend)
///   POST /print               → imprime el TicketPayload (valida el token de la caja)
///   POST /print-shift-closure → imprime el reporte de cierre de turno
///   GET  /                    → mini página informativa
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class PrintServer : BackgroundService
{
    /// <summary>
    /// Versión del agente, leída del ensamblado (la fuente es &lt;Version&gt; en el
    /// csproj). Antes era una constante escrita a mano que se quedó en "1.2.0"
    /// tras varios releases: el buscador de actualizaciones comparaba contra
    /// ella y ofrecía la misma versión una y otra vez aunque ya estuviera instalada.
    /// </summary>
    public static readonly string Version = LeerVersionDelEnsamblado();

    private static string LeerVersionDelEnsamblado()
    {
        var v = typeof(PrintServer).Assembly.GetName().Version;
        return v is null ? "0.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
    }

    private static readonly JsonSerializerOptions JsonIn = TicketJson.Options;

    private readonly SettingsService _settings;
    private readonly TicketRenderer _ticketRenderer;
    private readonly ShiftClosureRenderer _closureRenderer;
    private readonly HistorialImpresion _historial;
    private readonly SolicitudesCaja _solicitudes;
    private readonly ActividadAgente _actividad;
    private readonly ILogger<PrintServer> _log;
    private HttpListener? _listener;

    public PrintServer(SettingsService settings, TicketRenderer ticketRenderer, ShiftClosureRenderer closureRenderer, HistorialImpresion historial,
        SolicitudesCaja solicitudes, ActividadAgente actividad, ILogger<PrintServer> log)
    {
        _settings = settings;
        _ticketRenderer = ticketRenderer;
        _closureRenderer = closureRenderer;
        _historial = historial;
        _solicitudes = solicitudes;
        _actividad = actividad;
        _log = log;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var s = _settings.Load();
        var port = s?.Port ?? 9111;
        var host = string.IsNullOrWhiteSpace(s?.Host) ? "127.0.0.1" : s.Host.Trim();

        _listener = new HttpListener();

        // Si es localhost, registramos ambas formas por compatibilidad.
        if (host is "127.0.0.1" or "localhost")
        {
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Prefixes.Add($"http://localhost:{port}/");
        }
        else
        {
            _listener.Prefixes.Add($"http://{host}:{port}/");
        }

        try
        {
            _listener.Start();
            _log.LogInformation("VentoryPrint escuchando en http://{Host}:{Port}/", host, port);
        }
        catch (HttpListenerException ex)
        {
            var url = host is "127.0.0.1" or "localhost"
                ? $"http://127.0.0.1:{port}/"
                : $"http://{host}:{port}/";
            var errorCode = (int)ex.ErrorCode;
            var isAccessDenied = errorCode == 5;
            _log.LogError(ex,
                "No se pudo abrir {Url}. Código {ErrorCode}. " +
                (isAccessDenied
                    ? "Falta permiso de URL ACL para este host. " +
                      "Ejecuta UNA vez como administrador: netsh http add urlacl url={Url} user=\"%USERDOMAIN%\\%USERNAME%\""
                    : "¿Otro programa lo está usando, o falta permiso netsh?"),
                url, ex.ErrorCode);
            throw new InvalidOperationException(
                $"No se pudo abrir {url} (código {ex.ErrorCode}). " +
                (isAccessDenied
                    ? "Ejecuta UNA vez como administrador: netsh http add urlacl url=" + url + " user=\"%USERDOMAIN%\\%USERNAME%\""
                    : "¿Otro programa lo está usando, falta permiso netsh, u otro VentoryPrint ya corre en esta PC?"), ex);
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try
            {
                ctx = await _listener.GetContextAsync().WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) { break; }
            catch (HttpListenerException) when (_listener.IsListening)
            {
                // Un navegador que cortó a medias no debe apagar el agente.
                await Task.Delay(100, CancellationToken.None);
                continue;
            }
            catch (HttpListenerException) { break; }
            catch (ObjectDisposedException) { break; }

            _ = Task.Run(() => HandleAsync(ctx), stoppingToken);
        }

        try { _listener.Stop(); _listener.Close(); } catch { /* ignore */ }
        _log.LogInformation("PrintServer detenido.");
    }

    private async Task HandleAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;

        // CORS + Private Network Access: el POS puede estar servido por HTTPS en
        // internet y el fetch va a 127.0.0.1 — Chrome exige estos encabezados.
        res.Headers["Access-Control-Allow-Origin"] = "*";
        res.Headers["Access-Control-Allow-Methods"] = "GET, POST, OPTIONS";
        res.Headers["Access-Control-Allow-Headers"] = "Content-Type, X-Requested-With, X-Ventory-Token";
        res.Headers["Access-Control-Allow-Private-Network"] = "true";

        try
        {
            if (req.HttpMethod == "OPTIONS")
            {
                await WriteJsonAsync(res, 200, "{\"ok\":true}");
                return;
            }

            var path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/');
            if (path.Length == 0) path = "/";

            switch (path)
            {
                case "/status" when req.HttpMethod == "GET":
                    await HandleStatusAsync(res);
                    return;

                case "/print" when req.HttpMethod == "POST":
                    await HandlePrintAsync(req, res);
                    return;

                case "/print-shift-closure" when req.HttpMethod == "POST":
                    await HandleShiftClosureAsync(req, res);
                    return;

                // Panel de impresión del POS (1.5.0): estado, cola de Windows,
                // cancelar pendientes e historial de esta PC.
                case "/impresoras" or "/cola" or "/historial" or "/cola/cancelar" or "/cola/cancelar-todo":
                    if (_settings.Acceso(req.Headers["X-Ventory-Token"] ?? req.QueryString["token"]) != AccesoCaja.Permitida)
                    {
                        await WriteJsonAsync(res, 403, "{\"ok\":false,\"error\":\"Token invalido para esta PC.\"}");
                        return;
                    }
                    await HandlePanelAsync(path, req, res);
                    return;

                case "/" when req.HttpMethod == "GET":
                    await WriteHtmlAsync(res, BuildInfoPage());
                    return;

                default:
                    await WriteJsonAsync(res, 404, "{\"ok\":false,\"error\":\"Ruta no valida\"}");
                    return;
            }
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "Error procesando request HTTP local");
            try { res.Abort(); } catch { /* ignore */ }
        }
    }

    /// <summary>
    /// Guarda la URL base del POS que nos manda tickets, para pedirle actualizaciones.
    /// Solo escribe si cambió, así no toca el disco en cada impresión.
    /// </summary>
    private void RememberOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return;
        origin = origin.Trim().TrimEnd('/');
        if (!SolicitudesCaja.OrigenDelPos(origin)) return;

        try
        {
            var s = _settings.Load();
            if (s is null || string.Equals(s.UpdateBaseUrl, origin, StringComparison.OrdinalIgnoreCase)) return;
            _settings.Cambiar(c => c.UpdateBaseUrl = origin);
            _log.LogInformation("Origen del POS aprendido para actualizaciones: {Origin}", origin);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "No se pudo guardar el origen del POS");
        }
    }

    /// <summary>
    /// ¿Esta caja puede imprimir aquí? Si no, responde al POS, lo anota en el
    /// historial de esta PC y, si es una caja nueva del POS, deja el aviso para permitirla.
    /// </summary>
    private async Task<bool> CajaPermitidaAsync(HttpListenerRequest req, HttpListenerResponse res, string tipo, string documento,
        string? token, string? usuario, PuntoVenta? pv, NegocioInfo? negocio, string? cajaImpresa)
    {
        // Un POS anterior no manda puntoVenta: el nombre sale de la cabecera del ticket.
        var empresa = pv?.Empresa ?? negocio?.Nombre;
        var caja = pv?.Caja ?? cajaImpresa;

        var acceso = _settings.Acceso(token);
        if (acceso == AccesoCaja.Permitida)
        {
            try { _settings.AprenderCaja(token, empresa, caja); }
            catch (Exception ex) { _log.LogWarning(ex, "No se pudo guardar el nombre de la caja"); }
            return true;
        }

        var preguntando = acceso == AccesoCaja.NoPermitida && _solicitudes.Registrar(req.Headers["Origin"], token, empresa, caja);
        var error = acceso == AccesoCaja.Ilegible
            ? "VentoryPrint no puede leer las cajas guardadas en esta PC. Abre VentoryPrint y vuelve a agregarlas."
            : "Token invalido: esta caja no está permitida en esta PC.";
        _log.LogWarning("{Tipo} rechazado: {Empresa} · {Caja}: {Error}", tipo, SettingsService.Limpiar(empresa), SettingsService.Limpiar(caja), error);
        // Lo que mande otra página web no ensucia el historial de esta PC.
        if (SolicitudesCaja.OrigenDelPos(req.Headers["Origin"])) Anotar(new RegistroImpresion
        {
            Tipo = tipo, Documento = documento, Usuario = usuario, Error = string.Join(" · ", new[] { "Caja no permitida en esta PC", SettingsService.Limpiar(empresa), SettingsService.Limpiar(caja) }
                .Where(t => t.Length > 0)),
            Caja = SettingsService.HuellaDe(token ?? ""),
        });

        await WriteJsonAsync(res, 403, JsonSerializer.Serialize(new
        {
            ok = false,
            codigo = acceso == AccesoCaja.Ilegible ? "cajas_ilegibles" : preguntando ? "pide_permiso" : "caja_no_permitida",
            error,
        }));
        return false;
    }

    private void Anotar(RegistroImpresion registro)
    {
        try { _historial.Registrar(registro); }
        catch (Exception ex) { _log.LogWarning(ex, "No se pudo guardar el historial de impresión"); }
    }

    private async Task HandleStatusAsync(HttpListenerResponse res)
    {
        var s = _settings.Load();
        var tokens = _settings.GetTokensPlain(s);
        var body = JsonSerializer.Serialize(new
        {
            ok = true,
            app = "VentoryPrint",
            version = Version,
            impresora = s?.PrinterName ?? "",
            // Impresoras que el POS puede elegir al imprimir (la principal primero).
            impresoras = s is null ? new List<string>() : SelectorImpresora.Habilitadas(s),
            caja = s?.CajaNombre ?? "",
            requiereToken = tokens.Count > 0,
            tokensConfigurados = tokens.Count,
            // Cajas con impresora propia (por huella del token): el POS no pregunta en cuál imprimir.
            impresoraPorCaja = s is null ? new Dictionary<string, string>() : s.Cajas
                .Select(c => (c.Huella, Impresora: SelectorImpresora.DeCaja(s, c.Huella)))
                .Where(c => c.Impresora is not null).DistinctBy(c => c.Huella)
                .ToDictionary(c => c.Huella, c => c.Impresora!),
            // Ticket por plantilla: qué versión del contrato y qué bloques entiende este agente.
            bloques = BloqueRenderer.Version,
            tiposBloque = BloqueRenderer.Tipos,
            // Panel de impresión: cola, cancelar e historial (1.5.0+).
            panel = 1,
        });
        await WriteJsonAsync(res, 200, body);
    }

    private async Task HandlePrintAsync(HttpListenerRequest req, HttpListenerResponse res)
    {
        var s = _settings.Load();
        if (s is null || string.IsNullOrWhiteSpace(s.PrinterName))
        {
            await WriteJsonAsync(res, 409, "{\"ok\":false,\"error\":\"El agente no tiene impresora configurada. Abre VentoryPrint y configura.\"}");
            return;
        }

        TicketPayload? ticket;
        try
        {
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            var json = await reader.ReadToEndAsync();
            ticket = JsonSerializer.Deserialize<TicketPayload>(json, JsonIn);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "JSON de ticket inválido");
            await WriteJsonAsync(res, 400, "{\"ok\":false,\"error\":\"JSON invalido\"}");
            return;
        }

        if (ticket is null || (ticket.Items.Count == 0 && ticket.Bloques is not { Count: > 0 }))
        {
            await WriteJsonAsync(res, 400, "{\"ok\":false,\"error\":\"Ticket vacio\"}");
            return;
        }

        _actividad.Marcar();
        var numero = ticket.Documento?.Numero ?? "s/n";
        if (!await CajaPermitidaAsync(req, res, "ticket", numero, ticket.Token, ticket.Usuario, ticket.PuntoVenta,
                ticket.Negocio, ticket.Documento?.Caja)) return;
        RememberOrigin(ticket.Origen);

        var huella = SettingsService.HuellaDe(ticket.Token ?? "");
        var impresora = SelectorImpresora.Elegir(s, ticket.Impresora, out var errorImpresora, huella);
        if (impresora is null)
        {
            await WriteJsonAsync(res, 409, JsonSerializer.Serialize(new { ok = false, error = errorImpresora }));
            return;
        }

        await ImprimirAsync(res, "ticket", numero, $"Ventory {numero}", impresora, Math.Clamp(ticket.Copias, 1, 5),
            ticket.EvitarDuplicado, ticket.Usuario, ticket.Referencia, huella,
            primera => _ticketRenderer.Render(ticket, impresora, primera));
    }

    private async Task HandleShiftClosureAsync(HttpListenerRequest req, HttpListenerResponse res)
    {
        var s = _settings.Load();
        if (s is null || string.IsNullOrWhiteSpace(s.PrinterName))
        {
            await WriteJsonAsync(res, 409, "{\"ok\":false,\"error\":\"El agente no tiene impresora configurada. Abre VentoryPrint y configura.\"}");
            return;
        }

        ShiftClosurePayload? closure;
        try
        {
            using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
            var json = await reader.ReadToEndAsync();
            closure = JsonSerializer.Deserialize<ShiftClosurePayload>(json, JsonIn);
        }
        catch (Exception ex)
        {
            _log.LogWarning(ex, "JSON de cierre de turno inválido");
            await WriteJsonAsync(res, 400, "{\"ok\":false,\"error\":\"JSON invalido\"}");
            return;
        }

        if (closure is null || closure.Turno is null)
        {
            await WriteJsonAsync(res, 400, "{\"ok\":false,\"error\":\"Cierre de turno vacio\"}");
            return;
        }

        _actividad.Marcar();
        var turnoId = closure.Turno.Id ?? closure.Turno.Nombre ?? "s/n";
        if (!await CajaPermitidaAsync(req, res, "cierre_turno", $"Cierre de turno {turnoId}", closure.Token, closure.Usuario,
                closure.PuntoVenta, closure.Negocio, closure.Turno.Caja)) return;
        RememberOrigin(closure.Origen);

        var huella = SettingsService.HuellaDe(closure.Token ?? "");
        var impresora = SelectorImpresora.Elegir(s, closure.Impresora, out var errorImpresora, huella);
        if (impresora is null)
        {
            await WriteJsonAsync(res, 409, JsonSerializer.Serialize(new { ok = false, error = errorImpresora }));
            return;
        }

        await ImprimirAsync(res, "cierre_turno", $"Cierre de turno {turnoId}", $"Ventory Cierre {turnoId}", impresora,
            Math.Clamp(closure.Copias, 1, 5), closure.EvitarDuplicado, closure.Usuario, closure.Referencia, huella,
            _ => _closureRenderer.Render(closure, impresora));
    }

    /// <summary>
    /// Imprime, anota en el historial de esta PC y responde los números de
    /// trabajo de Windows (el POS los guarda en su historial del servidor).
    /// Con evitarDuplicado: si el mismo documento ya espera en la cola, no se
    /// manda otra vez (409 ya_en_cola) — el cajero que apretó 100 veces.
    /// </summary>
    private async Task ImprimirAsync(HttpListenerResponse res, string tipo, string documento, string nombreEnCola,
        string impresora, int copias, bool evitarDuplicado, string? usuario, Referencia? referencia, string huellaCaja, Func<bool, byte[]> render)
    {
        if (evitarDuplicado)
        {
            int enCola;
            try { enCola = ColaWindows.Trabajos(impresora).Count(t => t.Documento == nombreEnCola); }
            catch { enCola = 0; } // si no se puede leer la cola, se imprime como siempre
            if (enCola > 0)
            {
                await WriteJsonAsync(res, 409, JsonSerializer.Serialize(new
                {
                    ok = false, codigo = "ya_en_cola", enCola, impresora,
                    error = $"{documento} ya está esperando en la cola de {impresora} ({enCola} vez/veces).",
                }));
                return;
            }
        }

        var registro = new RegistroImpresion
        {
            Tipo = tipo, Documento = documento, Impresora = impresora, Copias = copias,
            Usuario = usuario, Referencia = referencia, Caja = huellaCaja,
        };
        try
        {
            // Solo la primera copia abre la gaveta.
            var primera = render(true);
            var resto = copias > 1 ? render(false) : primera;
            for (var i = 0; i < copias; i++)
                registro.Trabajos.Add(RawPrinterHelper.SendBytesToPrinter(impresora, i == 0 ? primera : resto, nombreEnCola));
            registro.Ok = true;
            _log.LogInformation("{Documento} enviado a '{Printer}' ({Copias} copia(s), trabajos {Trabajos})",
                documento, impresora, copias, string.Join(",", registro.Trabajos));
        }
        catch (Exception ex)
        {
            registro.Error = ex.Message;
            _log.LogError(ex, "Fallo al imprimir {Documento}", documento);
        }

        Anotar(registro);

        if (registro.Ok)
            await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new
            {
                ok = true, impresora, trabajos = registro.Trabajos, historialId = registro.Id,
            }));
        else
            await WriteJsonAsync(res, 500, JsonSerializer.Serialize(new
            {
                ok = false, impresora, historialId = registro.Id, error = "Error al imprimir: " + registro.Error,
            }));
    }

    private async Task HandlePanelAsync(string path, HttpListenerRequest req, HttpListenerResponse res)
    {
        var s = _settings.Load() ?? new AgentSettings();
        var habilitadas = SelectorImpresora.Habilitadas(s);

        switch (path)
        {
            case "/impresoras" when req.HttpMethod == "GET":
                await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new
                {
                    ok = true,
                    impresoras = habilitadas.Select((n, i) =>
                    {
                        var e = ColaWindows.Estado(n);
                        return new { nombre = n, principal = i == 0, existe = e.Existe, lista = e.Lista, problemas = e.Problemas, pendientes = e.Pendientes };
                    }),
                }));
                return;

            case "/cola" when req.HttpMethod == "GET":
            {
                var trabajos = new List<object>();
                foreach (var n in habilitadas)
                {
                    try
                    {
                        trabajos.AddRange(ColaWindows.Trabajos(n).Select(t => (object)new
                        {
                            id = t.Id, impresora = t.Impresora, documento = t.Documento, usuario = t.Usuario,
                            enviado = t.Enviado, estado = t.Estado, conProblema = t.ConProblema, esDeVentory = t.EsDeVentory,
                        }));
                    }
                    catch { /* impresora no instalada: sale en /impresoras */ }
                }
                await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new { ok = true, trabajos }));
                return;
            }

            case "/historial" when req.HttpMethod == "GET":
            {
                var n = int.TryParse(req.QueryString["n"], out var x) ? x : 200;
                var enCola = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                foreach (var imp in habilitadas)
                {
                    try { enCola[imp] = ColaWindows.Trabajos(imp).Select(t => t.Id).ToHashSet(); }
                    catch { enCola[imp] = new(); }
                }
                var registros = _historial.Ultimos(n).Select(r => new
                {
                    r.Id, r.Fecha, r.Tipo, r.Documento, r.Impresora, r.Copias, r.Trabajos, r.Error, r.Usuario, r.Referencia,
                    estado = HistorialImpresion.EstadoDe(r, enCola.TryGetValue(r.Impresora, out var c) ? c : new HashSet<int>()),
                });
                await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new { ok = true, registros },
                    new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
                return;
            }

            case "/cola/cancelar" or "/cola/cancelar-todo" when req.HttpMethod == "POST":
            {
                PedidoCancelar? pedido;
                try
                {
                    using var reader = new StreamReader(req.InputStream, req.ContentEncoding);
                    pedido = JsonSerializer.Deserialize<PedidoCancelar>(await reader.ReadToEndAsync(), JsonIn);
                }
                catch { pedido = null; }

                var impresora = habilitadas.FirstOrDefault(h => string.Equals(h, pedido?.Impresora?.Trim(), StringComparison.OrdinalIgnoreCase));
                if (impresora is null)
                {
                    await WriteJsonAsync(res, 400, "{\"ok\":false,\"error\":\"Esa impresora no está habilitada en esta PC.\"}");
                    return;
                }

                try
                {
                    var ids = path == "/cola/cancelar-todo"
                        // Solo lo que mandó VentoryPrint: no se tocan documentos de otros programas.
                        ? ColaWindows.Trabajos(impresora).Where(t => t.EsDeVentory).Select(t => t.Id).ToList()
                        : pedido!.Trabajo is int uno ? new List<int> { uno } : new List<int>();
                    var cancelados = 0;
                    foreach (var id in ids)
                    {
                        if (!ColaWindows.Cancelar(impresora, id)) continue;
                        cancelados++;
                        try { _historial.MarcarCancelado(impresora, id); } catch { /* el historial no frena la cancelación */ }
                    }
                    _log.LogInformation("Cancelados {N} trabajo(s) de '{Printer}' desde el panel", cancelados, impresora);
                    await WriteJsonAsync(res, 200, JsonSerializer.Serialize(new { ok = true, cancelados }));
                }
                catch (Exception ex)
                {
                    await WriteJsonAsync(res, 500, JsonSerializer.Serialize(new { ok = false, error = ex.Message }));
                }
                return;
            }

            default:
                await WriteJsonAsync(res, 404, "{\"ok\":false,\"error\":\"Ruta no valida\"}");
                return;
        }
    }

    private sealed class PedidoCancelar
    {
        [System.Text.Json.Serialization.JsonPropertyName("impresora")] public string? Impresora { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("trabajo")]   public int? Trabajo { get; set; }
    }

    private string BuildInfoPage()
    {
        var s = _settings.Load();
        var tokens = _settings.GetTokensPlain(s);
        var tokenText = tokens.Count == 0
            ? "SIN TOKENS (acepta cualquier ticket)"
            : $"{tokens.Count} token(s) configurado(s)";
        return $$"""
            <!doctype html><html lang="es"><head><meta charset="utf-8">
            <title>VentoryPrint</title>
            <style>
              body{font-family:Segoe UI,Arial,sans-serif;background:#0f172a;color:#e2e8f0;display:grid;place-items:center;min-height:100vh;margin:0}
              .card{background:#1e293b;border-radius:12px;padding:32px 40px;max-width:460px;box-shadow:0 10px 30px rgba(0,0,0,.4)}
              h1{margin:0 0 4px;font-size:22px;color:#38bdf8}
              .ok{color:#4ade80}.warn{color:#fbbf24}
              td{padding:4px 12px 4px 0;color:#94a3b8}td+td{color:#e2e8f0}
              p{color:#64748b;font-size:13px}
            </style></head><body><div class="card">
            <h1>VentoryPrint <span class="ok">●</span></h1>
            <p>Agente local de impresión de ventoryPOS — v{{Version}}</p>
            <table>
              <tr><td>Estado</td><td class="ok">En ejecución</td></tr>
              <tr><td>Impresora</td><td>{{WebUtility.HtmlEncode(s?.PrinterName ?? "(sin configurar)")}}</td></tr>
              <tr><td>Otras impresoras</td><td>{{WebUtility.HtmlEncode(s is null || s.ImpresorasExtra.Count == 0 ? "—" : string.Join(", ", s.ImpresorasExtra))}}</td></tr>
              <tr><td>Caja</td><td>{{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(s?.CajaNombre) ? "—" : s!.CajaNombre)}}</td></tr>
              <tr><td>Host</td><td>{{WebUtility.HtmlEncode(string.IsNullOrWhiteSpace(s?.Host) ? "127.0.0.1" : s!.Host)}}:{{s?.Port ?? 9111}}</td></tr>
              <tr><td>Tokens</td><td class="{{(tokens.Count > 0 ? "ok" : "warn")}}">{{tokenText}}</td></tr>
            </table>
            <p>Para cambiar la configuración, abre la aplicación <b>VentoryPrint</b> desde el ícono de la bandeja (junto al reloj).</p>
            </div></body></html>
            """;
    }

    private static async Task WriteJsonAsync(HttpListenerResponse res, int status, string body)
    {
        res.StatusCode = status;
        res.ContentType = "application/json; charset=UTF-8";
        var buf = Encoding.UTF8.GetBytes(body);
        res.ContentLength64 = buf.Length;
        await res.OutputStream.WriteAsync(buf);
        res.OutputStream.Close();
    }

    private static async Task WriteHtmlAsync(HttpListenerResponse res, string html)
    {
        res.StatusCode = 200;
        res.ContentType = "text/html; charset=UTF-8";
        var buf = Encoding.UTF8.GetBytes(html);
        res.ContentLength64 = buf.Length;
        await res.OutputStream.WriteAsync(buf);
        res.OutputStream.Close();
    }
}
