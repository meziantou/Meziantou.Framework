using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.TemporaryDirectoryFuzz;

/// <summary>
/// The relative paths given to <c>TemporaryDirectory</c> and <c>TemporaryFile</c>, and the files that tell whether another user can
/// replace a temporary directory. The targets only compute paths: they do not create any file.
/// </summary>
public static class TemporaryDirectoryFuzzTargets
{
    private const uint UserId = 1000;
    private const uint GroupId = 1000;

    private static readonly FullPath Directory = FullPath.GetTempPath() / "MezTF" / "20261224_000000_unique";

    private static readonly string[] Paths =
    [
        "custom.txt", "sub/custom.txt", "../x", "a/../../x", "..", ".", "a/..", "a/../x.txt", "../../escape.txt", "../20261224_000000_unique/x", "../20261224_000000_unique2/x",
        "sub/NUL/x.txt", "NUL", "NUL.txt", "dir./x", "...", ".. /x", "a\\..\\..\\x", "/rooted", "C:\\x", "C:x", "a:b", "\\\\?\\C:\\x", "a//b/", "a\0b",
        "\\\\?\\" + Directory.RawValue, "\\\\?\\" + Directory.RawValue + "\\x.txt", "\\\\?\\" + Directory.RawValue + "\\..\\x.txt", "\\??\\" + Directory.RawValue + "\\x.txt", "\\\\.\\" + Directory.RawValue + "\\x.txt", "\\??\\UNC\\server\\share..\\", "//?/" + Directory.RawValue + "/x.txt",
        "\\\\?\\\\" + Directory.RawValue + "\\x.txt", "\\\\?\\" + Directory.RawValue + "\\NUL", "\\\\.\\" + Directory.RawValue + "\\a \\", "//?/^:/../" + Directory.RawValue + "\\ \\x", "\\\\?/" + Directory.RawValue + "..\\/",
        " ../", "..../", "\\ \\", ".\\C:/x",
    ];

    private static readonly string[] PathTokens = ["/", "\\", "..", ".", "../", "..\\", "NUL", "CON", ":", "C:", "\\\\?\\", "\\\\.\\", " ", "\0", "20261224_000000_unique", "MezTF"];

    // The lines of /etc/passwd, a null character, then the lines of /etc/group
    private static readonly string[] UserDatabases =
    [
        "root:x:0:0:root:/root:/bin/bash\nbob:x:1000:1000:Bob,,,:/home/bob:/bin/bash\nalice:x:1001:1001::/home/alice:/bin/sh\0root:x:0:\nsudo:x:27:bob\nbob:x:1000:\nalice:x:1001:bob",
        "bob:x:1000:1000::/:\0bob:x:1000:bob",
        "bob:x:1000:1000::/:\0bob:x:1000:bob,alice",
        "bob:x:1000:1000::/:\nalice:x:1001:1000::/:\0bob:x:1000:",
        "bob:x:1000:100::/:\0users:x:100:",
        "# comment\nbob:x:1000:1000::/:\n+::::::\0bob:x:1000:",
        "",
    ];

    private static readonly string[] UserDatabaseTokens = [":", "\n", "\0", ",", "x", "#", "+", "+::::::", "1000", "1001", "0", "bob", "alice", "bob:x:1000:1000::/:", "bob:x:1000:", " "];

    private static readonly string[] UserIdMaps =
    [
        "         0          0 4294967295", "      1000       1000          1", "0 1000 1\n1 100000 65536", "0 1 1000\n1000 0 1\n1001 1001 64536", "0 1 1000\n1000 0 4294966295", "", "4294967295 0 4294967295",
        "0 0", "a b c",
    ];

    private static readonly string[] UserIdMapTokens = [" ", "\n", "0", "1", "1000", "65534", "65536", "4294967295", "4294967296"];

