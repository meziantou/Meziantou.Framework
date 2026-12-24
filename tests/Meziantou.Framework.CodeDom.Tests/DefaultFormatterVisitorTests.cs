namespace Meziantou.Framework.CodeDom.Tests;

public class DefaultFormatterVisitorTests
{
    [Fact]
    public void Fields_KeepTheirInitializationOrder()
    {
        var type = new ClassDeclaration("Program") { Modifiers = Modifiers.Public };
        type.AddMember(new MethodDeclaration("Run") { Modifiers = Modifiers.Public | Modifiers.Static, ReturnType = typeof(object), Statements = new ReturnStatement(new VariableReferenceExpression("area")) });
        type.AddMember(new FieldDeclaration("size", typeof(int), Modifiers.Static, new BinaryExpression(BinaryOperator.Add, new VariableReferenceExpression("B"), 1)));
        type.AddMember(new FieldDeclaration("area", typeof(int), Modifiers.Public | Modifiers.Static, new BinaryExpression(BinaryOperator.Multiply, new VariableReferenceExpression("size"), new VariableReferenceExpression("size"))));
        type.AddMember(new FieldDeclaration("B", typeof(int), Modifiers.Const, 2));
        Assert.Equal(9, CSharpCompiler.Run(type.ToCsharpString(), "Program", "Run"));

        DefaultFormatterVisitor.Instance.Visit(type);
        Assert.Equal(["B", "size", "area", "Run"], type.Members.Select(member => member.Name));
        Assert.Equal(9, CSharpCompiler.Run(type.ToCsharpString(), "Program", "Run"));
    }

    [Theory]
    [InlineData(typeof(ClassDeclaration))]
    [InlineData(typeof(StructDeclaration))]
    [InlineData(typeof(RecordDeclaration))]
    [InlineData(typeof(RecordStructDeclaration))]
    [InlineData(typeof(InterfaceDeclaration))]
    public void Members_AreGroupedByKind(Type typeOfDeclaration)
    {
        Modifiers[] modifiers = [Modifiers.None, Modifiers.Private, Modifiers.Protected, Modifiers.Internal, Modifiers.Public, Modifiers.Public | Modifiers.Static, Modifiers.Private | Modifiers.Static];
        var members = modifiers.SelectMany(modifier => new MemberDeclaration[]
        {
            new OperatorDeclaration("+") { Modifiers = modifier },
            new MethodDeclaration("a") { Modifiers = modifier },
            new PropertyDeclaration("b", typeof(int)) { Modifiers = modifier },
            new ConstructorDeclaration { Modifiers = modifier },
            new EventFieldDeclaration("c", typeof(EventHandler), modifier),
            new FieldDeclaration("d", typeof(int), modifier),
            new FieldDeclaration("e", typeof(int), modifier | Modifiers.Const),
        });

        var type = (TypeDeclaration)Activator.CreateInstance(typeOfDeclaration)!;
        var container = (IMemberContainer)type;
        container.Members.AddRange(members);
        DefaultFormatterVisitor.Instance.Visit(type);

        var kinds = container.Members.Select(member => member switch
        {
            FieldDeclaration field when field.Modifiers.HasFlag(Modifiers.Const) => 0,
            FieldDeclaration => 1,
            EventFieldDeclaration => 2,
            ConstructorDeclaration => 3,
            PropertyDeclaration => 4,
            MethodDeclaration => 5,
            _ => 6,
        }).ToList();
        Assert.HasCount(7 * modifiers.Length, kinds);
        Assert.Equal(kinds.Order(), kinds);
        Assert.All(container.Members, member => Assert.Same(type, member.Parent));
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void Members_OrderDoesNotDependOnTheInput()
    {
        var expected = GetCode(CreateMembers());
        var random = new Random(42);
        for (var i = 0; i < 50; i++)
        {
            var members = CreateMembers();
            random.Shuffle(members);
            Assert.Equal(expected, GetCode(members));
        }

        var type = new ClassDeclaration("A");
        type.Members.AddRange(CreateMembers());
        DefaultFormatterVisitor.Instance.Visit(type);
        Assert.Equal(Enumerable.Range(0, 20), type.Members.OfType<MethodDeclaration>().Where(method => method.Name == "Overload" && method.Parameters.Count == 0 && method.Arguments.All(argument => argument.Name is not "a")).Select(method => method.Arguments.Count));

        static string GetCode(MemberDeclaration[] members)
        {
            var type = new ClassDeclaration("A");
            type.Members.AddRange(members);
            DefaultFormatterVisitor.Instance.Visit(type);
            return type.ToCsharpString();
        }

        static MemberDeclaration[] CreateMembers()
        {
            var generic = new MethodDeclaration("Overload") { Parameters = { new TypeParameter("T") } };
            var byRef = new MethodDeclaration("Overload");
            byRef.AddArgument("a", typeof(int), Direction.InOut);
            var text = new MethodDeclaration("Overload");
            text.AddArgument("a", typeof(string));

            return
            [
                .. Enumerable.Range(0, 20).Select(count =>
                {
                    var method = new MethodDeclaration("Overload");
                    for (var i = 0; i < count; i++)
                    {
                        method.AddArgument("a" + i, typeof(int));
                    }

                    return method;
                }),
                generic,
                byRef,
                text,
                new MethodDeclaration("Partial") { Modifiers = Modifiers.Partial },
                new MethodDeclaration("Partial") { Modifiers = Modifiers.Partial, Statements = [] },
                new MethodDeclaration("Dispose") { PrivateImplementationType = typeof(IDisposable) },
                new MethodDeclaration("Dispose") { PrivateImplementationType = typeof(IAsyncDisposable) },
                new MethodDeclaration("Dispose"),
                new ConstructorDeclaration(),
                new ConstructorDeclaration { Modifiers = Modifiers.Static },
                new OperatorDeclaration { Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit, ReturnType = typeof(int) },
                new OperatorDeclaration { Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit, ReturnType = typeof(string) },
                new PropertyDeclaration("a", typeof(int)),
                new PropertyDeclaration("A", typeof(int)),
            ];
        }
    }
}
