using System.Runtime.ExceptionServices;
using Meziantou.Framework.Yaml.Nodes;
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests;
public sealed class MaxDepthTests
{
    private const int DefaultMaxDepth = 64;

    [Fact]
    public void Parser_DefaultMaxDepth_ThrowsForDeeplyNestedFlowSequence()
    {
        var yaml = CreateDeepFlowSequenceYaml(DefaultMaxDepth + 1);
        var parser = Parser.CreateParser(new StringReader(yaml));

        var exception = Assert.Throws<YamlException>(() => Drain(parser));
        Assert.Contains("maximum nesting depth", exception.Message);
    }

    [Fact]
    public void Parser_CustomMaxDepth_AllowsConfiguredDepth()
    {
        var depth = DefaultMaxDepth + 1;
        var yaml = CreateDeepFlowSequenceYaml(depth);
        var parser = Parser.CreateParser(new StringReader(yaml), depth);

        var events = Drain(parser);

        Assert.NotEmpty(events);
    }

    [Fact]
    public void YamlStream_Load_DefaultMaxDepth_ThrowsForDeeplyNestedFlowMapping()
    {
        var yaml = CreateDeepFlowMappingYaml(DefaultMaxDepth + 1);

        var exception = Assert.Throws<YamlException>(() => YamlStream.Load(new StringReader(yaml)));
        Assert.Contains("maximum nesting depth", exception.Message);
    }

