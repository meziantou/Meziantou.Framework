using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public class YamlSerializerApiTests
{
    [Fact]
    public void ReadmeExample_SerializeAndDeserialize()
    {
        #region YamlSerializer_SerializeAndDeserialize
        var options = new YamlSerializerOptions
        {
            PropertyNamingPolicy = YamlNamingPolicy.KebabCaseLower,
        };

        var yaml = YamlSerializer.Serialize(new Product
        {
            Id = 1,
            DisplayName = "Sample product",
            Tags = ["new", "featured"],
        }, options);

        Assert.Equal("""
            id: 1
            name: Sample product
            tags:
              - new
              - featured

            """, yaml);

        var product = YamlSerializer.Deserialize<Product>(yaml, options);
        Assert.Equal("Sample product", product!.DisplayName);
        #endregion
    }

    // The UTF-8 copy of a string is a pooled buffer, which the serializer gives back: a large document does not allocate
    // its copy at every call
    [Fact]
    public void Deserialize_String_DoesNotAllocateACopyOfTheText()
    {
        var yaml = string.Concat(Enumerable.Repeat("# a comment line that the reader skips\n", 5000)) + "42\n";
        Assert.Equal(42, YamlSerializer.Deserialize<int>(yaml));

        // The pool can drop its buffers on a garbage collection, which allocates a new one: the smallest of a few calls
        // is measured
        var allocated = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(42, YamlSerializer.Deserialize<int>(yaml));
            Assert.Equal(42, YamlSerializer.Deserialize(yaml, typeof(int)));
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(allocated < yaml.Length / 4, $"Allocated {allocated} bytes for a text of {yaml.Length} characters");
    }

    // The converters of the serializer take the location of every key, for the errors: unlike a location handed out to a
    // custom converter, it does not keep the copy of the text
    [Fact]
    public void Deserialize_StringMapping_DoesNotAllocateACopyOfTheText()
    {
        var comments = string.Concat(Enumerable.Repeat("# a comment line that the reader skips\n", 5000));
        var person = comments + "FirstName: John\nAge: 42\n";
        var endpoint = comments + "Url: https://example.com\nTimeout: 10\n";
        var dictionary = comments + "a: 1\nb: 2\n";

        void DeserializeAll()
        {
            Assert.Equal(42, YamlSerializer.Deserialize<Person>(person)!.Age);
            Assert.Equal(10, YamlSerializer.Deserialize<Endpoint>(endpoint)!.Timeout);
            Assert.Equal(2, YamlSerializer.Deserialize<Dictionary<string, int>>(dictionary)!["b"]);
        }

        DeserializeAll();

        // The pool can drop its buffers on a garbage collection, which allocates a new one: the smallest of a few calls
        // is measured
        var allocated = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            DeserializeAll();
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(allocated < person.Length / 4, $"Allocated {allocated} bytes for texts of {person.Length} characters");
    }

    // A small payload is read and written without the costs of the features it does not use: no tag directive is created
    // for a document without one, and the styles of the member names and the frames of the writer are kept from one call
    // to the next
    [Fact]
    public void SmallPayload_AllocatesLittle()
    {
        var options = new YamlSerializerOptions();
        var yaml = "FirstName: John\nAge: 42\n";
        var person = new Person { FirstName = "John", Age = 42 };
        Assert.Equal(yaml, YamlSerializer.Serialize(person, options));
        Assert.Equal(42, YamlSerializer.Deserialize<Person>(yaml, options)!.Age);

        var serialized = long.MaxValue;
        var deserialized = long.MaxValue;
        for (var i = 0; i < 3; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(yaml, YamlSerializer.Serialize(person, options));
            serialized = Math.Min(serialized, GC.GetAllocatedBytesForCurrentThread() - before);

            before = GC.GetAllocatedBytesForCurrentThread();
            Assert.Equal(42, YamlSerializer.Deserialize<Person>(yaml, options)!.Age);
            deserialized = Math.Min(deserialized, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        Assert.True(serialized < 512, $"Serialize allocated {serialized} bytes");
        Assert.True(deserialized < 1100, $"Deserialize allocated {deserialized} bytes");
    }

    // The styles of the member names are kept between calls with the same options: other options resolve them again
    [Fact]
    public void Serialize_KeyStyles_DependOnTheOptions()
    {
        var person = new Person { FirstName = "true", Age = 1 };
        var plain = new YamlSerializerOptions();
        var quoted = new YamlSerializerOptions { ScalarStylePreferences = new() { PreferPlainStyle = false } };
        var json = new YamlSerializerOptions { Schema = YamlSchemaKind.Json };
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal("FirstName: \"true\"\nAge: 1\n", YamlSerializer.Serialize(person, plain));
            Assert.Equal("\"FirstName\": \"true\"\n\"Age\": 1\n", YamlSerializer.Serialize(person, quoted));
            Assert.Equal("\"FirstName\": \"true\"\n\"Age\": 1\n", YamlSerializer.Serialize(person, json));
        }
    }

    [Fact]
    public void ReadmeExample_TryDeserialize()
    {
        #region YamlSerializer_TryDeserialize
        if (YamlSerializer.TryDeserialize<Product>("Id: 1", out var value))
        {
            Assert.Equal(1, value!.Id);
        }

        Assert.False(YamlSerializer.TryDeserialize<Product>("Id: not a number", out _));
        #endregion

        Assert.NotNull(value);
    }

    [Fact]
    public void ReadmeExample_LiteralStringStyle()
    {
        #region YamlScalarStylePreferences_StringStyle
        var options = new YamlSerializerOptions
        {
            ScalarStylePreferences = new YamlScalarStylePreferences { StringStyle = ScalarStyle.Literal },
        };

        var yaml = YamlSerializer.Serialize(new { Script = "echo one\necho two\n" }, options);
        #endregion

        Assert.Equal("Script: |\n  echo one\n  echo two\n", yaml);
    }

    [Fact]
    public void ReadmeExample_StringStyleAttribute()
    {
        var yaml = YamlSerializer.Serialize(new Job { Script = "echo one\necho two", Name = "build" });

        Assert.Equal("Script: |-\n  echo one\n  echo two\nName: build\n", yaml);
    }

    #region YamlStringStyleAttribute_Usage
    internal sealed class Job
    {
        [YamlStringStyle(ScalarStyle.Literal)]
        public string? Script { get; set; }

        public string? Name { get; set; }
    }
    #endregion

    [Fact]
    public void ReadmeExample_AmbiguousScalars()
    {
        #region YamlScalarStylePreferences_AmbiguousScalars
        var yaml = YamlSerializer.Serialize(new { A = "yes", B = "123", C = "plain" });
        #endregion

        Assert.Equal("A: yes\nB: \"123\"\nC: plain\n", yaml);
    }

    [Fact]
    public void ReadmeExample_Polymorphism()
    {
        #region YamlPolymorphism_RoundTrip
        var yaml = YamlSerializer.Serialize<Animal>(new Dog { Name = "Rex" });
        Assert.Equal("$type: dog\nName: Rex\n", yaml);

        var animal = YamlSerializer.Deserialize<Animal>(yaml);
        Assert.Equal("Rex", Assert.IsType<Dog>(animal).Name);
        #endregion
    }

    #region YamlPolymorphicAttribute_Usage
    [YamlPolymorphic]
    [YamlDerivedType(typeof(Dog), "dog")]
    [YamlDerivedType(typeof(Cat), "cat")]
    internal abstract class Animal
    {
        public string Name { get; set; } = "";
    }

    internal sealed class Dog : Animal;

    internal sealed class Cat : Animal;
    #endregion

    [Fact]
    public void ReadmeExample_InferClosedTypePolymorphismOnType()
    {
        var yaml = YamlSerializer.Serialize<Shape>(new Square());

        Assert.Equal("$type: Square\n", yaml);
        Assert.IsType<Square>(YamlSerializer.Deserialize<Shape>(yaml));
    }

    #region YamlPolymorphicAttribute_InferClosedTypePolymorphism
    [YamlPolymorphic(InferClosedTypePolymorphism = true)]
    public closed class Shape
    {
    }
    #endregion

    public sealed class Square : Shape;

    [Fact]
    public void ReadmeExample_FromObject()
    {
        #region YamlNode_FromObject
        var product = new Product { Id = 1, DisplayName = "Sample product" };

        var node = YamlNode.FromObject(product);
        var back = node.ToObject<Product>();
        Assert.Equal("Sample product", back!.DisplayName);
        #endregion
    }

    [Fact]
    public void ReadmeExample_SourceName()
    {
        #region YamlSerializerOptions_SourceName
        var options = new YamlSerializerOptions { SourceName = "config.yaml" };

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Id: [1, 2]", options));
        Assert.Equal("config.yaml: (Lin: 0, Col: 4, Chr: 4) - (Lin: 0, Col: 5, Chr: 5): Expected a Scalar token but found 'StartSequence'.", exception.Message);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Hardening()
    {
        #region YamlSerializerOptions_Hardening
        var options = new YamlSerializerOptions
        {
            MaxDepth = 32,
            MaxInputLength = 1_000_000,
            MaxNodeCount = 50_000,
            AllowAnchors = false,
            AllowAliases = false,
            UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow,
        };

        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Id: &id 1", options));
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Price: 10", options));
        #endregion
    }

    [Fact]
    public void Documentation_Files()
    {
        using var directory = TemporaryDirectory.Create();
        var path = directory.GetFullPath("product.yaml");

        SaveProduct(path, new Product { Id = 1, DisplayName = "Sample product" });
        Assert.Equal("Sample product", LoadProduct(path)!.DisplayName);
    }

    #region YamlSerializer_Files
    private static void SaveProduct(string path, Product product)
    {
        using var stream = File.Create(path);
        YamlSerializer.Serialize(stream, product); // Written as UTF-8
    }

    private static Product? LoadProduct(string path)
    {
        using var stream = File.OpenRead(path);
        return YamlSerializer.Deserialize<Product>(stream);
    }
    #endregion

    [Fact]
    public void Documentation_OptionsWith()
    {
        #region YamlSerializerOptions_With
        var strict = YamlSerializerOptions.Default with
        {
            UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow,
        };

        Assert.Equal(1, YamlSerializer.Deserialize<Product>("Id: 1\nPrice: 10")!.Id); // Price is ignored
        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Product>("Id: 1\nPrice: 10", strict));
        #endregion
    }

    [Fact]
    public void Documentation_WriteIndented()
    {
        #region YamlSerializerOptions_WriteIndented
        var product = new Product { Id = 1, DisplayName = "Table", Tags = ["new", "sale"] };

        var yaml = YamlSerializer.Serialize(product, new YamlSerializerOptions { WriteIndented = false });
        Assert.Equal("{Id: 1, name: Table, Tags: [new, sale]}\n", yaml);
        #endregion
    }

    [Fact]
    public void Documentation_BlockSequences()
    {
        #region YamlSerializerOptions_BlockSequences
        var value = new
        {
            Tags = new[] { "new", "sale" },
            Items = new[] { new { Id = 1, Name = "first" } },
        };

        Assert.Equal("""
            Tags:
              - new
              - sale
            Items:
              - Id: 1
                Name: first

            """, YamlSerializer.Serialize(value));

        var options = new YamlSerializerOptions
        {
            IndentBlockSequences = false,
            BlockSequenceMappingStyle = YamlSequenceItemStyle.Expanded,
        };

        Assert.Equal("""
            Tags:
            - new
            - sale
            Items:
            -
              Id: 1
              Name: first

            """, YamlSerializer.Serialize(value, options));
        #endregion
    }

    [Fact]
    public void Documentation_AmbiguousStrings()
    {
        #region YamlSerializerOptions_AmbiguousStrings
        var yaml = YamlSerializer.Serialize(new { A = "yes", B = "123", C = "true", D = "plain" });
        Assert.Equal("""
            A: yes
            B: "123"
            C: "true"
            D: plain

            """, yaml);
        #endregion
    }

    [Fact]
    public void Documentation_LiteralStrings()
    {
        #region YamlSerializerOptions_LiteralStrings
        var options = new YamlSerializerOptions
        {
            ScalarStylePreferences = new YamlScalarStylePreferences { StringStyle = ScalarStyle.Literal },
        };

        var yaml = YamlSerializer.Serialize(new { Script = "echo one\necho two\n" }, options);
        Assert.Equal("""
            Script: |
              echo one
              echo two

            """, yaml);
        #endregion
    }

    [Fact]
    public void Documentation_StringStyleAttribute()
    {
        #region YamlStringStyleAttribute_Serialize
        var yaml = YamlSerializer.Serialize(new Job { Script = "echo one\necho two", Name = "build" });
        Assert.Equal("""
            Script: |-
              echo one
              echo two
            Name: build

            """, yaml);
        #endregion
    }

    [Fact]
    public void Documentation_NumberHandling()
    {
        #region YamlNumberHandlingAttribute_Serialize
        var yaml = YamlSerializer.Serialize(new Server { Port = 8080 });
        Assert.Equal("Port: \"8080\"\n", yaml);

        Assert.Equal(8080, YamlSerializer.Deserialize<Server>(yaml)!.Port);
        #endregion

        Assert.Equal(1, YamlSerializer.Deserialize<Product>("Id: \"1\"")!.Id);
    }

    #region YamlNumberHandlingAttribute_Usage
    internal sealed class Server
    {
        [YamlNumberHandling(YamlNumberHandling.WriteAsString)]
        public int Port { get; set; }
    }
    #endregion

    [Fact]
    public void Documentation_Record()
    {
        #region YamlSerializer_RecordDeserialize
        var endpoint = YamlSerializer.Deserialize<Endpoint>("Url: https://example.com");
        Assert.Equal(30, endpoint!.Timeout);

        Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<Endpoint>("Timeout: 10")); // Url is missing
        #endregion
    }

    #region YamlSerializer_Record
    internal sealed record Endpoint(string Url, int Timeout = 30);
    #endregion

    [Fact]
    public void Documentation_Untyped()
    {
        #region YamlSerializer_Untyped
        var value = YamlSerializer.Deserialize<object>("""
            name: api
            replicas: 3
            ports: [80, 443]
            """);

        var root = Assert.IsType<Dictionary<object, object?>>(value);
        Assert.Equal("api", root["name"]);
        Assert.Equal(3L, root["replicas"]);
        var ports = Assert.IsType<List<object?>>(root["ports"]);
        Assert.Equal(443L, ports[1]);
        #endregion
    }

    [Fact]
    public void Documentation_ExceptionLocation()
    {
        #region YamlException_Location
        static string? Validate(string yaml)
        {
            try
            {
                YamlSerializer.Deserialize<Product>(yaml);
                return null;
            }
            catch (YamlException exception)
            {
                // Line and Column are zero-based
                return $"line {exception.Start.Line + 1}, column {exception.Start.Column + 1}";
            }
        }

        Assert.Null(Validate("Id: 1"));
        Assert.Equal("line 2, column 7", Validate("Id: 1\nTags: 3"));
        Assert.Equal("line 1, column 5", Validate("Id: [1"));
        #endregion
    }

    private sealed class Person
    {
        public string FirstName { get; set; } = string.Empty;

        public int Age { get; set; }
    }

    private sealed class OrderingModel
    {
        public string Zeta { get; set; } = string.Empty;

        public string Alpha { get; set; } = string.Empty;
    }

    private sealed class YamlNodePayload
    {
        public string Name { get; set; } = string.Empty;

        public YamlNode? Content { get; set; }
    }

    private sealed class StringPayload
    {
        public string Value { get; set; } = string.Empty;
    }

    private sealed class StringTypeInfo : YamlTypeInfo<string>
    {
        public StringTypeInfo(YamlSerializerOptions options) : base(options)
        {
        }

        public override void Write(YamlWriter writer, string value)
        {
            writer.WriteStartMapping();
            writer.WritePropertyName("value");
            writer.WriteScalar(value);
            writer.WriteEndMapping();
        }

        public override string Read(YamlReader reader)
        {
            if (reader.TokenType != YamlTokenType.StartMapping)
            {
                throw YamlThrowHelper.ThrowExpectedMapping(reader);
            }

            reader.Read();
            var value = string.Empty;
            while (reader.TokenType != YamlTokenType.EndMapping)
            {
                if (reader.TokenType != YamlTokenType.Scalar)
                {
                    throw YamlThrowHelper.ThrowExpectedScalarKey(reader);
                }

                var key = reader.ScalarValue ?? string.Empty;
                reader.Read();
                if (string.Equals(key, "value", StringComparison.Ordinal))
                {
                    if (reader.TokenType != YamlTokenType.Scalar)
                    {
                        throw YamlThrowHelper.ThrowExpectedScalar(reader);
                    }

                    value = reader.ScalarValue ?? string.Empty;
                    reader.Read();
                    continue;
                }

                reader.Skip();
            }

            reader.Read();
            return value;
        }
    }

    private sealed class StringTypeInfoResolver : IYamlTypeInfoResolver
    {
        public StringTypeInfoResolver(YamlTypeInfo typeInfo)
        {
            TypeInfo = typeInfo;
        }

        public YamlTypeInfo TypeInfo { get; }

        public YamlTypeInfo? GetTypeInfo(Type type, YamlSerializerOptions options)
        {
            return type == typeof(string) ? TypeInfo : null;
        }
    }

    private sealed class JsonAnnotatedPerson
    {
        [YamlPropertyOrder(-10)]
        public int Age { get; set; }

        [YamlPropertyName("first_name")]
        public string FirstName { get; set; } = string.Empty;

        public string? NickName { get; set; }

        [YamlInclude]
        public string Secret { get; private set; } = string.Empty;

        public void SetSecret(string secret)
        {
            Secret = secret;
        }
    }

    private sealed class YamlAndJsonNamedModel
    {
        [YamlPropertyName("yaml_name")]
        [YamlPropertyOrder(-100)]
        public string Name { get; set; } = string.Empty;

        public int Rank { get; set; }
    }

    [Fact]
    public void SerializeAndDeserializeRoundTrip()
    {
        var value = new Person { FirstName = "Ada", Age = 37 };
        var yaml = YamlSerializer.Serialize(value);
        var roundTrip = YamlSerializer.Deserialize<Person>(yaml);

        Assert.NotNull(roundTrip);
        Assert.Equal("Ada", roundTrip.FirstName);
        Assert.Equal(37, roundTrip.Age);
    }

    [Fact]
    public void ReflectionContext_YamlNodeRoot_DeserializesDynamicContent()
    {
        var yaml = "items:\n- one\n- two\n";

        var node = YamlSerializer.Deserialize<YamlNode>(yaml);

        Assert.IsType(typeof(YamlMapping), node);
        var mapping = (YamlMapping)node!;
        Assert.IsType(typeof(YamlSequence), mapping["items"]);
    }

    [Fact]
    public void ReflectionContext_YamlNodeRoot_PreservesOriginalNodeLocations()
    {
        var yaml = "foo: bar\n\nbaz:\n  bla: bloo\nseq:\n\n- item\n";

        var root = YamlSerializer.Deserialize<YamlMapping>(yaml)!;

        var baz = (YamlMapping)root["baz"]!;
        Assert.Equal(3, baz.MappingStart.Start.Line);

        var sequence = (YamlSequence)root["seq"]!;
        Assert.Equal(6, sequence.SequenceStart.Start.Line);
    }

    [Fact]
    public void ReflectionContext_YamlValueScalar_IsPublicAndPreservesOriginalNodeLocation()
    {
        var property = typeof(YamlValue).GetProperty(nameof(YamlValue.Scalar));
        Assert.NotNull(property);
        Assert.True(property.GetMethod!.IsPublic);
        Assert.True(property.SetMethod!.IsPublic);

        var root = YamlSerializer.Deserialize<YamlMapping>("key:\n value\n")!;
        var value = (YamlValue)root["key"]!;

        Assert.Equal(1, value.Scalar.Start.Line);
        Assert.Equal(1, value.Scalar.Start.Column);
    }

    [Fact]
    public void ReflectionContext_YamlNodeMember_RoundTripsDynamicContent()
    {
        var yaml = """
            Name: dynamic
            Content:
              values:
              - one
              - two
            """;

        var payload = YamlSerializer.Deserialize<YamlNodePayload>(yaml);

        Assert.NotNull(payload);
        Assert.Equal("dynamic", payload.Name);
        Assert.IsType(typeof(YamlMapping), payload.Content);

        var serialized = YamlSerializer.Serialize(payload);

        Assert.Contains("Content:", serialized);
        Assert.Contains("values:", serialized);
    }

    [Fact]
    public void ReflectionContext_YamlNodeMember_PreservesOriginalNodeLocations()
    {
        var yaml = """
            Name: dynamic
            Content:
              foo: bar

              baz:
                bla: bloo
            """;

        var payload = YamlSerializer.Deserialize<YamlNodePayload>(yaml)!;

        var content = (YamlMapping)payload.Content!;
        var baz = (YamlMapping)content["baz"]!;
        Assert.Equal(5, baz.MappingStart.Start.Line);
    }

    [Fact]
    public void MappingOrderDefaultsToDeclaration()
    {
        var yaml = YamlSerializer.Serialize(new OrderingModel
        {
            Zeta = "z",
            Alpha = "a",
        });

        var zetaIndex = yaml.IndexOf("Zeta:", StringComparison.Ordinal);
        var alphaIndex = yaml.IndexOf("Alpha:", StringComparison.Ordinal);
        Assert.True(zetaIndex >= 0);
        Assert.True(alphaIndex > zetaIndex);
    }

    [Fact]
    public void MappingOrderCanBeSorted()
    {
        var yaml = YamlSerializer.Serialize(
            new OrderingModel
            {
                Zeta = "z",
                Alpha = "a",
            },
            new YamlSerializerOptions
            {
                MappingOrder = YamlMappingOrderPolicy.Sorted,
            });

        var zetaIndex = yaml.IndexOf("Zeta:", StringComparison.Ordinal);
        var alphaIndex = yaml.IndexOf("Alpha:", StringComparison.Ordinal);
        Assert.True(alphaIndex >= 0);
        Assert.True(zetaIndex > alphaIndex);
    }

    [Fact]
    public void SerializeWithCamelCasePolicy()
    {
        var options = new YamlSerializerOptions { PropertyNamingPolicy = YamlNamingPolicy.CamelCase };
        var yaml = YamlSerializer.Serialize(new Person { FirstName = "Ada", Age = 37 }, options);

        Assert.Contains("firstName", yaml);
        Assert.Contains("age", yaml);
    }

    [Fact]
    public void TextReaderWriterOverloadsSupportExplicitTypeInfo()
    {
        var typeInfo = new StringTypeInfo(new YamlSerializerOptions());
        using var writer = new System.IO.StringWriter { NewLine = "\n" };

        YamlSerializer.Serialize(writer, (object)"hello", typeInfo);
        using var reader = new System.IO.StringReader(writer.ToString());
        var value = YamlSerializer.Deserialize(reader, typeInfo);

        Assert.Equal("value: hello\n", writer.ToString());
        Assert.Equal("hello", value);
    }

    [Fact]
    public void StreamOverloadsSupportExplicitTypeInfo()
    {
        var typeInfo = new StringTypeInfo(new YamlSerializerOptions());
        using var stream = new System.IO.MemoryStream();

        YamlSerializer.Serialize(stream, "hello", typeInfo);
        stream.Position = 0;
        var value = YamlSerializer.Deserialize(stream, typeInfo);

        Assert.Equal("hello", value);
        Assert.Equal("value: hello\n", System.Text.Encoding.UTF8.GetString(stream.ToArray()));
    }

    [Fact]
    public void SerializeToUtf8Bytes_Usage()
    {
        #region YamlSerializer_SerializeToUtf8Bytes
        var utf8Yaml = YamlSerializer.SerializeToUtf8Bytes(new Product
        {
            Id = 1,
            DisplayName = "Café",
            Tags = ["new"],
        });

        Assert.Equal("""
            Id: 1
            name: Café
            Tags:
              - new

            """u8.ToArray(), utf8Yaml);

        var product = YamlSerializer.Deserialize<Product>(utf8Yaml);
        Assert.Equal("Café", product!.DisplayName);
        #endregion
    }

    [Fact]
    public void SerializeToUtf8Bytes_OverloadsWriteTheBytesOfTheStreamOverloads()
    {
        var options = new YamlSerializerOptions();
        var typeInfo = new StringTypeInfo(options);
        var context = new CollectionConverterYamlContext();
        List<int?> values = [1, null, 3];

        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, values, options)), YamlSerializer.SerializeToUtf8Bytes(values, options));
        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, values, context)), YamlSerializer.SerializeToUtf8Bytes(values, context));
        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, (object)values, typeof(List<int?>), options)), YamlSerializer.SerializeToUtf8Bytes(values, typeof(List<int?>), options));
        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, (object)values, typeof(List<int?>), context)), YamlSerializer.SerializeToUtf8Bytes(values, typeof(List<int?>), context));
        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, "hello", typeInfo)), YamlSerializer.SerializeToUtf8Bytes("hello", typeInfo));
        Assert.Equal(SerializeToStream(stream => YamlSerializer.Serialize(stream, (object)"hello", (YamlTypeInfo)typeInfo)), YamlSerializer.SerializeToUtf8Bytes((object)"hello", (YamlTypeInfo)typeInfo));
        Assert.Equal("value: hello\n"u8.ToArray(), YamlSerializer.SerializeToUtf8Bytes("hello", typeInfo));

        static byte[] SerializeToStream(Action<Stream> serialize)
        {
            using var stream = new MemoryStream();
            serialize(stream);
            return stream.ToArray();
        }
    }

    [Fact]
    public void SerializeToUtf8Bytes_ValidatesArguments()
    {
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes(1, (YamlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes(1, null!, (YamlSerializerOptions?)null));
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes(1, null!, new CollectionConverterYamlContext()));
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes(1, typeof(int), (YamlSerializerContext)null!));
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes("hello", (YamlTypeInfo<string>)null!));
        Assert.Throws<ArgumentNullException>(() => YamlSerializer.SerializeToUtf8Bytes((object)"hello", (YamlTypeInfo)null!));
    }

    // The text is encoded by blocks: a character of several bytes, or a surrogate pair, can be split between two blocks
    [Theory]
    [InlineData("é")]
    [InlineData("€")]
    [InlineData("😀")]
    public void SerializeToUtf8Bytes_EncodesTheTextSplitBetweenBlocks(string character)
    {
        var values = new List<string>();
        for (var i = 0; i < 3000; i++)
        {
            values.Add(new string('a', i % 7) + character);
        }

        var expected = System.Text.Encoding.UTF8.GetBytes(YamlSerializer.Serialize(values));
        Assert.Equal(expected, YamlSerializer.SerializeToUtf8Bytes(values));

        using var stream = new MemoryStream();
        YamlSerializer.Serialize(stream, values);
        Assert.Equal(expected, stream.ToArray());
        Assert.Equal(values, YamlSerializer.Deserialize<List<string>>(expected));
    }

    // The bytes are kept in pooled segments that grow: a text of several segments is copied once, and the next call, which
    // reuses the writer of the thread, starts from an empty text
    [Fact]
    public void SerializeToUtf8Bytes_WritesTextsOfSeveralSegments()
    {
        var large = Enumerable.Range(0, 40_000).Select(i => "value " + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + " é😀").ToList();
        var small = new List<string> { "a", "b" };

        var expectedLarge = System.Text.Encoding.UTF8.GetBytes(YamlSerializer.Serialize(large));
        Assert.HasCountGreaterThan(512 * 1024, expectedLarge);
        Assert.Equal(expectedLarge, YamlSerializer.SerializeToUtf8Bytes(large));
        Assert.Equal("- a\n- b\n"u8.ToArray(), YamlSerializer.SerializeToUtf8Bytes(small));
        Assert.Equal(expectedLarge, YamlSerializer.SerializeToUtf8Bytes(large));
        Assert.Equal("- a\n- b\n"u8.ToArray(), YamlSerializer.SerializeToUtf8Bytes(small));
    }

    // The serializer buffers the text by blocks: the values that cross a block, and the strings longer than a block, are
    // written as they are, to every output
    [Fact]
    public void Serialize_WritesDocumentsLargerThanTheBuffer()
    {
        var value = new BufferedDocument
        {
            Numbers = [.. Enumerable.Range(0, 3000).Select(i => i * 1_000_003L)],
            Doubles = [.. Enumerable.Range(0, 1000).Select(i => i / 7.0)],
            Prices = [.. Enumerable.Range(0, 1000).Select(i => i / 100m)],
            Dates = [.. Enumerable.Range(0, 1000).Select(i => new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i))],
            Texts = [new string('a', 5000), "b" + new string(' ', 9000) + "c", new string('\n', 4200), "d"],
        };

        var yaml = YamlSerializer.Serialize(value);
        using var stringWriter = new StringWriter { NewLine = "\n" };
        YamlSerializer.Serialize(stringWriter, value);
        using var stream = new MemoryStream();
        YamlSerializer.Serialize(stream, value);
        var bufferWriter = new System.Buffers.ArrayBufferWriter<char>();
        YamlSerializer.Serialize(bufferWriter, value);

        Assert.Equal(yaml, stringWriter.ToString());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(yaml), stream.ToArray());
        Assert.Equal(System.Text.Encoding.UTF8.GetBytes(yaml), YamlSerializer.SerializeToUtf8Bytes(value));
        Assert.Equal(yaml, bufferWriter.WrittenSpan.ToString());

        var roundTrip = YamlSerializer.Deserialize<BufferedDocument>(yaml)!;
        Assert.Equal(value.Numbers, roundTrip.Numbers);
        Assert.Equal(value.Doubles, roundTrip.Doubles);
        Assert.Equal(value.Prices, roundTrip.Prices);
        Assert.Equal(value.Dates, roundTrip.Dates);
        Assert.Equal(value.Texts, roundTrip.Texts);
    }

    // Most strings are written plain without the checks of the other values they could read as. In a block collection,
    // the indicators that only start a node are ordinary characters after the first one; in a flow collection, the
    // flow indicators end the scalar.
    [Theory]
    [InlineData("user@example.com", "- user@example.com\n", "[user@example.com]\n")]
    [InlineData("a{b}", "- a{b}\n", "[\"a{b}\"]\n")]
    [InlineData("a,b", "- a,b\n", "[\"a,b\"]\n")]
    [InlineData("x?y", "- x?y\n", "[\"x?y\"]\n")]
    [InlineData("it's", "- it's\n", "[it's]\n")]
    [InlineData("a\"b", "- a\"b\n", "[a\"b]\n")]
    [InlineData("a#b", "- a#b\n", "[a#b]\n")]
    [InlineData("a #b", "- \"a #b\"\n", "[\"a #b\"]\n")]
    [InlineData("a: b", "- \"a: b\"\n", "[\"a: b\"]\n")]
    [InlineData("Note:", "- \"Note:\"\n", "[\"Note:\"]\n")]
    [InlineData("Customer 0", "- Customer 0\n", "[Customer 0]\n")]
    [InlineData("trailing ", "- \"trailing \"\n", "[\"trailing \"]\n")]
    [InlineData("nope", "- nope\n", "[nope]\n")]
    [InlineData("null", "- \"null\"\n", "[\"null\"]\n")]
    [InlineData("True", "- \"True\"\n", "[\"True\"]\n")]
    [InlineData("1 Main Street\nSpringfield", "- \"1 Main Street\\nSpringfield\"\n", "[\"1 Main Street\\nSpringfield\"]\n")]
    public void Serialize_PlainStrings(string value, string expectedBlock, string expectedFlow)
    {
        List<string> values = [value];

        Assert.Equal(expectedBlock, YamlSerializer.Serialize(values));
        Assert.Equal(expectedFlow, YamlSerializer.Serialize(values, new YamlSerializerOptions { WriteIndented = false }));
        Assert.Equal(values, YamlSerializer.Deserialize<List<string>>(expectedBlock));
        Assert.Equal(values, YamlSerializer.Deserialize<List<string>>(expectedFlow));
    }

    [Theory]
    [InlineData(YamlReferenceHandling.None)]
    [InlineData(YamlReferenceHandling.Preserve)]
    [InlineData(YamlReferenceHandling.PreserveMinimal)]
    public void Serialize_EndsTheLinesWithTheNewLineOfTheWriter(YamlReferenceHandling referenceHandling)
    {
        var options = new YamlSerializerOptions { ReferenceHandling = referenceHandling, ScalarStylePreferences = new() { StringStyle = ScalarStyle.Literal } };
        var value = new Dictionary<string, string> { ["a"] = "line 1\n\nline 2\n", ["b"] = new string('x', 5000) + "\ny\r", ["c"] = "" };
        var yaml = YamlSerializer.Serialize(value, options);
        Assert.False(yaml.Contains('\r', StringComparison.Ordinal));

        using var writer = new StringWriter { NewLine = "\r\n" };
        YamlSerializer.Serialize(writer, value, options);

        Assert.Equal(yaml.Replace("\n", "\r\n", StringComparison.Ordinal), writer.ToString());
        Assert.Equal(value, YamlSerializer.Deserialize<Dictionary<string, string>>(writer.ToString(), options));
    }

    [Fact]
    public void Serialize_NewLineExample()
    {
        #region YamlSerializer_NewLine
        using var writer = new StringWriter { NewLine = "\r\n" };
        YamlSerializer.Serialize(writer, new[] { 1, 2 });

        Assert.Equal("- 1\r\n- 2\r\n", writer.ToString());
        #endregion
    }

    [Fact]
    public void Serialize_IndentedTextWriter_IndentsEveryLine()
    {
        using var buffer = new StringWriter { NewLine = "\n" };
        using var writer = new System.CodeDom.Compiler.IndentedTextWriter(buffer, "  ") { Indent = 1 };
        YamlSerializer.Serialize(writer, new Dictionary<string, int[]> { ["a"] = [1, 2] });

        Assert.Equal("  a:\n    - 1\n    - 2\n", buffer.ToString());
    }

    [Fact]
    public void YamlWriter_EndsTheLinesWithTheNewLineOfTheWriter()
    {
        using var buffer = new StringWriter { NewLine = "\r\n" };
        var writer = new YamlWriter(buffer);
        writer.WriteStartSequence();
        writer.WriteScalar(1);
        writer.WriteScalar(2);
        writer.WriteEndSequence();

        Assert.Equal("- 1\r\n- 2", buffer.ToString());
    }

    // The text is buffered while it is written: what was written before an error still reaches the writer or the stream
    [Fact]
    public void Serialize_WritesTheTextBeforeAnErrorToTheWriter()
    {
        var options = new YamlSerializerOptions { Converters = [new FailingValueConverter()] };
        List<FailingValue> values = [new("a"), new("b"), new("fail"), new("c")];

        using var writer = new StringWriter { NewLine = "\n" };
        var exception = Assert.Throws<InvalidOperationException>(() => YamlSerializer.Serialize(writer, values, options));

        Assert.Equal("Cannot write 'fail'", exception.Message);
        Assert.Equal("- a\n- b", writer.ToString());

        using var stream = new FlushCountingStream();
        exception = Assert.Throws<InvalidOperationException>(() => YamlSerializer.Serialize(stream, values, options));

        Assert.Equal("Cannot write 'fail'", exception.Message);
        Assert.Equal("- a\n- b"u8.ToArray(), stream.ToArray());
        Assert.Equal(1, stream.FlushCount);
    }

    private sealed record FailingValue(string Name);

    private sealed class FailingValueConverter : YamlConverter<FailingValue>
    {
        public override FailingValue? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, FailingValue value)
        {
            if (value.Name == "fail")
                throw new InvalidOperationException("Cannot write 'fail'");

            writer.WriteScalar(value.Name);
        }
    }

    private sealed class BufferedDocument
    {
        public List<long>? Numbers { get; set; }

        public List<double>? Doubles { get; set; }

        public List<decimal>? Prices { get; set; }

        public List<DateTime>? Dates { get; set; }

        public List<string>? Texts { get; set; }
    }

    // A lone surrogate is not text: the writer reports it, whatever the output
    [Fact]
    public void SerializeToUtf8Bytes_RejectsLoneSurrogatesLikeSerialize()
    {
        Assert.Throws<YamlException>(() => YamlSerializer.Serialize("a\uD800b"));
        Assert.Throws<YamlException>(() => YamlSerializer.SerializeToUtf8Bytes("a\uD800b"));

        using var stream = new MemoryStream();
        Assert.Throws<YamlException>(() => YamlSerializer.Serialize(stream, "a\uD800b"));
    }

    [Fact]
    public void SerializeToStream_FlushesTheStream()
    {
        using var stream = new FlushCountingStream();
        YamlSerializer.Serialize(stream, new List<int> { 1, 2 });

        Assert.Equal(1, stream.FlushCount);
        Assert.Equal("- 1\n- 2\n"u8.ToArray(), stream.ToArray());
    }

    // A converter that serializes while it is serialized gets a writer of its own
    [Fact]
    public void SerializeToUtf8Bytes_SupportsNestedCalls()
    {
        var options = new YamlSerializerOptions { Converters = [new NestedSerializationConverter()] };

        var utf8Yaml = YamlSerializer.SerializeToUtf8Bytes(new List<NestedSerializationValue> { new("a"), new("b") }, options);

        Assert.Equal("- \"a: 1\\n\"\n- \"b: 1\\n\"\n"u8.ToArray(), utf8Yaml);
    }

    private sealed record NestedSerializationValue(string Name);

    private sealed class NestedSerializationConverter : YamlConverter<NestedSerializationValue>
    {
        public override NestedSerializationValue? Read(YamlReader reader) => throw new NotSupportedException();

        public override void Write(YamlWriter writer, NestedSerializationValue value)
        {
            var nested = YamlSerializer.SerializeToUtf8Bytes(new Dictionary<string, int>(StringComparer.Ordinal) { [value.Name] = 1 });
            writer.WriteScalar(System.Text.Encoding.UTF8.GetString(nested));
        }
    }

    private sealed class FlushCountingStream : MemoryStream
    {
        public int FlushCount { get; private set; }

        public override void Flush()
        {
            FlushCount++;
            base.Flush();
        }
    }

    [Fact]
    public void NonGenericTypeInfoOverloadsSerializeAndDeserializePayload()
    {
        YamlTypeInfo typeInfo = new StringTypeInfo(new YamlSerializerOptions());

        var yaml = YamlSerializer.Serialize((object)"hello", typeInfo);
        var value = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.Equal("value: hello\n", yaml);
        Assert.Equal("hello", value);
    }

    [Fact]
    public void SerializeWithExplicitTypeInfo()
    {
        var typeInfo = new StringTypeInfo(new YamlSerializerOptions());
        var yaml = YamlSerializer.Serialize("hello", typeInfo);
        var value = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.Equal("value: hello\n", yaml);
        Assert.Equal("hello", value);
    }

    [Fact]
    public void SerializeStringProperty_UsesPlainStyleWhenSafe()
    {
        var yaml = YamlSerializer.Serialize(new StringPayload { Value = "sample string" });

        Assert.Equal("Value: sample string\n", yaml);
    }

    [Fact]
    public void SerializeStringProperty_QuotesProblematicCharacters()
    {
        var yaml = YamlSerializer.Serialize(new StringPayload { Value = "sample: string" });

        Assert.Equal("Value: \"sample: string\"\n", yaml);
    }

    [Fact]
    public void SerializeWithResolverTypeInfo()
    {
        var typeInfo = new StringTypeInfo(new YamlSerializerOptions());
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = new StringTypeInfoResolver(typeInfo),
        };

        var yaml = YamlSerializer.Serialize("hello", typeof(string), options);
        var value = YamlSerializer.Deserialize(yaml, typeof(string), options);

        Assert.Equal("value: hello\n", yaml);
        Assert.Equal("hello", value);
    }

    [Fact]
    public void GetTypeInfo_ReturnsGenericMetadataFromResolver()
    {
        var typeInfo = new StringTypeInfo(new YamlSerializerOptions());
        var options = new YamlSerializerOptions
        {
            TypeInfoResolver = new StringTypeInfoResolver(typeInfo),
        };

        Assert.Same(typeInfo, options.GetTypeInfo<string>());
        Assert.True(options.TryGetTypeInfo<string>(out var resolved));
        Assert.Same(typeInfo, resolved);
    }

    [Fact]
    public void GetTypeInfo_AdaptsNonGenericMetadata()
    {
        var options = new YamlSerializerOptions();

        var typeInfo = options.GetTypeInfo<Person>();

        Assert.Equal(typeof(Person), typeInfo.Type);
        Assert.Same(options, typeInfo.Options);

        var yaml = YamlSerializer.Serialize(new Person { FirstName = "Ada", Age = 37 }, typeInfo);
        var value = YamlSerializer.Deserialize(yaml, typeInfo);

        Assert.NotNull(value);
        Assert.Equal("Ada", value.FirstName);
        Assert.Equal(37, value.Age);
    }

    [Fact]
    public void GetTypeInfo_AdaptsNonGenericMetadataForValueTypes()
    {
        var typeInfo = YamlSerializerOptions.Default.GetTypeInfo<int>();

        Assert.Equal(typeof(int), typeInfo.Type);
        Assert.Equal(42, YamlSerializer.Deserialize("42", typeInfo));
        Assert.Equal("42\n", YamlSerializer.Serialize(42, typeInfo));
    }

    [Fact]
    public void TryGetTypeInfo_ReturnsFalseWhenContextHasNoMetadata()
    {
        var context = new EmptyContext();
        var options = context.CreateOptions(o => o with { SourceName = "sample.yaml" });

        Assert.False(options.TryGetTypeInfo<Person>(out var typeInfo));
        Assert.Null(typeInfo);
    }

    [Fact]
    public void GetTypeInfo_ThrowsWhenContextHasNoMetadata()
    {
        var context = new EmptyContext();
        var options = context.CreateOptions(o => o with { SourceName = "sample.yaml" });

        _ = Assert.Throws<InvalidOperationException>(() => options.GetTypeInfo<Person>());
    }

    private sealed class EmptyContext : YamlSerializerContext
    {
        public override YamlTypeInfo? GetTypeInfo(Type type, YamlSerializerOptions options) => null;
    }

    [Fact]
    public void JsonAttributesAreRespectedByReflectionSerializer()
    {
        var person = new JsonAnnotatedPerson
        {
            Age = 37,
            FirstName = "Ada",
            NickName = null,
        };
        person.SetSecret("s3cr3t");

        var yaml = YamlSerializer.Serialize(person, new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull });
        var ageIndex = yaml.IndexOf("Age:", StringComparison.Ordinal);
        var firstNameIndex = yaml.IndexOf("first_name:", StringComparison.Ordinal);

        Assert.True(ageIndex >= 0);
        Assert.True(firstNameIndex > ageIndex);
        Assert.Contains("first_name: Ada", yaml);
        Assert.Contains("Secret: s3cr3t", yaml);
        Assert.DoesNotContain("NickName:", yaml);

        var roundTrip = YamlSerializer.Deserialize<JsonAnnotatedPerson>(
            "Age: 37\nfirst_name: Ada\nSecret: from-yaml");

        Assert.NotNull(roundTrip);
        Assert.Equal(37, roundTrip.Age);
        Assert.Equal("Ada", roundTrip.FirstName);
        Assert.Equal("from-yaml", roundTrip.Secret);
    }

    [Fact]
    public void YamlSpecificAttributesOverrideJsonAttributes()
    {
        var yaml = YamlSerializer.Serialize(new YamlAndJsonNamedModel
        {
            Name = "value",
            Rank = 7,
        });
        var yamlNameIndex = yaml.IndexOf("yaml_name:", StringComparison.Ordinal);
        var rankIndex = yaml.IndexOf("Rank:", StringComparison.Ordinal);

        Assert.True(yamlNameIndex >= 0);
        Assert.True(rankIndex > yamlNameIndex);
        Assert.DoesNotContain("json_name:", yaml);

        var roundTrip = YamlSerializer.Deserialize<YamlAndJsonNamedModel>("yaml_name: value\nRank: 7");
        Assert.NotNull(roundTrip);
        Assert.Equal("value", roundTrip.Name);
        Assert.Equal(7, roundTrip.Rank);
    }

    [Fact]
    public void EmptyPayload_NonNullableValueType_ReturnsDefault()
    {
        Assert.Equal(0, YamlSerializer.Deserialize<int>(""));
        Assert.Equal(0, YamlSerializer.Deserialize<int>(new StringReader("# comment only")));
        Assert.Equal(0, YamlSerializer.Deserialize<int>(new MemoryStream()));
        Assert.Null(YamlSerializer.Deserialize<int?>(""));
        Assert.True(YamlSerializer.TryDeserialize<int>("", out var value));
        Assert.Equal(0, value);
    }

    [Fact]
    public void ReflectionContext_YamlNodeMember_KeepsTagsStylesAndKeyAnchors()
    {
        var node = YamlSerializer.Deserialize<YamlNode>("tagged: !!str 1\nquoted: '2'\nlocal: !foo x\n&k key: v\nalias: *k\n");

        var yaml = YamlSerializer.Serialize(node);

        Assert.Equal("tagged: !!str 1\nquoted: '2'\nlocal: !foo x\n&k key: v\nalias: key\n", yaml);
        var values = YamlSerializer.Deserialize<Dictionary<string, object>>(yaml)!;
        Assert.Equal("1", values["tagged"]);
        Assert.Equal("2", values["quoted"]);
    }

    [Fact]
    public void ReflectionContext_YamlNodeMember_WritesCollectionKeysAsExplicitKeys()
    {
        var payload = YamlSerializer.Deserialize<YamlNodePayload>("Content: {[:a, 1  2], b: !local c, &x d: *x}\n")!;

        var yaml = YamlSerializer.Serialize(payload);

        Assert.Equal("Name: ''\nContent:\n  ? - :a\n    - 1  2\n  : \n  b: !local c\n  &x d: d\n", yaml);
        Assert.Equal(yaml, YamlSerializer.Serialize(YamlSerializer.Deserialize<YamlNodePayload>(yaml)));
    }

    [Theory]
    [InlineData("!e!foo x")]
    [InlineData("!e!foo [a]")]
    [InlineData("!e!foo {a: b}")]
    [InlineData("{a: [b, !e!foo c]}")]
    [InlineData("{!e!foo a: b}")]
    [InlineData("{? !e!foo [a] : b}")]
    public void YamlNode_TagThatIsNotAUri_IsNotWrittenInAFormThatCannotBeReadBack(string content)
    {
        // Such a tag needs a %TAG directive, which the serializer does not write
        var node = YamlSerializer.Deserialize<YamlNode>("%TAG !e! tag.com,2000:app/\n---\n" + content + "\n")!;
        foreach (var referenceHandling in (YamlReferenceHandling[])[YamlReferenceHandling.None, YamlReferenceHandling.PreserveMinimal])
        {
            var options = new YamlSerializerOptions { ReferenceHandling = referenceHandling };
            var exception = Assert.Throws<YamlException>(() => YamlSerializer.Serialize(node, options));
            Assert.Contains("The tag 'tag.com,2000:app/foo' cannot be written", exception.Message);
            Assert.Throws<YamlException>(() => YamlSerializer.Serialize(new YamlNodePayload { Content = node }, options));
            Assert.Throws<YamlException>(() => YamlSerializer.SerializeToUtf8Bytes(node, options));
            Assert.Throws<YamlException>(() => YamlSerializer.Serialize(new StringWriter(), node, options));
            Assert.Throws<YamlException>(() => YamlSerializer.Serialize(new MemoryStream(), node, options));
        }

        // The node itself writes the directive, and the serializer works again after the error
        var yaml = node.ToString();
        Assert.StartsWith("%TAG !t! tag.com,2000:app/", yaml);
        Assert.Equal(yaml, YamlSerializer.Deserialize<YamlNode>(yaml)!.ToString());
        Assert.Equal("!!str a\n", YamlSerializer.Serialize(new YamlValue("a")));
    }

    [Fact]
    public void YamlNode_TagOfADirectiveWithAUriPrefix_RoundTrips()
    {
        var node = YamlSerializer.Deserialize<YamlNode>("%TAG !e! tag:example.com,2000:app/\n---\n!e!foo x\n");

        var yaml = YamlSerializer.Serialize(node);

        Assert.Equal("!<tag:example.com,2000:app/foo> x\n", yaml);
        Assert.Equal("tag:example.com,2000:app/foo", YamlSerializer.Deserialize<YamlNode>(yaml)!.Tag);
    }

    [Theory]
    [InlineData("{[a, b]: c}")]
    [InlineData("{[]: c, {}: d, [a]: [], {a: b}: {}}")]
    [InlineData("{{a: b, c: d}: e, x: y}")]
    [InlineData("{&k [a, b]: c, !t {a: b}: d, &m !t [a]: [e, f]}")]
    [InlineData("{[[a, b], {c: d}]: e}")]
    [InlineData("{{[a]: b}: {[c]: d}}")]
    [InlineData("{? {? [a] : b} : c}")]
    [InlineData("[{[a]: b}, {[c]: {[d]: e}}]")]
    [InlineData("\n  ? [a]\n  : |\n    text\n  ? [b]\n  : - c\n  ? &k [d]\n  : e\n  ? - f\n  : |+\n    g\n\n  h: i\n")]
    [InlineData("\n  ? - |+\n      x\n\n  : v\n")]
    [InlineData("{[a]: }")]
    public void ReflectionContext_YamlNodeMember_RoundTripsCollectionKeys(string content)
    {
        foreach (var writeIndented in (bool[])[true, false])
        {
            var options = new YamlSerializerOptions { WriteIndented = writeIndented };
            var payload = YamlSerializer.Deserialize<YamlNodePayload>("Content: " + content + "\n", options)!;

            var yaml = YamlSerializer.Serialize(payload, options);

            var reloaded = YamlSerializer.Deserialize<YamlNodePayload>(yaml, options)!;
            Assert.Equal(YamlSerializer.Serialize(payload.Content, options), YamlSerializer.Serialize(reloaded.Content, options));
            Assert.Equal(yaml, YamlSerializer.Serialize(reloaded, options));
        }
    }
}
