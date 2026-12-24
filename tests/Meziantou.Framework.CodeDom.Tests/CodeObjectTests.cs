namespace Meziantou.Framework.CodeDom.Tests;

public class CodeObjectTests
{
    [Fact]
    public void Parent_StatementsOfMethodAndUsing()
    {
        var method = new MethodDeclaration("M");
        var statement = new ReturnStatement();
        method.Statements = statement;

        Assert.Same(method, method.Statements.Parent!.SelfOrAnscestorOfType<MethodDeclaration>());
        Assert.NotNull(statement.Parent);
        Assert.Same(method, statement.AnscestorOfType<MethodDeclaration>());

        var nested = new ReturnStatement();
        var usingStatement = new UsingStatement { Body = nested };
        Assert.Same(usingStatement, nested.AnscestorOfType<UsingStatement>());
    }

    [Theory]
    [InlineData("method")]
    [InlineData("constructor")]
    [InlineData("operator")]
    [InlineData("getter")]
    [InlineData("setter")]
    [InlineData("add")]
    [InlineData("remove")]
    public void AnscestorOfType_FromNestedBlock(string kind)
    {
        // The tree is built from the leaves
        var expression = new VariableReferenceExpression("a");
        var statement = new ConditionStatement
        {
            TrueStatements = new WhileStatement
            {
                Body = new TryCatchFinallyStatement
                {
                    Try = [],
                    Catch = [new CatchClause { Body = new UsingStatement { Body = new ReturnStatement(expression) } }],
                },
            },
        };

        MemberDeclaration member;
        switch (kind)
        {
            case "method":
                member = new MethodDeclaration { Statements = statement };
                break;
            case "constructor":
                member = new ConstructorDeclaration { Statements = statement };
                break;
            case "operator":
                var operatorDeclaration = new OperatorDeclaration();
                operatorDeclaration.Statements.Add(statement);
                member = operatorDeclaration;
                break;
            case "getter":
                member = new PropertyDeclaration { Getter = statement };
                break;
            case "setter":
                member = new PropertyDeclaration { Setter = statement };
                break;
            case "add":
                member = new EventFieldDeclaration { AddAccessor = statement };
                break;
            default:
                member = new EventFieldDeclaration { RemoveAccessor = statement };
                break;
        }

        var type = new ClassDeclaration("A");
        type.AddMember(member);
        var unit = new CompilationUnit();
        unit.AddNamespace("N").AddType(type);

        Assert.Same(member, expression.AnscestorOfType<MemberDeclaration>());
        Assert.Same(type, expression.AnscestorOfType<TypeDeclaration>());
        Assert.Same(unit, expression.AnscestorOfType<CompilationUnit>());
        Assert.Same(statement, expression.AnscestorOfType<ConditionStatement>());
    }

    [Fact]
    public void Collection_RejectsItemOfAnotherCollection()
    {
        var a = new ClassDeclaration("A");
        var b = new ClassDeclaration("B");
        var member = a.AddMember(new MethodDeclaration("M"));

        Assert.Throws<ArgumentException>(() => b.AddMember(member));
        Assert.Throws<ArgumentException>(() => b.Members.Insert(0, member));
        Assert.Throws<ArgumentException>(() => a.AddMember(member));
        Assert.Empty(b.Members);
        Assert.Single(a.Members);
        Assert.Same(a, member.Parent);

        var other = b.AddMember(new MethodDeclaration("Other"));
        Assert.Throws<ArgumentException>(() => b.Members[0] = member);
        Assert.Same(other, b.Members[0]);
        Assert.Same(b, other.Parent);

        Assert.True(a.Members.Remove(member));
        Assert.Null(member.Parent);
        b.AddMember(member);
        Assert.Same(b, member.Parent);
    }

    [Fact]
    public void Collection_RejectsItemOfCollectionWithoutParent()
    {
        var statement = new ReturnStatement();
        var first = new StatementCollection { statement };
        var second = new StatementCollection();
        Assert.Throws<ArgumentException>(() => second.Add(statement));
        Assert.Empty(second);

        var argument = new MethodArgumentDeclaration(typeof(int), "a");
        var arguments = new MethodArgumentCollection { argument };
        Assert.Throws<ArgumentException>(() => new MethodDeclaration("M").AddArgument(argument));

        first.Clear();
        arguments.Clear();
        second.Add(statement);
        var method = new MethodDeclaration("M");
        method.AddArgument(argument);
        Assert.Same(method, argument.Parent);
    }

