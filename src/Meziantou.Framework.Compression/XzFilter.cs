using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression;

/// <summary>A filter that an <see cref="XzStream"/> applies to the data before their compression, to make them easier to compress.</summary>
public sealed class XzFilter
{
    private readonly ulong _id;
    private readonly BranchFilterKind _kind;
    private readonly int _deltaDistance;

    private XzFilter(ulong id, BranchFilterKind kind)
    {
        _id = id;
        _kind = kind;
    }

    private XzFilter(int deltaDistance)
    {
        _id = XzFormat.FilterDelta;
        _deltaDistance = deltaDistance;
    }

    /// <summary>Gets the branch filter of x86 and x64 executables (<c>xz --x86</c>).</summary>
    public static XzFilter X86 { get; } = new(XzFormat.FilterX86, BranchFilterKind.X86);

    /// <summary>Gets the branch filter of 32-bit ARM executables (<c>xz --arm</c>).</summary>
    public static XzFilter Arm { get; } = new(XzFormat.FilterArm, BranchFilterKind.Arm);

    /// <summary>Gets the branch filter of ARM Thumb executables (<c>xz --armthumb</c>).</summary>
    public static XzFilter ArmThumb { get; } = new(XzFormat.FilterArmThumb, BranchFilterKind.ArmThumb);

    /// <summary>Gets the branch filter of ARM64 executables (<c>xz --arm64</c>). The tools older than xz 5.4 cannot decompress it.</summary>
    public static XzFilter Arm64 { get; } = new(XzFormat.FilterArm64, BranchFilterKind.Arm64);

    /// <summary>Gets the branch filter of big-endian PowerPC executables (<c>xz --powerpc</c>).</summary>
    public static XzFilter PowerPC { get; } = new(XzFormat.FilterPowerPC, BranchFilterKind.PowerPC);

    /// <summary>Gets the branch filter of Itanium executables (<c>xz --ia64</c>).</summary>
    public static XzFilter IA64 { get; } = new(XzFormat.FilterIA64, BranchFilterKind.IA64);

    /// <summary>Gets the branch filter of SPARC executables (<c>xz --sparc</c>).</summary>
    public static XzFilter Sparc { get; } = new(XzFormat.FilterSparc, BranchFilterKind.Sparc);

    /// <summary>Gets the branch filter of RISC-V executables (<c>xz --riscv</c>). The tools older than xz 5.6 cannot decompress it.</summary>
    public static XzFilter RiscV { get; } = new(XzFormat.FilterRiscV, BranchFilterKind.RiscV);

    /// <summary>
    /// Creates a delta filter (<c>xz --delta</c>), which replaces each byte with its difference with the byte
    /// <paramref name="distance"/> bytes before it. It suits tables of numbers, uncompressed images and audio samples.
    /// </summary>
    /// <param name="distance">The number of bytes between two values to compare, such as the size of a sample or of a pixel, from 1 to 256.</param>
    /// <returns>The filter.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="distance"/> is not between 1 and 256.</exception>
    public static XzFilter Delta(int distance)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(distance, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(distance, 256);
        return new XzFilter(distance);
    }

    /// <summary>Gets a value indicating whether the filter converts the instructions of an architecture: it keeps the bytes of an incomplete instruction.</summary>
    internal bool IsBranchFilter => _deltaDistance == 0;

    /// <summary>Creates the stream that applies the filter to the data written to it, and writes the filtered data to <paramref name="output"/>.</summary>
    internal Stream CreateEncoder(Stream output, bool leaveOpen)
    {
        return IsBranchFilter ? new BranchFilterEncoderStream(output, _kind, startOffset: 0, leaveOpen) : new DeltaEncoderStream(output, _deltaDistance, leaveOpen);
    }

    /// <summary>Writes the ID and the properties of the filter, as in the header of an XZ block.</summary>
    /// <returns>The number of bytes written.</returns>
    internal int WriteFlags(Span<byte> destination)
    {
        var length = XzFormat.WriteVarInt(destination, _id);
        if (IsBranchFilter)
        {
            // Without properties, the start offset is 0
            destination[length++] = 0;
        }
        else
        {
            destination[length++] = 1;
            destination[length++] = (byte)(_deltaDistance - 1);
        }

        return length;
    }
}
