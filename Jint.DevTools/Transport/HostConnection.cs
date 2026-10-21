using Jint.DevTools.Transport;

namespace Jint.DevTools;

/// <summary>
/// A protocol connection whose socket the host owns: the library hands outgoing messages to a callback and
/// takes incoming ones through <see cref="Receive"/>. Attach it to a target with
/// <see cref="EngineTarget.Attach"/>.
/// </summary>
/// <remarks>
/// <para>
/// This is the client-mode transport. <see cref="DevToolsServer"/> listens and accepts; a host that cannot
/// listen (a WebAssembly build has no sockets of its own, only what its page lends it) instead dials out to a
/// relay and feeds what it reads here. The library sees strings in and strings out, nothing else, and starts
/// no thread: the host's socket callbacks call <see cref="Receive"/> and <see cref="Close"/>, the engine
/// thread calls the send callback.
/// </para>
/// <para>
/// <see cref="Receive"/> never waits for the engine. A command that has to cross to the engine thread is
/// queued for the next <see cref="EngineTarget.Pump"/> (or for the pause loop, while the debugger holds the
/// engine), and its reply goes out through the send callback when it is answered; replies may therefore leave
/// out of order, which is what a message's <c>id</c> is for.
/// </para>
/// <para>
/// The send callback is called from the engine thread (events, replies) and from the thread that called
/// <see cref="Receive"/> (replies answered without the engine). It must not block; queue the text and write it
/// from the host's own socket loop.
/// </para>
/// </remarks>
public sealed class HostConnection : IDevToolsConnection
{
    private readonly Action<string> _send;
    private readonly Func<TimeSpan, string?>? _pull;
    private int _closed;
    private int _attached;

    /// <summary>Creates a connection that hands every outgoing message to <paramref name="send"/>.</summary>
    /// <param name="send">Writes one complete protocol message to the client. Must not block.</param>
    /// <exception cref="ArgumentNullException"><paramref name="send"/> is <see langword="null"/>.</exception>
    public HostConnection(Action<string> send)
    {
        if (send is null)
        {
            Throw.ArgumentNull(nameof(send));
        }

        _send = send;
    }

    /// <summary>
    /// Creates a connection for a host with ONE thread: outgoing messages go to <paramref name="send"/>, and
    /// while the debugger holds the engine paused the pause loop fetches incoming messages itself by calling
    /// <paramref name="pullWhilePaused"/> instead of waiting for another thread to call <see cref="Receive"/>.
    /// </summary>
    /// <param name="send">Writes one complete protocol message to the client. Must not block.</param>
    /// <param name="pullWhilePaused">
    /// Called on the engine thread, only while paused and only when nothing is queued: blocks for at most the
    /// given time (a synchronous request in a browser page) and returns the next message the client sent, or
    /// <see langword="null"/> if none arrived. It may flush what <paramref name="send"/> queued on the same
    /// request. It must not call <see cref="Receive"/> itself; it may call <see cref="Close"/> (client gone).
    /// </param>
    /// <remarks>
    /// A pulling connection is also answered inline: a command's reply leaves through <paramref name="send"/>
    /// on the engine thread that ran it, never from a thread-pool continuation (a single-threaded WebAssembly
    /// runtime has no thread pool to run one). While running, the host still calls <see cref="Receive"/> from
    /// its frame loop and <see cref="EngineTarget.Pump"/> answers.
    /// </remarks>
    /// <exception cref="ArgumentNullException">Either argument is <see langword="null"/>.</exception>
    public HostConnection(Action<string> send, Func<TimeSpan, string?> pullWhilePaused)
        : this(send)
    {
        if (pullWhilePaused is null)
        {
            Throw.ArgumentNull(nameof(pullWhilePaused));
        }

        _pull = pullWhilePaused;
    }

    /// <summary>Gets whether the pause loop pulls this connection's messages (the single-threaded shape).</summary>
    public bool PullsWhilePaused => _pull is not null;

    /// <summary>Gets whether <see cref="Close"/> has been called.</summary>
    public bool IsClosed => Volatile.Read(ref _closed) != 0;

    /// <inheritdoc/>
    Func<string, CancellationToken, ValueTask>? IDevToolsConnection.MessageReceived { get; set; }

    /// <inheritdoc/>
    Action? IDevToolsConnection.Closed { get; set; }

    /// <summary>Delivers one message the client sent. Any thread; never waits for the engine.</summary>
    /// <param name="message">One complete protocol message (a JSON document).</param>
    public void Receive(string message)
    {
        if (IsClosed || ((IDevToolsConnection) this).MessageReceived is not { } handler)
        {
            return;
        }

        // A reply still waiting for the engine must not hold up the next message (a Debugger.resume for the
        // command that paused): the task is observed, never awaited.
        Observe(handler(message, CancellationToken.None).AsTask());
    }

    /// <summary>Reports the client as gone, once: the session detaches and a paused engine is let go.</summary>
    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0)
        {
            return;
        }

        var self = (IDevToolsConnection) this;
        var closed = self.Closed;
        self.Closed = null;
        closed?.Invoke();
    }

    /// <summary>
    /// The paused engine's wait: asks the host for the next message for at most <paramref name="timeout"/>
    /// and delivers it. Engine thread only.
    /// </summary>
    internal void PullOnce(TimeSpan timeout)
    {
        if (_pull is null || IsClosed)
        {
            return;
        }

        string? message;
        try
        {
            message = _pull(timeout);
        }
#pragma warning disable CA1031 // a failing host source must not erupt out of the pause loop; the client is gone.
        catch (Exception)
#pragma warning restore CA1031
        {
            Close();
            return;
        }

        if (message is not null)
        {
            Receive(message);
        }
    }

    /// <summary>Marks the connection as attached, once.</summary>
    internal void MarkAttached()
    {
        if (Interlocked.Exchange(ref _attached, 1) != 0)
        {
            Throw.InvalidOperation("This connection is already attached to a target.");
        }
    }

    /// <inheritdoc/>
    ValueTask IDevToolsConnection.SendAsync(string message, CancellationToken cancellationToken)
    {
        if (!IsClosed)
        {
            _send(message);
        }

        return default;
    }

    /// <inheritdoc/>
    /// <remarks>The host's callback takes ownership of the text, so it has left the library when it returns.</remarks>
    ValueTask IDevToolsConnection.SendTrackedAsync(string message, CancellationToken cancellationToken)
    {
        try
        {
            return ((IDevToolsConnection) this).SendAsync(message, cancellationToken);
        }
#pragma warning disable CA1031 // A tracked send completes either way; a transport failure is never thrown out of it.
        catch (Exception)
#pragma warning restore CA1031
        {
            return default;
        }
    }

    private static void Observe(Task task)
    {
        if (task.IsCompleted)
        {
            _ = task.Exception;
            return;
        }

        task.ContinueWith(t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }
}
