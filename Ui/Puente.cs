using System.Runtime.Versioning;
using System.Text.Json;
using VentoryPrint.Models;
using VentoryPrint.Printing;
using VentoryPrint.Services;

namespace VentoryPrint.Ui;

/// <summary>
/// Conecta la ventana (HTML) con el agente. Recibe {id, accion, datos} y
/// responde {id, ok, datos | error}. Cada cambio se guarda en el acto y rige en
/// la siguiente impresión: no hay que detener el agente.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class Puente
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly SettingsService _settings;
    private readonly HistorialImpresion _historial;
    private readonly SolicitudesCaja _solicitudes;
    private readonly Actualizador _actualizador;
    private readonly IAgente _agente;
    private readonly IEntorno _entorno;
    private readonly string _version;

    private (DateTime Hora, (bool Activo, bool ConAdmin) Valor) _inicio = (DateTime.MinValue, default);

    public Puente(SettingsService settings, HistorialImpresion historial, SolicitudesCaja solicitudes,
        Actualizador actualizador, IAgente agente, IEntorno entorno, string version)
    {
        _settings = settings;
        _historial = historial;
        _solicitudes = solicitudes;
        _actualizador = actualizador;
        _agente = agente;
        _entorno = entorno;
        _version = version;
    }

    /// <summary>Un error que se le muestra tal cual a la persona.</summary>
    private sealed class Aviso(string mensaje) : Exception(mensaje);

    public async Task<string> AtenderAsync(string mensaje)
    {
        long id = 0;
        try
        {
            using var doc = JsonDocument.Parse(mensaje);
            id = doc.RootElement.GetProperty("id").GetInt64();
            var accion = doc.RootElement.GetProperty("accion").GetString() ?? "";
            var datos = doc.RootElement.TryGetProperty("datos", out var d) ? d : default;
            var r = await EjecutarAsync(accion, datos);
            return JsonSerializer.Serialize(new { id, ok = true, datos = r }, Json);
        }
        catch (Aviso ex)
        {
            return JsonSerializer.Serialize(new { id, ok = false, error = ex.Message }, Json);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "Falló una acción de la ventana");
            return JsonSerializer.Serialize(new { id, ok = false, error = "No se pudo completar: " + ex.Message }, Json);
        }
    }

    private static string Texto(JsonElement d, string clave) =>
        d.ValueKind == JsonValueKind.Object && d.TryGetProperty(clave, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString()!.Trim() : "";

    private static bool Si(JsonElement d, string clave) =>
        d.ValueKind == JsonValueKind.Object && d.TryGetProperty(clave, out var v) && v.ValueKind == JsonValueKind.True;

    private static int Numero(JsonElement d, string clave) =>
        d.ValueKind == JsonValueKind.Object && d.TryGetProperty(clave, out var v) && v.TryGetInt32(out var n) ? n : 0;

    private async Task<object?> EjecutarAsync(string accion, JsonElement d)
    {
        switch (accion)
        {
            case "estado": return Estado();

            case "agente.iniciar": await _agente.StartAsync(); break;
            case "agente.detener": await _agente.StopAsync(); break;

            case "cajas.permitir":
            {
                var s = _solicitudes.Tomar(Texto(d, "huella")) ?? throw new Aviso("Ese aviso ya no está. Vuelve a imprimir desde el POS.");
                _settings.PermitirCaja(s.Token, s.Empresa, s.Caja);
                break;
            }
            case "cajas.rechazar": _solicitudes.Rechazar(Texto(d, "huella")); break;
            case "cajas.agregar": AgregarTokens(Texto(d, "token")); break;
            case "cajas.quitar": QuitarCaja(Texto(d, "huella")); break;
            case "cajas.impresora": ImpresoraDeCaja(Texto(d, "huella"), Texto(d, "impresora")); break;

            case "impresoras.principal": Principal(Texto(d, "impresora")); break;
            case "impresoras.habilitar": Habilitar(Texto(d, "impresora"), Si(d, "habilitada")); break;
            case "impresoras.columnas": Columnas(Texto(d, "impresora"), Numero(d, "columnas")); break;
            case "impresoras.probar": _entorno.Probar(Instalada(Texto(d, "impresora"))); break;
            case "cola.cancelar": Cancelar(Instalada(Texto(d, "impresora")), Numero(d, "trabajo")); break;
            case "cola.vaciar": CancelarTodo(); break;

            case "ajustes.gaveta": Gaveta(Texto(d, "modo")); break;
            case "ajustes.actualizarSolo": _settings.Cambiar(s => s.ActualizarSolo = Si(d, "activo")); break;
            case "ajustes.puerto": await PuertoAsync(Numero(d, "puerto")); break;
            case "ajustes.red": await RedAsync(Si(d, "activo")); break;
            case "ajustes.inicio":
                if (Si(d, "activo")) _entorno.ActivarInicio(); else _entorno.DesactivarInicio();
                _inicio = default;
                break;

            case "actualizacion.buscar": await _actualizador.BuscarAsync(); break;
            case "actualizacion.instalar": await _actualizador.InstalarAhoraAsync(); break;
            case "registros.abrir": _entorno.AbrirRegistros(); break;

            default: throw new Aviso("Acción desconocida.");
        }
        return Estado();
    }

    // ── Cajas ───────────────────────────────────────────────────────────────

    private void AgregarTokens(string texto)
    {
        var tokens = texto.Split(new[] { ',', ';', ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Distinct().ToList();
        if (tokens.Count == 0) throw new Aviso("Pega el token de la caja (POS → Configuración → Cajas).");
        if (tokens.Any(t => t.Length is < 16 or > 100 || !t.All(char.IsLetterOrDigit)))
            throw new Aviso("Ese token no parece válido. Cópialo con el botón de copiar en Configuración → Cajas.");
        foreach (var t in tokens) _settings.PermitirCaja(t, null, null);
    }

    private void QuitarCaja(string huella)
    {
        // Sin ninguna caja en la lista el agente acepta todas: quitar la última abriría la impresora a cualquiera.
        if (_settings.CajasPermitidas().Count <= 1)
            throw new Aviso("Es la única caja de esta PC. Agrega otra antes de quitarla.");
        _settings.QuitarCaja(huella);
    }

    private void ImpresoraDeCaja(string huella, string impresora)
    {
        if (_settings.CajasPermitidas().All(c => c.Huella != huella)) throw new Aviso("Esa caja ya no está en esta PC.");
        if (impresora.Length > 0) Habilitar(Instalada(impresora), true);
        _settings.Cambiar(s =>
        {
            var c = s.Cajas.FirstOrDefault(x => x.Huella == huella);
            if (c is null) s.Cajas.Add(c = new CajaPermitida { Huella = huella });
            c.Impresora = impresora;
        });
    }

    // ── Cola ────────────────────────────────────────────────────────────────

    private void Cancelar(string impresora, int trabajo)
    {
        if (!_entorno.Cancelar(impresora, trabajo)) throw new Aviso("Ese ticket ya había salido de la cola.");
        _historial.MarcarCancelado(impresora, trabajo);
    }

    /// <summary>Todo lo que mandó VentoryPrint. No toca documentos de otros programas.</summary>
    private void CancelarTodo()
    {
        foreach (var t in SelectorImpresora.Habilitadas(_settings.Load() ?? new()).SelectMany(ColaDe).Where(t => t.EsDeVentory))
            if (_entorno.Cancelar(t.Impresora, t.Id)) _historial.MarcarCancelado(t.Impresora, t.Id);
    }

    private List<TrabajoEnCola> ColaDe(string impresora)
    {
        try { return _entorno.Cola(impresora); }
        catch { return new(); } // impresora desinstalada o apagada en red
    }

    // ── Impresoras ──────────────────────────────────────────────────────────

    private static bool Igual(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private string Instalada(string nombre) =>
        _entorno.ImpresorasInstaladas().Concat(SelectorImpresora.Habilitadas(_settings.Load() ?? new()))
            .FirstOrDefault(p => Igual(p, nombre)) ?? throw new Aviso("Esa impresora no está instalada en esta PC.");

    private void Principal(string nombre)
    {
        var elegida = Instalada(nombre);
        var primeraVez = !_settings.IsConfigured();
        _settings.Cambiar(s =>
        {
            if (primeraVez)
            {
                // PC nueva: queda lista sin pasar por Ajustes. Las que ya estaban configuradas no cambian.
                s.SoloCajasPermitidas = true;
                if (nombre.Contains("58")) s.ColumnasPorImpresora[elegida] = 32;
            }
            // La que era principal sigue disponible si había más de una.
            if (s.ImpresorasExtra.Count > 0 && s.PrinterName.Length > 0 && !Igual(s.PrinterName, elegida)
                && !s.ImpresorasExtra.Any(p => Igual(p, s.PrinterName))) s.ImpresorasExtra.Add(s.PrinterName);
            s.PrinterName = elegida;
            s.ImpresorasExtra.RemoveAll(p => Igual(p, elegida));
        });
        if (primeraVez && !_entorno.InicioConWindows().Activo)
        {
            _entorno.ActivarInicio();
            _inicio = default;
        }
        if (!_agente.IsRunning) _ = _agente.StartAsync().ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }

    private void Habilitar(string nombre, bool si)
    {
        var elegida = Instalada(nombre);
        _settings.Cambiar(s =>
        {
            if (Igual(s.PrinterName, elegida)) return;
            s.ImpresorasExtra.RemoveAll(p => Igual(p, elegida));
            if (si) s.ImpresorasExtra.Add(elegida);
            else foreach (var c in s.Cajas.Where(c => Igual(c.Impresora, elegida))) c.Impresora = "";
        });
    }

    private void Columnas(string nombre, int columnas)
    {
        if (columnas is < AgentSettings.ColumnasMinimas or > AgentSettings.ColumnasMaximas)
            throw new Aviso($"El ancho va de {AgentSettings.ColumnasMinimas} a {AgentSettings.ColumnasMaximas} columnas.");
        var elegida = Instalada(nombre);
        _settings.Cambiar(s =>
        {
            foreach (var k in s.ColumnasPorImpresora.Keys.Where(k => Igual(k, elegida)).ToList()) s.ColumnasPorImpresora.Remove(k);
            s.ColumnasPorImpresora[elegida] = columnas;
        });
    }

    // ── Ajustes ─────────────────────────────────────────────────────────────

    private void Gaveta(string modo) => _settings.Cambiar(s =>
    {
        if (modo is not ("pos" or "siempre" or "nunca")) throw new Aviso("Opción de gaveta desconocida.");
        s.AbrirCajonSiempre = modo == "siempre";
        s.AbrirCajonNunca = modo == "nunca";
    });

    private async Task PuertoAsync(int puerto)
    {
        if (puerto is < 1024 or > 65535) throw new Aviso("El puerto va de 1024 a 65535. El normal es 9111.");
        await CambiarYReiniciarAsync(s => s.Port = puerto);
    }

    private async Task RedAsync(bool activo)
    {
        if (!activo) { await CambiarYReiniciarAsync(s => s.Host = "127.0.0.1"); return; }

        var antes = _settings.Load()?.Host ?? "127.0.0.1";
        _settings.Cambiar(s => s.Host = "+");
        if (!_entorno.PrepararRed())
        {
            _settings.Cambiar(s => s.Host = antes);
            throw new Aviso("No se activó: Windows necesita tu permiso de administrador.");
        }
        _inicio = default;
        await CambiarYReiniciarAsync(_ => { });
    }

    /// <summary>Puerto y red solo rigen al abrir el servidor. Si con lo nuevo no abre, se vuelve a lo anterior.</summary>
    private async Task CambiarYReiniciarAsync(Action<AgentSettings> cambio)
    {
        var antes = _settings.Load();
        _settings.Cambiar(cambio);
        if (!_agente.IsRunning) return;
        await _agente.StopAsync();
        try { await _agente.StartAsync(); }
        catch (Exception ex)
        {
            if (antes is not null) _settings.Cambiar(s => { s.Host = antes.Host; s.Port = antes.Port; });
            await _agente.StartAsync();
            throw new Aviso("No se pudo usar ese ajuste y se dejó el anterior. " + ex.Message);
        }
    }

    // ── Lo que pinta la ventana ─────────────────────────────────────────────

    private object Estado()
    {
        var guardada = _settings.Load();
        var s = guardada ?? new AgentSettings();
        var habilitadas = SelectorImpresora.Habilitadas(s);
        var cajas = _settings.CajasPermitidas(s);
        var instaladas = _entorno.ImpresorasInstaladas();
        // Una habilitada que ya no está instalada se muestra igual: puede estar apagada o en red.
        var nombres = habilitadas.Concat(instaladas).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var estados = habilitadas.ToDictionary(n => n, _entorno.Estado, StringComparer.OrdinalIgnoreCase);
        var cola = habilitadas.ToDictionary(n => n, ColaDe, StringComparer.OrdinalIgnoreCase);

        if (DateTime.UtcNow - _inicio.Hora > TimeSpan.FromMinutes(1)) _inicio = (DateTime.UtcNow, _entorno.InicioConWindows());
        var act = _actualizador.Estado;
        string EstadoDe(RegistroImpresion h) => HistorialImpresion.EstadoDe(h,
            cola.TryGetValue(h.Impresora, out var c) ? c.Select(t => t.Id).ToHashSet() : new HashSet<int>());
        var historial = _historial.Ultimos(HistorialImpresion.Maximo);

        return new
        {
            version = _version,
            configurado = guardada is not null && s.PrinterName.Length > 0,
            agente = new { corriendo = _agente.IsRunning, problema = _agente.Problema },
            aceptaCualquierCaja = _settings.Acceso("") == AccesoCaja.Permitida,
            sinCajas = s.SoloCajasPermitidas && cajas.Count == 0,
            cola = cola.Values.SelectMany(t => t).Where(t => t.EsDeVentory)
                .Select(t => new { t.Id, t.Impresora, documento = t.Documento.Replace("Ventory ", ""), t.Enviado, t.Estado, t.ConProblema }),
            cajasIlegibles = _settings.Acceso("") == AccesoCaja.Ilegible,
            solicitudes = _solicitudes.Pendientes().Select(p => new { p.Huella, p.Empresa, p.Caja, p.Intentos }),
            cajas = cajas.Select(c => new
            {
                c.Huella, c.Empresa, c.Caja, impresora = SelectorImpresora.DeCaja(s, c.Huella) ?? "",
                ultima = historial.FirstOrDefault(h => h.Ok && h.Caja == c.Huella)?.Fecha,
            }),
            impresoras = nombres.Select(n =>
            {
                var esta = habilitadas.Contains(n, StringComparer.OrdinalIgnoreCase);
                var e = esta ? estados[n] : null;
                var (name, qty, pu, sub) = s.ColumnasDe(n);
                return new
                {
                    nombre = n, principal = Igual(n, s.PrinterName), habilitada = esta,
                    lista = e?.Lista ?? true, problemas = e?.Problemas ?? new List<string>(), pendientes = e?.Pendientes ?? 0,
                    columnas = name + qty + pu + sub,
                };
            }),
            historial = historial.Take(30).Select(h => new
            {
                h.Fecha, h.Tipo, h.Documento, h.Impresora, h.Copias, h.Usuario, h.Error, h.Caja,
                estado = EstadoDe(h),
            }),
            hoy = historial.Where(h => h.Ok && h.Fecha.Date == DateTime.Now.Date).Count(h => EstadoDe(h) == "enviado"),
            ajustes = new
            {
                gaveta = s.AbrirCajonNunca ? "nunca" : s.AbrirCajonSiempre ? "siempre" : "pos",
                s.ActualizarSolo, puerto = s.Port, red = s.Host is not ("127.0.0.1" or "localhost"),
                inicio = _inicio.Valor.Activo, inicioAdmin = _inicio.Valor.ConAdmin,
            },
            actualizacion = new { fase = act.Fase.ToString(), act.Version, act.Progreso, act.Mensaje },
        };
    }
}
