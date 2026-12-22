using Meziantou.Framework.Yaml.Serialization;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlIgnoreAttributeTests
{
    [Fact]
    public void ReadmeExample_Ignore()
    {
        var yaml = YamlSerializer.Serialize(new Product { Secret = "secret" });
        var product = YamlSerializer.Deserialize<Product>("Name: Table\nSecret: secret\n");

        Assert.Equal("Description: null\n", yaml);
        Assert.Equal("Table", product!.Name);
        Assert.Null(product.Secret);
    }

    #region YamlIgnoreAttribute_Usage
    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
    internal sealed class Product
    {
        public string? Name { get; set; }                 // omitted when null

        [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
        public string? Description { get; set; }          // always written

        [YamlIgnore]
        public string? Secret { get; set; }               // never serialized nor deserialized
    }
    #endregion

    [Fact]
    public void TypeLevel_AppliesConditionToAllMembers()
    {
        var yaml = YamlSerializer.Serialize(new TypeIgnoreModel { FirstValue = null, SecondValue = "b" });
        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("SecondValue: b", yaml);
    }

    [Fact]
    public void MemberLevel_OverridesTypeLevel()
    {
        var yaml = YamlSerializer.Serialize(new TypeAndMemberIgnoreModel { FirstValue = null, SecondValue = null });
        Assert.Contains("FirstValue:", yaml);
        Assert.DoesNotContain("SecondValue", yaml);
    }

    [Fact]
    public void TypeLevel_OverridesSerializerOptions()
    {
        var options = new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingDefault };
        var yaml = YamlSerializer.Serialize(new TypeNeverIgnoreModel { FirstValue = 0 }, options);
        Assert.Contains("FirstValue: 0", yaml);
    }

    [Fact]
    public void TypeLevel_Always_IgnoresAllMembers()
    {
        var yaml = YamlSerializer.Serialize(new TypeAlwaysIgnoreModel { FirstValue = 1, SecondValue = 2 });
        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("SecondValue: 2", yaml);

        var roundTrip = YamlSerializer.Deserialize<TypeAlwaysIgnoreModel>("FirstValue: 1\nSecondValue: 2\n")!;
        Assert.Equal(0, roundTrip.FirstValue);
        Assert.Equal(2, roundTrip.SecondValue);
    }

    [Fact]
    public void TypeLevel_AppliesToFields()
    {
        var options = new YamlSerializerOptions { IncludeFields = true };
        var yaml = YamlSerializer.Serialize(new TypeIgnoreFieldModel { FirstValue = null, SecondValue = "b" }, options);
        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("SecondValue: b", yaml);
    }

    [Fact]
    public void TypeLevel_AppliesToInheritedMembers()
    {
        var yaml = YamlSerializer.Serialize(new DerivedIgnoreModel { BaseValue = null, DerivedValue = null });
        Assert.Equal("{}", yaml.Trim(), ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void TypeLevel_WhenReading_IsIgnoredOnDeserialization()
    {
        var yaml = YamlSerializer.Serialize(new TypeWhenReadingIgnoreModel { FirstValue = 1 });
        Assert.Contains("FirstValue: 1", yaml);

        var roundTrip = YamlSerializer.Deserialize<TypeWhenReadingIgnoreModel>("FirstValue: 42\n")!;
        Assert.Equal(0, roundTrip.FirstValue);
    }

    [Fact]
    public void TypeLevel_DoesNotIgnoreExtensionData()
    {
        var yaml = YamlSerializer.Serialize(new TypeAlwaysIgnoreExtensionDataModel
        {
            FirstValue = 1,
            ExtensionData = new Dictionary<string, object?>(StringComparer.Ordinal) { ["extra"] = "value" },
        });

        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("extra: value", yaml);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenWritingNull_SkipsNullNullableValueTypes(bool useSourceGeneration)
    {
        var value = new NullableValueTypeIgnoreModel { FirstValue = null, SecondValue = null, ThirdValue = 3 };
        var options = new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull };

        var yaml = useSourceGeneration
            ? YamlSerializer.Serialize(value, new IgnoreConditionContext(options))
            : YamlSerializer.Serialize(value, options);

        Assert.Equal("ThirdValue: 3\n", yaml);
    }

    [Fact]
    public void SourceGenerated_TypeLevel_AppliesConditionToAllMembers()
    {
        var yaml = YamlSerializer.Serialize(new TypeIgnoreModel { FirstValue = null, SecondValue = "b" }, IgnoreConditionContext.Default);
        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("SecondValue: b", yaml);
    }

    [Fact]
    public void SourceGenerated_MemberLevel_OverridesTypeLevel()
    {
        var yaml = YamlSerializer.Serialize(new TypeAndMemberIgnoreModel { FirstValue = null, SecondValue = null }, IgnoreConditionContext.Default);
        Assert.Contains("FirstValue:", yaml);
        Assert.DoesNotContain("SecondValue", yaml);
    }

    [Fact]
    public void SourceGenerated_TypeLevel_OverridesSerializerOptions()
    {
        var context = new IgnoreConditionContext(new YamlSerializerOptions { DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingDefault });
        var yaml = YamlSerializer.Serialize(new TypeNeverIgnoreModel { FirstValue = 0 }, context.TypeNeverIgnoreModel);
        Assert.Contains("FirstValue: 0", yaml);
    }

    [Fact]
    public void SourceGenerated_TypeLevel_Always_IgnoresAllMembers()
    {
        var yaml = YamlSerializer.Serialize(new TypeAlwaysIgnoreModel { FirstValue = 1, SecondValue = 2 }, IgnoreConditionContext.Default);
        Assert.DoesNotContain("FirstValue", yaml);
        Assert.Contains("SecondValue: 2", yaml);

        var roundTrip = YamlSerializer.Deserialize("FirstValue: 1\nSecondValue: 2\n", IgnoreConditionContext.Default.TypeAlwaysIgnoreModel)!;
        Assert.Equal(0, roundTrip.FirstValue);
        Assert.Equal(2, roundTrip.SecondValue);
    }

    [Fact]
    public void SourceGenerated_TypeLevel_AppliesToInheritedMembers()
    {
        var yaml = YamlSerializer.Serialize(new DerivedIgnoreModel { BaseValue = null, DerivedValue = null }, IgnoreConditionContext.Default);
        Assert.Equal("{}", yaml.Trim(), ignoreLineEndingDifferences: true);
    }

    [Fact]
    public void SourceGenerated_TypeLevel_WhenReading_IsIgnoredOnDeserialization()
    {
        var yaml = YamlSerializer.Serialize(new TypeWhenReadingIgnoreModel { FirstValue = 1 }, IgnoreConditionContext.Default);
        Assert.Contains("FirstValue: 1", yaml);

        var roundTrip = YamlSerializer.Deserialize("FirstValue: 42\n", IgnoreConditionContext.Default.TypeWhenReadingIgnoreModel)!;
        Assert.Equal(0, roundTrip.FirstValue);
    }

    // The name of a parameter does not make the YAML set a member that is never read
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoredMember_IsNotSetThroughTheConstructor(bool useSourceGeneration)
    {
        var record = ReadIgnoredParameter<IgnoredParameterRecord>("Name: a\nIsAdmin: true\nisAdmin: true\n", useSourceGeneration)!;
        Assert.Equal("a", record.Name);
        Assert.False(record.IsAdmin);

        var defaults = ReadIgnoredParameter<IgnoredParameterDefaultModel>("Name: a\nRole: admin\nrole: admin\nLevel: 9\nCode: 9\nIsAdmin: true\nisAdmin: true\n", useSourceGeneration)!;
        Assert.False(defaults.GetIsAdmin());
        Assert.Equal("a", defaults.Name);
        Assert.Equal("user", defaults.Role);
        Assert.Equal(1, defaults.Level);
        Assert.Equal(0, defaults.GetCode());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoredMember_IsNotSetThroughTheConstructorByAMerge(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { Schema = YamlSchemaKind.Extended };
        var value = ReadIgnoredParameter<IgnoredParameterDefaultModel>("<<: {Name: a, Role: admin, Level: 9}\n", useSourceGeneration, options)!;

        Assert.Equal("a", value.Name);
        Assert.Equal("user", value.Role);
        Assert.Equal(1, value.Level);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoredMember_OfTheConstructorIsAnUnmappedKey(bool useSourceGeneration)
    {
        var options = new YamlSerializerOptions { UnmappedMemberHandling = YamlUnmappedMemberHandling.Disallow };

        Assert.Throws<YamlException>(() => ReadIgnoredParameter<IgnoredParameterRecord>("Name: a\nIsAdmin: true\n", useSourceGeneration, options));
        Assert.Equal(1, ReadIgnoredParameter<IgnoredParameterDefaultModel>("Name: a\nLevel: 9\n", useSourceGeneration, options)!.Level);
    }

    // An ignored member is hidden by a member of the derived type that is not ignored
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoredMember_HiddenByTheDerivedTypeIsSetThroughTheConstructor(bool useSourceGeneration)
    {
        Assert.Equal(3, ReadIgnoredParameter<HidingIgnoredParameterModel>("Level: 3\n", useSourceGeneration)!.Level);
    }

    private static T? ReadIgnoredParameter<T>(string yaml, bool useSourceGeneration, YamlSerializerOptions? options = null)
    {
        options ??= new YamlSerializerOptions();
        return useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, new IgnoreConditionContext(options))
            : YamlSerializer.Deserialize<T>(yaml, options);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoreReadOnlyProperties_DoesNotRejectNullInIgnoredNonNullableMembers(bool useSourceGeneration)
    {
        var value = new ReadOnlyNonNullableIgnoreModel(null!, null!);
        var options = new YamlSerializerOptions { IgnoreReadOnlyProperties = true };

        var yaml = useSourceGeneration
            ? YamlSerializer.Serialize(value, new IgnoreConditionContext(options))
            : YamlSerializer.Serialize(value, options);

        Assert.Equal("{}", yaml.Trim(), ignoreLineEndingDifferences: true);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void IgnoreReadOnlyFields_DoesNotRejectNullInIgnoredNonNullableMembers(bool useSourceGeneration)
    {
        var value = new ReadOnlyFieldNonNullableIgnoreModel(null!);
        var options = new YamlSerializerOptions { IncludeFields = true, IgnoreReadOnlyFields = true };

        var yaml = useSourceGeneration
            ? YamlSerializer.Serialize(value, new IgnoreConditionContext(options))
            : YamlSerializer.Serialize(value, options);

        Assert.Equal("{}", yaml.Trim(), ignoreLineEndingDifferences: true);
    }

    // The members of a type are written through their boxed value the first time, then by their typed converter: every
    // call writes the same YAML
    [Theory]
    [InlineData(YamlIgnoreCondition.Never, "Count: 0\nPrice: 0.0\nCreatedAt: 0001-01-01T00:00:00.0000000\nOptional: null\nName: null\nTags: null\nFlag: false\n")]
    [InlineData(YamlIgnoreCondition.WhenWritingNull, "Count: 0\nPrice: 0.0\nCreatedAt: 0001-01-01T00:00:00.0000000\nFlag: false\n")]
    [InlineData(YamlIgnoreCondition.WhenWritingDefault, "{}\n")]
    public void IgnoreConditions_WriteTheSameYamlOnEveryCall(YamlIgnoreCondition condition, string expectedDefaults)
    {
        var options = new YamlSerializerOptions { DefaultIgnoreCondition = condition };
        var defaults = new TypedWriterIgnoreModel { Price = 0.0m };
        var values = new TypedWriterIgnoreModel { Count = 1, Price = 2.5m, CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc), Optional = 0, Name = "a", Tags = ["b"], Flag = true };
        const string ExpectedValues = "Count: 1\nPrice: 2.5\nCreatedAt: 2024-01-01T00:00:00.0000000Z\nOptional: 0\nName: a\nTags:\n  - b\nFlag: true\n";

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(expectedDefaults, YamlSerializer.Serialize(defaults, options));
            Assert.Equal(ExpectedValues, YamlSerializer.Serialize(values, options));
        }
    }

    // The default value of a struct is not the value that its parameterless constructor creates
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void WhenWritingDefault_ComparesAStructWithItsDefaultValue(bool useSourceGeneration)
    {
        var context = new IgnoreConditionContext(new YamlSerializerOptions());
        string Write(DefaultStructIgnoreModel value) => useSourceGeneration ? YamlSerializer.Serialize(value, context) : YamlSerializer.Serialize(value);

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("{}\n", Write(new DefaultStructIgnoreModel()));
            Assert.Equal("Value:\n  X: 5\nOptional:\n  X: 0\n", Write(new DefaultStructIgnoreModel { Value = new(), Optional = default(ConstructedStructIgnoreModel) }));
        }
    }

    // A null value of a member that does not accept it is reported before its ignore condition, on every call
    [Fact]
    public void NonNullableMember_IsReportedOnEveryCall()
    {
        var options = new YamlSerializerOptions { RespectNullableAnnotations = true, DefaultIgnoreCondition = YamlIgnoreCondition.WhenWritingNull };

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("Name: a\n", YamlSerializer.Serialize(new NonNullableWriterModel { Name = "a" }, options));
            Assert.Throws<YamlException>(() => YamlSerializer.Serialize(new NonNullableWriterModel { Name = null! }, options));
        }
    }
}

#pragma warning disable MA0048 // File name must match type name
internal sealed class TypedWriterIgnoreModel
{
    public int Count { get; set; }

    public decimal Price { get; set; }

    public DateTime CreatedAt { get; set; }

    public int? Optional { get; set; }

    public string? Name { get; set; }

    public List<string>? Tags { get; set; }

    public bool Flag { get; set; }
}

internal sealed class NonNullableWriterModel
{
    public string Name { get; set; } = "";
}

[YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
internal sealed class TypeIgnoreModel
{
    public string? FirstValue { get; set; }
    public string? SecondValue { get; set; }
}

[YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
internal sealed class TypeAndMemberIgnoreModel
{
    [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
    public string? FirstValue { get; set; }

    public string? SecondValue { get; set; }
}

[YamlIgnore(Condition = YamlIgnoreCondition.Never)]
internal sealed class TypeNeverIgnoreModel
{
    public int FirstValue { get; set; }
}

[YamlIgnore]
internal sealed class TypeAlwaysIgnoreModel
{
    public int FirstValue { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.Never)]
    public int SecondValue { get; set; }
}

[YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
internal sealed class TypeIgnoreFieldModel
{
    public string? FirstValue;
    public string? SecondValue;
}

[YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
internal class BaseIgnoreModel
{
    public string? BaseValue { get; set; }
}

internal sealed class DerivedIgnoreModel : BaseIgnoreModel
{
    public string? DerivedValue { get; set; }
}

[YamlIgnore(Condition = YamlIgnoreCondition.WhenReading)]
internal sealed class TypeWhenReadingIgnoreModel
{
    public int FirstValue { get; set; }
}

internal sealed class NullableValueTypeIgnoreModel
{
    public int? FirstValue { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingNull)]
    public int? SecondValue { get; set; }

    public int? ThirdValue { get; set; }
}

internal struct ConstructedStructIgnoreModel
{
    public ConstructedStructIgnoreModel() => X = 5;

    public int X { get; set; }
}

internal sealed class DefaultStructIgnoreModel
{
    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
    public ConstructedStructIgnoreModel Value { get; set; }

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenWritingDefault)]
    public ConstructedStructIgnoreModel? Optional { get; set; }
}

[YamlIgnore]
internal sealed class TypeAlwaysIgnoreExtensionDataModel
{
    public int FirstValue { get; set; }

    [YamlExtensionData]
    public Dictionary<string, object?>? ExtensionData { get; set; }
}

internal sealed class ReadOnlyNonNullableIgnoreModel(string name, List<int> items)
{
    public string Name { get; } = name;

    public List<int> Items { get; } = items;
}

internal sealed record IgnoredParameterRecord(string Name, [property: YamlIgnore] bool IsAdmin);

internal sealed class IgnoredParameterDefaultModel(string name, int code, string role = "user", int level = 1, bool isAdmin = false)
{
    public string Name { get; } = name;

    [YamlIgnore]
    public string Role { get; } = role;

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenReading)]
    public int Level { get; } = level;

    [YamlIgnore]
    private int Code { get; } = code;

    [YamlIgnore(Condition = YamlIgnoreCondition.WhenReading)]
    private bool IsAdmin { get; } = isAdmin;

    public int GetCode() => Code;

    public bool GetIsAdmin() => IsAdmin;
}

