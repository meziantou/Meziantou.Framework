using System.Runtime.CompilerServices;
using System.Text;

namespace System.IO;

// Adapted from dotnet/runtime, licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
// Source: https://github.com/dotnet/runtime/blob/main/src/libraries/Common/src/System/IO/PathInternal.Windows.cs
// Only the members this project needs were kept; the rest of the upstream type was dropped.
internal static partial class PathInternal
{
    // All paths in Win32 ultimately end up becoming a path to a File object in the Windows object manager. Passed in paths get mapped through
    // DosDevice symbolic links in the object tree to actual File objects under \Devices. To illustrate, this is what happens with a typical
    // path "Foo" passed as a filename to any Win32 API:
    //
    //  1. "Foo" is recognized as a relative path and is appended to the current directory (say, "C:\" in our example)
    //  2. "C:\Foo" is prepended with the DosDevice namespace "\??\"
    //  3. CreateFile tries to create an object handle to the requested file "\??\C:\Foo"
    //  4. The Object Manager recognizes the DosDevices prefix and looks
    //      a. First in the current session DosDevices ("\Sessions\1\DosDevices\" for example, mapped network drives go here)
    //      b. If not found in the session, it looks in the Global DosDevices ("\GLOBAL??\")
    //  5. "C:" is found in DosDevices (in our case "\GLOBAL??\C:", which is a symbolic link to "\Device\HarddiskVolume6")
    //  6. The full path is now "\Device\HarddiskVolume6\Foo", "\Device\HarddiskVolume6" is a File object and parsing is handed off
    //      to the registered parsing method for Files
    //  7. The registered open method for File objects is invoked to create the file handle which is then returned
    //
    // There are multiple ways to directly specify a DosDevices path. The final format of "\??\" is one way. It can also be specified
    // as "\\.\" (the most commonly documented way) and "\\?\". If the question mark syntax is used the path will skip normalization
    // (essentially GetFullPathName()) and path length checks.

    // Windows Kernel-Mode Object Manager
    // https://msdn.microsoft.com/en-us/library/windows/hardware/ff565763.aspx
    // https://channel9.msdn.com/Shows/Going+Deep/Windows-NT-Object-Manager
    //
    // Introduction to MS-DOS Device Names
    // https://msdn.microsoft.com/en-us/library/windows/hardware/ff548088.aspx
    //
    // Local and Global MS-DOS Device Names
    // https://msdn.microsoft.com/en-us/library/windows/hardware/ff554302.aspx

    internal const string ExtendedDevicePathPrefix = @"\\?\";
    internal const string UncPathPrefix = @"\\";
    internal const string UncDevicePrefixToInsert = @"?\UNC\";
    internal const string UncExtendedPathPrefix = @"\\?\UNC\";
    internal const string DevicePathPrefix = @"\\.\";
    internal const string NTPathPrefix = @"\??\";

    internal const int MaxShortPath = 260;

    // \\?\, \\.\, \??\
    internal const int DevicePrefixLength = 4;

    /// <summary>Returns true if the given character is a valid drive letter</summary>
    internal static bool IsValidDriveChar(char value)
    {
        return value is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');
    }

    /// <summary>
    /// Same as <see cref="Path.GetFullPath(string)"/>, but it also normalizes the extended paths, and it never loses the
    /// folder of a file that has the name of a device.
    /// </summary>
    internal static string GetFullPath(string path)
    {
        // Both the Win32 spelling (@"\\?\") and the NT one (@"\??\") are extended paths, and the reparse point of a
        // symbolic link stores its absolute target in the NT form, so both of them reach this method.
        var isExtended = IsExtended(path);
        if (isExtended || (IsDevice(path) && path[2] == '?'))
        {
            // Path.GetFullPath does not normalize an extended path
            path = NormalizeExtendedPath(path);

            // The path names a device namespace that has no ordinary spelling, such as @"\\?\Volume{...}\dir"
            if (IsDevice(path))
                return isExtended ? path : NormalizeExtendedPath(path.TrimEnd('.', ' '));

            // A name that ends with a dot or a space only exists in an extended path: Path.GetFullPath would return the
            // path of another file. "//?/" is not an extended path for Windows, which normalizes it.
            if (isExtended && IsChangedByWindowsNormalization(path))
                return path;
        }

        var fullPath = Path.GetFullPath(path);
        if (IsDevice(fullPath))
        {
            // Windows converts @"C:\logs\NUL" to @"\\.\NUL". A path with a folder names a file of this folder, so only the
            // folder is normalized. "NUL" alone is the device, and @"\\." is the device prefix without its last separator.
            var nameIndex = path.AsSpan().LastIndexOfAny('\\', '/') + 1;
            if (nameIndex > 0 && !IsDevice(path) && !IsDevice(path + '\\'))
            {
                // The separator at the end is lost when the folder needs an extended path, such as @"1:\a\"
                var folder = GetFullPath(path[..nameIndex]);
                return string.Concat(folder, folder is [.., '\\'] ? "" : "\\", path.AsSpan(nameIndex).TrimEnd(". "));
            }

            // Windows normalizes @"\\.\C:\a \" to itself, and @"\\.\C:\a " to @"\\.\C:\a". Only an extended path names the folder
            // whatever is appended to it or removed from it.
            return HasSegmentThatEndsWithPeriodOrSpace(fullPath, DevicePrefixLength) ? NormalizeExtendedPath(fullPath) : fullPath;
        }

        // Windows accepts any character as a drive, but .NET considers that @"1:\a" is a relative path
        if (!Path.IsPathFullyQualified(fullPath))
            return NormalizeExtendedPath(ExtendedDevicePathPrefix + fullPath);

        // Path.GetFullPath keeps the "." and ".." segments, and the empty ones, in the name of the server and of the share
        if (fullPath.StartsWith(UncPathPrefix, StringComparison.Ordinal))
            return NormalizeExtendedPath(EnsureExtendedPrefix(fullPath));

        return fullPath;
    }

