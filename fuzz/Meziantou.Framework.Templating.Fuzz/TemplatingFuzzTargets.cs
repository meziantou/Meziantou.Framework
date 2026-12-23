using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Meziantou.Framework.Templating.Fuzz;

/// <summary>
/// Loading a template never throws nor loops, whatever its text and its delimiters, and the blocks it returns are slices of
/// the text. The C# compiler binds the types written in the generated code to the types of the arguments. The indented writer
/// agrees with a model that indents the lines afterwards. A template made of texts and constants renders them, without the
/// lines that hold only blocks that write nothing. The names cannot add code. The code that writes a value is on the line where
/// its expression ends, unless the expression hides the rest of its line.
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

    private static readonly string[] NameTokens = ["@", "class", "__output__", "\"", "\\", "\n", "\r", "\u0085", "\u2028", "\u2029", "\u200D", "#line", "//", "/*", ")", "{", "}"];

    private const byte LongTextIndex = 8;
    private const byte FirstValueIndex = 9;

    private static readonly string LongText = new('x', 65_530);

    // The kind of the piece, its text in the template, and what it writes
    private static readonly (PieceKind Kind, string Source, string Output)[] RenderPieces =
    [
        (PieceKind.Text, "a", "a"),
        (PieceKind.Text, " ", " "),
        (PieceKind.Text, "\n", "\n"),
        (PieceKind.Text, "\r", "\r"),
        (PieceKind.Text, "\t", "\t"),
        (PieceKind.Text, "\"\\{0}", "\"\\{0}"),
        (PieceKind.Text, "\u2028", "\u2028"),
        (PieceKind.Text, "<%<%", "<%"),
        (PieceKind.Text, LongText, LongText),
        (PieceKind.Value, "<%= 1 %>", "1"),
        (PieceKind.Value, "<%=\"\\\"//\"%>", "\"//"),
        (PieceKind.Value, "<%= 2 // comment %>", "2"),
        (PieceKind.Value, "<%=\n3\n%>", "3"),
        (PieceKind.Silent, "<%%>", ""),
        (PieceKind.Silent, "<% /* a */ %>", ""),
        (PieceKind.Silent, "<%\n// a\n%>", ""),
        (PieceKind.Silent, "<%@ using System; %>", ""),
        (PieceKind.Silent, "<%+ %>", ""),
    ];

    private static readonly string[] ExpressionPieces =
    [
        "1", " + 1", " ", "\n", "\r\n", "\u2028", "(", ")", "/", "*", "\"", "'/'", "\"//\"", "@\"//\"", "\"\"\"//\"\"\"", "$\"{1 /* // */}//\"", "/* // */", "//", "// a", "/// a", "/** // */", "\n#pragma warning disable CS0168 // a", "#",
    ];

    private static readonly Regex LineEndRegex = new("^[ \\t]*(\\r\\n|\\r|\\n|\\z)", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, Timeout.InfiniteTimeSpan);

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

    /// <summary>The input is the index of the delimiters, then the text of the template.</summary>
    [FuzzTarget("templating-load")]
    [FuzzSeedSource(nameof(GetLoadSeeds))]
    [FuzzDictionary(nameof(TemplateTokens))]
    internal static void Load(byte delimitersIndex, string text)
    {
        var (startDelimiter, endDelimiter) = FuzzReader.Pick(Delimiters, delimitersIndex);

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
    [FuzzTarget("templating-argument-type")]
    [FuzzSeedSource(nameof(GetArgumentTypeSeeds))]
    internal static void ArgumentType(ReadOnlySpan<byte> data)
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

    /// <summary>Each byte is a piece of the template. The template is compiled and run, and compared with a model that reads its output.</summary>
    [FuzzTarget("templating-render", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetRenderSeeds))]
    internal static void Render(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder();
        var expected = new StringBuilder();
        var removeLineBreak = false;
        var pendingText = new StringBuilder();
        var hasLongText = false;
        foreach (var value in data)
        {
            var (kind, source, output) = FuzzReader.Pick(RenderPieces, value);
            if (ReferenceEquals(source, LongText))
            {
                // One is enough to go past the last column of a #line directive, and several ones use a lot of memory
                if (hasLongText)
                    continue;

                hasLongText = true;
            }

            text.Append(source);
            if (kind is PieceKind.Text)
            {
                pendingText.Append(output);
                continue;
            }

            FlushText();
            expected.Append(output);

            // A value holds no line break and is never blank, so the end of the output tells whether the line has content
            removeLineBreak = kind is PieceKind.Silent && expected.ToString()[(expected.ToString().LastIndexOfAny(['\r', '\n']) + 1)..].All(char.IsWhiteSpace);
        }

        FlushText(isEndOfTemplate: true);

        using var template = new Template { OutputType = typeof(Output) };
        template.Load(text.ToString());
        FuzzAssert.Equal(expected.ToString(), template.Run(), $"The template '{FuzzText.Escape(text.Length > 1000 ? text.ToString(0, 1000) : text.ToString())}' and the model disagree");

        void FlushText(bool isEndOfTemplate = false)
        {
            var content = pendingText.ToString();
            pendingText.Clear();
            if (removeLineBreak && LineEndRegex.Match(content) is { Success: true } match && (isEndOfTemplate || match.Length < content.Length || content is [.., '\r' or '\n']))
            {
                content = content[match.Length..];
            }

            expected.Append(content);
        }
    }

    /// <summary>The input is the name of an argument, a line break, then the name of the file. Either the name is rejected, or the generated code only has the expected method.</summary>
    [FuzzTarget("templating-names", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    internal static void Names(string text)
    {
        var separatorIndex = text.IndexOf('\n', StringComparison.Ordinal);
        var name = separatorIndex < 0 ? text : text[..separatorIndex];
        var fileName = separatorIndex < 0 ? "" : text[(separatorIndex + 1)..];

        using var template = new SourceTemplate { OutputType = typeof(Output), SourceFileName = fileName };
        try
        {
            template.Arguments.Add(new TemplateArgument(name, typeof(int)));
        }
        catch (ArgumentException)
        {
            FuzzAssert.False(SyntaxFacts.IsValidIdentifier(name), "A valid name is rejected");
            return;
        }

        template.Load("a\n<%= 42 %>");
        try
        {
            template.Build(CancellationToken.None);
        }
        catch (TemplateException)
        {
            FuzzAssert.True(name.Contains("__output__", StringComparison.Ordinal) || name.Any(c => c > 127), "A name that is not the one of the output is rejected");
            return;
        }

        var tree = CSharpSyntaxTree.ParseText(template.SourceCode!);
        if (tree.GetDiagnostics().FirstOrDefault() is { } error)
            FuzzAssert.Fail($"The generated code is not valid: {error}{Environment.NewLine}{template.SourceCode}");

        var root = tree.GetCompilationUnitRoot();
        var method = root.Members.Single() is ClassDeclarationSyntax { Members: [MethodDeclarationSyntax singleMethod] } ? singleMethod : null;
        FuzzAssert.True(method is { Identifier.ValueText: "Run", ParameterList.Parameters.Count: 2, Body.Statements.Count: 2 }, $"The name adds code: {template.SourceCode}");

        // The name of the file is the one of the template, except for the characters that a #line directive cannot hold
        var number = root.DescendantTokens().Single(token => token.IsKind(SyntaxKind.NumericLiteralToken));
        var position = tree.GetMappedLineSpan(number.Span);
        FuzzAssert.Equal(new LinePosition(1, 4), position.StartLinePosition, "Invalid position");
        FuzzAssert.Equal(fileName.Length, position.Path.Length, "Invalid length of the file name");
        for (var i = 0; i < fileName.Length; i++)
        {
            FuzzAssert.True(position.Path[i] == fileName[i] || (position.Path[i] is '\uFFFD' && fileName[i] is '"' or '\r' or '\n' or '\u0085' or '\u2028' or '\u2029'), $"The file name is changed: {position.Path}");
        }
    }

    /// <summary>Each byte is a piece of an expression. The parser tells whether the end of the call can follow the expression on the same line.</summary>
    [FuzzTarget("templating-expression-end", MaxLength = 32)]
    [FuzzSeedSource(nameof(GetExpressionEndSeeds))]
    internal static void ExpressionEnd(ReadOnlySpan<byte> data)
    {
        var expression = "";
        foreach (var value in data)
        {
            expression += FuzzReader.Pick(ExpressionPieces, value);
        }

        using var template = new SourceTemplate { OutputType = typeof(Output) };
        template.Load("<%=" + expression + "%>");
        template.Build(CancellationToken.None);

        var sameLine = expression + ");";
        var nextLine = expression + Environment.NewLine + ");";
        if (IsValidCall(sameLine))
        {
            FuzzAssert.True(template.SourceCode!.Contains(sameLine, StringComparison.Ordinal), $"The line break is useless: {template.SourceCode}");
        }
        else if (IsValidCall(nextLine))
        {
            FuzzAssert.True(template.SourceCode!.Contains(nextLine, StringComparison.Ordinal), $"The line break is missing: {template.SourceCode}");
        }

        static bool IsValidCall(string text)
            => !CSharpSyntaxTree.ParseText("Write(" + text).GetDiagnostics().Any(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error);
    }

    private static Type? ReadType(ref ReadOnlySpan<byte> data, int depth)
    {
        var kind = FuzzReader.ReadByte(ref data);
        if (depth >= MaxTypeDepth)
            return FuzzReader.Pick(SimpleTypes, kind);

        switch (kind % 4)
        {
            case 0:
                return FuzzReader.Pick(SimpleTypes, FuzzReader.ReadByte(ref data));

            case 1:
                var rank = (FuzzReader.ReadByte(ref data) % 3) + 1;
                var elementType = ReadType(ref data, depth + 1);
                return rank is 1 ? elementType?.MakeArrayType() : elementType?.MakeArrayType(rank);

            case 2:
                var valueType = ReadType(ref data, depth + 1);
                return valueType is { IsValueType: true } && Nullable.GetUnderlyingType(valueType) is null ? typeof(Nullable<>).MakeGenericType(valueType) : valueType;

            default:
                var definition = FuzzReader.Pick(GenericTypes, FuzzReader.ReadByte(ref data));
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
    [FuzzTarget("templating-indented-writer")]
    [FuzzSeedSource(nameof(GetIndentedWriterSeeds))]
    internal static void IndentedWriter(ReadOnlySpan<byte> data)
    {
        using var output = new StringWriter(CultureInfo.InvariantCulture) { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output, "\t") { Indent = 0 };
        var expected = new StringBuilder();
        var indent = 0;
        foreach (var value in data)
        {
            switch (value % 8)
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

                case 5:
                    indent = Math.Max(indent - 1, 0);
                    writer.Indent--;
                    break;

                case 6:
                    AppendIndent();
                    expected.Append('\n');
                    writer.WriteLineAsync().GetAwaiter().GetResult();
                    break;

                default:
                    AppendIndent();
                    expected.Append("d\n");
                    writer.WriteLineAsync(new StringBuilder("d")).GetAwaiter().GetResult();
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

    private static IEnumerable<(string Name, byte[] Data)> GetLoadSeeds()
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

    private static IEnumerable<(string Name, byte[] Data)> GetArgumentTypeSeeds()
    {
        for (byte i = 0; i < SimpleTypes.Length; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"simple-{i}"), [0, i, 2, 0, i]);
        }

        for (byte i = 0; i < GenericTypes.Length; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"generic-{i}"), [0, 5, 3, i, 0, 1, 3, 0, 0, 2, 0, 4, 1, 1, 0, 0]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"generic-output-{i}"), [3, i, 1, 0, 1, 1, 0, 1]);
        }

        yield return ("jagged-arrays", [1, 0, 1, 1, 0, 0, 1, 1, 1, 2, 1, 0, 0, 1]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRenderSeeds()
    {
        for (byte i = 0; i < RenderPieces.Length; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"piece-{i}"), [i]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"line-{i}"), [0, 2, i, 2, 0]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"after-value-{i}"), [FirstValueIndex, i, 2, 0]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"after-long-line-{i}"), [LongTextIndex, i, FirstValueIndex, 2, i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetExpressionEndSeeds()
    {
        for (byte i = 0; i < ExpressionPieces.Length; i++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"piece-{i}"), [i]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"after-value-{i}"), [0, i]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"before-line-break-{i}"), [0, i, 3]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"before-value-{i}"), [i, 3, 0]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        string[] names = ["Name", "class", "@class", "@@a", "a-b", "", "__output__", "va\u200Dlue", "Name = null) { } public static void Other(int a"];
        string[] fileNames = ["", "a.txt", "C:\\temp\\a.txt", "a\"b.txt", "a\r\nb\u0085\u2028\u2029", "\"\nclass A { }"];
        for (var i = 0; i < names.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"name-{i}"), [], names[i] + "\na.txt");
        }

        for (var i = 0; i < fileNames.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"file-{i}"), [], "Name\n" + fileNames[i]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIndentedWriterSeeds()
    {
        yield return ("write-line-no-tabs", [4, 0, 2, 1]);
        yield return ("all", [0, 1, 4, 0, 3, 4, 2, 0, 1, 5, 2, 2, 1, 5, 5, 0]);
        yield return ("async", [4, 1, 7, 0, 6, 0, 7, 6, 1]);
    }

    private enum PieceKind
    {
        Text,
        Value,
        Silent,
    }
}
