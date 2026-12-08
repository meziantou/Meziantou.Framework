using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlConverterAttributeTests
{
    [Fact]
    public void ReadmeExample_CustomConverter()
    {
        #region YamlConverter_Register
        var options = new YamlSerializerOptions { Converters = [new UriConverter()] };
        #endregion

        var yaml = YamlSerializer.Serialize(new Uri("https://example.com/"), options);
        Assert.Equal("https://example.com/\n", yaml);
        Assert.Equal(new Uri("../relative", UriKind.Relative), YamlSerializer.Deserialize<Uri>("../relative", options));
    }

    [Fact]
    public void Documentation_ScalarConverter()
    {
        #region YamlConverter_ScalarUsage
        var room = YamlSerializer.Deserialize<Room>("Name: Office\nTarget: 21.5C\n");
        Assert.Equal(21.5, room!.Target.Celsius);

        Assert.Equal("Name: Office\nTarget: 21.5C\n", YamlSerializer.Serialize(room));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Room>("Target: warm"));
        #endregion
    }

    #region YamlConverter_Scalar
    [YamlConverter(typeof(TemperatureConverter))]
    internal readonly record struct Temperature(double Celsius);

    internal sealed class TemperatureConverter : YamlConverter<Temperature>
    {
        public override Temperature Read(YamlReader reader)
        {
            var text = reader.GetScalarValue(); // Throws when the value is not a scalar
            if (!text.EndsWith('C', StringComparison.Ordinal) || !double.TryParse(text.AsSpan(0, text.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var celsius))
                throw new YamlException(reader.SourceName, reader.Start, reader.End, $"'{text}' is not a temperature.");

            reader.Read(); // Move past the value
            return new Temperature(celsius);
        }

        public override void Write(YamlWriter writer, Temperature value)
        {
            writer.WriteString(value.Celsius.ToString(CultureInfo.InvariantCulture) + "C");
        }
    }

    internal sealed class Room
    {
        public string? Name { get; set; }

        public Temperature Target { get; set; }
    }
    #endregion

    [Fact]
    public void Documentation_MappingConverter()
    {
        #region YamlConverter_MappingUsage
        var range = YamlSerializer.Deserialize<DateRange>("start: 2024-01-01T00:00:00Z\nend: 2024-12-31T00:00:00Z\n");
        Assert.Equal(2024, range.End.Year);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<DateRange>("start: 2024-01-01\nstart: 2024-02-01\n"));
        Assert.Equal(1, exception.Start.Line);
        #endregion
    }

    #region YamlConverter_Mapping
    [YamlConverter(typeof(DateRangeConverter))]
    internal readonly record struct DateRange(DateTime Start, DateTime End);

    internal sealed class DateRangeConverter : YamlConverter<DateRange>
    {
        private static readonly string[] Keys = ["start", "end"];

        public override DateRange Read(YamlReader reader)
        {
            if (reader.TokenType is not YamlTokenType.StartMapping)
                throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected a mapping.");

            var seenKeys = reader.RentKeySet(StringComparer.Ordinal);
            DateTime start = default, end = default;
            reader.Read();
            while (reader.TokenType is not YamlTokenType.EndMapping)
            {
                var key = reader.GetScalarValue(Keys); // The string of Keys when the key is one of them
                var keyLocation = reader.CurrentLocation; // The line and column are only computed if they are used
                reader.Read();
                if (!seenKeys.Add(key))
                    throw new YamlException(reader.SourceName, keyLocation.Start, keyLocation.End, $"Duplicate key '{key}'.");

                if (!YamlScalar.TryParseDateTime(reader, out var value))
                    throw new YamlException(reader.SourceName, reader.Start, reader.End, "Expected a date.");

                reader.Read();
                if (ReferenceEquals(key, Keys[0]))
                {
                    start = value;
                }
                else if (ReferenceEquals(key, Keys[1]))
                {
                    end = value;
                }
            }

            reader.Read();
            reader.ReturnKeySet(seenKeys);
            return new DateRange(start, end);
        }

        public override void Write(YamlWriter writer, DateRange value)
        {
            writer.WriteStartMapping();
            writer.WritePropertyName("start");
            writer.WriteScalar(value.Start);
            writer.WritePropertyName("end");
            writer.WriteScalar(value.End);
            writer.WriteEndMapping();
        }
    }
    #endregion

    [Fact]
    public void GetScalarValue_ReturnsTheKnownValueOfADecodedKey()
    {
        var range = YamlSerializer.Deserialize<DateRange>("\"sta\\u0072t\": 2024-01-01T00:00:00Z\n'end': 2024-12-31T00:00:00Z\n");

        Assert.Equal(2024, range.Start.Year);
        Assert.Equal(2024, range.End.Year);
    }

    [Fact]
    public void CurrentLocation_IsResolvedWhileTheInputIsRead()
    {
        var fromString = YamlSerializer.Deserialize<LocatedValue>("\n  value\n");
        Assert.Equal((1, 2), (fromString.Start.Line, fromString.Start.Column));
        Assert.Equal((1, 2), (fromString.Location.Start.Line, fromString.Location.Start.Column));

        // The copy of the text is pooled and given back, and the text is encoded again when a location is resolved after the
        // read: the next reads, which rent a buffer of the same size, do not change it
        for (var i = 0; i < 3; i++)
        {
            _ = YamlSerializer.Deserialize<LocatedValue>("\n\n\n\n  other\n");
            _ = YamlSerializer.Deserialize<int>("4200000\n");
        }

        Assert.Equal((1, 2), (fromString.Location.Start.Line, fromString.Location.Start.Column));
        Assert.Equal((1, 7), (fromString.Location.End.Line, fromString.Location.End.Column));

        // The bytes are copied to a pooled buffer, which the serializer gives back when it returns
        var fromBytes = YamlSerializer.Deserialize<LocatedValue>("\n  value\n"u8);
        Assert.Equal((1, 2), (fromBytes.Start.Line, fromBytes.Start.Column));
        Assert.Throws<InvalidOperationException>(() => fromBytes.Location.Start);
    }

    // The locations resolved after the read are the ones resolved while the input was read, wherever the value is: in a
    // later batch of tokens, after multi-byte characters, a byte order mark, or line breaks of each kind
    [Theory]
    [InlineData("")]
    [InlineData("\uFEFF")]
    public void CurrentLocation_ResolvedAfterTheRead_IsTheLocationResolvedWhileReading(string prefix)
    {
        var builder = new StringBuilder(prefix);
        for (var i = 0; i < 300; i++)
        {
            builder.Append(CultureInfo.InvariantCulture, $"- {new string('é', i % 3)}v{i} # 😀 {i}");
            builder.Append((i % 3) switch { 0 => "\n", 1 => "\r\n", _ => "\r" });
        }

        var yaml = builder.ToString();
        var values = YamlSerializer.Deserialize<List<LocatedValue>>(yaml)!;
        Assert.HasCount(300, values);

        // A text of the same length rents the pooled buffer of the first one, and writes other bytes to it
        var other = yaml.Replace("\r\n", "\n\n", StringComparison.Ordinal);
        Assert.HasCount(yaml.Length, other);
        Assert.HasCount(300, YamlSerializer.Deserialize<List<string>>(other)!);

        foreach (var value in values.AsEnumerable().Reverse())
        {
            Assert.Equal(value.Start, value.Location.Start);
            Assert.Equal(value.End, value.Location.End);
        }
    }

    [YamlConverter(typeof(LocatedValueConverter))]
    internal readonly record struct LocatedValue(YamlLocation Location, Mark Start, Mark End = default);

    internal sealed class LocatedValueConverter : YamlConverter<LocatedValue>
    {
        public override LocatedValue Read(YamlReader reader)
        {
            var location = reader.CurrentLocation;
            var value = new LocatedValue(location, location.Start, location.End);
            reader.Read();
            return value;
        }

        public override void Write(YamlWriter writer, LocatedValue value) => writer.WriteNullValue();
    }

    #region YamlConverter_Create
    internal sealed class UriConverter : YamlConverter<Uri>
    {
        public override Uri Read(YamlReader reader) => new(reader.GetScalarValue(), UriKind.RelativeOrAbsolute);

        public override void Write(YamlWriter writer, Uri value) => writer.WriteString(value.ToString());
    }
    #endregion

    [Fact]
    public void Deserialize_UsesPropertyLevelConverter()
    {
        var value = YamlSerializer.Deserialize<PropertyLevelModel>("A: 1\n")!;
        Assert.Equal(2, value.A);
    }

    [Fact]
    public void Serialize_UsesPropertyLevelConverter()
    {
        var yaml = YamlSerializer.Serialize(new PropertyLevelModel { A = 1 });
        Assert.Contains("A: 2", yaml);
    }

    [Fact]
    public void Serialize_UsesTypeLevelConverter()
    {
        var yaml = YamlSerializer.Serialize(new TypeLevelContainer { Value = new CustomScalar { Text = "hello" } });

        Assert.Contains("Value: hello", yaml);
        Assert.DoesNotContain("Text:", yaml);
    }

    [Fact]
    public void Deserialize_UsesTypeLevelConverter()
    {
        var value = YamlSerializer.Deserialize<TypeLevelContainer>("Value: hello\n")!;
        Assert.NotNull(value.Value);
        Assert.Equal("hello", value.Value!.Text);
    }

    private sealed class PropertyLevelModel
    {
        [YamlConverter(typeof(IncrementIntConverter))]
        public int A { get; set; }
    }

    private sealed class IncrementIntConverter : YamlConverter<int>
    {
        public override int Read(YamlReader reader)
        {
            var scalar = reader.GetScalarValue();
            reader.Read();
            return int.Parse(scalar, CultureInfo.InvariantCulture) + 1;
        }

        public override void Write(YamlWriter writer, int value)
        {
            writer.WriteScalar((value + 1).ToString(CultureInfo.InvariantCulture));
        }
    }

    private sealed class TypeLevelContainer
    {
        public CustomScalar? Value { get; set; }
    }

    [YamlConverter(typeof(CustomScalarConverter))]
    private sealed class CustomScalar
    {
        public string? Text { get; set; }
    }

    private sealed class CustomScalarConverter : YamlConverter<CustomScalar?>
    {
        public override CustomScalar? Read(YamlReader reader)
        {
            if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
            {
                reader.Read();
                return null;
            }

            var scalar = reader.GetScalarValue();
            reader.Read();
            return new CustomScalar { Text = scalar };
        }

        public override void Write(YamlWriter writer, CustomScalar? value)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteScalar(value.Text);
        }
    }

    [Fact]
    public void Serialize_UsesOpenGenericTypeLevelConverter()
    {
        var yaml = YamlSerializer.Serialize(new BoxContainer { Number = new Box<int>(42), Text = new Box<string>("hello") });

        Assert.Contains("Number: 42", yaml);
        Assert.Contains("Text: hello", yaml);
    }

    [Fact]
    public void Deserialize_UsesOpenGenericTypeLevelConverter()
    {
        var value = YamlSerializer.Deserialize<BoxContainer>("Number: 42\nText: hello\n")!;

        Assert.Equal(42, value.Number!.Value);
        Assert.Equal("hello", value.Text!.Value);
    }

    [Fact]
    public void RoundTrip_UsesOpenGenericConverterAtRoot()
    {
        var yaml = YamlSerializer.Serialize(new Box<int>(1));
        var value = YamlSerializer.Deserialize<Box<int>>(yaml)!;

        Assert.Equal(1, value.Value);
    }

    [Fact]
    public void RoundTrip_UsesOpenGenericPropertyConverterWithMultipleTypeParameters()
    {
        var yaml = YamlSerializer.Serialize(new PairModel { Pair = new Pair<int, string> { First = 1, Second = "two" } });
        Assert.Contains("Pair: 1|two", yaml);

        var value = YamlSerializer.Deserialize<PairModel>(yaml)!;
        Assert.Equal(1, value.Pair!.First);
        Assert.Equal("two", value.Pair.Second);
    }

    [Fact]
    public void RoundTrip_UsesNestedOpenGenericPropertyConverter()
    {
        var yaml = YamlSerializer.Serialize(new NestedConverterPairModel { Pair = new Pair<int, string> { First = 3, Second = "four" } });
        Assert.Contains("Pair: 3|four", yaml);

        var value = YamlSerializer.Deserialize<NestedConverterPairModel>(yaml)!;
        Assert.Equal(3, value.Pair!.First);
        Assert.Equal("four", value.Pair.Second);
    }

    [Fact]
    public void Serialize_OpenGenericConverterOnNonGenericType_Throws()
    {
        var exception = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new NonGenericWithOpenGenericConverter()));

        Assert.Contains("open generic converter type", exception.Message);
    }

    [Fact]
    public void Serialize_OpenGenericConverterWithMismatchedArity_Throws()
    {
        var exception = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new ArityMismatchModel { Value = new Cell<int>() }));

        Assert.Contains("open generic converter type", exception.Message);
    }

    [Fact]
    public void Serialize_OpenGenericConverterWithUnsatisfiedConstraint_Throws()
    {
        var exception = Assert.Throws<NotSupportedException>(() => YamlSerializer.Serialize(new ConstraintViolationModel { Value = new Cell<int>() }));

        Assert.Contains("generic constraints are not satisfied", exception.Message);
    }

    private sealed class BoxContainer
    {
        public Box<int>? Number { get; set; }

        public Box<string>? Text { get; set; }
    }

    #region YamlConverterAttribute_OpenGeneric
    [YamlConverter(typeof(BoxConverter<>))]
    private sealed class Box<T>
    {
        public Box(T? value) => Value = value;

        public T? Value { get; }
    }

    private sealed class BoxConverter<T> : YamlConverter<Box<T>?> // used for Box<int>, Box<string>, ...
    {
        public override Box<T>? Read(YamlReader reader)
        {
            if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
            {
                reader.Read();
                return null;
            }

            var scalar = reader.GetScalarValue();
            reader.Read();
            return new Box<T>((T)Convert.ChangeType(scalar, typeof(T), CultureInfo.InvariantCulture));
        }

        public override void Write(YamlWriter writer, Box<T>? value)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteScalar(Convert.ToString(value.Value, CultureInfo.InvariantCulture));
        }
    }
    #endregion

    private sealed class Pair<TFirst, TSecond>
    {
        public TFirst? First { get; set; }

        public TSecond? Second { get; set; }
    }

    private sealed class PairModel
    {
        [YamlConverter(typeof(PairConverter<,>))]
        public Pair<int, string>? Pair { get; set; }
    }

    private sealed class NestedConverterPairModel
    {
        [YamlConverter(typeof(ConverterHost<>.NestedPairConverter<>))]
        public Pair<int, string>? Pair { get; set; }
    }

    private sealed class PairConverter<TFirst, TSecond> : YamlConverter<Pair<TFirst, TSecond>?>
    {
        public override Pair<TFirst, TSecond>? Read(YamlReader reader) => ReadPair<TFirst, TSecond>(reader);

        public override void Write(YamlWriter writer, Pair<TFirst, TSecond>? value) => WritePair(writer, value);
    }

    private sealed class ConverterHost<TFirst>
    {
        internal sealed class NestedPairConverter<TSecond> : YamlConverter<Pair<TFirst, TSecond>?>
        {
            public override Pair<TFirst, TSecond>? Read(YamlReader reader) => ReadPair<TFirst, TSecond>(reader);

            public override void Write(YamlWriter writer, Pair<TFirst, TSecond>? value) => WritePair(writer, value);
        }
    }

    private static Pair<TFirst, TSecond>? ReadPair<TFirst, TSecond>(YamlReader reader)
    {
        if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
        {
            reader.Read();
            return null;
        }

        var scalar = reader.GetScalarValue();
        reader.Read();

        var parts = scalar.Split('|');
        return new Pair<TFirst, TSecond>
        {
            First = (TFirst)Convert.ChangeType(parts[0], typeof(TFirst), CultureInfo.InvariantCulture),
            Second = (TSecond)Convert.ChangeType(parts[1], typeof(TSecond), CultureInfo.InvariantCulture),
        };
    }

    private static void WritePair<TFirst, TSecond>(YamlWriter writer, Pair<TFirst, TSecond>? value)
    {
        if (value is null)
        {
            writer.WriteNullValue();
            return;
        }

        writer.WriteScalar(Convert.ToString(value.First, CultureInfo.InvariantCulture) + "|" + Convert.ToString(value.Second, CultureInfo.InvariantCulture));
    }

    [YamlConverter(typeof(BoxConverter<>))]
    private sealed class NonGenericWithOpenGenericConverter
    {
        public int Value { get; set; }
    }

    private sealed class Cell<T>
    {
        public T? Value { get; set; }
    }

    private sealed class ArityMismatchModel
    {
        [YamlConverter(typeof(PairConverter<,>))]
        public Cell<int>? Value { get; set; }
    }

    private sealed class ConstraintViolationModel
    {
        [YamlConverter(typeof(ReferenceCellConverter<>))]
        public Cell<int>? Value { get; set; }
    }

    private sealed class ReferenceCellConverter<T> : YamlConverter<Cell<T>?>
        where T : class
    {
        public override Cell<T>? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, Cell<T>? value) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RoundTrip_UsesTypeLevelConverterOfTransitiveMemberTypes(bool useSourceGeneration)
    {
        var value = new TransitiveConvertedModel
        {
            Value = new TransitiveConvertedScalar { Text = "a" },
            List = [new TransitiveConvertedScalar { Text = "b" }, null],
            Array = [new TransitiveConvertedScalar { Text = "c" }],
            Map = new Dictionary<string, TransitiveConvertedScalar?>(StringComparer.Ordinal) { ["key"] = new TransitiveConvertedScalar { Text = "d" } },
        };

        var yaml = useSourceGeneration
            ? YamlSerializer.Serialize(value, ConverterAttributeYamlContext.Default)
            : YamlSerializer.Serialize(value);

        Assert.Equal("Value: converted-a\nList:\n  - converted-b\n  - null\nArray:\n  - converted-c\nMap:\n  key: converted-d\n", yaml);

        var roundTrip = useSourceGeneration
            ? YamlSerializer.Deserialize<TransitiveConvertedModel>(yaml, ConverterAttributeYamlContext.Default)
            : YamlSerializer.Deserialize<TransitiveConvertedModel>(yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal("a", roundTrip.Value!.Text);
        Assert.Equal("b", roundTrip.List![0]!.Text);
        Assert.Null(roundTrip.List[1]);
        Assert.Equal("c", roundTrip.Array![0]!.Text);
        Assert.Equal("d", roundTrip.Map!["key"]!.Text);
    }

    internal sealed class TransitiveConvertedModel
    {
        public TransitiveConvertedScalar? Value { get; set; }

        public List<TransitiveConvertedScalar?>? List { get; set; }

        public TransitiveConvertedScalar?[]? Array { get; set; }

        public Dictionary<string, TransitiveConvertedScalar?>? Map { get; set; }
    }

    [YamlConverter(typeof(TransitiveConvertedScalarConverter))]
    internal sealed class TransitiveConvertedScalar
    {
        public string? Text { get; set; }
    }

    internal sealed class TransitiveConvertedScalarConverter : YamlConverter<TransitiveConvertedScalar?>
    {
        private const string Prefix = "converted-";

        public override TransitiveConvertedScalar? Read(YamlReader reader)
        {
            if (reader.TokenType is YamlTokenType.Scalar && YamlScalar.IsNull(reader.ScalarValue.AsSpan()))
            {
                reader.Read();
                return null;
            }

            var scalar = reader.GetScalarValue();
            reader.Read();
            return new TransitiveConvertedScalar { Text = scalar[Prefix.Length..] };
        }

        public override void Write(YamlWriter writer, TransitiveConvertedScalar? value)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteScalar(Prefix + value.Text);
        }
    }
}

#pragma warning disable MA0048 // File name must match type name
[YamlSerializable(typeof(YamlConverterAttributeTests.TransitiveConvertedModel))]
internal sealed partial class ConverterAttributeYamlContext : YamlSerializerContext
{
}
