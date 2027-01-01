using Meziantou.Framework.CodeDom.Tests;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.CodeDom.Fuzz;

public static partial class CodeDomFuzzTargets
{
    private const int MaxExpressionDepth = 8;
    private const int MaxStatementDepth = 4;
    private const string PlaceholderName = "zzPlaceholder";

    // The reserved keywords, "field" and "await" are escaped
    private static readonly string[] Names = ["a", "b", "Value", "_", "event", "class", "field", "await", "value", "from", "when", "record", "async", "é"];

    private static readonly object?[] LiteralValues =
    [
        null, true, 0, 1, -1, int.MinValue, (sbyte)-1, (byte)1, (short)-1, (ushort)1, 1u, 1L, -1L, long.MinValue, 1uL, 1.5f, -1.5f, -0f, float.NaN, float.NegativeInfinity,
        1.5d, -1.5d, -0d, 1e300d, double.PositiveInfinity, 1.5m, -1.5m, new decimal(0, 0, 0, isNegative: true, scale: 0), new decimal(0, 0, 0, isNegative: true, scale: 2), 'a', '\'', '\\', "", "a\"b", "\\", "\n",
    ];

    private static readonly Func<TypeReference>[] Types =
    [
        () => typeof(int), () => typeof(string), () => typeof(int?), () => typeof(List<int?>), () => typeof(int[][,]), () => typeof(Dictionary<string, int>.Enumerator), () => typeof(DayOfWeek),
        () => new TypeReference(typeof(string)).MakeNullable(), () => new TypeReference(typeof(int[])).MakeNullable().MakeArray(2), () => new TypeParameter("T"), () => new TypeReference("N.event"),
    ];

    private static readonly UnaryOperator[] UnaryOperators = [.. Enum.GetValues<UnaryOperator>().Where(op => op is not UnaryOperator.None)];
    private static readonly BinaryOperator[] BinaryOperators = [.. Enum.GetValues<BinaryOperator>().Where(op => op is not BinaryOperator.None)];

    private static readonly Modifiers[] OperatorModifiers =
    [
        Modifiers.None, Modifiers.Implicit, Modifiers.Explicit, Modifiers.Abstract, Modifiers.Abstract | Modifiers.Implicit, Modifiers.Abstract | Modifiers.Explicit, Modifiers.Virtual,
    ];

    private static readonly NullableContext[] NullableContexts = Enum.GetValues<NullableContext>();

    private static readonly Type[] SimpleTypes = [typeof(int), typeof(string), typeof(object), typeof(DayOfWeek), typeof(Uri), typeof(decimal), typeof(Environment.SpecialFolder)];

    private static readonly Type[] GenericTypes =
    [
        typeof(List<>), typeof(Nullable<>), typeof(Dictionary<,>), typeof(List<>.Enumerator), typeof(Dictionary<,>.KeyCollection), typeof(Dictionary<,>.KeyCollection.Enumerator), typeof(ValueTuple<,,>),
    ];

    /// <summary>
    /// The input describes a tree of statements and expressions, one byte per choice. Roslyn reads the generated code as the same
    /// tree, without any error, and each statement has the expected nullable context. Each object has the parent that contains it, and
    /// an object cannot be added below itself.
    /// </summary>
    [FuzzTarget("codedom-tree")]
    [FuzzSeedSource(nameof(GetTreeSeeds))]
    internal static void Tree(ReadOnlySpan<byte> data)
    {
        var input = data;
        var statements = CreateStatements(ref data, depth: 0);
        var code = statements.ToCsharpString();
        var body = SyntaxDescriber.ParseBody(code, out var errors);
        FuzzAssert.True(errors.Count is 0, $"The code has errors: {string.Join("; ", errors)}\n{code}");
        FuzzAssert.Equal(SyntaxDescriber.Describe(statements), SyntaxDescriber.Describe(body), $"The code is read as another tree:\n{code}");

        var visitor = new CountingVisitor();
        visitor.Visit(statements);
        FuzzAssert.True(visitor.HasDuplicates is false, $"An object is visited twice:\n{code}");
        FuzzAssert.True(visitor.ObjectWithWrongParent is null, $"The parent of {visitor.ObjectWithWrongParent} is not the object that contains it:\n{code}");

        // The three kinds of objects that have descendants: a collection, a statement and an expression
        CheckAncestorIsRejected(statements);
        if (statements.Count > 0)
        {
            var statement = statements[0];
            statements.RemoveAt(0);
            CheckAncestorIsRejected(statement);
        }

        if (!input.IsEmpty)
        {
            input = input[1..];
            CheckAncestorIsRejected(CreateExpression(ref input, depth: 0));
        }
    }

