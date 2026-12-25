using System.Numerics;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The binary form of the values serialized for storage (the values of the IndexedDB records)
public static partial class WebPlatformFuzzTargets
{
    // The versions, the tags of the values and of the platform objects, and the lengths
    private static byte[][] StructuredValueTokens => FuzzDictionary.Binary(
        "\u0001", "\u0000", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0009", "\u000A", "\u000B",
        "\u000A\u000C", "\u000A\u000D", "\u000A\u0002", "ÿÿÿÿ\u0007", "\u0080\u0001", "\u0000\u0000\u0000\u0000\u0000\u0000ð?");

    /// <summary>The encodings of the values of the tests of the encoding.</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetStructuredValueSeeds()
    {
        var bytes = new byte[] { 1, 2, 3 };
        var record = new ExportedRecord();
        var array = new object?[] { bytes, bytes, record, "\uD800", 1.5, new BigInteger(-12345678901234567L), true, null, UndefinedValue.Instance };
        record.Fields.Add(new("self", record));
        record.Fields.Add(new("items", array));
        yield return ("references", StructuredValueEncoding.Encode(new AgentSerializedValue(record)));

        var file = Dom.FileApi.File.Create([1, 2], "text/plain", "a.txt", 1234);
        var objects = new object?[]
        {
            new ExportedPlatformObject(Blob.Create([5, 6, 7], "application/octet-stream")),
            new ExportedPlatformObject(file),
            new ExportedPlatformObject(new FileList([file])),
            new ExportedPlatformObject(new DomException("message", "DataError")),
            new ExportedPlatformObject(new DomMatrix([1, 2, 3, 4, 5, 6])),
            new ExportedPlatformObject(new DomPointReadOnly(1, 2, 3, 4)),
            new ExportedPlatformObject(new DomQuad(new DomPointInit { X = 1 }, new DomPointInit { Y = 2 }, new DomPointInit(), new DomPointInit())),
            new ExportedPlatformObject(new ImageData(1, 1, [1, 2, 3, 4])),
        };
        yield return ("platform-objects", StructuredValueEncoding.Encode(new AgentSerializedValue(objects)));

        object? nested = null;
        for (var i = 0; i < 20; i++)
        {
            nested = new object?[] { nested };
        }

        yield return ("nested", StructuredValueEncoding.Encode(new AgentSerializedValue(nested)));

        // The common values: an object with shared and cyclic references, elements, a sparse array, a date and the primitives
        var date = new SerializedDate(1.5) { IsShared = true };
        var common = new SerializedProperties(isArray: false) { IsShared = true };
        var elements = new SerializedProperties(isArray: true) { Length = 6, Values = [date, common, "\uD800", new BigInteger(-5), UndefinedValue.Instance, null] };
        var sparse = new SerializedProperties(isArray: true) { Length = uint.MaxValue, Names = ["5", "name"], Values = [true, false] };
        common.Names = ["elements", "", "sparse", "date"];
        common.Values = [elements, 1.0, sparse, date];
        yield return ("common-value", StructuredValueEncoding.Encode(new AgentSerializedValue(common)));
        yield return ("common-value-elements", [2, 10, 2, 9, 1, 2, 65, 0, 3, 12, 1]);
        yield return ("array-too-long", [1, 8, 0xFF, 0xFF, 0xFF, 0xFF, 0x07, 1]);
        yield return ("file-system-handle", [1, 10, 13, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0xF0, 0xBF]);
    }

    /// <summary>
    /// Decodes a stored value: invalid bytes throw a <see cref="FormatException"/>, and the encoding of a decoded value
    /// decodes to a value that has the same encoding.
    /// </summary>
    [FuzzTarget("webplatform-structured-value")]
    [FuzzSeedSource(nameof(GetStructuredValueSeeds))]
    [FuzzDictionary(nameof(StructuredValueTokens))]
    public static void StructuredValue(ReadOnlySpan<byte> data)
    {
        AgentSerializedValue value;
        try
        {
            value = StructuredValueEncoding.Decode(data);
        }
        catch (FormatException)
        {
            return;
        }

        var encoded = StructuredValueEncoding.Encode(value);
        var reencoded = StructuredValueEncoding.Encode(StructuredValueEncoding.Decode(encoded));
        FuzzAssert.True(encoded.AsSpan().SequenceEqual(reencoded), $"The encoding of the value decoded from {Convert.ToHexString(data)} does not round-trip");
    }
}
