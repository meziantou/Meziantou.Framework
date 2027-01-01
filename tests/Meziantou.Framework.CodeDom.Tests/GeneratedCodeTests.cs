using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.CodeDom.Tests;

/// <summary>Checks that Roslyn reads the generated code as the tree it is generated from.</summary>
public class GeneratedCodeTests
{
    private static readonly (string Name, Func<Expression> Create)[] Expressions =
    [
        ("variable", () => new VariableReferenceExpression("a")),
        ("argument", () => new ArgumentReferenceExpression("event")),
        ("member", () => new MemberReferenceExpression(new VariableReferenceExpression("a"), "B")),
        ("call", () => new MethodInvokeExpression(new VariableReferenceExpression("a"), 1, "b")),
        ("generic call", () => new MethodInvokeExpression(new VariableReferenceExpression("a"), [typeof(int?), typeof(List<int>)], 1)),
        ("call with a direction", () => new MethodInvokeExpression(new VariableReferenceExpression("a"), new MethodInvokeArgumentExpression("in", new VariableReferenceExpression("b"), Direction.Out))),
        ("index", () => new ArrayIndexerExpression(new VariableReferenceExpression("a"), 0, 1)),
        ("this", () => new ThisExpression()),
        ("value", () => new ValueArgumentExpression()),
        ("default", () => new DefaultValueExpression(typeof(int))),
        ("nameof", () => new NameofExpression(new VariableReferenceExpression("a"))),
        ("nameof type", () => new NameofExpression(new TypeReferenceExpression(typeof(string)))),
        ("new", () => new NewObjectExpression(typeof(List<int>), 1)),
        ("new array", () => new NewArrayExpression(typeof(int), 3)),
        ("new jagged array", () => new NewArrayExpression(typeof(int[][,]), 3)),
        ("cast", () => new CastExpression(new VariableReferenceExpression("a"), typeof(object))),
        ("as", () => new ConvertExpression(new VariableReferenceExpression("a"), typeof(int?))),
        ("is", () => new IsInstanceOfTypeExpression(new VariableReferenceExpression("a"), typeof(int?))),
        ("typeof", () => new TypeOfExpression(typeof(Dictionary<,>))),
        ("await", () => new AwaitExpression(new VariableReferenceExpression("a"))),
        ("await new array", () => new AwaitExpression(new NewArrayExpression(typeof(int), 3))),
        ("null", () => new LiteralExpression(null)),
        ("true", () => new LiteralExpression(true)),
        ("char", () => new LiteralExpression('\'')),
        ("string", () => new LiteralExpression("a\"b")),
        ("int", () => new LiteralExpression(1)),
        ("negative int", () => new LiteralExpression(-1)),
        ("byte", () => new LiteralExpression((byte)1)),
        ("ushort", () => new LiteralExpression((ushort)1)),
        ("negative sbyte", () => new LiteralExpression((sbyte)-1)),
        ("negative short", () => new LiteralExpression((short)-1)),
        ("negative long", () => new LiteralExpression(-1L)),
        ("negative float", () => new LiteralExpression(-1.5f)),
        ("negative double", () => new LiteralExpression(-1.5d)),
        ("negative zero", () => new LiteralExpression(-0d)),
        ("negative infinity", () => new LiteralExpression(double.NegativeInfinity)),
        ("negative decimal", () => new LiteralExpression(-1.5m)),
        ("negative zero decimal", () => new LiteralExpression(new decimal(0, 0, 0, isNegative: true, scale: 2))),
        .. Enum.GetValues<UnaryOperator>().Where(op => op is not UnaryOperator.None).Select(op => ("unary " + op, (Func<Expression>)(() => new UnaryExpression(op, new VariableReferenceExpression("a"))))),
        .. Enum.GetValues<BinaryOperator>().Where(op => op is not BinaryOperator.None).Select(op => ("binary " + op, (Func<Expression>)(() => new BinaryExpression(op, new VariableReferenceExpression("a"), new VariableReferenceExpression("b"))))),
    ];

    private static readonly (string Name, Func<Expression, Expression> Create)[] ExpressionParents =
    [
        ("member", child => new MemberReferenceExpression(child, "Length")),
        ("call", child => new MethodInvokeExpression(child, 1)),
        ("generic member call", child => new MethodInvokeExpression(new MemberReferenceExpression(child, "M"), [typeof(int)])),
        ("call argument", child => new MethodInvokeExpression(new VariableReferenceExpression("z"), child, 1)),
        ("named argument", child => new MethodInvokeExpression(new VariableReferenceExpression("z"), new MethodInvokeArgumentExpression("x", child))),
        ("index target", child => new ArrayIndexerExpression(child, 0)),
        ("index", child => new ArrayIndexerExpression(new VariableReferenceExpression("z"), child)),
        ("nameof", child => new NameofExpression(child)),
        ("new argument", child => new NewObjectExpression(typeof(object), child)),
        ("array size", child => new NewArrayExpression(typeof(int), child)),
        ("cast", child => new CastExpression(child, typeof(object))),
        ("cast to a name", child => new CastExpression(child, typeof(Uri))),
        ("as", child => new ConvertExpression(child, typeof(object))),
        ("as nullable", child => new ConvertExpression(child, typeof(int?))),
        ("is", child => new IsInstanceOfTypeExpression(child, typeof(int?))),
        ("await", child => new AwaitExpression(child)),
        .. Enum.GetValues<UnaryOperator>().Where(op => op is not UnaryOperator.None).Select(op => ("unary " + op, (Func<Expression, Expression>)(child => new UnaryExpression(op, child)))),
        .. Enum.GetValues<BinaryOperator>().Where(op => op is not BinaryOperator.None).Select(op => ("left of " + op, (Func<Expression, Expression>)(child => new BinaryExpression(op, child, new VariableReferenceExpression("z"))))),
        .. Enum.GetValues<BinaryOperator>().Where(op => op is not BinaryOperator.None).Select(op => ("right of " + op, (Func<Expression, Expression>)(child => new BinaryExpression(op, new VariableReferenceExpression("z"), child)))),
    ];

    [Fact]
    public void Expression_EveryPairOfKinds()
    {
        var failures = new List<string>();
        foreach (var child in Expressions)
        {
            Check(child.Name, child.Create());
            foreach (var parent in ExpressionParents)
            {
                Check($"{child.Name} in {parent.Name}", parent.Create(child.Create()));
            }
        }

        Assert.Empty(failures);

        void Check(string name, Expression expression)
        {
            var code = expression.ToCsharpString();
            var expected = SyntaxDescriber.Describe(expression);
            var actual = SyntaxDescriber.Describe(SyntaxDescriber.ParseExpression(code, out var errors));
            if (errors.Count > 0 || expected != actual)
            {
                failures.Add($"{name}: {code}\n  expected: {expected}\n  actual:   {actual}\n  {string.Join(", ", errors)}");
            }
        }
    }