    /// <summary>Checks that <paramref name="root"/> cannot be added below itself, and that the attempts do not change the tree.</summary>
    private static void CheckAncestorIsRejected(CodeObject root)
    {
        var code = root.ToCsharpString();
        var visitor = new CountingVisitor();
        visitor.Visit(root);
        foreach (var descendant in visitor.Objects)
        {
            try
            {
                if (!TryAddBelow(descendant, root))
                    continue;
            }
            catch (ArgumentException)
            {
                continue;
            }

            // The code cannot be written: the generation does not end
            FuzzAssert.Fail($"The object is added below its descendant {descendant.GetType()}:\n{code}");
        }

        FuzzAssert.True(root.Parent is null, $"The root has a parent:\n{code}");
        FuzzAssert.Equal(code, root.ToCsharpString(), "The rejected objects change the tree");
    }

    /// <summary>Adds <paramref name="value"/> to <paramref name="parent"/>, or returns <see langword="false"/> when the parent cannot contain this kind of object.</summary>
    private static bool TryAddBelow(CodeObject parent, CodeObject value)
    {
        switch (parent, value)
        {
            case (StatementCollection { Count: 0 } o, Statement statement):
                o.Add(statement);
                return true;
            case (StatementCollection { Count: 1 } o, Statement statement):
                o[0] = statement;
                return true;
            case (StatementCollection o, Statement statement):
                o.Insert(1, statement);
                return true;
            case (ConditionStatement o, StatementCollection statements):
                o.FalseStatements = statements;
                return true;
            case (WhileStatement o, StatementCollection statements):
                o.Body = statements;
                return true;
            case (IterationStatement o, StatementCollection statements):
                o.Body = statements;
                return true;
            case (IterationStatement o, Statement statement):
                o.Initialization = statement;
                return true;
            case (UsingStatement o, StatementCollection statements):
                o.Body = statements;
                return true;
            case (UsingStatement o, Statement statement):
                o.Statement = statement;
                return true;
            case (TryCatchFinallyStatement o, StatementCollection statements):
                o.Finally = statements;
                return true;
            case (CatchClause o, StatementCollection statements):
                o.Body = statements;
                return true;
            case (UnaryExpression o, Expression expression):
                o.Expression = expression;
                return true;
            case (BinaryExpression o, Expression expression):
                o.RightExpression = expression;
                return true;
            case (MemberReferenceExpression o, Expression expression):
                o.TargetObject = expression;
                return true;
            case (MethodInvokeExpression o, Expression expression):
                o.Arguments.Add(expression);
                return true;
            case (ArrayIndexerExpression o, Expression expression):
                o.Indices[0] = expression;
                return true;
            case (NewObjectExpression o, Expression expression):
                o.Arguments.Insert(0, expression);
                return true;
            case (NewArrayExpression o, Expression expression):
                o.Arguments[0] = expression;
                return true;
            case (CastExpression o, Expression expression):
                o.Expression = expression;
                return true;
            case (ConvertExpression o, Expression expression):
                o.Expression = expression;
                return true;
            case (IsInstanceOfTypeExpression o, Expression expression):
                o.Expression = expression;
                return true;
            case (AwaitExpression o, Expression expression):
                o.Expression = expression;
                return true;
            case (NameofExpression o, Expression expression):
                o.Expression = expression;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// The input describes an operator and the type that declares it, one byte per choice. Roslyn reads the operator with
    /// its modifiers, and a conversion without a return type converts to the declaring type. Only an abstract operator without
    /// statements has no body.
    /// </summary>
    [FuzzTarget("codedom-operator")]
    [FuzzSeedSource(nameof(GetOperatorSeeds))]
    internal static void Operator(ReadOnlySpan<byte> data)
    {
        var name = ReadName(ref data);
        TypeDeclaration type = (FuzzReader.ReadByte(ref data) % 5) switch
        {
            0 => new ClassDeclaration(name),
            1 => new StructDeclaration(name),
            2 => new RecordDeclaration(name),
            3 => new RecordStructDeclaration(name),
            _ => new InterfaceDeclaration(name),
        };
        for (var count = FuzzReader.ReadByte(ref data) % 4; count > 0; count--)
        {
            ((IParametrableType)type).Parameters.Add(new TypeParameter(ReadName(ref data)));
        }

        // The type parameters of the outer type are not a part of the name of the nested type
        var outerType = new ClassDeclaration("Outer") { Parameters = { new TypeParameter("TOuter") } };
        outerType.AddType(type);

        var modifiers = FuzzReader.Pick(OperatorModifiers, FuzzReader.ReadByte(ref data));
        var isConversion = (modifiers & (Modifiers.Implicit | Modifiers.Explicit)) is not Modifiers.None;
        var member = ((IMemberContainer)type).AddMember(new OperatorDeclaration(isConversion ? null : "+") { Modifiers = Modifiers.Static | modifiers });
        if (!isConversion || FuzzReader.ReadByte(ref data) % 2 == 1)
        {
            member.ReturnType = ReadType(ref data);
        }

        member.Arguments.Add(new MethodArgumentDeclaration(ReadType(ref data), ReadName(ref data)));
        if (FuzzReader.ReadByte(ref data) % 2 == 1)
        {
            member.Statements.Add(new ReturnStatement(new DefaultValueExpression()));
        }

        var code = outerType.ToCsharpString();
        var root = CSharpSyntaxTree.ParseText(code, new CSharpParseOptions(LanguageVersion.Preview)).GetRoot();
        var errors = root.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error).ToList();
        FuzzAssert.True(errors.Count is 0, $"The code has errors: {string.Join("; ", errors)}\n{code}");

        var operators = root.DescendantNodes().OfType<BaseMethodDeclarationSyntax>().ToList();
        FuzzAssert.Equal(1, operators.Count, $"The code is not read as one operator:\n{code}");
        var syntax = operators[0];
        FuzzAssert.Equal(isConversion, syntax is ConversionOperatorDeclarationSyntax, $"The code is read as another kind of operator:\n{code}");
        FuzzAssert.Equal(modifiers.HasFlag(Modifiers.Abstract), syntax.Modifiers.Any(SyntaxKind.AbstractKeyword), $"The abstract modifier is not the same:\n{code}");

        // An abstract operator cannot have a body, and the other ones need one
        FuzzAssert.Equal(modifiers.HasFlag(Modifiers.Abstract) && member.Statements.Count == 0, syntax.Body is null, $"The body is not expected, or is missing:\n{code}");
        FuzzAssert.Equal(member.Statements.Count, syntax.Body?.Statements.Count ?? 0, $"The statements are not the same:\n{code}");

        if (member.ReturnType is null)
        {
            var declaringType = (TypeDeclarationSyntax)syntax.Parent!;
            var expected = declaringType.Identifier.ValueText + declaringType.TypeParameterList?.ToString();
            var returnType = ((ConversionOperatorDeclarationSyntax)syntax).Type;
            var actual = returnType is SimpleNameSyntax simpleName ? simpleName.Identifier.ValueText + (returnType as GenericNameSyntax)?.TypeArgumentList.ToString() : returnType.ToString();
            FuzzAssert.Equal(expected, actual, $"The conversion does not convert to the declaring type:\n{code}");
        }
    }

    /// <summary>
    /// The input describes a type, one byte per choice: a <see cref="Type"/> converted to a type reference, then changed by
    /// <see cref="TypeReference.MakeArray(int)"/> and <see cref="TypeReference.MakeNullable(NullableAnnotation)"/>. The syntax that Roslyn reads designates the same type.
    /// </summary>
    [FuzzTarget("codedom-type")]
    [FuzzSeedSource(nameof(GetTypeSeeds))]
    internal static void TypeName(ReadOnlySpan<byte> data)
    {
        var type = CreateType(ref data, depth: 0);
        var reference = new TypeReference(type);
        var expected = DescribeType(type);
        var isNullable = false;
        for (var i = 0; i < 6 && !data.IsEmpty; i++)
        {
            var operation = FuzzReader.ReadByte(ref data) % 5;
            var previousCode = new TypeOfExpression(reference).ToCsharpString();
            var previous = reference;
            if (operation == 0)
            {
                // There is no nullable pointer
                if (isNullable || expected.EndsWith('*', StringComparison.Ordinal))
                    continue;

                reference = reference.MakeNullable();
                expected = $"?({expected})";
                isNullable = true;
            }
            else if (operation == 1)
            {
                reference = reference.Clone();
            }
            else
            {
                var rank = operation - 1;
                reference = reference.MakeArray(rank);
                expected = $"array{rank}({expected})";
                isNullable = false;
            }

            FuzzAssert.Equal(previousCode, new TypeOfExpression(previous).ToCsharpString(), "The operation changes the original type reference");
        }

        var code = new TypeOfExpression(reference).ToCsharpString();
        var expression = SyntaxDescriber.ParseExpression(code, out var errors);
        FuzzAssert.True(errors.Count is 0, $"The code {code} has errors: {string.Join("; ", errors)}");
        FuzzAssert.True(expression is TypeOfExpressionSyntax, $"The code {code} is not read as a typeof expression");
        FuzzAssert.Equal(expected, DescribeType(((TypeOfExpressionSyntax)expression).Type), $"The code {code} designates another type than {type}");

        // The same type as the type of the elements of a new array
        code = new NewArrayExpression(reference, 3).ToCsharpString();
        expression = SyntaxDescriber.ParseExpression(code, out errors);
        FuzzAssert.True(errors.Count is 0, $"The code {code} has errors: {string.Join("; ", errors)}");
        FuzzAssert.True(expression is ArrayCreationExpressionSyntax, $"The code {code} is not read as an array creation");
        FuzzAssert.Equal($"array1({expected})", DescribeType(((ArrayCreationExpressionSyntax)expression).Type), $"The code {code} creates another array");
    }

    /// <summary>The input is an identifier, which can be a keyword. Roslyn reads it as this identifier at each place where a name is written.</summary>
    [FuzzTarget("codedom-name")]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    internal static void Name(string name)
    {
        // The compiler removes the formatting characters from the identifiers
        if (!SyntaxFacts.IsValidIdentifier(name) || name.Any(c => char.GetUnicodeCategory(c) is UnicodeCategory.Format))
            return;

        var expectedTokens = GetTokens(CreateCompilationUnitWithNames(PlaceholderName).ToCsharpString());
        var code = CreateCompilationUnitWithNames(name).ToCsharpString();
        var tree = CSharpSyntaxTree.ParseText(code);
        var errors = tree.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error).ToList();
        FuzzAssert.True(errors.Count is 0, $"The name {FuzzAssert.Format(name)} gives errors: {string.Join("; ", errors)}\n{code}");
        FuzzAssert.True(expectedTokens.SequenceEqual(GetTokens(code)), $"The name {FuzzAssert.Format(name)} changes the tokens of the code:\n{code}");

        List<(SyntaxKind Kind, string Text, SyntaxKind? ParentKind)> GetTokens(string code)
        {
            return CSharpSyntaxTree.ParseText(code).GetRoot().DescendantTokens()
                .Select(token => (token.Kind(), token.ValueText == PlaceholderName ? name : token.ValueText, token.Parent?.Kind()))
                .ToList();
        }
    }