    [Fact]
    public void Collection_IndexerAndRemoveDetachTheItems()
    {
        var method = new MethodDeclaration("M");
        var arguments = Enumerable.Range(0, 3).Select(i => method.AddArgument("a" + i, typeof(int))).ToArray();
        var replacement = new MethodArgumentDeclaration(typeof(int), "b");

        method.Arguments[1] = replacement;
        Assert.Null(arguments[1].Parent);
        Assert.Same(method, replacement.Parent);

        // The same value
        method.Arguments[1] = replacement;
        Assert.Same(method, replacement.Parent);

        method.Arguments.RemoveAt(0);
        Assert.Null(arguments[0].Parent);
        Assert.False(method.Arguments.Remove(arguments[0]));

        method.Arguments.Clear();
        Assert.Null(replacement.Parent);
        Assert.Null(arguments[2].Parent);
        Assert.Empty(method.Arguments);
    }

    [Fact]
    public void Collection_RejectsNull()
    {
        var statements = new StatementCollection { new ReturnStatement() };
        Assert.Throws<ArgumentNullException>(() => statements.Insert(0, null!));
        Assert.Throws<ArgumentNullException>(() => statements.Add((Statement)null!));
        Assert.Throws<ArgumentNullException>(() => statements[0] = null!);
        Assert.Single(statements);

        var arguments = new MethodArgumentCollection { new MethodArgumentDeclaration(typeof(int), "a") };
        Assert.Throws<ArgumentNullException>(() => arguments.Insert(0, null!));
        Assert.Throws<ArgumentNullException>(() => arguments.Add((MethodArgumentDeclaration)null!));
        Assert.Throws<ArgumentNullException>(() => arguments[0] = null!);
        Assert.Single(arguments);
    }

    [Fact]
    public void Property_RejectedValueKeepsTheCurrentOneAttached()
    {
        var current = new VariableReferenceExpression("current");
        var used = new VariableReferenceExpression("used");
        var statement = new ReturnStatement(current);
        var other = new ReturnStatement(used);

        Assert.Throws<ArgumentException>(() => statement.Expression = used);
        Assert.Same(current, statement.Expression);
        Assert.Same(statement, current.Parent);
        Assert.Same(other, used.Parent);

        statement.Expression = current;
        Assert.Same(statement, current.Parent);

        statement.Expression = null;
        Assert.Null(current.Parent);
        other.Expression = current;
        Assert.Same(other, current.Parent);
    }

    [Fact]
    public void ExpressionCollectionStatement_SetsTheParent()
    {
        var a = new VariableReferenceExpression("a");
        var b = new VariableReferenceExpression("b");
        var c = new VariableReferenceExpression("c");
        var statement = new ExpressionCollectionStatement(a);
        statement.Add(c);
        statement.Insert(1, b);
        Assert.Equal<Expression>([a, b, c], statement);
        Assert.All(statement, expression => Assert.Same(statement, expression.Parent));

        var replacement = new VariableReferenceExpression("d");
        statement[1] = replacement;
        Assert.Null(b.Parent);
        Assert.Same(statement, replacement.Parent);

        ExpressionCollectionStatement converted = b;
        Assert.Same(converted, b.Parent);

        Assert.Throws<ArgumentException>(() => statement.Add(b));
        Assert.Throws<ArgumentException>(() => statement.Insert(0, b));
        Assert.Throws<ArgumentException>(() => statement[0] = b);
        Assert.Throws<ArgumentException>(() => statement.Add(a));
        Assert.Equal<Expression>([a, replacement, c], statement);
        Assert.Same(converted, b.Parent);
        Assert.Same(statement, a.Parent);
    }

    [Fact]
    public void ToString_NeverThrows()
    {
        var types = typeof(CodeObject).Assembly.GetTypes()
            .Where(type => type.IsPublic && !type.IsAbstract && !type.ContainsGenericParameters && typeof(CodeObject).IsAssignableFrom(type) && type.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();

        Assert.HasCountGreaterThan(60, types);
        foreach (var type in types)
        {
            var instance = (CodeObject)Activator.CreateInstance(type)!;
            Assert.NotNull(instance.ToString());
        }

        Assert.Equal(typeof(CustomCodeObject).FullName, new CustomCodeObject().ToString());
        Assert.Throws<NotSupportedException>(() => new CustomCodeObject().ToCsharpString());
    }

    private sealed class CustomCodeObject : CodeObject;
}
