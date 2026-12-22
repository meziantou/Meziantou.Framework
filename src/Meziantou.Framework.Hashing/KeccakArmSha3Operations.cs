#if NET11_0_OR_GREATER
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using ArmSha3 = System.Runtime.Intrinsics.Arm.Sha3;

namespace Meziantou.Framework.Hashing;

/// <summary>Two states with the SHA-3 instructions of Arm64 (EOR3, RAX1, XAR and BCAX).</summary>
internal readonly struct KeccakArmSha3Operations : IKeccakOperations<Vector128<ulong>>
{
    public static bool IsSupported => ArmSha3.IsSupported;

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
    public static Vector128<ulong> Xor(Vector128<ulong> a, Vector128<ulong> b, Vector128<ulong> c) => ArmSha3.Xor(a, b, c);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> RotateLeft1AndXor(Vector128<ulong> xor, Vector128<ulong> value) => ArmSha3.BitwiseRotateLeftBy1AndXor(xor, value);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> XorAndRotateRight(Vector128<ulong> a, Vector128<ulong> b, [ConstantExpected(Min = 1, Max = 63)] byte count) => ArmSha3.XorRotateRight(a, b, count);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<ulong> BitwiseClearAndXor(Vector128<ulong> xor, Vector128<ulong> value, Vector128<ulong> mask) => ArmSha3.BitwiseClearXor(xor, value, mask);
}
#endif
