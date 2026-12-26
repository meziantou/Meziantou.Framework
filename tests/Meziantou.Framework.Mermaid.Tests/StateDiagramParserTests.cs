using System.Globalization;

namespace Meziantou.Framework.Mermaid.Tests;

public sealed class StateDiagramParserTests
{
    private static StateDiagram Parse(string text) => (StateDiagram)MermaidDocument.Parse(text).Content;

    [Fact]
    public void StatesAndTransitions()
    {
        #region Mermaid_StateDiagram
        var diagram = (StateDiagram)MermaidDocument.Parse("""
            stateDiagram-v2
                [*] --> Still
                Still --> Moving : push
                Moving --> Still
                Moving --> Crash
                Crash --> [*]
            """).Content;
        #endregion

        Assert.Equal([StateKind.Start, StateKind.Normal, StateKind.Normal, StateKind.Normal, StateKind.End], diagram.States.Select(state => state.Kind));
        Assert.Equal("push", diagram.Transitions[1].Label?.Text);
        Assert.HasCount(5, diagram.Transitions);
    }

    [Fact]
    public void Declarations()
    {
        var diagram = Parse("""
            stateDiagram
                state "A long description" as s1
                s2 : First line
                s2 : Second line
                state choice <<choice>>
                state fork <<fork>>
                state join <<join>>
                s3:::warm --> s4 %% a comment
                class s1, s2 cold
                style s4 fill:#f00
            """);
        Assert.Equal("A long description", diagram.Find("s1")?.Label?.Text);
        Assert.Equal("First line\nSecond line", diagram.Find("s2")?.Label?.Text);
        Assert.Equal((StateKind.Choice, StateKind.Fork, StateKind.Join), (diagram.Find("choice")!.Kind, diagram.Find("fork")!.Kind, diagram.Find("join")!.Kind));
        Assert.Equal(["warm"], diagram.Find("s3")!.CssClasses);
        Assert.Equal(["cold"], diagram.Find("s1")!.CssClasses);
        Assert.Equal(["cold"], diagram.Find("s2")!.CssClasses);
        Assert.Equal((SceneColor)"#ff0000", diagram.Find("s4")!.Style?.Fill);
    }

    [Fact]
    public void CompositeStatesAndRegions()
    {
        var diagram = Parse("""
            stateDiagram-v2
                [*] --> Active
                state Active {
                    direction LR
                    [*] --> A
                    A --> [*]
                    --
                    [*] --> B
                }
            """);
        var active = diagram.Find("Active")!;
        Assert.Equal(DiagramDirection.LeftToRight, active.Direction);
        Assert.HasCount(2, active.Regions);
        Assert.Equal([StateKind.Start, StateKind.Normal, StateKind.End], active.Regions[0].States.Select(state => state.Kind));
        Assert.Equal([StateKind.Start, StateKind.Normal], active.Regions[1].States.Select(state => state.Kind));

        // Each region has its own start state
        Assert.NotSame(active.Regions[0].States[0], active.Regions[1].States[0]);
        Assert.NotSame(diagram.States[0], active.Regions[0].States[0]);
    }

    [Fact]
    public void Notes()
    {
        var diagram = Parse("""
            stateDiagram-v2
                State1
                note right of State1
                    Important information!
                    On two lines.
                end note
                note left of State1 : A short note
            """);
        Assert.Equal(("Important information!\nOn two lines.", StateNotePosition.Right), (diagram.Notes[0].Text.Text, diagram.Notes[0].Position));
        Assert.Equal(("A short note", StateNotePosition.Left), (diagram.Notes[1].Text.Text, diagram.Notes[1].Position));
    }

