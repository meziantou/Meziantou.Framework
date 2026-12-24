namespace Meziantou.Framework;

/// <summary>Reads the files that describe the users and the groups of a Unix system.</summary>
internal static class UnixUserDatabase
{
    // The default of the kernel, which almost no system changes (/proc/sys/kernel/overflowuid)
    private const uint OverflowUserId = 65534;

    /// <summary>Tells whether a group is the private group of a user, according to <c>/etc/passwd</c> and <c>/etc/group</c>.</summary>
    /// <returns><see langword="false"/> when the group has another member, or when the files do not describe the user or the group.</returns>
    public static bool IsPrivateGroup(uint groupId, uint userId)
    {
        try
        {
            return IsPrivateGroup(groupId, userId, File.ReadLines("/etc/passwd"), File.ReadLines("/etc/group"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Tells whether the owner of a file is a user of the user namespace of the process, according to <c>/proc/self/uid_map</c>.</summary>
    /// <remarks>
    /// The files of the users who have no identifier in the namespace, which can include root, all belong to the overflow user (65534). A
    /// rootless container often has a user with this identifier too (<c>nobody</c>). The owner is then ambiguous, and it is not a mapped user.
    /// </remarks>
    public static bool IsMappedUser(uint userId)
    {
        try
        {
            return IsMappedUser(userId, File.ReadLines("/proc/self/uid_map"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not Linux, a kernel without the user namespaces, or a sandbox without /proc
            return !OperatingSystem.IsLinux() || userId != OverflowUserId;
        }
    }

    internal static bool IsPrivateGroup(uint groupId, uint userId, IEnumerable<string> passwd, IEnumerable<string> group)
    {
        // name:password:uid:gid:description:home:shell
        string? userName = null;
        foreach (var line in passwd)
        {
            if (IsCommentOrEmpty(line))
                continue;

            // A line that cannot be read can describe a member of the group, such as the lines that include the users of NIS ("+::::::")
            var fields = line.Split(':');
            if (fields.Length < 4 || !TryParseId(fields[2], out var entryUserId) || !TryParseId(fields[3], out var entryGroupId))
                return false;

            if (entryGroupId != groupId)
                continue;

            if (entryUserId != userId)
                return false;

            // Several names can share the identifier of the user
            userName ??= fields[0];
        }

        if (string.IsNullOrEmpty(userName))
            return false;

        // name:password:gid:member1,member2
        var found = false;
        foreach (var line in group)
        {
            if (IsCommentOrEmpty(line))
                continue;

            var fields = line.Split(':');
            if (fields.Length < 4 || !TryParseId(fields[2], out var entryGroupId))
                return false;

            if (entryGroupId != groupId)
                continue;

            found = true;
            foreach (var member in fields[3].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (member != userName)
                    return false;
            }
        }

        return found;
    }

    internal static bool IsMappedUser(uint userId, IEnumerable<string> userIdMap)
    {
        // Each line is a range: the first identifier in the namespace, the first one in the parent namespace, and the length
        var isInRange = false;
        var mappedUserCount = 0ul;
        foreach (var line in userIdMap)
        {
            var fields = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length is not 3 || !TryParseId(fields[0], out var start) || !TryParseId(fields[2], out var length))
                continue;

            isInRange |= userId >= start && userId - start < length;
            mappedUserCount += length;
        }

        // The ranges do not overlap. Only a namespace with every identifier, such as the initial one, never uses the overflow user for
        // another user (uint.MaxValue is not a valid identifier).
        return isInRange && (userId != OverflowUserId || mappedUserCount >= uint.MaxValue);
    }

    private static bool IsCommentOrEmpty(string line) => string.IsNullOrWhiteSpace(line) || line.StartsWith('#', StringComparison.Ordinal);

    private static bool TryParseId(string value, out uint id) => uint.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out id);
}
