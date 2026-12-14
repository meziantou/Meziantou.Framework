using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.FileReferencer.Fuzz;

/// <summary>
/// The markers, the options and the XML documentation comments that Meziantou.FileReferencer reads, and the content it
/// generates from them. The content of the referenced files comes from the input: the targets read no file, start no
/// process and send no request.
/// </summary>
public static class FileReferencerFuzzTargets
{
    private const string XmlDocPrefix = "///";

    private static readonly string[] FileNames = ["a.cs", "a.js", "a.css", "a.md", "a.yml", "a.sql", "a.ini", "a.json", "dockerfile", "a.txt"];

    private static readonly EndOfLineOption[] EndOfLineOptions = Enum.GetValues<EndOfLineOption>();

    private static readonly string[] Tokens =
    [
        "// ref:", "// reference:", "// endref", "// endreference", "/* ref:", "/* endref */", "*/", "# ref:", "# endref", "<!-- ref:", "<!-- endref -->", "-->",
        "-- ref:", "-- endref", "; ref:", "; endref", "#region ref:", "#region", "#endregion", "a.cs", "a.txt", "\r\n", "\r", "\n", "\t", "```", "````",
        ";indent=false", ";eol=lf", ";eol=crlf", ";eol=cr", ";eol=asis", ";trim-final-lines=false", ";lines=1", ";lines=1-2", ";region=A", ";dedent=true",
        ";format=md-fenced-code-block", ";language=csharp", ";language=none", ";source-link=https://example.com/",
        "///", "/// ", "urn:meziantou:file-referencer", "xmlns:ref=\"urn:meziantou:file-referencer\"", "ref:source=\"a.cs\"", "ref:region=\"A\"", "ref:lines=\"1\"",
        "ref:dedent=\"true\"", "ref:eol=\"lf\"", "ref:trim-final-lines=\"false\"", "ref:format=\"xmldoc-code\"", "ref:source-link=\"https://example.com/\"", "<code>", "</code>", "/>",
    ];

    private static readonly string[] SplitLinesTokens = ["\r", "\n", "\r\n", "\u0085", "\u2028"];

    private static readonly string[] LineRangesTokens = ["-", "0", "1", "2147483647", "2147483648"];

