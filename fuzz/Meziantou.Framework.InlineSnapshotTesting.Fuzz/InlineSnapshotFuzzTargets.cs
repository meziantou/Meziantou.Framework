using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.InlineSnapshotTesting;
using Meziantou.Framework.InlineSnapshotTesting.Utils;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.InlineSnapshotTestingFuzz;

/// <summary>
/// The literal written for a value compiles, and gives back a value that the comparer considers equal. An update only
/// changes the snapshot of the call that failed, whatever the edits that the other test processes made before, and doing it
/// again changes nothing. A file that cannot be written back without a loss is rejected. The scrubbers that match no line,
/// and the normalization of a normalized value, return the same text. The failure message contains every changed line, and
/// the lines it hides are the same in both texts.
/// </summary>
public static class InlineSnapshotFuzzTargets
{
    private const string MethodName = "V";
    private const char Separator = '\0';

    /// <summary>The duration of the C# parser doubles with each unclosed call, and a file that compiles does not have any.</summary>
    private const int MaximumNesting = 16;

    private static readonly CSharpStringFormats[] Formats = [CSharpStringFormats.Quoted, CSharpStringFormats.Verbatim, CSharpStringFormats.Raw, CSharpStringFormats.LeftAlignedRaw];
    private static readonly string[] EndOfLines = ["\n", "\r\n"];
    private static readonly string[] Indentations = ["    ", "\t", "  ", ""];
    private static readonly Encoding?[] Encodings = [null, Encoding.UTF8, Encoding.Latin1, Encoding.ASCII, Encoding.Unicode, Encoding.BigEndianUnicode, Encoding.UTF32];

    private static readonly string[] Tokens =
    [
        "\0", "\n", "\r\n", "\r", "\u0085", "\u2028", "\u2029", "\f", "\v", "\t", " ", "    ", "\"", "\"\"\"", "\"\"\"\"", "\\", "\\n", "{", "}", "a", "old", "new",
        "\u200B", "\uFEFF", "\u001B[31m", "\u00E9", "\uD83D\uDE00", "\uD800", "\uDC00", "\U000E0041", "\U0001D173",
    ];

    private static readonly string[] SourceTokens =
    [
        "V(1, \"old\")", "V(1, @\"old\")", "V(1, expected: \"old\")", "V(1)", "x.V(\"old\", \"old\")", "() => ", "\"\"\"", "@\"", "$\"", "/*", "*/", "//", "///", "#if X\n", "#else\n", "#endif\n", "class A {", "}", ";", "void M() {", "using A = B;\n",
    ];

