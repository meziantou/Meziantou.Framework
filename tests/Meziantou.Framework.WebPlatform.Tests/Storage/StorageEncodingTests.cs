using System.Numerics;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Storage;

/// <summary>The encodings of the keys (<see cref="IdbKey"/>) and of the values serialized for storage (<see cref="StructuredValueEncoding"/>).</summary>
public sealed class StorageEncodingTests
{
    private static readonly IdbKey[] SortedKeys =
    [
        IdbKey.FromNumber(double.NegativeInfinity),
        IdbKey.FromNumber(-1e300),
        IdbKey.FromNumber(-1),
        IdbKey.FromNumber(-double.Epsilon),
        IdbKey.FromNumber(0),
        IdbKey.FromNumber(double.Epsilon),
        IdbKey.FromNumber(1),
        IdbKey.FromNumber(1.5),
        IdbKey.FromNumber(double.PositiveInfinity),
        IdbKey.FromDate(-1),
        IdbKey.FromDate(0),
        IdbKey.FromDate(1e12),
        IdbKey.FromString(""),
        IdbKey.FromString("\0"),
        IdbKey.FromString("\0\0"),
        IdbKey.FromString("\u0001"),
        IdbKey.FromString("a"),
        IdbKey.FromString("a\0"),
        IdbKey.FromString("ab"),
        IdbKey.FromString("ÿ"),
        IdbKey.FromString("Ā"),
        IdbKey.FromString("\uD800"),
        IdbKey.FromString("￿"),
        IdbKey.FromBinary([]),
        IdbKey.FromBinary([0]),
        IdbKey.FromBinary([0, 0]),
        IdbKey.FromBinary([0, 255]),
        IdbKey.FromBinary([1]),
        IdbKey.FromBinary([255]),
        IdbKey.FromArray([]),
        IdbKey.FromArray([IdbKey.FromNumber(1)]),
        IdbKey.FromArray([IdbKey.FromNumber(1), IdbKey.FromNumber(2)]),
        IdbKey.FromArray([IdbKey.FromString("a")]),
        IdbKey.FromArray([IdbKey.FromArray([])]),
    ];

    [Fact]
    public void Keys_ByteOrderIsTheKeyOrder()
    {
        for (var i = 0; i < SortedKeys.Length; i++)
        {
            for (var j = 0; j < SortedKeys.Length; j++)
            {
                Assert.Equal(Math.Sign(i.CompareTo(j)), IdbKey.Compare(SortedKeys[i].Encode(), SortedKeys[j].Encode()));
            }
        }
    }

    [Fact]
    public void Keys_RoundTrip()
    {
        foreach (var key in SortedKeys)
        {
            var decoded = IdbKey.Decode(key.Encode());
            Assert.Equal(key.ToString(), decoded.ToString());
            Assert.Equal(key, decoded);
        }
    }

    [Fact]
    public void Keys_DeeplyNestedArrays_RoundTrip()
    {
        const int Depth = 100_000;
        var key = IdbKey.FromNumber(1);
        for (var i = 0; i < Depth; i++)
        {
            key = IdbKey.FromArray([IdbKey.FromString("a"), key]);
        }

        var encoded = key.Encode();
        var decoded = IdbKey.Decode(encoded);
        Assert.Equal(key, decoded);
        Assert.Equal(encoded, decoded.Encode());

        var text = decoded.ToString();
        Assert.Equal(string.Concat(Enumerable.Repeat("[\"a\", ", Depth)) + "1" + new string(']', Depth), text);

        var value = Assert.IsType<object?[]>(DotNetIndexedDBValueOperations.Instance.ConvertToValue(decoded));
        for (var i = 1; i < Depth; i++)
        {
            Assert.Equal("a", value[0]);
            value = Assert.IsType<object?[]>(value[1]);
        }

        Assert.Equal(new object?[] { "a", 1d }, value);
    }

