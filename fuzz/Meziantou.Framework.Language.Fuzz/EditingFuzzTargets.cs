using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Language.Css;
using Meziantou.Framework.Language.Ini;
using Meziantou.Framework.Language.Json;
using Meziantou.Framework.Language.Regex;
using Meziantou.Framework.Language.Shell;
using Meziantou.Framework.Language.Toml;
using Meziantou.Framework.Language.Xml;

namespace Meziantou.Framework.Language.Fuzz;

/// <summary>
/// The edits that every language shares: a tree edited node by node has the properties of a parsed one, its diagnostics stay
/// inside its text, and the changes between two trees or two texts turn one into the other.
/// </summary>
public static class EditingFuzzTargets
{
    /// <summary>Separates the two texts (an invalid UTF-8 byte, so it never ends a character).</summary>
    private const byte TextSeparator = 0xFF;

    private const int MaxTextLength = 4096;

    /// <summary>
    /// What cmd ignores between two commands: the delimiters, the blanks, and the lone carriage returns. The line feed of a
    /// <c>\r\n</c> is not in the set, so trimming never goes past a line break.
    /// </summary>
    private const string CmdIgnoredCharacters = ",;= \t\v\f\r";

    private static readonly (string DiagnosticPrefix, Func<string, SyntaxTree> Parse)[] Languages =
    [
        ("JSON", text => JsonSyntaxTree.ParseText(text)),
        ("CSS", text => CssSyntaxTree.ParseText(text)),
        ("INI", text => IniSyntaxTree.ParseText(text)),
        ("TOML", text => TomlSyntaxTree.ParseText(text)),
        ("XML", text => XmlSyntaxTree.ParseText(text)),
        ("REGEX", text => RegexSyntaxTree.ParseText(text, RegexDialect.Net)),
        ("SHELL", text => ShellSyntaxTree.ParseText(text, ShellDialect.Bash)),
        ("SHELL", text => ShellSyntaxTree.ParseText(text, ShellDialect.PowerShell)),
        ("SHELL", text => ShellSyntaxTree.ParseText(text, ShellDialect.Cmd)),
    ];

    private static readonly ShellDialect[] ShellDialects = [ShellDialect.Bash, ShellDialect.Sh, ShellDialect.Zsh, ShellDialect.PowerShell, ShellDialect.Cmd];

    private static readonly SyntaxRemoveOptions[] RemoveOptions =
    [
        SyntaxRemoveOptions.KeepNoTrivia, SyntaxRemoveOptions.KeepLeadingTrivia, SyntaxRemoveOptions.KeepTrailingTrivia,
        SyntaxRemoveOptions.KeepExteriorTrivia, SyntaxRemoveOptions.KeepExteriorTrivia | SyntaxRemoveOptions.KeepEndOfLine,
    ];

    private static readonly (int Language, string Text)[] Documents =
    [
        (0, "{\"aaaaaaaaaaaaaaaaaaaa\":1,\"b\":2,\"b\":3}"),
        (0, "[\n   01]"),
        (0, "[1 2]"),
        (0, "[1, /* one */ 2]"),
        (0, "{\n  \"a\": 1, // about a\n  \"b\": 2\n}"),
        (1, "a, /* legacy */ b { color: red; margin: 0 }\n@media (width > 1px) { c { d: e } }"),
        (2, "; comment\n[section]\na=1\na=2\n"),
        (3, "x = [\n  1, # one\n  2, # two\n  3 # three\n]\n[t]\ny = { a = 1, b = 2 }\n"),
        (4, "<root a=\"1\"><b>text</b><!-- c --><d/></root>"),
        (5, "(?<name>a|b)[c-e]{2,3}\\d+"),
        (6, "a & b; c | d && e # comment\ncat <<E\nx\nE\n"),
        (7, "$x = @(1, 2); foreach ($i in $x) { Write-Output $i }\n"),
        (8, "a & b\r\nif exist x (echo a) else echo b\r\nrem c\r\n"),
    ];

    private static readonly (int Dialect, string Text)[] Scripts =
    [
        (0, "a & b"), (0, "a &"), (0, "a\nb # c\n"), (0, "cat <<E\nx\nE"), (0, "cat <<E\nx\nE\nb"), (1, "a; b & c"), (2, "a; b"),
        (3, "a; b\nc"), (3, "a --% b  \nc --% d\t"), (4, "a & b\r\nc"), (4, "if exist x (a) & b"), (4, "for %%i in (1 2) do (a)"), (4, ":label\r\na"), (4, "a | rem x\r\nb"),
    ];

