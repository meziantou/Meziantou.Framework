using System.Linq.Expressions;
using Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated;

[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.Color), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.ColorWithAliases), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.ColorWithSeparatorsInMetadata), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.Permission), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.PermissionWithAliases), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.PermissionWithCombination), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.PermissionWithDisplayMetadata), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.PermissionWithSeparatorsInMetadata), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.NonConsecutiveEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.NonZeroEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.ByteBasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.SByteBasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.Int16BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.UInt16BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.Int32BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.UInt32BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.Int64BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.UInt64BasedEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.OutOfOrderEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]
[assembly: Meziantou.Framework.Annotations.FastEnumAttribute(typeof(Meziantou.Framework.FastEnumGenerator.GeneratorTests.KeywordEnum), ExtensionMethodNamespace = "Meziantou.Framework.FastEnumGenerator.GeneratorTests.Generated")]

namespace Meziantou.Framework.FastEnumGenerator.GeneratorTests;

public sealed class FastEnumGeneratedBehaviorTests
{
    [Theory]
    [InlineData(Color.Blue)]
    [InlineData(Color.Red)]
    [InlineData((Color)42)]
    public void ToStringFast_WithoutMetadata_MatchesEnumToString_Color(Color value)
    {
        Assert.Equal(value.ToString(), value.ToStringFast());
    }

    [Theory]
    [InlineData(Permission.None)]
    [InlineData(Permission.Read)]
    [InlineData((Permission)3)]
    [InlineData((Permission)8)]
    public void ToStringFast_WithoutMetadata_MatchesEnumToString_Permission(Permission value)
    {
        Assert.Equal(value.ToString(), value.ToStringFast());
    }

    [Theory]
    [InlineData("Blue", false)]
    [InlineData("blue", true)]
    [InlineData("  Green  ", false)]
    [InlineData("1", false)]
    [InlineData("Missing", false)]
    [InlineData("Blue, Red", false)]
    [InlineData("blue , green", true)]
    [InlineData("Blue,", false)]
    [InlineData("Blue, 1", false)]
    [InlineData("1\u00A0", false)]
    [InlineData("\u00A01", false)]
    public void Parse_WithoutMetadata_MatchesEnumParse_Color(string value, bool ignoreCase)
    {
        AssertParseMatchesBuiltIn<Color>(
            value,
            ignoreCase,
            Color.Parse,
            Color.Parse);
    }

    [Theory]
    [InlineData("Read", false)]
    [InlineData("read, write", true)]
    [InlineData("Read, Write", false)]
    [InlineData("3", false)]
    [InlineData("Missing", false)]
    public void Parse_WithoutMetadata_MatchesEnumParse_Permission(string value, bool ignoreCase)
    {
        AssertParseMatchesBuiltIn<Permission>(
            value,
            ignoreCase,
            Permission.Parse,
            Permission.Parse);
    }

    [Theory]
    [InlineData("Blue", false)]
    [InlineData("blue", true)]
    [InlineData("  Green  ", false)]
    [InlineData("1", false)]
    [InlineData("Missing", false)]
    [InlineData("Blue, Red", false)]
    [InlineData("blue , green", true)]
    [InlineData("Blue,", false)]
    [InlineData("Blue, 1", false)]
    [InlineData("1\u00A0", false)]
    [InlineData("\u00A01", false)]
    public void TryParse_WithoutMetadata_MatchesEnumTryParse_Color(string value, bool ignoreCase)
    {
        AssertTryParseMatchesBuiltIn<Color>(
            value,
            ignoreCase,
            Color.TryParse,
            Color.TryParse);
    }

    [Theory]
    [InlineData("Read", false)]
    [InlineData("read, write", true)]
    [InlineData("Read, Write", false)]
    [InlineData("3", false)]
    [InlineData("Missing", false)]
    public void TryParse_WithoutMetadata_MatchesEnumTryParse_Permission(string value, bool ignoreCase)
    {
        AssertTryParseMatchesBuiltIn<Permission>(
            value,
            ignoreCase,
            Permission.TryParse,
            Permission.TryParse);
    }

    [Theory]
    [InlineData((Permission)3, Permission.Read)]
    [InlineData((Permission)3, Permission.Execute)]
    [InlineData(Permission.Read, Permission.None)]
    [InlineData(Permission.None, Permission.Read)]
    public void HasFlag_MatchesEnumHasFlag_Permission(Permission value, Permission flag)
    {
        Assert.Equal(value.HasFlag(flag), value.HasFlagFast(flag));
    }

