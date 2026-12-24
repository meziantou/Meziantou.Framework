using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public sealed class ReservedDeviceNameTests
{
    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\temp\CON")]
    [InlineData(@"C:\temp\PRN")]
    [InlineData(@"C:\temp\AUX")]
    [InlineData(@"C:\temp\NUL")]
    [InlineData(@"C:\temp\nul ")]
    [InlineData(@"C:\temp\NUL:")]
    [InlineData(@"C:\temp\NUL .txt")]
    [InlineData(@"C:\temp\COM0")]
    [InlineData(@"C:\temp\COM1")]
    [InlineData(@"C:\temp\LPT9")]
    [InlineData(@"C:\COM¹")]
    [InlineData(@"C:\LPT²")]
    [InlineData(@"C:\temp\PRN.log")]
    [InlineData(@"C:\temp\AUX.dat")]
    [InlineData(@"C:\temp\NUL.txt")]
    [InlineData(@"C:\temp\COM1.config")]
    [InlineData(@"C:\temp\LPT1.xml")]
    [InlineData(@"C:\folder\CON\file.txt")]
    [InlineData(@"C:\PRN\subfolder\data.bin")]
    public void Value_ContainsReservedName_ReturnsExtendedPath(string pathStr)
    {
        var path = FullPath.FromPath(pathStr);
        var value = path.Value;

        Assert.StartsWith(@"\\?\", value);
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\ACON")]
    [InlineData(@"C:\CONX")]
    [InlineData(@"C:\COM10")]
    [InlineData(@"C:\normal.txt")]
    public void Value_NonReservedName_ReturnsNormalPath(string pathStr)
    {
        var path = FullPath.FromPath(pathStr);
        var value = path.Value;

        Assert.DoesNotStartWith(@"\\?\", value);
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\temp\CON")]
    [InlineData(@"C:\temp\PRN.log")]
    [InlineData(@"C:\folder\CON\file.txt")]
    public void RawValue_ContainsReservedName_HasNoExtendedPrefix(string pathStr)
    {
        var path = FullPath.FromPath(pathStr);

        Assert.Equal(pathStr, path.RawValue);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void WithExtension_ReservedName_DoesNotLeakTheExtendedPrefix()
    {
        var path = FullPath.FromPath(@"C:\temp\CON").WithExtension(".txt");

        Assert.Equal(@"C:\temp\CON.txt", path.RawValue);
        Assert.Equal(FullPath.FromPath(@"C:\temp\CON.txt"), path);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void WithExtension_MultipleExtensions_ReservedName_DoesNotLeakTheExtendedPrefix()
    {
        var path = FullPath.FromPath(@"C:\temp\CON.tar.gz").WithExtension(".zip", replaceAllTrailingExtensions: true);

        Assert.Equal(@"C:\temp\CON.zip", path.RawValue);
        Assert.Equal(FullPath.FromPath(@"C:\temp\CON.zip"), path);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void WithName_ReservedName_DoesNotLeakTheExtendedPrefix()
    {
        var path = FullPath.FromPath(@"C:\temp\CON\a.txt").WithName("b.txt");

        Assert.Equal(@"C:\temp\CON\b.txt", path.RawValue);
        Assert.Equal(FullPath.FromPath(@"C:\temp\CON\b.txt"), path);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void WithNameWithoutExtension_ReservedName_DoesNotLeakTheExtendedPrefix()
    {
        var path = FullPath.FromPath(@"C:\temp\CON\a.txt").WithNameWithoutExtension("b");

        Assert.Equal(@"C:\temp\CON\b.txt", path.RawValue);
        Assert.Equal(FullPath.FromPath(@"C:\temp\CON\b.txt"), path);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public async Task TryGetCanonicalPath_ReservedName_FindsTheRealFile()
    {
        await using var temp = TemporaryDirectory.Create();

        // Only the extended path creates a real file; the ordinary one addresses the NUL device, and so does a
        // canonical lookup that is given the unprotected value
        var file = temp.GetFullPath("NUL.txt");
        File.WriteAllText(file.Value, "content");

        Assert.False(file.IsSymbolicLink());
        Assert.True(file.TryGetCanonicalPath(out var canonical));
        Assert.Equal("NUL.txt", canonical.Value.Name);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public async Task TryGetSymbolicLinkTarget_ReservedName_FindsTheRealLink()
    {
        await using var temp = TemporaryDirectory.Create();
        var target = temp.CreateTextFile("target.txt", "content");

        var link = temp.GetFullPath("NUL.txt");
        File.CreateSymbolicLink(link.Value, target.Value);

        Assert.True(link.IsSymbolicLink());
        Assert.True(link.TryGetSymbolicLinkTarget(out var resolved));
        Assert.Equal(target, resolved.Value);
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData(@"C:\logs\NUL", @"C:\logs\NUL")]
    [InlineData(@"C:\logs\nul ", @"C:\logs\nul")]
    [InlineData(@"C:\logs\NUL.", @"C:\logs\NUL")]
    [InlineData(@"C:\logs\NUL\", @"C:\logs\NUL")]
    [InlineData(@"C:/logs/../NUL", @"C:\NUL")]
    [InlineData(@"C:\NUL", @"C:\NUL")]
    [InlineData(@"\\?\C:\logs\NUL", @"C:\logs\NUL")]
    [InlineData(@"//?/C:/logs/NUL", @"C:\logs\NUL")]
    [InlineData(@"1:\a\..\NUL", @"\\?\1:\NUL")]
    [InlineData(@"1:\a\NUL", @"\\?\1:\a\NUL")]
    [InlineData(@"1:\a\b\\NUL ", @"\\?\1:\a\b\NUL")]
    [InlineData(@"\\server\share\NUL", @"\\server\share\NUL")]
    [InlineData(@"\\?\Volume{x}\NUL", @"\\?\Volume{x}\NUL")]
    public void FromPath_NullDeviceName_KeepsTheFolder(string value, string expected)
    {
        var path = FullPath.FromPath(value);

        Assert.Equal(expected, path.RawValue);
        Assert.StartsWith(@"\\?\", path.Value);
        Assert.Equal(path, FullPath.FromPath(path.RawValue));
        Assert.Equal(path, FullPath.FromPath(path.Value));
        Assert.True(path.IsChildOf(path.Parent));
        Assert.Equal(path, path.Parent / path.Name);
        Assert.Equal(path.Name, path.MakePathRelativeTo(path.Parent));
        Assert.Equal(".", path.MakePathRelativeTo(path));
    }

    [Theory]
    [RunIf(TestOperatingSystems.Windows)]
    [InlineData("NUL")]
    [InlineData("nul ")]
    [InlineData(@"\\.\NUL")]
    [InlineData(@"//./NUL")]
    public void FromPath_NullDeviceNameWithoutFolder_IsTheDevice(string value)
    {
        Assert.Equal(@"\\.\NUL", FullPath.FromPath(value).Value, ignoreCase: true);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public void FromPath_NullDeviceNameInARelativeFolder_IsAFileOfTheFolder()
    {
        Assert.Equal(FullPath.CurrentDirectory() / "logs" / "NUL", FullPath.FromPath("logs/NUL"));
        Assert.Equal(FullPath.CurrentDirectory(), FullPath.FromPath(@".\NUL").Parent);
    }

    [Fact]
    [RunIf(TestOperatingSystems.Windows)]
    public async Task NullDeviceName_ReadsAndWritesTheFile()
    {
        await using var temp = TemporaryDirectory.Create();
        var root = temp.FullPath;
        var file = root / "NUL";

        File.WriteAllText(file, "important");

        Assert.Equal(@"\\?\" + root.RawValue + @"\NUL", file.Value);
        Assert.Equal("important", File.ReadAllText(file));
        Assert.Equal(file, FullPath.FromFileSystemInfo(Assert.Single(new DirectoryInfo(root).GetFiles("NUL"))));

        var link = root / "link";
        File.CreateSymbolicLink(link, file);
        Assert.True(link.TryGetSymbolicLinkTarget(out var target));
        Assert.Equal(file, target);
        Assert.True(link.TryGetCanonicalPath(out var canonical));
        Assert.Equal("important", File.ReadAllText(canonical.Value));

        // The temporary directory deletes its files with their ordinary path, which is the device
        File.Delete(file);
    }
}
