using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Fuzz;

/// <summary>
/// The reflection-based serializer and the source-generated one read the same objects from a document, whatever the
/// order, the case, the duplicates or the spelling of the keys and of the scalars, or report the same error at the same
/// position. What they read is written back to YAML that reads back to the same objects, and the UTF-8 overloads write
/// the UTF-8 bytes of the text. The other overloads of the generated metadata (text reader, stream, UTF-8 bytes,
/// explicit type, type information, Try methods) read the same objects as the text, or report the same error.
/// </summary>
internal static class YamlTypedFuzzTarget
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static readonly string[] Tokens =
    [
        "Name", "Count", "Total", "Price", "Ratio", "Enabled", "CreatedAt", "Optional", "Child", "Tags", "Children", "Metadata", "Sku", "Quantity", "UnitPrice",
        "Scores", "Levels", "Stock", "Lines", "Single", "Half", "Color", "Small", "Pair", "Key", "Value", "Text", "TextRatio", "Flags", "FlagKeys", "can-read", "can-write", "Delete", "Tuple", "Item1", "Item2", "Green", "256", "!!str ", "!!int ", "name", "COUNT", "<<", "&a ", "*a", "null", "~", "true", "True", "false", "0x1F", "0o17", "0b101", "1_000", "+5", "-0", "1.5e3", ".5", ".inf", "-.inf", ".nan",
        "2024-01-01T00:00:00.0000000Z", "2024-01-01T00:00:00.0000000", "2024-01-01T00:00:00.0000000+02:00", "2024-01-01", "9223372036854775808", "\"", "'", ": ", "- ", "{", "}", "[", "]", ", ", "\n", "  ",
        "Shape", "Shapes", "Label", "Radius", "Side", "Inner", "Sides", "Animal", "Volume", "Tiny", "Vehicle", "Wheels", "Model", "Gears", "Plugin", "Id", "Channels", "Width", "Closed", "Extensible", "NodeExtensible", "Required", "Note",
        "Constructed", "Confined", "Role", "Level", "Items", "Computed", "Delay", "Guid", "Duration", "Date", "Time", "Offset", "Uri", "Version", "Char", "Rune", "ImmutableArray", "ImmutableList", "ImmutableSet", "FrozenSet", "FrozenDictionary", "FrozenIntDictionary", "Queue", "Stack", "Bag",
        "Node", "NodeMapping", "Union", "$type", "kind", "circle", "square", "3", "dog", "puppy", "audio", "TypedClosedCircle", "TypedClosedSquare", "!square", "!dog", "!puppy", "!bike", "!car", "!audio", "!!binary ", "!!map ", "!!seq ", "!local ",
        "0f8fad5b-d9cb-469f-a165-70867728950e", "{0f8fad5b-d9cb-469f-a165-70867728950e}", "1.02:03:04.5000000", "-00:00:01", "23:59:59.9999999", "2024-02-29", "0001-01-01", "9999-12-31", "+05:30", "https://example.com/a?b=c#d", "relative/path", "1.2.3.4", "\\U0001F600", "\\uD800",
    ];

    // The number of entries must not change: the first byte of the seeds and of the regressions picks one. Every entry
    // sets the polymorphism options, as the payload has a polymorphic type whose derived types are only registered there
    // (and on TypedFuzzContext, for the source generator)
    private static readonly YamlSerializerOptions[] Options =
    [
        new() { MaxDepth = 64, PolymorphismOptions = CreatePolymorphismOptions() },
        new() { MaxDepth = 64, DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins, PolymorphismOptions = CreatePolymorphismOptions(YamlTypeDiscriminatorStyle.Tag) },
        new() { MaxDepth = 64, DuplicateKeyHandling = YamlDuplicateKeyHandling.FirstWins, PolymorphismOptions = CreatePolymorphismOptions(unknownDerivedTypeHandling: YamlUnknownDerivedTypeHandling.FallBackToBase, typeDiscriminatorPropertyName: "kind") },
        new() { MaxDepth = 64, PropertyNameCaseInsensitive = true, PolymorphismOptions = CreatePolymorphismOptions(YamlTypeDiscriminatorStyle.Both) },
        new() { MaxDepth = 64, Schema = YamlSchemaKind.Failsafe, PolymorphismOptions = CreatePolymorphismOptions() },
        new() { MaxDepth = 64, Schema = YamlSchemaKind.Json, DuplicateKeyHandling = YamlDuplicateKeyHandling.LastWins, PolymorphismOptions = CreatePolymorphismOptions() },
        new() { MaxDepth = 64, MappingOrder = YamlMappingOrderPolicy.Sorted, UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow, PolymorphismOptions = CreatePolymorphismOptions(YamlTypeDiscriminatorStyle.Both, YamlUnknownDerivedTypeHandling.FallBackToBase) },
        new() { MaxDepth = 64, UseSchema = true, PolymorphismOptions = CreatePolymorphismOptions() },
    ];

    private static YamlPolymorphismOptions CreatePolymorphismOptions(
        YamlTypeDiscriminatorStyle discriminatorStyle = YamlTypeDiscriminatorStyle.Property,
        YamlUnknownDerivedTypeHandling unknownDerivedTypeHandling = YamlUnknownDerivedTypeHandling.Fail,
        string typeDiscriminatorPropertyName = "$type")
    {
        var options = new YamlPolymorphismOptions
        {
            DiscriminatorStyle = discriminatorStyle,
            UnknownDerivedTypeHandling = unknownDerivedTypeHandling,
            TypeDiscriminatorPropertyName = typeDiscriminatorPropertyName,
        };

        options.DerivedTypeMappings.Add(typeof(TypedPlugin),
        [
            new YamlDerivedType(typeof(TypedAudioPlugin), "audio") { Tag = "!audio" },
            new YamlDerivedType(typeof(TypedVideoPlugin), 2),
        ]);
        return options;
    }

    private static bool HasExtensionKeysThatDifferByCase(TypedPayload payload)
    {
        return HasDuplicate(payload.Extensible?.Extra?.Keys) ||
            HasDuplicate(payload.Confined?.Extra?.Keys) ||
            HasDuplicate(payload.NodeExtensible?.Extra?.Select(static entry => (entry.Key as YamlValue)?.Value).OfType<string>());

        static bool HasDuplicate(IEnumerable<string>? keys)
            => keys is not null && keys.GroupBy(static key => key, StringComparer.OrdinalIgnoreCase).Any(static group => group.Skip(1).Any());
    }

    [FuzzTarget("yaml-deserialize-typed")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    public static void Run(byte optionsIndex, string yaml)
    {
        var options = FuzzReader.Pick(Options, optionsIndex);
        var context = new TypedFuzzContext(options);

        var reflection = Read(() => YamlSerializer.Deserialize<TypedPayload>(yaml, options));
        var generated = Read(() => YamlSerializer.Deserialize<TypedPayload>(yaml, context));
        AssertSameResult(reflection, generated, options, "The reflection-based and the source-generated serializers");

        // A lone surrogate in the input, which UTF-8 cannot encode, can be in a part that the serializer skips (an
        // unmapped member)
        var utf8 = TryGetUtf8(yaml);
        AssertContextOverloads(yaml, utf8, context, generated, options);
        if (reflection.Value is null || generated.Value is null)
        {
            return;
        }

        AssertConfined(reflection.Value.Confined, generated.Value.Confined);

        var written = Write(reflection.Value, options)!;

        // The UTF-8 bytes read the same values as the text, and the UTF-8 overloads write the bytes of the text
        if (utf8 is not null)
        {
            FuzzAssert.Equal(written, Write(Read(() => YamlSerializer.Deserialize<TypedPayload>(utf8, options)).Value, options), "The text and the UTF-8 bytes read different values");
        }

        if (written.StartsWith(TagErrorPrefix, StringComparison.Ordinal))
        {
            // Only a directive gives such a tag: the verbatim form of the input is a local tag or a URI
            FuzzAssert.True(yaml.Contains("%TAG", StringComparison.Ordinal), $"A tag that does not come from a directive cannot be written: {written}");
            AssertCannotWriteTag(() => YamlSerializer.SerializeToUtf8Bytes(reflection.Value, options), "SerializeToUtf8Bytes");
            AssertCannotWriteTag(() => YamlSerializer.Serialize(generated.Value, context), "Serialize with the generated metadata");
            return;
        }

        AssertUtf8(written, YamlSerializer.SerializeToUtf8Bytes(reflection.Value, options), "SerializeToUtf8Bytes");
        AssertUtf8(YamlSerializer.Serialize(generated.Value, context), YamlSerializer.SerializeToUtf8Bytes(generated.Value, context), "SerializeToUtf8Bytes with the generated metadata");
        using (var writer = new StringWriter { NewLine = "\r\n" })
        {
            YamlSerializer.Serialize(writer, reflection.Value, options);
            FuzzAssert.Equal(written.Replace("\n", "\r\n", StringComparison.Ordinal), writer.ToString(), "The new line of the writer changes more than the line breaks");
        }

        using (var stream = new MemoryStream())
        {
            YamlSerializer.Serialize(stream, reflection.Value, options);
            AssertUtf8(written, stream.ToArray(), "The Stream overload");
        }

        TypedPayload? reloaded;
        try
        {
            reloaded = YamlSerializer.Deserialize<TypedPayload>(written, options);
        }
        catch (YamlException) when (options is { PropertyNameCaseInsensitive: true, DuplicateKeyHandling: YamlDuplicateKeyHandling.Error } && HasExtensionKeysThatDifferByCase(reflection.Value))
        {
            // The extension data keeps the case of its keys, so it can have a merged key and the same explicit key in another
            // case, which are duplicates once they are written in one mapping
            return;
        }
        catch (YamlException ex)
        {
            throw new FuzzAssertionException($"The written YAML cannot be read back: {ex.Message}\n{written}", ex);
        }

        // A ConcurrentBag enumerates its items in the reverse order of their addition, so each round trip reverses them
        if (reloaded?.Bag is { } bag)
        {
            reloaded.Bag = new ConcurrentBag<int>(bag);
        }

        // The enumeration order of a frozen collection of strings depends on the order of their addition, so a round
        // trip can reorder its items: compare the contents, then write both values in the same order
        if (reloaded is not null)
        {
            if (reloaded.FrozenSet is { } frozenSet && reflection.Value.FrozenSet is { } originalSet && frozenSet.SetEquals(originalSet))
            {
                reloaded.FrozenSet = originalSet;
            }

            if (reloaded.FrozenDictionary is { } frozenDictionary && reflection.Value.FrozenDictionary is { } originalDictionary && HasSameEntries(frozenDictionary, originalDictionary))
            {
                reloaded.FrozenDictionary = originalDictionary;
            }
        }

        FuzzAssert.Equal(written, Write(reloaded, options), "The written values do not read back to the same values");
    }

    // The YAML cannot set the members that are not read, even through the constructor, and it adds to the populated ones
    private static void AssertConfined(TypedConfined? reflection, TypedConfined? generated)
    {
        FuzzAssert.Equal(reflection is null, generated is null, "Only one serializer reads the confined value");
        if (reflection is null || generated is null)
        {
            return;
        }

        foreach (var value in new[] { reflection, generated })
        {
            FuzzAssert.Equal("user", value.Role, "The YAML sets an ignored member");
            FuzzAssert.Equal(1, value.Level, "The YAML sets a member ignored when reading");
            FuzzAssert.True(value.Items is [7, ..], "The populated collection lost its first item");
            FuzzAssert.True(value.Extra is null || !value.Extra.ContainsKey(nameof(TypedConfined.Computed)), "A read-only member is read as extension data");
        }

        FuzzAssert.Equal(string.Join(',', reflection.Items), string.Join(',', generated.Items), "The serializers populate the collection with different items");
    }

    private static void AssertContextOverloads(string yaml, byte[]? utf8, TypedFuzzContext context, ReadResult expected, YamlSerializerOptions options)
    {
        var typeInfo = (YamlTypeInfo<TypedPayload>)context.GetTypeInfo(typeof(TypedPayload), context.Options)!;
        AssertSameResult(expected, Read(() => YamlSerializer.Deserialize<TypedPayload>(new StringReader(yaml), context)), options, "The TextReader overload");
        AssertSameResult(expected, Read(() => (TypedPayload?)YamlSerializer.Deserialize(yaml, typeof(TypedPayload), context)), options, "The overload with an explicit type");
        AssertSameResult(expected, Read(() => (TypedPayload?)YamlSerializer.Deserialize(new StringReader(yaml), typeof(TypedPayload), context)), options, "The TextReader overload with an explicit type");
        AssertSameResult(expected, Read(() => YamlSerializer.Deserialize(yaml, typeInfo)), options, "The overload with the type information");

        var succeeded = YamlSerializer.TryDeserialize<TypedPayload>(yaml, context, out var value);
        AssertSameTryResult(expected, succeeded, value, options, "TryDeserialize");
        succeeded = YamlSerializer.TryDeserialize(new StringReader(yaml), typeof(TypedPayload), context, out var untyped);
        AssertSameTryResult(expected, succeeded, (TypedPayload?)untyped, options, "TryDeserialize with a TextReader and an explicit type");

        if (utf8 is null)
        {
            return;
        }

        // The positions reported by the UTF-8 overloads count bytes, not characters
        AssertSameResult(expected, Read(() => YamlSerializer.Deserialize<TypedPayload>(utf8, context)), options, "The UTF-8 overload", comparePositions: false);
        AssertSameResult(expected, Read(() => YamlSerializer.Deserialize<TypedPayload>(new MemoryStream(utf8), context)), options, "The Stream overload", comparePositions: false);
        AssertSameResult(expected, Read(() => (TypedPayload?)YamlSerializer.Deserialize(new MemoryStream(utf8), typeof(TypedPayload), context)), options, "The Stream overload with an explicit type", comparePositions: false);
        AssertSameResult(expected, Read(() => YamlSerializer.Deserialize(utf8, typeInfo)), options, "The UTF-8 overload with the type information", comparePositions: false);
        succeeded = YamlSerializer.TryDeserialize(utf8, typeof(TypedPayload), context, out untyped);
        AssertSameTryResult(expected, succeeded, (TypedPayload?)untyped, options, "TryDeserialize with UTF-8 bytes and an explicit type");
        succeeded = YamlSerializer.TryDeserialize<TypedPayload>(new MemoryStream(utf8), context, out value);
        AssertSameTryResult(expected, succeeded, value, options, "TryDeserialize with a Stream");
    }

    private static void AssertSameResult(ReadResult expected, ReadResult actual, YamlSerializerOptions options, string name, bool comparePositions = true)
    {
        FuzzAssert.Equal(expected.Error is null, actual.Error is null, $"{name} disagree: {expected.Error?.Message ?? "no error"} / {actual.Error?.Message ?? "no error"}");
        if (expected.Error is not null && actual.Error is not null)
        {
            FuzzAssert.Equal(expected.Error.GetType(), actual.Error.GetType(), $"{name} report other errors: {expected.Error.Message} / {actual.Error.Message}");
            if (comparePositions)
            {
                FuzzAssert.Equal(FormatPosition(expected.Error), FormatPosition(actual.Error), $"{name} report the error at other positions: {expected.Error.Message} / {actual.Error.Message}");
            }

            return;
        }

        FuzzAssert.Equal(expected.Value is null, actual.Value is null, $"{name}: only one reads null");
        FuzzAssert.Equal(Write(expected.Value, options), Write(actual.Value, options), $"{name} read different values");
    }

    private static void AssertSameTryResult(ReadResult expected, bool succeeded, TypedPayload? value, YamlSerializerOptions options, string name)
    {
        FuzzAssert.Equal(expected.Error is null, succeeded, $"{name} disagrees with Deserialize: {expected.Error?.Message ?? "no error"}");
        if (succeeded)
        {
            FuzzAssert.Equal(Write(expected.Value, options), Write(value, options), $"{name} reads different values");
        }
        else
        {
            FuzzAssert.True(value is null, $"{name} fails but returns a value");
        }
    }

    private static string FormatPosition(YamlException exception) => FormattableString.Invariant($"{exception.Start.Index}:{exception.Start.Line}:{exception.Start.Column}-{exception.End.Index}:{exception.End.Line}:{exception.End.Column}");

    private static bool HasSameEntries(FrozenDictionary<string, int> left, FrozenDictionary<string, int> right)
    {
        if (left.Count != right.Count)
        {
            return false;
        }

        foreach (var (key, value) in left)
        {
            if (!right.TryGetValue(key, out var otherValue) || otherValue != value)
            {
                return false;
            }
        }

        return true;
    }

    private const string TagErrorPrefix = "error: ";
    private const string TagErrorMessage = "it is neither a local tag nor a URI";

    /// <summary>
    /// Writes the value. When a tag needs a %TAG directive, which the serializer does not write, gets the error followed by
    /// the members without their nodes and by the nodes, which write the directive, so that every value is still compared.
    /// </summary>
    private static string? Write(TypedPayload? value, YamlSerializerOptions options)
    {
        try
        {
            return value is null ? null : YamlSerializer.Serialize(value, options);
        }
        catch (YamlException ex) when (ex.Message.Contains(TagErrorMessage, StringComparison.Ordinal))
        {
            return TagErrorPrefix + ex.Message + "\n" + WriteNodesSeparately(value!, options);
        }
    }

    private static string WriteNodesSeparately(TypedPayload value, YamlSerializerOptions options)
    {
        var node = value.Node;
        var nodeMapping = value.NodeMapping;
        var extra = value.NodeExtensible?.Extra;
        try
        {
            value.Node = null;
            value.NodeMapping = null;
            if (value.NodeExtensible is not null)
            {
                value.NodeExtensible.Extra = [];
            }

            return $"{YamlSerializer.Serialize(value, options)}\nNode: {node}\nNodeMapping: {nodeMapping}\nExtra: {extra}";
        }
        finally
        {
            value.Node = node;
            value.NodeMapping = nodeMapping;
            if (value.NodeExtensible is not null)
            {
                value.NodeExtensible.Extra = extra!;
            }
        }
    }

    private static void AssertCannotWriteTag(Action write, string name)
    {
        try
        {
            write();
        }
        catch (YamlException ex) when (ex.Message.Contains(TagErrorMessage, StringComparison.Ordinal))
        {
            return;
        }

        throw new FuzzAssertionException($"{name} writes a tag that Serialize rejects");
    }

    private static ReadResult Read(Func<TypedPayload?> read)
    {
        try
        {
            return new(read(), Error: null);
        }
        catch (YamlException ex)
        {
            return new(Value: null, ex);
        }
    }

    private static byte[]? TryGetUtf8(string text)
    {
        try
        {
            return StrictUtf8.GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            return null;
        }
    }

    private static void AssertUtf8(string text, byte[] actual, string name)
    {
        // The values read from a document are valid text: a lone surrogate would have been reported by the reader
        FuzzAssert.True(StrictUtf8.GetBytes(text).AsSpan().SequenceEqual(actual), $"{name} does not write the UTF-8 bytes of the text: {FuzzAssert.Format(text)}");
    }

    public static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        string[] documents =
        [
            "Name: n\nCount: 1\nTotal: 2\nPrice: 1.50\nRatio: 0.25\nEnabled: true\nCreatedAt: 2024-01-01T00:00:00.0000000Z\nOptional: 3\n",
            "Child: {Sku: a, Quantity: 2, UnitPrice: 3.5}\nTags: [a, b]\nChildren:\n  - Sku: x\n    Quantity: 1\n  - {Sku: y}\nMetadata: {k: v, k2: v2}\n",
            "Count: 1\nName: n\nCount: 2\n",
            "name: lower\nCOUNT: 4\n",
            "base: &b {Sku: a, Quantity: 1}\n",
            "Child:\n  <<: {Sku: merged, Quantity: 5}\n  Quantity: 6\n",
            "\"Name\": quoted\n'Count': 7\n\"Na\\u006De\": escaped\n",
            "Count: 0x1F\nTotal: 1_000\nPrice: +5\nRatio: .inf\nOptional: ~\n",
            "Count: 9223372036854775808\n",
            "CreatedAt: 2024-01-01T00:00:00.0000000+02:00\n",
            "CreatedAt: 2024-01-01\n",
            "Enabled: True\nRatio: -0\nPrice: 1e3\n",
            "Shape: !square\nAnimal: !dog\nVehicle: !bike\nPlugin: !audio\nName: n\n",
            "Shapes: [!square , !unknown , !square ~]\nAnimal: !puppy\nPlugin: &a !audio\n",
            "Name: null\nTags: null\nChild: ~\n",
            "Unknown: 1\nName: n\n",
            "Metadata: {a: 1, a: 2}\n",
            "Metadata: {a: 1, <<: {a: 10, b: 20, c: 30}, b: 2}\n",
            "Metadata: {a: 1, <<: {b: 20}, a: 2}\n",
            "Metadata: {<<: [{a: 1}, {a: 2, b: 3}], a: 4, a: 5}\n",
            "Metadata: {a: 1, A: 2}\n",
            "Name: a\n<<: {Count: 1, Name: b}\nCount: 2\nCount: 3\n",
            "Record: {Code: a, Size: 2}\n",
            "Record: {Size: 1, Code: b, Size: 2}\n",
            "Record: {Code: c, <<: {Size: 3, Code: d}}\n",
            "Record: {code: e, SIZE: 4, Other: 5}\n",
            "Tags: [a, b]\nTags: [c]\n",
            "Children: [{Sku: a, Sku: b}]\n",
            "{Name: flow, Count: 3, Child: {Quantity: 4}}\n",
            "Name: |\n  block\n  text\nCount: 1\n",
            "Scores: {1: 1, <<: {1: 10, 2: 20}, 2: 2}\nLevels: {1: 2, 3: 4}\n",
            "Scores: {<<: [{1: 1}, {1: 2, 3: 3}], 4: 4}\n",
            "Scores: {1: 1, 1: nope}\nLevels: {1: 2, 1: 3}\n",
            "base: &b {1: 10}\nScores: {<<: *b}\nLevels: {<<: {1: 5}, 1: 6}\n",
            "Stock: {Quantity: 5}\nLines: [{Sku: b}]\n",
            "Stock: {Sku: a, Sku: b, <<: {UnitPrice: 2}}\nLines: [{Quantity: 3}]\nLines: [{Sku: c}]\n",
            "base: &s {Sku: x}\nStock: *s\nLines: [*s, *s]\n",
            "Stock: null\nLines: null\n",
            "Stock: [1]\n",
            "Stock: {Typo: 1}\n",
            "Single: 1.000000059604644775390626\nHalf: 1.00048828125000000000001\n",
            "Single: 0x10\nHalf: 1__0\nCount: 0x_1\n",
            "Single: 1e_2\n",
            "Color: green\nSmall: 255\n",
            "Color: !!str 2\n",
            "Color: !!int 2\nSmall: 0xFF\n",
            "Small: 256\n",
            "Small: -1\n",
            "Pair: {Key: a, Value: 1}\n",
            "Pair: {Key: a, Value: 1, Value: 2, key: b}\n",
            "Pair: {Key: a, Value: 1, Value: nope}\n",
            "Pair: {Key: a, Typo: 1}\n",
            "Text: '123'\n",
            "TextRatio: '.nan'\n",
            "TextRatio: -.inf\n",
            "TextRatio: 'NaN'\n",
            "Flags: can-read\nFlagKeys: {'can-read, can-write': 1, Delete: 2}\n",
            "Flags: can-read, can-write, Delete\n",
            "Flags: CAN-READ,Write\n",
            "Flags: can-read, 2\n",
            "Flags: 9\nFlagKeys: {7: 1}\n",
            "Tuple: {Item1: 1, Item2: a}\n",
            "Tuple: {Item1: 1, First: 2, Item2: ~}\n",
            "Tuple: ~\n",
            "Pair: ~\n",
            "Price: 0x10\nRatio: -0x1F\nSingle: 0b101\nHalf: 0o17\n",
            "Text: !!str 123\n",
            "Text: !!bool '123'\n",
            "Price: 79228162514264337593543950336\n",
            "Price: 1e29\n",
            "",
            "Shape: {$type: circle, Radius: 2.5, Label: c}\n",
            "Shape: !square {Side: 3, Inner: {$type: 3, Sides: [1, 2, 3]}}\n",
            "Shapes:\n  - $type: square\n    Side: 1\n  - !square {Side: 2}\n  - null\n  - {Label: x, $type: circle, Radius: 1}\n",
            "Shape: {$type: hexagon}\n",
            "Shape: {$type: circle, $type: square}\n",
            "Shape: !square {$type: circle, Side: 1}\n",
            "Shape: {Radius: 1}\n",
            "base: &s {$type: circle, Radius: 1}\nShape: *s\nShapes: [*s, *s]\n",
            "Shape: {<<: {$type: circle}, Radius: 2}\n",
            "base: &d {Side: 1}\nShape: {$type: square, Inner: {$type: square, <<: *d}, Label: &d x, Side: 2}\n",
            "Shape: {$type: square, Inner: {$type: square, Inner: &d {$type: square, Side: 1}, Label: &l a}, Side: 2}\nShapes: [{$type: square, <<: *d}, &d {$type: square, Side: 3}, {$type: square, <<: *d}]\n",
            "Shape: {$type: !!int 3}\n",
            "Animal: !dog {Name: rex, Volume: 3}\n",
            "Animal: {kind: puppy, Name: p, Tiny: true}\n",
            "Animal: {kind: cat, Name: felix}\n",
            "Animal: !puppy {kind: dog, Volume: 1}\n",
            "Animal: !cat {Name: x}\n",
            "Animal: {Name: base}\n",
            "Vehicle: {Wheels: 4}\n",
            "Vehicle: !bike {Wheels: 2, Gears: 21}\n",
            "Vehicle: !car {Wheels: 4}\n",
            "Vehicle: {$type: bike}\n",
            "Plugin: {$type: audio, Id: a, Channels: 2}\n",
            "Plugin: !audio {Id: a}\n",
            "Plugin: {$type: 2, Width: 640}\n",
            "Plugin: {kind: audio, Channels: 1}\n",
            "Plugin: {$type: unknown}\n",
            "Closed: {$type: TypedClosedCircle, Radius: 1}\n",
            "Closed: {$type: TypedClosedSquare, Side: 2}\n",
            "Closed: {Side: 2}\n",
            "Extensible: {Id: a, x: 1, y: [1, 2], z: {k: v}}\n",
            "Extensible: {Id: a, Id: b, x: 1, x: 2}\n",
            "Extensible: {<<: {x: 1, Id: m}, y: ~}\n",
            "NodeExtensible: {Id: 1, extra: &a [1, 2], again: *a, tagged: !local v}\n",
            "NodeExtensible: {Id: 1, '': 1, ? [a]: b}\n",
            "Required: {Id: a, Count: 1}\n",
            "Required: {Id: a}\n",
            "Required: {Count: 1, Note: n}\n",
            "Required: {}\n",
            "Required: {Id: null, Count: 1, Count: 2}\n",
            "Constructed: {Id: a, Count: 2, Delay: '00:00:01', Note: n}\n",
            "Constructed: {Note: n}\n",
            "Constructed: {id: x, Id: y, Count: nope}\n",
            "Confined: {Name: a, Role: admin, role: admin, Level: 9, Items: [1, 2], Computed: 3, Other: 4}\n",
            "Confined: {Items: [1], <<: {Role: admin, Items: [2], Computed: 1}, Items: [3], Name: b}\n",
            "Confined: {Name: a, Items: null}\n",
            "Confined: {Name: a, Items: [1, nope]}\n",
            "Guid: 0f8fad5b-d9cb-469f-a165-70867728950e\nDuration: 1.02:03:04.5000000\nDate: 2024-02-29\nTime: '23:59:59.9999999'\nOffset: 2024-01-01T00:00:00+05:30\nUri: https://example.com/a?b=c#d\nVersion: 1.2.3.4\nChar: x\nRune: \"\\U0001F600\"\n",
            "Guid: '{0f8fad5b-d9cb-469f-a165-70867728950e}'\nDuration: -00:00:01\nDate: 0001-01-01\nTime: 00:00\nUri: relative/path\nVersion: 1.2\nChar: ''\n",
            "Duration: 10675199.02:48:05.4775807\nDate: 9999-12-31\nOffset: 2024-01-01T00:00:00Z\nChar: ab\nRune: \"\\uD800\"\n",
            "Offset: 2024-01-01\nDuration: P1D\nTime: 25:00\nVersion: 1.-1\nGuid: nope\n",
            "Char: 1\nRune: 1\nUri: ''\nVersion: ~\nDate: 2024-01-01T00:00:00Z\n",
            "Char: \"\\0\"\nRune: \"\\u00E9\"\nTime: 12:00:00 PM\nOffset: 2024-01-01T00:00:00.1234567-14:00\n",
            "ImmutableArray: [1, 2, 3]\nImmutableList: [a, b]\nImmutableSet: [1, 1, 2]\nFrozenSet: [b, a, b]\nFrozenDictionary: {a: 1, b: 2}\nFrozenIntDictionary: {1: a, 2: b}\nQueue: [1, 2]\nStack: [1, 2, 3]\nBag: [1, 2, 3]\n",
            "ImmutableArray: null\nImmutableList: []\nFrozenDictionary: {a: 1, a: 2}\nFrozenIntDictionary: {1: a, 0x1: b}\nStack: []\nBag: ~\n",
            "FrozenDictionary: {<<: {a: 1, b: 2}, a: 3}\nImmutableArray: [1, nope]\n",
            "FrozenSet: [a, b, c, d, e, f, g, h, i, j, k, l, aa, bb, ccc]\nImmutableSet: [10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0, -1]\nQueue: [3, 2, 1]\n",
            "%TAG !e! tag.com,2000:app/\n---\nNode: {a: !e!foo [1]}\n",
            "%TAG !e! tag.com,2000:app/\n---\nNodeMapping: {!e!foo k: v}\n",
            "%TAG !e! tag.com,2000:app/\n---\nName: n\nNode: !e!foo [1]\nNodeMapping: {? !e!foo [a] : b}\nNodeExtensible: {Id: 1, extra: !e!foo x}\n",
            "%TAG !e! tag:example.com,2000:app/\n---\nNode: !e!foo x\n",
            "Node: {a: [1, 2], b: !local c, &x d: *x}\nNodeMapping: {k: v}\n",
            "Node: |\n  text\nNodeMapping: [1]\n",
            "Node: !!binary aGVsbG8=\nNodeMapping: null\n",
            "Node: &n [1, {a: b}]\nNodeMapping: {x: *n, ? [k]: v}\n",
            "Union: 42\n",
            "Union: text\n",
            "Union: {Sku: a, Quantity: 1}\n",
            "Union: [a, b]\n",
            "Union: true\n",
            "Union: null\n",
            "Child: {<<: {<<: {Quantity: 1, Sku: a}, Quantity: 2}}\n",
            "Child: {<<: {Quantity: 1, Quantity: 2}}\n",
            "Record: {<<: {<<: {Size: 1}, Size: 2, Code: c}}\n",
            "x: &d {Sku: a, Quantity: 1}\nChild: *d\nChildren: [*d, *d]\n",
            "x: &l [a, b]\nTags: *l\nStock: {<<: {Sku: a}}\n",
        ];

        var index = 0;
        foreach (var document in documents)
        {
            for (byte option = 0; option < Options.Length; option++)
            {
                yield return FuzzSeed.FromText("typed-" + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + option.ToString(System.Globalization.CultureInfo.InvariantCulture), [option], document);
            }

            index++;
        }
    }

    private readonly record struct ReadResult(TypedPayload? Value, YamlException? Error);

    internal sealed class TypedPayload
    {
        public string? Name { get; set; }

        public int Count { get; set; }

        public long Total { get; set; }

        public decimal Price { get; set; }

        public double Ratio { get; set; }

        public bool Enabled { get; set; }

        public DateTime CreatedAt { get; set; }

        public int? Optional { get; set; }

        public TypedChild? Child { get; set; }

        public List<string>? Tags { get; set; }

        public Collection<TypedChild>? Children { get; set; }

        public Dictionary<string, string>? Metadata { get; set; }

        public TypedRecord? Record { get; set; }

        public Dictionary<int, int>? Scores { get; set; }

        public float Single { get; set; }

        public Half Half { get; set; }

        public TypedColor Color { get; set; }

        public TypedSmall Small { get; set; }

        public KeyValuePair<string?, int> Pair { get; set; }

        [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
        public int Text { get; set; }

        [YamlNumberHandling(YamlNumberHandling.WriteAsString | YamlNumberHandling.AllowReadingFromString)]
        public double TextRatio { get; set; }

        public TypedFlags Flags { get; set; }

        public Dictionary<TypedFlags, int>? FlagKeys { get; set; }

        public (int First, string? Second) Tuple { get; set; }

        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public Dictionary<int, int> Levels { get; set; } = new() { [1] = 9 };

        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public TypedChild Stock { get; set; } = new() { Sku = "default", Quantity = 1 };

        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        public List<TypedChild> Lines { get; set; } = [];

        public TypedShape? Shape { get; set; }

        public List<TypedShape?>? Shapes { get; set; }

        public TypedAnimal? Animal { get; set; }

        public TypedVehicle? Vehicle { get; set; }

        public TypedPlugin? Plugin { get; set; }

        public TypedClosedShape? Closed { get; set; }

        public TypedExtensible? Extensible { get; set; }

        public TypedNodeExtensible? NodeExtensible { get; set; }

        public TypedRequired? Required { get; set; }

        public TypedConstructed? Constructed { get; set; }

        public TypedConfined? Confined { get; set; }

        public Guid Guid { get; set; }

        public TimeSpan Duration { get; set; }

        public DateOnly Date { get; set; }

        public TimeOnly Time { get; set; }

        public DateTimeOffset Offset { get; set; }

        public Uri? Uri { get; set; }

        public Version? Version { get; set; }

        public char Char { get; set; }

        public Rune Rune { get; set; }

        public ImmutableArray<int> ImmutableArray { get; set; }

        public ImmutableList<string>? ImmutableList { get; set; }

        public ImmutableHashSet<int>? ImmutableSet { get; set; }

        public FrozenSet<string>? FrozenSet { get; set; }

        public FrozenDictionary<string, int>? FrozenDictionary { get; set; }

        public FrozenDictionary<int, string>? FrozenIntDictionary { get; set; }

        public ConcurrentQueue<int>? Queue { get; set; }

        public ConcurrentStack<int>? Stack { get; set; }

        public ConcurrentBag<int>? Bag { get; set; }

        public YamlNode? Node { get; set; }

        public YamlMapping? NodeMapping { get; set; }
#if NET11_0_OR_GREATER

        public TypedUnion Union { get; set; }
#endif
    }

    [YamlPolymorphic]
    [YamlDerivedType(typeof(TypedCircle), "circle")]
    [YamlDerivedType(typeof(TypedSquare), "square", Tag = "!square")]
    [YamlDerivedType(typeof(TypedTriangle), 3)]
    internal abstract class TypedShape
    {
        public string? Label { get; set; }
    }

    internal sealed class TypedCircle : TypedShape
    {
        public double Radius { get; set; }
    }

    internal sealed class TypedSquare : TypedShape
    {
        public int Side { get; set; }

        public TypedShape? Inner { get; set; }
    }

    internal sealed class TypedTriangle : TypedShape
    {
        public List<int>? Sides { get; set; }
    }

    // The base type is concrete: an unknown discriminator reads the base type
    [YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Both, TypeDiscriminatorPropertyName = "kind", UnknownDerivedTypeHandling = YamlUnknownDerivedTypeHandling.FallBackToBase)]
    [YamlDerivedType(typeof(TypedDog), "dog", Tag = "!dog")]
    [YamlDerivedType(typeof(TypedPuppy), "puppy", Tag = "!puppy")]
    internal class TypedAnimal
    {
        public string? Name { get; set; }
    }

    internal class TypedDog : TypedAnimal
    {
        public int Volume { get; set; }
    }

    internal sealed class TypedPuppy : TypedDog
    {
        public bool Tiny { get; set; }
    }

    // Tags only, and the derived type without a tag is the default
    [YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag)]
    [YamlDerivedType(typeof(TypedCar))]
    [YamlDerivedType(typeof(TypedBike), Tag = "!bike")]
    internal abstract class TypedVehicle
    {
        public int Wheels { get; set; }
    }

    internal sealed class TypedCar : TypedVehicle
    {
        public string? Model { get; set; }
    }

    internal sealed class TypedBike : TypedVehicle
    {
        public int Gears { get; set; }
    }

    // The derived types are registered by YamlPolymorphismOptions.DerivedTypeMappings, and by YamlDerivedTypeMapping on
    // the generated context
    [YamlPolymorphic]
    internal abstract class TypedPlugin
    {
        public string? Id { get; set; }
    }

    internal sealed class TypedAudioPlugin : TypedPlugin
    {
        public int Channels { get; set; }
    }

    internal sealed class TypedVideoPlugin : TypedPlugin
    {
        public int Width { get; set; }
    }

    // The derived types are inferred from the closed hierarchy, with their names as discriminators
    [YamlPolymorphic(InferClosedTypePolymorphism = true)]
    internal closed class TypedClosedShape
    {
        public string? Label { get; set; }
    }

    internal sealed class TypedClosedCircle : TypedClosedShape
    {
        public double Radius { get; set; }
    }

    internal sealed class TypedClosedSquare : TypedClosedShape
    {
        public int Side { get; set; }
    }

    internal sealed class TypedExtensible
    {
        public string? Id { get; set; }

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    internal sealed class TypedNodeExtensible
    {
        public int Id { get; set; }

        [YamlExtensionData]
        public YamlMapping Extra { get; set; } = [];
    }

    internal sealed class TypedRequired
    {
        [YamlRequired]
        public string? Id { get; set; }

        public required int Count { get; set; }

        public string? Note { get; set; }
    }

    internal sealed class TypedConfined(string? name, string role = "user", int level = 1)
    {
        public string? Name { get; } = name;

        [YamlIgnore]
        public string Role { get; } = role;

        [YamlIgnore(Condition = YamlIgnoreCondition.WhenReading)]
        public int Level { get; } = level;

        public int Computed { get; } = 42;

        // Not written: reading it back would add the items to the initial one again
        [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
        [YamlIgnore(Condition = YamlIgnoreCondition.WhenWriting)]
        public List<int> Items { get; } = [7];

        [YamlExtensionData]
        public Dictionary<string, object?>? Extra { get; set; }
    }

    internal sealed class TypedConstructed
    {
        public TypedConstructed(string? id)
        {
            Id = id;
        }

        [YamlConstructor]
        public TypedConstructed(string? id, int count = 5, TimeSpan delay = default)
        {
            Id = id;
            Count = count;
            Delay = delay;
        }

        public string? Id { get; }

        public int Count { get; }

        public TimeSpan Delay { get; }

        public string? Note { get; set; }
    }
#if NET11_0_OR_GREATER

    internal union TypedUnion(int, string, TypedChild, List<string>);
#endif

    internal enum TypedColor
    {
        Red,
        Green,
        Blue,
    }

    [Flags]
    internal enum TypedFlags
    {
        None = 0,

        [YamlEnumMemberName("can-read")]
        Read = 1,

        [YamlEnumMemberName("can-write")]
        Write = 2,

        Delete = 4,
    }

    internal enum TypedSmall : byte
    {
        None,
    }

    // Created by its constructor
    internal sealed record TypedRecord(string? Code, int Size);

    internal sealed class TypedChild
    {
        public string? Sku { get; set; }

        public int Quantity { get; set; }

        public decimal UnitPrice { get; set; }
    }
}
