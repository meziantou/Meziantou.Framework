namespace Meziantou.Framework.Compression.Internals.Rar;

internal sealed class RarEndHeader : RarHeader
{
    public bool HasNextVolume { get; init; }

    /// <summary>Gets the number of the volume (0 for the first one) when the header stores it: RAR 3.0 to 4.x do in the volumes.</summary>
    public int? VolumeNumber { get; init; }
}