    [Fact]
    public void IsDefinedGetNamesGetValues_WithoutMetadata_MatchEnumApis()
    {
        Assert.Equal(Enum.IsDefined(typeof(Color), Color.Blue), Color.IsDefinedFast(Color.Blue));
        Assert.Equal(Enum.IsDefined(typeof(Color), (Color)42), Color.IsDefinedFast((Color)42));
        Assert.Equal(Enum.IsDefined(typeof(PermissionWithCombination), PermissionWithCombination.AandB), PermissionWithCombination.IsDefinedFast(PermissionWithCombination.AandB));
        Assert.Equal(Enum.IsDefined(typeof(PermissionWithCombination), PermissionWithCombination.A | PermissionWithCombination.C), PermissionWithCombination.IsDefinedFast(PermissionWithCombination.A | PermissionWithCombination.C));
        Assert.Equal(Enum.GetNames<Color>(), Color.GetNames(useMetadata: false).ToArray());
        Assert.Equal(Enum.GetValues<Color>(), Color.GetValues().ToArray());
        Assert.Equal(Enum.GetNames<PermissionWithCombination>(), PermissionWithCombination.GetNames(useMetadata: false).ToArray());
        Assert.Equal(Enum.GetValues<PermissionWithCombination>(), PermissionWithCombination.GetValues().ToArray());
    }

    [Fact]
    public void Documentation_InstanceMethods()
    {
        #region FastEnum_InstanceMethods
        Assert.Equal("Green", Color.Green.ToStringFast());
        Assert.Equal("Green", Color.Green.GetName());

        // Values that are not declared
        Assert.Equal("42", ((Color)42).ToStringFast());
        Assert.Null(((Color)42).GetName());

        // Flags
        var permission = Permission.Read | Permission.Write;
        Assert.Equal("Read, Write", permission.ToStringFast());
        Assert.True(permission.HasFlagFast(Permission.Write));
        Assert.False(permission.HasFlagFast(Permission.Execute));
        #endregion
    }

    [Fact]
    public void Documentation_MetadataNames()
    {
        #region FastEnum_MetadataNames
        Assert.Equal("Blue", Color.Blue.ToStringFast());
        Assert.Equal("Blue metadata", Color.Blue.ToStringFast(useMetadata: true)); // [Display(Name = ...)]
        Assert.Equal("Red metadata", Color.Red.ToStringFast(useMetadata: true)); // [EnumMember(Value = ...)]
        Assert.Equal("Green", Color.Green.ToStringFast(useMetadata: true)); // No metadata: the declared name

        Assert.Equal(Color.Red, Color.Parse("red metadata", ignoreCase: true, useMetadata: true));
        Assert.Equal(["Blue metadata", "Red metadata", "Green"], Color.GetNames(useMetadata: true).ToArray());
        #endregion
    }

    [Fact]
    public void Documentation_StaticMembers()
    {
        #region FastEnum_StaticMembers
        Assert.Equal(Color.Red, Color.Parse("red", ignoreCase: true));
        Assert.Equal(Permission.Read | Permission.Write, Permission.Parse("Read, Write", ignoreCase: false));

        Assert.True(Color.TryParse("Blue", ignoreCase: false, out var color));
        Assert.Equal(Color.Blue, color);
        Assert.False(Color.TryParse("Purple", ignoreCase: true, out _));

        Assert.True(Color.IsDefinedFast(Color.Green));
        Assert.False(Color.IsDefinedFast((Color)42));

        Assert.Equal(["Blue", "Red", "Green"], Color.GetNames(useMetadata: false).ToArray());
        Assert.Equal([Color.Blue, Color.Red, Color.Green], Color.GetValues().ToArray());
        #endregion
    }

    [Fact]
    public void ToStringFast_UsesMetadataWhenRequested()
    {
        Assert.Equal("Blue", Color.Blue.ToStringFast());
        Assert.Equal("Blue metadata", Color.Blue.ToStringFast(useMetadata: true));
        Assert.Equal("Red metadata", Color.Red.ToStringFast(useMetadata: true));
    }

    [Fact]
    public void GetNameAndHasFlag_Work()
    {
        Assert.Equal("Green", Color.Green.GetName());
        Assert.True((Permission.Read | Permission.Write).HasFlagFast(Permission.Write));
    }

    [Fact]
    public void ParseAndTryParse_SupportMetadataAndFlags()
    {
        Assert.Equal(Color.Red, Color.Parse("Red", ignoreCase: false));
        Assert.Equal(Color.Red, Color.Parse("Red".AsSpan(), ignoreCase: false));
        Assert.Equal(Color.Red, Color.Parse("red metadata", ignoreCase: true, useMetadata: true));
        Assert.Equal(Color.Red, Color.Parse("red metadata".AsSpan(), ignoreCase: true, useMetadata: true));
        Assert.True(Color.TryParse("Blue", ignoreCase: false, out var colorFromString));
        Assert.Equal(Color.Blue, colorFromString);
        Assert.True(Color.TryParse("Blue".AsSpan(), ignoreCase: false, out var colorFromSpan));
        Assert.Equal(Color.Blue, colorFromSpan);
        Assert.True(Color.TryParse("blue metadata", ignoreCase: true, useMetadata: true, out var color));
        Assert.Equal(Color.Blue, color);
        Assert.True(Color.TryParse("blue metadata".AsSpan(), ignoreCase: true, useMetadata: true, out var colorFromMetadataSpan));
        Assert.Equal(Color.Blue, colorFromMetadataSpan);
        Assert.Equal(Permission.Read | Permission.Write, Permission.Parse("Read, Write", ignoreCase: false));
    }