    [Theory]
    [InlineData("stateDiagram\nstate A {\nB", "The composite state 'A' is not closed by '}'.")]
    [InlineData("stateDiagram\n}", "(2, 1): '}' closes no composite state.")]
    [InlineData("stateDiagram\n--", "(2, 1): '--' separates the regions of a composite state.")]
    [InlineData("stateDiagram\nstate A <<maybe>>", "(2, 9): 'maybe' is not a kind of state")]
    [InlineData("stateDiagram\nnote over A : x", "(2, 6): 'left of' or 'right of' is expected.")]
    [InlineData("stateDiagram\nnote left of A\ntext", "(2, 1): The note is not closed by 'end note'.")]
    [InlineData("stateDiagram\n[*] --> A\nclass [*]/start c", "(3, 1): '[*]/start' is not a valid state identifier.")]
    [InlineData("stateDiagram\nA --> [*]\nclass [*]/end c}", "(3, 1): '[*]/end' is not a valid state identifier.")]
    [InlineData("stateDiagram\nA --> ", "(2, 7): Unexpected 'end of text': a state is expected.")]
    public void InvalidStateDiagrams(string text, string expected)
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Write()
    {
        var diagram = new StateDiagram { Direction = DiagramDirection.LeftToRight };
        var start = diagram.AddState("s", kind: StateKind.Start);
        var composite = diagram.AddState("Composite", "The composite");
        composite.Direction = DiagramDirection.TopToBottom;
        var inner = composite.AddState("Inner", "First\nSecond");
        var innerStart = composite.AddState("innerStart", kind: StateKind.Start);
        composite.Regions.Add(new StateDiagramRegion());
        var other = composite.AddState("Other");
        var choice = diagram.AddState("Choice", kind: StateKind.Choice);
        diagram.AddTransition(start, composite);
        diagram.AddTransition(innerStart, inner, "go; now");
        diagram.AddTransition(inner, other);
        diagram.AddTransition(composite, choice, "a < b");
        diagram.AddNote(choice, "line 1\nline 2", StateNotePosition.Left);
        diagram.ClassDefinitions["hot"] = new DiagramStyle { Fill = (SceneColor)"#f00" };
        other.CssClasses.Add("hot");
        other.Style = new DiagramStyle { Stroke = SceneColor.Black };

        var text = MermaidWriter.Write(diagram);
        var parsed = MermaidDocument.Parse(text);
        Assert.Equal(text, MermaidWriter.Write(parsed.Content));
        var result = (StateDiagram)parsed.Content;
        var resultComposite = result.Find("Composite")!;
        Assert.Equal("The composite", resultComposite.Label?.Text);
        Assert.HasCount(2, resultComposite.Regions);
        Assert.Equal("First\nSecond", result.Find("Inner")!.Label?.Text);
        Assert.Equal(StateKind.Start, result.Transitions.Single(transition => transition.Label?.Text == "go; now").From.Kind);
        Assert.Equal("a < b", result.Transitions[^1].Label?.Text);
        Assert.Equal("line 1\nline 2", Assert.Single(result.Notes).Text.Text);
        Assert.Equal(["hot"], result.Find("Other")!.CssClasses);
    }

    [Fact]
    public void StateNamedRootHasItsOwnStartAndEnd()
    {
        var diagram = (StateDiagram)MermaidDocument.Parse("""
            stateDiagram-v2
            [*] --> root
            state root {
            [*] --> a
            a --> [*]
            }
            root --> [*]
            """).Content;
        var root = diagram.Find("root")!;
        Assert.Equal([StateKind.Start, StateKind.Normal, StateKind.End], diagram.States.Select(state => state.Kind));
        Assert.Equal([StateKind.Start, StateKind.Normal, StateKind.End], Assert.Single(root.Regions).States.Select(state => state.Kind));
        Assert.HasCount(4, diagram.EnumerateStates().Where(state => state.Kind is not StateKind.Normal).Distinct());
        var written = MermaidWriter.Write(diagram);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Theory]
    [InlineData("state f [[fork]]", StateKind.Fork)]
    [InlineData("state f [[join]]", StateKind.Join)]
    [InlineData("state f [[choice]]", StateKind.Choice)]
    public void KindsBetweenDoubleBrackets(string statement, StateKind expected)
    {
        Assert.Equal(expected, ((StateDiagram)MermaidDocument.Parse("stateDiagram-v2\n" + statement).Content).Find("f")!.Kind);
    }

