using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The memory accesses of the vector instructions, one method per instruction, for the interpreter and the compiled code
/// (see <see cref="SimdOps"/>). The caller checked the bounds of the access: the address is the one of its first byte.
/// </summary>
internal static unsafe class SimdMemory
{
    /// <summary>The number of bytes that a load or a store of a vector instruction accesses, or 0 when the instruction does not access a memory.</summary>
    public static int GetAccessSize(int opcode) => opcode switch
    {
        0x00 or 0x0B => 16,
        >= 0x01 and <= 0x06 or 0x0A or 0x5D => 8,
        0x07 => 1,
        0x08 => 2,
        0x09 or 0x5C => 4,
        >= 0x54 and <= 0x5B => 1 << ((opcode - 0x54) % 4),
        _ => 0,
    };

    [SimdInstruction(0x00)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load(byte* address) => Unsafe.ReadUnaligned<Vector128<byte>>(address);

    [SimdInstruction(0x01)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load8x8S(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsSByte()).AsByte();

    [SimdInstruction(0x02)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load8x8U(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsByte()).AsByte();

    [SimdInstruction(0x03)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load16x4S(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsInt16()).AsByte();

    [SimdInstruction(0x04)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load16x4U(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsUInt16()).AsByte();

    [SimdInstruction(0x05)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load32x2S(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsInt32()).AsByte();

    [SimdInstruction(0x06)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load32x2U(byte* address) => Vector128.WidenLower(Vector128.CreateScalarUnsafe(Unsafe.ReadUnaligned<long>(address)).AsUInt32()).AsByte();

    [SimdInstruction(0x07)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load8Splat(byte* address) => Vector128.Create(*address);

    [SimdInstruction(0x08)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load16Splat(byte* address) => Vector128.Create(Unsafe.ReadUnaligned<short>(address)).AsByte();

    [SimdInstruction(0x09)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load32Splat(byte* address) => Vector128.Create(Unsafe.ReadUnaligned<int>(address)).AsByte();

    [SimdInstruction(0x0A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load64Splat(byte* address) => Vector128.Create(Unsafe.ReadUnaligned<long>(address)).AsByte();

    [SimdInstruction(0x5C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load32Zero(byte* address) => Vector128.CreateScalar(Unsafe.ReadUnaligned<int>(address)).AsByte();

    [SimdInstruction(0x5D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load64Zero(byte* address) => Vector128.CreateScalar(Unsafe.ReadUnaligned<long>(address)).AsByte();

    [SimdInstruction(0x0B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void V128Store(byte* address, Vector128<byte> value) => Unsafe.WriteUnaligned(address, value);

    [SimdInstruction(0x54)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load8Lane(byte* address, Vector128<byte> value, int lane) => value.WithElement(lane, *address);

    [SimdInstruction(0x55)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load16Lane(byte* address, Vector128<byte> value, int lane) => value.AsInt16().WithElement(lane, Unsafe.ReadUnaligned<short>(address)).AsByte();

    [SimdInstruction(0x56)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load32Lane(byte* address, Vector128<byte> value, int lane) => value.AsInt32().WithElement(lane, Unsafe.ReadUnaligned<int>(address)).AsByte();

    [SimdInstruction(0x57)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Load64Lane(byte* address, Vector128<byte> value, int lane) => value.AsInt64().WithElement(lane, Unsafe.ReadUnaligned<long>(address)).AsByte();

    [SimdInstruction(0x58)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void V128Store8Lane(byte* address, Vector128<byte> value, int lane) => *address = value.GetElement(lane);

    [SimdInstruction(0x59)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void V128Store16Lane(byte* address, Vector128<byte> value, int lane) => Unsafe.WriteUnaligned(address, value.AsInt16().GetElement(lane));

    [SimdInstruction(0x5A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void V128Store32Lane(byte* address, Vector128<byte> value, int lane) => Unsafe.WriteUnaligned(address, value.AsInt32().GetElement(lane));

    [SimdInstruction(0x5B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void V128Store64Lane(byte* address, Vector128<byte> value, int lane) => Unsafe.WriteUnaligned(address, value.AsInt64().GetElement(lane));

    public static Vector128<byte> Load(int opcode, byte* address) => opcode switch
    {
        0x00 => V128Load(address),
        0x01 => V128Load8x8S(address),
        0x02 => V128Load8x8U(address),
        0x03 => V128Load16x4S(address),
        0x04 => V128Load16x4U(address),
        0x05 => V128Load32x2S(address),
        0x06 => V128Load32x2U(address),
        0x07 => V128Load8Splat(address),
        0x08 => V128Load16Splat(address),
        0x09 => V128Load32Splat(address),
        0x0A => V128Load64Splat(address),
        0x5C => V128Load32Zero(address),
        _ => V128Load64Zero(address),
    };

    public static Vector128<byte> LoadLane(int opcode, byte* address, Vector128<byte> value, int lane) => opcode switch
    {
        0x54 => V128Load8Lane(address, value, lane),
        0x55 => V128Load16Lane(address, value, lane),
        0x56 => V128Load32Lane(address, value, lane),
        _ => V128Load64Lane(address, value, lane),
    };

    public static void StoreLane(int opcode, byte* address, Vector128<byte> value, int lane)
    {
        switch (opcode)
        {
            case 0x58:
                V128Store8Lane(address, value, lane);
                break;
            case 0x59:
                V128Store16Lane(address, value, lane);
                break;
            case 0x5A:
                V128Store32Lane(address, value, lane);
                break;
            default:
                V128Store64Lane(address, value, lane);
                break;
        }
    }
}