    [Fact]
    public void IsDefinedGetNamesGetValues_Work()
    {
        Assert.True(Color.IsDefinedFast(Color.Blue));
        Assert.False(Color.IsDefinedFast((Color)42));
        Assert.Equal(["Blue", "Red", "Green"], Color.GetNames(useMetadata: false).ToArray());
        Assert.Equal(["Blue metadata", "Red metadata", "Green"], Color.GetNames(useMetadata: true).ToArray());
        Assert.Equal([Color.Blue, Color.Red, Color.Green], Color.GetValues().ToArray());
    }

    [Fact]
    public void AllMethods_WorkWithMultipleNamesForSameValue()
    {
        Assert.Equal("Blue", ColorWithAliases.Blue.ToStringFast());
        Assert.Equal("Blue", ColorWithAliases.Azure.ToStringFast());
        Assert.Equal("Blue", ColorWithAliases.Azure.ToStringFast(useMetadata: true));
        Assert.Equal("Blue", ColorWithAliases.Azure.GetName());
        Assert.False(ColorWithAliases.Azure.HasFlagFast(ColorWithAliases.Red));
        Assert.Equal(ColorWithAliases.Blue, ColorWithAliases.Parse("Azure", ignoreCase: false));
        Assert.Equal(ColorWithAliases.Blue, ColorWithAliases.Parse("azure".AsSpan(), ignoreCase: true));
        Assert.Equal(ColorWithAliases.Blue, ColorWithAliases.Parse("azure", ignoreCase: true, useMetadata: true));
        Assert.Equal(ColorWithAliases.Blue, ColorWithAliases.Parse("Azure".AsSpan(), ignoreCase: false, useMetadata: true));
        Assert.True(ColorWithAliases.TryParse("Azure", ignoreCase: false, out var parsedFromString));
        Assert.Equal(ColorWithAliases.Blue, parsedFromString);
        Assert.True(ColorWithAliases.TryParse("Azure".AsSpan(), ignoreCase: false, out var parsedFromSpan));
        Assert.Equal(ColorWithAliases.Blue, parsedFromSpan);
        Assert.True(ColorWithAliases.TryParse("azure", ignoreCase: true, useMetadata: true, out var parsedFromStringWithMetadata));
        Assert.Equal(ColorWithAliases.Blue, parsedFromStringWithMetadata);
        Assert.True(ColorWithAliases.TryParse("Azure".AsSpan(), ignoreCase: false, useMetadata: true, out var parsedFromSpanWithMetadata));
        Assert.Equal(ColorWithAliases.Blue, parsedFromSpanWithMetadata);
        Assert.True(ColorWithAliases.IsDefinedFast(ColorWithAliases.Azure));
        Assert.False(ColorWithAliases.IsDefinedFast((ColorWithAliases)42));
        Assert.Equal(["Blue", "Azure", "Red"], ColorWithAliases.GetNames(useMetadata: false).ToArray());
        Assert.Equal(["Blue", "Azure", "Red"], ColorWithAliases.GetNames(useMetadata: true).ToArray());
        Assert.Equal([ColorWithAliases.Blue, ColorWithAliases.Azure, ColorWithAliases.Red], ColorWithAliases.GetValues().ToArray());
    }

    [Fact]
    public void ToStringFast_MatchesEnumToString_ForFlagsWithSeveralNames()
    {
        for (var i = 0; i < 8; i++)
        {
            var value = (PermissionWithAliases)i;
            Assert.Equal(value.ToString(), value.ToStringFast());
            Assert.Equal(Enum.GetName(value), value.GetName());
        }

        // Enum.ToString writes the last name of a flag, and Enum.GetName returns the first one
        Assert.Equal("View, Edit", ((PermissionWithAliases)3).ToStringFast());
        Assert.Equal("View metadata, Edit", ((PermissionWithAliases)3).ToStringFast(useMetadata: true));
        Assert.Equal("Read", PermissionWithAliases.View.GetName());
    }

    [Fact]
    public void ToStringFast_OnlyAllocatesTheTextOfAFlagCombination()
    {
        const Permission Value = Permission.Read | Permission.Write | Permission.Execute;
        var expected = Measure(static () => new string('a', "Read, Write, Execute".Length));
        Assert.Equal(expected, Measure(static () => Value.ToStringFast()));

        static long Measure(Func<string> func)
        {
            _ = func();
            var before = GC.GetAllocatedBytesForCurrentThread();
            _ = func();
            return GC.GetAllocatedBytesForCurrentThread() - before;
        }
    }