    private static readonly string[] Tokens =
    [
        "{", "}", "[", "]", "(", ")", ":", ",", "\"", "'", "\n", "\r\n", " ", "/*", "*/", "//", "#", ";", "&", "&&", "|", "||", "<", ">", "</", "/>", "=", "<<E\n", "\nE\n", "if ", "for ", "do ", "rem ", "\"a\":1", "a=1",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetEditSeeds()
    {
        for (var i = 0; i < Documents.Length; i++)
        {
            for (byte operation = 0; operation < 6; operation++)
            {
                yield return ($"document-{i}-{operation}", [(byte)Documents[i].Language, operation, 0, (byte)(3 + i), 0, .. Encoding.UTF8.GetBytes(Documents[i].Text)]);
            }
        }
    }

    /// <summary>
    /// Byte 0: the language. Byte 1: the edit. Byte 2: its options. Bytes 3-4: the edited item, and the one that is copied.
    /// Then the document.
    /// </summary>
    [FuzzTarget("language-editing")]
    [FuzzSeedSource(nameof(GetEditSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Edit(ReadOnlySpan<byte> data)
    {
        var (prefix, parse) = FuzzReader.Pick(Languages, FuzzReader.ReadByte(ref data));
        var operation = FuzzReader.ReadByte(ref data) % 6;
        var option = FuzzReader.ReadByte(ref data);
        var target = FuzzReader.ReadByte(ref data);
        var source = FuzzReader.ReadByte(ref data);
        var text = FuzzText.Decode(data);
        if (text.Length > MaxTextLength)
            return;

        var tree = parse(text);
        var root = tree.GetRoot();
        var nodes = root.DescendantNodes().Take(256).ToArray();
        if (nodes.Length == 0)
            return;

        var node = nodes[target % nodes.Length];
        var other = nodes[source % nodes.Length];
        SyntaxNode? updated;
        try
        {
            updated = operation switch
            {
                0 => root.RemoveNode(node, FuzzReader.Pick(RemoveOptions, option)),
                1 => root.ReplaceNode(node, other),
                2 => root.InsertNodesAfter(node, [other]),
                3 => root.InsertNodesBefore(node, [other]),
                4 => root.ReplaceToken(node.GetFirstToken(), node.GetFirstToken().WithLeadingTrivia().WithTrailingTrivia()),
                _ => root.ReplaceNodes(nodes, (_, rewritten) => rewritten),
            };
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Documented for a node that is not in a list, and for one that cannot be where the edit puts it
            return;
        }

        if (updated is null)
            return;

        var edited = tree.WithRoot(updated);
        var editedText = updated.ToFullString();
        SyntaxTreeInvariants.Check(edited, editedText, prefix, diagnosticsOnNodes: false, diagnosticsInSourceOrder: false);
        if (operation == 5)
        {
            FuzzAssert.Equal(text, editedText, "Replacing every node with itself changes the text");
        }

        CheckChanges(tree, edited);
        if (edited is JsonSyntaxTree)
        {
            CheckDuplicateNames(edited, editedText);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScriptSeeds()
        => Scripts.Select((script, index) => ($"script-{index}", (byte[])[(byte)script.Dialect, (byte)(index % 2), .. Encoding.UTF8.GetBytes(script.Text)]));

    /// <summary>
    /// Byte 0: the dialect. Byte 1: the statement a command is added after. Then the script. The new command is a statement of
    /// its own, and no other statement changes.
    /// </summary>
    [FuzzTarget("language-shell-insert-statement")]
    [FuzzSeedSource(nameof(GetScriptSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void InsertStatement(ReadOnlySpan<byte> data)
    {
        var dialect = FuzzReader.Pick(ShellDialects, FuzzReader.ReadByte(ref data));
        var index = (int)FuzzReader.ReadByte(ref data);
        var text = FuzzText.Decode(data);
        var tree = ShellSyntaxTree.ParseText(text, dialect);
        var statements = tree.GetRoot().Statements.Statements;
        if (text.Length > MaxTextLength || statements.Count == 0 || tree.GetDiagnostics().Length > 0)
            return;

        // The escape character of the dialect at the end of a statement applies to what is written after it, a line break included
        index %= statements.Count;
        var statementText = statements[index].ToFullString();
        if (statementText is [.., '\\' or '^' or '`'] || (dialect.Family == ShellDialectFamily.Cmd && statementText.AsSpan().TrimEnd("\r\n\x1A") is [.., '^']))
            return;

        // A line continuation, a comment, or a percent sign that cmd ignores can end the script out of the statement, and touch what is written in front of it
        var isLast = index == statements.Count - 1;
        var following = isLast ? tree.GetRoot().EndOfFileToken.ToFullString() : statements[index + 1].GetLeadingTrivia().ToFullString();
        if (isLast && following is ['\\' or '^' or '`' or '#' or '%', ..])
            return;

        // In cmd, they can be after the delimiters and the lone carriage returns it ignores, and a caret can be so between two statements too
        var afterDelimiters = following.AsSpan().TrimStart(CmdIgnoredCharacters);
        if (dialect.Family == ShellDialectFamily.Cmd && (afterDelimiters is ['^', ..] || (isLast && afterDelimiters is ['%', ..])))
            return;

        // Nothing runs between the here-documents of one line: a command written there is in the body of the second one
        if (statements[index] is PosixHereDocumentSyntax && index + 1 < statements.Count && statements[index + 1] is PosixHereDocumentSyntax)
            return;

        var updated = tree.GetRoot().InsertNodesAfter(statements[index], [Shell.SyntaxFactory.Command(dialect, "zzz")]).ToFullString();
        var parsed = ShellSyntaxTree.ParseText(updated, dialect).GetRoot().Statements.Statements;

        var expected = statements.Select(Describe).ToList();
        expected.Insert(index + 1, "Command zzz");
        FuzzAssert.Equal(string.Join('\n', expected), string.Join('\n', parsed.Select(Describe)), $"Adding a command after the statement {index} of {FuzzAssert.Format(text)} gives {FuzzAssert.Format(updated)}");

        // The delimiter that ends a here-document gets a line break when the command after it needs one
        string Describe(ShellStatementSyntax statement)
        {
            var description = statement.ToString().Trim();

            // The delimiters and the lone carriage returns that end a cmd command hold nothing, and go with the command in front of them
            return $"{statement.Kind()} {(dialect.Family == ShellDialectFamily.Cmd ? description.AsSpan().TrimEnd(CmdIgnoredCharacters) : description)}";
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        foreach (var (name, oldText, newText) in new[]
        {
            ("append", "a\r\nb", "a\r\nb\r\n"),
            ("overlap", "aaaa", "aaaaaa"),
            ("line-breaks", "a\rb\nc\r\nd\u0085e\u2028f", "a\r\nb\nc\rd"),
            ("empty", "", "abc"),
            ("surrogates", "a\U0001F600b", "a\U0001F601b"),
        })
        {
            yield return (name, [.. Encoding.UTF8.GetBytes(oldText), TextSeparator, .. Encoding.UTF8.GetBytes(newText)]);
        }
    }

    /// <summary>Two texts separated by 0xFF: the ranges between them, and the lines of each.</summary>
    [FuzzTarget("language-source-text")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    internal static void CompareTexts(ReadOnlySpan<byte> data)
    {
        var oldText = SourceText.From(FuzzText.Decode(FuzzReader.ReadUntil(ref data, TextSeparator)));
        var newText = SourceText.From(FuzzText.Decode(data));

        var delta = 0;
        var changes = new List<TextChange>();
        foreach (var range in newText.GetChangeRanges(oldText))
        {
            changes.Add(new TextChange(range.Span, newText.Text.Substring(range.Span.Start + delta, range.NewLength)));
            delta += range.NewLength - range.Span.Length;
        }

        FuzzAssert.Equal(newText.Text, oldText.WithChanges(changes).Text, "The change ranges do not turn the old text into the new one");
        CheckLines(oldText);
        CheckLines(newText);
    }

    private static void CheckLines(SourceText text)
    {
        var position = 0;
        foreach (var line in text.Lines)
        {
            FuzzAssert.Equal(position, line.Start, $"The line {line.LineNumber} does not start where the previous one ended");
            FuzzAssert.False(text.Text.AsSpan(line.Start, line.End - line.Start).ContainsAny('\r', '\n'), $"The line {line.LineNumber} contains a line break");
            position = line.End;
            if (text.Text.AsSpan(position).StartsWith("\r\n", StringComparison.Ordinal))
            {
                position += 2;
            }
            else if (position < text.Length)
            {
                FuzzAssert.True(text.Text[position] is '\r' or '\n', $"The line {line.LineNumber} ends at {position}, which is not a line break");
                position++;
            }
        }

        FuzzAssert.Equal(text.Length, position, "The lines do not cover the text");
    }

    private static void CheckChanges(SyntaxTree oldTree, SyntaxTree newTree)
    {
        var changes = newTree.GetChanges(oldTree);
        FuzzAssert.Equal(newTree.GetText().Text, oldTree.GetText().WithChanges(changes).Text, "The changes GetChanges reports do not turn the old text into the new one");
        foreach (var span in newTree.GetChangedSpans(oldTree))
        {
            FuzzAssert.True(span.End <= newTree.Length, $"The changed span {span} is outside the new text of {newTree.Length} characters");
        }
    }

    /// <summary>Whether a name is used twice is known without parsing the edited document again.</summary>
    private static void CheckDuplicateNames(SyntaxTree edited, string text)
    {
        var parsed = JsonSyntaxTree.ParseText(text);
        if (parsed.GetDiagnostics().Any(IsError) || edited.GetDiagnostics().Any(IsError))
            return;

        FuzzAssert.Equal(Describe(parsed), Describe(edited), $"The edited tree and a parse of {FuzzAssert.Format(text)} do not report the same names");

        static bool IsError(Diagnostic diagnostic) => diagnostic.Severity == DiagnosticSeverity.Error;
        static string Describe(SyntaxTree tree) => string.Join(' ', tree.GetDiagnostics().Select(diagnostic => $"{diagnostic.Id}{diagnostic.Location.SourceSpan}").Order(StringComparer.Ordinal));
    }
}
