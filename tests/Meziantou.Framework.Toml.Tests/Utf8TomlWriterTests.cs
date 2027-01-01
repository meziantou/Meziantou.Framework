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

    [Fact]
    public void CallThatThrows_WritesNothing()
    {
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteStringValue("x\uD800"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteStringValue("x\uD800", TomlStringStyle.MultilineLiteral));
        AssertWritesNothing<ArgumentException>(isValue: true, writer => writer.WriteStringValue([(byte)'x', 0xFF]));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("[1, "));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("1\nc = 2"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("[1] 2"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("'\uD800'"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("'\uD800'", skipInputValidation: true));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("'\uDC00'"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("'\uDC00'", skipInputValidation: true));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("['a', '\uDC00\uD800']"));
        AssertWritesNothing<TomlException>(isValue: true, writer => writer.WriteRawValue("['a', '\uDC00\uD800']", skipInputValidation: true));
        AssertWritesNothing<TomlException>(isValue: false, writer => writer.WritePropertyName("k\uD800"));
        AssertWritesNothing<ArgumentException>(isValue: false, writer => writer.WritePropertyName([(byte)'x', 0xFF]));
        AssertWritesNothing<TomlException>(isValue: false, writer => writer.WriteDottedPropertyName("ok", "\uD800"));
        AssertWritesNothing<ArgumentNullException>(isValue: false, writer => writer.WriteDottedPropertyName("ok", null!));
        AssertWritesNothing<InvalidOperationException>(isValue: false, writer => writer.WriteIntegerValue(1));
        AssertWritesNothing<InvalidOperationException>(isValue: false, writer => writer.WriteStartArray());

        static void AssertWritesNothing<TException>(bool isValue, Action<Utf8TomlWriter> write)
            where TException : Exception
        {
            Assert.Equal(WriteDocument(_ => { }), WriteDocument(writer => Assert.Throws<TException>(() => write(writer))));

            string WriteDocument(Action<Utf8TomlWriter> writeInvalid)
            {
                var toml = Write(writer =>
                {
                    // In the root table, with and without a previous key, then in an inline table
                    for (var i = 0; i < 2; i++)
                    {
                        WriteProperty(writer, "root" + i);
                    }

                    writer.WritePropertyName("inline");
                    writer.WriteStartInlineTable();
                    for (var i = 0; i < 2; i++)
                    {
                        WriteProperty(writer, "key" + i);
                    }

                    writer.WriteEndInlineTable();
                });
                TomlDocument.Parse(toml).Dispose();
                return toml;

                void WriteProperty(Utf8TomlWriter writer, string name)
                {
                    if (!isValue)
                    {
                        writeInvalid(writer);
                    }

                    writer.WritePropertyName(name);
                    if (isValue)
                    {
                        writeInvalid(writer);
                    }

                    writer.WriteIntegerValue(1);
                }
            }
        }
    }

    [Fact]
    public void ArrayElementThatThrows_WritesNothing()
    {
        var toml = Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteStartArray();
            Assert.Throws<TomlException>(() => writer.WriteStringValue("\uD800"));
            writer.WriteIntegerValue(1);
            Assert.Throws<TomlException>(() => writer.WriteStringValue("\uD800"));
            Assert.Throws<TomlException>(() => writer.WriteRawValue("]"));
            writer.WriteIntegerValue(2);
            writer.WriteEndArray();
        });

        Assert.Equal("a = [1, 2]\n", toml);
    }

    [Fact]
    public void HeaderThatThrows_WritesNothing()
    {
        var toml = Write(writer =>
        {
            Assert.Throws<TomlException>(() => writer.WriteTableHeader("t", "\uD800"));
            writer.WritePropertyName("a");
            writer.WriteIntegerValue(1);
            Assert.Throws<TomlException>(() => writer.WriteTableHeader("t", "\uD800"));
            Assert.Throws<ArgumentException>(() => writer.WriteTableHeader([(byte)'t', 0xFF]));
            Assert.Throws<ArgumentNullException>(() => writer.WriteArrayOfTablesHeader("t", null!));
            writer.WritePropertyName("b");
            writer.WriteIntegerValue(2);
            writer.WriteTableHeader("t");
            writer.WritePropertyName("c");
            writer.WriteIntegerValue(3);
        });

        Assert.Equal("a = 1\nb = 2\n[t]\nc = 3\n", toml);
    }

    [Fact]
    public void ContainerDeeperThanMaxDepth_WritesNothing()
    {
        var toml = Write(
            writer =>
            {
                writer.WritePropertyName("a");
                writer.WriteStartArray();
                writer.WriteIntegerValue(1);
                Assert.Throws<TomlException>(() => writer.WriteStartArray());
                Assert.Throws<TomlException>(() => writer.WriteStartInlineTable());
                Assert.Throws<TomlException>(() => writer.WriteRawValue("[]"));
                writer.WriteIntegerValue(2);
                writer.WriteEndArray();
            },
            new Utf8TomlWriterOptions { MaxDepth = 2 });

        Assert.Equal("a = [1, 2]\n", toml);
    }

    [Theory]
    [InlineData(0, 63, 0, true)]
    [InlineData(0, 64, 0, false)]
    [InlineData(40, 23, 0, true)]
    [InlineData(40, 24, 0, false)]
    [InlineData(40, 40, 0, false)]
    [InlineData(0, 99, 100, true)]
    [InlineData(0, 100, 100, false)]
    [InlineData(50, 49, 100, true)]
    [InlineData(50, 50, 100, false)]
    public void WriteRawValue_MaxDepth_AppliesToTheWholeDocument(int arrayCount, int rawArrayCount, int maxDepth, bool isValid)
    {
        var rawValue = new string('[', rawArrayCount) + "1" + new string(']', rawArrayCount);
        var toml = Write(
            writer =>
            {
                writer.WritePropertyName("a");
                for (var i = 0; i < arrayCount; i++)
                {
                    writer.WriteStartArray();
                }

                if (isValid)
                {
                    writer.WriteRawValue(rawValue);
                }
                else
                {
                    Assert.Throws<TomlException>(() => writer.WriteRawValue(rawValue));
                    writer.WriteIntegerValue(1);
                }

                for (var i = 0; i < arrayCount; i++)
                {
                    writer.WriteEndArray();
                }
            },
            new Utf8TomlWriterOptions { MaxDepth = maxDepth });

        TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = maxDepth }).Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WriteRawValue_String(bool skipInputValidation)
    {
        var toml = Write(writer =>
        {
            writer.WritePropertyName("a");
            writer.WriteRawValue("['é\U0001F600', \"\uFFFD\"]", skipInputValidation);
        });

        Assert.Equal("a = ['é\U0001F600', \"\uFFFD\"]\n", toml);
    }

    [Fact]
    public void WriteRawValue_UnpairedSurrogate_ReportsItsLocation()
    {
        Write(writer =>
        {
            writer.WritePropertyName("a");
            var exception = Assert.Throws<TomlException>(() => writer.WriteRawValue("'é\uD800'"));
            Assert.Equal("The value contains an unpaired surrogate (U+D800) at index 2, which TOML cannot represent.", exception.Message);
            writer.WriteIntegerValue(1);
        });
    }

    [Theory]
    [InlineData("[1, [2, {a = [3]}], 4]", true)]
    [InlineData("{a = [1], b = {}}", true)]
    [InlineData("[] ", false)]
    [InlineData("[[]", false)]
    [InlineData("{a = [}", false)]
    [InlineData("[1], 2", false)]
    [InlineData("[1]\n", false)]
    public void WriteRawValue_Containers_AreValidated(string value, bool isValid)
    {
        using var writer = new Utf8TomlWriter(new ArrayBufferWriter<byte>());
        writer.WritePropertyName("a");
        if (isValid)
        {
            writer.WriteRawValue(value);
        }
        else
        {
            Assert.Throws<TomlException>(() => writer.WriteRawValue(value));
        }
    }

    [Fact]
    public async Task Dispose_StreamThatFails_ThrowsOnce()
    {
        var writer = new Utf8TomlWriter(new FailingStream());
        writer.WritePropertyName("a");
        writer.WriteIntegerValue(1);
        Assert.Throws<IOException>(() => writer.Dispose());
        writer.Dispose();
        Assert.Throws<ObjectDisposedException>(() => writer.WritePropertyName("b"));

        writer = new Utf8TomlWriter(new FailingStream());
        writer.WritePropertyName("a");
        writer.WriteIntegerValue(1);
        await Assert.ThrowsAsync<IOException>(async () => await writer.DisposeAsync());
        await writer.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => writer.WritePropertyName("b"));
    }

    private sealed class FailingStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException();

        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException();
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