    /// <summary>
    /// Resolves the <c>.</c> and <c>..</c> segments of a path that has a device prefix, without going above its root, and
    /// removes the prefix when the path has an ordinary spelling (a drive or a UNC path).
    /// </summary>
    internal static string NormalizeExtendedPath(string path)
    {
        if (path.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("Null character in path.", nameof(path));

        var segments = new List<Range>();
        var minimumCount = 0;
        for (var index = DevicePrefixLength; index < path.Length;)
        {
            var length = path.AsSpan(index).IndexOfAny('\\', '/');
            var segment = length < 0 ? index..path.Length : index..(index + length);
            index = segment.End.Value + 1;
            switch (path.AsSpan(segment))
            {
                case "" or ".":
                    break;

                case "..":
                    if (segments.Count > minimumCount)
                    {
                        segments.RemoveAt(segments.Count - 1);
                    }

                    break;

                default:
                    segments.Add(segment);
                    if (minimumCount is 0)
                    {
                        // The server and the share are a part of the root of a UNC path
                        minimumCount = path.AsSpan(segment).Equals("UNC", StringComparison.OrdinalIgnoreCase) ? 3 : 1;
                    }

                    break;
            }
        }

        if (segments.Count is 0)
            return ExtendedDevicePathPrefix;

        var root = path.AsSpan(segments[0]);
        var hasSeparatorAfterRoot = segments[0].End.Value < path.Length;
        var builder = new StringBuilder(path.Length);
        if (hasSeparatorAfterRoot && root is [var drive, ':'] && IsValidDriveChar(drive))
        {
            builder.Append(root).Append('\\');
        }
        else if (hasSeparatorAfterRoot && minimumCount is 3 && segments.Count > 1 && path.AsSpan(segments[1]) is not "?")
        {
            // Dropping the prefix would leave the relative path @"UNC\server\share"
            builder.Append(UncPathPrefix);
        }
        else
        {
            builder.Append(ExtendedDevicePathPrefix).Append(root);
            if (hasSeparatorAfterRoot)
            {
                builder.Append('\\');
            }
        }

        for (var i = 1; i < segments.Count; i++)
        {
            if (i > 1)
            {
                builder.Append('\\');
            }

            builder.Append(path.AsSpan(segments[i]));
        }

        return builder.ToString();
    }

    /// <summary>
    /// Indicates whether a segment of the normalized path ends with a dot or a space that Windows removes. Such a path is
    /// valid: it comes from an extended path, a <see cref="FileSystemInfo"/>, or the parent of an ordinary path, because
    /// Windows keeps the two dots of <c>C:\a..\b</c> and not the ones of <c>C:\a..</c>.
    /// </summary>
    internal static bool IsChangedByWindowsNormalization(string path)
    {
        // The rules depend on the position of the segment and on the version of Windows, so Windows has the last word
        return HasSegmentThatEndsWithPeriodOrSpace(path, startIndex: 0) && Path.GetFullPath(path) != path;
    }

    private static bool HasSegmentThatEndsWithPeriodOrSpace(string path, int startIndex)
    {
        var remaining = path.AsSpan(startIndex);
        while (!remaining.IsEmpty)
        {
            var separatorIndex = remaining.IndexOf('\\');
            var segment = separatorIndex < 0 ? remaining : remaining[..separatorIndex];
            if (segment is [.., '.' or ' '])
                return true;

            if (separatorIndex < 0)
                break;

            remaining = remaining[(separatorIndex + 1)..];
        }

        return false;
    }

    private static bool EndsWithPeriodOrSpace(string path)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        var c = path[^1];
        return c is ' ' or '.';
    }

