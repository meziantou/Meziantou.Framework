using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.FileReferencer;

/// <summary>A file that contains references.</summary>
internal sealed class ReferenceDocument
{
    private readonly string _filePath;
    private readonly string _content;
    private readonly Parser _parser;
    private readonly List<Block> _blocks;
    private readonly List<ReferenceMatch> _unclosedReferences;

    private ReferenceDocument(string filePath, string content, Parser parser, List<Block> blocks, List<ReferenceMatch> unclosedReferences)
    {
        _filePath = filePath;
        _content = content;
        _parser = parser;
        _blocks = blocks;
        _unclosedReferences = unclosedReferences;
    }

    /// <returns><see langword="null"/> if the file does not contain references</returns>
    public static ReferenceDocument? TryParse(string filePath, string content)
    {
        var hasMarkers = content.Contains("ref:", StringComparison.OrdinalIgnoreCase) || content.Contains("reference:", StringComparison.OrdinalIgnoreCase);
        var hasXmlDocReferences = HasXmlDocReferences(filePath, content);
        if (!hasMarkers && !hasXmlDocReferences)
            return null;

        var parser = Parser.Get(filePath);
        var markers = hasMarkers ? parser.FindMarkers(content) : [];
        if (markers.Count == 0 && !hasXmlDocReferences)
            return null;

        var lines = new List<Line>();
        var offset = 0;
        foreach (var (line, eol) in content.SplitLines())
        {
            lines.Add(new Line(offset, line.Length, eol));
            offset += line.Length + eol.Length;
        }

        var blocks = new List<Block>();
        var unclosedReferences = new List<ReferenceMatch>();
        var textStart = 0;
        var textStartLine = 0;
        foreach (var marker in markers)
        {
            // The marker is in the content of a region, so it will be replaced
            if (marker.StartLine < textStartLine)
                continue;

            if (marker.EndLine is not { } endLine)
            {
                unclosedReferences.Add(marker.Match);
                continue;
            }

            // The markers are part of the text
            var startLine = lines[marker.StartLine];
            blocks.Add(new Block(textStart, startLine.End, textStartLine, Match: null, MarkerLine: default));
            blocks.Add(new Block(startLine.End, lines[endLine].Start, marker.StartLine + 1, marker.Match, startLine));
            textStart = lines[endLine].Start;
            textStartLine = endLine;
        }

        blocks.Add(new Block(textStart, content.Length, textStartLine, Match: null, MarkerLine: default));
        return new ReferenceDocument(filePath, content, parser, blocks, unclosedReferences);
    }

    private static bool HasXmlDocReferences(string filePath, string content) => XmlDocReferenceUpdater.IsSupported(filePath) && content.Contains(XmlDocReferenceUpdater.NamespaceUri, StringComparison.Ordinal);

    /// <summary>Gets the path or the URL of the file that each reference loads. A file is listed several times when several references load it.</summary>
    public async Task<IReadOnlyCollection<string>> GetReferencesAsync()
    {
        var result = new List<string>();
        foreach (var block in _blocks)
        {
            if (block.Match is not null)
            {
                result.Add(block.Match.Reference);
            }
            else if (XmlDocReferenceUpdater.IsSupported(_filePath))
            {
                await XmlDocReferenceUpdater.UpdateAsync(_filePath, _content[block.Start..block.End], EndOfLineOption.Auto, (_, reference, _) =>
                {
                    result.Add(reference);
                    throw new ReferenceException("Only the reference is needed");
                }, TextWriter.Null, TextWriter.Null, CancellationToken.None);
            }
        }

        return result;
    }

    /// <summary>Gets the content of the file after updating the references. The content of a reference that has an error does not change.</summary>
    /// <param name="defaultEol">End of line option to use when a reference does not specify one</param>
    /// <param name="loadContent">Gets the content of a referenced file from the path of the file containing the reference and the reference</param>
    public async Task<(string Content, bool HasErrors)> RenderAsync(EndOfLineOption defaultEol, Func<string, string, CancellationToken, Task<string>> loadContent, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        var hasErrors = false;
        foreach (var match in _unclosedReferences)
        {
            error.WriteLine($"Error in file {_filePath}: cannot update reference {match.Reference}: the end marker is missing");
            hasErrors = true;
        }

        var result = new StringBuilder(_content.Length);
        foreach (var block in _blocks)
        {
            var content = _content[block.Start..block.End];
            if (block.Match is null)
            {
                if (XmlDocReferenceUpdater.IsSupported(_filePath))
                {
                    var xmlDocResult = await XmlDocReferenceUpdater.UpdateAsync(_filePath, content, defaultEol, loadContent, output, error, cancellationToken, block.StartLine);
                    content = xmlDocResult.Content;
                    hasErrors |= xmlDocResult.HasErrors;
                }

                result.Append(content);
                continue;
            }

            output.WriteLine($"Found start reference: {block.Match.Reference} in file {_filePath}");
            try
            {
                var newContent = await ReferenceRenderer.RenderAsync(_filePath, block.Match, block.MarkerLine.Eol, defaultEol, loadContent, cancellationToken);
                ThrowIfContentHasMarkers(block, newContent);
                content = newContent;
            }
            catch (ReferenceException ex)
            {
                // Keep the existing content of the reference
                error.WriteLine($"Error in file {_filePath}: cannot update reference {block.Match.Reference}: {ex.Message}");
                hasErrors = true;
            }

            result.Append(content);
        }

        return (result.ToString(), hasErrors);
    }

    /// <summary>Checks that the next run finds the same end marker. Otherwise, it would insert the content again, or lose the end of the file.</summary>
    private void ThrowIfContentHasMarkers(Block block, string newContent)
    {
        var endMarker = _content.AsSpan(block.End);
        var endMarkerLength = endMarker.IndexOfAny('\r', '\n');
        if (endMarkerLength >= 0)
        {
            endMarker = endMarker[..endMarkerLength];
        }

        var startMarker = _content.AsSpan(block.MarkerLine.Start, block.MarkerLine.Length + block.MarkerLine.Eol.Length);
        var text = string.Concat(startMarker, newContent, endMarker);
        var lastLine = -1;
        foreach (var _ in text.SplitLines())
        {
            lastLine++;
        }

        if (_parser.FindMarkers(text)[0].EndLine != lastLine)
            throw new ReferenceException("The referenced content contains the marker of a reference, or a region that is not balanced, so the next run could not find the end of the reference.");
    }

    /// <summary>A part of the file: the content of a reference, or the text between two references when <paramref name="Match"/> is <see langword="null"/>.</summary>
    /// <param name="Start">Offset of the first character</param>
    /// <param name="End">Offset after the last character</param>
    /// <param name="StartLine">0-based index of the first line</param>
    /// <param name="MarkerLine">Line of the start marker of the reference</param>
    private sealed record Block(int Start, int End, int StartLine, ReferenceMatch? Match, Line MarkerLine);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Line(int Start, int Length, string Eol)
    {
        public int End => Start + Length + Eol.Length;
    }
}
