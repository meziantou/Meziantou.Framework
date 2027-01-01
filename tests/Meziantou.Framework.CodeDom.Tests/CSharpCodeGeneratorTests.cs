using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.CodeDom.Tests;

public class CSharpCodeGeneratorTests
{
    private static void AssertCsharp<T>(T obj, string expectedCsharpCode, bool ignoreNewLines = true, bool isValidCSharp = true) where T : CodeObject
    {
        var generator = new CSharpCodeGenerator();
        var actual = generator.Write(obj);
        if (isValidCSharp)
        {
            AssertValidSyntax(obj, actual);
        }

        if (ignoreNewLines)
        {
            expectedCsharpCode = expectedCsharpCode.Replace("\r\n", "\n", StringComparison.Ordinal);
            actual = actual.Replace("\r\n", "\n", StringComparison.Ordinal);
        }

        Assert.Equal(expectedCsharpCode, actual);
    }

    private static void AssertValidSyntax(CodeObject obj, string code)
    {
        // The line breaks end the line comments
        var file = obj switch
        {
            EnumerationMember => "enum E {\n" + code + "\n}",
            MemberDeclaration => "class C {\n" + code + "\n}",
            Statement or StatementCollection or CatchClause => "class C { async void M() {\n" + (obj is CatchClause ? "try { }" : "") + code + "\n} }",
            MethodInvokeArgumentExpression => "class C { async void M() { M(\n" + code + "\n); } }",
            TypeReferenceExpression => "class C { async void M() { _ = typeof(\n" + code + "\n); } }",
            Expression => "class C { async void M() { _ = \n" + code + "\n; } }",
            CustomAttributeArgument => "[A(\n" + code + "\n)] class C { }",
            CustomAttribute => code + "\nclass C { }",
            _ => code,
        };

        var tree = CSharpSyntaxTree.ParseText(file, new CSharpParseOptions(LanguageVersion.Preview));
        Assert.DoesNotContain(tree.GetDiagnostics(), diagnostic => diagnostic.Severity is DiagnosticSeverity.Error, file);

        // The binder reports these ones (CS0201), not the parser
        var statementExpressions = tree.GetRoot().DescendantNodes().SelectMany(node => node switch
        {
            ExpressionStatementSyntax statement => [statement.Expression],
            ForStatementSyntax statement => [.. statement.Initializers, .. statement.Incrementors],
            _ => Array.Empty<ExpressionSyntax>(),
        });

        Assert.DoesNotContain(statementExpressions, expression => expression is not (AssignmentExpressionSyntax or InvocationExpressionSyntax or AwaitExpressionSyntax or ObjectCreationExpressionSyntax or
            PostfixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PostIncrementExpression or (int)SyntaxKind.PostDecrementExpression } or
            PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.PreIncrementExpression or (int)SyntaxKind.PreDecrementExpression }), file);
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        #region CodeDom_Usage
        var unit = new CompilationUnit();
        unit.AddUsing("System");

        var ns = unit.AddNamespace("Demo");
        var type = ns.AddType(new ClassDeclaration("Greeter")
        {
            Modifiers = Modifiers.Public,
        });

        var method = type.AddMember(new MethodDeclaration("GetMessage")
        {
            Modifiers = Modifiers.Public | Modifiers.Static,
            ReturnType = typeof(string),
        });

        var nameArgument = method.AddArgument("name", typeof(string));
        method.Statements = new ReturnStatement(Expression.Add("Hello ", nameArgument, "!"));

        var generatedCode = unit.ToCsharpString();
        #endregion

        // The readme and the documentation show this output after the example.
        Assert.Equal(RemoveRegionDirectives("""
            #region CodeDom_UsageOutput
            using System;

            namespace Demo
            {
                public class Greeter
                {
                    public static string GetMessage(string name)
                    {
                        return (("Hello " + name) + "!");
                    }
                }
            }
            #endregion

            """), generatedCode.ReplaceLineEndings("\n"));
    }

    [Fact]
    public void Documentation_Statements()
    {
        #region CodeDom_Statements
        var method = new MethodDeclaration("Sum")
        {
            Modifiers = Modifiers.Public | Modifiers.Static,
            ReturnType = typeof(int),
        };
        var values = method.AddArgument("values", typeof(int[]));
        method.Statements = [];

        // Throws an ArgumentNullException when values is null
        method.Statements.Add(values.CreateThrowIfNullStatement());

        var total = method.Statements.Add(new VariableDeclarationStatement("total", typeof(int), 0));
        var index = new VariableDeclarationStatement("i", typeof(int), 0);
        method.Statements.Add(new IterationStatement
        {
            Initialization = index,
            Condition = new BinaryExpression(BinaryOperator.LessThan, index, values.Member("Length")),
            IncrementStatement = new UnaryExpression(UnaryOperator.PostIncrement, index),
            Body = new AssignStatement(total, new BinaryExpression(BinaryOperator.Add, total, new ArrayIndexerExpression(values, index))),
        });
        method.Statements.Add(new ReturnStatement(total));
        #endregion

        Assert.Equal(RemoveRegionDirectives("""
            #region CodeDom_StatementsOutput
            public static int Sum(int[] values)
            {
                if ((values == null))
                {
                    throw new global::System.ArgumentNullException(nameof(values));
                }

                int total = 0;
                for (int i = 0; (i < values.Length); i++)
                {
                    total = (total + values[i]);
                }

                return total;
            }
            #endregion

            """), method.ToCsharpString());
        CSharpCompiler.CompileWithoutError("class C {" + method.ToCsharpString() + "}");
    }

    [Fact]
    public void Documentation_Comments()
    {
        #region CodeDom_Comments
        var method = new MethodDeclaration("Greet")
        {
            Modifiers = Modifiers.Public,
            ReturnType = typeof(string),
        };
        var name = method.AddArgument("name", typeof(string));
        method.XmlComments.AddSummary("Creates a greeting message.");
        method.XmlComments.AddParam("name", "The name of the person to greet.");

        var statement = new ReturnStatement(Expression.Add("Hello ", name));
        statement.CommentsBefore.Add("Keep the message short");
        method.Statements = statement;
        #endregion

        Assert.Equal(RemoveRegionDirectives("""
            #region CodeDom_CommentsOutput
            /// <summary>Creates a greeting message.</summary>
            /// <param name="name">The name of the person to greet.</param>
            public string Greet(string name)
            {
                // Keep the message short
                return ("Hello " + name);
            }
            #endregion

            """), method.ToCsharpString());
    }

    [Fact]
    public void Documentation_NullableContext()
    {
        #region CodeDom_NullableContext
        var unit = new CompilationUnit
        {
            NullableContext = NullableContext.Enable,
        };
        var type = unit.AddNamespace("Demo").AddType(new ClassDeclaration("Person"));
        type.AddMember(new FieldDeclaration("_nickname", new TypeReference(typeof(string)).MakeNullable()));

        Assert.Equal("""
            #nullable enable
            namespace Demo
            {
                class Person
                {
                    string? _nickname;
                }
            }

            """, unit.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_Visitor()
    {
        #region CodeDom_Visitor
        var type = new ClassDeclaration("Sample");
        type.AddMember(new MethodDeclaration("Write"));
        type.AddMember(new PropertyDeclaration("Name", typeof(string)));
        type.AddMember(new MethodDeclaration("Read"));

        var collector = new MethodNameCollector();
        collector.Visit(type);
        Assert.Equal(["Write", "Read"], collector.Names);

        // Sort the members: fields, properties, methods... then by accessibility and name
        DefaultFormatterVisitor.Instance.Visit(type);
        Assert.Equal(["Name", "Read", "Write"], type.Members.Select(member => member.Name));
        #endregion
    }

    #region CodeDom_CustomVisitor
    private sealed class MethodNameCollector : Visitor
    {
        public List<string?> Names { get; } = [];

        public override void VisitMethodDeclaration(MethodDeclaration methodDeclaration)
        {
            Names.Add(methodDeclaration.Name);
            base.VisitMethodDeclaration(methodDeclaration);
        }
    }
    #endregion

    private static string RemoveRegionDirectives(string value)
    {
        var lines = value.ReplaceLineEndings("\n").Split('\n')
            .Where(line => !line.StartsWith("#region", StringComparison.Ordinal) && !line.StartsWith("#endregion", StringComparison.Ordinal));
        return string.Join('\n', lines);
    }

    [Fact]
    public void CSharpCodeGenerator_Factorial()
    {
        var unit = new CompilationUnit();
        var ns = unit.AddNamespace("Meziantou.Framework.CodeDom");
        var c = ns.AddType(new ClassDeclaration("Sample"));
        var method = c.AddMember(new MethodDeclaration("Factorial"));
        method.ReturnType = typeof(int);
        var n = method.AddArgument("n", typeof(int));
        method.Modifiers = Modifiers.Public | Modifiers.Static;

        method.Statements = new ConditionStatement()
        {
            Condition = new BinaryExpression(BinaryOperator.LessThanOrEqual, 1, n),
            TrueStatements = new ReturnStatement(1),
            FalseStatements = new ReturnStatement(new BinaryExpression(
                BinaryOperator.Multiply,
                n,
                new MethodInvokeExpression(method, new BinaryExpression(BinaryOperator.Substract, n, 1)))),
        };

        AssertCsharp(unit, @"namespace Meziantou.Framework.CodeDom
{
    class Sample
    {
        public static int Factorial(int n)
        {
            if ((1 <= n))
            {
                return 1;
            }
            else
            {
                return (n * this.Factorial((n - 1)));
            }
        }
    }
}
");
    }

    [Fact]
    public void Documentation_CodeObject()
    {
        #region CodeObject_Example
        var unit = new CompilationUnit();
        var ns = unit.AddNamespace("MyNamespace");
        var cls = ns.AddType(new ClassDeclaration("MyClass"));

        // Code objects form a tree
        Assert.Same(ns, cls.Parent);
        Assert.Same(unit, ns.Parent);
        #endregion
    }

    [Fact]
    public void Documentation_CompilationUnit()
    {
        #region CompilationUnit_Example
        var unit = new CompilationUnit();
        unit.Usings.Add(new UsingDirective("System"));
        var ns = unit.AddNamespace("MyNamespace");
        ns.AddType(new ClassDeclaration("MyClass"));
        var code = unit.ToCsharpString();

        Assert.StartsWith("using System;", code);
        Assert.Contains("namespace MyNamespace", code);
        Assert.Contains("class MyClass", code);
        #endregion
    }

    [Fact]
    public void Documentation_CustomAttribute()
    {
        #region CustomAttribute_Example
        var attr = new CustomAttribute(typeof(ObsoleteAttribute));
        attr.Arguments.Add(new CustomAttributeArgument(new LiteralExpression("Use NewMethod instead")));

        Assert.Equal("""[global::System.ObsoleteAttribute("Use NewMethod instead")]""", attr.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_ClassDeclaration()
    {
        #region ClassDeclaration_Example
        var cls = new ClassDeclaration("MyClass");
        cls.Modifiers = Modifiers.Public;
        cls.BaseType = typeof(object);
        cls.Members.Add(new MethodDeclaration("MyMethod") { Statements = [] });

        Assert.Equal("""
            public class MyClass : object
            {
                void MyMethod()
                {
                }
            }

            """, cls.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_ConstructorDeclaration()
    {
        #region ConstructorDeclaration_Example
        var cls = new ClassDeclaration("Person");
        var ctor = cls.AddMember(new ConstructorDeclaration());
        ctor.Modifiers = Modifiers.Public;
        ctor.Arguments.Add(new MethodArgumentDeclaration(typeof(string), "name"));
        ctor.Statements = new AssignStatement(new MemberReferenceExpression(new ThisExpression(), "_name"), new ArgumentReferenceExpression("name"));

        Assert.Equal("""
            class Person
            {
                public Person(string name)
                {
                    this._name = name;
                }
            }

            """, cls.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_DelegateDeclaration()
    {
        #region DelegateDeclaration_Example
        var del = new DelegateDeclaration("MyDelegate");
        del.ReturnType = typeof(void);
        del.Arguments.Add(new MethodArgumentDeclaration(typeof(string), "message"));

        Assert.Equal("""
            delegate void MyDelegate(string message);

            """, del.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_EnumerationDeclaration()
    {
        #region EnumerationDeclaration_Example
        var enumDecl = new EnumerationDeclaration("Status");
        enumDecl.BaseType = typeof(int);
        enumDecl.Members.Add(new EnumerationMember("Active", 1));
        enumDecl.Members.Add(new EnumerationMember("Inactive", 2));

        Assert.Equal("""
            enum Status : int
            {
                Active = 1,
                Inactive = 2
            }

            """, enumDecl.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_FieldDeclaration()
    {
        #region FieldDeclaration_Example
        var field = new FieldDeclaration("_count", typeof(int), Modifiers.Private, new LiteralExpression(0));

        Assert.Equal("""
            private int _count = 0;

            """, field.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_InterfaceDeclaration()
    {
        #region InterfaceDeclaration_Example
        var iface = new InterfaceDeclaration("IRepository");
        var typeParameter = new TypeParameter("T");
        iface.Parameters.Add(typeParameter);
        iface.Members.Add(new MethodDeclaration("Get") { ReturnType = typeParameter });
        var code = iface.ToCsharpString();

        Assert.StartsWith("interface IRepository<T>", code);
        Assert.Contains("Get();", code);
        #endregion
    }

    [Fact]
    public void Documentation_MethodDeclaration()
    {
        #region MethodDeclaration_Example
        var method = new MethodDeclaration("Calculate");
        method.Modifiers = Modifiers.Public;
        method.ReturnType = typeof(int);
        method.Arguments.Add(new MethodArgumentDeclaration(typeof(int), "value"));
        method.Statements = new ReturnStatement(new LiteralExpression(42));

        Assert.Equal("""
            public int Calculate(int value)
            {
                return 42;
            }

            """, method.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_NamespaceDeclaration()
    {
        #region NamespaceDeclaration_Example
        var ns = new NamespaceDeclaration("MyNamespace");
        ns.Usings.Add(new UsingDirective("System"));
        ns.AddType(new ClassDeclaration("MyClass"));
        var code = ns.ToCsharpString();

        Assert.StartsWith("namespace MyNamespace", code);
        Assert.Contains("using System;", code);
        Assert.Contains("class MyClass", code);
        #endregion
    }

    [Fact]
    public void Documentation_PropertyDeclaration()
    {
        #region PropertyDeclaration_Example
        var prop = new PropertyDeclaration("Name", typeof(string));
        prop.Modifiers = Modifiers.Public;
        prop.Getter = new ReturnStatement(new MemberReferenceExpression(new ThisExpression(), "_name"));
        prop.Setter = new AssignStatement(new MemberReferenceExpression(new ThisExpression(), "_name"), new ValueArgumentExpression());

        Assert.Equal("""
            public string Name
            {
                get
                {
                    return this._name;
                }
                set
                {
                    this._name = value;
                }
            }

            """, prop.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_RecordDeclaration()
    {
        #region RecordDeclaration_Example
        var record = new RecordDeclaration("Person");

        // An accessor without statements is auto-implemented
        record.Members.Add(new PropertyDeclaration("Name", typeof(string)) { Getter = new PropertyAccessorDeclaration { Statements = null } });
        record.Members.Add(new PropertyDeclaration("Age", typeof(int)) { Getter = new PropertyAccessorDeclaration { Statements = null } });

        Assert.Equal("""
            record Person
            {
                string Name
                {
                    get;
                }

                int Age
                {
                    get;
                }
            }

            """, record.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_StructDeclaration()
    {
        #region StructDeclaration_Example
        var str = new StructDeclaration("Point");
        str.Members.Add(new FieldDeclaration("X", typeof(int)));
        str.Members.Add(new FieldDeclaration("Y", typeof(int)));

        Assert.Equal("""
            struct Point
            {
                int X;

                int Y;
            }

            """, str.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_BinaryExpression()
    {
        #region BinaryExpression_Example
        var addition = new BinaryExpression(BinaryOperator.Add, 10, 20);
        var comparison = new BinaryExpression(BinaryOperator.GreaterThan, new VariableReferenceExpression("x"), 0);
        var logicalAnd = new BinaryExpression(
            BinaryOperator.And,
            new BinaryExpression(BinaryOperator.GreaterThan, new VariableReferenceExpression("x"), 0),
            new BinaryExpression(BinaryOperator.LessThan, new VariableReferenceExpression("x"), 100));

        Assert.Equal("(10 + 20)", addition.ToCsharpString());
        Assert.Equal("(x > 0)", comparison.ToCsharpString());
        Assert.Equal("((x > 0) && (x < 100))", logicalAnd.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_Expression()
    {
        #region Expression_Example
        Expression expr1 = new LiteralExpression(42);
        Expression expr2 = new BinaryExpression(BinaryOperator.Add, expr1, 10);
        Expression expr3 = new MethodInvokeExpression(new MemberReferenceExpression(typeof(Console), "WriteLine"), expr2);

        Assert.Equal("global::System.Console.WriteLine((42 + 10))", expr3.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_LiteralExpression()
    {
        #region LiteralExpression_Example
        var intLiteral = new LiteralExpression(42);
        var stringLiteral = new LiteralExpression("Hello");
        var boolLiteral = new LiteralExpression(true);
        var nullLiteral = new LiteralExpression(null);

        Assert.Equal("42", intLiteral.ToCsharpString());
        Assert.Equal("\"Hello\"", stringLiteral.ToCsharpString());
        Assert.Equal("true", boolLiteral.ToCsharpString());
        Assert.Equal("null", nullLiteral.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_MemberReferenceExpression()
    {
        #region MemberReferenceExpression_Example
        var memberRef = new MemberReferenceExpression(new ThisExpression(), "Name");
        var staticMemberRef = new MemberReferenceExpression(typeof(Console), "WriteLine");

        Assert.Equal("this.Name", memberRef.ToCsharpString());
        Assert.Equal("global::System.Console.WriteLine", staticMemberRef.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_MethodInvokeExpression()
    {
        #region MethodInvokeExpression_Example
        var method = new MemberReferenceExpression(typeof(Console), "WriteLine");
        var invoke = new MethodInvokeExpression(method, new LiteralExpression("Hello World"));

        Assert.Equal("global::System.Console.WriteLine(\"Hello World\")", invoke.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_NewObjectExpression()
    {
        #region NewObjectExpression_Example
        var newObj = new NewObjectExpression(typeof(StringBuilder));
        var newObjWithArgs = new NewObjectExpression(typeof(StringBuilder), new LiteralExpression("initial value"));

        Assert.Equal("new global::System.Text.StringBuilder()", newObj.ToCsharpString());
        Assert.Equal("new global::System.Text.StringBuilder(\"initial value\")", newObjWithArgs.ToCsharpString());
        #endregion
    }

    [Fact]
    public void Documentation_CSharpCodeGenerator()
    {
        #region CSharpCodeGenerator_Example
        var unit = new CompilationUnit();
        unit.AddNamespace("MyNamespace").AddType(new ClassDeclaration("MyClass"));

        var generator = new CSharpCodeGenerator();
        string code = generator.Write(unit);

        Assert.Equal("""
            namespace MyNamespace
            {
                class MyClass
                {
                }
            }

            """, code);
        #endregion
    }

    [Fact]
    public void CSharpCodeGenerator_ClassDeclaration()
    {
        var type = new ClassDeclaration("Sample");

        AssertCsharp(type, @"class Sample
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_ClassDeclarations()
    {
        var unit = new CompilationUnit();
        unit.CommentsBefore.Add("test");
        var ns = unit.AddNamespace("test");

        ns.AddType(new ClassDeclaration("Sample1"));
        ns.AddType(new ClassDeclaration("Sample2"));

        AssertCsharp(unit, @"// test
namespace test
{
    class Sample1
    {
    }

    class Sample2
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_ClassDeclaration_Generic()
    {
        var type = new ClassDeclaration("Sample");
        type.Parameters.Add(new TypeParameter("T1") { Constraints = { new ValueTypeTypeParameterConstraint() } });
        type.Parameters.Add(new TypeParameter("T2")
        {
            Constraints = {
                    new ConstructorParameterConstraint(),
                    new ClassTypeParameterConstraint(),
                    new BaseTypeParameterConstraint(typeof(ICloneable)),
            },
        });

        AssertCsharp(type, @"class Sample<T1, T2>
    where T1 : struct
    where T2 : class, global::System.ICloneable, new()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_StructDeclaration()
    {
        var type = new StructDeclaration("Sample");

        AssertCsharp(type, @"struct Sample
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_InterfaceDeclaration()
    {
        var type = new InterfaceDeclaration("Sample");

        AssertCsharp(type, @"interface Sample
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_InterfaceDeclaration_Generic()
    {
        var type = new InterfaceDeclaration("Sample");
        type.Parameters.Add(new TypeParameter("T1") { Constraints = { new ValueTypeTypeParameterConstraint() } });
        type.Parameters.Add(new TypeParameter("T2")
        {
            Constraints = {
                    new ConstructorParameterConstraint(),
                    new ClassTypeParameterConstraint(),
                    new BaseTypeParameterConstraint(typeof(ICloneable)),
            },
        });

        AssertCsharp(type, @"interface Sample<T1, T2>
    where T1 : struct
    where T2 : class, global::System.ICloneable, new()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_EnumDeclaration()
    {
        var type = new EnumerationDeclaration("Sample")
        {
            BaseType = typeof(uint),
            Modifiers = Modifiers.Internal,
            Members =
            {
                new EnumerationMember("A", 1),
                new EnumerationMember("B", 2),
            },
            CustomAttributes =
            {
                new CustomAttribute(typeof(FlagsAttribute)),
            },
        };

        AssertCsharp(type, @"[global::System.FlagsAttribute]
internal enum Sample : uint
{
    A = 1,
    B = 2
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_DelegateDeclaration()
    {
        var d = new DelegateDeclaration("Sample")
        {
            ReturnType = typeof(void),
            Modifiers = Modifiers.Public,
            Arguments =
            {
                new MethodArgumentDeclaration(typeof(string), "a"),
            },
        };

        AssertCsharp(d, @"public delegate void Sample(string a);
");
    }

    [Fact]
    public void CSharpCodeGenerator_FieldDeclaration()
    {
        var type = new ClassDeclaration("Sample");
        type.AddMember(new FieldDeclaration("_a", typeof(int)));
        type.AddMember(new FieldDeclaration("_b", typeof(Type), Modifiers.Private));
        type.AddMember(new FieldDeclaration("_c", typeof(int), Modifiers.Protected, 10));

        AssertCsharp(type, @"class Sample
{
    int _a;

    private global::System.Type _b;

    protected int _c = 10;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_EventDeclaration()
    {
        var type = new ClassDeclaration("Sample");
        type.AddMember(new EventFieldDeclaration("A", typeof(EventHandler), Modifiers.Public));

        AssertCsharp(type, @"class Sample
{
    public event global::System.EventHandler A;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_AddEventHandler()
    {
        var statement = new AddEventHandlerStatement(
            new MemberReferenceExpression(new ThisExpression(), "A"),
            new MemberReferenceExpression(new ThisExpression(), "Handler"));

        AssertCsharp(statement, @"this.A += this.Handler;
");
    }

    [Fact]
    public void CSharpCodeGenerator_RemoveEventHandler()
    {
        var statement = new RemoveEventHandlerStatement(
            new MemberReferenceExpression(new ThisExpression(), "A"),
            new MemberReferenceExpression(new ThisExpression(), "Handler"));

        AssertCsharp(statement, @"this.A -= this.Handler;
");
    }

    [Fact]
    public void CSharpCodeGenerator_WhileLoop()
    {
        var loop = new WhileStatement
        {
            Condition = new LiteralExpression(value: true),
            Body = [],
        };

        AssertCsharp(loop, @"while (true)
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Constructor()
    {
        var type = new ClassDeclaration("Sample");
        var ctor = type.AddMember(new ConstructorDeclaration());
        ctor.Modifiers = Modifiers.Internal;

        AssertCsharp(type, @"class Sample
{
    internal Sample()
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Constructor_Base()
    {
        var type = new ClassDeclaration("Sample");
        var ctor = type.AddMember(new ConstructorDeclaration());
        ctor.Initializer = new ConstructorBaseInitializer();
        ctor.Modifiers = Modifiers.Public;

        AssertCsharp(type, @"class Sample
{
    public Sample()
        : base()
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Constructor_This()
    {
        var type = new ClassDeclaration("Sample");
        var ctor = type.AddMember(new ConstructorDeclaration());
        ctor.Initializer = new ConstructorThisInitializer();
        ctor.Modifiers = Modifiers.Public;

        AssertCsharp(type, @"class Sample
{
    public Sample()
        : this()
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Constructor_ThisWithArgs()
    {
        var type = new ClassDeclaration("Sample");
        var ctor = type.AddMember(new ConstructorDeclaration());
        ctor.Initializer = new ConstructorThisInitializer(new LiteralExpression("arg"));
        ctor.Modifiers = Modifiers.Public;

        AssertCsharp(type, @"class Sample
{
    public Sample()
        : this(""arg"")
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_ArrayIndexer()
    {
        var array = new VariableReferenceExpression("array");
        Expression expression = new ArrayIndexerExpression(array, 10);

        AssertCsharp(expression, "array[10]");
    }

    [Fact]
    public void CSharpCodeGenerator_ArrayIndexer_Multiple()
    {
        var array = new VariableReferenceExpression("array");
        Expression expression = new ArrayIndexerExpression(array, 10, "test");

        AssertCsharp(expression, @"array[10, ""test""]");
    }

    [Fact]
    public void CSharpCodeGenerator_Assign()
    {
        var statement = new AssignStatement(new VariableReferenceExpression("a"), 10);

        AssertCsharp(statement, @"a = 10;
");
    }

    [Fact]
    public void CSharpCodeGenerator_If()
    {
        var statement = new ConditionStatement
        {
            Condition = new LiteralExpression(value: true),
            TrueStatements = new SnippetStatement("TrueSnippet();"),
        };

        AssertCsharp(statement, @"if (true)
{
    TrueSnippet();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_If_Else()
    {
        var statement = new ConditionStatement
        {
            Condition = new LiteralExpression(value: true),
            TrueStatements = new SnippetStatement("TrueSnippet();"),
            FalseStatements = new SnippetStatement("FalseSnippet();"),
        };

        AssertCsharp(statement, @"if (true)
{
    TrueSnippet();
}
else
{
    FalseSnippet();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_If_Empty()
    {
        var statement = new ConditionStatement
        {
            Condition = new LiteralExpression(value: true),
        };

        AssertCsharp(statement, @"if (true)
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Try_Catch()
    {
        var statement = new TryCatchFinallyStatement
        {
            Try = new SnippetStatement("TrySnippet();"),
            Catch =
            [
                new CatchClause() { Body = new SnippetStatement("Catch1();") },
            ],
        };

        AssertCsharp(statement, @"try
{
    TrySnippet();
}
catch
{
    Catch1();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Try_Catch_WithException()
    {
        var statement = new TryCatchFinallyStatement
        {
            Try = new SnippetStatement("TrySnippet();"),
            Catch =
            [
                new CatchClause()
                {
                    ExceptionType = typeof(NotImplementedException),
                    ExceptionVariableName = "nie",
                    Body = new SnippetStatement("Catch1();"),
                },
                new CatchClause()
                {
                    ExceptionType = typeof(Exception),
                    ExceptionVariableName = "ex",
                    Body = new ThrowStatement(),
                },
            ],
        };

        AssertCsharp(statement, @"try
{
    TrySnippet();
}
catch (global::System.NotImplementedException nie)
{
    Catch1();
}
catch (global::System.Exception ex)
{
    throw;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Try_Finally()
    {
        var statement = new TryCatchFinallyStatement
        {
            Try = new SnippetStatement("TrySnippet();"),
            Finally = new SnippetStatement("FinallyStatement();"),
        };

        AssertCsharp(statement, @"try
{
    TrySnippet();
}
finally
{
    FinallyStatement();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Literal_String()
    {
        var literal = new LiteralExpression("test");

        AssertCsharp(literal, "\"test\"");
    }

    [Fact]
    public void CSharpCodeGenerator_Literal_StringWithNewLine()
    {
        var literal = new LiteralExpression("line1\r\nline2");
        AssertCsharp(literal, "\"line1\\r\\nline2\"", ignoreNewLines: false);
    }

    [Fact]
    public void CSharpCodeGenerator_Default()
    {
        var expr = new DefaultValueExpression(typeof(string));
        AssertCsharp(expr, "default(string)");
    }

    [Fact]
    public void CSharpCodeGenerator_Cast()
    {
        var expr = new CastExpression(new VariableReferenceExpression("a"), typeof(string));
        AssertCsharp(expr, "((string)a)");
    }

    [Fact]
    public void CSharpCodeGenerator_Convert()
    {
        var expr = new ConvertExpression(new VariableReferenceExpression("a"), typeof(string));
        AssertCsharp(expr, "(a as string)");
    }

    [Fact]
    public void CSharpCodeGenerator_Throw()
    {
        var expr = new ThrowStatement(new NewObjectExpression(typeof(Exception)));
        AssertCsharp(expr, @"throw new global::System.Exception();
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithoutArgument()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute")),
            },
        };

        AssertCsharp(method, @"[global::TestAttribute]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithArgument()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute"))
                {
                    Arguments =
                    {
                        new CustomAttributeArgument("arg1"),
                    },
                },
            },
        };

        AssertCsharp(method, @"[global::TestAttribute(""arg1"")]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithArguments()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute"))
                {
                    Arguments =
                    {
                        new CustomAttributeArgument("arg1"),
                        new CustomAttributeArgument("arg2"),
                    },
                },
            },
        };

        AssertCsharp(method, @"[global::TestAttribute(""arg1"", ""arg2"")]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithNamedArgument()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute"))
                {
                    Arguments =
                    {
                        new CustomAttributeArgument("Name1", "arg1"),
                    },
                },
            },
        };

        AssertCsharp(method, @"[global::TestAttribute(Name1 = ""arg1"")]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithNamedArguments()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute"))
                {
                    Arguments =
                    {
                        new CustomAttributeArgument("Name1", "arg1"),
                        new CustomAttributeArgument("Name2", "arg2"),
                    },
                },
            },
        };

        AssertCsharp(method, @"[global::TestAttribute(Name1 = ""arg1"", Name2 = ""arg2"")]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_WithMixedUnnamedAndNamedArguments()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute"))
                {
                    Arguments =
                    {
                        new CustomAttributeArgument("arg1"),
                        new CustomAttributeArgument("Name2", "arg2"),
                        new CustomAttributeArgument("arg3"),
                    },
                },
            },
        };

        AssertCsharp(method, @"[global::TestAttribute(""arg1"", ""arg3"", Name2 = ""arg2"")]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CustomAttributes_MultipleAttributes()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            CustomAttributes =
            {
                new CustomAttribute(new TypeReference("TestAttribute1")),
                new CustomAttribute(new TypeReference("TestAttribute2")),
            },
        };

        AssertCsharp(method, @"[global::TestAttribute1]
[global::TestAttribute2]
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Method_GenericParameter()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            Parameters =
            {
                new TypeParameter("T"),
            },
        };

        AssertCsharp(method, @"void Sample<T>()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Method_GenericParameterWithConstraint()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
            Parameters =
            {
                new TypeParameter("T") { Constraints = { new ClassTypeParameterConstraint() } },
            },
        };

        AssertCsharp(method, @"void Sample<T>()
    where T : class
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Method_Abstract()
    {
        var method = new MethodDeclaration("Sample")
        {
            Modifiers = Modifiers.Protected | Modifiers.Abstract,
        };

        AssertCsharp(method, @"protected abstract void Sample();
");
    }

    [Fact]
    public void CSharpCodeGenerator_Method_AbstractWithGenericParameterWithConstraint()
    {
        var method = new MethodDeclaration("Sample")
        {
            Modifiers = Modifiers.Protected | Modifiers.Abstract,
            Parameters =
            {
                new TypeParameter("T") { Constraints = { new ClassTypeParameterConstraint() } },
            },
        };

        AssertCsharp(method, @"protected abstract void Sample<T>()
    where T : class
    ;
");
    }

    [Fact]
    public void CSharpCodeGenerator_Method_ExplicitImplementation()
    {
        var method = new MethodDeclaration("A")
        {
            PrivateImplementationType = new TypeReference("Foo.IBar"),
            Statements = [],
        };

        AssertCsharp(method, @"void global::Foo.IBar.A()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Property_ExplicitImplementation()
    {
        var prop = new PropertyDeclaration("A", typeof(int))
        {
            PrivateImplementationType = new TypeReference("Foo.IBar"),
            Getter = new ReturnStatement(10),
        };

        AssertCsharp(prop, @"int global::Foo.IBar.A
{
    get
    {
        return 10;
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Property_GetterModifiers()
    {
        var prop = new PropertyDeclaration("A", typeof(int))
        {
            Getter = new PropertyAccessorDeclaration
            {
                Modifiers = Modifiers.Private,
                Statements = new ReturnStatement(10),
            },
        };

        AssertCsharp(prop, @"int A
{
    private get
    {
        return 10;
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Property_SetterModifiers()
    {
        var prop = new PropertyDeclaration("A", typeof(int))
        {
            Setter = new PropertyAccessorDeclaration
            {
                Modifiers = Modifiers.Internal,
            },
        };

        AssertCsharp(prop, @"int A
{
    internal set
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Property_GenericType()
    {
        var prop = new PropertyDeclaration("A", new TypeReference(typeof(Nullable<>)).MakeGeneric(typeof(int)))
        {
            Setter = new PropertyAccessorDeclaration(),
        };

        AssertCsharp(prop, @"int? A
{
    set
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Event_ExplicitImplementation()
    {
        var method = new EventFieldDeclaration("A", typeof(EventHandler))
        {
            PrivateImplementationType = new TypeReference("Foo.IBar"),
            AddAccessor = [],
            RemoveAccessor = [],
        };

        AssertCsharp(method, @"event global::System.EventHandler global::Foo.IBar.A
{
    add
    {
    }
    remove
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionStatement()
    {
        var statement = new ExpressionStatement(new NewObjectExpression(new TypeReference("Disposable")));

        AssertCsharp(statement, @"new global::Disposable();
");
    }

    [Fact]
    public void CSharpCodeGenerator_UsingDirective()
    {
        var directive = new UsingDirective("System");

        AssertCsharp(directive, "using System;");
    }

    [Fact]
    public void CSharpCodeGenerator_UsingStatement_WithoutBody()
    {
        var statement = new UsingStatement
        {
            Statement = new NewObjectExpression(new TypeReference("Disposable")),
        };

        AssertCsharp(statement, @"using (new global::Disposable())
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_UsingStatement_WithBody()
    {
        var statement = new UsingStatement
        {
            Statement = new VariableDeclarationStatement("disposable", type: null, initExpression: new NewObjectExpression(new TypeReference("Disposable"))),
            Body = (Statement)new MethodInvokeExpression(new VariableReferenceExpression("disposable")),
        };

        AssertCsharp(statement, @"using (var disposable = new global::Disposable())
{
    disposable();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_MethodInvoke()
    {
        var expression = new MethodInvokeExpression(
            new MemberReferenceExpression(new TypeReference("System.Console"), "Write"),
            "test");

        AssertCsharp(expression, @"global::System.Console.Write(""test"")");
    }

    [Fact]
    public void CSharpCodeGenerator_MethodInvokeWithGenericParameters()
    {
        var expression = new MethodInvokeExpression(
            new MemberReferenceExpression(new TypeReference("Console"), "Write"),
            "test");
        expression.Parameters.Add(typeof(string));

        AssertCsharp(expression, @"global::Console.Write<string>(""test"")");
    }

    [Fact]
    public void CSharpCodeGenerator_MethodInvoke_OutArgument()
    {
        var expression = new MethodInvokeExpression(
            new MemberReferenceExpression(new TypeReference("Console"), "Write"),
            new MethodInvokeArgumentExpression(new VariableReferenceExpression("test")) { Direction = Direction.Out });

        AssertCsharp(expression, "global::Console.Write(out test)");
    }

    [Fact]
    public void CSharpCodeGenerator_Iteration()
    {
        var statement = new IterationStatement();
        var variable = new VariableDeclarationStatement("i", type: null, initExpression: 0);
        statement.Initialization = variable;
        statement.Condition = new BinaryExpression(BinaryOperator.LessThan, variable, 10);
        statement.IncrementStatement = new UnaryExpression(UnaryOperator.PostIncrement, variable);
        statement.Body = new MethodInvokeExpression(
            new MemberReferenceExpression(new TypeReference("System.Console"), "Write"),
            variable);

        AssertCsharp(statement, @"for (var i = 0; (i < 10); i++)
{
    global::System.Console.Write(i);
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Iteration_Empty()
    {
        var statement = new IterationStatement();

        AssertCsharp(statement, @"for (; ; )
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeOf()
    {
        var statement = new TypeOfExpression(typeof(string));

        AssertCsharp(statement, "typeof(string)");
    }

    [Fact]
    public void CSharpCodeGenerator_NextLoopIteration()
    {
        var statement = new GotoNextLoopIterationStatement();

        AssertCsharp(statement, @"continue;
");
    }

    [Fact]
    public void CSharpCodeGenerator_CodeExitLoop()
    {
        var statement = new ExitLoopStatement();

        AssertCsharp(statement, @"break;
");
    }

    [Fact]
    public void CSharpCodeGenerator_Return()
    {
        var statement = new ReturnStatement();

        AssertCsharp(statement, @"return;
");
    }

    [Fact]
    public void CSharpCodeGenerator_ReturnExpression()
    {
        var statement = new ReturnStatement(10);

        AssertCsharp(statement, @"return 10;
");
    }

    [Fact]
    public void CSharpCodeGenerator_YieldReturnExpression()
    {
        var statement = new YieldReturnStatement(10);

        AssertCsharp(statement, @"yield return 10;
");
    }

    [Fact]
    public void CSharpCodeGenerator_YieldBreak()
    {
        var statement = new YieldBreakStatement();

        AssertCsharp(statement, @"yield break;
");
    }

    [Fact]
    public void CSharpCodeGenerator_Await()
    {
        var statement = new AwaitExpression(new VariableReferenceExpression("awaitable"));

        AssertCsharp(statement, "await awaitable");
    }

    [Fact]
    public void CSharpCodeGenerator_Comment()
    {
        var statement = new CommentStatement("test");

        AssertCsharp(statement, @"// test
");
    }

    [Fact]
    public void CSharpCodeGenerator_CommentMultiLine()
    {
        var statement = new CommentStatement("test1" + Environment.NewLine + Environment.NewLine + "test2");

        AssertCsharp(statement, @"// test1
//
// test2
");
    }

    [Fact]
    public void CSharpCodeGenerator_CommentNull()
    {
        var statement = new CommentStatement();

        AssertCsharp(statement, @"//
");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentBeforeAndAfter()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsBefore.Add("comment1");
        expression.CommentsAfter.Add("comment2");

        AssertCsharp(expression, "/* comment1 */ code /* comment2 */");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentBefore()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsBefore.Add("comment1");

        AssertCsharp(expression, "/* comment1 */ code");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentAfter()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsAfter.Add("comment2");

        AssertCsharp(expression, "code /* comment2 */");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentAfterWithInlineCommentEnd()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsAfter.Add("comment with */ in the middle");

        AssertCsharp(expression, @"code // comment with */ in the middle
");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentBeforeWithInlineCommentEnd()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsBefore.Add("comment with */ in the middle");

        AssertCsharp(expression, @"// comment with */ in the middle
code");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentsBefore_Inlines()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsBefore.Add("com1");
        expression.CommentsBefore.Add("com2");

        AssertCsharp(expression, "/* com1 */ /* com2 */ code");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentsBefore_LineAndInline()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsBefore.Add("com1", CommentType.LineComment);
        expression.CommentsBefore.Add("com2");

        AssertCsharp(expression, @"// com1
/* com2 */ code");
    }

    [Fact]
    public void CSharpCodeGenerator_ExpressionCommentsAfter_LineAndInline()
    {
        var expression = new SnippetExpression("code");
        expression.CommentsAfter.Add("com1", CommentType.LineComment);
        expression.CommentsAfter.Add("com2");

        AssertCsharp(expression, @"code // com1
/* com2 */");
    }

    [Fact]
    public void CSharpCodeGenerator_StatementCommentsAfter_Line()
    {
        var expression = new ReturnStatement();
        expression.CommentsAfter.Add("com1", CommentType.LineComment);
        expression.CommentsAfter.Add("com2");

        AssertCsharp(expression, @"return;
// com1
// com2
");
    }

    [Fact]
    public void CSharpCodeGenerator_MethodXmlDocmentation()
    {
        var method = new MethodDeclaration("Sample")
        {
            Statements = [],
        };

        method.XmlComments.AddSummary("Test");

        AssertCsharp(method, @"/// <summary>Test</summary>
void Sample()
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference()
    {
        var expression = new TypeReferenceExpression(typeof(Console));

        AssertCsharp(expression, "global::System.Console");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_Nested()
    {
        var expression = new TypeReferenceExpression(typeof(SampleEnum));

        AssertCsharp(expression, "global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.SampleEnum");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_Generic()
    {
        var expression = new TypeReferenceExpression(typeof(Sample<int>));

        AssertCsharp(expression, "global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.Sample<int>");
    }

    [Fact]
    public void CSharpCodeGenerator_OperatorDeclaration_Implicit()
    {
        var member = new OperatorDeclaration()
        {
            Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit,
            ReturnType = typeof(int),
            Arguments =
            {
                new MethodArgumentDeclaration(typeof(long), "value"),
            },
            Statements =
            {
                new ReturnStatement(new ArgumentReferenceExpression("value")),
            },
        };

        AssertCsharp(member, @"public static implicit operator int(long value)
{
    return value;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_OperatorDeclaration_Implicit_UseParentType()
    {
        var type = new ClassDeclaration("Test");

        var member = type.AddMember(new OperatorDeclaration()
        {
            Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit,
            Arguments =
            {
                new MethodArgumentDeclaration(typeof(long), "value"),
            },
            Statements =
            {
                new ReturnStatement(new ArgumentReferenceExpression("value")),
            },
        });

        AssertCsharp(member, @"public static implicit operator Test(long value)
{
    return value;
}
");
    }

    public static TheoryData<string, TypeDeclaration> GenericTypesWithConversion => new()
    {
        { "Test<T>", new ClassDeclaration("Test") { Parameters = { new TypeParameter("T") } } },
        { "Test<T1, T2>", new ClassDeclaration("Test") { Parameters = { new TypeParameter("T1") { Constraints = { new ClassTypeParameterConstraint() } }, new TypeParameter("T2") } } },
        { "Test<T>", new StructDeclaration("Test") { Parameters = { new TypeParameter("T") } } },
        { "Test<T1, @event>", new StructDeclaration("Test") { Parameters = { new TypeParameter("T1"), new TypeParameter("event") } } },
    };

    [Theory]
    [MemberData(nameof(GenericTypesWithConversion))]
    public void CSharpCodeGenerator_OperatorDeclaration_Implicit_UseGenericParentType(string expectedType, TypeDeclaration type)
    {
        var member = ((IMemberContainer)type).AddMember(new OperatorDeclaration
        {
            Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Implicit,
            Arguments = { new MethodArgumentDeclaration(typeof(long), "value") },
            Statements = { new ReturnStatement(new DefaultValueExpression()) },
        });

        AssertCsharp(member, $"public static implicit operator {expectedType}(long value)\n{{\n    return default;\n}}\n");
    }

    public static TheoryData<string, OperatorDeclaration> AbstractOperators => new()
    {
        {
            "abstract static T operator +(T a, T b);\n",
            new OperatorDeclaration("+")
            {
                Modifiers = Modifiers.Abstract | Modifiers.Static,
                ReturnType = new TypeParameter("T"),
                Arguments = { new MethodArgumentDeclaration(new TypeParameter("T"), "a"), new MethodArgumentDeclaration(new TypeParameter("T"), "b") },
            }
        },
        {
            "abstract static T operator -(T a);\n",
            new OperatorDeclaration("-")
            {
                Modifiers = Modifiers.Abstract | Modifiers.Static,
                ReturnType = new TypeParameter("T"),
                Arguments = { new MethodArgumentDeclaration(new TypeParameter("T"), "a") },
            }
        },
        {
            "abstract static implicit operator T(int a);\n",
            new OperatorDeclaration
            {
                Modifiers = Modifiers.Abstract | Modifiers.Static | Modifiers.Implicit,
                ReturnType = new TypeParameter("T"),
                Arguments = { new MethodArgumentDeclaration(typeof(int), "a") },
            }
        },

        // The code of the user is kept, although it does not compile
        {
            "abstract static T operator ~(T a)\n{\n    return a;\n}\n",
            new OperatorDeclaration("~")
            {
                Modifiers = Modifiers.Abstract | Modifiers.Static,
                ReturnType = new TypeParameter("T"),
                Arguments = { new MethodArgumentDeclaration(new TypeParameter("T"), "a") },
                Statements = { new ReturnStatement(new ArgumentReferenceExpression("a")) },
            }
        },
        {
            "static virtual T operator !(T a)\n{\n}\n",
            new OperatorDeclaration("!")
            {
                Modifiers = Modifiers.Virtual | Modifiers.Static,
                ReturnType = new TypeParameter("T"),
                Arguments = { new MethodArgumentDeclaration(new TypeParameter("T"), "a") },
            }
        },
    };

    [Theory]
    [MemberData(nameof(AbstractOperators))]
    public void CSharpCodeGenerator_OperatorDeclaration_Abstract(string expectedCode, OperatorDeclaration member)
    {
        AssertCsharp(member, expectedCode);
    }

    [Fact]
    public void CSharpCodeGenerator_OperatorDeclaration_Explicit()
    {
        var member = new OperatorDeclaration()
        {
            Modifiers = Modifiers.Public | Modifiers.Static | Modifiers.Explicit,
            ReturnType = typeof(int),
            Arguments =
            {
                new MethodArgumentDeclaration(typeof(long), "value"),
            },
            Statements =
            {
                new ReturnStatement(new ArgumentReferenceExpression("value")),
            },
        };

        AssertCsharp(member, @"public static explicit operator int(long value)
{
    return value;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_OperatorDeclaration_Add()
    {
        var member = new OperatorDeclaration()
        {
            Modifiers = Modifiers.Public | Modifiers.Static,
            ReturnType = typeof(int),
            Name = "+",
            Arguments =
            {
                new MethodArgumentDeclaration(typeof(int), "a"),
                new MethodArgumentDeclaration(typeof(int), "b"),
            },
            Statements =
            {
                new ReturnStatement(new ArgumentReferenceExpression("value")),
            },
        };

        AssertCsharp(member, @"public static int operator +(int a, int b)
{
    return value;
}
");
    }

    private static class Sample<T>
    {
    }

    [Flags]
    private enum SampleEnum
    {
        A = 1,
        B = 2,
        C = 4,
        All = A | B | C,
    }

    [Fact]
    public void CSharpCodeGenerator_CodeExpressionFromEnum()
    {
        Expression expression = SampleEnum.A;

        AssertCsharp(expression, "global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.SampleEnum.A");
    }

    [Fact]
    public void CSharpCodeGenerator_CodeExpressionFromEnum_DefinedCombinaison()
    {
        Expression expression = SampleEnum.All;

        AssertCsharp(expression, "global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.SampleEnum.All");
    }

    [Fact]
    public void CSharpCodeGenerator_CodeExpressionFromEnum_Combinaison()
    {
        Expression expression = (SampleEnum)3;

        AssertCsharp(expression, "((global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.SampleEnum)3)");
    }

    [Fact]
    public void CSharpCodeGenerator_CodeExpressionFromEnum_UndefinedValue()
    {
        Expression expression = (SampleEnum)10;

        AssertCsharp(expression, "((global::Meziantou.Framework.CodeDom.Tests.CSharpCodeGeneratorTests.SampleEnum)10)");
    }

    [Theory]
    [InlineData(BinaryOperator.Add, "+")]
    [InlineData(BinaryOperator.And, "&&")]
    [InlineData(BinaryOperator.BitwiseAnd, "&")]
    [InlineData(BinaryOperator.BitwiseOr, "|")]
    [InlineData(BinaryOperator.Divide, "/")]
    [InlineData(BinaryOperator.Equals, "==")]
    [InlineData(BinaryOperator.GreaterThan, ">")]
    [InlineData(BinaryOperator.GreaterThanOrEqual, ">=")]
    [InlineData(BinaryOperator.LessThan, "<")]
    [InlineData(BinaryOperator.LessThanOrEqual, "<=")]
    [InlineData(BinaryOperator.Modulo, "%")]
    [InlineData(BinaryOperator.Multiply, "*")]
    [InlineData(BinaryOperator.NotEquals, "!=")]
    [InlineData(BinaryOperator.Or, "||")]
    [InlineData(BinaryOperator.ShiftLeft, "<<")]
    [InlineData(BinaryOperator.ShiftRight, ">>")]
    [InlineData(BinaryOperator.Substract, "-")]
    [InlineData(BinaryOperator.Xor, "^")]
    public void CSharpCodeGenerator_BinaryExpression(BinaryOperator op, string symbol)
    {
        var expression = new BinaryExpression(op, 1, 2);

        AssertCsharp(expression, $"(1 {symbol} 2)");
    }

    [Theory]
    [InlineData(UnaryOperator.Complement, "~")]
    [InlineData(UnaryOperator.Minus, "-")]
    [InlineData(UnaryOperator.Not, "!")]
    [InlineData(UnaryOperator.Plus, "+")]
    [InlineData(UnaryOperator.PreDecrement, "--")]
    [InlineData(UnaryOperator.PreIncrement, "++")]
    public void CSharpCodeGenerator_UnaryExpression_Pre(UnaryOperator op, string symbol)
    {
        var expression = new UnaryExpression(op, 1);

        AssertCsharp(expression, $"({symbol}1)");
    }

    [Theory]
    [InlineData(UnaryOperator.PostIncrement, "++")]
    [InlineData(UnaryOperator.PostDecrement, "--")]
    public void CSharpCodeGenerator_UnaryExpression_Post(UnaryOperator op, string symbol)
    {
        var expression = new UnaryExpression(op, 1);

        AssertCsharp(expression, $"(1{symbol})");
    }

    [Fact]
    public void CSharpCodeGenerator_Spaces_MultipleStatements()
    {
        var method = new MethodDeclaration("Test")
        {
            Statements =
            [
                new AssignStatement(new VariableReferenceExpression("a") , 0),
                new AssignStatement(new VariableReferenceExpression("b") , 0),
            ],
        };

        AssertCsharp(method, @"void Test()
{
    a = 0;
    b = 0;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Spaces_MultipleMethods()
    {
        var c = new ClassDeclaration("Test");
        c.Members.Add(new MethodDeclaration("A"));
        c.Members.Add(new MethodDeclaration("B"));

        AssertCsharp(c, @"class Test
{
    void A();

    void B();
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Spaces_Brackets()
    {
        var method = new MethodDeclaration("Test")
        {
            Statements =
            [
                new ConditionStatement()
                {
                    Condition = new LiteralExpression(value: true),
                    TrueStatements =
                    [
                        new ConditionStatement()
                        {
                            Condition = new LiteralExpression(value: true),
                            TrueStatements = [],
                        },
                    ],
                },
                new AssignStatement(new VariableReferenceExpression("a") , 0),
                new AssignStatement(new VariableReferenceExpression("b") , 0),
            ],
        };

        AssertCsharp(method, @"void Test()
{
    if (true)
    {
        if (true)
        {
        }
    }

    a = 0;
    b = 0;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_Modifiers_PartialReadOnlyStruct()
    {
        var type = new StructDeclaration("Test")
        {
            Modifiers = Modifiers.Partial | Modifiers.ReadOnly,
        };

        AssertCsharp(type, @"readonly partial struct Test
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_NewArray()
    {
        var variable = new VariableDeclarationStatement("a", typeof(int[]), new NewArrayExpression(typeof(int), 1, 2));

        AssertCsharp(variable, @"int[] a = new int[1, 2];
");
    }

    [Fact]
    public void CSharpCodeGenerator_EmptyGetter()
    {
        var prop = new PropertyDeclaration("A", typeof(int))
        {
            Getter = new PropertyAccessorDeclaration
            {
                Statements = null,
            },
        };

        AssertCsharp(prop, @"int A
{
    get;
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_NullableType()
    {
        var prop = new VariableDeclarationStatement("a", new TypeReference(typeof(string)).MakeNullable());

        AssertCsharp(prop, @"string? a;
");
    }

    [Fact]
    public void CSharpCodeGenerator_CompilationContextNullableContext()
    {
        var unit = new CompilationUnit
        {
            NullableContext = NullableContext.Enable,
        };

        AssertCsharp(unit, @"#nullable enable
");
    }

    [Fact]
    public void CSharpCodeGenerator_UsingStatementNullableContext()
    {
        var unit = new UsingStatement
        {
            Statement = new ExpressionStatement(Expression.Null()) { NullableContext = NullableContext.Disable },
            //Body = new StatementCollection(),
            NullableContext = NullableContext.Enable,
        };

        AssertCsharp(unit, @"#nullable enable
using (
#nullable disable
null
#nullable enable
)
{
}
#nullable restore
");
    }

    [Fact]
    public void CSharpCodeGenerator_IsInstanceOfType()
    {
        var unit = new IsInstanceOfTypeExpression
        {
            Expression = new VariableReferenceExpression("a"),
            Type = new TypeReference(typeof(string)),
        };

        AssertCsharp(unit, @"(a is string)");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_NestedType()
    {
        var innerStruct = new StructDeclaration("D");
        _ = new NamespaceDeclaration("A")
        {
            Namespaces =
            {
                new NamespaceDeclaration("B")
                {
                    Types =
                    {
                        new ClassDeclaration("C")
                        {
                            Types = { innerStruct },
                        },
                    },
                },
            },
        };

        var variable = new VariableDeclarationStatement("demo", new TypeReference(innerStruct));
        AssertCsharp(variable, @"global::A.B.C.D demo;
");
    }

    [Fact]
    public void CSharpCodeGenerator_CompilationUnit_UsingsFollowedByNamespace()
    {
        var unit = new CompilationUnit();
        unit.Usings.Add(new UsingDirective("System"));
        unit.Usings.Add(new UsingDirective("System.IO"));
        unit.AddNamespace("MyNamespace");

        AssertCsharp(unit, @"using System;
using System.IO;

namespace MyNamespace
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CompilationUnit_UsingsFollowedByType()
    {
        var unit = new CompilationUnit();
        unit.Usings.Add(new UsingDirective("System"));
        unit.AddType(new ClassDeclaration("MyClass"));

        AssertCsharp(unit, @"using System;

class MyClass
{
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_CompilationUnit_UsingsOnly()
    {
        var unit = new CompilationUnit();
        unit.Usings.Add(new UsingDirective("System"));

        AssertCsharp(unit, "using System;");
    }

    [Fact]
    public void CSharpCodeGenerator_NamespaceDeclaration_UsingsFollowedByType()
    {
        var ns = new NamespaceDeclaration("MyNamespace");
        ns.Usings.Add(new UsingDirective("System"));
        ns.AddType(new ClassDeclaration("MyClass"));

        AssertCsharp(ns, @"namespace MyNamespace
{
    using System;

    class MyClass
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_NamespaceDeclaration_UsingsFollowedByNamespace()
    {
        var ns = new NamespaceDeclaration("MyNamespace");
        ns.Usings.Add(new UsingDirective("System"));
        ns.AddNamespace("Inner");

        AssertCsharp(ns, @"namespace MyNamespace
{
    using System;

    namespace Inner
    {
    }
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_TypeParameter()
    {
        var type = new InterfaceDeclaration("IRepository");
        var typeParameter = new TypeParameter("T");
        type.Parameters.Add(typeParameter);
        var method = type.AddMember(new MethodDeclaration("Get") { ReturnType = typeParameter });
        method.AddArgument("items", new TypeReference(typeParameter).MakeArray(1));
        method.AddArgument("defaultValue", new TypeReference(typeParameter).MakeNullable());

        AssertCsharp(type, @"interface IRepository<T>
{
    T Get(T[] items, T? defaultValue);
}
");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_TypeParameterAsGenericArgument()
    {
        var typeParameter = new TypeParameter("T");
        var variable = new VariableDeclarationStatement("demo", new TypeReference(typeof(List<>)).MakeGeneric(typeParameter));

        AssertCsharp(variable, @"global::System.Collections.Generic.List<T> demo;
");
    }

    [Fact]
    public void CSharpCodeGenerator_TypeReference_GenericTypeDeclaration()
    {
        var type = new ClassDeclaration("MyClass");
        type.Parameters.Add(new TypeParameter("T"));
        _ = new NamespaceDeclaration("MyNamespace") { Types = { type } };

        var variable = new VariableDeclarationStatement("demo", new TypeReference(type));
        AssertCsharp(variable, @"global::MyNamespace.MyClass<T> demo;
");
    }

    private const string InjectedMarker = "InjectedCode";

    // The line terminators of C#: a single-line comment ends at any of them
    private static readonly string[] CSharpLineTerminators = ["\r", "\n", "\r\n", "\u0085", "\u2028", "\u2029"];

    private static readonly string[] CommentPlacements =
    [
        "CommentStatement",
        "StatementLineCommentBefore",
        "StatementLineCommentAfter",
        "StatementInlineCommentBefore",
        "ExpressionInlineCommentBefore",
        "ExpressionInlineCommentAfter",
        "ExpressionInlineCommentWithEnd",
        "MemberCommentBefore",
        "TypeCommentBefore",
        "NamespaceCommentAfter",
        "CompilationUnitCommentBefore",
        "XmlSummary",
        "XmlParam",
        "XmlTypeParam",
        "XmlReturns",
        "TypeXmlSummary",
    ];

    public static TheoryData<string, string> CommentInjectionData()
    {
        var data = new TheoryData<string, string>();
        foreach (var placement in CommentPlacements)
        {
            foreach (var lineTerminator in CSharpLineTerminators)
            {
                data.Add(placement, lineTerminator);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(CommentInjectionData))]
    public void CSharpCodeGenerator_CommentTextDoesNotEscapeComment(string placement, string lineTerminator)
    {
        var text = "Gets the item." + lineTerminator + InjectedMarker + "();";

        var unit = new CompilationUnit();
        var ns = unit.AddNamespace("Demo");
        var type = ns.AddType(new ClassDeclaration("Sample"));
        var method = type.AddMember(new MethodDeclaration("Get") { ReturnType = typeof(int) });
        method.AddArgument("value", typeof(int));
        method.Parameters.Add(new TypeParameter("T"));
        var expression = new LiteralExpression(1);
        var statement = new ReturnStatement(expression);
        var statements = new StatementCollection();

        switch (placement)
        {
            case "CommentStatement":
                statements.Add(new CommentStatement(text));
                break;
            case "StatementLineCommentBefore":
                statement.CommentsBefore.Add(text, CommentType.LineComment);
                break;
            case "StatementLineCommentAfter":
                statement.CommentsAfter.Add(text, CommentType.LineComment);
                break;
            case "StatementInlineCommentBefore":
                statement.CommentsBefore.Add(text, CommentType.InlineComment);
                break;
            case "ExpressionInlineCommentBefore":
                expression.CommentsBefore.Add(text);
                break;
            case "ExpressionInlineCommentAfter":
                expression.CommentsAfter.Add(text);
                break;
            case "ExpressionInlineCommentWithEnd":
                expression.CommentsBefore.Add("*/ " + text);
                break;
            case "MemberCommentBefore":
                method.CommentsBefore.Add(text);
                break;
            case "TypeCommentBefore":
                type.CommentsBefore.Add(text, CommentType.LineComment);
                break;
            case "NamespaceCommentAfter":
                ns.CommentsAfter.Add(text, CommentType.LineComment);
                break;
            case "CompilationUnitCommentBefore":
                unit.CommentsBefore.Add(text, CommentType.LineComment);
                break;
            case "XmlSummary":
                method.XmlComments.AddSummary(text);
                break;
            case "XmlParam":
                method.XmlComments.AddParam("value", text);
                break;
            case "XmlTypeParam":
                method.XmlComments.AddTypeParam("T", text);
                break;
            case "XmlReturns":
                method.XmlComments.AddReturn(text);
                break;
            case "TypeXmlSummary":
                type.XmlComments.AddSummary(text);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(placement), placement, message: null);
        }

        statements.Add(statement);
        method.Statements = statements;

        var code = unit.ToCsharpString();
        var tree = CSharpSyntaxTree.ParseText(code);
        var root = tree.GetRoot();
        Assert.DoesNotContain(root.DescendantTokens(), token => token.Text.Contains(InjectedMarker, StringComparison.Ordinal));
        Assert.Empty(tree.GetDiagnostics());
        Assert.Contains(InjectedMarker, code, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("abc")]
    [InlineData("\"")]
    [InlineData("\\")]
    [InlineData("\t\a\b\f\v\0")]
    [InlineData("\r")]
    [InlineData("\n")]
    [InlineData("\r\n")]
    [InlineData("\u0085")]
    [InlineData("\u2028")]
    [InlineData("\u2029")]
    [InlineData("a\u2028\"; InjectedCode(); //")]
    [InlineData("é€😀")]
    public void CSharpCodeGenerator_StringLiteral_RoundTrips(string value)
    {
        var code = new LiteralExpression(value).ToCsharpString();

        var expression = SyntaxFactory.ParseExpression(code);
        Assert.Empty(expression.GetDiagnostics());
        Assert.Equal(code.Length, expression.FullSpan.Length);
        var literal = Assert.IsType<LiteralExpressionSyntax>(expression);
        Assert.True(literal.Token.IsKind(SyntaxKind.StringLiteralToken));
        Assert.Equal(value, literal.Token.ValueText);
    }

    [Theory]
    [InlineData('a')]
    [InlineData('"')]
    [InlineData('\'')]
    [InlineData('\\')]
    [InlineData('\t')]
    [InlineData('\a')]
    [InlineData('\b')]
    [InlineData('\f')]
    [InlineData('\v')]
    [InlineData('\0')]
    [InlineData('\r')]
    [InlineData('\n')]
    [InlineData('\u0085')]
    [InlineData('\u2028')]
    [InlineData('\u2029')]
    [InlineData('é')]
    public void CSharpCodeGenerator_CharLiteral_RoundTrips(char value)
    {
        var code = new LiteralExpression(value).ToCsharpString();

        var expression = SyntaxFactory.ParseExpression(code);
        Assert.Empty(expression.GetDiagnostics());
        Assert.Equal(code.Length, expression.FullSpan.Length);
        var literal = Assert.IsType<LiteralExpressionSyntax>(expression);
        Assert.True(literal.Token.IsKind(SyntaxKind.CharacterLiteralToken));
        Assert.Equal(value, Assert.IsType<char>(literal.Token.Value));
    }
}
