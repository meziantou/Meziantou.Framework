using System.Runtime.Intrinsics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// The vector instructions of the interpreter (https://webassembly.github.io/spec/core/exec/instructions.html#vector-instructions):
/// the opcode selects the method of <see cref="SimdOps"/>. The relaxed instructions have their deterministic semantics
/// (https://github.com/WebAssembly/relaxed-simd/blob/main/proposals/relaxed-simd/Overview.md).
/// </summary>
internal static class Simd
{
    public static Vector128<byte> ToVector(long low, long high) => Vector128.Create(low, high).AsByte();

    public static void Store(Vector128<byte> value, ref Slot slot)
    {
        var lanes = value.AsInt64();
        slot.A = lanes.GetElement(0);
        slot.B = lanes.GetElement(1);
        slot.R = null;
    }

    /// <summary>i8x16.shuffle: the lanes 0 to 15 select the bytes of <paramref name="a"/>, and the lanes 16 to 31 the bytes of <paramref name="b"/>.</summary>
    public static Vector128<byte> Shuffle(Vector128<byte> a, Vector128<byte> b, long low, long high)
    {
        // A lane out of a vector gives 0 (an unsigned number: the lanes of a are greater than 15 for b)
        var lanes = ToVector(low, high);
        return Vector128.Shuffle(a, lanes) | Vector128.Shuffle(b, lanes - Vector128.Create((byte)16));
    }

