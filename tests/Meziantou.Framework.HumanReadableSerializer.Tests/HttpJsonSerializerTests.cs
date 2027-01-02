using System.Text.Json.Nodes;
using Meziantou.Framework.HumanReadable.ValueFormatters;

namespace Meziantou.Framework.HumanReadable.Tests;
public sealed class HttpJsonSerializerTests : SerializerTestsBase
{
    private static readonly HumanReadableSerializerOptions IndentedAndOrderedOptions = new HumanReadableSerializerOptions()
        .AddJsonFormatter(new JsonFormatterOptions
        {
            WriteIndented = true,
            OrderProperties = true,
        });

    private static readonly HumanReadableSerializerOptions NonIndentedAndOrderedOptions = new HumanReadableSerializerOptions()
        .AddJsonFormatter(new JsonFormatterOptions
        {
            WriteIndented = false,
            OrderProperties = true,
        });

    private static readonly HumanReadableSerializerOptions IndentedAndNotOrderedOptions = new HumanReadableSerializerOptions()
        .AddJsonFormatter(new JsonFormatterOptions
        {
            WriteIndented = true,
            OrderProperties = false,
        });

    [Fact]
    public void Indented_Ordered_InvalidJson()
    {
        using var httpContent = new StringContent("dummy", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value: dummy
            """);
    }

    [Fact]
    public void OrderingThePropertiesOfALargeObjectIsLinear()
    {
        Assert.True(ThreadCpuStopwatch.IsLinear(Measure, 10_000, TimeSpan.FromMilliseconds(200), out var message), message);

        static TimeSpan Measure(int count)
        {
            var json = "{" + string.Join(',', Enumerable.Range(0, count).Select(i => string.Create(CultureInfo.InvariantCulture, $"\"k{i}\":1"))) + "}";
            var formatter = new JsonFormatter(new JsonFormatterOptions { OrderProperties = true });
            var writer = new HumanReadableTextWriter(new HumanReadableSerializerOptions());
            var stopwatch = ThreadCpuStopwatch.StartNew();
            formatter.Format(writer, json, new HumanReadableSerializerOptions());
            stopwatch.Stop();
            return stopwatch.Elapsed;
        }
    }

    [Fact]
    public void MaxDepthViolationIsNotSwallowedAsAFormattingFailure()
    {
        var options = new HumanReadableSerializerOptions { MaxDepth = 4 }
            .AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        using var httpContent = new StringContent("""{"a":{"b":{"c":{"d":1}}}}""", encoding: null, "application/json");

        Assert.Throws<HumanReadableSerializerException>(() => HumanReadableSerializer.Serialize(httpContent, options));
    }

    [Fact]
    public void UnparsableJsonStillFallsBackToTheRawValue()
    {
        var options = new HumanReadableSerializerOptions()
            .AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        using var httpContent = new StringContent("{not json", encoding: null, "application/json");

        AssertSerialization(httpContent, options, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value: {not json
            """);
    }

    [Fact]
    public void Indented_Ordered_NullValue()
    {
        using var httpContent = new StringContent("null", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value: null
            """);
    }

    [Fact]
    public void Indented_Ordered_NumberValue()
    {
        using var httpContent = new StringContent("42", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value: 42
            """);
    }

    [Fact]
    public void Indented_Ordered_SimpleObject()
    {
        using var httpContent = new StringContent("""{"foo":"bar","answer":42}""", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              {
                "answer": 42,
                "foo": "bar"
              }
            """);
    }

    [Fact]
    public void Indented_Ordered_SimpleArray()
    {
        using var httpContent = new StringContent("""[3,2,1]""", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              [
                3,
                2,
                1
              ]
            """);
    }

    [Fact]
    public void Indented_Ordered_NestedObjectsAndArray()
    {
        using var httpContent = new StringContent("""{"foo":"bar","answers":[ {"z": 1, "a": 2, "c":3 } ]}""", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              {
                "answers": [
                  {
                    "a": 2,
                    "c": 3,
                    "z": 1
                  }
                ],
                "foo": "bar"
              }
            """);
    }

    [Fact]
    public void Indented_NonOrdered_NestedObjectsAndArray()
    {
        using var httpContent = new StringContent("""{"foo":"bar","answers":[ {"z": 1, "a": 2, "c":3 } ]}""", encoding: null, "application/json");
        AssertSerialization(httpContent, IndentedAndNotOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              {
                "foo": "bar",
                "answers": [
                  {
                    "z": 1,
                    "a": 2,
                    "c": 3
                  }
                ]
              }
            """);
    }

