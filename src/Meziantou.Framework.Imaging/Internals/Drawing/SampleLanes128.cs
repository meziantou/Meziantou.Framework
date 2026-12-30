using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The operations of <see cref="ISampleLanes{TWords, TFloats}"/> on <see cref="Vector128{T}"/>: 4 pixels in two vectors of samples.</summary>
internal readonly struct SampleLanes128 : ISampleLanes<Vector128<ushort>, Vector128<float>>
{
    public static int WordCount => Vector128<ushort>.Count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> LoadWords(ReadOnlySpan<ushort> source) => Vector128.Create(source);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreWords(Vector128<ushort> value, Span<ushort> destination) => value.CopyTo(destination);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> CreatePixels(ulong pixel) => Vector128.Create(pixel).AsUInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> CreateWords(ushort value) => Vector128.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Add(Vector128<ushort> left, Vector128<ushort> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Subtract(Vector128<ushort> left, Vector128<ushort> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Multiply(Vector128<ushort> left, Vector128<ushort> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> ShiftRight8(Vector128<ushort> value) => value >>> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Min(Vector128<ushort> left, Vector128<ushort> right) => Vector128.Min(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Max(Vector128<ushort> left, Vector128<ushort> right) => Vector128.Max(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> LessThanOrEqual(Vector128<ushort> left, Vector128<ushort> right) => Vector128.LessThanOrEqual(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> And(Vector128<ushort> left, Vector128<ushort> right) => left & right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ushort> Select(Vector128<ushort> mask, Vector128<ushort> left, Vector128<ushort> right) => Vector128.ConditionalSelect(mask, left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreEqual(Vector128<ushort> left, Vector128<ushort> right) => left == right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreZero(ReadOnlySpan<uint> coverage) => Vector128.Create(coverage) == Vector128<uint>.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SplitColors(Vector128<ushort> low, Vector128<ushort> high, out Vector128<float> c0, out Vector128<float> c1, out Vector128<float> c2)
    {
        // The first two samples of the pixels, those of the high vector in the odd lanes, then the last two
        var first = (low.AsUInt64() & Vector128.Create(0xFFFF_FFFFul)) | (high.AsUInt64() << 32);
        var last = (low.AsUInt64() >>> 32) | (high.AsUInt64() & Vector128.Create(0xFFFF_FFFF_0000_0000ul));
        var mask = Vector128.Create(0xFFFFu);
        c0 = Vector128.ConvertToSingle((first.AsUInt32() & mask).AsInt32());
        c1 = Vector128.ConvertToSingle((first.AsUInt32() >>> 16).AsInt32());
        c2 = Vector128.ConvertToSingle((last.AsUInt32() & mask).AsInt32());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void JoinColors(Vector128<float> c0, Vector128<float> c1, Vector128<float> c2, out Vector128<ushort> low, out Vector128<ushort> high)
    {
        var first = (Vector128.ConvertToInt32Native(c0) | (Vector128.ConvertToInt32Native(c1) << 16)).AsUInt64();
        var last = Vector128.ConvertToInt32Native(c2).AsUInt64();
        low = ((first & Vector128.Create(0xFFFF_FFFFul)) | (last << 32)).AsUInt16();
        high = ((first >>> 32) | (last & Vector128.Create(0xFFFF_FFFF_0000_0000ul))).AsUInt16();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> CreateFloats(float value) => Vector128.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Add(Vector128<float> left, Vector128<float> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Subtract(Vector128<float> left, Vector128<float> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Multiply(Vector128<float> left, Vector128<float> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Divide(Vector128<float> left, Vector128<float> right) => left / right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Sqrt(Vector128<float> value) => Vector128.Sqrt(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Min(Vector128<float> left, Vector128<float> right) => Vector128.MinNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Max(Vector128<float> left, Vector128<float> right) => Vector128.MaxNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> LessThan(Vector128<float> left, Vector128<float> right) => Vector128.LessThan(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<float> Select(Vector128<float> mask, Vector128<float> left, Vector128<float> right) => Vector128.ConditionalSelect(mask, left, right);
}
