using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.Wasm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Hashing;

/// <summary>One pair of 64-bit words, on Arm64, x64 and WebAssembly.</summary>
internal readonly struct Argon2Vector128Operations : IArgon2Operations<Vector128<ulong>>
{
    // The multiplication of the low 32-bit halves of the 64-bit lanes (umull, pmuludq, i64x2.extmul_low_i32x4_u) is not portable
    public static bool IsSupported => Vector128.IsHardwareAccelerated && (Sse2.IsSupported || AdvSimd.Arm64.IsSupported || PackedSimd.IsSupported);

    public static int PairCount => 1;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> LoadRows(ReadOnlySpan<Vector128<ulong>> rows, int index) => rows[index];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreRows(Span<Vector128<ulong>> rows, int index, Vector128<ulong> value) => rows[index] = value;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Xor(Vector128<ulong> x, Vector128<ulong> y) => x ^ y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> BlaMka(Vector128<ulong> x, Vector128<ulong> y)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            // Two multiply-accumulates (umlal) instead of a multiplication and two additions
            var xLow = AdvSimd.ExtractNarrowingLower(x);
            var yLow = AdvSimd.ExtractNarrowingLower(y);
            return AdvSimd.MultiplyWideningLowerAndAdd(AdvSimd.MultiplyWideningLowerAndAdd(x + y, xLow, yLow), xLow, yLow);
        }

        var product = Sse2.IsSupported
            ? Sse2.Multiply(x.AsUInt32(), y.AsUInt32())
            : PackedSimd.MultiplyWideningLower(Vector128.Shuffle(x.AsUInt32(), Vector128.Create(0u, 2, 0, 2)), Vector128.Shuffle(y.AsUInt32(), Vector128.Create(0u, 2, 0, 2)));
        return x + y + product + product;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Concatenate(Vector128<ulong> x, Vector128<ulong> y)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ExtractVector128(x, y, 1);

        if (Sse2.IsSupported)
            return Sse2.Shuffle(x.AsDouble(), y.AsDouble(), 0b01).AsUInt64();

        return Vector128.Create(x.GetElement(1), y.GetElement(0));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateRight32(Vector128<ulong> value)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ReverseElement32(value);

        if (Sse2.IsSupported)
            return Sse2.Shuffle(value.AsUInt32(), 0b10_11_00_01).AsUInt64();

        return Vector128.Shuffle(value.AsUInt32(), Vector128.Create(1u, 0, 3, 2)).AsUInt64();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateRight24(Vector128<ulong> value)
    {
        if (AdvSimd.Arm64.IsSupported || Ssse3.IsSupported || PackedSimd.IsSupported)
            return Vector128.Shuffle(value.AsByte(), Vector128.Create((byte)3, 4, 5, 6, 7, 0, 1, 2, 11, 12, 13, 14, 15, 8, 9, 10)).AsUInt64();

        return Vector128.ShiftRightLogical(value, 24) | Vector128.ShiftLeft(value, 40);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateRight16(Vector128<ulong> value)
    {
        if (AdvSimd.Arm64.IsSupported || Ssse3.IsSupported || PackedSimd.IsSupported)
            return Vector128.Shuffle(value.AsByte(), Vector128.Create((byte)2, 3, 4, 5, 6, 7, 0, 1, 10, 11, 12, 13, 14, 15, 8, 9)).AsUInt64();

        return Vector128.ShiftRightLogical(value, 16) | Vector128.ShiftLeft(value, 48);
    }

    // A rotation to the right by 63 bits is a rotation to the left by 1 bit
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateRight63(Vector128<ulong> value)
    {
        // Arm64: the top bit shifted right and inserted into the low bit of the value shifted left (shl, sri)
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ShiftRightAndInsert(AdvSimd.ShiftLeftLogical(value, 1), value, 63);

        return Vector128.ShiftRightLogical(value, 63) ^ (value + value);
    }
}
