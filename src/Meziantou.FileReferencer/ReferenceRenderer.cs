using System.Globalization;
using System.Text;

namespace Meziantou.FileReferencer;

internal static class ReferenceRenderer
{
    private static readonly Dictionary<string, string> LanguageByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".bat"] = "batch",
        [".c"] = "c",
        [".cmd"] = "batch",
        [".cpp"] = "cpp",
        [".cs"] = "csharp",
        [".csproj"] = "xml",
        [".cshtml"] = "cshtml",
        [".css"] = "css",
        [".editorconfig"] = "ini",
        [".fs"] = "fsharp",
        [".fsproj"] = "xml",
        [".go"] = "go",
        [".h"] = "c",
        [".hpp"] = "cpp",
        [".htm"] = "html",
        [".html"] = "html",
        [".ini"] = "ini",
        [".java"] = "java",
        [".js"] = "javascript",
        [".json"] = "json",
        [".json5"] = "json5",
        [".jsx"] = "jsx",
        [".kt"] = "kotlin",
        [".less"] = "less",
        [".md"] = "markdown",
        [".props"] = "xml",
        [".ps1"] = "powershell",
        [".psm1"] = "powershell",
        [".py"] = "python",
        [".razor"] = "razor",
        [".rb"] = "ruby",
        [".rs"] = "rust",
        [".scss"] = "scss",
        [".sh"] = "bash",
        [".sql"] = "sql",
        [".swift"] = "swift",
        [".targets"] = "xml",
        [".toml"] = "toml",
        [".ts"] = "typescript",
        [".tsx"] = "tsx",
        [".vb"] = "vbnet",
        [".vbproj"] = "xml",
        [".xaml"] = "xml",
        [".xml"] = "xml",
        [".yaml"] = "yaml",
        [".yml"] = "yaml",
    };

    /// <summary>
    /// Generates the content to insert between the reference markers.
    /// </summary>
    /// <param name="filePath">Path of the file containing the reference</param>
    /// <param name="match">The reference</param>
    /// <param name="markerEol">End of line of the start marker</param>
    /// <param name="defaultEol">End of line option to use when the reference does not specify one</param>
    /// <param name="loadContent">Gets the content of a referenced file from the path of the file containing the reference and the reference</param>
    /// <exception cref="ReferenceException">The reference is invalid</exception>
    public static async Task<string> RenderAsync(string filePath, ReferenceMatch match, string markerEol, EndOfLineOption defaultEol, Func<string, string, CancellationToken, Task<string>> loadContent, CancellationToken cancellationToken)
    {
        if (markerEol.Length == 0)
        {
            markerEol = Environment.NewLine;
        }

        var (lines, linkRange) = await GetContentAsync(filePath, match, loadContent, cancellationToken);
        var eolOption = match.EndOfLine ?? defaultEol;
        var targetEol = GetEndOfLine(eolOption, markerEol);

        var output = new List<SourceLine>(lines.Count + 4);
        string? fence = null;
        if (match.Format is ReferenceFormat.MarkdownFencedCodeBlock)
        {
            fence = new string('`', Math.Max(3, GetLongestBacktickRun(lines) + 1));
            var language = match.Language ?? InferLanguage(match.Reference);
            if (string.Equals(language, ReferenceMatch.LanguageNone, StringComparison.OrdinalIgnoreCase))
            {
                language = null;
            }

            output.Add(new SourceLine(fence + language, targetEol));
        }

        foreach (var line in lines)
        {
            output.Add(line with { Eol = GetLineEndOfLine(line, eolOption, targetEol) });
        }

        if (fence is not null)
        {
            output.Add(new SourceLine(fence, targetEol));
        }

        if (match.SourceLink is not null)
        {
            var url = await GetSourceLinkAsync(filePath, match, linkRange, cancellationToken);
            output.Add(new SourceLine("", targetEol));
            output.Add(new SourceLine($"[source code]({url})", targetEol));
        }

        // Match indentation (e.g. json, yaml, markdown lists)
        var updateIndentation = (match.UpdateIndentation ?? true) && !string.IsNullOrEmpty(match.Indentation);
        var result = new StringBuilder();
        var previousEol = markerEol;
        foreach (var line in output)
        {
            var text = line.Text;
            if (updateIndentation)
            {
                text = string.IsNullOrWhiteSpace(text) ? "" : match.Indentation + text;
            }

            // A line feed that follows a carriage return would be a part of the same end of line, instead of an empty line
            var eol = previousEol == "\r" && text.Length == 0 && line.Eol == "\n" ? "\r\n" : line.Eol;
            result.Append(text).Append(eol);
            previousEol = eol;
        }

        return result.ToString();
    }

    /// <summary>
    /// Gets the selected lines of the referenced file, after applying the <c>lines</c>, <c>region</c>, <c>dedent</c>, and <c>trim-final-lines</c> options.
    /// </summary>
    /// <returns>The selected lines, and the range of the selected lines in the original file when only part of the file is selected</returns>
    /// <exception cref="ReferenceException">The reference is invalid</exception>
    public static async Task<(List<SourceLine> Lines, LineRange? LinkRange)> GetContentAsync(string filePath, ReferenceMatch match, Func<string, string, CancellationToken, Task<string>> loadContent, CancellationToken cancellationToken)
    {
        if (match.Errors.Count > 0)
            throw new ReferenceException(string.Join(' ', match.Errors));

        var content = await loadContent(filePath, match.Reference, cancellationToken);
        var sourceLines = new List<SourceLine>();
        foreach (var (line, eol) in content.SplitLines())
        {
            sourceLines.Add(new SourceLine(line, eol));
        }

        var (lines, linkRange) = SelectLines(sourceLines, match);
        if (match.Dedent)
        {
            lines = Dedent(lines);
        }

        if (match.TrimFinalEmptyLines ?? true)
        {
            while (lines.Count > 0 && lines[^1].Text.Length == 0)
            {
                lines.RemoveAt(lines.Count - 1);
            }
        }

        return (lines, linkRange);
    }

    /// <summary>Gets the end of line to use for the generated lines.</summary>
    /// <param name="markerEol">End of line of the reference marker, used when the option is <see cref="EndOfLineOption.Auto"/> or <see cref="EndOfLineOption.AsIs"/></param>
    public static string GetEndOfLine(EndOfLineOption eolOption, string markerEol)
    {
        return eolOption switch
        {
            EndOfLineOption.Cr => "\r",
            EndOfLineOption.Lf => "\n",
            EndOfLineOption.CrLf => "\r\n",
            _ => markerEol,
        };
    }

    /// <summary>Gets the end of line of a line of the referenced file.</summary>
    public static string GetLineEndOfLine(SourceLine line, EndOfLineOption eolOption, string targetEol)
    {
        return eolOption is EndOfLineOption.AsIs && line.Eol.Length > 0 ? line.Eol : targetEol;
    }

    /// <exception cref="ReferenceException">The source link cannot be resolved</exception>
    public static async Task<string> GetSourceLinkAsync(string filePath, ReferenceMatch match, LineRange? linkRange, CancellationToken cancellationToken)
    {
        var sourceLink = match.SourceLink ?? throw new InvalidOperationException("The reference does not have a source link.");
        return sourceLink == ReferenceMatch.SourceLinkAuto
            ? await SourceLinkResolver.ResolveAsync(filePath, match.Reference, linkRange, cancellationToken)
            : sourceLink;
    }

    private static (List<SourceLine> Lines, LineRange? LinkRange) SelectLines(List<SourceLine> lines, ReferenceMatch match)
    {
        if (match.Lines is { } range)
        {
            if (range.End > lines.Count)
                throw new ReferenceException(string.Create(CultureInfo.InvariantCulture, $"The line range '{range}' is out of bounds: '{match.Reference}' contains {lines.Count} line(s)."));

            return (lines.GetRange(range.Start - 1, range.End - range.Start + 1), range);
        }

        if (match.Region is { } regionName)
        {
            var startIndex = -1;
            for (var i = 0; i < lines.Count; i++)
            {
                if (TryGetRegionName(lines[i].Text, out var name) && name.SequenceEqual(regionName))
                {
                    if (startIndex >= 0)
                        throw new ReferenceException(string.Create(CultureInfo.InvariantCulture, $"The region '{regionName}' is ambiguous: it is defined multiple times in '{match.Reference}' (lines {startIndex + 1} and {i + 1})."));

                    startIndex = i;
                }
            }

            if (startIndex < 0)
                throw new ReferenceException($"The region '{regionName}' was not found in '{match.Reference}'.");

            var depth = 1;
            for (var i = startIndex + 1; i < lines.Count; i++)
            {
                if (TryGetRegionName(lines[i].Text, out _))
                {
                    depth++;
                }
                else if (IsRegionEnd(lines[i].Text))
                {
                    depth--;
                    if (depth == 0)
                    {
                        // Line numbers are 1-based and exclude the region delimiters
                        LineRange? linkRange = i - startIndex > 1 ? new LineRange(startIndex + 2, i) : null;
                        return (lines.GetRange(startIndex + 1, i - startIndex - 1), linkRange);
                    }
                }
            }

            throw new ReferenceException(string.Create(CultureInfo.InvariantCulture, $"The region '{regionName}' (line {startIndex + 1}) is not closed in '{match.Reference}'."));
        }

        return (lines, null);
    }

    private static bool TryGetRegionName(string line, out ReadOnlySpan<char> name)
    {
        const string Directive = "#region";
        name = line.AsSpan().TrimStart();
        if (!name.StartsWith(Directive, StringComparison.Ordinal))
            return false;

        name = name[Directive.Length..];
        if (!name.IsEmpty && !char.IsWhiteSpace(name[0]))
            return false;

        name = name.Trim();
        return true;
    }

    private static bool IsRegionEnd(string line)
    {
        const string Directive = "#endregion";
        var text = line.AsSpan().TrimStart();
        if (!text.StartsWith(Directive, StringComparison.Ordinal))
            return false;

        return text.Length == Directive.Length || !(char.IsLetterOrDigit(text[Directive.Length]) || text[Directive.Length] == '_');
    }

    private static List<SourceLine> Dedent(List<SourceLine> lines)
    {
        string? commonIndentation = null;
        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
                continue;

            var indentation = line.Text[..(line.Text.Length - line.Text.AsSpan().TrimStart().Length)];
            if (commonIndentation is null)
            {
                commonIndentation = indentation;
            }
            else
            {
                var length = commonIndentation.AsSpan().CommonPrefixLength(indentation);
                commonIndentation = commonIndentation[..length];
            }

            if (commonIndentation.Length == 0)
                return lines;
        }

        if (string.IsNullOrEmpty(commonIndentation))
            return lines;

        var result = new List<SourceLine>(lines.Count);
        foreach (var line in lines)
        {
            if (line.Text.StartsWith(commonIndentation, StringComparison.Ordinal))
            {
                result.Add(line with { Text = line.Text[commonIndentation.Length..] });
            }
            else
            {
                // Whitespace-only line shorter than the common indentation
                result.Add(line with { Text = "" });
            }
        }

        return result;
    }

    private static int GetLongestBacktickRun(List<SourceLine> lines)
    {
        var max = 0;
        foreach (var line in lines)
        {
            var current = 0;
            foreach (var c in line.Text)
            {
                if (c == '`')
                {
                    current++;
                    max = Math.Max(max, current);
                }
                else
                {
                    current = 0;
                }
            }
        }

        return max;
    }

    private static string? InferLanguage(string reference)
    {
        var path = FileDownloader.TryGetRemoteUri(reference, out var uri) ? uri.AbsolutePath : reference;
        var fileName = Path.GetFileName(path);
        if (string.Equals(fileName, "dockerfile", StringComparison.OrdinalIgnoreCase))
            return "dockerfile";

        var extension = Path.GetExtension(fileName);
        return LanguageByExtension.TryGetValue(extension, out var language) ? language : null;
    }

    internal readonly record struct SourceLine(string Text, string Eol);
}