    private static CompilationUnit CreateCompilationUnitWithNames(string name)
    {
        var unit = new CompilationUnit();
        unit.AddUsing("N." + name);
        var ns = unit.AddNamespace("N." + name + ".Sub");
        var type = ns.AddType(new ClassDeclaration(name));
        ns.AddType(new EnumerationDeclaration("E") { Members = { new EnumerationMember(name) } });
        ns.AddType(new DelegateDeclaration(name));

        var parameter = new TypeParameter(name) { Constraints = { new ClassTypeParameterConstraint() } };
        var user = ns.AddType(new InterfaceDeclaration("I") { Parameters = { parameter } });
        user.AddMember(new FieldDeclaration(name, type));
        user.AddMember(new FieldDeclaration("f", parameter));
        user.AddMember(new FieldDeclaration("g", new TypeReference(parameter).MakeNullable().MakeArray(1)));
        user.AddMember(new EventFieldDeclaration(name, new TypeReference(user)));
        user.AddMember(new PropertyDeclaration(name, parameter) { Getter = new ReturnStatement(new VariableReferenceExpression(name)) });
        user.AddMember(new PropertyDeclaration("P", type) { Setter = new AssignStatement(new VariableReferenceExpression(name), new CastExpression(new ValueArgumentExpression(), parameter)) });
        var method = user.AddMember(new MethodDeclaration(name) { Modifiers = Modifiers.Async, ReturnType = parameter, Parameters = { new TypeParameter(name) } });
        method.AddArgument(name, parameter);
        method.Statements =
        [
            new VariableDeclarationStatement(name, parameter, new DefaultValueExpression(parameter)),
            new ExpressionStatement(new MemberReferenceExpression(new VariableReferenceExpression("x"), name).InvokeMethod(new MethodInvokeArgumentExpression(name, new ArgumentReferenceExpression(name)))),
            new ReturnStatement(new BinaryExpression(BinaryOperator.Add, new VariableReferenceExpression(name), new IsInstanceOfTypeExpression(new VariableReferenceExpression(name), type))),
            new TryCatchFinallyStatement { Try = [], Catch = [new CatchClause { ExceptionType = type, ExceptionVariableName = name }] },

            // The places where a contextual keyword can start a query expression, a partial member, a deconstruction or a pattern
            new ReturnStatement(new BinaryExpression(BinaryOperator.Multiply, CreateCall(new VariableReferenceExpression(name)), new VariableReferenceExpression("y"))),
            new ReturnStatement(new BinaryExpression(BinaryOperator.Multiply, new AwaitExpression(CreateCall(new VariableReferenceExpression(name))), new VariableReferenceExpression("y"))),
            new ReturnStatement(new BinaryExpression(BinaryOperator.Multiply, CreateCall(new MemberReferenceExpression(new VariableReferenceExpression("x"), name)), new VariableReferenceExpression("y"))),
            new AssignStatement(CreateCall(new VariableReferenceExpression(name)), new VariableReferenceExpression("y")),
            new AssignStatement(CreateCall(new MemberReferenceExpression(new VariableReferenceExpression("x"), name)), new VariableReferenceExpression("y")),
            new ReturnStatement(new IsInstanceOfTypeExpression(new VariableReferenceExpression("x"), parameter)),
            new ReturnStatement(new IsInstanceOfTypeExpression(new VariableReferenceExpression("x"), new TypeReference(parameter).MakeArray(1))),
            new ReturnStatement(new IsInstanceOfTypeExpression(new VariableReferenceExpression("x"), new TypeReference(parameter).MakeNullable())),
        ];
        return unit;

        static MethodInvokeExpression CreateCall(Expression method) => new(method, new VariableReferenceExpression("a"), new VariableReferenceExpression("b"));
    }