    [Fact]
    public void YamlSerializer_Deserialize_DefaultMaxDepth_ThrowsForDeeplyNestedFlowSequence()
    {
        var yaml = CreateDeepFlowSequenceYaml(DefaultMaxDepth + 1);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<object>(yaml));
        Assert.Contains("maximum nesting depth", exception.Message);
    }

    [Fact]
    public void YamlSerializer_Deserialize_CustomMaxDepth_AllowsDeeperSequence()
    {
        var depth = DefaultMaxDepth + 8;
        var yaml = CreateDeepFlowSequenceYaml(depth);
        var options = new YamlSerializerOptions { MaxDepth = depth };

        var result = YamlSerializer.Deserialize<object>(yaml, options);

        Assert.NotNull(result);
    }

    [Fact]
    public void YamlSerializer_DeserializeYamlNode_UsesConfiguredMaxDepth()
    {
        var depth = DefaultMaxDepth + 8;
        var yaml = CreateDeepFlowSequenceYaml(depth);
        var options = new YamlSerializerOptions { MaxDepth = depth };

        var node = YamlSerializer.Deserialize<YamlNode>(yaml, options);

        Assert.IsType<YamlSequence>(node);
    }

    [Fact]
    public void YamlWriter_DefaultMaxDepth_ThrowsForDeeplyNestedSequence()
    {
        var writer = new YamlWriter(new StringBuilder());
        for (var i = 0; i < DefaultMaxDepth; i++)
        {
            writer.WriteStartSequence();
        }

        var exception = Assert.Throws<YamlException>(() => writer.WriteStartSequence());
        Assert.Contains("maximum nesting depth", exception.Message);
    }

    [Fact]
    public void YamlSerializer_Serialize_DefaultMaxDepth_ThrowsForDeeplyNestedObjectGraph()
    {
        var value = CreateNestedList(DefaultMaxDepth + 1);

        var exception = Assert.Throws<YamlException>(() => YamlSerializer.Serialize(value));
        Assert.Contains("maximum nesting depth", exception.Message);
    }

    [Fact]
    public void YamlSerializer_Serialize_CustomMaxDepth_AllowsDeeperObjectGraph()
    {
        var depth = DefaultMaxDepth + 8;
        var value = CreateNestedList(depth);
        var options = new YamlSerializerOptions { MaxDepth = depth };

        var yaml = YamlSerializer.Serialize(value, options);

        Assert.False(string.IsNullOrEmpty(yaml));
    }

    [Fact]
    public void YamlNode_FromObject_UsesConfiguredMaxDepth()
    {
        var depth = DefaultMaxDepth + 8;
        var value = CreateNestedList(depth);
        var options = new YamlSerializerOptions { MaxDepth = depth };

        var node = YamlNode.FromObject(value, options);

        Assert.IsType<YamlSequence>(node);
    }

    [Fact]
    public void DeeplyNestedDocument_WithLargeMaxDepth_ThrowsInsteadOfOverflowingTheStack()
    {
        // A MaxDepth far above what the stack can support used to kill the process with an
        // uncatchable StackOverflowException, because converters recurse once per nesting level.
        var yaml = CreateDeepFlowSequenceYaml(100_000);
        var options = new YamlSerializerOptions { MaxDepth = int.MaxValue };

        var exception = RunOnSmallStack(() => Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<object>(yaml, options)));

        Assert.Contains("nested too deeply", exception.Message);
        Assert.IsType<InsufficientExecutionStackException>(exception.InnerException);
    }

    [Fact]
    public void DeeplyNestedDocument_WithLargeMaxDepth_TryDeserializeReturnsFalse()
    {
        var yaml = CreateDeepFlowSequenceYaml(100_000);
        var options = new YamlSerializerOptions { MaxDepth = int.MaxValue };

        var result = RunOnSmallStack(() => YamlSerializer.TryDeserialize<object>(yaml, out _, options));

        Assert.False(result);
    }

    [Fact]
    public void ModeratelyNestedDocument_StillSucceeds()
    {
        // The stack guard must not reject documents that comfortably fit, otherwise it would be
        // a stricter limit than MaxDepth rather than a backstop for it.
        var depth = 200;
        var yaml = CreateDeepFlowSequenceYaml(depth);
        var options = new YamlSerializerOptions { MaxDepth = depth };

        var result = YamlSerializer.Deserialize<object>(yaml, options);

        Assert.NotNull(result);
    }

    // Each '[' looks for the ':' of a key only as far as a key can go: without this limit, each one
    // reads the long scalar again. The scalar makes the difference much larger than the variations of a busy machine.
    [Theory]
    [InlineData("[", "")]
    [InlineData("[a,", "")]
    [InlineData("[", "]")]
    [InlineData("[\u00E9,", "]")]
    public void Parser_NestedFlowSequences_TakeALinearTime(string start, string end)
    {
        const int Depth = 10_000;
        var yaml = string.Concat(Enumerable.Repeat(start, Depth)) + new string('a', 8_000_000) + string.Concat(Enumerable.Repeat(end, Depth));
        var parser = Parser.CreateParser(new StringReader(yaml), Depth);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        if (end.Length is 0)
        {
            Assert.ThrowsAny<YamlException>(() => Drain(parser));
        }
        else
        {
            Assert.HasCount(Depth, Drain(parser).OfType<Events.SequenceStart>());
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(20), $"The text is read in {stopwatch.Elapsed}");
    }

    // The stack of the nested collections is not copied for each batch of tokens. The same text split into less nested
    // documents is the reference: a quadratic memory is several times the one of the reference.
    [Theory]
    [InlineData("[", "")]
    [InlineData("[a,", "")]
    [InlineData("[", "]")]
    [InlineData("[\u00E9,", "]")]
    public void Parser_NestedFlowSequences_AllocateALinearMemory(string start, string end)
    {
        const int Depth = 100_000;
        const int DocumentCount = 10;
        var reference = GetAllocatedBytes(Depth / DocumentCount, DocumentCount);
        var allocatedBytes = GetAllocatedBytes(Depth, count: 1);

        Assert.True(allocatedBytes < reference * 3, $"Allocated {allocatedBytes} bytes, and {reference} bytes for the less nested documents");

        long GetAllocatedBytes(int depth, int count)
        {
            var yaml = string.Concat(Enumerable.Repeat(start, depth)) + string.Concat(Enumerable.Repeat(end, depth));
            var initialAllocatedBytes = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < count; i++)
            {
                var parser = Parser.CreateParser(new StringReader(yaml), depth);
                if (end.Length is 0)
                {
                    Assert.ThrowsAny<YamlException>(() => Drain(parser));
                }
                else
                {
                    Assert.HasCount(depth, Drain(parser).OfType<Events.SequenceStart>());
                }
            }

            return GC.GetAllocatedBytesForCurrentThread() - initialAllocatedBytes;
        }
    }

    [Fact]
    public void Parser_NestedFlowSequences_ReportTheSameErrorWhenReadAgain()
    {
        // The error is at each position of a batch of tokens, with a stack that is longer than the inline one
        for (var depth = 1; depth <= 200; depth++)
        {
            var parser = Parser.CreateParser(new StringReader(new string('[', depth) + "a}"), depth);
            var exception = Assert.ThrowsAny<YamlException>(() => Drain(parser));
            var secondException = Assert.ThrowsAny<YamlException>(() => parser.MoveNext());

            Assert.Equal(exception.Message, secondException.Message);
            Assert.Equal(exception.Start, secondException.Start);
        }
    }

    private static T RunOnSmallStack<T>(Func<T> func)
    {
        T result = default!;
        ExceptionDispatchInfo? failure = null;

        // 512 KB keeps the test fast and deterministic regardless of the runner's default stack size.
        var thread = new Thread(() =>
        {
            try
            {
                result = func();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
            }
        }, 512 * 1024);

        thread.Start();
        thread.Join();
        failure?.Throw();
        return result;
    }

    private static List<Events.ParsingEvent> Drain(IParser parser)
    {
        var events = new List<Events.ParsingEvent>();
        while (parser.MoveNext())
        {
            if (parser.Current is not null)
            {
                events.Add(parser.Current);
            }
        }

        return events;
    }

    private static string CreateDeepFlowSequenceYaml(int depth)
    {
        return new string('[', depth) + "0" + new string(']', depth);
    }

    private static string CreateDeepFlowMappingYaml(int depth)
    {
        var builder = new StringBuilder(depth * 6 + 1);
        for (var i = 0; i < depth; i++)
        {
            builder.Append("{a: ");
        }

        builder.Append('0');

        for (var i = 0; i < depth; i++)
        {
            builder.Append('}');
        }

        return builder.ToString();
    }

    private static object CreateNestedList(int depth)
    {
        object current = 0;
        for (var i = 0; i < depth; i++)
        {
            current = new List<object?> { current };
        }

        return current;
    }
}
