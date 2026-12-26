namespace Meziantou.Framework.Mermaid.Tests;

public sealed class SequenceDiagramParserTests
{
    private static SequenceDiagram Parse(string text) => (SequenceDiagram)MermaidDocument.Parse(text).Content;

    [Fact]
    public void ParticipantsAndMessages()
    {
        #region Mermaid_SequenceDiagram
        var diagram = (SequenceDiagram)MermaidDocument.Parse("""
            sequenceDiagram
                actor Customer
                participant Shop as Web shop
                participant Bank@{ "type": "database" }
                Customer->>+Shop: Place order
                alt card accepted
                    Shop->>Bank: Charge card
                    Bank-->>Shop: Approved
                else card declined
                    Shop-)Customer: Ask for another card
                end
                Shop-->>-Customer: Order confirmed
                Note over Customer,Bank: One order, one payment
            """).Content;
        #endregion

        Assert.Equal([SequenceParticipantKind.Actor, SequenceParticipantKind.Participant, SequenceParticipantKind.Database], diagram.Participants.Select(participant => participant.Kind));
        Assert.Equal("Web shop", diagram.Find("Shop")!.Label?.Text);
        var order = (SequenceMessage)diagram.Steps[0];
        Assert.Equal((SequenceLineStyle.Solid, SequenceArrowHead.Arrow, true), (order.LineStyle, order.EndArrowHead, order.ActivatesReceiver));
        var alternative = (SequenceBlock)diagram.Steps[1];
        Assert.Equal((SequenceBlockKind.Alternative, 2, "card declined"), (alternative.Kind, alternative.Sections.Count, alternative.Sections[1].Label?.Text));
        Assert.Equal(SequenceArrowHead.OpenArrow, ((SequenceMessage)alternative.Sections[1].Steps[0]).EndArrowHead);
        Assert.True(((SequenceMessage)diagram.Steps[2]).DeactivatesSender);
        var note = (SequenceNote)diagram.Steps[3];
        Assert.Equal((SequenceNotePosition.Over, 2), (note.Position, note.Participants.Count));
    }

    [Theory]
    [InlineData("->", SequenceLineStyle.Solid, SequenceArrowHead.None, SequenceArrowHead.None)]
    [InlineData("-->>", SequenceLineStyle.Dotted, SequenceArrowHead.None, SequenceArrowHead.Arrow)]
    [InlineData("<<->>", SequenceLineStyle.Solid, SequenceArrowHead.Arrow, SequenceArrowHead.Arrow)]
    [InlineData("<<-->>", SequenceLineStyle.Dotted, SequenceArrowHead.Arrow, SequenceArrowHead.Arrow)]
    [InlineData("--x", SequenceLineStyle.Dotted, SequenceArrowHead.None, SequenceArrowHead.Cross)]
    [InlineData("-)", SequenceLineStyle.Solid, SequenceArrowHead.None, SequenceArrowHead.OpenArrow)]
    [InlineData("-|\\", SequenceLineStyle.Solid, SequenceArrowHead.None, SequenceArrowHead.HalfArrowTop)]
    [InlineData("--|/", SequenceLineStyle.Dotted, SequenceArrowHead.None, SequenceArrowHead.HalfArrowBottom)]
    [InlineData("-\\\\", SequenceLineStyle.Solid, SequenceArrowHead.None, SequenceArrowHead.StickTop)]
    [InlineData("--//", SequenceLineStyle.Dotted, SequenceArrowHead.None, SequenceArrowHead.StickBottom)]
    [InlineData("/|-", SequenceLineStyle.Solid, SequenceArrowHead.HalfArrowTop, SequenceArrowHead.None)]
    [InlineData("\\\\--", SequenceLineStyle.Dotted, SequenceArrowHead.StickBottom, SequenceArrowHead.None)]
    public void Arrows(string arrow, SequenceLineStyle lineStyle, SequenceArrowHead start, SequenceArrowHead end)
    {
        var message = (SequenceMessage)Assert.Single(Parse("sequenceDiagram\nA" + arrow + "B: text").Steps);
        Assert.Equal(("A", "B", lineStyle, start, end, "text"), (message.From.Id, message.To.Id, message.LineStyle, message.StartArrowHead, message.EndArrowHead, message.Text?.Text));
    }