    /// <summary>A byte for the file name, then the lines of the file.</summary>
    [FuzzTarget("file-referencer-markers")]
    [FuzzSeedSource(nameof(GetMarkerSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Markers(byte fileNameIndex, string text)
    {
        var fileName = FuzzReader.Pick(FileNames, fileNameIndex);
        FuzzAssert.True(Parser.TryGet(fileName, out var parser), "There is no parser for the file");

        var isInReference = false;
        foreach (var (line, _) in text.SplitLines())
        {
            if (isInReference)
            {
                isInReference = !parser.MatchEnd(line);
                continue;
            }

            var match = parser.MatchStart(line);
            if (match is null)
                continue;

            isInReference = true;
            FuzzAssert.True(match.Reference.Length > 0, "The reference is empty");
            FuzzAssert.True(line.Contains(match.Reference, StringComparison.Ordinal), $"The reference {FuzzAssert.Format(match.Reference)} is not in the line");
            FuzzAssert.True(line.StartsWith(match.Indentation, StringComparison.Ordinal), "The line does not start with the indentation");
            FuzzAssert.True(string.IsNullOrWhiteSpace(match.Indentation), "The indentation is not whitespace");
        }
    }

    [FuzzTarget("file-referencer-split-lines")]
    [FuzzSeedSource(nameof(GetLineSeeds))]
    [FuzzDictionary(nameof(SplitLinesTokens))]
    internal static void SplitLines(string text)
    {
        var result = new StringBuilder(text.Length);
        foreach (var (line, eol) in text.SplitLines())
        {
            FuzzAssert.True(line.AsSpan().IndexOfAny('\r', '\n') < 0, $"The line {FuzzAssert.Format(line)} has an end of line");
            FuzzAssert.True(eol is "\r" or "\n" or "\r\n" || (eol is "" && result.Length + line.Length == text.Length), $"The end of line {FuzzAssert.Format(eol)} is not valid");
            result.Append(line).Append(eol);
        }

        FuzzAssert.Equal(text, result.ToString(), "The lines are not the text");
    }

    [FuzzTarget("file-referencer-line-range")]
    [FuzzSeedSource(nameof(GetLineRangeSeeds))]
    [FuzzDictionary(nameof(LineRangesTokens))]
    internal static void LineRanges(string text)
    {
        if (!LineRange.TryParse(text, out var range))
            return;

        FuzzAssert.True(range.Start >= 1 && range.End >= range.Start, $"The range {range} is not valid");
        FuzzAssert.True(LineRange.TryParse(range.ToString(), out var other), $"The range {range} cannot be parsed");
        FuzzAssert.Equal(range, other, "The range does not round-trip");
    }

    /// <summary>A byte for the default end of line, the start marker in a Markdown file, a line feed, then the referenced file.</summary>
    [FuzzTarget("file-referencer-render")]
    [FuzzSeedSource(nameof(GetRenderSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Render(ReadOnlySpan<byte> data)
    {
        var defaultEol = FuzzReader.Pick(EndOfLineOptions, FuzzReader.ReadByte(ref data));
        var marker = FuzzText.Decode(FuzzReader.ReadUntil(ref data, (byte)'\n'));
        var source = FuzzText.Decode(data);

        FuzzAssert.True(Parser.TryGet("a.md", out var parser), "There is no parser for Markdown files");
        var match = parser.MatchStart(marker);

        // The tool reads the markers one line at a time, and resolving a link starts git
        if (match is null || marker.Contains('\r', StringComparison.Ordinal) || match.SourceLink is ReferenceMatch.SourceLinkAuto)
            return;

        string result;
        List<ReferenceRenderer.SourceLine> lines;
        try
        {
            Func<string, string, CancellationToken, Task<string>> loadContent = (_, _, _) => Task.FromResult(source);
            result = ReferenceRenderer.RenderAsync("a.md", match, "\n", defaultEol, loadContent, CancellationToken.None).GetAwaiter().GetResult();
            (lines, var linkRange) = ReferenceRenderer.GetContentAsync("a.md", match, loadContent, CancellationToken.None).GetAwaiter().GetResult();
            CheckSelection(source, match, lines, linkRange);
        }
        catch (ReferenceException)
        {
            return;
        }

        // The end of a line that ends with a carriage return and an empty line that ends with a line feed are a single end of line
        if ((match.EndOfLine ?? defaultEol) is EndOfLineOption.AsIs)
            return;

        var resultLines = new List<string>();
        foreach (var (line, _) in result.SplitLines())
        {
            resultLines.Add(line);
        }

        var isFenced = match.Format is ReferenceFormat.MarkdownFencedCodeBlock;
        var expectedCount = lines.Count + (isFenced ? 2 : 0) + (match.SourceLink is null ? 0 : 2);
        FuzzAssert.Equal(expectedCount, resultLines.Count, "The number of generated lines is not the expected one");

        if (isFenced)
        {
            var fence = resultLines[lines.Count + 1].Trim();
            FuzzAssert.True(fence.Length >= 3 && fence.All(c => c == '`'), $"The closing fence {FuzzAssert.Format(fence)} is not valid");
            FuzzAssert.True(resultLines[0].AsSpan().TrimStart().StartsWith(fence, StringComparison.Ordinal), "The opening and closing fences are different");
            FuzzAssert.False(lines.Exists(line => line.Text.Contains(fence, StringComparison.Ordinal)), "The content closes the fence");
        }
    }

    private static void CheckSelection(string source, ReferenceMatch match, List<ReferenceRenderer.SourceLine> lines, LineRange? linkRange)
    {
        var sourceLines = new List<string>();
        foreach (var (line, _) in source.SplitLines())
        {
            sourceLines.Add(line);
        }

        if (match.Lines is null && match.Region is null)
        {
            FuzzAssert.True(linkRange is null, "The whole file has a range");
        }

        if (linkRange is { } range)
        {
            FuzzAssert.True(range.Start >= 1 && range.End <= sourceLines.Count, $"The range {range} is out of bounds");
            FuzzAssert.True(lines.Count <= range.End - range.Start + 1, $"There are more lines than in the range {range}");
        }

        var offset = linkRange is null ? 0 : linkRange.Value.Start - 1;
        for (var i = 0; i < lines.Count; i++)
        {
            FuzzAssert.True(sourceLines[offset + i].EndsWith(lines[i].Text, StringComparison.Ordinal), $"The line {i} is not a line of the referenced file");
        }
    }

    /// <summary>A byte for the default end of line, the referenced file, a null character, then the C# file.</summary>
    [FuzzTarget("file-referencer-xml-doc")]
    [FuzzSeedSource(nameof(GetXmlDocSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void XmlDoc(ReadOnlySpan<byte> data)
    {
        var defaultEol = FuzzReader.Pick(EndOfLineOptions, FuzzReader.ReadByte(ref data));
        var source = FuzzText.Decode(FuzzReader.ReadUntil(ref data, 0));
        var content = FuzzText.Decode(data);

        // Resolving a link starts git. A character reference can hide the value of the attribute.
        if (content.Contains("source-link", StringComparison.Ordinal) && (content.Contains("auto", StringComparison.OrdinalIgnoreCase) || content.Contains("&#", StringComparison.Ordinal)))
            return;

        var result = Update(content);
        if (result.ReferenceCount == 0)
        {
            FuzzAssert.Equal(content, result.Content, "A file without references is modified");
        }

        FuzzAssert.Equal(GetCode(content), GetCode(result.Content), "The lines that are not documentation comments are modified");

        // Without the indentation, the whitespace that starts the generated lines can become the margin of the comment
        if (result.HasErrors || content.Contains("indent", StringComparison.Ordinal))
            return;

        var secondResult = Update(result.Content);
        FuzzAssert.Equal(result.Content, secondResult.Content, "The second update modifies the file");

        XmlDocReferenceUpdater.UpdateResult Update(string value)
        {
            return XmlDocReferenceUpdater.UpdateAsync("a.cs", value, defaultEol, (_, _, _) => Task.FromResult(source), TextWriter.Null, TextWriter.Null, CancellationToken.None).GetAwaiter().GetResult();
        }
    }

    private static string GetCode(string content)
    {
        var result = new StringBuilder();
        foreach (var (line, _) in content.SplitLines())
        {
            if (!line.AsSpan().TrimStart().StartsWith(XmlDocPrefix, StringComparison.Ordinal))
            {
                result.Append(line).Append('\n');
            }
        }

        return result.ToString();
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMarkerSeeds()
    {
        (string FileName, string Text)[] files =
        [
            ("a.cs", "// reference:ref1.txt\n// endreference"),
            ("a.cs", "    // ref:ref1.txt;indent=false;eol=lf\r\nold\r\n    // endref\r\n"),
            ("a.cs", "#region ref:ref1.txt\nline1\n#region\nline2\n#endregion\n#endregion\n"),
            ("a.cs", "// ref:\nref1.txt\n// endref"),
            ("a.js", "// ref:ref1.txt\n/* endref */"),
            ("a.css", "/* ref:ref1.txt */\n/* endref */"),
            ("a.md", "<!-- ref:../tests/ExampleTests.cs;region=BasicUsage;format=md-fenced-code-block;dedent=true;source-link=auto -->\n<!-- endref -->"),
            ("a.yml", "# ref:ref1.txt\n# endref"),
            ("a.sql", "-- ref:ref1.txt\n-- endref"),
            ("a.ini", "; ref:ref1.txt;eol=crlf\n; endref"),
            ("a.json", "  // ref:https://example.com/LICENSE.txt\n  // endref"),
            ("dockerfile", "# ref:ref1.txt\n# endref"),
            ("a.txt", "/* ref:ref1.txt */\n/* endref */\n# ref:a b.txt\n# endref"),
        ];

        return files.Select((file, index) => FuzzSeed.FromText(index.ToString(CultureInfo.InvariantCulture), [(byte)Array.IndexOf(FileNames, file.FileName)], file.Text));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLineSeeds() => ToSeeds(["", "a", "a\nb", "a\r\nb\r\n", "a\rb\n\r\n\n", "\r", "\r\r\n"]);

    private static IEnumerable<(string Name, byte[] Data)> GetLineRangeSeeds() => ToSeeds(["1", "12-14", "3-3", "0", "2-1", "1-", "-1", "1-2-3", " 1", "2147483647", "2147483648"]);

    private static IEnumerable<(string Name, byte[] Data)> ToSeeds(string[] texts) => texts.Select((text, index) => FuzzSeed.FromText(index.ToString(CultureInfo.InvariantCulture), text));

    private static IEnumerable<(string Name, byte[] Data)> GetRenderSeeds()
    {
        const string Source = "class Sample\n{\n    #region A\n    void M()\n    {\n\n        #region B\n        Call(\"```\");\n        #endregion\n    }\n    #endregion\n}\n\n";
        string[] options =
        [
            "",
            ";trim-final-lines=false",
            ";lines=2-4;dedent=true",
            ";lines=100",
            ";region=A;format=md-fenced-code-block;dedent=true",
            ";region=B;format=md-fenced-code-block;language=none;source-link=https://example.com/",
            ";region=Missing",
            ";format=md-fenced-code-block;eol=crlf",
        ];

        for (var i = 0; i < options.Length; i++)
        {
            yield return FuzzSeed.FromText(i.ToString(CultureInfo.InvariantCulture), [(byte)i], "<!-- ref:a.cs" + options[i] + " -->\n" + Source);
        }

        yield return FuzzSeed.FromText("indentation", [0], "  <!-- ref:a.cs;format=md-fenced-code-block -->\n" + Source.ReplaceLineEndings("\r\n"));
        yield return FuzzSeed.FromText("not-closed", [0], "<!-- ref:a.cs;region=A -->\n#region A\n");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetXmlDocSeeds()
    {
        const string Source = "#region A\n    var items = new List<int> { 1, 2 };\n\n    if (items.Count > 0 && items[0] == 1)\n        Call();\n#endregion\n";
        const string Namespace = "xmlns:ref=\"urn:meziantou:file-referencer\"";
        string[] contents =
        [
            $"class A\n{{\n    /// <example>\n    /// Text\n    /// <code {Namespace}\n    ///       ref:source=\"a.cs\"\n    ///       ref:region=\"A\"\n    ///       ref:dedent=\"true\">\n    /// old\n    /// </code>\n    /// </example>\n    void M() {{ }}\n}}\n",
            $"/// <code {Namespace} ref:source=\"a.cs\" />\nclass A;\n",
            $"/// <code {Namespace} ref:source=\"a.cs\">old</code> <c>text</c>\r\nclass A;\r\n",
            $"/// <example {Namespace} ref:source=\"a.cs\" ref:lines=\"2-3\" ref:format=\"xmldoc-code\" ref:source-link=\"https://example.com/\" />\nclass A;\n",
            $"/// <summary>a < b</summary> {Namespace}\nclass A;\n",
            $"/// <a {Namespace} ref:source=\"a.cs\"><b ref:source=\"b.cs\" /></a>\nclass A;\n",
            $"/// <x {Namespace}>\n/// <a ref:source=\"a.cs\" /><b ref:source=\"b.cs\" ref:unknown=\"1\" />\n/// </x>\nclass A;\n",
            "/// <summary>No reference</summary>\nclass A;\n",
        ];

        return contents.Select((content, index) => FuzzSeed.FromText(index.ToString(CultureInfo.InvariantCulture), [(byte)index], Source + "\0" + content));
    }
}
