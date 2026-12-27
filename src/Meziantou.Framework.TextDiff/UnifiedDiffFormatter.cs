using System.Text;

namespace Meziantou.Framework;

/// <summary>Writes a unified diff for a reader, such as in a log or an error message, with limits on its size.</summary>
/// <remarks>
/// The text may not be a valid patch: lines can be missing, cut or changed. To write a patch, use <see cref="UnifiedDiffFile.ToString"/>.
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.TextDiff.Tests/TextDiffTests.cs" ref:region="TextDiff_FormatUnifiedDiff" ref:dedent="true">
/// var diff = UnifiedDiff.Create("a\nb\nc\n", "A\nb\nC\nd\n");
///
/// var result = UnifiedDiffFormatter.Format(diff, new UnifiedDiffFormatOptions
/// {
///     Indentation = "  ",
///     NewLine = "\n",
///     IncludeFileNames = false,
///     MaxLines = 5,
///     MaxLineLength = 200,
///     EscapeControlCharacters = true,
/// });
///
/// Assert.Equal(
///     "  @@ -1,3 +1,4 @@\n" +
///     "  -a\n" +
///     "  +A\n" +
///     "   b\n" +
///     "  -c\n",
///     result.Text);
/// Assert.Equal(5, result.LineCount);
/// Assert.Equal(2, result.HiddenChangeCount); // "+C" and "+d"
/// </code>
/// </example>
public static class UnifiedDiffFormatter
{
    // The number of characters kept before the first difference of a line that is too long, at most
    private const int MaxLeadingLength = 40;

    /// <summary>Writes a diff.</summary>
    /// <param name="diff">The diff to write.</param>
    /// <param name="options">The limits and the content of the lines. By default, the text is the one of <see cref="UnifiedDiffFile.ToString"/>, with the line endings of the platform.</param>
    /// <returns>The text, and what it does not show.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="diff"/> is <see langword="null"/>, or a text of <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><see cref="UnifiedDiffFormatOptions.MaxLines"/> is negative, or <see cref="UnifiedDiffFormatOptions.MaxLineLength"/> is not positive.</exception>
    public static UnifiedDiffFormatResult Format(UnifiedDiffFile diff, UnifiedDiffFormatOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(diff);

        options ??= new UnifiedDiffFormatOptions();
        ArgumentNullException.ThrowIfNull(options.Indentation, nameof(options));
        ArgumentNullException.ThrowIfNull(options.NewLine, nameof(options));
        if (options.MaxLines < 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxLines, $"'{nameof(UnifiedDiffFormatOptions.MaxLines)}' must not be negative.");

        if (options.MaxLineLength <= 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxLineLength, $"'{nameof(UnifiedDiffFormatOptions.MaxLineLength)}' must be positive.");

        var maxLines = options.MaxLines ?? int.MaxValue;
        var maxLineLength = options.MaxLineLength ?? int.MaxValue;
        var builder = new StringBuilder();
        var lineCount = 0;
        var hiddenChangeCount = 0;
        var isTruncated = false;
        var deletedLines = new HashSet<string>(StringComparer.Ordinal);
        var insertedLines = new HashSet<string>(StringComparer.Ordinal);
        for (var hunkIndex = 0; hunkIndex < diff.Hunks.Count; hunkIndex++)
        {
            var hunk = diff.Hunks[hunkIndex];
            var headerLineCount = hunkIndex is 0 && options.IncludeFileNames ? 3 : 1;
            var visibleStarts = isTruncated ? [] : GetVisibleStarts(hunk.Lines, maxLineLength);
            for (var i = 0; i < hunk.Lines.Count; i++)
            {
                var line = hunk.Lines[i];
                var hasLineFeed = UnifiedDiff.EndsWithLineFeed(line.Text);

                // A line and its marker are not separated, as the line would then seem to end with a line feed
                var requiredLineCount = (i is 0 ? headerLineCount : 0) + (hasLineFeed ? 1 : 2);
                isTruncated = isTruncated || requiredLineCount > maxLines - lineCount;
                if (isTruncated)
                {
                    if (line.Operation is not TextDiffOperation.Equal)
                    {
                        hiddenChangeCount++;
                    }

                    continue;
                }

                if (i is 0)
                {
                    AppendHeader(builder, diff, hunk, options, includeFileNames: headerLineCount > 1);
                }

                var text = hasLineFeed ? line.Text[..^1] : line.Text;
                builder.Append(options.Indentation).Append(UnifiedDiff.GetPrefix(line.Operation));
                AppendText(builder, text, visibleStarts[i], maxLineLength, options.EscapeControlCharacters);
                builder.Append(options.NewLine);
                if (!hasLineFeed)
                {
                    builder.Append(options.Indentation).Append(UnifiedDiff.NoNewLineMarker).Append(options.NewLine);
                }

                lineCount += requiredLineCount;
                if (line.Operation is TextDiffOperation.Delete)
                {
                    deletedLines.Add(text);
                }
                else if (line.Operation is TextDiffOperation.Insert)
                {
                    insertedLines.Add(text);
                }
            }

            // A patch can have a hunk without lines, such as "@@ -0,0 +0,0 @@"
            if (hunk.Lines.Count is 0)
            {
                isTruncated = isTruncated || headerLineCount > maxLines - lineCount;
                if (!isTruncated)
                {
                    AppendHeader(builder, diff, hunk, options, includeFileNames: headerLineCount > 1);
                    lineCount += headerLineCount;
                }
            }
        }

        return new UnifiedDiffFormatResult(builder.ToString(), lineCount, hiddenChangeCount, HasLinesDifferingOnlyByTrailingWhitespace(deletedLines, insertedLines));
    }