    public static Vector128<byte> Splat(int opcode, long value) => opcode switch
    {
        0x0F => SimdOps.I8x16Splat(value),
        0x10 => SimdOps.I16x8Splat(value),
        0x11 => SimdOps.I32x4Splat(value),
        0x12 => SimdOps.I64x2Splat(value),
        0x13 => SimdOps.F32x4Splat(value),
        0x14 => SimdOps.F64x2Splat(value),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static long ExtractLane(int opcode, Vector128<byte> v, int lane) => opcode switch
    {
        0x15 => SimdOps.I8x16ExtractLaneS(v, lane),
        0x16 => SimdOps.I8x16ExtractLaneU(v, lane),
        0x18 => SimdOps.I16x8ExtractLaneS(v, lane),
        0x19 => SimdOps.I16x8ExtractLaneU(v, lane),
        0x1B or 0x1F => SimdOps.I32x4ExtractLane(v, lane),
        0x1D or 0x21 => SimdOps.I64x2ExtractLane(v, lane),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static Vector128<byte> ReplaceLane(int opcode, Vector128<byte> v, int lane, long value) => opcode switch
    {
        0x17 => SimdOps.I8x16ReplaceLane(v, lane, value),
        0x1A => SimdOps.I16x8ReplaceLane(v, lane, value),
        0x1C or 0x20 => SimdOps.I32x4ReplaceLane(v, lane, value),
        0x1E or 0x22 => SimdOps.I64x2ReplaceLane(v, lane, value),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static long Test(int opcode, Vector128<byte> v) => opcode switch
    {
        0x53 => SimdOps.V128AnyTrue(v),
        0x63 => SimdOps.I8x16AllTrue(v),
        0x64 => SimdOps.I8x16Bitmask(v),
        0x83 => SimdOps.I16x8AllTrue(v),
        0x84 => SimdOps.I16x8Bitmask(v),
        0xA3 => SimdOps.I32x4AllTrue(v),
        0xA4 => SimdOps.I32x4Bitmask(v),
        0xC3 => SimdOps.I64x2AllTrue(v),
        0xC4 => SimdOps.I64x2Bitmask(v),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static Vector128<byte> Shift(int opcode, Vector128<byte> v, int count) => opcode switch
    {
        0x6B => SimdOps.I8x16Shl(v, count),
        0x6C => SimdOps.I8x16ShrS(v, count),
        0x6D => SimdOps.I8x16ShrU(v, count),
        0x8B => SimdOps.I16x8Shl(v, count),
        0x8C => SimdOps.I16x8ShrS(v, count),
        0x8D => SimdOps.I16x8ShrU(v, count),
        0xAB => SimdOps.I32x4Shl(v, count),
        0xAC => SimdOps.I32x4ShrS(v, count),
        0xAD => SimdOps.I32x4ShrU(v, count),
        0xCB => SimdOps.I64x2Shl(v, count),
        0xCC => SimdOps.I64x2ShrS(v, count),
        0xCD => SimdOps.I64x2ShrU(v, count),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static Vector128<byte> Unary(int opcode, Vector128<byte> v) => opcode switch
    {
        0x4D => SimdOps.V128Not(v),
        0x5E => SimdOps.F32x4DemoteF64x2Zero(v),
        0x5F => SimdOps.F64x2PromoteLowF32x4(v),
        0x60 => SimdOps.I8x16Abs(v),
        0x61 => SimdOps.I8x16Neg(v),
        0x62 => SimdOps.I8x16Popcnt(v),
        0x67 => SimdOps.F32x4Ceil(v),
        0x68 => SimdOps.F32x4Floor(v),
        0x69 => SimdOps.F32x4Trunc(v),
        0x6A => SimdOps.F32x4Nearest(v),
        0x74 => SimdOps.F64x2Ceil(v),
        0x75 => SimdOps.F64x2Floor(v),
        0x7A => SimdOps.F64x2Trunc(v),
        0x7C => SimdOps.I16x8ExtaddPairwiseI8x16S(v),
        0x7D => SimdOps.I16x8ExtaddPairwiseI8x16U(v),
        0x7E => SimdOps.I32x4ExtaddPairwiseI16x8S(v),
        0x7F => SimdOps.I32x4ExtaddPairwiseI16x8U(v),
        0x80 => SimdOps.I16x8Abs(v),
        0x81 => SimdOps.I16x8Neg(v),
        0x87 => SimdOps.I16x8ExtendLowI8x16S(v),
        0x88 => SimdOps.I16x8ExtendHighI8x16S(v),
        0x89 => SimdOps.I16x8ExtendLowI8x16U(v),
        0x8A => SimdOps.I16x8ExtendHighI8x16U(v),
        0x94 => SimdOps.F64x2Nearest(v),
        0xA0 => SimdOps.I32x4Abs(v),
        0xA1 => SimdOps.I32x4Neg(v),
        0xA7 => SimdOps.I32x4ExtendLowI16x8S(v),
        0xA8 => SimdOps.I32x4ExtendHighI16x8S(v),
        0xA9 => SimdOps.I32x4ExtendLowI16x8U(v),
        0xAA => SimdOps.I32x4ExtendHighI16x8U(v),
        0xC0 => SimdOps.I64x2Abs(v),
        0xC1 => SimdOps.I64x2Neg(v),
        0xC7 => SimdOps.I64x2ExtendLowI32x4S(v),
        0xC8 => SimdOps.I64x2ExtendHighI32x4S(v),
        0xC9 => SimdOps.I64x2ExtendLowI32x4U(v),
        0xCA => SimdOps.I64x2ExtendHighI32x4U(v),
        0xE0 => SimdOps.F32x4Abs(v),
        0xE1 => SimdOps.F32x4Neg(v),
        0xE3 => SimdOps.F32x4Sqrt(v),
        0xEC => SimdOps.F64x2Abs(v),
        0xED => SimdOps.F64x2Neg(v),
        0xEF => SimdOps.F64x2Sqrt(v),
        0xF8 or 0x101 => SimdOps.I32x4TruncSatF32x4S(v),
        0xF9 or 0x102 => SimdOps.I32x4TruncSatF32x4U(v),
        0xFA => SimdOps.F32x4ConvertI32x4S(v),
        0xFB => SimdOps.F32x4ConvertI32x4U(v),
        0xFC or 0x103 => SimdOps.I32x4TruncSatF64x2SZero(v),
        0xFD or 0x104 => SimdOps.I32x4TruncSatF64x2UZero(v),
        0xFE => SimdOps.F64x2ConvertLowI32x4S(v),
        0xFF => SimdOps.F64x2ConvertLowI32x4U(v),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static Vector128<byte> Binary(int opcode, Vector128<byte> a, Vector128<byte> b) => opcode switch
    {
        0x0E or 0x100 => SimdOps.I8x16Swizzle(a, b),
        0x23 => SimdOps.I8x16Eq(a, b),
        0x24 => SimdOps.I8x16Ne(a, b),
        0x25 => SimdOps.I8x16LtS(a, b),
        0x26 => SimdOps.I8x16LtU(a, b),
        0x27 => SimdOps.I8x16GtS(a, b),
        0x28 => SimdOps.I8x16GtU(a, b),
        0x29 => SimdOps.I8x16LeS(a, b),
        0x2A => SimdOps.I8x16LeU(a, b),
        0x2B => SimdOps.I8x16GeS(a, b),
        0x2C => SimdOps.I8x16GeU(a, b),
        0x2D => SimdOps.I16x8Eq(a, b),
        0x2E => SimdOps.I16x8Ne(a, b),
        0x2F => SimdOps.I16x8LtS(a, b),
        0x30 => SimdOps.I16x8LtU(a, b),
        0x31 => SimdOps.I16x8GtS(a, b),
        0x32 => SimdOps.I16x8GtU(a, b),
        0x33 => SimdOps.I16x8LeS(a, b),
        0x34 => SimdOps.I16x8LeU(a, b),
        0x35 => SimdOps.I16x8GeS(a, b),
        0x36 => SimdOps.I16x8GeU(a, b),
        0x37 => SimdOps.I32x4Eq(a, b),
        0x38 => SimdOps.I32x4Ne(a, b),
        0x39 => SimdOps.I32x4LtS(a, b),
        0x3A => SimdOps.I32x4LtU(a, b),
        0x3B => SimdOps.I32x4GtS(a, b),
        0x3C => SimdOps.I32x4GtU(a, b),
        0x3D => SimdOps.I32x4LeS(a, b),
        0x3E => SimdOps.I32x4LeU(a, b),
        0x3F => SimdOps.I32x4GeS(a, b),
        0x40 => SimdOps.I32x4GeU(a, b),
        0x41 => SimdOps.F32x4Eq(a, b),
        0x42 => SimdOps.F32x4Ne(a, b),
        0x43 => SimdOps.F32x4Lt(a, b),
        0x44 => SimdOps.F32x4Gt(a, b),
        0x45 => SimdOps.F32x4Le(a, b),
        0x46 => SimdOps.F32x4Ge(a, b),
        0x47 => SimdOps.F64x2Eq(a, b),
        0x48 => SimdOps.F64x2Ne(a, b),
        0x49 => SimdOps.F64x2Lt(a, b),
        0x4A => SimdOps.F64x2Gt(a, b),
        0x4B => SimdOps.F64x2Le(a, b),
        0x4C => SimdOps.F64x2Ge(a, b),
        0x4E => SimdOps.V128And(a, b),
        0x4F => SimdOps.V128AndNot(a, b),
        0x50 => SimdOps.V128Or(a, b),
        0x51 => SimdOps.V128Xor(a, b),
        0x65 => SimdOps.I8x16NarrowI16x8S(a, b),
        0x66 => SimdOps.I8x16NarrowI16x8U(a, b),
        0x6E => SimdOps.I8x16Add(a, b),
        0x6F => SimdOps.I8x16AddSatS(a, b),
        0x70 => SimdOps.I8x16AddSatU(a, b),
        0x71 => SimdOps.I8x16Sub(a, b),
        0x72 => SimdOps.I8x16SubSatS(a, b),
        0x73 => SimdOps.I8x16SubSatU(a, b),
        0x76 => SimdOps.I8x16MinS(a, b),
        0x77 => SimdOps.I8x16MinU(a, b),
        0x78 => SimdOps.I8x16MaxS(a, b),
        0x79 => SimdOps.I8x16MaxU(a, b),
        0x7B => SimdOps.I8x16AvgrU(a, b),
        0x82 or 0x111 => SimdOps.I16x8Q15MulrSatS(a, b),
        0x85 => SimdOps.I16x8NarrowI32x4S(a, b),
        0x86 => SimdOps.I16x8NarrowI32x4U(a, b),
        0x8E => SimdOps.I16x8Add(a, b),
        0x8F => SimdOps.I16x8AddSatS(a, b),
        0x90 => SimdOps.I16x8AddSatU(a, b),
        0x91 => SimdOps.I16x8Sub(a, b),
        0x92 => SimdOps.I16x8SubSatS(a, b),
        0x93 => SimdOps.I16x8SubSatU(a, b),
        0x95 => SimdOps.I16x8Mul(a, b),
        0x96 => SimdOps.I16x8MinS(a, b),
        0x97 => SimdOps.I16x8MinU(a, b),
        0x98 => SimdOps.I16x8MaxS(a, b),
        0x99 => SimdOps.I16x8MaxU(a, b),
        0x9B => SimdOps.I16x8AvgrU(a, b),
        0x9C => SimdOps.I16x8ExtmulLowI8x16S(a, b),
        0x9D => SimdOps.I16x8ExtmulHighI8x16S(a, b),
        0x9E => SimdOps.I16x8ExtmulLowI8x16U(a, b),
        0x9F => SimdOps.I16x8ExtmulHighI8x16U(a, b),
        0xAE => SimdOps.I32x4Add(a, b),
        0xB1 => SimdOps.I32x4Sub(a, b),
        0xB5 => SimdOps.I32x4Mul(a, b),
        0xB6 => SimdOps.I32x4MinS(a, b),
        0xB7 => SimdOps.I32x4MinU(a, b),
        0xB8 => SimdOps.I32x4MaxS(a, b),
        0xB9 => SimdOps.I32x4MaxU(a, b),
        0xBA => SimdOps.I32x4DotI16x8S(a, b),
        0xBC => SimdOps.I32x4ExtmulLowI16x8S(a, b),
        0xBD => SimdOps.I32x4ExtmulHighI16x8S(a, b),
        0xBE => SimdOps.I32x4ExtmulLowI16x8U(a, b),
        0xBF => SimdOps.I32x4ExtmulHighI16x8U(a, b),
        0xCE => SimdOps.I64x2Add(a, b),
        0xD1 => SimdOps.I64x2Sub(a, b),
        0xD5 => SimdOps.I64x2Mul(a, b),
        0xD6 => SimdOps.I64x2Eq(a, b),
        0xD7 => SimdOps.I64x2Ne(a, b),
        0xD8 => SimdOps.I64x2LtS(a, b),
        0xD9 => SimdOps.I64x2GtS(a, b),
        0xDA => SimdOps.I64x2LeS(a, b),
        0xDB => SimdOps.I64x2GeS(a, b),
        0xDC => SimdOps.I64x2ExtmulLowI32x4S(a, b),
        0xDD => SimdOps.I64x2ExtmulHighI32x4S(a, b),
        0xDE => SimdOps.I64x2ExtmulLowI32x4U(a, b),
        0xDF => SimdOps.I64x2ExtmulHighI32x4U(a, b),
        0xE4 => SimdOps.F32x4Add(a, b),
        0xE5 => SimdOps.F32x4Sub(a, b),
        0xE6 => SimdOps.F32x4Mul(a, b),
        0xE7 => SimdOps.F32x4Div(a, b),
        0xE8 or 0x10D => SimdOps.F32x4Min(a, b),
        0xE9 or 0x10E => SimdOps.F32x4Max(a, b),
        0xEA => SimdOps.F32x4Pmin(a, b),
        0xEB => SimdOps.F32x4Pmax(a, b),
        0xF0 => SimdOps.F64x2Add(a, b),
        0xF1 => SimdOps.F64x2Sub(a, b),
        0xF2 => SimdOps.F64x2Mul(a, b),
        0xF3 => SimdOps.F64x2Div(a, b),
        0xF4 or 0x10F => SimdOps.F64x2Min(a, b),
        0xF5 or 0x110 => SimdOps.F64x2Max(a, b),
        0xF6 => SimdOps.F64x2Pmin(a, b),
        0xF7 => SimdOps.F64x2Pmax(a, b),
        0x112 => SimdOps.I16x8RelaxedDotI8x16I7x16S(a, b),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };

    public static Vector128<byte> Ternary(int opcode, Vector128<byte> a, Vector128<byte> b, Vector128<byte> c) => opcode switch
    {
        0x52 or 0x109 or 0x10A or 0x10B or 0x10C => SimdOps.V128Bitselect(a, b, c),
        0x105 => SimdOps.F32x4RelaxedMadd(a, b, c),
        0x106 => SimdOps.F32x4RelaxedNmadd(a, b, c),
        0x107 => SimdOps.F64x2RelaxedMadd(a, b, c),
        0x108 => SimdOps.F64x2RelaxedNmadd(a, b, c),
        0x113 => SimdOps.I32x4RelaxedDotI8x16I7x16AddS(a, b, c),
        _ => throw new InvalidOperationException("Unknown vector instruction " + opcode),
    };
}
