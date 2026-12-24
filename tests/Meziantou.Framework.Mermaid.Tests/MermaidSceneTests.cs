using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Diagrams.Tests;

namespace Meziantou.Framework.Mermaid.Tests;

/// <summary>Checks where the diagrams draw their elements: nothing is cut by the view box, hidden, or over something else.</summary>
public sealed class MermaidSceneTests
{
    private static readonly string[] Curves = ["basis", "linear", "step", "stepBefore", "stepAfter", "cardinal", "catmullRom", "monotoneX", "monotoneY", "natural", "bumpX", "bumpY"];

    private static SceneInspector Draw(string text) => new(MermaidDocument.Parse(text).Content.CreateScene());

    /// <summary>Draws a text, and checks that all of it is in the view box.</summary>
    private static SceneInspector DrawInside(string text)
    {
        var scene = Draw(text);
        Assert.Null(scene.FindElementOutsideOfScene());
        return scene;
    }

    private static SceneInspector.DrawnText Text(SceneInspector scene, string text) => Assert.Single(scene.Texts, item => item.Text == text);

    private static SceneInspector.DrawnShape Rectangle(SceneInspector scene, string cssClass) => scene.Shapes.First(shape => shape.IsIn(cssClass) && shape.Shape is SceneRectangle);

    public static TheoryData<string, string, string> GroupTitles => new()
    {
        { "flowchart TB\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end", "A quite long title of the subgraph here", "cluster" },
        { "flowchart LR\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end", "A quite long title of the subgraph here", "cluster" },
        { "flowchart BT\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end", "A quite long title of the subgraph here", "cluster" },
        { "flowchart RL\n subgraph s1[\"A quite long title of the subgraph here\"]\n  a[x]\n end", "A quite long title of the subgraph here", "cluster" },
        { "swimlane-beta TB\n subgraph s1[\"A quite long title of the lane here\"]\n  a[x]\n end", "A quite long title of the lane here", "lane" },
        { "stateDiagram-v2\n direction BT\n state \"A quite long title of the state here\" as s {\n  a\n }", "A quite long title of the state here", "composite-state" },
        { "classDiagram\n namespace AVeryLongNameOfTheNamespaceHere {\n  class X\n }", "AVeryLongNameOfTheNamespaceHere", "namespace" },
        { "stateDiagram-v2\n state \"A quite long title of the state here\" as s {\n  a\n }", "A quite long title of the state here", "composite-state" },
        { "erDiagram\n subgraph s1[\"A quite long title of the subgraph here\"]\n  X\n end", "A quite long title of the subgraph here", "cluster" },
        { "architecture-beta\n group g(cloud)[A quite long title of the group here]\n service a(server)[x] in g", "A quite long title of the group here", "group" },
        { "C4Context\n Boundary(b, \"A quite long title of the boundary that is much longer than the only element of it\") {\n  Person(a, \"x\")\n }", "A quite long title of the boundary that is much longer than the only element of it", "boundary" },
    };

    [Theory]
    [MemberData(nameof(GroupTitles))]
    public void TitleWiderThanTheContentOfAGroupIsInItsFrame(string text, string title, string cssClass)
    {
        var scene = DrawInside(text);

        var frame = Rectangle(scene, cssClass).Bounds;
        var words = title.Split(' ');
        var lines = scene.Texts.Where(item => item.Text.Split(' ').All(word => words.Contains(word, StringComparer.Ordinal))).ToList();

        // A long title can be drawn on several lines
        Assert.Equal(title, string.Join(' ', lines.Select(line => line.Text)));
        Assert.All(lines, line => Assert.True(SceneInspector.Contains(frame, line.Bounds), $"The title at {line.Bounds} is outside of its frame at {frame}"));
    }

