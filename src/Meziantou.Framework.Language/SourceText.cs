using System.Collections.Immutable;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Language;

/// <summary>Represents immutable source text with line information and text-change application helpers.</summary>
public sealed class SourceText
{
    // The lines are built the first time they are asked for: parsing a text does not need them, and they copy the text
    private TextLine[]? _lines;

    private SourceText(string text)
    {
        Text = text;
    }

    public string Text { get; }
    public int Length => Text.Length;
    public ImmutableArray<TextLine> Lines => ImmutableCollectionsMarshal.AsImmutableArray(GetLines());

    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public static SourceText From(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        return new SourceText(text);
    }

    /// <summary>Returns this text with <paramref name="changes"/> applied to it.</summary>
    /// <remarks>
    /// <para>
    /// The span of every change is a span of this text, whatever the other changes do, so the changes can come in any order.
    /// A change reaching past the end of this text is ignored.
    /// </para>
    /// <para>
    /// The texts inserted at the same position are written in the order they are given, and before the text of a change that
    /// replaces what follows that position.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentNullException"><paramref name="changes"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Two of the changes overlap.</exception>
    public SourceText WithChanges(IEnumerable<TextChange> changes)
    {
        ArgumentNullException.ThrowIfNull(changes);

        // The sort is stable, and puts an insertion before the change that replaces the text at the same position
        var ordered = changes.Where(change => change.Span.End <= Text.Length).OrderBy(change => change.Span).ToArray();
        if (ordered.Length == 0)
            return this;

        var length = Text.Length;
        var position = 0;
        foreach (var change in ordered)
        {
            if (change.Span.Start < position)
                throw new ArgumentException($"The change at {change.Span} overlaps another change.", nameof(changes));

            length = checked(length - change.Span.Length + (change.NewText?.Length ?? 0));
            position = change.Span.End;
        }

        // Written in place: the text is copied once, whatever its size
        return new SourceText(string.Create(length, (Text, Changes: ordered), static (destination, state) =>
        {
            var remaining = destination;
            var position = 0;
            foreach (var change in state.Changes)
            {
                Append(ref remaining, state.Text.AsSpan(position, change.Span.Start - position));
                Append(ref remaining, change.NewText);
                position = change.Span.End;
            }

            Append(ref remaining, state.Text.AsSpan(position));
        }));

        static void Append(ref Span<char> destination, ReadOnlySpan<char> text)
        {
            text.CopyTo(destination);
            destination = destination[text.Length..];
        }
    }

    /// <summary>Gets the line containing the specified character position.</summary>
    /// <remarks>
    /// <paramref name="position"/> may be <see cref="Length"/>, which is where a span that runs to the end of the
    /// text finishes; anything past that indexes no character and is rejected rather than reported as the last line.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="position"/> is negative or past the end.</exception>
    public TextLine GetLine(int position)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(position);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(position, Length);

        // A line's End stops before its line break, so a position is matched against where the next line starts
        // instead. Testing against End would put the second half of a CRLF on the following line. The answer is
        // therefore the last line that starts at or before the position.
        var low = 0;
        var lines = GetLines();
        var high = lines.Length - 1;
        while (low < high)
        {
            var middle = low + ((high - low + 1) / 2);
            if (lines[middle].Start <= position)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        return lines[low];
    }

    /// <summary>Returns the characters covered by <paramref name="span"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="span"/> reaches past the end of the text.</exception>
    public string ToString(TextSpan span)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(span.End, Text.Length, nameof(span));

        return Text.Substring(span.Start, span.Length);
    }

    /// <summary>Returns the text covered by <paramref name="span"/> as its own <see cref="SourceText"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="span"/> reaches past the end of the text.</exception>
    public SourceText GetSubText(TextSpan span) => From(ToString(span));

    /// <summary>
    /// Describes how <paramref name="oldText"/> was changed to produce this text, as spans of <paramref name="oldText"/>.
    /// </summary>
    /// <remarks>
    /// The result is derived from the two texts alone, by trimming the common prefix and the common suffix, so it is
    /// always a single range. It does not attempt to recover the individual edits that were originally applied.
    /// </remarks>
    /// <returns>An empty list when the texts are equal, otherwise the single range covering everything that differs.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="oldText"/> is <see langword="null"/>.</exception>
    public ImmutableArray<TextChangeRange> GetChangeRanges(SourceText oldText)
    {
        ArgumentNullException.ThrowIfNull(oldText);

        if (ReferenceEquals(this, oldText))
            return [];

        var oldSpan = oldText.Text.AsSpan();
        var newSpan = Text.AsSpan();
        if (oldSpan.SequenceEqual(newSpan))
            return [];

        var prefix = oldSpan.CommonPrefixLength(newSpan);

        // Never split a surrogate pair: neither half is text on its own, so an edit that changes one of them changes
        // the character both belong to.
        if (prefix > 0 && char.IsHighSurrogate(oldSpan[prefix - 1]))
        {
            prefix--;
        }

        var maxSuffix = Math.Min(oldSpan.Length, newSpan.Length) - prefix;
        var suffix = 0;

        // Whole blocks first: comparing them is vectorized
        const int BlockLength = 256;
        while (maxSuffix - suffix >= BlockLength
            && oldSpan.Slice(oldSpan.Length - suffix - BlockLength, BlockLength).SequenceEqual(newSpan.Slice(newSpan.Length - suffix - BlockLength, BlockLength)))
        {
            suffix += BlockLength;
        }

        while (suffix < maxSuffix && oldSpan[^(suffix + 1)] == newSpan[^(suffix + 1)])
        {
            suffix++;
        }

        if (suffix > 0 && char.IsLowSurrogate(oldSpan[^suffix]))
        {
            suffix--;
        }

        var changedOldSpan = TextSpan.FromBounds(prefix, oldSpan.Length - suffix);

        return [new TextChangeRange(changedOldSpan, newSpan.Length - suffix - prefix)];
    }

    public override string ToString() => Text;

    // Two threads may both build the lines: they build the same ones, and either result can be kept
    private TextLine[] GetLines() => _lines ??= BuildLines(Text);

    private static TextLine[] BuildLines(string text)
    {
        if (text.Length == 0)
            return [new TextLine(0, 0, 0, string.Empty)];

        var lines = new List<TextLine>();
        var lineNumber = 0;
        var lineStart = 0;
        while (text.AsSpan(lineStart).IndexOfAny('\r', '\n') is var length and >= 0)
        {
            var lineEnd = lineStart + length;
            lines.Add(new TextLine(lineNumber, lineStart, lineEnd, text[lineStart..lineEnd]));
            lineNumber++;
            lineStart = lineEnd + GetLineBreakLength(text, lineEnd);
        }

        lines.Add(new TextLine(lineNumber, lineStart, text.Length, text[lineStart..]));

        return [.. lines];
    }

    internal static int GetLineBreakLength(string text, int index)
    {
        var current = text[index];
        if (current == '\r')
            return index + 1 < text.Length && text[index + 1] == '\n' ? 2 : 1;

        return current == '\n' ? 1 : 0;
    }
}
