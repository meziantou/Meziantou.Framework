using System.Diagnostics;

namespace Meziantou.Framework.Diagrams.Tests;

/// <summary>Checks the content that every type of diagram must survive: items nested deeply or in themselves, invalid sizes, large inputs.</summary>
public sealed class DiagramLimitsTests
{
    private const int Depth = 300;

    public static TheoryData<string> NestedGroups => ["flowchart", "swimlane", "class", "state", "er", "c4", "block", "architecture", "sequence"];

    private static Diagram CreateNestedGroups(string type)
    {
        switch (type)
        {
            case "flowchart" or "swimlane":
                {
                    var diagram = new FlowchartDiagram { Swimlanes = type is "swimlane" };
                    var group = diagram.AddSubgraph("g");
                    for (var i = 1; i < Depth; i++)
                    {
                        var child = new FlowchartSubgraph("g" + i);
                        group.Subgraphs.Add(child);
                        group = child;
                    }

                    group.Nodes.Add(new FlowchartNode("n", "DEEP"));
                    return diagram;
                }

            case "class":
                {
                    var diagram = new ClassDiagram();
                    var group = diagram.AddNamespace("g");
                    for (var i = 1; i < Depth; i++)
                    {
                        var child = new ClassDiagramNamespace("g" + i);
                        group.Namespaces.Add(child);
                        group = child;
                    }

                    group.Classes.Add(new ClassDiagramClass("n", "DEEP"));
                    return diagram;
                }

            case "state":
                {
                    var diagram = new StateDiagram();
                    var group = diagram.AddState("g");
                    for (var i = 1; i < Depth; i++)
                    {
                        group = group.AddState("g" + i);
                    }

                    group.AddState("n", "DEEP");
                    return diagram;
                }

            case "er":
                {
                    var diagram = new ErDiagram();
                    var group = diagram.AddSubgraph("g");
                    for (var i = 1; i < Depth; i++)
                    {
                        var child = new ErSubgraph("g" + i);
                        group.Subgraphs.Add(child);
                        group = child;
                    }

                    group.Entities.Add(new ErEntity("n", "DEEP"));
                    return diagram;
                }

            case "c4":
                {
                    var diagram = new C4Diagram();
                    var group = diagram.AddBoundary("g", "g");
                    for (var i = 1; i < Depth; i++)
                    {
                        var child = new C4Boundary("g" + i, "g");
                        group.Boundaries.Add(child);
                        group = child;
                    }

                    group.Elements.Add(new C4Element("n", C4ElementKind.Person, "DEEP"));
                    return diagram;
                }

            case "block":
                {
                    var diagram = new BlockDiagram();
                    var items = diagram.Items;
                    for (var i = 0; i < Depth; i++)
                    {
                        var child = new BlockDiagramComposite("g" + i);
                        items.Add(child);
                        items = child.Items;
                    }

                    items.Add(new BlockDiagramBlock("n", "DEEP"));
                    return diagram;
                }

            case "architecture":
                {
                    var diagram = new ArchitectureDiagram();
                    var group = diagram.AddGroup("g");
                    for (var i = 1; i < Depth; i++)
                    {
                        var child = new ArchitectureGroup("g" + i);
                        group.Groups.Add(child);
                        group = child;
                    }

                    group.Nodes.Add(new ArchitectureService("n") { Title = "DEEP" });
                    return diagram;
                }

            default:
                {
                    var diagram = new SequenceDiagram();
                    var steps = diagram.Steps;
                    for (var i = 0; i < Depth; i++)
                    {
                        var block = CreateBlock();
                        steps.Add(block);
                        steps = block.Sections[0].Steps;
                    }

                    steps.Add(new SequenceMessage(diagram.AddParticipant("a"), diagram.AddParticipant("b")) { Text = "DEEP" });
                    return diagram;
                }
        }
    }

    private static SequenceBlock CreateBlock() => new(SequenceBlockKind.Loop) { Sections = { new SequenceBlockSection() } };

    [Theory]
    [MemberData(nameof(NestedGroups))]
    public void ContentOfDeepGroupsIsDrawn(string type)
    {
        var scene = new SceneInspector(CreateNestedGroups(type).CreateScene());

        Assert.Single(scene.Texts, text => text.Text is "DEEP");
        Assert.Null(scene.FindElementOutsideOfScene());
    }