    public static TheoryData<string, Expression, object?> ExpressionValues()
    {
        return new TheoryData<string, Expression, object?>
        {
            { "(await t).Length", new MemberReferenceExpression(new AwaitExpression(T("t")), "Length"), 3 },
            { "(await t)[0]", new ArrayIndexerExpression(new AwaitExpression(T("t")), 0), 'a' },
            { "await (await nested).ConfigureAwait(false)", new AwaitExpression(new AwaitExpression(T("nested"))).ConfigureAwait(continueOnCapturedContext: false), "abc" },
            { "(-1).CompareTo(1)", new MemberReferenceExpression(new LiteralExpression(-1), "CompareTo").InvokeMethod(1), -1 },
            { "(-1).ToString()", new MemberReferenceExpression(new LiteralExpression(-1), "ToString").InvokeMethod(), "-1" },
            { "(-(-1))", UnaryExpression.Minus(-1), 1 },
            { "((global::System.DayOfWeek)(-1))", new CastExpression(-1, typeof(DayOfWeek)), (DayOfWeek)(-1) },
            { "((global::System.DayOfWeek)(-5))", (Expression)(DayOfWeek)(-5), (DayOfWeek)(-5) },
            { "((global::System.Security.SecurityRuleSet)((byte)200))", (Expression)(System.Security.SecurityRuleSet)200, (System.Security.SecurityRuleSet)200 },
            { "((byte)1).ToString()", new MemberReferenceExpression(new LiteralExpression((byte)1), "ToString").InvokeMethod(), "1" },
            { "(-((sbyte)-1))", UnaryExpression.Minus((sbyte)-1), 1 },
            { "((short)2 + (ushort)3)", new BinaryExpression(BinaryOperator.Add, (short)2, (ushort)3), 5 },
            { "(new int[3])[0]", new ArrayIndexerExpression(new NewArrayExpression(typeof(int), 3), 0), 0 },
            { "(new int[3]).Length", new MemberReferenceExpression(new NewArrayExpression(typeof(int), 3), "Length"), 3 },
            { "(new int[3][]).Length", new MemberReferenceExpression(new NewArrayExpression(typeof(int[]), 3), "Length"), 3 },
            { "await t", new AwaitExpression(T("t")), "abc" },
            { "-1", new LiteralExpression(-1), -1 },
            { "nameof(global::System.String)", new NameofExpression(new TypeReferenceExpression(typeof(string))), "String" },
            { "string.IsNullOrEmpty(empty)", Expression.IsNullOrEmpty(T("empty")), true },
            { "string.IsNullOrWhiteSpace(space)", Expression.IsNullOrWhitespace(T("space")), true },
            { "string.IsNullOrEmpty(space)", Expression.IsNullOrEmpty(T("space")), false },
            { "(space == null)", Expression.EqualsNull(T("space")), false },
            { "(space != null)", Expression.NotEqualsNull(T("space")), true },
            { "(object.ReferenceEquals(space, null) == true)", Expression.ReferenceEqualsNull(T("space")), false },
            { "null", Expression.Null(), null },
            { "true", Expression.True(), true },
            { "false", Expression.False(), false },
            { "((1 + 2) + 3)", Expression.Add(1, 2, 3), 6 },
            { "((true && true) && false)", Expression.And(true, true, false), false },
            { "((false || false) || true)", Expression.Or(false, false, true), true },
            { "global::System.DateTime.UnixEpoch.Year", Expression.Member(typeof(DateTime), nameof(DateTime.UnixEpoch), nameof(DateTime.Year)), 1970 },
            { "(!true)", UnaryExpression.Not(true), false },
            { "global::System.Nullable<int>.Equals(1, 1)", new TypeReferenceExpression(typeof(int?)).Member("Equals").InvokeMethod(1, 1), true },
            { "nameof(global::System.Nullable<int>.HasValue)", new NameofExpression(new TypeReferenceExpression(typeof(int?)).Member("HasValue")), "HasValue" },
        };

        static VariableReferenceExpression T(string name) => new(name);
    }

    [Theory]
    [MemberData(nameof(ExpressionValues))]
    public void Expression_TextAndValue(string expectedCode, Expression expression, object? expectedValue)
    {
        var code = expression.ToCsharpString();
        Assert.Equal(expectedCode, code);

        // The value checks that no operator binds to another operand
        var value = CSharpCompiler.Run($$"""
            using System.Threading.Tasks;
            public static class Program
            {
                public static object Run() => RunAsync().Result;

                private static async Task<object> RunAsync()
                {
                    await Task.Yield();
                    var t = Task.FromResult("abc");
                    var nested = Task.FromResult(t);
                    string empty = "", space = " ";
                    return {{code}};
                }
            }
            """, "Program", "Run");
        Assert.Equal(expectedValue, value);
    }

    public static TheoryData<object> SmallIntegers => [(byte)0, (byte)255, (sbyte)1, (sbyte)-128, (short)1, (short)-32768, (ushort)1, (ushort)65535];

    [Theory]
    [MemberData(nameof(SmallIntegers))]
    public void Literal_SmallIntegerKeepsItsType(object value)
    {
        var type = value.GetType();
        var call = new MethodInvokeExpression(new VariableReferenceExpression("GetTypeOfArgument"), new LiteralExpression(value));
        var receiver = new MemberReferenceExpression(new LiteralExpression(value), "GetType").InvokeMethod();
        var operand = new CastExpression(new LiteralExpression(value), typeof(object));
        var argument = new MethodArgumentDeclaration(type, "value") { DefaultValue = new LiteralExpression(value) };
        var attribute = new CustomAttribute(typeof(System.ComponentModel.DefaultValueAttribute)) { Arguments = { new CustomAttributeArgument(new LiteralExpression(value)) } };
        var enumeration = new EnumerationDeclaration("E") { BaseType = type, Members = { new EnumerationMember("A", new LiteralExpression(value)) } };

        var result = CSharpCompiler.Run($$"""
            using System;
            {{enumeration.ToCsharpString()}}
            {{attribute.ToCsharpString()}}
            public static class Program
            {
                private static Type GetTypeOfArgument(byte value) => typeof(byte);
                private static Type GetTypeOfArgument(sbyte value) => typeof(sbyte);
                private static Type GetTypeOfArgument(short value) => typeof(short);
                private static Type GetTypeOfArgument(ushort value) => typeof(ushort);
                private static Type GetTypeOfArgument(int value) => typeof(int);
                private static Type GetTypeOfArgument(object value) => typeof(object);
                private static object GetDefaultValue({{argument.ToCsharpString()}}) => value;
                private static object GetAttributeValue() => ((System.ComponentModel.DefaultValueAttribute)Attribute.GetCustomAttribute(typeof(Program), typeof(System.ComponentModel.DefaultValueAttribute))).Value;

                public static object Run() => new object[]
                {
                    {{call.ToCsharpString()}},
                    {{receiver.ToCsharpString()}},
                    {{operand.ToCsharpString()}},
                    GetDefaultValue(),
                    GetAttributeValue(),
                    Convert.ChangeType(E.A, typeof(E).GetEnumUnderlyingType()),
                };
            }
            """, "Program", "Run");
        Assert.Equal<object?>([type, type, value, value, value, value], (object?[])result!);
    }

    public static TheoryData<decimal> Decimals =>
    [
        new decimal(0, 0, 0, isNegative: true, scale: 1),
        new decimal(0, 0, 0, isNegative: true, scale: 2),
        new decimal(0, 0, 0, isNegative: true, scale: 28),
        0.00m,
        -1.50m,
        decimal.MinValue,
    ];

    [Theory]
    [MemberData(nameof(Decimals))]
    public void Literal_DecimalKeepsItsBits(decimal value)
    {
        var code = new LiteralExpression(value).ToCsharpString();
        var result = CSharpCompiler.Run($$"""public static class Program { public static object Run() => {{code}}; }""", "Program", "Run");
        Assert.Equal(decimal.GetBits(value), decimal.GetBits((decimal)result!), code);
    }