    /// <summary>
    /// Adds the extended path prefix (\\?\) if not already a device path, IF the path is not relative,
    /// AND the path is more than 259 characters. (> MAX_PATH + null). This will also insert the extended
    /// prefix if the path ends with a period or a space. Trailing periods and spaces are normally eaten
    /// away from paths during normalization, but if we see such a path at this point it should be
    /// normalized and has retained the final characters. (Typically from one of the *Info classes)
    /// </summary>
    [return: NotNullIfNotNull(nameof(path))]
    internal static string? EnsureExtendedPrefixIfNeeded(string? path)
    {
        if (path is not null && (path.Length >= MaxShortPath || EndsWithPeriodOrSpace(path)))
        {
            return EnsureExtendedPrefix(path);
        }
        else
        {
            return path;
        }
    }

    /// <summary>Adds the extended path prefix (\\?\) if not relative or already a device path.</summary>
    internal static string EnsureExtendedPrefix(string path)
    {
        // Putting the extended prefix on the path changes the processing of the path. It won't get normalized, which
        // means adding to relative paths will prevent them from getting the appropriate current directory inserted.

        // If it already has some variant of a device path (\??\, \\?\, \\.\, //./, etc.) we don't need to change it
        // as it is either correct or we will be changing the behavior. When/if Windows supports long paths implicitly
        // in the future we wouldn't want normalization to come back and break existing code.

        // In any case, all internal usages should be hitting normalize path (Path.GetFullPath) before they hit this
        // shimming method. (Or making a change that doesn't impact normalization, such as adding a filename to a
        // normalized base path.)
        if (IsPartiallyQualified(path) || IsDevice(path))
            return path;

        // Given \\server\share in longpath becomes \\?\UNC\server\share
        if (path.StartsWith(UncPathPrefix, StringComparison.OrdinalIgnoreCase))
            return path.Insert(2, UncDevicePrefixToInsert);

        return ExtendedDevicePathPrefix + path;
    }

    /// <summary>Returns true if the path uses any of the DOS device path syntaxes. ("\\.\", "\\?\", or "\??\")</summary>
    internal static bool IsDevice(string path)
    {
        // If the path begins with any two separators is will be recognized and normalized and prepped with
        // "\??\" for internal usage correctly. "\??\" is recognized and handled, "/??/" is not.
        return IsExtended(path)
            ||
            (
                path.Length >= DevicePrefixLength
                && IsDirectorySeparator(path[0])
                && IsDirectorySeparator(path[1])
                && (path[2] == '.' || path[2] == '?')
                && IsDirectorySeparator(path[3])
            );
    }

    /// <summary>
    /// Returns true if the path uses the canonical form of extended syntax ("\\?\" or "\??\"). If the
    /// path matches exactly (cannot use alternate directory separators) Windows will skip normalization
    /// and path length checks.
    /// </summary>
    internal static bool IsExtended(string path)
    {
        // While paths like "//?/C:/" will work, they're treated the same as "\\.\" paths.
        // Skipping of normalization will *only* occur if back slashes ('\') are used.
        return path.Length >= DevicePrefixLength
            && path[0] == '\\'
            && (path[1] == '\\' || path[1] == '?')
            && path[2] == '?'
            && path[3] == '\\';
    }

    /// <summary>
    /// Returns true if the path specified is relative to the current drive or working directory.
    /// Returns false if the path is fixed to a specific drive or UNC path.  This method does no
    /// validation of the path (URIs will be returned as relative as a result).
    /// </summary>
    /// <remarks>
    /// Handles paths that use the alternate directory separator.  It is a frequent mistake to
    /// assume that rooted paths (Path.IsPathRooted) are not relative.  This isn't the case.
    /// "C:a" is drive relative- meaning that it will be resolved against the current directory
    /// for C: (rooted, but relative). "C:\a" is rooted and not relative (the current directory
    /// will not be used to modify the path).
    /// </remarks>
    internal static bool IsPartiallyQualified(ReadOnlySpan<char> path)
    {
        if (path.Length < 2)
        {
            // It isn't fixed, it must be relative.  There is no way to specify a fixed
            // path with one character (or less).
            return true;
        }

        if (IsDirectorySeparator(path[0]))
        {
            // There is no valid way to specify a relative path with two initial slashes or
            // \? as ? isn't valid for drive relative paths and \??\ is equivalent to \\?\
            return !(path[1] == '?' || IsDirectorySeparator(path[1]));
        }

        // The only way to specify a fixed path that doesn't begin with two slashes
        // is the drive, colon, slash format- i.e. C:\
        return !((path.Length >= 3)
            && (path[1] == Path.VolumeSeparatorChar)
            && IsDirectorySeparator(path[2])
            // To match old behavior we'll check the drive character for validity as the path is technically
            // not qualified if you don't have a valid drive. "=:\" is the "=" file's default data stream.
            && IsValidDriveChar(path[0]));
    }

    /// <summary>True if the given character is a directory separator.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static bool IsDirectorySeparator(char c)
    {
        return c == Path.DirectorySeparatorChar || c == Path.AltDirectorySeparatorChar;
    }
}