    private static StatementCollection CreateStatements(ref ReadOnlySpan<byte> data, int depth)
    {
        var result = new StatementCollection();
        var count = depth == 0 ? 8 : FuzzReader.ReadByte(ref data) % 4;
        for (var i = 0; i < count && !data.IsEmpty; i++)
        {
            var option = FuzzReader.ReadByte(ref data);
            var statement = CreateStatement(ref data, option % 32, depth);
            statement.NullableContext = NullableContexts[option / 32 % NullableContexts.Length];
            result.Add(statement);
        }

        return result;
    }

    private static Statement CreateStatement(ref ReadOnlySpan<byte> data, int kind, int depth)
    {
        // The nested blocks are the last kinds
        if (depth >= MaxStatementDepth)
        {
            kind %= 14;
        }

        switch (kind)
        {
            case 0:
                return new ReturnStatement(CreateExpression(ref data, 0));
            case 1:
                return new ExpressionStatement(CreateStatementExpression(ref data));
            case 2:
                return new VariableDeclarationStatement(ReadName(ref data), ReadType(ref data), CreateExpression(ref data, 0));
            case 3:
                return new VariableDeclarationStatement(ReadName(ref data), type: null, CreateExpression(ref data, 0));
            case 4:
                return new AssignStatement(CreateExpression(ref data, 0), CreateExpression(ref data, 0));
            case 5:
                return new AddEventHandlerStatement(CreateExpression(ref data, 0), CreateExpression(ref data, 0));
            case 6:
                return new RemoveEventHandlerStatement(CreateExpression(ref data, 0), CreateExpression(ref data, 0));
            case 7:
                return new ThrowStatement(FuzzReader.ReadByte(ref data) % 2 == 0 ? null : CreateExpression(ref data, 0));
            case 8:
                return new YieldReturnStatement(CreateExpression(ref data, 0));
            case 9:
                return new YieldBreakStatement();
            case 10:
                return new ExitLoopStatement();
            case 11:
                return new GotoNextLoopIterationStatement();
            case 12:
                return new MethodExitStatement();
            case 13:
                return new CommentStatement("comment");
            case 14:
                return new ExpressionCollectionStatement(CreateStatementExpression(ref data), CreateStatementExpression(ref data));
            case 15 or 16:
                return new WhileStatement { Condition = CreateExpression(ref data, 0), Body = CreateStatements(ref data, depth + 1) };
            case 17 or 18:
                return new IterationStatement
                {
                    Initialization = CreateInlineStatement(ref data, isDeclarationAllowed: true),
                    Condition = CreateExpression(ref data, 0),
                    IncrementStatement = CreateInlineStatement(ref data, isDeclarationAllowed: false),
                    Body = CreateStatements(ref data, depth + 1),
                };
            case 19 or 20:
                return new UsingStatement
                {
                    Statement = FuzzReader.ReadByte(ref data) % 2 == 0 ? new VariableDeclarationStatement(ReadName(ref data), ReadType(ref data), CreateExpression(ref data, 0)) : new ExpressionStatement(CreateExpression(ref data, 0)),
                    Body = CreateStatements(ref data, depth + 1),
                };
            case 21 or 22:
                return new TryCatchFinallyStatement
                {
                    Try = CreateStatements(ref data, depth + 1),
                    Catch = [new CatchClause { ExceptionType = typeof(Exception), ExceptionVariableName = ReadName(ref data), Body = CreateStatements(ref data, depth + 1) }],
                    Finally = FuzzReader.ReadByte(ref data) % 2 == 0 ? null : CreateStatements(ref data, depth + 1),
                };
            default:
                return new ConditionStatement
                {
                    Condition = CreateExpression(ref data, 0),
                    TrueStatements = CreateStatements(ref data, depth + 1),
                    FalseStatements = FuzzReader.ReadByte(ref data) % 2 == 0 ? null : CreateStatements(ref data, depth + 1),
                };
        }
    }

