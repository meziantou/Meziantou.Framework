using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.JavaScriptEngine.Interpreter;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>An error object: [[ErrorData]], and the stack trace captured when it was created (the [[Stack]] of the error-stack-accessor proposal).</summary>
internal sealed class JsErrorObject(JsObject? prototype) : JsObject(prototype, ObjectClass.Error)
{
    // The stack trace: a string, a CapturedStackTrace until the first read, or null. It is a single field so that
    // concurrent reads (e.g. JsException.ToString on several threads) get the same text.
    private object? _stackTrace;

    /// <summary>Gets or sets the stack trace (the value of the stack accessor).</summary>
    public string? StackTrace
    {
        get
        {
            var stackTrace = _stackTrace;
            if (stackTrace is CapturedStackTrace captured)
            {
                var text = captured.Format();
                _stackTrace = text;
                return text;
            }

            return (string?)stackTrace;
        }
        set => _stackTrace = value;
    }

    /// <summary>
    /// Captures the stack trace of the running code (after the message is defined). Most errors are caught without reading
    /// their stack, so only the positions of the frames are recorded: <see cref="StackTrace"/> formats the text. The first
    /// line is computed now because the name and the message can change later.
    /// </summary>
    public void CaptureStackTrace(JsEngine? engine)
    {
        var header = ErrorFormatting.GetDescription(new JsValue(this));
        if (engine is not null)
        {
            var frames = engine.Frames;
            var count = Math.Min(frames.Count, ErrorStackTraceApi.GetStackTraceLimit(engine.CurrentRealm));
            if (count > 0)
            {
                var capturedFrames = new CapturedFrame[count];
                for (var i = 0; i < capturedFrames.Length; i++)
                {
                    capturedFrames[i] = CapturedFrame.Create(frames, frames.Count - 1 - i);
                }

                _stackTrace = new CapturedStackTrace(header, capturedFrames);
                return;
            }
        }

        _stackTrace = header;
    }

    /// <summary>Gets whether an object has an [[ErrorData]] internal slot: an error object, or a host object that has one.</summary>
    public static bool HasErrorData(JsObject obj) => obj is JsErrorObject or JsHostObject { HasErrorData: true };

    /// <summary>Gets the stack trace of an object that has an [[ErrorData]] internal slot, or null.</summary>
    public static string? GetStackTrace(JsObject obj) => obj switch
    {
        JsErrorObject error => error.StackTrace,
        JsHostObject { HasErrorData: true } host => host.ErrorStackTrace,
        _ => null,
    };

    /// <summary>Sets the stack trace of an object that has an [[ErrorData]] internal slot; returns false for the other objects.</summary>
    public static bool TrySetStackTrace(JsObject obj, string stack)
    {
        switch (obj)
        {
            case JsErrorObject error:
                error.StackTrace = stack;
                return true;
            case JsHostObject { HasErrorData: true } host:
                host.ErrorStackTrace = stack;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Formats the stack trace of the running code: <paramref name="header"/>, then at most
    /// <paramref name="maxFrames"/> frames, the innermost first. When <paramref name="skipUntil"/> is not null, the frames above
    /// its innermost call, and this call, are omitted (no frame when it is not on the stack).
    /// </summary>
    public static string FormatStackTrace(string header, JsEngine? engine, int maxFrames, JsObject? skipUntil)
    {
        var builder = new StringBuilder();
        builder.Append(header);
        if (engine is not null)
        {
            var frames = engine.Frames;
            var start = frames.Count - 1;
            if (skipUntil is not null)
            {
                while (start >= 0 && !ReferenceEquals(frames[start].Function, skipUntil))
                {
                    start--;
                }

                start--;
            }

            var count = 0;
            for (var i = start; i >= 0 && count < maxFrames; i--, count++)
            {
                CapturedFrame.Create(frames, i).AppendTo(builder);
            }
        }

        return builder.ToString();
    }

    /// <summary>A stack trace that is not formatted yet: the first line, and the frames, the innermost first.</summary>
    private sealed class CapturedStackTrace(string header, CapturedFrame[] frames)
    {
        public string Format()
        {
            var builder = new StringBuilder();
            builder.Append(header);
            foreach (var frame in frames)
            {
                frame.AppendTo(builder);
            }

            return builder.ToString();
        }
    }

    /// <summary>
    /// The position of a frame of a stack trace. It references neither the frame, which the next calls reuse, nor its
    /// bytecode, which the error would keep alive.
    /// </summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct CapturedFrame(SourceText Source, int Offset, string? FunctionName)
    {
        public static CapturedFrame Create(IReadOnlyList<Frame> frames, int index)
        {
            var frame = frames[index];

            // The program counter of a calling frame is after its call instruction
            var pc = index == frames.Count - 1 ? frame.Pc : Math.Max(0, frame.Pc - 1);
            return new CapturedFrame(frame.Code.Source, frame.Code.GetSourceOffset(pc), frame.Function?.InitialName);
        }

        public void AppendTo(StringBuilder builder)
        {
            var (line, column) = Source.GetLineAndColumn(Math.Max(0, Offset));
            var hasName = !string.IsNullOrEmpty(FunctionName);
            builder.Append("\n    at ");
            if (hasName)
            {
                builder.Append(FunctionName).Append(" (");
            }

            builder.Append(Source.Url ?? "<anonymous>").Append(CultureInfo.InvariantCulture, $":{line}:{column}");
            if (hasName)
            {
                builder.Append(')');
            }
        }
    }
}