    [Fact]
    public void NonIndented_Ordered_NestedObjectsAndArray()
    {
        using var httpContent = new StringContent("""{"foo":"bar","answers":[ {"z": 1, "a": 2, "c":3 } ]}""", encoding: null, "application/json");
        AssertSerialization(httpContent, NonIndentedAndOrderedOptions, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value: {"answers":[{"a":2,"c":3,"z":1}],"foo":"bar"}
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_MultiLinePropertyName_IsWrittenAsAMap()
    {
        var options = new HumanReadableSerializerOptions()
            .AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        // A dictionary with the same content is written as a list of keys and values
        AssertSerialization(System.Text.Json.Nodes.JsonNode.Parse("""{"a\nb":1,"c":{"d\ne":2}}"""), options, "a\nb: 1\nc:\n  d\n  e: 2");
    }

    [Fact]
    public void SerializeAsClassicObject()
    {
        var options = new HumanReadableSerializerOptions()
            .AddJsonFormatter(new JsonFormatterOptions
            {
                OrderProperties = true,
                FormatAsStandardObject = true,
            });
        options.Converters.Add(new CustomDecimalConverter());
        options.Converters.Add(new CustomStringConverter());

        using var httpContent = new StringContent("""{"foo":"bar","answers":[ {"z": 1, "a": 2, "c":3 } ]}""", encoding: null, "application/json");
        AssertSerialization(httpContent, options, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              answers:
                - a: 3
                  c: 4
                  z: 2
              foo: custom-bar
            """);
    }

    private sealed class CustomDecimalConverter : HumanReadableConverter<decimal>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, decimal value, HumanReadableSerializerOptions options)
        {
            writer.WriteValue((value + 1).ToString(CultureInfo.InvariantCulture));
        }
    }

    private sealed class CustomStringConverter : HumanReadableConverter<string>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, string? value, HumanReadableSerializerOptions options)
        {
            writer.WriteValue("custom-" + value);
        }
    }

    [Fact]
    public void TextJsonMediaType()
    {
        using var httpContent = new StringContent("""{"b":1,"a":2}""", encoding: null, "text/json");
        AssertSerialization(httpContent, IndentedAndOrderedOptions, """
            Headers:
              Content-Type: text/json; charset=utf-8
            Value:
              {
                "a": 2,
                "b": 1
              }
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_NumbersArePreserved()
    {
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        using var httpContent = new StringContent("""{"big":123456789012345678901234567890,"tiny":1e-30,"huge":1.5e300,"precise":0.12345678901234567890123456789012,"decimal":1.50,"exponent":1e2,"negative":-12.5,"zero":-0}""", encoding: null, "application/json");
        AssertSerialization(httpContent, options, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              big: 123456789012345678901234567890
              tiny: 1e-30
              huge: 1.5e300
              precise: 0.12345678901234567890123456789012
              decimal: 1.50
              exponent: 100
              negative: -12.5
              zero: 0
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_QuoteAmbiguousStrings()
    {
        var options = new HumanReadableSerializerOptions { QuoteAmbiguousStrings = true }.AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        // Only the strings are quoted, including when a number cannot be represented by a decimal
        AssertSerialization(JsonNode.Parse("""{"a":1e-30,"b":"1e-30","c":[1.5e300,1,"1"],"d":0.12345678901234567890123456789012,"e":"a"}"""), options, """
            a: 1e-30
            b: "1e-30"
            c:
              - 1.5e300
              - 1
              - "1"
            d: 0.12345678901234567890123456789012
            e: a
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_NestedValues()
    {
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });

        AssertSerialization(JsonNode.Parse("""{"a":[],"b":{},"c":null,"d":[null,[1,"x\ny"],{"e":true}],"f":false}"""), options, """
            a: []
            b: {}
            c: <null>
            d:
              - <null>
              - - 1
                - x
                  y
              - e: true
            f: false
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_MaxDepth()
    {
        var options = new HumanReadableSerializerOptions { MaxDepth = 3 }.AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        AssertSerialization(JsonNode.Parse("""{"a":{"b":{"c":1}}}"""), options, "a:\n  b:\n    c: 1");
        Assert.Throws<HumanReadableSerializerException>(() => HumanReadableSerializer.Serialize(JsonNode.Parse("""{"a":{"b":{"c":[1]}}}"""), options));
    }

    [Fact]
    public void SerializeAsClassicObject_CustomNodeConverters()
    {
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        options.Converters.Add(new CustomJsonArrayConverter());
        using var httpContent = new StringContent("""{"a":{"b":[1,2]}}""", encoding: null, "application/json");
        AssertSerialization(httpContent, options, """
            Headers:
              Content-Type: application/json; charset=utf-8
            Value:
              a:
                b: 2 items
            """);

        // The formatter of the nested nodes is the one registered for application/json
        var formatter = new JsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        var otherOptions = new HumanReadableSerializerOptions();
        otherOptions.AddFormatter("text/x-custom", formatter);
        using var customContent = new StringContent("""{"a":{"b":1}}""", encoding: null, "text/x-custom");
        AssertSerialization(customContent, otherOptions, """
            Headers:
              Content-Type: text/x-custom; charset=utf-8
            Value:
              a:
                {
                  "b": 1
                }
            """);
    }

    private sealed class CustomJsonArrayConverter : HumanReadableConverter<JsonArray>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, JsonArray? value, HumanReadableSerializerOptions options)
        {
            writer.WriteValue(value!.Count.ToString(CultureInfo.InvariantCulture) + " items");
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void SerializeAsClassicObject_ConverterThrows_RemovesThePartialOutput(int step)
    {
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        options.Converters.Add(new ThrowingDecimalConverter(step));

        AssertSerialization(JsonNode.Parse("42"), options, "42");
        AssertSerialization(JsonNode.Parse("""{"first":true,"num":3}"""), options, """
            first: true
            num: 3
            """);

        // The values that follow have the right indentation
        var value = new { Json = JsonNode.Parse("""{"a":{"b":[true,1,{"c":2,"d":"x"},3],"e":4},"f":"y"}"""), Other = "z" };
        AssertSerialization(value, options, """
            Json:
              a:
                b:
                  - true
                  - 1
                  - c: 2
                    d: x
                  - 3
                e: 4
              f: y
            Other: z
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_NodeConverterThrows_RemovesThePartialOutput()
    {
        // The nested nodes are written by the converter, so the exception reaches the formatter of the object that contains the array
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        options.Converters.Add(new ThrowingJsonArrayConverter());
        var value = new { Items = new[] { JsonNode.Parse("""{"a":1,"b":{"c":[1]}}"""), JsonNode.Parse("""{"d":1}""") }, Other = "z" };
        AssertSerialization(value, options, """
            Items:
              - a: 1
                b:
                  {
                    "c": [
                      1
                    ]
                  }
              - d: 1
            Other: z
            """);
    }

    [Fact]
    public void SerializeAsClassicObject_ConverterThrows_KeepsThePathOfTheCycles()
    {
        var options = new HumanReadableSerializerOptions { CycleHandling = HumanReadableCycleHandling.WriteMarker }.AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        options.Converters.Add(new ThrowingDecimalConverter(step: 4));
        var list = new List<object>();
        var items = new List<object> { JsonNode.Parse("[1]")!, list };
        list.Add(items);
        AssertSerialization(items, options, "- - 1\n- - <cycle: $>");

        list.Clear();
        list.Add(list);
        AssertSerialization(items, options, "- - 1\n- - <cycle: $[1]>");
    }

    private sealed class ThrowingDecimalConverter(int step) : HumanReadableConverter<decimal>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, decimal value, HumanReadableSerializerOptions options)
        {
            if (step > 0)
            {
                if (step is 1)
                {
                    writer.WriteValue("partial");
                }
                else
                {
                    writer.StartObject();
                    writer.WritePropertyName("partial");
                    if (step > 2)
                    {
                        writer.WriteValue("a\nb");
                        writer.WritePropertyName("items");
                        writer.StartArray();
                        writer.StartArrayItem();
                        if (step > 3)
                        {
                            HumanReadableSerializer.Serialize(writer, new { A = 1, B = "x" }, options);
                            writer.EndArrayItem();
                            writer.StartArrayItem("label ");
                        }
                    }
                }
            }

            throw new FormatException("Cannot write the value");
        }
    }

    private sealed class ThrowingJsonArrayConverter : HumanReadableConverter<JsonArray>
    {
        protected override void WriteValue(HumanReadableTextWriter writer, JsonArray? value, HumanReadableSerializerOptions options)
        {
            writer.StartArray();
            writer.StartArrayItem();
            writer.WriteValue("partial");
            throw new FormatException("Cannot write the value");
        }
    }

    [Fact]
    public void SerializeAsClassicObject_AllocationsDoNotDependOnDepth()
    {
        var options = new HumanReadableSerializerOptions().AddJsonFormatter(new JsonFormatterOptions { FormatAsStandardObject = true });
        var expected = GetAllocatedBytes(depth: 1);
        var actual = GetAllocatedBytes(depth: 40);

        // The indentation makes the output larger
        Assert.InRange(actual, 0, expected * 6);

        long GetAllocatedBytes(int depth)
        {
            JsonNode node = new JsonArray([.. Enumerable.Range(0, 5000).Select(i => (JsonNode)i.ToString(CultureInfo.InvariantCulture))]);
            for (var i = 0; i < depth; i++)
            {
                node = new JsonObject { ["a"] = node };
            }

            for (var i = 0; i < 3; i++)
            {
                HumanReadableSerializer.Serialize(node, options);
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            HumanReadableSerializer.Serialize(node, options);
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }
}
