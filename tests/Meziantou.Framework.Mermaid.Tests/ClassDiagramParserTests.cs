namespace Meziantou.Framework.Mermaid.Tests;

public sealed class ClassDiagramParserTests
{
    private static ClassDiagram Parse(string text) => (ClassDiagram)MermaidDocument.Parse(text).Content;

    [Fact]
    public void Classes()
    {
        var diagram = Parse("""
            classDiagram
                class Animal["An animal"]
                class Square~Shape~ {
                    <<interface>>
                    +int id
                    -List~int~ position
                    +getPoints()$ List~int~
                    #draw()*
                    ~packagePrivate
                }
                Square : +String name
                <<abstract>> Animal
                class `Name with spaces`:::highlight
            """);
        var animal = (ClassDiagramClass)diagram.Find("Animal")!;
        Assert.Equal("An animal", animal.Label?.Text);
        Assert.Equal(["abstract"], animal.Annotations);
        var square = (ClassDiagramClass)diagram.Find("Square")!;
        Assert.Equal("Shape", square.GenericType);
        Assert.Equal(["interface"], square.Annotations);
        Assert.Equal(["+int id", "-List<int> position", "+getPoints() : List<int>", "#draw()", "~packagePrivate", "+String name"], square.Members.Select(member => member.GetDisplayText()));
        Assert.True(square.Members[2].IsStatic);
        Assert.True(square.Members[3].IsAbstract);
        Assert.Equal(["highlight"], diagram.Find("Name with spaces")!.CssClasses);
    }

    [Theory]
    [InlineData("A <|-- B", ClassRelationEnd.Inheritance, false, ClassRelationEnd.None)]
    [InlineData("A *-- B", ClassRelationEnd.Composition, false, ClassRelationEnd.None)]
    [InlineData("A o-- B", ClassRelationEnd.Aggregation, false, ClassRelationEnd.None)]
    [InlineData("A <-- B", ClassRelationEnd.Arrow, false, ClassRelationEnd.None)]
    [InlineData("A -- B", ClassRelationEnd.None, false, ClassRelationEnd.None)]
    [InlineData("A ..> B", ClassRelationEnd.None, true, ClassRelationEnd.Arrow)]
    [InlineData("A ..|> B", ClassRelationEnd.None, true, ClassRelationEnd.Inheritance)]
    [InlineData("A .. B", ClassRelationEnd.None, true, ClassRelationEnd.None)]
    [InlineData("A --* B", ClassRelationEnd.None, false, ClassRelationEnd.Composition)]
    [InlineData("A --o B", ClassRelationEnd.None, false, ClassRelationEnd.Aggregation)]
    [InlineData("A <|--|> B", ClassRelationEnd.Inheritance, false, ClassRelationEnd.Inheritance)]
    public void Relations(string text, ClassRelationEnd fromEnd, bool dashed, ClassRelationEnd toEnd)
    {
        var relation = Assert.Single(Parse("classDiagram\n" + text).Relations);
        Assert.Equal((fromEnd, dashed, toEnd), (relation.FromEnd, relation.IsDashed, relation.ToEnd));
        Assert.Equal(("A", "B"), (relation.From.Id, relation.To.Id));
    }

    [Fact]
    public void CardinalitiesLabelsLollipopsAndNotes()
    {
        var diagram = Parse("""
            classDiagram
                Customer "1" --> "*" Ticket : buys; then waits
                bar ()-- Foo
                note "A general note"
                note for Foo "A note<br>on two lines"
            """);
        var relation = diagram.Relations[0];
        Assert.Equal(("1", "*", "buys; then waits"), (relation.FromCardinality, relation.ToCardinality, relation.Label?.Text));
        Assert.IsType<ClassDiagramInterface>(diagram.Relations[1].From);
        Assert.Equal(ClassRelationEnd.Lollipop, diagram.Relations[1].FromEnd);
        Assert.Null(diagram.Notes[0].Class);
        Assert.Equal(("A note\non two lines", "Foo"), (diagram.Notes[1].Text.Text, diagram.Notes[1].Class?.Id));
    }