    [Theory]
    [InlineData("flowchart TB\n subgraph s1[\"A quite long title of the first group\"]\n  a[x]\n end\n subgraph s2[\"A quite long title of the second group\"]\n  b[y]\n end", "cluster")]
    [InlineData("classDiagram\n namespace AVeryLongNameOfTheFirstNamespace {\n  class X\n }\n namespace AVeryLongNameOfTheSecondNamespace {\n  class Y\n }", "namespace")]
    [InlineData("stateDiagram-v2\n state \"A quite long title of the first state\" as s1 {\n  a\n }\n state \"A quite long title of the second state\" as s2 {\n  b\n }", "composite-state")]
    [InlineData("swimlane-beta TB\n subgraph s1[\"A quite long title of the first group\"]\n  a[x]\n end\n subgraph s2[\"A quite long title of the second group\"]\n  b[y]\n end", "lane")]
    [InlineData("architecture-beta\n group g(cloud)[A quite long title of the first group]\n service a(server)[x] in g\n group h(cloud)[A quite long title of the second group]\n service b(server)[y] in h\n a:R -- L:b", "group")]
    [InlineData("flowchart BT\n subgraph s1[\"A quite long title of the first group\"]\n  a[x]\n end\n subgraph s2[\"A quite long title of the second group\"]\n  b[y]\n end", "cluster")]
    public void NeighborGroupsWithLongTitlesDoNotOverlap(string text, string cssClass)
    {
        var scene = DrawInside(text);

        var frames = scene.Shapes.Where(shape => shape.IsIn(cssClass) && shape.Shape is SceneRectangle && shape.Bounds.Height > 40).Select(shape => shape.Bounds).ToList();

        // A frame can have several rectangles; the lanes share a border
        var first = frames[0];
        var second = frames[^1];
        Assert.False(SceneInspector.Contains(first, second), $"There is a single frame at {first}");
        Assert.False(SceneInspector.Intersects(first, second, tolerance: 1.5), $"{first} overlaps {second}");
    }

    [Theory]
    [InlineData("flowchart TB\n subgraph s1[Group]\n  a --> s1\n end")]
    [InlineData("flowchart TB\n subgraph s1[Group]\n  a --> b\n end\n a --> s1")]
    [InlineData("flowchart TB\n subgraph s1[Group]\n  a --> b\n end\n s1 --> a")]
    [InlineData("flowchart LR\n subgraph s1[Group]\n  a --> b\n end\n b <--> s1")]
    [InlineData("flowchart TB\n subgraph s1[Outer]\n  subgraph s2[Inner]\n   a --> b\n  end\n end\n s2 --> s1\n s1 --> a")]
    [InlineData("stateDiagram-v2\n state s {\n  a --> b\n }\n a --> s\n s --> b")]
    public void EdgeBetweenAGroupAndItsContentShowsItsArrowhead(string text)
    {
        var scene = DrawInside(text);

        Assert.Null(scene.FindHiddenArrowhead());
    }

    public static TheoryData<string, string> StackedShapes()
    {
        var result = new TheoryData<string, string>();
        foreach (var direction in (string[])["TB", "BT", "LR", "RL"])
        {
            foreach (var shape in (string[])["processes", "docs", "st-rect", "documents"])
            {
                result.Add(direction, shape);
            }
        }

        return result;
    }

    [Theory]
    [MemberData(nameof(StackedShapes))]
    public void ArrowheadIsOutsideOfTheStackedShapes(string direction, string shape)
    {
        var scene = DrawInside($"flowchart {direction}\n a --> b@{{ shape: {shape}, label: \"Stacked\" }}\n b --> c");

        Assert.Null(scene.FindHiddenArrowhead());
        var sheets = scene.Shapes.Where(item => item.IsIn("node") && item.IsFilled).ToList();
        Assert.HasCount(5, sheets);
        foreach (var marker in scene.Shapes.Where(item => item.HasClass("marker")))
        {
            Assert.All(marker.Outlines[0], point => Assert.DoesNotContain(sheets, sheet => sheet.ContainsDeeply(point, 0.5)));
        }
    }

    public static TheoryData<string> CurveNames => [.. Curves];

