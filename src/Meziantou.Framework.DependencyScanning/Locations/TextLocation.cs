using Meziantou.Framework.DependencyScanning.Internals;

namespace Meziantou.Framework.DependencyScanning;

internal sealed class TextLocation : Location, ILocationLineInfo
{
    private static readonly char[] NewLineCharacters = ['\r', '\n'];

    public TextLocation(IFileSystem fileSystem, string filePath, int line, int column, int length)
        : base(fileSystem, filePath)
    {
        if (line < 1)
            throw new ArgumentException("line must be greater or equal to 1", nameof(line));

        if (column < 1)
            throw new ArgumentException("column must be greater or equal to 1", nameof(column));

        LineNumber = line;
        LinePosition = column;
        Length = length;
    }

    public int LineNumber { get; }

    public int LinePosition { get; private set; }

    public int Length { get; private set; }

    public override bool IsUpdatable => CanWriteFile;

    private protected override bool TracksWrittenValue => true;

    protected internal override async Task UpdateCoreAsync(string? oldValue, string newValue, CancellationToken cancellationToken)
    {
        if (newValue.IndexOfAny(NewLineCharacters) >= 0)
            throw new ArgumentException("New version contains a \\r or \\n", nameof(newValue));

        // The recorded span alone cannot tell whether the file still holds the dependency there
        if (oldValue is null)
            throw new DependencyScannerException("The value expected at the location is unknown, so the file cannot be updated safely. Provide the expected value.");

        var stream = FileSystem.OpenReadWrite(FilePath);
        try
        {
            var file = await StreamUtilities.ReadForUpdateAsync(stream, isXml: false, cancellationToken).ConfigureAwait(false);
            var content = file.Text;

            var lineMap = new TextLineMap(content);
            if (lineMap.GetLineStart(LineNumber) < 0)
                throw new DependencyScannerException("Dependency not found. File was probably modified since last scan.");

            // The locations that share the line follow the updates of each other, so the value is never searched elsewhere
            if (!HoldsValue(content, lineMap, oldValue))
                throw new DependencyScannerException($"Expected value not found at the location. File was probably modified since last scan.\nCurrent line: {GetLine(content, lineMap)}\nExpected value: {oldValue}");

            EnsureSiblingsHoldTheirValues((sibling, value) => sibling is not TextLocation location || location.HoldsValue(content, lineMap, value));

            // Line and Column are 1-based index.
            var column = LinePosition - 1;
            var start = lineMap.GetLineStart(LineNumber) + column;
            var updatedContent = string.Concat(content.AsSpan(0, start), newValue, content.AsSpan(start + oldValue.Length));
            await StreamUtilities.WriteForUpdateAsync(stream, file, updatedContent, cancellationToken).ConfigureAwait(false);

            Length = newValue.Length;
            SetCurrentValue(newValue);
            NotifyValueReplaced(column, oldValue, newValue);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private protected override void OnValueReplaced(Location other, int start, string oldValue, string newValue)
    {
        if (other is not TextLocation location || location.LineNumber != LineNumber || !string.Equals(location.FilePath, FilePath, StringComparison.Ordinal))
            return;

        if (TryFollowValue(LinePosition - 1, start, oldValue, newValue))
        {
            Length = newValue.Length;
        }
        else if (LinePosition - 1 >= start + oldValue.Length)
        {
            LinePosition += newValue.Length - oldValue.Length;
        }
    }

    private bool HoldsValue(string content, TextLineMap lineMap, string value)
    {
        var line = GetLine(content, lineMap);
        var column = LinePosition - 1;
        return column <= line.Length && line[column..].StartsWith(value, StringComparison.Ordinal);
    }

    private ReadOnlySpan<char> GetLine(string content, TextLineMap lineMap)
    {
        var lineStart = lineMap.GetLineStart(LineNumber);
        return lineStart < 0 ? [] : content.AsSpan(lineStart, TextLineMap.GetLineEnd(content, lineStart) - lineStart);
    }

    public override string ToString()
    {
        return string.Create(CultureInfo.InvariantCulture, $"{FilePath}:{LineNumber},{LinePosition}-{LinePosition + Length}");
    }

    internal static TextLocation FromIndex(IFileSystem fileSystem, string filePath, string text, int index, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(index, text.Length);

        return FromIndex(fileSystem, filePath, new TextLineMap(text), index, length);
    }

    /// <summary>Creates a location from an offset in a text whose line map was computed once, so that many locations in the same text cost O(log n) each.</summary>
    internal static TextLocation FromIndex(IFileSystem fileSystem, string filePath, TextLineMap lineMap, int index, int length)
    {
        // LineNumber and LinePosition are 1-based
        var (line, column) = lineMap.GetLinePosition(index);
        return new TextLocation(fileSystem, filePath, line, column, length);
    }
}