    [FuzzTarget("inline-snapshot-literal")]
    [FuzzSeedSource(nameof(GetLiteralSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Literal(byte options, byte layout, string value)
    {
        CSharpStringFormats formats = default;
        for (var i = 0; i < Formats.Length; i++)
        {
            if ((options & (1 << i)) != 0)
            {
                formats |= Formats[i];
            }
        }

        var comparer = (options & 0x10) != 0 ? SnapshotComparer.Ordinal : SnapshotComparer.Default;
        var eol = EndOfLines[(options >> 5) & 1];
        var indentation = Indentations[layout & 3];
        string literal;
        try
        {
            literal = CSharpStringLiteral.Create(value, formats, indentation, layout >> 4, eol, comparer);
        }
        catch (InlineSnapshotException)
        {
            FuzzAssert.False(formats.HasFlag(CSharpStringFormats.Quoted), $"A quoted string can represent any value: {FuzzText.Escape(value)}");
            return;
        }

        var tree = CSharpSyntaxTree.ParseText("_ = " + literal + ";" + eol);
        FuzzAssert.False(tree.GetDiagnostics().Any(), $"The literal has a syntax error: {FuzzText.Escape(literal)}");
        var expression = tree.GetRoot().DescendantNodes().OfType<LiteralExpressionSyntax>().Single();
        AssertSameSnapshot(comparer, value, expression.Token.ValueText);

        if (formats.HasFlag(CSharpStringFormats.Quoted))
        {
            for (var i = 0; i < literal.Length; i += char.IsSurrogatePair(literal, i) ? 2 : 1)
            {
                var isVisible = literal[i] is '\t' or '\r' or '\n' || CharUnicodeInfo.GetUnicodeCategory(literal, i) is not (UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator or UnicodeCategory.Surrogate);
                FuzzAssert.True(isVisible, $"The literal contains an invisible character at {i}: {FuzzText.Escape(literal)}");
            }
        }
    }

    /// <summary>Several processes, compiled from the same file, update its calls in any order.</summary>
    [FuzzTarget("inline-snapshot-update")]
    [FuzzSeedSource(nameof(GetUpdateSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Update(byte options, byte calls, uint order, string text)
    {
        // The values are few, so that several calls have the same snapshot
        var values = text.Split(Separator);
        var eol = EndOfLines[options & 1];
        var indentation = Indentations[(options >> 1) & 3];
        var encoding = (options & 0x08) != 0 ? Encoding.UTF8 : new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        var settings = new InlineSnapshotSettings
        {
            SnapshotComparer = (options & 0x10) != 0 ? SnapshotComparer.Ordinal : SnapshotComparer.Default,
            AllowedStringFormats = (options & 0x20) != 0 ? CSharpStringFormats.Quoted | CSharpStringFormats.LeftAlignedRaw : CSharpStringFormats.Default,
        };

        // A file with a call per bit of the layout: on the same line as the previous one, or in its callback
        var callCount = (calls & 3) + 2;
        var sb = new StringBuilder();
        if ((options & 0x40) != 0)
        {
            sb.Append("/*").Append(eol).Append(" * \u00E9").Append(eol).Append(" */").Append(eol);
        }

        if ((options & 0x80) != 0)
        {
            sb.Append("#if Symbol").Append(eol).Append("V(0, \"\");").Append(eol).Append("#endif").Append(eol);
        }

        sb.Append("class Sample").Append(eol).Append('{').Append(eol).Append(indentation).Append("void Test()").Append(eol).Append(indentation).Append('{').Append(eol).Append(indentation).Append(indentation);
        var positions = new int[callCount];
        var closing = "";
        for (var i = 0; i < callCount; i++)
        {
            positions[i] = sb.Length;
            var literal = CSharpStringLiteral.Create(values[i % values.Length], CSharpStringFormats.Default, indentation, indentation.Length * 2, eol, SnapshotComparer.Ordinal);
            sb.Append("V(").Append(i).Append(", ").Append(literal);
            var isLast = i == callCount - 1;
            if (!isLast && (calls & (0x04 << i)) != 0)
            {
                sb.Append(", () => ");
                closing += ")";
            }
            else
            {
                sb.Append(')').Append(closing).Append(';');
                closing = "";
                sb.Append(!isLast && (calls & (0x20 << i)) != 0 ? " " : eol + indentation + indentation);
            }
        }

        sb.Append(eol).Append(indentation).Append('}').Append(eol).Append('}').Append(eol);

        var source = sb.ToString();
        var path = FullPath.FromPath("Sample.cs");
        byte[] bytes = [.. encoding.GetPreamble(), .. encoding.GetBytes(source)];
        var compiled = SourceFileContent.Create(path, bytes, fileEncoding: null);
        var snapshots = GetSnapshots(compiled.Text.ToString(), callCount);
        var existingValues = (string[])snapshots.Clone();
        using var stream = new MemoryStream();
        SourceFileHistory[] histories = [new(), new()];

        // 1 bit for the process, and 2 bits for the call
        for (var step = 0; step < 10; step++, order >>= 3)
        {
            var history = histories[order & 1];
            var call = (int)((order >> 1) & 3) % callCount;
            var newValue = values[(call + 1) % values.Length];
            var position = compiled.Text.Lines.GetLinePosition(positions[call]);
            var context = CreateContext(path, position.Line + 1) with { SequencePointLineNumber = position.Line + 1, SequencePointColumnNumber = position.Character + 1, CallerMemberName = "Test", CallerTypeName = "Sample", CallerParameterCount = 0 };

            history.Load(stream, DateTime.UtcNow);
            var content = SourceFileContent.Create(path, bytes, fileEncoding: null);
            var lineMap = history.GetLineMap(compiled.Hash, content.Hash);
            FuzzAssert.Equal(SourceFileLineMapAccuracy.Exact, lineMap.Accuracy, "The process does not know the edits of the file");
            if (FileEditor.CreateEdit(context, settings, content, lineMap, existingValues[call], newValue) is not { } edit)
            {
                AssertSameSnapshot(settings.SnapshotComparer, newValue, snapshots[call]);
                continue;
            }

            var newText = content.Text.WithChanges(edit);
            var newBytes = content.Encode(path, newText.ToString());
            history.Add(stream, content.Hash, SourceFileContent.ComputeHash(newBytes), SourceFileEdit.Create(content.Text, newText, edit.Span, edit.NewText ?? ""));

            var newSnapshots = GetSnapshots(newText.ToString(), callCount);
            AssertSameSnapshot(settings.SnapshotComparer, newValue, newSnapshots[call]);
            for (var i = 0; i < callCount; i++)
            {
                FuzzAssert.True(i == call || snapshots[i] == newSnapshots[i], $"The update of the call {call} changed the call {i}: {FuzzText.Escape(newText.ToString())}");
            }

            // Only the literal changed
            var prefix = encoding.GetPreamble().Length + encoding.GetByteCount(content.Text.ToString()[..edit.Span.Start]);
            var suffix = encoding.GetByteCount(content.Text.ToString()[edit.Span.End..]);
            FuzzAssert.True(bytes.AsSpan(0, prefix).SequenceEqual(newBytes.AsSpan(0, prefix)) && bytes.AsSpan(bytes.Length - suffix).SequenceEqual(newBytes.AsSpan(newBytes.Length - suffix)), "The update changed the file outside of the snapshot");

            snapshots = newSnapshots;
            bytes = newBytes;
        }
    }

    /// <summary>Updates a call in any text, which may not be valid C#.</summary>
    [FuzzTarget("inline-snapshot-source")]
    [FuzzSeedSource(nameof(GetSourceSeeds))]
    [FuzzDictionary(nameof(SourceTokens))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Source(byte line, byte options, string text)
    {
        var separator = text.LastIndexOf(Separator, StringComparison.Ordinal);
        var newValue = separator < 0 ? "new" : text[(separator + 1)..];
        var source = separator < 0 ? text : text[..separator];
        if (GetMaximumNesting(source) > MaximumNesting)
            return;

        var path = FullPath.FromPath("Sample.cs");
        var settings = new InlineSnapshotSettings { SnapshotComparer = SnapshotComparer.Ordinal };
        var context = CreateContext(path, line) with { IsExtensionMethod = (options & 1) != 0, CallerMemberName = (options & 2) != 0 ? "M" : null };
        var hash = (options & 4) != 0 ? "other version" : null;
        string? existingValue = (options & 8) != 0 ? null : "old";

        SourceFileContent content;
        Microsoft.CodeAnalysis.Text.TextChange? edit;
        var history = new SourceFileHistory();
        try
        {
            content = SourceFileContent.Create(path, FuzzText.Encode(source), fileEncoding: null);
            edit = FileEditor.CreateEdit(context, settings, content, history.GetLineMap(hash, content.Hash), existingValue, newValue);
        }
        catch (InlineSnapshotException)
        {
            return;
        }

        if (edit is null)
            return;

        var oldTree = CSharpSyntaxTree.ParseText(content.Text);
        if (oldTree.GetDiagnostics().Any())
            return;

        var newTree = CSharpSyntaxTree.ParseText(content.Text.WithChanges(edit.Value));
        FuzzAssert.False(newTree.GetDiagnostics().Any(), $"The update adds a syntax error: {FuzzText.Escape(newTree.ToString())}");
        FuzzAssert.True(newTree.GetRoot().DescendantTokens().Any(token => token.IsKind(SyntaxKind.StringLiteralToken) || token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken) || token.IsKind(SyntaxKind.SingleLineRawStringLiteralToken) ? token.ValueText == newValue : false), $"The file does not contain the new snapshot: {FuzzText.Escape(newTree.ToString())}");
    }

    [FuzzTarget("inline-snapshot-encoding")]
    [FuzzSeedSource(nameof(GetEncodingSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FileEncoding(byte encoding, ReadOnlySpan<byte> data)
    {
        var path = FullPath.FromPath("Sample.cs");
        var bytes = data.ToArray();
        SourceFileContent content;
        try
        {
            content = SourceFileContent.Create(path, bytes, FuzzReader.Pick(Encodings, encoding));
        }
        catch (InlineSnapshotException)
        {
            return;
        }

        FuzzAssert.True(content.Encode(path, content.Text.ToString()).AsSpan().SequenceEqual(bytes), "The file is not written back as it was");
    }

    [FuzzTarget("inline-snapshot-scrubbers")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Scrubbers(string text)
    {
        var normalized = SnapshotComparer.Default.NormalizeValue(text);
        FuzzAssert.Equal(normalized, SnapshotComparer.Default.NormalizeValue(normalized), "The normalization is not idempotent");
        FuzzAssert.Equal(text, SnapshotComparer.Ordinal.NormalizeValue(text), "The ordinal comparer changes the value");

        var settings = new InlineSnapshotSettings();
        settings.ScrubLines(_ => false);
        settings.ScrubLinesContaining(StringComparison.Ordinal, text + "a");
        settings.ScrubLinesMatching(@"\A(?!)");
        settings.ScrubLinesWithReplace(line => line);
        foreach (var scrubber in settings.Scrubbers)
        {
            FuzzAssert.Equal(text, scrubber.Scrub(text), $"{scrubber.GetType().Name} changes a text that has no matching line");
        }

        settings.Scrubbers.Clear();
        settings.ScrubLines(_ => true);
        var empty = settings.Scrubbers[0].Scrub(text);
        FuzzAssert.Equal("", empty, "Removing all the lines does not give an empty text");
    }

    private static void AssertSameSnapshot(SnapshotComparer comparer, string expected, string? actual)
    {
        FuzzAssert.True(comparer.AreEqual(comparer.NormalizeValue(actual), comparer.NormalizeValue(expected)), $"The snapshot is {FuzzText.Escape(actual ?? "<null>")} instead of {FuzzText.Escape(expected)}");
    }

    private static int GetMaximumNesting(string source)
    {
        var result = 0;
        var nesting = 0;
        foreach (var c in source)
        {
            nesting += c switch { '(' => 1, ')' => -1, _ => 0 };
            result = Math.Max(result, nesting);
        }

        return result;
    }

    /// <summary>Returns the snapshots of the calls, in the order of their first argument, as the compiler reads them.</summary>
    private static string[] GetSnapshots(string source, int callCount)
    {
        var tree = CSharpSyntaxTree.ParseText(source);
        FuzzAssert.False(tree.GetDiagnostics().Any(), $"The file has a syntax error: {FuzzText.Escape(source)}");
        var result = new string[callCount];
        foreach (var invocation in tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var arguments = invocation.ArgumentList.Arguments;
            result[int.Parse(arguments[0].ToString(), CultureInfo.InvariantCulture)] = ((LiteralExpressionSyntax)arguments[1].Expression).Token.ValueText;
        }

        return result;
    }

    private static CallerContext CreateContext(FullPath path, int line) => new(
        path,
        LineNumber: line,
        SequencePointLineNumber: 0,
        SequencePointColumnNumber: 0,
        MethodName: MethodName,
        ParameterName: "expected",
        ParameterIndex: 1,
        ParameterDefaultValue: null,
        IsExtensionMethod: false,
        DeclaringTypeName: "Sample",
        CallerMemberName: null,
        CallerTypeName: null,
        CallerParameterCount: -1,
        AssemblyLocation: null,
        CompiledFilePath: null);

    private static IEnumerable<(string Name, string Text)> GetTexts()
    {
        foreach (var resource in new[] { "CSharpStringLiteralTests.cs", "FileEditorTests.cs", "SnapshotComparerTests.cs" })
        {
            var root = CSharpSyntaxTree.ParseText(FuzzResources.ReadText(typeof(InlineSnapshotFuzzTargets).Assembly, resource)).GetRoot();
            var index = 0;
            foreach (var text in root.DescendantTokens().Where(token => token.Value is string).Select(token => token.ValueText).Distinct(StringComparer.Ordinal))
            {
                if (text.Length <= 1000)
                    yield return ($"{resource} {index++}", text);
            }
        }
    }

    /// <summary>The input is the snapshot, the received value. A form feed is replaced with a block of lines.</summary>
    [FuzzTarget("inline-snapshot-message")]
    [FuzzSeedSource(nameof(GetMessageSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Message(byte blockLength, string text)
    {
        var block = string.Concat(Enumerable.Range(0, blockLength & 63).Select(i => string.Create(CultureInfo.InvariantCulture, $"block{i}\n")));
        var values = text.Split(Separator, 2);
        var expected = Expand(values[0]);
        var actual = Expand(values.Length > 1 ? values[1] : "");

        var oldLines = GetLines(expected);
        var newLines = GetLines(actual);
        var message = InlineDiffAssertionMessageFormatter.Instance.FormatMessage(expected, actual).Replace(Environment.NewLine, "\n", StringComparison.Ordinal);

        var lines = message.Split('\n')[4..]; // After the legend
        var hasSections = lines[0].StartsWith("@@", StringComparison.Ordinal);
        var oldIndex = 0;
        var newIndex = 0;
        var oldEnd = oldLines.Length;
        var newEnd = newLines.Length;
        foreach (var line in lines.TakeWhile(line => line.Length > 0))
        {
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                var parts = line.Split(' ');
                FuzzAssert.True(parts is ["@@", ['-', ..], ['+', ..], "@@"], $"The header is invalid: {line}");
                var oldRange = Array.ConvertAll(parts[1][1..].Split(','), value => int.Parse(value, CultureInfo.InvariantCulture));
                var newRange = Array.ConvertAll(parts[2][1..].Split(','), value => int.Parse(value, CultureInfo.InvariantCulture));
                if (oldIndex > 0 || newIndex > 0)
                {
                    FuzzAssert.True(oldIndex == oldEnd && newIndex == newEnd, "The line counts of a section are not valid.");
                }

                AssertHiddenLinesAreUnchanged(oldRange[0] - 1, newRange[0] - 1);
                oldEnd = oldIndex + oldRange[1];
                newEnd = newIndex + newRange[1];
                continue;
            }

            var content = line[2..];
            switch (line[..2])
            {
                case "  ":
                    FuzzAssert.Equal(oldLines[oldIndex++], content, "An unchanged line is not in the snapshot.");
                    FuzzAssert.Equal(newLines[newIndex++], content, "An unchanged line is not in the received value.");
                    break;

                case "- ":
                    FuzzAssert.Equal(oldLines[oldIndex++], content, "A deleted line is not in the snapshot.");
                    break;

                case "+ ":
                    FuzzAssert.Equal(newLines[newIndex++], content, "An inserted line is not in the received value.");
                    break;

                default:
                    FuzzAssert.True(false, $"The line has an invalid prefix: {FuzzText.Escape(line)}");
                    break;
            }
        }

        FuzzAssert.True(oldIndex == oldEnd && newIndex == newEnd, "The line counts of the last section are not valid.");
        AssertHiddenLinesAreUnchanged(oldLines.Length, newLines.Length);
        FuzzAssert.Equal(hasSections, message.Contains("\n\nNote: some unchanged lines are hidden.", StringComparison.Ordinal), "The note about the hidden lines is not consistent with the sections.");

        void AssertHiddenLinesAreUnchanged(int oldStart, int newStart)
        {
            FuzzAssert.True(oldStart >= oldIndex && oldStart - oldIndex == newStart - newIndex, "The hidden lines are not the same in both texts.");
            FuzzAssert.True(oldLines.AsSpan(oldIndex, oldStart - oldIndex).SequenceEqual(newLines.AsSpan(newIndex, newStart - newIndex)), "A hidden line is changed.");
            (oldIndex, newIndex) = (oldStart, newStart);
        }

        string Expand(string value) => value.Replace("\f", block, StringComparison.Ordinal);
        static string[] GetLines(string value) => [.. TextChunker.Lines.Chunk(value).Select(line => line.TrimEnd('\r', '\n'))];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMessageSeeds()
    {
        yield return FuzzSeed.FromText("short", [0], "a\nb\nc\0a\nB\nc");
        yield return FuzzSeed.FromText("collapsed", [40], "a\n\fb\n\fc\0A\n\fb\ninserted\n\fC");
        yield return FuzzSeed.FromText("change in the middle", [35], "\fold\n\f\0\fnew \n\f");
        yield return FuzzSeed.FromText("deleted block", [31], "a\n\fb\n\f\0a\nb\n\f");
        yield return FuzzSeed.FromText("same text", [50], "\f\0\f");
        yield return FuzzSeed.FromText("empty", [50], "\0\f");
        yield return FuzzSeed.FromText("line endings", [33], "a\r\n\fb\rc\u2028d\0a\n\fb\nc\u2029d");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds() => GetTexts().Select(text => FuzzSeed.FromText(text.Name, text.Text));

    private static IEnumerable<(string Name, byte[] Data)> GetLiteralSeeds() => GetTexts().Select((text, index) => FuzzSeed.FromText(text.Name, [(byte)(index * 7 | 1), (byte)(index * 5)], text.Text));

    private static IEnumerable<(string Name, byte[] Data)> GetUpdateSeeds()
    {
        yield return FuzzSeed.FromText("several processes", [0, 0b_11, 0b_00_100_001, 0b_11_001_000, 0b_0101_1010, 0b_0011_0110], "a\nb\0a\0x\0a");
        yield return FuzzSeed.FromText("same line", [1, 0b_1110_0011, 0b_00_100_010, 0b_11_001_000, 0, 0], "\0a\nb");
        yield return FuzzSeed.FromText("nested", [2, 0b_0001_1111, 0b_00_100_010, 0b_11_001_000, 0, 0], "0\0a\r\nb\01");
        var index = 0;
        foreach (var (name, text) in GetTexts().Where(text => text.Name.StartsWith("CSharpStringLiteralTests", StringComparison.Ordinal)))
        {
            index++;
            yield return FuzzSeed.FromText(name, [(byte)(index * 7), (byte)(index * 13), (byte)(index * 3), (byte)(index * 11), (byte)(index * 17), 0], text + "\0old\0" + text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSourceSeeds()
    {
        yield return FuzzSeed.FromText("call", [1, 0], "V(1, \"old\");\0new");
        yield return FuzzSeed.FromText("no argument", [1, 8], "V(1);\0line1\nline2");
        yield return FuzzSeed.FromText("unknown version", [1, 4], "class A { void M() {\n  V(1, \"old\"); V(2, \"a\"); } }\0new");
        foreach (var (name, text) in GetTexts().Where(text => text.Name.StartsWith("FileEditorTests", StringComparison.Ordinal)))
        {
            yield return FuzzSeed.FromText(name, [1, 0], text.Replace("InlineSnapshot.Validate", MethodName, StringComparison.Ordinal) + "\0new");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEncodingSeeds()
    {
        const string Text = "// caf\u00E9\nV(1, \"old\");\n";
        for (var i = 0; i < Encodings.Length; i++)
        {
            var encoding = Encodings[i] ?? Encoding.UTF8;
            yield return ($"{i} {encoding.WebName}", [(byte)i, .. encoding.GetBytes(Text)]);
            yield return ($"{i} {encoding.WebName} with preamble", [(byte)i, .. encoding.GetPreamble(), .. encoding.GetBytes(Text)]);
        }

        yield return ("latin1 read as utf-8", [0, .. Encoding.Latin1.GetBytes(Text)]);
    }
}
