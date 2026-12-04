using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Glsl;

/// <summary>The kind of a token.</summary>
internal enum GlslTokenKind : byte
{
    EndOfFile,
    Identifier,
    Number,
    Punctuator,
}

/// <summary>A token of the preprocessor and of the parser.</summary>
internal struct GlslToken
{
    public GlslTokenKind Kind;
    public string Text;
    public int Line;
    public int File;
    public bool LeadingSpace;

    /// <summary>The token names a macro that must not be expanded (it was found during its own expansion).</summary>
    public bool NoExpand;

    public GlslToken(GlslTokenKind kind, string text, int line, int file, bool leadingSpace)
    {
        Kind = kind;
        Text = text;
        Line = line;
        File = file;
        LeadingSpace = leadingSpace;
    }

    public readonly bool Is(string text) => Kind == GlslTokenKind.Punctuator && Text == text;

    public override readonly string ToString() => Text;
}

/// <summary>The exception that stops a compilation at the first error (the error is in the diagnostics).</summary>
[SuppressMessage("Design", "CA1064:Exceptions should be public", Justification = "Internal control flow of the compiler, never escapes it")]
[SuppressMessage("Design", "CA1032:Implement standard exception constructors", Justification = "Internal control flow of the compiler")]
internal sealed class GlslCompileException : Exception
{
    public GlslCompileException(string message)
        : base(message)
    {
    }
}

/// <summary>Collects the errors and the warnings of a compilation, formatted as the info logs of ANGLE.</summary>
internal sealed class GlslDiagnostics
{
    private readonly StringBuilder _log = new();

    public bool HasErrors { get; private set; }

    public string Log => _log.ToString();

    public void Warning(int file, int line, string token, string message)
    {
        _log.Append("WARNING: ").Append(file.ToString(CultureInfo.InvariantCulture)).Append(':').Append(line.ToString(CultureInfo.InvariantCulture))
            .Append(": '").Append(Truncate(token)).Append("' : ").Append(message).Append('\n');
    }

    public void Error(int file, int line, string token, string message)
    {
        HasErrors = true;
        _log.Append("ERROR: ").Append(file.ToString(CultureInfo.InvariantCulture)).Append(':').Append(line.ToString(CultureInfo.InvariantCulture))
            .Append(": '").Append(Truncate(token)).Append("' : ").Append(message).Append('\n');
    }

    /// <summary>Reports an error and stops the compilation.</summary>
    [DoesNotReturn]
    public void Fail(int file, int line, string token, string message)
    {
        Error(file, line, token, message);
        throw new GlslCompileException(message);
    }

    /// <summary>Reports an error without location and stops the compilation.</summary>
    [DoesNotReturn]
    public void Fail(string message)
    {
        HasErrors = true;
        _log.Append("ERROR: ").Append(message).Append('\n');
        throw new GlslCompileException(message);
    }

    private static string Truncate(string token) => token.Length > 64 ? token[..64] : token;
}
