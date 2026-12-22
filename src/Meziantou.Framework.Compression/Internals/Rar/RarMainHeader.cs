namespace Meziantou.Framework.Compression.Internals.Rar;

internal sealed class RarMainHeader : RarHeader
{
    public bool IsVolume { get; init; }

    public bool IsSolid { get; init; }

    /// <summary>Gets a value indicating whether the header says that the volume is the first one. The volumes of RAR 2.x never do.</summary>
    public bool IsFirstVolume { get; init; }

    /// <summary>Gets the number of the volume (0 for the first one), or <see langword="null"/> when the header does not store it (RAR 1.5-4.x).</summary>
    public ulong? VolumeNumber { get; init; }

    public bool NewVolumeNaming { get; init; }

    public bool HeadersEncrypted { get; init; }

    /// <summary>Gets or sets the archive comment of RAR 2.x, stored in the main header.</summary>
    public string? OldComment { get; set; }
}