    [Fact]
    public void Literal_DecimalNegativeZeroHasItsSign()
    {
        // The compiler loads decimal.Zero for the first one, so only the text has the sign
        Assert.Equal("-0m", new LiteralExpression(new decimal(0, 0, 0, isNegative: true, scale: 0)).ToCsharpString());
        Assert.Equal("-0.00m", new LiteralExpression(new decimal(0, 0, 0, isNegative: true, scale: 2)).ToCsharpString());
        Assert.Equal("0.00m", new LiteralExpression(0.00m).ToCsharpString());
        Assert.Equal("(-0.00m).Scale", new MemberReferenceExpression(new LiteralExpression(new decimal(0, 0, 0, isNegative: true, scale: 2)), "Scale").ToCsharpString());
    }

    public static TheoryData<string, Statement> Statements()
    {
        return new TheoryData<string, Statement>
        {
            { "i++;\n", new ExpressionStatement(new UnaryExpression(UnaryOperator.PostIncrement, I())) },
            { "i--;\n", new ExpressionStatement(new UnaryExpression(UnaryOperator.PostDecrement, I())) },
            { "++i;\n", new ExpressionStatement(new UnaryExpression(UnaryOperator.PreIncrement, I())) },
            { "--i;\n", new ExpressionStatement(new UnaryExpression(UnaryOperator.PreDecrement, I())) },
            { "i++;\n--j;\n", new ExpressionCollectionStatement(new UnaryExpression(UnaryOperator.PostIncrement, I()), new UnaryExpression(UnaryOperator.PreDecrement, J())) },
            { "handler += handler;\n", new AddEventHandlerStatement(new VariableReferenceExpression("handler"), new VariableReferenceExpression("handler")) },
            { "handler -= handler;\n", new RemoveEventHandlerStatement(new VariableReferenceExpression("handler"), new VariableReferenceExpression("handler")) },
            { "return;\n", new MethodExitStatement() },
            { "for (; (i < 10); i++)\n{\n}\n", For(initialization: null, new UnaryExpression(UnaryOperator.PostIncrement, I())) },
            { "for (i = 0; (i < 10); --i)\n{\n}\n", For(new AssignStatement(I(), 0), new UnaryExpression(UnaryOperator.PreDecrement, I())) },
            { "for (int k = 0; (i < 10); i += 2)\n{\n}\n", For(new VariableDeclarationStatement("k", typeof(int), 0), new AddEventHandlerStatement(I(), 2)) },
            { "for (i = 0; (i < 10); i -= 2)\n{\n}\n", For(new AssignStatement(I(), 0), new RemoveEventHandlerStatement(I(), 2)) },
            {
                "for (i = 0, j = 0; (i < 10); i++, j++)\n{\n}\n",
                For(
                    new ExpressionCollectionStatement(new SnippetExpression("i = 0"), new SnippetExpression("j = 0")),
                    new ExpressionCollectionStatement(new UnaryExpression(UnaryOperator.PostIncrement, I()), new UnaryExpression(UnaryOperator.PostIncrement, J())))
            },
            { "for (await (task); (i < 10); await task)\n{\n}\n", For(new ExpressionStatement(new AwaitExpression(Task())), new AwaitExpression(Task())) },
            { "for (await (task.ConfigureAwait(false)), await task; (i < 10); )\n{\n}\n", For(new ExpressionCollectionStatement(new AwaitExpression(Task()).ConfigureAwait(continueOnCapturedContext: false), new AwaitExpression(Task())), new ExpressionCollectionStatement()) },
            { "for (; (i < 10); )\n{\n}\n", For(new ExpressionCollectionStatement(), new ExpressionCollectionStatement()) },
        };

        static VariableReferenceExpression I() => new("i");
        static VariableReferenceExpression J() => new("j");
        static VariableReferenceExpression Task() => new("task");
        static IterationStatement For(Statement? initialization, Statement increment) => new()
        {
            Initialization = initialization,
            Condition = new BinaryExpression(BinaryOperator.LessThan, I(), 10),
            IncrementStatement = increment,
            Body = [],
        };
    }

    [Theory]
    [MemberData(nameof(Statements))]
    public void Statement_Compiles(string expectedCode, Statement statement)
    {
        var code = statement.ToCsharpString();
        Assert.Equal(expectedCode, code);
        CSharpCompiler.CompileWithoutError($$"""
            class C
            {
                async void M()
                {
                    int i = 0, j = 0;
                    var task = System.Threading.Tasks.Task.CompletedTask;
                    System.Action handler = null;
                    {{code}}
                }
            }
            """);
    }

    [Theory]
    [InlineData(typeof(int[][]), "typeof(int[][])")]
    [InlineData(typeof(int[,][]), "typeof(int[,][])")]
    [InlineData(typeof(int[][,]), "typeof(int[][,])")]
    [InlineData(typeof(int[][,][,,]), "typeof(int[][,][,,])")]
    [InlineData(typeof(int[,,]), "typeof(int[,,])")]
    [InlineData(typeof(List<int>[]), "typeof(global::System.Collections.Generic.List<int>[])")]
    [InlineData(typeof(List<int[][,]>[,][]), "typeof(global::System.Collections.Generic.List<int[][,]>[,][])")]
    [InlineData(typeof(int?), "typeof(int?)")]
    [InlineData(typeof(int?[]), "typeof(int?[])")]
    [InlineData(typeof(DayOfWeek?[][]), "typeof(global::System.DayOfWeek?[][])")]
    [InlineData(typeof(Nullable<>), "typeof(global::System.Nullable<>)")]
    [InlineData(typeof(Dictionary<string, int>.Enumerator), "typeof(global::System.Collections.Generic.Dictionary<string, int>.Enumerator)")]
    [InlineData(typeof(Dictionary<string, int>.Enumerator?[]), "typeof(global::System.Collections.Generic.Dictionary<string, int>.Enumerator?[])")]
    [InlineData(typeof(Dictionary<,>.Enumerator), "typeof(global::System.Collections.Generic.Dictionary<,>.Enumerator)")]
    [InlineData(typeof(GenericOuter<int>.Middle.Inner<string, char>), "typeof(global::Meziantou.Framework.CodeDom.Tests.GenericOuter<int>.Middle.Inner<string, char>)")]
    [InlineData(typeof(GenericOuter<>.Middle.Inner<,>), "typeof(global::Meziantou.Framework.CodeDom.Tests.GenericOuter<>.Middle.Inner<,>)")]
    [InlineData(typeof(TypeWithoutNamespace), "typeof(global::TypeWithoutNamespace)")]
    [InlineData(typeof(TypeWithoutNamespace.Inner), "typeof(global::TypeWithoutNamespace.Inner)")]
    [InlineData(typeof(TypeWithoutNamespace.Inner<int>[]), "typeof(global::TypeWithoutNamespace.Inner<int>[])")]
    [InlineData(typeof(List<>), "typeof(global::System.Collections.Generic.List<>)")]
    [InlineData(typeof(Dictionary<,>), "typeof(global::System.Collections.Generic.Dictionary<,>)")]
    [InlineData(typeof(void), "typeof(void)")]
    [InlineData(typeof(void*), "typeof(void*)")]
    [InlineData(typeof(int**), "typeof(int**)")]
    [InlineData(typeof(int*[]), "typeof(int*[])")]
    [InlineData(typeof(DayOfWeek*[][,]), "typeof(global::System.DayOfWeek*[][,])")]
    [InlineData(typeof(string), "typeof(string)")]
    [InlineData(typeof((int, string)), "typeof(global::System.ValueTuple<int, string>)")]
    public unsafe void TypeReference_IsTheSameType(Type type, string expectedCode)
    {
        var code = new TypeOfExpression(type).ToCsharpString();
        Assert.Equal(expectedCode, code);
        Assert.Equal(expectedCode, new TypeOfExpression(new TypeReference(type).Clone()).ToCsharpString());

        var compiledType = CSharpCompiler.Run($$"""public static class Program { public static unsafe object Run() => {{code}}; }""", "Program", "Run");
        Assert.Equal(type, compiledType);
    }

