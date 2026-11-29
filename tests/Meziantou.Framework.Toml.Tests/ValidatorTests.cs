using Meziantou.Framework.Toml.Nodes;

namespace Meziantou.Framework.Toml.Tests;

public class ValidatorTests
{
    [Fact]
    public void TestNoErrors()
    {
        var input = @"a = 1";
        using var document = TomlDocument.Parse(input);
        Assert.Equal(1, document.RootElement.GetProperty("a").GetInt64());
    }

    [Fact]
    public void TestRedefineKey()
    {
        var input = @"a = 1
a = true
";
        AssertInvalid(input);
    }

    [Fact]
    public void TestRedefineKeyAndTable()
    {
        var input = @"a = 1
[a]
b = 1
";
        AssertInvalid(input);
    }

    [Fact]
    public void TestTableArray()
    {
        var input = @"[[a]]
b = 1
[[a]]
b = true
";
        using var document = TomlDocument.Parse(input);
        Assert.Equal(2, document.RootElement.GetProperty("a").GetArrayLength());
    }

    [Fact]
    public void TestTableArrayNested()
    {
        var input = @"[[a]]
b = 1
[[a.c]]
b = true
";
        using var document = TomlDocument.Parse(input);
        Assert.True(document.RootElement.GetProperty("a")[0].GetProperty("c")[0].GetProperty("b").GetBoolean());
    }

    [Fact]
    public void TestTableArrayAndInvalidTable()
    {
        var input = @"[[a]]
b = 1
[[a.b]]
c = true
[a.b]
d = true
";
        AssertInvalid(input);
    }

    [Fact]
    public void TestAllowTab()
    {
        var input = "";
        input += "tab_multiline_basic=\"\"\"\t\"\"\"\n";
        input += "tab_singleline_literal='\t'\n";
        input += "tab_multiline_literal='''\t'''\n";
        using var document = TomlDocument.Parse(input);
        Assert.All(document.RootElement.EnumerateTable(), property => Assert.Equal("\t", property.Value.GetString()));
    }