    [Fact]
    public void BlocksBoxesAndNumbering()
    {
        var document = MermaidDocument.Parse("""
            sequenceDiagram
                title Sequence title
                box Aqua Alice & John
                    participant A as Alice
                    participant J as John
                end
                box Group without color
                    actor B
                end
                autonumber 10 5
                loop Every minute
                    A->>J: Ping; J-->>A: Pong #9829;
                end
                rect rgba(0, 0, 255, 0.5)
                    par_over first
                        A->>B: one
                    and second
                        J->>B: two
                    end
                end
                critical Connect
                    A->>()J: connect
                option Timeout
                    A()->>()J: retry
                end
                create participant C as Carl
                A->>C: Hi
                destroy C
                C-xA: Bye # a comment
                activate A
                deactivate A
                autonumber off
                link A: Dashboard @ https://example.com
                break when failing
                    A->>A: wrap:Self
                end
            """);
        var diagram = (SequenceDiagram)document.Content;
        Assert.Equal("Sequence title", diagram.Title);
        Assert.Equal((SceneColor)"aqua", diagram.Boxes[0].Color);
        Assert.Equal("Alice & John", diagram.Boxes[0].Title?.Text);
        Assert.Equal((null, "Group without color"), (diagram.Boxes[1].Color, diagram.Boxes[1].Title?.Text));
        var autonumber = (SequenceAutonumber)diagram.Steps[0];
        Assert.Equal((10m, 5m), (autonumber.Start, autonumber.Increment));
        var loop = (SequenceBlock)diagram.Steps[1];
        Assert.Equal("Pong ♥", ((SequenceMessage)loop.Sections[0].Steps[1]).Text?.Text);
        var rect = (SequenceBlock)diagram.Steps[2];
        Assert.Equal(SceneColor.Parse("rgba(0, 0, 255, 0.5)"), rect.Color);
        Assert.Equal(SequenceBlockKind.ParallelOverlap, ((SequenceBlock)rect.Sections[0].Steps[0]).Kind);
        var critical = (SequenceBlock)diagram.Steps[3];
        var retry = (SequenceMessage)critical.Sections[1].Steps[0];
        Assert.Equal((true, true), (retry.SenderConnection, retry.ReceiverConnection));
        var create = (SequenceMessage)diagram.Steps[4];
        Assert.Equal((true, "Carl"), (create.CreatesReceiver, create.To.Label?.Text));
        Assert.Same(create.To, ((SequenceMessage)diagram.Steps[5]).DestroyedParticipant);
        Assert.Equal("Self", ((SequenceMessage)((SequenceBlock)diagram.Steps[^1]).Sections[0].Steps[0]).Text?.Text);
        Assert.Contains(document.Warnings, warning => warning.Message.Contains("actor menus", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("sequenceDiagram\nA->>B", "':' and the text of the message are expected.")]
    [InlineData("sequenceDiagram\nA->>-B: x", "The participant 'A' is not active")]
    [InlineData("sequenceDiagram\ndeactivate A", "The participant 'A' is not active")]
    [InlineData("sequenceDiagram\nloop x\nA->>B: y", "The block is not closed by 'end'.")]
    [InlineData("sequenceDiagram\nelse x", "'else' is not in a block that accepts it.")]
    [InlineData("sequenceDiagram\nbox\nA->>B: x\nend", "A box holds only participant and actor declarations.")]
    [InlineData("sequenceDiagram\ncreate participant B\nA->>C: x", "The created participant 'B' has no creating message")]
    [InlineData("sequenceDiagram\nA->>B: x\ncreate participant B\nA->>B: y", "The participant 'B' already exists")]
    [InlineData("sequenceDiagram\nparticipant A@{ \"type\": \"unknown\" }", "'unknown' is not a type of participant")]
    [InlineData("sequenceDiagram\nend", "'end' closes no block.")]
    [InlineData("sequenceDiagram\nparticipant over\nparticipant A\nover->>A: x", "'over' is not a valid participant")]
    public void InvalidSequenceDiagrams(string text, string expected)
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Write()
    {
        var diagram = new SequenceDiagram { MirrorParticipants = false, Title = "Title" };
        var alice = diagram.AddParticipant("Alice", "Alice; the #1", SequenceParticipantKind.Queue);
        var bob = diagram.AddParticipant("Bob Smith");
        var box = new SequenceBox { Title = "Team (A)", Color = SceneColor.Parse("rgba(10, 20, 30, 0.5)") };
        box.Participants.Add(alice);
        diagram.Boxes.Add(box);
        diagram.Steps.Add(new SequenceAutonumber { Start = 1.5m, Increment = 2 });
        diagram.AddMessage(alice, bob, "wrap: line 1\nline 2").ActivatesReceiver = true;
        var block = diagram.AddBlock(SequenceBlockKind.Critical, "must");
        block.Sections.Add(new SequenceBlockSection("option 1"));
        block.Sections[1].Steps.Add(new SequenceMessage(bob, alice) { DeactivatesSender = true, LineStyle = SequenceLineStyle.Dotted, StartArrowHead = SequenceArrowHead.StickTop });
        var rect = diagram.AddBlock(SequenceBlockKind.Rectangle);
        rect.Color = SceneColor.Parse("#ff0000");
        var carl = new SequenceParticipant("Carl", "Carl C") { Kind = SequenceParticipantKind.Entity };
        diagram.Participants.Add(carl);
        rect.Sections[0].Steps.Add(new SequenceMessage(alice, carl) { CreatesReceiver = true, EndArrowHead = SequenceArrowHead.Arrow, ReceiverConnection = true });
        diagram.Steps.Add(new SequenceMessage(carl, carl) { DestroyedParticipant = carl, Text = "end" });
        diagram.AddNote("left", SequenceNotePosition.LeftOf, alice);
        diagram.Steps.Add(new SequenceActivation(bob));
        diagram.Steps.Add(new SequenceActivation(bob, isActivation: false));

        var text = MermaidWriter.Write(diagram);
        var parsed = MermaidDocument.Parse(text);
        Assert.Equal(text, MermaidWriter.Write(parsed.Content));
        var result = (SequenceDiagram)parsed.Content;
        Assert.Equal(("Title", false), (result.Title, result.MirrorParticipants));
        Assert.Equal(("Alice; the #1", SequenceParticipantKind.Queue), (result.Find("Alice")!.Label?.Text, result.Find("Alice")!.Kind));
        Assert.Equal(("Team (A)", SceneColor.Parse("rgba(10, 20, 30, 0.5)")), (result.Boxes[0].Title?.Text, result.Boxes[0].Color));
        Assert.Equal((1.5m, 2m), (((SequenceAutonumber)result.Steps[0]).Start, ((SequenceAutonumber)result.Steps[0]).Increment));
        Assert.Equal("wrap: line 1\nline 2", ((SequenceMessage)result.Steps[1]).Text?.Text);
        var resultCreate = (SequenceMessage)((SequenceBlock)result.Steps[3]).Sections[0].Steps[0];
        Assert.Equal((true, true, SequenceParticipantKind.Entity, "Carl C"), (resultCreate.CreatesReceiver, resultCreate.ReceiverConnection, resultCreate.To.Kind, resultCreate.To.Label?.Text));
        Assert.Equal((SceneColor)"#ff0000", ((SequenceBlock)result.Steps[3]).Color);
        Assert.Equal("end", ((SequenceMessage)result.Steps[4]).Text?.Text);
    }

    [Fact]
    public void WriteRejectsWhatMermaidCannotExpress()
    {
        var diagram = new SequenceDiagram();
        var a = diagram.AddParticipant("a");
        diagram.Steps.Add(new SequenceActivation(a, isActivation: false));
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
        diagram.Steps.Clear();
        diagram.Steps.Add(new SequenceMessage(a, a) { StartArrowHead = SequenceArrowHead.Cross });
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
        diagram.Steps.Clear();
        diagram.AddMessage(diagram.AddParticipant("end"), a);
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("A->>B: x\n# full line comment\nB->>A: y")]
    [InlineData("A->>B: x;# comment\nB->>A: y")]
    [InlineData("A->>B: x\n  # comment; B->>A: z\nB->>A: y")]
    [InlineData("A->>B: x# comment\nB->>A: y")]
    public void HashStartsAComment(string statements)
    {
        var diagram = (SequenceDiagram)MermaidDocument.Parse("sequenceDiagram\n" + statements).Content;
        Assert.Equal(["x", "y"], diagram.Steps.Cast<SequenceMessage>().Select(message => message.Text?.Text));
    }

    [Theory]
    [InlineData("note over A: hi;# c")]
    [InlineData("loop hi;# c\nA->>A: x\nend")]
    [InlineData("opt hi;# c\nA->>A: x\nend")]
    [InlineData("alt hi;# c\nA->>A: x\nelse hi;# c\nA->>A: y\nend")]
    [InlineData("par hi;# c\nA->>A: x\nand hi;# c\nA->>A: y\nend")]
    public void CommentAfterTheTextsOfTheBlocks(string statements)
    {
        var expected = MermaidDocument.Parse("sequenceDiagram\nparticipant A\n" + statements.Replace(";# c", "", StringComparison.Ordinal)).Content;
        var actual = MermaidDocument.Parse("sequenceDiagram\nparticipant A\n" + statements).Content;
        Assert.Equal(MermaidWriter.Write(expected), MermaidWriter.Write(actual));
    }

    [Fact]
    public void PercentSignsAndEntityCodesInTexts()
    {
        var diagram = (SequenceDiagram)MermaidDocument.Parse("sequenceDiagram\n%% comment\nA->>B: 100%% done #59; #35;1\nNote over A: 5%% x\nloop 20%% y\nA->>B: z\nend").Content;
        Assert.Equal("100%% done ; #1", ((SequenceMessage)diagram.Steps[0]).Text?.Text);
        Assert.Equal("5%% x", ((SequenceNote)diagram.Steps[1]).Text.Text);
        Assert.Equal("20%% y", ((SequenceBlock)diagram.Steps[2]).Sections[0].Label?.Text);
        var written = MermaidWriter.Write(diagram);
        Assert.Equal(written, MermaidWriter.Write(MermaidDocument.Parse(written).Content));
    }

    [Theory]
    [InlineData("participant Link as Channel\nLink->>A: x", "Link")]
    [InlineData("Links->>A: x", "Links")]
    [InlineData("properties->>A: x", "properties")]
    [InlineData("Details->>A: x", "Details")]
    [InlineData("\"Alice Smith\"->>A: x", "\"Alice Smith\"")]
    [InlineData("title->>A: x", "title")]
    public void NamesOfMessages(string statements, string expected)
    {
        var diagram = (SequenceDiagram)MermaidDocument.Parse("sequenceDiagram\n" + statements).Content;
        Assert.Null(diagram.Title);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal([expected, "A"], diagram.Participants.Select(participant => participant.Id));
            Assert.Equal((expected, "A"), (Assert.IsType<SequenceMessage>(Assert.Single(diagram.Steps)).From.Id, ((SequenceMessage)diagram.Steps[0]).To.Id));
            diagram = (SequenceDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content;
        }
    }

    [Theory]
    [InlineData("user@host->>B: hi", "user@host, B")]
    [InlineData("participant A\nuser@host->>B: hi\nparticipant C as Label\nC->>D: x", "A, user@host, B, C, D")]
    [InlineData("loop x\nNote over a@b: hi\nend\nbox X\nparticipant C\nend\nC->>+a@b: x", "a@b, C")]
    [InlineData("link a@{ b: x\nparticipant C", "a@{ b, C")]
    [InlineData("link a@b: x\nloop x\nautonumber\nC->>a@b: hi\nend", "a@b, C")]
    [InlineData("link a@b: x\nparticipant C\ncreate participant D\nC->>D: hi\nlink e@f: x", "a@b, C, D, e@f")]
    [InlineData("link a@b: x\ncreate participant D\na@b->>D: hi", "a@b, D")]
    public void NameThatCannotBeDeclaredIsWrittenInTheSteps(string statements, string expected)
    {
        // Mermaid reads the @ in a message or a note, but not in a declaration
        var diagram = (SequenceDiagram)MermaidDocument.Parse("sequenceDiagram\n" + statements).Content;
        var written = MermaidWriter.Write(diagram);
        Assert.Equal(expected, string.Join(", ", diagram.Participants.Select(participant => participant.Id)));
        diagram = (SequenceDiagram)MermaidDocument.Parse(written).Content;
        Assert.Equal(expected, string.Join(", ", diagram.Participants.Select(participant => participant.Id)));
        Assert.Equal(written, MermaidWriter.Write(diagram));
    }

    [Fact]
    public void NameThatCannotBeDeclaredIsWrittenAsLinksWithoutAFirstUse()
    {
        var diagram = new SequenceDiagram();
        var a = diagram.AddParticipant("a@b");
        Assert.Contains("\n    links a@b: {}\n", MermaidWriter.Write(diagram), StringComparison.Ordinal);
        var c = diagram.AddParticipant("c");
        diagram.AddMessage(c, a);
        Assert.Contains("\n    links a@b: {}\n    participant c\n", MermaidWriter.Write(diagram), StringComparison.Ordinal);
        diagram.Steps.Clear();
        diagram.AddMessage(a, c);
        Assert.DoesNotContain("links", MermaidWriter.Write(diagram), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("\"Alice Smith\"")]
    [InlineData("C++")]
    [InlineData("Foo (web)")]
    [InlineData("a/b")]
    [InlineData("A+I@{ \"type\": \"boundary\" } as Public API", "A+I")]
    [InlineData("C++ as Language", "C++")]
    [InlineData("Alice Smith as Alice")]
    [InlineData("A as", "A")]
    [InlineData("over")]
    public void DeclaredNames(string declaration, string? expected = null)
    {
        var name = expected ?? declaration;
        var diagram = (SequenceDiagram)MermaidDocument.Parse("sequenceDiagram\nparticipant " + declaration).Content;
        Assert.Equal(name, Assert.Single(diagram.Participants).Id);
        Assert.Equal(name, Assert.Single(((SequenceDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content).Participants).Id);
    }

    [Fact]
    public void ActivationOfADeclaredName()
    {
        const string Text = "sequenceDiagram\n    participant C++\n    activate C++\n    deactivate C++\n";
        Assert.Equal(Text, MermaidWriter.Write(MermaidDocument.Parse(Text).Content));
    }

    [Fact]
    public void MenusOfTheActorsAreIgnored()
    {
        var document = MermaidDocument.Parse("sequenceDiagram\nparticipant A\nlink A: Dash @ https://example.com");
        Assert.Equal("A", Assert.Single(((SequenceDiagram)document.Content).Participants).Id);
        Assert.Single(document.Warnings);
    }

    [Fact]
    public void LabelOfARectIsNotWritten()
    {
        var diagram = new SequenceDiagram();
        var block = diagram.AddBlock(SequenceBlockKind.Rectangle);
        block.Color = SceneColor.White;
        MermaidWriter.Write(diagram);
        block.Sections[0].Label = "label";
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("a@b")]
    public void WriteRejectsTheEmptyLabels(string id)
    {
        // The participant is drawn without text, and Mermaid would show its identifier
        var diagram = new SequenceDiagram();
        var participant = diagram.AddParticipant(id, string.Empty);
        diagram.AddMessage(participant, participant, "x");
        Assert.Throws<ArgumentException>("participant", () => MermaidWriter.Write(diagram));
        participant.Label = null;
        MermaidWriter.Write(diagram);
    }

    [Theory]
    [InlineData("else\uFFFDE")]
    [InlineData("else.x")]
    [InlineData("end-user")]
    [InlineData("Note\u00E9")]
    [InlineData("accDescr{x")]
    public void NamesThatStartWithAKeywordAreRejected(string name)
    {
        // As in Mermaid, a keyword ends before a character that is not an ASCII letter, a digit or _
        Assert.False(MermaidDocument.TryParse($"sequenceDiagram\n{name}->>b: x", options: null, out _, out _));
        Assert.False(MermaidDocument.TryParse($"sequenceDiagram\nb->>{name}: x", options: null, out _, out _));

        // A declaration reads the whole name
        var diagram = (SequenceDiagram)MermaidDocument.Parse($"sequenceDiagram\nparticipant {name}").Content;
        var participant = Assert.Single(diagram.Participants);
        Assert.Equal(name, participant.Id);
        Assert.Contains("participant " + name, MermaidWriter.Write(diagram), StringComparison.Ordinal);
        diagram.AddMessage(participant, participant, "x");
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("else_x")]
    [InlineData("ending")]
    [InlineData("link.x")]
    [InlineData("title.x")]
    [InlineData("accTitle.x")]
    [InlineData("accDescr.x")]
    public void NamesThatOnlyLookLikeAKeywordRoundTrip(string name)
    {
        var diagram = (SequenceDiagram)MermaidDocument.Parse($"sequenceDiagram\n{name}->>b: x\nb->>{name}: y").Content;
        var result = (SequenceDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content;
        Assert.Equal([name, "b"], result.Participants.Select(participant => participant.Id));
        Assert.HasCount(2, result.Steps);
    }
}
