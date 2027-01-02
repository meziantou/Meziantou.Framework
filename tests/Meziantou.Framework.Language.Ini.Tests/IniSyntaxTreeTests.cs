namespace Meziantou.Framework.Language.Ini.Tests;

public sealed class IniSyntaxTreeTests
{
    [Fact]
    public void ReadmeExample_Overview()
    {
        #region IniSyntaxTree_Overview
        var tree = IniSyntaxTree.ParseText("""
        ; comment
        [database]
        server=localhost
        port: 5432
        """);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_GetValue()
    {
        #region IniSyntaxTree_GetValue
        var root = IniSyntaxTree.ParseText("[database]\nport=5432\n").GetRoot();

        Assert.Equal("5432", root.GetValue("database", "port"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_PythonOptions()
    {
        #region IniSyntaxTree_PythonOptions
        var python = new IniParseOptions
        {
            InlineComments = IniInlineCommentMode.None,
            AllowQuotedValues = false,
            AllowMultilineValues = true,
        };

        var root = IniSyntaxTree.ParseText("[paths]\nhome = \"/home/user\" ; not a comment\nlist = a\n  b\n", python).GetRoot();
        Assert.Equal("\"/home/user\" ; not a comment", root.GetValue("paths", "home"));
        Assert.Equal("a\nb", root.GetValue("paths", "list"));
        #endregion
    }

    [Fact]
    public void ReadmeExample_KeysWithoutValue()
    {
        #region IniSyntaxTree_KeysWithoutValue
        var text = "[mysqld]\nskip-networking\n";
        var tree = IniSyntaxTree.ParseText(text, new IniParseOptions { AllowKeysWithoutValue = true });

        Assert.Empty(tree.GetDiagnostics());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Editing()
    {
        #region IniSyntaxTree_Editing
        var tree = IniSyntaxTree.ParseText("name=old");
        var property = (IniPropertySyntax)tree.GetRoot().Entries[0];

        IniDocumentSyntax updated = tree.GetRoot().ReplaceNode(property, property.WithValue("new"));

        Assert.Equal("name=new", updated.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_CommonEdits()
    {
        #region IniSyntaxTree_CommonEdits
        var root = IniSyntaxTree.ParseText("[database]\n  port = 5432\n[legacy]\nold = 1\n").GetRoot();

        root = root.SetValue("database", "host", "localhost"); // adds "  host = localhost" under port
        Assert.Equal("[database]\n  port = 5432\n  host = localhost\n[legacy]\nold = 1\n", root.ToFullString());

        root = root.RemoveProperties("database", "port");      // removes every "port" in the section, and its comments
        root = root.RemoveSections("legacy");                  // removes the headers and everything under them
        Assert.Equal("[database]\n  host = localhost\n", root.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_SetValues()
    {
        #region IniSyntaxTree_SetValues
        var root = IniSyntaxTree.ParseText("[database]\nhost = localhost\nport = 5432\n").GetRoot();

        root = root.SetValues([("database", "host", "db1"), ("database", "port", "5433")]);
        Assert.Equal("[database]\nhost = db1\nport = 5433\n", root.ToFullString());
        #endregion
    }

    public static TheoryData<string> RoundTripSamples => new()
    {
        "name=value",
        """
; leading comment
[database]
server=localhost
port: 5432

# another comment
[features]
enabled=true
empty=
""",
        """
[invalid
key without separator
]=value
""",
    };

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    public void Parse_Save_RoundTripsSamples(string text)
    {
        var tree = IniSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ParseText_DocumentationExample()
    {
        #region IniSyntaxTree_ParseText
        var tree = IniSyntaxTree.ParseText("[server]\nport = 8080\n");
        var port = tree.GetRoot().GetValue("server", "port");
        Assert.Equal("8080", port);
        #endregion
    }

    [Fact]
    public void ParseText_BuildsIniTree()
    {
        const string Text = """
[database]
server=localhost
port: 5432
""";

        var tree = IniSyntaxTree.ParseText(Text);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Collection(
            tree.GetRoot().Entries,
            entry =>
            {
                var section = Assert.IsType<IniSectionSyntax>(entry);
                Assert.Equal("database", section.Name);
            },
            entry =>
            {
                var property = Assert.IsType<IniPropertySyntax>(entry);
                Assert.Equal("server", property.Key);
                Assert.Equal("localhost", property.Value);
                Assert.Equal(SyntaxKind.EqualsToken, property.SeparatorToken.Kind());
            },
            entry =>
            {
                var property = Assert.IsType<IniPropertySyntax>(entry);
                Assert.Equal("port", property.Key);
                Assert.Equal("5432", property.Value);
                Assert.Equal(SyntaxKind.ColonToken, property.SeparatorToken.Kind());
                Assert.Equal(" ", property.ValueToken.LeadingTrivia.ToFullString());
            });
    }

    [Fact]
    public void ParseText_CommentsAreTriviaWithSourceLocations()
    {
        const string Text = """
; comment
[section]
key=value
""";

        var tree = IniSyntaxTree.ParseText(Text);
        var comment = Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.CommentTrivia);
        var section = Assert.IsType<IniSectionSyntax>(tree.GetRoot().Entries[0]);

        Assert.Equal("; comment", comment.ToString());
        Assert.Equal(Text.IndexOf(';', StringComparison.Ordinal), comment.Span.Start);
        Assert.Equal(Text.IndexOf('[', StringComparison.Ordinal), section.Span.Start);
    }

    [Fact]
    public void ParseText_InvalidIni_DoesNotThrowAndKeepsSkippedText()
    {
        const string Text = """
[missing
key without separator
]=value
[section] trailing text
""";

        var exception = Record.Exception(() => IniSyntaxTree.ParseText(Text));
        var tree = IniSyntaxTree.ParseText(Text);

        Assert.Null(exception);
        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.True(tree.GetRoot().ContainsSkippedText);
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.All(tree.GetDiagnostics(), diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public void ReplaceNode_ReplacesExactInstance_WhenNodeTextIsDuplicated()
    {
        var tree = IniSyntaxTree.ParseText("a=1\na=1");
        var properties = tree.GetRoot().Entries.OfType<IniPropertySyntax>().ToArray();
        IniDocumentSyntax updated = tree.GetRoot().ReplaceNode(properties[1], SyntaxFactory.IniProperty("a", "2"));

        Assert.Equal("a=1\na=2\n", updated.ToFullString());
    }

    [Fact]
    public void Rewriter_CanUpdatePropertyValues()
    {
        var tree = IniSyntaxTree.ParseText("name=old");
        var rewriter = new RenameValueRewriter();

        var updated = Assert.IsType<IniDocumentSyntax>(rewriter.Visit(tree.GetRoot()));

        Assert.Equal("name=new", updated.ToFullString());
    }

    [Theory]
    [InlineData("my key=1", "my key", "1")]
    [InlineData("Name[fr]=Bonjour", "Name[fr]", "Bonjour")]
    [InlineData("  key  =  value  ", "key", "value")]
    [InlineData("key = value ; comment", "key", "value")]
    [InlineData("password=abc#123", "password", "abc#123")]
    [InlineData("url=http://host/#top # comment", "url", "http://host/#top")]
    [InlineData("k=;x", "k", ";x")]
    [InlineData("k= ;x", "k", "")]
    [InlineData("k=\"a;b\" ; comment", "k", "a;b")]
    [InlineData("k='say \"hi\"'", "k", "say \"hi\"")]
    [InlineData("k=\"a\" \"b\"", "k", "\"a\" \"b\"")]
    [InlineData("k=\"unclosed", "k", "\"unclosed")]
    [InlineData("k=\"a ;b\" c", "k", "\"a")]
    [InlineData("k=\"a\";c", "k", "\"a\";c")]
    [InlineData("k=\"a\" ;c", "k", "a")]
    [InlineData("k='a' c ; d", "k", "'a' c")]
    [InlineData("a:b=c", "a", "b=c")]
    [InlineData("\fkey\u00A0=\u00A0value\u00A0", "key", "value")]
    public void ParseText_ReadsKeyAndValue(string text, string expectedKey, string expectedValue)
    {
        var tree = IniSyntaxTree.ParseText(text);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        var property = Assert.IsType<IniPropertySyntax>(Assert.Single(tree.GetRoot().Entries));
        Assert.Equal(expectedKey, property.Key);
        Assert.Equal(expectedValue, property.Value);
    }

    [Theory]
    [InlineData(IniInlineCommentMode.None, "a#b ; c")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "a#b")]
    [InlineData(IniInlineCommentMode.Anywhere, "a")]
    public void ParseText_InlineCommentMode(IniInlineCommentMode mode, string expectedValue)
    {
        var tree = IniSyntaxTree.ParseText("k=a#b ; c", new IniParseOptions { InlineComments = mode });

        var property = Assert.IsType<IniPropertySyntax>(Assert.Single(tree.GetRoot().Entries));
        Assert.Equal(expectedValue, property.Value);
        Assert.Equal(mode, tree.Options.InlineComments);
    }

    [Fact]
    public void ParseText_CommentAfterSectionHeaderIsAlwaysAComment()
    {
        var tree = IniSyntaxTree.ParseText("[s];c", new IniParseOptions { InlineComments = IniInlineCommentMode.None });

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(";c", Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.CommentTrivia).ToString());
    }

    [Theory]
    [InlineData("[my section]", "my section")]
    [InlineData("[remote \"origin\"]", "remote \"origin\"")]
    [InlineData("[ spaced ] ; comment", "spaced")]
    [InlineData("[a:b=c]", "a:b=c")]
    [InlineData("\uFEFF[section]", "section")]
    public void ParseText_ReadsSectionName(string text, string expectedName)
    {
        var tree = IniSyntaxTree.ParseText(text);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expectedName, Assert.IsType<IniSectionSyntax>(Assert.Single(tree.GetRoot().Entries)).Name);
    }

    [Fact]
    public void ParseText_CommentsBelongToTheEntryBelowThem()
    {
        var tree = IniSyntaxTree.ParseText("a=1 ; about a\n\n; about db\n[db] ; inline\n; about x\nx=1\n");
        var entries = tree.GetRoot().Entries;

        Assert.Equal(" ; about a\n", entries[0].GetTrailingTrivia().ToFullString());
        Assert.Equal("\n; about db\n", entries[1].GetLeadingTrivia().ToFullString());
        Assert.Equal(" ; inline\n", entries[1].GetTrailingTrivia().ToFullString());
        Assert.Equal("; about x\n", entries[2].GetLeadingTrivia().ToFullString());
    }

    [Fact]
    public void RemoveNode_KeepsTheCommentOfTheNextEntry()
    {
        var root = IniSyntaxTree.ParseText("a=1\n; about b\nb=2\n").GetRoot();

        var updated = root.RemoveNode(root.Entries[0], SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("; about b\nb=2\n", updated!.ToFullString());
    }

    [Fact]
    public void ReplaceNode_WithFactoryProperty_KeepsTheLinesApart()
    {
        var root = IniSyntaxTree.ParseText("a=1\n; about b\nb=2\n").GetRoot();

        var updated = root.ReplaceNode(root.Entries[0], SyntaxFactory.IniProperty("a", "9"));

        Assert.Equal("a=9\n; about b\nb=2\n", updated.ToFullString());
    }

    [Theory]
    [InlineData("key\n=value", 0, 3)]
    [InlineData("[\nname]", 0, 1)]
    [InlineData("[a\n\n\nb=1", 0, 2)]
    [InlineData("key\n\n\nb=1", 0, 3)]
    [InlineData("[s]\nkey ; comment\nb=1", 1, 3)]
    public void ParseText_ReportsTheFirstErrorWhereTheLineEnds(string text, int expectedLine, int expectedCharacter)
    {
        var tree = IniSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        var diagnostic = tree.GetDiagnostics()[0];
        Assert.Equal(new LinePosition(expectedLine, expectedCharacter), diagnostic.Location.GetLineSpan().Start);
    }

    [Fact]
    public void ParseText_SeparatorOnTheNextLineIsNotPartOfTheKey()
    {
        var tree = IniSyntaxTree.ParseText("key\n=value");

        Assert.Collection(
            tree.GetRoot().Entries,
            entry => Assert.True(Assert.IsType<IniPropertySyntax>(entry).SeparatorToken.IsMissing),
            entry => Assert.True(Assert.IsType<IniPropertySyntax>(entry).KeyToken.IsMissing));
        Assert.Equal(["INI0004", "INI0003"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
    }

    [Fact]
    public void ParseText_TextAfterSectionHeader_IsOneError()
    {
        const string Text = "[a] b=1 c\n[b]] d";
        var tree = IniSyntaxTree.ParseText(Text);

        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.Collection(
            tree.GetRoot().Entries,
            entry => Assert.IsType<IniSectionSyntax>(entry),
            entry => Assert.Equal("b=1 c", Assert.IsType<IniSkippedTextSyntax>(entry).Tokens.Single().Text),
            entry => Assert.IsType<IniSectionSyntax>(entry),
            entry => Assert.Equal("] d", Assert.IsType<IniSkippedTextSyntax>(entry).Tokens.Single().Text));
        Assert.Collection(
            tree.GetDiagnostics(),
            diagnostic => Assert.Equal("Expected the end of the line after a section header, found 'b=1 c'.", diagnostic.Message),
            diagnostic => Assert.Equal("Expected the end of the line after a section header, found '] d'.", diagnostic.Message));
    }

    [Fact]
    public void ParseText_KeyWithoutValue()
    {
        const string Text = "[mysqld]\nskip-networking ; comment\nport=3306\n";

        var strict = IniSyntaxTree.ParseText(Text);
        var lenient = IniSyntaxTree.ParseText(Text, new IniParseOptions { AllowKeysWithoutValue = true });

        Assert.Equal("INI0004", Assert.Single(strict.GetDiagnostics()).Id);
        Assert.Empty(lenient.GetDiagnostics());
        Assert.Equal(Text, lenient.GetRoot().ToFullString());
        var property = lenient.GetRoot().GetProperties("mysqld", "skip-networking").Single();
        Assert.True(property.SeparatorToken.IsMissing);
        Assert.Equal("", property.Value);
        Assert.Equal(" ; comment\n", property.GetTrailingTrivia().ToFullString());
        Assert.Equal("skip-networking=on ; comment\n", property.WithValue("on").ToFullString());
    }

    [Fact]
    public void ParseText_MultilineValues()
    {
        const string Text = "k=line1 ; note\n  line2\n\n  other=1\n[s]\n  a=\n    b\n  c=1\n";

        var tree = IniSyntaxTree.ParseText(Text, new IniParseOptions { AllowMultilineValues = true });

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        var root = tree.GetRoot();
        Assert.Equal("line1\nline2\n\nother=1", root.GetValue(section: null, "k"));
        Assert.Null(root.GetValue(section: null, "other"));
        Assert.Equal("\nb", root.GetValue("s", "a"));
        Assert.Equal("1", root.GetValue("s", "c"));
    }

    [Fact]
    public void ParseText_IndentedLineIsNotAContinuationByDefault()
    {
        var tree = IniSyntaxTree.ParseText("k=line1\n  line2");

        Assert.Equal("line1", tree.GetRoot().GetValue(section: null, "k"));
        Assert.Equal("INI0004", Assert.Single(tree.GetDiagnostics()).Id);
    }

    [Fact]
    public void ParseText_ReportsDuplicatesWhenAsked()
    {
        const string Text = "g=1\ng=2\n[a]\nk=1\n[A]\nK=2\n[b]\nk=3\n";

        Assert.Empty(IniSyntaxTree.ParseText(Text).GetDiagnostics());
        Assert.Collection(
            IniSyntaxTree.ParseText(Text, new IniParseOptions { ReportDuplicates = true }).GetDiagnostics(),
            diagnostic => Assert.Equal(("INI0007", DiagnosticSeverity.Warning, "The key 'g' is already defined in the global section."), (diagnostic.Id, diagnostic.Severity, diagnostic.Message)),
            diagnostic => Assert.Equal(("INI0006", DiagnosticSeverity.Warning, "The section 'A' is already defined."), (diagnostic.Id, diagnostic.Severity, diagnostic.Message)),
            diagnostic => Assert.Equal(("INI0007", DiagnosticSeverity.Warning, "The key 'K' is already defined in the section 'A'."), (diagnostic.Id, diagnostic.Severity, diagnostic.Message)));
        Assert.DoesNotContain(IniSyntaxTree.ParseText(Text, new IniParseOptions { ReportDuplicates = true, NameComparer = StringComparer.Ordinal }).GetDiagnostics(), diagnostic => diagnostic.Id == "INI0006");
    }

    [Fact]
    public void ParseText_ByteOrderMarkBeforeComment()
    {
        var tree = IniSyntaxTree.ParseText("\uFEFF; comment\na=1");

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("1", tree.GetRoot().GetValue(section: null, "a"));
    }

    [Fact]
    public void WithChangedText_KeepsTheOptions()
    {
        var options = new IniParseOptions { AllowKeysWithoutValue = true };
        var tree = IniSyntaxTree.ParseText("a=1", options);

        var changed = tree.WithChangedText(SourceText.From("flag"));

        Assert.Same(options, changed.Options);
        Assert.Empty(changed.GetDiagnostics());
    }

    [Fact]
    public void Lookup_GroupsPropertiesBySection()
    {
        var root = IniSyntaxTree.ParseText("g=0\n[a]\nk=1\nj=2\n[b]\nk=3\n[A]\nk=4\n").GetRoot();

        Assert.Equal("0", root.GetValue(section: null, "G"));
        Assert.Equal("4", root.GetValue("a", "k"));
        Assert.Equal("3", root.GetValue("b", "k"));
        Assert.Null(root.GetValue("a", "missing"));
        Assert.Equal("4", root.GetValue("A", "k", StringComparer.Ordinal));
        Assert.Null(root.GetValue("a", "K", StringComparer.Ordinal));
        Assert.Equal(["1", "4"], root.GetProperties("a", "k").Select(property => property.Value));
        Assert.Equal(["k", "j"], root.Sections.First().Properties.Select(property => property.Key));
        Assert.Equal("g", Assert.Single(root.GlobalProperties).Key);
        Assert.HasCount(2, root.GetSections("A"));
    }

    [Theory]
    [InlineData("http://host/#top")]
    [InlineData("abc#123")]
    [InlineData("a ; b")]
    [InlineData(";starts")]
    [InlineData(" padded ")]
    [InlineData("\"quoted\"")]
    [InlineData("say \"hi\"")]
    [InlineData("it's")]
    [InlineData("")]
    public void Value_ReadsBackAsTheSameValueWhateverTheCommentMode(string value)
    {
        var root = IniSyntaxTree.ParseText("url=old\nother=1").GetRoot();
        var property = (IniPropertySyntax)root.Entries[0];

        var updated = root.ReplaceNode(property, property.WithValueToken(SyntaxFactory.Value(value).WithTriviaFrom(property.ValueToken)));

        foreach (var mode in Enum.GetValues<IniInlineCommentMode>())
        {
            var reparsed = IniSyntaxTree.ParseText(updated.ToFullString(), new IniParseOptions { InlineComments = mode });
            Assert.Empty(reparsed.GetDiagnostics());
            Assert.Equal(value, reparsed.GetRoot().GetValue(section: null, "url"));
            Assert.Equal("1", reparsed.GetRoot().GetValue(section: null, "other"));
        }
    }

    [Theory]
    [InlineData("x\n[admin]\nenabled=true")]
    [InlineData("both \" and ' ;")]
    public void Value_RejectsWhatCannotBeWritten(string value)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Value(value));
    }

    [Theory]
    [InlineData("a=b")]
    [InlineData("a:b")]
    [InlineData(" a")]
    [InlineData("a ")]
    [InlineData("")]
    [InlineData("[x")]
    [InlineData(";x")]
    [InlineData("a#b")]
    [InlineData("a\nb")]
    public void Key_RejectsWhatDoesNotReadBackAsTheKey(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Key(text));
    }

    [Theory]
    [InlineData("a] ;b")]
    [InlineData("a ;b")]
    [InlineData("")]
    [InlineData("a\nb")]
    public void SectionName_RejectsWhatDoesNotReadBackAsTheName(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.IniSection(text));
    }

    [Theory]
    [InlineData("a;b")]
    [InlineData(" a")]
    [InlineData("a\nb")]
    public void RawValue_RejectsWhatDoesNotReadBackAsOneValue(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.RawValue(text));
    }

    [Theory]
    [InlineData(SyntaxKind.CommentTrivia, "; a\n[x]")]
    [InlineData(SyntaxKind.CommentTrivia, "a")]
    [InlineData(SyntaxKind.WhitespaceTrivia, "a")]
    [InlineData(SyntaxKind.WhitespaceTrivia, "")]
    [InlineData(SyntaxKind.EndOfLineTrivia, " ")]
    [InlineData(SyntaxKind.KeyToken, "a")]
    public void Trivia_RejectsWhatIsNotThatTrivia(SyntaxKind kind, string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Trivia(kind, text));
    }

    [Fact]
    public void SyntaxFactory_AcceptsKeysAndSectionNamesWithSpaces()
    {
        Assert.Equal("my key=v\n", SyntaxFactory.IniProperty("my key", "v").ToFullString());
        Assert.Equal("[remote \"origin\"]\n", SyntaxFactory.IniSection("remote \"origin\"").ToFullString());
        Assert.Equal("\"a;b\"", SyntaxFactory.Value("a;b").Text);
        Assert.Equal("a;b", SyntaxFactory.Value("a;b").ValueText);
    }

    [Fact]
    public void IniDocument_EndsEveryLine()
    {
        var document = SyntaxFactory.IniDocument(
            SyntaxFactory.IniSection("s"),
            SyntaxFactory.IniProperty(SyntaxFactory.Key("a"), SyntaxFactory.Token(SyntaxKind.EqualsToken), SyntaxFactory.Value("1")),
            SyntaxFactory.IniProperty("b", "2"));

        Assert.Equal("[s]\na=1\nb=2\n", document.ToFullString());
    }

    [Theory]
    [InlineData("a=1", "a=1\nb=2\n")]
    [InlineData("a=1\r\nc=3", "a=1\r\nc=3\r\nb=2\r\n")]
    [InlineData("", "b=2\n")]
    public void AddEntries_StartsANewLine(string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        var updated = root.AddEntries(SyntaxFactory.IniProperty("b", "2"));

        Assert.Equal(expected, updated.ToFullString());
        Assert.Equal("2", IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetValue(section: null, "b"));
    }

    [Fact]
    public void AddEntries_AfterKeyWithoutValue_DoesNotAddABlankLine()
    {
        var root = IniSyntaxTree.ParseText("flag\n", new IniParseOptions { AllowKeysWithoutValue = true }).GetRoot();

        Assert.Equal("flag\nb=2\n", root.AddEntries(SyntaxFactory.IniProperty("b", "2")).ToFullString());
    }

    [Theory]
    [MemberData(nameof(WithValueSamples))]
    public void WithValue_ReadsBackAsTheSameValueWithTheDocumentOptions(string value, IniInlineCommentMode mode)
    {
        var options = new IniParseOptions { InlineComments = mode };
        var root = IniSyntaxTree.ParseText("url=old\nother=1", options).GetRoot();
        var property = (IniPropertySyntax)root.Entries[0];

        var updated = root.ReplaceNode(property, property.WithValue(value));

        var reparsed = IniSyntaxTree.ParseText(updated.ToFullString(), options);
        Assert.Empty(reparsed.GetDiagnostics());
        Assert.Equal(value, reparsed.GetRoot().GetValue(section: null, "url"));
        Assert.Equal("1", reparsed.GetRoot().GetValue(section: null, "other"));
    }

    public static TheoryData<string, IniInlineCommentMode> WithValueSamples()
    {
        var data = new TheoryData<string, IniInlineCommentMode>();
        foreach (var mode in Enum.GetValues<IniInlineCommentMode>())
        {
            foreach (var value in new[] { "http://host/#top", "abc#123", "a ; b", ";starts", " padded ", "\"quoted\"", "say \"hi\"", "it's", "" })
            {
                data.Add(value, mode);
            }
        }

        return data;
    }

    [Theory]
    [InlineData(IniInlineCommentMode.None, "a ; b", "k=a ; b\n")]
    [InlineData(IniInlineCommentMode.None, ";starts", "k=;starts\n")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "abc#1", "k=abc#1\n")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "a ;b", "k=\"a ;b\"\n")]
    [InlineData(IniInlineCommentMode.Anywhere, "abc#1", "k=\"abc#1\"\n")]
    public void WithValue_QuotesOnlyWhatTheDocumentOptionsRequire(IniInlineCommentMode mode, string value, string expected)
    {
        var root = IniSyntaxTree.ParseText("k=old\n", new IniParseOptions { InlineComments = mode }).GetRoot();
        var property = root.GlobalProperties[0];

        Assert.Equal(expected, root.ReplaceNode(property, property.WithValue(value)).ToFullString());
    }

    [Fact]
    public void WithValue_KeepsTheDocumentOptionsAcrossEdits()
    {
        var options = new IniParseOptions { InlineComments = IniInlineCommentMode.None, AllowQuotedValues = false };
        var root = IniSyntaxTree.ParseText("a=1\nb=2\n", options).GetRoot();
        root = root.ReplaceNode(root.GlobalProperties[0], root.GlobalProperties[0].WithValue("x ; y"));

        var updated = root.ReplaceNode(root.GlobalProperties[1], root.GlobalProperties[1].WithValue("p#q"));

        Assert.Same(options, updated.Options);
        Assert.Equal("a=x ; y\nb=p#q\n", updated.ToFullString());
    }

    [Theory]
    [InlineData(IniInlineCommentMode.None, "k=\"x\"\n", "\"x\"")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "k=\"a ;b\"\n", "\"a")]
    [InlineData(IniInlineCommentMode.Anywhere, "k='a#b'\n", "'a")]
    public void ParseText_QuotesAreOrdinaryCharactersWhenQuotedValuesAreNotAllowed(IniInlineCommentMode mode, string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text, new IniParseOptions { InlineComments = mode, AllowQuotedValues = false }).GetRoot();

        Assert.Equal(expected, root.GetValue(section: null, "k"));
        Assert.Equal(text, root.ToFullString());
    }

    [Theory]
    [InlineData(IniInlineCommentMode.None, "\"x\"", "k=\"x\"\n")]
    [InlineData(IniInlineCommentMode.None, " padded", null)]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "a ;b", null)]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "a;b", "k=a;b\n")]
    public void WithValue_NeverAddsQuotesWhenQuotedValuesAreNotAllowed(IniInlineCommentMode mode, string value, string? expected)
    {
        var root = IniSyntaxTree.ParseText("k=old\n", new IniParseOptions { InlineComments = mode, AllowQuotedValues = false }).GetRoot();
        var property = root.GlobalProperties[0];

        if (expected is null)
        {
            Assert.Throws<ArgumentException>(() => property.WithValue(value));
            return;
        }

        Assert.Equal(expected, root.ReplaceNode(property, property.WithValue(value)).ToFullString());
    }

    [Fact]
    public void SyntaxFactory_WritesValuesForTheGivenOptions()
    {
        var python = new IniParseOptions { InlineComments = IniInlineCommentMode.None, AllowQuotedValues = false, AllowMultilineValues = true };

        Assert.Equal("abc#1", SyntaxFactory.Value("abc#1", python).Text);
        Assert.Equal("\"abc#1\"", SyntaxFactory.Value("abc#1", new IniParseOptions { InlineComments = IniInlineCommentMode.Anywhere }).Text);
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Value(" x", python));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Value("a\nb", python));
        Assert.Equal("k=a;b\n    c\n", SyntaxFactory.IniProperty("k", "a;b\nc", python).ToFullString());
        Assert.Throws<ArgumentException>(() => SyntaxFactory.IniProperty("k", "a\nb", IniParseOptions.Default));
    }

    [Theory]
    [MemberData(nameof(ConfigParserMultilineSamples))]
    public void ParseText_MultilineValuesReadAsConfigParserReadsThem(string text, IniInlineCommentMode mode, string section, string key, string expected)
    {
        var tree = IniSyntaxTree.ParseText(text, new IniParseOptions { AllowMultilineValues = true, AllowQuotedValues = false, InlineComments = mode });

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, tree.GetRoot().GetValue(section, key));
    }

    // Generated with Python's configparser.ConfigParser(inline_comment_prefixes=None or (';', '#'), interpolation=None).
    public static TheoryData<string, IniInlineCommentMode, string, string, string> ConfigParserMultilineSamples => new()
    {
        { "[s]\nk=line1 ; note\n  line2\n\n  other=1\n[t]\n  a=\n    b\n  c=1\n", IniInlineCommentMode.None, "s", "k", "line1 ; note\nline2\n\nother=1" },
        { "[s]\nk=line1 ; note\n  line2\n\n  other=1\n[t]\n  a=\n    b\n  c=1\n", IniInlineCommentMode.None, "t", "a", "\nb" },
        { "[s]\nk=line1 ; note\n  line2\n\n  other=1\n[t]\n  a=\n    b\n  c=1\n", IniInlineCommentMode.None, "t", "c", "1" },
        { "[s]\nk=line1 ; note\n  line2\n\n  other=1\n[t]\n  a=\n    b\n  c=1\n", IniInlineCommentMode.AfterWhitespace, "s", "k", "line1\nline2\n\nother=1" },
        { "[s]\nkey=a\n  # c\n  b\n", IniInlineCommentMode.None, "s", "key", "a\nb" },
        { "[s]\nkey=a\n  # c\n  b\n", IniInlineCommentMode.AfterWhitespace, "s", "key", "a\nb" },
        { "[s]\nkey=a\n\n  b\n", IniInlineCommentMode.None, "s", "key", "a\n\nb" },
        { "[s]\nkey=a\n# c\n  b\n", IniInlineCommentMode.None, "s", "key", "a\nb" },
        { "[s]\nkey=a\n\n\n  b\n  ; c\n\n  d\n\nx=1\n", IniInlineCommentMode.None, "s", "key", "a\n\n\nb\n\nd" },
        { "[s]\nkey=a\n\n\n  b\n  ; c\n\n  d\n\nx=1\n", IniInlineCommentMode.None, "s", "x", "1" },
        { "[s]\nkey=a\n  b ; c\n", IniInlineCommentMode.None, "s", "key", "a\nb ; c" },
        { "[s]\nkey=a\n  b ; c\n", IniInlineCommentMode.AfterWhitespace, "s", "key", "a\nb" },
        { "[s]\nkey=a\n  \"q\"\n", IniInlineCommentMode.None, "s", "key", "a\n\"q\"" },
        { "[s]\nkey=a\n\n[t]\nx=1\n", IniInlineCommentMode.None, "s", "key", "a" },
        { "[s]\nkey=a\n\n[t]\nx=1\n", IniInlineCommentMode.None, "t", "x", "1" },
        { "[s]\n  key=a\n  b=2\n    c\n", IniInlineCommentMode.None, "s", "key", "a" },
        { "[s]\n  key=a\n  b=2\n    c\n", IniInlineCommentMode.None, "s", "b", "2\nc" },
        { "[s]\nkey=\n  a\n  b\n", IniInlineCommentMode.None, "s", "key", "\na\nb" },
        { "[s]\nkey=a\n\t\n  b\n", IniInlineCommentMode.None, "s", "key", "a\n\nb" },
    };

    [Fact]
    public void ParseText_MultilineValues_KeepsCommentsAsTrivia()
    {
        var root = IniSyntaxTree.ParseText("k=a ; c\n  # between\n  b\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();
        var property = root.GlobalProperties[0];

        Assert.Equal("a", property.ValueToken.Text);
        Assert.Equal("b", Assert.Single(property.ContinuationTokens).Text);
        Assert.Equal(["; c", "# between"], root.DescendantTrivia().Where(trivia => trivia.IsKind(SyntaxKind.CommentTrivia)).Select(trivia => trivia.ToFullString()));
    }

    [Fact]
    public void ParseText_MultilineValues_ReadsEveryLineLikeAOneLineValue()
    {
        var root = IniSyntaxTree.ParseText("k=\"a b\"\n  \"c ;d\"\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        Assert.Equal("a b\nc ;d", root.GetValue(section: null, "k"));
    }

    [Theory]
    [InlineData("[s]\nk=old ; note\nx=1\n", "a\n\nb", "[s]\nk=a ; note\n\n    b\nx=1\n")]
    [InlineData("k=a\n\tb\n", "x\ny", "k=x\n\ty\n")]
    [InlineData("k=a\n  b\n  c\nx=1", "z", "k=z\nx=1")]
    [InlineData("k=a", "x\ny", "k=x\n    y")]
    [InlineData("  k=a\r\n", "x\ny", "  k=x\r\n      y\r\n")]
    [InlineData("k=a\n  ; keep me\n  b\nx=1\n", "c\nd", "k=c\n  ; keep me\n  d\nx=1\n")]
    [InlineData("k=a ; first\n  b ; last", "c", "k=c ; first")]
    [InlineData("k=a ; first\n  b ; last\n", "c", "k=c ; first\n")]
    [InlineData("a=0\nk=old\r", "x\n\ny", "a=0\nk=x\r\r    y\n")]
    [InlineData("a=0\nk=old\n  ; c\r  b\n", "x\n\ny", "a=0\nk=x\n  ; c\r\r  y\n")]
    public void WithValue_WritesMultilineValues(string text, string value, string expected)
    {
        var options = new IniParseOptions { AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText(text, options).GetRoot();
        var property = root.GetProperties(root.Sections.Any() ? "s" : null, "k").Single();

        var updated = root.ReplaceNode(property, property.WithValue(value));

        Assert.Equal(expected, updated.ToFullString());
        Assert.Equal(value, IniSyntaxTree.ParseText(updated.ToFullString(), options).GetRoot().GetValue(root.Sections.Any() ? "s" : null, "k"));
    }

    [Theory]
    [InlineData("a\nb", false)]
    [InlineData("a\n", true)]
    public void WithValue_RejectsLinesTheDocumentCannotReadBack(string value, bool allowMultilineValues)
    {
        var root = IniSyntaxTree.ParseText("k=old\n", new IniParseOptions { AllowMultilineValues = allowMultilineValues }).GetRoot();

        Assert.Throws<ArgumentException>(() => root.GlobalProperties[0].WithValue(value));
    }

    [Theory]
    [InlineData("[s]\na=1", "[s]\na=1\nb=2\n")]
    [InlineData("[s]\na=1 ; note", "[s]\na=1 ; note\nb=2\n")]
    [InlineData("a=1\r\nb=0", "a=1\r\nb=0\r\nb=2\n")]
    public void InsertNodesAfter_EndsTheLineOfTheLastEntry(string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        var updated = root.InsertNodesAfter(root.Entries[^1], [SyntaxFactory.IniProperty("b", "2")]);

        Assert.Equal(expected, updated.ToFullString());
        Assert.Equal("2", IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetProperties(root.Sections.Any() ? "s" : null, "b").Last().Value);
    }

    [Fact]
    public void InsertNodesAfter_EndsTheLineOfASectionHeader()
    {
        var root = IniSyntaxTree.ParseText("[s]").GetRoot();

        var updated = root.InsertNodesAfter(root.Entries[0], [SyntaxFactory.IniProperty("b", "2")]);

        Assert.Equal("[s]\nb=2\n", updated.ToFullString());
        Assert.Equal("2", IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetValue("s", "b"));
    }

    [Fact]
    public void ReplaceNode_EndsTheLineOfAnEntryWithoutOne()
    {
        var root = IniSyntaxTree.ParseText("a=1\nb=2\n").GetRoot();
        var replacement = SyntaxFactory.IniProperty(SyntaxFactory.Key("a"), SyntaxFactory.Token(SyntaxKind.EqualsToken), SyntaxFactory.Value("9"));

        Assert.Equal("a=9\nb=2\n", root.ReplaceNode(root.Entries[0], replacement).ToFullString());
    }

    [Fact]
    public void Edit_LeavesSkippedTextOnTheLineOfItsEntry()
    {
        var root = IniSyntaxTree.ParseText("[a] junk\nk=v\n").GetRoot();

        Assert.Equal("[a] junk\nk=x\n", root.SetValue("a", "k", "x").ToFullString());
    }

    [Theory]
    [InlineData("# header\n", "# header\n[db]\na=1\n")]
    [InlineData("# header", "# header\n[db]\na=1\n")]
    [InlineData("# header\n\n  ", "# header\n\n[db]\na=1\n  ")]
    [InlineData("\uFEFF; header\r\n", "\uFEFF; header\r\n[db]\r\na=1\r\n")]
    public void AddEntries_KeepsTheHeaderOfADocumentWithoutEntries(string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        Assert.Equal(expected, root.AddEntries(SyntaxFactory.IniSection("db"), SyntaxFactory.IniProperty("a", "1")).ToFullString());
    }

    [Fact]
    public void AddEntries_UsesTheLineBreaksOfTheDocumentForMultilineValues()
    {
        var options = new IniParseOptions { AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText("a=1\r\n", options).GetRoot();

        Assert.Equal("a=1\r\nb=x\r\n    y\r\n", root.AddEntries(SyntaxFactory.IniProperty("b", "x\ny", options)).ToFullString());
    }

    [Fact]
    public void GetValue_UsesTheNameComparerOfTheDocument()
    {
        var root = IniSyntaxTree.ParseText("[S]\nk=1\n", new IniParseOptions { NameComparer = StringComparer.Ordinal }).GetRoot();

        Assert.Null(root.GetValue("s", "k"));
        Assert.Null(root.GetValue("S", "K"));
        Assert.Equal("1", root.GetValue("S", "k"));
        Assert.Equal("1", root.GetValue("s", "K", StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Create_KeepsTheOptionsOfTheRoot()
    {
        var options = new IniParseOptions { NameComparer = StringComparer.Ordinal };
        var root = IniSyntaxTree.ParseText("[S]\nk=1\n", options).GetRoot();
        var edited = root.SetValue("S", "k", "2");

        Assert.Same(options, IniSyntaxTree.Create(edited).Options);
        Assert.Same(IniParseOptions.Default, IniSyntaxTree.Create(edited, IniParseOptions.Default).GetRoot().Options);
        Assert.Same(IniParseOptions.Default, SyntaxFactory.IniDocument(SyntaxFactory.IniSection("s")).Options);
    }

    [Fact]
    public void Sections_Properties_GroupsTheEntries()
    {
        var root = IniSyntaxTree.ParseText("g=0\n[a] junk\nx=1\ny=2\n[b]\n[a]\nz=3\n").GetRoot();

        Assert.Equal(["g"], root.GlobalProperties.Select(property => property.Key));
        Assert.Equal([["x", "y"], [], ["z"]], root.Sections.Select(section => section.Properties.Select(property => property.Key).ToArray()));
        Assert.Equal("3", root.GetValue("a", "z"));
        Assert.Empty(SyntaxFactory.IniSection("a").Properties);
    }

    [Fact]
    public void Whitespace_AcceptsTheByteOrderMarkTheParserReads()
    {
        var root = IniSyntaxTree.ParseText("\uFEFF  a=1\n").GetRoot();
        var trivia = root.DescendantTrivia().ToArray();

        Assert.Equal("\uFEFF", trivia[0].ToFullString());
        Assert.Equal("  ", trivia[1].ToFullString());
        Assert.Equal(root.ToFullString(), root.ReplaceTrivia(trivia, (original, _) => SyntaxFactory.Trivia(original.Kind(), original.ToFullString())).ToFullString());
    }

    [Theory]
    [InlineData("[s]\na=1\n", "s", "a", "2", "[s]\na=2\n")]
    [InlineData("[s]\na=1\na=3\n", "s", "a", "2", "[s]\na=1\na=2\n")]
    [InlineData("[s]\n  a = 1\n\n# next\n[t]\n", "s", "b", "2", "[s]\n  a = 1\n  b = 2\n\n# next\n[t]\n")]
    [InlineData("[s]\na: 1", "s", "b", "2", "[s]\na: 1\nb: 2\n")]
    [InlineData("[s]\n[t]\n", "s", "b", "2", "[s]\nb=2\n[t]\n")]
    [InlineData("[s]\na=1\n", "t", "b", "2", "[s]\na=1\n\n[t]\nb=2\n")]
    [InlineData("", "t", "b", "2", "[t]\nb=2\n")]
    [InlineData("", null, "b", "2", "b=2\n")]
    [InlineData("; cfg\n\n[s]\na=1\n", null, "k", "v", "; cfg\n\nk=v\n[s]\na=1\n")]
    [InlineData("\uFEFF[s]\n", null, "k", "v", "\uFEFFk=v\n[s]\n")]
    [InlineData("g=1\n[s]\n", null, "k", "v", "g=1\nk=v\n[s]\n")]
    [InlineData("[S]\na=1\n", "s", "A", "2", "[S]\na=2\n")]
    [InlineData("[s]\na=1\n\n; [old]\n; x=1\n", "t", "b", "2", "[s]\na=1\n\n; [old]\n; x=1\n\n[t]\nb=2\n")]
    [InlineData("[s]\na=1\n; end", "t", "b", "2", "[s]\na=1\n; end\n\n[t]\nb=2\n")]
    [InlineData("[s]\na=1\n; end", "s", "b", "2", "[s]\na=1\nb=2\n; end")]
    [InlineData("[lang]\nC#=yes\n", "lang", "C#", "no", "[lang]\nC#=no\n")]
    [InlineData("[lang]\nC#=yes\n", "lang", "F#", "no", "[lang]\nC#=yes\nF#=no\n")]
    [InlineData("k=old ; it's fine\n", null, "k", "'x", "k=\"'x\" ; it's fine\n")]
    [InlineData("k=old # say \"hi\"\n", null, "k", "\"a", "k='\"a' # say \"hi\"\n")]
    [InlineData("k=old ; fine\n", null, "k", "\"it's", "k=\"it's ; fine\n")]
    public void SetValue(string text, string? section, string key, string value, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        var updated = root.SetValue(section, key, value);

        Assert.Equal(expected, updated.ToFullString());
        Assert.Equal(value, IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetValue(section, key));
    }

    [Fact]
    public void SetValue_IndentsTheKeyAsMuchAsTheLineAfterIt()
    {
        var options = new IniParseOptions { AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText("[s]\n  [t]\n", options).GetRoot();

        var updated = root.SetValue("s", "k", "v");

        Assert.Equal("[s]\n  k=v\n  [t]\n", updated.ToFullString());
        Assert.HasCount(2, IniSyntaxTree.ParseText(updated.ToFullString(), options).GetRoot().Sections);
    }

    [Theory]
    [InlineData("[s]\n# about a\na=1\nb=2\na=3 ; last\n", "s", "a", "[s]\nb=2\n")]
    [InlineData("; cfg\n\na=1\n[s]\n", null, "a", "; cfg\n\n[s]\n")]
    [InlineData("; about a\na=1\nb=2\n", null, "a", "b=2\n")]
    [InlineData("a=1\nb=2", null, "b", "a=1\n")]
    [InlineData("[s]\n; ---- network ----\n\nport=1\nhost=a\n", "s", "port", "[s]\n; ---- network ----\n\nhost=a\n")]
    [InlineData("[s]\na=1\n\n; about b\nb=2\n", "s", "b", "[s]\na=1\n")]
    public void RemoveProperties(string text, string? section, string key, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        Assert.Equal(expected, root.RemoveProperties(section, key).ToFullString());
    }

    [Theory]
    [InlineData("[a]\nx=1\n\n[b]\ny=2\n\n[c]\nz=3", "b", "[a]\nx=1\n\n[c]\nz=3")]
    [InlineData("; cfg\n\n[a]\nx=1\n\n[b]\ny=2\n", "a", "; cfg\n\n[b]\ny=2\n")]
    [InlineData("; cfg\n\n[a]\nx=1\n", "a", "; cfg\n\n")]
    [InlineData("[a] junk\nx=1\n[b]\n[A]\ny=2\n", "a", "[b]\n")]
    [InlineData("[a]\nx=1\n\n; old sections\n\n[b]\ny=2\n", "b", "[a]\nx=1\n\n; old sections\n\n")]
    public void RemoveSections(string text, string name, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();

        Assert.Equal(expected, root.RemoveSections(name).ToFullString());
    }

    [Fact]
    public void Remove_ReturnsTheSameDocumentWhenNothingMatches()
    {
        var root = IniSyntaxTree.ParseText("[a]\nx=1\n").GetRoot();

        Assert.Same(root, root.RemoveSections("b"));
        Assert.Same(root, root.RemoveProperties("a", "y"));
    }

    [Theory]
    [InlineData(IniInlineCommentMode.None, "k=\"a\" ; c", "\"a\" ; c")]
    [InlineData(IniInlineCommentMode.Anywhere, "k=\"a;b\"c;d", "\"a")]
    [InlineData(IniInlineCommentMode.Anywhere, "k=\"a;b\";c", "a;b")]
    public void ParseText_QuotesAreLeftOutOnlyWhenTheyHoldTheWholeValue(IniInlineCommentMode mode, string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text, new IniParseOptions { InlineComments = mode }).GetRoot();

        Assert.Equal(expected, root.GetValue(section: null, "k"));
        Assert.Equal(text, root.ToFullString());
    }

    [Theory]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "k=old ; it's fine\n", "'x")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, "k=old # say \"hi\"\n", "\"a")]
    [InlineData(IniInlineCommentMode.Anywhere, "k=old;x\"\n", "\"a")]
    [InlineData(IniInlineCommentMode.Anywhere, "k=old;x'\n", "'a")]
    public void WithValue_AValueStartingWithAQuoteDoesNotReadTheCommentAfterIt(IniInlineCommentMode mode, string text, string value)
    {
        var options = new IniParseOptions { InlineComments = mode };
        var root = IniSyntaxTree.ParseText(text, options).GetRoot();

        var updated = root.SetValue(section: null, "k", value);

        var reparsed = IniSyntaxTree.ParseText(updated.ToFullString(), options);
        Assert.Empty(reparsed.GetDiagnostics());
        Assert.Equal(value, reparsed.GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void WithValue_RejectsAValueTheCommentAfterItWouldClose()
    {
        var root = IniSyntaxTree.ParseText("k=old ; say \"\n").GetRoot();

        var exception = Assert.Throws<ArgumentException>(() => root.GlobalProperties[0].WithValue("\"it's"));

        Assert.Equal("value", exception.ParamName);
    }

    [Fact]
    public void RemoveProperties_KeepsALineWithoutAKeyOutOfTheValueAboveIt()
    {
        var root = IniSyntaxTree.ParseText("S = d\n\n; head\n\n; b\nb\n   \n  :x\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        var updated = root.RemoveProperties(section: null, "b");

        Assert.Equal("S = d\n\n; head\n\n:x\n", updated.ToFullString());
        Assert.Equal("d", IniSyntaxTree.ParseText(updated.ToFullString(), root.Options).GetRoot().GetValue(section: null, "S"));
    }

    [Fact]
    public void ReplaceToken_EndsTheLinesOfAMultilineValue()
    {
        var root = IniSyntaxTree.ParseText("[s]\nk=a\n  b\nx=1\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();
        var property = root.GetProperties("s", "k").Single();

        var replaced = root.ReplaceToken(property.ValueToken, SyntaxFactory.RawValue("z"));
        var rebuilt = root.ReplaceNode(property, property.WithValueToken(SyntaxFactory.Value("z")));

        Assert.Equal("[s]\nk=z\n  b\nx=1\n", replaced.ToFullString());
        Assert.Equal("[s]\nk=z\n  b\nx=1\n", rebuilt.ToFullString());
        Assert.Equal("z\nb", replaced.GetValue("s", "k"));
    }

    [Theory]
    [InlineData("x=1\nb=2\n; trailing", "x=1\nb=3\n; trailing")]
    [InlineData("x=1\nb=2 ; note", "x=1\nb=3")]
    [InlineData("x=1\nb=2\n\n", "x=1\nb=3\n")]
    public void ReplaceNode_EndsTheLineOfTheLastEntryBeforeAComment(string text, string expected)
    {
        var root = IniSyntaxTree.ParseText(text).GetRoot();
        var replacement = SyntaxFactory.IniProperty(SyntaxFactory.Key("b"), SyntaxFactory.Token(SyntaxKind.EqualsToken), SyntaxFactory.RawValue("3"));

        var updated = root.ReplaceNode(root.Entries[^1], replacement);

        Assert.Equal(expected, updated.ToFullString());
        Assert.Equal("3", IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetValue(section: null, "b"));
    }

    [Fact]
    public void ReplaceNode_KeepsTheBlankLineAfterAnEntryWithoutALineBreak()
    {
        var root = IniSyntaxTree.ParseText("a=1\n\nb=2\n").GetRoot();
        var replacement = SyntaxFactory.IniProperty(SyntaxFactory.Key("a"), SyntaxFactory.Token(SyntaxKind.EqualsToken), SyntaxFactory.RawValue("9"));

        Assert.Equal("a=9\n\nb=2\n", root.ReplaceNode(root.Entries[0], replacement).ToFullString());
    }

    [Fact]
    public void RemoveSections_DoesNotTurnTheNextLineIntoAContinuation()
    {
        var root = IniSyntaxTree.ParseText("a=1\n[s]\n  [t]\n  k=v\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        var updated = root.RemoveSections("s");

        Assert.Equal("a=1\n[t]\n  k=v\n", updated.ToFullString());
        AssertReadsBackTheSame(updated);
    }

    [Fact]
    public void RemoveProperties_DoesNotTurnTheNextLineIntoAContinuation()
    {
        var root = IniSyntaxTree.ParseText("a=1\nflag\n  c=3\n", new IniParseOptions { AllowMultilineValues = true, AllowKeysWithoutValue = true }).GetRoot();

        var updated = root.RemoveProperties(section: null, "flag");

        Assert.Equal("a=1\nc=3\n", updated.ToFullString());
        AssertReadsBackTheSame(updated);
    }

    [Fact]
    public void RemoveProperties_KeepsTheByteOrderMarkCharacterOfTheNextKey()
    {
        var root = IniSyntaxTree.ParseText("; about a\na=1\n\uFEFFb=2\n").GetRoot();

        var updated = root.RemoveProperties(section: null, "a");

        Assert.Equal("\uFEFF\uFEFFb=2\n", updated.ToFullString());
        Assert.Equal("2", IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot().GetValue(section: null, "\uFEFFb"));
        AssertReadsBackTheSame(updated);
    }

    [Fact]
    public void RemoveProperties_DoesNotAddAByteOrderMarkInFrontOfAPropertyWithoutKey()
    {
        var root = IniSyntaxTree.ParseText("\uFEFF =a\n\uFEFF = b\n").GetRoot();

        var updated = root.RemoveProperties(section: null, "\uFEFF");

        Assert.Equal("\uFEFF =a\n", updated.ToFullString());
        var reparsed = IniSyntaxTree.ParseText(updated.ToFullString()).GetRoot();
        Assert.Null(reparsed.GetValue(section: null, "\uFEFF"));
        Assert.Single(reparsed.Entries);
    }

    [Fact]
    public void WithValue_OnAKeyWithoutValue_DoesNotTurnTheNextLineIntoAContinuation()
    {
        var root = IniSyntaxTree.ParseText("a=1\nflag\n  c=3\n", new IniParseOptions { AllowMultilineValues = true, AllowKeysWithoutValue = true }).GetRoot();
        var flag = root.GlobalProperties[1];

        var updated = root.ReplaceNode(flag, flag.WithValue("v"));

        Assert.Equal("a=1\nflag=v\nc=3\n", updated.ToFullString());
        AssertReadsBackTheSame(updated);
    }

    [Fact]
    public void InsertNodesAfter_DoesNotTurnTheNewEntryIntoAContinuation()
    {
        var root = IniSyntaxTree.ParseText("[s]\n  a=1\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        var updated = root.InsertNodesAfter(root.Entries[1], [SyntaxFactory.IniProperty("b", "2").WithLeadingTrivia(SyntaxFactory.Whitespace("    "))]);

        Assert.Equal("[s]\n  a=1\n  b=2\n", updated.ToFullString());
        AssertReadsBackTheSame(updated);
    }

    [Fact]
    public void WithKeyToken_KeepsTheLinesOfTheValueIndentedMoreThanTheKey()
    {
        var root = IniSyntaxTree.ParseText("k=a\n  b\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();
        var property = root.GlobalProperties[0];

        var updated = root.ReplaceNode(property, property.WithKeyToken(property.KeyToken.WithLeadingTrivia(SyntaxFactory.Whitespace("    "))));

        Assert.Equal("    k=a\n        b\n", updated.ToFullString());
        Assert.Equal("a\nb", IniSyntaxTree.ParseText(updated.ToFullString(), updated.Options).GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void ParseText_ReportsAnIndentedLineAfterAKeyWithoutValue()
    {
        var tree = IniSyntaxTree.ParseText("[s]\nflag\n  sub=1\n", new IniParseOptions { AllowMultilineValues = true, AllowKeysWithoutValue = true });

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal("INI0008", diagnostic.Id);
        Assert.Equal(new LinePosition(2, 2), diagnostic.Location.GetLineSpan().Start);
        Assert.Equal("1", tree.GetRoot().GetValue("s", "sub"));
        Assert.Empty(IniSyntaxTree.ParseText("[s]\nflag\nsub=1\n", new IniParseOptions { AllowMultilineValues = true, AllowKeysWithoutValue = true }).GetDiagnostics());
    }

    [Fact]
    public void ParseText_DuplicateKeysUnderAHeaderWithoutName()
    {
        var tree = IniSyntaxTree.ParseText("[]\nk=1\nk=2\n", new IniParseOptions { ReportDuplicates = true });

        Assert.Equal("The key 'k' is already defined in a section without a name.", Assert.Single(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "INI0007").Message);
    }

    [Fact]
    public void SetValue_ChecksNewKeysAndSectionsWithTheDocumentOptions()
    {
        var root = IniSyntaxTree.ParseText("a=1\n", new IniParseOptions { InlineComments = IniInlineCommentMode.Anywhere }).GetRoot();

        Assert.Equal("key", Assert.Throws<ArgumentException>(() => root.SetValue(section: null, "C#", "x")).ParamName);
        Assert.Equal("section", Assert.Throws<ArgumentException>(() => root.SetValue("C#", "k", "x")).ParamName);
        Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => root.SetValue(section: null, null!, "x")).ParamName);
        Assert.Equal("[C#]\nk=x\n", IniSyntaxTree.ParseText("").GetRoot().SetValue("C#", "k", "x").ToFullString());
    }

    [Fact]
    public void SetValue_ReadsLineBreaksBackAsLineFeeds()
    {
        var options = new IniParseOptions { AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText("[s]\r\nk=1\r\n", options).GetRoot();

        var updated = root.SetValue("s", "k", "a\r\nb\rc");

        Assert.Equal("[s]\r\nk=a\r\n    b\r\n    c\r\n", updated.ToFullString());
        Assert.Equal("a\nb\nc", IniSyntaxTree.ParseText(updated.ToFullString(), options).GetRoot().GetValue("s", "k"));
    }

    [Fact]
    public void SetValues_SetsEveryValue()
    {
        var root = IniSyntaxTree.ParseText("[s]\na=1\nb=2\n").GetRoot();

        var updated = root.SetValues([("s", "a", "x"), ("s", "c", "3"), ("s", "b", "y"), ("t", "d", "4"), ("s", "a", "z"), ("s", "c", "5")]);

        Assert.Equal("[s]\na=z\nb=y\nc=5\n\n[t]\nd=4\n", updated.ToFullString());
        Assert.Same(root, root.SetValues([]));
    }

    [Fact]
    public void WithKeyAndWithName_UseTheDocumentOptions()
    {
        var root = IniSyntaxTree.ParseText("[s]\nk=1\n").GetRoot();
        var section = root.Sections.Single();
        var property = section.Properties[0];

        Assert.Equal("[C#]\nk=1\n", root.ReplaceNode(section, section.WithName("C#")).ToFullString());
        Assert.Equal("[s]\nC#=1\n", root.ReplaceNode(property, property.WithKey("C#")).ToFullString());
        Assert.Equal("key", Assert.Throws<ArgumentException>(() => SyntaxFactory.IniProperty("k", "1").WithKey("C#")).ParamName);
        Assert.Equal("name", Assert.Throws<ArgumentException>(() => SyntaxFactory.IniSection("s").WithName("C#")).ParamName);
    }

    [Fact]
    public void SyntaxFactory_ChecksNamesWithTheGivenOptions()
    {
        var python = new IniParseOptions { InlineComments = IniInlineCommentMode.None };

        Assert.Equal("a;b", SyntaxFactory.Key("a;b", python).Text);
        Assert.Equal("C#", SyntaxFactory.Key("C#", IniParseOptions.Default).Text);
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Key("a #b", IniParseOptions.Default));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Key(";a", python));
        Assert.Equal("[C#]\n", SyntaxFactory.IniSection("C#", IniParseOptions.Default).ToFullString());
        Assert.Throws<ArgumentException>(() => SyntaxFactory.SectionName("a ;b", IniParseOptions.Default));
        Assert.Equal("\"'x\"", SyntaxFactory.Value("'x").Text);
    }

    [Fact]
    public void SyntaxFacts_TellsWhatCanBeWritten()
    {
        var multiline = new IniParseOptions { AllowMultilineValues = true };

        Assert.True(SyntaxFacts.IsValidKey("my key"));
        Assert.False(SyntaxFacts.IsValidKey("C#"));
        Assert.True(SyntaxFacts.IsValidKey("C#", IniParseOptions.Default));
        Assert.False(SyntaxFacts.IsValidKey("a=b", IniParseOptions.Default));
        Assert.True(SyntaxFacts.IsValidSectionName("remote \"origin\""));
        Assert.True(SyntaxFacts.IsValidSectionName("a]"));
        Assert.False(SyntaxFacts.IsValidSectionName("a] ;b", new IniParseOptions { InlineComments = IniInlineCommentMode.None }));
        Assert.True(SyntaxFacts.IsValidValue("a;b"));
        Assert.False(SyntaxFacts.IsValidValue("both \" and ' ;"));
        Assert.False(SyntaxFacts.IsValidValue("a\nb"));
        Assert.False(SyntaxFacts.IsValidValue("a\nb", IniParseOptions.Default));
        Assert.True(SyntaxFacts.IsValidValue("a\nb", multiline));
        Assert.False(SyntaxFacts.IsValidValue("a\n", multiline));
    }

    [Fact]
    public void IniParseOptions_RejectsInvalidValues()
    {
        Assert.Throws<ArgumentNullException>(() => new IniParseOptions { NameComparer = null! });
        Assert.Throws<ArgumentOutOfRangeException>(() => new IniParseOptions { InlineComments = (IniInlineCommentMode)42 });
    }

    [Fact]
    public void Lookup_ListsCannotBeChanged()
    {
        var root = IniSyntaxTree.ParseText("g=1\n[s]\nk=1\n").GetRoot();

        Assert.Throws<NotSupportedException>(() => ((IList<IniPropertySyntax>)root.GlobalProperties).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<IniPropertySyntax>)root.Sections.Single().Properties).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<IniSectionSyntax>)root.Sections).Clear());
        Assert.Equal("1", root.GetValue(section: null, "g"));
    }

    [Fact]
    public void Lookup_WithAnotherComparer_FindsWhatTheDocumentComparerDoesNot()
    {
        var root = IniSyntaxTree.ParseText("[S]\nK=1\n[s]\nk=2\n", new IniParseOptions { NameComparer = StringComparer.Ordinal }).GetRoot();

        Assert.Equal(["1"], root.GetProperties("S", "K").Select(property => property.Value));
        Assert.Equal(["1", "2"], root.GetProperties("s", "k", StringComparer.OrdinalIgnoreCase).Select(property => property.Value));
        Assert.HasCount(2, root.GetSections("S", StringComparer.OrdinalIgnoreCase));
        Assert.Empty(root.GetProperties("missing", "k"));
    }

    [Fact]
    public void Edit_MovesSkippedTextBackToItsHeader()
    {
        var root = IniSyntaxTree.ParseText("[s] junk\nx=1\n").GetRoot();
        var withoutLineBreak = SyntaxFactory.IniProperty(SyntaxFactory.Key("b"), SyntaxFactory.Token(SyntaxKind.EqualsToken), SyntaxFactory.Value("2"));

        Assert.Equal("[s] junk\nb=2\nx=1\n", root.InsertNodesAfter(root.Entries[0], [withoutLineBreak]).ToFullString());
        Assert.Equal("[s] junk\nb=2\nx=1\n", root.InsertNodesAfter(root.Entries[0], [SyntaxFactory.IniProperty("b", "2")]).ToFullString());
    }

    [Fact]
    public void Edit_RemovesSkippedTextWithItsHeader()
    {
        var root = IniSyntaxTree.ParseText("a=1\n[s] junk\nb=2\n").GetRoot();

        Assert.Equal("a=1\nb=2\n", root.RemoveNode(root.Entries[1], SyntaxRemoveOptions.KeepNoTrivia)!.ToFullString());
        Assert.Equal("a=1\n[t]\nb=2\n", root.ReplaceNode(root.Entries[1], SyntaxFactory.IniSection("t")).ToFullString());
    }

    [Theory]
    [InlineData("k=a\r\n\r\n  b", "a\n\nb")]
    [InlineData("k=a\r\r  b", "a\n\nb")]
    [InlineData("k=a\r\n  ; c\r\n  b\r\n", "a\nb")]
    [InlineData("k=a\n  ; c", "a")]
    [InlineData("k=a\n\n", "a")]
    public void ParseText_MultilineValuesWithEveryLineBreak(string text, string expected)
    {
        var tree = IniSyntaxTree.ParseText(text, new IniParseOptions { AllowMultilineValues = true });

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, tree.GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void WithRoot_RefusesARootThatIsNotADocument()
    {
        SyntaxTree tree = IniSyntaxTree.ParseText("a = 1\n");

        Assert.Throws<ArgumentException>("root", () => tree.WithRoot(SyntaxFactory.IniProperty("x", "1")));
    }

    [Fact]
    public void WithRoot_KeepsTheOptionsOfTheRoot()
    {
        var options = new IniParseOptions { NameComparer = StringComparer.Ordinal, InlineComments = IniInlineCommentMode.None };
        var root = IniSyntaxTree.ParseText("[s]\nK=1\n", options).GetRoot();

        var tree = IniSyntaxTree.ParseText("x=1", path: "a.ini").WithRoot(root);

        Assert.Same(options, tree.Options);
        Assert.Null(tree.GetRoot().GetValue("s", "k"));
        Assert.Equal("a.ini", tree.FilePath);
        Assert.Equal("[s]\nK=a ; b\n", tree.GetRoot().SetValue("s", "K", "a ; b").ToFullString());
    }

    [Fact]
    public void Create_WithOtherOptions_ParsesTheTextAgain()
    {
        var root = IniSyntaxTree.ParseText("k=\"x\"\n  y\n").GetRoot();
        var options = new IniParseOptions { AllowQuotedValues = false, AllowMultilineValues = true };

        var tree = IniSyntaxTree.Create(root, options);

        Assert.Same(options, tree.Options);
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("\"x\"\ny", tree.GetRoot().GetValue(section: null, "k"));
        Assert.True(tree.IsEquivalentTo(tree.WithChanges()));
    }

    [Fact]
    public void IsEquivalentTo_ComparesTheOptions()
    {
        var tree = IniSyntaxTree.ParseText("k=1\n");

        Assert.True(tree.IsEquivalentTo(IniSyntaxTree.ParseText("k=1\n")));
        Assert.True(tree.IsEquivalentTo(IniSyntaxTree.ParseText("k=1\n", new IniParseOptions())));
        Assert.False(tree.IsEquivalentTo(IniSyntaxTree.ParseText("k=1\n", new IniParseOptions { NameComparer = StringComparer.Ordinal })));
        Assert.False(tree.IsEquivalentTo(IniSyntaxTree.ParseText("k=2\n")));
        Assert.False(tree.IsEquivalentTo(null));
    }

    [Fact]
    public void WithChanges_GetChanges()
    {
        var options = new IniParseOptions { AllowKeysWithoutValue = true };
        var tree = IniSyntaxTree.ParseText("[s]\nk=1\n", options);

        var changed = tree.WithChanges(new TextChange(new TextSpan(6, 1), "22"), new TextChange(new TextSpan(8, 0), "flag\n"));
        var edited = tree.WithRoot(tree.GetRoot().SetValue("s", "k", "3"));

        Assert.Equal("[s]\nk=22\nflag\n", changed.GetText().Text);
        Assert.Same(options, changed.Options);
        Assert.Empty(changed.GetDiagnostics());
        Assert.Equal("[s]\nk=3\n", tree.GetText().WithChanges(edited.GetChanges(tree)).Text);
    }

    [Fact]
    public void Rewriter_ReturnsTheSameDocumentWhenNothingChanges()
    {
        var root = IniSyntaxTree.ParseText("; c\n[s] junk\nk=a\n  b\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        Assert.Same(root, new IniSyntaxRewriter().Visit(root));
    }

    [Fact]
    public void Rewriter_CanRewriteTriviaAndRemoveEntries()
    {
        var root = IniSyntaxTree.ParseText("; old\n[s] junk\nk=a ; old\n  b\nx=1\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        var updated = Assert.IsType<IniDocumentSyntax>(new CommentAndRemoveRewriter().Visit(root));

        Assert.Equal("; new\n[s] junk\nk=A ; new\n  B\n", updated.ToFullString());
    }

    [Fact]
    public void Rewriter_ThrowsWhenAnEntryBecomesAnotherKindOfNode()
    {
        var root = IniSyntaxTree.ParseText("a=1\nb=2\n").GetRoot();

        Assert.Throws<InvalidOperationException>(() => new ReplaceWithDocumentRewriter().Visit(root));
    }

    [Fact]
    public void Walker_VisitsNodesTokensAndTrivia()
    {
        var root = IniSyntaxTree.ParseText("; c\n[s] junk\nk=a\n").GetRoot();

        var nodes = new RecordingWalker(SyntaxWalkerDepth.Node);
        var tokens = new RecordingWalker(SyntaxWalkerDepth.Token);
        var trivia = new RecordingWalker(SyntaxWalkerDepth.Trivia);
        nodes.Visit(root);
        tokens.Visit(root);
        trivia.Visit(root);

        Assert.Equal(["IniDocument", "IniSection", "IniSkippedText", "IniProperty"], nodes.Visited);
        Assert.Equal(["IniDocument", "IniSection", "OpenBracketToken", "KeyToken", "CloseBracketToken", "IniSkippedText", "BadToken", "IniProperty", "KeyToken", "EqualsToken", "ValueToken", "EndOfFileToken"], tokens.Visited);
        Assert.Equal(["CommentTrivia", "EndOfLineTrivia", "WhitespaceTrivia", "EndOfLineTrivia", "EndOfLineTrivia"], trivia.Visited.Where(kind => kind.EndsWith("Trivia", StringComparison.Ordinal)));
    }

    private static void AssertReadsBackTheSame(IniDocumentSyntax document)
    {
        var reparsed = IniSyntaxTree.ParseText(document.ToFullString(), document.Options);

        Assert.Empty(reparsed.GetDiagnostics());
        Assert.Equal(document.Entries.Select(entry => entry.Kind()), reparsed.GetRoot().Entries.Select(entry => entry.Kind()));
        Assert.Equal(
            document.Entries.OfType<IniPropertySyntax>().Select(property => (property.Key, property.Value)),
            reparsed.GetRoot().Entries.OfType<IniPropertySyntax>().Select(property => (property.Key, property.Value)));
    }

    private sealed class CommentAndRemoveRewriter : IniSyntaxRewriter
    {
        public override SyntaxNode? VisitIniProperty(IniPropertySyntax node)
        {
            if (node.Key == "x")
                return null;

            var visited = (IniPropertySyntax)base.VisitIniProperty(node)!;
            return visited.WithValueToken(SyntaxFactory.RawValue(visited.ValueToken.Text.ToUpperInvariant()).WithTriviaFrom(visited.ValueToken))
                .WithContinuationTokens(SyntaxFactory.TokenList(visited.ContinuationTokens.Select(token => SyntaxFactory.RawValue(token.Text.ToUpperInvariant()).WithTriviaFrom(token))));
        }

        public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia)
            => trivia.IsKind(SyntaxKind.CommentTrivia) ? SyntaxFactory.Comment("; new") : trivia;
    }

    private sealed class ReplaceWithDocumentRewriter : IniSyntaxRewriter
    {
        public override SyntaxNode? VisitIniProperty(IniPropertySyntax node) => node.Key == "a" ? SyntaxFactory.IniDocument() : node;
    }

    private sealed class RecordingWalker(SyntaxWalkerDepth depth) : IniSyntaxWalker(depth)
    {
        public List<string> Visited { get; } = [];

        public override void DefaultVisit(IniSyntaxNode node)
        {
            Visited.Add(node.Kind().ToString());
            base.DefaultVisit(node);
        }

        public override void VisitToken(SyntaxToken token)
        {
            Visited.Add(token.Kind().ToString());
            base.VisitToken(token);
        }

        public override void VisitTrivia(SyntaxTrivia trivia) => Visited.Add(trivia.Kind().ToString());
    }

    private sealed class RenameValueRewriter : IniSyntaxRewriter
    {
        public override SyntaxNode? VisitIniProperty(IniPropertySyntax node)
        {
            if (node.Key == "name")
                return node.WithValue("new");

            return base.VisitIniProperty(node);
        }
    }

    [Fact]
    public void ReadmeExample_GitConfig()
    {
        #region IniSyntaxTree_GitConfig
        var tree = IniSyntaxTree.ParseText("""
        [core]
            bare = false
        [remote "origin"]
            url = https://example.com/repo.git
            fetch = +refs/heads/*:refs/remotes/origin/* ; comment
        [alias]
            lg = log --graph \
                --oneline
            say = "!echo \"hello\" # not a comment"
        """, IniParseOptions.Git);

        var root = tree.GetRoot();
        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("https://example.com/repo.git", root.GetValue("remote.origin", "url"));
        Assert.Equal("log --graph         --oneline", root.GetValue("alias", "lg"));
        Assert.Equal("!echo \"hello\" # not a comment", root.GetValue("alias", "say"));

        root = root.SetValue("remote.upstream", "url", "C:\\repo;main");
        Assert.EndsWith("[remote \"upstream\"]\nurl=\"C:\\\\repo;main\"\n", root.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Escapes()
    {
        #region IniSyntaxTree_Escapes
        var options = new IniParseOptions { AllowEscapes = true };
        var root = IniSyntaxTree.ParseText("""
        path = C:\\temp
        quote = "say \"hi\""
        hash = a \# b
        """, options).GetRoot();

        Assert.Equal("C:\\temp", root.GetValue(section: null, "path"));
        Assert.Equal("say \"hi\"", root.GetValue(section: null, "quote"));
        Assert.Equal("a # b", root.GetValue(section: null, "hash"));

        root = root.SetValue(section: null, "lines", "one\ntwo");
        Assert.EndsWith("lines = one\\ntwo\n", root.ToFullString());
        #endregion
    }

    [Theory]
    [InlineData("k = b", "b")]
    [InlineData("k = b   ", "b")]
    [InlineData("k = b  c", "b  c")]
    [InlineData("k = \"  b  \"", "  b  ")]
    [InlineData("k = x\"y z\"w", "xy zw")]
    [InlineData("k = b ; c", "b")]
    [InlineData("k = b;c", "b")]
    [InlineData("k = b#c", "b")]
    [InlineData("k = \"b;c\" ; d", "b;c")]
    [InlineData("k = b\\\\c", "b\\c")]
    [InlineData("k = b\\\"c", "b\"c")]
    [InlineData("k = b\\nc\\td\\be", "b\nc\td\be")]
    [InlineData("k = first \\\n    second", "first     second")]
    [InlineData("k = first \\\r\n    second\r\n", "first     second")]
    [InlineData("k = \"q \\\n r\"", "q  r")]
    [InlineData("k = b \\\n\nother = 1", "b ")]
    [InlineData("k = \\\n  b", "b")]
    [InlineData("k = b\\", "b")]
    [InlineData("k =", "")]
    [InlineData("k", "")]
    [InlineData("k \t\r\n", "")]
    [InlineData("k = \u00A0b\u00A0", "\u00A0b\u00A0")]
    [InlineData("k = \vb \f", "\vb \f")]
    [InlineData("k = 1\rb = 2", "1\rb = 2")]
    [InlineData("k = 1\r", "1")]
    [InlineData("k = \r 1\r\r\n", "1")]
    [InlineData("k = \"a\rb\"", "a\rb")]
    [InlineData("\r k = 1", "1")]
    [InlineData("; comment\rk = 0\nk = 1", "1")]
    public void ParseText_Git_Values(string text, string expected)
    {
        var tree = IniSyntaxTree.ParseText(text, IniParseOptions.Git);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, tree.GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void ParseText_Git_ContinuationKeepsTheLineBreakInTheToken()
    {
        var root = IniSyntaxTree.ParseText("k = a \\\n  b ; c\nother = 1\n", IniParseOptions.Git).GetRoot();
        var property = root.GlobalProperties[0];

        Assert.Equal("a \\\n  b", property.ValueToken.Text);
        Assert.Equal("1", root.GetValue(section: null, "other"));
    }

    [Theory]
    [InlineData("k = b\\x", "INI0009")]
    [InlineData("k = \"b", "INI0010")]
    [InlineData("[remote \"origin]", "INI0010", "INI0002")]
    [InlineData("k = b\\\r", "INI0009")]
    [InlineData("url: foo = bar", "INI0011")]
    [InlineData("url:foo", "INI0011")]
    [InlineData("my key = 1", "INI0011")]
    [InlineData("my_key = 1", "INI0011")]
    [InlineData("1k = 1", "INI0011")]
    [InlineData("k\r= 1", "INI0011")]
    [InlineData("k \r= 1", "INI0011")]
    [InlineData("flag\r", "INI0011")]
    [InlineData("\fk = 1", "INI0011")]
    [InlineData("flag ; comment", "INI0004")]
    [InlineData("flag#comment\n", "INI0004")]
    [InlineData("= 1", "INI0003")]
    [InlineData("[]", "INI0001")]
    [InlineData("[a_b]", "INI0012")]
    [InlineData("[ a ]", "INI0012")]
    [InlineData("[a \"b\" ]", "INI0012")]
    [InlineData("[remote\"origin\"]", "INI0012")]
    [InlineData("[remote \"origin\" x]", "INI0012")]
    [InlineData("[a]]", "INI0005")]
    public void ParseText_Git_Errors(string text, params string[] expected)
    {
        var tree = IniSyntaxTree.ParseText(text, IniParseOptions.Git);

        Assert.Equal(expected, tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Theory]
    [InlineData("[core]", "core")]
    [InlineData("[remote \"origin\"]", "remote.origin")]
    [InlineData("[remote  \"Origin\"] ; comment", "remote.Origin")]
    [InlineData("[remote \"a\\\"b\\\\c\\d\"]", "remote.a\"b\\cd")]
    [InlineData("[remote \"x]y\"]", "remote.x]y")]
    [InlineData("[remote \"\"]", "remote.")]
    [InlineData("[branch.main]", "branch.main")]
    [InlineData("[Branch.Main]", "Branch.main")]
    [InlineData("[Branch.Main \"Sub.X\"]", "Branch.main.Sub.X")]
    [InlineData("[remote\t\"origin\"]", "remote.origin")]
    [InlineData("[remote \"a\rb\"]", "remote.a\rb")]
    [InlineData("[1a-b]", "1a-b")]
    public void ParseText_Git_SectionNames(string text, string expected)
    {
        var tree = IniSyntaxTree.ParseText(text, IniParseOptions.Git);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(expected, Assert.Single(tree.GetRoot().Sections).Name);
    }

    [Fact]
    public void GetValue_Git_ComparesSubsectionsWithCase()
    {
        var root = IniSyntaxTree.ParseText("[remote \"origin\"]\nurl = a\n[Remote \"Origin\"]\nURL = b\n", IniParseOptions.Git).GetRoot();

        Assert.Equal("a", root.GetValue("REMOTE.origin", "Url"));
        Assert.Equal("b", root.GetValue("remote.Origin", "url"));
        Assert.Null(root.GetValue("remote.ORIGIN", "url"));
        Assert.Null(root.GetValue("remote", "url"));
    }

    [Fact]
    public void ParseText_Git_ReportsDuplicateSubsections()
    {
        var options = IniParseOptions.Git with { ReportDuplicates = true };
        var tree = IniSyntaxTree.ParseText("[remote \"a\"]\n[remote \"b\"]\n[REMOTE \"a\"]\n", options);

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal("INI0006", diagnostic.Id);
        Assert.Equal("REMOTE \"a\"".Length, diagnostic.Location.SourceSpan.Length);
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("a;b", "\"a;b\"")]
    [InlineData(" padded ", "\" padded \"")]
    [InlineData("C:\\path", "C:\\\\path")]
    [InlineData("say \"hi\"", "say \\\"hi\\\"")]
    [InlineData("one\ntwo\tthree", "one\\ntwo\\tthree")]
    [InlineData("\ttab", "\\ttab")]
    [InlineData("a\rb", "\"a\rb\"")]
    [InlineData("\r", "\"\r\"")]
    [InlineData("a\r\nb", "\"a\r\\nb\"")]
    [InlineData("\u00A0a", "\u00A0a")]
    [InlineData("", "")]
    public void SetValue_Git_WritesValuesAsGitDoes(string value, string expected)
    {
        var root = IniSyntaxTree.ParseText("[core]\n\tk = old\n", IniParseOptions.Git).GetRoot();

        var edited = root.SetValue("core", "k", value);

        Assert.Equal("[core]\n\tk = " + expected + "\n", edited.ToFullString());
        Assert.Equal(value, IniSyntaxTree.ParseText(edited.ToFullString(), IniParseOptions.Git).GetRoot().GetValue("core", "k"));
    }

    [Fact]
    public void ParseText_Git_ReadsTheSubsectionOfTheOldFormAsLowerCase()
    {
        var root = IniSyntaxTree.ParseText("[Branch.Main]\nremote = origin\n", IniParseOptions.Git).GetRoot();

        Assert.Equal("origin", root.GetValue("branch.main", "remote"));
        Assert.Null(root.GetValue("Branch.Main", "remote"));
        Assert.Equal("[Branch.Main]\nremote = origin\n\n[Branch \"Main\"]\nremote=fork\n", root.SetValue("Branch.Main", "remote", "fork").ToFullString());
    }

    [Fact]
    public void ParseText_Git_ReportsAMissingEqualsOnly()
    {
        var diagnostic = Assert.Single(IniSyntaxTree.ParseText("flag ; comment", IniParseOptions.Git).GetDiagnostics());

        Assert.Equal("Expected '='.", diagnostic.Message);
        Assert.Equal(new TextSpan(4, 0), diagnostic.Location.SourceSpan);
        Assert.Equal("Expected '=' or ':'.", Assert.Single(IniSyntaxTree.ParseText("flag").GetDiagnostics()).Message);
        Assert.Equal("'\\<CR>' is not an escape sequence of git configuration files.", Assert.Single(IniSyntaxTree.ParseText("k = b\\\r", IniParseOptions.Git).GetDiagnostics()).Message);
    }

    [Fact]
    public void SetValue_Git_ChecksNewNames()
    {
        var root = IniSyntaxTree.ParseText("[core]\n", IniParseOptions.Git).GetRoot();

        Assert.Throws<ArgumentException>(() => root.SetValue("core", "my_key", "1"));
        Assert.Throws<ArgumentException>(() => root.SetValue("my_section", "k", "1"));
        Assert.True(SyntaxFacts.IsValidValue("a\nb", IniParseOptions.Git));
    }

    [Theory]
    [InlineData("remote.origin", "remote \"origin\"")]
    [InlineData("remote.a\"b\\c", "remote \"a\\\"b\\\\c\"")]
    [InlineData("remote.x.y", "remote \"x.y\"")]
    [InlineData("core", "core")]
    public void SetValue_Git_WritesSubsections(string section, string expected)
    {
        var root = IniSyntaxTree.ParseText("", IniParseOptions.Git).GetRoot();

        var edited = root.SetValue(section, "k", "v");

        Assert.Equal("[" + expected + "]\nk=v\n", edited.ToFullString());
        Assert.Equal("v", IniSyntaxTree.ParseText(edited.ToFullString(), IniParseOptions.Git).GetRoot().GetValue(section, "k"));
    }

    [Theory]
    [InlineData("a b.c")]
    [InlineData(".c")]
    [InlineData("remote.a\nb")]
    public void SectionName_Git_RejectsNamesThatDoNotReadBack(string name)
    {
        Assert.False(SyntaxFacts.IsValidSectionName(name, IniParseOptions.Git));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.SectionName(name, IniParseOptions.Git));
    }

    [Theory]
    [InlineData("k = b\\")]
    [InlineData("k = b \\")]
    [InlineData("k = \"b \\")]
    [InlineData("k = b\\\r")]
    [InlineData("k = b\\\n")]
    [InlineData("k = b\\\r\n")]
    [InlineData("k = \\\r")]
    public void SetValue_Git_ValueEndingTheTextWithABackslashDoesNotContinueOnTheNewLine(string text)
    {
        var root = IniSyntaxTree.ParseText(text, IniParseOptions.Git).GetRoot();
        var expected = root.GetValue(section: null, "k");

        var edited = root.SetValue(section: null, "other", "1");
        var reparsed = IniSyntaxTree.ParseText(edited.ToFullString(), IniParseOptions.Git).GetRoot();

        Assert.Equal(expected, reparsed.GetValue(section: null, "k"));
        Assert.Equal("1", reparsed.GetValue(section: null, "other"));
    }

    [Fact]
    public void Options_Git_IgnoresTheOptionsOfTheGenericDialect()
    {
        var options = IniParseOptions.Git with { InlineComments = IniInlineCommentMode.None, AllowQuotedValues = false, AllowMultilineValues = true, AllowEscapes = true };
        var tree = IniSyntaxTree.ParseText("[s]\nk = \"a;b\" ; c\n  d = e\nflag\n", options);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("a;b", tree.GetRoot().GetValue("s", "k"));
        Assert.Equal("e", tree.GetRoot().GetValue("s", "d"));
    }

    [Fact]
    public void Options_Dialect()
    {
        Assert.Equal(IniDialect.Generic, IniParseOptions.Default.Dialect);
        Assert.Equal(IniDialect.Git, IniParseOptions.Git.Dialect);
        Assert.Same(StringComparer.OrdinalIgnoreCase, IniParseOptions.Default.NameComparer);
        Assert.True(IniParseOptions.Git.NameComparer.Equals("Remote.origin", "remote.origin"));
        Assert.False(IniParseOptions.Git.NameComparer.Equals("remote.Origin", "remote.origin"));
        Assert.False(IniParseOptions.Git.NameComparer.Equals("remote", "remote."));
        Assert.Equal(IniParseOptions.Git.NameComparer.GetHashCode("REMOTE.x"), IniParseOptions.Git.NameComparer.GetHashCode("remote.x"));
        Assert.Same(StringComparer.Ordinal, (IniParseOptions.Git with { NameComparer = StringComparer.Ordinal }).NameComparer);
        Assert.Equal(IniParseOptions.Git, new IniParseOptions { Dialect = IniDialect.Git });
        Assert.Throws<ArgumentOutOfRangeException>(() => new IniParseOptions { Dialect = (IniDialect)42 });
    }

    [Theory]
    [InlineData("k = a\\;b", "a;b")]
    [InlineData("k = a \\; b ; c", "a ; b")]
    [InlineData("k = a\\\\", "a\\")]
    [InlineData("k = C:\\path\\x", "C:\\path\\x")]
    [InlineData("k = a\\nb\\r\\tc\\0", "a\nb\r\tc\0")]
    [InlineData("k = \"a\\\"b\" ; c", "a\"b")]
    [InlineData("k = 'it\\'s'", "it's")]
    [InlineData("k = \\\"a\"", "\"a\"")]
    [InlineData("k = a\\ ", "a\\ ")]
    [InlineData("k = a\\", "a\\")]
    public void ParseText_Escapes(string text, string expected)
    {
        var tree = IniSyntaxTree.ParseText(text, new IniParseOptions { AllowEscapes = true });

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Equal(expected, tree.GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void ParseText_EscapesAreOffByDefault()
    {
        var root = IniSyntaxTree.ParseText("k = \"a\\\"b\"\n").GetRoot();

        Assert.Equal("\"a\\\"b\"", root.GetValue(section: null, "k"));
    }

    [Theory]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, "a;b", "a;b")]
    [InlineData(IniInlineCommentMode.Anywhere, true, "a;b", "a\\;b")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, "a ;b", "a \\;b")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, " a ", "\" a \"")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, "both \" and '", "both \" and '")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, " both \" and ' ", "\" both \\\" and ' \"")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, "\"quoted\"", "\\\"quoted\"")]
    [InlineData(IniInlineCommentMode.AfterWhitespace, true, "a\r\nb\\c", "a\\r\\nb\\\\c")]
    [InlineData(IniInlineCommentMode.None, false, "a ; b\nc", "a ; b\\nc")]
    public void SetValue_Escapes_ReadsBack(IniInlineCommentMode inlineComments, bool allowQuotedValues, string value, string expected)
    {
        var options = new IniParseOptions { AllowEscapes = true, InlineComments = inlineComments, AllowQuotedValues = allowQuotedValues, AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText("k = old\n", options).GetRoot();

        var edited = root.SetValue(section: null, "k", value);

        Assert.Equal("k = " + expected + "\n", edited.ToFullString());
        Assert.Equal(value, IniSyntaxTree.ParseText(edited.ToFullString(), options).GetRoot().GetValue(section: null, "k"));
    }

    [Fact]
    public void SetValue_Escapes_CannotWriteWhitespaceAroundWithoutQuotes()
    {
        var root = IniSyntaxTree.ParseText("", new IniParseOptions { AllowEscapes = true, AllowQuotedValues = false }).GetRoot();

        Assert.Throws<ArgumentException>(() => root.SetValue(section: null, "k", " a"));
    }

    [Theory]
    [InlineData("C:\\dir\\", "y = C:\\\\dir\\\\")]
    [InlineData("C:\\new", "y = C:\\\\new")]
    [InlineData("say \"hi\"", "y = say \\\"hi\\\"")]
    [InlineData("a;\"b", "y = \"a;\\\"b\"")]
    [InlineData("one\ntwo", "y = one\\ntwo")]
    public void ChainedEdits_Git_WriteTheValueForTheDocument(string value, string expected)
    {
        var root = IniSyntaxTree.ParseText("[a]\nx = 1\nsafe = true\n", IniParseOptions.Git).GetRoot();
        var property = root.Sections[0].Properties[0];

        var edited = root.ReplaceNode(property, property.WithKey("y").WithValue(value));

        Assert.Equal("[a]\n" + expected + "\nsafe = true\n", edited.ToFullString());
        Assert.Equal(edited.ToFullString(), root.ReplaceNode(property, property.WithValue(value).WithKey("y")).ToFullString());
        var reparsed = IniSyntaxTree.ParseText(edited.ToFullString(), IniParseOptions.Git);
        Assert.Empty(reparsed.GetDiagnostics());
        Assert.Equal(value, reparsed.GetRoot().GetValue("a", "y"));
        Assert.Equal("true", reparsed.GetRoot().GetValue("a", "safe"));
    }

    [Fact]
    public void ChainedEdits_KeepTheOptionsOfTheDocument()
    {
        var python = new IniParseOptions { InlineComments = IniInlineCommentMode.None, AllowQuotedValues = false, AllowMultilineValues = true };
        var root = IniSyntaxTree.ParseText("[a]\r\n  x = 1\r\n", python).GetRoot();
        var property = root.Sections[0].Properties[0];

        Assert.Equal("  z = a;b\r\n", property.WithKey("z").WithValue("a;b").ToFullString());
        Assert.Equal("  C# = 1\r\n", property.WithValue("1").WithKey("C#").ToFullString());
        Assert.Equal("  z = a\r\n      b\r\n", property.WithKey("z").WithValue("a\nb").ToFullString());
        Assert.Equal("  z = 2\r\n", property.WithKey("z").WithValue("a\nb").WithValue("2").ToFullString());
        Assert.Equal("[C#]\r\n", root.Sections[0].WithName("b").WithName("C#").ToFullString());
        Assert.Equal("z=a;b\n", SyntaxFactory.IniProperty("y", "1", python).WithKey("z").WithValue("a;b").ToFullString());
    }

    [Fact]
    public void ChainedEdits_Git_KeepTheOptionsOfTheSection()
    {
        var root = IniSyntaxTree.ParseText("[remote \"origin\"]\nurl = 1\n", IniParseOptions.Git).GetRoot();

        var edited = root.ReplaceNode(root.Sections[0], root.Sections[0].WithName("remote.a").WithName("remote.b\"c"));

        Assert.Equal("[remote \"b\\\"c\"]\nurl = 1\n", edited.ToFullString());
        Assert.Equal("1", edited.GetValue("remote.b\"c", "url"));
    }

    [Fact]
    public void InsertedEntries_AreWrittenForTheDocument()
    {
        var root = IniSyntaxTree.ParseText("[a]\nsafe = true\n", IniParseOptions.Git).GetRoot();
        var property = SyntaxFactory.IniProperty("dir", "C:\\tmp\\");

        var edited = root.InsertNodesBefore(root.Entries[1], [property]);

        Assert.Equal("[a]\ndir=C:\\\\tmp\\\\\nsafe = true\n", edited.ToFullString());
        Assert.Equal(edited.ToFullString(), root.WithEntries(root.Entries.Insert(1, property)).ToFullString());
        Assert.Equal("C:\\tmp\\", edited.GetValue("a", "dir"));
        Assert.Equal("true", edited.GetValue("a", "safe"));
        Assert.Equal("[a]\nsafe = true\ndir=C:\\\\tmp\\\\\n", root.AddEntries(property).ToFullString());

        // The text reads back as the same value, so it is kept, and so are the entries around it.
        Assert.Equal("[a]\nk=\"a;b\"\nsafe = true\n", root.InsertNodesBefore(root.Entries[1], [SyntaxFactory.IniProperty("k", "a;b")]).ToFullString());
    }

    [Fact]
    public void InsertedEntries_OfAnotherDocument_AreWrittenForTheDocument()
    {
        var git = IniSyntaxTree.ParseText("[a \"b\"]\nx = say \\\"hi\\\"\n", IniParseOptions.Git).GetRoot();
        var multiline = IniSyntaxTree.ParseText("k : a\n  b\nc : d ; e\n", new IniParseOptions { AllowMultilineValues = true }).GetRoot();

        Assert.Equal("[a.b]\nx = say \"hi\"\n", IniSyntaxTree.ParseText("").GetRoot().AddEntries([.. git.Entries]).ToFullString());
        Assert.Equal("[a \"b\"]\nx = say \\\"hi\\\"\nk = a\\nb\nc = d ; e\n", git.AddEntries([.. multiline.Entries]).ToFullString());

        var equalsOnly = IniSyntaxTree.ParseText("", new IniParseOptions { AllowColonSeparator = false, AllowMultilineValues = true }).GetRoot();
        Assert.Equal("k = a\n  b\nc = d ; e\n", equalsOnly.AddEntries([.. multiline.Entries]).ToFullString());
    }

    [Fact]
    public void InsertedEntries_ThatCannotBeWrittenForTheDocument_Throw()
    {
        var root = IniSyntaxTree.ParseText("[a]\n").GetRoot();
        var git = IniSyntaxTree.ParseText("[a]\n", IniParseOptions.Git).GetRoot();
        var none = new IniParseOptions { InlineComments = IniInlineCommentMode.None };

        Assert.Throws<ArgumentException>(() => root.AddEntries(SyntaxFactory.IniProperty("C #", "1", none)));
        Assert.Throws<ArgumentException>(() => root.AddEntries(SyntaxFactory.IniProperty("k", "a\nb", IniParseOptions.Git)));
        Assert.Throws<ArgumentException>(() => git.AddEntries(SyntaxFactory.IniSection("a \"b\" c]", none)));

        // Git refuses this key, but it reads back as the same one, so it is kept and reported.
        var edited = git.AddEntries(SyntaxFactory.IniProperty("my_key", "1"));
        Assert.Equal("[a]\nmy_key=1\n", edited.ToFullString());
        Assert.Equal("INI0011", Assert.Single(IniSyntaxTree.Create(edited).GetDiagnostics()).Id);
    }

    [Fact]
    public void IniDocument_KeepsTheEntriesForTheOptionsGivenLater()
    {
        var document = SyntaxFactory.IniDocument([SyntaxFactory.IniSection("remote.origin", IniParseOptions.Git), SyntaxFactory.IniProperty("url", "a\\b", IniParseOptions.Git)], SyntaxFactory.Token(SyntaxKind.EndOfFileToken));
        var root = IniSyntaxTree.Create(document, IniParseOptions.Git).GetRoot();

        Assert.Equal("[remote \"origin\"]\nurl=a\\\\b\n", document.ToFullString());
        Assert.Equal("a\\b", root.GetValue("remote.origin", "url"));
    }

    [Fact]
    public void InsertAtStart_KeepsTheByteOrderMarkFirst()
    {
        var root = IniSyntaxTree.ParseText("\uFEFFa=1\n").GetRoot();
        var property = SyntaxFactory.IniProperty("b", "2");

        Assert.Equal("\uFEFFb=2\na=1\n", root.InsertNodesBefore(root.Entries[0], [property]).ToFullString());
        Assert.Equal("\uFEFFb=2\na=1\n", root.WithEntries(root.Entries.Insert(0, property)).ToFullString());

        var section = IniSyntaxTree.ParseText("\uFEFF[s]\na=1\n").GetRoot();
        var edited = section.InsertNodesBefore(section.Entries[0], [property]);
        Assert.Equal("\uFEFFb=2\n[s]\na=1\n", edited.ToFullString());
        Assert.Equal("1", IniSyntaxTree.ParseText(edited.ToFullString()).GetRoot().GetValue("s", "a"));

        var empty = IniSyntaxTree.ParseText("\uFEFF").GetRoot();
        Assert.Equal("\uFEFFb=2\n", empty.WithEntries(empty.Entries.Add(property)).ToFullString());

        var commented = IniSyntaxTree.ParseText("\uFEFF; c\na=1\n").GetRoot();
        Assert.Equal("\uFEFFb=2\n; c\na=1\n", commented.InsertNodesBefore(commented.Entries[0], [property]).ToFullString());
    }

    [Fact]
    public void SetValues_ManyNewProperties()
    {
        const int Count = 100_000;
        var values = Enumerable.Range(0, Count).Select(i => ((string?)(i % 2 == 0 ? "a" : "new"), "k" + i.ToString(CultureInfo.InvariantCulture), i.ToString(CultureInfo.InvariantCulture))).ToArray();
        var root = IniSyntaxTree.ParseText("[a]\nx = 1\n[b]\ny = 1\n").GetRoot();

        var edited = root.SetValues(values);

        Assert.HasCount(Count + 5, edited.Entries);
        Assert.StartsWith("[a]\nx = 1\nk0 = 0\nk2 = 2\n", edited.ToFullString());
        Assert.EndsWith("\nk99997=99997\nk99999=99999\n", edited.ToFullString());
        Assert.Equal("99998", edited.GetValue("a", "k99998"));
        Assert.Equal("1", edited.GetValue("b", "y"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF; head\n\n; first\n[a]\n  x : 1\n[b]\ny = 1\n; end")]
    [InlineData("g = 1\n[a]\nx=1\n[a]\nz=1")]
    [InlineData("[a]\r\n[b]\r\n  y = 1\r\n")]
    public void SetValues_WritesTheSameTextAsSetValue(string text)
    {
        (string? Section, string Key, string Value)[] values = [("b", "n1", "1"), (null, "n2", "2"), ("a", "n3", "3"), ("c", "n4", "4"), ("b", "n5", "5"), ("d", "n6", "6"), ("c", "n7", "7"), (null, "n8", "8"), ("C", "N4", "9")];
        foreach (var options in new[] { IniParseOptions.Default, IniParseOptions.Git, new IniParseOptions { AllowMultilineValues = true } })
        {
            var root = IniSyntaxTree.ParseText(text, options).GetRoot();
            foreach (var comparer in new[] { null, StringComparer.Ordinal })
            {
                var expected = values.Aggregate(root, (current, item) => current.SetValue(item.Section, item.Key, item.Value, comparer));

                Assert.Equal(expected.ToFullString(), root.SetValues(values, comparer).ToFullString());
            }
        }
    }

    [Fact]
    public void SetValues_ChecksEveryValueFirst()
    {
        var root = IniSyntaxTree.ParseText("[a]\nx = 1\n").GetRoot();

        Assert.Throws<ArgumentNullException>("values", () => root.SetValues([("a", "x", "2"), ("a", null!, "1")]));
        Assert.Throws<ArgumentNullException>("values", () => root.SetValues([("a", "y", null!)]));
        Assert.Throws<ArgumentException>("values", () => root.SetValues([("a", "y=", "1")]));
        Assert.Throws<ArgumentException>("values", () => root.SetValues([("a", "y", "1\n2")]));
        Assert.Throws<ArgumentException>("values", () => root.SetValues([("b\n", "y", "1")]));
    }

    [Theory]
    [InlineData("a", "x", "x")]
    [InlineData("a", "x", "X")]
    [InlineData("a", "y", "y")]
    [InlineData("a", "y", "Y")]
    [InlineData("b", "y", "y")]
    [InlineData(null, "y", "Y")]
    public void SetValues_ChecksTheValuesThatALaterOneReplaces(string? section, string key, string sameKey)
    {
        (string? Section, string Key, string Value)[] values = [(section, key, "1\n2"), (section, sameKey, "3")];
        var root = IniSyntaxTree.ParseText("[a]\nx = 1\n").GetRoot();
        var gitRoot = IniSyntaxTree.ParseText("[a]\nx = 1\n", IniParseOptions.Git).GetRoot();

        Assert.Throws<ArgumentException>(() => root.SetValue(section, key, "1\n2"));
        Assert.Throws<ArgumentException>(() => root.SetValues(values));
        Assert.Equal("3", root.SetValues([(section, key, "2"), (section, sameKey, "3")]).GetValue(section, key));

        // The git dialect writes the line break as an escape
        if (section is not null)
        {
            Assert.Equal("3", gitRoot.SetValues(values).GetValue(section, key));
        }
    }

    [Theory]
    [InlineData("[[Mm]akefile]", "[Mm]akefile")]
    [InlineData("[[abc].cs]", "[abc].cs")]
    [InlineData("[*.[!a]]", "*.[!a]")]
    [InlineData("[a]b] ; comment", "a]b")]
    [InlineData("[a]b]  # c]", "a]b")]
    [InlineData("[*.{cs,vb}]", "*.{cs,vb}")]
    [InlineData("[a ] ]", "a ]")]
    public void ParseText_SectionNameWithBrackets(string header, string expected)
    {
        var tree = IniSyntaxTree.ParseText(header + "\nk = tab\n");

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(header + "\nk = tab\n", tree.GetRoot().ToFullString());
        Assert.Equal("tab", tree.GetRoot().GetValue(expected, "k"));
        Assert.Equal("[" + expected + "]\nk=tab\n", IniSyntaxTree.ParseText("").GetRoot().SetValue(expected, "k", "tab").ToFullString());
    }

    [Fact]
    public void ReadmeExample_EditorConfigOptions()
    {
        #region IniSyntaxTree_EditorConfigOptions
        var editorConfig = new IniParseOptions
        {
            InlineComments = IniInlineCommentMode.None,
            AllowQuotedValues = false,
            AllowColonSeparator = false,
            SectionNameComparer = StringComparer.Ordinal,
        };

        var root = IniSyntaxTree.ParseText("[[Mm]akefile]\nindent_style = tab\n", editorConfig).GetRoot();
        Assert.Equal("tab", root.GetValue("[Mm]akefile", "Indent_Style"));
        Assert.Null(root.GetValue("[mm]akefile", "indent_style"));
        #endregion
    }

    [Fact]
    public void ParseText_EditorConfigOptions()
    {
        var options = new IniParseOptions { InlineComments = IniInlineCommentMode.None, AllowQuotedValues = false, AllowColonSeparator = false, SectionNameComparer = StringComparer.Ordinal, ReportDuplicates = true };
        var tree = IniSyntaxTree.ParseText("[Makefile]\nindent_style = tab\n[makefile]\nindent_style = space\n", options);
        var root = tree.GetRoot();

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal("tab", root.GetValue("Makefile", "Indent_Style"));
        Assert.Equal("space", root.GetValue("makefile", "indent_style"));
        Assert.Null(root.GetValue("MAKEFILE", "indent_style"));
        Assert.Single(root.GetSections("Makefile"));
        Assert.Equal("[Makefile]\nindent_style = tab\n", root.RemoveSections("makefile").ToFullString());
        Assert.Equal(root.ToFullString() + "\n[MAKEFILE]\nindent_style=x\n", root.SetValues([("MAKEFILE", "indent_style", "x")]).ToFullString());
    }

    [Fact]
    public void SectionNameComparer_DefaultsToNameComparer()
    {
        Assert.Same(StringComparer.OrdinalIgnoreCase, IniParseOptions.Default.SectionNameComparer);
        Assert.Same(StringComparer.Ordinal, new IniParseOptions { NameComparer = StringComparer.Ordinal }.SectionNameComparer);
        Assert.Same(StringComparer.Ordinal, new IniParseOptions { SectionNameComparer = StringComparer.Ordinal }.SectionNameComparer);
        Assert.Throws<ArgumentNullException>(() => new IniParseOptions { SectionNameComparer = null! });
    }

    [Fact]
    public void ParseText_AllowColonSeparator()
    {
        var options = new IniParseOptions { AllowColonSeparator = false };
        var root = IniSyntaxTree.ParseText("C:\\path=1\n", options).GetRoot();

        Assert.Equal("1", root.GetValue(section: null, "C:\\path"));
        Assert.Equal("C:\\path=1\nD:=2\n", root.SetValue(section: null, "D:", "2").ToFullString());
        Assert.Equal("Expected '='.", Assert.Single(IniSyntaxTree.ParseText("a: 1", options).GetDiagnostics()).Message);
        Assert.True(SyntaxFacts.IsValidKey("a:b", options));
        Assert.False(SyntaxFacts.IsValidKey("a:b"));
    }

    [Theory]
    [InlineData("[s]\na = x\\\r")]
    [InlineData("[s]\na = x\\")]
    [InlineData("[s]\na = x\r")]
    [InlineData("[s]\na = x\\\r\r")]
    public void Insert_Git_AfterAnUnfinishedLine_KeepsBothEntries(string text)
    {
        var root = IniSyntaxTree.ParseText(text, IniParseOptions.Git).GetRoot();
        var added = SyntaxFactory.IniProperty("b", "1");
        var value = root.GetValue("s", "a");

        foreach (var edited in new[] { root.InsertNodesAfter(root.Entries[^1], [added]), root.WithEntries(root.Entries.Add(added)), root.AddEntries(added), root.SetValue("s", "b", "1") })
        {
            var reparsed = IniSyntaxTree.ParseText(edited.ToFullString(), IniParseOptions.Git).GetRoot();
            Assert.Equal(value, reparsed.GetValue("s", "a"));
            Assert.Equal("1", reparsed.GetValue("s", "b"));
        }
    }

    [Fact]
    public void GetValue_ManySectionsOfTheSameName()
    {
        const int Count = 50_000;
        var root = IniSyntaxTree.ParseText(string.Concat(Enumerable.Range(0, Count).Select(i => string.Create(CultureInfo.InvariantCulture, $"[s]\nk{i}={i}\nk=x{i}\n")))).GetRoot();

        for (var i = 0; i < Count; i++)
        {
            Assert.Equal(i.ToString(CultureInfo.InvariantCulture), root.GetValue("S", string.Create(CultureInfo.InvariantCulture, $"K{i}")));
        }

        Assert.Equal("x49999", root.GetValue("s", "k"));
        Assert.HasCount(Count, root.GetProperties("s", "k"));
    }

    [Fact]
    public void GetDiagnostics_AfterAnEdit_AreThoseOfTheEditedText()
    {
        var options = new IniParseOptions { AllowMultilineValues = true, AllowKeysWithoutValue = true, ReportDuplicates = true };
        var tree = IniSyntaxTree.ParseText("first = 1\nsecond = 2\nk\n  x = 1\nk = 2\n[a]\n[a]\n= 1\n", options);
        var root = tree.GetRoot();
        var key = root.GlobalProperties[2];
        Assert.Equal(["INI0008", "INI0007", "INI0006", "INI0003"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));

        IniDocumentSyntax?[] edits =
        [
            root.SetValue(section: null, "first", "a much longer value than before"),
            root.ReplaceNode(key, key.WithValue("v")),
            root.RemoveNodes([root.GlobalProperties[1], key, root.GlobalProperties[3]], SyntaxRemoveOptions.KeepNoTrivia),
            root.RemoveProperties(section: null, "k"),
            root.SetValue("b", "new", "1"),
            root.RemoveNode(root.Sections[0], SyntaxRemoveOptions.KeepNoTrivia),
        ];
        foreach (var edited in edits)
        {
            Assert.NotNull(edited);
            var editedTree = tree.WithRoot(edited);
            var expected = IniSyntaxTree.ParseText(edited.ToFullString(), options);

            Assert.Equal(expected.GetDiagnostics().Select(diagnostic => diagnostic.ToString()), editedTree.GetDiagnostics().Select(diagnostic => diagnostic.ToString()));
            Assert.Equal(expected.GetDiagnostics().Select(diagnostic => diagnostic.ToString()), editedTree.GetDiagnostics(editedTree.GetRoot()).Select(diagnostic => diagnostic.ToString()));
        }
    }

    [Fact]
    public void GetDiagnostics_OfANode_IncludesTheNamesItUsesAgain()
    {
        var tree = IniSyntaxTree.ParseText("a=1\na=2\nb\n", new IniParseOptions { ReportDuplicates = true });
        var properties = tree.GetRoot().GlobalProperties;

        Assert.Empty(tree.GetDiagnostics(properties[0]));
        Assert.Equal("INI0007", Assert.Single(tree.GetDiagnostics(properties[1])).Id);
        Assert.Equal("INI0007", Assert.Single(tree.GetDiagnostics(properties[1].KeyToken)).Id);
        Assert.Empty(tree.GetDiagnostics(properties[1].ValueToken));
        Assert.Equal("INI0004", Assert.Single(tree.GetDiagnostics(properties[2])).Id);

        var edited = tree.WithRoot(tree.GetRoot().RemoveNode(properties[0], SyntaxRemoveOptions.KeepNoTrivia)!);
        Assert.Empty(edited.GetDiagnostics(edited.GetRoot().GlobalProperties[0]));
        Assert.Equal("INI0004", Assert.Single(edited.GetDiagnostics(edited.GetRoot().GlobalProperties[1])).Id);
    }
}
