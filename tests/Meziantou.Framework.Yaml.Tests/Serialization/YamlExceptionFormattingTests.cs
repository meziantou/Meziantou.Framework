using System.Text;
using Meziantou.Framework.Yaml.Nodes;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlExceptionFormattingTests
{
    [Fact]
    public void YamlException_FormatsMessageWithoutSourceName()
    {
        var ex = new YamlException(new Mark(1, 2, 3), new Mark(4, 5, 6), "boom");

        Assert.Contains("(Lin: 2, Col: 3, Chr: 1)", ex.Message);
        Assert.Contains("(Lin: 5, Col: 6, Chr: 4)", ex.Message);
        Assert.Contains("boom", ex.Message);
        Assert.Null(ex.SourceName);
        Assert.Equal(1, ex.Start.Index);
        Assert.Equal(4, ex.End.Index);
    }

    [Fact]
    public void YamlException_FormatsMessageWithSourceNameAndInnerException()
    {
        var inner = new InvalidOperationException("inner");
        var ex = new YamlException("file.yaml", new Mark(0, 0, 0), new Mark(1, 0, 1), "outer", inner);

        Assert.Contains("file.yaml:", ex.Message);
        Assert.Contains("outer", ex.Message);
        Assert.Same(inner, ex.InnerException);
        Assert.Equal("file.yaml", ex.SourceName);
    }

    [Fact]
    public void SyntaxAndSemanticErrorExceptions_AreYamlExceptions()
    {
        var syntax = new SyntaxErrorException(new Mark(0, 0, 0), new Mark(1, 0, 1), "syntax");
        Assert.IsAssignableTo<YamlException>(syntax);

        var semantic = new SemanticErrorException(new Mark(0, 0, 0), new Mark(1, 0, 1), "semantic");
        Assert.IsAssignableTo<YamlException>(semantic);
    }

    [Fact]
    public void SyntaxAndSemanticErrorExceptions_FormatsMessageWithSourceName()
    {
        var inner = new InvalidOperationException("inner");
        var syntax = new SyntaxErrorException("file.yaml", new Mark(0, 0, 0), new Mark(1, 0, 1), "syntax", inner);
        Assert.Equal("file.yaml: (Lin: 0, Col: 0, Chr: 0) - (Lin: 0, Col: 1, Chr: 1): syntax", syntax.Message);
        Assert.Equal("file.yaml", syntax.SourceName);
        Assert.Same(inner, syntax.InnerException);

        var semantic = new SemanticErrorException(sourceName: null, new Mark(0, 0, 0), new Mark(1, 0, 1), "semantic", innerException: null);
        Assert.Equal("(Lin: 0, Col: 0, Chr: 0) - (Lin: 0, Col: 1, Chr: 1): semantic", semantic.Message);
        Assert.Null(semantic.SourceName);
    }

    public static TheoryData<string> DeserializeEntryPoints => ["String", "Utf8", "Stream", "TextReader", "YamlStream"];

    [Theory]
    [MemberData(nameof(DeserializeEntryPoints))]
    public void SyntaxError_WithSourceName_KeepsTypeAndFormatsPositionOnce(string entryPoint)
    {
        const string Yaml = "name: api\nports: [80, 443";
        const string Position = "(Lin: 1, Col: 15, Chr: 25) - (Lin: 1, Col: 15, Chr: 25)";

        var withoutSourceName = Assert.Throws<SyntaxErrorException>(() => Load(entryPoint, Yaml, sourceName: null));
        Assert.Equal($"{Position}: Unterminated flow sequence", withoutSourceName.Message);
        Assert.Null(withoutSourceName.SourceName);

        var withSourceName = Assert.Throws<SyntaxErrorException>(() => Load(entryPoint, Yaml, "service.yaml"));
        Assert.Equal($"service.yaml: {Position}: Unterminated flow sequence", withSourceName.Message);
        Assert.Equal("service.yaml", withSourceName.SourceName);
        Assert.Equal(withoutSourceName.Start, withSourceName.Start);
        Assert.Equal(withoutSourceName.End, withSourceName.End);
    }

    [Theory]
    [MemberData(nameof(DeserializeEntryPoints))]
    public void SyntaxError_AfterFirstBatch_WithSourceName_KeepsTypeAndFormatsPositionOnce(string entryPoint)
    {
        var yaml = string.Concat(Enumerable.Range(0, 200).Select(i => $"key{i}: value{i}\n")) + "a: \"\\q\"";

        var exception = Assert.Throws<SyntaxErrorException>(() => Load(entryPoint, yaml, "service.yaml"));
        Assert.Equal("service.yaml", exception.SourceName);
        Assert.Equal(200, exception.Start.Line);
        Assert.Equal($"service.yaml: ({exception.Start}) - ({exception.End}): Invalid escape sequence in a double-quoted scalar", exception.Message);
    }

    [Theory]
    [MemberData(nameof(DeserializeEntryPoints))]
    public void SemanticError_WithSourceName_KeepsTypeAndFormatsPositionOnce(string entryPoint)
    {
        var exception = Assert.Throws<SemanticErrorException>(() => Load(entryPoint, "%YAML 2.0\n---\na: 1", "service.yaml"));
        Assert.Equal("service.yaml", exception.SourceName);
        Assert.Equal($"service.yaml: ({exception.Start}) - ({exception.End}): Found incompatible YAML document.", exception.Message);
    }

    [Theory]
    [InlineData("String")]
    [InlineData("TextReader")]
    [InlineData("YamlStream")]
    public void UnpairedSurrogate_WithSourceName_ReportsSourceName(string entryPoint)
    {
        var withoutSourceName = Assert.Throws<SyntaxErrorException>(() => Load(entryPoint, "\uDCA8", sourceName: null));
        Assert.Equal("The input contains an invalid UTF-16 sequence.", withoutSourceName.Message);
        Assert.Null(withoutSourceName.SourceName);

        var withSourceName = Assert.Throws<SyntaxErrorException>(() => Load(entryPoint, "\uDCA8", "service.yaml"));
        Assert.Equal("service.yaml: The input contains an invalid UTF-16 sequence.", withSourceName.Message);
        Assert.Equal("service.yaml", withSourceName.SourceName);
        Assert.Equal(withoutSourceName.Start, withSourceName.Start);
        Assert.Equal(withoutSourceName.End, withSourceName.End);
    }

    [Fact]
    public void InvalidUtf16Stream_WithSourceName_ReportsSourceName()
    {
        using var stream = new MemoryStream([0xFF, 0xFE, (byte)'a', 0, 0x00, 0xDC]);
        var exception = Assert.Throws<SyntaxErrorException>(() => YamlSerializer.Deserialize<object>(stream, new YamlSerializerOptions { SourceName = "service.yaml" }));
        Assert.Equal("service.yaml: The input contains an invalid UTF-16 or UTF-32 sequence.", exception.Message);
        Assert.Equal("service.yaml", exception.SourceName);
    }

    private static void Load(string entryPoint, string yaml, string? sourceName)
    {
        var options = new YamlSerializerOptions { SourceName = sourceName };
        switch (entryPoint)
        {
            case "String":
                _ = YamlSerializer.Deserialize<Dictionary<string, object>>(yaml, options);
                break;

            case "Utf8":
                _ = YamlSerializer.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetBytes(yaml).AsSpan(), options);
                break;

            case "Stream":
                using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(yaml)))
                {
                    _ = YamlSerializer.Deserialize<Dictionary<string, object>>(stream, options);
                }

                break;

            case "TextReader":
                _ = YamlSerializer.Deserialize<Dictionary<string, object>>(new StringReader(yaml), options);
                break;

            case "YamlStream":
                _ = YamlStream.Load(new StringReader(yaml), options);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(entryPoint));
        }
    }
}
