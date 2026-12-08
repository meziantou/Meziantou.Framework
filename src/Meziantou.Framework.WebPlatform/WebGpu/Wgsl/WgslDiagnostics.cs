using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>The severity of a diagnostic (https://gpuweb.github.io/gpuweb/wgsl/#diagnostic-severity).</summary>
internal enum WgslSeverity : byte
{
    Error,
    Warning,
    Info,
    Off,
}

/// <summary>A message of a compilation: its severity, its text and the span of the source it is about (UTF-16 code units).</summary>
internal sealed record WgslMessage(WgslSeverity Severity, string Text, int Offset, int Length, int Line, int LinePosition);

/// <summary>The exception that stops a compilation at the first error (the error is in the diagnostics).</summary>
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal control flow of the compiler, never escapes it")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal control flow of the compiler")]
internal sealed class WgslCompileException : Exception
{
    public WgslCompileException(string message)
        : base(message)
    {
    }
}

/// <summary>Collects the messages of a compilation (https://gpuweb.github.io/gpuweb/#gpucompilationmessage).</summary>
internal sealed class WgslDiagnostics(string source)
{
    private readonly List<WgslMessage> _messages = [];
    private int[]? _lineStarts;

    public string Source { get; } = source;

    public IReadOnlyList<WgslMessage> Messages => _messages;

    public bool HasErrors { get; private set; }

    public void Error(int offset, int length, string message) => Add(WgslSeverity.Error, offset, length, message);

    public void Add(WgslSeverity severity, int offset, int length, string message)
    {
        if (severity == WgslSeverity.Off)
            return;

        if (severity == WgslSeverity.Error)
        {
            HasErrors = true;
        }

        offset = Math.Clamp(offset, 0, Source.Length);
        length = Math.Clamp(length, 0, Source.Length - offset);
        var (line, column) = GetLineAndColumn(offset);
        _messages.Add(new WgslMessage(severity, message, offset, length, line, column));
    }

    /// <summary>Reports an error and stops the compilation.</summary>
    [DoesNotReturn]
    public void Fail(int offset, int length, string message)
    {
        Error(offset, length, message);
        throw new WgslCompileException(message);
    }

    /// <summary>Reports an error at a token and stops the compilation.</summary>
    [DoesNotReturn]
    public void Fail(WgslToken token, string message) => Fail(token.Offset, token.Length, message);

    /// <summary>Returns the 1-based line and the 1-based position in the line (UTF-16 code units) of an offset.</summary>
    public (int Line, int Column) GetLineAndColumn(int offset)
    {
        _lineStarts ??= ComputeLineStarts(Source);
        var index = Array.BinarySearch(_lineStarts, offset);
        if (index < 0)
        {
            index = ~index - 1;
        }

        return (index + 1, offset - _lineStarts[index] + 1);
    }

    private static int[] ComputeLineStarts(string source)
    {
        var starts = new List<int> { 0 };
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            if (!WgslLexer.IsLineBreak(c))
                continue;

            // "\r\n" is a single line break
            if (c == '\r' && i + 1 < source.Length && source[i + 1] == '\n')
            {
                i++;
            }

            starts.Add(i + 1);
        }

        return [.. starts];
    }
}
