using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>The operations of <see cref="ISampleLanes{TWords, TFloats}"/> on <see cref="Vector512{T}"/>: 16 pixels in two vectors of samples.</summary>
internal readonly struct SampleLanes512 : ISampleLanes<Vector512<ushort>, Vector512<float>>
{
    public static int WordCount => Vector512<ushort>.Count;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> LoadWords(ReadOnlySpan<ushort> source) => Vector512.Create(source);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreWords(Vector512<ushort> value, Span<ushort> destination) => value.CopyTo(destination);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> CreatePixels(ulong pixel) => Vector512.Create(pixel).AsUInt16();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> CreateWords(ushort value) => Vector512.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Add(Vector512<ushort> left, Vector512<ushort> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Subtract(Vector512<ushort> left, Vector512<ushort> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Multiply(Vector512<ushort> left, Vector512<ushort> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> ShiftRight8(Vector512<ushort> value) => value >>> 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Min(Vector512<ushort> left, Vector512<ushort> right) => Vector512.Min(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Max(Vector512<ushort> left, Vector512<ushort> right) => Vector512.Max(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> LessThanOrEqual(Vector512<ushort> left, Vector512<ushort> right) => Vector512.LessThanOrEqual(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> And(Vector512<ushort> left, Vector512<ushort> right) => left & right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ushort> Select(Vector512<ushort> mask, Vector512<ushort> left, Vector512<ushort> right) => Vector512.ConditionalSelect(mask, left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreEqual(Vector512<ushort> left, Vector512<ushort> right) => left == right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static bool AreZero(ReadOnlySpan<uint> coverage) => Vector512.Create(coverage) == Vector512<uint>.Zero;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void SplitColors(Vector512<ushort> low, Vector512<ushort> high, out Vector512<float> c0, out Vector512<float> c1, out Vector512<float> c2)
    {
        // The first two samples of the pixels, those of the high vector in the odd lanes, then the last two
        var first = (low.AsUInt64() & Vector512.Create(0xFFFF_FFFFul)) | (high.AsUInt64() << 32);
        var last = (low.AsUInt64() >>> 32) | (high.AsUInt64() & Vector512.Create(0xFFFF_FFFF_0000_0000ul));
        var mask = Vector512.Create(0xFFFFu);
        c0 = Vector512.ConvertToSingle((first.AsUInt32() & mask).AsInt32());
        c1 = Vector512.ConvertToSingle((first.AsUInt32() >>> 16).AsInt32());
        c2 = Vector512.ConvertToSingle((last.AsUInt32() & mask).AsInt32());
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void JoinColors(Vector512<float> c0, Vector512<float> c1, Vector512<float> c2, out Vector512<ushort> low, out Vector512<ushort> high)
    {
        var first = (Vector512.ConvertToInt32Native(c0) | (Vector512.ConvertToInt32Native(c1) << 16)).AsUInt64();
        var last = Vector512.ConvertToInt32Native(c2).AsUInt64();
        low = ((first & Vector512.Create(0xFFFF_FFFFul)) | (last << 32)).AsUInt16();
        high = ((first >>> 32) | (last & Vector512.Create(0xFFFF_FFFF_0000_0000ul))).AsUInt16();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> CreateFloats(float value) => Vector512.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Add(Vector512<float> left, Vector512<float> right) => left + right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Subtract(Vector512<float> left, Vector512<float> right) => left - right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Multiply(Vector512<float> left, Vector512<float> right) => left * right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Divide(Vector512<float> left, Vector512<float> right) => left / right;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Sqrt(Vector512<float> value) => Vector512.Sqrt(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Min(Vector512<float> left, Vector512<float> right) => Vector512.MinNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Max(Vector512<float> left, Vector512<float> right) => Vector512.MaxNative(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> LessThan(Vector512<float> left, Vector512<float> right) => Vector512.LessThan(left, right);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<float> Select(Vector512<float> mask, Vector512<float> left, Vector512<float> right) => Vector512.ConditionalSelect(mask, left, right);
}
