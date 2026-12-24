using System.ComponentModel.DataAnnotations;

namespace Meziantou.Framework.WPF.Tests;

public sealed class EnumMarkupExtensionsTests
{
    private enum SampleEnum
    {
        [Display(Name = "First value")]
        First,

        Second,

        [Display(Description = "No name set")]
        Third,
    }

#pragma warning disable CA1069 // Enums values should not be duplicated
    private enum EnumWithDuplicateValues
    {
        Red = 0,

        [Display(Name = "Blue!")]
        Blue = 1,

        [Display(Name = "Azure!")]
        Azure = 1,

        Lime = 2,

        [Display(Name = "Green!")]
        Green = 2,

        [Display(Description = "No name set")]
        Fuchsia = 3,

        [Display(Name = "Magenta!")]
        Magenta = 3,

        Gray = 4,

        [Display(Description = "No name set")]
        Grey = 4,

        // Not declared in the order of the values
        [Display(Name = "Negative!")]
        Negative = -1,

        [Display(Name = "Crimson!")]
        Crimson = 0,
    }
#pragma warning restore CA1069

    private enum EmptyEnum
    {
    }

    [Fact]
    public void EnumValues_ReturnsEveryValue()
    {
        var extension = new EnumValuesExtension(typeof(SampleEnum));

        var values = Assert.IsType<SampleEnum[]>(extension.ProvideValue(serviceProvider: null!));

        Assert.Equal([SampleEnum.First, SampleEnum.Second, SampleEnum.Third], values);
    }

    [Fact]
    public void EnumValues_MembersWithSameValue_ReturnsValueOnce()
    {
        var extension = new EnumValuesExtension(typeof(EnumWithDuplicateValues));

        var values = Assert.IsType<EnumWithDuplicateValues[]>(extension.ProvideValue(serviceProvider: null!));

        Assert.Equal([EnumWithDuplicateValues.Red, EnumWithDuplicateValues.Blue, EnumWithDuplicateValues.Lime, EnumWithDuplicateValues.Fuchsia, EnumWithDuplicateValues.Gray, EnumWithDuplicateValues.Negative], values);
    }

    [Fact]
    public void EnumValues_EmptyEnum_ReturnsNoValue()
    {
        var extension = new EnumValuesExtension(typeof(EmptyEnum));

        Assert.Empty(Assert.IsType<EmptyEnum[]>(extension.ProvideValue(serviceProvider: null!)));
    }

    [Fact]
    public void EnumValues_WithoutType_Throws()
    {
        var extension = new EnumValuesExtension();

        Assert.Throws<InvalidOperationException>(() => extension.ProvideValue(serviceProvider: null!));
    }

    [Fact]
    public void EnumValues_WithNonEnumType_Throws()
    {
        var extension = new EnumValuesExtension(typeof(string));

        var exception = Assert.Throws<InvalidOperationException>(() => extension.ProvideValue(serviceProvider: null!));
        Assert.Contains(nameof(String), exception.Message);
    }

    [Fact]
    public void LocalizedEnumValues_UsesDisplayNameThenMemberName()
    {
        var extension = new LocalizedEnumValuesExtension(typeof(SampleEnum));

        var values = Assert.IsAssignableTo<IReadOnlyList<LocalizedEnumValue>>(extension.ProvideValue(serviceProvider: null!));

        Assert.HasCount(3, values);
        Assert.Equal("First value", values[0].Name);
        Assert.Equal(SampleEnum.First, values[0].Value);

        Assert.Equal(nameof(SampleEnum.Second), values[1].Name);

        // The DisplayAttribute has no Name, so the member name is used
        Assert.Equal(nameof(SampleEnum.Third), values[2].Name);
    }

    [Fact]
    public void LocalizedEnumValues_MembersWithSameValue_UsesFirstDisplayNameThenFirstMemberName()
    {
        var extension = new LocalizedEnumValuesExtension(typeof(EnumWithDuplicateValues));

        var values = Assert.IsAssignableTo<IReadOnlyList<LocalizedEnumValue>>(extension.ProvideValue(serviceProvider: null!));

        Assert.Equal(["Crimson!", "Blue!", "Green!", "Magenta!", "Gray", "Negative!"], values.Select(value => value.Name));
        Assert.Equal([EnumWithDuplicateValues.Red, EnumWithDuplicateValues.Blue, EnumWithDuplicateValues.Lime, EnumWithDuplicateValues.Fuchsia, EnumWithDuplicateValues.Gray, EnumWithDuplicateValues.Negative], values.Select(value => (EnumWithDuplicateValues)value.Value));
    }

    [Fact]
    public void LocalizedEnumValues_IsCached()
    {
        var first = new LocalizedEnumValuesExtension(typeof(SampleEnum)).ProvideValue(serviceProvider: null!);
        var second = new LocalizedEnumValuesExtension(typeof(SampleEnum)).ProvideValue(serviceProvider: null!);

        Assert.Same(first, second);
    }

    [Fact]
    public void LocalizedEnumValues_WithoutType_Throws()
    {
        var extension = new LocalizedEnumValuesExtension();

        Assert.Throws<InvalidOperationException>(() => extension.ProvideValue(serviceProvider: null!));
    }

    [Fact]
    public void LocalizedEnumValues_WithNonEnumType_Throws()
    {
        var extension = new LocalizedEnumValuesExtension(typeof(string));

        Assert.Throws<InvalidOperationException>(() => extension.ProvideValue(serviceProvider: null!));
    }

    [Fact]
    public void LocalizedEnumValue_ToStringReturnsName()
    {
        var value = new LocalizedEnumValue(SampleEnum.Second);

        Assert.Equal(nameof(SampleEnum.Second), value.ToString());
        Assert.Equal(nameof(SampleEnum.Second), value.Name);
    }
}