    [Fact]
    public void TryParse_WithATypedOutArgument_BindsToSystemEnum()
    {
        #region FastEnum_TryParseTypedOutArgument
        // The generated method: the compiler cannot infer the type argument of Enum.TryParse<TEnum>
        Assert.True(Color.TryParse("Red", ignoreCase: true, out var first));

        // Enum.TryParse<Color>: the type of the out argument is known
        Assert.True(Color.TryParse("Red", ignoreCase: true, out Color second));
        Assert.Equal(first, second);

        // The generated method: System.Enum has no overload with this parameter
        Assert.True(Color.TryParse("Red", ignoreCase: true, useMetadata: false, out second));
        #endregion
        Assert.Equal(Color.Red, first);
        Assert.Equal(Color.Red, second);
    }

    [Fact]
    public void AllMethods_WorkWithFlagsAndDefinedCombination()
    {
        Assert.Equal("AandB", PermissionWithCombination.AandB.ToStringFast());
        Assert.Equal("AandB", (PermissionWithCombination.A | PermissionWithCombination.B).ToStringFast());
        Assert.Equal("AandB", PermissionWithCombination.AandB.ToStringFast(useMetadata: true));
        Assert.Equal("AandB", PermissionWithCombination.AandB.GetName());
        Assert.True(PermissionWithCombination.AandB.HasFlagFast(PermissionWithCombination.A));
        Assert.True(PermissionWithCombination.AandB.HasFlagFast(PermissionWithCombination.B));
        Assert.False(PermissionWithCombination.AandB.HasFlagFast(PermissionWithCombination.C));
        Assert.Equal(PermissionWithCombination.AandB, PermissionWithCombination.Parse("AandB", ignoreCase: false));
        Assert.Equal(PermissionWithCombination.AandB, PermissionWithCombination.Parse("A, B".AsSpan(), ignoreCase: false));
        Assert.Equal(PermissionWithCombination.AandB, PermissionWithCombination.Parse("aandb", ignoreCase: true, useMetadata: true));
        Assert.Equal(PermissionWithCombination.A | PermissionWithCombination.C, PermissionWithCombination.Parse("A, C".AsSpan(), ignoreCase: false, useMetadata: true));
        Assert.True(PermissionWithCombination.TryParse("AandB", ignoreCase: false, out var parsedFromString));
        Assert.Equal(PermissionWithCombination.AandB, parsedFromString);
        Assert.True(PermissionWithCombination.TryParse("A, B".AsSpan(), ignoreCase: false, out var parsedFromSpan));
        Assert.Equal(PermissionWithCombination.AandB, parsedFromSpan);
        Assert.True(PermissionWithCombination.TryParse("aandb", ignoreCase: true, useMetadata: true, out var parsedFromStringWithMetadata));
        Assert.Equal(PermissionWithCombination.AandB, parsedFromStringWithMetadata);
        Assert.True(PermissionWithCombination.TryParse("A, C".AsSpan(), ignoreCase: false, useMetadata: true, out var parsedFromSpanWithMetadata));
        Assert.Equal(PermissionWithCombination.A | PermissionWithCombination.C, parsedFromSpanWithMetadata);
        Assert.True(PermissionWithCombination.IsDefinedFast(PermissionWithCombination.AandB));
        Assert.False(PermissionWithCombination.IsDefinedFast(PermissionWithCombination.A | PermissionWithCombination.C));
        Assert.Equal(["None", "A", "B", "AandB", "C"], PermissionWithCombination.GetNames(useMetadata: false).ToArray());
        Assert.Equal(["None", "A", "B", "AandB", "C"], PermissionWithCombination.GetNames(useMetadata: true).ToArray());
        Assert.Equal([PermissionWithCombination.None, PermissionWithCombination.A, PermissionWithCombination.B, PermissionWithCombination.AandB, PermissionWithCombination.C], PermissionWithCombination.GetValues().ToArray());
    }

    [Fact]
    public void Flags_WithDisplayMetadata_AreUsedForFormattingAndParsing()
    {
        var combined = PermissionWithDisplayMetadata.Read | PermissionWithDisplayMetadata.Write;
        Assert.Equal("Read, Write", combined.ToStringFast(useMetadata: false));
        Assert.Equal("Read metadata, Write metadata", combined.ToStringFast(useMetadata: true));
        Assert.Equal("Read metadata", PermissionWithDisplayMetadata.Read.ToStringFast(useMetadata: true));

        Assert.True(PermissionWithDisplayMetadata.TryParse("Read, Write", ignoreCase: false, useMetadata: false, out var parsedNonMetadata));
        Assert.Equal(combined, parsedNonMetadata);

        Assert.True(PermissionWithDisplayMetadata.TryParse("read metadata, write metadata", ignoreCase: true, useMetadata: true, out var parsedMetadata));
        Assert.Equal(combined, parsedMetadata);
    }

