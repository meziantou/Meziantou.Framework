using System.Runtime.InteropServices;

namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>The line (1-based) of a position of an input. The start of the line is negative when it precedes the input.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct HtmlLinePosition(int Position, int Line, int LineStart)
{
    /// <summary>Returns the same line in an input that starts <paramref name="offset"/> characters after this one.</summary>
    public HtmlLinePosition Move(int offset) => new(Position - offset, Line, LineStart - offset);
}

/// <summary>A parse error whose position is computed only when requested.</summary>
/// <param name="code">The code of the error.</param>
/// <param name="input">The characters of the input stream that the tokenizer reads.</param>
/// <param name="index">The index of the error in <paramref name="input"/>.</param>
/// <param name="inputOffset">The offset of <paramref name="input"/> in the input stream.</param>
/// <param name="firstLine">The line of the first characters of <paramref name="input"/>.</param>
internal readonly struct HtmlParseErrorInfo(string code, string input, int index, int inputOffset, HtmlLinePosition firstLine)
{
    public string Code => code;

    public HtmlParseError ToParseError(HtmlParseErrorLocator locator)
    {
        var (line, column) = locator.GetPosition(input, index, firstLine);
        return new HtmlParseError(code, inputOffset + index, line, column);
    }
}