    [Fact]
    public void Namespaces()
    {
        var diagram = Parse("""
            classDiagram
                namespace Company.Engineering.Backend {
                    class Developer
                }
                namespace Platform["The platform"] {
                    namespace Auth {
                        class UserService
                    }
                    class Gateway
                }
            """);
        Assert.Equal(["Company", "Platform"], diagram.Namespaces.Select(ns => ns.Id));
        var engineering = Assert.Single(diagram.Namespaces[0].Namespaces);
        Assert.Equal(("Company.Engineering", "Engineering"), (engineering.Id, engineering.Label?.Text));
        Assert.Equal("Developer", Assert.Single(Assert.Single(engineering.Namespaces).Classes).Id);
        Assert.Equal("The platform", diagram.Namespaces[1].Label?.Text);
        Assert.Equal("UserService", Assert.Single(Assert.Single(diagram.Namespaces[1].Namespaces).Classes).Id);
        Assert.Equal("Gateway", Assert.Single(diagram.Namespaces[1].Classes).Id);
        Assert.Empty(diagram.Classes);
    }

    [Fact]
    public void StylesAndInteractions()
    {
        var document = MermaidDocument.Parse("""
            ---
            config:
              class:
                hideEmptyMembersBox: true
            ---
            classDiagram
                direction RL
                class A
                class B
                classDef warm fill:#f96
                cssClass "A,B" warm
                style A stroke:#333
                click A href "https://example.com" "Tooltip"
                link B "https://example.com/b"
                callback A "fn" "Callback tooltip"
            """);
        var diagram = (ClassDiagram)document.Content;
        Assert.True(diagram.HideEmptyMembersBox);
        Assert.Equal(DiagramDirection.RightToLeft, diagram.Direction);
        Assert.Equal(["warm"], diagram.Classes[0].CssClasses);
        Assert.Equal(["warm"], diagram.Classes[1].CssClasses);
        Assert.Equal((SceneColor)"#333333", diagram.Classes[0].Style?.Stroke);
        Assert.Equal(("https://example.com", "Callback tooltip"), (diagram.Classes[0].Link, diagram.Classes[0].Tooltip));
        Assert.Equal("https://example.com/b", diagram.Classes[1].Link);
        Assert.Single(document.Warnings);
    }

