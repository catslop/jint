using System.Collections.Concurrent;
using System.Text.Json;
using Jint.DevTools;

namespace Jint.Tests.DevTools.Transport;

/// <summary>
/// The single-threaded shape of the client-mode transport (a WebAssembly page): ONE thread runs the frame loop,
/// feeds <see cref="HostConnection.Receive"/> from it and pumps; while the engine is paused that thread is held
/// in the pause loop, so the only way a command can arrive is the connection's pull source (a synchronous
/// request in a browser). Every send callback must run on that one thread (no thread-pool continuations).
/// </summary>
[NonParallelizable]
public class PullingHostConnectionTests
{
    private const string Source = """
        function add(a, b) {
            var sum = a + b;
            return sum;
        }
        var total = add(2, 3);
        """;

    [Test]
    public async Task RepliesLeaveOnTheFrameThreadWhileRunning()
    {
        using var page = new SingleThreadedPage();

        page.Send(1, "Runtime.evaluate", """{"expression":"40 + 2","returnByValue":true}""");
        var reply = await page.ReplyAsync(1);

        reply.GetProperty("result").GetProperty("result").GetProperty("value").GetInt32().Should().Be(42);
        page.OffThreadSends.Should().Be(0);
    }

    [Test]
    public async Task APausedEngineIsServedOnlyThroughThePullSource()
    {
        using var page = new SingleThreadedPage();
        page.Send(1, "Debugger.enable");
        await page.ReplyAsync(1);
        page.Send(2, "Debugger.setBreakpointByUrl", """{"url":"main.js","lineNumber":2}""");
        await page.ReplyAsync(2);

        page.Run(Source, "main.js");
        var paused = await page.EventAsync("Debugger.paused");
        var frame = paused.GetProperty("callFrames")[0].GetProperty("callFrameId").GetString();

        // The frame thread is parked inside the pause loop: it never reaches its Receive call, so this
        // command can only come in through the pull source - and its reply must leave on that same thread.
        page.Send(3, "Debugger.evaluateOnCallFrame", $$"""{"callFrameId":"{{frame}}","expression":"a + b","returnByValue":true}""");
        var value = await page.ReplyAsync(3);
        value.GetProperty("result").GetProperty("result").GetProperty("value").GetInt32().Should().Be(5);
        page.Pulls.Should().BeGreaterThan(0);

        page.Send(4, "Debugger.resume");
        await page.ReplyAsync(4);
        await page.EventAsync("Debugger.resumed");
        (await page.EvaluateAsync("total")).Should().Be(5);
        page.OffThreadSends.Should().Be(0);
    }

    [Test]
    public async Task AFailingPullSourceClosesTheConnectionAndReleasesThePause()
    {
        using var page = new SingleThreadedPage();
        page.Send(1, "Debugger.enable");
        await page.ReplyAsync(1);
        page.Send(2, "Debugger.setBreakpointByUrl", """{"url":"main.js","lineNumber":2}""");
        await page.ReplyAsync(2);

        page.FailPulls = true;
        page.Run(Source, "main.js");
        await page.EventAsync("Debugger.paused");

        (await page.EvaluateAsync("total")).Should().Be(5);
        page.Connection.IsClosed.Should().BeTrue();
    }

    [Test]
    public void APullSourceIsRequired()
    {
        var create = () => new HostConnection(_ => { }, null!);
        create.Should().Throw<ArgumentNullException>();
        new HostConnection(_ => { }, _ => null).PullsWhilePaused.Should().BeTrue();
        new HostConnection(_ => { }).PullsWhilePaused.Should().BeFalse();
    }

    /// <summary>
    /// One thread is the page: each frame it hands the client's queued messages to Receive and pumps. The pull
    /// source takes from the same queue with a bounded wait, the way a synchronous long-poll does.
    /// </summary>
    private sealed class SingleThreadedPage : IDisposable
    {
        private readonly BlockingCollection<string> _inbox = new();
        private readonly ConcurrentQueue<string> _sent = new();
        private readonly ConcurrentQueue<Action> _work = new();
        private readonly CancellationTokenSource _stop = new();
        private readonly Thread _loop;
        private int _offThread;
        private int _pulls;

        internal SingleThreadedPage()
        {
            var engine = new Engine(o => o.UseDevTools());
            Target = new EngineTarget(engine, new EngineTargetOptions { Title = "page", Url = "app://page", ThreadMode = ThreadMode.HostOwned });
            Target.PauseTimeout = TimeSpan.FromSeconds(30);
            Connection = new HostConnection(Sent, Pull);
            _loop = new Thread(() =>
            {
                Target.Attach(Connection);
                while (!_stop.IsCancellationRequested)
                {
                    while (_inbox.TryTake(out var message))
                    {
                        Connection.Receive(message);
                    }

                    while (_work.TryDequeue(out var work))
                    {
                        work();
                    }

                    Target.Pump();
                    Thread.Sleep(5);
                }
            }) { IsBackground = true, Name = "page" };
            _loop.Start();
        }

        internal EngineTarget Target { get; }

        internal HostConnection Connection { get; }

        internal bool FailPulls { get; set; }

        internal int OffThreadSends => Volatile.Read(ref _offThread);

        internal int Pulls => Volatile.Read(ref _pulls);

        internal void Send(int id, string method, string? parameters = null)
            => _inbox.Add($$"""{"id":{{id}},"method":"{{method}}"{{(parameters is null ? "" : ",\"params\":" + parameters)}}}""");

        /// <summary>Runs a script on the page thread (it may pause there).</summary>
        internal void Run(string source, string url) => _work.Enqueue(() => Target.Runtime.Engine.Execute(source, url));

        internal Task<double> EvaluateAsync(string expression)
        {
            var done = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
            _work.Enqueue(() => done.SetResult(Target.Runtime.Engine.Evaluate(expression).AsNumber()));
            return done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        }

        internal Task<JsonElement> ReplyAsync(int id)
            => FindAsync(root => root.TryGetProperty("id", out var i) && i.GetInt32() == id, $"reply {id}");

        internal async Task<JsonElement> EventAsync(string method)
        {
            var found = await FindAsync(root => root.TryGetProperty("method", out var m) && m.GetString() == method, method).ConfigureAwait(false);
            return found.GetProperty("params");
        }

        public void Dispose()
        {
            _stop.Cancel();
            _loop.Join(TimeSpan.FromSeconds(10));
            Target.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(10));
            _stop.Dispose();
            _inbox.Dispose();
        }

        private void Sent(string message)
        {
            if (Thread.CurrentThread != _loop)
            {
                Interlocked.Increment(ref _offThread);
            }

            _sent.Enqueue(message);
        }

        private string? Pull(TimeSpan timeout)
        {
            Thread.CurrentThread.Should().BeSameAs(_loop);
            Interlocked.Increment(ref _pulls);
            if (FailPulls)
            {
                throw new InvalidOperationException("relay unreachable");
            }

            return _inbox.TryTake(out var message, timeout) ? message : null;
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