    [Theory]
    [MemberData(nameof(CurveNames))]
    public void ArrowheadFollowsTheEndOfTheLine(string curve)
    {
        foreach (var direction in (string[])["TB", "LR"])
        {
            var scene = DrawInside($"---\nconfig:\n  flowchart:\n    curve: {curve}\n---\nflowchart {direction}\n a --> b\n a --> c\n a --> d\n b --> e\n c --> e\n a --> e");

            var edges = scene.Shapes.Where(shape => shape.HasClass("edge-path")).ToList();
            var markers = scene.Shapes.Where(shape => shape.HasClass("marker")).ToList();
            Assert.HasCount(6, edges);
            Assert.HasCount(6, markers);
            foreach (var (edge, marker) in edges.Zip(markers))
            {
                // The base of the arrow is between its second and its third points
                var points = marker.Outlines[0];
                var end = edge.Outlines[^1][^1];
                var middle = (X: (points[1].X + points[2].X) / 2, Y: (points[1].Y + points[2].Y) / 2);
                Assert.True(Distance(end, middle) < 0.5, $"{direction}: the line ends at {end}, and the base of the arrow is at {middle}");

                var before = edge.Outlines[^1].Last(point => Distance(point, end) > 0.2);
                var (lineX, lineY) = ((end.X - before.X) / Distance(before, end), (end.Y - before.Y) / Distance(before, end));
                var (arrowX, arrowY) = ((points[0].X - middle.X) / Distance(points[0], middle), (points[0].Y - middle.Y) / Distance(points[0], middle));
                Assert.True((lineX * arrowX) + (lineY * arrowY) > 0.94, $"{direction}: the line goes to ({lineX}, {lineY}), and the arrow to ({arrowX}, {arrowY})");
            }
        }
    }

    [Theory]
    [InlineData("L", -1, 0)]
    [InlineData("R", 1, 0)]
    [InlineData("T", 0, -1)]
    [InlineData("B", 0, 1)]
    public void ArchitectureEdgeBetweenTheSameSidesGoesAroundTheIcons(string side, int outsideX, int outsideY)
    {
        foreach (var layout in (string[])["a:R -- L:b", "a:B -- T:b"])
        {
            var scene = DrawInside($"architecture-beta\n service a(server)[A]\n service b(server)[B]\n {layout}\n a:{side} --> {side}:b");

            // The icons are square, and the last edge is the one between the same sides
            var icons = scene.Shapes.Where(shape => shape.IsIn("service") && shape.Shape is SceneRectangle && shape.Bounds.Width > 60).ToList();
            Assert.HasCount(2, icons);
            var edge = scene.Shapes.Last(shape => shape.IsIn("edge") && !shape.HasClass("marker"));
            foreach (var point in Sample(edge))
            {
                Assert.DoesNotContain(icons, icon => icon.ContainsDeeply(point, 1.5));
            }

            var marker = scene.Shapes.Last(shape => shape.HasClass("marker")).Outlines[0];
            var middle = (X: (marker[1].X + marker[2].X) / 2, Y: (marker[1].Y + marker[2].Y) / 2);
            Assert.Equal(-outsideX, GetSign(marker[0].X - middle.X));
            Assert.Equal(-outsideY, GetSign(marker[0].Y - middle.Y));
        }
    }

    [Theory]
    [InlineData("stateDiagram-v2\n direction LR\n a --> b\n b --> c\n note right of b: a note", 1)]
    [InlineData("stateDiagram-v2\n direction LR\n a --> b\n b --> c\n note left of b: a note\n note right of b: another", 2)]
    [InlineData("stateDiagram-v2\n a --> b\n b --> c\n b --> d\n e --> b\n note right of b\n  one\n  two\n  three\n  four\n  five\n end note", 1)]
    [InlineData("stateDiagram-v2\n direction BT\n a --> b\n b --> c\n b --> d\n e --> b\n note left of b\n  one\n  two\n  three\n  four\n  five\n end note", 1)]
    [InlineData("stateDiagram-v2\n state Group {\n  b --> c\n }\n note right of b: a note of the state that is inside\n Group --> b", 1)]
    [InlineData("stateDiagram-v2\n state Group {\n  a --> b\n }\n note right of b: a note of the state that is inside\n b --> Group", 1)]
    [InlineData("stateDiagram-v2\n direction LR\n state Group {\n  b --> c\n }\n note right of b: a note\n note left of c: another note\n Group --> c\n c --> Group", 2)]
    public void TransitionsDoNotCrossTheNotesOfAState(string text, int count)
    {
        var scene = DrawInside(text);

        var notes = scene.Shapes.Where(shape => shape.IsIn("note") && shape.IsFilled).ToList();
        Assert.HasCount(count, notes);
        foreach (var edge in scene.Shapes.Where(shape => shape.IsIn("transition")))
        {
            Assert.All(Sample(edge), point => Assert.DoesNotContain(notes, note => note.ContainsDeeply(point, 0.5)));
        }
    }

