using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.Templating.Fuzz;

/// <summary>
/// Loading a template never throws nor loops, whatever its text and its delimiters, and the blocks it returns are slices of
/// the text. The C# compiler binds the types written in the generated code to the types of the arguments. The indented writer
/// agrees with a model that indents the lines afterwards.
/// </summary>
public static class TemplatingFuzzTargets
{
    private const int MaxTypeDepth = 4;

    // A single character, overlapping delimiters, the same delimiter on both sides, and a delimiter that contains a block prefix
    private static readonly (string Start, string End)[] Delimiters = [("<%", "%>"), ("{{", "}}"), ("<#", "#>"), ("%", "%"), ("aa", "a"), ("aab", "zzy"), ("aba", "ba"), ("<%=", "%>"), ("", "%>"), ("<%", ""), ("", "")];

    private static readonly string[] TemplateTokens =
    [
        "<%", "%>", "<%=", "<%+", "<%@", "<%<%", "{{", "}}", "{{{{", "<#", "#>", "%", "a", "aab", "zzy", "aba", "@", "=", "+", "\"", "\n", "\r", "\r\n", " ", "\t",
        "<%@ using System %>", "<%@ inherits ", "<%@ implements ", "<%@ reference ", "<%@ include ", "__output__",
    ];

    private static readonly Type[] SimpleTypes =
    [
        typeof(int), typeof(string), typeof(object), typeof(DateTime), typeof(Environment.SpecialFolder), typeof(Template), typeof(TextSpan), typeof(Version),
    ];

    private static readonly Type[] GenericTypes =
    [
        typeof(List<>), typeof(Dictionary<,>), typeof(Dictionary<,>.KeyCollection), typeof(Dictionary<,>.KeyCollection.Enumerator), typeof(KeyValuePair<,>), typeof(ValueTuple<,>), typeof(Func<,,>),
        typeof(FuzzModel<>.Nested), typeof(FuzzModel<>.@class), typeof(FuzzModel<>.Inner<,>.Leaf), typeof(FuzzModel<>.Inner<,>.@event<>),
    ];

    private static readonly MetadataReference[] References =
    [
        .. new[]
        {
            typeof(object).Assembly.Location,
            System.Reflection.Assembly.Load("System.Runtime").Location,
            System.Reflection.Assembly.Load("System.Collections").Location,
            typeof(Template).Assembly.Location,
            typeof(TemplatingFuzzTargets).Assembly.Location,
        }.Distinct(StringComparer.Ordinal).Select(path => MetadataReference.CreateFromFile(path)),
    ];

    public static IReadOnlyList<FuzzTarget> All { get; } =
    [
        new("templating-load", Load) { Seeds = GetLoadSeeds, Dictionary = TemplateTokens },
        new("templating-argument-type", ArgumentType) { Seeds = GetArgumentTypeSeeds },
        new("templating-indented-writer", IndentedWriter) { Seeds = GetIndentedWriterSeeds },
    ];

    /// <summary>The input is the index of the delimiters, then the text of the template.</summary>
    private static void Load(ReadOnlySpan<byte> data)
    {
        var (startDelimiter, endDelimiter) = FuzzInput.Pick(Delimiters, FuzzInput.ReadByte(ref data));
        var text = FuzzInput.ReadText(data);

        using var template = new Template();
        using var readerTemplate = new Template();
        try
        {
            template.StartCodeBlockDelimiter = readerTemplate.StartCodeBlockDelimiter = startDelimiter;
            template.EndCodeBlockDelimiter = readerTemplate.EndCodeBlockDelimiter = endDelimiter;
        }
        catch (ArgumentException)
        {
            FuzzAssert.True(startDelimiter.Length is 0 || endDelimiter.Length is 0, "A valid delimiter is rejected");
            return;
        }

        FuzzAssert.True(startDelimiter.Length > 0 && endDelimiter.Length > 0, "An empty delimiter is accepted");

        template.Load(text);
        using (var reader = new StringReader(text))
        {
            readerTemplate.Load(reader);
        }

        FuzzAssert.Equal(Describe(template), Describe(readerTemplate), "Load(TextReader) and Load(string) disagree");

        var previousEnd = 0;
        foreach (var block in template.Blocks)
        {
            var start = block.Span.Start;
            var end = block.Span.End;
            FuzzAssert.True(previousEnd <= start.Index && start.Index <= end.Index && end.Index <= text.Length, "The block is out of order or out of the text");
            FuzzAssert.Equal(GetPosition(text, start.Index), start, "Invalid start position");
            FuzzAssert.Equal(GetPosition(text, end.Index), end, "Invalid end position");

            var source = text[start.Index..end.Index];
            if (block is TextBlock)
            {
                // The text of an unterminated block is kept as is
                var unescaped = source.Replace(startDelimiter + startDelimiter, startDelimiter, StringComparison.Ordinal);
                FuzzAssert.True(block.Text == source || block.Text == unescaped, "The text block is not the text of its span");
            }
            else
            {
                FuzzAssert.Equal(source, block.Text, "The code block is not the text of its span");
            }

            previousEnd = end.Index;
        }

        if (!text.Contains(startDelimiter, StringComparison.Ordinal))
        {
            FuzzAssert.Equal(text, string.Concat(template.Blocks.Select(block => block.Text)), "A text without delimiters is not kept");
        }
    }