    [Fact]
    public void Keys_ListsNestedTooDeeply_AreNotValidKeys()
    {
        object?[] list = [1];
        for (var i = 1; i < IdbKey.MaximumDepth; i++)
        {
            list = [list];
        }

        Assert.NotNull(DotNetIndexedDBValueOperations.Instance.ConvertToKey(list));
        Assert.Null(DotNetIndexedDBValueOperations.Instance.ConvertToKey(new object?[] { list }));

        var cyclic = new List<object?>();
        cyclic.Add(cyclic);
        Assert.Null(DotNetIndexedDBValueOperations.Instance.ConvertToKey(cyclic));
    }

    [Fact]
    public void Keys_NegativeZeroIsZero()
    {
        Assert.Equal(IdbKey.FromNumber(0), IdbKey.FromNumber(-0.0));
        Assert.True(double.IsPositive(IdbKey.Decode(IdbKey.FromNumber(-0.0).Encode()).Number));
    }

    [Fact]
    public void Keys_InvalidBytes_ThrowFormatException()
    {
        Assert.Throws<FormatException>(() => IdbKey.Decode([]));
        Assert.Throws<FormatException>(() => IdbKey.Decode([0x10, 1, 2]));
        Assert.Throws<FormatException>(() => IdbKey.Decode([0x30, 0, 1]));
        Assert.Throws<FormatException>(() => IdbKey.Decode([0x50]));
        Assert.Throws<FormatException>(() => IdbKey.Decode([0x99]));
    }

    [Fact]
    public void Values_RoundTripWithSharedAndCyclicReferences()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var record = new ExportedRecord();
        var array = new object?[] { bytes, bytes, record, "\uD800", 1.5, new BigInteger(-12345678901234567L), true, null, UndefinedValue.Instance };
        record.Fields.Add(new("self", record));
        record.Fields.Add(new("items", array));

