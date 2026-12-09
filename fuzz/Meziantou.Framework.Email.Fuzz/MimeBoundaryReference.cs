namespace Meziantou.Framework.Email.Internals;

/// <summary>
/// The line-by-line search of the delimiter lines of a multipart that <see cref="MimeParser"/> used before it searched the
/// delimiter in the whole content. The fuzz targets and the unit tests compare <see cref="MimeParser.FindDelimiterLine"/> with it.
/// </summary>
internal static class MimeBoundaryReference
{
    /// <summary>Gets the delimiter lines (start, end after the line break, close delimiter), until the close delimiter, then the position where the search stops.</summary>
    public static (List<(int LineStart, int Next, bool IsClose)> Lines, int Position) Scan(ReadOnlySpan<byte> span, ReadOnlySpan<byte> delimiter)
    {
        var lines = new List<(int LineStart, int Next, bool IsClose)>();
        var position = 0;
        var closed = false;
        while (position < span.Length && !closed)
        {
            var lineStart = position;
            var lineEnd = span[position..].IndexOf((byte)'\n');
            var next = lineEnd < 0 ? span.Length : position + lineEnd + 1;
            var line = span[lineStart..(lineEnd < 0 ? span.Length : position + lineEnd)];
            position = next;
            if (!line.StartsWith(delimiter))
            {
                continue;
            }

            var rest = line[delimiter.Length..];
            var isClose = rest.StartsWith("--"u8);
            if (isClose)
            {
                rest = rest[2..];
            }

            if (!rest.TrimEnd(" \t\r"u8).IsEmpty)
            {
                continue;
            }

            lines.Add((lineStart, next, isClose));
            closed = isClose;
        }

        return (lines, position);
    }

    /// <summary>Gets the same as <see cref="Scan"/> with <see cref="MimeParser.FindDelimiterLine"/>, as <see cref="MimeParser"/> calls it.</summary>
    public static (List<(int LineStart, int Next, bool IsClose)> Lines, int Position) ScanWithParser(ReadOnlySpan<byte> span, ReadOnlySpan<byte> delimiter)
    {
        var lines = new List<(int LineStart, int Next, bool IsClose)>();
        var position = 0;
        var closed = false;
        while (!closed && MimeParser.FindDelimiterLine(span, delimiter, ref position, out var lineStart, out var isClose))
        {
            lines.Add((lineStart, position, isClose));
            closed = isClose;
        }

        return (lines, position);
    }
}
