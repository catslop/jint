#if NETSTANDARD2_1
// netstandard2.1 leg (AOT hosts such as Unity IL2CPP) only: the handful of BCL members this assembly calls that arrived after
// netstandard2.1, backfilled as extension methods so the call sites stay the ones the net8.0 asset compiles.
// Static members that cannot be backfilled this way (Environment.TickCount64, SHA256.HashData,
// char.IsAsciiLetter, TimeSpan.TicksPerMicrosecond) are gated at their call sites instead.
namespace Jint.DevTools.Compat;

internal static class Polyfills
{
    /// <summary>Task.WaitAsync(TimeSpan, CancellationToken) is .NET 6+.</summary>
    internal static async Task<T> WaitAsync<T>(this Task<T> task, TimeSpan timeout, CancellationToken cancellationToken)
    {
        await ((Task) task).WaitAsync(timeout, cancellationToken).ConfigureAwait(false);
        return task.Result;
    }

    /// <summary>Task.WaitAsync(CancellationToken) is .NET 6+.</summary>
    internal static Task<T> WaitAsync<T>(this Task<T> task, CancellationToken cancellationToken)
        => task.WaitAsync(Timeout.InfiniteTimeSpan, cancellationToken);

    /// <summary>Task.WaitAsync(TimeSpan, CancellationToken) is .NET 6+.</summary>
    internal static async Task WaitAsync(this Task task, TimeSpan timeout, CancellationToken cancellationToken)
    {
        if (task.IsCompleted)
        {
            await task.ConfigureAwait(false);
            return;
        }

        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var delay = timeout == Timeout.InfiniteTimeSpan
            ? Task.Delay(Timeout.InfiniteTimeSpan, timeoutSource.Token)
            : Task.Delay(timeout, timeoutSource.Token);

        var finished = await Task.WhenAny(task, delay).ConfigureAwait(false);
        if (ReferenceEquals(finished, task))
        {
            timeoutSource.Cancel();
            await task.ConfigureAwait(false);
            return;
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new TimeoutException();
    }

    /// <summary>CancellationTokenSource.CancelAsync is .NET 8+; Cancel runs the same callbacks inline.</summary>
    internal static Task CancelAsync(this CancellationTokenSource source)
    {
        source.Cancel();
        return Task.CompletedTask;
    }
}
#endif
