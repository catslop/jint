using System.Collections.Concurrent;
using System.Text.Json;
using Jint.DevTools;

namespace Jint.Tests.DevTools.Transport;

/// <summary>
/// The client-mode transport: no server, no listener; the host owns the socket and hands the library strings
/// (<see cref="HostConnection.Receive"/>) while the library hands strings back (the send callback). The
/// target is <see cref="ThreadMode.HostOwned"/> and pumped by a loop of the test's own, which is the shape a
/// game loop (or a WebAssembly frame) has.
/// </summary>
[NonParallelizable]
public class HostConnectionTests
{
    private const string Source = """
        function add(a, b) {
            var sum = a + b;
            return sum;
        }
        var total = add(2, 3);
        """;

    [Test]
    public async Task AttachAnswersACommandOnTheNextPump()
    {
        using var host = new PumpedHost();
        var client = host.Dial();

        client.Send(1, "Runtime.evaluate", """{"expression":"40 + 2","returnByValue":true}""");
        var reply = await client.ReplyAsync(1);

        reply.GetProperty("result").GetProperty("result").GetProperty("value").GetInt32().Should().Be(42);
    }

    [Test]
    public async Task AnUnknownMethodIsAnsweredWithACdpError()
    {
        using var host = new PumpedHost();
        var client = host.Dial();

        // What js-debug sends to a Node target and a relay passes through untouched.
        client.Send(7, "NodeRuntime.notifyWhenWaitingForDisconnect", """{"enabled":true}""");
        var reply = await client.ReplyAsync(7);

        reply.GetProperty("error").GetProperty("code").GetInt32().Should().Be(-32601);
    }

    [Test]
    public async Task EventsReachTheSendCallback()
    {
        using var host = new PumpedHost();
        var client = host.Dial();

        client.Send(1, "Debugger.enable");
        await client.ReplyAsync(1);
        host.Target.Post(engine => engine.Execute(Source, "main.js"));

        var parsed = await client.EventAsync("Debugger.scriptParsed", p => p.GetProperty("url").GetString()!.EndsWith("main.js", StringComparison.Ordinal));
        parsed.GetProperty("scriptId").GetString().Should().NotBeNullOrEmpty();
    }

    [Test]
    public async Task CloseMidPauseLetsTheEngineFinishAndANewConnectionAttaches()
    {
        using var host = new PumpedHost();
        var first = host.Dial();

        first.Send(1, "Debugger.enable");
        await first.ReplyAsync(1);
        first.Send(2, "Debugger.setBreakpointByUrl", """{"url":"main.js","lineNumber":2}""");
        await first.ReplyAsync(2);

        var running = host.Target.PostAsync(engine => engine.Execute(Source, "main.js"));
        await first.EventAsync("Debugger.paused");

        // The socket went away: the session detaches, the pause ends, the script runs to completion.
        first.Connection.Close();
        await running.WaitAsync(TimeSpan.FromSeconds(30));
        (await host.Target.PostAsync(engine => engine.Evaluate("total").AsNumber())).Should().Be(5);

        // The engine's single debugger session was released, so the next client may enable it.
        var second = host.Dial();
        second.Send(1, "Debugger.enable");
        var reply = await second.ReplyAsync(1);
        reply.TryGetProperty("error", out _).Should().BeFalse("the closed connection's session was detached, and it answered {0}", reply);

        // Nothing more leaves through a closed connection.
        var before = first.Count;
        await host.Target.PostAsync(engine => engine.Execute("var later = 1;", "later.js"));
        first.Count.Should().Be(before);
    }

    [Test]
    public void AConnectionAttachesOnce()
    {
        using var host = new PumpedHost();
        var client = host.Dial();

        var again = () => host.Target.Attach(client.Connection);
        again.Should().Throw<InvalidOperationException>();
    }

    /// <summary>A HostOwned target pumped by a thread of the test's own, like a host's frame loop.</summary>
    private sealed class PumpedHost : IDisposable
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _loop;

        internal PumpedHost()
        {
            var engine = new Engine(o => o.UseDevTools());
            Target = new EngineTarget(engine, new EngineTargetOptions { Title = "hosted", Url = "app://hosted", ThreadMode = ThreadMode.HostOwned });
            Target.PauseTimeout = TimeSpan.FromSeconds(30);
            _loop = new Thread(() =>
            {
                while (!_stop.IsCancellationRequested)
                {
                    Target.Pump();
                    engine.Tasks.WaitForScheduledWork(TimeSpan.FromMilliseconds(10));
                }
            }) { IsBackground = true, Name = "host loop" };
            _loop.Start();
        }

        internal EngineTarget Target { get; }

        internal Client Dial()
        {
            var client = new Client();
            Target.Attach(client.Connection);
            return client;
        }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Join(TimeSpan.FromSeconds(10));
            Target.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
            _stop.Dispose();
        }
    }

    /// <summary>The host's socket, minus the socket: a queue of what the library sent.</summary>
    private sealed class Client
    {
        private readonly ConcurrentQueue<string> _sent = new();

        internal Client()
        {
            Connection = new HostConnection(_sent.Enqueue);
        }

        internal HostConnection Connection { get; }

        internal int Count => _sent.Count;

        internal void Send(int id, string method, string? parameters = null)
            => Connection.Receive($$"""{"id":{{id}},"method":"{{method}}"{{(parameters is null ? "" : ",\"params\":" + parameters)}}}""");

        internal Task<JsonElement> ReplyAsync(int id)
            => FindAsync(root => root.TryGetProperty("id", out var i) && i.GetInt32() == id, $"reply {id}");

        internal async Task<JsonElement> EventAsync(string method, Func<JsonElement, bool>? where = null)
        {
            var found = await FindAsync(
                root => root.TryGetProperty("method", out var m) && m.GetString() == method && (where is null || where(root.GetProperty("params"))),
                method).ConfigureAwait(false);
            return found.GetProperty("params");
        }

        private async Task<JsonElement> FindAsync(Func<JsonElement, bool> match, string what)
        {
            var deadline = Environment.TickCount64 + 30_000;
            while (Environment.TickCount64 < deadline)
            {
                foreach (var message in _sent.ToArray())
                {
                    using var document = JsonDocument.Parse(message);
                    if (match(document.RootElement))
                    {
                        return document.RootElement.Clone();
                    }
                }

                await Task.Delay(5).ConfigureAwait(false);
            }

            Assert.Fail($"{what} never arrived within 30 seconds.");
            return default;
        }
    }
}
