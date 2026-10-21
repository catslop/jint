#if NETSTANDARD2_1
// netstandard2.1 leg (AOT hosts such as Unity IL2CPP) only. See ConsoleApi.cs for why this exists.
//
// A small `console` object for an engine whose Jint.dll carries no web APIs: enough of the WHATWG Console
// Standard for a debugger front end to show what a script logged — every method the protocol maps
// (log/debug/info/warn/error/trace/assert/dir/dirxml/table/group/groupCollapsed/groupEnd/count/countReset/
// time/timeLog/timeEnd/timeStamp), %s/%d/%i/%f/%o/%O/%j/%c substitution, group indentation, counters and
// timers. It feeds the same DevToolsConsoleSink the net8.0 asset binds to, so everything downstream
// (ConsoleJournal, Runtime.consoleAPICalled, Console.messageAdded) is the same code on both legs.
//
// What is deliberately simpler than Jint's own ConsoleInstance: argument formatting is JavaScript ToString
// (no object/array pretty-printing), and the call site is recovered from `new Error().stack` rather than
// from the engine's call stack, which the public engine API does not expose on demand.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Jint.Native;
using Jint.Native.Object;
using Jint.Runtime;
using Jint.Runtime.Descriptors;
using Jint.Runtime.Interop;
using Jint.WebApi;

namespace Jint.DevTools.Compat;

/// <summary>
/// The <c>console</c> global of the netstandard2.1 asset, installed by <c>UseDevTools</c> through
/// <c>Options.Configure</c>. The object the global holds is also where a <see cref="TargetRuntime"/> finds the
/// sink to bind to, so nothing is keyed on the engine anywhere.
/// </summary>
internal sealed class NetStandardConsole : ObjectInstance
{
    /// <summary>The source name of the helper that captures the stack, so its own frame can be dropped.</summary>
    private const string CaptureSource = "jint-devtools://console-capture";

    private JsValue? _capture;
    private readonly Dictionary<string, int> _counters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _timers = new(StringComparer.Ordinal);
    private int _groupDepth;

    private NetStandardConsole(Engine engine, DevToolsConsoleSink sink) : base(engine)
    {
        Sink = sink;

        Method("log", ConsoleMethod.Log, ConsoleLogLevel.Log);
        Method("debug", ConsoleMethod.Debug, ConsoleLogLevel.Debug);
        Method("info", ConsoleMethod.Info, ConsoleLogLevel.Info);
        Method("warn", ConsoleMethod.Warn, ConsoleLogLevel.Warn);
        Method("error", ConsoleMethod.Error, ConsoleLogLevel.Error);
        Method("dir", ConsoleMethod.Dir, ConsoleLogLevel.Log);
        Method("dirxml", ConsoleMethod.Dir, ConsoleLogLevel.Log);
        Method("table", ConsoleMethod.Table, ConsoleLogLevel.Log);
        Function("trace", Trace);
        Function("assert", Assert);
        Function("group", (_, args) => Group(ConsoleMethod.Group, args));
        Function("groupCollapsed", (_, args) => Group(ConsoleMethod.GroupCollapsed, args));
        Function("groupEnd", GroupEnd);
        Function("count", Count);
        Function("countReset", CountReset);
        Function("time", Time);
        Function("timeLog", TimeLog);
        Function("timeEnd", TimeEnd);
        Function("timeStamp", TimeStamp);
    }

    /// <summary>The sink every call ends in; what <c>TargetRuntime</c> binds a target to.</summary>
    internal DevToolsConsoleSink Sink { get; }

    /// <summary>
    /// Installs <c>console</c> on <paramref name="engine"/> unless the host already defined one, which is
    /// the same courtesy Jint's own web-API registration extends to a host global.
    /// </summary>
    internal static void Install(Engine engine, DevToolsConsoleSink sink)
    {
        var existing = engine.Global.GetOwnProperty("console");
        if (existing != PropertyDescriptor.Undefined)
        {
            return;
        }

        engine.Global.DefineOwnProperty("console", new PropertyDescriptor(new NetStandardConsole(engine, sink), PropertyFlag.NonEnumerable));
    }

    /// <summary>The console installed on <paramref name="engine"/>, if it is one of ours.</summary>
    internal static NetStandardConsole? Find(Engine engine)
        => engine.Global.GetOwnProperty("console").Value as NetStandardConsole;

    private void Method(string name, ConsoleMethod method, ConsoleLogLevel level)
        => Function(name, (_, args) =>
        {
            Emit(method, level, args, args.Length == 0 ? string.Empty : Format(args));
            return Undefined;
        });

    private void Function(string name, Func<JsValue, JsValue[], JsValue> body)
        => DefineOwnProperty(name, new PropertyDescriptor(new ClrFunction(_engine, name, (thisObject, args) => body(thisObject, args)), PropertyFlag.ConfigurableEnumerableWritable));