    [Theory]
    [InlineData(ColorWithSeparatorsInMetadata.DarkBlue, "Blue, dark")]
    [InlineData(ColorWithSeparatorsInMetadata.Red, " Red ")]
    [InlineData(ColorWithSeparatorsInMetadata.OtherRed, "Red")]
    [InlineData(ColorWithSeparatorsInMetadata.LightGreen, "\tGreen, light\u00A0")]
    [InlineData(ColorWithSeparatorsInMetadata.Transparent, " ")]
    [InlineData(ColorWithSeparatorsInMetadata.Separator, ",")]
    [InlineData(ColorWithSeparatorsInMetadata.Numbers, "1, 2")]
    [InlineData(ColorWithSeparatorsInMetadata.Yellow, "Yellow metadata")]
    [InlineData(ColorWithSeparatorsInMetadata.White, "White")]
    public void Parse_ReadsTheMetadataNamesWithACommaOrSurroundingWhiteSpace(ColorWithSeparatorsInMetadata value, string metadataName)
    {
        Assert.Equal(metadataName, value.ToStringFast(useMetadata: true));

        Assert.True(ColorWithSeparatorsInMetadata.TryParse(metadataName, ignoreCase: false, useMetadata: true, out var fromString));
        Assert.Equal(value, fromString);
        Assert.True(ColorWithSeparatorsInMetadata.TryParse(metadataName.AsSpan(), ignoreCase: false, useMetadata: true, out var fromSpan));
        Assert.Equal(value, fromSpan);
        Assert.True(ColorWithSeparatorsInMetadata.TryParse(metadataName.ToUpperInvariant(), ignoreCase: true, useMetadata: true, out var fromOtherCase));
        Assert.Equal(value, fromOtherCase);
        Assert.Equal(value, ColorWithSeparatorsInMetadata.Parse(metadataName, ignoreCase: false, useMetadata: true));
        Assert.Equal(value, ColorWithSeparatorsInMetadata.Parse(metadataName.AsSpan(), ignoreCase: false, useMetadata: true));
    }

    [Theory]
    [InlineData("  Blue, dark ", false, ColorWithSeparatorsInMetadata.DarkBlue)]
    [InlineData("\tblue, DARK\n", true, ColorWithSeparatorsInMetadata.DarkBlue)]
    [InlineData("  Red", false, ColorWithSeparatorsInMetadata.OtherRed)]
    [InlineData(" Yellow metadata ", false, ColorWithSeparatorsInMetadata.Yellow)]
    [InlineData("Yellow metadata , White", false, ColorWithSeparatorsInMetadata.Yellow | ColorWithSeparatorsInMetadata.White)]
    [InlineData(" 8 ", false, ColorWithSeparatorsInMetadata.White)]
    public void TryParse_WithSeparatorsInMetadataNames_StillTrimsAndCombinesTheOtherNames(string value, bool ignoreCase, ColorWithSeparatorsInMetadata expected)
    {
        Assert.True(ColorWithSeparatorsInMetadata.TryParse(value, ignoreCase, useMetadata: true, out var result));
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData("blue, dark", false)]
    [InlineData("Blue,dark", false)]
    [InlineData("Blue", false)]
    [InlineData("Blue, dark, White", false)]
    [InlineData("Green, light", false)]
    [InlineData("DarkBlue", true)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData(",,", true)]
    public void TryParse_WithSeparatorsInMetadataNames_RejectsTheOtherTexts(string value, bool ignoreCase)
    {
        Assert.False(ColorWithSeparatorsInMetadata.TryParse(value, ignoreCase, useMetadata: true, out var result));
        Assert.Equal(default, result);
        Assert.Throws<ArgumentException>(() => ColorWithSeparatorsInMetadata.Parse(value, ignoreCase, useMetadata: true));
    }

    [Theory]
    [InlineData("Blue, dark")]
    [InlineData(" Red ")]
    [InlineData("DarkBlue, Yellow")]
    [InlineData("1, 2")]
    public void Parse_WithoutMetadata_DoesNotReadTheMetadataNamesWithSeparators(string value)
    {
        AssertParseMatchesBuiltIn<ColorWithSeparatorsInMetadata>(value, ignoreCase: false, ColorWithSeparatorsInMetadata.Parse, ColorWithSeparatorsInMetadata.Parse);
    }

