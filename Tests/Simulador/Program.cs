using System.Net;
using System.Text;
using VentoryPrint.Models;
using VentoryPrint.Printing;
using VentoryPrint.Services;
using VentoryPrint.Tests;
using VentoryPrint.Ui;

// El agente y la ventana de verdad, con una ticketera de mentira y sin Windows:
//   Tests/simular-en-mac.sh   → ventana en http://127.0.0.1:9112, agente en :9111
// No se publica: es solo para desarrollo.

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var carpeta = Path.Combine(Path.GetTempPath(), "ventoryprint-simulador");
if (args.Contains("--limpio") && Directory.Exists(carpeta)) Directory.Delete(carpeta, true);
Directory.CreateDirectory(carpeta);

var entorno = new EntornoDePrueba();
var trabajo = 0;
RawPrinterHelper.Simulada = (impresora, bytes, documento) =>
{
    File.WriteAllBytes(Path.Combine(carpeta, $"{++trabajo:000}.bin"), bytes);
    Console.WriteLine($"[{impresora}] {documento} · {bytes.Length} bytes");
    // --sin-papel: los tickets se quedan en la cola, para probar cancelar.
    if (args.Contains("--sin-papel")) entorno.EnCola.Add(new(trabajo, impresora, documento, "", DateTime.Now, "Sin papel", true, true));
    return trabajo;
};

var settings = new SettingsService(carpeta, new CifradoDePrueba());
entorno.Instaladas.Clear();
entorno.Instaladas.AddRange(["EPSON TM-T20III Receipt", "XP-58 Almacén", "Microsoft Print to PDF"]);
if (settings.Load() is null && !args.Contains("--sin-configurar"))
{
    settings.Save(new AgentSettings { PrinterName = "EPSON TM-T20III Receipt", ImpresorasExtra = { "XP-58 Almacén" } });
    settings.PermitirCaja("simulador00000000norte1", "Ferretería Norte", "Caja 1");
}

var historial = new HistorialImpresion(Path.Combine(carpeta, "historial.json"));
var solicitudes = new SolicitudesCaja();
var actividad = new ActividadAgente();
AgentRunner.ConfigureLogger();
var agente = new AgentRunner(settings, historial, solicitudes, actividad);
var actualizador = new Actualizador(new UpdateService(settings), settings, actividad, new RegistroActualizaciones(carpeta),
    VentoryPrint.Hosting.PrintServer.Version, t => { Console.WriteLine("Se instalaría " + t); return Task.CompletedTask; });
var puente = new Puente(settings, historial, solicitudes, actualizador, agente, entorno, VentoryPrint.Hosting.PrintServer.Version);
await agente.StartAsync();

// Hace de WebView2: la página pide por fetch en vez de postMessage.
const string Adaptador = """
<script>window.chrome=window.chrome||{};{const o=[];Object.defineProperty(window.chrome,'webview',{value:{addEventListener:(_,f)=>o.push(f),postMessage:m=>fetch('/puente',{method:'POST',body:m}).then(r=>r.text()).then(d=>o.forEach(f=>f({data:d})))}})}</script>
""";
var web = new HttpListener();
web.Prefixes.Add("http://127.0.0.1:9112/");
web.Start();
Console.WriteLine("Ventana: http://127.0.0.1:9112");
while (true)
{
    var ctx = await web.GetContextAsync();
    _ = Task.Run(async () =>
    {
        string cuerpo;
        if (ctx.Request.HttpMethod == "POST")
            cuerpo = await puente.AtenderAsync(await new StreamReader(ctx.Request.InputStream, Encoding.UTF8).ReadToEndAsync());
        else if (ctx.Request.Url!.AbsolutePath == "/marco")
        {
            // La ventana al tamaño con que se abre en Windows (?w=720&h=520 para el mínimo).
            var q = ctx.Request.QueryString;
            cuerpo = $"<body style='margin:20px;background:#888'><iframe src='/' width='{q["w"] ?? "980"}' height='{q["h"] ?? "680"}' style='border:0'></iframe>";
            ctx.Response.ContentType = "text/html; charset=utf-8";
        }
        else
        {
            cuerpo = PaginaVentana.Html().Replace("default-src 'none';", "default-src 'none'; connect-src 'self';").Replace("<title>", Adaptador + "<title>");
            ctx.Response.ContentType = "text/html; charset=utf-8";
        }
        var b = Encoding.UTF8.GetBytes(cuerpo);
        await ctx.Response.OutputStream.WriteAsync(b);
        ctx.Response.Close();
    });
}