    private JsValue Trace(JsValue thisObject, JsValue[] args)
    {
        var header = args.Length == 0 ? "Trace" : "Trace: " + Format(args);
        var frames = CaptureFrames();
        var rendered = new StringBuilder(header);
        if (frames is not null)
        {
            foreach (var frame in frames)
            {
                rendered.Append(Environment.NewLine).Append("    at ").Append(frame.FunctionName).Append(" (")
                    .Append(frame.Source).Append(':').Append(frame.Line.ToString(CultureInfo.InvariantCulture)).Append(':')
                    .Append(frame.Column.ToString(CultureInfo.InvariantCulture)).Append(')');
            }
        }

        Emit(ConsoleMethod.Trace, ConsoleLogLevel.Error, args, rendered.ToString(), frames);
        return Undefined;
    }

    private JsValue Assert(JsValue thisObject, JsValue[] args)
    {
        if (args.Length > 0 && TypeConverter.ToBoolean(args[0]))
        {
            return Undefined;
        }

        var rest = Rest(args);
        var message = rest.Length == 0 ? "Assertion failed" : "Assertion failed: " + Format(rest);
        Emit(ConsoleMethod.Assert, ConsoleLogLevel.Error, rest, message);
        return Undefined;
    }

    private JsValue Group(ConsoleMethod method, JsValue[] args)
    {
        Emit(method, ConsoleLogLevel.Log, args, args.Length == 0 ? "console.group" : Format(args));
        _groupDepth++;
        return Undefined;
    }

    private JsValue GroupEnd(JsValue thisObject, JsValue[] args)
    {
        if (_groupDepth > 0)
        {
            _groupDepth--;
        }

        Emit(ConsoleMethod.GroupEnd, ConsoleLogLevel.Log, [], message: null);
        return Undefined;
    }

    private JsValue Count(JsValue thisObject, JsValue[] args)
    {
        var label = Label(args);
        _counters.TryGetValue(label, out var count);
        count++;
        _counters[label] = count;
        Emit(ConsoleMethod.Count, ConsoleLogLevel.Info, args, label + ": " + count.ToString(CultureInfo.InvariantCulture));
        return Undefined;
    }

    private JsValue CountReset(JsValue thisObject, JsValue[] args)
    {
        var label = Label(args);
        if (_counters.Remove(label))
        {
            Emit(ConsoleMethod.CountReset, ConsoleLogLevel.Info, args, message: null);
        }
        else
        {
            Emit(ConsoleMethod.CountReset, ConsoleLogLevel.Warn, args, "Count for '" + label + "' does not exist");
        }

        return Undefined;
    }

    private JsValue Time(JsValue thisObject, JsValue[] args)
    {
        var label = Label(args);
        if (_timers.ContainsKey(label))
        {
            Emit(ConsoleMethod.Time, ConsoleLogLevel.Warn, args, "Timer '" + label + "' already exists");
        }
        else
        {
            _timers[label] = Stopwatch.GetTimestamp();
            Emit(ConsoleMethod.Time, ConsoleLogLevel.Info, args, message: null);
        }

        return Undefined;
    }

    private JsValue TimeLog(JsValue thisObject, JsValue[] args) => TimerReport(ConsoleMethod.TimeLog, args, remove: false);

    private JsValue TimeEnd(JsValue thisObject, JsValue[] args) => TimerReport(ConsoleMethod.TimeEnd, args, remove: true);

    private JsValue TimeStamp(JsValue thisObject, JsValue[] args)
    {
        Emit(ConsoleMethod.TimeStamp, ConsoleLogLevel.Info, args, message: null);
        return Undefined;
    }

    private JsValue TimerReport(ConsoleMethod method, JsValue[] args, bool remove)
    {
        var label = Label(args);
        if (!_timers.TryGetValue(label, out var started))
        {
            Emit(method, ConsoleLogLevel.Warn, args, "Timer '" + label + "' does not exist");
            return Undefined;
        }

        if (remove)
        {
            _timers.Remove(label);
        }

        var elapsed = (Stopwatch.GetTimestamp() - started) * 1000.0 / Stopwatch.Frequency;
        var message = label + ": " + elapsed.ToString("0.###", CultureInfo.InvariantCulture) + " ms";
        if (!remove && args.Length > 1)
        {
            message += " " + Format(Rest(args));
        }

        Emit(method, ConsoleLogLevel.Info, args, message);
        return Undefined;
    }

    /// <summary>
    /// Everything after the first argument, copied element-wise: the engine may hand a function an array
    /// whose runtime element type is narrower than JsValue, which a Span over it refuses.
    /// </summary>
    private static JsValue[] Rest(JsValue[] args)
    {
        if (args.Length <= 1)
        {
            return [];
        }

        var rest = new JsValue[args.Length - 1];
        for (var i = 0; i < rest.Length; i++)
        {
            rest[i] = args[i + 1];
        }

        return rest;
    }

