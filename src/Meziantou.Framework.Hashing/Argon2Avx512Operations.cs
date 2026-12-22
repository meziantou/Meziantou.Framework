using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Hashing;

/// <summary>Four pairs of 64-bit words, with the 512-bit vectors of x64 (AVX-512), which has rotations.</summary>
internal readonly struct Argon2Avx512Operations : IArgon2Operations<Vector512<ulong>>
{
    public static bool IsSupported => Vector512.IsHardwareAccelerated && Avx512BW.IsSupported;

    public static int PairCount => 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> LoadRows(ReadOnlySpan<Vector128<ulong>> rows, int index)
        => Vector512.Create(Vector256.Create(rows[index], rows[8 + index]), Vector256.Create(rows[16 + index], rows[24 + index]));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void StoreRows(Span<Vector128<ulong>> rows, int index, Vector512<ulong> value)
    {
        rows[index] = value.GetLower().GetLower();
        rows[8 + index] = value.GetLower().GetUpper();
        rows[16 + index] = value.GetUpper().GetLower();
        rows[24 + index] = value.GetUpper().GetUpper();
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Xor(Vector512<ulong> x, Vector512<ulong> y) => x ^ y;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> BlaMka(Vector512<ulong> x, Vector512<ulong> y)
    {
        var product = Avx512F.Multiply(x.AsUInt32(), y.AsUInt32());
        return x + y + product + product;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Concatenate(Vector512<ulong> x, Vector512<ulong> y) => Avx512BW.AlignRight(y.AsByte(), x.AsByte(), 8).AsUInt64();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> RotateRight32(Vector512<ulong> value) => Avx512F.RotateRight(value, 32);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> RotateRight24(Vector512<ulong> value)
        => Avx512F.RotateRight(value, 24);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> RotateRight16(Vector512<ulong> value)
        => Avx512F.RotateRight(value, 16);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> RotateRight63(Vector512<ulong> value) => Avx512F.RotateRight(value, 63);
}