    [Theory]
    [InlineData(PermissionWithSeparatorsInMetadata.None)]
    [InlineData(PermissionWithSeparatorsInMetadata.Read)]
    [InlineData(PermissionWithSeparatorsInMetadata.Write)]
    [InlineData(PermissionWithSeparatorsInMetadata.Edit)]
    [InlineData(PermissionWithSeparatorsInMetadata.Execute)]
    [InlineData(PermissionWithSeparatorsInMetadata.Owner)]
    public void Flags_WithSeparatorsInMetadataNames_ReadEachMember(PermissionWithSeparatorsInMetadata value)
    {
        var text = value.ToStringFast(useMetadata: true);
        Assert.True(PermissionWithSeparatorsInMetadata.TryParse(text, ignoreCase: false, useMetadata: true, out var result));
        Assert.Equal(value, result);
        Assert.True(PermissionWithSeparatorsInMetadata.TryParse(text.ToLowerInvariant(), ignoreCase: true, useMetadata: true, out result));
        Assert.Equal(value, result);
    }

    [Fact]
    public void Flags_WithSeparatorsInMetadataNames_ReadTheCombinationsOfTheOtherNames()
    {
        Assert.True(PermissionWithSeparatorsInMetadata.TryParse("Write metadata, Read", ignoreCase: false, useMetadata: true, out var result));
        Assert.Equal(PermissionWithSeparatorsInMetadata.Read | PermissionWithSeparatorsInMetadata.Write, result);

        // The name of a member wins over the list of names with the same text
        Assert.Equal("Read, Write metadata", (PermissionWithSeparatorsInMetadata.Read | PermissionWithSeparatorsInMetadata.Write).ToStringFast(useMetadata: true));
        Assert.True(PermissionWithSeparatorsInMetadata.TryParse("Read, Write metadata", ignoreCase: false, useMetadata: true, out result));
        Assert.Equal(PermissionWithSeparatorsInMetadata.Owner, result);

        // The names of a list are split on the commas and trimmed
        Assert.False(PermissionWithSeparatorsInMetadata.TryParse((PermissionWithSeparatorsInMetadata.Read | PermissionWithSeparatorsInMetadata.Edit).ToStringFast(useMetadata: true), ignoreCase: false, useMetadata: true, out _));
        Assert.False(PermissionWithSeparatorsInMetadata.TryParse((PermissionWithSeparatorsInMetadata.Read | PermissionWithSeparatorsInMetadata.Execute).ToStringFast(useMetadata: true), ignoreCase: false, useMetadata: true, out _));
    }

    [Fact]
    public void ReadOnlySpanApis_ReturnStableData()
    {
        ReadOnlySpan<string> names = Color.GetNames(useMetadata: false);
        ReadOnlySpan<Color> values = Color.GetValues();
        Assert.Equal("Blue", names[0]);
        Assert.Equal(Color.Blue, values[0]);
        Assert.Equal(["Blue", "Red", "Green"], names.ToArray());
    }

    [Fact]
    public void NonConsecutiveAndNonZeroEnums_Work()
    {
        Assert.Equal("Two", NonConsecutiveEnum.Two.GetName());
        Assert.Equal("5", ((NonConsecutiveEnum)5).ToStringFast());
        Assert.True(NonConsecutiveEnum.IsDefinedFast(NonConsecutiveEnum.Zero));
        Assert.False(NonConsecutiveEnum.IsDefinedFast((NonConsecutiveEnum)1));
        Assert.Equal(["Zero", "Two", "Nine"], NonConsecutiveEnum.GetNames(useMetadata: false).ToArray());
        Assert.Equal([NonConsecutiveEnum.Zero, NonConsecutiveEnum.Two, NonConsecutiveEnum.Nine], NonConsecutiveEnum.GetValues().ToArray());

        Assert.Equal("Ten", NonZeroEnum.Ten.GetName());
        Assert.Equal("42", ((NonZeroEnum)42).ToStringFast());
        Assert.True(NonZeroEnum.IsDefinedFast(NonZeroEnum.Ten));
        Assert.False(NonZeroEnum.IsDefinedFast((NonZeroEnum)0));
        Assert.True(NonZeroEnum.TryParse("Ten", ignoreCase: false, out var nonZeroParsed));
        Assert.Equal(NonZeroEnum.Ten, nonZeroParsed);
    }

    [Fact]
    public void UInt64DenseEnum_DoesNotOverflowDenseIndexLookup()
    {
        Assert.Equal("One", UInt64BasedEnum.One.GetName());
        Assert.Equal(UInt64BasedEnum.One, UInt64BasedEnum.Parse("One", ignoreCase: false));
        Assert.Null(((UInt64BasedEnum)4_294_967_297UL).GetName());
        Assert.Equal("4294967297", ((UInt64BasedEnum)4_294_967_297UL).ToStringFast());
        Assert.False(UInt64BasedEnum.IsDefinedFast((UInt64BasedEnum)4_294_967_297UL));
    }

