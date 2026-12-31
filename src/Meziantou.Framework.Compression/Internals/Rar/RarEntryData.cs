namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>An entry of a RAR archive: the header of its first part, and the parts of its data in the volumes.</summary>
internal sealed class RarEntryData
{
    private readonly int _volume;

    // The headers of the parts of an entry split between volumes that follow the first one, which are in consecutive volumes
    private List<RarFileHeader>? _nextHeaders;

    /// <param name="header">The header of the first part.</param>
    /// <param name="volume">The index of the volume of the first part.</param>
    public RarEntryData(RarFileHeader header, int volume)
    {
        Header = header;
        _volume = volume;
    }

    /// <summary>Gets the header of the first part.</summary>
    public RarFileHeader Header { get; }

    /// <summary>Gets the header of the last part that was read: the header of the last part of an entry has the CRC-32 and the hash of its content.</summary>
    private RarFileHeader LastHeader => _nextHeaders is null ? Header : _nextHeaders[^1];

    /// <summary>Gets the CRC-32 of the last part read, which is the CRC-32 of the content for the last part.</summary>
    public uint? Crc32 => LastHeader.Crc32;

    /// <summary>Gets the BLAKE2sp hash of the last part read.</summary>
    public byte[]? Blake2 => LastHeader.Blake2;

    /// <summary>
    /// Gets a value indicating whether the CRC-32 and the hash of the last part read depend on the encryption key: RAR5 converts
    /// the ones of the content, which only the last part has.
    /// </summary>
    public bool UseMac => LastHeader.Encryption?.UseMac ?? false;

    /// <summary>Gets a value indicating whether the last part read continues in the next volume.</summary>
    public bool IsSplitAfter => LastHeader.SplitAfter;

    public int PartCount => 1 + (_nextHeaders?.Count ?? 0);

    public long CompressedLength
    {
        get
        {
            var total = Header.DataSize;
            foreach (var header in _nextHeaders ?? [])
            {
                total += header.DataSize;
            }

            return total;
        }
    }

    /// <summary>Gets a value indicating whether the content of the entry is compressed, and so continues the solid stream of the archive.</summary>
    public bool IsCompressed => !Header.IsDirectory && Header.Method is not 0 && Header.RedirectionType is RarRedirectionType.None;

    /// <summary>Gets a value indicating whether the entry is a symbolic link of RAR 1.5-4.x, whose target is its content.</summary>
    public bool IsRar4Symlink => Header.Format is RarFormatVersion.Rar4 && Header.HostOperatingSystem is RarHostOperatingSystem.Unix && (Header.Attributes & 0xF000) == 0xA000;

    /// <summary>
    /// Gets a value indicating whether the entry is encrypted and the archive cannot tell whether the password is right:
    /// invalid data are then more likely the result of a wrong password.
    /// </summary>
    public bool HasUncheckedPassword => Header.IsEncrypted && Header.Encryption?.PasswordCheck is null;

    public RarDataPart GetPart(int index)
    {
        var header = index is 0 ? Header : _nextHeaders![index - 1];
        return new RarDataPart(_volume + index, header.DataOffset, header.DataSize);
    }

    /// <summary>Returns whether a file header is the one of the next part of the entry.</summary>
    /// <param name="header">The header of a file.</param>
    /// <param name="volume">The index of the volume of the header.</param>
    public bool IsContinuedBy(RarFileHeader header, int volume)
    {
        return IsSplitAfter && header.SplitBefore && volume == _volume + PartCount && string.Equals(header.Name, Header.Name, StringComparison.Ordinal);
    }

    /// <summary>Records the header of the next part of the entry, in the next volume.</summary>
    public void AddPart(RarFileHeader header) => (_nextHeaders ??= []).Add(header);
}