    private static void AppendHeader(StringBuilder builder, UnifiedDiffFile diff, UnifiedDiffHunk hunk, UnifiedDiffFormatOptions options, bool includeFileNames)
    {
        if (includeFileNames)
        {
            // The control characters of a name are already escaped
            builder.Append(options.Indentation).Append("--- ");
            UnifiedDiffFileName.Append(builder, diff.OldFileName);
            builder.Append(options.NewLine).Append(options.Indentation).Append("+++ ");
            UnifiedDiffFileName.Append(builder, diff.NewFileName);
            builder.Append(options.NewLine);
        }

        builder.Append(options.Indentation);
        AppendText(builder, hunk.Header, start: 0, maxLength: int.MaxValue, options.EscapeControlCharacters);
        builder.Append(options.NewLine);
    }

    /// <summary>
    /// Gets the index of the first character to show of each line. It is not 0 when a line is too long, such as a minified
    /// file: the lines deleted and inserted at the same place are cut a little before their first difference.
    /// </summary>
    private static int[] GetVisibleStarts(IReadOnlyList<UnifiedDiffLine> lines, int maxLineLength)
    {
        var result = new int[lines.Count];
        if (maxLineLength is int.MaxValue)
            return result;

        var leadingLength = Math.Min(MaxLeadingLength, maxLineLength / 5);
        var deleted = new List<int>();
        var inserted = new List<int>();
        for (var i = 0; i <= lines.Count; i++)
        {
            if (i < lines.Count && lines[i].Operation is not TextDiffOperation.Equal)
            {
                (lines[i].Operation is TextDiffOperation.Delete ? deleted : inserted).Add(i);
                continue;
            }

            for (var j = 0; j < Math.Min(deleted.Count, inserted.Count); j++)
            {
                var oldLine = lines[deleted[j]].Text;
                var newLine = lines[inserted[j]].Text;
                if (Math.Max(GetLength(oldLine), GetLength(newLine)) > maxLineLength)
                {
                    var start = Math.Max(0, oldLine.AsSpan().CommonPrefixLength(newLine) - leadingLength);
                    result[deleted[j]] = start;
                    result[inserted[j]] = start;
                }
            }

            deleted.Clear();
            inserted.Clear();
        }

        return result;

        static int GetLength(string line) => UnifiedDiff.EndsWithLineFeed(line) ? line.Length - 1 : line.Length;
    }

    private static void AppendText(StringBuilder builder, string text, int start, int maxLength, bool escapeControlCharacters)
    {
        start = Math.Min(start, text.Length);
        if (IsInSurrogatePair(text, start))
        {
            start--;
        }

        var end = text.Length - start <= maxLength ? text.Length : start + maxLength;
        if (IsInSurrogatePair(text, end))
        {
            end--;
        }

        if (start > 0)
        {
            builder.Append('…');
        }

        var visibleText = text.AsSpan(start, end - start);
        if (escapeControlCharacters)
        {
            foreach (var c in visibleText)
            {
                builder.Append(c switch
                {
                    '\t' => c,
                    < ' ' => (char)('\u2400' + c),
                    '\u007F' => '\u2421',
                    _ => c,
                });
            }
        }
        else
        {
            builder.Append(visibleText);
        }

        if (end < text.Length)
        {
            builder.Append('…');
        }
    }

    private static bool IsInSurrogatePair(string text, int index) => index > 0 && index < text.Length && char.IsSurrogatePair(text[index - 1], text[index]);

    private static bool HasLinesDifferingOnlyByTrailingWhitespace(HashSet<string> deletedLines, HashSet<string> insertedLines)
    {
        var trimmedDeletedLines = deletedLines.Select(static line => line.TrimEnd()).ToHashSet(StringComparer.Ordinal);
        return insertedLines.Any(line => !deletedLines.Contains(line) && trimmedDeletedLines.Contains(line.TrimEnd()));
    }
}
