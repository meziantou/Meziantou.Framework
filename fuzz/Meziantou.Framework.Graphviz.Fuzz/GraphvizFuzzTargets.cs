using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Graphviz.Fuzz;

/// <summary>
/// Reading a DOT text only throws a <see cref="GraphvizParseException"/>, agrees with TryParse, and reports its errors and
/// warnings inside the text. The text after the first graph changes nothing but the warnings. A graph that reads writes back as a DOT text that reads to a graph written the same way.
/// Any text is written as the identifier, the label or the class of an element, and reads back as the same text. An edge
/// with an opacity of 0 reads back as an invisible edge.
/// Drawing a graph gives finite coordinates and a well-formed, deterministic SVG.
/// </summary>
public static partial class GraphvizFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "digraph", "graph", "strict", "subgraph", "node", "edge", "{", "}", "[", "]", "=", ";", ",", ":", "+", "->", "--", "\"", "<", ">", "\n", "\r\n", " ",
        "//", "/*", "*/", "\n#", "\\", "\\\"", "\\\\", "\\\n", "\\n", "\\l", "\\r", "\\N", "\\G", "\\E", "\\T", "\\H", ((char)0xFEFF).ToString(), "-1.5", ".5", "2a",
        "cluster_", "cluster=true", "label=", "xlabel=", "shape=", "style=", "color=", "fillcolor=", "bgcolor=", "pencolor=", "fontcolor=", "fontsize=", "penwidth=",
        "URL=", "href=", "javascript:", "https:", "mailto:", "tooltip=", "class=", "sides=", "rankdir=LR", "rankdir=BT", "nodesep=", "ranksep=", "splines=ortho", "splines=line", "compound=true",
        "lhead=", "ltail=", "dir=both", "dir=back", "dir=none", "arrowhead=", "arrowtail=", "minlen=", "rank=same", "layout=neato", "headport=", ":n", ":sw",
        "box", "ellipse", "circle", "doublecircle", "point", "diamond", "record", "Mrecord", "plaintext", "polygon", "note", "cylinder", "star", "none",
        "filled", "rounded", "dashed", "dotted", "bold", "invis", "solid", "setlinewidth(2)", "normal", "dot", "tee", "diamond", "odot", "vee",
        "red", "green", "gray50", "#ff0000", "#ff000080", "0.5 1 1", "red:blue", "/x11/navyblue", "transparent",
        "<f0>", "|", "\\{", "\\|", "{a|b}", "<b>", "</b>", "<br/>", "<table>", "<tr>", "<td>", "</td>", "</tr>", "</table>", "&amp;", "&#65;", "<!-- -->",
        "#", "\"\"", ", ", "&lt;", "&#x41;", "&#92;", "&amp;lt;", "&#0;", " + ", "<\\>",
    ];

    private static readonly GraphvizParseOptions Options = new() { MaxEdges = 400, MaxNodes = 200, MaxTextSize = 20_000, MaxDepth = 16, MaxInheritedAttributes = 20_000, MaxSubgraphs = 200, MaxAttributeTextSize = 100_000 };

    // The written text of an expanded graph can be longer than the text it was read from
    private static readonly GraphvizParseOptions WrittenOptions = new() { MaxEdges = 400, MaxNodes = 200, MaxTextSize = int.MaxValue, MaxDepth = 16, MaxInheritedAttributes = int.MaxValue, MaxSubgraphs = int.MaxValue, MaxAttributeTextSize = int.MaxValue };

    // Texts that are not DOT tokens, or that are not closed: nothing reads them after the first graph
    private static readonly string[] Suffixes = ["@", "\"", "<", "/*", "/", "-", "}", "\\", "\0", "digraph {"];

    /// <summary><see cref="GraphvizDocument.Parse(string, GraphvizParseOptions?)"/> agrees with TryParse, and its errors and warnings are inside the text. The text after the first graph is not checked.</summary>
    [FuzzTarget("graphviz-parse", MaxLength = 32 * 1024)]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ParseTarget(string text)
    {
        CheckTextAfterGraph(text);
        var succeeded = GraphvizDocument.TryParse(text, Options, out var document, out var tryError);
        GraphvizParseError? error = null;
        try
        {
            document = GraphvizDocument.Parse(text, Options);
        }
        catch (GraphvizParseException exception)
        {
            error = exception.Error;
        }

        FuzzAssert.Equal(succeeded, error is null, $"Parse and TryParse disagree on {FuzzAssert.Format(text)}");
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        if (error is { } parseError)
        {
            FuzzAssert.Equal(parseError, tryError, "Parse and TryParse report different errors");
            CheckPosition(lines, parseError.Line, parseError.Column, parseError.ToString());
            return;
        }

        FuzzAssert.True(document is not null, "Parse returned no document");
        foreach (var warning in document.Warnings)
        {
            CheckPosition(lines, warning.Line, warning.Column, warning.ToString());
        }

        CheckLinks(document.Diagram.Nodes, document.Diagram.Subgraphs);
        CheckLimits(document.Diagram, text.Length);
        CheckSuffix(text, document);
    }

    /// <summary>Any text can follow a graph: it gives one warning, or none when it has only white space and comments.</summary>
    private static void CheckTextAfterGraph(string text)
    {
        const string Graph = "digraph { a }";
        if (!GraphvizDocument.TryParse(Graph + text, WrittenOptions, out var document, out var error))
        {
            FuzzAssert.Fail($"The graph followed by {FuzzAssert.Format(text)} does not read: {error}");
            return;
        }

        FuzzAssert.Equal(1, document.Diagram.Nodes.Count, "The number of nodes of the first graph");
        FuzzAssert.True(document.Warnings.Count <= 1, $"The text after the graph gives {document.Warnings.Count} warnings");
        foreach (var warning in document.Warnings)
        {
            FuzzAssert.True(warning.Line > 1 || warning.Column > Graph.Length, $"The warning {warning} is not after the graph");
        }
    }

    /// <summary>A text that reads gives the same graph when anything else follows its last brace, which closes the graph or is after it.</summary>
    private static void CheckSuffix(string text, GraphvizDocument document)
    {
        var suffixed = text[..(text.AsSpan().LastIndexOf('}') + 1)] + Suffixes[text.Length % Suffixes.Length];
        if (!GraphvizDocument.TryParse(suffixed, WrittenOptions, out var other, out var error))
        {
            FuzzAssert.Fail($"{FuzzAssert.Format(suffixed)} does not read: {error}");
            return;
        }

        FuzzAssert.Equal(document.Name, other.Name, "The name of the graph with a suffix");
        FuzzAssert.Equal(document.IsDirected, other.IsDirected, "The direction of the graph with a suffix");
        FuzzAssert.Equal(document.IsStrict, other.IsStrict, "The strictness of the graph with a suffix");
        FuzzAssert.Equal(GraphvizWriter.Write(document.Diagram), GraphvizWriter.Write(other.Diagram), "The graph with a suffix");
    }

    /// <summary>The size of the diagram is bounded by the options, whatever the text.</summary>
    private static void CheckLimits(FlowchartDiagram diagram, int textLength)
    {
        var subgraphs = diagram.EnumerateSubgraphs().ToList();
        FuzzAssert.True(subgraphs.Count <= Options.MaxSubgraphs, $"The diagram has {subgraphs.Count} subgraphs");

        long size = diagram.Title?.Length ?? 0;
        foreach (var element in diagram.Nodes.Concat(subgraphs.SelectMany(subgraph => subgraph.Nodes)).Concat<FlowchartElement>(subgraphs))
        {
            size += (element.Label?.Text.Length ?? 0) + (element.Link?.Length ?? 0) + (element.Tooltip?.Length ?? 0) + element.CssClasses.Sum(name => name.Length);
        }

        foreach (var edge in diagram.Edges)
        {
            size += (edge.Label?.Text.Length ?? 0) + edge.CssClasses.Sum(name => name.Length);
        }

        // The names drawn as labels are not counted: they are in the text
        FuzzAssert.True(size <= Options.MaxAttributeTextSize + textLength, $"The labels of the diagram have {size} characters");
    }

    /// <summary>The links of the nodes and the clusters cannot run a script: they are relative, or use http, https or mailto.</summary>
    private static void CheckLinks(IEnumerable<FlowchartNode> nodes, IEnumerable<FlowchartSubgraph> subgraphs)
    {
        foreach (var node in nodes)
        {
            CheckLink(node.Link);
        }

        foreach (var subgraph in subgraphs)
        {
            CheckLink(subgraph.Link);
            CheckLinks(subgraph.Nodes, subgraph.Subgraphs);
        }

        static void CheckLink(string? link)
        {
            if (link is null)
                return;

            var trimmed = link.Trim();
            var colon = trimmed.IndexOf(':', StringComparison.Ordinal);
            var separator = trimmed.IndexOfAny(['/', '?', '#']);
            if (colon < 0 || (separator >= 0 && separator < colon))
                return;

            var scheme = trimmed[..colon];
            FuzzAssert.True(
                scheme.Equals("http", StringComparison.OrdinalIgnoreCase) || scheme.Equals("https", StringComparison.OrdinalIgnoreCase) || scheme.Equals("mailto", StringComparison.OrdinalIgnoreCase),
                $"The link {FuzzAssert.Format(link)} has the scheme '{scheme}'");
        }
    }

    private static void CheckPosition(string[] lines, int line, int column, string description)
    {
        FuzzAssert.True(line >= 1 && line <= lines.Length, $"The line of {description} is outside of the text");
        FuzzAssert.True(column >= 1 && column <= lines[line - 1].Length + 1, $"The column of {description} is outside of its line");
    }

    /// <summary>A graph that reads writes back as a text that reads, and writing it again gives the same text.</summary>
    [FuzzTarget("graphviz-round-trip")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RoundTripTarget(string text)
    {
        if (!GraphvizDocument.TryParse(text, Options, out var document, out _))
            return;

        var written = GraphvizWriter.Write(document.Diagram);
        if (!GraphvizDocument.TryParse(written, WrittenOptions, out var reparsed, out var error))
        {
            FuzzAssert.Fail($"The text written from {FuzzAssert.Format(text)} does not read back: {error}\n{written}");
            return;
        }

        var again = GraphvizWriter.Write(reparsed.Diagram);
        FuzzAssert.Equal(written, again, $"Writing the graph of {FuzzAssert.Format(text)} twice gives different texts");
    }

    /// <summary>Any text can be the identifier, the label, the tooltip, the title or the class of an element: the written graph reads back with the same text. The edges with an opacity of 0 read back as invisible edges.</summary>
    [FuzzTarget("graphviz-write-text")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WriteTextTarget(string text)
    {
        if (text.Length is 0)
            return;

        var diagram = new FlowchartDiagram { Title = text };
        var classes = text.Split([' ', '\t', '\n', '\r']).Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.Ordinal).ToList();
        var node = diagram.AddNode(text);
        node.Tooltip = text;
        foreach (var name in classes)
        {
            node.CssClasses.Add(name);
        }

        diagram.Edges.Add(new FlowchartEdge(node, node) { Label = text });

        var written = GraphvizWriter.Write(diagram);
        var read = Read(written);
        FuzzAssert.Equal(1, read.Nodes.Count, $"The number of nodes of {written}");
        FuzzAssert.Equal(text, read.Nodes[0].Id, "The identifier of the node");
        FuzzAssert.Equal(text, read.Nodes[0].Label?.Text ?? read.Nodes[0].Id, "The text of the node");
        FuzzAssert.Equal(text, read.Nodes[0].Tooltip, "The tooltip of the node");
        FuzzAssert.True(classes.SequenceEqual(read.Nodes[0].CssClasses, StringComparer.Ordinal), $"The classes of the node of {written}");
        FuzzAssert.Equal(text, read.Edges[0].Label?.Text, "The label of the edge");
        FuzzAssert.Equal(text, read.Title, "The title");

        var cluster = new FlowchartDiagram();
        cluster.AddSubgraph(text);
        var subgraph = Read(GraphvizWriter.Write(cluster)).Subgraphs[0];
        FuzzAssert.Equal(text, subgraph.Id, "The identifier of the subgraph");
        FuzzAssert.Equal(text, subgraph.Label?.Text, "The title of the subgraph");
        CheckInvisibleEdges(text, classes);

        static FlowchartDiagram Read(string written)
        {
            if (!GraphvizDocument.TryParse(written, WrittenOptions, out var document, out var error))
            {
                FuzzAssert.Fail($"The written text does not read back: {error}\n{written}");
            }

            return document.Diagram;
        }
    }

    /// <summary>The edges whose opacity is 0, from the default style, a class or their own style, read back as invisible edges that are written the same way.</summary>
    private static void CheckInvisibleEdges(string text, List<string> classes)
    {
        var invisible = new DiagramStyle { Opacity = 0, StrokeDashArray = [5, 2] };
        var byDefault = new FlowchartDiagram { DefaultEdgeStyle = invisible };
        Check(byDefault, edge => { });

        var byStyle = new FlowchartDiagram();
        Check(byStyle, edge => edge.Style = invisible);

        if (classes.Count > 0)
        {
            var byClass = new FlowchartDiagram();
            byClass.ClassDefinitions[classes[0]] = invisible;
            Check(byClass, edge => edge.CssClasses.Add(classes[0]));
        }

        void Check(FlowchartDiagram diagram, Action<FlowchartEdge> configure)
        {
            foreach (var lineStyle in Enum.GetValues<FlowchartLineStyle>())
            {
                var edge = diagram.AddEdge("a", "b", text);
                edge.LineStyle = lineStyle;
                configure(edge);
            }

            var written = GraphvizWriter.Write(diagram);
            if (!GraphvizDocument.TryParse(written, WrittenOptions, out var document, out var error))
            {
                FuzzAssert.Fail($"The written text does not read back: {error}\n{written}");
                return;
            }

            FuzzAssert.Equal(diagram.Edges.Count, document.Diagram.Edges.Count, $"The number of edges of {written}");
            foreach (var edge in document.Diagram.Edges)
            {
                FuzzAssert.Equal(FlowchartLineStyle.Invisible, edge.LineStyle, $"The style of an edge of {written}");
                FuzzAssert.Equal(text, edge.Label?.Text, "The label of an invisible edge");
            }

            FuzzAssert.Equal(written, GraphvizWriter.Write(document.Diagram), "Writing the invisible edges twice gives different texts");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        yield return FuzzSeed.FromText("words", "first second");
        yield return FuzzSeed.FromText("lines", "a\nb\r\nc\n");
        yield return FuzzSeed.FromText("quotes-and-backslashes", "say \"hi\" \\n \\\\ \\");
        yield return FuzzSeed.FromText("unbalanced-brackets", "a>\\ <\\\" b");
        yield return FuzzSeed.FromText("entities", "&lt;b&gt; & &amp;lt; &#946; &#0;");
        yield return FuzzSeed.FromText("keyword", "node");
        yield return FuzzSeed.FromText("number", "-1.5");
        yield return FuzzSeed.FromText("name-escapes", "\\N \\G \\E");
    }

    /// <summary>Drawing a graph gives finite coordinates, and a well-formed SVG that is the same each time.</summary>
    [FuzzTarget("graphviz-render")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void RenderTarget(string text)
    {
        if (!GraphvizDocument.TryParse(text, Options, out var document, out _))
            return;

        var scene = document.Diagram.CreateScene();
        FuzzAssert.True(double.IsFinite(scene.Width) && double.IsFinite(scene.Height) && scene.Width > 0 && scene.Height > 0, $"The size of the scene is {scene.Width}x{scene.Height}");
        CheckFinite(scene.Root, "root");
        var svg = SvgSceneRenderer.Render(scene);
        FuzzAssert.Equal(svg, SvgSceneRenderer.Render(document.Diagram.CreateScene()), "Drawing the graph twice gives different outputs");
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

    private static void CheckFinite(SceneElement element, string path)
    {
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
            case SceneText sceneText:
                Check(sceneText.X, path, "text x");
                Check(sceneText.Y, path, "text y");
                break;
        }

        static void Check(double value, string path, string name) => FuzzAssert.True(double.IsFinite(value), $"The {name} of {path} is {value}");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        yield return FuzzSeed.FromText("simple", "digraph { a -> b }");
        yield return FuzzSeed.FromText("undirected", "graph G { a -- b -- c; c -- a [label=\"x\"] }");
        yield return FuzzSeed.FromText("html", "digraph { a [label=<<b>x</b><br/>y>]; a -> b }");
        yield return FuzzSeed.FromText("record", "digraph { r [shape=record, label=\"<f0> a|{b|<f1> c}\"]; r:f0 -> r:f1 }");
        yield return FuzzSeed.FromText("trailing-character", "digraph { a } @");
        yield return FuzzSeed.FromText("trailing-unclosed-string", "digraph { a }\n/* b */ // c\n# d\n\"b");
        yield return FuzzSeed.FromText("trailing-unclosed-html", "digraph { a } <b");
        yield return FuzzSeed.FromText("trailing-unclosed-comment", "digraph { a } /* b */ /* c");
        yield return FuzzSeed.FromText("trailing-comments", "digraph { a } /* b */ // c\n# d\n/**/");

        var assembly = typeof(GraphvizFuzzTargets).Assembly;
        foreach (var file in new[] { "GraphvizDocumentTests.cs", "GraphvizWriterTests.cs" })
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

    /// <summary>Removes the indentation of the closing line of a raw string literal from its lines.</summary>
    private static string Dedent(string value)
    {
        var lines = value.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        if (lines.Length is 1)
            return value;

        var indentation = lines[^1].Length - lines[^1].TrimStart().Length;
        var builder = new StringBuilder();
        for (var i = 1; i < lines.Length - 1; i++)
        {
            var line = lines[i];
            builder.Append(line.Length >= indentation ? line[indentation..] : line.TrimStart()).Append('\n');
        }

        return builder.ToString();
    }

    // A raw string literal of three quotes, as the DOT texts of the tests
    [GeneratedRegex("\"\"\"(?<value>.*?)\"\"\"", RegexOptions.Singleline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RawStringLiteral();
}