    [Theory]
    [InlineData("swimlane-beta TB\n subgraph l1[One]\n  a --> b --> c\n  a -- skipped --> c\n end", "skipped")]
    [InlineData("swimlane-beta LR\n subgraph l1[One]\n  a --> b --> c\n  c -- back --> a\n end", "back")]
    [InlineData("swimlane-beta TB\n subgraph l1[One]\n  a --> b --> c --> d\n  a -- first --> c\n  b -- second --> d\n  a -- third --> d\n end", "third")]
    [InlineData("swimlane-beta TB\n subgraph l1[One]\n  a --> b --> c\n end\n subgraph l2[Two]\n  d --> e\n end\n a -- far --> e\n d --> c\n c -- up --> a", "up")]
    public void SwimlaneEdgeGoesAroundTheNodesOfItsLane(string text, string label)
    {
        var scene = DrawInside(text);

        Assert.Null(scene.FindHiddenArrowhead());
        var nodes = scene.Shapes.Where(shape => shape.IsIn("node") && shape.IsFilled).ToList();
        foreach (var edge in scene.Shapes.Where(shape => shape.HasClass("edge-path")))
        {
            Assert.All(Sample(edge), point => Assert.DoesNotContain(nodes, node => node.ContainsDeeply(point, 1)));
        }

        var bounds = Text(scene, label).Bounds;
        Assert.DoesNotContain(nodes, node => SceneInspector.Intersects(node.Bounds, bounds));
    }

