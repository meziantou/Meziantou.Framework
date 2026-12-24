using System.Globalization;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FullPathFuzz;

/// <summary>Checks the properties of the paths that <see cref="FullPath"/> normalizes, whatever their syntax. The file system is not used.</summary>
public static class FullPathFuzzTargets
{
    private static readonly string[] Tokens =
    [
        "/", "\\", ".", "..", "...", "a..", "/./", "/../", "\\..\\", "//", " ", ". .", ":", "C:", "C:\\", "c:/", "D:\\", "C:a",
        @"\\?\", @"\\?\C:\", @"\\?\UNC\", @"\\?\Volume{", "}", @"\\.\", @"\??\", "//?/", "//./", @"\\server\share\", @"\\localhost\C$\",
        "CON", "PRN", "AUX", "NUL", "nul", "COM1", "LPT9", "COM¹", "NUL.txt", "NUL:", "::$DATA", ".tar.gz", "\0", "é", "ı", "K",
    ];

    // The null character, which no path can hold, separates the paths
    private static readonly string[] Examples =
    [
        "", ".", "..", "/", "a", "a/b/c", "a/../b", "/a/b/", "/a//b", "test/a.tar.gz", "...", "a/...", "a/..b", ".gitignore", "a.", "a ", "a. .",
        @"C:\a\b", @"C:\", "C:", "C:a", "C:/a/../b", @"C:\a..\b", @"C:\a.\b", @"c:\A", @"\a", @"\\server\share", @"\\server\share\a", @"\\server\share\..\a", @"\\server\..\a", @"\\",
        @"\\?\C:\a", @"\\?\C:\a.", @"\\?\C:\a ", @"\\?\C:\a.\b", @"\\?\C:\a\...", @"\\?\C:\a\..\..\b", @"\\?\C:", @"\\?\C:\", "//?/C:/a", @"\??\C:\a", @"\\?/C:\a",
        @"\\?\UNC\server\share\a", @"\\?\UNC\server\share\a.", @"\\?\UNC\?\a", @"\\?\UNC", @"\\?\", @"\\.\", @"\\.\NUL", @"\\.\C:\a\b", @"\\.\COM1", @"\\.\pipe\a",
        @"\\?\Volume{0a5bb9d0-0000-0000-0000-100000000000}\a\b/c\..\d", @"\\?\Volume{x}\", @"\\?\Volume{x}", @"\\?\GLOBALROOT\Device\HarddiskVolume1\a",
        "NUL", "NUL.txt", @"C:\logs\NUL", @"C:\logs\nul ", @"C:\logs\NUL:", @"C:\logs\COM1", @"C:\NUL\a", @"C:\logs\CON.txt", "logs/NUL", @"\\?\C:\logs\NUL", @"\\server\share\NUL", @"C:\a:b", @"C:\file.txt:stream",
        "C:\\a\0C:\\A", "C:\\\0a\\b", "/a/b\0c", "/a/b\0../bc", "/\0a", "a\0/b", "C:\\a\0D:\\b", "C:\\a\0NUL", @"\\?\C:\a." + "\0b", @"\\?\Volume{x}\a" + "\0..\\b", "a\0a.", "a.b.c\0.d", "a\0..", "a\0C:b",
        @"\\?", @"\\.", @"\\?a", @"@:\a..\b", "@:", @"@:\NUL", @"@:\a\NUL", @"C:\a\....txt", @"C:\a\. .txt", @"\\?\C:\a.\....txt", @"\\?\@:\a", "//?/UNC/?/ ", @"\\.\C:\a \b", @"\\.\C:\a \", @"\\.\C:\a", "//?/Volume{x}/a.", @"\\server.a\share.b",
    ];

