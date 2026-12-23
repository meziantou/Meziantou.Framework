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
}