    /// <summary>Creates the initialization or the increment of a <c>for</c>.</summary>
    private static Statement? CreateInlineStatement(ref ReadOnlySpan<byte> data, bool isDeclarationAllowed)
    {
        Statement? statement = (FuzzReader.ReadByte(ref data) % 7) switch
        {
            0 => null,
            1 => new ExpressionStatement(CreateStatementExpression(ref data)),
            2 => new ExpressionCollectionStatement(CreateStatementExpression(ref data), CreateStatementExpression(ref data)),
            3 => new AssignStatement(CreateTarget(ref data), CreateExpression(ref data, 0)),
            4 => new AddEventHandlerStatement(CreateTarget(ref data), CreateExpression(ref data, 0)),
            5 when isDeclarationAllowed => new VariableDeclarationStatement(ReadName(ref data), ReadType(ref data), CreateExpression(ref data, 0)),
            _ => new RemoveEventHandlerStatement(CreateTarget(ref data), CreateExpression(ref data, 0)),
        };

        return statement;
    }

    /// <summary>Creates the left side of an assignment. The result of an <c>await</c> cannot be assigned, and C# reads it as a declaration at the start of a <c>for</c>.</summary>
    private static Expression CreateTarget(ref ReadOnlySpan<byte> data)
    {
        var expression = CreateExpression(ref data, 0);
        return expression is AwaitExpression ? new MemberReferenceExpression(expression, "Value") : expression;
    }

