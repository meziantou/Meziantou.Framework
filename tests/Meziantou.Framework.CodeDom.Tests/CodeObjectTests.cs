using System.Diagnostics.CodeAnalysis;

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

    public static TheoryData<string> CollectionOperations => ["add", "insert", "indexer"];

    [Fact]
    public void Property_RejectsAnAncestor()
    {
        var unary = new UnaryExpression(UnaryOperator.Not, new VariableReferenceExpression("a"));
        AssertRejected(unary, () => unary.Expression = unary);

        // Two levels
        var negated = new UnaryExpression(UnaryOperator.Not, new VariableReferenceExpression("a"));
        var and = new BinaryExpression(BinaryOperator.And, negated, new VariableReferenceExpression("b"));
        var cast = new CastExpression(and, typeof(bool));
        AssertRejected(cast, () => negated.Expression = cast);

        // The collection that contains the object, which has no parent
        var condition = new ConditionStatement { Condition = Expression.True(), TrueStatements = [] };
        var statements = new StatementCollection { condition };
        AssertRejected(statements, () => condition.FalseStatements = statements);
        AssertRejected(statements, () => condition.TrueStatements = statements);
        Assert.Same(condition, condition.TrueStatements.Parent);
    }

    [Theory]
    [MemberData(nameof(CollectionOperations))]
    public void Collection_RejectsAnAncestor(string operation)
    {
        var condition = new ConditionStatement { Condition = Expression.True(), TrueStatements = new ReturnStatement() };
        AssertRejected(condition, () => Set(condition.TrueStatements, operation, condition));

        // Two levels
        var body = new StatementCollection { new ReturnStatement() };
        var loop = new WhileStatement { Condition = Expression.True(), Body = new ConditionStatement { Condition = Expression.True(), TrueStatements = body } };
        AssertRejected(loop, () => Set(body, operation, loop));

        var call = new MethodInvokeExpression(new VariableReferenceExpression("M"), new VariableReferenceExpression("a"));
        AssertRejected(call, () => Set(call.Arguments, operation, call));

        // The collection is not in the tree yet, but it has a parent
        var parent = new ConditionStatement { Condition = Expression.True() };
        var reserved = new StatementCollection(parent) { new ReturnStatement() };
        AssertRejected(parent, () => Set(reserved, operation, parent));
        Assert.Single(reserved);

        // Only the derived classes can contain an object of these collections
        var argument = new ArgumentWithArguments { Arguments = [new MethodArgumentDeclaration(typeof(int), "a")] };
        AssertRejected(argument, () => Set(argument.Arguments, operation, argument));
        Assert.Equal("a", Assert.Single(argument.Arguments).Name);

        var expression = new VariableReferenceExpression("a");
        var lambda = new LambdaExpression { Body = new ExpressionCollectionStatement(expression) };
        AssertRejected(lambda, () => Set(lambda.Body, operation, lambda));
        Assert.Same(expression, Assert.Single(lambda.Body));
    }

    [Fact]
    public void Property_RejectsTheValueOfAnotherPropertyOfTheSameParent()
    {
        var condition = new ConditionStatement { Condition = Expression.True(), TrueStatements = new ReturnStatement() };
        var statements = condition.TrueStatements;
        Assert.Throws<ArgumentException>(() => condition.FalseStatements = statements);
        Assert.Null(condition.FalseStatements);
        Assert.Same(condition, statements.Parent);

        // The current value
        condition.TrueStatements = statements;
        Assert.Same(condition, statements.Parent);

        // Move the value
        condition.TrueStatements = null;
        Assert.Null(statements.Parent);
        condition.FalseStatements = statements;
        Assert.Same(condition, statements.Parent);
        Assert.Throws<ArgumentException>(() => condition.TrueStatements = statements);

        var operand = new VariableReferenceExpression("a");
        Assert.Throws<ArgumentException>(() => new BinaryExpression(BinaryOperator.Add, operand, operand));

        // The collections also clear the place of the items that they remove
        var list = new ExpressionCollectionStatement(new VariableReferenceExpression("b"));
        var item = list[0];
        list.RemoveAt(0);
        condition.Condition = item;
        Assert.Same(condition, item.Parent);
    }

    [Fact]
    public void Property_AcceptsACollectionCreatedWithTheParent()
    {
        var method = new MethodDeclaration("M");
        var statement = new ReturnStatement();
        var statements = new StatementCollection(method) { statement };
        method.Statements = statements;
        Assert.Same(method, statements.Parent);
        Assert.Same(method, statement.Parent);

        var condition = new ConditionStatement();
        statements = new StatementCollection(condition);
        condition.TrueStatements = statements;
        Assert.Throws<ArgumentException>(() => condition.FalseStatements = statements);
    }

    [Fact]
    public void SetParent_WithoutFieldOccupiesAPlace()
    {
        var value = new VariableReferenceExpression("a");
        var statement = new CustomStatement { First = value };

        // The method does not know the current value of the property
        statement.First = value;
        Assert.Same(statement, value.Parent);

        Assert.Throws<ArgumentException>(() => statement.Second = value);
        Assert.Null(statement.Second);
        Assert.Same(statement, value.Parent);
        Assert.Throws<ArgumentException>(() => new ReturnStatement(value));

        var nested = new CustomStatement();
        var lambda = new StatementLambdaExpression { Body = nested };
        Assert.Throws<ArgumentException>(() => nested.First = lambda);
        Assert.Null(nested.First);
        Assert.Null(lambda.Parent);
    }

    [Fact]
    public void Collection_RemoveDetachesTheStoredItem()
    {
        var statement = new EqualStatement();
        var statements = new StatementCollection(new MethodDeclaration("M")) { statement };
        var otherStatement = new EqualStatement();
        var otherStatements = new StatementCollection(new MethodDeclaration("N")) { otherStatement };
        Assert.True(statements.Remove(otherStatement));
        Assert.Empty(statements);
        Assert.Null(statement.Parent);
        Assert.Same(otherStatements.Parent, otherStatement.Parent);
        statements.Add(statement);
        Assert.Throws<ArgumentException>(() => statements.Add(otherStatement));

        var argument = new EqualArgument();
        var arguments = new MethodArgumentCollection(new MethodDeclaration("M")) { argument };
        var otherArgument = new EqualArgument();
        var otherArguments = new MethodArgumentCollection(new MethodDeclaration("N")) { otherArgument };
        Assert.True(arguments.Remove(otherArgument));
        Assert.Empty(arguments);
        Assert.Null(argument.Parent);
        Assert.Same(otherArguments.Parent, otherArgument.Parent);
        arguments.Add(argument);
        Assert.Throws<ArgumentException>(() => arguments.Add(otherArgument));

        var expression = new EqualExpression();
        var expressions = new ExpressionCollectionStatement(expression);
        var otherExpression = new EqualExpression();
        var otherExpressions = new ExpressionCollectionStatement(otherExpression);
        Assert.True(expressions.Remove(otherExpression));
        Assert.Empty(expressions);
        Assert.Null(expression.Parent);
        Assert.Same(otherExpressions, otherExpression.Parent);
        expressions.Add(expression);
        Assert.Throws<ArgumentException>(() => expressions.Add(otherExpression));

        Assert.False(expressions.Remove(new VariableReferenceExpression("a")));
        Assert.Single(expressions);
    }

    /// <summary>Checks that an action that would put <paramref name="ancestor"/> below itself throws and does not change the tree.</summary>
    private static void AssertRejected(CodeObject ancestor, Action action)
    {
        var generator = new DerivedExpressionGenerator();
        var code = generator.Write(ancestor);
        Assert.Throws<ArgumentException>(action);
        Assert.Null(ancestor.Parent);
        Assert.Null(ancestor.ContainingCollection);
        Assert.Equal(code, generator.Write(ancestor));
    }

    private static void Set<T>(IList<T> collection, string operation, T item)
    {
        switch (operation)
        {
            case "add":
                collection.Add(item);
                break;
            case "insert":
                collection.Insert(0, item);
                break;
            default:
                collection[0] = item;
                break;
        }
    }

    private static void Set(ExpressionCollectionStatement collection, string operation, Expression item)
    {
        switch (operation)
        {
            case "add":
                collection.Add(item);
                break;
            case "insert":
                collection.Insert(0, item);
                break;
            default:
                collection[0] = item;
                break;
        }
    }

    private sealed class ArgumentWithArguments : MethodArgumentDeclaration
    {
        public MethodArgumentCollection? Arguments
        {
            get;
            set => SetParent(ref field, value);
        }
    }

    private sealed class LambdaExpression : Expression
    {
        public ExpressionCollectionStatement? Body
        {
            get;
            set => SetParent(ref field, value);
        }
    }

    private sealed class StatementLambdaExpression : Expression
    {
        public Statement? Body
        {
            get;
            set => SetParent(ref field, value);
        }
    }

    private sealed class CustomStatement : Statement
    {
        public Expression? First
        {
            get;
            set => field = SetParent(value);
        }

        public Expression? Second
        {
            get;
            set => SetParent(ref field, value);
        }
    }

    private sealed class EqualStatement : Statement
    {
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is EqualStatement;
        public override int GetHashCode() => 0;
    }

    private sealed class EqualArgument : MethodArgumentDeclaration
    {
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is EqualArgument;
        public override int GetHashCode() => 0;
    }

    private sealed class EqualExpression : Expression
    {
        public override bool Equals([NotNullWhen(true)] object? obj) => obj is EqualExpression;
        public override int GetHashCode() => 0;
    }

    private sealed class DerivedExpressionGenerator : CSharpCodeGenerator
    {
        protected override void WriteExpression(IndentedTextWriter writer, Expression? expression)
        {
            if (expression is LambdaExpression lambda)
            {
                writer.Write("() => ");
                WriteStatement(writer, lambda.Body!);
            }
            else
            {
                base.WriteExpression(writer, expression);
            }
        }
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
