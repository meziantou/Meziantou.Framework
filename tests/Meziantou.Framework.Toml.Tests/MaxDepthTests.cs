using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public sealed class MaxDepthTests
{
    private const int DefaultMaxDepth = 64;

    [Fact]
    public void TomlSerializerOptions_NegativeMaxDepth_Throws()
    {
        var ex = Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = TomlSerializerOptions.Default with
            {
                MaxDepth = -1,
            };
        });

        Assert.Equal("value", ex!.ParamName);
    }

    [Fact]
    public void Deserialize_DeeplyNestedArrays_UsesDefaultMaxDepth()
    {
        var toml = CreateNestedArrayToml(DefaultMaxDepth);

        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<object>(toml));

        Assert.Contains($"maximum depth of {DefaultMaxDepth}", ex!.Message);
    }

    [Fact]
    public void Deserialize_DeeplyNestedArrays_AllowsCustomMaxDepth()
    {
        var toml = CreateNestedArrayToml(8);
        var options = TomlSerializerOptions.Default with { MaxDepth = 16 };

        var result = TomlSerializer.Deserialize<object>(toml, options);

        Assert.IsType<TomlTable>(result);
        var root = (TomlTable)result!;
        Assert.Equal(8, GetNestedArrayDepth((TomlArray)root["value"]!));
    }

    [Fact]
    public void Utf8TomlReader_Read_RespectsMaxDepth()
    {
        var ex = Assert.Throws<TomlException>(() => Utf8TomlReaderTests.ReadAll("value = [[1]]"u8.ToArray(), new Utf8TomlReaderOptions { MaxDepth = 2 }));

        Assert.Contains("maximum depth of 2", ex!.Message);
    }

    [Theory]
    [InlineData("value = [[1]]")]
    [InlineData("value = [[[1]]]")]
    [InlineData("a.b.c = 1")]
    [InlineData("[a.b.c]")]
    public void TomlDocument_Parse_RespectsMaxDepth(string toml)
    {
        var ex = Assert.Throws<TomlException>(() => ParseDocument(toml, maxDepth: 2));

        Assert.Contains("maximum depth of 2", ex!.Message);
    }

    [Fact]
    public void TomlWriter_WriteStartArray_RespectsMaxDepth()
    {
        using var textWriter = new StringWriter();
        var writer = new TomlWriter(textWriter, TomlSerializerOptions.Default with { MaxDepth = 1 });
        writer.WriteStartDocument();
        writer.WriteStartTable();
        writer.WritePropertyName("value");

        var ex = Assert.Throws<TomlException>(() => writer.WriteStartArray());

        Assert.Contains("maximum depth of 1", ex!.Message);
    }

    [Fact]
    public void Serialize_TomlTableFastPath_RespectsMaxDepth()
    {
        var root = CreateNestedTableChain(depth: 3);
        var options = TomlSerializerOptions.Default with { MaxDepth = 2 };

        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Serialize(root, options));

        Assert.Contains("maximum depth of 2", ex!.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TomlDocument_LongDottedKey_RespectsMaxDepth(bool isTableHeader)
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = 8 };
        var key = string.Join('.', Enumerable.Repeat("a", isTableHeader ? 8 : 9));
        var toml = isTableHeader ? $"[{key}]\n" : $"{key} = 1\n";

        var ex = Assert.Throws<TomlException>(() => ParseDocument(toml, maxDepth: 8));
        Assert.Contains("maximum depth of 8", ex.Message, StringComparison.Ordinal);
        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml, options));
    }

    [Theory]
    [InlineData("value = [[1]]\nother = 2\n")]
    [InlineData("value = {a = {b = 1}}\n[t]\nx = 1\n")]
    [InlineData("value = [{a = [1, 2]}]")]
    public void TomlDocument_DeepContainer_Throws(string toml)
    {
        var ex = Assert.Throws<TomlException>(() => ParseDocument(toml, maxDepth: 2));

        Assert.Contains("maximum depth of 2", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("[a.a.a.a.a.a.a]\n")]
    [InlineData("a.a.a.a.a.a.a.a = 1\n")]
    public void TomlDocument_DottedKeyAtMaxDepth_IsAccepted(string toml)
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = 8 };

        ParseDocument(toml, maxDepth: 8);
        Assert.NotNull(TomlSerializer.Deserialize<TomlTable>(toml, options));
    }

    [Theory]
    [InlineData("[[a.a.a]]\n")]
    [InlineData("[a.a.a]\nx = [[[]]]\n")]
    [InlineData("[[a]]\n[a.b]\n")]
    [InlineData("[[\"a\"]]\n[a.b.c]\nx = 1\n")]
    [InlineData("[[a]]\n[[a.b]]\n[a.b.c]\ny.z = [1]\n")]
    [InlineData("[[a]]\n[[a]]\n[a.b.c]\n")]
    [InlineData("[a]\nb.c.d = {e = [1]}\n")]
    [InlineData("a.b.c = [{d.e = [1]}]\n")]
    [InlineData("x = {a.b = {c = [[1]]}}\n")]
    [InlineData("[[b]]\n[x]\n[[b.a.c]]\n")]
    [InlineData("[[a]]\n[x]\n[a.b]\n")]
    [InlineData("[[a]]\n[[a.b]]\n[x]\n[[a.b.c]]\n")]
    [InlineData("[[a]]\n[[a.b]]\n[a.y]\n[[a.b.c]]\n")]
    public void TomlDocument_CountsDepthLikeTheDeserializer(string toml)
    {
        for (var maxDepth = 1; maxDepth <= 12; maxDepth++)
        {
            var options = TomlSerializerOptions.Default with { MaxDepth = maxDepth };
            var deserializerFails = false;
            try
            {
                TomlSerializer.Deserialize<TomlTable>(toml, options);
            }
            catch (TomlException)
            {
                deserializerFails = true;
            }

            var exception = Record.Exception(() => ParseDocument(toml, maxDepth));
            Assert.Equal(deserializerFails, exception is TomlException, message: $"MaxDepth = {maxDepth}: {exception?.Message}");
            if (!deserializerFails)
            {
                Assert.True(GetModelDepth(TomlSerializer.Deserialize<TomlTable>(toml, options)!) <= maxDepth, $"MaxDepth = {maxDepth}");
            }
        }
    }

    [Theory]
    [InlineData(64)]
    [InlineData(30_000)]
    public void TomlDocument_DeepContainer_ReportsTheDepthError(int depth)
    {
        foreach (var toml in new[] { CreateNestedArrayToml(depth), $"value = {string.Concat(Enumerable.Repeat("{a = ", depth))}1{new string('}', depth)}" })
        {
            var ex = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
            Assert.Contains("maximum depth of 64", ex.Message, StringComparison.Ordinal);

            ex = Assert.Throws<TomlException>(() => Utf8TomlReaderTests.ReadAll(System.Text.Encoding.UTF8.GetBytes(toml), default));
            Assert.Contains("maximum depth of 64", ex.Message, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("a.b.c = 1\n", 2)]
    [InlineData("[a.b.c]\n", 2)]
    [InlineData("[[a]]\n[[a.b]]\n", 3)]
    [InlineData("[[a.b]]\n", 3)]
    [InlineData("[[a]]\n", 2)]
    [InlineData("x = {a.b.c = 1}\n", 3)]
    public void TomlDocument_ReportsDepthErrorsWhereTheDeserializerDoes(string toml, int maxDepth)
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = maxDepth };

        var exception = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml, options));
        var documentException = Assert.Throws<TomlException>(() => ParseDocument(toml, maxDepth));

        Assert.Equal(exception.Span!.Value.Start.Line, documentException.Span!.Value.Start.Line);
        Assert.Equal(exception.Span!.Value.Start.Column, documentException.Span!.Value.Start.Column);
    }

    // The arrays of tables of an element are not in the next element of its array of tables
    [Theory]
    [InlineData("[[b]]\n[[b.a]]\n[[b]]\n[b.a.x]\n", 5)]
    [InlineData("[[b]]\n[[b.a]]\n[[b]]\n[[b.a]]\n[b.a.x]\n", 6)]
    public void TomlDocument_CountsTheDepthOfTheCurrentArrayOfTablesElement(string toml, int maxDepth)
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = maxDepth };

        Assert.NotNull(TomlSerializer.Deserialize<TomlTable>(toml, options));
        ParseDocument(toml, maxDepth);
    }

    [Theory]
    [InlineData(63, true)]
    [InlineData(62, false)]
    public void TomlDocument_TableArrayHeaderCountsTheElement(int segments, bool isError)
    {
        var toml = $"[[{string.Join('.', Enumerable.Repeat("a", segments))}]]\n";

        Assert.Equal(isError, Record.Exception(() => TomlDocument.Parse(toml).Dispose()) is TomlException);
    }

    [Fact]
    public void TomlDocument_HeadersWithLongSharedPrefix_AreRejectedQuickly()
    {
        var prefix = string.Join('.', Enumerable.Repeat("a", 20_000));
        var toml = $"[{prefix}.b]\n[{prefix}.c]\n";

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Parsing took {stopwatch.Elapsed}");
    }

    // The depth MaxDepth limits: the root table is one level, and an array of tables and its elements are one level each
    private static int GetModelDepth(object value) => value switch
    {
        TomlTable table => 1 + table.Select(pair => GetModelDepth(pair.Value)).DefaultIfEmpty(0).Max(),
        TomlTableArray tableArray => 1 + tableArray.Select(GetModelDepth).DefaultIfEmpty(0).Max(),
        TomlArray array => 1 + array.Select(GetModelDepth).DefaultIfEmpty(0).Max(),
        _ => 0,
    };

    [Fact]
    public void Deserialize_HeadersReopeningArraysOfTables_RespectMaxDepth()
    {
        var builder = new System.Text.StringBuilder();
        for (var i = 1; i <= 30; i++)
        {
            builder.Append("[[").Append(string.Join('.', Enumerable.Repeat("a", i))).Append("]]\n[x").Append(i).Append("]\n");
        }

        var toml = builder.ToString();

        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml, TomlSerializerOptions.Default with { MaxDepth = 32 }));
        Assert.Throws<TomlException>(() => ParseDocument(toml, maxDepth: 32));
    }

    private static void ParseDocument(string toml, int maxDepth)
    {
        TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = maxDepth }).Dispose();
    }

    private static string CreateNestedArrayToml(int arrayDepth)
    {
        return $"value = {new string('[', arrayDepth)}1{new string(']', arrayDepth)}";
    }

    private static int GetNestedArrayDepth(TomlArray array)
    {
        var depth = 1;
        var current = array;
        while (current.Count > 0 && current[0] is TomlArray nested)
        {
            depth++;
            current = nested;
        }

        return depth;
    }

    [Fact]
    public void Deserialize_UnlimitedMaxDepth_ThrowsBeforeTheStackOverflows()
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = int.MaxValue };
        var toml = CreateNestedArrayToml(100_000);

        AssertNestedTooDeeply(RunWithSmallStack(() => TomlSerializer.Deserialize<TomlTable>(toml, options)));
        AssertNestedTooDeeply(RunWithSmallStack(() => TomlSerializer.Deserialize<object>(toml, options)));
    }

    [Fact]
    public void TomlDocument_UnlimitedMaxDepth_ParsesAndWritesWithoutOverflowingTheStack()
    {
        var toml = CreateNestedArrayToml(100_000);

        Assert.Null(RunWithSmallStack(() =>
        {
            using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = int.MaxValue });
            Assert.Equal(100_000, GetElementDepth(document.RootElement.GetProperty("value")));
        }));

        Assert.Null(RunWithSmallStack(() =>
        {
            using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = int.MaxValue });
            Assert.Equal(toml + "\n", WriteToString(document.RootElement));
        }));
    }

    [Theory]
    [InlineData(1_000, false)]
    [InlineData(3_000, false)]
    [InlineData(10_000, false)]
    [InlineData(30_000, false)]
    [InlineData(1_000, true)]
    [InlineData(10_000, true)]
    public void TomlDocument_UnlimitedMaxDepth_ValidatesAndWritesDeepTreesWithoutOverflowing(int depth, bool inlineTables)
    {
        var toml = inlineTables
            ? "a = " + string.Concat(Enumerable.Repeat("{b = ", depth)) + "1" + new string('}', depth)
            : CreateNestedArrayToml(depth);
        string? text = null;

        Assert.Null(RunWithSmallStack(() =>
        {
            using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = int.MaxValue });
            text = WriteToString(document.RootElement);
        }));

        Assert.Equal(toml + "\n", text);
    }

    private static string WriteToString(TomlElement element)
    {
        var buffer = new System.Buffers.ArrayBufferWriter<byte>();
        using (var writer = new Utf8TomlWriter(buffer, new Utf8TomlWriterOptions { MaxDepth = int.MaxValue }))
        {
            element.WriteTo(writer);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    // Iterative, so a deep tree does not need a large stack
    private static int GetElementDepth(TomlElement element)
    {
        var depth = 0;
        while (element.ValueKind == TomlValueKind.Array)
        {
            depth++;
            element = element[0];
        }

        return depth;
    }

    [Fact]
    public void Serialize_UnlimitedMaxDepth_ThrowsBeforeTheStackOverflows()
    {
        var options = TomlSerializerOptions.Default with { MaxDepth = int.MaxValue };
        // The nodes check that they are not added to one of their descendants, so the tree is built from the innermost array
        var model = new TomlArray();
        var list = new List<object>();
        var currentList = list;
        for (var i = 0; i < 100_000; i++)
        {
            model = new TomlArray(model);

            var nextList = new List<object>();
            currentList.Add(nextList);
            currentList = nextList;
        }

        AssertNestedTooDeeply(RunWithSmallStack(() => TomlSerializer.Serialize(new TomlTable { ["value"] = model }, options)));
        AssertNestedTooDeeply(RunWithSmallStack(() => TomlSerializer.Serialize(new Dictionary<string, object> { ["value"] = list }, options)));
    }

    private static void AssertNestedTooDeeply(Exception? exception)
    {
        var tomlException = Assert.IsType<TomlException>(exception);
        Assert.Contains("nested too deeply", tomlException.Message, StringComparison.Ordinal);
    }

    // A DOM that contains itself would make the serializer loop forever, so it cannot be built
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Dom_CannotContainItself(bool isArray)
    {
        var table = new TomlTable();
        if (isArray)
        {
            var array = new TomlArray();
            table["a"] = array;
            Assert.Throws<InvalidOperationException>(() => array.Add(array));
            Assert.Throws<InvalidOperationException>(() => array.Add(table));
        }
        else
        {
            Assert.Throws<InvalidOperationException>(() => table["self"] = table);
            var child = new TomlTable();
            table["child"] = child;
            Assert.Throws<InvalidOperationException>(() => child["parent"] = table);
        }

        Assert.NotNull(TomlSerializer.Serialize(table));
    }

    // The default stack of a thread differs between platforms, so the tests choose one
    private static Exception? RunWithSmallStack(Action action)
    {
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                exception = ex;
            }
        }, maxStackSize: 512 * 1024);
        thread.Start();
        thread.Join();
        return exception;
    }

    private static TomlTable CreateNestedTableChain(int depth)
    {
        var root = new TomlTable();
        var current = root;
        for (var i = 1; i < depth; i++)
        {
            var child = new TomlTable();
            current[$"level{i}"] = child;
            current = child;
        }

        current["value"] = 1L;
        return root;
    }
}
