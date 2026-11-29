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
}
