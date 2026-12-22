using Meziantou.Framework.Yaml.Serialization;
using Meziantou.Xunit;

namespace Meziantou.Framework.Yaml.Tests.Serialization;
public sealed class YamlEnumMemberNameTests
{
    private enum CollidingCustomNames
    {
        [YamlEnumMemberName("foo")]
        First = 1,

        [YamlEnumMemberName("FOO")]
        Second = 2,
    }

    private enum CollidingDefaultName
    {
        [YamlEnumMemberName("second")]
        First = 1,
        Second = 2,
    }

    private enum SwappedNames
    {
        [YamlEnumMemberName("Second")]
        First = 1,

        [YamlEnumMemberName("First")]
        Second = 2,

        [YamlEnumMemberName("first")]
        Alias = Second,
    }

#pragma warning disable CA1708 // Identifiers should differ by more than case
    internal enum CaseOnlyNames
    {
        value = 1,
        Value = 2,
    }
#pragma warning restore CA1708

    [Theory]
    [InlineData(typeof(CollidingCustomNames), "foo")]
    [InlineData(typeof(CollidingDefaultName), "Second")]
    public void CollidingNames_AreRejected(Type type, string yaml)
    {
        var value = Enum.ToObject(type, 1);
        Assert.Throws<InvalidOperationException>(() => YamlSerializer.Serialize(value, type));
        Assert.IsType<InvalidOperationException>(Assert.Throws<YamlException>(() => YamlSerializer.Deserialize(yaml, type)).InnerException);
        Assert.Throws<InvalidOperationException>(() => YamlSerializer.Serialize(new Dictionary<object, int> { [value] = 1 }));
    }

    [Fact]
    public void NamesOfAnotherMemberWithACustomName_RoundTrip()
    {
        foreach (var value in Enum.GetValues<SwappedNames>())
        {
            Assert.Equal(value, YamlSerializer.Deserialize<SwappedNames>(YamlSerializer.Serialize(value)));
        }
    }

    [Fact]
    public void NamesThatDifferByTheirCase_RoundTrip()
    {
        foreach (var value in Enum.GetValues<CaseOnlyNames>())
        {
            Assert.Equal(value, YamlSerializer.Deserialize<CaseOnlyNames>(YamlSerializer.Serialize(value)));

            var context = new EnumMemberNameContext();
            Assert.Equal(value, YamlSerializer.Deserialize<CaseOnlyNames>(YamlSerializer.Serialize(value, context), context));
            Assert.Equal([value], YamlSerializer.Deserialize<List<CaseOnlyNames>>(YamlSerializer.Serialize(new List<CaseOnlyNames> { value }, context), context)!);
        }
    }

    [Fact]
    public void ReadmeExample_EnumMemberName()
    {
        Assert.Equal("very-high\n", YamlSerializer.Serialize(Level.VeryHigh));
        Assert.Equal(Level.VeryHigh, YamlSerializer.Deserialize<Level>("very-high"));
    }

    #region YamlEnumMemberNameAttribute_Usage
    internal enum Level
    {
        Low,

        [YamlEnumMemberName("very-high")]
        VeryHigh,                                         // very-high
    }
    #endregion

    [Fact]
    public void Serialize_UsesCustomEnumName()
    {
        var yaml = YamlSerializer.Serialize(new ColorModel { Color = Color.Green });
        Assert.Contains("Color: forest-green", yaml);
    }

    [Fact]
    public void Serialize_UnmappedMember_UsesDefaultName()
    {
        var yaml = YamlSerializer.Serialize(new ColorModel { Color = Color.Red });
        Assert.Contains("Color: Red", yaml);
    }

    [Fact]
    public void Deserialize_ReadsCustomEnumName()
    {
        var value = YamlSerializer.Deserialize<ColorModel>("Color: forest-green\n")!;
        Assert.Equal(Color.Green, value.Color);
    }

    [Fact]
    public void Deserialize_StillReadsDefaultName()
    {
        var value = YamlSerializer.Deserialize<ColorModel>("Color: Blue\n")!;
        Assert.Equal(Color.Blue, value.Color);
    }

