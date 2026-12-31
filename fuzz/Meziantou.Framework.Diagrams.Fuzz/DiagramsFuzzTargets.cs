using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.Diagrams.Layout;
using Meziantou.Framework.Diagrams.Rendering;
using Meziantou.Framework.Diagrams.Tests;
using Meziantou.Framework.Mermaid;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Diagrams.Fuzz;

/// <summary>
/// Reading a Mermaid text only throws a <see cref="MermaidParseException"/>, at a position inside the text, and agrees with
/// TryParse. A diagram that reads writes back as a text that reads to the same diagram (the second writing is the same
/// as the first). Drawing a diagram gives finite coordinates and a well-formed, deterministic SVG, which shows all the
/// elements: nothing is outside of the view box, and no arrowhead is hidden by a node. The layered layout keeps the nodes
/// apart, inside their clusters, at finite positions. A text of a model is written as Mermaid that reads to the same
/// drawing, or is rejected with an <see cref="ArgumentException"/>: it cannot change the configuration of the diagram. The end of a Gantt task is the one that a search day by day finds.
/// The ticks of a Gantt chart are all the multiples of their interval inside the axis. Only the Gantt tasks in a cycle of references ignore them.
/// </summary>
public static partial class DiagramsFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "flowchart", "graph", "TD", "TB", "BT", "LR", "RL", "subgraph", "end", "direction", "classDef", "class", "style", "linkStyle", "default", "interpolate",
        "click", "href", "call", "accTitle:", "accDescr:", "accDescr {", "---", "title:", "config:", "theme:", "themeVariables:", "%%", "%%{init: ", "}%%",
        "-->", "---", "-.->", "-.-", "==>", "===", "~~~", "--o", "--x", "<-->", "o--o", "x--x", "-- ", " -->", "-. ", " .->", "== ", " ==>", "|", "&", ";", "\n",
        "[", "]", "(", ")", "[[", "]]", "[(", ")]", "((", "))", "(((", ")))", "([", "])", "{", "}", "{{", "}}", "[/", "/]", "[\\", "\\]", ">", ":::", "@{", "e1@",
        "shape:", "label:", "rect", "cyl", "diam", "\"", "`", "**", "_", "<br>", "#quot;", "#35;", "&amp;", "fill:", "stroke:", "stroke-width:", "color:",
        "#f96", "rgb(1,2,3)", "hsl(0, 0%, 50%)", "curve:", "basis", "linear", "A", "B", "id", "é", "\U0001F600", "\uD800",
        "erDiagram", "||", "|o", "o|", "}o", "o{", "}|", "|{", "--", "..", ".-", "-.", "u--", "one or more", "zero or many", "only one", "many(0)", "1+", "0+",
        " to ", "optionally to", " : ", "PK", "FK", "UK", "PK, FK", "string", "List~int~", "`a b`", "\"comment\"", "[\"alias\"]",
        "requirementDiagram", "requirement", "functionalRequirement", "designConstraint", "element", "text:", "risk:", "verifymethod:", "type:", "docref:",
        "high", "test", " - satisfies -> ", " <- copies - ", "contains", "traces",
        "usecase-beta", "actor", "systemBoundary", "note for", "json", "@{ type: package }", "@{ type: hollow }", "@{ business: true }", "<<Core>>",
        "..> : include", "..> : extend", "--|>", "<--", "o--", "x--", "---->", "e1@--", "\"`**md**`\"", "{ \"a\": [1, {\"b\": null}] }",
        "C4Context", "C4Container", "C4Deployment", "C4Dynamic", "Person(", "System_Ext(", "ContainerDb(", "ComponentQueue_Ext(", "Boundary(", "System_Boundary(",
        "Deployment_Node(", "Node_R(", "Rel(", "BiRel(", "Rel_Back(", "RelIndex(", "UpdateElementStyle(", "UpdateRelStyle(", "UpdateLayoutConfig(", "$descr=\"", "$bgColor=\"",
        "$offsetX=\"", "$c4ShapeInRow=\"", ", ", ")", ") {",
        "block", "block-beta", "block:", "columns 3", "columns auto", "space", "space:2", "<[\"x\"]>(right)", "(x, down)", ":2", "[(\"db\")]", "((\"c\"))", "{{\"h\"}}", "end",
        "architecture-beta", "group", "service", "junction", "align row", "align column", " in ", "(cloud)", "(database)", "[Title]", "{group}", ":L", "R:", " -- ", " <--> ", "-[label]-",
        "railroad-beta", "railroad-ebnf-beta", "railroad-abnf-beta", "railroad-peg-beta", " = ", " ::= ", " <- ", " ;", ";\n", "terminal(\"a\")", "nonterminal(\"b\")",
        "sequence(", "choice(", "optional(", "zeroOrMore(", "oneOrMore(", "special(\"s\")", " | ", " / ", "[ ", " ]", "{ ", " }", "( ", " )", "? text ?", "?", "*", "+",
        " - ", "(* c *)", "/* c */", "; c\n", "# c\n", "2*4", "1*", "*1", "3", "%x30-39", "%d65.66", "&", "!", ".", "'a'", "\"\\n\"", "title \"t\"",
        "sequenceDiagram", "participant", "actor", " as ", "@{ \"type\": \"database\" }", "create participant", "destroy", "box", "->>", "-->>", "<<->>", "-x",
        "--)", "-|\\", "--|/", "-\\\\", "-//", "/|-", "\\\\--", "+", "()", "activate", "deactivate", "Note left of", "Note right of", "Note over", "A,B",
        "loop", "alt", "else", "opt", "par", "and", "par_over", "critical", "option", "break", "rect rgb(0, 255, 0)", "autonumber", "autonumber 10 5", "off",
        "#59;", "#35;", "wrap:", "link A: x @ https://e.com", "title x",
        "gitGraph", "gitGraph TB:", "gitGraph BT:", "commit", "commit id: \"a\"", " tag: \"v1\"", " msg: \"m\"", " type: HIGHLIGHT", " type: REVERSE", "branch develop", " order: 2", "checkout main", "switch develop", "merge develop", "cherry-pick id: \"a\"", " parent: \"b\"",
        "kanban", "\n  ", "\n    ", "[Text]", "(Text)", "((Text))", "{{Text}}", "@{ ticket: T-1 }", "@{ assigned: 'x' }", "@{ priority: 'Very High' }", ":::cls", "::icon(x)", "\"`**md**`\"", "ticketBaseUrl: 'https://x/#TICKET#'",
        "packet", "packet-beta", "0-15: \"Port\"", "16: \"F\"", "+8: \"Flags\"", "bitsPerRow: 8", "showBits: false", "bitOrder: descending",
        "gantt", "dateFormat ", "axisFormat ", "tickInterval ", "1week", "2day", "12month", "weekday monday", "weekend friday", "excludes ", "weekends", "includes ",
        "inclusiveEndDates", "topAxis", "todayMarker ", "off", "section ", "title ", "accDescription ", "displayMode: compact", "YYYY-MM-DD", "DD/MM/YYYY", "HH:mm",
        "X", "x", "[at] ", "Do", "dddd", "MMMM", "hh:mm A", "2024-01-01", "2024-02-29T10:30:00.000", "17:49", ":", "done, ", "active, ", "crit, ", "milestone, ",
        "vert, ", "after ", "until ", "3d", "1.5h", "2w", "1M", "1y", "250ms", "10s", "30m", "0d", "%b %d", "%Y-%m-%d", "%H:%M", "%-d", "click a href \"https://a\"",
        "timeline", "timeline LR", "timeline TD", "# comment", "disableMulticolor: true",
        "journey", "section ", "title ", ": 5: ", ": 1: Me, Cat", "# ", ";",
        "eventmodeling", "tf 01 ", "rf 02 ", "timeframe ", "resetframe ", "ui ", "cmd ", "evt ", "rmo ", "pcr ", "processor ", "readmodel ", " ->> 01", "[[D]]",
        "`json`", "{ a: 1 }", "data D {\n", "\n}\n", "entity ", "note 01 {\n", "gwt 01 given evt A when cmd B then evt C", "// ", "/* */", "Ns.Name",
        "ishikawa-beta", "ishikawa", "ISHIKAWA", "\n    ", "\n        ", "\n            ", "\n\t", "<br>", "<br/>", "<br />", "\n%% c\n", "diagramPadding: 8",
        "mindmap", "\n\t", "id[Text]", "id(Text)", "id((Text))", "id))Text((", "id)Text(", "id{{Text}}", "id(-Text-)", "::icon(fa fa-book)", ":::a b", "colorBy: depth", "padding: 5", "maxNodeWidth: 50",
        "treeView-beta", "├── ", "└── ", "│   ", "┣━━ ", "┗━━ ", "┃   ", "\t", "src/", "\"a b\"", "'a b'", " :::highlight", " icon(logos:react)", " icon()", " icon(none)", " ## ",
        "showIcons: true", "defaultIconPack: x", "filenameIcons:\n      a: b", "extensionIcons:\n      .ts: c", "rowIndent: 80", "paddingX: 2", "lineThickness: 3", "labelFontSize: '20px'", "highlightBg: red",
        "pie", "pie showData", "\"Dogs\" : 386", "'a' : 0.5", " : -1", "textPosition: 0.5", "donutHole: 0.2", "legendPosition: left", "highlightSlice: Dogs", "pie12: \"#f00\"", "pieOpacity: 0.5",
        "radar-beta", "radar-beta:", "axis ", "curve ", "a[\"A\"]", "{1, 2, 3}", "{ a: 1, b: 2 }", "showLegend false", "ticks 3", "max 10", "min 1", "graticule polygon", "graticule circle",
        "axisScaleFactor: 0.5", "curveTension: 0.1", "radar:\n      curveOpacity: 0",
        "wardley-beta", "size [1100, 800]", "evolution ", " -> ", "@0.25", " / ", "anchor ", "component ", " [0.5, 0.5]", " [0.25]", " [50.0, 101.0]", " label [-60, 10]", " (build)",
        " (buy)", " (outsource)", " (market)", " (inertia)", " inertia", "evolve ", " 0.75", "pipeline ", " {\n", "\n}", "note \"n\"", "annotations [0.1, 0.9]", "annotation 1,[1, 0] \"a\"",
        "accelerator ", "deaccelerator ", " +> ", " +< ", " +<> ", " -.-> ", " --> ", " > ", " +'flow'> ", "; label", "#35;", "builder", "notes", "Cup of Tea", "real-time", "_id",
        "padding: 20", "nodeRadius: 4", "showGrid: true", "axisFontSize: 14",
        "xychart", "xychart-beta", "xychart horizontal", "vertical", "x-axis ", "y-axis ", "line ", "bar ", " --> ", "[1, 2.5, -.3]", "[a, \"b c\"]", "45.5", "+.5",
        " \"label\"", "\"`md`\"", "xyChart:", "showDataLabel: true", "showDataLabelOutsideBar: true", "chartOrientation: horizontal", "plotReservedSpacePercent: 30",
        "xAxis:\n      labelRotation: 45", "plotColorPalette: '#000, #00f'", "titleColor: '#f00'", "barName", "TITLE", "a%%b", "#9829;",
        "quadrantChart", "x-axis ", "y-axis ", " --> ", "quadrant-1 ", "quadrant-2 ", "quadrant-3 ", "quadrant-4 ", ": [0.3, 0.6]", ": [1, 0]", ": [0, 0.25]", ":::cls", "classDef cls ",
        "radius: 12", "color: #ff3300", "stroke-color: #10f0f0", "stroke-width: 5px", ", ", "\"`md`\"", "chartWidth: 400", "xAxisPosition: bottom", "yAxisPosition: right", "quadrant1Fill: \"#f00\"",
        "cynefin-beta", "cynefin-beta:", "complex", "complicated", "clear", "chaotic", "confusion", "\n    \"item\"", "'item'", "complex --> clear", " : \"label\"",
        "showDomainDescriptions: false", "boundaryAmplitude: 0", "seed: 42", "cynefin:\n      complexBg: \"#123\"",
        "treemap", "treemap-beta", "\"Section\"", "\"Leaf\": 12", ": 1,000.5", ", 0.5", ": 1_000", ":::class1", "classDef class1 fill:red,color:blue;", "'single'", "valueFormat: '$0,0'", "valueFormat: '.1%'", "nodeWidth: 50", "padding: 4",
        "sankey", "sankey-beta", "A,B,10", "\"a, b\"", "\"\"\"\"", ",", "1e3", "linkColor: source", "linkColor: '#a1a1a1'", "nodeAlignment: center", "labelStyle: outlined", "nodeColors:\n      A: red", "prefix: $", "showValues: false",
        "venn-beta", "set ", "union ", "text ", "style ", "title ", "A,B", "A,B,C", "[\"label\"]", "[label]", "[\" \"]", ":10", ":0", ":2.5", "\n  text ", "\n    text ",
        "[[fork]]", "hide empty description", "scale 350 width", "o--o", "x--o", "x==x", "o-.-o", "#37;", "100%% done", "user@host", "C++", "YYYY-MM-DDTHH:mm:ssZ", "ZZ", "SS", "+02:00", "+0200", "2024/1/5", "2024-01-01 10:00",
        "fill:none", "stroke-dasharray: 9\\,5", "namespace A.B {", "namespace N { class A }", "(-text-)", "commitLabelFontSize: 16px", "\uFEFF", "%%{init: {\"theme\":\"dark\"}}%%",
        "fill:#ff6b6b", "fill-opacity: 0.5", "stroke: rgba(0,0,255,0.5)", "stroke-width: 3", "color:red", "\"%%\"", "style A fill:#f00;", "venn1: '#ff0000'", "vennSetTextColor: blue", "width: 400", "height: 300",
    ];

    private static readonly byte[][] LayoutTokens = FuzzDictionary.Binary("\0", "\u0001", "\u0010", "ÿ");

    private static readonly MermaidParseOptions Options = new() { MaxEdges = 100, MaxNodes = 200, MaxTextSize = 20_000 };

    /// <summary><see cref="MermaidDocument.Parse(string, MermaidParseOptions?)"/> agrees with TryParse, and its errors are inside the text.</summary>
    [FuzzTarget("mermaid-parse")]
    [FuzzSeedSource(nameof(GetMermaidSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ParseTarget(string text)
    {
        var succeeded = MermaidDocument.TryParse(text, Options, out var document, out var tryError);
        MermaidParseError? error = null;
        try
        {
            document = MermaidDocument.Parse(text, Options);
        }
        catch (MermaidParseException exception)
        {
            error = exception.Error;
        }

        FuzzAssert.Equal(succeeded, error is null, $"Parse and TryParse disagree on {FuzzAssert.Format(text)}");
        if (error is { } parseError)
        {
            FuzzAssert.Equal(parseError, tryError, "Parse and TryParse report different errors");
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
            FuzzAssert.True(parseError.Line >= 1 && parseError.Line <= lines.Length, $"The line of the error {parseError} is outside of the text");
            FuzzAssert.True(parseError.Column >= 1 && parseError.Column <= lines[parseError.Line - 1].Length + 1, $"The column of the error {parseError} is outside of its line");
        }
        else
        {
            FuzzAssert.True(document is not null, "Parse returned no document");
        }
    }

    /// <summary>A diagram that reads writes back as a text that reads, and writing it again gives the same text.</summary>
    [FuzzTarget("mermaid-round-trip")]
    [FuzzSeedSource(nameof(GetMermaidSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RoundTripTarget(string text)
    {
        if (!MermaidDocument.TryParse(text, Options, out var document, out _))
            return;

        // The written text can be longer than the limit of the input: a Gantt diagram repeats its date format in each date
        var written = MermaidWriter.Write(document.Content);
        var options = new MermaidParseOptions { MaxEdges = Options.MaxEdges, MaxNodes = Options.MaxNodes, MaxTextSize = Math.Max(Options.MaxTextSize, written.Length) };
        if (!MermaidDocument.TryParse(written, options, out var reparsed, out var error))
        {
            FuzzAssert.Fail($"The text written from {FuzzAssert.Format(text)} does not read back: {error}\n{written}");
            return;
        }

        var again = MermaidWriter.Write(reparsed.Content);
        FuzzAssert.Equal(written, again, $"Writing the diagram of {FuzzAssert.Format(text)} twice gives different texts");
    }

    /// <summary>
    /// The input is a text of the models, on each member that takes a text: the writer throws an <see cref="ArgumentException"/>,
    /// or writes a text that reads to the same drawing, in the same theme.
    /// </summary>
    [FuzzTarget("mermaid-write-text")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WriteTextTarget(string text)
    {
        if (text.Length > 200)
            return;

        // YAML cannot hold a lone surrogate: the writer replaces it
        text = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));

        // Mermaid trims the texts and their lines
        text = string.Join('\n', text.Split('\n').Select(line => line.Trim())).Trim();
        foreach (var (name, create) in TextModels)
        {
            ISceneSource content;
            string written;
            try
            {
                content = create(text);
                written = MermaidWriter.Write(content);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (!MermaidDocument.TryParse(written, options: null, out var reparsed, out var error))
            {
                FuzzAssert.Fail($"{name}: the text {FuzzAssert.Format(text)} does not read back: {error}\n{written}");
                return;
            }

            FuzzAssert.True(ReferenceEquals(((Diagram)content).Theme, ((Diagram)reparsed.Content).Theme), $"{name}: the text {FuzzAssert.Format(text)} changes the theme\n{written}");
            FuzzAssert.Equal(((Diagram)content).ToSvg(), ((Diagram)reparsed.Content).ToSvg(), $"{name}: the text {FuzzAssert.Format(text)} is not the same after the round trip\n{written}");
        }
    }

    private static readonly (string Name, Func<string, ISceneSource> Create)[] TextModels =
    [
        ("flowchart", text =>
        {
            var diagram = new FlowchartDiagram();
            var node = diagram.AddNode("a", text);
            node.Tooltip = text;
            diagram.AddEdge(node, diagram.AddNode("b"), text);
            diagram.AddSubgraph("s", text).Nodes.Add(new FlowchartNode("c"));
            return diagram;
        }),
        ("title", text => AddNode(new FlowchartDiagram { Title = text })),
        ("accessible title", text => AddNode(new FlowchartDiagram { AccessibleTitle = text.Trim() })),

        // Mermaid trims the lines of the description
        ("description", text => AddNode(new FlowchartDiagram { Description = string.Join('\n', text.Split('\n').Select(line => line.Trim())).Trim() })),
        ("link", text =>
        {
            var diagram = new FlowchartDiagram();
            diagram.AddNode("a").Link = ("https://example.com/" + text).Trim();
            return diagram;
        }),
        ("class", text =>
        {
            var diagram = new ClassDiagram();
            var a = diagram.AddClass("a", text);
            diagram.AddRelation(a, diagram.AddClass("b"), label: text);
            diagram.AddNote(text, a);
            return diagram;
        }),
        ("class member", text =>
        {
            var diagram = new ClassDiagram();
            diagram.AddClass("a").AddMember(text);
            return diagram;
        }),
        ("generic type", text =>
        {
            var diagram = new ClassDiagram();
            diagram.AddClass("a").GenericType = text;
            return diagram;
        }),
        ("state", text =>
        {
            var diagram = new StateDiagram();
            var a = diagram.AddState("a", text);
            diagram.AddTransition(a, diagram.AddState("b"), text);
            diagram.AddNote(a, text);
            return diagram;
        }),
        ("entity", text =>
        {
            var diagram = new ErDiagram();
            var a = diagram.AddEntity("a", text);
            a.AddAttribute("string", "name", comment: text);
            diagram.AddRelationship(a, diagram.AddEntity("b"), ErCardinality.ExactlyOne, ErCardinality.ZeroOrMore, text);
            return diagram;
        }),
        ("entity name", text =>
        {
            var diagram = new ErDiagram();
            diagram.AddEntity(text);
            return diagram;
        }),
        ("attribute", text =>
        {
            var diagram = new ErDiagram();
            diagram.AddEntity("a").AddAttribute(text, text);
            return diagram;
        }),
        ("requirement", text =>
        {
            var diagram = new RequirementDiagram();
            var requirement = diagram.AddRequirement(text);
            requirement.RequirementId = text;
            requirement.Text = text;
            return diagram;
        }),
        ("use case", text =>
        {
            var diagram = new UseCaseDiagram();
            var a = diagram.AddActor("a", text);
            diagram.AddRelationship(a, diagram.AddUseCase("b", text), label: text);
            diagram.AddNote(a, text);
            return diagram;
        }),
        ("stereotype", text =>
        {
            var diagram = new UseCaseDiagram();
            diagram.AddUseCase("b").Stereotype = text;
            return diagram;
        }),
        ("C4", text =>
        {
            var diagram = new C4Diagram();
            diagram.AddRelationship(diagram.AddElement("a", C4ElementKind.Person, text, text), diagram.AddElement("b", C4ElementKind.System, "B"), text, text);
            return diagram;
        }),
        ("C4 title", text =>
        {
            var diagram = new C4Diagram { Title = text };
            diagram.AddElement("a", C4ElementKind.Person, "A");
            return diagram;
        }),
        ("block", text =>
        {
            var diagram = new BlockDiagram();
            diagram.AddEdge(diagram.AddBlock("a", text), diagram.AddBlock("b"), text);
            return diagram;
        }),
        ("architecture", text =>
        {
            var diagram = new ArchitectureDiagram();
            var a = diagram.AddService("a", text);
            diagram.AddEdge(a, ArchitectureSide.Right, diagram.AddService("b", "B"), ArchitectureSide.Left).Label = text;
            diagram.AddGroup("g", text).Nodes.Add(new ArchitectureService("c") { Title = "C", IconText = text });
            return diagram;
        }),
        ("sequence", text =>
        {
            var diagram = new SequenceDiagram();
            var a = diagram.AddParticipant("a", text);
            diagram.AddMessage(a, a, text);
            diagram.AddNote(text, SequenceNotePosition.Over, a);
            diagram.AddBlock(SequenceBlockKind.Loop, text);
            return diagram;
        }),
        ("participant", text =>
        {
            var diagram = new SequenceDiagram();
            var a = diagram.AddParticipant(text);
            diagram.AddMessage(a, diagram.AddParticipant("other"), "x");
            return diagram;
        }),
        ("kanban", text =>
        {
            var diagram = new KanbanDiagram();
            var card = diagram.AddColumn("a", text).AddCard("b", text);
            card.Ticket = text;
            card.Assigned = text;
            return diagram;
        }),
        ("gantt", text =>
        {
            var diagram = new GanttDiagram();
            var task = diagram.AddSection(text).AddTask(text);
            task.Start = new DateTime(2024, 1, 1);
            task.Duration = new GanttDuration(1, GanttTimeUnit.Day);
            return diagram;
        }),
        ("timeline", text =>
        {
            var diagram = new TimelineDiagram();
            diagram.AddSection(text).AddPeriod("a").Events.Add(text);
            return diagram;
        }),
        ("period", text =>
        {
            var diagram = new TimelineDiagram();
            diagram.AddPeriod(text);
            return diagram;
        }),
        ("journey", text =>
        {
            var diagram = new UserJourneyDiagram();
            diagram.AddSection(text).AddTask(text, 3, text);
            return diagram;
        }),
        ("mind map", text => new MindmapDiagram { Root = new MindmapNode(text) }),
    ];

    private static FlowchartDiagram AddNode(FlowchartDiagram diagram)
    {
        diagram.AddNode("a");
        return diagram;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        string[] seeds = ["Text", "%%{init: {\"theme\":\"dark\"}}%%", "%% x", "a%%20b", "a #35; \"b\" #1 'c'", "first\n%% second\nthird", "a;b:c,d", "a]b}c)d|e", "#quot;x~y`z\\", "Bob's", "C++", "user@host", "<<x>>", "2024 : x", "a <br> b", "end"];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return FuzzSeed.FromText("text-" + i.ToString(CultureInfo.InvariantCulture), seeds[i]);
        }
    }

    /// <summary>
    /// Drawing a diagram gives finite coordinates, and a well-formed SVG that is the same each time. All the shapes and the
    /// texts are inside of the view box, the nodes do not hide the arrowheads, and the links do not run a script.
    /// </summary>
    [FuzzTarget("mermaid-render")]
    [FuzzSeedSource(nameof(GetMermaidSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RenderTarget(string text)
    {
        if (!MermaidDocument.TryParse(text, Options, out var document, out _))
            return;

        Scene scene;
        try
        {
            scene = document.Content.CreateScene();
        }
        catch (InvalidOperationException exception) when (IsSizeLimit(exception))
        {
            return;
        }

        FuzzAssert.True(double.IsFinite(scene.Width) && double.IsFinite(scene.Height) && scene.Width > 0 && scene.Height > 0, $"The size of the scene is {scene.Width}x{scene.Height}");
        CheckFinite(scene.Root, "root");
        if (document.Content is Diagram diagram)
        {
            CheckVisible(scene);
            CheckToday(diagram, scene);
        }

        var svg = SvgSceneRenderer.Render(scene);

        // The limits of the parser bound the drawing: a short text does not give a huge file
        FuzzAssert.True(svg.Length < 100_000_000, $"The SVG of a text of {text.Length} characters has {svg.Length} characters");
        FuzzAssert.Equal(svg, SvgSceneRenderer.Render(document.Content.CreateScene()), "Drawing the diagram twice gives different outputs");
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(svg), settings);
            while (reader.Read())
            {
            }
        }
        catch (XmlException exception)
        {
            FuzzAssert.Fail("The SVG is not well-formed: " + exception.Message);
        }
    }

    /// <summary>Indicates whether an exception is the one that <see cref="Diagram.CreateScene"/> documents for a diagram that is too large.</summary>
    private static bool IsSizeLimit(InvalidOperationException exception) =>
        exception.Message.Contains("cannot be drawn", StringComparison.Ordinal) || exception.Message.Contains("too large to lay out", StringComparison.Ordinal);

    private static void CheckVisible(Scene scene)
    {
        var inspector = new SceneInspector(scene);

        // The precision of a coordinate follows its size
        var problem = inspector.FindElementOutsideOfScene(0.01 + (Math.Max(scene.Width, scene.Height) * 1e-9)) ?? inspector.FindHiddenArrowhead();
        if (problem is not null)
        {
            FuzzAssert.Fail(problem);
        }
    }

    /// <summary>The marker of the current date does not change the size of a Gantt chart, whatever the date is.</summary>
    private static void CheckToday(Diagram diagram, Scene scene)
    {
        if (diagram is not GanttDiagram gantt)
            return;

        var dates = gantt.EnumerateTasks().Select(task => task.Start ?? task.End).OfType<DateTime>().Take(2);
        foreach (var today in dates.Append(DateTime.MinValue).Append(DateTime.MaxValue).Append(new DateTime(2024, 5, 17, 13, 45, 0)))
        {
            gantt.Today = today;
            var sceneWithToday = gantt.CreateScene();
            CheckVisible(sceneWithToday);
            FuzzAssert.True(Math.Abs(scene.Width - sceneWithToday.Width) < 50 && Math.Abs(scene.Height - sceneWithToday.Height) < 50, $"The size with today {today:O} is {sceneWithToday.Width}x{sceneWithToday.Height} instead of {scene.Width}x{scene.Height}");
        }

        gantt.Today = null;
    }

    private static void CheckFinite(SceneElement element, string path)
    {
        if (element.Hyperlink is { } link)
        {
            // The browsers ignore these characters in an address
            var address = string.Concat(link.Where(c => c > ' ' && !char.IsControl(c)));
            FuzzAssert.False(address.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || address.StartsWith("vbscript:", StringComparison.OrdinalIgnoreCase), $"The link of {path} runs a script: {FuzzAssert.Format(link)}");
        }

        switch (element)
        {
            case SceneGroup group:
                if (group.Transform is { } transform)
                {
                    Check(transform.E, path, "translate x");
                    Check(transform.F, path, "translate y");
                }

                for (var i = 0; i < group.Children.Count; i++)
                {
                    CheckFinite(group.Children[i], path + "/" + i.ToString(CultureInfo.InvariantCulture));
                }

                break;
            case SceneRectangle rectangle:
                Check(rectangle.X, path, "x");
                Check(rectangle.Y, path, "y");
                Check(rectangle.Width, path, "width");
                Check(rectangle.Height, path, "height");
                break;
            case SceneCircle circle:
                Check(circle.CenterX, path, "cx");
                Check(circle.CenterY, path, "cy");
                Check(circle.Radius, path, "r");
                break;
            case SceneLine line:
                Check(line.X1, path, "x1");
                Check(line.Y1, path, "y1");
                Check(line.X2, path, "x2");
                Check(line.Y2, path, "y2");
                break;
            case ScenePath scenePath:
                foreach (var command in scenePath.Data.Commands)
                {
                    Check(command.X, path, "path x");
                    Check(command.Y, path, "path y");
                    Check(command.X1, path, "path x1");
                    Check(command.Y1, path, "path y1");
                    Check(command.X2, path, "path x2");
                    Check(command.Y2, path, "path y2");
                }

                break;
            case SceneText text:
                Check(text.X, path, "text x");
                Check(text.Y, path, "text y");
                break;
        }

        static void Check(double value, string path, string name) => FuzzAssert.True(double.IsFinite(value), $"The {name} of {path} is {value}");
    }

    /// <summary>
    /// The input is a list of nodes and edges: a byte selects what to add (a node, a cluster, an edge), and the next bytes
    /// give its size, its cluster or its ends. The layout keeps the nodes apart and inside their clusters.
    /// </summary>
    [FuzzTarget("diagrams-layered-layout")]
    [FuzzSeedSource(nameof(GetLayoutSeeds))]
    [FuzzDictionary(nameof(LayoutTokens))]
    internal static void LayoutTarget(ReadOnlySpan<byte> data)
    {
        var graph = new LayoutGraph { Direction = (LayoutDirection)(FuzzReader.ReadByte(ref data) % 4) };
        var nodes = new List<LayoutNode>();
        var clusters = new List<LayoutNode>();
        var count = 0;
        while (!data.IsEmpty && count++ < 120)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var a = FuzzReader.ReadByte(ref data);
            var b = FuzzReader.ReadByte(ref data);
            switch (kind % 4)
            {
                case 0 or 1:
                    var node = graph.AddNode(1 + (a % 120), 1 + (b % 60));
                    if (clusters.Count > 0 && kind % 8 >= 4)
                    {
                        LayoutGraph.SetParent(node, clusters[b % clusters.Count]);
                    }

                    nodes.Add(node);
                    break;
                case 2:
                    if (clusters.Count >= 8)
                        break;

                    var cluster = graph.AddCluster();
                    cluster.TitleSpace = a % 40;
                    cluster.TitleWidth = (kind >> 4) * 16;
                    if (clusters.Count > 0 && kind % 8 >= 4)
                    {
                        LayoutGraph.SetParent(cluster, clusters[b % clusters.Count]);
                    }

                    clusters.Add(cluster);
                    break;
                default:
                    if (nodes.Count is 0)
                        break;

                    var edge = graph.AddEdge(nodes[a % nodes.Count], nodes[b % nodes.Count]);
                    edge.MinLength = 1 + (kind >> 6);
                    if ((kind & 0x20) != 0)
                    {
                        // Many ranks without a node, as the ones of the long edges
                        edge.MinLength *= 200;
                    }

                    if ((kind & 0x10) != 0)
                    {
                        edge.LabelWidth = 1 + (a % 50);
                        edge.LabelHeight = 1 + (b % 20);
                    }

                    break;
            }
        }

        LayeredLayout.Run(graph);
        foreach (var node in graph.Nodes)
        {
            FuzzAssert.True(double.IsFinite(node.X) && double.IsFinite(node.Y) && double.IsFinite(node.Width) && double.IsFinite(node.Height), $"The node {node} is not finite");
        }

        for (var i = 0; i < nodes.Count; i++)
        {
            for (var j = i + 1; j < nodes.Count; j++)
            {
                var first = nodes[i];
                var second = nodes[j];
                var overlapX = Math.Abs(first.X - second.X) < ((first.Width + second.Width) / 2) - 1e-6;
                var overlapY = Math.Abs(first.Y - second.Y) < ((first.Height + second.Height) / 2) - 1e-6;
                FuzzAssert.False(overlapX && overlapY, $"The node {first} overlaps the node {second}");
            }
        }

        foreach (var node in nodes)
        {
            if (node.Parent is not { } parent || parent.Width is 0)
                continue;

            var inside = node.X - (node.Width / 2) >= parent.X - (parent.Width / 2) - 1e-6
                && node.X + (node.Width / 2) <= parent.X + (parent.Width / 2) + 1e-6
                && node.Y - (node.Height / 2) >= parent.Y - (parent.Height / 2) - 1e-6
                && node.Y + (node.Height / 2) <= parent.Y + (parent.Height / 2) + 1e-6;
            FuzzAssert.True(inside, $"The node {node} is outside of its cluster {parent}");
        }

        foreach (var cluster in clusters)
        {
            // An empty cluster has no size
            FuzzAssert.True(cluster.Width is 0 || cluster.Width >= cluster.TitleWidth - 1e-3, $"The cluster {cluster} is narrower than its title of {cluster.TitleWidth}");
        }

        foreach (var edge in graph.Edges)
        {
            foreach (var point in edge.Points)
            {
                FuzzAssert.True(double.IsFinite(point.X) && double.IsFinite(point.Y), "An edge has a point that is not finite");
            }
        }
    }

    /// <summary>
    /// The input selects the excluded and the included days, and the start and the duration of a task: its end is the one of
    /// a search that adds a day for each excluded day.
    /// </summary>
    [FuzzTarget("gantt-excluded-days")]
    [FuzzSeedSource(nameof(GetExcludedDaysSeeds))]
    internal static void ExcludedDaysTarget(ReadOnlySpan<byte> data)
    {
        var diagram = new GanttDiagram();
        var weekDays = FuzzReader.ReadByte(ref data);
        for (var day = 0; day < 7; day++)
        {
            if ((weekDays & (1 << day)) != 0)
            {
                diagram.Excludes.Add(((DayOfWeek)day).ToString());
            }
        }

        if ((weekDays & 0x80) != 0)
        {
            diagram.Excludes.Add("weekends");
        }

        diagram.WeekendStart = (FuzzReader.ReadByte(ref data) & 1) is 0 ? DayOfWeek.Saturday : DayOfWeek.Friday;
        var origin = new DateTime(2024, 1, 1);
        var start = origin.AddMinutes((FuzzReader.ReadByte(ref data) * 1440) + (FuzzReader.ReadByte(ref data) * 5));
        var duration = (FuzzReader.ReadByte(ref data) * 16) + FuzzReader.ReadByte(ref data);
        while (!data.IsEmpty)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var date = origin.AddDays(FuzzReader.ReadByte(ref data) + ((kind >> 2) * 256)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            ((kind & 3) is 0 ? diagram.Includes : diagram.Excludes).Add(date);
        }

        var task = diagram.AddTask("task");
        task.Start = start;
        task.Duration = new GanttDuration(duration, GanttTimeUnit.Hour);

        var end = start.AddHours(duration);
        var expected = end;
        for (var day = start.AddDays(1); day <= expected; day = day.AddDays(1))
        {
            if (IsExcluded(day))
            {
                expected = expected.AddDays(1);
            }

            // All the days are excluded: the task keeps its end
            if (day > start.AddDays(20_000))
            {
                expected = end;
                break;
            }
        }

        var actual = GanttSchedule.Compute(diagram)[0].End;
        FuzzAssert.Equal(expected, actual, $"The task of {duration} hours from {start:O} excludes {string.Join(", ", diagram.Excludes)} and includes {string.Join(", ", diagram.Includes)}");

        // The days of a chart are read in order, as the renderer does: only the listed ones are compared with the texts
        var exclusions = new GanttExclusions(diagram);
        var listedIndex = 0;
        var firstDay = start.Date.AddDays(-20);
        for (var day = firstDay; day < firstDay.AddDays(400); day = day.AddDays(1))
        {
            FuzzAssert.Equal(IsExcluded(day), exclusions.IsExcluded(day, ref listedIndex), $"The day {day:O} of a chart that excludes {string.Join(", ", diagram.Excludes)} and includes {string.Join(", ", diagram.Includes)}");
        }

        bool IsExcluded(DateTime day)
        {
            var date = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (diagram.Includes.Contains(date))
                return false;

            var isWeekend = day.DayOfWeek == diagram.WeekendStart || day.AddDays(-1).DayOfWeek == diagram.WeekendStart;
            return (isWeekend && diagram.Excludes.Contains("weekends")) || diagram.Excludes.Contains(day.DayOfWeek.ToString()) || diagram.Excludes.Contains(date);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExcludedDaysSeeds()
    {
        yield return ("weekends", [0x80, 0, 3, 0, 60, 0]);
        yield return ("weekends-of-friday", [0x80, 1, 3, 100, 60, 0]);
        yield return ("one-day-a-week", [0x7E, 0, 0, 10, 45, 0]);
        yield return ("all-days", [0x7F, 0, 0, 0, 4, 0]);
        yield return ("listed-days", [0, 0, 10, 0, 15, 0, 1, 12, 1, 13, 1, 30, 0, 13]);
        yield return ("all-days-but-listed-ones", [0x7F, 0, 10, 0, 3, 0, 0, 12, 0, 40, 4, 3]);
    }

    /// <summary>
    /// The input selects the tasks of a Gantt chart and their references, with unknown tasks and cycles: a task starts after
    /// the tasks it names, or after the previous one, unless it is in a cycle, where it can start at the start of the chart.
    /// </summary>
    [FuzzTarget("gantt-schedule", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetScheduleSeeds))]
    internal static void ScheduleTarget(ReadOnlySpan<byte> data)
    {
        var diagram = new GanttDiagram();
        var count = 1 + (FuzzReader.ReadByte(ref data) % 16);
        var origin = DateTime.MaxValue;
        for (var i = 0; i < count; i++)
        {
            var task = diagram.AddTask("task");
            task.Id = GetId(i);
            var flags = FuzzReader.ReadByte(ref data);
            task.Duration = new GanttDuration(flags >> 5, GanttTimeUnit.Day);
            if ((flags & 1) != 0)
            {
                task.Start = ReadDate(ref data);
            }

            // The identifier after the last one is not the one of a task
            for (var j = 0; j < ((flags >> 1) & 3); j++)
            {
                task.After.Add(GetId(FuzzReader.ReadByte(ref data) % (count + 1)));
            }

            if ((flags & 8) != 0)
            {
                task.Until.Add(GetId(FuzzReader.ReadByte(ref data) % (count + 1)));
                task.Until.Add(GetId(FuzzReader.ReadByte(ref data) % (count + 1)));
            }

            if ((flags & 16) != 0)
            {
                task.End = ReadDate(ref data);
            }
        }

        if (origin == DateTime.MaxValue)
        {
            origin = new DateTime(1970, 1, 1);
        }

        // The start of a task (2 * index) and its end (2 * index + 1) need other ones
        var needs = new List<int>[2 * count];
        for (var i = 0; i < count; i++)
        {
            var task = diagram.Tasks[i];
            needs[2 * i] = task.Start is not null ? [] : task.After.Count > 0 ? [.. FindTasks(task.After).Select(reference => (2 * reference) + 1)] : i > 0 ? [(2 * i) - 1] : [];
            needs[(2 * i) + 1] = [2 * i, .. task.End is null ? FindTasks(task.Until).Select(reference => 2 * reference) : []];
        }

        var schedule = GanttSchedule.Compute(diagram);
        for (var i = 0; i < count; i++)
        {
            var task = diagram.Tasks[i];
            var start = task.Start ?? needs[2 * i].Select(need => schedule[need / 2].End).DefaultIfEmpty(origin).Max();
            FuzzAssert.True(schedule[i].Start == start || (schedule[i].Start == origin && IsInCycle(2 * i)), $"The task {i} starts at {schedule[i].Start:O} instead of {start:O}: {Describe()}");

            var end = task.End ?? (task.Until.Count > 0 ? FindTasks(task.Until).Select(reference => schedule[reference].Start).DefaultIfEmpty(origin).Min() : schedule[i].Start.AddDays(task.Duration!.Value.Value));
            FuzzAssert.Equal(end, schedule[i].End, $"The end of the task {i}: {Describe()}");
        }

        DateTime ReadDate(ref ReadOnlySpan<byte> data)
        {
            var date = new DateTime(2024, 1, 1).AddDays(FuzzReader.ReadByte(ref data));
            origin = date < origin ? date : origin;
            return date;
        }

        static string GetId(int index) => "t" + index.ToString(CultureInfo.InvariantCulture);

        IEnumerable<int> FindTasks(IList<string> references) => Enumerable.Range(0, count).Where(index => references.Contains(GetId(index)));

        bool IsInCycle(int time)
        {
            var visited = new HashSet<int>();
            var stack = new Stack<int>(needs[time]);
            while (stack.TryPop(out var current))
            {
                if (current == time)
                    return true;

                if (visited.Add(current))
                {
                    foreach (var need in needs[current])
                    {
                        stack.Push(need);
                    }
                }
            }

            return false;
        }

        string Describe() => string.Join("; ", diagram.Tasks.Select(task => $"{task.Id} from {task.Start:yyyy-MM-dd} after [{string.Join(' ', task.After)}] to {task.End:yyyy-MM-dd} until [{string.Join(' ', task.Until)}] for {task.Duration?.Value} days"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScheduleSeeds()
    {
        // The number of tasks minus one, then for each task: its flags (duration, end, until, number of tasks it is after, start) and its references
        yield return ("no-cycle", [2, 0x21, 5, 0x22, 0, 0x20]);
        yield return ("task-after-a-cycle", [2, 0x42, 1, 0x62, 0, 0x22, 0]);
        yield return ("task-before-the-cycle-it-follows", [2, 0x22, 1, 0x42, 2, 0x62, 1]);
        yield return ("previous-task-in-a-cycle", [2, 0x42, 1, 0x62, 0, 0x20]);
        yield return ("two-cycles", [4, 0x24, 2, 4, 0x42, 2, 0x42, 1, 0x62, 4, 0x82, 3]);
        yield return ("cycles-that-share-a-task", [3, 0x24, 1, 2, 0x42, 0, 0x62, 0, 0x20]);
        yield return ("cycle-through-until", [2, 0x09, 0, 1, 1, 0x42, 0, 0x20]);
        yield return ("task-after-itself", [1, 0x22, 0, 0x20]);
        yield return ("unknown-task", [1, 0x22, 2, 0x20]);
        yield return ("end-dates", [2, 0x10, 40, 0x31, 30, 20, 0x2A, 1, 0, 3]);
    }

    /// <summary>
    /// The input selects the dates of the axis of a Gantt chart, also near the first and the last years, and its interval:
    /// the ticks are aligned (on the first day of the weeks, on the multiples of the years or of the milliseconds), and none is missing.
    /// </summary>
    [FuzzTarget("gantt-axis-ticks")]
    [FuzzSeedSource(nameof(GetAxisTicksSeeds))]
    internal static void AxisTicksTarget(byte kind, byte count, byte weekStartIndex, byte origin, ushort offset, ushort length)
    {
        var weekStart = (DayOfWeek)(weekStartIndex % 7);
        var isLong = (kind & 0x80) != 0;
        var minimum = (origin % 4) switch
        {
            0 => DateTime.MinValue,
            1 => new DateTime(1960, 1, 1),
            2 => new DateTime(2024, 1, 1),
            _ => DateTime.MaxValue.AddDays(-2 * ushort.MaxValue),
        };
        var step = 1 + (count % 30);
        var unit = (kind % 4) switch
        {
            0 => GanttTimeUnit.Week,
            1 => GanttTimeUnit.Month,
            2 => GanttTimeUnit.Millisecond,
            _ => GanttTimeUnit.Year,
        };

        DateTime start;
        DateTime stop;
        if (unit is GanttTimeUnit.Millisecond)
        {
            step *= 100;
            start = minimum.AddMilliseconds(offset);
            stop = start.AddMilliseconds(length);
        }
        else
        {
            // An interval that gives more than 10,000 ticks is ignored: the weeks have no long axis
            start = minimum.AddDays(offset);
            stop = isLong && unit is not GanttTimeUnit.Week && origin % 4 is not 3 ? start.AddDays(length * 40.0) : start.AddDays(length);
        }

        // Without an interval, the axis chooses it: the long ones have a tick every few years
        GanttTickInterval? interval = unit switch
        {
            GanttTimeUnit.Year => null,
            GanttTimeUnit.Month => new GanttTickInterval(11 + step, GanttTimeUnit.Month),
            _ => new GanttTickInterval(step, unit),
        };
        var ticks = GanttTimeAxis.GetTicks(start, stop, interval, weekStart);
        for (var i = 0; i < ticks.Count; i++)
        {
            FuzzAssert.True(ticks[i] >= start && ticks[i] <= stop && (i is 0 || ticks[i] > ticks[i - 1]), $"The tick {ticks[i]:O} is not in order or outside of the axis from {start:O} to {stop:O}");
        }

        switch (unit)
        {
            case GanttTimeUnit.Week:
                CheckRegularTicks(TimeSpan.FromDays(7 * step));
                foreach (var tick in ticks)
                {
                    FuzzAssert.True(tick.DayOfWeek == weekStart && tick.TimeOfDay == TimeSpan.Zero, $"The tick {tick:O} is not at the start of a week that starts on {weekStart}");
                }

                break;

            case GanttTimeUnit.Millisecond:
                CheckRegularTicks(TimeSpan.FromMilliseconds(step));
                foreach (var tick in ticks)
                {
                    FuzzAssert.True((tick.Ticks - DateTime.UnixEpoch.Ticks) % (step * TimeSpan.TicksPerMillisecond) is 0, $"The tick {tick:O} is not a multiple of {step} ms");
                }

                break;

            case GanttTimeUnit.Month:
                CheckYears(1);
                break;

            default:
                // A tick on January 1 only: the interval is in years
                if (ticks.Count >= 2 && ticks.All(tick => tick is { Month: 1, Day: 1 } && tick.TimeOfDay == TimeSpan.Zero) && ticks[1].Year > ticks[0].Year)
                {
                    CheckYears(ticks[1].Year - ticks[0].Year);
                }

                break;
        }

        void CheckRegularTicks(TimeSpan duration)
        {
            var previous = start;
            for (var i = 0; i < ticks.Count; i++)
            {
                FuzzAssert.True(i is 0 ? ticks[i] - previous < duration : ticks[i] - previous == duration, $"The tick {ticks[i]:O} after {previous:O} does not follow the interval of {duration}");
                previous = ticks[i];
            }

            FuzzAssert.True(stop - previous < duration, $"No tick after {previous:O} in the axis from {start:O} to {stop:O}, with an interval of {duration}");
        }

        void CheckYears(int years)
        {
            var expected = Enumerable.Range(1, 9999).Where(year => year % years is 0).Select(year => new DateTime(year, 1, 1)).Where(date => date >= start && date <= stop);
            FuzzAssert.True(expected.SequenceEqual(ticks), $"The ticks from {start:O} to {stop:O} are not every {years} year(s): {string.Join(", ", ticks.Take(20))}");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAxisTicksSeeds()
    {
        yield return ("weeks-from-the-first-year", [0, 0, 0, 0, 0, 0, 14, 0]);
        yield return ("two-weeks-from-the-first-year", [0, 1, 3, 0, 2, 0, 60, 0]);
        yield return ("weeks", [0, 0, 1, 2, 0, 0, 100, 0]);
        yield return ("weeks-around-the-epoch", [0, 2, 4, 1, 100, 1, 100, 100]);
        yield return ("twelve-months", [1, 0, 0, 2, 0, 0, 0, 10]);
        yield return ("twenty-four-months", [1, 12, 0, 0, 0, 0, 0, 10]);
        yield return ("milliseconds-from-the-first-year", [2, 69, 0, 0, 0, 0, 32, 78]);
        yield return ("years-from-the-first-year", [3, 0, 0, 0, 0, 0, 62, 34]);
        yield return ("many-years", [0x83, 0, 0, 0, 0, 0, 200, 200]);
        yield return ("last-years", [3, 0, 0, 3, 0xFF, 0xFF, 0xFF, 0xFF]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetMermaidSeeds()
    {
        // The drawings that were cut, hidden or too large
        yield return FuzzSeed.FromText("long-parallel-edges", "flowchart TB\n" + string.Concat(Enumerable.Range(1, 30).Select(i => $"n{i - 1} {new string('-', 101)}> n{i}\n")) + string.Concat(Enumerable.Repeat("n0 --> n30\n", 30)));
        yield return FuzzSeed.FromText("wide-title-of-a-subgraph", "flowchart TB\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end\n");
        yield return FuzzSeed.FromText("wide-title-of-a-subgraph-from-bottom-to-top", "flowchart BT\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end\n");
        yield return FuzzSeed.FromText("thick-circle", "venn-beta\n set A\n set B\n style A stroke-width: 99999999999999999999\n");
        yield return FuzzSeed.FromText("note-beside-a-transition-of-its-group", "stateDiagram-v2\n state Group {\n  b --> c\n }\n note right of b: a note\n Group --> b\n");
        yield return FuzzSeed.FromText("thick-border", "flowchart TB\n a[Thick] --> b\n style a stroke-width:40px\n");
        yield return FuzzSeed.FromText("edge-to-the-group-of-its-source", "flowchart TB\n subgraph s1[Group]\n  a --> s1\n  s1 --> b\n end\n");
        yield return FuzzSeed.FromText("stacked-shapes", "flowchart LR\n a --> b@{ shape: processes, label: \"Stacked\" }\n b --> c@{ shape: docs, label: \"Docs\" }\n");
        yield return FuzzSeed.FromText("curve-past-its-points", "---\nconfig:\n  flowchart:\n    curve: natural\n---\nflowchart TB\n n1 --> n0\n n4 --> n0\n n1 --> n4\n n1 --> n3\n");
        yield return FuzzSeed.FromText("swimlane-shortcut", "swimlane-beta TB\n subgraph l1[One]\n  a --> b --> c\n  a -- skipped --> c\n  c -- back --> a\n end\n");
        yield return FuzzSeed.FromText("note-beside-transitions", "stateDiagram-v2\n direction LR\n a --> b\n b --> c\n note right of b: a note\n");
        yield return FuzzSeed.FromText("architecture-same-sides", "architecture-beta\n service a(server)[A]\n service b(server)[B]\n a:R --> R:b\n");
        yield return FuzzSeed.FromText("packet-of-many-rows", "packet\n0-6399: \"" + new string('x', 200) + "\"\n");
        yield return FuzzSeed.FromText("quadrant-chart-long-runs", "quadrantChart\n x-axis a" + new string(' ', 1000) + "-" + new string(' ', 10) + "--> b" + new string('-', 1000) + "c\n d" + new string(' ', 1000) + "e" + new string(' ', 1000) + ": [0.3, 0.6]\n");
        yield return FuzzSeed.FromText("script-link", "flowchart TB\n a[x]\n click a href \"java\tscript:alert(1)\"\n");
        yield return FuzzSeed.FromText("lone-markdown-delimiters", "flowchart TB\n a[\"`2 * 3 = 6, **4 * 5 and a_b_c, *5* * x`\"]\n");

        // The texts that were rejected, cut or read as something else
        yield return FuzzSeed.FromText("many-classes", "flowchart TD\nclass A,A,A,B c,c,c,d\nstyle A fill:none,stroke-dasharray:9\\,5\n");
        yield return FuzzSeed.FromText("subgraphs-that-name-each-other", "flowchart TD\nsubgraph one\ntwo\na1\nend\nsubgraph two\none\nb1\nend\n");
        yield return FuzzSeed.FromText("flowchart-punctuation", "\uFEFFflowchart TD\nBob's[first\nsecond] -->|x\ny| A,b\nC(-text-)\nD@{ shape: rect, label: don't }\n");
        yield return FuzzSeed.FromText("nested-namespaces", "classDiagram\nnamespace A {\nnamespace A { class X }\n}\nX : foo %% bar\n");
        yield return FuzzSeed.FromText("state-statements", "stateDiagram-v2\n[*] --> root\nstate root { [*] --> a }\nstate f [[fork]]\nclick a href \"https://example.com\"\nhide empty description\nscale 350 width\nnote \"floating\" as N1\n# comment\nStill/Moving --> X : 50%% done\n");
        yield return FuzzSeed.FromText("block-heads", "block\na x--x b\nb o-- \"text\" --o c\nx --> a\n");
        yield return FuzzSeed.FromText("sequence-names", "sequenceDiagram\n# comment\nparticipant C++\nuser@host->>Links: 100%% done;# comment\nparticipant \"Alice Smith\"\ntitle->>Bob: hi #59;\n");
        yield return FuzzSeed.FromText("gantt-offsets", "gantt\ntitle 100%% ready\ndateFormat YYYY-MM-DDTHH:mm:ss.SZ\nA: 2024-01-01T10:00:00.2+02:00, 1d\nB: 2024/1/5 10:00, 1d\n");
        yield return FuzzSeed.FromText("gantt-ticks-every-year", "gantt\ntickInterval 12month\nA: 2023-06-15, 2025-03-01\n");
        yield return FuzzSeed.FromText("kanban-metadata", "kanban\n todo\n  kanbanBoard@{\n    ticket: T-1\n    assigned: O'Neil\n  }\n");
        yield return FuzzSeed.FromText("requirement-entities", "requirementDiagram\nrequirement \"a #quot;b\" {\nid: \"x #35;1\"\ntext: the test #35; text.\n}\n");
        yield return FuzzSeed.FromText("ebnf-special-on-two-lines", "railroad-ebnf-beta\nx = a?\n b? ;\n");

        var assembly = typeof(DiagramsFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.EndsWith(".mmd", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            yield return FuzzSeed.FromText("corpus-" + name.Replace('/', '-').Replace(".mmd", string.Empty, StringComparison.Ordinal), FuzzResources.ReadText(assembly, name));
        }

        foreach (var file in new[] { "FlowchartParserTests.cs", "MermaidDocumentTests.cs", "ClassDiagramParserTests.cs", "StateDiagramParserTests.cs", "ErDiagramParserTests.cs", "RequirementDiagramParserTests.cs", "UseCaseDiagramParserTests.cs", "C4DiagramParserTests.cs", "BlockDiagramParserTests.cs", "ArchitectureDiagramParserTests.cs", "RailroadDiagramParserTests.cs", "SequenceDiagramParserTests.cs", "GitGraphDiagramParserTests.cs", "KanbanDiagramParserTests.cs", "PacketDiagramParserTests.cs", "GanttDiagramParserTests.cs", "TimelineDiagramParserTests.cs", "UserJourneyDiagramParserTests.cs", "EventModelingDiagramParserTests.cs", "IshikawaDiagramParserTests.cs", "MindmapDiagramParserTests.cs", "TreeViewDiagramParserTests.cs", "PieDiagramParserTests.cs", "RadarDiagramParserTests.cs", "WardleyDiagramParserTests.cs", "XyChartDiagramParserTests.cs", "QuadrantChartDiagramParserTests.cs", "CynefinDiagramParserTests.cs", "TreemapDiagramParserTests.cs", "SankeyDiagramParserTests.cs", "VennDiagramParserTests.cs" })
        {
            var source = FuzzResources.ReadText(assembly, file);
            var index = 0;
            foreach (Match match in RawStringLiteral().Matches(source))
            {
                yield return FuzzSeed.FromText(Path.GetFileNameWithoutExtension(file) + "-" + index.ToString(CultureInfo.InvariantCulture), Dedent(match.Groups["value"].Value));
                index++;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLayoutSeeds()
    {
        byte[][] seeds =
        [
            [0, 0, 40, 20, 0, 60, 20, 3, 0, 1],
            [2, 2, 10, 0, 6, 30, 0, 4, 20, 0, 0, 30, 30, 3, 0, 1, 19, 1, 2, 3, 1, 1],
            [1, 0, 1, 1, 0, 1, 1, 3, 0, 0, 3, 0, 1, 3, 1, 0],

            // Titles wider than the nodes of their clusters, in each direction
            .. Enumerable.Range(0, 4).Select(direction => (byte[])[(byte)direction, 0xF2, 20, 0, 0xF2, 20, 0, 4, 30, 20, 4, 30, 21, 3, 0, 1]),

            // A chain of long edges, and edges from its first node to its last one
            [0, 0, 40, 20, 0, 60, 20, 0, 30, 20, .. Enumerable.Repeat((byte[])[0xE3, 0, 1, 0xE3, 1, 2, 3, 0, 2], 30).SelectMany(bytes => bytes)],
        ];
        for (var i = 0; i < seeds.Length; i++)
        {
            yield return ("layout-" + i.ToString(CultureInfo.InvariantCulture), seeds[i]);
        }
    }

    /// <summary>Removes the indentation of the closing line of a raw string literal from its lines.</summary>
    private static string Dedent(string value)
    {
        var lines = value.Split('\n');
        var indentation = lines[^1].Length - lines[^1].TrimStart().Length;
        var builder = new StringBuilder();
        for (var i = 1; i < lines.Length - 1; i++)
        {
            var line = lines[i];
            builder.Append(line.Length >= indentation ? line[indentation..] : line.TrimStart()).Append('\n');
        }

        return builder.ToString();
    }

    // A raw string literal of three quotes, as the Mermaid texts of the tests
    [GeneratedRegex("\"\"\"(?<value>.*?)\"\"\"", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RawStringLiteral();
}