    [Fact]
    public void AllUnderlyingTypes_AreSupported()
    {
        Assert.True(ByteBasedEnum.Two.HasFlagFast(ByteBasedEnum.Two));
        Assert.Equal(ByteBasedEnum.One, ByteBasedEnum.Parse("One", ignoreCase: false));

        Assert.True(SByteBasedEnum.Two.HasFlagFast(SByteBasedEnum.Two));
        Assert.Equal(SByteBasedEnum.One, SByteBasedEnum.Parse("One", ignoreCase: false));

        Assert.True(Int16BasedEnum.Two.HasFlagFast(Int16BasedEnum.Two));
        Assert.Equal(Int16BasedEnum.One, Int16BasedEnum.Parse("One", ignoreCase: false));

        Assert.True(UInt16BasedEnum.Two.HasFlagFast(UInt16BasedEnum.Two));
        Assert.Equal(UInt16BasedEnum.One, UInt16BasedEnum.Parse("One", ignoreCase: false));

        Assert.True(Int32BasedEnum.Two.HasFlagFast(Int32BasedEnum.Two));
        Assert.Equal(Int32BasedEnum.One, Int32BasedEnum.Parse("One", ignoreCase: false));

        Assert.True(UInt32BasedEnum.Two.HasFlagFast(UInt32BasedEnum.Two));
        Assert.Equal(UInt32BasedEnum.One, UInt32BasedEnum.Parse("One", ignoreCase: false));

        Assert.True(Int64BasedEnum.Two.HasFlagFast(Int64BasedEnum.Two));
        Assert.Equal(Int64BasedEnum.One, Int64BasedEnum.Parse("One", ignoreCase: false));

        Assert.True(UInt64BasedEnum.Two.HasFlagFast(UInt64BasedEnum.Two));
        Assert.Equal(UInt64BasedEnum.One, UInt64BasedEnum.Parse("One", ignoreCase: false));
    }

    [Theory]
    [InlineData(OutOfOrderEnum.Alpha)]
    [InlineData(OutOfOrderEnum.Charlie)]
    [InlineData((OutOfOrderEnum)99)]
    public void GetNameAndToStringFast_MatchEnumApis_WhenDeclarationOrderDiffersFromValueOrder(OutOfOrderEnum value)
    {
        Assert.Equal(Enum.GetName(typeof(OutOfOrderEnum), value), value.GetName());
        Assert.Equal(value.ToString(), value.ToStringFast());
    }

    [Fact]
    public void GetNamesAndGetValues_UseValueOrder_LikeEnumApis()
    {
        Assert.Equal(Enum.GetNames<OutOfOrderEnum>(), OutOfOrderEnum.GetNames(useMetadata: false).ToArray());
        Assert.Equal(Enum.GetValues<OutOfOrderEnum>(), OutOfOrderEnum.GetValues().ToArray());
        Assert.Equal(Enum.GetNames<ColorWithAliases>(), ColorWithAliases.GetNames(useMetadata: false).ToArray());
        Assert.Equal(Enum.GetValues<ColorWithAliases>(), ColorWithAliases.GetValues().ToArray());
        Assert.Equal(Enum.GetNames<NonConsecutiveEnum>(), NonConsecutiveEnum.GetNames(useMetadata: false).ToArray());
        Assert.Equal(Enum.GetValues<NonConsecutiveEnum>(), NonConsecutiveEnum.GetValues().ToArray());
    }

    [Theory]
    [InlineData((Color)42)]
    [InlineData((Color)(-1))]
    public void GetName_ReturnsNull_ForUndefinedValues(Color value)
    {
        Assert.Null(Enum.GetName(typeof(Color), value));
        Assert.Null(value.GetName());
    }

    [Theory]
    [InlineData(Permission.None)]
    [InlineData(Permission.Read | Permission.Write)]
    [InlineData(Permission.Read | Permission.Write | Permission.Execute)]
    [InlineData((Permission)8)]
    [InlineData((Permission)9)]
    public void ToStringFast_MatchesEnumToString_ForFlagCombinations(Permission value)
    {
        Assert.Equal(value.ToString(), value.ToStringFast());
        Assert.Equal(Enum.GetName(typeof(Permission), value), value.GetName());
    }

    [Theory]
    [InlineData(PermissionWithCombination.AandB)]
    [InlineData(PermissionWithCombination.A | PermissionWithCombination.C)]
    [InlineData(PermissionWithCombination.A | PermissionWithCombination.B | PermissionWithCombination.C)]
    public void ToStringFast_MatchesEnumToString_ForCompositeFlagMembers(PermissionWithCombination value)
    {
        Assert.Equal(value.ToString(), value.ToStringFast());
    }

