using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The vector instructions, one method per instruction: the interpreter calls them (see <see cref="Simd"/>), and the
/// compiled code too (see <see cref="IlCompiler"/>), so that both give the same bits. The .NET vectors have the semantics
/// of WebAssembly, or the method corrects the difference. The relaxed instructions have their deterministic semantics.
/// </summary>
internal static class SimdOps
{
    /// <summary>
    /// A rounding of a signaling NaN gives a quiet NaN (an arithmetic NaN), but the rounding of .NET can return the NaN
    /// unchanged when the processor has no instruction for it.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<T> QuietNaN<T>(Vector128<T> value, Vector128<T> rounded)
        => AdvSimd.IsSupported || Sse41.IsSupported ? rounded : Vector128.ConditionalSelect(Vector128.Equals(value, value), rounded, value + value);

    // The conversions of the compiled code: the bits and the floating-point values of the lanes
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetLowBits(Vector128<byte> v) => v.AsInt64().ToScalar();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long GetHighBits(Vector128<byte> v) => v.AsInt64().GetElement(1);

    /// <remarks>
    /// The JIT replaces <c>GetElement</c> of a constant vector by a constant, and it keeps the constants as double values,
    /// which makes a signaling NaN quiet (see <see cref="JitConstants"/>): it does not compute these instructions.
    /// </remarks>
#pragma warning disable CA1857 // The lane is a constant of the compiled code
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static float GetSingle(Vector128<byte> v, int lane)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.DuplicateSelectedScalarToVector64(v.AsSingle(), (byte)lane).ToScalar();

        if (Sse.IsSupported)
            return Sse.Shuffle(v.AsSingle(), v.AsSingle(), (byte)(lane * 0b01_01_01_01)).ToScalar();

        return v.AsSingle().GetElement(lane);
    }