    [Fact]
    public void TypeReference_GenericParameter()
    {
        Assert.Equal("typeof(T[])", new TypeOfExpression(typeof(List<>).GetGenericArguments()[0].MakeArrayType()).ToCsharpString());

        // The base type of an open type has the type parameters as arguments
        Assert.Equal("typeof(global::System.Collections.Generic.IEnumerable<T>)", new TypeOfExpression(typeof(List<>).GetInterfaces().Single(type => type.Name == "IEnumerable`1")).ToCsharpString());
    }

    [Fact]
    public unsafe void TypeReference_UnsupportedTypes()
    {
        Assert.Throws<ArgumentException>(() => new TypeReference(typeof(int).MakeByRefType()));
        Assert.Throws<ArgumentException>(() => new TypeReference(typeof(int).MakeArrayType(1)));
        Assert.Throws<ArgumentException>(() => new TypeReference(typeof(delegate*<int, void>)));
        Assert.Throws<ArgumentException>(() => new TypeReference(typeof(delegate*<int, void>[])));
    }

    public static TheoryData<string, TypeReference> ArrayTypes => new()
    {
        { "int[,][]", new TypeReference(typeof(int[])).MakeArray(2) },
        { "int[][,]", new TypeReference(typeof(int)).MakeArray(2).MakeArray(1) },
        { "string[]?", new TypeReference(typeof(string[])).MakeNullable() },
        { "string?[]", new TypeReference(typeof(string)).MakeNullable().MakeArray(1) },
        { "string?[]?", new TypeReference(typeof(string)).MakeNullable().MakeArray(1).MakeNullable() },
        { "string[]?[,]", new TypeReference(typeof(string[])).MakeNullable().MakeArray(2) },
        { "string[,][]?", new TypeReference(typeof(string[])).MakeArray(2).MakeNullable() },
        { "string?[]?[,][,,]?", new TypeReference(typeof(string)).MakeNullable().MakeArray(1).MakeNullable().MakeArray(3).MakeArray(2).MakeNullable() },
        { "global::System.Collections.Generic.List<string?>?[]", new TypeReference(typeof(List<>)).MakeGeneric(new TypeReference(typeof(string)).MakeNullable()).MakeNullable().MakeArray(1) },
    };

    [Theory]
    [MemberData(nameof(ArrayTypes))]
    public void TypeReference_NestedAndNullableArrays(string expectedCode, TypeReference type)
    {
        var unit = new CompilationUnit { NullableContext = NullableContext.Enable };
        var declaration = unit.AddType(new ClassDeclaration("A"));
        declaration.AddMember(new FieldDeclaration("f", type));
        var compilation = CSharpCompiler.CompileWithoutError(unit.ToCsharpString());

        // Roslyn describes the types with the same syntax, so this compares the nesting and the annotation of each level
        var field = (IFieldSymbol)compilation.GetTypeByMetadataName("A")!.GetMembers("f").Single();
        var format = SymbolDisplayFormat.FullyQualifiedFormat.AddMiscellaneousOptions(SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier);
        Assert.Equal(expectedCode, field.Type.ToDisplayString(format));
        Assert.Contains("    " + expectedCode + " f;\n", unit.ToCsharpString());
    }

    [Fact]
    public void NewArray_OfArrays()
    {
        Assert.Equal("new int[3][]", new NewArrayExpression(typeof(int[]), 3).ToCsharpString());
        Assert.Equal("new int[3, 4][][,]", new NewArrayExpression(typeof(int[][,]), 3, 4).ToCsharpString());
        Assert.Equal("new int?[3]", new NewArrayExpression(typeof(int?), 3).ToCsharpString());

        var array = CSharpCompiler.Run($$"""public static class Program { public static object Run() => {{new NewArrayExpression(typeof(int[][,]), 3, 4).ToCsharpString()}}; }""", "Program", "Run");
        Assert.Equal(typeof(int[,][][,]), array!.GetType());
    }

    [Fact]
    public void TypeReference_DeclarationNestedInGenericDeclaration()
    {
        var unit = new CompilationUnit();
        var outer = unit.AddNamespace("N").AddType(new ClassDeclaration("G") { Parameters = { new TypeParameter("T") } });
        var inner = outer.AddType(new ClassDeclaration("I") { Modifiers = Modifiers.Public });
        var genericInner = outer.AddType(new ClassDeclaration("J") { Modifiers = Modifiers.Public, Parameters = { new TypeParameter("U") } });
        outer.AddMember(new FieldDeclaration("a", inner));
        outer.AddMember(new FieldDeclaration("b", new TypeReference(genericInner).MakeGeneric(typeof(int))));
        outer.AddMember(new FieldDeclaration("c", new TypeReference(inner).MakeGeneric(typeof(string)).MakeArray(1)));
        outer.AddMember(new FieldDeclaration("d", new TypeReference(genericInner).MakeGeneric(typeof(string), typeof(int))));
        genericInner.AddMember(new FieldDeclaration("e", genericInner));

        var code = unit.ToCsharpString();
        Assert.Contains("global::N.G<T>.I a;", code);
        Assert.Contains("global::N.G<T>.J<int> b;", code);
        Assert.Contains("global::N.G<string>.I[] c;", code);
        Assert.Contains("global::N.G<string>.J<int> d;", code);
        Assert.Contains("global::N.G<T>.J<U> e;", code);
        CSharpCompiler.CompileWithoutError(code);
    }

    public static TheoryData<string, TypeDeclaration> TypesWithModifiers => new()
    {
        { "unsafe partial class A", new ClassDeclaration("A") { Modifiers = Modifiers.Partial | Modifiers.Unsafe } },
        { "readonly ref struct A", new StructDeclaration("A") { Modifiers = Modifiers.Ref | Modifiers.ReadOnly } },
        { "readonly ref partial struct A", new StructDeclaration("A") { Modifiers = Modifiers.Ref | Modifiers.ReadOnly | Modifiers.Partial } },
        { "unsafe ref struct A", new StructDeclaration("A") { Modifiers = Modifiers.Ref | Modifiers.Unsafe } },
    };

    [Theory]
    [MemberData(nameof(TypesWithModifiers))]
    public void Modifiers_Type(string expectedStart, TypeDeclaration type)
    {
        var code = type.ToCsharpString();
        Assert.StartsWith(expectedStart + "\n", code);
        CSharpCompiler.CompileWithoutError(code);
    }

