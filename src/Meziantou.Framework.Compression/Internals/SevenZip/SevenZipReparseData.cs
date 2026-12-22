using System.Buffers.Binary;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>
/// Reads the target of a link from its reparse data (REPARSE_DATA_BUFFER of Windows), which 7-Zip stores as the content of
/// the links it archives on Windows.
/// </summary>
internal static class SevenZipReparseData
{
    // https://learn.microsoft.com/en-us/openspecs/windows_protocols/ms-fscc/c8e77b37-3909-4fe6-a4ea-2b9d423b1ee4
    private const uint MountPointTag = 0xA0000003;
    private const uint SymbolicLinkTag = 0xA000000C;
    private const uint LinuxSymbolicLinkTag = 0xA000001D;

    private const int HeaderSize = 8;

    /// <summary>The largest size of the reparse data of a file (MAXIMUM_REPARSE_DATA_BUFFER_SIZE).</summary>
    public const int MaxLength = 16 * 1024;

    /// <summary>Gets the target of a symbolic link or of a mount point, with <c>/</c> separators.</summary>
    /// <returns>The target, or <see langword="null"/> when the data are not the ones of a link.</returns>
    public static string? GetLinkTarget(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize || data.Length > MaxLength)
            return null;

        var tag = BinaryPrimitives.ReadUInt32LittleEndian(data);
        var length = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
        if (length != data.Length - HeaderSize)
            return null;

        data = data[HeaderSize..];
        return tag switch
        {
            // SymbolicLinkReparseBuffer has flags after the offsets of the names; MountPointReparseBuffer does not
            SymbolicLinkTag => GetWindowsTarget(data, pathOffset: 12),
            MountPointTag => GetWindowsTarget(data, pathOffset: 8),
            LinuxSymbolicLinkTag => GetLinuxTarget(data),
            _ => null,
        };
    }

    private static string? GetWindowsTarget(ReadOnlySpan<byte> data, int pathOffset)
    {
        if (data.Length < pathOffset)
            return null;

        // The print name is the path as the user wrote it. The substitute name is a path of the NT namespace (\??\C:\...).
        var path = data[pathOffset..];
        var target = GetName(path, data[4..]);
        if (string.IsNullOrEmpty(target))
        {
            target = GetName(path, data);
            if (target is not null && target.StartsWith(@"\??\", StringComparison.Ordinal))
            {
                target = target[4..];
            }
        }

        if (string.IsNullOrEmpty(target) || target.Contains('\0', StringComparison.Ordinal))
            return null;

        return target.Replace('\\', '/');
    }

    private static string? GetName(ReadOnlySpan<byte> path, ReadOnlySpan<byte> location)
    {
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(location);
        int length = BinaryPrimitives.ReadUInt16LittleEndian(location[2..]);
        if (((offset | length) & 1) is not 0 || offset + length > path.Length)
            return null;

        return SevenZipHeaderReader.DecodeUtf16(path.Slice(offset, length));
    }

    private static string? GetLinuxTarget(ReadOnlySpan<byte> data)
    {
        // The version, 2, then the target in UTF-8
        if (data.Length <= 4 || BinaryPrimitives.ReadUInt32LittleEndian(data) is not 2)
            return null;

        var target = Encoding.UTF8.GetString(data[4..]);
        return target.Contains('\0', StringComparison.Ordinal) ? null : target;
    }
}
