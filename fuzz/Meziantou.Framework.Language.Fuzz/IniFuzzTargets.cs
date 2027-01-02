using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Ini;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// INI documents in every dialect the options describe: the shared invariants, the grouping of the properties under
/// their section, the lookups against a scan of the entries, and <see cref="IniDocumentSyntax.SetValue"/>, whose value
/// must read back from the edited document and from its text parsed again, without changing the other values. The same
/// goes for <see cref="IniDocumentSyntax.SetValues"/>, and for <see cref="IniDocumentSyntax.RemoveProperties"/> and
/// <see cref="IniDocumentSyntax.RemoveSections"/>, whose keys are gone from the text they write. A second target reads
/// the git dialect and the escapes of the generic one, where every value, line breaks included, reads back exactly. The
/// edits of a property that is not part of a document any more, and the entries inserted in a document they were not
/// written for, read back as well.
/// </summary>
public static class IniFuzzTargets
{
    /// <summary>Separates the document from the value <see cref="IniDocumentSyntax.SetValue"/> writes (an invalid UTF-8 byte, so it never ends a character).</summary>
    private const byte ValueSeparator = 0xFF;

    private const int LookupSampleCount = 8;

    private static readonly string[] Tokens =
    [
        "[", "]", "[section]", "[remote \"origin\"]", "=", ":", " = ", ";", "#", " ;", " #", "\"", "'", "\"a;b\"", "'x'", "\n", "\r\n", "\r", "\t", "    ", " ", "\uFEFF",
        "key", "Key", "KEY", "name[fr]", "my key", "value", "true", "http://host/#top", "\\", "\n    continued", "\n\n", "[]", "[[", "]]",
        "\\\n", "\\\r\n", "\\\"", "\\\\", "\\n", "\\t", "\\b", "\\r", "\\0", "\\;", "\\#", "\\'", "\\x", "[remote \"a\\\"b\"]", "[branch.main]", "x\"y z\"w",
    ];

    /// <summary>
    /// Byte 0: the options (bits 0-1 inline comments, 2 keys without value, 3 multiline values, 4 no quoted values, 5 report
    /// duplicates and only '=' as a separator, 6 ordinal section names, 7 the other edits). Byte 1: bit 0 sets a value, the
    /// other bits pick the property; with bit 7 of byte 0, bits 0-1 pick SetValue, SetValues, RemoveProperties, or
    /// RemoveSections, and the other bits what they edit. Then the document, then 0xFF and the value to set.
    /// </summary>
    [FuzzTarget("language-ini")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(byte flags, byte edit, ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, ValueSeparator));
        var value = FuzzText.Decode(data);
        var options = new IniParseOptions
        {
            InlineComments = (IniInlineCommentMode)((flags & 3) % 3),
            AllowKeysWithoutValue = (flags & 4) != 0,
            AllowMultilineValues = (flags & 8) != 0,
            AllowQuotedValues = (flags & 16) == 0,
            ReportDuplicates = (flags & 32) != 0,
            AllowColonSeparator = (flags & 32) == 0,
            SectionNameComparer = (flags & 64) == 0 ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal,
        };