    /// <summary>Creates an expression that C# accepts as a statement.</summary>
    private static Expression CreateStatementExpression(ref ReadOnlySpan<byte> data)
    {
        var option = FuzzReader.ReadByte(ref data);
        return (option % 4) switch
        {
            0 => new UnaryExpression(UnaryOperators[(int)UnaryOperator.PreIncrement - 1 + (option / 4 % 4)], CreateExpression(ref data, 1)),
            1 => new MethodInvokeExpression(CreateExpression(ref data, 1), CreateExpression(ref data, 1)),
            2 => new AwaitExpression(CreateExpression(ref data, 1)),
            _ => new NewObjectExpression(typeof(object), CreateExpression(ref data, 1)),
        };
    }

    private static Expression CreateExpression(ref ReadOnlySpan<byte> data, int depth)
    {
        var kind = FuzzReader.ReadByte(ref data);
        if (depth >= MaxExpressionDepth || data.IsEmpty)
        {
            kind %= 8;
        }

        depth++;
        switch (kind % 28)
        {
            case 0 or 1:
                return new VariableReferenceExpression(ReadName(ref data));
            case 2:
                return new ArgumentReferenceExpression(ReadName(ref data));
            case 3 or 4:
                return new LiteralExpression(FuzzReader.Pick(LiteralValues, FuzzReader.ReadByte(ref data)));
            case 5:
                return new ThisExpression();
            case 6:
                return new TypeOfExpression(ReadType(ref data));
            case 7:
                return new DefaultValueExpression(ReadType(ref data));
            case 8 or 9:
                return new MemberReferenceExpression(CreateExpression(ref data, depth), ReadName(ref data));
            case 10:
                return new MemberReferenceExpression(new TypeReferenceExpression(FuzzReader.Pick(Types, 0)()), ReadName(ref data));
            case 11 or 12:
                return new MethodInvokeExpression(CreateExpression(ref data, depth), CreateArguments(ref data, depth));
            case 13:
                return new MethodInvokeExpression(new MemberReferenceExpression(CreateExpression(ref data, depth), ReadName(ref data)), [ReadType(ref data), ReadType(ref data)], CreateArguments(ref data, depth));
            case 14:
                return new ArrayIndexerExpression(CreateExpression(ref data, depth), CreateExpression(ref data, depth));
            case 15:
                return new NewObjectExpression(typeof(List<int>), CreateArguments(ref data, depth));
            case 16:
                return new NewArrayExpression(ReadType(ref data), CreateExpression(ref data, depth));
            case 17:
                return new CastExpression(CreateExpression(ref data, depth), ReadType(ref data));
            case 18:
                return new ConvertExpression(CreateExpression(ref data, depth), ReadType(ref data));
            case 19:
                return new IsInstanceOfTypeExpression(CreateExpression(ref data, depth), ReadType(ref data));
            case 20:
                return new AwaitExpression(CreateExpression(ref data, depth));
            case 21:
                return new NameofExpression(CreateExpression(ref data, depth));
            case 22 or 23 or 24:
                return new UnaryExpression(FuzzReader.Pick(UnaryOperators, FuzzReader.ReadByte(ref data)), CreateExpression(ref data, depth));
            default:
                return new BinaryExpression(FuzzReader.Pick(BinaryOperators, FuzzReader.ReadByte(ref data)), CreateExpression(ref data, depth), CreateExpression(ref data, depth));
        }
    }

