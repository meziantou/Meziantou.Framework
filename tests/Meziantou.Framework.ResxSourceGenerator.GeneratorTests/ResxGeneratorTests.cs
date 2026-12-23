#pragma warning disable CA1304
#pragma warning disable MA0011
using Meziantou.Xunit;

namespace Meziantou.Framework.ResxSourceGenerator.GeneratorTests;

public class ResxGeneratorTests
{
    [Fact]
    public void ReadmeExample_Format()
    {
        #region ResxSourceGenerator_Format
        Assert.Equal("Hello {0}!", Sample.Hello);
        Assert.Equal("Hello meziantou!", Sample.FormatHello("meziantou"));
        #endregion
    }

    [Fact]
    public void Documentation_KeyNames()
    {
        #region ResxSourceGenerator_KeyNames
        Assert.Equal("Hello", SampleNames.Hello);
        Assert.Equal("Hello {0}!", Sample.GetString(SampleNames.Hello));
        #endregion
    }

    [Fact]
    public void Documentation_GetString()
    {
        #region ResxSourceGenerator_GetString
        Assert.Equal("Hello {0}!", Sample.GetString("Hello"));

        // Unknown resources
        Assert.Null(Sample.GetString("Unknown"));
        Assert.Equal("Default value", Sample.GetString("Unknown", defaultValue: "Default value"));
        #endregion
    }

    [Fact]
    public void Documentation_GetStringWithArguments()
    {
        #region ResxSourceGenerator_GetStringWithArguments
        // The second string is the default value, not an argument
        Assert.Equal("Hello {0}!", Sample.GetString("Hello", "Ann"));

        // The overloads that take a culture have no default value
        Assert.Equal("Hello Ann!", Sample.GetString(culture: null, "Hello", "Ann"));
        #endregion
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void Documentation_Culture()
    {
        #region ResxSourceGenerator_Culture
        var french = CultureInfo.GetCultureInfo("fr");

        // Resource1.resx and Resource1.fr.resx
        Assert.Equal("valeur", Resource1.GetString(french, "Sample"));
        Assert.Equal("Bonjour le monde!", Resource1.FormatHello(french, "le monde"));
        #endregion
    }

    [Fact]
    public void Documentation_FormatParameters()
    {
        #region ResxSourceGenerator_FormatParameters
        // <mfrg:parameter name="name" typename="global::System.String" comment="Name to greet." />
        string? message = Resource1.FormatHello(name: "world");
        Assert.NotNull(message);
        #endregion
    }

    [Fact]
    public void Documentation_FileResources()
    {
        #region ResxSourceGenerator_FileResources
        // Resources\Image1.png;System.Byte[]
        byte[]? image = Resource1.Image1;
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], image!.AsSpan()[..4]);

