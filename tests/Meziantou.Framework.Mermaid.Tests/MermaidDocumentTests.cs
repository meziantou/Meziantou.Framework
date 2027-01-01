using System.Globalization;

namespace Meziantou.Framework.Mermaid.Tests;

public sealed class MermaidDocumentTests
{
    [Fact]
    public void Parse()
    {
        #region Mermaid_Parse
        var text = """
            ---
            title: Order processing
            config:
              theme: forest
            ---
            flowchart LR
                start([Order received]) --> check{Payment valid?}
                check -->|yes| ship[Ship the order]
                check -->|no| cancel[Cancel the order]
            """;

        var document = MermaidDocument.Parse(text);
        var flowchart = (FlowchartDiagram)document.Content;
        var svg = flowchart.ToSvg();
        #endregion

        Assert.Equal("flowchart", document.DiagramType);
        Assert.Equal("Order processing", flowchart.Title);
        Assert.Same(DiagramTheme.Forest, flowchart.Theme);
        Assert.Equal(DiagramDirection.LeftToRight, flowchart.Direction);
        Assert.Equal(["start", "check", "ship", "cancel"], flowchart.Nodes.Select(node => node.Id));
        Assert.Equal(FlowchartNodeShape.Stadium, flowchart.Nodes[0].Shape);
        Assert.Equal(FlowchartNodeShape.Diamond, flowchart.Nodes[1].Shape);
        Assert.Equal("yes", flowchart.Edges[1].Label?.Text);
        Assert.Empty(document.Warnings);
        Assert.Contains("Order processing", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void Errors()
    {
        #region Mermaid_Errors
        var text = """
            flowchart TD
                A --> B
                B --> [oops]
            """;

        // TryParse returns the position of the first error instead of throwing a MermaidParseException
        Assert.False(MermaidDocument.TryParse(text, options: null, out _, out var error));
        Assert.Equal((3, 11), (error.Line, error.Column));
        #endregion

        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.Equal(error, exception.Error);
        Assert.Contains("(3, 11)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("", "(1, 1): The text has no diagram.")]
    [InlineData("   \n\n", "(3, 1): The text has no diagram.")]
    [InlineData("zenuml\n    title Demo", "(1, 1): The diagram type 'zenuml' is not supported yet.")]
    [InlineData("hello", "(1, 1): No diagram type was found: 'hello' is not a type of Mermaid diagram.")]
    [InlineData("---\ntitle: a\nflowchart TD", "(1, 1): The front matter is not closed by a line '---'.")]
    [InlineData("---\n[a\n---\nflowchart TD", "(2, 1): The YAML is not valid")]
    [InlineData("%%{init: {'theme': 'dark'}\nflowchart TD", "(1, 1): The directive is not closed by '}%%'.")]
    [InlineData("flowchart XY", "(1, 11): 'XY' is not a direction")]
    public void InvalidTexts(string text, string expected)
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.StartsWith(expected, exception.Message, StringComparison.Ordinal);
        Assert.False(MermaidDocument.TryParse(text, out var document));
        Assert.Null(document);
    }

    [Fact]
    public void Directives()
    {
        var document = MermaidDocument.Parse("""
            %%{init: {"theme": "dark", "flowchart": {"curve": "linear", "nodeSpacing": 80}}}%%
            flowchart TD
                %% A comment
                A --> B
            """);
        var flowchart = (FlowchartDiagram)document.Content;
        Assert.Same(DiagramTheme.Dark, flowchart.Theme);
        Assert.Equal(EdgeCurve.Linear, flowchart.Curve);
        Assert.Equal(80, flowchart.NodeSpacing);
        Assert.HasCount(2, flowchart.Nodes);
    }

    [Fact]
    public void ThemeVariables()
    {
        #region Mermaid_ThemeVariables
        var document = MermaidDocument.Parse("""
            %%{init: {'theme': 'base', 'themeVariables': {'primaryColor': '#bbf7d0', 'lineColor': '#166534', 'fontSize': '14px'}}}%%
            flowchart LR
                A --> B
            """);

        // The base theme derives the other colors from primaryColor, as Mermaid does
        var theme = ((FlowchartDiagram)document.Content).Theme;
        Assert.Equal((SceneColor)"#bbf7d0", theme.NodeBackground);
        Assert.Equal((SceneColor)"#166534", theme.LineColor);
        Assert.Equal(14, theme.FontSize);
        #endregion

        Assert.NotEqual(theme.PrimaryColor, theme.SecondaryColor);
        Assert.NotEqual(theme.PrimaryColor, theme.PrimaryBorderColor);

        var overriddenDiagram = MermaidDocument.Parse("""
            %%{init: {'theme': 'default', 'themeVariables': {'mainBkg': 'rgb(255, 0, 0)', 'nodeBorder': 'blue', 'fontFamily': 'Arial', 'cScale0': 'hsl(0, 0%, 50%)'}}}%%
            flowchart LR
                A
            """).Content;
        var overridden = ((Diagram)overriddenDiagram).Theme;
        Assert.Equal((SceneColor)"#ff0000", overridden.NodeBackground);
        Assert.Equal((SceneColor)"#0000ff", overridden.NodeBorderColor);
        Assert.Equal("Arial", overridden.FontFamily);
        Assert.Equal((SceneColor)"#808080", overridden.Palette[0]);
        Assert.Equal(DiagramTheme.Default.PrimaryColor, overridden.PrimaryColor);
    }

    [Fact]
    public void Warnings()
    {
        var document = MermaidDocument.Parse("""
            %%{init: {'theme': 'redux', 'look': 'handDrawn'}}%%
            flowchart LR
                A --> B
                click A callback "Tooltip"
                click B href "javascript:alert(1)"
            """);
        Assert.Equal(
            [
                "(1, 1): The theme 'redux' is not supported; the default theme is used.",
                "(1, 1): The hand-drawn look is not supported; the classic look is used.",
                "(4, 5): The JavaScript callbacks of 'click' are not supported.",
                "(5, 5): The link 'javascript:alert(1)' is not allowed: only http, https, mailto and relative addresses are.",
            ],
            document.Warnings.Select(warning => warning.ToString()));
        var flowchart = (FlowchartDiagram)document.Content;
        Assert.Equal("Tooltip", flowchart.Nodes[0].Tooltip);
        Assert.Null(flowchart.Nodes[1].Link);
    }

    [Fact]
    public void Limits()
    {
        var text = "flowchart LR\n" + string.Join('\n', Enumerable.Range(0, 20).Select(i => $"a{i} --> b{i}"));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text, new MermaidParseOptions { MaxEdges = 10 }));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text, new MermaidParseOptions { MaxNodes = 10 }));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text, new MermaidParseOptions { MaxTextSize = 10 }));
        var nested = "flowchart LR\n" + string.Concat(Enumerable.Range(0, 5).Select(i => $"subgraph s{i}\n")) + "a\n" + string.Concat(Enumerable.Repeat("end\n", 5));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(nested, new MermaidParseOptions { MaxDepth = 3 }));
        Assert.NotNull(MermaidDocument.Parse(nested));
    }

    [Fact]
    public void DefaultTheme()
    {
        var document = MermaidDocument.Parse("graph TD\nA", new MermaidParseOptions { DefaultTheme = DiagramTheme.Neutral });
        Assert.Same(DiagramTheme.Neutral, ((Diagram)document.Content).Theme);
        Assert.Contains("flowchart", MermaidDocument.SupportedDiagramTypes);
    }

    [Fact]
    public void Accessibility()
    {
        var flowchart = (FlowchartDiagram)MermaidDocument.Parse("""
            flowchart LR
                accTitle: The title
                accDescr {
                    A description
                    on two lines
                }
                A --> B
            """).Content;
        Assert.Equal("The title", flowchart.AccessibleTitle);
        Assert.Equal("A description\non two lines", flowchart.Description);
        var svg = flowchart.ToSvg();
        Assert.Contains("<title>The title</title>", svg, StringComparison.Ordinal);
        Assert.Contains("<desc>A description\non two lines</desc>", svg, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("flowchart LR\n    A\n")]
    [InlineData("journey\n    section S\n      T: 5: Me\n")]
    public void AccessibilityWithUnicodeLineSeparators(string diagram)
    {
        // As in Mermaid, the line feed ends the value: U+2028, U+2029 and U+0085 are part of it
        var lines = diagram.Split('\n');
        var text = lines[0] + "\n    accTitle: A\u2028B\u2029C\u0085D\n    accDescr: E\u2028F\n" + string.Join('\n', lines[1..]);
        var content = MermaidDocument.Parse(text).Content;
        Assert.Equal("A\u2028B\u2029C\u0085D", ((Diagram)content).AccessibleTitle);
        Assert.Equal("E\u2028F", ((Diagram)content).Description);

        var written = MermaidWriter.Write(content);
        Assert.Contains("accTitle: A\u2028B\u2029C\u0085D\n", written, StringComparison.Ordinal);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Theory]
    [InlineData("flowchart LR\n    A\n")]
    [InlineData("journey\n    section S\n      T: 5: Me\n")]
    [InlineData("quadrantChart\n    A: [0.5, 0.5]\n")]
    [InlineData("xychart-beta\n    bar [1, 2]\n")]
    [InlineData("wardley-beta\ncomponent A [0.5, 0.5]\n")]
    public void AccessibilityWithEncodedLineBreaks(string diagram)
    {
        var lines = diagram.Split('\n');
        var text = lines[0] + "\naccTitle: A#13;B#10;C\naccDescr: D#13;E\n" + string.Join('\n', lines[1..]);
        var written = MermaidWriter.Write(MermaidDocument.Parse(text).Content);
        Assert.Contains("accTitle: A#13;B#10;C\n", written, StringComparison.Ordinal);
        Assert.Contains("accDescr: D#13;E\n", written, StringComparison.Ordinal);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Fact]
    public void AccessibilityWithAnAmpersandBeforeABrace()
    {
        // The entity code of the brace would complete an HTML entity: &#125;
        var diagram = new FlowchartDiagram { Description = "A\n&}B{&&}" };
        diagram.AddNode("a");
        var written = MermaidWriter.Write(diagram);
        Assert.Contains("#amp;#125;B{&#amp;#125;\n", written, StringComparison.Ordinal);
        Assert.Equal("A\n&}B{&&}", ((FlowchartDiagram)MermaidDocument.Parse(written).Content).Description);
    }

    [Fact]
    public void AccessibilityWithLineBreaks()
    {
        var diagram = new FlowchartDiagram { AccessibleTitle = "A\rB\nC", Description = "D\r\nE\rF" };
        diagram.AddNode("a");
        var result = (FlowchartDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content;

        // The lines of a description are trimmed
        Assert.Equal(("A\rB\nC", "D\nE\rF"), (result.AccessibleTitle, result.Description));
    }

    [Fact]
    public void Write()
    {
        #region Mermaid_Write
        var flowchart = new FlowchartDiagram { Direction = DiagramDirection.LeftToRight };
        var start = flowchart.AddNode("start", "Start", FlowchartNodeShape.Stadium);
        var end = flowchart.AddNode("end_node", "End", FlowchartNodeShape.DoubleCircle);
        flowchart.AddEdge(start, end, "done").LineStyle = FlowchartLineStyle.Dotted;

        var text = MermaidWriter.Write(flowchart);
        #endregion

        Assert.Equal(
            """
            flowchart LR
                start(["Start"])
                end_node((("End")))
                start -.->|"done"| end_node

            """.ReplaceLineEndings("\n"),
            text);
        Assert.Equal(text, MermaidWriter.Write(MermaidDocument.Parse(text).Content));
    }

    [Fact]
    public void WriteRejectsWhatMermaidCannotExpress()
    {
        var flowchart = new FlowchartDiagram();
        flowchart.AddNode("has space");
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(flowchart));

        var keyword = new FlowchartDiagram();
        keyword.AddNode("end");
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(keyword));

        var heads = new FlowchartDiagram();
        heads.AddEdge("a", "b").StartArrowHead = FlowchartArrowHead.Circle;
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(heads));
        Assert.Throws<ArgumentNullException>(() => MermaidWriter.Write(null!));
    }

    [Fact]
    public void ErrorsAndWarningsFormat()
    {
        Assert.Equal("(2, 3): message", new MermaidParseError("message", 2, 3).ToString());
        Assert.Equal("(2, 3): message", new MermaidWarning("message", 2, 3).ToString());
        Assert.Equal((1, 1), (new MermaidParseException().Error.Line, new MermaidParseException("a").Error.Column));
        Assert.IsType<InvalidOperationException>(new MermaidParseException("a", new InvalidOperationException()).InnerException);
        Assert.False(MermaidDocument.TryParse(null, out _));
    }

    [Fact]
    public void LoneSurrogateInTitleIsReplaced()
    {
        // YAML cannot hold a lone surrogate, so the front matter writes the replacement character
        var diagram = new FlowchartDiagram { Title = "a\uD800b" };
        diagram.AddNode("A");
        var text = MermaidWriter.Write(diagram);
        Assert.Equal("a\uFFFDb", ((Diagram)MermaidDocument.Parse(text).Content).Title);
    }

    [Fact]
    public void EmptyTitleIsNotWritten()
    {
        var diagram = new FlowchartDiagram { Title = "" };
        diagram.AddNode("A");
        var text = MermaidWriter.Write(diagram);
        Assert.DoesNotContain("title", text, StringComparison.Ordinal);
        Assert.Equal(text, MermaidWriter.Write(MermaidDocument.Parse(text).Content));
    }

    [Theory]
    [InlineData("%%{init: {}}%% x")]
    [InlineData("100%% sure")]
    [InlineData("%%%")]
    public void TitleWithPercentSignsRoundTrips(string title)
    {
        // %% starts a directive or a comment anywhere, so the front matter must not contain it
        var diagram = new FlowchartDiagram { Title = title };
        diagram.AddNode("A");
        var text = MermaidWriter.Write(diagram);
        Assert.DoesNotContain("%%", text, StringComparison.Ordinal);
        Assert.Equal(title, ((Diagram)MermaidDocument.Parse(text).Content).Title);
    }

    [Theory]
    [InlineData("%%{init: {\"theme\": \"dark\"}}%%")]
    [InlineData("%%{wrap}%%")]
    [InlineData("%%{unknown}%%")]
    [InlineData("not closed %%{init")]
    public void DirectiveInTheFrontMatterIsAText(string title)
    {
        // As in Mermaid, the directives are read after the front matter, which is not part of the text anymore
        var document = MermaidDocument.Parse("---\ntitle: '" + title + "'\n---\n%%{init: {\"flowchart\": {\"nodeSpacing\": 80}}}%%\nflowchart LR\nA");
        var flowchart = (FlowchartDiagram)document.Content;
        Assert.Empty(document.Warnings);
        Assert.Equal((title, 80.0), (flowchart.Title, flowchart.NodeSpacing));
        Assert.Same(DiagramTheme.Default, flowchart.Theme);
        Assert.Equal(title, ((Diagram)MermaidDocument.Parse(MermaidWriter.Write(flowchart)).Content).Title);
    }

    [Fact]
    public void UnclosedDirectiveInTheFrontMatterIsNotAnError()
    {
        var document = MermaidDocument.Parse("---\ntitle: 'not closed %%{init'\n---\nflowchart LR\nA");
        Assert.Equal("not closed %%{init", ((Diagram)document.Content).Title);

        // The positions of the errors do not change
        Assert.False(MermaidDocument.TryParse("---\ntitle: 'a'\n---\nflowchart LR\n%%{init", options: null, out _, out var error));
        Assert.Equal((5, 1), (error.Line, error.Column));
    }

    [Theory]
    [InlineData("classDiagram\n class A\n classDef a,%%b fill:red\n")]
    [InlineData("flowchart TB\n A\n classDef a,%%b fill:red\n class A a,%%b\n")]
    [InlineData("stateDiagram-v2\n A\n classDef a,%%b fill:red\n class A a,%%b\n")]
    public void ClassNameThatStartsWithPercentSignsIsAComment(string text)
    {
        var written = MermaidWriter.Write(MermaidDocument.Parse(text).Content);
        Assert.DoesNotContain("%%b", written, StringComparison.Ordinal);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Fact]
    public void ClassNameThatStartsWithPercentSignsIsNotWritten()
    {
        var style = new DiagramStyle { Fill = SceneColor.White };
        var classes = new ClassDiagram();
        classes.ClassDefinitions["%%a"] = style;
        var flowchart = new FlowchartDiagram();
        flowchart.ClassDefinitions["%%a"] = style;
        var states = new StateDiagram();
        states.ClassDefinitions["%%a"] = style;

        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(classes));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(flowchart));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(states));
    }

    /// <summary>The statements of the issue: a list of elements and a list of classes, whose product is the number of assignments.</summary>
    [Theory]
    [InlineData("flowchart TD\nclass {0} {1}", "A")]
    [InlineData("stateDiagram-v2\nA\nclass {0} {1}", "A")]
    [InlineData("erDiagram\nA\nclass {0} {1}", "A")]
    [InlineData("requirementDiagram\nrequirement A {{\n}}\nclass {0} {1}", "A")]
    [InlineData("block\nA\nclass {0} {1}", "A")]
    [InlineData("usecase-beta\nA\nclass {0} {1}", "A")]
    public void ClassAssignmentsAreBounded(string format, string id)
    {
        // The same class many times is one class
        var duplicates = string.Format(CultureInfo.InvariantCulture, format, string.Join(',', Enumerable.Repeat(id, 4_000)), string.Join(',', Enumerable.Repeat("c", 4_000)));
        var svg = ((Diagram)MermaidDocument.Parse(duplicates).Content).ToSvg();
        Assert.HasCountLessThan(100_000, svg);

        // Many different elements and classes are an error at the statement
        var ids = string.Join(',', Enumerable.Range(0, 1_500).Select(i => id + i.ToString(CultureInfo.InvariantCulture)));
        var classes = string.Join(',', Enumerable.Range(0, 1_500).Select(i => "c" + i.ToString(CultureInfo.InvariantCulture)));
        var declarations = format.StartsWith("flowchart", StringComparison.Ordinal) ? "" : string.Concat(Enumerable.Range(0, 1_500).Select(i => string.Create(CultureInfo.InvariantCulture, $"{(format.StartsWith("requirement", StringComparison.Ordinal) ? "requirement " : "")}{id}{i}{(format.StartsWith("requirement", StringComparison.Ordinal) ? " {\n}" : "")}\n")));
        var statement = "class " + ids + " " + classes;
        var text = format[..(format.IndexOf('\n', StringComparison.Ordinal) + 1)] + declarations + statement;
        Assert.False(MermaidDocument.TryParse(text, new MermaidParseOptions { MaxTextSize = 1_000_000 }, out _, out var error));
        Assert.Contains("classes", error.Message, StringComparison.Ordinal);
        Assert.Equal(text.Count(c => c == '\n') + 1, error.Line);
    }

    [Fact]
    public void FewClassAssignmentsAreKeptInOrder()
    {
        var flowchart = (FlowchartDiagram)MermaidDocument.Parse("flowchart TD\nclass A,B b,a,b\nclass A c,a").Content;
        Assert.Equal(["b", "a", "c"], flowchart.Nodes[0].CssClasses);
        Assert.Equal(["b", "a"], flowchart.Nodes[1].CssClasses);
    }

    [Theory]
    [InlineData("flowchart LR\nA")]
    [InlineData("stateDiagram-v2\nA")]
    [InlineData("classDiagram\nclass A")]
    [InlineData("erDiagram\nA")]
    [InlineData("requirementDiagram\nrequirement A {\n}")]
    [InlineData("sequenceDiagram\nA->>B: x")]
    [InlineData("C4Context\nPerson(a, \"A\")")]
    [InlineData("architecture-beta\nservice a(cloud)[A]")]
    [InlineData("block\nA")]
    [InlineData("gantt\nA : 2024-01-01, 1d")]
    [InlineData("gitGraph\ncommit")]
    [InlineData("timeline\nA : b")]
    [InlineData("journey\nA: 5: Me")]
    [InlineData("usecase-beta\nA")]
    [InlineData("quadrantChart\nA: [0.5, 0.5]")]
    [InlineData("xychart\nline [1, 2]")]
    [InlineData("pie\n\"A\" : 1")]
    [InlineData("radar-beta\naxis a\ncurve c{1}")]
    [InlineData("packet\n0-7: \"A\"")]
    [InlineData("treemap\n\"A\": 1")]
    [InlineData("wardley-beta\ncomponent A [0.5, 0.5]")]
    [InlineData("treeView-beta\n\"A\"")]
    [InlineData("cynefin-beta\nclear\n  \"A\"")]
    [InlineData("railroad-beta\na = terminal(\"b\") ;")]
    public void AccessibilityTextsHaveEntityCodes(string diagram)
    {
        var index = diagram.IndexOf('\n', StringComparison.Ordinal);
        var text = diagram[..index] + "\naccTitle: acc #35;2 #quot;x#quot;\naccDescr: 100%% #35;3" + diagram[index..];
        var content = MermaidDocument.Parse(text).Content;
        Assert.Equal("acc #2 \"x\"", content.CreateScene().Title);
        Assert.Equal("100%% #3", content.CreateScene().Description);

        var written = MermaidWriter.Write(content);
        content = MermaidDocument.Parse(written).Content;
        Assert.Equal(("acc #2 \"x\"", "100%% #3"), (content.CreateScene().Title, content.CreateScene().Description));
    }

    [Theory]
    [InlineData("\uFEFFflowchart TD\nA")]
    [InlineData("  ---\n  title: T\n  config:\n    theme: dark\n  ---\n  flowchart TD\n  A")]
    [InlineData("---\nonly a text\n---\nflowchart TD\nA")]
    [InlineData("---\n- a\n- b\n---\nflowchart TD\nA")]
    public void ByteOrderMarkAndFrontMatterForms(string text)
    {
        var diagram = (FlowchartDiagram)MermaidDocument.Parse(text).Content;
        Assert.Equal("A", Assert.Single(diagram.Nodes).Id);
        Assert.Equal(text.Contains("title", StringComparison.Ordinal) ? "T" : null, diagram.Title);
        Assert.Same(text.Contains("dark", StringComparison.Ordinal) ? DiagramTheme.Dark : DiagramTheme.Default, diagram.Theme);
    }

    [Theory]
    [InlineData("!foo")]
    [InlineData("!foo\nA")]
    [InlineData("\uFEFF")]
    public void TextWithoutDiagramType(string text)
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.DoesNotContain("ishikawa", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TextStartingWithAnEmojiHasAValidMessage()
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse("\U0001F600 A"));
        Assert.Contains("'\U0001F600'", exception.Message, StringComparison.Ordinal);
        exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse("\uD83D A"));
        Assert.Contains("'\uFFFD'", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("stateDiagram-v2\nstate A { %% comment\nB\n}")]
    [InlineData("stateDiagram-v2\nstate A {%% comment\nB\n}")]
    [InlineData("stateDiagram-v2\nstate A { # comment\nB\n}")]
    [InlineData("classDiagram\nnamespace A { %% comment\nclass B\n}")]
    [InlineData("classDiagram\nnamespace A {%% comment\nclass B\n}")]
    public void CommentAfterAnOpeningBrace(string text)
    {
        var svg = ((Diagram)MermaidDocument.Parse(text).Content).ToSvg();
        Assert.Contains(">B<", svg, StringComparison.Ordinal);
        Assert.DoesNotContain("comment", svg, StringComparison.Ordinal);
    }

    [Fact]
    public void AliasesOfTheYamlBlocksShareTheirLimit()
    {
        // Each block expands to about 65,000 nodes
        const string Block = "a: &a [1,1,1,1,1,1,1,1], b: &b [*a,*a,*a,*a,*a,*a,*a,*a], c: &c [*b,*b,*b,*b,*b,*b,*b,*b], d: &d [*c,*c,*c,*c,*c,*c,*c,*c], e: [*d,*d,*d,*d,*d,*d,*d,*d]";
        var metadata = "flowchart TD\n" + string.Join('\n', Enumerable.Range(0, 200).Select(i => string.Create(CultureInfo.InvariantCulture, $"A{i}@{{ {Block} }}")));
        Assert.False(MermaidDocument.TryParse(metadata, options: null, out _, out var error));
        Assert.True(error.Line is > 1 and < 10, $"The error is at the line {error.Line}");

        var directives = string.Concat(Enumerable.Repeat("%%{init: { " + Block + " }}%%\n", 100)) + "flowchart TD\nA";
        Assert.False(MermaidDocument.TryParse(directives, options: null, out _, out _));
    }

    [Theory]
    [InlineData("fill:none,stroke:none", 0)]
    [InlineData("stroke-dasharray:9\\,5", 0)]
    [InlineData("fill:notacolor", 1)]
    [InlineData("stroke:notacolor", 1)]
    [InlineData("font-size:12pt", 1)]
    public void UnsupportedStyleValuesAreReported(string style, int warnings)
    {
        var document = MermaidDocument.Parse("flowchart TD\nA\nstyle A " + style);
        Assert.HasCount(warnings, document.Warnings);
        var written = MermaidWriter.Write(document.Content);
        var expected = ((FlowchartDiagram)document.Content).Nodes[0].Style;
        var actual = ((FlowchartDiagram)MermaidDocument.Parse(written).Content).Nodes[0].Style;
        Assert.Equal((expected?.Fill, expected?.Stroke), (actual?.Fill, actual?.Stroke));
        Assert.Equal(expected?.StrokeDashArray, actual?.StrokeDashArray);
        if (style.Contains("none", StringComparison.Ordinal))
        {
            Assert.Equal((SceneColor.Transparent, SceneColor.Transparent), (actual?.Fill, actual?.Stroke));
        }

        if (style.Contains("dash", StringComparison.Ordinal))
        {
            Assert.Equal([9.0, 5.0], actual!.StrokeDashArray);
        }
    }

    [Fact]
    public void LongStyleIsRead()
    {
        // The parts were joined one by one, which allocated 76 GB
        var text = "flowchart TD\nA\nstyle A fill:" + string.Join(',', Enumerable.Repeat("a", 200_000)) + ",stroke:red";
        var document = MermaidDocument.Parse(text, new MermaidParseOptions { MaxTextSize = 1_000_000 });
        Assert.Equal((SceneColor)"#ff0000", ((FlowchartDiagram)document.Content).Nodes[0].Style?.Stroke);
    }

    [Theory]
    [InlineData("opacity")]
    [InlineData("stroke-dasharray")]
    public void InvalidNumbersOfStylesAreNotWritten(string property)
    {
        var diagram = new FlowchartDiagram();
        diagram.AddNode("a").Style = property switch
        {
            "opacity" => new DiagramStyle { Opacity = 5 },
            _ => new DiagramStyle { StrokeDashArray = [1, double.NaN] },
        };
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Fact]
    public void TextCannotInjectADirective()
    {
        const string Text = "%%{init: {\"theme\":\"dark\"}}%%";
        var diagram = new FlowchartDiagram { AccessibleTitle = Text, Description = "a\n" + Text, Title = Text };
        diagram.AddNode("n1", Text);
        var written = MermaidWriter.Write(diagram);
        var result = (FlowchartDiagram)MermaidDocument.Parse(written).Content;
        Assert.Same(DiagramTheme.Default, result.Theme);
        Assert.Equal((Text, "a\n" + Text, Text, Text), (result.AccessibleTitle, result.Description, result.Title, result.Nodes[0].Label?.Text));
    }

    [Theory]
    [InlineData("flowchart node")]
    [InlineData("flowchart subgraph")]
    [InlineData("class")]
    [InlineData("class namespace")]
    [InlineData("state")]
    [InlineData("composite state")]
    [InlineData("entity")]
    [InlineData("entity subgraph")]
    [InlineData("actor")]
    [InlineData("use case")]
    [InlineData("use case boundary")]
    [InlineData("use case table")]
    [InlineData("block")]
    [InlineData("participant")]
    [InlineData("kanban column")]
    [InlineData("kanban card")]
    [InlineData("venn set")]
    [InlineData("venn text")]
    public void EmptyLabelsAreWrittenOrRejected(string name)
    {
        // An empty label shows nothing, and no label shows the identifier: writing one as the other changes the drawing
        var diagram = CreateDiagramWithEmptyLabel(name);
        string written;
        try
        {
            written = MermaidWriter.Write(diagram);
        }
        catch (ArgumentException)
        {
            return;
        }

        Assert.Equal(diagram.ToSvg(), ((Diagram)MermaidDocument.Parse(written).Content).ToSvg());
    }

    /// <summary>A diagram of each type with a padding, except the charts and Cynefin, which reads <c>padding</c>.</summary>
    public static TheoryData<string> DiagramsWithPadding { get; } =
    [
        "flowchart LR\nA",
        "stateDiagram-v2\nA",
        "classDiagram\nclass A",
        "erDiagram\nA",
        "requirementDiagram\nrequirement A {\n}",
        "sequenceDiagram\nA->>B: x",
        "C4Context\nPerson(a, \"A\")",
        "architecture-beta\nservice a(cloud)[A]",
        "block\nA",
        "gantt\nA : 2024-01-01, 1d",
        "gitGraph\ncommit",
        "timeline\nA : b",
        "journey\nsection S\nA: 5: Me",
        "usecase-beta\nactor A",
        "packet\n0-7: \"A\"",
        "wardley-beta\ncomponent A [0.5, 0.5]",
        "treeView-beta\n\"A\"",
        "cynefin-beta\nclear\n  \"A\"",
        "railroad-beta\na = terminal(\"b\") ;",
        "kanban\n  A",
        "mindmap\n  A",
        "ishikawa-beta\n  A",
        "eventmodeling\ntf 01 ui A",
        "venn-beta\nset A",
    ];

    [Theory]
    [MemberData(nameof(DiagramsWithPadding))]
    public void PaddingReadsBackOrIsNotWritten(string text)
    {
        var diagram = (Diagram)MermaidDocument.Parse(text).Content;
        diagram.Padding = 1000;
        var written = MermaidDocument.Parse(MermaidWriter.Write(diagram));
        Assert.Empty(written.Warnings);
        Assert.Equal(1000, ((Diagram)written.Content).Padding);

        // The parser ignores a larger padding, so a text cannot ask for a huge drawing
        diagram.Padding = 1001;
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("1000", 0)]
    [InlineData("1001", 1)]
    [InlineData("-1", 1)]
    public void PaddingOutOfRangeIsReported(string padding, int warnings)
    {
        var document = MermaidDocument.Parse("---\nconfig:\n  packet:\n    diagramPadding: " + padding + "\n---\npacket\n0-7: \"A\"");
        Assert.Equal(warnings is 0 ? 1000 : 8, ((Diagram)document.Content).Padding);
        Assert.Equal(warnings is 0 ? [] : ["The configuration 'packet.diagramPadding' must be between 0 and 1000: it is ignored."], document.Warnings.Select(warning => warning.Message));
    }

    [Theory]
    [InlineData("flowchart node spacing", 10_000)]
    [InlineData("flowchart rank spacing", 10_000)]
    [InlineData("flowchart wrapping width", 100_000)]
    [InlineData("entity node spacing", 10_000)]
    [InlineData("entity rank spacing", 10_000)]
    [InlineData("use case node spacing", 10_000)]
    [InlineData("use case rank spacing", 10_000)]
    [InlineData("venn width", 100_000)]
    [InlineData("venn height", 100_000)]
    public void SettingReadsBackOrIsNotWritten(string name, double maximum)
    {
        Assert.Equal(maximum, GetSetting(name, MermaidDocument.Parse(MermaidWriter.Write(CreateDiagramWithSetting(name, maximum))).Content));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(CreateDiagramWithSetting(name, maximum + 1)));
    }

    [Fact]
    public void SettingTooSmallIsNotWritten()
    {
        // The spacings of these diagrams accept any number, and a Venn diagram any positive size
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(CreateDiagramWithSetting("entity node spacing", -1)));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(CreateDiagramWithSetting("use case rank spacing", double.NaN)));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(CreateDiagramWithSetting("venn width", 0.5)));
    }

    private static Diagram CreateDiagramWithSetting(string name, double value)
    {
        Diagram diagram = name.Split(' ')[0] switch
        {
            "flowchart" => new FlowchartDiagram(),
            "entity" => new ErDiagram(),
            "use" => new UseCaseDiagram(),
            _ => new VennDiagram(),
        };
        switch (diagram)
        {
            case FlowchartDiagram flowchart when name.EndsWith("node spacing", StringComparison.Ordinal):
                flowchart.NodeSpacing = value;
                break;
            case FlowchartDiagram flowchart when name.EndsWith("rank spacing", StringComparison.Ordinal):
                flowchart.RankSpacing = value;
                break;
            case FlowchartDiagram flowchart:
                flowchart.WrappingWidth = value;
                break;
            case ErDiagram entities when name.EndsWith("node spacing", StringComparison.Ordinal):
                entities.NodeSpacing = value;
                break;
            case ErDiagram entities:
                entities.RankSpacing = value;
                break;
            case UseCaseDiagram useCases when name.EndsWith("node spacing", StringComparison.Ordinal):
                useCases.NodeSpacing = value;
                break;
            case UseCaseDiagram useCases:
                useCases.RankSpacing = value;
                break;
            case VennDiagram venn when name.EndsWith("width", StringComparison.Ordinal):
                venn.Width = value;
                break;
            case VennDiagram venn:
                venn.Height = value;
                break;
        }

        return diagram;
    }

    private static double? GetSetting(string name, ISceneSource content) => content switch
    {
        FlowchartDiagram flowchart => name.EndsWith("node spacing", StringComparison.Ordinal) ? flowchart.NodeSpacing : name.EndsWith("rank spacing", StringComparison.Ordinal) ? flowchart.RankSpacing : flowchart.WrappingWidth,
        ErDiagram entities => name.EndsWith("node spacing", StringComparison.Ordinal) ? entities.NodeSpacing : entities.RankSpacing,
        UseCaseDiagram useCases => name.EndsWith("node spacing", StringComparison.Ordinal) ? useCases.NodeSpacing : useCases.RankSpacing,
        VennDiagram venn => name.EndsWith("width", StringComparison.Ordinal) ? venn.Width : venn.Height,
        _ => null,
    };

    private static Diagram CreateDiagramWithEmptyLabel(string name)
    {
        var flowchart = new FlowchartDiagram();
        var classes = new ClassDiagram();
        var states = new StateDiagram();
        var entities = new ErDiagram();
        var useCases = new UseCaseDiagram();
        var blocks = new BlockDiagram();
        var sequence = new SequenceDiagram();
        var kanban = new KanbanDiagram();
        var venn = new VennDiagram();
        switch (name)
        {
            case "flowchart node":
                flowchart.AddNode("a", string.Empty);
                return flowchart;
            case "flowchart subgraph":
                flowchart.AddSubgraph("s", string.Empty).Nodes.Add(new FlowchartNode("a"));
                return flowchart;
            case "class":
                classes.AddClass("a", string.Empty);
                return classes;
            case "class namespace":
                classes.AddNamespace("n", string.Empty).Classes.Add(new ClassDiagramClass("a"));
                return classes;
            case "state":
                states.AddState("a", string.Empty);
                return states;
            case "composite state":
                var region = new StateDiagramRegion();
                region.States.Add(new StateDiagramState("b"));
                states.AddState("a", string.Empty).Regions.Add(region);
                return states;
            case "entity":
                entities.AddEntity("a", string.Empty);
                return entities;
            case "entity subgraph":
                entities.AddSubgraph("s", string.Empty).Entities.Add(new ErEntity("a"));
                return entities;
            case "actor":
                useCases.AddActor("a", string.Empty);
                return useCases;
            case "use case":
                useCases.AddUseCase("a", string.Empty);
                return useCases;
            case "use case boundary":
                useCases.AddBoundary("s", string.Empty).Elements.Add(new UseCase("a"));
                return useCases;
            case "use case table":
                useCases.AddTable("t", "{ \"a\": 1 }").Label = string.Empty;
                return useCases;
            case "block":
                blocks.AddBlock("a", string.Empty);
                return blocks;
            case "participant":
                sequence.AddParticipant("a", string.Empty);
                return sequence;
            case "kanban column":
                kanban.AddColumn("a", string.Empty);
                return kanban;
            case "kanban card":
                kanban.AddColumn("a").AddCard("b", string.Empty);
                return kanban;
            case "venn set":
                venn.AddSet("a", string.Empty);
                return venn;
            case "venn text":
                venn.AddSet("a");
                venn.AddText(["a"], "b", string.Empty);
                return venn;
            default:
                throw new ArgumentOutOfRangeException(nameof(name));
        }
    }
}
