namespace Meziantou.Framework.CodeDom.Tests;

public class IndentedTextWriterTests
{
    public static TheoryData<string> WriteLineAsyncOverloads => ["empty", "char", "string", "chars", "memory", "builder", "null builder", "cancellation token"];

    [Theory]
    [MemberData(nameof(WriteLineAsyncOverloads))]
    public async Task WriteLineAsync_IndentsTheNextLine(string overload)
    {
        using var output = new StringWriter { NewLine = "\n" };
        await using var writer = new IndentedTextWriter(output, "\t") { Indent = 1 };
        var text = overload is "empty" or "null builder" or "cancellation token" ? "" : "b";
        await (overload switch
        {
            "empty" => writer.WriteLineAsync(),
            "char" => writer.WriteLineAsync('b'),
            "string" => writer.WriteLineAsync("b"),
            "chars" => writer.WriteLineAsync("abc".ToCharArray(), 1, 1),
            "memory" => writer.WriteLineAsync("b".AsMemory(), TestContext.Current.CancellationToken),
            "builder" => writer.WriteLineAsync(new StringBuilder("b"), TestContext.Current.CancellationToken),
            "null builder" => writer.WriteLineAsync((StringBuilder?)null, TestContext.Current.CancellationToken),
#if NET11_0_OR_GREATER
            _ => writer.WriteLineAsync(TestContext.Current.CancellationToken),
#else
            _ => writer.WriteLineAsync(),
#endif
        });

        await writer.WriteLineAsync("c");
        await writer.FlushAsync(TestContext.Current.CancellationToken);
        Assert.EndsWith("\n\tc\n", output.ToString());
        Assert.Equal(text + "\nc\n", output.ToString().Replace("\t", "", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("close")]
    [InlineData("dispose async")]
    public async Task Dispose_DisposesTheInnerWriterOnce(string operation)
    {
        using var stream = new MemoryStream();
        await using var inner = new CountingStreamWriter(stream);
        var writer = new IndentedTextWriter(inner);
        await DisposeAsync(writer, operation, "abc");

        Assert.Equal("abc", Encoding.UTF8.GetString(stream.ToArray()));
        Assert.False(stream.CanWrite);
        Assert.Equal(1, inner.DisposeCount);

        await DisposeAsync(writer, operation);
        writer.Close();
        await writer.DisposeAsync();
        writer.Dispose();
        Assert.Equal(1, inner.DisposeCount);
    }

    [Theory]
    [InlineData("dispose")]
    [InlineData("close")]
    [InlineData("dispose async")]
    public async Task Dispose_KeepsTheInnerWriterOpen(string operation)
    {
        using var stream = new MemoryStream();
        await using var inner = new CountingStreamWriter(stream);
        var writer = new IndentedTextWriter(inner, IndentedTextWriter.DefaultTabString, closeWriter: false);
        await DisposeAsync(writer, operation, "abc");

        Assert.Equal(0, inner.DisposeCount);
        await inner.WriteAsync("def");
        await inner.FlushAsync(TestContext.Current.CancellationToken);
        Assert.Equal("abcdef", Encoding.UTF8.GetString(stream.ToArray()));
    }

    private static async Task DisposeAsync(IndentedTextWriter writer, string operation, string? text = null)
    {
        writer.Write(text);
        switch (operation)
        {
            case "dispose":
                writer.Dispose();
                break;
            case "close":
                writer.Close();
                break;
            default:
                await writer.DisposeAsync();
                break;
        }
    }

    public static TheoryData<string> WriteOverloads => ["string", "chars", "char range", "span", "builder", "object", "format 1", "format 2", "format 3", "string async", "char range async", "memory async", "builder async"];

    [Theory]
    [MemberData(nameof(WriteOverloads))]
    public async Task Write_IndentsAfterANewLine(string overload)
    {
        // The new line of the writer, and "\n" when the new line of the writer is another value
        Assert.Equal("  a\n  b", await Write(overload, "\n", "a\n", "b"));
        Assert.Equal("  a\r\n  b", await Write(overload, "\r\n", "a\r\n", "b"));
        Assert.Equal("  a\n  b", await Write(overload, "\r\n", "a\n", "b"));

        // An empty line is not indented
        Assert.Equal("  a\n\n  b", await Write(overload, "\n", "a\n", "\n", "b"));
        Assert.Equal("  a\r\n\r\n  b", await Write(overload, "\r\n", "a", "\r\n", "\r\n", "b"));

        // Only the end of the text matters: the other lines can be a part of a string
        Assert.Equal("  a\nb\n\ncd", await Write(overload, "\n", "a\nb\n\nc", "d"));
        Assert.Equal("  a\nb\n  c", await Write(overload, "\n", "a\nb\n", "c"));
    }

    [Fact]
    public async Task Write_CharIndentsAfterANewLine()
    {
        using var output = new StringWriter { NewLine = "\r\n" };
        await using var writer = new IndentedTextWriter(output, "  ") { Indent = 1 };
        writer.Write('a');
        writer.Write('\n');
        writer.Write('\n');
        writer.Write('b');
        await writer.WriteAsync('\n');
        await writer.WriteAsync('c');
        Assert.Equal("  a\n\n  b\n  c", output.ToString());
    }

    [Fact]
    public void Write_BuilderWithSeveralChunks()
    {
        // Each chunk ends with a new line, but it is one text
        var builder = new StringBuilder(capacity: 2);
        builder.Append("a\n").Append("b\n").Append("c\n").Append('d');
        using var output = new StringWriter { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output, "  ") { Indent = 1 };
        writer.Write(builder);
        writer.WriteLine();
        writer.WriteLine(builder);
        Assert.Equal("  a\nb\nc\nd\n  a\nb\nc\nd\n", output.ToString());
    }

    [Fact]
    public void WriteLineNoTabs_IndentsTheNextLine()
    {
        using var output = new StringWriter { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output, "  ") { Indent = 1 };
        writer.WriteLineNoTabs("#if A");
        writer.Write("a");
        writer.WriteLineNoTabs("");
        writer.Write("b");
        writer.EnsureNewLine();
        writer.WriteLineNoTabs("#endif");
        writer.EnsureNewLine();
        writer.Write("c");
        Assert.Equal("#if A\n  a\n  b\n#endif\n  c", output.ToString());
    }

    private static async Task<string> Write(string overload, string newLine, params string[] texts)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        await using var output = new StringWriter { NewLine = newLine };
        await using var writer = new IndentedTextWriter(output, "  ") { Indent = 1 };
        foreach (var text in texts)
        {
            switch (overload)
            {
                case "string":
                    writer.Write(text);
                    break;
                case "chars":
                    writer.Write(text.ToCharArray());
                    break;
                case "char range":
                    writer.Write(("\n" + text + "\n").ToCharArray(), 1, text.Length);
                    break;
                case "span":
                    writer.Write(text.AsSpan());
                    break;
                case "builder":
                    writer.Write(new StringBuilder(text));
                    break;
                case "object":
                    writer.Write(new TextObject(text));
                    break;
                case "format 1":
                    writer.Write("{0}", text);
                    break;
                case "format 2":
                    writer.Write("{0}{1}", text[..1], text[1..]);
                    break;
                case "format 3":
                    writer.Write("{0}{1}{2}", "", text[..1], text[1..]);
                    break;
                case "string async":
                    await writer.WriteAsync(text);
                    break;
                case "char range async":
                    await writer.WriteAsync(("\n" + text + "\n").ToCharArray(), 1, text.Length);
                    break;
                case "memory async":
                    await writer.WriteAsync(text.AsMemory(), cancellationToken);
                    break;
                default:
                    await writer.WriteAsync(new StringBuilder(text), cancellationToken);
                    break;
            }
        }

        return output.ToString();
    }

    [Fact]
    public void Write_KeepsTheNewLineOfTheCaller()
    {
        using var output = new StringWriter { NewLine = "\r\n" };
        new CSharpCodeGenerator().Write(output, new ReturnStatement());
        Assert.Equal("return;\n", output.ToString());
        Assert.Equal("\r\n", output.NewLine);

        Assert.Throws<NotSupportedException>(() => new CSharpCodeGenerator().Write(output, new ReturnStatement(new CustomExpression())));
        Assert.Equal("\r\n", output.NewLine);
    }

    [Fact]
    public void NullableContext_IsWrittenForEachObject()
    {
        // The same writer writes several files
        using var output = new StringWriter { NewLine = "\n" };
        using var writer = new IndentedTextWriter(output);
        for (var i = 0; i < 2; i++)
        {
            var unit = new CompilationUnit { NullableContext = NullableContext.Enable };
            unit.AddType(new ClassDeclaration("A"));
            new CSharpCodeGenerator().Write(writer, unit);
            Assert.Equal("#nullable enable\nclass A\n{\n}\n", output.ToString());
            output.GetStringBuilder().Clear();
        }

        var statement = new ReturnStatement(new CustomExpression()) { NullableContext = NullableContext.Enable };
        Assert.Throws<NotSupportedException>(() => new CSharpCodeGenerator().Write(writer, statement));
        writer.EnsureNewLine();
        output.GetStringBuilder().Clear();
        new CSharpCodeGenerator().Write(writer, new ReturnStatement { NullableContext = NullableContext.Enable });
        Assert.Equal("#nullable enable\nreturn;\n#nullable restore\n", output.ToString());
    }

    private sealed class CustomExpression : Expression;

    private sealed class TextObject(string text)
    {
        public override string ToString() => text;
    }

    private sealed class CountingStreamWriter(Stream stream) : StreamWriter(stream)
    {
        private bool _isDisposingAsync;

        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            if (!_isDisposingAsync)
            {
                DisposeCount++;
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            DisposeCount++;
            _isDisposingAsync = true;
            await base.DisposeAsync();
            _isDisposingAsync = false;
        }
    }
}