        // Resources\TextFile1.txt;System.String
        string? text = Resource1.TextFile1;
        Assert.Equal("test", text);
        #endregion
    }

    // Ambient UI culture is restored in a finally block, but a leak would be observed by anything running beside this test
    [Fact(DisableParallelization = true), RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void FormatString()
    {
        var previousUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("Hello world!", Resource1.FormatHello("world"));

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr");
            Assert.Equal("Bonjour le monde!", Resource1.FormatHello("le monde"));
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
        }
    }

    [Fact]
    public void FormatString_NumberOfArguments()
    {
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("Price: 1,234.50", FormatMethods.FormatPrice(CultureInfo.InvariantCulture, 1234.5));
            Assert.Equal("2 1", FormatMethods.FormatTwoArguments(CultureInfo.InvariantCulture, 1, 2));
            Assert.Equal("1  3", FormatMethods.FormatThreeArguments(CultureInfo.InvariantCulture, 1, b: null, 3));
            Assert.Equal("1 2 3 4", FormatMethods.FormatFourArguments(CultureInfo.InvariantCulture, 1, "2", 3L, '4'));
        }
    }

    [Fact]
    public void FormatString_ArrayArgumentIsASingleArgument()
    {
        Assert.Equal("Value: System.Object[]", FormatMethods.FormatArrayArgument(CultureInfo.InvariantCulture, ["a", "b"]));
    }

    [Fact]
    public void FormatString_DynamicArgument()
    {
        Assert.Equal("Value: ", FormatMethods.FormatDynamicArgument(CultureInfo.InvariantCulture, null));
        Assert.Equal("Value: 1", FormatMethods.FormatDynamicArgument(CultureInfo.InvariantCulture, 1));
    }

    [Fact]
    public void FormatString_AlignmentAndEscapedBraces()
    {
        Assert.Equal("Hello Ann  , you are   3.0 {years}", FormatMethods.FormatLocalizedTextIgnoresAnArgument(CultureInfo.InvariantCulture, "Ann", 3));
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void FormatString_LocalizedTextHasFewerArguments()
    {
        Assert.Equal("Bonjour Ann", FormatMethods.FormatLocalizedTextIgnoresAnArgument(CultureInfo.GetCultureInfo("fr"), "Ann", 3));
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void FormatString_AlternatingCultures()
    {
        var english = CultureInfo.GetCultureInfo("en-US");
        var french = CultureInfo.GetCultureInfo("fr-FR");
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("Price: " + i.ToString("N2", english), FormatMethods.FormatPrice(english, i));
            Assert.Equal("Prix : " + i.ToString("N2", french), FormatMethods.FormatPrice(french, i));
        }
    }

    [Fact]
    public void FormatString_ResourceManagerReturnsTheSameInstance()
    {
        // The generated cache of parsed formats is keyed by reference: it would never hit otherwise
        var resourceManager = FormatMethods.ResourceManager;
        Assert.Same(resourceManager.GetString("Price", CultureInfo.InvariantCulture), resourceManager.GetString("Price", CultureInfo.InvariantCulture));
    }

    [Fact, RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void ResxWithCustomParameterElementsCanBeReadByResourceManager()
    {
        Assert.Equal("Hello {0}!", Resource1.ResourceManager.GetString("Hello", CultureInfo.GetCultureInfo("en-US")));
        Assert.Equal("Bonjour {0}!", Resource1.ResourceManager.GetString("Hello", CultureInfo.GetCultureInfo("fr")));
    }

    // Ambient UI culture is restored in a finally block, but a leak would be observed by anything running beside this test
    [Fact(DisableParallelization = true), RunIf(globalizationMode: TestGlobalizationMode.NotInvariant)]
    public void StringValue()
    {
        var previousUICulture = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            Assert.Equal("value", Resource1.Sample);

            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr");
            Assert.Equal("valeur", Resource1.Sample);
        }
        finally
        {
            CultureInfo.CurrentUICulture = previousUICulture;
        }
    }

    [Fact]
    public void GetStringWithDefaultValue()
    {
        // Ensure the value is not nullable
        Assert.HasCount(3, Resource1.GetString("UnknownValue", defaultValue: "abc"));
    }

    [Fact]
    public void TextFile()
    {
       Assert.Equal("test", Resource1.TextFile1);
    }

    [Fact]
    public void EachResourceUsesItsOwnManifestResourceName()
    {
        Assert.Equal("value", Resource1.Sample);
        Assert.Equal("value from Folder1", Folder1.Resource2.Sample);
    }

    [Fact]
    public void ResxFilesWithSameFileNameAreBothGenerated()
    {
        Assert.Equal("value from Folder1", Folder1.Resource2.Sample);
        Assert.Equal("value from Folder2", Folder2.Resource2.Sample);
    }

    [Fact]
    public void ResxFilesWhoseSuffixIsNotACultureAreNeutralResources()
    {
        // MSBuild gives the culture of the files to the generator
        Assert.Equal("value from Messages.Web", Messages_Web.Sample);
        Assert.Equal("value from Messages.Api", Messages_Api.Sample);
    }

    [Fact]
    public void FolderNamesThatAreNotIdentifiers()
    {
        Assert.Equal("value from My-Folder/Messages", My_Folder.Messages.Sample);
        Assert.Equal("value from class/Messages", @class.Messages.Sample);
    }

    [Fact]
    public void BinaryFile()
    {
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], Resource1.Image1!.AsSpan()[..8]);
    }

    [Fact]
    public void GenerateKeyNamesTypeMetadataIsHonored()
    {
        // Resource3.resx sets GenerateKeyNamesType="false" in the csproj, so only its resource type must be generated.
        // Resource1.resx leaves the metadata unset, which proves the names type is generated by default.
        var assembly = typeof(Resource1).Assembly;
        Assert.NotNull(assembly.GetType(typeof(Resource1).Namespace + ".Resource1Names"));
        Assert.NotNull(assembly.GetType(typeof(Resource1).Namespace + ".Resource3"));
        Assert.Null(assembly.GetType(typeof(Resource1).Namespace + ".Resource3Names"));
    }
}