    private static string Describe(Template template)
        => string.Join('\n', template.Blocks.Select(block => string.Create(CultureInfo.InvariantCulture, $"{block.GetType().Name} {block.Index} {block.Span.Start.Index}-{block.Span.End.Index} {FuzzText.Escape(block.Text)}")));

    private static TextPosition GetPosition(string text, int index)
    {
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < index; i++)
        {
            if (text[i] is '\r' or '\n')
            {
                if (text[i] is '\r' || i is 0 || text[i - 1] is not '\r')
                {
                    line++;
                }

                lineStart = i + 1;
            }
        }

        return new TextPosition(line, index - lineStart + 1, index);
    }

    /// <summary>The input describes the type of the output, then the type of an argument.</summary>
    private static void ArgumentType(ReadOnlySpan<byte> data)
    {
        var outputType = ReadType(ref data, depth: 0);
        var argumentType = ReadType(ref data, depth: 0);
        if (outputType is null || argumentType is null)
            return;

        using var template = new SourceTemplate { OutputType = outputType };
        template.Arguments.Add(new TemplateArgument("Value", argumentType));
        template.Build(CancellationToken.None);

        var tree = CSharpSyntaxTree.ParseText(template.SourceCode!);
        var error = tree.GetDiagnostics().FirstOrDefault();
        if (error is not null)
            FuzzAssert.Fail($"The generated code is not valid: {error}{Environment.NewLine}{template.SourceCode}");

        var compilation = CSharpCompilation.Create("Fuzz", [tree], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var method = compilation.GetSemanticModel(tree).GetDeclaredSymbol(tree.GetRoot().DescendantNodes().OfType<MethodDeclarationSyntax>().Single())!;
        FuzzAssert.Equal(Describe(outputType), Describe(method.Parameters[0].Type), "The compiler binds the type of the output to another type");
        FuzzAssert.Equal(Describe(argumentType), Describe(method.Parameters[1].Type), "The compiler binds the type of the argument to another type");
    }

    private static Type? ReadType(ref ReadOnlySpan<byte> data, int depth)
    {
        var kind = FuzzInput.ReadByte(ref data);
        if (depth >= MaxTypeDepth)
            return FuzzInput.Pick(SimpleTypes, kind);

        switch (kind % 4)
        {
            case 0:
                return FuzzInput.Pick(SimpleTypes, FuzzInput.ReadByte(ref data));

            case 1:
                var rank = (FuzzInput.ReadByte(ref data) % 3) + 1;
                var elementType = ReadType(ref data, depth + 1);
                return rank is 1 ? elementType?.MakeArrayType() : elementType?.MakeArrayType(rank);

            case 2:
                var valueType = ReadType(ref data, depth + 1);
                return valueType is { IsValueType: true } && Nullable.GetUnderlyingType(valueType) is null ? typeof(Nullable<>).MakeGenericType(valueType) : valueType;

            default:
                var definition = FuzzInput.Pick(GenericTypes, FuzzInput.ReadByte(ref data));
                var arguments = new Type[definition.GetGenericArguments().Length];
                for (var i = 0; i < arguments.Length; i++)
                {
                    if (ReadType(ref data, depth + 1) is not { } argument)
                        return null;

                    arguments[i] = argument;
                }

                return definition.MakeGenericType(arguments);
        }
    }

    private static string Describe(Type type)
    {
        if (type.IsArray)
            return string.Create(CultureInfo.InvariantCulture, $"array{type.GetArrayRank()}({Describe(type.GetElementType()!)})");

        var name = type.Name;
        for (var declaringType = type.DeclaringType; declaringType is not null; declaringType = declaringType.DeclaringType)
        {
            name = declaringType.Name + "+" + name;
        }

        return $"{type.Namespace}.{name}({string.Join(", ", type.GetGenericArguments().Select(Describe))})";
    }

    private static string Describe(ITypeSymbol type)
    {
        if (type is IArrayTypeSymbol array)
            return string.Create(CultureInfo.InvariantCulture, $"array{array.Rank}({Describe(array.ElementType)})");

        if (type is not INamedTypeSymbol { TypeKind: not TypeKind.Error } named)
            return $"error({type})";

        var name = "";
        var arguments = new List<ITypeSymbol>();
        for (var current = named; current is not null; current = current.ContainingType)
        {
            name = name.Length is 0 ? current.MetadataName : current.MetadataName + "+" + name;
            arguments.InsertRange(0, current.TypeArguments);
        }

        return $"{type.ContainingNamespace}.{name}({string.Join(", ", arguments.Select(Describe))})";
    }

    /// <summary>Each byte is an operation: write a text, end a line, write a line without indentation, or change the indentation.</summary>
    private static void IndentedWriter(ReadOnlySpan<byte> data)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output, "\t") { Indent = 0 };
        var expected = new StringBuilder();
        var indent = 0;
        foreach (var value in data)
        {
            switch (value % 6)
            {
                case 0:
                    AppendIndent();
                    expected.Append('a');
                    writer.Write("a");
                    break;

                case 1:
                    AppendIndent();
                    expected.Append("b\n");
                    writer.WriteLine("b");
                    break;

                case 2:
                    expected.Append("c\n");
                    writer.WriteLineNoTabs("c");
                    break;

                case 3:
                    AppendIndent();
                    expected.Append('\n');
                    writer.WriteLine();
                    break;

                case 4:
                    indent = Math.Min(indent + 1, 8);
                    writer.Indent = indent;
                    break;

                default:
                    indent = Math.Max(indent - 1, 0);
                    writer.Indent--;
                    break;
            }
        }

        FuzzAssert.Equal(expected.ToString(), output.ToString(), "The indented writer and the model disagree");

        // The first line is not indented
        void AppendIndent()
        {
            if (expected.Length > 0 && expected[^1] is '\n')
            {
                expected.Append('\t', indent);
            }
        }
    }

    private static IEnumerable<FuzzSeed> GetLoadSeeds()
    {
        var tests = CSharpSyntaxTree.ParseText(FuzzResources.ReadText(typeof(TemplatingFuzzTargets).Assembly, "TemplateTest.cs"));
        var texts = tests.GetRoot().DescendantTokens().Where(token => token.IsKind(SyntaxKind.StringLiteralToken)).Select(token => token.ValueText).Distinct(StringComparer.Ordinal);
        var index = 0;
        foreach (var text in texts)
        {
            for (var delimiters = 0; delimiters < Delimiters.Length; delimiters++)
            {
                if (delimiters is 0 || text.Contains(Delimiters[delimiters].Start, StringComparison.Ordinal))
                    yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index}-{delimiters}"), [(byte)delimiters], text);
            }

            index++;
        }
    }

    private static IEnumerable<FuzzSeed> GetArgumentTypeSeeds()
    {
        for (byte i = 0; i < SimpleTypes.Length; i++)
        {
            yield return new FuzzSeed(string.Create(CultureInfo.InvariantCulture, $"simple-{i}"), (byte[])[0, i, 2, 0, i]);
        }

        for (byte i = 0; i < GenericTypes.Length; i++)
        {
            yield return new FuzzSeed(string.Create(CultureInfo.InvariantCulture, $"generic-{i}"), (byte[])[0, 5, 3, i, 0, 1, 3, 0, 0, 2, 0, 4, 1, 1, 0, 0]);
            yield return new FuzzSeed(string.Create(CultureInfo.InvariantCulture, $"generic-output-{i}"), (byte[])[3, i, 1, 0, 1, 1, 0, 1]);
        }

        yield return new FuzzSeed("jagged-arrays", (byte[])[1, 0, 1, 1, 0, 0, 1, 1, 1, 2, 1, 0, 0, 1]);
    }

    private static IEnumerable<FuzzSeed> GetIndentedWriterSeeds()
    {
        yield return new FuzzSeed("write-line-no-tabs", (byte[])[4, 0, 2, 1]);
        yield return new FuzzSeed("all", (byte[])[0, 1, 4, 0, 3, 4, 2, 0, 1, 5, 2, 2, 1, 5, 5, 0]);
    }
}
