using System;
using System.Collections.Generic;
using System.Linq;
using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Tests;

public sealed class NewApiUntypedModelTests
{
    [Fact]
    public void DeserializeTomlTable_PreservesTableArraysAsTomlTableArray()
    {
        var toml = """
            [[statuses]]
            id = 1
            """;

        var table = TomlSerializer.Deserialize<TomlTable>(toml);

        Assert.NotNull(table);
        Assert.True(table!.TryGetValue("statuses", out var statuses));
        Assert.IsAssignableTo<TomlTableArray>(statuses);
        Assert.HasCount(1, (TomlTableArray)statuses!);
    }

    [Fact]
    public void DeserializeTomlTable_TableArrayChildTablesAttachToLastElement()
    {
        var toml = """
            [[statuses]]
            id = 1

            [statuses.metadata]
            result_type = "recent"
            """;

        var table = TomlSerializer.Deserialize<TomlTable>(toml);

        Assert.NotNull(table);
        Assert.True(table!.TryGetValue("statuses", out var statuses));
        Assert.IsAssignableTo<TomlTableArray>(statuses);
        var tableArray = (TomlTableArray)statuses!;
        Assert.HasCount(1, tableArray);
        Assert.True(tableArray[0].TryGetValue("metadata", out var metadata));
        Assert.IsAssignableTo<TomlTable>(metadata);
        Assert.Equal("recent", ((TomlTable)metadata!)["result_type"]!);
    }

    // A small table searches a list, and a large one a dictionary
    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void TomlTable_KeyValuePairContainsAndRemove_CompareValuesByEquality(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table[$"k{i}"] = (long)i;
        }

        ICollection<KeyValuePair<string, TomlNode>> collection = table;

        Assert.Contains(new KeyValuePair<string, TomlNode>("k0", 0L), collection);
        Assert.DoesNotContain(new KeyValuePair<string, TomlNode>("k0", 1L), collection);
        Assert.False(collection.Remove(new KeyValuePair<string, TomlNode>("k0", 1L)));
        Assert.True(collection.Remove(new KeyValuePair<string, TomlNode>("k0", 0L)));
        Assert.DoesNotContain("k0", table.Keys);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void TomlTable_NullKey_Throws(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table[$"k{i}"] = (long)i;
        }

        Assert.Throws<ArgumentNullException>(() => table.Add(null!, 1L));
        Assert.Throws<ArgumentNullException>(() => table[null!] = 1L);
        Assert.Throws<ArgumentNullException>(() => table[null!]);
        Assert.Throws<ArgumentNullException>(() => table.ContainsKey(null!));
        Assert.Throws<ArgumentNullException>(() => table.TryGetValue(null!, out _));
        Assert.Throws<ArgumentNullException>(() => table.Remove(null!));
        Assert.HasCount(count, table);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void TomlTable_AddFirst_KeepsEveryKeyReachable(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table[$"k{i}"] = (long)i;
        }

        table.AddFirst("first", -1L);

