using System.Runtime.InteropServices;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>A change of a source file: the text between two positions was replaced.</summary>
/// <param name="Start">The start of the replaced text, which is the same in both versions of the file.</param>
/// <param name="OldEnd">The end of the replaced text, in the previous version of the file.</param>
/// <param name="NewEnd">The end of the new text, in the new version of the file.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct SourceFileEdit(LinePosition Start, LinePosition OldEnd, LinePosition NewEnd)
{
    /// <summary>Returns the smallest edit that changes a part of a text into another text.</summary>
    /// <param name="oldText">The previous text.</param>
    /// <param name="newText">The new text, which is the previous one with <paramref name="oldSpan"/> replaced by <paramref name="replacement"/>.</param>
    public static SourceFileEdit Create(SourceText oldText, SourceText newText, TextSpan oldSpan, string replacement)
    {
        var replaced = oldText.ToString(oldSpan);
        var prefixLength = replaced.AsSpan().CommonPrefixLength(replacement);
        var maxSuffixLength = Math.Min(replaced.Length, replacement.Length) - prefixLength;
        var suffixLength = 0;
        while (suffixLength < maxSuffixLength && replaced[^(suffixLength + 1)] == replacement[^(suffixLength + 1)])
        {
            suffixLength++;
        }

        return new SourceFileEdit(
            oldText.Lines.GetLinePosition(oldSpan.Start + prefixLength),
            oldText.Lines.GetLinePosition(oldSpan.End - suffixLength),
            newText.Lines.GetLinePosition(oldSpan.Start + replacement.Length - suffixLength));
    }

    /// <summary>Returns the position in the new version of the file of a position of the previous version, or <see langword="null"/> when it is in the replaced text.</summary>
    public LinePosition? Map(LinePosition position)
    {
        if (position < Start)
            return position;

        return position >= OldEnd ? Shift(position) : null;
    }

    /// <summary>Returns the first position of the new version of the file that a text at this position, or after it, may have.</summary>
    public LinePosition MapStart(LinePosition position) => Map(position) ?? NewEnd;

    /// <summary>Returns the last position of the new version of the file that a text at this position, or before it, may have.</summary>
    public LinePosition MapEnd(LinePosition position) => Map(position) ?? Start;

    private LinePosition Shift(LinePosition position)
    {
        if (position.Line != OldEnd.Line)
            return new LinePosition(position.Line - OldEnd.Line + NewEnd.Line, position.Character);

        // int.MaxValue is the end of a line, whatever its length
        var character = position.Character == int.MaxValue ? int.MaxValue : position.Character - OldEnd.Character + NewEnd.Character;
        return new LinePosition(NewEnd.Line, character);
    }
}