    [Theory]
    [MemberData(nameof(CurveNames))]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "The diagrams must be the same for each run")]
    public void RandomFlowchartsAreInsideOfTheirScene(string curve)
    {
        var random = new Random(8095);
        for (var i = 0; i < 40; i++)
        {
            var nodeCount = random.Next(2, 9);
            var text = $"---\nconfig:\n  flowchart:\n    curve: {curve}\n---\nflowchart {(i % 2 is 0 ? "TB" : "LR")}\n";
            for (var edge = random.Next(2, 14); edge > 0; edge--)
            {
                text += $" n{random.Next(nodeCount)} {(random.Next(4) is 0 ? "-- a label -->" : "-->")} n{random.Next(nodeCount)}\n";
            }

            text += $" n0 --> n1\n style n{random.Next(2)} stroke-width:{random.Next(1, 50)}px\n linkStyle 0 stroke-width:{random.Next(1, 30)}px\n";
            var problem = Draw(text).FindElementOutsideOfScene();
            if (problem is not null)
            {
                Assert.Fail(problem + "\n" + text);
            }
        }
    }

    [Fact]
    public void ThickBorderIsInsideOfTheScene()
    {
        DrawInside("flowchart TB\n a[Thick] --> b\n style a stroke-width:40px");
        DrawInside("flowchart TB\n a{Thick} --> b\n style a stroke-width:40px");
        DrawInside("classDiagram\n class A\n style A stroke-width:60px");
        DrawInside("stateDiagram-v2\n a --> b\n classDef thick stroke-width:60px\n class a thick");
    }

    private static readonly string LongText = string.Join(' ', Enumerable.Repeat("a long text", 12));

    public static TheoryData<string> LongTexts => new()
    {
        $"kanban\n  todo[{LongText}]\n    a[{LongText}]@{{ ticket: PROJECT-1234567890, assigned: 'Someone with a rather long name' }}\n    b[b]@{{ ticket: ABCDEFGHIJKLMNOPQRSTUVWXYZ-1234567890, priority: 'High' }}",
        $"packet\n0-0: \"reserved field\"\n1-3: \"{LongText}\"\n4-70: \"{LongText}\"\n71-71: \"last\"",
        "cynefin-beta\ncomplex\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"  \"{(i is 0 ? LongText : "item " + i)}\"\n")) + "chaotic\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"  \"{LongText} {i}\"\n")) + $"chaotic --> complex : \"{LongText}\"\n",
        $"eventmodeling\ntf 01 ui {new string('N', 40)}.Screen\ntf 02 cmd Do {{ {string.Join(' ', Enumerable.Repeat(LongText, 60))} }}\ntf 03 evt Orders.Done\n",
        $"journey\n title {LongText}\n section {LongText}\n  {LongText}: 5: {string.Join(", ", Enumerable.Range(0, 30).Select(i => "Actor " + i))}\n  Short: 1: {LongText}",
        $"timeline\n title {LongText}\n section {LongText}\n  {LongText} : {LongText} : short\n  2004 : {LongText}",
        $"timeline TD\n section {LongText}\n  {LongText} : {LongText} : short\n  2004 : {LongText}",
        $"ishikawa-beta\n    {LongText}\n        {LongText}\n            {LongText} 1\n                {LongText} 2\n            {LongText} 3\n        Other\n            {LongText} 4\n            {LongText} 5",
        "gitGraph TB:\n commit\n branch a-long-name-of-a-branch\n commit\n branch b\n commit\n branch another-long-name-of-a-branch\n commit",
        "gitGraph BT:\n commit\n branch a-long-name-of-a-branch\n commit\n branch b\n commit\n branch another-long-name-of-a-branch\n commit",
        "gitGraph\n commit\n branch a-long-name-of-a-branch\n commit tag: \"a very long tag of a commit\"",
        $"venn-beta\n set A[\"{LongText}\"]\n set B[\"b\"]\n union A,B[\"{LongText}\"]",
        "venn-beta\n set " + string.Join("\n set ", Enumerable.Range(0, 8).Select(i => $"S{i}[\"a label of the set {i}\"]")),
        $"wardley-beta\ntitle {LongText}\nsize [600, 400]\ncomponent A [0.5, 0.5]\nannotations [0.9, 0.9]\nannotation 1,[0.4, 0.4] \"{LongText} {LongText}\"\nannotation 2,[0.3, 0.4] \"{LongText} {LongText}\"",
        $"sequenceDiagram\n participant A as {LongText}\n A->>B: {LongText}\n B->>B: {LongText}\n Note left of A: {LongText}\n loop {LongText}\n  A->>B: x\n end",
        $"treeView-beta\n    \"{LongText}\"\n        \"{LongText}\"",
        $"gantt\n title {LongText}\n dateFormat YYYY-MM-DD\n section {LongText}\n  {LongText} :a, 2024-01-01, 1d\n  {LongText} :b, 2024-01-10, 1d",
        $"usecase-beta\n actor A(\"{LongText}\")\n B(\"{LongText}\")\n A --> B",
        $"requirementDiagram\n requirement r {{\n  id: 1\n  text: {LongText}\n }}",
        $"mindmap\n  root(({LongText}))\n    a[{LongText}]\n    b({LongText})\n    c)){LongText}((\n    d){LongText}(\n    e{{{{{LongText}}}}}",
    };

    [Theory]
    [MemberData(nameof(LongTexts))]
    public void LongTextsAreInsideOfTheScene(string text)
    {
        DrawInside(text);
    }

    [Fact]
    public void KanbanAssigneeDoesNotCoverTheTicket()
    {
        var scene = DrawInside("kanban\n  todo[To do]\n    a[Task]@{ ticket: PROJECT-1234567890, assigned: 'Someone with a long name' }");

        AssertNoOverlap(scene.Texts);
    }

    [Fact]
    public void CynefinItemsThatDoNotFitAreCounted()
    {
        var scene = DrawInside("cynefin-beta\ncomplex\n" + string.Concat(Enumerable.Range(0, 20).Select(i => $"  \"item {i}\"\n")));

        var visible = scene.Texts.Count(text => text.Text.StartsWith("item ", StringComparison.Ordinal));
        Text(scene, $"+{20 - visible} more");
        Assert.True(visible is > 0 and < 20);
        AssertNoOverlap(scene.Texts);
    }

    [Fact]
    public void BranchNamesOfAVerticalGitGraphDoNotOverlap()
    {
        foreach (var direction in (string[])["TB", "BT"])
        {
            var scene = DrawInside($"gitGraph {direction}:\n commit\n branch a-long-name-of-a-branch\n commit\n branch b\n commit\n branch another-long-name-of-a-branch\n commit");

            var boxes = scene.Shapes.Where(shape => shape.HasClass("branch-label-background")).Select(shape => shape.Bounds).ToList();
            Assert.HasCount(4, boxes);
            for (var i = 1; i < boxes.Count; i++)
            {
                Assert.True(boxes[i].X >= boxes[i - 1].Right, $"{boxes[i]} overlaps {boxes[i - 1]}");
            }
        }
    }

    [Fact]
    public void TimelineAxisIsBetweenThePeriodsAndTheEvents()
    {
        var scene = DrawInside($"timeline\n  {LongText} : an event");

        var period = scene.Shapes.First(shape => shape.IsIn("period")).Bounds;
        var axis = scene.Shapes.Single(shape => shape.Shape is SceneLine { StrokeWidth: 4 }).Bounds;
        var item = scene.Shapes.First(shape => shape.IsIn("event")).Bounds;
        Assert.True(period.Bottom < axis.Y && axis.Bottom < item.Y, $"The period is at {period}, the axis at {axis}, and the event at {item}");
    }

    [Fact]
    public void JourneyTextsAreInTheirBoxes()
    {
        var scene = DrawInside($"journey\n section Work\n  a name of a task that takes at least five lines in its box of a width of 150 pixels because it is long: 5: {string.Join(", ", Enumerable.Range(0, 30).Select(i => "A" + i))}");

        var box = scene.Shapes.Single(shape => shape.IsIn("task") && shape.Shape is SceneRectangle).Bounds;
        var texts = scene.Texts.Where(text => text.IsIn("task")).ToList();
        Assert.HasCountGreaterThanOrEqual(4, texts);
        Assert.All(texts, text => Assert.True(SceneInspector.Contains(box, text.Bounds)));
        var dots = scene.Shapes.Where(shape => shape.IsIn("task") && !shape.IsIn("face") && shape.Shape is SceneCircle).ToList();
        Assert.HasCount(30, dots);
        Assert.All(dots, dot => Assert.True(dot.Bounds.X >= box.X && dot.Bounds.Right <= box.Right + 1.5, $"The dot at {dot.Bounds} is outside of the box at {box}"));
        Assert.All(texts, text => Assert.True(text.Bounds.Y >= dots[0].Bounds.Bottom - 2, $"The text at {text.Bounds} is under the dots"));
    }

    [Fact]
    public void IshikawaTextsOfSeveralLinesDoNotOverlap()
    {
        var scene = DrawInside("ishikawa-beta\n    Problem\n        Process\n            Missing documentation of the procedures\n            No review of the settings before the session\n                A reason that is long too in this place\n            Another one\n        People\n            No review of the settings before the session\n            Missing documentation of the procedures");

        AssertNoOverlap(scene.Texts);
    }

    [Fact]
    public void WardleyAnnotationsOfSeveralLinesDoNotOverlap()
    {
        var scene = DrawInside($"wardley-beta\nsize [600, 400]\ncomponent A [0.9, 0.1]\nannotations [0.5, 0.2]\nannotation 1,[0.95, 0.4] \"{LongText}\"\nannotation 2,[0.95, 0.8] \"{LongText}\"");

        var texts = scene.Texts.Where(text => text.IsIn("wardley-annotations-box")).ToList();
        Assert.HasCountGreaterThanOrEqual(4, texts);
        AssertNoOverlap(texts);
        var box = Rectangle(scene, "wardley-annotations-box").Bounds;
        Assert.All(texts, text => Assert.True(SceneInspector.Contains(box, text.Bounds), $"{text} is outside of {box}"));
    }

    [Fact]
    public void EventModelingBoxesContainTheirTextsAndLeaveTheNamesOfTheSwimlanes()
    {
        var scene = DrawInside($"eventmodeling\ntf 01 ui {new string('N', 30)}.Screen\ntf 02 cmd Do {{ {string.Join(' ', Enumerable.Repeat(LongText, 60))} }}\ntf 03 evt Orders.Done\n");

        var boxes = scene.Shapes.Where(shape => shape.IsIn("em-box")).ToList();
        Assert.HasCount(3, boxes);
        Assert.All(scene.Texts.Where(text => text.IsIn("em-box")), text => Assert.Contains(boxes, box => SceneInspector.Contains(box.Bounds, text.Bounds)));
        Assert.All(scene.Texts.Where(text => text.IsIn("em-swimlane")), text => Assert.DoesNotContain(boxes, box => SceneInspector.Intersects(box.Bounds, text.Bounds)));
    }

    [Theory]
    [InlineData("loop a\n opt b\n  alt c\n   A->>B: x\n  end\n end\nend")]
    [InlineData("loop a\n A->>B: x\n opt a condition with a label that is much longer than the two participants of the block\n  B->>C: y\n end\nend")]
    [InlineData("loop a\n Note left of A: a note\n opt b\n  Note right of C: another note that is long\n end\n par d\n  B->>B: a message to itself with a long text\n and e\n  A->>C: z\n end\nend")]
    [InlineData("rect rgb(0, 255, 0)\n loop a\n  rect rgb(255, 0, 0)\n   opt b\n    A->>C: x\n   end\n  end\n end\nend")]
    public void SequenceBlockContainsItsNestedBlocks(string steps)
    {
        var scene = DrawInside("sequenceDiagram\nparticipant A\nparticipant B\nparticipant C\n" + steps);

        // The frames in the order of their height: each one that starts inside another one also ends inside it
        var frames = scene.Shapes.Where(shape => shape.IsIn("block") && shape.Shape is SceneRectangle && shape.Bounds.Height > 25).Select(shape => shape.Bounds).ToList();
        Assert.HasCountGreaterThanOrEqual(2, frames);
        for (var i = 0; i < frames.Count; i++)
        {
            for (var j = 0; j < frames.Count; j++)
            {
                if (i != j && SceneInspector.Intersects(frames[i], frames[j]))
                {
                    Assert.True(SceneInspector.Contains(frames[i], frames[j]) || SceneInspector.Contains(frames[j], frames[i]), $"{frames[i]} crosses {frames[j]}");
                }
            }
        }
    }

    [Fact]
    public void SequenceBoxesWithLongTitlesDoNotOverlap()
    {
        var scene = DrawInside("""
            sequenceDiagram
            box lightblue A box with a very long title that is wider than its content
            participant A
            end
            box pink Another box with a very long title that is wider than its content
            participant B
            end
            participant C
            A->>B: hi
            """);

        var boxes = scene.Shapes.Where(shape => shape.IsIn("box") && shape.Shape is SceneRectangle).Select(shape => shape.Bounds).ToList();
        Assert.HasCount(2, boxes);
        Assert.False(SceneInspector.Intersects(boxes[0], boxes[1]));
        var heads = scene.Shapes.Where(shape => shape.IsIn("participant") && shape.IsFilled).Select(shape => shape.Bounds).ToList();
        Assert.HasCount(2, heads.Where(head => SceneInspector.Contains(boxes[0], head)));
        Assert.HasCount(2, heads.Where(head => SceneInspector.Contains(boxes[1], head)));
        Assert.HasCount(4, heads.Where(head => boxes.Any(box => SceneInspector.Intersects(box, head))));
    }

    [Fact]
    public void MindmapNodesDoNotOverlap()
    {
        string[] shapes = ["[{0}]", "({0})", "(({0}))", "){0}(", ")){0}((", "{{{{{0}}}}}", "{0}"];
        foreach (var first in shapes)
        {
            foreach (var second in shapes)
            {
                for (var lines = 1; lines <= 5; lines++)
                {
                    var label = string.Join("<br/>", Enumerable.Repeat("some text", lines));
                    var text = "mindmap\n  root((Root))\n" + string.Concat(Enumerable.Range(0, 6).Select(i => $"    n{i}{Format(i % 2 is 0 ? first : second, label)}\n      m{i}{Format(second, label)}\n"));
                    var scene = Draw(text);

                    Assert.Null(scene.FindElementOutsideOfScene());
                    var nodes = scene.Shapes.Where(shape => shape.IsIn("mindmap-node") && shape.IsFilled).ToList();
                    Assert.HasCount(13, nodes);
                    for (var i = 0; i < nodes.Count; i++)
                    {
                        for (var j = i + 1; j < nodes.Count; j++)
                        {
                            Assert.False(SceneInspector.Intersects(nodes[i].Bounds, nodes[j].Bounds), $"{nodes[i].Bounds} overlaps {nodes[j].Bounds}\n{text}");
                        }
                    }
                }
            }
        }

        static string Format(string shape, string label) => shape is "{0}" ? string.Empty : string.Format(CultureInfo.InvariantCulture, shape, label);
    }

    [Theory]
    [InlineData("flowchart TB\n a[x]\n click a href \"{0}\"")]
    [InlineData("classDiagram\n class A\n click A href \"{0}\"")]
    [InlineData("C4Context\n Person(a, \"A\", $link=\"{0}\")")]
    [InlineData("gantt\n dateFormat YYYY-MM-DD\n T :a, 2024-01-01, 1d\n click a href \"{0}\"")]
    public void ScriptLinksAreNotWritten(string format)
    {
        foreach (var url in (string[])["javascript:alert(1)", " JavaScript:alert(1)", "java\tscript:alert(1)", "\u0001javascript:alert(1)", "data:text/html,x", "vbscript:x"])
        {
            var svg = GetSvg(string.Format(CultureInfo.InvariantCulture, format, url));
            Assert.DoesNotContain("href", svg, StringComparison.Ordinal);
        }

        foreach (var url in (string[])["https://example.com/a?b=c", "http://example.com", "mailto:a@example.com", "/page", "page#fragment"])
        {
            var svg = GetSvg(string.Format(CultureInfo.InvariantCulture, format, url));
            Assert.Contains($"href=\"{url}\"", svg, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(125)]
    [InlineData(250)]
    public void ManyLongParallelEdgesAreRenderedInBoundedMemory(int count)
    {
        var builder = new System.Text.StringBuilder("flowchart TB\n");
        for (var i = 1; i <= count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"n{i - 1} {new string('-', 101)}> n{i}\n");
        }

        for (var i = 0; i < count; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"n0 --> n{count}\n");
        }

        var content = MermaidDocument.Parse(builder.ToString()).Content;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var scene = content.CreateScene();
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.True(scene.Height > 100 * 50 * count, $"The edges are {scene.Height} pixels long");
        Assert.InRange(allocated, 0, 1_000_000_000);
    }

    [Fact]
    public void PacketFieldWithManyRowsIsRejected()
    {
        MermaidDocument.Parse("packet\n0-319999: \"a\"\n", new MermaidParseOptions { MaxNodes = 10_000 });
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse("packet\n0-319999: \"a\"\n"));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse($"packet\n0-31999: \"{new string('x', 20_000)}\"\n"));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse($"packet\n0-319999: \"{new string('x', 20_000)}\"\n"));

        // The 2,000 rows of the default limits, with labels of a usual length
        var svg = GetSvg($"packet\n0-63999: \"{new string('x', 100)}\"\n");
        Assert.InRange(svg.Length, 1, 3_000_000);
    }

    [Fact]
    public void JsonTableIsBounded()
    {
        const int Count = 4_000;
        var json = "{ \"" + new string('k', 5 * Count) + "\": [" + string.Join(',', Enumerable.Repeat("[1]", Count)) + "] }";
        var svg = GetSvg("usecase-beta\njson t@" + json);

        Assert.InRange(svg.Length, 1, 3_000_000);
        Assert.Contains(">+3000 more<", svg, StringComparison.Ordinal);
    }

    private static string GetSvg(string text) => ((Diagram)MermaidDocument.Parse(text).Content).ToSvg();

    private static int GetSign(double value) => Math.Abs(value) < 0.001 ? 0 : Math.Sign(value);

    private static double Distance((double X, double Y) a, (double X, double Y) b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    /// <summary>Returns points of the lines of a shape, a pixel apart at most.</summary>
    private static IEnumerable<(double X, double Y)> Sample(SceneInspector.DrawnShape shape)
    {
        foreach (var outline in shape.Outlines)
        {
            for (var i = 1; i < outline.Length; i++)
            {
                var steps = (int)Math.Ceiling(Distance(outline[i - 1], outline[i])) + 1;
                for (var step = 0; step <= steps; step++)
                {
                    var t = step / (double)steps;
                    yield return (outline[i - 1].X + ((outline[i].X - outline[i - 1].X) * t), outline[i - 1].Y + ((outline[i].Y - outline[i - 1].Y) * t));
                }
            }
        }
    }

    private static void AssertNoOverlap(List<SceneInspector.DrawnText> texts)
    {
        for (var i = 0; i < texts.Count; i++)
        {
            for (var j = i + 1; j < texts.Count; j++)
            {
                Assert.False(SceneInspector.Intersects(texts[i].Bounds, texts[j].Bounds, tolerance: 1), $"'{texts[i].Text}' at {texts[i].Bounds} overlaps '{texts[j].Text}' at {texts[j].Bounds}");
            }
        }
    }
}
