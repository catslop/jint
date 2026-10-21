using System.Diagnostics;

namespace Jint.DevTools.Compat;

/// <summary>
/// The two clock members that differ between the net8.0+ assets and the netstandard2.1 one, in one place.
/// </summary>
internal static class Clock
{
    /// <summary>Ticks of a <see cref="TimeSpan"/> per microsecond; the <c>TimeSpan.TicksPerMicrosecond</c> .NET 7 added.</summary>
    internal const long TicksPerMicrosecond = 10;

    /// <summary>A monotonic millisecond counter; <c>Environment.TickCount64</c> where the BCL has it.</summary>
    internal static long TickCount64
    {
        get
        {
#if NETSTANDARD2_1
            return Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);
#else
            return Environment.TickCount64;
#endif
        }
    }
}
