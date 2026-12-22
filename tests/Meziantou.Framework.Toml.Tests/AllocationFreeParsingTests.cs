using System.Text;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public sealed class AllocationFreeParsingTests
{
    private static readonly byte[] AllValueKinds = """"
        # comment
        title = "TOML \"example\"" # trailing comment
        literal = 'C:\path'
        multiline = """
          line 1
          line 2\
          """
        integer = 1_000
        hexadecimal = 0xDEAD_BEEF
        float = 6.626e-34
        infinity = -inf
        boolean = true
        offset-date-time = 1979-05-27T07:32:00.999-07:00
        local-date-time = 1979-05-27T07:32:00
        local-date = 1979-05-27
        local-time = 07:32:00
        array = [1, "two", [3.0], {four = 4}]
        dotted.key."quoted" = 1

        [table.sub]
        inline = {
          a = 1,
          b = [true, false],
        }

        [[array-of-tables]]
        name = "first"

        [[array-of-tables]]
        name = "second"
        """"u8.ToArray();

    [Fact]
    public void Utf8TomlReader_Read_NoAllocations()
    {
        var options = new Utf8TomlReaderOptions { CommentHandling = TomlCommentHandling.Allow };

        var allocated = GetMinimumAllocatedBytes(() => ReadAllTokens(AllValueKinds, options), out var checksum);

        Assert.NotEqual(0, checksum, message: "Sanity check: token loop should execute.");
        Assert.Equal(0, allocated, message: "Reader iteration should not allocate.");
    }

    [Fact]
    public void Utf8TomlReader_Read_ManyKeys_NoAllocations()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 2000; i++)
        {
            builder.Append('k').Append(i).Append(" = ").Append(i).Append('\n');
        }

        var toml = Encoding.UTF8.GetBytes(builder.ToString());

        var allocated = GetMinimumAllocatedBytes(() => CountTokens(toml), out var count);

        Assert.Equal(4000, count);
        Assert.Equal(0, allocated, message: "Reader iteration should not allocate.");
    }

    [Fact]
    public void TomlDocument_Enumerate_NoAllocations()
    {
        using var document = TomlDocument.Parse(AllValueKinds);

        var allocated = GetMinimumAllocatedBytes(() => VisitAll(document.RootElement), out var checksum);

        Assert.NotEqual(0, checksum, message: "Sanity check: the enumeration should execute.");
        Assert.Equal(0, allocated, message: "Enumerating a document should not allocate.");
    }

    [Fact]
    public void TomlDocument_TryGetProperty_NoAllocations()
    {
        using var document = TomlDocument.Parse(AllValueKinds);

        var allocated = GetMinimumAllocatedBytes(() => LookUpProperties(document.RootElement), out var sum);

        Assert.Equal(1000L + 0xDEADBEEFL + 1 + 1 + 2 + 4, sum);
        Assert.Equal(0, allocated, message: "Looking up properties should not allocate.");
    }

    [Fact]
    public void TomlDocument_TryGetProperty_ManyKeys_NoAllocations()
    {
        var builder = new StringBuilder();
        for (var i = 0; i < 2000; i++)
        {
            builder.Append('k').Append(i).Append(" = ").Append(i).Append('\n');
        }

        using var document = TomlDocument.Parse(builder.ToString());
        var names = Enumerable.Range(0, 2000).Select(i => Encoding.UTF8.GetBytes("k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture))).ToArray();

        var allocated = GetMinimumAllocatedBytes(
            () =>
            {
                var sum = 0L;
                foreach (var name in names)
                {
                    if (document.RootElement.TryGetProperty(name, out var value))
                    {
                        sum += value.GetInt64();
                    }
                }

                return sum;
            },
            out var total);

        Assert.Equal(1999L * 2000 / 2, total);
        Assert.Equal(0, allocated, message: "Looking up properties should not allocate.");
    }

    [TomlPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [TomlDerivedType(typeof(PolymorphicItem), "d")]
    private abstract class PolymorphicItemBase
    {
        public List<int> Values { get; set; } = [];

        public string? Text { get; set; }
    }

    private sealed class PolymorphicItem : PolymorphicItemBase
    {
        public PolymorphicItemBase? Child { get; set; }
    }

    // The discriminator is looked up in the document: the value is not copied
    [Theory]
    [InlineData("type = 'd'\n", "")]
    [InlineData("", "type = 'd'\n")]
    public void Deserialize_Polymorphic_AllocatesLikeTheDerivedType(string prefix, string suffix)
    {
        var values = "Values = [" + string.Concat(Enumerable.Repeat("1,", 20_000)) + "]\n";
        var polymorphic = Encoding.UTF8.GetBytes(prefix + values + suffix);
        var notPolymorphic = Encoding.UTF8.GetBytes(values);

        var expected = GetMinimumAllocatedBytes(() => TomlSerializer.Deserialize<PolymorphicItem>(notPolymorphic)!.Values.Count, out _);
        var allocated = GetMinimumAllocatedBytes(() => TomlSerializer.Deserialize<PolymorphicItemBase>(polymorphic)!.Values.Count, out var count);

        Assert.Equal(20_000, count);
        Assert.InRange(allocated, 0, expected + 10_000);
    }

    // The text of a nested value was copied once per level
    [Fact]
    public void Deserialize_NestedPolymorphicValues_DoesNotCopyTheText()
    {
        const int Depth = 30;
        const int TextLength = 200_000;
        var toml = Encoding.UTF8.GetBytes("type = 'd'\nChild = " + string.Concat(Enumerable.Repeat("{ type = 'd', Child = ", Depth)) + "{ type = 'd', Text = '" + new string('x', TextLength) + "' }" + new string('}', Depth));

        var allocated = GetMinimumAllocatedBytes(
            () =>
            {
                var item = TomlSerializer.Deserialize<PolymorphicItemBase>(toml);
                while (item is PolymorphicItem { Child: { } child })
                {
                    item = child;
                }

                return item!.Text!.Length;
            },
            out var length);

        Assert.Equal(TextLength, length);

        // The string takes 2 bytes per character
        Assert.InRange(allocated, 0, TextLength * 3);
    }

    private static long ReadAllTokens(byte[] toml, Utf8TomlReaderOptions options)
    {
        Span<byte> buffer = stackalloc byte[256];
        var checksum = 0L;
        var reader = new Utf8TomlReader(toml, options);
        while (reader.Read())
        {
            checksum += (int)reader.TokenType + reader.TokenStartIndex;
            checksum += reader.TokenType switch
            {
                Utf8TomlTokenType.PropertyName or Utf8TomlTokenType.String or Utf8TomlTokenType.Comment => reader.CopyString(buffer),
                Utf8TomlTokenType.Integer => reader.GetInt64(),
                Utf8TomlTokenType.Float => double.IsFinite(reader.GetDouble()) ? 1 : 2,
                Utf8TomlTokenType.Boolean => reader.GetBoolean() ? 1 : 0,
                Utf8TomlTokenType.OffsetDateTime or Utf8TomlTokenType.LocalDateTime or Utf8TomlTokenType.LocalDate or Utf8TomlTokenType.LocalTime => reader.GetTomlDateTime().DateTime.Ticks % 1000,
                _ => 0,
            };
        }

        return checksum;
    }

    private static long CountTokens(byte[] toml)
    {
        var count = 0L;
        var reader = new Utf8TomlReader(toml);
        while (reader.Read())
        {
            count++;
        }

        return count;
    }

    private static long VisitAll(TomlElement element)
    {
        switch (element.ValueKind)
        {
            case TomlValueKind.Table:
                var tableChecksum = 1L;
                foreach (var property in element.EnumerateTable())
                {
                    tableChecksum += property.NameEquals("title"u8) ? 1 : 2;
                    tableChecksum += VisitAll(property.Value);
                }

                return tableChecksum;

            case TomlValueKind.Array:
                var arrayChecksum = 1L;
                foreach (var item in element.EnumerateArray())
                {
                    arrayChecksum += VisitAll(item);
                }

                return arrayChecksum;

            case TomlValueKind.String:
                return element.ValueEquals("first"u8) ? 1 : 2;

            case TomlValueKind.Integer:
                return element.GetInt64();

            case TomlValueKind.Float:
                return double.IsFinite(element.GetDouble()) ? 1 : 2;

            case TomlValueKind.Boolean:
                return element.GetBoolean() ? 1 : 0;

            default:
                return element.GetTomlDateTime().DateTime.Ticks % 1000;
        }
    }

    private static long LookUpProperties(TomlElement root)
    {
        var sum = 0L;
        if (root.TryGetProperty("integer"u8, out var integer))
        {
            sum += integer.GetInt64();
        }

        if (root.TryGetProperty("hexadecimal"u8, out var hexadecimal))
        {
            sum += hexadecimal.GetInt64();
        }

        if (root.TryGetProperty("dotted"u8, out var dotted) && dotted.TryGetProperty("key"u8, out var key) && key.TryGetProperty("quoted"u8, out var quoted))
        {
            sum += quoted.GetInt64();
        }

        if (root.TryGetProperty("table"u8, out var table) && table.TryGetProperty("sub"u8, out var sub) && sub.TryGetProperty("inline"u8, out var inline))
        {
            sum += inline.GetProperty("a"u8).GetInt64();
            sum += inline.GetProperty("b"u8).GetArrayLength();
        }

        if (root.TryGetProperty("array"u8, out var array) && array[3].TryGetProperty("four"u8, out var four))
        {
            sum += four.GetInt64();
        }

        if (root.TryGetProperty("missing"u8, out _))
        {
            sum += 1_000_000;
        }

        return sum;
    }

    // The first iteration warms up the code and the buffers rented from the shared ArrayPool. A gen2 GC caused by a test
    // running in parallel can trim that pool before a measured iteration, which then rents new buffers: the smallest of a
    // few measurements is the allocation of the iteration itself.
    private static long GetMinimumAllocatedBytes(Func<long> iterate, out long result)
    {
        result = iterate();

        var minimum = long.MaxValue;
        for (var attempt = 0; attempt < 5 && minimum > 0; attempt++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            result = iterate();
            minimum = Math.Min(minimum, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return minimum;
    }
}