        var decoded = StructuredValueEncoding.Decode(StructuredValueEncoding.Encode(new AgentSerializedValue(record)));
        var root = Assert.IsType<ExportedRecord>(decoded.Root);
        Assert.Same(root, root.Fields[0].Value);
        var items = Assert.IsType<object?[]>(root.Fields[1].Value);
        Assert.Equal(bytes, Assert.IsType<byte[]>(items[0]));
        Assert.Same(items[0], items[1]);
        Assert.Same(root, items[2]);
        Assert.Equal("\uD800", items[3]);
        Assert.Equal(1.5, items[4]);
        Assert.Equal(new BigInteger(-12345678901234567L), items[5]);
        Assert.Equal(true, items[6]);
        Assert.Null(items[7]);
        Assert.Same(UndefinedValue.Instance, items[8]);
    }

    [Fact]
    public void Values_RoundTripThePlatformObjects()
    {
        var file = Meziantou.Framework.WebPlatform.Dom.FileApi.File.Create([1, 2], "text/plain", "a.txt", 1234);
        var objects = new object?[]
        {
            new ExportedPlatformObject(Blob.Create([5, 6, 7], "application/octet-stream")),
            new ExportedPlatformObject(file),
            new ExportedPlatformObject(new DomException("message", "DataError")),
            new ExportedPlatformObject(new DomMatrix([1, 2, 3, 4, 5, 6])),
            new ExportedPlatformObject(new DomPointReadOnly(1, 2, 3, 4)),
        };

        var decoded = Assert.IsType<object?[]>(StructuredValueEncoding.Decode(StructuredValueEncoding.Encode(new AgentSerializedValue(objects))).Root);
        var blob = Assert.IsType<Blob>(Assert.IsType<ExportedPlatformObject>(decoded[0]).Value);
        Assert.Equal([5, 6, 7], blob.Data.ToArray());
        Assert.Equal("application/octet-stream", blob.Type);
        var decodedFile = Assert.IsType<Meziantou.Framework.WebPlatform.Dom.FileApi.File>(Assert.IsType<ExportedPlatformObject>(decoded[1]).Value);
        Assert.Equal(("a.txt", 1234L, "text/plain"), (decodedFile.Name, decodedFile.LastModified, decodedFile.Type));
        var exception = Assert.IsType<DomException>(Assert.IsType<ExportedPlatformObject>(decoded[2]).Value);
        Assert.Equal(("message", "DataError"), (exception.Message, exception.Name));
        var matrix = Assert.IsType<DomMatrix>(Assert.IsType<ExportedPlatformObject>(decoded[3]).Value);
        Assert.Equal((true, 5.0, 6.0), (matrix.Is2D, matrix.E, matrix.F));
        var point = Assert.IsType<DomPointReadOnly>(Assert.IsType<ExportedPlatformObject>(decoded[4]).Value);
        Assert.Equal((1.0, 2.0, 3.0, 4.0), (point.X, point.Y, point.Z, point.W));
    }

    [Fact]
    public void Values_UnsupportedFormat_ThrowFormatException()
    {
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 0]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([1, 11, 5]));
    }

    [Fact]
    public void CommonValues_RoundTrip()
    {
        var date = new SerializedDate(1.5) { IsShared = true };
        var root = new SerializedProperties(isArray: false) { IsShared = true };
        var elements = new SerializedProperties(isArray: true) { Length = 3, Values = [date, "\uD800", root] };
        var array = new SerializedProperties(isArray: true) { Length = uint.MaxValue, Names = ["5", "name"], Values = [null, UndefinedValue.Instance] };
        root.Names = ["elements", "", "array", "date", "last"];
        root.Values = [elements, true, array, date, new BigInteger(-5)];

        var encoded = StructuredValueEncoding.Encode(new AgentSerializedValue(root));
        var decoded = Assert.IsType<SerializedProperties>(StructuredValueEncoding.Decode(encoded).Root);
        Assert.Equal(encoded, StructuredValueEncoding.Encode(new AgentSerializedValue(decoded)));
        Assert.Equal(["elements", "", "array", "date", "last"], decoded.Names!);
        Assert.False(decoded.IsArray);
        var decodedElements = Assert.IsType<SerializedProperties>(decoded.Values[0]);
        Assert.True(decodedElements.IsArray);
        Assert.Null(decodedElements.Names);
        Assert.Equal(3u, decodedElements.Length);
        Assert.Equal(1.5, Assert.IsType<SerializedDate>(decodedElements.Values[0]).TimeValue);
        Assert.Equal("\uD800", decodedElements.Values[1]);
        Assert.Same(decoded, decodedElements.Values[2]);
        Assert.Equal(true, decoded.Values[1]);
        var decodedArray = Assert.IsType<SerializedProperties>(decoded.Values[2]);
        Assert.Equal(uint.MaxValue, decodedArray.Length);
        Assert.Equal(["5", "name"], decodedArray.Names!);
        Assert.Null(decodedArray.Values[0]);
        Assert.Same(UndefinedValue.Instance, decodedArray.Values[1]);
        Assert.Same(decodedElements.Values[0], decoded.Values[3]);
        Assert.Equal(new BigInteger(-5), decoded.Values[4]);
    }

    [Fact]
    public void CommonValues_FormatIsStable()
    {
        // The storages contain these bytes
        var root = new SerializedProperties(isArray: false)
        {
            Names = ["a", "b"],
            Values =
            [
                new SerializedProperties(isArray: true) { Length = 5, Values = [UndefinedValue.Instance, null, false, true, new BigInteger(5)] },
                new SerializedProperties(isArray: true) { Length = 2, Names = ["1"], Values = [new SerializedDate(1)] },
            ],
        };
        byte[] expected =
        [
            2, 9, 2,
            2, (byte)'a', 0, 10, 5, 1, 2, 3, 4, 7, 1, 5,
            2, (byte)'b', 0, 11, 0, 0, 0, 0, 0, 0, 0, 0x40, 1, 2, (byte)'1', 0, 8, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F,
        ];
        Assert.Equal(expected, StructuredValueEncoding.Encode(new AgentSerializedValue(root)));

        root = Assert.IsType<SerializedProperties>(StructuredValueEncoding.Decode([2, 9, 2, 2, (byte)'n', 0, 5, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F, 2, (byte)'s', 0, 6, 2, (byte)'x', 0]).Root);
        Assert.Equal(["n", "s"], root.Names!);
        Assert.Equal([1.0, "x"], root.Values);
        root = Assert.IsType<SerializedProperties>(StructuredValueEncoding.Decode([2, 10, 1, 12, 0]).Root);
        Assert.Same(root, root.Values[0]);
    }

    [Fact]
    public void CommonValues_InvalidBytes_ThrowFormatException()
    {
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([3, 9, 0]));

        // The root is a primitive or a reference to nothing
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 1]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 12, 0]));

        // An unknown tag, a reference to a later object, too many items, trailing bytes and an invalid array length
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 10, 1, 13]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 10, 1, 12, 1]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 10, 0xFF, 0xFF, 0xFF, 0xFF, 0x07, 1]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 9, 0, 0]));
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([2, 11, 0, 0, 0, 0, 0, 0, 0xF0, 0xBF, 0]));
    }

    [Fact]
    public void CommonValues_NestedDeeply_RoundTrip()
    {
        const int Depth = 1_000_000;
        object? value = null;
        for (var i = 0; i < Depth; i++)
        {
            value = new SerializedProperties(isArray: true) { Length = 2, Values = [value, 1.0] };
        }

        value = StructuredValueEncoding.Decode(StructuredValueEncoding.Encode(new AgentSerializedValue(value))).Root;
        var depth = 0;
        for (; value is SerializedProperties node; value = node.Values[0])
        {
            depth++;
        }

        Assert.Equal(Depth, depth);
    }

    [Fact]
    public void Values_RecordsNestedDeeply_RoundTrip()
    {
        const int Depth = 1_000_000;
        var record = new ExportedRecord();
        for (var i = 0; i < Depth; i++)
        {
            var parent = new ExportedRecord();
            parent.Fields.Add(new("p", new object?[] { new object?[] { "0", record } }));
            record = parent;
        }

        var decoded = StructuredValueEncoding.Decode(StructuredValueEncoding.Encode(new AgentSerializedValue(record))).Root;
        var depth = 0;
        for (var current = Assert.IsType<ExportedRecord>(decoded); current.Fields.Count > 0; depth++)
        {
            Assert.Equal("p", current.Fields[0].Key);
            current = (ExportedRecord)((object?[])((object?[])current.Fields[0].Value!)[0]!)[1]!;
        }

        Assert.Equal(Depth, depth);
    }

    [Fact]
    public void Values_InvalidLengthsAndNesting_ThrowFormatException()
    {
        // An array of int.MaxValue items, which the remaining bytes cannot hold
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([1, 8, 0xFF, 0xFF, 0xFF, 0xFF, 0x07, 1]));

        // A record of 1000 fields
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode([1, 9, 0xE8, 0x07, 0, 1]));

        // A file system handle whose path has -1, 1e9 or 0.5 names
        foreach (var count in new[] { -1, 1e9, 0.5, double.NaN })
        {
            var bytes = new byte[] { 1, 10, 13, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
            System.Buffers.Binary.BinaryPrimitives.WriteDoubleLittleEndian(bytes.AsSpan(6), count);
            Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode(bytes));
        }

        // Arrays of one item nested a million times
        var nested = new byte[1 + (2 * 1_000_000) + 1];
        nested[0] = 1;
        for (var i = 0; i < 1_000_000; i++)
        {
            nested[1 + (2 * i)] = 8;
            nested[2 + (2 * i)] = 1;
        }

        nested[^1] = 1;
        Assert.Throws<FormatException>(() => StructuredValueEncoding.Decode(nested));

        // The arrays nested less deeply round-trip
        object? value = null;
        for (var i = 0; i < 1000; i++)
        {
            value = new object?[] { value };
        }

        var decoded = StructuredValueEncoding.Decode(StructuredValueEncoding.Encode(new AgentSerializedValue(value)));
        Assert.IsType<object?[]>(decoded.Root);
    }
}
