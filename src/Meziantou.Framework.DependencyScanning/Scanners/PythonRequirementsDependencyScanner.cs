using System.Runtime.InteropServices;
using System.Text;
using Meziantou.Framework.DependencyScanning.Internals;
using Meziantou.Framework.DependencyScanning.Locations;

namespace Meziantou.Framework.DependencyScanning.Scanners;

/// <summary>
/// Scans Python requirements and constraints files for PyPI packages pinned with <c>==</c>.
/// Files named <c>*requirements*.txt</c> or <c>*constraints*.txt</c> (for instance <c>requirements.txt</c>, <c>requirements-dev.txt</c> or <c>constraints.txt</c>),
/// their pip-tools <c>.in</c> counterparts (for instance <c>requirements.in</c>), and <c>*.txt</c> and <c>*.in</c> files in a <c>requirements</c> directory are scanned.
/// </summary>
public sealed class PythonRequirementsDependencyScanner : DependencyScanner
{
    protected internal override IReadOnlyCollection<DependencyType> SupportedDependencyTypes { get; } = [DependencyType.PyPi];

    protected override bool ShouldScanFileCore(CandidateFileContext context)
    {
        if (!context.HasExtension([".txt", ".in"], ignoreCase: true))
            return false;

        if (context.FileName.Contains("requirements", StringComparison.OrdinalIgnoreCase) || context.FileName.Contains("constraints", StringComparison.OrdinalIgnoreCase))
            return true;

        return Path.GetFileName(context.Directory.TrimEnd(['/', '\\'])).Equals("requirements", StringComparison.OrdinalIgnoreCase);
    }

    public override async ValueTask ScanAsync(ScanFileContext context)
    {
        using var sr = await StreamUtilities.CreateReaderAsync(context.Content, context.CancellationToken).ConfigureAwait(false);
        var lineNo = 0;

        // A line ending with a backslash, and without a comment, is joined with the next one. The parts are the lines of
        // the file that the logical line is made of.
        var logicalLine = new StringBuilder();
        var parts = new List<LinePart>();
        string? line;
        while ((line = await sr.ReadLineAsync(context.CancellationToken).ConfigureAwait(false)) is not null)
        {
            lineNo++;

            // As pip does, a line that is a comment stays a comment, whatever the previous line ends with
            if (parts.Count > 0 && line.StartsWith('#', StringComparison.Ordinal))
            {
                logicalLine.Append(' ');
            }

            parts.Add(new LinePart(logicalLine.Length, lineNo));

            var isContinued = line.AsSpan().TrimEnd().EndsWith('\\') && !HasComment(line);
            logicalLine.Append(isContinued ? line.AsSpan(0, line.LastIndexOf('\\', StringComparison.Ordinal)) : line);
            if (!isContinued)
            {
                ScanLogicalLine(context, logicalLine.ToString(), parts);
                logicalLine.Clear();
                parts.Clear();
            }
        }

        // The last line of the file ends with a backslash
        if (parts.Count > 0)
        {
            ScanLogicalLine(context, logicalLine.ToString(), parts);
        }
    }

    private void ScanLogicalLine(ScanFileContext context, string line, List<LinePart> parts)
    {
        if (!TryParseLine(line, out var nameIndex, out var nameLength, out var versionIndex, out var versionLength))
            return;

        context.ReportDependency(this, line.Substring(nameIndex, nameLength), line.Substring(versionIndex, versionLength), DependencyType.PyPi,
            nameLocation: CreateLocation(context, parts, nameIndex, nameLength),
            versionLocation: CreateLocation(context, parts, versionIndex, versionLength));
    }

    private static Location CreateLocation(ScanFileContext context, List<LinePart> parts, int index, int length)
    {
        var partIndex = parts.FindLastIndex(part => part.Start <= index);

        // A value split by a backslash is not at a single place of the file
        if (partIndex + 1 < parts.Count && parts[partIndex + 1].Start < index + length)
            return new NonUpdatableLocation(context);

        var part = parts[partIndex];
        return new TextLocation(context.FileSystem, context.FullPath, part.LineNumber, index - part.Start + 1, length);
    }

    private static bool HasComment(string line)
    {
        var index = -1;
        while ((index = line.IndexOf('#', index + 1, StringComparison.Ordinal)) >= 0)
        {
            if (index is 0 || line[index - 1] is ' ' or '\t')
                return true;
        }

        return false;
    }

    // name[extras] == version [; marker] [--option ...] [# comment]
    // https://pip.pypa.io/en/stable/reference/requirements-file-format/
    private static bool TryParseLine(string line, out int nameIndex, out int nameLength, out int versionIndex, out int versionLength)
    {
        nameIndex = nameLength = versionIndex = versionLength = 0;

        var index = SkipWhitespaces(line, 0);

        // https://packaging.python.org/en/latest/specifications/name-normalization/
        nameIndex = index;
        while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] is '.' or '_' or '-'))
        {
            index++;
        }

        nameLength = index - nameIndex;
        if (nameLength is 0 || !char.IsAsciiLetterOrDigit(line[nameIndex]) || !char.IsAsciiLetterOrDigit(line[index - 1]))
            return false;

        index = SkipWhitespaces(line, index);
        if (index < line.Length && line[index] is '[')
        {
            var endOfExtras = line.IndexOf(']', index, StringComparison.Ordinal);
            if (endOfExtras < 0)
                return false;

            index = SkipWhitespaces(line, endOfExtras + 1);
        }

        // Only exact pins (==) are reported. === (arbitrary equality) and other operators are not.
        if (index + 2 > line.Length || line[index] is not '=' || line[index + 1] is not '=')
            return false;

        index += 2;
        if (index < line.Length && line[index] is '=')
            return false;

        index = SkipWhitespaces(line, index);

        // https://packaging.python.org/en/latest/specifications/version-specifiers/
        versionIndex = index;
        while (index < line.Length && (char.IsAsciiLetterOrDigit(line[index]) || line[index] is '.' or '_' or '-' or '+' or '!' or '*'))
        {
            index++;
        }

        versionLength = index - versionIndex;
        if (versionLength is 0)
            return false;

        // ==1.2.* matches every version that starts with 1.2, so it is a range
        if (line.AsSpan(versionIndex, versionLength).Contains('*'))
            return false;

        var afterVersion = SkipWhitespaces(line, index);
        if (afterVersion >= line.Length)
            return true;

        var next = line[afterVersion];
        if (next is ';') // environment marker
            return true;

        // A comment or a per-requirement option (--hash=...) must be separated from the version by a whitespace
        if (afterVersion == index)
            return false;

        return next is '#' || line.AsSpan(afterVersion).StartsWith("--", StringComparison.Ordinal);

        static int SkipWhitespaces(string line, int index)
        {
            while (index < line.Length && line[index] is ' ' or '\t')
            {
                index++;
            }

            return index;
        }
    }

    /// <summary>A line of the file in a logical line.</summary>
    /// <param name="Start">The index of the first character of the line in the logical line.</param>
    /// <param name="LineNumber">The 1-based number of the line in the file.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct LinePart(int Start, int LineNumber);
}