    [Theory]
    [InlineData("classDiagram\nclass A {\n+x", "(2, 1): The members of the class 'A' are not closed by '}'.")]
    [InlineData("classDiagram\nnamespace N {\nclass A", "The namespace 'N' is not closed by '}'.")]
    [InlineData("classDiagram\n}", "(2, 1): '}' closes no namespace.")]
    [InlineData("classDiagram\nA <|-- ", "(2, 8): Unexpected 'end of text': a class name is expected.")]
    [InlineData("classDiagram\nA ~~ B", "(2, 3): Unexpected '~~'")]
    [InlineData("classDiagram\n<<interface A", "(2, 1): The annotation is not closed by '>>'.")]
    [InlineData("classDiagram\nbar ()-- A\nclass bar", "(3, 7): 'bar' is an interface, not a class.")]
    public void InvalidClassDiagrams(string text, string expected)
    {
        var exception = Assert.Throws<MermaidParseException>(() => MermaidDocument.Parse(text));
        Assert.Contains(expected, exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Write()
    {
        var diagram = new ClassDiagram { Direction = DiagramDirection.LeftToRight, HideEmptyMembersBox = true };
        var ns = diagram.AddNamespace("App.Core", "Core");
        var service = new ClassDiagramClass("Service", "The service") { GenericType = "T" };
        service.Annotations.Add("interface");
        service.AddMember("run() bool", ClassMemberVisibility.Public).IsAbstract = true;
        service.AddMember("count", ClassMemberVisibility.Private).IsStatic = true;
        ns.Classes.Add(service);
        var other = diagram.AddClass("Other Class");
        other.CssClasses.Add("hot");
        other.Style = new DiagramStyle { Fill = SceneColor.White };
        other.Link = "https://example.com";
        diagram.ClassDefinitions["hot"] = new DiagramStyle { Fill = (SceneColor)"#ff0000" };
        var relation = diagram.AddRelation(service, other, ClassRelationEnd.Composition, ClassRelationEnd.Arrow, "uses #1 & more");
        relation.FromCardinality = "1";
        relation.ToCardinality = "0..*";
        relation.IsDashed = true;
        diagram.AddNote("A \"note\"", service);

        var text = MermaidWriter.Write(diagram);
        var parsed = MermaidDocument.Parse(text);
        Assert.Empty(parsed.Warnings);
        Assert.Equal(text, MermaidWriter.Write(parsed.Content));
        var result = (ClassDiagram)parsed.Content;
        var resultService = (ClassDiagramClass)result.Find("Service")!;
        Assert.Equal(("The service", "T", "interface"), (resultService.Label?.Text, resultService.GenericType, resultService.Annotations[0]));
        Assert.Equal(["+run() : bool", "-count"], resultService.Members.Select(member => member.GetDisplayText()));
        Assert.True(resultService.Members[0].IsAbstract);
        Assert.True(resultService.Members[1].IsStatic);
        Assert.Equal("uses #1 & more", result.Relations[0].Label?.Text);
        Assert.Equal(("1", "0..*", true), (result.Relations[0].FromCardinality, result.Relations[0].ToCardinality, result.Relations[0].IsDashed));
        Assert.Equal("A \"note\"", result.Notes[0].Text.Text);
        Assert.Equal("App.Core", Assert.Single(result.Namespaces).Id);
        Assert.Equal(["hot"], result.Find("Other Class")!.CssClasses);
    }

    [Fact]
    public void NestedNamespacesWithTheSameNameAreApart()
    {
        var diagram = Parse("""
            classDiagram
            namespace Company.Sales {
             namespace Core {
              class Order
             }
            }
            namespace Company.Support {
             namespace Core {
              class Ticket
             }
            }
            """);
        CheckNamespaces(diagram);
        CheckNamespaces(Parse(MermaidWriter.Write(diagram)));

        static void CheckNamespaces(ClassDiagram diagram)
        {
            Assert.Equal(["Company", "Company.Sales", "Company.Sales.Core", "Company.Support", "Company.Support.Core"], diagram.EnumerateNamespaces().Select(item => item.Id).Order(StringComparer.Ordinal));
            var sales = diagram.EnumerateNamespaces().Single(item => item.Id is "Company.Sales.Core");
            Assert.Equal(("Core", "Order"), (sales.Label?.Text, Assert.Single(sales.Classes).Id));
            Assert.Equal("Ticket", Assert.Single(diagram.EnumerateNamespaces().Single(item => item.Id is "Company.Support.Core").Classes).Id);
        }
    }

    [Theory]
    [InlineData("namespace A {\nnamespace A {\nclass X\n}\n}", "A, A.A")]
    [InlineData("namespace A {\nnamespace B {\nnamespace A {\nclass X\n}\n}\n}\nclass Z\nZ --> X", "A, A.B, A.B.A")]
    [InlineData("namespace A { namespace B { class X } }", "A, A.B")]
    [InlineData("namespace A { class X }", "A")]
    public void NamespaceKeepsItsClasses(string statements, string expected)
    {
        var diagram = Parse("classDiagram\n" + statements);
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(expected, string.Join(", ", diagram.EnumerateNamespaces().Select(item => item.Id).Order(StringComparer.Ordinal)));
            Assert.Equal("X", Assert.Single(diagram.EnumerateNamespaces().OrderBy(item => item.Id.Length).Last().Classes).Id);
            Assert.Contains(">X<", diagram.ToSvg(), StringComparison.Ordinal);
            diagram = Parse(MermaidWriter.Write(diagram));
        }
    }

    [Fact]
    public void QualifiedNamespacesCountInTheDepth()
    {
        static string Create(int count) => "classDiagram\nnamespace " + string.Join('.', Enumerable.Repeat("a", count)) + " {\nclass X\n}";
        Assert.Throws<MermaidParseException>(() => Parse(Create(33)));
        Assert.Contains(">X<", Parse(Create(32)).ToSvg(), StringComparison.Ordinal);
    }

    [Fact]
    public void PercentSignsInTexts()
    {
        var diagram = Parse("classDiagram\n%% comment\nA \"1\" o-- \"0..*\" B : has %% many\nA : foo %% bar\nA --> B %% comment");
        Assert.Equal(["has %% many", null], diagram.Relations.Select(relation => relation.Label?.Text));
        Assert.Equal("foo %% bar", Assert.Single(((ClassDiagramClass)diagram.Find("A")!).Members).Text);
        var written = MermaidWriter.Write(diagram);
        Assert.Equal(written, MermaidWriter.Write(Parse(written)));
    }

    [Fact]
    public void WriteRejectsWhatMermaidCannotExpress()
    {
        foreach (var className in new[] { "a.b", "a:b", "a]b", "a\"b", "" })
        {
            var diagram = new ClassDiagram();
            diagram.AddClass("n1").CssClasses.Add(className);
            Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
        }

        foreach (var genericType in new[] { "~", "a~b", "%%{init: {}}%%" })
        {
            var diagram = new ClassDiagram();
            diagram.AddClass("n1").GenericType = genericType;
            Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
        }

        var interfaces = new ClassDiagram();
        var service = interfaces.AddClass("n1");
        var item = new ClassDiagramInterface("ok");
        interfaces.Interfaces.Add(item);
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(interfaces));
        var relation = interfaces.AddRelation(item, service);
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(interfaces));
        relation.FromEnd = ClassRelationEnd.Lollipop;
        Assert.IsType<ClassDiagramInterface>(Assert.Single(Parse(MermaidWriter.Write(interfaces)).Relations).From);
    }

    [Theory]
    [InlineData("%%")]
    [InlineData("a %% b")]
    [InlineData("List~a%%~")]
    public void GenericTypeWithPercentSigns(string genericType)
    {
        // Mermaid reads no comment between the tildes
        var diagram = (ClassDiagram)MermaidDocument.Parse("classDiagram\nA~" + genericType + "~\nA : +int id").Content;
        Assert.Equal(genericType, Assert.Single(diagram.Classes).GenericType);
        var written = MermaidWriter.Write(diagram);
        diagram = (ClassDiagram)MermaidDocument.Parse(written).Content;
        Assert.Equal(genericType, Assert.Single(diagram.Classes).GenericType);
        Assert.Equal(written, MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("&#10;", "\n", ClassMemberVisibility.None)]
    [InlineData("&#32;&#9;", " \t", ClassMemberVisibility.None)]
    [InlineData("+&nbsp;$", "\u00A0", ClassMemberVisibility.Public)]
    public void MemberOfWhiteSpace(string text, string expected, ClassMemberVisibility visibility)
    {
        var diagram = Parse("classDiagram\nclass A {\n" + text + "\nint id\n}");
        for (var i = 0; i < 2; i++)
        {
            var members = Assert.Single(diagram.Classes).Members;
            Assert.Equal([expected, "int id"], members.Select(member => member.Text));
            Assert.Equal(visibility, members[0].Visibility);
            Assert.Equal(visibility is ClassMemberVisibility.Public, members[0].IsStatic);
            diagram = Parse(MermaidWriter.Write(diagram));
        }

        diagram = new ClassDiagram();
        diagram.AddClass("A").AddMember("");
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }

    [Theory]
    [InlineData("\u2029")]
    [InlineData("a\u2029")]
    [InlineData("  a b\t ")]
    [InlineData("\u00A0a>>")]
    public void AnnotationWithWhiteSpaceAtItsEnds(string annotation)
    {
        var diagram = new ClassDiagram();
        diagram.AddClass("a").Annotations.Add(annotation);
        var result = (ClassDiagram)MermaidDocument.Parse(MermaidWriter.Write(diagram)).Content;
        Assert.Equal([annotation], Assert.Single(result.Classes).Annotations);

        diagram.Classes[0].Annotations[0] = string.Empty;
        Assert.Throws<ArgumentException>(() => MermaidWriter.Write(diagram));
    }
}