    [FuzzTarget("fullpath-frompath")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void FromPath(string text)
    {
        if (!TryCreate(text, out var path) || path.IsEmpty)
            return;

        FuzzAssert.Equal(path, FullPath.FromPath(path.Value), "The path is not the same when it is created from its value");

        // An ordinary path cannot spell a name that ends with a dot or a space: Value is then an extended path
        if (!HasShortenedName(path))
        {
            FuzzAssert.Equal(path, FullPath.FromPath(path.RawValue), "The path is not the same when it is created from its raw value");
        }

        // The extension of a name that ends with a dot is empty. A root such as @"\\server\share.a" has an extension, but no name.
        FuzzAssert.True(path.Name.Length is 0 || path.Name == path.NameWithoutExtension + path.Extension || path.Name == path.NameWithoutExtension + ".", $"{path.Name} is not the name without extension and the extension");
        FuzzAssert.False(path.IsChildOf(path), "The path is a child of itself");

        var parent = path.Parent;
        if (!parent.IsEmpty)
        {
            FuzzAssert.True(path.IsChildOf(parent), $"{path.Value} is not a child of {parent.Value}");
            FuzzAssert.False(parent.IsChildOf(path), $"{parent.Value} is a child of {path.Value}");
            FuzzAssert.Equal(parent, FullPath.FromPath(parent.Value), "The parent is not the same when it is created from its value");
            if (path.Name.Length > 0 && IsRelativePath(path.Name) && !HasShortenedName(path))
            {
                FuzzAssert.Equal(path, parent / path.Name, "The path is not its name in its parent");
            }
        }
    }

    [FuzzTarget("fullpath-comparison")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Comparison(string text)
    {
        if (!TryReadTwoPaths(text, out var path1, out var text2) || !TryCreate(text2, out var path2))
            return;

        FuzzAssert.Equal(path1 == path2, path1.CompareTo(path2) is 0, "CompareTo and Equals do not agree");
        FuzzAssert.Equal(Math.Sign(path1.CompareTo(path2)), -Math.Sign(path2.CompareTo(path1)), "CompareTo is not antisymmetric");
        foreach (var ignoreCase in new[] { true, false })
        {
            FuzzAssert.Equal(path1.Equals(path2, ignoreCase), path1.CompareTo(path2, ignoreCase) is 0, "CompareTo and Equals do not agree");
            if (path1.Equals(path2, ignoreCase))
            {
                FuzzAssert.Equal(path1.GetHashCode(ignoreCase), path2.GetHashCode(ignoreCase), "Equal paths have different hash codes");
            }
        }
    }

    [FuzzTarget("fullpath-combine")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Combine(string text)
    {
        if (!TryReadTwoPaths(text, out var root, out var relativePath) || root.IsEmpty || CanHaveShortName(relativePath))
            return;

        FullPath path;
        try
        {
            path = root / relativePath;
        }
        catch (Exception ex) when (IsInvalidPath(ex))
        {
            return;
        }

        FuzzAssert.Equal(path, FullPath.Combine(root, [relativePath]), "The overloads of Combine do not agree");
        FuzzAssert.Equal(IsChildOf(path, root), path.IsChildOf(root), $"IsChildOf is not valid: {path.Value} in {root.Value}");

        var pathFromRoot = path.MakePathRelativeTo(root);
        FuzzAssert.Equal(path == root, pathFromRoot is ".", $"{pathFromRoot} is not the path of {path.Value} in {root.Value}");

        // The path of a root from one of its folders adds a separator to a volume: @"\\?\C:" is the volume, and not its root folder
        if (path.Name.Length > 0 && IsRelativePath(pathFromRoot) && !HasShortenedName(path))
        {
            FuzzAssert.Equal(path, root / pathFromRoot, $"{pathFromRoot} is not the path of {path.Value} in {root.Value}");
        }
    }

    [FuzzTarget("fullpath-extension")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void WithExtension(byte count, string text)
    {
        if (!TryReadTwoPaths(text, out var path, out var extension) || path.Name.Length is 0)
            return;

        var extensionCount = (count % 4) + 1;
        AssertSameFolder(path, path.WithExtension(null, extensionCount));
        if (extension.AsSpan().IndexOfAny('/', '\\', '\0') < 0)
        {
            AssertSameFolder(path, path.WithExtension(extension, extensionCount));
        }

        static void AssertSameFolder(FullPath path, FullPath result)
        {
            // A name such as ".gitignore" is an extension without a name, so its folder remains
            if (path.Name is ['.', ..] && result == path.Parent)
                return;

            // @"\\?\UNC\?" has no server
            if (OperatingSystem.IsWindows() && path.RawValue.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                return;

            FuzzAssert.Equal(path.Parent, result.Parent, $"The folder of {path.Value} changes: {result.Value}");
        }
    }

    [FuzzTarget("fullpath-json")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void Json(ReadOnlySpan<byte> json)
    {
        if (OperatingSystem.IsWindows() && (json.Contains((byte)'~') || json.IndexOf("\\u007"u8) >= 0))
            return;

        try
        {
            var path = JsonSerializer.Deserialize<FullPath>(json);
            FuzzAssert.Equal(path, JsonSerializer.Deserialize<FullPath>(JsonSerializer.SerializeToUtf8Bytes(path)), "The path is not the same after a round trip");
        }
        catch (JsonException)
        {
        }

        try
        {
            var paths = JsonSerializer.Deserialize<Dictionary<FullPath, int>>(json);
            var result = JsonSerializer.Deserialize<Dictionary<FullPath, int>>(JsonSerializer.SerializeToUtf8Bytes(paths));
            FuzzAssert.Equal(paths?.Count, result?.Count, "The number of paths is not the same after a round trip");
            foreach (var (path, value) in paths ?? [])
            {
                FuzzAssert.Equal(value, result![path], "The value of a path is not the same after a round trip");
            }
        }
        catch (JsonException)
        {
        }
    }

    private static readonly string[] JsonTokens = ["{", "}", "\"", ":1", ",", "null", "\\\\", "\\u0000", "\\ud800", "[", "]"];

    private static bool TryCreate(string text, out FullPath path)
    {
        if (CanHaveShortName(text))
        {
            path = default;
            return false;
        }

        try
        {
            path = FullPath.FromPath(text);
            return true;
        }
        catch (Exception ex) when (IsInvalidPath(ex))
        {
            path = default;
            return false;
        }
    }

    private static bool TryReadTwoPaths(string text, out FullPath path, out string otherText)
    {
        var separator = text.IndexOf('\0', StringComparison.Ordinal);
        otherText = separator < 0 ? "" : text[(separator + 1)..];
        return TryCreate(separator < 0 ? text : text[..separator], out path);
    }

    /// <summary>Indicates whether <see cref="Path.GetFullPath(string)"/> can expand a short name. It corrupts some device paths: <c>\\.\Xaaa~\b</c> becomes <c>\\.\\\\\b</c>.</summary>
    private static bool CanHaveShortName(string path) => OperatingSystem.IsWindows() && path.Contains('~', StringComparison.Ordinal);

    private static bool IsInvalidPath(Exception exception) => exception is ArgumentException or PathTooLongException;

    /// <summary>Indicates whether the path has a name that Windows shortens in an ordinary path.</summary>
    private static bool HasShortenedName(FullPath path)
    {
        var value = path.RawValue;
        return OperatingSystem.IsWindows() && value.Split('\\').Any(name => name is [.., '.' or ' ']) && Path.GetFullPath(value) != value;
    }

    /// <summary>Indicates whether <see cref="Path.Combine(string, string)"/> keeps its first argument. On Windows, <c>a:b</c> is a path of the drive A.</summary>
    private static bool IsRelativePath(string path) => !Path.IsPathRooted(path);

    /// <summary>Compares the paths segment by segment.</summary>
    private static bool IsChildOf(FullPath path, FullPath root)
    {
        var pathSegments = GetSegments(path);
        var rootSegments = GetSegments(root);
        return pathSegments.Count > rootSegments.Count
            && pathSegments.Take(rootSegments.Count).SequenceEqual(rootSegments, FullPathComparer.Default.IsCaseSensitive ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

        static List<string> GetSegments(FullPath path)
        {
            // The separators at the start distinguish @"\\C:\a" from @"C:\a"
            var value = path.RawValue;
            var rootLength = value.Length - value.AsSpan().TrimStart(Path.DirectorySeparatorChar).Length;
            return [value[..rootLength], .. value.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries)];
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds() => Examples.Select((text, index) => FuzzSeed.FromText("example-" + index.ToString(CultureInfo.InvariantCulture), text));

    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds()
    {
        yield return FuzzSeed.FromText("null", "null");
        yield return FuzzSeed.FromText("number", "42");
        yield return FuzzSeed.FromText("invalid-character", "\"a\\u0000b\"");
        yield return FuzzSeed.FromText("invalid-key", "{\"a\\u0000b\":1}");
        yield return FuzzSeed.FromText("unpaired-surrogate", "\"\\ud800\"");
        yield return FuzzSeed.FromText("unpaired-surrogate-key", "{\"\\ud800\":1}");
        foreach (var (index, text) in Examples.Index())
        {
            var name = "example-" + index.ToString(CultureInfo.InvariantCulture);
            yield return FuzzSeed.FromText(name, JsonSerializer.Serialize(text));
            yield return FuzzSeed.FromText("key-" + name, JsonSerializer.Serialize(new Dictionary<string, int>(StringComparer.Ordinal) { [text] = index }));
        }
    }
}