    private static string Label(JsValue[] args)
        => args.Length == 0 || args[0].IsUndefined() ? "default" : TypeConverter.ToString(args[0]);

    private void Emit(ConsoleMethod method, ConsoleLogLevel level, JsValue[] arguments, string? message, ConsoleStackFrame[]? frames = null)
    {
        if (frames is null && Sink.WantsStackTrace)
        {
            frames = CaptureFrames();
        }

        var record = new ConsoleRecord(method, level, arguments, message is null ? null : Indent(message), _groupDepth, frames);
        Sink.Write(in record);
    }

    private string Indent(string message)
    {
        if (_groupDepth == 0 || message.Length == 0)
        {
            return message;
        }

        var prefix = new string(' ', _groupDepth * 2);
        return message.IndexOf('\n') < 0
            ? prefix + message
            : prefix + message.Replace("\n", "\n" + prefix, StringComparison.Ordinal);
    }

    /// <summary>
    /// https://console.spec.whatwg.org/#formatter — the specifier subset, over JavaScript ToString.
    /// </summary>
    private static string Format(JsValue[] args)
    {
        var builder = new StringBuilder();
        var next = 0;

        if (args[0].IsString())
        {
            var format = args[0].AsString();
            next = 1;
            for (var i = 0; i < format.Length; i++)
            {
                var c = format[i];
                if (c != '%' || i + 1 >= format.Length)
                {
                    builder.Append(c);
                    continue;
                }

                var specifier = format[i + 1];
                switch (specifier)
                {
                    case '%':
                        builder.Append('%');
                        i++;
                        break;
                    case 's':
                    case 'o':
                    case 'O':
                    case 'j':
                        if (next < args.Length)
                        {
                            builder.Append(TypeConverter.ToString(args[next++]));
                        }
                        else
                        {
                            builder.Append('%').Append(specifier);
                        }

                        i++;
                        break;
                    case 'd':
                    case 'i':
                    case 'f':
                        if (next < args.Length)
                        {
                            var number = TypeConverter.ToNumber(args[next++]);
                            if (specifier != 'f')
                            {
                                number = double.IsNaN(number) || double.IsInfinity(number) ? number : Math.Truncate(number);
                            }

                            builder.Append(JsNumber.Create(number).ToString());
                        }
                        else
                        {
                            builder.Append('%').Append(specifier);
                        }

                        i++;
                        break;
                    case 'c':
                        if (next < args.Length)
                        {
                            next++;
                        }

                        i++;
                        break;
                    default:
                        builder.Append(c);
                        break;
                }
            }
        }

        for (; next < args.Length; next++)
        {
            if (builder.Length > 0)
            {
                builder.Append(' ');
            }

            builder.Append(TypeConverter.ToString(args[next]));
        }

        return builder.ToString();
    }

    /// <summary>
    /// The script frames above the console call, innermost first, read back from the rendering the engine
    /// gives <c>Error.prototype.stack</c>: <c>    at name (source:line:column)</c> or
    /// <c>    at source:line:column</c>. Frames of the capture helper and of this object's own functions
    /// are dropped so the first frame is the call site.
    /// </summary>
    private ConsoleStackFrame[]? CaptureFrames()
    {
        string stack;
        try
        {
            // Compiled on first use rather than in the constructor: the console is installed from an
            // Options.Configure callback, which runs before the engine can run script.
            _capture ??= _engine.Evaluate("(function () { return new Error().stack; })", CaptureSource);
            stack = TypeConverter.ToString(_engine.Invoke(_capture));
        }
        catch (JintException)
        {
            return null;
        }

        var frames = new List<ConsoleStackFrame>();
        foreach (var raw in stack.Split('\n'))
        {
            var line = raw.Trim();
            if (!line.StartsWith("at ", StringComparison.Ordinal))
            {
                continue;
            }

            line = line.Substring(3);
            string functionName;
            string location;
            var open = line.LastIndexOf(" (", StringComparison.Ordinal);
            if (open >= 0 && line.EndsWith(')'))
            {
                functionName = line.Substring(0, open);
                location = line.Substring(open + 2, line.Length - open - 3);
            }
            else
            {
                functionName = string.Empty;
                location = line;
            }

            var columnAt = location.LastIndexOf(':');
            var lineAt = columnAt > 0 ? location.LastIndexOf(':', columnAt - 1) : -1;
            if (lineAt < 0
                || !int.TryParse(location.AsSpan(lineAt + 1, columnAt - lineAt - 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var lineNumber)
                || !int.TryParse(location.AsSpan(columnAt + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var column))
            {
                continue;
            }

            var source = location.Substring(0, lineAt);
            if (string.Equals(source, CaptureSource, StringComparison.Ordinal))
            {
                continue;
            }

            frames.Add(new ConsoleStackFrame(functionName, source, lineNumber, column));
        }

        return frames.Count == 0 ? null : frames.ToArray();
    }
}
#endif
