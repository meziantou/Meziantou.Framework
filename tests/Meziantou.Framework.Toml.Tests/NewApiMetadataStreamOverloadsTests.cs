using System.IO;
using System.Text;
using Meziantou.Framework.Toml.Nodes;
using Meziantou.Framework.Toml.Serialization;

namespace Meziantou.Framework.Toml.Tests;

public sealed class NewApiMetadataStreamOverloadsTests
{
    private sealed class BuiltInContext : TomlSerializerContext
    {
        public override TomlTypeInfo? GetTypeInfo(System.Type type, TomlSerializerOptions options)
        {
            if (type == typeof(int)) return GetBuiltInTypeInfo<int>(options);
            if (type == typeof(TomlTable)) return GetBuiltInTypeInfo<TomlTable>(options);
            return null;
        }
    }

    [Fact]
    public void Serialize_Stream_ObjectTypeInfo_WritesToml()
    {
        var context = new BuiltInContext();
        var options = context.Options with { RootValueHandling = TomlRootValueHandling.WrapInRootKey };

        var typeInfo = context.GetTypeInfo(typeof(int), options);
        Assert.NotNull(typeInfo);

        using var stream = new MemoryStream();
        TomlSerializer.Serialize(stream, 123, typeInfo!);

        stream.Position = 0;
        using var reader = new StreamReader(stream);
        var toml = reader.ReadToEnd();

        Assert.Contains("value", toml);
        Assert.Contains("123", toml);
    }

    [Fact]
    public void Deserialize_Stream_ObjectTypeInfo_Works()
    {
        var context = new BuiltInContext();
        var typeInfo = context.GetTypeInfo(typeof(TomlTable), context.Options);
        Assert.NotNull(typeInfo);

        using var stream = new MemoryStream();
        using (var writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), bufferSize: 1024, leaveOpen: true))
        {
            writer.Write("a = 1\n");
        }

        stream.Position = 0;
        var table = (TomlTable)TomlSerializer.Deserialize(stream, typeInfo!)!;
        Assert.Equal(1L, (long)table["a"]!);
    }

    [Fact]
    public void Deserialize_String_ObjectTypeInfo_Works()
    {
        var context = new BuiltInContext();
        var typeInfo = context.GetTypeInfo(typeof(TomlTable), context.Options);
        Assert.NotNull(typeInfo);

        var table = (TomlTable)TomlSerializer.Deserialize("a = 1", typeInfo!)!;
        Assert.Equal(1L, (long)table["a"]!);
    }

    // The generated code reads a value type with ReadValue, which does not box it when the metadata is a TomlTypeInfo<T>. Other
    // metadata, such as the metadata of a converter added to the options, is read as an object.
    [Fact]
    public void ReadValue_ReadsAValueWithAnyMetadata()
    {
        var options = new TomlSerializerOptions { RootValueHandling = TomlRootValueHandling.WrapInRootKey };

        Assert.Equal(42, TomlSerializer.Deserialize("value = 42", new ReadValueTypeInfo<int>(options, new ObjectInt32TypeInfo(options))));
        Assert.Equal(42, TomlSerializer.Deserialize("value = 42", new ReadValueTypeInfo<int>(options, options.GetTypeInfo<int>())));
        Assert.Equal(42, TomlSerializer.Deserialize("value = 42", new ReadValueTypeInfo<int?>(options, options.GetTypeInfo<int?>())));
        Assert.Equal("a", TomlSerializer.Deserialize("value = 'a'", new ReadValueTypeInfo<string>(options, options.GetTypeInfo<string>())));
    }

    private sealed class ReadValueContext : TomlSerializerContext
    {
        public override TomlTypeInfo? GetTypeInfo(System.Type type, TomlSerializerOptions options) => null;

        public static T? Read<T>(TomlTypeInfo typeInfo, TomlReader reader) => ReadValue<T>(typeInfo, reader);
    }

    private sealed class ReadValueTypeInfo<T>(TomlSerializerOptions options, TomlTypeInfo inner) : TomlTypeInfo<T>(options)
    {
        public override T? Read(TomlReader reader) => ReadValueContext.Read<T>(inner, reader);

        public override void Write(TomlWriter writer, T value) => inner.Write(writer, value);
    }

    // Metadata that is not a TomlTypeInfo<int>
    private sealed class ObjectInt32TypeInfo(TomlSerializerOptions options) : TomlTypeInfo(typeof(int), options)
    {
        public override object? ReadAsObject(TomlReader reader)
        {
            var value = (int)reader.GetInt64();
            reader.Read();
            return value;
        }

        public override void Write(TomlWriter writer, object? value) => writer.WriteIntegerValue((int)value!);
    }
}
