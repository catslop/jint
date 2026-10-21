#if NETSTANDARD2_1
// netstandard2.1 leg (AOT hosts such as Unity IL2CPP) only.
//
// Jint's WHATWG web APIs — and with them the console sink contract Jint.DevTools consumes — are compiled
// only into Jint's net8.0+ assets (everything under Jint/WebApi/ is behind #if NET8_0_OR_GREATER). The
// netstandard2.1 Jint.dll therefore has no Jint.WebApi.ConsoleSink, no ConsoleRecord and no `console`
// global at all. This file carries a 1:1 mirror of the five types the protocol server reads, in the same
// namespace and with the same shapes, so that every other file in this assembly compiles unchanged and a
// host written against the net8.0 sink API moves to the netstandard2.1 asset without edits.
//
// The types are public on this leg (they are the host's way to receive console output), which is a public
// surface the net8.0/net10.0 assets do not have; PublicApiTest only snapshots the net10.0 asset.
using System.Runtime.InteropServices;
using Jint.Native;

namespace Jint.WebApi;

/// <summary>Which <c>console</c> method a script called. Mirrors Jint's net8.0 enum.</summary>
public enum ConsoleMethod
{
    Log,
    Debug,
    Info,
    Warn,
    Error,
    Trace,
    Assert,
    Dir,
    Table,
    Group,
    GroupCollapsed,
    GroupEnd,
    Count,
    CountReset,
    Time,
    TimeLog,
    TimeEnd,
    TimeStamp,
}

/// <summary>How loud a console line is. Mirrors Jint's net8.0 enum.</summary>
public enum ConsoleLogLevel
{
    Debug,
    Log,
    Info,
    Warn,
    Error,
}

/// <summary>One <c>console</c> call, with the formatted line and the raw arguments. Mirrors Jint's net8.0 struct.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct ConsoleRecord
{
    internal ConsoleRecord(
        ConsoleMethod method,
        ConsoleLogLevel level,
        IReadOnlyList<JsValue> arguments,
        string? message,
        int groupDepth,
        IReadOnlyList<ConsoleStackFrame>? stackTrace = null)
    {
        Method = method;
        Level = level;
        Arguments = arguments;
        Message = message;
        GroupDepth = groupDepth;
        StackTrace = stackTrace;
    }

    public ConsoleMethod Method { get; }

    public ConsoleLogLevel Level { get; }

    /// <summary>The raw arguments. Valid only for the duration of the call; copy what you keep.</summary>
    public IReadOnlyList<JsValue> Arguments { get; }

    /// <summary>The formatted, group-indented line, or <see langword="null"/> for a call that prints nothing.</summary>
    public string? Message { get; }

    public int GroupDepth { get; }

    /// <summary>The script frames at the call site, innermost first, when the sink asked for them.</summary>
    public IReadOnlyList<ConsoleStackFrame>? StackTrace { get; }
}

/// <summary>One script frame of a console call site. Lines and columns are one-based.</summary>
[StructLayout(LayoutKind.Auto)]
public readonly struct ConsoleStackFrame
{
    internal ConsoleStackFrame(string functionName, string source, int line, int column)
    {
        FunctionName = functionName;
        Source = source;
        Line = line;
        Column = column;
    }

    public string FunctionName { get; }

    public string Source { get; }

    public int Line { get; }

    public int Column { get; }
}

/// <summary>Where the engine's <c>console</c> object sends what a script logged. Mirrors Jint's net8.0 class.</summary>
public abstract class ConsoleSink
{
    /// <summary>A sink that discards everything.</summary>
    public static ConsoleSink Null { get; } = new NullConsoleSink();

    /// <summary>A sink that writes each line to <paramref name="writer"/>.</summary>
    public static ConsoleSink FromTextWriter(TextWriter writer)
    {
        if (writer is null)
        {
            throw new ArgumentNullException(nameof(writer));
        }

        return new TextWriterConsoleSink(writer);
    }

    public abstract void Write(ConsoleLogLevel level, string message);

    public virtual void Write(in ConsoleRecord record)
    {
        if (record.Message is { } message)
        {
            Write(record.Level, message);
        }
    }

    /// <summary>Whether the engine should capture the call site for every call, not only <c>console.trace</c>.</summary>
    public virtual bool WantsStackTrace => false;

    private sealed class NullConsoleSink : ConsoleSink
    {
        public override void Write(ConsoleLogLevel level, string message)
        {
        }
    }

    private sealed class TextWriterConsoleSink : ConsoleSink
    {
        private readonly TextWriter _writer;

        internal TextWriterConsoleSink(TextWriter writer)
        {
            _writer = writer;
        }

        public override void Write(ConsoleLogLevel level, string message)
        {
            _writer.WriteLine(message);
        }
    }
}
#endif
