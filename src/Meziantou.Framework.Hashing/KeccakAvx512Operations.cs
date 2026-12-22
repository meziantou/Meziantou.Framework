using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Hashing;

/// <summary>Eight states with the 512-bit vectors of x64 (AVX-512), which has rotations and operations on three values.</summary>
internal readonly struct KeccakAvx512Operations : IKeccakOperations<Vector512<ulong>>
{
    public static bool IsSupported => Vector512.IsHardwareAccelerated && Avx512F.IsSupported;

    public static int StateCount => 8;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Create(ulong value) => Vector512.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Load(ReadOnlySpan<byte> data, int stride, int offset)
        => Vector512.Create(KeccakAvx2Operations.Load(data, stride, offset), KeccakAvx2Operations.Load(data, stride, (4 * stride) + offset));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetLane(Vector512<ulong> value, int state) => value.GetElement(state);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Xor(Vector512<ulong> a, Vector512<ulong> b) => a ^ b;

    // The control byte of a ternary operation is the truth table of the function: bit 4a + 2b + c is the result for a, b and c
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> Xor(Vector512<ulong> a, Vector512<ulong> b, Vector512<ulong> c) => Avx512F.TernaryLogic(a, b, c, 0x96);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> RotateLeft1AndXor(Vector512<ulong> xor, Vector512<ulong> value) => xor ^ Avx512F.RotateLeft(value, 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> XorAndRotateRight(Vector512<ulong> a, Vector512<ulong> b, [ConstantExpected(Min = 1, Max = 63)] byte count) => Avx512F.RotateRight(a ^ b, count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector512<ulong> BitwiseClearAndXor(Vector512<ulong> xor, Vector512<ulong> value, Vector512<ulong> mask) => Avx512F.TernaryLogic(xor, mask, value, 0xD2);
}