    [Fact]
    public void SourceGenerated_RoundTripsCustomEnumName()
    {
        var yaml = YamlSerializer.Serialize(new ColorModel { Color = Color.Green }, EnumMemberNameContext.Default);
        Assert.Contains("Color: forest-green", yaml);

        var roundTrip = YamlSerializer.Deserialize("Color: forest-green\n", EnumMemberNameContext.Default.ColorModel)!;
        Assert.Equal(Color.Green, roundTrip.Color);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomEnumName_AppliesToCollectionsNullablesAndKeys(bool useSourceGeneration)
    {
        var model = new ColorCollectionsModel
        {
            List = [Color.Green, Color.Red],
            Array = [Color.Green],
            Values = new Dictionary<string, Color>(StringComparer.Ordinal) { ["a"] = Color.Green },
            Keys = new Dictionary<Color, int> { [Color.Green] = 1 },
            Nullable = Color.Green,
            NullableList = [Color.Green, null],
        };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<ColorCollectionsModel>(yaml, useSourceGeneration)!;

        Assert.Equal("""
            List:
              - forest-green
              - Red
            Array:
              - forest-green
            Values:
              a: forest-green
            Keys:
              forest-green: 1
            Nullable: forest-green
            NullableList:
              - forest-green
              - null

            """, yaml, ignoreLineEndingDifferences: true);
        Assert.Equal(model.List, roundTrip.List!);
        Assert.Equal(model.Array, roundTrip.Array!);
        Assert.Equal(model.Values, roundTrip.Values!);
        Assert.Equal(model.Keys, roundTrip.Keys!);
        Assert.Equal(Color.Green, roundTrip.Nullable);
        Assert.Equal(model.NullableList, roundTrip.NullableList!);
        Assert.Equal("forest-green\n", Serialize<Color?>(Color.Green, useSourceGeneration), ignoreLineEndingDifferences: true);
        Assert.Equal(Color.Green, Deserialize<Color?>("forest-green\n", useSourceGeneration));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CustomEnumName_IsReadIgnoringCase(bool useSourceGeneration)
    {
        Assert.Equal(Color.Green, Deserialize<Color>("FOREST-GREEN\n", useSourceGeneration));
        Assert.Equal(Color.Green, Deserialize<ColorModel>("Color: Forest-Green\n", useSourceGeneration)!.Color);
        Assert.Equal([Color.Green], Deserialize<List<Color>>("- FOREST-GREEN\n", useSourceGeneration)!);
    }

    #region YamlEnumMemberNameAttribute_Flags
    [Flags]
    internal enum Permissions
    {
        None = 0,

        [YamlEnumMemberName("can-read")]
        Read = 1,

        [YamlEnumMemberName("can-write")]
        Write = 2,

        Delete = 4,
    }
    #endregion

    [Flags]
    internal enum AmbiguousPermissions : sbyte
    {
        [YamlEnumMemberName("read, all")]
        Read = 1,

        [YamlEnumMemberName("write")]
        Write = 2,

        High = sbyte.MinValue,
    }

    internal sealed class PermissionsModel
    {
        public Permissions Value { get; set; }

        public Permissions? Nullable { get; set; }

        public List<Permissions>? List { get; set; }

        public Dictionary<Permissions, int>? Keys { get; set; }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombinedFlags_UseTheCustomNames(bool useSourceGeneration)
    {
        const Permissions Combined = Permissions.Read | Permissions.Write | Permissions.Delete;
        var model = new PermissionsModel { Value = Combined, Nullable = Combined, List = [Combined], Keys = new() { [Combined] = 1 } };

        var yaml = Serialize(model, useSourceGeneration);
        var roundTrip = Deserialize<PermissionsModel>(yaml, useSourceGeneration)!;

        Assert.Equal("Value: can-read, can-write, Delete\nNullable: can-read, can-write, Delete\nList:\n  - can-read, can-write, Delete\nKeys:\n  can-read, can-write, Delete: 1\n", yaml);
        Assert.Equal(Combined, roundTrip.Value);
        Assert.Equal(Combined, roundTrip.Nullable);
        Assert.Equal([Combined], roundTrip.List!);
        Assert.Equal(1, roundTrip.Keys![Combined]);
        Assert.Equal("can-read, can-write\n", Serialize(Permissions.Read | Permissions.Write, useSourceGeneration));
    }

    [Theory]
    [InlineData("can-read, can-write", 3)]
    [InlineData("CAN-WRITE,can-read", 3)]
    [InlineData("Read, can-write , delete", 7)]
    [InlineData("Read, Write", 3)]
    [InlineData("3", 3)]
    [InlineData("can-read", 1)]
    [InlineData("can-read, unknown", null)]
    [InlineData("can-read,", null)]
    [InlineData("can-read, 2", null)]
    public void CombinedFlags_AreReadFromTheirNames(string text, int? expected)
    {
        foreach (var useSourceGeneration in new[] { false, true })
        {
            if (expected is null)
            {
                Assert.Throws<YamlException>(() => Deserialize<Permissions>(text, useSourceGeneration));
                Assert.Throws<YamlException>(() => Deserialize<PermissionsModel>("Value: " + text, useSourceGeneration));
            }
            else
            {
                Assert.Equal((Permissions)expected.Value, Deserialize<Permissions>(text, useSourceGeneration));
                Assert.Equal((Permissions)expected.Value, Deserialize<PermissionsModel>("Value: " + text, useSourceGeneration)!.Value);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CombinedFlags_WhoseNamesContainAComma_RoundTrip(bool useSourceGeneration)
    {
        for (var i = sbyte.MinValue; i <= -125; i++)
        {
            var value = (AmbiguousPermissions)i;
            Assert.Equal(value, Deserialize<AmbiguousPermissions>(Serialize(value, useSourceGeneration), useSourceGeneration));
        }

        Assert.Equal("3\n", Serialize(AmbiguousPermissions.Read | AmbiguousPermissions.Write, useSourceGeneration));
        Assert.Equal(AmbiguousPermissions.Read, Deserialize<AmbiguousPermissions>("read, all", useSourceGeneration));
        Assert.Equal(AmbiguousPermissions.Write | AmbiguousPermissions.High, Deserialize<AmbiguousPermissions>("write, High", useSourceGeneration));
    }

    [Theory, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    [InlineData(false)]
    [InlineData(true)]
    public void UndefinedNegativeEnumValue_IsWrittenWithInvariantCulture(bool useSourceGeneration)
    {
        var currentCulture = CultureInfo.CurrentCulture;
        try
        {
            // The negative sign of ar-SA starts with a directional mark.
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("ar-SA");
            var model = new ColorCollectionsModel { List = [(Color)(-1)], Keys = new Dictionary<Color, int> { [(Color)(-2)] = 1 } };

            var yaml = Serialize(model, useSourceGeneration);

            Assert.Contains("List:\n  - -1\n", yaml);
            Assert.Contains("Keys:\n  -2: 1\n", yaml);
            Assert.Equal("-1\n", Serialize((Color)(-1), useSourceGeneration), ignoreLineEndingDifferences: true);
        }
        finally
        {
            CultureInfo.CurrentCulture = currentCulture;
        }
    }

    private static string Serialize<T>(T value, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Serialize(value, EnumMemberNameContext.Default)
            : YamlSerializer.Serialize(value);

    private static T? Deserialize<T>(string yaml, bool useSourceGeneration)
        => useSourceGeneration
            ? YamlSerializer.Deserialize<T>(yaml, EnumMemberNameContext.Default)
            : YamlSerializer.Deserialize<T>(yaml);
}

#pragma warning disable MA0048 // File name must match type name
internal enum Color
{
    Red,
    [YamlEnumMemberName("forest-green")]
    Green,
    Blue,
}

internal sealed class ColorModel
{
    public Color Color { get; set; }
}

internal sealed class ColorCollectionsModel
{
    public List<Color>? List { get; set; }

    public Color[]? Array { get; set; }

    public Dictionary<string, Color>? Values { get; set; }

    public Dictionary<Color, int>? Keys { get; set; }

    public Color? Nullable { get; set; }

    public List<Color?>? NullableList { get; set; }
}

[YamlSerializable(typeof(ColorModel))]
[YamlSerializable(typeof(YamlEnumMemberNameTests.CaseOnlyNames))]
[YamlSerializable(typeof(List<YamlEnumMemberNameTests.CaseOnlyNames>))]
[YamlSerializable(typeof(ColorCollectionsModel))]
[YamlSerializable(typeof(Color))]
[YamlSerializable(typeof(Color?))]
[YamlSerializable(typeof(List<Color>))]
[YamlSerializable(typeof(YamlEnumMemberNameTests.Permissions))]
[YamlSerializable(typeof(YamlEnumMemberNameTests.PermissionsModel))]
[YamlSerializable(typeof(YamlEnumMemberNameTests.AmbiguousPermissions))]
internal sealed partial class EnumMemberNameContext : YamlSerializerContext
{
    public EnumMemberNameContext()
    {
    }

    public EnumMemberNameContext(YamlSerializerOptions options)
        : base(options)
    {
    }
}
