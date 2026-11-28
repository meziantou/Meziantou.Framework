using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public sealed class NewApiSerializerOverloadTests
{
    private const string SampleToml = """
        name = "Ada"
        age = 37
        """;

    // Every public overload reads and writes the same document: each one is a thin wrapper, so a wrong argument or a missing
    // check shows here
    [Fact]
    public async Task EveryOverload_ReadsAndWritesTheSameDocument()
    {
        var context = TestTomlSerializerContext.Default;
        var expected = TomlSerializer.Serialize(new GeneratedPerson { Name = "Ada", Age = 37 }, context.GeneratedPerson);
        var methods = typeof(TomlSerializer).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(method => method.Name is nameof(TomlSerializer.Serialize) or nameof(TomlSerializer.SerializeAsync) or nameof(TomlSerializer.Deserialize) or nameof(TomlSerializer.DeserializeAsync) or nameof(TomlSerializer.TryDeserialize))
            // A span cannot be passed through reflection: the UTF-8 overloads are tested below
            .Where(method => !method.GetParameters().Any(parameter => parameter.ParameterType.IsByRefLike))
            .ToList();

        foreach (var method in methods)
        {
            var target = method.IsGenericMethodDefinition ? method.MakeGenericMethod(typeof(GeneratedPerson)) : method;
            var isWrite = method.Name.StartsWith("Serialize", StringComparison.Ordinal);
            var parameters = target.GetParameters();
            var arguments = new object?[parameters.Length];
            MemoryStream? outputStream = null;
            StringWriter? outputWriter = null;
            System.Buffers.ArrayBufferWriter<byte>? outputBuffer = null;
            for (var i = 0; i < parameters.Length; i++)
            {
                var type = parameters[i].ParameterType;
                arguments[i] = type switch
                {
                    _ when parameters[i].IsOut => null,
                    _ when type == typeof(string) => SampleToml,
                    _ when type == typeof(TextReader) => new StringReader(SampleToml),
                    _ when type == typeof(TextWriter) => outputWriter = new StringWriter(),
                    _ when type == typeof(System.Buffers.IBufferWriter<byte>) => outputBuffer = new System.Buffers.ArrayBufferWriter<byte>(),
                    _ when type == typeof(TomlDocument) => TomlDocument.Parse(SampleToml),
                    _ when type == typeof(Stream) => isWrite ? outputStream = new MemoryStream() : new MemoryStream(Encoding.UTF8.GetBytes(SampleToml)),
                    _ when type == typeof(Type) => typeof(GeneratedPerson),
                    _ when type == typeof(TomlSerializerOptions) => context.Options,
                    _ when type == typeof(TomlSerializerContext) => context,
                    _ when typeof(TomlTypeInfo).IsAssignableFrom(type) => context.GeneratedPerson,
                    _ when type == typeof(CancellationToken) => TestContext.Current.CancellationToken,
                    _ when type == typeof(GeneratedPerson) || type == typeof(object) => new GeneratedPerson { Name = "Ada", Age = 37 },
                    _ => throw new InvalidOperationException($"No argument for {parameters[i]} of {method}"),
                };
            }

            var result = target.Invoke(obj: null, arguments);
            if (result is Task task)
            {
                await task;
            }
            else if (result is not null && result.GetType().IsGenericType && result.GetType().GetGenericTypeDefinition() == typeof(ValueTask<>))
            {
                var asTask = (Task)result.GetType().GetMethod(nameof(ValueTask<>.AsTask))!.Invoke(result, parameters: null)!;
                await asTask;
                // The task is completed: its result is read without blocking
                result = asTask.GetType().GetProperty("Result")!.GetValue(asTask);
            }

            var description = target.ToString();
            if (isWrite)
            {
                var written = result as string ?? outputWriter?.ToString() ?? (outputBuffer is not null ? Encoding.UTF8.GetString(outputBuffer.WrittenSpan) : Encoding.UTF8.GetString(outputStream!.ToArray()));
                Assert.Equal(expected, written, description);
            }
            else
            {
                if (method.Name == nameof(TomlSerializer.TryDeserialize))
                {
                    Assert.True((bool)result!, description);
                    result = arguments[Array.FindIndex(parameters, parameter => parameter.IsOut)];
                }

                var person = Assert.IsType<GeneratedPerson>(result);
                Assert.Equal(("Ada", 37), (person.Name, person.Age));
            }
        }

        Assert.HasCount(74, methods);
    }

    [Fact]
    public void Utf8Overloads_ReadAndWriteTheSameDocument()
    {
        var context = TestTomlSerializerContext.Default;
        var person = new GeneratedPerson { Name = "Ada", Age = 37 };
        var expected = Encoding.UTF8.GetBytes(TomlSerializer.Serialize(person, context.GeneratedPerson));
        var utf8 = Encoding.UTF8.GetBytes(SampleToml);

        Assert.Equal(expected, TomlSerializer.SerializeToUtf8Bytes(person, context.GeneratedPerson));
        Assert.Equal(expected, TomlSerializer.SerializeToUtf8Bytes(person, context));
        Assert.Equal(expected, TomlSerializer.SerializeToUtf8Bytes((object)person, (TomlTypeInfo)context.GeneratedPerson));
        Assert.Equal(("Ada", 37L), Read(TomlSerializer.Deserialize(utf8, context.GeneratedPerson)));
        Assert.Equal(("Ada", 37L), Read(TomlSerializer.Deserialize<GeneratedPerson>(utf8, context)));
        Assert.Equal(("Ada", 37L), Read((GeneratedPerson?)TomlSerializer.Deserialize(utf8, (TomlTypeInfo)context.GeneratedPerson)));
        Assert.True(TomlSerializer.TryDeserialize(utf8, context.GeneratedPerson, out var value));
        Assert.Equal(("Ada", 37L), Read(value));
        Assert.False(TomlSerializer.TryDeserialize("Name = "u8, context.GeneratedPerson, out _));

        static (string?, long) Read(GeneratedPerson? value) => (value!.Name, value.Age);
    }

    [Fact]
    public void Deserialize_String_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        var person = TomlSerializer.Deserialize<GeneratedPerson>(SampleToml, context);

        Assert.NotNull(person);
        Assert.Equal("Ada", person!.Name);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void Deserialize_String_Type_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        var result = TomlSerializer.Deserialize(SampleToml, typeof(GeneratedPerson), context);

        Assert.NotNull(result);
        Assert.IsAssignableTo<GeneratedPerson>(result);
        var person = (GeneratedPerson)result!;
        Assert.Equal("Ada", person.Name);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void Deserialize_Stream_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            writer.Write(SampleToml);
        }

        stream.Position = 0;
        var person = TomlSerializer.Deserialize<GeneratedPerson>(stream, context);

        Assert.NotNull(person);
        Assert.Equal("Ada", person!.Name);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void Deserialize_TextReader_WithTypeInfo_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var reader = new StringReader(SampleToml);
        var person = TomlSerializer.Deserialize(reader, context.GeneratedPerson);

        Assert.NotNull(person);
        Assert.Equal("Ada", person!.Name);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void Deserialize_TextReader_Type_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var reader = new StringReader(SampleToml);
        var result = TomlSerializer.Deserialize(reader, typeof(GeneratedPerson), context);

        Assert.NotNull(result);
        Assert.IsAssignableTo<GeneratedPerson>(result);
    }

    [Fact]
    public void Deserialize_Stream_WithTypeInfo_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            writer.Write(SampleToml);
        }

        stream.Position = 0;
        var person = TomlSerializer.Deserialize(stream, context.GeneratedPerson);

        Assert.NotNull(person);
        Assert.Equal("Ada", person!.Name);
        Assert.Equal(37, person.Age);
    }

    [Fact]
    public void Serialize_TextWriter_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var writer = new StringWriter();
        TomlSerializer.Serialize(writer, new GeneratedPerson { Name = "Ada", Age = 37 }, context);
        var toml = writer.ToString();

        var roundtrip = TomlSerializer.Deserialize(toml, context.GeneratedPerson);
        Assert.NotNull(roundtrip);
        Assert.Equal("Ada", roundtrip!.Name);
        Assert.Equal(37, roundtrip.Age);
    }

    [Fact]
    public void Serialize_Stream_WithContext_Works()
    {
        var context = TestTomlSerializerContext.Default;
        using var stream = new MemoryStream();
        TomlSerializer.Serialize(stream, new GeneratedPerson { Name = "Ada", Age = 37 }, context);
        stream.Position = 0;

        var roundtrip = TomlSerializer.Deserialize(stream, context.GeneratedPerson);
        Assert.NotNull(roundtrip);
        Assert.Equal("Ada", roundtrip!.Name);
        Assert.Equal(37, roundtrip.Age);
    }

    [Theory]
    [InlineData("name = \"Ada\"\nage = 37\n", true)]
    [InlineData("name = \"Ada\"\nage = \"not-a-number\"\n", false)]
    public void TryDeserialize_WithTypeInfo_ReportsSuccess(string toml, bool expected)
    {
        var typeInfo = TestTomlSerializerContext.Default.GeneratedPerson;
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(toml));
        using var genericStream = new MemoryStream(Encoding.UTF8.GetBytes(toml));

        Assert.Equal(expected, TomlSerializer.TryDeserialize(toml, typeInfo, out var fromString));
        Assert.Equal(expected, TomlSerializer.TryDeserialize(new StringReader(toml), typeInfo, out var fromReader));
        Assert.Equal(expected, TomlSerializer.TryDeserialize(genericStream, typeInfo, out var fromStream));
        Assert.Equal(expected, TomlSerializer.TryDeserialize(toml, (TomlTypeInfo)typeInfo, out var untypedFromString));
        Assert.Equal(expected, TomlSerializer.TryDeserialize(new StringReader(toml), (TomlTypeInfo)typeInfo, out var untypedFromReader));
        Assert.Equal(expected, TomlSerializer.TryDeserialize(stream, (TomlTypeInfo)typeInfo, out var untypedFromStream));
        foreach (var value in new object?[] { fromString, fromReader, fromStream, untypedFromString, untypedFromReader, untypedFromStream })
        {
            Assert.Equal(expected ? 37 : null, (value as GeneratedPerson)?.Age);
        }
    }

    [Fact]
    public void TryDeserialize_String_WithContext_ReturnsFalseOnFailure()
    {
        var context = TestTomlSerializerContext.Default;
        var invalid = "name = \"Ada\"\nage = \"not-a-number\"\n";

        var ok = TomlSerializer.TryDeserialize<GeneratedPerson>(invalid, context, out var value);

        Assert.False(ok);
        Assert.Null(value);
    }

    [Fact]
    public void Serialize_ValueOfAnotherType_ThrowsArgumentException()
    {
        var person = new GeneratedPerson { Name = "Ada" };

        Assert.Throws<ArgumentException>(() => TomlSerializer.Serialize(person, typeof(string)));
        Assert.Throws<ArgumentException>(() => TomlSerializer.Serialize("text", typeof(GeneratedPerson), TestTomlSerializerContext.Default));
        Assert.Throws<ArgumentException>(() => TomlSerializer.Serialize(42, (TomlTypeInfo)TestTomlSerializerContext.Default.GeneratedPerson));
        Assert.Equal("value = 1\n", TomlSerializer.Serialize(1, typeof(int?), new TomlSerializerOptions { RootValueHandling = TomlRootValueHandling.WrapInRootKey }).ReplaceLineEndings("\n"));
    }

    [Fact]
    public void TryDeserialize_TypeMissingFromTheContext_Throws()
    {
        Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize<NotInContext>(SampleToml, TestTomlSerializerContext.Default, out _));
    }

    [Theory]
    [InlineData(typeof(ConfigMemberConverter))]
    [InlineData(typeof(ConfigTwoConstructors))]
    [InlineData(typeof(ConfigStringStyleOnInt))]
    [InlineData(typeof(ConfigTwoExtensionData))]
    [InlineData(typeof(ConfigDuplicateDiscriminator))]
    [InlineData(typeof(ConfigSingleOrArrayOnInt))]
    [InlineData(typeof(ConfigPopulateOnConstructorType))]
    [InlineData(typeof(ConfigDuplicateName))]
    [InlineData(typeof(ConfigThroughConverter))]
    [InlineData(typeof(ConfigAbstractMember))]
    public void TryDeserialize_ModelConfigurationError_Throws(Type type)
    {
        Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize("A = 1\nItems = [{ A = 1 }]\n", type, out _));
    }

    private sealed class ConfigMemberConverter
    {
        [TomlConverter(typeof(string))]
        public int A { get; set; }
    }

    private sealed class ConfigTwoConstructors
    {
        public ConfigTwoConstructors(int a) => A = a;

        public ConfigTwoConstructors(string a) => A = a.Length;

        public int A { get; }
    }

    private sealed class ConfigStringStyleOnInt
    {
        [TomlStringStyle(TomlStringStyle.Literal)]
        public int A { get; set; }
    }

    private sealed class ConfigTwoExtensionData
    {
        [TomlExtensionData]
        public Dictionary<string, object>? First { get; set; }

        [TomlExtensionData]
        public Dictionary<string, object>? Second { get; set; }
    }

    [TomlPolymorphic(TypeDiscriminatorPropertyName = "kind")]
    [TomlDerivedType(typeof(ConfigDerivedA), "x")]
    [TomlDerivedType(typeof(ConfigDerivedB), "x")]
    private class ConfigDuplicateDiscriminator
    {
        public int A { get; set; }
    }

    private sealed class ConfigDerivedA : ConfigDuplicateDiscriminator
    {
    }

    private sealed class ConfigDerivedB : ConfigDuplicateDiscriminator
    {
    }

    private abstract class ConfigAbstractItem
    {
        public int A { get; set; }
    }

    private sealed class ConfigAbstractMember
    {
        public List<ConfigAbstractItem>? Items { get; set; }
    }

    // A converter that reads its value with the metadata of the library, where the configuration error comes from
    private sealed class ConfigThroughConverter
    {
        [TomlConverter(typeof(ConfigDelegatingConverter))]
        public List<ConfigDuplicateName>? Items { get; set; }
    }

    private sealed class ConfigDelegatingConverter : TomlConverter<List<ConfigDuplicateName>>
    {
        public override List<ConfigDuplicateName>? Read(TomlReader reader) => reader.Options.GetTypeInfo<List<ConfigDuplicateName>>().Read(reader);

        public override void Write(TomlWriter writer, List<ConfigDuplicateName> value) => throw new NotSupportedException();
    }

    private sealed class ConfigDuplicateName
    {
        [TomlPropertyName("A")]
        public int First { get; set; }

        [TomlPropertyName("A")]
        public int Second { get; set; }
    }

    [Fact]
    public void TryDeserialize_NamesThatDifferOnlyByCaseWhenCaseInsensitive_Throws()
    {
        var options = new TomlSerializerOptions { PropertyNameCaseInsensitive = true };

        Assert.Throws<TomlException>(() => TomlSerializer.TryDeserialize<ConfigCaseNames>("Name = 'a'", out _, options));
        Assert.True(TomlSerializer.TryDeserialize<ConfigCaseNames>("Name = 'a'", out _));
    }

    private sealed class ConfigCaseNames
    {
        public string? Name { get; set; }

        [TomlPropertyName("name")]
        public string? Other { get; set; }
    }

    private sealed class ConfigPopulateOnConstructorType
    {
        public ConfigPopulateOnConstructorType(int a) => A = a;

        public int A { get; }

        [TomlObjectCreationHandling(TomlObjectCreationHandling.Populate)]
        public List<int> Items { get; } = [];
    }

    private sealed class ConfigSingleOrArrayOnInt
    {
        [TomlSingleOrArray]
        public int A { get; set; }
    }

    [Fact]
    public void TryDeserialize_NullResult_ReturnsFalse()
    {
        var options = new TomlSerializerOptions { Converters = [new NullResultConverter()] };

        Assert.False(TomlSerializer.TryDeserialize<NotInContext>(SampleToml, out var value, options));
        Assert.Null(value);
    }

    private sealed class NotInContext
    {
    }

    private sealed class NullResultConverter : TomlConverter<NotInContext>
    {
        public override NotInContext? Read(TomlReader reader)
        {
            reader.Skip();
            return null;
        }

        public override void Write(TomlWriter writer, NotInContext value) => throw new NotSupportedException();
    }

    [Fact]
    public void TryDeserialize_Stream_WithContext_ReturnsFalseOnFailure()
    {
        var context = TestTomlSerializerContext.Default;
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            writer.Write("name = \"Ada\"\nage = \"not-a-number\"\n");
        }

        stream.Position = 0;
        var ok = TomlSerializer.TryDeserialize<GeneratedPerson>(stream, context, out var value);

        Assert.False(ok);
        Assert.Null(value);
    }

    [Fact]
    public void TryDeserialize_TextReader_Type_WithContext_ReturnsFalseOnFailure()
    {
        var context = TestTomlSerializerContext.Default;
        using var reader = new StringReader("name = \"Ada\"\nage = \"not-a-number\"\n");

        var ok = TomlSerializer.TryDeserialize(reader, typeof(GeneratedPerson), context, out var value);

        Assert.False(ok);
        Assert.Null(value);
    }

    [Fact]
    public void TryDeserialize_Stream_Type_WithContext_ReturnsFalseOnFailure()
    {
        var context = TestTomlSerializerContext.Default;
        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            writer.Write("name = \"Ada\"\nage = \"not-a-number\"\n");
        }

        stream.Position = 0;

        var ok = TomlSerializer.TryDeserialize(stream, typeof(GeneratedPerson), context, out var value);

        Assert.False(ok);
        Assert.Null(value);
    }

    [Theory]
    [InlineData("name = \"a\"\nage = \"abc\"\n")]
    [InlineData("name = 1\nage = 1\n")]
    [InlineData("name = \"a\"\nage = [1]\n")]
    [InlineData("name = \"a\"\nage = 1.5\n")]
    public void Deserialize_InvalidValue_ReportsTheSameErrorWithReflectionAndGeneratedCode(string toml)
    {
        var reflectionError = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<GeneratedPerson>(toml, CamelCaseOptions));
        var generatedError = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<GeneratedPerson>(toml, TestTomlSerializerContext.Default));

        Assert.Equal(reflectionError.Message, generatedError.Message);
        Assert.DoesNotContain("using converter", generatedError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DeserializeAsync_AllOverloads_ReadTheStream()
    {
        var context = TestTomlSerializerContext.Default;
        var cancellationToken = TestContext.Current.CancellationToken;

        AssertPerson(await ReadAsync(stream => TomlSerializer.DeserializeAsync<GeneratedPerson>(stream, CamelCaseOptions, cancellationToken)));
        AssertPerson(await ReadAsync(stream => TomlSerializer.DeserializeAsync<GeneratedPerson>(stream, context, cancellationToken)));
        AssertPerson(await ReadAsync(stream => TomlSerializer.DeserializeAsync(stream, context.GeneratedPerson, cancellationToken)));
        AssertPerson((GeneratedPerson?)await ReadAsync(stream => TomlSerializer.DeserializeAsync(stream, typeof(GeneratedPerson), CamelCaseOptions, cancellationToken)));
        AssertPerson((GeneratedPerson?)await ReadAsync(stream => TomlSerializer.DeserializeAsync(stream, typeof(GeneratedPerson), context, cancellationToken)));
        AssertPerson((GeneratedPerson?)await ReadAsync(stream => TomlSerializer.DeserializeAsync(stream, (TomlTypeInfo)context.GeneratedPerson, cancellationToken)));

        static void AssertPerson(GeneratedPerson? person)
        {
            Assert.NotNull(person);
            Assert.Equal("Ada", person.Name);
            Assert.Equal(37, person.Age);
        }
    }

    [Fact]
    public async Task SerializeAsync_AllOverloads_WriteTheSameAsSerialize()
    {
        var context = TestTomlSerializerContext.Default;
        var cancellationToken = TestContext.Current.CancellationToken;
        var person = new GeneratedPerson { Name = "Ada", Age = 37 };
        var expected = TomlSerializer.Serialize(person, context);

        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, CamelCaseOptions, cancellationToken)));
        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, context, cancellationToken)));
        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, context.GeneratedPerson, cancellationToken)));
        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, typeof(GeneratedPerson), CamelCaseOptions, cancellationToken)));
        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, typeof(GeneratedPerson), context, cancellationToken)));
        Assert.Equal(expected, await WriteAsync(stream => TomlSerializer.SerializeAsync(stream, person, (TomlTypeInfo)context.GeneratedPerson, cancellationToken)));

        static async Task<string> WriteAsync(Func<Stream, Task> write)
        {
            using var stream = new AsyncOnlyStream(allowSynchronousIO: false);
            await write(stream);
            return Encoding.UTF8.GetString(stream.ToArray());
        }
    }

    [Fact]
    public async Task DeserializeAsync_Canceled_Throws()
    {
        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ReadAsync(stream => TomlSerializer.DeserializeAsync(stream, TestTomlSerializerContext.Default.GeneratedPerson, cancellationTokenSource.Token)));
    }

    [Fact]
    public async Task MaxInputLength_LongerInput_Throws()
    {
        var options = new TomlSerializerOptions { MaxInputLength = SampleToml.Length - 1 };
        var cancellationToken = TestContext.Current.CancellationToken;

        var ex = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Nodes.TomlTable>(SampleToml, options));
        Assert.Contains(nameof(TomlSerializerOptions.MaxInputLength), ex.Message, StringComparison.Ordinal);
        using (var reader = new StringReader(SampleToml))
        {
            Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Nodes.TomlTable>(reader, options));
        }

        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(SampleToml)))
        {
            Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Nodes.TomlTable>(stream, options));
        }

        Assert.False(TomlSerializer.TryDeserialize<Nodes.TomlTable>(SampleToml, out _, options));
        await Assert.ThrowsAsync<TomlException>(async () => await ReadAsync(stream => TomlSerializer.DeserializeAsync<Nodes.TomlTable>(stream, options, cancellationToken)));

        var exactOptions = options with { MaxInputLength = SampleToml.Length };
        Assert.NotNull(TomlSerializer.Deserialize<Nodes.TomlTable>(SampleToml, exactOptions));
        using (var reader = new StringReader(SampleToml))
        {
            Assert.NotNull(TomlSerializer.Deserialize<Nodes.TomlTable>(reader, exactOptions));
        }

        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(SampleToml)))
        {
            Assert.NotNull(TomlSerializer.Deserialize<Nodes.TomlTable>(stream, exactOptions));
        }

        Assert.NotNull(await ReadAsync(stream => TomlSerializer.DeserializeAsync<Nodes.TomlTable>(stream, exactOptions, cancellationToken)));
    }

    [Fact]
    public async Task MaxInputLength_EndlessStream_StopsReading()
    {
        var options = new TomlSerializerOptions { MaxInputLength = 1_000_000 };
        using var stream = new EndlessStream();

        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<Nodes.TomlTable>(stream, options));
        await Assert.ThrowsAsync<TomlException>(async () => await TomlSerializer.DeserializeAsync<Nodes.TomlTable>(stream, options, TestContext.Current.CancellationToken));
    }

    // The naming policy of TestTomlSerializerContext, for the overloads that use reflection
    private static readonly TomlSerializerOptions CamelCaseOptions = new() { PropertyNamingPolicy = TomlNamingPolicy.CamelCase };

    private static async Task<T> ReadAsync<T>(Func<Stream, ValueTask<T>> read)
    {
        using var stream = new AsyncOnlyStream(allowSynchronousIO: true);
        stream.Write(Encoding.UTF8.GetBytes(SampleToml));
        stream.Position = 0;
        stream.AllowSynchronousIO = false;
        return await read(stream);
    }

    [Fact]
    public void MaxInputLength_Negative_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new TomlSerializerOptions { MaxInputLength = -1 });
    }

    // Like an ASP.NET Core request or response body, which rejects synchronous I/O
    private sealed class AsyncOnlyStream(bool allowSynchronousIO) : Stream
    {
        private readonly MemoryStream _inner = new();

        public bool AllowSynchronousIO { get; set; } = allowSynchronousIO;

        public override bool CanRead => true;

        public override bool CanSeek => true;

        public override bool CanWrite => true;

        public override long Length => _inner.Length;

        public override long Position { get => _inner.Position; set => _inner.Position = value; }

        public byte[] ToArray() => _inner.ToArray();

        public override void Flush() => EnsureSynchronousIO();

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override int Read(byte[] buffer, int offset, int count)
        {
            EnsureSynchronousIO();
            return _inner.Read(buffer, offset, count);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ValueTask.FromResult(_inner.Read(buffer.Span));
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureSynchronousIO();
            _inner.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _inner.Write(buffer.Span);
            return ValueTask.CompletedTask;
        }

        public override long Seek(long offset, SeekOrigin origin) => _inner.Seek(offset, origin);

        public override void SetLength(long value) => _inner.SetLength(value);

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }

        private void EnsureSynchronousIO()
        {
            if (!AllowSynchronousIO)
            {
                throw new InvalidOperationException("Synchronous I/O is disallowed.");
            }
        }
    }

    private sealed class EndlessStream : Stream
    {
        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            buffer.AsSpan(offset, count).Fill((byte)'#');
            return count;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
