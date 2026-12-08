# Jint.DevTools for netstandard2.1 (AOT hosts)

This fork of [Jint](https://github.com/sebastienros/jint) adds a `netstandard2.1` build of `Jint.DevTools`, Jint's Chrome
DevTools Protocol (CDP) server, for AOT hosts on netstandard2.1 (for example Unity with IL2CPP). Jint core already ships
`netstandard2.1` and Jint.DevTools uses only its public API, so the port is a retarget plus a small compatibility layer.
In Jint core the only change is one early return in `DebugHandler.Pause` (see below).

## Build and test

| script | what it does | parameters |
|---|---|---|
| `build-ns21.ps1` | builds `Jint.DevTools` and `Jint` for netstandard2.1 into `artifacts\bin\Jint.DevTools\release_netstandard2.1\` | `-SdkRoot <dotnet root>` (default: the `dotnet` on PATH), `-Configuration` (default `Release`) |
| `test-ns21.ps1` | runs `Jint.Tests.DevTools` against the netstandard2.1 assets; log in `artifacts\test-ns21.log` | `-SdkRoot`, `-Filter <test filter>`, `-Framework` (default `net11.0`; `net10.0` where that runtime is installed) |
| `run-nshost.ps1` | builds and starts the `samples/NsHost` sample detached; log in `artifacts\nshost.log` | `-Port` (default 9304), `-Script` (default `samples/NsHost/jint-loop.js`), `-SdkRoot`, `-Stop` |

`global.json` asks for SDK 11.0.100 or later in the 11.0 line (older compilers cannot load `Jint.SourceGenerators`).
`-SdkRoot` can name a dotnet root that is not installed; no `dotnet.exe` there, or no `dotnet` at all, is an error.
`test-ns21.ps1` and `run-nshost.ps1` set `DOTNET_ROLL_FORWARD=Major` when unset, so a root with only the 11.0 runtime runs
`Jint.Repl` (net10.0, started by two tests) and NsHost (net8.0).
`test-ns21.ps1` restores before it tests, names the dotnet it uses in the first log line, and fails when no test ran.

`samples/NsHost` is a net8.0 console on the netstandard2.1 DLLs: it pumps a script in `ThreadMode.HostOwned` (the shape of
a per-frame update), calls its `tick()` every 200 ms and serves CDP on `127.0.0.1:<port>`.

## What differs from upstream

- `Jint.DevTools.csproj`: `netstandard2.1` is added beside the other targets (same sources), with `System.Text.Json`,
  `System.Threading.Channels` and a global `using Jint.DevTools.Compat`. PolySharp's polyfills stay internal; the
  System.Text.Json source generator runs for netstandard2.1 too (`ProtocolJsonContext` is the only serialization path).
- `Compat/`: `Clock.cs` (`TickCount64`, `TicksPerMicrosecond`), `NetStandard/Polyfills.cs` (`Task.WaitAsync`, `CancelAsync`).
- The console mirror (`Compat/NetStandard/ConsoleApi.cs`, `NetStandardConsole.cs`). Jint's WHATWG web APIs, including the
  console the protocol server reads, exist only in Jint's modern targets, and building them for netstandard2.1 would be an
  engine fork. So the netstandard2.1 asset carries a public 1:1 copy of the five console types it consumes (`ConsoleSink`,
  `ConsoleRecord`, `ConsoleMethod`, `ConsoleLogLevel`, `ConsoleStackFrame`, same namespace) and a small WHATWG `console`
  object that feeds the same sink, installed by `UseDevTools` when `DevToolsEngineOptions.Console` is set (`Console` and
  `ConsoleSink` exist on this asset only). Call sites come from `new Error().stack`; values print with JS `ToString`.
- BCL members newer than netstandard2.1, replaced: `SHA1.HashData`/`SHA256.HashData`/`Convert.ToHexString` (by
  `Create().ComputeHash` and manual hex), `TcpListener.AcceptTcpClientAsync(ct)` (parameterless; disposal stops the
  listener), `string.Create(IFormatProvider, ...)` (by `FormattableString.Invariant`), `ObjectDisposedException.ThrowIf`,
  the non-generic `TaskCompletionSource`, `char.IsAsciiLetter`/`IsAsciiDigit`, `NetworkStream.Socket` (the `TcpClient` is
  passed down for the half-close). Two XML-doc `cref`s the netstandard2.1 compilation cannot resolve became `<c>` text.
- `DevToolsServerOptions.VersionAdvertisesBrowserEndpoint` (default `true`): with `false`, `/json/version` answers without
  `webSocketDebuggerUrl`, as Node does, so VS Code's js-debug (`type: node`, attach by port) uses the engine target from
  `/json/list` instead of treating the browser endpoint as the engine.
- Client-mode transport, for hosts that cannot listen (a WebAssembly build has no sockets or threads of its own):
  `HostConnection` takes a `send` callback; the host owns the socket, calls `Receive(string)` for each incoming message
  (from any thread; a command for the engine is answered on the next `Pump`) and `Close()` when the client is gone.
  `EngineTarget.Attach(HostConnection)` opens a session on it with no `DevToolsServer`, listener or thread in the library.
  `EngineTarget.PauseTimeout` is public, since such a target has no server to inherit it from.
- Single-threaded hosts: `new HostConnection(send, pullWhilePaused)`. While paused, the pause loop calls the pull source on
  the engine thread (the host makes a synchronous request there) and sends that connection's replies inline, so no other
  thread or thread pool is needed. A throwing source closes the connection and releases the pause.
- `EngineTargetOptions.SourceMapUrlResolver` (default `null`): `Debugger.scriptParsed` carries `sourceMapURL` from the
  script's last `//# sourceMappingURL=` (or `//@`) comment, as V8 does. The resolver, given the script's URL and the URL the
  comment names, answers what to announce (a `data:` URL, another URL) or null for none; without a resolver the comment is
  announced as written.
- The WebSocket server's accept loop ends only when the server stops: a failed accept (for example `WSAENOBUFS` under
  memory pressure) is reported at most every 10 s, waited out for 0.5 s and retried.
  `DevToolsServerOptions.OnError` (`Action<string>?`, default `null` = `Trace.TraceError`) receives those reports.
