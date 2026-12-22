using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Toml;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// TOML 1.0 and 1.1 documents: the shared invariants, the values of the scalars (which only throw for tokens built by
/// hand, never for parsed ones), the grouping of the properties under their table, and the key/value pairs and their lookup. An
/// entry inserted, replaced or removed, and a value replaced by one that ends with a comment, read back as the edited tree.
/// </summary>
public static class TomlFuzzTargets
{
    private const int KeyValueSampleCount = 8;
    private const int MaxKeyValues = 512;

    private static readonly string[] Tokens =
    [
        "[", "]", "[[", "]]", "[a.b]", "[[arr]]", "=", " = ", ".", ",", "{", "}", "{ a = 1 }", "\"", "'", "\"\"\"", "'''", "\\", "\\n", "\\t", "\\u00E9", "\\U0001F600", "\\e", "\\x41", "\\\n",
        "#", "\n", "\r\n", "\r", "\t", " ", "key", "\"quoted key\"", "'literal key'", "a.b.c", "true", "false", "inf", "+inf", "-inf", "nan", "+nan",
        "0", "-0", "+1", "1_000", "0x1F", "0o17", "0b101", "1.5", "1e10", "6.626e-34", "1_0.0_1", "9223372036854775807", "-9223372036854775808", "9223372036854775808",
        "1979-05-27", "07:32:00", "07:32", "1979-05-27T07:32:00Z", "1979-05-27 07:32:00.999999-07:00", "1979-05-27T07:32:00", "T", "Z", "+05:30",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetPassingParseSeeds() => KnownIssueSeeds.Exclude("language-toml", GetSeeds());

    /// <summary>Byte 0: bit 0 reads TOML 1.0 instead of 1.1, and the other bits pick the entry and the value to edit. Byte 1: the nesting limit. Then the document.</summary>
    [FuzzTarget("language-toml")]
    [FuzzSeedSource(nameof(GetPassingParseSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte flags, byte depth, string text)
    {
        var options = new TomlParseOptions
        {
            Version = (flags & 1) == 0 ? TomlVersion.V1_1 : TomlVersion.V1_0,
            MaxDepth = LanguageFuzzInput.ReadDepth(depth),
        };

        var tree = TomlSyntaxTree.ParseText(text, options);

        // The keys and tables defined twice are reported by a pass over the document, not by the nodes
        var shape = SyntaxTreeInvariants.Check(tree, text, "TOML", diagnosticsOnNodes: false, diagnosticsInSourceOrder: true);
        var root = tree.GetRoot();
        FuzzAssert.Equal(text, root.Entries.ToFullString() + root.EndOfFileToken.ToFullString(), "The entries and the end of the file do not reproduce the text");
        FuzzAssert.Equal(Describe(tree.GetDiagnostics()), Describe(tree.GetDiagnostics(root)), "The diagnostics of the root are not the diagnostics of the tree");

        CheckValues(root);
        CheckTables(root);
        CheckKeyValues(root);
        CheckEdits(tree, flags >> 1);

        var walker = new CountingWalker();
        try
        {
            walker.Visit(root);
            SyntaxTreeInvariants.CheckWalker(shape, walker.TokenCount, walker.TriviaCount);
        }
        catch (InsufficientExecutionStackException)
        {
            // Documented by the walker for a tree nested too deeply to walk
        }

        static string Describe(IEnumerable<Diagnostic> diagnostics)
            => string.Join('\n', diagnostics.Select(diagnostic => $"{diagnostic.Id} {diagnostic.Location.SourceSpan} {diagnostic.Message}"));
    }

    private static void CheckValues(TomlDocumentSyntax root)
    {
        // The values only throw InvalidOperationException for a token built by hand: the parser only makes a scalar of a
        // token it could read, and turns any other into a bad token.
        foreach (var node in root.DescendantNodes())
        {
            switch (node)
            {
                case TomlIntegerSyntax integer:
                    FuzzAssert.Equal(integer.IntegerToken.ValueText, integer.Value.ToString(CultureInfo.InvariantCulture), $"The integer {FuzzAssert.Format(integer.IntegerToken.Text)} does not have the value of its token");
                    break;

                case TomlFloatSyntax number:
                    _ = number.Value;
                    break;

                case TomlDateTimeSyntax dateTime:
                    FuzzAssert.True(dateTime.Value is DateTimeOffset or DateTime or DateOnly or TimeOnly, $"The date or time {FuzzAssert.Format(dateTime.DateTimeToken.Text)} has a value of type {dateTime.Value.GetType()}");
                    break;

                case TomlStringSyntax value:
                    _ = value.Value;
                    _ = value.IsMultiLine;
                    _ = value.IsLiteral;
                    break;

                case TomlBooleanSyntax boolean:
                    _ = boolean.Value;
                    break;

                case TomlKeySyntax key:
                    FuzzAssert.Equal(key.Parts.Length, key.Names.Length, $"The key {FuzzAssert.Format(key.ToString())} does not have a name for each part");
                    _ = key.IsDotted;
                    break;
            }
        }

        foreach (var token in root.DescendantTokens())
        {
            if (SyntaxFacts.IsStringToken(token.Kind()))
            {
                CheckStringValue(token);
            }
        }
    }

    /// <summary>
    /// The value of a string, in a key or a value, is what decoding its text one character at a time gives, whether it is
    /// valid or not. The lexer takes the text between the delimiters when nothing changes it, and copies the runs between
    /// escapes and line breaks otherwise.
    /// </summary>
    private static void CheckStringValue(SyntaxToken token)
    {
        var text = token.Text;
        if (text is not ['"' or '\'', ..])
            return;

        var kind = token.Kind();
        var isMultiLine = kind is SyntaxKind.MultiLineBasicStringToken or SyntaxKind.MultiLineLiteralStringToken;
        var isBasic = kind is SyntaxKind.BasicStringToken or SyntaxKind.MultiLineBasicStringToken;
        FuzzAssert.Equal(DecodeString(text, isBasic, isMultiLine), token.ValueText, $"The value of the string {FuzzAssert.Format(text)} is not its decoded text");

        static string DecodeString(string text, bool isBasic, bool isMultiLine)
        {
            var quote = text[0];
            var builder = new StringBuilder();
            var index = isMultiLine ? 3 : 1;

            // The line break after the opening delimiter of a multi-line string is not part of the value.
            if (isMultiLine && At(index) == '\n')
            {
                index++;
            }
            else if (isMultiLine && At(index) == '\r' && At(index + 1) == '\n')
            {
                index += 2;
            }

            while (index < text.Length)
            {
                var current = text[index];
                if (current == quote)
                {
                    if (!isMultiLine)
                        break;

                    if (At(index + 1) == quote && At(index + 2) == quote)
                    {
                        // Up to two quotes before the closing delimiter belong to the value.
                        var count = 3;
                        while (count < 5 && At(index + count) == quote)
                        {
                            count++;
                        }

                        builder.Append(quote, count - 3);
                        break;
                    }

                    builder.Append(current);
                    index++;
                    continue;
                }

                if (isMultiLine && current == '\r' && At(index + 1) == '\n')
                {
                    builder.Append('\n');
                    index += 2;
                    continue;
                }

                if (!isBasic || current != '\\')
                {
                    builder.Append(current);
                    index++;
                    continue;
                }

                // A backslash that ends a line of a multi-line string removes the whitespace and line breaks after it.
                if (isMultiLine)
                {
                    var next = index + 1;
                    while (At(next) is ' ' or '\t')
                    {
                        next++;
                    }

                    if (At(next) == '\n' || (At(next) == '\r' && At(next + 1) == '\n'))
                    {
                        index = next;
                        while (At(index) is ' ' or '\t' or '\n' || (At(index) == '\r' && At(index + 1) == '\n'))
                        {
                            index += At(index) == '\r' ? 2 : 1;
                        }

                        continue;
                    }
                }

                index++;

                // A backslash that ends the token is followed by a line break or the end of the text: it escapes nothing.
                if (index == text.Length)
                    break;

                var escaped = text[index++];
                switch (escaped)
                {
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'e':
                        builder.Append('\u001B');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'n':
                        builder.Append('\n');
                        break;
                    case 'r':
                        builder.Append('\r');
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case 'x' or 'u' or 'U':
                        // An incomplete escape, or one that is not a scalar value, is dropped, and the character that
                        // stopped it is read on its own.
                        var length = escaped switch { 'x' => 2, 'u' => 4, _ => 8 };
                        var digits = 0;
                        var value = 0L;
                        while (digits < length && index < text.Length && char.IsAsciiHexDigit(text[index]))
                        {
                            value = (value * 16) + int.Parse(text.AsSpan(index, 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            index++;
                            digits++;
                        }

                        if (digits == length && value <= 0x10FFFF && value is not (>= 0xD800 and <= 0xDFFF))
                        {
                            builder.Append(char.ConvertFromUtf32((int)value));
                        }

                        break;
                    default:
                        // A known escape of a quote or a backslash, or an invalid escape, stands for the escaped character.
                        builder.Append(escaped);
                        break;
                }
            }

            return builder.ToString();

            char At(int position) => position < text.Length ? text[position] : '\0';
        }
    }

    /// <summary>Checks that the properties are grouped under the table header before them.</summary>
    private static void CheckTables(TomlDocumentSyntax root)
    {
        var rootProperties = new List<TomlPropertySyntax>();
        var tables = new List<(TomlTableSyntax Table, List<TomlPropertySyntax> Properties)>();
        foreach (var entry in root.Entries)
        {
            switch (entry)
            {
                case TomlTableSyntax table:
                    _ = table.IsArrayOfTables;
                    tables.Add((table, []));
                    break;

                case TomlPropertySyntax property:
                    (tables.Count == 0 ? rootProperties : tables[^1].Properties).Add(property);
                    break;
            }
        }

        FuzzAssert.True(root.RootProperties.AsEnumerable().SequenceEqual(rootProperties, ReferenceEqualityComparer.Instance), "RootProperties are not the properties before the first table header");
        FuzzAssert.True(root.Tables.SequenceEqual(tables.Select(item => item.Table), ReferenceEqualityComparer.Instance), "Tables are not the table headers of the entries");
        foreach (var (table, properties) in tables)
        {
            FuzzAssert.True(table.Properties.AsEnumerable().SequenceEqual(properties, ReferenceEqualityComparer.Instance), $"The properties of the table {FuzzAssert.Format(table.Key.ToString())} are not the properties up to the next header");
        }
    }

    private static void CheckKeyValues(TomlDocumentSyntax root)
    {
        var pairs = new List<TomlKeyValue>();
        foreach (var pair in root.GetKeyValues())
        {
            FuzzAssert.Equal(pair.Parts.Length, pair.Names.Length, $"The pair {FuzzAssert.Format(pair.ToString())} does not have a name for each part");
            for (var i = 0; i < pair.Names.Length; i++)
            {
                FuzzAssert.Equal(pair.Parts[i].ValueText, pair.Names[i], $"The name {i} of the pair {FuzzAssert.Format(pair.ToString())} is not the value of its part");
            }

            FuzzAssert.True(pair.Names.Length > 0, "A pair has no name");
            pairs.Add(pair);
            if (pairs.Count >= MaxKeyValues)
                break;
        }

        // GetValue looks for the first pair with the names, so it finds one for the names of any pair
        var step = Math.Max(1, pairs.Count / KeyValueSampleCount);
        for (var i = 0; i < pairs.Count; i += step)
        {
            var names = pairs[i].Names.ToArray();
            var value = root.GetValue(names);
            FuzzAssert.True(value is not null, $"GetValue({string.Join(", ", names.Select(FuzzAssert.Format))}) does not find the pair {i}");
            var first = pairs.Find(pair => pair.Names.SequenceEqual(names, StringComparer.Ordinal));
            FuzzAssert.True(first is not null && ReferenceEquals(first.Value, value), $"GetValue({string.Join(", ", names.Select(FuzzAssert.Format))}) is not the value of the first pair with these names");
        }
    }

    /// <summary>
    /// Edits an entry and a value of a document that has no mistake, or only text to skip on a line, whose recovery does not
    /// depend on the lines around it: the edited text reads as the edited tree.
    /// </summary>
    private static void CheckEdits(TomlSyntaxTree tree, int choice)
    {
        // The diagnostics from TOML0020 depend on the whole document: they change with the entries, and the tree does not
        if (tree.GetDiagnostics().Any(diagnostic => diagnostic.Id is not ("TOML0004" or "TOML0005" or "TOML0013") && string.CompareOrdinal(diagnostic.Id, "TOML0020") < 0))
            return;

        var root = tree.GetRoot();
        var added = SyntaxFactory.TomlProperty("fuzz-key", SyntaxFactory.ParseValue("9 # c"));
        var index = choice % (root.Entries.Count + 1);
        CheckEdit(tree, root.AddEntries(added), "Adding an entry");
        CheckEdit(tree, root.WithEntries(root.Entries.Insert(index, added)), $"Inserting an entry at {index}");
        if (index < root.Entries.Count)
        {
            CheckEdit(tree, root.WithEntries(root.Entries.RemoveAt(index)), $"Removing the entry {index}");
            CheckEdit(tree, root.ReplaceNode(root.Entries[index], added), $"Replacing the entry {index}");
        }

        var values = root.DescendantNodes().OfType<TomlValueSyntax>().ToList();
        if (values.Count > 0)
        {
            var value = values[choice % values.Count];
            CheckEdit(tree, root.ReplaceNode(value, SyntaxFactory.ParseValue("9 # c")), $"Replacing the value {FuzzAssert.Format(value.ToString())}");
        }
    }

    private static void CheckEdit(TomlSyntaxTree tree, TomlDocumentSyntax edited, string editText)
    {
        var text = edited.ToFullString();
        var reparsed = TomlSyntaxTree.ParseText(text, tree.Options).GetRoot();
        FuzzAssert.Equal(Describe(edited), Describe(reparsed), $"{editText} writes a text that does not read as the edited tree: {FuzzAssert.Format(text)}");

        static string Describe(TomlDocumentSyntax document)
            => string.Join('\n', document.Entries.Where(entry => entry.FullSpan.Length > 0).Select(entry => $"{entry.Kind()} {entry}"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        using var document = FuzzResources.ReadJson(typeof(TomlFuzzTargets).Assembly, "toml-test.cases.json");
        foreach (var item in document.RootElement.EnumerateArray())
        {
            var name = item.GetProperty("name").GetString()!;
            var versions = item.GetProperty("versions").EnumerateArray().Select(version => version.GetString()).ToList();

            // Bit 0 reads TOML 1.0, for the cases that are only valid or invalid in it
            byte flags = versions.Contains("1.1.0") ? (byte)0 : (byte)1;
            if (item.TryGetProperty("toml", out var toml))
            {
                yield return FuzzSeed.FromText(name, [flags, 0], toml.GetString()!);
            }
            else
            {
                // The cases that are not valid UTF-8 keep their bytes, which FuzzText reads as unpaired surrogates
                yield return (name, [flags, 0, .. Convert.FromBase64String(item.GetProperty("tomlBase64").GetString()!)]);
            }
        }

        yield return FuzzSeed.FromText("edit-array", [2 << 1, 0], "x = [1, 2]\ny = { a = 1, b = 2 }\n");
        yield return FuzzSeed.FromText("edit-inline-table", [4 << 1, 0], "x = [1, 2]\ny = { a = 1, b = 2 }\n");
        yield return FuzzSeed.FromText("edit-skipped-text", [1 << 1, 0], "k = 1\n[a] junk = 2\nx = 1\n");
        yield return FuzzSeed.FromText("edit-skipped-pair", [0, 0], "a = 1 b = 2\n]foo\n");
        yield return FuzzSeed.FromText("edit-byte-order-mark", [0, 0], "\uFEFFa = 1\r\n# end");
        yield return FuzzSeed.FromText("edit-byte-order-mark-alone", [0, 0], "\uFEFF\n");
        yield return FuzzSeed.FromText("skipped-after-unfinished-pair", [0, 0], "inline-t = { nest =\n\n[\\inlist]\n");
        yield return FuzzSeed.FromText("long-header", [0, 0], $"[{string.Join('.', Enumerable.Repeat("a", 200))}]\n{string.Concat(Enumerable.Range(0, 200).Select(i => FormattableString.Invariant($"b{i}={i}\n")))}");
        yield return FuzzSeed.FromText("open-brackets", [0, 0], $"x={new string('[', 127)}\n{string.Join('.', Enumerable.Repeat("a", 200))}=1\n");
        yield return FuzzSeed.FromText("open-brackets-comments", [0, 0], $"x={string.Concat(Enumerable.Repeat("[{a=", 63))}\n{string.Concat(Enumerable.Repeat("#c\n", 200))}");
        yield return FuzzSeed.FromText("depth", [0, 1], "a = [[1], [[2]], { b = { c = [3] } }]\n[t]\nx = { y = [ { z = 1 } ] }\n");
        yield return FuzzSeed.FromText("strings", [0, 0], "\"k\\ty\".'q' = \"a\\u00e9b\\u12\\\"c\u0001d\\x4\\U00110000\\e\\q\"\r\nb = \"\"\"\r\n x\\  \r\n\r\n  y\r\nz\r\"\"\"\"\"\nc = '''\nq\r\nr''''' # c\nd = 'it\u007fs' \ne = \"\U0001F600 tail\\");
        yield return FuzzSeed.FromText("strings-1.0", [1, 0], "a = \"\\e\\x41\"\nb = \"\"\"\\\n  c\\\"\"\"\" \"\"\"\nc = \"unterminated\nd = '''abc");
    }

    private sealed class CountingWalker() : TomlSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int TokenCount { get; private set; }

        public int TriviaCount { get; private set; }

        public override void VisitToken(SyntaxToken token)
        {
            TokenCount++;
            base.VisitToken(token);
        }

        public override void VisitTrivia(SyntaxTrivia trivia) => TriviaCount++;
    }
}