    [Theory]
    [InlineData(Modifiers.Private | Modifiers.Partial | Modifiers.Unsafe, "private unsafe partial int M()")]
    [InlineData(Modifiers.Public | Modifiers.Partial | Modifiers.Virtual, "public virtual partial int M()")]
    [InlineData(Modifiers.Public | Modifiers.Virtual | Modifiers.Ref, "public virtual ref int M()")]
    [InlineData(Modifiers.Unsafe | Modifiers.Ref, "unsafe ref int M()")]
    [InlineData(Modifiers.Public | Modifiers.Ref | Modifiers.ReadOnly, "public ref readonly int M()")]
    [InlineData(Modifiers.Public | Modifiers.Ref | Modifiers.ReadOnly | Modifiers.Partial, "public partial ref readonly int M()")]
    public void Modifiers_Method(Modifiers modifiers, string expectedStart)
    {
        var type = new ClassDeclaration("A") { Modifiers = Modifiers.Partial };
        var method = type.AddMember(new MethodDeclaration("M") { Modifiers = modifiers, ReturnType = typeof(int), Statements = new SnippetStatement("throw null;") });
        Assert.StartsWith(expectedStart + "\n", method.ToCsharpString());

        if (modifiers.HasFlag(Modifiers.Partial))
        {
            type.AddMember(new MethodDeclaration("M") { Modifiers = modifiers, ReturnType = typeof(int) });
        }

        var compilation = CSharpCompiler.CompileWithoutError(type.ToCsharpString());
        var symbol = (IMethodSymbol)compilation.GetTypeByMetadataName("A")!.GetMembers("M").Single();
        var expectedRefKind = !modifiers.HasFlag(Modifiers.Ref) ? RefKind.None : modifiers.HasFlag(Modifiers.ReadOnly) ? RefKind.RefReadOnly : RefKind.Ref;
        Assert.Equal(expectedRefKind, symbol.RefKind);
        Assert.Equal(modifiers.HasFlag(Modifiers.Virtual), symbol.IsVirtual);
    }