        Assert.Equal("first", table.Keys.First());
        Assert.HasCount(count + 1, table);
        Assert.Equal(-1L, table["first"]);
        for (var i = 0; i < count; i++)
        {
            Assert.Equal((long)i, table[$"k{i}"]);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void TomlTable_KeysAddedOrRemovedDuringAnEnumeration_StopIt(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table[$"k{i}"] = (long)i;
        }

        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var pair in table)
            {
                table["added"] = 1L;
            }
        });
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var pair in table)
            {
                table.Remove(pair.Key);
            }
        });
        Assert.Throws<InvalidOperationException>(() =>
        {
            foreach (var pair in table)
            {
                table.Clear();
            }
        });

        Assert.Empty(table);
        var enumerator = table.GetEnumerator();
        Assert.False(enumerator.MoveNext());
        Assert.False(enumerator.MoveNext());
    }

    [Theory]
    [InlineData(3)]
    [InlineData(100)]
    public void TomlTable_RemovingKeys_KeepsTheOrderOfTheOthers(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table.Add($"k{i}", (long)i);
        }

        Assert.True(table.Remove("k0"));
        Assert.True(table.Remove($"k{count - 1}"));
        table.AddFirst("first", -1L);
        table["last"] = -2L;

        var expected = new List<string> { "first" };
        for (var i = 1; i < count - 1; i++)
        {
            expected.Add($"k{i}");
        }

        expected.Add("last");
        Assert.Equal(expected, table.Select(pair => pair.Key).ToList());
        Assert.Equal(expected, table.Keys.ToList());
        Assert.Equal(-2L, table["last"]);
        Assert.Null(table["k0"]);
        Assert.All(table, pair => Assert.Same(table, pair.Value.Parent));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void TomlTable_FollowsTheDictionaryContract(int count)
    {
        var table = new TomlTable();
        for (var i = 0; i < count; i++)
        {
            table[$"k{i}"] = (long)i;
        }

        Assert.Throws<ArgumentNullException>(() => table["k0"] = null!);
        foreach (var pair in table)
        {
            table[pair.Key] = (long)pair.Value + 1;
        }

        Assert.Equal(1L, table["k0"]);
        Assert.True(table.Keys.IsReadOnly);
        Assert.True(table.Values.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => table.Keys.Add("x"));

        ICollection<KeyValuePair<string, TomlNode>> collection = table;
        Assert.Throws<ArgumentNullException>(() => collection.CopyTo(null!, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => collection.CopyTo(new KeyValuePair<string, TomlNode>[count], -1));
        Assert.Throws<ArgumentException>(() => collection.CopyTo(new KeyValuePair<string, TomlNode>[count], 1));
        var destination = new KeyValuePair<string, TomlNode>[count + 1];
        collection.CopyTo(destination, 1);
        Assert.Equal("k0", destination[1].Key);
    }

    [Fact]
    public void TomlTableArray_Null_IsNeverFound()
    {
        var array = new TomlTableArray { new TomlTable() };
        TomlTable? missing = null;

        Assert.DoesNotContain(missing!, array);
        Assert.Equal(-1, array.IndexOf(missing!));
        Assert.False(array.Remove(missing!));
        Assert.HasCount(1, array);
    }

    [Fact]
    public void TomlArray_Null_IsRejected()
    {
        var array = new TomlArray { 1L };

        Assert.Throws<ArgumentNullException>(() => array.Add(null!));
        Assert.Equal(-1, array.IndexOf(null!));
        Assert.False(array.Remove(null!));
        Assert.HasCount(1, array);
    }

    public static IEnumerable<object[]> ScalarValues()
    {
        yield return ["id", TomlValue.Create(Guid.Empty), "\"00000000-0000-0000-0000-000000000000\""];
        yield return ["char", TomlValue.Create('"'), "\"\\\"\""];
        yield return ["uri", TomlValue.Create(new Uri("https://example.com/a")), "\"https://example.com/a\""];
        yield return ["version", TomlValue.Create(new Version(1, 2, 3)), "\"1.2.3\""];
        yield return ["timespan", TomlValue.Create(new TimeSpan(0, 1, 2, 3, 450)), "01:02:03.45"];
        yield return ["nint", TomlValue.Create((nint)(-1)), "-1"];
        yield return ["nuint", TomlValue.Create((nuint)1), "1"];
        yield return ["int128", TomlValue.Create((Int128)long.MinValue), "-9223372036854775808"];
        yield return ["uint128", TomlValue.Create((UInt128)long.MaxValue), "9223372036854775807"];
        yield return ["half", TomlValue.Create((Half)1.5f), "1.5"];
        yield return ["enum", TomlValue.Create(DayOfWeek.Friday), "5"];
        yield return ["complex", TomlValue.Create(new System.Numerics.Complex(1.5, -2)), "{Real = 1.5, Imaginary = -2.0}"];
#if NET11_0_OR_GREATER
        yield return ["bfloat16", TomlValue.Create((System.Numerics.BFloat16)1.5f), "1.5"];
        yield return ["decimal32", TomlValue.Create((System.Numerics.Decimal32)1), "1.0"];
        yield return ["decimal64", TomlValue.Create(System.Numerics.Decimal64.NegativeInfinity), "-inf"];
        yield return ["decimal64inf", TomlValue.Create(System.Numerics.Decimal64.PositiveInfinity), "+inf"];
        yield return ["decimal64nan", TomlValue.Create(System.Numerics.Decimal64.NaN), "nan"];
        yield return ["decimal128", TomlValue.Create(System.Numerics.Decimal128.Parse("1.50", System.Globalization.CultureInfo.InvariantCulture)), "1.50"];
        yield return ["complexDouble", TomlValue.Create(new System.Numerics.Complex<double>((double)1, (double)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexSingle", TomlValue.Create(new System.Numerics.Complex<float>((float)1, (float)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexHalf", TomlValue.Create(new System.Numerics.Complex<Half>((Half)1, (Half)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexBFloat16", TomlValue.Create(new System.Numerics.Complex<System.Numerics.BFloat16>((System.Numerics.BFloat16)1, (System.Numerics.BFloat16)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexDecimal32", TomlValue.Create(new System.Numerics.Complex<System.Numerics.Decimal32>((System.Numerics.Decimal32)1, (System.Numerics.Decimal32)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexDecimal64", TomlValue.Create(new System.Numerics.Complex<System.Numerics.Decimal64>((System.Numerics.Decimal64)1, (System.Numerics.Decimal64)2)), "{Real = 1.0, Imaginary = 2.0}"];
        yield return ["complexDecimal128", TomlValue.Create(new System.Numerics.Complex<System.Numerics.Decimal128>((System.Numerics.Decimal128)1, (System.Numerics.Decimal128)2)), "{Real = 1.0, Imaginary = 2.0}"];
#endif
    }

    [Theory]
    [MemberData(nameof(ScalarValues))]
    public void ToTomlString_ScalarTypes_LikeTheSerializer(string key, TomlValue value, string expected)
    {
        Assert.Equal(expected, value.ToTomlString());

        var table = new TomlTable { [key] = value };
        Assert.Equal(key + " = " + expected + "\n", table.ToTomlString());
        Assert.True(TomlNode.DeepEquals(TomlTable.Parse(TomlSerializer.Serialize(table)), TomlTable.Parse(table.ToTomlString())));
    }

    private enum LargeEnum : ulong
    {
        Max = ulong.MaxValue,
    }

    [Serialization.TomlConverter(typeof(Serialization.TomlStringEnumConverter))]
    private enum ConvertedEnum
    {
        Value,
    }

    [Fact]
    public void ToTomlString_UnsupportedValues_Throw()
    {
        Assert.Throws<TomlException>(() => TomlValue.Create(Int128.MaxValue).ToTomlString());
        Assert.Throws<TomlException>(() => TomlValue.Create(UInt128.MaxValue).ToTomlString());
        Assert.Throws<TomlException>(() => TomlValue.Create(TimeSpan.FromDays(1)).ToTomlString());
        Assert.Throws<TomlException>(() => TomlValue.Create(LargeEnum.Max).ToTomlString());
        Assert.Throws<TomlException>(() => TomlValue.Create(ConvertedEnum.Value).ToTomlString());
        Assert.Throws<TomlException>(() => TomlValue.Create(new object()).ToTomlString());
    }

    [Fact]
    public void ToTomlString_InlineTable_WritesADocument()
    {
        var table = new TomlTable(inline: true) { ["x"] = 1, ["y"] = new TomlTable(inline: true) { ["z"] = 2 } };
        Assert.Equal("x = 1\ny = {z = 2}\n", table.ToTomlString());
        Assert.Equal("x = 1\ny = {z = 2}\n", table.ToString());
        Assert.Equal("", new TomlTable(inline: true).ToTomlString());

        var document = TomlTable.Parse("child = {x = 1}");
        Assert.Equal("x = 1\n", document["child"]!.ToTomlString());
        Assert.Equal("child = {x = 1}\n", document.ToTomlString());
    }

    // Like TomlSerializer, a table that has only sub-tables gets no header: theirs define it
    [Theory]
    [InlineData("[a]\n[a.b]\nx = 1\n", "[a.b]\nx = 1\n")]
    [InlineData("[a]\n[a.b]\n[a.b.c]\nx = 1\n[a.b.d]\ny = 2\n", "[a.b.c]\nx = 1\n[a.b.d]\ny = 2\n")]
    [InlineData("[a]\n[[a.items]]\nx = 1\n", "[[a.items]]\nx = 1\n")]
    [InlineData("[a]\n[a.b]\n", "[a.b]\n")]
    [InlineData("[a]\nitems = []\n[a.b]\nx = 1\n", "[a]\nitems = []\n[a.b]\nx = 1\n")]
    [InlineData("[a]\nc = {}\n[a.b]\nx = 1\n", "[a]\nc = {}\n[a.b]\nx = 1\n")]
    [InlineData("[[items]]\n[items.meta]\n[items.meta.author]\nname = 'Alice'\n", "[[items]]\n[items.meta.author]\nname = \"Alice\"\n")]
    public void ToTomlString_OmitsTheHeadersOfImplicitSuperTables(string toml, string expected)
    {
        var table = TomlTable.Parse(toml);

        Assert.Equal(expected, table.ToTomlString());
        Assert.True(TomlNode.DeepEquals(table, TomlTable.Parse(table.ToTomlString())));
    }

    [Theory]
    [InlineData("a", "$.a")]
    [InlineData("", "$[\"\"]")]
    [InlineData("a b", "$[\"a b\"]")]
    [InlineData("a\"b", "$[\"a\\\"b\"]")]
    [InlineData("a\\b", "$[\"a\\\\b\"]")]
    [InlineData("line\nbreak\r\t\b\f", "$[\"line\\nbreak\\r\\t\\b\\f\"]")]
    [InlineData("\0\u001B\u007F\u0085", "$[\"\\u0000\\u001B\\u007F\\u0085\"]")]
    [InlineData("\u00E9", "$[\"\u00E9\"]")]
    public void GetPath_EscapesKeys(string key, string expected)
    {
        var table = new TomlTable { [key] = 1 };
        Assert.Equal(expected, table[key]!.GetPath());
    }

    [Fact]
    public void TomlValue_FloatEquality_IsAnEquivalenceRelation()
    {
        TomlValue[] equalValues =
        [
            TomlValue.Create(0.1m),
            TomlValue.Create(0.1d),
            TomlValue.Create(0.1f),
            TomlValue.Create(0.1000000000000000000000000001m),
        ];
        foreach (var a in equalValues)
        {
            foreach (var b in equalValues)
            {
                Assert.True(a.Equals(b));
                Assert.Equal(a.GetHashCode(), b.GetHashCode());
            }
        }

        Assert.False(TomlValue.Create(0.1d).Equals(TomlValue.Create((double)0.1f)));
        Assert.False(TomlValue.Create(1d).Equals(TomlValue.Create(1)));
        Assert.True(TomlValue.Create(float.NaN).Equals(TomlValue.Create(double.NaN)));
        Assert.True(TomlValue.Create(float.NegativeInfinity).Equals(TomlValue.Create(double.NegativeInfinity)));
        Assert.True(TomlValue.Create(-0.0m).Equals(TomlValue.Create(0d)));
        Assert.Equal(TomlValue.Create(-0.0f).GetHashCode(), TomlValue.Create(0m).GetHashCode());
    }

    [Theory]
    [InlineData(0.1f)]
    [InlineData(float.Epsilon)]
    [InlineData(float.MaxValue)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    public void DeepEquals_Float_AfterRoundTrip(float value)
    {
        var table = new TomlTable { ["x"] = value };
        Assert.True(TomlNode.DeepEquals(table, TomlTable.Parse(table.ToTomlString())));
    }

    [Fact]
    public void DeepEquals_Decimal_AfterRoundTrip()
    {
        foreach (var value in new[] { 0.1m, decimal.MaxValue, decimal.MinValue, 0.3333333333333333333333333333m, 1234567890.123456789m, -0.0m })
        {
            var table = new TomlTable { ["x"] = value };
            Assert.True(TomlNode.DeepEquals(table, TomlTable.Parse(table.ToTomlString())));
        }
    }

    // The table is compared to a list: the lookups use an index past a few keys, which the removals keep up to date
    [Theory]
    [InlineData(1, 6)]
    [InlineData(2, 14)]
    [InlineData(3, 200)]
    public void Table_AddAndRemove_KeepsTheOrderAndFindsTheKeys(int seed, int keyCount)
    {
#pragma warning disable CA5394 // Random is an insecure random number generator
        var random = new Random(seed);
        var table = new TomlTable();
        var expected = new List<KeyValuePair<string, long>>();
        for (var i = 0; i < 5000; i++)
        {
            var key = "k" + random.Next(keyCount);
            var index = expected.FindIndex(pair => pair.Key == key);
            Assert.Equal(index >= 0, table.ContainsKey(key));
            switch (random.Next(5))
            {
                case 0 or 1:
                    Assert.Equal(index >= 0, table.Remove(key));
                    if (index >= 0)
                    {
                        expected.RemoveAt(index);
                    }

                    break;

                case 2 when index < 0:
                    table.Add(key, i);
                    expected.Add(new(key, i));
                    break;

                case 3 when i % 500 == 0:
                    table.Clear();
                    expected.Clear();
                    break;

                case 4 when i % 100 == 0:
                    table = (TomlTable)table.DeepClone();
                    break;

                default:
                    table[key] = i;
                    if (index >= 0)
                    {
                        expected[index] = new(key, i);
                    }
                    else
                    {
                        expected.Add(new(key, i));
                    }

                    break;
            }

            if (i % 50 == 0)
            {
                Assert.Equal(expected, table.Select(pair => new KeyValuePair<string, long>(pair.Key, pair.Value.GetValue<long>())));
                foreach (var pair in expected)
                {
                    Assert.Equal(pair.Value, table[pair.Key]!.GetValue<long>());
                }
            }
        }
#pragma warning restore CA5394
    }

    // It took 40 seconds when each removal rebuilt the index of the table
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Table_RemoveEveryKey(bool fromTheEnd)
    {
        const int Count = 50_000;
        var table = new TomlTable();
        for (var i = 0; i < Count; i++)
        {
            table.Add("k" + i, i);
        }

        for (var i = 0; i < Count; i++)
        {
            Assert.True(table.Remove("k" + (fromTheEnd ? Count - 1 - i : i)));
        }

        Assert.Empty(table);
    }
}