    [Theory]
    [InlineData("[a]\nt = 1\ne = 2\n[a.t]\n")]
    [InlineData("[a]\nb = {c = 1}\nc = 2\n[a.b]\n")]
    [InlineData("[[a]]\nb = 1\n[c]\n[a.b]\n")]
    [InlineData("[[b]]\nb = {}\n[[c]]\n[b.b.d]\n")]
    [InlineData("[a.b.c]\n[a]\nb.d = 1\n[a.b]\n")]
    public void Redefinition_IsRejectedByBothParsers(string toml)
    {
        Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());
        Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml));
    }

    [Theory]
    [InlineData("[[a]]\nx = 1\n[[a]]\nx = 2\n[a.b]\ny = 1\n")]
    [InlineData("[[a]]\nx = 1\n[c]\n[a.b]\n")]
    [InlineData("[a.b.c]\n[a]\nb.d = 1\n[a.b.e]\n")]
    [InlineData("[a]\nt = 1\ne = 2\n[a.u]\n")]
    public void ValidDocument_IsAcceptedByBothParsers(string toml)
    {
        TomlDocument.Parse(toml).Dispose();
        Assert.NotNull(TomlSerializer.Deserialize<TomlTable>(toml));
    }

    [Fact]
    public void Validate_LargeArrayOfInlineTables_IsLinear()
    {
        var toml = "a = [" + string.Join(",", Enumerable.Range(0, 5000).Select(i => "{x=" + i.ToString(System.Globalization.CultureInfo.InvariantCulture) + ", y={z=1}}")) + "]\n";
        TomlDocument.Parse(toml).Dispose();

        // The path of each key used to include the index of every previous item, so validating allocated O(n²) memory
        var before = GC.GetAllocatedBytesForCurrentThread();
        using var document = TomlDocument.Parse(toml);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(5000, document.RootElement.GetProperty("a").GetArrayLength());
        Assert.True(allocated < 50_000_000, $"Allocated {allocated} bytes");
    }

    [Theory]
    [InlineData("a = [{x=1}, {x=2}]\nb = [[{x=1}], [{x=2}, {x=3}]]\n", false)]
    [InlineData("a = [{x=1, x=2}]\n", true)]
    [InlineData("a = [[{x=1}], [{y=1, y=2}]]\n", true)]
    public void Validate_ArrayItems_AreValidatedIndependently(string toml, bool hasErrors)
    {
        Assert.Equal(hasErrors, Record.Exception(() => TomlDocument.Parse(toml).Dispose()) is TomlException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_Redefinitions_DoNotCopyThePreviousDefinition(bool isTable)
    {
        var first = isTable
            ? "[t]\n" + string.Concat(Enumerable.Range(0, 5000).Select(i => $"k{i} = 1\n"))
            : "t = [" + string.Join(",", Enumerable.Repeat("1", 5000)) + "]\n";
        var toml = first + string.Concat(Enumerable.Repeat(isTable ? "[t]\n" : "t = 1\n", 200));

        var exception = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());

        Assert.HasCountLessThan(200, exception.Message);
        Assert.Contains(isTable ? "The key `t` is already defined at (1,2)" : "The key `t` is already defined at (1,1)", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("p.q = 1\np.q.r = 2\n")]
    [InlineData("a = 1\nb = 2\na = 3\n")]
    [InlineData("[t]\n[t]\n")]
    [InlineData("[a.b]\nx = 1\n[a.b]\n")]
    [InlineData("a.b = 1\n[a]\n")]
    [InlineData("[[a]]\n[a]\n")]
    [InlineData("a = [1]\n[[a]]\n")]
    [InlineData("[a]\nb.c = 1\n[a.b]\n")]
    [InlineData("x = { a.b = 1, a.b.c = 2 }\n")]
    [InlineData("[[x]]\n[[x]]\ny = 1\ny = 2\n")]
    [InlineData("a = [{b = 1, b = 2}]\n")]
    [InlineData("\"a.b\" = 1\n\"a.b\" = 2\n")]
    public void Validate_Redefinitions_AreReportedWhereTheDeserializerReportsThem(string toml)
    {
        var exception = Assert.Throws<TomlException>(() => TomlSerializer.Deserialize<TomlTable>(toml));
        var documentException = Assert.Throws<TomlException>(() => TomlDocument.Parse(toml).Dispose());

        Assert.Equal(exception.Span!.Value.Start.ToString(), documentException.Span!.Value.Start.ToString());
        Assert.Equal(GetPreviousDefinition(exception.Message), GetPreviousDefinition(documentException.Message));
        Assert.Equal(GetKey(exception.Message), GetKey(documentException.Message));

        static string GetKey(string message) => System.Text.RegularExpressions.Regex.Match(message, "The key `[^`]*`", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)).Value;

        static string GetPreviousDefinition(string message) => System.Text.RegularExpressions.Regex.Match(message, @"defined at \(\d+,\d+\)", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1)).Value;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Validate_LongKeys_AreLinear(bool isHeader)
    {
        var key = string.Join('.', Enumerable.Repeat("a", 2000));
        var toml = string.Concat(Enumerable.Range(0, 20).Select(i => isHeader ? $"[k{i}.{key}]\n" : $"k{i}.{key} = 1\n"));

        var before = GC.GetAllocatedBytesForCurrentThread();
        using var document = TomlDocument.Parse(toml, new TomlDocumentOptions { MaxDepth = int.MaxValue });
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(20, document.RootElement.GetPropertyCount());
        Assert.True(allocated < 200_000_000, $"Allocated {allocated} bytes");
    }

    private static void AssertInvalid(string input)
    {
        var exception = Record.Exception(() => TomlDocument.Parse(input).Dispose());
        if (exception is null)
        {
            StandardTests.Dump(input);
        }

        Assert.IsType<TomlException>(exception);
    }
}
