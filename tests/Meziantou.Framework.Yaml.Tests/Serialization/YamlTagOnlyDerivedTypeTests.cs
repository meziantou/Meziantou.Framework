#pragma warning disable MA0048 // File name must match type name
using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public class YamlTagOnlyDerivedTypeTests
{
    [Fact]
    public void ReadmeExample_TagDiscriminator()
    {
        var yaml = YamlSerializer.Serialize<Animal>(new Dog { Name = "Rex" });

        Assert.Equal("!dog\nName: Rex\n", yaml);
        Assert.Equal("Rex", Assert.IsType<Dog>(YamlSerializer.Deserialize<Animal>(yaml)).Name);
    }

    #region YamlTypeDiscriminatorStyle_Tag
    [YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag)]
    [YamlDerivedType(typeof(Dog), Tag = "!dog")]
    internal abstract class Animal
    {
        public string Name { get; set; } = "";
    }

    internal sealed class Dog : Animal;
    #endregion

    [Fact]
    public void ReadmeExample_InferClosedTypePolymorphism()
    {
        #region YamlPolymorphismOptions_InferClosedTypePolymorphism
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions { InferClosedTypePolymorphism = true },
        };

        Shape shape = new Circle { Name = "circle", Radius = 3 };
        var yaml = YamlSerializer.Serialize(shape, options);
        Assert.Equal("$type: Circle\nName: circle\nRadius: 3.0\n", yaml);
        #endregion

        Assert.Equal(3, Assert.IsType<Circle>(YamlSerializer.Deserialize<Shape>(yaml, options)).Radius);
    }

    #region YamlPolymorphism_ClosedHierarchy
    public closed class Shape
    {
        public string Name { get; set; } = "";
    }

    public sealed class Circle : Shape { public double Radius { get; set; } }
    public sealed class Square : Shape { public double Side { get; set; } }
    #endregion

    // ---- Model types: tag-only entries (no discriminator) via attributes ----

    [YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag)]
    [YamlDerivedType(typeof(AttrCheckin), Tag = "!checkin")]
    [YamlDerivedType(typeof(AttrDns), Tag = "!dns")]
    [YamlDerivedType(typeof(AttrHttp), Tag = "!http")]
    private class AttrMonitor
    {
        public string Interval { get; set; } = string.Empty;
    }

    private sealed class AttrCheckin : AttrMonitor
    {
        public string Endpoint { get; set; } = string.Empty;
    }

    private sealed class AttrDns : AttrMonitor
    {
        public string Host { get; set; } = string.Empty;
    }

    private sealed class AttrHttp : AttrMonitor
    {
        public string Url { get; set; } = string.Empty;
    }

    // ---- Model types: runtime tag-only entries ----

    private class RuntimeMonitor
    {
        public string Interval { get; set; } = string.Empty;
    }

    private sealed class RuntimeCheckin : RuntimeMonitor
    {
        public string Endpoint { get; set; } = string.Empty;
    }

    private sealed class RuntimeDns : RuntimeMonitor
    {
        public string Host { get; set; } = string.Empty;
    }

    private sealed class RuntimeHttp : RuntimeMonitor
    {
        public string Url { get; set; } = string.Empty;
    }

    // ---- Attribute-based: tag-only entries should NOT set default ----

    [Fact]
    public void TagOnlyAttribute_NoTagDeserializesAsBaseType()
    {
        // All derived types have tags but no discriminators.
        // An untagged mapping should deserialize as the base type, not the first entry.
        var yaml = "Interval: 00:00:10\n";
        var value = YamlSerializer.Deserialize<AttrMonitor>(yaml);

        Assert.NotNull(value);
        Assert.IsType<AttrMonitor>(value);
        Assert.IsNotAssignableTo<AttrCheckin>(value, message: "Should not be AttrCheckin — tag-only entries must not become default");
        Assert.IsNotAssignableTo<AttrDns>(value);
        Assert.IsNotAssignableTo<AttrHttp>(value);
        Assert.Equal("00:00:10", value.Interval);
    }

    [Fact]
    public void TagOnlyAttribute_TaggedDeserializesAsDerivedType()
    {
        var yaml = "!dns\nHost: google.com\nInterval: 00:01:00\n";
        var value = YamlSerializer.Deserialize<AttrMonitor>(yaml);

        Assert.NotNull(value);
        Assert.IsType<AttrDns>(value);
        Assert.Equal("google.com", ((AttrDns)value).Host);
    }

    [Fact]
    public void TagOnlyAttribute_AllTagsWork()
    {
        var checkinYaml = "!checkin\nEndpoint: /health\nInterval: 00:00:30\n";
        var dnsYaml = "!dns\nHost: dns.google\nInterval: 00:01:00\n";
        var httpYaml = "!http\nUrl: https://example.com\nInterval: 00:05:00\n";

        var checkin = YamlSerializer.Deserialize<AttrMonitor>(checkinYaml);
        var dns = YamlSerializer.Deserialize<AttrMonitor>(dnsYaml);
        var http = YamlSerializer.Deserialize<AttrMonitor>(httpYaml);

        var attrCheckin = Assert.IsType<AttrCheckin>(checkin);
        var attrDns = Assert.IsType<AttrDns>(dns);
        var attrHttp = Assert.IsType<AttrHttp>(http);
        Assert.Equal("/health", attrCheckin.Endpoint);
        Assert.Equal("dns.google", attrDns.Host);
        Assert.Equal("https://example.com", attrHttp.Url);
    }

    [Fact]
    public void TagOnlyAttribute_DictionaryWithMixedTagsAndUntagged()
    {
        var yaml = """
            google: !http
              Url: https://google.com
              Interval: 00:05:00
            router: !dns
              Host: 192.168.1.1
              Interval: 00:01:00
            base:
              Interval: 00:00:10
            """;

        var dict = YamlSerializer.Deserialize<Dictionary<string, AttrMonitor>>(yaml);

        Assert.NotNull(dict);
        Assert.HasCount(3, dict);
        Assert.IsType<AttrHttp>(dict["google"]);
        Assert.IsType<AttrDns>(dict["router"]);
        Assert.IsType<AttrMonitor>(dict["base"]);
        Assert.IsNotAssignableTo<AttrCheckin>(dict["base"], message: "Untagged entries must not resolve to first tag-only entry");
    }

    // ---- Runtime: tag-only entries should NOT set default ----

    [Fact]
    public void TagOnlyRuntime_NoTagDeserializesAsBaseType()
    {
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions
            {
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                DerivedTypeMappings =
                {
                    [typeof(RuntimeMonitor)] = new List<YamlDerivedType>
                    {
                        new YamlDerivedType(typeof(RuntimeCheckin)) { Tag = "!checkin" },
                        new YamlDerivedType(typeof(RuntimeDns)) { Tag = "!dns" },
                        new YamlDerivedType(typeof(RuntimeHttp)) { Tag = "!http" },
                    },
                },
            },
        };

        var yaml = "Interval: 00:00:10\n";
        var value = YamlSerializer.Deserialize<RuntimeMonitor>(yaml, options);

        Assert.NotNull(value);
        Assert.IsType<RuntimeMonitor>(value);
        Assert.IsNotAssignableTo<RuntimeCheckin>(value, message: "Should not be RuntimeCheckin — tag-only entries must not become default");
        Assert.IsNotAssignableTo<RuntimeDns>(value);
        Assert.IsNotAssignableTo<RuntimeHttp>(value);
        Assert.Equal("00:00:10", value.Interval);
    }

    [Fact]
    public void TagOnlyRuntime_TaggedDeserializesAsDerivedType()
    {
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions
            {
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                DerivedTypeMappings =
                {
                    [typeof(RuntimeMonitor)] = new List<YamlDerivedType>
                    {
                        new YamlDerivedType(typeof(RuntimeCheckin)) { Tag = "!checkin" },
                        new YamlDerivedType(typeof(RuntimeHttp)) { Tag = "!http" },
                    },
                },
            },
        };

        var yaml = "!http\nUrl: https://example.com\nInterval: 00:05:00\n";
        var value = YamlSerializer.Deserialize<RuntimeMonitor>(yaml, options);

        Assert.NotNull(value);
        Assert.IsType<RuntimeHttp>(value);
        Assert.Equal("https://example.com", ((RuntimeHttp)value).Url);
    }

    [Fact]
    public void TagOnlyRuntime_DictionaryWithMixedTagsAndUntagged()
    {
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions
            {
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                DerivedTypeMappings =
                {
                    [typeof(RuntimeMonitor)] = new List<YamlDerivedType>
                    {
                        new YamlDerivedType(typeof(RuntimeCheckin)) { Tag = "!checkin" },
                        new YamlDerivedType(typeof(RuntimeDns)) { Tag = "!dns" },
                    },
                },
            },
        };

        var yaml = """
            health: !checkin
              Endpoint: /ping
              Interval: 00:00:30
            plain:
              Interval: 00:00:10
            """;

        var dict = YamlSerializer.Deserialize<Dictionary<string, RuntimeMonitor>>(yaml, options);

        Assert.NotNull(dict);
        Assert.HasCount(2, dict);
        Assert.IsType<RuntimeCheckin>(dict["health"]);
        Assert.IsType<RuntimeMonitor>(dict["plain"]);
        Assert.IsNotAssignableTo<RuntimeCheckin>(dict["plain"]);
    }

    // ---- Explicit default still works when a separate no-tag no-discriminator entry exists ----

    [Fact]
    public void ExplicitDefaultDerivedTypeWithTagOnlyEntries()
    {
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions
            {
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                DerivedTypeMappings =
                {
                    [typeof(RuntimeMonitor)] = new List<YamlDerivedType>
                    {
                        new YamlDerivedType(typeof(RuntimeCheckin)) { Tag = "!checkin" },
                        new YamlDerivedType(typeof(RuntimeDns)) { Tag = "!dns" },
                        new YamlDerivedType(typeof(RuntimeHttp)),  // no tag, no discriminator → explicit default
                    },
                },
            },
        };

        // Untagged entries should resolve to RuntimeHttp (the explicit default)
        var yaml = "Url: https://fallback.com\nInterval: 00:01:00\n";
        var value = YamlSerializer.Deserialize<RuntimeMonitor>(yaml, options);

        Assert.NotNull(value);
        Assert.IsType<RuntimeHttp>(value);
        Assert.Equal("https://fallback.com", ((RuntimeHttp)value).Url);
    }

    // ---- Serialization roundtrip for tag-only entries ----

    [Fact]
    public void TagOnlyAttribute_RoundtripSerialization()
    {
        AttrMonitor monitor = new AttrDns { Host = "google.com", Interval = "00:01:00" };
        var yaml = YamlSerializer.Serialize(monitor, typeof(AttrMonitor));

        Assert.Contains("!dns", yaml);
        Assert.Contains("Host: google.com", yaml);

        var deserialized = YamlSerializer.Deserialize<AttrMonitor>(yaml);
        var attrDns = Assert.IsType<AttrDns>(deserialized);
        Assert.Equal("google.com", attrDns.Host);
    }

    [Fact]
    public void TagOnlyRuntime_RoundtripSerialization()
    {
        var options = new YamlSerializerOptions
        {
            PolymorphismOptions = new YamlPolymorphismOptions
            {
                DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag,
                DerivedTypeMappings =
                {
                    [typeof(RuntimeMonitor)] = new List<YamlDerivedType>
                    {
                        new YamlDerivedType(typeof(RuntimeCheckin)) { Tag = "!checkin" },
                        new YamlDerivedType(typeof(RuntimeDns)) { Tag = "!dns" },
                    },
                },
            },
        };

        RuntimeMonitor monitor = new RuntimeDns { Host = "dns.google", Interval = "00:01:00" };
        var yaml = YamlSerializer.Serialize(monitor, typeof(RuntimeMonitor), options);

        Assert.Contains("!dns", yaml);
        Assert.Contains("Host: dns.google", yaml);

        var deserialized = YamlSerializer.Deserialize<RuntimeMonitor>(yaml, options);
        var runtimeDns = Assert.IsType<RuntimeDns>(deserialized);
        Assert.Equal("dns.google", runtimeDns.Host);
    }

    private static YamlSerializerOptions GetEmptyTagOptions(bool useSourceGeneration, YamlSerializerOptions? options = null)
        => useSourceGeneration ? new EmptyTagYamlContext(options ?? new()).Options : options ?? new();

    [Fact]
    public void EmptyTaggedNode_Example()
    {
        #region YamlTypeDiscriminatorStyle_EmptyTag
        var animals = YamlSerializer.Deserialize<Animal[]>("- !dog\n- !dog {}\n");

        Assert.IsType<Dog>(animals![0]);
        Assert.IsType<Dog>(animals[1]);
        #endregion
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void EmptyTaggedNode_IsReadAsAnEmptyMapping(bool useSourceGeneration, bool useSchema)
    {
        var options = GetEmptyTagOptions(useSourceGeneration, new YamlSerializerOptions { UseSchema = useSchema });

        Assert.IsType<EmptyTagHello>(YamlSerializer.Deserialize<IEmptyTagAction>("!hello", options));

        var model = YamlSerializer.Deserialize<EmptyTagModel>("""
            Action: !hello
            Actions:
              - !damage
                Value: 3
              - !hello
              - !damage
            Named: {a: !hello , b: !hello }
            Base: !derived
            Populated: !derived
            Last: end
            """, options)!;
        Assert.IsType<EmptyTagHello>(model.Action);
        Assert.Equal([typeof(EmptyTagDamage), typeof(EmptyTagHello), typeof(EmptyTagDamage)], model.Actions!.Select(action => action!.GetType()));
        Assert.Equal([typeof(EmptyTagHello), typeof(EmptyTagHello)], model.Named!.Values.Select(action => action!.GetType()));
        Assert.Equal(5, Assert.IsType<EmptyTagDerived>(model.Base).Number);
        Assert.IsType<EmptyTagDerived>(model.Populated);
        Assert.Equal("end", model.Last);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyTaggedNode_OfAConstructorParameter_IsReadAsAnEmptyMapping(bool useSourceGeneration)
    {
        var result = YamlSerializer.Deserialize<EmptyTagRecord>("Action: !hello\nName: a", GetEmptyTagOptions(useSourceGeneration));
        Assert.IsType<EmptyTagHello>(result!.Action);
        Assert.Equal("a", result.Name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TaggedNull_AndUnknownEmptyTag_AreNull(bool useSourceGeneration)
    {
        var options = GetEmptyTagOptions(useSourceGeneration);
        Assert.Equal([null, null, null], YamlSerializer.Deserialize<List<IEmptyTagAction?>>("- !hello null\n- !hello ~\n- !unknown\n", options)!);
        Assert.Null(YamlSerializer.Deserialize<EmptyTagModel>("Action: !hello null", options)!.Action);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyTaggedNode_WithoutARequiredMember_Throws(bool useSourceGeneration)
        => Assert.Throws<YamlException>(() => YamlSerializer.Deserialize<IEmptyTagAction>("!required", GetEmptyTagOptions(useSourceGeneration)));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EmptyTaggedNode_WithAnAnchor_KeepsTheInstance(bool useSourceGeneration)
    {
        var options = GetEmptyTagOptions(useSourceGeneration, new YamlSerializerOptions { ReferenceHandling = YamlReferenceHandling.Preserve });
        var actions = YamlSerializer.Deserialize<List<IEmptyTagAction?>>("- &a !hello\n- *a\n", options)!;
        Assert.IsType<EmptyTagHello>(actions[0]);
        Assert.Same(actions[0], actions[1]);

        // The alias is not the next node, the anchor is declared again, and the anchor of a merged mapping
        actions = YamlSerializer.Deserialize<List<IEmptyTagAction?>>("- &a !hello\n- !damage\n- *a\n- &a !damage\n- *a\n- !damage {<<: *a, Value: 2}\n", options)!;
        Assert.Same(actions[0], actions[2]);
        Assert.Same(actions[3], actions[4]);
        Assert.IsType<EmptyTagDamage>(actions[3]);
        Assert.Equal(2, Assert.IsType<EmptyTagDamage>(actions[5]).Value);
    }

    [Fact]
    public void EmptyTaggedNode_WithTheStyleOfTheOptions_IsReadOnlyWhenTagsAreAccepted()
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            var tag = GetEmptyTagOptions(useSourceGeneration, new YamlSerializerOptions { PolymorphismOptions = new() { DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag } });
            var property = GetEmptyTagOptions(useSourceGeneration, new YamlSerializerOptions { PolymorphismOptions = new() { DiscriminatorStyle = YamlTypeDiscriminatorStyle.Property } });
            Assert.IsType<EmptyTagOptionStyleDerived>(YamlSerializer.Deserialize<EmptyTagOptionStyle>("!derived", tag));
            Assert.Null(YamlSerializer.Deserialize<EmptyTagOptionStyle>("!derived", property));
        }
    }
}

[YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Tag)]
[YamlDerivedType(typeof(EmptyTagHello), Tag = "!hello")]
[YamlDerivedType(typeof(EmptyTagDamage), Tag = "!damage")]
[YamlDerivedType(typeof(EmptyTagRequired), Tag = "!required")]
internal interface IEmptyTagAction;

internal sealed class EmptyTagHello : IEmptyTagAction;

internal sealed class EmptyTagDamage : IEmptyTagAction
{
    public int Value { get; set; }
}

internal sealed class EmptyTagRequired : IEmptyTagAction
{
    public required int Value { get; set; }
}

[YamlPolymorphic(DiscriminatorStyle = YamlTypeDiscriminatorStyle.Both)]
[YamlDerivedType(typeof(EmptyTagDerived), "derived", Tag = "!derived")]
internal class EmptyTagBase
{
    public int Number { get; set; } = 5;
}

internal sealed class EmptyTagDerived : EmptyTagBase;

[YamlPolymorphic]
[YamlDerivedType(typeof(EmptyTagOptionStyleDerived), "derived", Tag = "!derived")]
internal class EmptyTagOptionStyle;

internal sealed class EmptyTagOptionStyleDerived : EmptyTagOptionStyle;

internal sealed record EmptyTagRecord(IEmptyTagAction Action, string Name);

internal sealed class EmptyTagModel
{
    public IEmptyTagAction? Action { get; set; }

    public List<IEmptyTagAction?>? Actions { get; set; }

    public Dictionary<string, IEmptyTagAction?>? Named { get; set; }

    public EmptyTagBase Base { get; set; } = new();

    [YamlObjectCreationHandling(YamlObjectCreationHandling.Populate)]
    public EmptyTagBase Populated { get; set; } = new();

    public string? Last { get; set; }
}

[YamlSerializable(typeof(EmptyTagModel))]
[YamlSerializable(typeof(EmptyTagRecord))]
[YamlSerializable(typeof(EmptyTagOptionStyle))]
internal sealed partial class EmptyTagYamlContext : YamlSerializerContext
{
    public EmptyTagYamlContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
