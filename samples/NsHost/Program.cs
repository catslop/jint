// NsHost: runs a script on the netstandard2.1 Jint + Jint.DevTools assets and serves the Chrome DevTools
// Protocol on a fixed port, pumping the engine from this thread (ThreadMode.HostOwned - the shape a Unity
// MonoBehaviour.Update loop has). The script's `tick()` is invoked every 200 ms so a breakpoint inside it
// fires by itself, the way sample.js's setInterval does on node.
//
//   NsHost [scriptPath] [port]      defaults: samples/NsHost/jint-loop.js, 9301
using System.Globalization;
using Jint;
using Jint.DevTools;
using Jint.WebApi;

var scriptPath = args.Length > 0
    ? Path.GetFullPath(args[0])
    : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "samples", "NsHost", "jint-loop.js"));
var port = args.Length > 1 ? int.Parse(args[1], CultureInfo.InvariantCulture) : 9301;
var tickEvery = TimeSpan.FromMilliseconds(200);

if (!File.Exists(scriptPath))
{
    Console.Error.WriteLine($"script not found: {scriptPath}");
    return 2;
}

Console.WriteLine($"runtime: {Environment.Version}");
Console.WriteLine($"Jint: {typeof(Engine).Assembly.FullName} ({typeof(Engine).Assembly.Location})");
Console.WriteLine($"Jint.DevTools: {typeof(DevToolsServer).Assembly.FullName} ({typeof(DevToolsServer).Assembly.Location})");
Console.WriteLine($"Jint target framework: {TargetFrameworkOf(typeof(Engine))}");
Console.WriteLine($"Jint.DevTools target framework: {TargetFrameworkOf(typeof(DevToolsServer))}");

var engine = new Engine(options =>
{
    options.UseDevTools(devTools =>
    {
        // netstandard2.1 asset: the package's own console (the ns2.1 Jint.dll has no web APIs).
        devTools.Console = true;
        devTools.ConsoleSink = ConsoleSink.FromTextWriter(Console.Out);
    });
});

// VS Code's js-debug ("type": "node" attach by address/port) reads /json/version first and, finding a
// browser endpoint there, debugs THAT instead of the engine target in /json/list; Node has no such entry,
// so the host answers the way Node does and js-debug attaches to the engine.
await using var server = new DevToolsServer(new DevToolsServerOptions { Host = "127.0.0.1", Port = port, VersionAdvertisesBrowserEndpoint = false });
await using var target = new EngineTarget(
    engine,
    new EngineTargetOptions { Title = "NsHost", Url = ScriptUrl(scriptPath), ThreadMode = ThreadMode.HostOwned });
server.AddTarget(target);
server.Start();

Console.WriteLine($"script: {scriptPath}");
Console.WriteLine($"ws: {server.BrowserWebSocketUrl}");
Console.WriteLine($"list: {server.BrowserHttpUrl}/json/list");
Console.WriteLine($"version: {server.BrowserHttpUrl}/json/version");

// The source name is the full path so Debugger.scriptParsed reports a file:/// URL the IDE can match to the
// file in its workspace.
engine.Execute(File.ReadAllText(scriptPath), scriptPath);
Console.WriteLine("script loaded; pumping (Ctrl+C to stop)");

using var stopping = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    stopping.Cancel();
};

var hasTick = !engine.GetValue("tick").IsUndefined();
var nextTick = DateTime.UtcNow;
while (!stopping.IsCancellationRequested)
{
    // Protocol commands that must run on the engine thread (evaluate, pause, step, ...) are drained here,
    // along with the engine's own job queue.
    target.Pump();

    if (hasTick && DateTime.UtcNow >= nextTick)
    {
        nextTick = DateTime.UtcNow + tickEvery;
        try
        {
            engine.Invoke("tick");
        }
        catch (Jint.Runtime.JavaScriptException exception)
        {
            Console.Error.WriteLine($"tick threw: {exception.Message}");
        }
    }

    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(20));
}

Console.WriteLine("stopping");
return 0;

static string TargetFrameworkOf(Type type)
    => ((System.Runtime.Versioning.TargetFrameworkAttribute?) Attribute.GetCustomAttribute(type.Assembly, typeof(System.Runtime.Versioning.TargetFrameworkAttribute)))?.FrameworkName ?? "?";

static string ScriptUrl(string path) => "file:///" + path.Replace('\\', '/');
