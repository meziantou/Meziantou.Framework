using System.Buffers.Binary;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Meziantou.Framework.CodeDom.Fuzz;

/// <summary>
/// The text of a comment never escapes the comment: whatever the kind and the place of the comment (comment statement,
/// line or inline comment before or after a code object, XML documentation), Roslyn reads the same tokens in the generated
/// code as in the code generated without the comment, and no error. A string literal, and a character literal of each
/// character, is read back by Roslyn as one literal token whose value is the original value, after the code is encoded in
/// UTF-8, and a number as a number of the same type. The output of the indented writer does not depend on the overloads. A tree of statements and expressions, a type and a name are read back by Roslyn as the same tree, type and name.
/// </summary>
public static partial class CodeDomFuzzTargets
{
    private const int MaxCharLiterals = 64;

    private static readonly string NextLine = new((char)0x0085, 1);
    private static readonly string LineSeparator = new((char)0x2028, 1);
    private static readonly string ParagraphSeparator = new((char)0x2029, 1);

    private static readonly string[] LineTerminators = ["\r", "\n", "\r\n", NextLine, LineSeparator, ParagraphSeparator];

    private static readonly string[] WriterTexts = ["a", "\n", "b", "\r\n", "\r", " ", "\t", "{", "}"];

    private static readonly Placement[] Placements = Enum.GetValues<Placement>();

    private static readonly string[] Tokens =
    [
        "\r", "\n", "\r\n", NextLine, LineSeparator, ParagraphSeparator, "\t", "\f", "\v", "\0", " ",
        "//", "///", "/*", "*/", "*", "/", "\"", "'", "\\", "\\u2028", "@\"", "$\"", "\"\"\"", "#", "#if X", "#endif", "#region", "#nullable enable",
        "<summary>", "</summary>", "<", ">", "&", "&amp;", "<![CDATA[", "]]>", "<!--", "-->",
        "{", "}", "(", ")", ";", "System.Diagnostics.Process.Start(\"calc\");", "return 0;", "class C { }",
    ];

    private enum Placement
    {
        CommentStatement,
        StatementLineCommentBefore,
        StatementLineCommentAfter,
        StatementInlineCommentBefore,
        StatementInlineCommentAfter,
        ExpressionInlineCommentBefore,
        ExpressionInlineCommentAfter,
        ExpressionLineCommentBefore,
        ExpressionLineCommentAfter,
        MemberLineCommentBefore,
        MemberInlineCommentBefore,
        TypeLineCommentBefore,
        TypeLineCommentAfter,
        NamespaceLineCommentAfter,
        CompilationUnitLineCommentBefore,
        UsingDirectiveInlineCommentAfter,
        XmlSummary,
        XmlParam,
        XmlTypeParam,
        XmlReturns,
        TypeXmlSummary,
    }

