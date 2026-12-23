namespace Meziantou.Framework.Tests;

public class ShortNameUtilitiesTests
{
    [Fact]
    public void CreateShortName_01()
    {
        // Arrange
        var name = "bbb";
        var names = new List<string> { "aaa", "aab" };

        // Act
        var shortName = ShortName.Create(names, 3, name);
        Assert.Equal("bbb", shortName);
    }

    [Fact]
    public void CreateShortName_02()
    {
        // Arrange
        var name = "aaa";
        var names = new List<string> { "aaa", "aab" };

        // Act
        var shortName = ShortName.Create(names, 3, name);
        Assert.Equal("aa0", shortName);
    }

    [Fact]
    public void BuildShortNames_01()
    {
        // Arrange
        var names = new List<string> { "aaaa", "aaab", "aaa", "aab", "other" };

        // Act
        var shortNames = ShortName.Create(names, 3, StringComparer.Ordinal);
        Assert.Equal("aa0", shortNames["aaaa"]);
        Assert.Equal("aa1", shortNames["aaab"]);
        Assert.Equal("aaa", shortNames["aaa"]);
        Assert.Equal("aab", shortNames["aab"]);
        Assert.Equal("oth", shortNames["other"]);
    }

    [Fact]
    public void ShortName_Create_Example()
    {
        #region ShortName_Create
        // Create short names for a collection
        var names = new[] { "CustomerName", "CustomerNumber", "CustomerAddress" };
        var shortNames = ShortName.Create(names, maxLength: 5, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("Custo", shortNames["CustomerName"]);
        Assert.Equal("Custm", shortNames["CustomerNumber"]);
        Assert.Equal("Custe", shortNames["CustomerAddress"]);
        #endregion
    }

    [Fact]
    public void Create_DoesNotCutSurrogatePairs()
    {
        for (var maxLength = 1; maxLength < 8; maxLength++)
        {
            var names = ShortName.Create(["ab😀😀😀cd", "ab😀😀😀ef", "😀😀😀😀😀"], maxLength + 1, StringComparer.Ordinal);
            foreach (var name in names.Values)
            {
                Assert.HasCountLessThanOrEqual(maxLength + 1, name);
                Assert.DoesNotContain(Rune.ReplacementChar, name.EnumerateRunes());
            }
        }
    }
}
