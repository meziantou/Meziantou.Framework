using System.Buffers;
using System.Text;

namespace Meziantou.Framework.Toml.Tests;

public sealed class Utf8TomlWriterTests
{
    [Fact]
    public void WritesADocument()
    {
        var toml = Write(writer =>
        {
            writer.WritePropertyName("title");
            writer.WriteStringValue("TOML \"example\"");
            writer.WriteComment(" a comment");
            writer.WriteDottedPropertyName("owner", "name");
            writer.WriteStringValue("Tom", TomlStringStyle.Literal);
            writer.WriteTableHeader("database", "main server");
            writer.WritePropertyName("ports");
            writer.WriteStartArray();
            writer.WriteIntegerValue(8000);
            writer.WriteIntegerValue(255, TomlIntegerFormat.Hexadecimal);
            writer.WriteEndArray();
            writer.WritePropertyName("limits"u8);
            writer.WriteStartInlineTable();
            writer.WritePropertyName("cpu");
            writer.WriteFloatValue(1.0);
            writer.WritePropertyName("enabled");
            writer.WriteBooleanValue(true);
            writer.WriteEndInlineTable();
            writer.WriteArrayOfTablesHeader("products");
            writer.WritePropertyName("date");
            writer.WriteDateTimeValue(new DateOnly(2024, 1, 2));
        });

        Assert.Equal("""
            title = "TOML \"example\"" # a comment
            owner.name = 'Tom'
            [database."main server"]
            ports = [8000, 0xff]
            limits = {cpu = 1.0, enabled = true}
            [[products]]
            date = 2024-01-02

            """.ReplaceLineEndings("\n"), toml);

        using var document = TomlDocument.Parse(toml);
        Assert.Equal("Tom", document.RootElement.GetProperty("owner").GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("simple", TomlStringStyle.Basic, "\"simple\"")]
    [InlineData("it's", TomlStringStyle.Literal, "\"it's\"")]
    [InlineData("a\nb", TomlStringStyle.MultilineBasic, "\"\"\"\na\nb\"\"\"")]
    [InlineData("a\nb", TomlStringStyle.MultilineLiteral, "'''\na\nb'''")]
    [InlineData("tab\t\u0001\u0085", TomlStringStyle.Basic, "\"tab\\t\\u0001\\u0085\"")]
    [InlineData("é\U0001F600", TomlStringStyle.Basic, "\"é\U0001F600\"")]
    public void WriteStringValue_Styles(string value, TomlStringStyle style, string expected)
    {
        var toml = Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStringValue(value, style);
        });

        Assert.Equal("a = " + expected + "\n", toml);
        using var document = TomlDocument.Parse(toml);
        Assert.Equal(value, document.RootElement.GetProperty("a").GetString());

        var utf8Toml = Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStringValue(Encoding.UTF8.GetBytes(value), style);
        });
        Assert.Equal(toml, utf8Toml);
    }

    [Theory]
    [InlineData(1.0, "1.0")]
    [InlineData(0.1, "0.1")]
    [InlineData(1e300, "1E+300")]
    [InlineData(double.NaN, "nan")]
    [InlineData(double.NegativeInfinity, "-inf")]
    public void WriteFloatValue(double value, string expected)
    {
        Assert.Equal("a = " + expected + "\n", Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteFloatValue(value);
        }));
    }

    [Fact]
    public void AllowHexEscapes()
    {
        var toml = Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStringValue("\u001B\u0001");
        }, new Utf8TomlWriterOptions { AllowHexEscapes = true });
        Assert.Equal("a = \"\\e\\x01\"\n", toml);
    }

    [Fact]
    public void InvalidStructure_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => Write(writer => writer.WriteIntegerValue(1)));
        Assert.Throws<InvalidOperationException>(() => Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStartArray();
            writer.WriteTableHeader("b");
        }));
        Assert.Throws<InvalidOperationException>(() => Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStartArray();
            writer.WriteEndInlineTable();
        }));
        Assert.Throws<TomlException>(() => Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStringValue("\uD800");
        }));
    }

    [Fact]
    public void WriteRawValue()
    {
        Assert.Equal("a = [1, {b = 2}]\n", Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteRawValue("[1, {b = 2}]"u8);
        }));

        Assert.Throws<TomlException>(() => Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteRawValue("1 2"u8);
        }));
    }

    [Fact]
    public void MaxDepth_Throws()
    {
        var exception = Assert.Throws<TomlException>(() => Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStartArray();
            writer.WriteStartArray();
        }, new Utf8TomlWriterOptions { MaxDepth = 2 }));
        Assert.Contains("maximum depth of 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Stream()
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8TomlWriter(stream, new Utf8TomlWriterOptions { NewLine = TomlNewLineKind.CrLf }))
        {
            writer.WritePropertyName("a");
            writer.WriteIntegerValue(1);
            writer.WritePropertyName("b");
            writer.WriteIntegerValue(2);
        }

        Assert.Equal("a = 1\r\nb = 2\r\n", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(10, true)]
    [InlineData(65_000, false)]
    [InlineData(70_000, false)]
    [InlineData(70_000, true)]
    [InlineData(200_000, false)]
    public async Task Stream_Async_DoesNotUseSynchronousIO(int length, bool dispose)
    {
        using var stream = new AsyncOnlyStream();
        var writer = new Utf8TomlWriter(stream);
        writer.WritePropertyName("a");
        writer.WriteStringValue(new string('x', length));
        writer.WritePropertyName("b");
        writer.WriteIntegerValue(1);
        Assert.Equal(0, writer.BytesCommitted);

        if (!dispose)
        {
            await writer.FlushAsync(TestContext.Current.CancellationToken);
            Assert.Equal(0, writer.BytesPending);
            Assert.Equal(stream.Length, writer.BytesCommitted);
        }

        await writer.DisposeAsync();
        Assert.Equal($"a = \"{new string('x', length)}\"\nb = 1\n", Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void BufferWriter_ReceivesBlocksBeforeFlush()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using var writer = new Utf8TomlWriter(buffer);
        writer.WritePropertyName("a");
        writer.WriteStringValue(new string('x', 70_000));

        Assert.Equal(0, writer.BytesPending);
        Assert.Equal(buffer.WrittenCount, writer.BytesCommitted);
    }

    private sealed class AsyncOnlyStream : MemoryStream
    {
        private bool _isAsync;

        public override void Flush() => throw new NotSupportedException();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (!_isAsync)
            {
                throw new NotSupportedException();
            }

            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (!_isAsync)
            {
                throw new NotSupportedException();
            }

            base.Write(buffer);
        }

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _isAsync = true;
            Write(buffer.Span);
            _isAsync = false;
            return ValueTask.CompletedTask;
        }
    }

    private static string Write(Action<Utf8TomlWriter> write, Utf8TomlWriterOptions options = default)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer, options))
        {
            write(writer);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}