    [Fact]
    public void KeywordNamedMembers_AreSupported()
    {
        Assert.Equal("class", KeywordEnum.@class.GetName());
        Assert.Equal("event", KeywordEnum.@event.ToStringFast());
        Assert.Equal(KeywordEnum.@new, KeywordEnum.Parse("new", ignoreCase: false));
        Assert.True(KeywordEnum.IsDefinedFast(KeywordEnum.@class));
        Assert.Equal(Enum.GetNames<KeywordEnum>(), KeywordEnum.GetNames(useMetadata: false).ToArray());
    }

    [Fact]
    public void HasFlag_BindsToSystemEnum_WhichIsWhyTheGeneratedMemberIsNamedHasFlagFast()
    {
        // Inherited members win overload resolution over extension members, so a generated method named
        // HasFlag would be unreachable. This pins the reason for the HasFlagFast/IsDefinedFast names.
        Expression<Func<bool>> hasFlag = () => (Permission.Read | Permission.Write).HasFlag(Permission.Write);
        Assert.Equal(typeof(Enum), ((MethodCallExpression)hasFlag.Body).Method.DeclaringType);

        Assert.Null(typeof(Enum).GetMethod("HasFlagFast"));
        Assert.Null(typeof(Enum).GetMethod("IsDefinedFast"));
    }

    [Fact]
    public void GeneratedClassNames_AreDerivedFromTheEnumIdentity()
    {
        // Positional names would change whenever another [FastEnum] enum is added, which breaks
        // assemblies already compiled against the generated extension methods.
        var generatedTypes = typeof(FastEnumGeneratedBehaviorTests).Assembly.GetTypes()
            .Where(static type => type.Name.StartsWith("FastEnumExtensions_", StringComparison.Ordinal))
            .Select(static type => type.Name)
            .ToArray();

        Assert.NotEmpty(generatedTypes);
        Assert.Contains(generatedTypes, static name => name.Contains(nameof(Color), StringComparison.Ordinal));
        Assert.DoesNotContain(generatedTypes, static name => name is "FastEnumExtensions_0" or "FastEnumExtensions_1");
    }

    private delegate bool StringTryParseDelegate<TEnum>(string value, bool ignoreCase, out TEnum result)
        where TEnum : struct, Enum;

    private delegate TEnum SpanParseDelegate<TEnum>(ReadOnlySpan<char> value, bool ignoreCase)
        where TEnum : struct, Enum;

    private delegate bool SpanTryParseDelegate<TEnum>(ReadOnlySpan<char> value, bool ignoreCase, out TEnum result)
        where TEnum : struct, Enum;

    private static void AssertParseMatchesBuiltIn<TEnum>(string value, bool ignoreCase, Func<string, bool, TEnum> fastParseString, SpanParseDelegate<TEnum> fastParseSpan)
        where TEnum : struct, Enum
    {
        AssertParseResult(
            ExecuteParse(() => Enum.Parse<TEnum>(value, ignoreCase)),
            ExecuteParse(() => fastParseString(value, ignoreCase)));
        AssertParseResult(
            ExecuteParse(() => Enum.Parse<TEnum>(value.AsSpan(), ignoreCase)),
            ExecuteParse(() => fastParseSpan(value.AsSpan(), ignoreCase)));
    }

    private static void AssertTryParseMatchesBuiltIn<TEnum>(string value, bool ignoreCase, StringTryParseDelegate<TEnum> fastTryParseString, SpanTryParseDelegate<TEnum> fastTryParseSpan)
        where TEnum : struct, Enum
    {
        var expectedStringSucceeded = Enum.TryParse(value, ignoreCase, out TEnum expectedStringResult);
        var actualStringSucceeded = fastTryParseString(value, ignoreCase, out var actualStringResult);
        Assert.Equal(expectedStringSucceeded, actualStringSucceeded);
        Assert.Equal(expectedStringResult, actualStringResult);

        var expectedSpanSucceeded = Enum.TryParse(value.AsSpan(), ignoreCase, out TEnum expectedSpanResult);
        var actualSpanSucceeded = fastTryParseSpan(value.AsSpan(), ignoreCase, out var actualSpanResult);
        Assert.Equal(expectedSpanSucceeded, actualSpanSucceeded);
        Assert.Equal(expectedSpanResult, actualSpanResult);
    }

    private static (Exception? Exception, TEnum Value) ExecuteParse<TEnum>(Func<TEnum> parse)
        where TEnum : struct, Enum
    {
        try
        {
            return (null, parse());
        }
        catch (Exception exception)
        {
            return (exception, default);
        }
    }

    private static void AssertParseResult<TEnum>((Exception? Exception, TEnum Value) expected, (Exception? Exception, TEnum Value) actual)
        where TEnum : struct, Enum
    {
        Assert.Equal(expected.Exception?.GetType(), actual.Exception?.GetType());

        if (expected.Exception is null)
        {
            Assert.Equal(expected.Value, actual.Value);
        }
    }
}