    /// <summary>A relative path resolves inside the directory, or is rejected.</summary>
    [FuzzTarget("temporary-directory-relative-path", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetPathSeeds))]
    [FuzzDictionary(nameof(PathTokens))]
    internal static void RelativePath(string relativePath)
    {
        // Path.GetFullPath corrupts some paths when it expands the short names: "J:\~" becomes "\\\~" when the drive does not exist
        if (OperatingSystem.IsWindows() && Path.IsPathRooted(relativePath) && relativePath.Contains('~', StringComparison.Ordinal))
            return;

        var combinedPath = Path.Combine(Directory.RawValue, relativePath);
        string expected;
        try
        {
            expected = Path.GetFullPath(combinedPath);
        }
        catch (ArgumentException)
        {
            // A null character
            FuzzAssert.True(Resolve(relativePath, allowDirectory: true) is null, $"{FuzzText.Escape(relativePath)} is accepted");
            return;
        }

        var file = Resolve(relativePath, allowDirectory: false);
        var directory = Resolve(relativePath, allowDirectory: true);
        FuzzAssert.True(file is null || file == directory, $"{FuzzText.Escape(relativePath)} gives two paths");
        if (directory is not null)
        {
            // The path given to the file APIs. Windows does not change an extended path.
            var value = directory.Value.Value;
            if (OperatingSystem.IsWindows() && value.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                value = value[4..];
            }
            else
            {
                FuzzAssert.Equal(value, Path.GetFullPath(value), $"{FuzzText.Escape(relativePath)} gives a path that is not normalized");
            }

            FuzzAssert.False(value.Split(Path.DirectorySeparatorChar).Any(segment => segment is "." or ".."), $"{FuzzText.Escape(relativePath)} gives a path that is not normalized: {FuzzText.Escape(value)}");
            FuzzAssert.True(GetDepth(value) >= 0, $"{FuzzText.Escape(relativePath)} gives a path outside the directory: {FuzzText.Escape(value)}");
        }

        if (OperatingSystem.IsWindows())
        {
            if (combinedPath.StartsWith(@"\\?\", StringComparison.Ordinal) || combinedPath.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                expected = ResolveExtendedPath(expected);
            }
            else if (expected.StartsWith(@"\\.\", StringComparison.Ordinal) && !Path.GetFullPath(combinedPath + "x").StartsWith(@"\\.\", StringComparison.Ordinal))
            {
                // Windows gives the device "\\.\NUL" for "C:\dir\NUL", and FullPath gives the file of the folder
                expected = Path.GetFullPath(combinedPath[..(combinedPath.LastIndexOfAny(['\\', '/']) + 1)] + "x");
            }
            else if (expected.StartsWith(@"\\.\", StringComparison.Ordinal) || expected.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                // "\\.\C:\dir\file" and "//?/C:/dir/file" name the file "C:\dir\file", but FullPath only gives the ordinary path of some of these paths. The checks above are enough.
                return;
            }
        }

        var depth = GetDepth(expected);
        FuzzAssert.Equal(depth > 0, file is not null, $"{FuzzText.Escape(relativePath)} resolves to {FuzzText.Escape(expected)}, and gives the file {FuzzText.Escape(file?.RawValue ?? "(null)")}");
        FuzzAssert.Equal(depth >= 0, directory is not null, $"{FuzzText.Escape(relativePath)} resolves to {FuzzText.Escape(expected)}, and gives the path {FuzzText.Escape(directory?.RawValue ?? "(null)")}");
    }

    /// <summary>Resolves the segments of an extended path, such as <c>\\?\C:\dir\..</c>, and removes its prefix. <see cref="Path.GetFullPath(string)"/> returns these paths unchanged.</summary>
    private static string ResolveExtendedPath(string path)
    {
        var segments = new List<string>();
        foreach (var segment in path[4..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "..")
            {
                // The first segment is the root
                if (segments.Count > 1)
                {
                    segments.RemoveAt(segments.Count - 1);
                }
            }
            else if (segment is not ".")
            {
                segments.Add(segment);
            }
        }

        return string.Join('\\', segments);
    }

    /// <summary>Returns the number of segments below the directory, or -1 when the path is outside the directory. It does not use <see cref="FullPath.IsChildOf"/>.</summary>
    private static int GetDepth(string path)
    {
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var root = Directory.RawValue.Split(Path.DirectorySeparatorChar);
        var segments = Path.TrimEndingDirectorySeparator(path).Split(Path.DirectorySeparatorChar);
        return segments.Take(root.Length).SequenceEqual(root, comparer) ? segments.Length - root.Length : -1;
    }

    /// <summary>A group is private only when no line describes another member.</summary>
    [FuzzTarget("temporary-directory-private-group", MaxLength = 1024)]
    [FuzzSeedSource(nameof(GetUserDatabaseSeeds))]
    [FuzzDictionary(nameof(UserDatabaseTokens))]
    internal static void PrivateGroup(string text)
    {
        var separator = text.IndexOf('\0', StringComparison.Ordinal);
        string[] passwd = (separator < 0 ? text : text[..separator]).Split('\n');
        string[] group = separator < 0 ? [] : text[(separator + 1)..].Split('\n');
        if (!UnixUserDatabase.IsPrivateGroup(GroupId, UserId, passwd, group))
            return;

        // The user and the group are described
        FuzzAssert.True(passwd.Any(line => line.Split(':') is [_, _, var userId, var groupId, ..] && IsId(userId, UserId) && IsId(groupId, GroupId)), $"The user is not in {FuzzText.Escape(text)}");
        FuzzAssert.True(group.Any(line => line.Split(':') is [_, _, var groupId, ..] && IsId(groupId, GroupId)), $"The group is not in {FuzzText.Escape(text)}");

        // No other user has this primary group
        FuzzAssert.False(passwd.Any(line => !line.StartsWith('#', StringComparison.Ordinal) && line.Split(':') is [_, _, var userId, var groupId, ..] && IsId(groupId, GroupId) && !IsId(userId, UserId)), $"Another user is in the group in {FuzzText.Escape(text)}");

        // The order of the lines does not matter when the user has a single name
        if (passwd.Count(line => line.Split(':') is [_, _, var userId, ..] && IsId(userId, UserId)) is 1)
        {
            FuzzAssert.True(UnixUserDatabase.IsPrivateGroup(GroupId, UserId, passwd.Reverse(), group.Reverse()), $"The order of the lines matters in {FuzzText.Escape(text)}");
        }

        // Adding a member, or a line that cannot be read, makes the group shared. The name of the member is longer than the text, so it is
        // not a name of the current user.
        var otherUserName = new string('m', text.Length + 1);
        FuzzAssert.False(UnixUserDatabase.IsPrivateGroup(GroupId, UserId, [.. passwd, "mallory:x:1001:1000::/:"], group), $"A user is ignored after {FuzzText.Escape(text)}");
        FuzzAssert.False(UnixUserDatabase.IsPrivateGroup(GroupId, UserId, passwd, [.. group, "shared:x:1000:" + otherUserName]), $"A member is ignored after {FuzzText.Escape(text)}");
        FuzzAssert.False(UnixUserDatabase.IsPrivateGroup(GroupId, UserId, [.. passwd, "+::::::"], group), $"A line of the users is ignored after {FuzzText.Escape(text)}");
        FuzzAssert.False(UnixUserDatabase.IsPrivateGroup(GroupId, UserId, passwd, [.. group, "+:::"]), $"A line of the groups is ignored after {FuzzText.Escape(text)}");
    }

    /// <summary>A user is mapped when a range of the map contains its identifier, and when no other user can have this identifier.</summary>
    [FuzzTarget("temporary-directory-uid-map", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetUserIdMapSeeds))]
    [FuzzDictionary(nameof(UserIdMapTokens))]
    internal static void UserIdMap(uint userId, string text)
    {
        var lines = text.Split('\n');
        var isInRange = false;
        var total = UInt128.Zero;
        foreach (var line in lines)
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length is 3 && TryParse(fields[0], out var start) && TryParse(fields[2], out var length))
            {
                // In 64 bits, the end of the range does not overflow
                isInRange |= userId >= start && userId < start + length;
                total += length;
            }
        }

        // The kernel gives the identifier 65534 to the users that the map does not have
        var expected = isInRange && (userId is not 65534 || total >= uint.MaxValue);
        FuzzAssert.Equal(expected, UnixUserDatabase.IsMappedUser(userId, lines), $"User {userId.ToString(CultureInfo.InvariantCulture)} in {FuzzText.Escape(text)}");

        static bool TryParse(string value, out ulong result) => ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out result) && result <= uint.MaxValue;
    }

    private static bool IsId(string value, uint id) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var result) && result == id;

    private static FullPath? Resolve(string relativePath, bool allowDirectory)
    {
        try
        {
            return TemporaryPaths.GetPathInDirectory(Directory, relativePath, allowDirectory, nameof(relativePath));
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPathSeeds() => Paths.Select((path, index) => FuzzSeed.FromText(GetName(index), [], path));

    private static IEnumerable<(string Name, byte[] Data)> GetUserDatabaseSeeds() => UserDatabases.Select((text, index) => FuzzSeed.FromText(GetName(index), [], text));

    private static IEnumerable<(string Name, byte[] Data)> GetUserIdMapSeeds() => UserIdMaps.SelectMany((text, index) => new[] { 0u, 1000u, 65534u, uint.MaxValue }.Select(userId => FuzzSeed.FromText(GetName(index) + "-" + userId.ToString(CultureInfo.InvariantCulture), BitConverter.GetBytes(userId), text)));

    private static string GetName(int index) => string.Create(CultureInfo.InvariantCulture, $"example-{index}");
}
