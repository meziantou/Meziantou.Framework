using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Hashing;

/// <summary>Two states with the vector instructions of every Arm64 processor.</summary>
internal readonly struct KeccakAdvSimdOperations : IKeccakOperations<Vector128<ulong>>
{
    public static bool IsSupported => AdvSimd.Arm64.IsSupported;

    public static int StateCount => 2;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Create(ulong value) => Vector128.Create(value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Load(ReadOnlySpan<byte> data, int stride, int offset)
        => Vector128.Create(BinaryPrimitives.ReadUInt64LittleEndian(data[offset..]), BinaryPrimitives.ReadUInt64LittleEndian(data[(stride + offset)..]));

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static ulong GetLane(Vector128<ulong> value, int state) => value.GetElement(state);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Xor(Vector128<ulong> a, Vector128<ulong> b) => a ^ b;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> Xor(Vector128<ulong> a, Vector128<ulong> b, Vector128<ulong> c) => a ^ b ^ c;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateLeft1AndXor(Vector128<ulong> xor, Vector128<ulong> value) => xor ^ AdvSimd.ShiftRightAndInsert(value + value, value, 63);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> XorAndRotateRight(Vector128<ulong> a, Vector128<ulong> b, [ConstantExpected(Min = 1, Max = 63)] byte count)
    {
        // The value shifted left, in which the value shifted right is inserted (shl, sri)
        var value = a ^ b;
        return AdvSimd.ShiftRightAndInsert(Vector128.ShiftLeft(value, 64 - count), value, count);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> BitwiseClearAndXor(Vector128<ulong> xor, Vector128<ulong> value, Vector128<ulong> mask) => xor ^ Vector128.AndNot(value, mask);
}