#pragma warning restore CA1857

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static double GetDouble(Vector128<byte> v, int lane) => v.AsDouble().GetElement(lane);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> WithSingle(Vector128<byte> v, int lane, float value) => v.AsSingle().WithElement(lane, value).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> WithDouble(Vector128<byte> v, int lane, double value) => v.AsDouble().WithElement(lane, value).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> SplatSingle(float value) => Vector128.Create(value).AsByte();

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> SplatDouble(double value) => Vector128.Create(value).AsByte();

    /// <summary>i8x16.shuffle with the instruction of ARM64 that reads the bytes of two vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> LookupArm64(Vector128<byte> a, Vector128<byte> b, Vector128<byte> lanes) => AdvSimd.Arm64.VectorTableLookup((a, b), lanes);

    // ------------------------------------------------------------------------------------------------------------
    // Lanes
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0x0F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Splat(long value) => Vector128.Create((byte)value);

    [SimdInstruction(0x10)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Splat(long value) => Vector128.Create((short)value).AsByte();

    [SimdInstruction(0x11)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Splat(long value) => Vector128.Create((int)value).AsByte();

    [SimdInstruction(0x12)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Splat(long value) => Vector128.Create(value).AsByte();

    [SimdInstruction(0x13)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Splat(long value) => Vector128.Create((int)value).AsByte();

    [SimdInstruction(0x14)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Splat(long value) => Vector128.Create(value).AsByte();

    [SimdInstruction(0x15)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I8x16ExtractLaneS(Vector128<byte> v, int lane) => v.AsSByte().GetElement(lane);

    [SimdInstruction(0x16)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I8x16ExtractLaneU(Vector128<byte> v, int lane) => v.GetElement(lane);

    [SimdInstruction(0x17)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16ReplaceLane(Vector128<byte> v, int lane, long value) => v.WithElement(lane, (byte)value);

    [SimdInstruction(0x18)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I16x8ExtractLaneS(Vector128<byte> v, int lane) => v.AsInt16().GetElement(lane);

    [SimdInstruction(0x19)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I16x8ExtractLaneU(Vector128<byte> v, int lane) => v.AsUInt16().GetElement(lane);

    [SimdInstruction(0x1A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ReplaceLane(Vector128<byte> v, int lane, long value) => v.AsInt16().WithElement(lane, (short)value).AsByte();

    [SimdInstruction(0x1B, 0x1F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32x4ExtractLane(Vector128<byte> v, int lane) => v.AsInt32().GetElement(lane);

    [SimdInstruction(0x1C, 0x20)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ReplaceLane(Vector128<byte> v, int lane, long value) => v.AsInt32().WithElement(lane, (int)value).AsByte();

    [SimdInstruction(0x1D, 0x21)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64x2ExtractLane(Vector128<byte> v, int lane) => v.AsInt64().GetElement(lane);

    [SimdInstruction(0x1E, 0x22)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ReplaceLane(Vector128<byte> v, int lane, long value) => v.AsInt64().WithElement(lane, value).AsByte();

    [SimdInstruction(0x0E, 0x100)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Swizzle(Vector128<byte> a, Vector128<byte> b) => Vector128.Shuffle(a, b);

    // ------------------------------------------------------------------------------------------------------------
    // Comparisons (a NaN compares false, except ne)
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0x23)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a, b);

    [SimdInstruction(0x24)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Ne(Vector128<byte> a, Vector128<byte> b) => ~Vector128.Equals(a, b);

    [SimdInstruction(0x25)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16LtS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x26)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16LtU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a, b);

    [SimdInstruction(0x27)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16GtS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x28)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16GtU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a, b);

    [SimdInstruction(0x29)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16LeS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x2A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16LeU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a, b);

    [SimdInstruction(0x2B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16GeS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x2C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16GeU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a, b);

    [SimdInstruction(0x2D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x2E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Ne(Vector128<byte> a, Vector128<byte> b) => (~Vector128.Equals(a.AsInt16(), b.AsInt16())).AsByte();

    [SimdInstruction(0x2F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8LtS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x30)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8LtU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x31)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8GtS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x32)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8GtU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x33)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8LeS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x34)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8LeU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x35)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8GeS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x36)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8GeU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x37)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x38)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Ne(Vector128<byte> a, Vector128<byte> b) => (~Vector128.Equals(a.AsInt32(), b.AsInt32())).AsByte();

    [SimdInstruction(0x39)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4LtS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x3A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4LtU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0x3B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4GtS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x3C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4GtU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0x3D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4LeS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x3E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4LeU(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0x3F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4GeS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x40)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4GeU(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0x41)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a.AsSingle(), b.AsSingle()).AsByte();

    [SimdInstruction(0x42)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Ne(Vector128<byte> a, Vector128<byte> b) => (~Vector128.Equals(a.AsSingle(), b.AsSingle())).AsByte();

    [SimdInstruction(0x43)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Lt(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsSingle(), b.AsSingle()).AsByte();

    [SimdInstruction(0x44)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Gt(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsSingle(), b.AsSingle()).AsByte();

    [SimdInstruction(0x45)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Le(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsSingle(), b.AsSingle()).AsByte();

    [SimdInstruction(0x46)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Ge(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsSingle(), b.AsSingle()).AsByte();

    [SimdInstruction(0x47)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a.AsDouble(), b.AsDouble()).AsByte();

    [SimdInstruction(0x48)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Ne(Vector128<byte> a, Vector128<byte> b) => (~Vector128.Equals(a.AsDouble(), b.AsDouble())).AsByte();

    [SimdInstruction(0x49)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Lt(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsDouble(), b.AsDouble()).AsByte();

    [SimdInstruction(0x4A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Gt(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsDouble(), b.AsDouble()).AsByte();

    [SimdInstruction(0x4B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Le(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsDouble(), b.AsDouble()).AsByte();

    [SimdInstruction(0x4C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Ge(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsDouble(), b.AsDouble()).AsByte();

    [SimdInstruction(0xD6)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Eq(Vector128<byte> a, Vector128<byte> b) => Vector128.Equals(a.AsInt64(), b.AsInt64()).AsByte();

    [SimdInstruction(0xD7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Ne(Vector128<byte> a, Vector128<byte> b) => (~Vector128.Equals(a.AsInt64(), b.AsInt64())).AsByte();

    [SimdInstruction(0xD8)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2LtS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThan(a.AsInt64(), b.AsInt64()).AsByte();

    [SimdInstruction(0xD9)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2GtS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThan(a.AsInt64(), b.AsInt64()).AsByte();

    [SimdInstruction(0xDA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2LeS(Vector128<byte> a, Vector128<byte> b) => Vector128.LessThanOrEqual(a.AsInt64(), b.AsInt64()).AsByte();

    [SimdInstruction(0xDB)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2GeS(Vector128<byte> a, Vector128<byte> b) => Vector128.GreaterThanOrEqual(a.AsInt64(), b.AsInt64()).AsByte();

    // ------------------------------------------------------------------------------------------------------------
    // Bits, tests and shifts
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0x4D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Not(Vector128<byte> v) => ~v;

    [SimdInstruction(0x4E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128And(Vector128<byte> a, Vector128<byte> b) => a & b;

    [SimdInstruction(0x4F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128AndNot(Vector128<byte> a, Vector128<byte> b) => Vector128.AndNot(a, b);

    [SimdInstruction(0x50)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Or(Vector128<byte> a, Vector128<byte> b) => a | b;

    [SimdInstruction(0x51)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Xor(Vector128<byte> a, Vector128<byte> b) => a ^ b;

    [SimdInstruction(0x52, 0x109, 0x10A, 0x10B, 0x10C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> V128Bitselect(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => Vector128.ConditionalSelect(c, a, b);

    [SimdInstruction(0x53)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long V128AnyTrue(Vector128<byte> v) => v != Vector128<byte>.Zero ? 1 : 0;

    [SimdInstruction(0x63)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I8x16AllTrue(Vector128<byte> v) => Vector128.EqualsAny(v, Vector128<byte>.Zero) ? 0 : 1;

    [SimdInstruction(0x83)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I16x8AllTrue(Vector128<byte> v) => Vector128.EqualsAny(v.AsUInt16(), Vector128<ushort>.Zero) ? 0 : 1;

    [SimdInstruction(0xA3)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32x4AllTrue(Vector128<byte> v) => Vector128.EqualsAny(v.AsUInt32(), Vector128<uint>.Zero) ? 0 : 1;

    [SimdInstruction(0xC3)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64x2AllTrue(Vector128<byte> v) => Vector128.EqualsAny(v.AsUInt64(), Vector128<ulong>.Zero) ? 0 : 1;

    [SimdInstruction(0x64)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I8x16Bitmask(Vector128<byte> v) => v.ExtractMostSignificantBits();

    [SimdInstruction(0x84)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I16x8Bitmask(Vector128<byte> v) => v.AsInt16().ExtractMostSignificantBits();

    [SimdInstruction(0xA4)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I32x4Bitmask(Vector128<byte> v) => v.AsInt32().ExtractMostSignificantBits();

    [SimdInstruction(0xC4)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static long I64x2Bitmask(Vector128<byte> v) => v.AsInt64().ExtractMostSignificantBits();

    [SimdInstruction(0x6B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Shl(Vector128<byte> v, int count) => Vector128.ShiftLeft(v, count & 7);

    [SimdInstruction(0x6C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16ShrS(Vector128<byte> v, int count) => Vector128.ShiftRightArithmetic(v.AsSByte(), count & 7).AsByte();

    [SimdInstruction(0x6D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16ShrU(Vector128<byte> v, int count) => Vector128.ShiftRightLogical(v, count & 7);

    [SimdInstruction(0x8B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Shl(Vector128<byte> v, int count) => Vector128.ShiftLeft(v.AsInt16(), count & 15).AsByte();

    [SimdInstruction(0x8C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ShrS(Vector128<byte> v, int count) => Vector128.ShiftRightArithmetic(v.AsInt16(), count & 15).AsByte();

    [SimdInstruction(0x8D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ShrU(Vector128<byte> v, int count) => Vector128.ShiftRightLogical(v.AsUInt16(), count & 15).AsByte();

    [SimdInstruction(0xAB)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Shl(Vector128<byte> v, int count) => Vector128.ShiftLeft(v.AsInt32(), count & 31).AsByte();

    [SimdInstruction(0xAC)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ShrS(Vector128<byte> v, int count) => Vector128.ShiftRightArithmetic(v.AsInt32(), count & 31).AsByte();

    [SimdInstruction(0xAD)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ShrU(Vector128<byte> v, int count) => Vector128.ShiftRightLogical(v.AsUInt32(), count & 31).AsByte();

    [SimdInstruction(0xCB)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Shl(Vector128<byte> v, int count) => Vector128.ShiftLeft(v.AsInt64(), count & 63).AsByte();

    [SimdInstruction(0xCC)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ShrS(Vector128<byte> v, int count) => Vector128.ShiftRightArithmetic(v.AsInt64(), count & 63).AsByte();

    [SimdInstruction(0xCD)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ShrU(Vector128<byte> v, int count) => Vector128.ShiftRightLogical(v.AsUInt64(), count & 63).AsByte();

    // ------------------------------------------------------------------------------------------------------------
    // Integers
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0x60)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Abs(Vector128<byte> v) => Vector128.Abs(v.AsSByte()).AsByte();

    [SimdInstruction(0x61)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Neg(Vector128<byte> v) => Vector128.Negate(v.AsSByte()).AsByte();

    [SimdInstruction(0x80)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Abs(Vector128<byte> v) => Vector128.Abs(v.AsInt16()).AsByte();

    [SimdInstruction(0x81)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Neg(Vector128<byte> v) => Vector128.Negate(v.AsInt16()).AsByte();

    [SimdInstruction(0xA0)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Abs(Vector128<byte> v) => Vector128.Abs(v.AsInt32()).AsByte();

    [SimdInstruction(0xA1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Neg(Vector128<byte> v) => Vector128.Negate(v.AsInt32()).AsByte();

    [SimdInstruction(0xC0)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Abs(Vector128<byte> v) => Vector128.Abs(v.AsInt64()).AsByte();

    [SimdInstruction(0xC1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Neg(Vector128<byte> v) => Vector128.Negate(v.AsInt64()).AsByte();

    [SimdInstruction(0x6E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Add(Vector128<byte> a, Vector128<byte> b) => a + b;

    [SimdInstruction(0x71)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Sub(Vector128<byte> a, Vector128<byte> b) => a - b;

    [SimdInstruction(0x8E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Add(Vector128<byte> a, Vector128<byte> b) => (a.AsInt16() + b.AsInt16()).AsByte();

    [SimdInstruction(0x91)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Sub(Vector128<byte> a, Vector128<byte> b) => (a.AsInt16() - b.AsInt16()).AsByte();

    [SimdInstruction(0x95)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Mul(Vector128<byte> a, Vector128<byte> b) => (a.AsInt16() * b.AsInt16()).AsByte();

    [SimdInstruction(0xAE)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Add(Vector128<byte> a, Vector128<byte> b) => (a.AsInt32() + b.AsInt32()).AsByte();

    [SimdInstruction(0xB1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Sub(Vector128<byte> a, Vector128<byte> b) => (a.AsInt32() - b.AsInt32()).AsByte();

    [SimdInstruction(0xB5)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4Mul(Vector128<byte> a, Vector128<byte> b) => (a.AsInt32() * b.AsInt32()).AsByte();

    [SimdInstruction(0xCE)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Add(Vector128<byte> a, Vector128<byte> b) => (a.AsInt64() + b.AsInt64()).AsByte();

    [SimdInstruction(0xD1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Sub(Vector128<byte> a, Vector128<byte> b) => (a.AsInt64() - b.AsInt64()).AsByte();

    [SimdInstruction(0xD5)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2Mul(Vector128<byte> a, Vector128<byte> b) => (a.AsInt64() * b.AsInt64()).AsByte();

    [SimdInstruction(0x6F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16AddSatS(Vector128<byte> a, Vector128<byte> b) => Vector128.AddSaturate(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x70)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16AddSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.AddSaturate(a, b);

    [SimdInstruction(0x72)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16SubSatS(Vector128<byte> a, Vector128<byte> b) => Vector128.SubtractSaturate(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x73)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16SubSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.SubtractSaturate(a, b);

    [SimdInstruction(0x8F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8AddSatS(Vector128<byte> a, Vector128<byte> b) => Vector128.AddSaturate(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x90)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8AddSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.AddSaturate(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x92)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8SubSatS(Vector128<byte> a, Vector128<byte> b) => Vector128.SubtractSaturate(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x93)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8SubSatU(Vector128<byte> a, Vector128<byte> b) => Vector128.SubtractSaturate(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x76)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16MinS(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x77)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16MinU(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a, b);

    [SimdInstruction(0x78)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16MaxS(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a.AsSByte(), b.AsSByte()).AsByte();

    [SimdInstruction(0x79)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16MaxU(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a, b);

    [SimdInstruction(0x96)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8MinS(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x97)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8MinU(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0x98)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8MaxS(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x99)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8MaxU(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a.AsUInt16(), b.AsUInt16()).AsByte();

    [SimdInstruction(0xB6)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4MinS(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0xB7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4MinU(Vector128<byte> a, Vector128<byte> b) => Vector128.Min(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0xB8)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4MaxS(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0xB9)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4MaxU(Vector128<byte> a, Vector128<byte> b) => Vector128.Max(a.AsUInt32(), b.AsUInt32()).AsByte();

    [SimdInstruction(0x7B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16AvgrU(Vector128<byte> a, Vector128<byte> b)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.FusedAddRoundedHalving(a, b);

        if (Sse2.IsSupported)
            return Sse2.Average(a, b);

        // (a + b + 1) >> 1 without overflow
        return (a | b) - Vector128.ShiftRightLogical(a ^ b, 1);
    }

    [SimdInstruction(0x9B)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8AvgrU(Vector128<byte> a, Vector128<byte> b)
    {
        var x = a.AsUInt16();
        var y = b.AsUInt16();
        if (AdvSimd.IsSupported)
            return AdvSimd.FusedAddRoundedHalving(x, y).AsByte();

        if (Sse2.IsSupported)
            return Sse2.Average(x, y).AsByte();

        return ((x | y) - Vector128.ShiftRightLogical(x ^ y, 1)).AsByte();
    }

    [SimdInstruction(0x62)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16Popcnt(Vector128<byte> v)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.PopCount(v);

        // The number of bits of each half of the bytes
        var counts = Vector128.Create((byte)0, 1, 1, 2, 1, 2, 2, 3, 1, 2, 2, 3, 2, 3, 3, 4);
        var mask = Vector128.Create((byte)0x0F);
        return Vector128.Shuffle(counts, v & mask) + Vector128.Shuffle(counts, Vector128.ShiftRightLogical(v, 4));
    }

    [SimdInstruction(0x82, 0x111)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8Q15MulrSatS(Vector128<byte> a, Vector128<byte> b)
    {
        // (a * b + 0x4000) >> 15, saturated
        var x = a.AsInt16();
        var y = b.AsInt16();
        if (AdvSimd.IsSupported)
            return AdvSimd.MultiplyRoundedDoublingSaturateHigh(x, y).AsByte();

        var round = Vector128.Create(0x4000);
        var low = Vector128.ShiftRightArithmetic((Vector128.WidenLower(x) * Vector128.WidenLower(y)) + round, 15);
        var high = Vector128.ShiftRightArithmetic((Vector128.WidenUpper(x) * Vector128.WidenUpper(y)) + round, 15);
        return Vector128.NarrowWithSaturation(low, high).AsByte();
    }

    [SimdInstruction(0x65)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16NarrowI16x8S(Vector128<byte> a, Vector128<byte> b) => Vector128.NarrowWithSaturation(a.AsInt16(), b.AsInt16()).AsByte();

    [SimdInstruction(0x66)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I8x16NarrowI16x8U(Vector128<byte> a, Vector128<byte> b)
    {
        // The negative numbers give 0: the others are the same as unsigned numbers
        var low = Vector128.Max(a.AsInt16(), Vector128<short>.Zero).AsUInt16();
        var high = Vector128.Max(b.AsInt16(), Vector128<short>.Zero).AsUInt16();
        return Vector128.NarrowWithSaturation(low, high);
    }

    [SimdInstruction(0x85)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8NarrowI32x4S(Vector128<byte> a, Vector128<byte> b) => Vector128.NarrowWithSaturation(a.AsInt32(), b.AsInt32()).AsByte();

    [SimdInstruction(0x86)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8NarrowI32x4U(Vector128<byte> a, Vector128<byte> b)
    {
        var low = Vector128.Max(a.AsInt32(), Vector128<int>.Zero).AsUInt32();
        var high = Vector128.Max(b.AsInt32(), Vector128<int>.Zero).AsUInt32();
        return Vector128.NarrowWithSaturation(low, high).AsByte();
    }

    [SimdInstruction(0x87)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtendLowI8x16S(Vector128<byte> v) => Vector128.WidenLower(v.AsSByte()).AsByte();

    [SimdInstruction(0x88)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtendHighI8x16S(Vector128<byte> v) => Vector128.WidenUpper(v.AsSByte()).AsByte();

    [SimdInstruction(0x89)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtendLowI8x16U(Vector128<byte> v) => Vector128.WidenLower(v).AsByte();

    [SimdInstruction(0x8A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtendHighI8x16U(Vector128<byte> v) => Vector128.WidenUpper(v).AsByte();

    [SimdInstruction(0xA7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtendLowI16x8S(Vector128<byte> v) => Vector128.WidenLower(v.AsInt16()).AsByte();

    [SimdInstruction(0xA8)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtendHighI16x8S(Vector128<byte> v) => Vector128.WidenUpper(v.AsInt16()).AsByte();

    [SimdInstruction(0xA9)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtendLowI16x8U(Vector128<byte> v) => Vector128.WidenLower(v.AsUInt16()).AsByte();

    [SimdInstruction(0xAA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtendHighI16x8U(Vector128<byte> v) => Vector128.WidenUpper(v.AsUInt16()).AsByte();

    [SimdInstruction(0xC7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtendLowI32x4S(Vector128<byte> v) => Vector128.WidenLower(v.AsInt32()).AsByte();

    [SimdInstruction(0xC8)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtendHighI32x4S(Vector128<byte> v) => Vector128.WidenUpper(v.AsInt32()).AsByte();

    [SimdInstruction(0xC9)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtendLowI32x4U(Vector128<byte> v) => Vector128.WidenLower(v.AsUInt32()).AsByte();

    [SimdInstruction(0xCA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtendHighI32x4U(Vector128<byte> v) => Vector128.WidenUpper(v.AsUInt32()).AsByte();

    [SimdInstruction(0x9C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtmulLowI8x16S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a.AsSByte()) * Vector128.WidenLower(b.AsSByte())).AsByte();

    [SimdInstruction(0x9D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtmulHighI8x16S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a.AsSByte()) * Vector128.WidenUpper(b.AsSByte())).AsByte();

    [SimdInstruction(0x9E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtmulLowI8x16U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a) * Vector128.WidenLower(b)).AsByte();

    [SimdInstruction(0x9F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtmulHighI8x16U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a) * Vector128.WidenUpper(b)).AsByte();

    [SimdInstruction(0xBC)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtmulLowI16x8S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a.AsInt16()) * Vector128.WidenLower(b.AsInt16())).AsByte();

    [SimdInstruction(0xBD)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtmulHighI16x8S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a.AsInt16()) * Vector128.WidenUpper(b.AsInt16())).AsByte();

    [SimdInstruction(0xBE)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtmulLowI16x8U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a.AsUInt16()) * Vector128.WidenLower(b.AsUInt16())).AsByte();

    [SimdInstruction(0xBF)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtmulHighI16x8U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a.AsUInt16()) * Vector128.WidenUpper(b.AsUInt16())).AsByte();

    [SimdInstruction(0xDC)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtmulLowI32x4S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a.AsInt32()) * Vector128.WidenLower(b.AsInt32())).AsByte();

    [SimdInstruction(0xDD)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtmulHighI32x4S(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a.AsInt32()) * Vector128.WidenUpper(b.AsInt32())).AsByte();

    [SimdInstruction(0xDE)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtmulLowI32x4U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenLower(a.AsUInt32()) * Vector128.WidenLower(b.AsUInt32())).AsByte();

    [SimdInstruction(0xDF)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I64x2ExtmulHighI32x4U(Vector128<byte> a, Vector128<byte> b) => (Vector128.WidenUpper(a.AsUInt32()) * Vector128.WidenUpper(b.AsUInt32())).AsByte();

    [SimdInstruction(0x7C)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtaddPairwiseI8x16S(Vector128<byte> v)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.AddPairwiseWidening(v.AsSByte()).AsByte();

        var lanes = v.AsInt16();
        return (Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(lanes, 8), 8) + Vector128.ShiftRightArithmetic(lanes, 8)).AsByte();
    }

    [SimdInstruction(0x7D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8ExtaddPairwiseI8x16U(Vector128<byte> v)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.AddPairwiseWidening(v).AsByte();

        var lanes = v.AsUInt16();
        return ((lanes & Vector128.Create((ushort)0x00FF)) + Vector128.ShiftRightLogical(lanes, 8)).AsByte();
    }

    [SimdInstruction(0x7E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtaddPairwiseI16x8S(Vector128<byte> v)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.AddPairwiseWidening(v.AsInt16()).AsByte();

        var lanes = v.AsInt32();
        return (Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(lanes, 16), 16) + Vector128.ShiftRightArithmetic(lanes, 16)).AsByte();
    }

    [SimdInstruction(0x7F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4ExtaddPairwiseI16x8U(Vector128<byte> v)
    {
        if (AdvSimd.IsSupported)
            return AdvSimd.AddPairwiseWidening(v.AsUInt16()).AsByte();

        var lanes = v.AsUInt32();
        return ((lanes & Vector128.Create(0x0000_FFFFu)) + Vector128.ShiftRightLogical(lanes, 16)).AsByte();
    }

    [SimdInstruction(0xBA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4DotI16x8S(Vector128<byte> a, Vector128<byte> b)
    {
        if (AdvSimd.Arm64.IsSupported)
        {
            var low = AdvSimd.MultiplyWideningLower(a.AsInt16().GetLower(), b.AsInt16().GetLower());
            var high = AdvSimd.MultiplyWideningUpper(a.AsInt16(), b.AsInt16());
            return AdvSimd.Arm64.AddPairwise(low, high).AsByte();
        }

        if (Sse2.IsSupported)
            return Sse2.MultiplyAddAdjacent(a.AsInt16(), b.AsInt16()).AsByte();

        var x = a.AsInt32();
        var y = b.AsInt32();
        var even = Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(x, 16), 16) * Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(y, 16), 16);
        return (even + (Vector128.ShiftRightArithmetic(x, 16) * Vector128.ShiftRightArithmetic(y, 16))).AsByte();
    }

    [SimdInstruction(0x112)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I16x8RelaxedDotI8x16I7x16S(Vector128<byte> a, Vector128<byte> b)
    {
        // The second operand is interpreted as signed
        var x = a.AsInt16();
        var y = b.AsInt16();
        var even = Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(x, 8), 8) * Vector128.ShiftRightArithmetic(Vector128.ShiftLeft(y, 8), 8);
        return (even + (Vector128.ShiftRightArithmetic(x, 8) * Vector128.ShiftRightArithmetic(y, 8))).AsByte();
    }

    [SimdInstruction(0x113)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4RelaxedDotI8x16I7x16AddS(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => (I32x4ExtaddPairwiseI16x8S(I16x8RelaxedDotI8x16I7x16S(a, b)).AsInt32() + c.AsInt32()).AsByte();

    // ------------------------------------------------------------------------------------------------------------
    // Floating-point numbers
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0xE4)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Add(Vector128<byte> a, Vector128<byte> b) => (a.AsSingle() + b.AsSingle()).AsByte();

    [SimdInstruction(0xE5)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Sub(Vector128<byte> a, Vector128<byte> b) => (a.AsSingle() - b.AsSingle()).AsByte();

    [SimdInstruction(0xE6)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Mul(Vector128<byte> a, Vector128<byte> b) => (a.AsSingle() * b.AsSingle()).AsByte();

    [SimdInstruction(0xE7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Div(Vector128<byte> a, Vector128<byte> b) => (a.AsSingle() / b.AsSingle()).AsByte();

    [SimdInstruction(0xE8, 0x10D)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Min(Vector128<byte> a, Vector128<byte> b)
    {
        // A NaN gives the canonical NaN, as Numerics.Min
        var x = a.AsSingle();
        var y = b.AsSingle();
        var ordered = Vector128.Equals(x, x) & Vector128.Equals(y, y);
        return Vector128.ConditionalSelect(ordered, Vector128.Min(x, y), Vector128.Create(float.NaN)).AsByte();
    }

    [SimdInstruction(0xE9, 0x10E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Max(Vector128<byte> a, Vector128<byte> b)
    {
        // A NaN gives the canonical NaN, as Numerics.Max
        var x = a.AsSingle();
        var y = b.AsSingle();
        var ordered = Vector128.Equals(x, x) & Vector128.Equals(y, y);
        return Vector128.ConditionalSelect(ordered, Vector128.Max(x, y), Vector128.Create(float.NaN)).AsByte();
    }

    [SimdInstruction(0xEA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Pmin(Vector128<byte> a, Vector128<byte> b) => Vector128.ConditionalSelect(Vector128.LessThan(b.AsSingle(), a.AsSingle()).AsByte(), b, a);

    [SimdInstruction(0xEB)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Pmax(Vector128<byte> a, Vector128<byte> b) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsSingle(), b.AsSingle()).AsByte(), b, a);

    [SimdInstruction(0xF0)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Add(Vector128<byte> a, Vector128<byte> b) => (a.AsDouble() + b.AsDouble()).AsByte();

    [SimdInstruction(0xF1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Sub(Vector128<byte> a, Vector128<byte> b) => (a.AsDouble() - b.AsDouble()).AsByte();

    [SimdInstruction(0xF2)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Mul(Vector128<byte> a, Vector128<byte> b) => (a.AsDouble() * b.AsDouble()).AsByte();

    [SimdInstruction(0xF3)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Div(Vector128<byte> a, Vector128<byte> b) => (a.AsDouble() / b.AsDouble()).AsByte();

    [SimdInstruction(0xF4, 0x10F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Min(Vector128<byte> a, Vector128<byte> b)
    {
        // A NaN gives the canonical NaN, as Numerics.Min
        var x = a.AsDouble();
        var y = b.AsDouble();
        var ordered = Vector128.Equals(x, x) & Vector128.Equals(y, y);
        return Vector128.ConditionalSelect(ordered, Vector128.Min(x, y), Vector128.Create(double.NaN)).AsByte();
    }

    [SimdInstruction(0xF5, 0x110)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Max(Vector128<byte> a, Vector128<byte> b)
    {
        // A NaN gives the canonical NaN, as Numerics.Max
        var x = a.AsDouble();
        var y = b.AsDouble();
        var ordered = Vector128.Equals(x, x) & Vector128.Equals(y, y);
        return Vector128.ConditionalSelect(ordered, Vector128.Max(x, y), Vector128.Create(double.NaN)).AsByte();
    }

    [SimdInstruction(0xF6)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Pmin(Vector128<byte> a, Vector128<byte> b) => Vector128.ConditionalSelect(Vector128.LessThan(b.AsDouble(), a.AsDouble()).AsByte(), b, a);

    [SimdInstruction(0xF7)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Pmax(Vector128<byte> a, Vector128<byte> b) => Vector128.ConditionalSelect(Vector128.LessThan(a.AsDouble(), b.AsDouble()).AsByte(), b, a);

    [SimdInstruction(0xE0)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Abs(Vector128<byte> v) => (v.AsUInt32() & Vector128.Create(0x7FFF_FFFFu)).AsByte();

    [SimdInstruction(0xE1)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Neg(Vector128<byte> v) => (v.AsUInt32() ^ Vector128.Create(0x8000_0000u)).AsByte();

    [SimdInstruction(0xE3)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Sqrt(Vector128<byte> v) => Vector128.Sqrt(v.AsSingle()).AsByte();

    [SimdInstruction(0xEC)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Abs(Vector128<byte> v) => (v.AsUInt64() & Vector128.Create(0x7FFF_FFFF_FFFF_FFFFul)).AsByte();

    [SimdInstruction(0xED)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Neg(Vector128<byte> v) => (v.AsUInt64() ^ Vector128.Create(0x8000_0000_0000_0000ul)).AsByte();

    [SimdInstruction(0xEF)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Sqrt(Vector128<byte> v) => Vector128.Sqrt(v.AsDouble()).AsByte();

    [SimdInstruction(0x67)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Ceil(Vector128<byte> v)
    {
        var x = v.AsSingle();
        return QuietNaN(x, Vector128.Ceiling(x)).AsByte();
    }

    [SimdInstruction(0x68)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Floor(Vector128<byte> v)
    {
        var x = v.AsSingle();
        return QuietNaN(x, Vector128.Floor(x)).AsByte();
    }

    [SimdInstruction(0x69)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Trunc(Vector128<byte> v)
    {
        var x = v.AsSingle();
        return QuietNaN(x, Vector128.Truncate(x)).AsByte();
    }

    [SimdInstruction(0x6A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4Nearest(Vector128<byte> v)
    {
        var x = v.AsSingle();
        return QuietNaN(x, Vector128.Round(x)).AsByte();
    }

    [SimdInstruction(0x74)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Ceil(Vector128<byte> v)
    {
        var x = v.AsDouble();
        return QuietNaN(x, Vector128.Ceiling(x)).AsByte();
    }

    [SimdInstruction(0x75)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Floor(Vector128<byte> v)
    {
        var x = v.AsDouble();
        return QuietNaN(x, Vector128.Floor(x)).AsByte();
    }

    [SimdInstruction(0x7A)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Trunc(Vector128<byte> v)
    {
        var x = v.AsDouble();
        return QuietNaN(x, Vector128.Truncate(x)).AsByte();
    }

    [SimdInstruction(0x94)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2Nearest(Vector128<byte> v)
    {
        var x = v.AsDouble();
        return QuietNaN(x, Vector128.Round(x)).AsByte();
    }

    [SimdInstruction(0x105)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4RelaxedMadd(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => Vector128.FusedMultiplyAdd(a.AsSingle(), b.AsSingle(), c.AsSingle()).AsByte();

    [SimdInstruction(0x106)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4RelaxedNmadd(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => Vector128.FusedMultiplyAdd(-a.AsSingle(), b.AsSingle(), c.AsSingle()).AsByte();

    [SimdInstruction(0x107)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2RelaxedMadd(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => Vector128.FusedMultiplyAdd(a.AsDouble(), b.AsDouble(), c.AsDouble()).AsByte();

    [SimdInstruction(0x108)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2RelaxedNmadd(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => Vector128.FusedMultiplyAdd(-a.AsDouble(), b.AsDouble(), c.AsDouble()).AsByte();

    // ------------------------------------------------------------------------------------------------------------
    // Conversions
    // ------------------------------------------------------------------------------------------------------------

    [SimdInstruction(0x5E)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4DemoteF64x2Zero(Vector128<byte> v) => Vector128.Narrow(v.AsDouble(), Vector128<double>.Zero).AsByte();

    [SimdInstruction(0x5F)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2PromoteLowF32x4(Vector128<byte> v) => Vector128.WidenLower(v.AsSingle()).AsByte();

    [SimdInstruction(0xF8, 0x101)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4TruncSatF32x4S(Vector128<byte> v) => Vector128.ConvertToInt32(v.AsSingle()).AsByte();

    [SimdInstruction(0xF9, 0x102)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4TruncSatF32x4U(Vector128<byte> v) => Vector128.ConvertToUInt32(v.AsSingle()).AsByte();

    [SimdInstruction(0xFA)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4ConvertI32x4S(Vector128<byte> v) => Vector128.ConvertToSingle(v.AsInt32()).AsByte();

    [SimdInstruction(0xFB)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F32x4ConvertI32x4U(Vector128<byte> v) => Vector128.ConvertToSingle(v.AsUInt32()).AsByte();

    [SimdInstruction(0xFC, 0x103)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4TruncSatF64x2SZero(Vector128<byte> v)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ExtractNarrowingSaturateLower(AdvSimd.Arm64.ConvertToInt64RoundToZero(v.AsDouble())).ToVector128().AsByte();

        var d = v.AsDouble();
        return Vector128.Create(Numerics.TruncSatI32(d.GetElement(0)), Numerics.TruncSatI32(d.GetElement(1)), 0, 0).AsByte();
    }

    [SimdInstruction(0xFD, 0x104)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> I32x4TruncSatF64x2UZero(Vector128<byte> v)
    {
        if (AdvSimd.Arm64.IsSupported)
            return AdvSimd.ExtractNarrowingSaturateLower(AdvSimd.Arm64.ConvertToUInt64RoundToZero(v.AsDouble())).ToVector128().AsByte();

        var d = v.AsDouble();
        return Vector128.Create(Numerics.TruncSatU32(d.GetElement(0)), Numerics.TruncSatU32(d.GetElement(1)), 0, 0).AsByte();
    }

    [SimdInstruction(0xFE)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2ConvertLowI32x4S(Vector128<byte> v)
    {
        if (Sse2.IsSupported)
            return Sse2.ConvertToVector128Double(v.AsInt32()).AsByte();

        return Vector128.ConvertToDouble(Vector128.WidenLower(v.AsInt32())).AsByte();
    }

    [SimdInstruction(0xFF)]
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> F64x2ConvertLowI32x4U(Vector128<byte> v) => Vector128.ConvertToDouble(Vector128.WidenLower(v.AsUInt32())).AsByte();
}

/// <summary>The opcodes (after the prefix 0xFD) that a method of <see cref="SimdOps"/> implements.</summary>
[AttributeUsage(AttributeTargets.Method)]
internal sealed class SimdInstructionAttribute(params int[] opcodes) : Attribute
{
    public int[] Opcodes { get; } = opcodes;
}