    private static Expression[] CreateArguments(ref ReadOnlySpan<byte> data, int depth)
    {
        var option = FuzzReader.ReadByte(ref data);
        var result = new Expression[option % 3];
        for (var i = 0; i < result.Length; i++)
        {
            result[i] = CreateExpression(ref data, depth);
        }

        return result;
    }

    private static string ReadName(ref ReadOnlySpan<byte> data) => FuzzReader.Pick(Names, FuzzReader.ReadByte(ref data));

    private static TypeReference ReadType(ref ReadOnlySpan<byte> data) => FuzzReader.Pick(Types, FuzzReader.ReadByte(ref data))();

    private static Type CreateType(ref ReadOnlySpan<byte> data, int depth)
    {
        var kind = depth > 4 ? 0 : FuzzReader.ReadByte(ref data) % 6;
        switch (kind)
        {
            case 0 or 1:
                return FuzzReader.Pick(SimpleTypes, FuzzReader.ReadByte(ref data));
            case 2:
                var rank = (FuzzReader.ReadByte(ref data) % 3) + 1;
                var elementType = CreateType(ref data, depth + 1);
                return rank == 1 ? elementType.MakeArrayType() : elementType.MakeArrayType(rank);
            case 3:
                var pointer = typeof(int);
                for (var count = FuzzReader.ReadByte(ref data) % 3; count >= 0; count--)
                {
                    pointer = pointer.MakePointerType();
                }

                return pointer.MakeArrayType();
            default:
                var definition = FuzzReader.Pick(GenericTypes, FuzzReader.ReadByte(ref data));
                var arguments = new Type[definition.GetGenericArguments().Length];
                for (var i = 0; i < arguments.Length; i++)
                {
                    arguments[i] = CreateType(ref data, depth + 1);
                }

                // The other types are not constrained
                if (definition == typeof(Nullable<>) && (!arguments[0].IsValueType || Nullable.GetUnderlyingType(arguments[0]) is not null))
                    return arguments[0];

                return definition.MakeGenericType(arguments);
        }
    }

    private static string DescribeType(Type type)
    {
        if (type.IsArray)
            return $"array{type.GetArrayRank().ToString(CultureInfo.InvariantCulture)}({DescribeType(type.GetElementType()!)})";

        if (type.IsPointer)
            return DescribeType(type.GetElementType()!) + "*";

        if (Nullable.GetUnderlyingType(type) is { } underlyingType)
            return $"?({DescribeType(underlyingType)})";

        // Each part of the name has its own arguments
        var arguments = type.GetGenericArguments();
        var declaringTypes = new Stack<Type>();
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            declaringTypes.Push(current);
        }

        var result = "global::" + type.Namespace;
        var index = 0;
        foreach (var part in declaringTypes)
        {
            var count = part.GetGenericArguments().Length;
            result += "." + part.Name.Split('`')[0];
            if (count > index)
            {
                result += $"<{string.Join(',', arguments[index..count].Select(DescribeType))}>";
                index = count;
            }
        }