    [Theory]
    [InlineData("ishikawa")]
    [InlineData("railroad")]
    [InlineData("mindmap")]
    public void TreesThatAreTooDeepAreRejected(string type)
    {
        Create(250).ToSvg();
        var exception = Assert.Throws<InvalidOperationException>(() => Create(Depth).ToSvg());
        Assert.Contains("256", exception.Message, StringComparison.Ordinal);

        Diagram Create(int depth)
        {
            switch (type)
            {
                case "ishikawa":
                    {
                        var diagram = new IshikawaDiagram { Effect = "x" };
                        var cause = diagram.AddCause("c");
                        for (var i = 1; i < depth; i++)
                        {
                            cause = cause.AddCause("c");
                        }

                        return diagram;
                    }

                case "railroad":
                    {
                        RailroadExpression expression = RailroadExpression.Terminal("a");
                        for (var i = 0; i < depth; i++)
                        {
                            expression = RailroadExpression.Optional(expression);
                        }

                        var diagram = new RailroadDiagram();
                        diagram.AddRule("r", expression);
                        return diagram;
                    }

                default:
                    {
                        var diagram = new MindmapDiagram();
                        var node = diagram.SetRoot("root");
                        for (var i = 1; i < depth; i++)
                        {
                            node = node.AddChild("n");
                        }

                        return diagram;
                    }
            }
        }
    }

    [Theory]
    [InlineData("sequence")]
    [InlineData("railroad")]
    [InlineData("ishikawa")]
    [InlineData("mindmap")]
    [InlineData("treeView")]
    [InlineData("flowchart")]
    [InlineData("class")]
    [InlineData("state")]
    [InlineData("er")]
    [InlineData("c4")]
    [InlineData("block")]
    [InlineData("architecture")]
    public void ItemsNestedInThemselvesAreDrawnOnce(string type)
    {
        Diagram diagram;
        switch (type)
        {
            case "sequence":
                var sequence = new SequenceDiagram();
                sequence.AddParticipant("a");
                var block = sequence.AddBlock(SequenceBlockKind.Loop, "ITEM");
                block.Sections[0].Steps.Add(block);
                block.Sections[0].Steps.Add(block);
                diagram = sequence;
                break;

            case "railroad":
                var railroad = new RailroadDiagram();
                var expression = RailroadExpression.Sequence(RailroadExpression.Terminal("ITEM"));
                expression.Items.Add(expression);
                expression.Items.Add(expression);
                railroad.AddRule("r", expression);
                diagram = railroad;
                break;

            case "ishikawa":
                var ishikawa = new IshikawaDiagram { Effect = "x" };
                var cause = ishikawa.AddCause("ITEM");
                cause.Causes.Add(cause);
                cause.Causes.Add(cause);
                diagram = ishikawa;
                break;

            case "mindmap":
                var mindmap = new MindmapDiagram();
                var node = mindmap.SetRoot("ITEM");
                node.Children.Add(node);
                node.Children.Add(node);
                diagram = mindmap;
                break;

            case "treeView":
                var treeView = new TreeViewDiagram();
                var item = treeView.AddNode("ITEM");
                item.Children.Add(item);
                item.Children.Add(item);
                diagram = treeView;
                break;

            case "flowchart":
                var flowchart = new FlowchartDiagram();
                var subgraph = flowchart.AddSubgraph("g", "ITEM");
                subgraph.Nodes.Add(new FlowchartNode("n"));
                subgraph.Subgraphs.Add(subgraph);
                subgraph.Subgraphs.Add(subgraph);
                diagram = flowchart;
                break;

            case "class":
                var classes = new ClassDiagram();
                var ns = classes.AddNamespace("g", "ITEM");
                ns.Classes.Add(new ClassDiagramClass("n"));
                ns.Namespaces.Add(ns);
                ns.Namespaces.Add(ns);
                diagram = classes;
                break;

            case "state":
                var states = new StateDiagram();
                var state = states.AddState("g", "ITEM");
                state.AddState("n");
                state.Regions[0].States.Add(state);
                state.Regions[0].States.Add(state);
                diagram = states;
                break;

            case "er":
                var er = new ErDiagram();
                var erGroup = er.AddSubgraph("g", "ITEM");
                erGroup.Entities.Add(new ErEntity("n"));
                erGroup.Subgraphs.Add(erGroup);
                erGroup.Subgraphs.Add(erGroup);
                diagram = er;
                break;

            case "c4":
                var c4 = new C4Diagram();
                var boundary = c4.AddBoundary("g", "ITEM");
                boundary.Elements.Add(new C4Element("n", C4ElementKind.Person, "n"));
                boundary.Boundaries.Add(boundary);
                boundary.Boundaries.Add(boundary);
                diagram = c4;
                break;

            case "block":
                var blocks = new BlockDiagram();
                var composite = new BlockDiagramComposite("g", "ITEM");
                composite.Items.Add(new BlockDiagramBlock("n"));
                composite.Items.Add(composite);
                composite.Items.Add(composite);
                blocks.Items.Add(composite);
                diagram = blocks;
                break;

            default:
                var architecture = new ArchitectureDiagram();
                var group = architecture.AddGroup("g", "ITEM");
                group.Nodes.Add(new ArchitectureService("n"));
                group.Groups.Add(group);
                group.Groups.Add(group);
                diagram = architecture;
                break;
        }

        var scene = new SceneInspector(diagram.CreateScene());
        Assert.Single(scene.Texts, text => text.Text.Contains("ITEM", StringComparison.Ordinal));
        Assert.Null(scene.FindElementOutsideOfScene());
    }

