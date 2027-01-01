using System.Runtime.CompilerServices;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>A match (a length and a distance), or a literal (the length 1), on 32 bits.</summary>
internal readonly struct DeflateMatch
{
    private const int LengthShift = 21;
    private const int DistanceSlotShift = 16;
    private const uint DistanceMask = (1u << DistanceSlotShift) - 1;

    private readonly uint _value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private DeflateMatch(uint value) => _value = value;

    /// <param name="length">The length.</param>
    /// <param name="distance">The distance minus 1.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DeflateMatch(int length, int distance)
        => _value = ((uint)length << LengthShift) | (DeflateConstants.GetDistanceSlot((uint)distance) << DistanceSlotShift) | (uint)distance;

    public static DeflateMatch Literal => new(1u << LengthShift);

    public int Length => (int)(_value >> LengthShift);

    /// <summary>Gets the distance minus 1.</summary>
    public int Distance => (int)(_value & DistanceMask);

    /// <summary>Gets the symbol of the distance.</summary>
    public int DistanceSlot => (int)(_value >> DistanceSlotShift) & 31;

    /// <summary>Gets a match at the same distance with another length.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public DeflateMatch WithLength(int length) => new((_value & ((1u << LengthShift) - 1)) | ((uint)length << LengthShift));
}