internal class HiddenIgnoredParameterModel
{
    [YamlIgnore]
    public int Level { get; set; }
}

internal sealed class HidingIgnoredParameterModel(int level) : HiddenIgnoredParameterModel
{
    public new int Level { get; } = level;
}

internal sealed class ReadOnlyFieldNonNullableIgnoreModel(string name)
{
    public readonly string Name = name;
}

[YamlSerializable(typeof(TypeIgnoreModel))]
[YamlSerializable(typeof(TypeAndMemberIgnoreModel))]
[YamlSerializable(typeof(TypeNeverIgnoreModel))]
[YamlSerializable(typeof(TypeAlwaysIgnoreModel))]
[YamlSerializable(typeof(DerivedIgnoreModel))]
[YamlSerializable(typeof(TypeWhenReadingIgnoreModel))]
[YamlSerializable(typeof(NullableValueTypeIgnoreModel))]
[YamlSerializable(typeof(ReadOnlyNonNullableIgnoreModel))]
[YamlSerializable(typeof(IgnoredParameterRecord))]
[YamlSerializable(typeof(IgnoredParameterDefaultModel))]
[YamlSerializable(typeof(HidingIgnoredParameterModel))]
[YamlSerializable(typeof(DefaultStructIgnoreModel))]
[YamlSerializable(typeof(ReadOnlyFieldNonNullableIgnoreModel))]
internal sealed partial class IgnoreConditionContext : YamlSerializerContext
{
    public IgnoreConditionContext()
    {
    }

    public IgnoreConditionContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
