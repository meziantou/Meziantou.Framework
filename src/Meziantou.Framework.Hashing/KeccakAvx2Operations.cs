using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Hashing;

/// <summary>Four states with the 256-bit vectors of x64 (AVX2).</summary>
internal readonly struct KeccakAvx2Operations : IKeccakOperations<Vector256<ulong>>
{
    public static bool IsSupported => Vector256.IsHardwareAccelerated && Avx2.IsSupported;

    public static int StateCount => 4;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> Create(ulong value) => Vector256.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> Load(ReadOnlySpan<byte> data, int stride, int offset)
        => Vector256.Create(
            BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[(stride + offset)..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[((2 * stride) + offset)..]),
            BinaryPrimitives.ReadUInt64LittleEndian(data[((3 * stride) + offset)..]));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetLane(Vector256<ulong> value, int state) => value.GetElement(state);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> Xor(Vector256<ulong> a, Vector256<ulong> b) => a ^ b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> Xor(Vector256<ulong> a, Vector256<ulong> b, Vector256<ulong> c) => a ^ b ^ c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> RotateLeft1AndXor(Vector256<ulong> xor, Vector256<ulong> value) => xor ^ (value + value) ^ Vector256.ShiftRightLogical(value, 63);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> XorAndRotateRight(Vector256<ulong> a, Vector256<ulong> b, [ConstantExpected(Min = 1, Max = 63)] byte count)
    {
        var value = a ^ b;
        return Vector256.ShiftRightLogical(value, count) | Vector256.ShiftLeft(value, 64 - count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector256<ulong> BitwiseClearAndXor(Vector256<ulong> xor, Vector256<ulong> value, Vector256<ulong> mask) => xor ^ Vector256.AndNot(value, mask);
}