    [Theory]
    [InlineData("click A \"https://example.com\" \"Tip\"", 1)]
    [InlineData("click A href \"https://example.com\"", 1)]
    [InlineData("hide empty description", 0)]
    [InlineData("scale 350 width", 0)]
    [InlineData("note \"floating\" as N1", 1)]
    [InlineData("# a comment", 0)]
    public void StatementsWithoutEquivalent(string statement, int warnings)
    {
        var document = MermaidDocument.Parse("stateDiagram-v2\nA --> B # comment\n" + statement + "\nB --> C");
        Assert.Equal(["A", "B", "C"], ((StateDiagram)document.Content).States.Select(state => state.Id));
        Assert.HasCount(warnings, document.Warnings);
    }

    [Fact]
    public void CompositeStateOnOneLineAndIdentifierWithSlash()
    {
        var diagram = (StateDiagram)MermaidDocument.Parse("stateDiagram-v2\nstate A { B --> C }\nStill/Moving --> X").Content;
        Assert.Equal(["B", "C"], Assert.Single(diagram.Find("A")!.Regions).States.Select(state => state.Id));
        Assert.Equal("Still/Moving", diagram.Transitions[^1].From.Id);
    }

    [Fact]
    public void PercentSignsInTexts()
    {
        var diagram = (StateDiagram)MermaidDocument.Parse("stateDiagram-v2\n%% comment\nA --> B : 50%% done\nA : 10%%20\nB --> C %% comment").Content;
        Assert.Equal(["50%% done", null], diagram.Transitions.Select(transition => transition.Label?.Text));
        Assert.Equal("10%%20", diagram.Find("A")!.Label?.Text);
        var written = MermaidWriter.Write(diagram);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Fact]
    public void ReopenedStatesCountInTheDepth()
    {
        static string Create(int count) => "stateDiagram-v2\n" + string.Concat(Enumerable.Range(0, count - 1).Select(i => string.Create(CultureInfo.InvariantCulture, $"state s{i} {{\nstate s{i + 1} {{\nx{i}\n}}\n}}\n")));
        Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(Create(33)));
        Assert.Contains(">x30<", ((StateDiagram)MermaidDocument.Parse(Create(32)).Content).ToSvg(), StringComparison.Ordinal);
    }

    [Fact]
    public void LabelOfAStartStateOfSeveralTransitionsIsWrittenOnce()
    {
        // The start state is in no region
        var diagram = new StateDiagram();
        var start = new StateDiagramState("s", "go", StateKind.Start);
        diagram.Transitions.Add(new StateTransition(start, diagram.AddState("a")));
        diagram.Transitions.Add(new StateTransition(start, diagram.AddState("b")));
        var result = (StateDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content;
        Assert.Equal("go", result.Transitions[0].From.Label?.Text);
        Assert.Same(result.Transitions[0].From, result.Transitions[1].From);
    }

    [Fact]
    public void WriteRejectsTheSpecialStatesOfMermaidInOtherPlaces()
    {
        var toStart = new StateDiagram();
        toStart.AddTransition(toStart.AddState("b"), toStart.AddState("start", kind: StateKind.Start));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(toStart));

        var lonely = new StateDiagram();
        lonely.AddState("end", kind: StateKind.End);
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(lonely));

        var two = new StateDiagram();
        var b = two.AddState("b");
        two.AddTransition(two.AddState("start1", kind: StateKind.Start), b);
        two.AddTransition(two.AddState("start2", kind: StateKind.Start), b);
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(two));
    }

    [Fact]
    public void WriteRejectsTheEmptyLabels()
    {
        // The state is drawn without text, and Mermaid would show its identifier
        var diagram = new StateDiagram();
        diagram.AddState("a", string.Empty);
        Assert.Throws<ArgumentException>("state", () => MermaidWriter.Write(diagram));
        diagram.States[0].Label = null;
        MermaidWriter.Write(diagram);
        diagram.AddState("choice", string.Empty, StateKind.Choice);
        MermaidWriter.Write(diagram);
    }
}