    [Fact]
    public void SharedRailroadExpressionIsDrawnAtEachPlace()
    {
        var digits = RailroadExpression.OneOrMore(RailroadExpression.Nonterminal("digit"));
        var diagram = new RailroadDiagram();
        diagram.AddRule("number", RailroadExpression.Sequence(digits, RailroadExpression.Terminal("."), digits));

        Assert.HasCount(2, new SceneInspector(diagram.CreateScene()).Texts.Where(text => text.Text is "digit"));

        // Each level doubles the number of expressions
        RailroadExpression expression = RailroadExpression.Terminal("a");
        for (var i = 0; i < 40; i++)
        {
            expression = RailroadExpression.Sequence(expression, expression);
        }

        diagram.AddRule("large", expression);
        Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());
    }

    [Fact]
    public void SharedCauseIsDrawnAtEachPlace()
    {
        var diagram = new IshikawaDiagram { Effect = "x" };
        var shared = new IshikawaCause("shared");
        diagram.AddCause("a").Causes.Add(shared);
        diagram.AddCause("b").Causes.Add(shared);
        Assert.HasCount(2, new SceneInspector(diagram.CreateScene()).Texts.Where(text => text.Text is "shared"));

        var cause = shared;
        for (var i = 0; i < 40; i++)
        {
            var parent = new IshikawaCause("c");
            parent.Causes.Add(cause);
            parent.Causes.Add(cause);
            cause = parent;
        }

        diagram.Causes.Add(cause);
        Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());
    }

    [Fact]
    public void SharedSequenceBlockIsDrawnAtEachPlace()
    {
        var diagram = new SequenceDiagram();
        var a = diagram.AddParticipant("a");
        var shared = CreateBlock();
        shared.Sections[0].Steps.Add(new SequenceMessage(a, a) { Text = "shared" });
        diagram.Steps.Add(shared);
        diagram.Steps.Add(shared);
        Assert.HasCount(2, new SceneInspector(diagram.CreateScene()).Texts.Where(text => text.Text is "shared"));

        var block = shared;
        for (var i = 0; i < 40; i++)
        {
            var parent = CreateBlock();
            parent.Sections[0].Steps.Add(block);
            parent.Sections[0].Steps.Add(block);
            block = parent;
        }

        diagram.Steps.Add(block);
        Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(1_000_001)]
    [InlineData(-1)]
    public void InvalidSizesAreRejectedWhenTheyAreSet(double size)
    {
        Assert.Throws<ArgumentOutOfRangeException>("value", () => DiagramTheme.Default with { FontSize = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => DiagramTheme.Default with { TitleFontSize = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => DiagramTheme.Default with { StrokeWidth = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new DiagramStyle { StrokeWidth = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new DiagramStyle { FontSize = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new VennStyle { StrokeWidth = size });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new FlowchartDiagram { Padding = size });
    }

    [Fact]
    public void SizesAndSpansInTheLimitsAreAccepted()
    {
        Assert.Equal(1_000_000, new FlowchartDiagram { Padding = 1_000_000 }.Padding);
        Assert.Equal(0, new DiagramStyle { StrokeWidth = 0 }.StrokeWidth);
        Assert.Null(new DiagramStyle { StrokeWidth = null }.StrokeWidth);

        Assert.Equal(1_000, new BlockDiagramBlock("a") { Span = 1_000 }.Span);
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new BlockDiagramBlock("a") { Span = 1_001 });
        Assert.Throws<ArgumentOutOfRangeException>("value", () => new BlockDiagramSpace { Span = int.MaxValue });
    }

    [Theory]
    [InlineData("architecture", 2_000)]
    [InlineData("label", 20_000)]
    [InlineData("markdown", 2_000)]
    public void AllocatedMemoryFollowsTheSizeOfTheDiagram(string type, int size)
    {
        // The first call allocates the static data
        Measure(size / 10);
        var small = Measure(size);
        var large = Measure(size * 4);
        Assert.True(large < small * 8, $"{small} bytes for {size} items, and {large} for {size * 4}");

        long Measure(int count)
        {
            Diagram diagram;
            if (type is "architecture")
            {
                var architecture = new ArchitectureDiagram();
                var previous = architecture.AddService("s0");
                for (var i = 1; i < count; i++)
                {
                    var service = architecture.AddService("s" + i);
                    architecture.AddEdge(previous, ArchitectureSide.Right, service, ArchitectureSide.Left);
                    previous = service;
                }

                diagram = architecture;
            }
            else
            {
                var flowchart = new FlowchartDiagram();
                flowchart.AddNode("a", type is "label" ? new string('w', count) : DiagramText.Markdown(string.Concat(Enumerable.Repeat("a *b* ", count))));
                diagram = flowchart;
            }

            var allocated = GC.GetAllocatedBytesForCurrentThread();
            diagram.CreateScene();
            return GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
    }

    [Fact]
    public void GraphWithTooManyLongEdgesIsRejected()
    {
        // A node per rank: no rank is empty, and each edge crosses all of them
        var diagram = new FlowchartDiagram();
        var nodes = Enumerable.Range(0, 1_500).Select(i => diagram.AddNode("n" + i)).ToList();
        for (var i = 1; i < nodes.Count; i++)
        {
            diagram.AddEdge(nodes[i - 1], nodes[i]);
        }

        for (var i = 0; i < 400; i++)
        {
            diagram.AddEdge(nodes[0], nodes[^1]);
        }

        var stopwatch = Stopwatch.StartNew();
        var exception = Assert.Throws<InvalidOperationException>(() => diagram.CreateScene());
        Assert.Contains("too large", exception.Message, StringComparison.Ordinal);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"The layout took {stopwatch.Elapsed}");
    }

    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("HTTP://example.com", true)]
    [InlineData("mailto:a@example.com", true)]
    [InlineData("/relative?a=b:c", true)]
    [InlineData("page#a:b", true)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData("  JaVaScRiPt:alert(1)", false)]
    [InlineData("java\r\n\tscript:alert(1)", false)]
    [InlineData("\u0001javascript:alert(1)", false)]
    [InlineData("java\u0000script:alert(1)", false)]
    [InlineData("data:text/html,<script>alert(1)</script>", false)]
    [InlineData("vbscript:x", false)]
    [InlineData("unknown:x", false)]
    public void OnlySafeLinksAreWritten(string url, bool expected)
    {
        var flowchart = new FlowchartDiagram();
        flowchart.AddNode("a").Link = url;
        flowchart.AddSubgraph("g").Nodes.Add(new FlowchartNode("b") { Link = url });

        var classes = new ClassDiagram();
        classes.AddClass("a").Link = url;

        var c4 = new C4Diagram();
        c4.AddElement("a", C4ElementKind.Person, "a").Link = url;
        c4.AddBoundary("b", "b").Link = url;

        var gantt = new GanttDiagram();
        var task = gantt.AddTask("a");
        task.Start = new DateTime(2024, 1, 1);
        task.End = new DateTime(2024, 1, 2);
        task.Link = url;

        foreach (var diagram in (Diagram[])[flowchart, classes, c4, gantt])
        {
            Assert.Equal(expected, GetLinks(diagram.CreateScene().Root).Any());
            Assert.Equal(expected, diagram.ToSvg().Contains("href", StringComparison.Ordinal));
        }

        static IEnumerable<string> GetLinks(SceneElement element)
        {
            if (element.Hyperlink is { } link)
            {
                yield return link;
            }

            if (element is SceneGroup group)
            {
                foreach (var child in group.Children.SelectMany(GetLinks))
                {
                    yield return child;
                }
            }
        }
    }

    [Fact]
    public void TicketLinkIsWrittenOnlyWhenItIsSafe()
    {
        Assert.Contains("href=\"https://example.com/T-1\"", Create("https://example.com/#TICKET#"), StringComparison.Ordinal);
        Assert.DoesNotContain("href", Create("javascript:alert('#TICKET#')"), StringComparison.Ordinal);
        Assert.DoesNotContain("href", Create("#TICKET#", "javascript:alert(1)"), StringComparison.Ordinal);

        static string Create(string format, string ticket = "T-1")
        {
            var diagram = new KanbanDiagram { TicketLinkFormat = format };
            diagram.AddColumn("c").AddCard("a", "a").Ticket = ticket;
            return diagram.ToSvg();
        }
    }
}