        Run(options, otherEdits: (flags & 128) != 0, edit, text, value, newSection: "fuzz-section");
    }

    /// <summary>
    /// Byte 0: bit 0 the git dialect; otherwise the escapes of the generic dialect, with bits 1-2 inline comments, 3 keys
    /// without value, 4 no quoted values, and 5 multiline values. Bit 6 reports duplicates, and bit 7 picks the other edits.
    /// Then as <see cref="Parse"/>. A new section is named after the value, so that git writes the value as a subsection.
    /// </summary>
    [FuzzTarget("language-ini-dialects")]
    [FuzzSeedSource(nameof(GetDialectSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ParseDialects(byte flags, byte edit, ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(FuzzReader.ReadUntil(ref data, ValueSeparator));
        var value = FuzzText.Decode(data);
        var options = (flags & 1) != 0
            ? IniParseOptions.Git with { ReportDuplicates = (flags & 64) != 0 }
            : new IniParseOptions
            {
                AllowEscapes = true,
                InlineComments = (IniInlineCommentMode)((flags >> 1 & 3) % 3),
                AllowKeysWithoutValue = (flags & 8) != 0,
                AllowQuotedValues = (flags & 16) == 0,
                AllowMultilineValues = (flags & 32) != 0,
                ReportDuplicates = (flags & 64) != 0,
            };

        if (options.Dialect == IniDialect.Git && SyntaxFacts.IsValidSectionName("fuzz." + value, options))
        {
            var section = SyntaxFactory.IniSection("fuzz." + value, options);
            FuzzAssert.Equal("fuzz." + value, section.Name, "The section name written for the git dialect does not read back");
        }

        Run(options, otherEdits: (flags & 128) != 0, edit, text, value, newSection: "fuzz." + value);
    }

    private static void Run(IniParseOptions options, bool otherEdits, byte edit, string text, string value, string newSection)
    {
        var tree = IniSyntaxTree.ParseText(text, options);

        // No node carries the diagnostics that depend on several entries: the names used twice, and the lines indented under a key without a value
        var diagnosticsOnNodes = !options.ReportDuplicates && !(options.AllowMultilineValues && options.AllowKeysWithoutValue);
        var shape = SyntaxTreeInvariants.Check(tree, text, "INI", diagnosticsOnNodes, diagnosticsInSourceOrder: true);
        var root = tree.GetRoot();
        FuzzAssert.True(root.Options == options, "The document does not keep the options it was parsed with");

        var layout = CheckLayout(root);
        var pairs = SampleLookups(layout);
        foreach (var (section, key) in pairs)
        {
            FuzzAssert.Equal(ExpectedValue(layout, options, section, key), root.GetValue(section, key), $"GetValue({FuzzAssert.Format(section)}, {FuzzAssert.Format(key)}) does not return the value of the last matching property");
        }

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

        if (otherEdits)
        {
            switch (edit & 3)
            {
                case 0:
                    SetValue(root, options, layout, pairs, edit >> 2, value, newSection);
                    EditDetached(tree, pairs, edit >> 2, value);
                    InsertEntry(tree, pairs, edit >> 2, value);
                    break;
                case 1:
                    SetValues(root, options, pairs, edit >> 2, value);
                    break;
                case 2:
                    RemoveProperties(root, options, pairs, edit >> 2);
                    break;
                default:
                    RemoveSections(root, options, layout, pairs, edit >> 2);
                    break;
            }
        }
        else if ((edit & 1) != 0)
        {
            SetValue(root, options, layout, pairs, edit >> 1, value, newSection);
        }
    }

    /// <summary>
    /// Sets up to three properties of the document, from the pair <paramref name="choice"/> picks on, to the value and
    /// to the value with a suffix, and a new one: each reads back as its value, and the other values do not change.
    /// </summary>
    private static void SetValues(IniDocumentSyntax root, IniParseOptions options, List<(string? Section, string Key)> pairs, int choice, string value)
    {
        var values = new List<(string? Section, string Key, string Value)>();
        for (var i = 0; i < Math.Min(3, pairs.Count); i++)
        {
            var (section, key) = pairs[(choice + i) % pairs.Count];
            values.Add((section, key, i == 0 ? value : value + FormattableString.Invariant($"{i}")));
        }

        if (choice >= 32)
        {
            // Only new properties, in a section of the document and in a new one
            var section = pairs[choice % pairs.Count].Section;
            values = [(section, "fuzz-a", value), ("fuzz-section", "fuzz-b", "b"), (section, "fuzz-c", "c"), ("fuzz-section", "fuzz-d", value)];
        }

        values.Add((null, "fuzz-new-key", "new"));

        // A value that a later one replaces is checked too, for a property of the document and for a new one
        CheckReplacedValue(root, [values[0], values[0] with { Value = "1" }]);
        CheckReplacedValue(root, [(null, "fuzz-new-key", value), (null, "fuzz-new-key", "1")]);

        IniDocumentSyntax edited;
        try
        {
            edited = root.SetValues(values);
        }
        catch (ArgumentException)
        {
            // Documented for a key, section, or value that cannot be written the way the options read it
            return;
        }

        var editedText = edited.ToFullString();
        var setText = $"SetValues({string.Join(", ", values.Select(item => $"{FuzzAssert.Format(item.Section)}/{FuzzAssert.Format(item.Key)} = {FuzzAssert.Format(item.Value)}"))})";
        var reparsed = IniSyntaxTree.ParseText(editedText, options).GetRoot();
        foreach (var (section, key, _) in values)
        {
            // When a property is set more than once, the last value wins
            var expected = ReadBack(options, values.Last(item => SameSection(options.SectionNameComparer, section, item.Section) && options.NameComparer.Equals(key, item.Key)).Value);
            FuzzAssert.Equal(expected, edited.GetValue(section, key), $"The document returned by {setText} does not have the value of {FuzzAssert.Format(section)}/{FuzzAssert.Format(key)}");
            FuzzAssert.Equal(expected, reparsed.GetValue(section, key), $"The text written by {setText} does not read back as the value of {FuzzAssert.Format(section)}/{FuzzAssert.Format(key)}: {FuzzAssert.Format(editedText)}");
        }

        var added = values.Where(item => root.GetValue(item.Section, item.Key) is null).ToList();
        if (added.Count == values.Count)
        {
            // Properties that are all new are written in one edit as they are one at a time
            var expected = values.Aggregate(root, (document, item) => document.SetValue(item.Section, item.Key, item.Value)).ToFullString();
            FuzzAssert.Equal(expected, editedText, $"{setText} does not write the text that SetValue writes for each value");
        }

        AssertOtherValuesUnchanged(root, reparsed, pairs, pair => values.Exists(item => SameSection(options.SectionNameComparer, pair.Section, item.Section) && options.NameComparer.Equals(pair.Key, item.Key)), setText, editedText);
    }

    /// <summary>Setting <paramref name="values"/>, which are for the same property, in one edit throws exactly when setting them one after the other does.</summary>
    private static void CheckReplacedValue(IniDocumentSyntax root, (string? Section, string Key, string Value)[] values)
    {
        var expected = Try(() => values.Aggregate(root, (document, item) => document.SetValue(item.Section, item.Key, item.Value)));
        var actual = Try(() => root.SetValues(values));
        var context = $"{FuzzAssert.Format(values[0].Section)}/{FuzzAssert.Format(values[0].Key)} set to {FuzzAssert.Format(values[0].Value)}, then to {FuzzAssert.Format(values[1].Value)}";
        FuzzAssert.Equal(expected is null, actual is null, $"SetValues and SetValue do not both throw for {context}");
        FuzzAssert.Equal(expected?.GetValue(values[0].Section, values[0].Key), actual?.GetValue(values[0].Section, values[0].Key), $"SetValues and SetValue do not give the same value for {context}");

        static IniDocumentSyntax? Try(Func<IniDocumentSyntax> edit)
        {
            try
            {
                return edit();
            }
            catch (ArgumentException)
            {
                // Documented for a key, section, or value that cannot be written the way the options read it
                return null;
            }
        }
    }

    /// <summary>
    /// Renames a property, then sets the value of the result, which no document holds: the document it goes back into reads
    /// both, and its other entries do not change.
    /// </summary>
    private static void EditDetached(IniSyntaxTree tree, List<(string? Section, string Key)> pairs, int choice, string value)
    {
        const string NewKey = "fuzz-renamed-key";
        var root = tree.GetRoot();
        var (section, key) = pairs[choice % pairs.Count];
        if (HoldsKey(root, NewKey) || root.GetProperties(section, key).LastOrDefault() is not { } property)
            return;

        IniDocumentSyntax edited;
        try
        {
            edited = root.ReplaceNode(property, property.WithKey(NewKey).WithValue(value));
        }
        catch (ArgumentException)
        {
            // Documented for a value that cannot be written the way the options read it
            return;
        }

        CheckEditedEntries(tree, edited, section, NewKey, value, pairs, (section, key), $"WithKey({FuzzAssert.Format(NewKey)}).WithValue({FuzzAssert.Format(value)}) on {FuzzAssert.Format(section)}/{FuzzAssert.Format(key)}");
    }

    /// <summary>Inserts a property built without the options of the document before each entry in turn, up to a few: it reads back, and the other entries do not change.</summary>
    private static void InsertEntry(IniSyntaxTree tree, List<(string? Section, string Key)> pairs, int choice, string value)
    {
        const string NewKey = "fuzz-inserted-key";
        var root = tree.GetRoot();
        if (HoldsKey(root, NewKey) || !SyntaxFacts.IsValidValue(value))
            return;

        var index = choice % (root.Entries.Count + 1);

        // What follows a header on its line stays there, so nothing goes in between
        if (index < root.Entries.Count && root.Entries[index] is IniSkippedTextSyntax)
            return;

        IniDocumentSyntax edited;
        try
        {
            edited = root.WithEntries(root.Entries.Insert(index, SyntaxFactory.IniProperty(NewKey, value)));
        }
        catch (ArgumentException)
        {
            // Documented for an entry that cannot be written the way the options read it
            return;
        }

        var section = root.Entries.Take(index).OfType<IniSectionSyntax>().LastOrDefault();
        if (section is { NameToken.IsMissing: true })
            return;

        CheckEditedEntries(tree, edited, section?.Name, NewKey, value, pairs, editedPair: null, $"Inserting {FuzzAssert.Format(NewKey)} = {FuzzAssert.Format(value)} at {index}");
    }

    /// <summary>Whether the document may already hold the key that an edit adds, which the fuzzer takes from the target.</summary>
    private static bool HoldsKey(IniDocumentSyntax root, string key) => root.ToFullString().Contains(key, StringComparison.OrdinalIgnoreCase);

    private static void CheckEditedEntries(IniSyntaxTree tree, IniDocumentSyntax edited, string? section, string key, string value, List<(string? Section, string Key)> pairs, (string? Section, string Key)? editedPair, string editText)
    {
        var options = tree.Options;
        var editedText = edited.ToFullString();
        var reparsedTree = IniSyntaxTree.ParseText(editedText, options);
        var reparsed = reparsedTree.GetRoot();
        var expected = ReadBack(options, value);
        FuzzAssert.Equal(expected, edited.GetValue(section, key), $"{editText} does not set the value");
        FuzzAssert.Equal(expected, reparsed.GetValue(section, key), $"The text written by {editText} does not read back as the value: {FuzzAssert.Format(editedText)}");
        AssertOtherValuesUnchanged(tree.GetRoot(), reparsed, pairs, pair => editedPair is { } item && SameSection(options.SectionNameComparer, pair.Section, item.Section) && options.NameComparer.Equals(pair.Key, item.Key), editText, editedText);

        var expectedDiagnostics = string.Join('\n', reparsedTree.GetDiagnostics());
        FuzzAssert.Equal(expectedDiagnostics, string.Join('\n', tree.WithRoot(edited).GetDiagnostics()), $"The diagnostics after {editText} are not those of the edited text: {FuzzAssert.Format(editedText)}");
    }

    /// <summary>Removes the properties of a pair of the document: none is left after a reparse, and the other values do not change.</summary>
    private static void RemoveProperties(IniDocumentSyntax root, IniParseOptions options, List<(string? Section, string Key)> pairs, int choice)
    {
        var (section, key) = pairs[choice % pairs.Count];
        var edited = root.RemoveProperties(section, key);
        var editedText = edited.ToFullString();
        var removeText = $"RemoveProperties({FuzzAssert.Format(section)}, {FuzzAssert.Format(key)})";
        FuzzAssert.True(edited.GetValue(section, key) is null, $"The document returned by {removeText} still has the property");

        var reparsed = IniSyntaxTree.ParseText(editedText, options).GetRoot();
        FuzzAssert.True(reparsed.GetValue(section, key) is null, $"The text written by {removeText} still has the property: {FuzzAssert.Format(editedText)}");
        AssertOtherValuesUnchanged(root, reparsed, pairs, pair => SameSection(options.SectionNameComparer, pair.Section, section) && options.NameComparer.Equals(pair.Key, key), removeText, editedText);
    }

    /// <summary>Removes the sections of a name of the document: none of their properties is left after a reparse, and the other values do not change.</summary>
    private static void RemoveSections(IniDocumentSyntax root, IniParseOptions options, Layout layout, List<(string? Section, string Key)> pairs, int choice)
    {
        var names = layout.Sections.Where(item => !item.Section.NameToken.IsMissing).Select(item => item.Section.Name).ToList();
        var name = names.Count == 0 || choice % (names.Count + 1) == names.Count ? "fuzz-missing-section" : names[choice % (names.Count + 1)];
        var edited = root.RemoveSections(name);
        var editedText = edited.ToFullString();
        var removeText = $"RemoveSections({FuzzAssert.Format(name)})";
        FuzzAssert.True(edited.Sections.All(section => !options.SectionNameComparer.Equals(section.Name, name)), $"The document returned by {removeText} still has the section");

        var reparsed = IniSyntaxTree.ParseText(editedText, options).GetRoot();
        FuzzAssert.True(reparsed.Sections.All(section => section.NameToken.IsMissing || !options.SectionNameComparer.Equals(section.Name, name)), $"The text written by {removeText} still has the section: {FuzzAssert.Format(editedText)}");
        foreach (var (section, key) in pairs)
        {
            if (section is not null && options.SectionNameComparer.Equals(section, name))
            {
                FuzzAssert.True(reparsed.GetValue(section, key) is null, $"The text written by {removeText} still has {FuzzAssert.Format(key)}: {FuzzAssert.Format(editedText)}");
            }
        }

        AssertOtherValuesUnchanged(root, reparsed, pairs, pair => pair.Section is not null && options.SectionNameComparer.Equals(pair.Section, name), removeText, editedText);
    }

    private static void AssertOtherValuesUnchanged(IniDocumentSyntax root, IniDocumentSyntax reparsed, List<(string? Section, string Key)> pairs, Func<(string? Section, string Key), bool> isEdited, string editText, string editedText)
    {
        foreach (var pair in pairs)
        {
            if (isEdited(pair))
                continue;

            FuzzAssert.Equal(root.GetValue(pair.Section, pair.Key), reparsed.GetValue(pair.Section, pair.Key), $"{editText} changes the value of {FuzzAssert.Format(pair.Section)}/{FuzzAssert.Format(pair.Key)}: {FuzzAssert.Format(editedText)}");
        }
    }

    private static bool SameSection(StringComparer comparer, string? left, string? right)
        => left is null ? right is null : right is not null && comparer.Equals(left, right);

    /// <summary>Checks that the properties are grouped under the section header before them, and returns that grouping.</summary>
    private static Layout CheckLayout(IniDocumentSyntax root)
    {
        var global = new List<IniPropertySyntax>();
        var sections = new List<(IniSectionSyntax Section, List<IniPropertySyntax> Properties)>();
        foreach (var entry in root.Entries)
        {
            switch (entry)
            {
                case IniSectionSyntax section:
                    _ = section.Name;
                    sections.Add((section, []));
                    break;

                case IniPropertySyntax property:
                    _ = property.Key;
                    _ = property.Value;
                    (sections.Count == 0 ? global : sections[^1].Properties).Add(property);
                    break;
            }
        }

        FuzzAssert.True(root.GlobalProperties.AsEnumerable().SequenceEqual(global, ReferenceEqualityComparer.Instance), "GlobalProperties are not the properties before the first section header");
        FuzzAssert.True(root.Sections.AsEnumerable().SequenceEqual(sections.Select(item => item.Section), ReferenceEqualityComparer.Instance), "Sections are not the section headers of the entries");
        foreach (var (section, properties) in sections)
        {
            FuzzAssert.True(section.Properties.AsEnumerable().SequenceEqual(properties, ReferenceEqualityComparer.Instance), $"The properties of the section {FuzzAssert.Format(section.Name)} are not the properties up to the next header");
        }

        return new Layout(global, sections);
    }

    /// <summary>Picks a few (section, key) pairs of the document to look up, and one that it does not have.</summary>
    private static List<(string? Section, string Key)> SampleLookups(Layout layout)
    {
        var all = new List<(string? Section, string Key)>();
        foreach (var property in layout.Global)
        {
            if (!property.KeyToken.IsMissing)
            {
                all.Add((null, property.Key));
            }
        }

        foreach (var (section, properties) in layout.Sections)
        {
            if (section.NameToken.IsMissing)
                continue;

            foreach (var property in properties)
            {
                if (!property.KeyToken.IsMissing)
                {
                    all.Add((section.Name, property.Key));
                }
            }
        }

        var result = new List<(string? Section, string Key)>();
        var step = Math.Max(1, all.Count / LookupSampleCount);
        for (var i = 0; i < all.Count; i += step)
        {
            result.Add(all[i]);
        }

        result.Add((null, "fuzz-missing-key"));
        return result;
    }

    /// <summary>Gets the value of the last property named <paramref name="key"/> of the sections named <paramref name="section"/>, by scanning the entries.</summary>
    private static string? ExpectedValue(Layout layout, IniParseOptions options, string? section, string key)
    {
        IEnumerable<IniPropertySyntax> properties = section is null
            ? layout.Global
            : layout.Sections.Where(item => !item.Section.NameToken.IsMissing && options.SectionNameComparer.Equals(item.Section.Name, section)).SelectMany(item => item.Properties);
        return properties.LastOrDefault(property => !property.KeyToken.IsMissing && options.NameComparer.Equals(property.Key, key))?.Value;
    }

    /// <summary>Gets what a value set in a document reads back as.</summary>
    /// <remarks>
    /// The lines of a value written on lines of their own are read back joined with <c>\n</c>, whichever line break
    /// separated them. Escapes write it on one line, as it is.
    /// </remarks>
    private static string ReadBack(IniParseOptions options, string value)
        => options.Dialect == IniDialect.Git || options.AllowEscapes ? value : value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static void SetValue(IniDocumentSyntax root, IniParseOptions options, Layout layout, List<(string? Section, string Key)> pairs, int choice, string value, string newSection)
    {
        // An existing property (the last pair is the key the document does not have), or a key of a new section
        var (section, key) = choice % (pairs.Count + 1) is var index && index < pairs.Count
            ? pairs[index]
            : (layout.Sections.Count > 0 ? newSection : null, "fuzz-key");

        IniDocumentSyntax edited;
        try
        {
            edited = root.SetValue(section, key, value);
        }
        catch (ArgumentException)
        {
            // Documented for a key, section, or value that cannot be written the way the options read it
            return;
        }

        var expected = ReadBack(options, value);
        var setText = $"SetValue({FuzzAssert.Format(section)}, {FuzzAssert.Format(key)}, {FuzzAssert.Format(value)})";
        FuzzAssert.Equal(expected, edited.GetValue(section, key), $"The document returned by {setText} does not have the value");

        var editedText = edited.ToFullString();
        var reparsed = IniSyntaxTree.ParseText(editedText, options).GetRoot();
        FuzzAssert.Equal(expected, reparsed.GetValue(section, key), $"The text written by {setText} does not read back as the value: {FuzzAssert.Format(editedText)}");
        foreach (var (otherSection, otherKey) in pairs)
        {
            if (SameSection(options.SectionNameComparer, section, otherSection) && options.NameComparer.Equals(key, otherKey))
                continue;

            FuzzAssert.Equal(root.GetValue(otherSection, otherKey), reparsed.GetValue(otherSection, otherKey), $"{setText} changes the value of {FuzzAssert.Format(otherSection)}/{FuzzAssert.Format(otherKey)}: {FuzzAssert.Format(editedText)}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        yield return FuzzSeed.FromText("simple", [0, 0], "; leading comment\n[database]\nserver=localhost\nport: 5432\n\n# another comment\n[features]\nenabled=true\nempty=\n");
        yield return FuzzSeed.FromText("invalid", [0, 0], "[invalid\nkey without separator\n]=value\n");
        yield return Seed("global", 0, 1, "name=value\nother = 1 ; comment\n[s]\na=b\n", "new value");
        yield return FuzzSeed.FromText("quoted", [0, 3], "[remote \"origin\"]\nurl = \"http://host/#top\" ; note\nfetch='+refs/heads/*'\npath=\"a ;b\" c\n");
        yield return FuzzSeed.FromText("inline-anywhere", [2, 5], "password=abc#123\nurl=http://host/#top ; note\n[s] ; header comment\nk:v\n");
        yield return FuzzSeed.FromText("no-inline", [0, 0], "a=b;c\n  indented = value  \n[ spaced section ]\nName[fr]=nom\n");
        yield return FuzzSeed.FromText("keys-without-value", [4, 1], "[mysqld]\nskip-networking\nport=3306\n[mysqld]\nskip-networking\n");
        yield return FuzzSeed.FromText("multiline", [8, 1], "[paths]\nlist = first\n    second\n\n    # comment\n    third\nother=x\n    \nnext=y\n");
        yield return FuzzSeed.FromText("duplicates", [32 | 64, 7], "[A]\nk=1\nK=2\n[a]\nk=3\n[A]\nk=4\n");
        yield return FuzzSeed.FromText("crlf", [16, 1], "\uFEFF[s]\r\nk=\"v\"\r\n\r\n[t]\rk2=v2\r");
        yield return Seed("set-multiline", 8, 3, "[s]\nk = a\n    b\n", "x\ny\r\nz");
        yield return Seed("set-new-section", 0, 255, "[s]\nk=v\n; trailing comment\n", " needs quotes ");

        // Bit 7 of the options picks the other edits
        const string Edited = "; header\n\nglobal=1\n; about a\n[a]\nk=1\nk=2 ; inline\nother=x\n\n; about b\n[b]\nk=3\n[A]\nk=4\n";
        yield return Seed("set-values", 128, 1 | (1 << 2), Edited, "v");
        yield return Seed("set-values-multiline", 128 | 8, 1 | (2 << 2), "[s]\nk = a\n    b\nother = c\n    d\n", "x\ny");
        yield return Seed("remove-properties", 128, 2 | (1 << 2), Edited, "");
        yield return Seed("remove-properties-multiline", 128 | 8 | 4, 2, "key\n    continued\nother=1\n  more\n[s]\nflag\n", "");
        yield return Seed("remove-sections", 128, 3, Edited, "");
        yield return Seed("remove-sections-ordinal", 128 | 64, 3 | (2 << 2), Edited, "");
        yield return Seed("set-values-new", 128, 1 | (33 << 2), Edited, "v");
        yield return Seed("set-values-new-multiline", 128 | 8, 1 | (32 << 2), "\uFEFF; head\n\n; first\n  k = a\n    b\n[s]\nx:1", "x\ny");
        yield return Seed("detached-no-quotes", 128 | 16, 0, "[a]\nx = 1\nsafe = true\n", "a;b");
        yield return Seed("insert-byte-order-mark", 128, 0, "\uFEFFa=1\n", "2");
        yield return Seed("insert-byte-order-mark-section", 128, 0, "\uFEFF[s]\na=1\n", "2");
        yield return Seed("section-brackets", 128 | 64, 0, "[[Mm]akefile]\nindent_style = tab\n[makefile]\na=1\n[Makefile]\na=2\n[a]b] c\n[x ] ; ]\n", "space");
        yield return Seed("equals-only", 32 | 1, 1, "[Service]\nC:\\path=1\nExecStart=/bin/a \\\n  --b=1 \\\na: b\n", "x");
        yield return Seed("continuation-without-value", 128 | 8 | 4 | 32, 0, "first = 1\nsecond = 2\nk\n  x = 1\n", "a much longer value than before");
        yield return Seed("remove-sections-missing", 128 | 2, 3 | (63 << 2), "[s] # c\nk=v # c\n[t]\n", "");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDialectSeeds()
    {
        const string Git = "[core]\n\tbare = false\n[remote \"origin\"]\n\turl = https://example.com/repo.git\n\tfetch = +refs/heads/*:refs/remotes/origin/* ; comment\n[alias]\n\tlg = log --graph \\\n\t\t--oneline\n\tsay = \"!echo \\\"hello\\\" # not a comment\"\n";
        yield return Seed("git", 1, 0, Git, "");
        yield return Seed("git-set", 1, 1 | (1 << 1), Git, "a;b \\ \"c\"\nd\te");
        yield return Seed("git-new-subsection", 1, 1 | (63 << 1), "[core]\nk=v\n", "a\"b\\c");
        yield return Seed("git-values", 1, 1, "k = x\"y z\"w\nk2 = b\\\\c\\nd\nk3 = first \\\r\n  second\nk4 = \"q \\\n r\"\nflag\nk5 = b\\", " padded ");
        yield return Seed("git-errors", 1 | 64, 0, "[remote \"a\"]\nk = b\\x\nk = \"open\n[remote \"a\"]\n[remote \"b]\n", "");
        yield return Seed("git-edits", 1 | 128, 3, "[remote \"a\"]\nk = 1\n[Remote \"A\"]\nk = 2\n[remote \"a\"]\nk = 3\\", "");
        yield return Seed("git-dangling-backslash", 1 | 128, 1 | (1 << 2), "[s]\nk = b \\", "v");

        yield return Seed("git-detached", 1 | 128, 0, "[a]\nx = 1\nsafe = true\n", "C:\\dir\\");
        yield return Seed("git-detached-quotes", 1 | 128, 0, "[a]\nx = 1\nsafe = true\n", "a;\"b");
        yield return Seed("git-insert-last", 1 | 128, 2 << 2, "[s]\na = x\\\r", "1");
        yield return Seed("git-whitespace", 1, 1, "[a]\nx = \u00A0v\u00A0\ny = \u000Bv\nz = 1\rb = 2\nw = \"a\rb\" \r", "a\rb");
        yield return Seed("git-names", 1, 1, "[a.B]\nx = 1\nurl: foo = bar\nflag ; comment\nflag\nmy_key = 1\n[a_b]\n[ a ]\n[a.B \"C\"]\nx = 2\n", "v");

        const string Escapes = "path = C:\\\\temp\nquote = \"say \\\"hi\\\"\"\nhash = a \\# b\nsingle = 'it\\'s'\nraw = C:\\path\\x\n";
        yield return Seed("escapes", 0, 0, Escapes, "");
        yield return Seed("escapes-set", 0, 1 | (2 << 1), Escapes, " both \" and ' ;\r\n\\");
        yield return Seed("escapes-anywhere", 4, 1, "k = a\\;b#c\nl = \\\"a\"\n", "a;b#c");
        yield return Seed("escapes-no-quotes-multiline", 16 | 32, 1, "k = a\n    b\nl = \"x\"\n", "x\ny");
        yield return Seed("escapes-set-values", 128, 1 | (1 << 2), Escapes, "\"v\"");
    }

    private static (string Name, byte[] Data) Seed(string name, byte flags, byte edit, string text, string value)
        => new(name, (byte[])[flags, edit, .. FuzzText.Encode(text), ValueSeparator, .. FuzzText.Encode(value)]);

    private sealed record Layout(List<IniPropertySyntax> Global, List<(IniSectionSyntax Section, List<IniPropertySyntax> Properties)> Sections);

    private sealed class CountingWalker() : IniSyntaxWalker(SyntaxWalkerDepth.Trivia)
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