        return result;
    }

    private static string DescribeType(TypeSyntax type)
    {
        switch (type)
        {
            case ArrayTypeSyntax arrayType:
                // The first rank is the one of the outermost array
                var result = DescribeType(arrayType.ElementType);
                foreach (var rank in arrayType.RankSpecifiers.Reverse())
                {
                    result = $"array{rank.Rank.ToString(CultureInfo.InvariantCulture)}({result})";
                }

                return result;

            case PointerTypeSyntax pointer:
                return DescribeType(pointer.ElementType) + "*";

            case NullableTypeSyntax nullable:
                return $"?({DescribeType(nullable.ElementType)})";

            case PredefinedTypeSyntax predefinedType:
                return predefinedType.Keyword.Kind() switch
                {
                    SyntaxKind.IntKeyword => "global::System.Int32",
                    SyntaxKind.StringKeyword => "global::System.String",
                    SyntaxKind.ObjectKeyword => "global::System.Object",
                    SyntaxKind.DecimalKeyword => "global::System.Decimal",
                    _ => predefinedType.ToString(),
                };

            case QualifiedNameSyntax { Left: AliasQualifiedNameSyntax { Name.Identifier.ValueText: "System" }, Right: GenericNameSyntax { Identifier.ValueText: "Nullable" } nullableName }:
                return $"?({DescribeType(nullableName.TypeArgumentList.Arguments[0])})";

            case QualifiedNameSyntax qualifiedName:
                return DescribeType(qualifiedName.Left) + "." + DescribeType(qualifiedName.Right);

            case AliasQualifiedNameSyntax aliasQualifiedName:
                return aliasQualifiedName.Alias.Identifier.Text + "::" + DescribeType(aliasQualifiedName.Name);

            case GenericNameSyntax genericName:
                return $"{genericName.Identifier.ValueText}<{string.Join(',', genericName.TypeArgumentList.Arguments.Select(DescribeType))}>";

            case SimpleNameSyntax name:
                return name.Identifier.ValueText;

            default:
                return $"[{type.Kind()} {type}]";
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTreeSeeds()
    {
        // One seed per kind of statement, then per pair of kinds of expressions
        for (var i = 0; i < 24; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"statement-{i}"), [(byte)(i + (32 * (i % 3))), 3, 1, 2, 3, 5, 0, 1, 1, 0, 1, 9, 0]);
        }

        for (byte parent = 8; parent < 28; parent++)
        {
            for (byte child = 0; child < 28; child++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"expression-{parent}-{child}"), parent is >= 22 ? [0, parent, child, child, 4, 1, 1, 0, 1] : [0, parent, child, 4, 1, 1, 0, 1]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetOperatorSeeds()
    {
        for (byte type = 0; type < 5; type++)
        {
            for (byte modifiers = 0; modifiers < OperatorModifiers.Length; modifiers++)
            {
                // Without type parameter, without return type and without statement, then with them
                yield return (string.Create(CultureInfo.InvariantCulture, $"operator-{type}-{modifiers}"), [2, type, 0, modifiers, 0, 0, 0, 0]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"generic-{type}-{modifiers}"), [2, type, 2, 0, 4, modifiers, 0, 1, 0, 0]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"body-{type}-{modifiers}"), [4, type, 1, 1, modifiers, 1, 1, 0, 0, 1]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTypeSeeds()
    {
        for (byte kind = 0; kind < 6; kind++)
        {
            for (byte option = 0; option < 7; option++)
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"type-{kind}-{option}"), [kind, option, 0, 1, 2, 1, 0, option, 0, 3, 2, 0]);
                yield return (string.Create(CultureInfo.InvariantCulture, $"nested-{kind}-{option}"), [2, option, kind, option, 0, 1, 2, 1, 0, 3, 0, 0, 2]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        foreach (var kind in SyntaxFacts.GetKeywordKinds())
        {
            var keyword = SyntaxFacts.GetText(kind);
            if (SyntaxFacts.IsValidIdentifier(keyword))
                yield return FuzzSeed.FromText("keyword-" + keyword, keyword);
        }

        foreach (var name in Names.Concat(["var", "dynamic", "nint", "é", "_1", "Name"]))
        {
            yield return FuzzSeed.FromText("name-" + name, name);
        }
    }

    private sealed class CountingVisitor : Visitor
    {
        private readonly HashSet<CodeObject> _visited = new(ReferenceEqualityComparer.Instance);
        private readonly Stack<CodeObject> _containers = new();

        public List<CodeObject> Objects { get; } = [];

        public bool HasDuplicates { get; private set; }

        public CodeObject? ObjectWithWrongParent { get; private set; }

        public override void Visit(CodeObject? codeObject)
        {
            if (codeObject is null)
                return;

            if (_visited.Add(codeObject))
            {
                Objects.Add(codeObject);
            }
            else
            {
                HasDuplicates = true;
            }

            if (_containers.TryPeek(out var container))
            {
                // The parent of an item is the parent of its collection
                var parent = container is IEnumerable<CodeObject> and not Statement ? container.Parent : container;
                if (codeObject.Parent != parent)
                {
                    ObjectWithWrongParent ??= codeObject;
                }
            }

            _containers.Push(codeObject);
            base.Visit(codeObject);
            _containers.Pop();
        }
    }
}
