using Meziantou.Framework.Json;

namespace Meziantou.Framework.Language.Json.Tests;

public sealed class JsonSyntaxTreeTests
{
    [Fact]
    public void EvaluateJsonPath_EvaluationOptionsAndFirstValue()
    {
        var tree = JsonSyntaxTree.ParseText("""[{},{"wanted":42},{}]""");
        var root = tree.GetRoot();
        var path = JsonPath.Parse("$[*].wanted");
        Assert.Equal("42", path.EvaluateValue(tree)!.ToFullString());
        Assert.Equal("42", path.EvaluateValue(root)!.ToFullString());
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(tree, JsonPathEvaluationMode.Strict));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(root, JsonPathEvaluationMode.Strict));
        var options = new JsonPathEvaluationOptions { MaximumIntermediateResults = 2 };
        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(tree, options));
        Assert.Throws<JsonPathEvaluationException>(() => root.Evaluate(path, options));
        Assert.Throws<JsonPathEvaluationException>(() => tree.EvaluateValue(path, options));
        Assert.Throws<JsonPathEvaluationException>(() => path.EvaluateValue(root, options));
        options = new JsonPathEvaluationOptions { CancellationToken = new CancellationToken(canceled: true) };
        Assert.Throws<OperationCanceledException>(() => tree.Evaluate(path, options));
        Assert.Throws<OperationCanceledException>(() => path.Evaluate(root, options));
        Assert.Throws<OperationCanceledException>(() => path.EvaluateValue(tree, options));
        Assert.Throws<OperationCanceledException>(() => root.EvaluateValue(path, options));
        options = new JsonPathEvaluationOptions();
        Assert.Single(tree.Evaluate(path, options));
        Assert.Single(root.Evaluate(path, options));
        Assert.Equal("42", tree.EvaluateValue(path, options)!.ToFullString());
        Assert.Equal("42", root.EvaluateValue(path, options)!.ToFullString());
    }

    [Fact]
    public void ReadmeExample_Overview()
    {
        #region JsonSyntaxTree_Overview
        var tree = JsonSyntaxTree.ParseText("""
        {
          // the name of the thing
          "name": "value",
          "items": [1, 2,],
        }
        """);

        // Comments and trailing commas are accepted, so there is nothing to report here.
        Assert.Empty(tree.GetDiagnostics());

        // And the text comes back exactly as it went in.
        Assert.Equal(tree.GetText().Text, tree.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_SeparatedList()
    {
        #region JsonSyntaxTree_SeparatedList
        var elements = ((JsonArraySyntax)JsonSyntaxTree.ParseText("[1, 2,]").GetRoot().Value!).Elements;

        Assert.Equal(2, elements.Count);
        Assert.Equal(2, elements.SeparatorCount);
        Assert.True(elements.HasTrailingSeparator);
        Assert.IsType<JsonNumberSyntax>(elements[0]); // the element itself, not a wrapper
        Assert.Equal(",", elements.GetSeparator(1).Text); // the trailing comma
        #endregion
    }

    [Fact]
    public void ReadmeExample_Trivia()
    {
        #region JsonSyntaxTree_Trivia
        var tree = JsonSyntaxTree.ParseText("""
        {
          // the name of the thing
          "name": "value"
        }
        """);

        var obj = (JsonObjectSyntax)tree.GetRoot().Value!;

        Assert.Equal("\n", obj.OpenBraceToken.TrailingTrivia.ToFullString());
        Assert.Equal("  // the name of the thing\n  ", obj.Members[0].NameToken.LeadingTrivia.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Editing()
    {
        #region JsonSyntaxTree_Editing
        var tree = JsonSyntaxTree.ParseText("""{ "version": "1.0.0", "other": 1 }""");
        var version = ((JsonObjectSyntax)tree.GetRoot().Value!).GetMember("version")!;

        JsonDocumentSyntax updated = tree.GetRoot().ReplaceNode(version.Value, SyntaxFactory.JsonString("2.0.0"));

        Assert.Equal("""{ "version": "2.0.0", "other": 1 }""", updated.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_RemoveNode()
    {
        #region JsonSyntaxTree_RemoveNode
        var tree = JsonSyntaxTree.ParseText("""
        {
          // the one that matters
          "a": 1,
          "b": 2
        }
        """);
        var members = ((JsonObjectSyntax)tree.GetRoot().Value!).Members;

        var withoutTrivia = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepNoTrivia);
        Assert.Equal("""
        {
          "b": 2
        }
        """, withoutTrivia!.ToFullString());

        var withLeadingTrivia = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepLeadingTrivia);
        Assert.Equal("""
        {
          // the one that matters
            "b": 2
        }
        """, withLeadingTrivia!.ToFullString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Annotations()
    {
        #region JsonSyntaxTree_Annotations
        var tree = JsonSyntaxTree.ParseText("""{ "a": 1, "b": 2 }""");
        var marker = new SyntaxAnnotation();
        var root = tree.GetRoot();
        var member = ((JsonObjectSyntax)root.Value!).Members[0];

        var marked = root.ReplaceNode(member, member.WithAdditionalAnnotations(marker));

        // Something else entirely: replace the value of "b", which rebuilds the path from it up to the root
        var b = ((JsonObjectSyntax)marked.Value!).GetMember("b")!;
        var edited = marked.ReplaceNode(b.Value, SyntaxFactory.JsonString("two"));

        var found = edited.GetAnnotatedNodes(marker).Single();
        Assert.Equal("\"a\": 1", found.ToString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_Diagnostics()
    {
        #region JsonSyntaxTree_Diagnostics
        var messages = new List<string>();
        foreach (var diagnostic in JsonSyntaxTree.ParseText("{\"a\": }").GetDiagnostics())
        {
            var line = diagnostic.Location.GetLineSpan().Start;
            messages.Add($"{diagnostic.Id} ({line.Line},{line.Character}): {diagnostic.Message}");
        }

        Assert.Equal(["JSON0007 (0,6): Expected a JSON value."], messages);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Walker()
    {
        #region JsonSyntaxTree_WalkerUsage
        var counter = new StringCounter();
        counter.Visit(JsonSyntaxTree.ParseText("""{ "a": "x", "b": ["y", 1, "z"] }""").GetRoot());

        // Member names are tokens of a JsonMemberSyntax, not JsonStringSyntax values
        Assert.Equal(3, counter.Count);
        #endregion
    }

    [Fact]
    public void ReadmeExample_JsonPath()
    {
        #region JsonSyntaxTree_JsonPath
        var tree = JsonSyntaxTree.ParseText("""{ "items": [1, 2, 3] }""");

        var value = JsonPath.Parse("$.items[1]").EvaluateValue(tree);
        Assert.Equal("2", value?.ToString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_EditingByText()
    {
        #region JsonSyntaxTree_EditingByText
        var tree = JsonSyntaxTree.ParseText("""{"a":1}""");
        var updated = tree.WithChanges(new TextChange(new TextSpan(5, 1), "2"));

        Assert.Equal("""{"a":2}""", updated.GetRoot().ToFullString());
        #endregion
    }

    [Fact]
    public void DocumentationExample_FindToken()
    {
        #region JsonSyntaxTree_FindToken
        var text = """{ "name": "app", "port": 8080 }""";
        var root = JsonSyntaxTree.ParseText(text).GetRoot();

        // The position of the caret in an editor, here on 8080
        var token = root.FindToken(text.IndexOf("8080", StringComparison.Ordinal));
        Assert.Equal(SyntaxKind.NumberToken, token.Kind());

        var member = token.Parent?.FirstAncestorOrSelf<JsonMemberSyntax>();
        Assert.Equal("port", member?.Name);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SpanAndFullSpan()
    {
        #region JsonSyntaxTree_SpanAndFullSpan
        var tree = JsonSyntaxTree.ParseText("""
            {
              // the port
              "port": 8080
            }
            """);
        var member = ((JsonObjectSyntax)tree.GetRoot().Value!).Members[0];

        // Span and ToString() leave out the trivia, FullSpan and ToFullString() include it
        Assert.Equal("\"port\": 8080", member.ToString());
        Assert.Equal("  // the port\n  \"port\": 8080\n", member.ToFullString());
        Assert.Equal(member.ToString(), tree.GetText().ToString(member.Span));
        Assert.Equal(member.ToFullString(), tree.GetText().ToString(member.FullSpan));

        var trivia = new List<SyntaxKind>();
        foreach (var item in member.GetLeadingTrivia())
        {
            trivia.Add(item.Kind());
        }

        Assert.Equal([SyntaxKind.WhitespaceTrivia, SyntaxKind.SingleLineCommentTrivia, SyntaxKind.EndOfLineTrivia, SyntaxKind.WhitespaceTrivia], trivia);
        #endregion
    }

    [Fact]
    public void DocumentationExample_DiagnosticSeverity()
    {
        #region JsonSyntaxTree_DiagnosticSeverity
        var tree = JsonSyntaxTree.ParseText("""{ "a": 1, "a": 2 }""");

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal("JSON0015", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);

        // A warning does not make the document invalid
        var hasErrors = tree.GetDiagnostics().Any(d => d.Severity == DiagnosticSeverity.Error);
        Assert.False(hasErrors);
        #endregion
    }

    [Fact]
    public void DocumentationExample_GetChanges()
    {
        #region JsonSyntaxTree_GetChanges
        var tree = JsonSyntaxTree.ParseText("""{ "version": "1.0.0", "name": "app" }""");
        var version = ((JsonObjectSyntax)tree.GetRoot().Value!).GetMember("version")!;

        var updatedRoot = tree.GetRoot().ReplaceNode(version.Value, SyntaxFactory.JsonString("2.0.0"));
        var updatedTree = tree.WithRoot(updatedRoot);

        // The text changes from the old tree to the new one, for an editor that applies edits
        var change = Assert.Single(updatedTree.GetChanges(tree));
        Assert.Equal(new TextSpan(13, 7), change.Span); // "1.0.0", quotes included
        Assert.Equal("\"2.0.0\"", change.NewText);
        #endregion
    }

    [Fact]
    public void DocumentationExample_SyntaxFactory()
    {
        #region JsonSyntaxTree_SyntaxFactory
        var document = SyntaxFactory.JsonDocument(
            SyntaxFactory.JsonObject(
                SyntaxFactory.JsonMember("name", SyntaxFactory.JsonString("app")),
                SyntaxFactory.JsonMember("ports", SyntaxFactory.JsonArray(SyntaxFactory.JsonNumber("80"), SyntaxFactory.JsonNumber("443")))));

        Assert.Equal("""{"name":"app","ports":[80,443]}""", document.ToFullString());
        #endregion
    }

    public static TheoryData<string> RoundTripSamples => new()
    {
        """{"name":"value","enabled":true,"items":[1,false,null]}""",
        """
{
  // leading comment
  "name": "value",
  "items": [
    1,
    true,
    null,
  ],
  /* block comment */
  "nested": {
    "number": -12.5e+2,
  },
}
""",
        """
// document comment
[
  "escaped\nvalue",
  "\u0041",
]
""",
        """
{
  "invalid": @@@,
  "missingComma": [1 2,],
  /* unterminated
""",
    };

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    public void Parse_Save_RoundTripsSamples(string text)
    {
        var tree = JsonSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ParseText_DocumentationExample()
    {
        #region JsonSyntaxTree_ParseText
        var tree = JsonSyntaxTree.ParseText("""{ "name": "value" }""");
        var name = ((JsonObjectSyntax)tree.GetRoot().Value!).GetMember("name");
        Assert.Equal("value", ((JsonStringSyntax)name!.Value).Value);
        #endregion
    }

    [Fact]
    public void ParseText_BuildsObjectTree()
    {
        const string Text = """{ "name": "value", "enabled": true, "items": [1, null] }""";
        var tree = JsonSyntaxTree.ParseText(Text);

        Assert.Empty(tree.GetDiagnostics());
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);
        Assert.Equal(3, obj.Members.Count);
        Assert.Equal("name", obj.Members[0].Name);
        Assert.Equal("value", Assert.IsType<JsonStringSyntax>(obj.Members[0].Value).Value);
        Assert.Equal(SyntaxKind.JsonTrueLiteral, obj.Members[1].Value.Kind());

        var array = Assert.IsType<JsonArraySyntax>(obj.Members[2].Value);
        Assert.Equal(2, array.Elements.Count);
        Assert.Equal("1", Assert.IsType<JsonNumberSyntax>(array.Elements[0]).Text);
        Assert.Equal(SyntaxKind.JsonNullLiteral, array.Elements[1].Kind());
    }

    [Fact]
    public void ParseText_TrailingCommasAndComments_DoNotCreateDiagnostics()
    {
        const string Text = """
{
  "a": 1,
  // ok
  "b": [true, false,],
}
""";

        var tree = JsonSyntaxTree.ParseText(Text);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ParseText_InvalidJson_DoesNotThrowAndKeepsSkippedText()
    {
        const string Text = """{ "a": @@@, "b": [1 2,], }""";

        var exception = Record.Exception(() => JsonSyntaxTree.ParseText(Text));
        var tree = JsonSyntaxTree.ParseText(Text);

        Assert.Null(exception);
        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.True(tree.GetRoot().ContainsSkippedText);
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.All(tree.GetDiagnostics(), diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    public static TheoryData<string> UnexpectedTokenInContainerSamples => new()
    {
        "[:]",
        "[:",
        "[}]",
        "[1, :, 2]",
        "[[:]]",
        """{"a":]}""",
        """{"a":]""",
        "{]}",
        "{:}",
        """{"a":}, "b":1}""",
        """{"a":{"b":]}}""",
    };

    [Theory]
    [MemberData(nameof(UnexpectedTokenInContainerSamples))]
    public void ParseText_UnexpectedTokenInContainer_TerminatesAndKeepsSkippedText(string text)
    {
        var tree = ParseWithTimeout(text);

        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.All(tree.GetDiagnostics(), diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
        Assert.HasCountLessThanOrEqual(text.Length * 2, tree.GetDiagnostics(), "Expected a bounded number of diagnostics.");
    }

    [Fact]
    public void ParseText_UnexpectedTokenAfterValue_StillRecoversFollowingMembers()
    {
        const string Text = """{"a":], "b":2}""";

        var tree = ParseWithTimeout(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        var member = obj.GetMember("b");

        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.NotNull(member);
        Assert.Equal("2", Assert.IsType<JsonNumberSyntax>(member.Value).Text);
    }

    [Fact]
    public void ParseText_UnexpectedTokenInArray_StillRecoversFollowingElements()
    {
        const string Text = "[1, :, 2]";

        var tree = ParseWithTimeout(Text);
        var array = Assert.IsType<JsonArraySyntax>(tree.GetRoot().Value);

        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.Contains(array.Elements, element => element is JsonNumberSyntax { Text: "1" });
        Assert.Contains(array.Elements, element => element is JsonNumberSyntax { Text: "2" });
    }

    /// <summary>Parses <paramref name="text"/> on a dedicated thread so a parser that fails to make progress fails the test instead of hanging the test run.</summary>
    private static JsonSyntaxTree ParseWithTimeout(string text)
    {
        JsonSyntaxTree? tree = null;
        var thread = new Thread(() => tree = JsonSyntaxTree.ParseText(text)) { IsBackground = true };
        thread.Start();

        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), $"Parsing '{text}' did not complete; the parser is likely stuck on a token it never consumes.");

        return tree!;
    }

    [Fact]
    public void ParseText_CommentsAreTriviaWithSourceLocations()
    {
        const string Text = """
{
  // comment
  "a": 1
}
""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var comment = Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.SingleLineCommentTrivia);
        var property = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members[0];

        Assert.Equal("// comment", comment.ToString());
        Assert.Equal(Text.IndexOf("//", StringComparison.Ordinal), comment.Span.Start);
        Assert.Equal(Text.IndexOf("\"a\"", StringComparison.Ordinal), property.Span.Start);
    }

    [Fact]
    public void ReplaceNode_ReplacesExactInstance_WhenNodeTextIsDuplicated()
    {
        var tree = JsonSyntaxTree.ParseText("[1, 1]");
        var numbers = tree.GetRoot().DescendantNodes().OfType<JsonNumberSyntax>().ToArray();
        JsonDocumentSyntax updated = tree.GetRoot().ReplaceNode(numbers[1], SyntaxFactory.JsonNumber("2"));

        Assert.Equal("[1, 2]", updated.ToFullString());
    }

    [Fact]
    public void ReplaceTrivia_ReplacesComment()
    {
        const string Text = """
{
  // old
  "a": 1
}
""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var comment = Assert.Single(tree.GetRoot().DescendantTrivia(), trivia => trivia.Kind() == SyntaxKind.SingleLineCommentTrivia);

        var updated = tree.GetRoot().ReplaceTrivia(comment, SyntaxFactory.Trivia(SyntaxKind.MultiLineCommentTrivia, "/* new */"));

        Assert.Equal(
            """
{
  /* new */
  "a": 1
}
""",
            updated.ToFullString());
    }

    [Fact]
    public void SyntaxFactory_CreatesNodes()
    {
        var obj = SyntaxFactory.JsonObject(
            SyntaxFactory.JsonMember("name", SyntaxFactory.JsonString("value")),
            SyntaxFactory.JsonMember("count", SyntaxFactory.JsonNumber("42")));

        Assert.Equal("""{"name":"value","count":42}""", obj.ToFullString());
    }

    [Fact]
    public void WithChanges_ReparsesUpdatedText()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1}""");

        var updated = tree.WithChanges(new TextChange(new TextSpan(5, 1), "2"));

        Assert.Equal("""{"a":2}""", updated.GetRoot().ToFullString());
    }

    [Fact]
    public void Visitor_VisitsAllValues()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":[1,"b",null]}""");
        var visitor = new CountingVisitor();

        visitor.Visit(tree.GetRoot());

        Assert.Equal(5, visitor.ValueCount);
    }

    [Fact]
    public void Rewriter_CanUpdateMemberValue()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2}""");
        var rewriter = new ReplaceMemberValueRewriter("b", SyntaxFactory.JsonNumber("9"));

        var rewritten = rewriter.Visit(tree.GetRoot());
        var updated = Assert.IsType<JsonDocumentSyntax>(rewritten);

        Assert.Equal("""{"a":1,"b":9}""", updated.ToFullString());
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_ReturnsSyntaxNodes()
    {
        var tree = CreateJsonPathSyntaxTree();
        var path = JsonPath.Parse("$.items[1].name");

        var result = path.Evaluate(tree);

        Assert.Single(result);
        Assert.Equal("$['items'][1]['name']", result[0].Path);

        var name = Assert.IsType<JsonStringSyntax>(result[0].Value);
        Assert.Equal("bar", name.Value);
        Assert.Equal("\"bar\"", name.StringToken.Text);
        Assert.Equal(tree.GetText().Text.IndexOf("\"bar\"", StringComparison.Ordinal), name.Span.Start);
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_ComparesNumbersThatRoundToTheSameDouble()
    {
        var tree = JsonSyntaxTree.ParseText("[1e-400, -0, 0, 9007199254740993, 1e4000]");

        Assert.Equal(["$[0]", "$[3]", "$[4]"], JsonPath.Parse("$[?@ > 0]").Evaluate(tree).Select(match => match.Path));
        Assert.Equal(["$[1]", "$[2]"], JsonPath.Parse("$[?@ == 0]").Evaluate(tree).Select(match => match.Path));
        Assert.Equal(["$[3]"], JsonPath.Parse("$[?@ == 9007199254740993]").Evaluate(tree).Select(match => match.Path));
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_RootQueriesOfAFilterAreEvaluatedOnce()
    {
        // Fuzz regression: a query from the root in a filter was evaluated again for every node the filter tests, so the
        // filter cost the size of the document times the number of values (and more in a checked build, which checked
        // the whole array each time it read one of its values)
        const int Count = 2_000;
        var tree = JsonSyntaxTree.ParseText("{\"regex\": \"b.?b\", \"values\": [" + string.Join(",", Enumerable.Repeat("\"abba\"", Count)) + ",,,]}");
        var array = Assert.IsType<JsonArraySyntax>(((JsonObjectSyntax)tree.GetRoot().Value!).Members[1].Value);
        Assert.Equal(array.Elements, JsonPath.Parse("$.values[*]").Evaluate(tree).Select(match => match.Value));

        var options = new JsonPathEvaluationOptions { MaximumWork = 50 * Count };
        Assert.Equal(Count, JsonPath.Parse("$.values[?search(@, value($..['regex']))]").Evaluate(tree, options).Count);
        Assert.Equal(array.Elements.Count, JsonPath.Parse("$.values[?$..regex]").Evaluate(tree, options).Count);
        Assert.Empty(JsonPath.Parse("$.values[?$..missing]").Evaluate(tree, options));
        Assert.Empty(JsonPath.Parse("$.values[?value($..values[*]) == 1]").Evaluate(tree, options));
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_CanEvaluateFromRoot()
    {
        var tree = CreateJsonPathSyntaxTree();
        var path = JsonPath.Parse("$.items[1].name");

        var treeResult = tree.Evaluate(path);
        var nodeResult = tree.GetRoot().Evaluate(path);
        var treeValue = tree.EvaluateValue(path);
        var nodeValue = tree.GetRoot().EvaluateValue(path);

        Assert.Single(treeResult);
        Assert.Single(nodeResult);
        Assert.Equal("$['items'][1]['name']", treeResult[0].Path);
        Assert.Equal("$['items'][1]['name']", nodeResult[0].Path);
        Assert.Equal("bar", Assert.IsType<JsonStringSyntax>(treeResult[0].Value).Value);
        Assert.Equal("bar", Assert.IsType<JsonStringSyntax>(nodeResult[0].Value).Value);
        Assert.Equal("bar", Assert.IsType<JsonStringSyntax>(treeValue).Value);
        Assert.Equal("bar", Assert.IsType<JsonStringSyntax>(nodeValue).Value);
        Assert.Throws<JsonPathEvaluationException>(() => tree.Evaluate(JsonPath.Parse("$.missing"), JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxNode_NormalizesDocumentRoot()
    {
        var tree = CreateJsonPathSyntaxTree();
        var path = JsonPath.Parse("$");

        var treeResult = path.Evaluate(tree);
        var nodeResult = path.Evaluate(tree.GetRoot());

        Assert.Single(treeResult);
        Assert.Single(nodeResult);
        Assert.IsType<JsonObjectSyntax>(treeResult[0].Value);
        Assert.IsType<JsonObjectSyntax>(nodeResult[0].Value);
        Assert.Same(tree.GetRoot().Value, treeResult[0].Value);
        Assert.Same(tree.GetRoot().Value, nodeResult[0].Value);
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_SelectorsFiltersAndFunctions()
    {
        var tree = CreateJsonPathSyntaxTree();

        AssertJsonSyntaxNames(JsonPath.Parse("$.items[*]").Evaluate(tree), "foo", "bar", "foobar");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[0:3:2]").Evaluate(tree), "foo", "foobar");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[?@.price < $.limit]").Evaluate(tree), "foo", "foobar");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[?@.available == true]").Evaluate(tree), "foo", "foobar");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[?length(@.tags) > 1]").Evaluate(tree), "foo");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[?count(@.*) == 6]").Evaluate(tree), "bar");
        AssertJsonSyntaxNames(JsonPath.Parse("$.items[?value(@.id) == 2]").Evaluate(tree), "bar");
        AssertJsonSyntaxNames(JsonPath.Parse("""$.items[?match(@.name, "foo")]""").Evaluate(tree), "foo");
        AssertJsonSyntaxNames(JsonPath.Parse("""$.items[?search(@.name, "foo")]""").Evaluate(tree), "foo", "foobar");

        var descendantResult = JsonPath.Parse("$..title").Evaluate(tree);

        Assert.Single(descendantResult);
        Assert.Equal("$['metadata']['title']", descendantResult[0].Path);
        Assert.Equal("Catalog", Assert.IsType<JsonStringSyntax>(descendantResult[0].Value).Value);
    }

    [Fact]
    public void EvaluateJsonPathValue_JsonSyntaxTree_ReturnsSyntaxNode()
    {
        var tree = CreateJsonPathSyntaxTree();
        var path = JsonPath.Parse("$.items[-1].name");

        var value = path.EvaluateValue(tree);

        var name = Assert.IsType<JsonStringSyntax>(value);
        Assert.Equal("foobar", name.Value);
        Assert.True(name.Span.Start > 0);
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_NullValue_ReturnsNullLiteralNode()
    {
        var tree = CreateJsonPathSyntaxTree();

        var result = JsonPath.Parse("$.none").Evaluate(tree);

        Assert.Single(result);
        var value = Assert.IsType<JsonLiteralSyntax>(result[0].Value);
        Assert.Equal(SyntaxKind.JsonNullLiteral, value.Kind());
        Assert.Equal("null", value.LiteralToken.Text);
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_MissingMember_StrictMode()
    {
        var tree = CreateJsonPathSyntaxTree();
        var path = JsonPath.Parse("$.missing");

        Assert.Throws<JsonPathEvaluationException>(() => path.Evaluate(tree, JsonPathEvaluationMode.Strict));
    }

    [Fact]
    public void EvaluateJsonPath_JsonSyntaxTree_InvalidSyntax_DoesNotThrow()
    {
        const string Text = """[{"name":"valid"},{"name": @@@,},{"name":"after"}]""";
        var tree = JsonSyntaxTree.ParseText(Text);

        var result = JsonPath.Parse("$[?@.name == null]").Evaluate(tree);
        var afterInvalid = JsonPath.Parse("$[2].name").EvaluateValue(tree);

        Assert.NotEmpty(tree.GetDiagnostics());
        Assert.Equal(Text, tree.GetRoot().ToFullString());
        Assert.Single(result);
        Assert.Equal("$[1]", result[0].Path);
        Assert.Equal("after", Assert.IsType<JsonStringSyntax>(afterInvalid).Value);
    }

    [Theory]
    [MemberData(nameof(RoundTripSamples))]
    [MemberData(nameof(UnexpectedTokenInContainerSamples))]
    public void EveryPrefixAndEveryDeletion_StillRoundTrips(string text)
    {
        // Cutting a document short, or dropping one character out of it, is how most broken JSON is actually reached.
        for (var length = 0; length <= text.Length; length++)
        {
            AssertRoundTrips(text[..length]);
        }

        for (var index = 0; index < text.Length; index++)
        {
            AssertRoundTrips(text.Remove(index, 1));
        }

        static void AssertRoundTrips(string candidate)
        {
            var root = JsonSyntaxTree.ParseText(candidate).GetRoot();

            Assert.Equal(candidate, root.ToFullString());

            // Concatenating the tokens has to give the text back too: a round-trip alone would not notice a token
            // that was dropped from the tree while its text stayed in a node above it.
            Assert.Equal(candidate, string.Concat(root.DescendantTokens().Select(token => token.ToFullString())));
        }
    }

    [Fact]
    public void TriviaAtTheEndOfALine_BelongsToTheTokenThatEndsIt()
    {
        const string Text = """
{
  // comment
  "a": 1
}
""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var openBrace = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).OpenBraceToken;
        var name = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members[0].NameToken;

        Assert.Equal("\n", openBrace.TrailingTrivia.ToFullString());
        Assert.Equal("  // comment\n  ", name.LeadingTrivia.ToFullString());
    }

    [Fact]
    public void TriviaOnTheSameLineAsATokenStaysWithIt()
    {
        var tree = JsonSyntaxTree.ParseText("[1 , 2]");
        var array = Assert.IsType<JsonArraySyntax>(tree.GetRoot().Value);

        Assert.Equal(" ", Assert.IsType<JsonNumberSyntax>(array.Elements[0]).NumberToken.TrailingTrivia.ToFullString());
        Assert.Equal("", Assert.IsType<JsonNumberSyntax>(array.Elements[1]).NumberToken.TrailingTrivia.ToFullString());
    }

    [Theory]
    [InlineData("""[1,2]""", 2, 1, false)]
    [InlineData("""[1,2,]""", 2, 2, true)]
    [InlineData("""[1]""", 1, 0, false)]
    [InlineData("""[]""", 0, 0, false)]
    public void SeparatedList_CountsElementsAndCommasSeparately(string text, int expectedCount, int expectedSeparators, bool expectedTrailing)
    {
        var elements = Assert.IsType<JsonArraySyntax>(JsonSyntaxTree.ParseText(text).GetRoot().Value).Elements;

        Assert.Equal(expectedCount, elements.Count);
        Assert.Equal(expectedSeparators, elements.SeparatorCount);
        Assert.Equal(expectedTrailing, elements.HasTrailingSeparator);
    }

    [Fact]
    public void AMissingCommaIsRecordedAsAMissingSeparator()
    {
        var tree = JsonSyntaxTree.ParseText("[1 2]");
        var elements = Assert.IsType<JsonArraySyntax>(tree.GetRoot().Value).Elements;

        Assert.Equal(2, elements.Count);
        Assert.Equal(1, elements.SeparatorCount);
        Assert.True(elements.GetSeparator(0).IsMissing);
        Assert.Equal("[1 2]", tree.GetRoot().ToFullString());
        Assert.Contains(tree.GetDiagnostics(), diagnostic => diagnostic.Id == "JSON0009");
    }

    [Fact]
    public void ReplaceNode_ReturnsADocumentAndKeepsTheRestOfTheTreeAsItWas()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":{"deep":1},"b":2}""");
        var root = tree.GetRoot();
        var members = Assert.IsType<JsonObjectSyntax>(root.Value).Members;
        var untouched = members[0];

        // No cast: replacing inside a document gives back a document.
        JsonDocumentSyntax updated = root.ReplaceNode(members[1].Value, SyntaxFactory.JsonNumber("9"));
        var updatedMembers = Assert.IsType<JsonObjectSyntax>(updated.Value).Members;

        Assert.Equal("""{"a":{"deep":1},"b":9}""", updated.ToFullString());
        Assert.True(untouched.IsIncrementallyIdenticalTo(updatedMembers[0]), "The member that was not edited should be the very same node.");
        Assert.Equal("""{"a":{"deep":1},"b":2}""", root.ToFullString());
    }

    [Fact]
    public void ReplaceNode_MovesEverythingAfterTheEditedNode()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().ReplaceNode(members[0].Value, SyntaxFactory.JsonNumber("1000"));
        var text = updated.ToFullString();

        Assert.Equal("""{"a":1000,"b":2}""", text);
        foreach (var token in updated.DescendantTokens())
        {
            Assert.Equal(token.Text, text.Substring(token.Span.Start, token.Span.Length));
        }
    }

    [Fact]
    public void AnAnnotationSurvivesAnEditSomewhereElse()
    {
        var annotation = new SyntaxAnnotation("marker");
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var marked = tree.GetRoot().ReplaceNode(members[0], members[0].WithAdditionalAnnotations(annotation));
        var markedMembers = Assert.IsType<JsonObjectSyntax>(marked.Value).Members;
        var edited = marked.ReplaceNode(markedMembers[1].Value, SyntaxFactory.JsonNumber("9"));

        Assert.Equal("""{"a":1,"b":9}""", edited.ToFullString());
        Assert.Equal("\"a\":1", edited.GetAnnotatedNodes(annotation).Single().ToString());
    }

    [Fact]
    public void AnAnnotationSurvivesAWithMethod()
    {
        var annotation = new SyntaxAnnotation();
        var member = SyntaxFactory.JsonMember("a", SyntaxFactory.JsonNumber("1")).WithAdditionalAnnotations(annotation);

        var updated = member.WithValue(SyntaxFactory.JsonNumber("2"));

        Assert.True(updated.HasAnnotation(annotation));
        Assert.Equal("\"a\":2", updated.ToFullString());
    }

    [Fact]
    public void RemoveNode_TakesTheMemberAndItsComma()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2,"c":3}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().RemoveNode(members[1], SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("""{"a":1,"c":3}""", updated.ToFullString());
        Assert.Equal(2, Assert.IsType<JsonObjectSyntax>(updated.Value).Members.Count);
    }

    [Fact]
    public void RemoveNode_OfTheLastMember_TakesTheCommaBeforeIt()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().RemoveNode(members[1], SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("""{"a":1}""", updated.ToFullString());
    }

    [Fact]
    public void RemoveNode_KeepingLeadingTrivia_KeepsTheCommentThatDescribedIt()
    {
        const string Text = """
{
  // this one matters
  "a": 1,
  "b": 2
}
""";
        var tree = JsonSyntaxTree.ParseText(Text);
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var kept = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepLeadingTrivia);
        var dropped = tree.GetRoot().RemoveNode(members[0], SyntaxRemoveOptions.KeepNoTrivia);

        // Keeping the trivia moves the comment onto what follows; the indentation is not tidied up, only preserved.
        Assert.Contains("// this one matters", kept.ToFullString());
        Assert.DoesNotContain("// this one matters", dropped.ToFullString());
        Assert.Equal("{\n  \"b\": 2\n}", dropped.ToFullString());
    }

    [Fact]
    public void RemoveNodes_TakesSeveralMembersAtOnce()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1,"b":2,"c":3,"d":4}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().RemoveNodes([members[0], members[2]], SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("""{"b":2,"d":4}""", updated.ToFullString());
    }

    /// <summary>
    /// Trivia kept from a removed member belongs where that member was, not where the first removal happened.
    /// </summary>
    [Fact]
    public void RemoveNodes_KeepsEachRemovedMembersTriviaWhereItWas()
    {
        const string Text = """
            {
              // about a
              "a": 1,
              "b": 2,
              // about c
              "c": 3,
              "d": 4
            }
            """;
        var tree = JsonSyntaxTree.ParseText(Text);
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().RemoveNodes([members[0], members[2]], SyntaxRemoveOptions.KeepLeadingTrivia);
        var result = updated.ToFullString();

        // Each comment moves onto the member that now stands where the one it described was.
        Assert.True(
            result.IndexOf("// about a", StringComparison.Ordinal) < result.IndexOf("\"b\"", StringComparison.Ordinal),
            result);
        Assert.True(
            result.IndexOf("\"b\"", StringComparison.Ordinal) < result.IndexOf("// about c", StringComparison.Ordinal),
            result);
        Assert.True(
            result.IndexOf("// about c", StringComparison.Ordinal) < result.IndexOf("\"d\"", StringComparison.Ordinal),
            result);
    }

    [Fact]
    public void RemoveNode_LeavesTheDocumentReadableAndItsSpansConsistent()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":[1,2,3],"b":{"c":4},"d":5}""");
        var members = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members;

        var updated = tree.GetRoot().RemoveNode(members[1], SyntaxRemoveOptions.KeepNoTrivia);
        var text = updated.ToFullString();

        Assert.Equal("""{"a":[1,2,3],"d":5}""", text);
        Assert.Empty(JsonSyntaxTree.ParseText(text).GetDiagnostics());
        foreach (var token in updated.DescendantTokens())
        {
            Assert.Equal(token.Text, text.Substring(token.Span.Start, token.Span.Length));
        }
    }

    [Fact]
    public void FindTokenAndFindNode_LandOnWhatIsAtThePosition()
    {
        const string Text = """{ "name": [1, 2] }""";
        var tree = JsonSyntaxTree.ParseText(Text);
        var root = tree.GetRoot();
        var namePosition = Text.IndexOf("\"name\"", StringComparison.Ordinal);

        Assert.Equal(SyntaxKind.StringToken, root.FindToken(namePosition).Kind());
        Assert.Equal("\"name\"", root.FindToken(namePosition).Text);
        Assert.Equal(SyntaxKind.JsonArray, root.FindNode(new TextSpan(Text.IndexOf('[', StringComparison.Ordinal), 6)).Kind());
        Assert.Equal(SyntaxKind.EndOfFileToken, root.FindToken(Text.Length).Kind());
    }

    [Fact]
    public void FactoryBuiltNodesHaveConsistentSpansWithoutBeingParsed()
    {
        var obj = SyntaxFactory.JsonObject(
            SyntaxFactory.JsonMember("name", SyntaxFactory.JsonString("value")),
            SyntaxFactory.JsonMember("items", SyntaxFactory.JsonArray(SyntaxFactory.JsonNumber("1"), SyntaxFactory.JsonNumber("2"))));

        var text = obj.ToFullString();

        Assert.Equal("""{"name":"value","items":[1,2]}""", text);
        Assert.Equal(0, obj.FullSpan.Start);
        Assert.Equal(text.Length, obj.FullSpan.Length);
        foreach (var token in obj.DescendantTokens())
        {
            Assert.Equal(token.Text, text.Substring(token.Span.Start, token.Span.Length));
        }
    }

    [Fact]
    public void Walker_AtTriviaDepth_SeesTheCommentsToo()
    {
        var tree = JsonSyntaxTree.ParseText("""
{
  // one
  "a": 1 // two
}
""");
        var walker = new CommentCountingWalker();

        walker.Visit(tree.GetRoot());

        Assert.Equal(2, walker.CommentCount);
    }

    [Fact]
    public void Walker_DocumentationExample()
    {
        var tree = JsonSyntaxTree.ParseText("""{ "a": "x", "b": ["y", 1] }""");
        var counter = new StringCounter();

        counter.Visit(tree.GetRoot());

        Assert.Equal(2, counter.Count);
    }

    #region JsonSyntaxWalker_StringCounter
    private sealed class StringCounter : JsonSyntaxWalker
    {
        public int Count { get; private set; }

        public override void VisitJsonString(JsonStringSyntax node)
        {
            Count++;
            base.VisitJsonString(node);
        }
    }
    #endregion

    [Fact]
    public void Rewriter_DocumentationExample()
    {
        #region JsonSyntaxTree_RewriterUsage
        var tree = JsonSyntaxTree.ParseText("""{ "a": 1, "b": { "c": 2 } }""");

        var rewritten = new RenameMembers().Visit(tree.GetRoot());

        Assert.Equal("""{ "A": 1, "B": { "C": 2 } }""", rewritten?.ToFullString());
        #endregion
    }

    #region JsonSyntaxRewriter_RenameMembers
    private sealed class RenameMembers : JsonSyntaxRewriter
    {
        public override SyntaxNode? VisitJsonMember(JsonMemberSyntax node)
        {
            // Rewrite the value first, so the members of nested objects are renamed too
            var member = (JsonMemberSyntax)base.VisitJsonMember(node)!;

            return member.WithName(member.Name.ToUpperInvariant());
        }
    }
    #endregion

    private sealed class CommentCountingWalker() : JsonSyntaxWalker(SyntaxWalkerDepth.Trivia)
    {
        public int CommentCount { get; private set; }

        public override void VisitTrivia(SyntaxTrivia trivia)
        {
            if (trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia))
            {
                CommentCount++;
            }
        }
    }

    private static JsonSyntaxTree CreateJsonPathSyntaxTree()
    {
        const string Text = """
{
  // query limit
  "limit": 10,
  "items": [
    {
      "id": 1,
      "name": "foo",
      "price": 8,
      "available": true,
      "tags": ["a", "b"],
    },
    {
      "id": 2,
      "name": "bar",
      "price": 12,
      "available": false,
      "tags": ["c"],
      "isbn": "123",
    },
    {
      "id": 3,
      "name": "foobar",
      "price": 7,
      "available": true,
      "tags": ["d"],
    },
  ],
  /* metadata */
  "metadata": { "title": "Catalog", },
  "none": null,
}
""";

        var tree = JsonSyntaxTree.ParseText(Text);
        Assert.Empty(tree.GetDiagnostics());

        return tree;
    }

    private static void AssertJsonSyntaxNames(JsonPathResult<JsonSyntaxNode> result, params string[] expectedNames)
    {
        Assert.Equal(expectedNames.Length, result.Count);
        for (var i = 0; i < expectedNames.Length; i++)
        {
            var item = Assert.IsType<JsonObjectSyntax>(result[i].Value);
            var nameMember = item.GetMember("name");

            Assert.NotNull(nameMember);
            Assert.Equal(expectedNames[i], Assert.IsType<JsonStringSyntax>(nameMember.Value).Value);
        }
    }

    private sealed class CountingVisitor : JsonSyntaxWalker
    {
        public int ValueCount { get; private set; }

        public override void VisitJsonObject(JsonObjectSyntax node)
        {
            ValueCount++;
            base.VisitJsonObject(node);
        }

        public override void VisitJsonArray(JsonArraySyntax node)
        {
            ValueCount++;
            base.VisitJsonArray(node);
        }

        public override void VisitJsonNumber(JsonNumberSyntax node)
        {
            ValueCount++;
            base.VisitJsonNumber(node);
        }

        public override void VisitJsonString(JsonStringSyntax node)
        {
            ValueCount++;
            base.VisitJsonString(node);
        }

        public override void VisitJsonLiteral(JsonLiteralSyntax node)
        {
            ValueCount++;
            base.VisitJsonLiteral(node);
        }
    }

    [Fact]
    public void SourceText_ToStringReturnsTheText()
    {
        const string Text = "{\n  \"a\": 1\n}";

        Assert.Equal(Text, JsonSyntaxTree.ParseText(Text).GetText().ToString());
    }

    private sealed class ReplaceMemberValueRewriter : JsonSyntaxRewriter
    {
        private readonly string _name;
        private readonly JsonValueSyntax _value;

        public ReplaceMemberValueRewriter(string name, JsonValueSyntax value)
        {
            _name = name;
            _value = value;
        }

        public override SyntaxNode? VisitJsonMember(JsonMemberSyntax node)
        {
            if (string.Equals(node.Name, _name, StringComparison.Ordinal))
                return node.WithValue(_value);

            return base.VisitJsonMember(node);
        }
    }

    [Fact]
    public void Diagnostics_AreLocatedInTheTreesOwnSourceText()
    {
        var tree = JsonSyntaxTree.ParseText("{\n  \"a\": \n}");
        var diagnostic = tree.GetDiagnostics()[0];

        Assert.Same(tree.GetText(), diagnostic.Location.SourceText);
        Assert.Equal(1, diagnostic.Location.GetLineSpan().Start.Line);
    }

    public static TheoryData<string> ValidJsonSamples => new()
    {
        "{}",
        "[]",
        "0",
        "-0",
        "-0.0e-0",
        "1E+2",
        "1e-2",
        "0e5",
        "123456789012345678901234567890.123456789e+999",
        "true",
        "false",
        "null",
        "\"\"",
        "\"\\\"\\\\\\/\\b\\f\\n\\r\\t\"",
        "\"\\u0000\\u001f\\uD834\\uDD1E\\uFFFF\"",
        "\"é中😀\u007F\u0080\u2028\u2029\u00A0\"",
        " \t\r\n[ 1 , \"a\" ]\r\n ",
        "{\"\":\"\",\"a\":{\"b\":[[],{}]}}",
        "\uFEFF{\"a\": 1}",
        "[true/*comment*/, false//comment\n, null/**/]",
        "{\"a\"/*c*/:/*c*/1/*c*/}",
        "[1//comment\n]",
    };

    [Theory]
    [MemberData(nameof(ValidJsonSamples))]
    public void ParseText_ValidJson_ReportsNothing(string text)
    {
        var tree = JsonSyntaxTree.ParseText(text);

        Assert.Empty(tree.GetDiagnostics());
        Assert.Single(tree.GetRoot().Values);
        Assert.False(tree.GetRoot().ContainsSkippedText);
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Theory]
    [InlineData("", "JSON0007@0:0")]
    [InlineData("  ", "JSON0007@2:0")]
    [InlineData("// only a comment", "JSON0007@17:0")]
    [InlineData("/* unterminated", "JSON0001@0:15 JSON0007@15:0")]
    [InlineData("\"a\tb\"", "JSON0011@2:1")]
    [InlineData("\"a\u0001\u001Fb\"", "JSON0011@2:1 JSON0011@3:1")]
    [InlineData("\"a\0\"", "JSON0011@2:1")]
    [InlineData("\"abc\\", "JSON0002@0:5")]
    [InlineData("\"\\x\"", "JSON0003@1:2")]
    [InlineData("\"\\u12\"", "JSON0003@1:4")]
    [InlineData("\"\\u12", "JSON0002@0:5 JSON0003@1:4")]
    [InlineData("\"\\uZZZZ\"", "JSON0003@1:2")]
    [InlineData("\"a\\\n", "JSON0002@0:3")]
    [InlineData("  \"\\x\"", "JSON0003@3:2")]
    [InlineData("[1,\n  \"\\x\"]", "JSON0003@7:2")]
    [InlineData("[1,\n /* c */ \"a\u0001\u001Fb\"]", "JSON0011@15:1 JSON0011@16:1")]
    [InlineData("{\n  \"a\":\n  // c\n  \"\\u12\"}", "JSON0003@19:4")]
    [InlineData("[1\f]", "JSON0013@2:1")]
    [InlineData("[1\v]", "JSON0013@2:1")]
    [InlineData("[1,\u00A02]", "JSON0013@3:1")]
    [InlineData(" \uFEFF1", "JSON0013@1:1")]
    [InlineData("[+1]", "JSON0004@1:2")]
    [InlineData("[.5]", "JSON0004@1:2")]
    [InlineData("[0x1F]", "JSON0004@1:4")]
    [InlineData("[1.2.3]", "JSON0004@1:5")]
    [InlineData("[-Infinity]", "JSON0004@1:9")]
    [InlineData("[01]", "JSON0004@1:2")]
    [InlineData("[-012]", "JSON0004@1:4")]
    [InlineData("[1.]", "JSON0004@3:0")]
    [InlineData("[1e+]", "JSON0004@4:0")]
    [InlineData("[-]", "JSON0004@1:1")]
    [InlineData("[NaN]", "JSON0005@1:3")]
    [InlineData("[True]", "JSON0005@1:4")]
    [InlineData("{'a': 'b'}", "JSON0014@1:3 JSON0014@6:3")]
    [InlineData("{a: 1}", "JSON0008@1:1")]
    [InlineData("{\"a\" 1}", "JSON0006@5:1")]
    [InlineData("{\"a\": 1}}", "JSON0005@8:1")]
    [InlineData("{\"a\": 1},", "JSON0005@8:1")]
    [InlineData("[1]]]", "JSON0005@3:1 JSON0005@4:1")]
    [InlineData("\"a\" \"b\"", "JSON0010@4:3")]
    [InlineData("{\"a\": [1, 2}", "JSON0006@11:1")]
    [InlineData("[{\"a\": 1]", "JSON0006@8:1")]
    [InlineData("{\"a\": \"x\n, \"b\": 2}", "JSON0002@6:2")]
    [InlineData("[1 // comment\n 2]", "JSON0009@2:0")]
    [InlineData("{\"a\": 1, \"a\": 2}", "JSON0015@9:3")]
    [InlineData("{\"a\": 1, \"\\u0061\": 2}", "JSON0015@9:8")]
    public void ParseText_InvalidJson_ReportsTheExpectedDiagnostics(string text, string expected)
    {
        var tree = ParseWithTimeout(text);

        Assert.Equal(expected, string.Join(' ', tree.GetDiagnostics().Select(diagnostic => $"{diagnostic.Id}@{diagnostic.Location.SourceSpan.Start}:{diagnostic.Location.SourceSpan.Length}")));
        Assert.Equal(text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ParseText_MissingColon_ReportsTheExpectedCharacter()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a" 1}""");

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal("JSON0006", diagnostic.Id);
        Assert.Equal("Expected ':'.", diagnostic.Message);
        Assert.Equal(new TextSpan(5, 1), diagnostic.Location.SourceSpan);
    }

    [Fact]
    public void ParseText_DuplicatePropertyName_IsAWarning()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a": 1, "b": 2, "a": 3}""");

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
        Assert.Equal("The property name 'a' is already used in this object.", diagnostic.Message);
    }

    [Fact]
    public void ParseText_UnterminatedString_StopsAtTheEndOfItsLine()
    {
        const string Text = "{\n  \"a\": \"unterminated,\n  \"b\": 2\n}";

        var tree = JsonSyntaxTree.ParseText(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        Assert.Equal(["JSON0002", "JSON0009"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
        Assert.Equal("unterminated,", Assert.IsType<JsonStringSyntax>(obj.GetMember("a")!.Value).Value);
        Assert.Equal("2", Assert.IsType<JsonNumberSyntax>(obj.GetMember("b")!.Value).Text);
        Assert.False(obj.CloseBraceToken.IsMissing);
    }

    [Fact]
    public void ParseText_UnquotedPropertyNames_AreReportedAndKeptAsNames()
    {
        const string Text = """{ name: "x", age: 3, true: false }""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        Assert.Equal(["JSON0008", "JSON0008", "JSON0008"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
        Assert.Equal(["name", "age", "true"], obj.Members.Select(member => member.Name));
        Assert.Equal("x", Assert.IsType<JsonStringSyntax>(obj.GetMember("name")!.Value).Value);
        Assert.Equal("3", Assert.IsType<JsonNumberSyntax>(obj.GetMember("age")!.Value).Text);
        Assert.Equal(Text, tree.GetRoot().ToFullString());
    }

    [Fact]
    public void ParseText_SingleQuotedStrings_AreReportedAndKeptAsStrings()
    {
        const string Text = """{'name': 'it\'s "quoted"'}""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var member = Assert.Single(Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members);

        Assert.Equal(["JSON0014", "JSON0014"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
        Assert.Equal("name", member.Name);
        Assert.Equal("it's \"quoted\"", Assert.IsType<JsonStringSyntax>(member.Value).Value);
    }

    [Fact]
    public void ParseText_AMissingCloseBracket_LeavesTheEnclosingBraceToTheObject()
    {
        const string Text = """{"a": [1, 2}""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(Assert.Single(tree.GetRoot().Values));
        var array = Assert.IsType<JsonArraySyntax>(obj.GetMember("a")!.Value);

        Assert.False(obj.CloseBraceToken.IsMissing);
        Assert.True(array.CloseBracketToken.IsMissing);
        Assert.Equal(2, array.Elements.Count);
        Assert.False(tree.GetRoot().ContainsSkippedText);
    }

    [Fact]
    public void ParseText_AStrayCloserAfterTheRoot_KeepsTheRootAndIsReportedOnce()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a": 1}}""");

        var diagnostic = Assert.Single(tree.GetDiagnostics());
        Assert.Equal("JSON0005", diagnostic.Id);
        Assert.Equal("1", Assert.IsType<JsonNumberSyntax>(Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).GetMember("a")!.Value).Text);
    }

    [Fact]
    public void ParseText_TruncatedDocument_ReportsEachMissingPieceOnceAtTheEnd()
    {
        const string Text = """{"a": [1, {"b": """;

        var tree = JsonSyntaxTree.ParseText(Text);

        Assert.Equal(["Expected ']'.", "Expected '}'.", "Expected '}'.", "Expected a JSON value."], tree.GetDiagnostics().Select(diagnostic => diagnostic.Message).Order(StringComparer.Ordinal));
        Assert.All(tree.GetDiagnostics(), diagnostic => Assert.Equal(new TextSpan(Text.Length, 0), diagnostic.Location.SourceSpan));
    }

    [Fact]
    public void ParseText_AMissingValueOrColon_DoesNotLoseTheFollowingMembers()
    {
        const string Text = """{"a": , "b" 2, "c": 3}""";

        var tree = JsonSyntaxTree.ParseText(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        Assert.Equal(["JSON0007", "JSON0006"], tree.GetDiagnostics().Select(diagnostic => diagnostic.Id));
        Assert.Equal(["a", "b", "c"], obj.Members.Select(member => member.Name));
        Assert.Equal("2", Assert.IsType<JsonNumberSyntax>(obj.GetMember("b")!.Value).Text);
        Assert.Equal("3", Assert.IsType<JsonNumberSyntax>(obj.GetMember("c")!.Value).Text);
    }

    public static TheoryData<string> DifferentialSeeds => new()
    {
        """{"a":[1,-2.5e+3,true,false,null],"b":{"c":"d\n\u0041"}}""",
        """["x", {"y": [0, 1e5]}, [], "\/"]""",
        "{\n  // comment\n  \"a\": 1, /* block */\n  \"b\": [1,2,],\n}",
    };

    /// <summary>
    /// System.Text.Json, set to accept comments and trailing commas, is a strict implementation of the same grammar, so
    /// every document it rejects has to produce an error and every document it accepts has to produce none.
    /// </summary>
    [Theory]
    [MemberData(nameof(DifferentialSeeds))]
    public void ParseText_ReportsAnErrorExactlyWhenSystemTextJsonRejectsTheText(string seed)
    {
        string[] fragments =
        [
            "\"", "'", "\\", "/", "*", ",", ":", "{", "}", "[", "]", "0", "-", "+", ".", "e", "x", " ", "\t", "\n", "\r",
            "\f", "\v", "\u0001", "\u00A0", "\\u", "\\uZ", "//", "/*", "*/", "true", "nul",
        ];

        var candidates = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index <= seed.Length; index++)
        {
            candidates.Add(seed[..index]);
            if (index < seed.Length)
            {
                candidates.Add(seed.Remove(index, 1));
            }

            foreach (var fragment in fragments)
            {
                candidates.Add(seed.Insert(index, fragment));
                if (index < seed.Length)
                {
                    candidates.Add(seed.Remove(index, 1).Insert(index, fragment));
                }
            }
        }

        var mismatches = new List<string>();
        foreach (var candidate in candidates)
        {
            var expectedValid = IsAcceptedBySystemTextJson(candidate);
            var actualValid = !JsonSyntaxTree.ParseText(candidate).GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            if (expectedValid != actualValid)
            {
                mismatches.Add($"{(expectedValid ? "valid" : "invalid")}: {System.Text.Json.JsonSerializer.Serialize(candidate)}");
            }
        }

        Assert.Empty(mismatches, string.Join('\n', mismatches.Take(30)));

        static bool IsAcceptedBySystemTextJson(string text)
        {
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(text, new System.Text.Json.JsonDocumentOptions
                {
                    AllowTrailingCommas = true,
                    CommentHandling = System.Text.Json.JsonCommentHandling.Skip,
                    MaxDepth = 256,
                });

                return true;
            }
            catch (System.Text.Json.JsonException)
            {
                return false;
            }
        }
    }

    /// <summary>
    /// A member always has a value, so taking it out would leave a member whose own type says the value is there and
    /// whose property returns nothing. The edit is refused instead.
    /// </summary>
    [Fact]
    public void RemoveNode_OfAChildThatFillsARequiredSlot_IsRejected()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1}""");
        var member = tree.GetRoot().DescendantNodes().OfType<JsonMemberSyntax>().Single();

        Assert.Throws<InvalidOperationException>(() => tree.GetRoot().RemoveNode(member.Value, SyntaxRemoveOptions.KeepNoTrivia));
    }

    /// <summary>
    /// An array of one element holds no comma yet, so what kind of list it is cannot be read off its contents.
    /// </summary>
    [Fact]
    public void InsertNodesAfter_InAnArrayOfOneElement_StillAddsTheComma()
    {
        var tree = JsonSyntaxTree.ParseText("[1]");
        var array = tree.GetRoot().DescendantNodes().OfType<JsonArraySyntax>().Single();

        var updated = tree.GetRoot().InsertNodesAfter(array.Elements[0], [SyntaxFactory.JsonNumber("2")]);

        Assert.Equal("[1,2]", updated.ToFullString());
        Assert.Equal(2, updated.DescendantNodes().OfType<JsonArraySyntax>().Single().Elements.Count);
    }

    /// <summary>
    /// A member holds one value and not a list of them, which the tree cannot show: a list of one collapses to its
    /// only element, so the slot of a member looks exactly like the slot of an array with one element in it.
    /// </summary>
    [Fact]
    public void InsertNodesAfter_WhereOnlyOneNodeFits_IsRejected()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1}""");
        var root = tree.GetRoot();
        var member = Assert.IsType<JsonObjectSyntax>(root.Value).Members[0];

        Assert.Throws<ArgumentException>(() => root.InsertNodesAfter(member.Value, [SyntaxFactory.JsonNumber("2")]));
        Assert.Throws<ArgumentException>(() => root.InsertNodesBefore(member.Value, [SyntaxFactory.JsonNumber("2")]));
        Assert.Throws<ArgumentException>(() => root.ReplaceNode(member.Value, [SyntaxFactory.JsonNumber("2")]));

        // The member still reads as a member: nothing was written into a slot that cannot hold it.
        Assert.Equal("""{"a":1}""", root.ToFullString());
        Assert.Equal("1", member.Value.ToFullString());
    }

    [Fact]
    public void ReplaceNode_WithSeveralNodes_InAnArrayOfOneElement_StillAddsTheComma()
    {
        var tree = JsonSyntaxTree.ParseText("[1]");
        var array = tree.GetRoot().DescendantNodes().OfType<JsonArraySyntax>().Single();

        var updated = tree.GetRoot().ReplaceNode(array.Elements[0], [SyntaxFactory.JsonNumber("2"), SyntaxFactory.JsonNumber("3")]);

        Assert.Equal("[2,3]", updated.ToFullString());
    }

    /// <summary>The document holds its values in a plain list, so removing one takes nothing else with it.</summary>
    [Fact]
    public void RemoveNode_FromTheDocumentsPlainList_TakesOnlyThatValue()
    {
        var tree = JsonSyntaxTree.ParseText("1 2 3");
        var values = tree.GetRoot().Values;

        var updated = tree.GetRoot().RemoveNode(values[1], SyntaxRemoveOptions.KeepNoTrivia);

        Assert.Equal("1 3", updated.ToFullString());
        Assert.Equal(2, updated.Values.Count);
    }

    [Fact]
    public void ParseText_OfADocumentNestedTooDeeply_ReportsItRatherThanRunningOutOfStack()
    {
        var text = new string('[', 20_000) + new string(']', 20_000);

        var tree = JsonSyntaxTree.ParseText(text);

        Assert.Equal(text, tree.GetRoot().ToFullString());
        Assert.Contains(tree.GetDiagnostics(), diagnostic => string.Equals(diagnostic.Id, "JSON0012", StringComparison.Ordinal));
    }

    /// <summary>A batch naming an element of another tree is rejected, the way a single foreign node is.</summary>
    [Fact]
    public void RemoveNodes_RejectsABatchHoldingANodeFromAnotherTree()
    {
        var first = Assert.IsType<JsonArraySyntax>(JsonSyntaxTree.ParseText("[1,2]").GetRoot().Value);
        var second = Assert.IsType<JsonArraySyntax>(JsonSyntaxTree.ParseText("[3,4]").GetRoot().Value);

        Assert.Throws<ArgumentException>(() => first.RemoveNodes([first.Elements[0], second.Elements[0]], SyntaxRemoveOptions.KeepNoTrivia));
    }

    /// <summary>Inserting nothing is not an error, and changes nothing.</summary>
    [Fact]
    public void InsertNodes_WithNothingToInsertReturnsTheSameTree()
    {
        var array = Assert.IsType<JsonArraySyntax>(JsonSyntaxTree.ParseText("[1,2]").GetRoot().Value);

        Assert.Equal("[1,2]", array.InsertNodesAfter(array.Elements[0], []).ToFullString());
        Assert.Equal("[1,2]", array.InsertNodesBefore(array.Elements[0], []).ToFullString());
    }

    /// <summary>
    /// A node covering exactly the span asked for is not necessarily the one wanted: by default the outermost of
    /// the nodes sharing that span is, which is what the option is for.
    /// </summary>
    [Fact]
    public void FindNode_ReturnsTheOutermostNodeSharingTheSpanUnlessAskedForTheInnermost()
    {
        var root = JsonSyntaxTree.ParseText("1").GetRoot();

        Assert.IsType<JsonDocumentSyntax>(root.FindNode(root.FullSpan));
        Assert.IsType<JsonNumberSyntax>(root.FindNode(root.FullSpan, getInnermostNodeForTie: true));
    }

    /// <summary>A rewriter that overrides VisitTrivia takes part in an ordinary rewrite.</summary>
    [Fact]
    public void Rewriter_PutsTheTriviaOfEveryTokenThroughVisitTrivia()
    {
        var tree = JsonSyntaxTree.ParseText("/*hello*/1");
        var rewriter = new CommentRemover();

        var rewritten = rewriter.Visit(tree.GetRoot());

        Assert.Equal("1", rewritten?.ToFullString());
        Assert.True(rewriter.Visited > 0);
    }

    private sealed class CommentRemover : JsonSyntaxRewriter
    {
        public int Visited { get; private set; }

        public override SyntaxTrivia VisitTrivia(SyntaxTrivia trivia)
        {
            Visited++;

            return trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ? default : trivia;
        }
    }

    [Fact]
    public void MemberWithAMissingValue_SpanEndsAtTheColon()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a": }""");
        var member = tree.GetRoot().DescendantNodes().OfType<JsonMemberSyntax>().Single();

        Assert.Equal(TextSpan.FromBounds(1, 5), member.Span);
        Assert.Equal(":", member.GetLastToken().Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" 1")]
    [InlineData("1 ")]
    [InlineData("01")]
    [InlineData("1.")]
    [InlineData("+1")]
    [InlineData("1,2")]
    [InlineData("1/*c*/")]
    [InlineData("NaN")]
    [InlineData("true")]
    public void SyntaxFactory_RejectsTextThatIsNotOneNumber(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.NumberToken(text));
        Assert.Throws<ArgumentException>(() => SyntaxFactory.JsonNumber(text));
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0")]
    [InlineData("1.50")]
    [InlineData("-12.5E+10")]
    public void SyntaxFactory_KeepsTheSpellingOfANumber(string text)
    {
        Assert.Equal(text, SyntaxFactory.JsonNumber(text).ToFullString());
    }

    [Theory]
    [InlineData("// a\n1")]
    [InlineData("// a\r")]
    [InlineData("/*")]
    [InlineData("/*/")]
    [InlineData("/* a")]
    [InlineData("/* a */ 1")]
    [InlineData("/* a */ /* b */")]
    [InlineData("a")]
    [InlineData("")]
    public void SyntaxFactory_RejectsTextThatIsNotOneComment(string text)
    {
        Assert.Throws<ArgumentException>(() => SyntaxFactory.Comment(text));
    }

    [Theory]
    [InlineData("//")]
    [InlineData("// a */ b")]
    [InlineData("/**/")]
    [InlineData("/* a\n * b */")]
    public void SyntaxFactory_AcceptsOneWholeComment(string text)
    {
        Assert.Equal(text, SyntaxFactory.Comment(text).ToFullString());
    }

    [Fact]
    public void SyntaxFactory_EscapesHalvesOfSurrogatePairs()
    {
        Assert.Equal("\"\\ud83d\"", SyntaxFactory.JsonString("\uD83D").ToFullString());
        Assert.Equal("\"\\ude00\\ud83d\"", SyntaxFactory.JsonString("\uDE00\uD83D").ToFullString());
        Assert.Equal("\"\uD83D\uDE00\"", SyntaxFactory.JsonString("\uD83D\uDE00").ToFullString());

        var tree = JsonSyntaxTree.ParseText(SyntaxFactory.JsonString("a\uD83D").ToFullString());
        Assert.Equal("a\uD83D", Assert.IsType<JsonStringSyntax>(tree.GetRoot().Value).Value);
    }

    [Fact]
    public void DocumentValue_SkipsTheTextThatIsNotAValue()
    {
        var document = JsonSyntaxTree.ParseText("] 1").GetRoot();

        Assert.IsType<JsonSkippedTextSyntax>(document.Values[0]);
        Assert.Equal("1", Assert.IsType<JsonNumberSyntax>(document.Value).ToString());
        Assert.Null(JsonSyntaxTree.ParseText("]").GetRoot().Value);
    }

    [Fact]
    public void DuplicateNames_TheLastMemberIsUsed()
    {
        const string Text = """{"a":1,"b":2,"a":3}""";
        var tree = JsonSyntaxTree.ParseText(Text);
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        Assert.Equal("3", obj.GetMember("a")?.Value.ToString());
        Assert.Equal("3", JsonPath.Parse("$.a").EvaluateValue(tree)?.ToString());
        Assert.Equal("3", System.Text.Json.JsonDocument.Parse(Text).RootElement.GetProperty("a").GetRawText());
    }

    [Fact]
    public void WithRoot_RefusesARootThatIsNotADocument()
    {
        SyntaxTree tree = JsonSyntaxTree.ParseText("1");

        Assert.Throws<ArgumentException>("root", () => tree.WithRoot(SyntaxFactory.JsonNumber("2")));
    }

    [Fact]
    public void Edit_RenamingADuplicateMemberRemovesItsDiagnostic()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1, "a":2}""");
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);
        Assert.Equal("JSON0015", Assert.Single(tree.GetDiagnostics()).Id);

        var renamed = tree.GetRoot().ReplaceToken(obj.Members[1].NameToken, SyntaxFactory.Literal("b"));

        Assert.Empty(renamed.GetDiagnostics());
    }

    [Fact]
    public void WithRoot_ReportsTheDiagnosticsOfTheText()
    {
        var tree = JsonSyntaxTree.ParseText("{}", "a.json");
        var other = JsonSyntaxTree.ParseText(" {}").GetRoot().Values[0];

        var edited = tree.WithRoot(tree.GetRoot().AddValues(other));

        Assert.Equal("{} {}", edited.GetText().Text);
        var expected = Assert.Single(JsonSyntaxTree.ParseText(edited.GetText()).GetDiagnostics());
        var actual = Assert.Single(edited.GetDiagnostics());
        Assert.Equal("JSON0010", actual.Id);
        Assert.Equal(expected.Location.SourceSpan, actual.Location.SourceSpan);
        Assert.Same(edited.GetText(), actual.Location.SourceText);
        Assert.Equal("a.json", edited.FilePath);

        // Each node has those of its text
        Assert.Equal([actual], edited.GetDiagnostics(edited.GetRoot()));
        Assert.Empty(edited.GetDiagnostics(edited.GetRoot().Values[0]));
        Assert.Equal([actual], edited.GetDiagnostics(edited.GetRoot().Values[1]));
        Assert.Equal([actual], edited.GetDiagnostics(edited.GetRoot().Values[1].GetFirstToken()));
        Assert.Empty(edited.GetDiagnostics(edited.GetRoot().Values[1].GetFirstToken().LeadingTrivia[0]));
        Assert.Throws<ArgumentNullException>(() => edited.GetDiagnostics(node: null!));
    }

    [Fact]
    public void WithRoot_ReportsTheNamesTheEditMakesEqual()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1, "b":2}""");
        var name = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value).Members[1].NameToken;

        var edited = tree.WithRoot(tree.GetRoot().ReplaceToken(name, SyntaxFactory.Literal("a").WithTriviaFrom(name)));

        var diagnostic = Assert.Single(edited.GetDiagnostics());
        Assert.Equal("JSON0015", diagnostic.Id);
        Assert.Equal(name.Span, diagnostic.Location.SourceSpan);
    }

    [Fact]
    public void WithRoot_HasNoDiagnosticForAValidText()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1, "a":2}""");
        var value = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        Assert.Empty(tree.WithRoot(tree.GetRoot().ReplaceNode(value, SyntaxFactory.JsonNumber("1"))).GetDiagnostics());
    }

    [Fact]
    public void Edit_RenamingAMemberToAUsedNameReportsIt()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1, "b":2}""");
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        var renamed = tree.GetRoot().ReplaceToken(obj.Members[1].NameToken, SyntaxFactory.Literal("a").WithTriviaFrom(obj.Members[1].NameToken));

        var expected = Assert.Single(JsonSyntaxTree.ParseText(renamed.ToFullString()).GetDiagnostics());
        var actual = Assert.Single(renamed.GetDiagnostics());
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Location.SourceSpan, actual.Location.SourceSpan);
    }

    [Fact]
    public void Edit_KeepsTheDiagnosticsOfTheRestOfTheDocument()
    {
        var tree = JsonSyntaxTree.ParseText("""{"a":1, "b": , "c":3}""");
        var obj = Assert.IsType<JsonObjectSyntax>(tree.GetRoot().Value);

        var updated = tree.GetRoot().ReplaceNode(obj.Members[0].Value, SyntaxFactory.JsonNumber("12345"));

        var expected = Assert.Single(JsonSyntaxTree.ParseText(updated.ToFullString()).GetDiagnostics());
        var actual = Assert.Single(updated.GetDiagnostics());
        Assert.Equal(expected.Id, actual.Id);
        Assert.Equal(expected.Location.SourceSpan, actual.Location.SourceSpan);
    }

    [Fact]
    public void ReplaceNode_RejectsANodeThatCannotBeThere()
    {
        var root = JsonSyntaxTree.ParseText("""{"a":1}""").GetRoot();
        var member = Assert.IsType<JsonObjectSyntax>(root.Value).Members[0];

        Assert.Throws<ArgumentException>(() => root.ReplaceNode(member, SyntaxFactory.JsonNumber("1")));
        Assert.Throws<ArgumentException>(() => root.ReplaceNode(member.Value, member));
    }

    [Theory]
    [InlineData("[1, 2, 3]", "1", "[2, 3]")]
    [InlineData("[1, 2, 3]", "2", "[1, 3]")]
    [InlineData("[1, 2, 3]", "3", "[1, 2]")]
    [InlineData("[1]", "1", "[]")]
    [InlineData("[1, 1]", "1", "[]")]
    [InlineData("[1, 2,]", "2", "[1, ]")]
    public void Rewriter_NullRemovesTheElementWithASeparator(string text, string removed, string expected)
    {
        var rewritten = new ElementRewriter(node => node.ToString() == removed ? null : node).Visit(JsonSyntaxTree.ParseText(text).GetRoot());

        Assert.Equal(expected, rewritten?.ToFullString());
    }

    [Fact]
    public void Rewriter_ANodeOfAnotherTypeThrows()
    {
        var tree = JsonSyntaxTree.ParseText("[1]");
        var member = SyntaxFactory.JsonMember("a", SyntaxFactory.JsonNumber("1"));

        Assert.Throws<InvalidOperationException>(() => new ElementRewriter(_ => member).Visit(tree.GetRoot()));
    }

    private sealed class ElementRewriter(Func<JsonNumberSyntax, SyntaxNode?> rewrite) : JsonSyntaxRewriter
    {
        public override SyntaxNode? VisitJsonNumber(JsonNumberSyntax node) => rewrite(node);
    }

    [Fact]
    public void Rewriter_RemoveNullsDocumentationExample()
    {
        #region JsonSyntaxTree_RemoveNullsUsage
        var tree = JsonSyntaxTree.ParseText("""{ "a": 1, "b": null, "c": [null, 2] }""");

        var rewritten = new RemoveNulls().Visit(tree.GetRoot());

        Assert.Equal("""{ "a": 1, "c": [2] }""", rewritten?.ToFullString());
        #endregion
    }

    #region JsonSyntaxRewriter_RemoveNulls
    private sealed class RemoveNulls : JsonSyntaxRewriter
    {
        public override SyntaxNode? VisitJsonMember(JsonMemberSyntax node)
            => node.Value.IsKind(SyntaxKind.JsonNullLiteral) ? null : base.VisitJsonMember(node);

        public override SyntaxNode? VisitJsonLiteral(JsonLiteralSyntax node)
            => node.IsKind(SyntaxKind.JsonNullLiteral) ? null : node;
    }
    #endregion
}