    [Fact]
    public void Modifiers_AllValidCombinations()
    {
        // Compiles each combination with its modifiers in an order that is always valid, to know the valid ones, then compiles the generated code of these ones
        Modifiers[] accessibilities = [Modifiers.None, Modifiers.Private, Modifiers.Public, Modifiers.Protected | Modifiers.Internal];
        var typeModifiers = Combine([Modifiers.None, Modifiers.Public], [Modifiers.Abstract, Modifiers.Sealed, Modifiers.Static, Modifiers.New, Modifiers.ReadOnly, Modifiers.Unsafe, Modifiers.Ref, Modifiers.Partial]);
        var memberModifiers = Combine(accessibilities, [Modifiers.Abstract, Modifiers.Override, Modifiers.Sealed, Modifiers.Static, Modifiers.Async, Modifiers.New, Modifiers.Unsafe, Modifiers.Virtual, Modifiers.Partial, Modifiers.Ref, Modifiers.ReadOnly]);
        var fieldModifiers = Combine(accessibilities, [Modifiers.Static, Modifiers.New, Modifiers.Const, Modifiers.ReadOnly, Modifiers.Unsafe, Modifiers.Volatile]);

        var declarations = new List<(string Expected, string Actual)>();
        foreach (var modifiers in typeModifiers)
        {
            Add(new ClassDeclaration("A") { Modifiers = modifiers }, " class A\n{\n}\n");
            Add(new StructDeclaration("A") { Modifiers = modifiers }, " struct A\n{\n}\n");
            Add(new InterfaceDeclaration("A") { Modifiers = modifiers }, " interface A\n{\n}\n");

            void Add(TypeDeclaration type, string text) => declarations.Add((GetText(modifiers, isMember: false) + text, type.ToCsharpString()));
        }

        foreach (var modifiers in memberModifiers)
        {
            var isAsync = modifiers.HasFlag(Modifiers.Async);
            AddMethod(statements: null, ";\n");
            AddMethod(new SnippetStatement("throw null;"), "\n{\n    throw null;\n}\n");

            void AddMethod(StatementCollection? statements, string text)
            {
                var method = new MethodDeclaration("M") { Modifiers = modifiers, ReturnType = isAsync ? typeof(Task) : typeof(int), Statements = statements };
                var returnType = isAsync ? "global::System.Threading.Tasks.Task" : "int";
                AddMember(modifiers, $" {returnType} M(){text}", method);
            }
        }

        foreach (var modifiers in fieldModifiers)
        {
            AddMember(modifiers, " int F = 0;\n", new FieldDeclaration("F", typeof(int), modifiers, 0));
        }

        var expected = CSharpCompiler.Compile(CreateFile(declarations.Select(declaration => declaration.Expected)));
        var invalid = GetIndicesWithErrors(expected);
        var valid = declarations.Where((_, index) => !invalid.Contains(index)).ToList();
        Assert.HasCountGreaterThan(300, valid);

        var actual = CSharpCompiler.Compile(CreateFile(valid.Select(declaration => declaration.Actual)));
        Assert.Empty(GetIndicesWithErrors(actual).Select(index => valid[index]));

        void AddMember(Modifiers modifiers, string text, MemberDeclaration member)
        {
            // An abstract type accepts all the members. Its base type has a virtual member of the same name.
            var expectedMember = (GetText(modifiers, isMember: true) + text).TrimStart();
            var actualMember = member.ToCsharpString();
            const string Start = "abstract partial class A : Base\n{\n";
            declarations.Add((Start + expectedMember + "}\n", Start + actualMember + "}\n"));
        }

        static List<Modifiers> Combine(Modifiers[] accessibilities, Modifiers[] modifiers)
        {
            var result = new List<Modifiers>();
            foreach (var accessibility in accessibilities)
            {
                for (var mask = 0; mask < 1 << modifiers.Length; mask++)
                {
                    // At most 5 modifiers, in addition to the accessibility
                    if (int.PopCount(mask) <= 5)
                    {
                        result.Add(modifiers.Where((_, index) => (mask & (1 << index)) != 0).Aggregate(accessibility, (current, modifier) => current | modifier));
                    }
                }
            }

            return result;
        }

        static string GetText(Modifiers modifiers, bool isMember)
        {
            Modifiers[] last = isMember && modifiers.HasFlag(Modifiers.Ref) ? [Modifiers.Partial, Modifiers.Ref, Modifiers.ReadOnly] : [Modifiers.ReadOnly, Modifiers.Ref, Modifiers.Partial];
            var items = Enum.GetValues<Modifiers>().Except(last).Concat(last).Where(modifier => modifier is not Modifiers.None && modifiers.HasFlag(modifier));
            return string.Join(' ', items).ToLowerInvariant();
        }

        // Each declaration has its own namespace
        static string CreateFile(IEnumerable<string> declarations)
        {
            var baseType = "class Base { public virtual int M() => 0; public int F; }\n";
            return string.Concat(declarations.Select((declaration, index) => $"namespace N{index}\n{{\n{baseType}{declaration.TrimStart()}}}\n"));
        }

        static HashSet<int> GetIndicesWithErrors(CSharpCompilation compilation)
        {
            var root = compilation.SyntaxTrees.Single().GetRoot();
            return compilation.GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error)
                .Select(diagnostic => root.FindToken(diagnostic.Location.SourceSpan.Start).Parent!.AncestorsAndSelf().OfType<NamespaceDeclarationSyntax>().LastOrDefault())
                .Select(ns => int.Parse(ns!.Name.ToString().AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture))
                .ToHashSet();
        }
    }

    [Fact]
    public void Keywords_AreEscapedEverywhere()
    {
        // The contextual keywords are included: some of them cannot be the name of a type
        var keywords = SyntaxFacts.GetKeywordKinds().Select(SyntaxFacts.GetText).Where(SyntaxFacts.IsValidIdentifier).Concat(["var", "dynamic", "nint", "nuint", "notnull"]).Distinct(StringComparer.Ordinal).ToList();
        Assert.HasCountGreaterThan(120, keywords);

        var unit = new CompilationUnit();
        foreach (var keyword in keywords)
        {
            var ns = unit.AddNamespace("My." + keyword + ".Ns");
            ns.AddUsing("My." + keyword);
            var type = ns.AddType(new ClassDeclaration(keyword));
            type.AddMember(new ConstructorDeclaration());
            var conversion = type.AddMember(new OperatorDeclaration { Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit });
            conversion.Arguments.Add(new MethodArgumentDeclaration(typeof(int), "value"));
            conversion.Statements.Add(new ReturnStatement(Expression.Null()));

            // A member cannot have the name of its type
            var user = ns.AddType(new ClassDeclaration("User") { Parameters = { new TypeParameter(keyword) { Constraints = { new ClassTypeParameterConstraint() } } } });
            var parameter = user.Parameters[0];
            user.AddMember(new FieldDeclaration("a", type));
            user.AddMember(new FieldDeclaration("b", parameter));
            user.AddMember(new FieldDeclaration("c", new TypeReference($"My.{keyword}.Ns.{keyword}")));
            user.AddMember(new FieldDeclaration("d", new TypeReference(user).MakeArray(1)));
            var method = user.AddMember(new MethodDeclaration("M") { Modifiers = Modifiers.Async });
            var argument = method.AddArgument(keyword, typeof(int));
            method.Statements =
            [
                new ExpressionStatement(new MethodInvokeExpression(new VariableReferenceExpression("M"), new MethodInvokeArgumentExpression(keyword, argument))),
            ];
            var other = user.AddMember(new MethodDeclaration("N") { Modifiers = Modifiers.Async });
            other.Statements = new TryCatchFinallyStatement
            {
                Try = [],
                Catch = [new CatchClause { ExceptionType = typeof(Exception), ExceptionVariableName = keyword, Body = new ExpressionStatement(new VariableReferenceExpression(keyword).Member("ToString").InvokeMethod()) }],
            };
        }

        CSharpCompiler.CompileWithoutError(unit.ToCsharpString());
    }

    public static TheoryData<string, Statement> ContextualKeywords()
    {
        return new TheoryData<string, Statement>
        {
            // A type followed by a name, at the start of a query expression or of a partial member
            { "return (@from(a, b) * c);\n", Return(Multiply(Call(N("from")))) },
            { "return (@from(a, b) * c);\n", Return(Multiply(Call(new ArgumentReferenceExpression("from")))) },
            { "return (@from(a, b) * c);\n", Return(Multiply(Call(new MemberReferenceExpression((Expression?)null, "from")))) },
            { "return (@from(from, from) * c);\n", Return(Multiply(new MethodInvokeExpression(N("from"), N("from"), N("from")))) },
            { "return (await @from(a, b) * c);\n", Return(Multiply(new AwaitExpression(Call(N("from"))))) },
            { "return (await await @from(a, b) * c);\n", Return(Multiply(new AwaitExpression(new AwaitExpression(Call(N("from")))))) },
            { "return (@partial(a, b) * c);\n", Return(Multiply(Call(N("partial")))) },
            { "return (x.@partial(a, b) * c);\n", Return(Multiply(Call(N("x").Member("partial")))) },

            // A deconstruction
            { "@var(a, b) = c;\n", new AssignStatement(Call(N("var")), N("c")) },
            { "@var(a) = c;\n", new AssignStatement(new MethodInvokeExpression(N("var"), N("a")), N("c")) },

            // A pattern
            { "return (a is @not);\n", Return(new IsInstanceOfTypeExpression(N("a"), new TypeParameter("not"))) },
            { "return (a is @_[]);\n", Return(new IsInstanceOfTypeExpression(N("a"), new TypeReference(new TypeParameter("_")).MakeArray(1))) },

            // The other places are not ambiguous
            { "from(a, b);\n", new ExpressionStatement(Call(N("from"))) },
            { "return (from(a, b) + c);\n", Return(new BinaryExpression(BinaryOperator.Add, Call(N("from")), N("c"))) },
            { "return (c * from(a, b));\n", Return(new BinaryExpression(BinaryOperator.Multiply, N("c"), Call(N("from")))) },
            { "return (from(a) * c);\n", Return(Multiply(new MethodInvokeExpression(N("from"), N("a")))) },
            { "return (from * c);\n", Return(Multiply(N("from"))) },
            { "return (x.from(a, b) * c);\n", Return(Multiply(Call(N("x").Member("from")))) },
            { "return (from(a, b).x * c);\n", Return(Multiply(Call(N("from")).Member("x"))) },
            { "var = c;\n", new AssignStatement(N("var"), N("c")) },
            { "x.var(a, b) = c;\n", new AssignStatement(Call(N("x").Member("var")), N("c")) },
            { "return typeof(not);\n", Return(new TypeOfExpression(new TypeParameter("not"))) },
            { "return (a as not);\n", Return(new ConvertExpression(N("a"), new TypeParameter("not"))) },
        };

        static VariableReferenceExpression N(string name) => new(name);
        static MethodInvokeExpression Call(Expression method) => new(method, N("a"), N("b"));
        static BinaryExpression Multiply(Expression left) => new(BinaryOperator.Multiply, left, N("c"));
        static ReturnStatement Return(Expression expression) => new(expression);
    }

    [Theory]
    [MemberData(nameof(ContextualKeywords))]
    public void ContextualKeywords_AreEscapedWhereTheyAreAmbiguous(string expectedCode, Statement statement)
    {
        var code = statement.ToCsharpString();
        Assert.Equal(expectedCode, code);

        var tokens = SyntaxDescriber.ParseBody(code, out var errors).DescendantNodesAndTokens().ToList();
        Assert.Empty(errors, code);
        Assert.DoesNotContain(tokens, node => node.AsNode() is QueryExpressionSyntax or LocalFunctionStatementSyntax or DeclarationExpressionSyntax or PatternSyntax);
    }

    [Fact]
    public void ContextualKeywords_CallTheMethods()
    {
        // The names designate the methods and the type parameters, not the C# keywords
        var statements = new StatementCollection
        {
            new AssignStatement(new MethodInvokeExpression(new VariableReferenceExpression("var"), 1, 2), new VariableReferenceExpression("four")),
            new ReturnStatement(Expression.Add(
                new BinaryExpression(BinaryOperator.Multiply, new MethodInvokeExpression(new VariableReferenceExpression("from"), 1, 2), new VariableReferenceExpression("four")),
                new BinaryExpression(BinaryOperator.Multiply, new MethodInvokeExpression(new TypeReferenceExpression(new TypeReference("Program")).Member("partial"), 10, 20), new VariableReferenceExpression("value")))),
        };
        var value = CSharpCompiler.Run($$"""
            public static class Program
            {
                private static int value;
                private static int from(int a, int b) => a + b;
                private static int partial(int a, int b) => a + b;
                private static ref int @var(int a, int b) => ref value;

                public static object Run()
                {
                    var four = 4;
                    {{statements.ToCsharpString()}}
                }
            }
            """, "Program", "Run");
        Assert.Equal(132, value);
    }

    [Theory]
    [InlineData("static System.Math", "using static System.Math;")]
    [InlineData("IO = System.IO", "using IO = System.IO;")]
    [InlineData("N.event", "using N.@event;")]
    [InlineData("N.@event", "using N.@event;")]
    public void UsingDirective_Text(string text, string expectedCode)
    {
        Assert.Equal(expectedCode, new UsingDirective(text).ToCsharpString());
    }

    [Fact]
    public void Keywords_FieldIsTheMember()
    {
        var type = new ClassDeclaration("Program") { Modifiers = Modifiers.Public };
        type.AddMember(new FieldDeclaration("field", typeof(int), Modifiers.Static, 5));
        type.AddMember(new PropertyDeclaration("P", typeof(int)) { Modifiers = Modifiers.Static, Getter = new ReturnStatement(new VariableReferenceExpression("field")) });
        type.AddMember(new MethodDeclaration("Run") { Modifiers = Modifiers.Public | Modifiers.Static, ReturnType = typeof(object), Statements = new ReturnStatement(new VariableReferenceExpression("P")) });
        Assert.Equal(5, CSharpCompiler.Run(type.ToCsharpString(), "Program", "Run"));
    }

    [Fact]
    public void DerivedGenerator_WritesEachExpression()
    {
        var generator = new RecordingGenerator();
        var increment = new UnaryExpression(UnaryOperator.PostIncrement, new VariableReferenceExpression("i"));
        Assert.Equal("i++;\n", generator.Write(new ExpressionStatement(increment)));
        Assert.Contains(increment, generator.Expressions);

        var awaitExpression = new AwaitExpression(new VariableReferenceExpression("task"));
        Assert.Equal("for (await (task); ; )\n{\n}\n", generator.Write(new IterationStatement { Initialization = new ExpressionStatement(awaitExpression), Body = [] }));
        Assert.Contains(awaitExpression, generator.Expressions);

        var type = new TypeReferenceExpression(typeof(string));
        Assert.Equal("nameof(global::System.String)", generator.Write(new NameofExpression(type)));
        Assert.Contains(type, generator.Expressions);

        // Only the statement has no parentheses
        Assert.Equal("a[(i++)]++;\n", generator.Write(new ExpressionStatement(new UnaryExpression(UnaryOperator.PostIncrement, new ArrayIndexerExpression(new VariableReferenceExpression("a"), new UnaryExpression(UnaryOperator.PostIncrement, new VariableReferenceExpression("i")))))));
    }

    private sealed class RecordingGenerator : CSharpCodeGenerator
    {
        public List<Expression> Expressions { get; } = [];

        protected override void WriteUnaryExpression(IndentedTextWriter writer, UnaryExpression expression)
        {
            Expressions.Add(expression);
            base.WriteUnaryExpression(writer, expression);
        }

        protected override void WriteAwaitExpression(IndentedTextWriter writer, AwaitExpression expression)
        {
            Expressions.Add(expression);
            base.WriteAwaitExpression(writer, expression);
        }

        protected override void WriteTypeReferenceExpression(IndentedTextWriter writer, TypeReferenceExpression expression)
        {
            Expressions.Add(expression);
            base.WriteTypeReferenceExpression(writer, expression);
        }
    }

    [Fact]
    public void Operators_TrueAndFalse()
    {
        var type = new ClassDeclaration("A");
        foreach (var name in new[] { "true", "false" })
        {
            var op = type.AddMember(new OperatorDeclaration(name) { Modifiers = Modifiers.Public | Modifiers.Static, ReturnType = typeof(bool) });
            op.Arguments.Add(new MethodArgumentDeclaration(type, "a"));
            op.Statements.Add(new ReturnStatement(Expression.True()));
        }

        var code = type.ToCsharpString();
        Assert.Contains("public static bool operator true(", code);
        Assert.Contains("public static bool operator false(", code);
        CSharpCompiler.CompileWithoutError(code);
    }

    [Fact]
    public void Operators_ConversionToTheGenericDeclaringType()
    {
        var unit = new CompilationUnit();
        foreach (var count in new[] { 1, 2 })
        {
            TypeDeclaration[] types = [new ClassDeclaration("C" + count), new StructDeclaration("S" + count), new RecordDeclaration("R" + count), new RecordStructDeclaration("Q" + count)];
            foreach (var type in types)
            {
                unit.AddType(type);
                AddConversion(type);

                // The type parameters of the declaring type are not the ones of the nested type
                AddConversion(((ITypeDeclarationContainer)type).AddType(new ClassDeclaration("Nested")));
            }

            void AddConversion(TypeDeclaration type)
            {
                if (type.Name != "Nested")
                {
                    for (var i = 0; i < count; i++)
                    {
                        ((IParametrableType)type).Parameters.Add(new TypeParameter("T" + i));
                    }
                }

                ((IMemberContainer)type).AddMember(new OperatorDeclaration
                {
                    Modifiers = Modifiers.Public | Modifiers.Static | (count == 1 ? Modifiers.Implicit : Modifiers.Explicit),
                    Arguments = { new MethodArgumentDeclaration(typeof(long), "value") },
                    Statements = { new ReturnStatement(new DefaultValueExpression()) },
                });
            }
        }

        CSharpCompiler.CompileWithoutError(unit.ToCsharpString());
    }

    [Fact]
    public void Operators_StaticAbstract()
    {
        var parameter = new TypeParameter("T");
        var type = new InterfaceDeclaration("I") { Parameters = { parameter } };
        parameter.Constraints.Add(new BaseTypeParameterConstraint(type));
        AddOperator("+", Modifiers.None, parameter, parameter);
        AddOperator("-", Modifiers.None, parameter);
        AddOperator(name: null, Modifiers.Implicit, typeof(int));
        AddOperator(name: null, Modifiers.Explicit, typeof(string));

        var compilation = CSharpCompiler.CompileWithoutError(type.ToCsharpString());
        var symbols = compilation.GetTypeByMetadataName("I`1")!.GetMembers().OfType<IMethodSymbol>().ToList();
        Assert.HasCount(4, symbols);
        Assert.All(symbols, symbol => Assert.True(symbol.IsStatic && symbol.IsAbstract));

        void AddOperator(string? name, Modifiers modifiers, params TypeReference[] arguments)
        {
            var member = type.AddMember(new OperatorDeclaration(name) { Modifiers = Modifiers.Static | Modifiers.Abstract | modifiers, ReturnType = parameter });
            foreach (var argument in arguments)
            {
                member.Arguments.Add(new MethodArgumentDeclaration(argument, "a" + member.Arguments.Count));
            }
        }
    }

    [Fact]
    public void RecordStruct_ConstraintAndInterface()
    {
        var type = new RecordStructDeclaration("A");
        type.Parameters.Add(new TypeParameter("T") { Constraints = { new ClassTypeParameterConstraint() } });
        type.Implements.Add(typeof(IDisposable));
        type.AddMember(new MethodDeclaration("Dispose") { Modifiers = Modifiers.Public, Statements = [] });

        var code = type.ToCsharpString();
        Assert.StartsWith("record struct A<T> : global::System.IDisposable\n    where T : class\n{\n", code);
        CSharpCompiler.CompileWithoutError(code);
    }

    [Fact]
    public void Arguments_NameAndDirection()
    {
        var call = new MethodInvokeExpression(
            new VariableReferenceExpression("M"),
            new MethodInvokeArgumentExpression("a", new VariableReferenceExpression("s"), Direction.Out),
            new MethodInvokeArgumentExpression("b", new VariableReferenceExpression("s"), Direction.InOut),
            new MethodInvokeArgumentExpression("c", new VariableReferenceExpression("s"), Direction.ReadOnlyRef));
        Assert.Equal("M(a: out s, b: ref s, c: in s)", call.ToCsharpString());
        CSharpCompiler.CompileWithoutError($$"""class C { static void M(out int a, ref int b, in int c) { a = 0; } static void N() { int s = 0; {{call.ToCsharpString()}}; } }""");
    }

    [Fact]
    public void CustomAttribute_Target()
    {
        var type = new ClassDeclaration("A");
        var method = type.AddMember(new MethodDeclaration("M") { ReturnType = typeof(string), Statements = new ReturnStatement(Expression.Null()) });
        method.CustomAttributes.Add(new CustomAttribute(typeof(System.Diagnostics.CodeAnalysis.MaybeNullAttribute)) { Target = CustomAttributeTarget.Return });
        var property = type.AddMember(new PropertyDeclaration("P", typeof(int)) { Getter = new PropertyAccessorDeclaration { Statements = null } });
        property.CustomAttributes.Add(new CustomAttribute(typeof(NonSerializedAttribute)) { Target = CustomAttributeTarget.Field });

        var code = type.ToCsharpString();
        Assert.Contains("[return: global::System.Diagnostics.CodeAnalysis.MaybeNullAttribute]", code);
        Assert.Contains("[field: global::System.NonSerializedAttribute]", code);
        CSharpCompiler.CompileWithoutError(code);
    }

    [Fact]
    public void XmlComments_Returns()
    {
        var type = new ClassDeclaration("A") { Modifiers = Modifiers.Public };
        var method = type.AddMember(new MethodDeclaration("M") { ReturnType = typeof(int), Statements = new ReturnStatement(1) });
        method.XmlComments.AddReturn("the value");
        Assert.StartsWith("/// <returns>the value</returns>\n", method.ToCsharpString());

        var symbol = CSharpCompiler.CompileWithoutError(type.ToCsharpString()).GetTypeByMetadataName("A")!.GetMembers("M").Single();
        Assert.Contains("<returns>the value</returns>", symbol.GetDocumentationCommentXml(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(NullableContext.Default, false)]
    [InlineData(NullableContext.Default, true)]
    [InlineData(NullableContext.Enable, false)]
    [InlineData(NullableContext.Enable, true)]
    [InlineData(NullableContext.Disable, false)]
    [InlineData(NullableContext.Disable, true)]
    public void NullableContext_AppliesToTheObjectOnly(NullableContext unitContext, bool projectContext)
    {
        // Each member has the nullable context it must have in its name
        foreach (var typeContext in Enum.GetValues<NullableContext>())
        {
            foreach (var methodContext in Enum.GetValues<NullableContext>())
            {
                foreach (var statementContext in Enum.GetValues<NullableContext>())
                {
                    var isUnitEnabled = IsEnabled(unitContext, projectContext);
                    var isTypeEnabled = IsEnabled(typeContext, isUnitEnabled);
                    var isMethodEnabled = IsEnabled(methodContext, isTypeEnabled);
                    var isStatementEnabled = IsEnabled(statementContext, isMethodEnabled);

                    var unit = new CompilationUnit { NullableContext = unitContext };
                    unit.AddType(new ClassDeclaration(GetName("before", isUnitEnabled)));
                    var type = unit.AddType(new ClassDeclaration(GetName("type", isTypeEnabled)) { NullableContext = typeContext });
                    type.AddMember(new FieldDeclaration(GetName("beforeMethod", isTypeEnabled), typeof(int)));
                    var method = type.AddMember(new MethodDeclaration(GetName("method", isMethodEnabled)) { NullableContext = methodContext });
                    method.Statements =
                    [
                        new VariableDeclarationStatement(GetName("beforeStatement", isMethodEnabled), typeof(int)),
                        new ConditionStatement
                        {
                            NullableContext = statementContext,
                            Condition = Expression.True(),
                            TrueStatements = new VariableDeclarationStatement(GetName("statement", isStatementEnabled), typeof(int)),
                        },
                        new VariableDeclarationStatement(GetName("afterStatement", isMethodEnabled), typeof(int)),
                    ];
                    type.AddMember(new FieldDeclaration(GetName("afterMethod", isTypeEnabled), typeof(int)));
                    unit.AddType(new ClassDeclaration(GetName("after", isUnitEnabled)));

                    var code = unit.ToCsharpString();
                    var compilation = CSharpCompiler.CompileWithoutError(code, projectContext ? NullableContextOptions.Enable : NullableContextOptions.Disable);
                    var tree = compilation.SyntaxTrees.Single();
                    var model = compilation.GetSemanticModel(tree);
                    var identifiers = tree.GetRoot(TestContext.Current.CancellationToken).DescendantTokens().Where(token => token.ValueText.Contains("_enabled_", StringComparison.Ordinal)).ToList();
                    Assert.HasCount(9, identifiers);
                    foreach (var identifier in identifiers)
                    {
                        var isEnabled = model.GetNullableContext(identifier.SpanStart).HasFlag(Microsoft.CodeAnalysis.NullableContext.Enabled);
                        Assert.EndsWith("_enabled_" + isEnabled, identifier.ValueText, message: code);
                    }
                }
            }
        }

        static bool IsEnabled(NullableContext context, bool outer) => context is NullableContext.Default ? outer : context is NullableContext.Enable;

        static string GetName(string name, bool enabled) => name + "_enabled_" + enabled;
    }

    [Fact]
    public void NullableContext_SameContextWritesNothing()
    {
        var unit = new CompilationUnit { NullableContext = NullableContext.Enable };
        var type = unit.AddType(new ClassDeclaration("A"));
        type.AddMember(new MethodDeclaration("M") { NullableContext = NullableContext.Enable, Statements = [] });
        type.AddMember(new FieldDeclaration("after", new TypeReference(typeof(string)).MakeNullable()));

        var code = unit.ToCsharpString();
        Assert.Equal("#nullable enable\nclass A\n{\n    void M()\n    {\n    }\n\n    string? after;\n}\n", code);
        CSharpCompiler.CompileWithoutError(code, NullableContextOptions.Disable, "CS8632");

        // The generator has no state
        var generator = new CSharpCodeGenerator();
        Assert.Equal(code, generator.Write(unit));
        Assert.Equal(code, generator.Write(unit));
    }

    [Theory]
    [InlineData("a\uD800b")]
    [InlineData("\uDC00\uD800")]
    [InlineData("\uD800")]
    [InlineData("a\uD83D\uDE00b")]
    [InlineData("\uD83D\uD83D\uDE00\uDE00")]
    public void Literals_KeepTheirValueInUtf8(string value)
    {
        Assert.Equal(value, GetValue(new LiteralExpression(value)));
        Assert.Equal(value.Contains("\uD83D\uDE00", StringComparison.Ordinal), new LiteralExpression(value).ToCsharpString().Contains("\uD83D\uDE00", StringComparison.Ordinal));
        foreach (var c in value)
        {
            Assert.Equal(c, GetValue(new LiteralExpression(c)));
        }

        static object? GetValue(LiteralExpression literal)
        {
            using var stream = new MemoryStream();
            using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true))
            {
                new CSharpCodeGenerator().Write(writer, literal);
            }

            var expression = SyntaxDescriber.ParseExpression(Encoding.UTF8.GetString(stream.ToArray()), out var errors);
            Assert.Empty(errors);
            return Assert.IsType<LiteralExpressionSyntax>(expression).Token.Value;
        }
    }
}

#pragma warning disable MA0048 // File name must match type name
public class GenericOuter<T1>
{
    public class Middle
    {
        public class Inner<T2, T3>;
    }
}