    /// <summary>The input is a placement byte, then the text of the comment.</summary>
    [FuzzTarget("codedom-comment")]
    [FuzzSeedSource(nameof(GetCommentSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Comment(byte placementIndex, string text)
    {
        var placement = FuzzReader.Pick(Placements, placementIndex);

        string code;
        try
        {
            code = CreateCompilationUnit(placement, text).ToCsharpString();
        }
        catch (ArgumentException) when (IsXmlPlacement(placement))
        {
            // XElement.ToString() rejects the characters that XML does not allow
            return;
        }

        var expectedCode = CreateCompilationUnit(placement, text: null).ToCsharpString();
        var expectedTokens = GetTokens(expectedCode, out _);
        var tokens = GetTokens(code, out var tree);

        var errors = tree.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error).ToList();
        FuzzAssert.True(errors.Count is 0, $"The comment {FuzzAssert.Format(text)} at {placement} gives errors: {string.Join("; ", errors)}\n{code}");
        FuzzAssert.True(tokens.SequenceEqual(expectedTokens), $"The comment {FuzzAssert.Format(text)} at {placement} changes the tokens of the code:\n{code}");
    }

    /// <summary>The input is the value of a string literal; its first characters are also written as character literals.</summary>
    [FuzzTarget("codedom-literal")]
    [FuzzSeedSource(nameof(GetLiteralSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Literal(string value)
    {
        var code = new LiteralExpression(value).ToCsharpString();
        var token = ParseLiteral(code, SyntaxKind.StringLiteralToken);
        FuzzAssert.Equal(value, token.ValueText, $"The string literal {code} does not read back as its value");

        foreach (var c in value.AsSpan(0, Math.Min(value.Length, MaxCharLiterals)))
        {
            code = new LiteralExpression(c).ToCsharpString();
            token = ParseLiteral(code, SyntaxKind.CharacterLiteralToken);
            FuzzAssert.True(token.Value is char actual && actual == c, $"The character literal {code} does not read back as {FuzzAssert.Format(c.ToString())}");
        }
    }

    /// <summary>The input is a type byte, then the bytes of a number. The literal is read back by Roslyn as a number of the same type and with the same bits.</summary>
    [FuzzTarget("codedom-number")]
    [FuzzSeedSource(nameof(GetNumberSeeds))]
    internal static void Number(ReadOnlySpan<byte> data)
    {
        var type = FuzzReader.ReadByte(ref data) % 11;
        Span<byte> buffer = stackalloc byte[16];
        buffer.Clear();
        data[..Math.Min(data.Length, buffer.Length)].CopyTo(buffer);
        object value = type switch
        {
            0 => (sbyte)buffer[0],
            1 => buffer[0],
            2 => BinaryPrimitives.ReadInt16LittleEndian(buffer),
            3 => BinaryPrimitives.ReadUInt16LittleEndian(buffer),
            4 => BinaryPrimitives.ReadInt32LittleEndian(buffer),
            5 => BinaryPrimitives.ReadUInt32LittleEndian(buffer),
            6 => BinaryPrimitives.ReadInt64LittleEndian(buffer),
            7 => BinaryPrimitives.ReadUInt64LittleEndian(buffer),
            8 => BinaryPrimitives.ReadSingleLittleEndian(buffer),
            9 => BinaryPrimitives.ReadDoubleLittleEndian(buffer),
            _ => new decimal(
                BinaryPrimitives.ReadInt32LittleEndian(buffer),
                BinaryPrimitives.ReadInt32LittleEndian(buffer[4..]),
                BinaryPrimitives.ReadInt32LittleEndian(buffer[8..]),
                isNegative: (buffer[12] & 0x80) != 0,
                scale: (byte)((buffer[12] & 0x7F) % 29)),
        };

        // These values are written as the constants of their type
        if (value is float single && !float.IsFinite(single) || value is double number && !double.IsFinite(number))
            return;

        // .NET 10 writes 2 powers of 2, such as 2.9802322387695312E-08, with one digit less than they need. .NET 11 does not.
        if (value is double power && double.Parse(power.ToString("R", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) != power)
            return;

        var code = new LiteralExpression(value).ToCsharpString();
        var expression = SyntaxFactory.ParseExpression(code);
        var errors = expression.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error).ToList();
        FuzzAssert.True(errors.Count is 0, $"The literal {code} gives errors: {string.Join("; ", errors)}");
        FuzzAssert.Equal(code.Length, expression.FullSpan.Length, $"The literal {code} is not read as one expression");

        var actual = Evaluate(expression);
        FuzzAssert.Equal(value.GetType(), actual.GetType(), $"The literal {code} has another type");
        FuzzAssert.Equal(GetBits(value), GetBits(actual), $"The literal {code} has another value");

        static object Evaluate(ExpressionSyntax expression)
        {
            switch (expression)
            {
                case LiteralExpressionSyntax literal:
                    return literal.Token.Value!;

                case CastExpressionSyntax { Type: PredefinedTypeSyntax type } cast:
                    var number = (int)Evaluate(cast.Expression);
                    return type.Keyword.Kind() switch
                    {
                        SyntaxKind.SByteKeyword => checked((sbyte)number),
                        SyntaxKind.ByteKeyword => checked((byte)number),
                        SyntaxKind.ShortKeyword => checked((short)number),
                        SyntaxKind.UShortKeyword => checked((ushort)number),
                        _ => throw new FuzzAssertionException($"The type of the cast {expression} is not expected"),
                    };

                case PrefixUnaryExpressionSyntax { RawKind: (int)SyntaxKind.UnaryMinusExpression } minus:
                    return Evaluate(minus.Operand) switch
                    {
                        int operand => -operand,

                        // -2147483648 is an int and -9223372036854775808L is a long, although their digits are not
                        uint and 1u + int.MaxValue => int.MinValue,
                        long operand => -operand,
                        ulong and 1ul + long.MaxValue => long.MinValue,
                        float operand => -operand,
                        double operand => -operand,
                        decimal operand => -operand,
                        var operand => throw new FuzzAssertionException($"The operand {operand} of {expression} is not expected"),
                    };

                default:
                    throw new FuzzAssertionException($"The expression {expression} is not a number");
            }
        }

        static string GetBits(object value)
        {
            return value switch
            {
                float number => BitConverter.SingleToInt32Bits(number).ToString("X8", CultureInfo.InvariantCulture),
                double number => BitConverter.DoubleToInt64Bits(number).ToString("X16", CultureInfo.InvariantCulture),
                decimal number => string.Join(' ', decimal.GetBits(number).Select(part => part.ToString("X8", CultureInfo.InvariantCulture))),
                _ => ((IFormattable)value).ToString(format: null, CultureInfo.InvariantCulture),
            };
        }
    }

    /// <summary>
    /// The input is the new line and the indentation of the writer, then a list of texts: a kind byte, a length byte and the characters.
    /// The output does not depend on the overloads that write the texts, and has only these texts when there is no indentation.
    /// </summary>
    [FuzzTarget("codedom-indented-writer")]
    [FuzzSeedSource(nameof(GetIndentedWriterSeeds))]
    internal static void IndentedWriter(ReadOnlySpan<byte> data)
    {
        var option = FuzzReader.ReadByte(ref data);
        var newLine = option % 2 == 0 ? "\n" : "\r\n";
        var indent = option / 2 % 3;
        var texts = new List<(byte Kind, string Text)>();
        while (!data.IsEmpty)
        {
            var kind = FuzzReader.ReadByte(ref data);
            var length = Math.Min(FuzzReader.ReadByte(ref data) % 8, data.Length);
            var text = string.Concat(data[..length].ToArray().Select(value => FuzzReader.Pick(WriterTexts, value)));
            data = data[length..];
            texts.Add((kind, text));
        }

        var expected = Write(indent, WriteString);
        var actual = Write(indent, WriteOverload);
        FuzzAssert.Equal(expected, actual, $"The output depends on the overloads that write {FuzzAssert.Format(string.Join('|', texts))}");

        var content = string.Concat(texts.Select(text => text.Text + (IsLine(text.Kind) ? newLine : "")));
        FuzzAssert.Equal(content, Write(indent: 0, WriteOverload), "The writer changes the texts");

        string Write(int indent, Action<IndentedTextWriter, byte, string> write)
        {
            using var output = new StringWriter { NewLine = newLine };
            using var writer = new IndentedTextWriter(output, "\t") { Indent = indent };
            foreach (var (kind, text) in texts)
            {
                write(writer, kind, text);
            }

            return output.ToString();
        }

        static bool IsLine(byte kind) => kind % 20 is >= 11;

        static void WriteString(IndentedTextWriter writer, byte kind, string text)
        {
            if (kind % 20 == 19)
            {
                writer.WriteLineNoTabs(text);
            }
            else if (IsLine(kind))
            {
                writer.WriteLine(text);
            }
            else
            {
                writer.Write(text);
            }
        }

        static void WriteOverload(IndentedTextWriter writer, byte kind, string text)
        {
            switch (kind % 20)
            {
                case 1:
                    writer.Write(text.ToCharArray());
                    break;
                case 2:
                    writer.Write(("\n" + text + "\n").ToCharArray(), 1, text.Length);
                    break;
                case 3:
                    writer.Write(text.AsSpan());
                    break;
                case 4:
                    writer.Write(CreateBuilder(text));
                    break;
                case 5:
                    writer.Write((object)text);
                    break;
                case 6:
                    writer.Write("{0}", text);
                    break;
                case 7:
                    writer.Write("{0}{1}", "", text);
                    break;
                case 8:
                    writer.Write("{0}{1}{2}{3}", "", text, "", "");
                    break;
                case 9 when text.Length == 1:
                    writer.Write(text[0]);
                    break;
                case 10 when text != Environment.NewLine:
                    // WriteAsync reads the line terminator of the base class as the end of a line, and writes the new line of the writer
                    writer.WriteAsync(text.AsMemory()).GetAwaiter().GetResult();
                    break;
                case 12:
                    writer.WriteLine(text.ToCharArray());
                    break;
                case 13:
                    writer.WriteLine(("\n" + text + "\n").ToCharArray(), 1, text.Length);
                    break;
                case 14:
                    writer.WriteLine(text.AsSpan());
                    break;
                case 15:
                    writer.WriteLine(CreateBuilder(text));
                    break;
                case 16:
                    writer.WriteLine((object)text);
                    break;
                case 17:
                    writer.WriteLine("{0}", text);
                    break;
                case 18 when text.Length == 1:
                    writer.WriteLine(text[0]);
                    break;
                default:
                    WriteString(writer, kind, text);
                    break;
            }
        }

        // The builder has several chunks
        static StringBuilder CreateBuilder(string text)
        {
            var builder = new StringBuilder(capacity: 1);
            foreach (var c in text)
            {
                builder.Append(c);
            }

            return builder;
        }
    }

    private static SyntaxToken ParseLiteral(string code, SyntaxKind kind)
    {
        // The generated code is saved to a file: UTF-8 replaces a surrogate that is not in a pair
        code = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(code));
        var expression = SyntaxFactory.ParseExpression(code);
        var errors = expression.GetDiagnostics().Where(diagnostic => diagnostic.Severity is DiagnosticSeverity.Error).ToList();
        FuzzAssert.True(errors.Count is 0, $"The literal {FuzzAssert.Format(code)} gives errors: {string.Join("; ", errors)}");
        FuzzAssert.Equal(code.Length, expression.FullSpan.Length, $"The literal {FuzzAssert.Format(code)} is not read as one expression");
        FuzzAssert.True(expression is LiteralExpressionSyntax literal && literal.Token.IsKind(kind), $"The literal {FuzzAssert.Format(code)} is not read as a {kind}");
        return ((LiteralExpressionSyntax)expression).Token;
    }

    private static List<(SyntaxKind Kind, string Text)> GetTokens(string code, out SyntaxTree tree)
    {
        tree = CSharpSyntaxTree.ParseText(code);
        return tree.GetRoot().DescendantTokens().Select(token => (token.Kind(), token.Text)).ToList();
    }

    private static bool IsXmlPlacement(Placement placement) => placement is Placement.XmlSummary or Placement.XmlParam or Placement.XmlTypeParam or Placement.XmlReturns or Placement.TypeXmlSummary;

    /// <summary>Creates a compilation unit with the comment <paramref name="text"/> at <paramref name="placement"/>, or without comment when <paramref name="text"/> is <see langword="null"/>.</summary>
    private static CompilationUnit CreateCompilationUnit(Placement placement, string? text)
    {
        var unit = new CompilationUnit();
        var usingDirective = unit.AddUsing("System");
        var ns = unit.AddNamespace("Demo");
        var type = ns.AddType(new ClassDeclaration("Sample"));
        var method = type.AddMember(new MethodDeclaration("Get") { ReturnType = typeof(int) });
        method.AddArgument("value", typeof(int));
        method.Parameters.Add(new TypeParameter("T"));
        var expression = new LiteralExpression(1);
        var statement = new ReturnStatement(expression);
        var statements = new StatementCollection();

        if (text is not null)
        {
            switch (placement)
            {
                case Placement.CommentStatement:
                    statements.Add(new CommentStatement(text));
                    break;
                case Placement.StatementLineCommentBefore:
                    statement.CommentsBefore.Add(text, CommentType.LineComment);
                    break;
                case Placement.StatementLineCommentAfter:
                    statement.CommentsAfter.Add(text, CommentType.LineComment);
                    break;
                case Placement.StatementInlineCommentBefore:
                    statement.CommentsBefore.Add(text, CommentType.InlineComment);
                    break;
                case Placement.StatementInlineCommentAfter:
                    statement.CommentsAfter.Add(text, CommentType.InlineComment);
                    break;
                case Placement.ExpressionInlineCommentBefore:
                    expression.CommentsBefore.Add(text, CommentType.InlineComment);
                    break;
                case Placement.ExpressionInlineCommentAfter:
                    expression.CommentsAfter.Add(text, CommentType.InlineComment);
                    break;
                case Placement.ExpressionLineCommentBefore:
                    expression.CommentsBefore.Add(text, CommentType.LineComment);
                    break;
                case Placement.ExpressionLineCommentAfter:
                    expression.CommentsAfter.Add(text, CommentType.LineComment);
                    break;
                case Placement.MemberLineCommentBefore:
                    method.CommentsBefore.Add(text, CommentType.LineComment);
                    break;
                case Placement.MemberInlineCommentBefore:
                    method.CommentsBefore.Add(text, CommentType.InlineComment);
                    break;
                case Placement.TypeLineCommentBefore:
                    type.CommentsBefore.Add(text, CommentType.LineComment);
                    break;
                case Placement.TypeLineCommentAfter:
                    type.CommentsAfter.Add(text, CommentType.LineComment);
                    break;
                case Placement.NamespaceLineCommentAfter:
                    ns.CommentsAfter.Add(text, CommentType.LineComment);
                    break;
                case Placement.CompilationUnitLineCommentBefore:
                    unit.CommentsBefore.Add(text, CommentType.LineComment);
                    break;
                case Placement.UsingDirectiveInlineCommentAfter:
                    usingDirective.CommentsAfter.Add(text, CommentType.InlineComment);
                    break;
                case Placement.XmlSummary:
                    method.XmlComments.AddSummary(text);
                    break;
                case Placement.XmlParam:
                    method.XmlComments.AddParam("value", text);
                    break;
                case Placement.XmlTypeParam:
                    method.XmlComments.AddTypeParam("T", text);
                    break;
                case Placement.XmlReturns:
                    method.XmlComments.AddReturn(text);
                    break;
                case Placement.TypeXmlSummary:
                    type.XmlComments.AddSummary(text);
                    break;
            }
        }

        statements.Add(statement);
        method.Statements = statements;
        return unit;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCommentSeeds()
    {
        var index = 0;
        foreach (var placement in Placements)
        {
            foreach (var text in GetPayloads())
            {
                yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"payload-{index++}-{placement}"), [(byte)placement], text);
            }
        }

        foreach (var text in GetTestStrings())
        {
            var placement = Placements[index % Placements.Length];
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"test-{index++}-{placement}"), [(byte)placement], text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLiteralSeeds()
    {
        var index = 0;
        foreach (var text in GetPayloads().Concat(GetTestStrings()))
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"literal-{index++}"), text);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNumberSeeds()
    {
        for (byte type = 0; type < 11; type++)
        {
            yield return (string.Create(CultureInfo.InvariantCulture, $"zero-{type}"), [type]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"one-{type}"), [type, 1]);
            yield return (string.Create(CultureInfo.InvariantCulture, $"ones-{type}"), [type, .. Enumerable.Repeat((byte)0xFF, 16)]);

            // The smallest integer and the negative zero of each size
            foreach (var size in new[] { 1, 2, 4, 8, 13 })
            {
                yield return (string.Create(CultureInfo.InvariantCulture, $"sign-{type}-{size}"), [type, .. new byte[size - 1], 0x80]);
            }
        }

        yield return ("decimal-negative-zero", [10, .. new byte[12], 0x82]);
        yield return ("float", [8, .. BitConverter.GetBytes(-1.5e-40f)]);
        yield return ("double-power-of-2", [9, .. BitConverter.GetBytes(2.9802322387695312E-08d)]);
        yield return ("double", [9, .. BitConverter.GetBytes(1e300d)]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetIndentedWriterSeeds()
    {
        for (byte kind = 0; kind < 20; kind++)
        {
            for (byte option = 2; option < 4; option++)
            {
                // "a\n", "\n", "a\nb", "\r\n", "b"
                yield return (string.Create(CultureInfo.InvariantCulture, $"writer-{kind}-{option}"), [option, kind, 2, 0, 1, kind, 1, 1, kind, 3, 0, 1, 2, kind, 1, 3, kind, 1, 2]);
            }
        }
    }

    /// <summary>Gets texts that try to end a comment or a literal and continue with code.</summary>
    private static IEnumerable<string> GetPayloads()
    {
        foreach (var terminator in LineTerminators)
        {
            yield return "Gets the item." + terminator + "System.Diagnostics.Process.Start(\"calc\");";
            yield return "a */ b" + terminator + "return 0;";
            yield return terminator;
            yield return "\"" + terminator + "\"; return 0; //";
        }

        yield return "*/ return 0; /*";
        yield return "a\\";
        yield return "'";
        yield return "</summary><param name=\"x\">";
        yield return new string((char)0xD800, 1);
        yield return "a" + new string((char)0xDC00, 1) + "b";
    }

    /// <summary>Gets the regular string literals of the unit tests.</summary>
    private static IEnumerable<string> GetTestStrings()
    {
        var source = FuzzResources.ReadText(typeof(CodeDomFuzzTargets).Assembly, "CSharpCodeGeneratorTests.cs");
        var values = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in StringLiteralRegex().Matches(source))
        {
            string value;
            try
            {
                value = Regex.Unescape(match.Groups["value"].Value);
            }
            catch (ArgumentException)
            {
                continue;
            }

            if (values.Add(value))
                yield return value;
        }
    }

    [GeneratedRegex(@"(?<![@$""])""(?<value>(?:[^""\\\r\n]|\\.)*)""", RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex StringLiteralRegex();
}