- Jint core, `DebugHandler.Pause`: a `PauseType.Skip` point returns at once when nothing is subscribed to `Skip`. Before,
  a `DebugInformation` was built and dropped once per statement whenever a debugger was attached. Listeners see no change
  (Jint.DevTools subscribes to `Skip` only while a pause request is armed). Measured with the debugger on: 16 to 35 % less
  time on benchmark scripts in a Unity IL2CPP release build.

## Tests

`-p:UseNetStandardBuild=true` (set by `test-ns21.ps1`) points the tests at the netstandard2.1 DLLs and defines
`JINT_DEVTOOLS_NETSTANDARD`. On that leg the public API baseline test is off, `NoSourceFileIsGatedByTargetFramework` allows
`NETSTANDARD2_1` conditions only, and the console tests enable the mirror. One test is disabled there:
`DebuggerPauseLoopTests.PauseStopsATimerLoopAtTheNextExecutionPoint` needs `setInterval`, which netstandard2.1 Jint lacks.

## Dependency closure (netstandard2.1)

| assembly | version | NuGet asset |
|---|---|---|
| Jint.DevTools | this fork | `artifacts\bin\Jint.DevTools\release_netstandard2.1\Jint.DevTools.dll` |
| Jint | this fork | `artifacts\bin\Jint.DevTools\release_netstandard2.1\Jint.dll` |
| Acornima | 1.9.2 | `lib/netstandard2.1` |
| System.Text.Json | 10.0.14 | `lib/netstandard2.0` |
| System.Text.Encodings.Web | 10.0.14 | `lib/netstandard2.0` |
| System.IO.Pipelines | 10.0.14 | `lib/netstandard2.0` |
| Microsoft.Bcl.AsyncInterfaces | 10.0.14 | `lib/netstandard2.1` |
| System.Threading.Channels | 10.0.14 | `lib/netstandard2.1` |
| System.Runtime.CompilerServices.Unsafe | 6.1.2 | `lib/netstandard2.0` |

`System.Memory`, `System.Buffers`, `System.Threading.Tasks.Extensions` and `System.ValueTuple` are in-box on netstandard2.1.

## AOT notes

`link.xml` (a UnityLinker descriptor) conservatively preserves these assemblies and the BCL surfaces reached at run time.

| check (whole Jint.DevTools package) | finding |
|---|---|
| `System.Reflection.Emit`, `dynamic`, `Expression.Compile()`, `Assembly.Load*` | none |
| `MakeGenericType` / `MakeGenericMethod` | none (Jint core has 8 sites, CLR interop only) |
| reflection | one `exception.GetType().Name`; the `typeof(` uses are in the generated JSON context |
| serialization | source-generated System.Text.Json only (`ProtocolJsonContext`, `JsonTypeInfo` at both call sites) |
| P/Invoke, delegates to native code | none |
| `ConditionalWeakTable` | not used (the console mirror avoids it) |
| threads | the server's `Task.Run` accept loop and per-connection tasks; the engine is touched only from the pumping thread (`ThreadMode.HostOwned`) |
| `unsafe` | none in Jint.DevTools |

Still to keep in mind:
- Jint core's runtime generic instantiations are reached only when the host exposes CLR objects to scripts.
- The console mirror's call sites rely on Jint's `Error.prototype.stack`; check frame URLs and lines in the target player.
- Managed stripping can remove parts of the generated JSON context; keep `link.xml` or test the stripping level you use.
- In a WebAssembly build the netstandard2.1 `WaitAsync` polyfill still uses a timer (command timeout; harmless if it never
  fires), and `DevToolsServer` needs threads; use `HostConnection` there.
