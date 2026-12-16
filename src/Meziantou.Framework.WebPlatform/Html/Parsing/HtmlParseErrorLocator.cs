namespace Meziantou.Framework.WebPlatform.Html.Parsing;

/// <summary>
/// Computes the line and column of the parse errors of one parser. The starts of the lines are found once, as the errors
/// move forward in the input, so that the documents that contain many errors are processed in linear time.
/// </summary>
internal sealed class HtmlParseErrorLocator
{
    private readonly List<int> _lineStarts = [0];
    private string? _input;
    private int _scannedUpTo;

    public (int Line, int Column) GetPosition(string input, int offset)
    {
        // The input changes when characters are inserted by document.write()
        if (!ReferenceEquals(input, _input))
        {
            _input = input;
            _lineStarts.Clear();
            _lineStarts.Add(0);
            _scannedUpTo = 0;
        }

        var end = Math.Clamp(offset, 0, input.Length);
        for (var i = _scannedUpTo; i < end; i++)
        {
            var c = input[i];
            if (c == '\n' || (c == '\r' && (i + 1 >= input.Length || input[i + 1] != '\n')))
            {
                _lineStarts.Add(i + 1);
            }
        }

        _scannedUpTo = Math.Max(_scannedUpTo, end);

        // The last line that starts at or before the offset
        var index = _lineStarts.BinarySearch(end);
        if (index < 0)
        {
            index = ~index - 1;
        }

        // Columns count UTF-16 code units; the carriage return of a CRLF pair is not counted
        var lineStart = _lineStarts[index];
        var column = end - lineStart + 1;
        if (end > lineStart && input[end - 1] == '\r')
        {
            column--;
        }

        return (index + 1, column);
    }
}
