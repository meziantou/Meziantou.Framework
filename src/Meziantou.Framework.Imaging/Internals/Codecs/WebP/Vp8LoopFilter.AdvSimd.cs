using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;

namespace Meziantou.Framework.Imaging.Internals;

// The normal filter of a macroblock with inner edges, on Arm64: all the edges of a plane are filtered on one copy of the
// macroblock, which is loaded, transposed for the vertical edges, transposed back for the horizontal ones, and stored once.
// Filtering each edge in the plane makes the loads of an edge wait for the narrower stores of the previous one
internal static partial class Vp8LoopFilter
{
    /// <summary>The scratch space of <see cref="LumaMacroblock"/>: the 16 columns of the macroblock, then its 16 rows.</summary>
    private const int LumaScratchLength = 32 * 16;

    /// <summary>Filters the left edge (if any), the inner vertical edges, the top edge (if any) and the inner horizontal edges of the luma of a macroblock.</summary>
    private static void LumaMacroblock(Span<byte> plane, int offset, int stride, bool hasLeft, bool hasTop, int edgeLimit, int subLimit, int interior, int hevThreshold, Span<byte> scratch)
    {
        // Every pixel read and written is in this slice: the 16 rows, the 4 rows above and the 4 columns on the left when they exist
        var first = offset - (hasTop ? 4 * stride : 0) - (hasLeft ? 4 : 0);
        _ = plane.Slice(first, offset + (15 * stride) + 16 - first);
        ref var origin = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(plane), offset));
        ref var columns = ref unsafe(MemoryMarshal.GetReference(scratch[..LumaScratchLength]));
        ref var rows = ref unsafe(Unsafe.Add(ref columns, 256));
        Transpose16x16(ref origin, stride, ref columns, 16);
        var changed = false;
        if (hasLeft)
        {
            ref var left = ref unsafe(Unsafe.Add(ref origin, -4));
            ref var left8 = ref unsafe(Unsafe.Add(ref left, 8 * stride));
            LoadColumns4(ref left, ref left8, stride, out var p3, out var p2, out var p1, out var p0);
            var q0 = LoadRow(ref columns, 0);
            var q1 = LoadRow(ref columns, 16);
            var q2 = LoadRow(ref columns, 32);
            if (FilterLanes(p3, ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, LoadRow(ref columns, 48), edgeLimit, interior, hevThreshold, macroblock: true))
            {
                StoreColumns4(ref left, ref left8, stride, p3, p2, p1, p0);
                StoreRow(q0, ref columns, 0);
                StoreRow(q1, ref columns, 16);
                StoreRow(q2, ref columns, 32);
                changed = true;
            }
        }

        changed |= InnerEdges(ref columns, subLimit, interior, hevThreshold);
        if (changed)
        {
            Transpose16x16(ref columns, 16, ref rows, 16);
        }
        else
        {
            for (var y = 0; y < 16; y++)
            {
                StoreRow(LoadRow(ref origin, y * stride), ref rows, y * 16);
            }
        }

        if (hasTop)
        {
            var p2 = LoadRow(ref origin, -3 * stride);
            var p1 = LoadRow(ref origin, -2 * stride);
            var p0 = LoadRow(ref origin, -stride);
            var q0 = LoadRow(ref rows, 0);
            var q1 = LoadRow(ref rows, 16);
            var q2 = LoadRow(ref rows, 32);
            if (FilterLanes(LoadRow(ref origin, -4 * stride), ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, LoadRow(ref rows, 48), edgeLimit, interior, hevThreshold, macroblock: true))
            {
                StoreRow(p2, ref origin, -3 * stride);
                StoreRow(p1, ref origin, -2 * stride);
                StoreRow(p0, ref origin, -stride);
                StoreRow(q0, ref rows, 0);
                StoreRow(q1, ref rows, 16);
                StoreRow(q2, ref rows, 32);
                changed = true;
            }
        }

        changed |= InnerEdges(ref rows, subLimit, interior, hevThreshold);
        if (changed)
        {
            for (var y = 0; y < 16; y++)
            {
                StoreRow(LoadRow(ref rows, y * 16), ref origin, y * stride);
            }
        }
    }

    /// <summary>Filters the 3 inner edges of 16 vectors of 16 bytes (the edges are before the vectors 4, 8 and 12).</summary>
    private static bool InnerEdges(ref byte vectors, int subLimit, int interior, int hevThreshold)
    {
        var changed = false;
        for (var edge = 0; edge < 3; edge++)
        {
            var start = edge * 64;
            var p3 = LoadRow(ref vectors, start);
            var p2 = LoadRow(ref vectors, start + 16);
            var p1 = LoadRow(ref vectors, start + 32);
            var p0 = LoadRow(ref vectors, start + 48);
            var q0 = LoadRow(ref vectors, start + 64);
            var q1 = LoadRow(ref vectors, start + 80);
            var q2 = LoadRow(ref vectors, start + 96);
            if (FilterLanes(p3, ref p2, ref p1, ref p0, ref q0, ref q1, ref q2, LoadRow(ref vectors, start + 112), subLimit, interior, hevThreshold, macroblock: false))
            {
                StoreRow(p1, ref vectors, start + 32);
                StoreRow(p0, ref vectors, start + 48);
                StoreRow(q0, ref vectors, start + 64);
                StoreRow(q1, ref vectors, start + 80);
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>The edges of <see cref="LumaMacroblock"/> for the 8x8 blocks of the Cb and Cr planes, which share the vectors (8 bytes each).</summary>
    private static void ChromaMacroblock(Span<byte> u, Span<byte> v, int offset, int stride, bool hasLeft, bool hasTop, int edgeLimit, int subLimit, int interior, int hevThreshold)
    {
        var first = offset - (hasTop ? 4 * stride : 0) - (hasLeft ? 4 : 0);

        // Every pixel read and written is in these slices: the 8 rows, the 4 rows above and the 4 columns on the left when they exist
        _ = u.Slice(first, offset + (7 * stride) + 8 - first);
        _ = v.Slice(first, offset + (7 * stride) + 8 - first);
        ref var uOrigin = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(u), offset));
        ref var vOrigin = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(v), offset));
        var r0 = LoadPair(ref uOrigin, ref vOrigin, 0);
        var r1 = LoadPair(ref uOrigin, ref vOrigin, stride);
        var r2 = LoadPair(ref uOrigin, ref vOrigin, 2 * stride);
        var r3 = LoadPair(ref uOrigin, ref vOrigin, 3 * stride);
        var r4 = LoadPair(ref uOrigin, ref vOrigin, 4 * stride);
        var r5 = LoadPair(ref uOrigin, ref vOrigin, 5 * stride);
        var r6 = LoadPair(ref uOrigin, ref vOrigin, 6 * stride);
        var r7 = LoadPair(ref uOrigin, ref vOrigin, 7 * stride);
        TransposePairs(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        if (hasLeft)
        {
            ref var uLeft = ref unsafe(Unsafe.Add(ref uOrigin, -4));
            ref var vLeft = ref unsafe(Unsafe.Add(ref vOrigin, -4));
            LoadColumns4(ref uLeft, ref vLeft, stride, out var p3, out var p2, out var p1, out var p0);
            if (FilterLanes(p3, ref p2, ref p1, ref p0, ref r0, ref r1, ref r2, r3, edgeLimit, interior, hevThreshold, macroblock: true))
            {
                StoreColumns4(ref uLeft, ref vLeft, stride, p3, p2, p1, p0);
            }
        }

        FilterLanes(r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, r7, subLimit, interior, hevThreshold, macroblock: false);
        TransposePairs(ref r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, ref r7);
        if (hasTop)
        {
            var p2 = LoadPair(ref uOrigin, ref vOrigin, -3 * stride);
            var p1 = LoadPair(ref uOrigin, ref vOrigin, -2 * stride);
            var p0 = LoadPair(ref uOrigin, ref vOrigin, -stride);
            if (FilterLanes(LoadPair(ref uOrigin, ref vOrigin, -4 * stride), ref p2, ref p1, ref p0, ref r0, ref r1, ref r2, r3, edgeLimit, interior, hevThreshold, macroblock: true))
            {
                StorePair(p2, ref uOrigin, ref vOrigin, -3 * stride);
                StorePair(p1, ref uOrigin, ref vOrigin, -2 * stride);
                StorePair(p0, ref uOrigin, ref vOrigin, -stride);
            }
        }

        FilterLanes(r0, ref r1, ref r2, ref r3, ref r4, ref r5, ref r6, r7, subLimit, interior, hevThreshold, macroblock: false);
        StorePair(r0, ref uOrigin, ref vOrigin, 0);
        StorePair(r1, ref uOrigin, ref vOrigin, stride);
        StorePair(r2, ref uOrigin, ref vOrigin, 2 * stride);
        StorePair(r3, ref uOrigin, ref vOrigin, 3 * stride);
        StorePair(r4, ref uOrigin, ref vOrigin, 4 * stride);
        StorePair(r5, ref uOrigin, ref vOrigin, 5 * stride);
        StorePair(r6, ref uOrigin, ref vOrigin, 6 * stride);
        StorePair(r7, ref uOrigin, ref vOrigin, 7 * stride);
    }

    /// <summary>Transposes two 8x8 blocks, one in each half of the vectors.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void TransposePairs(ref Vector128<byte> r0, ref Vector128<byte> r1, ref Vector128<byte> r2, ref Vector128<byte> r3, ref Vector128<byte> r4, ref Vector128<byte> r5, ref Vector128<byte> r6, ref Vector128<byte> r7)
    {
        var a0 = AdvSimd.Arm64.TransposeEven(r0, r1).AsUInt16();
        var a1 = AdvSimd.Arm64.TransposeOdd(r0, r1).AsUInt16();
        var a2 = AdvSimd.Arm64.TransposeEven(r2, r3).AsUInt16();
        var a3 = AdvSimd.Arm64.TransposeOdd(r2, r3).AsUInt16();
        var a4 = AdvSimd.Arm64.TransposeEven(r4, r5).AsUInt16();
        var a5 = AdvSimd.Arm64.TransposeOdd(r4, r5).AsUInt16();
        var a6 = AdvSimd.Arm64.TransposeEven(r6, r7).AsUInt16();
        var a7 = AdvSimd.Arm64.TransposeOdd(r6, r7).AsUInt16();
        var b0 = AdvSimd.Arm64.TransposeEven(a0, a2).AsUInt32();
        var b2 = AdvSimd.Arm64.TransposeOdd(a0, a2).AsUInt32();
        var b1 = AdvSimd.Arm64.TransposeEven(a1, a3).AsUInt32();
        var b3 = AdvSimd.Arm64.TransposeOdd(a1, a3).AsUInt32();
        var b4 = AdvSimd.Arm64.TransposeEven(a4, a6).AsUInt32();
        var b6 = AdvSimd.Arm64.TransposeOdd(a4, a6).AsUInt32();
        var b5 = AdvSimd.Arm64.TransposeEven(a5, a7).AsUInt32();
        var b7 = AdvSimd.Arm64.TransposeOdd(a5, a7).AsUInt32();
        r0 = AdvSimd.Arm64.TransposeEven(b0, b4).AsByte();
        r4 = AdvSimd.Arm64.TransposeOdd(b0, b4).AsByte();
        r1 = AdvSimd.Arm64.TransposeEven(b1, b5).AsByte();
        r5 = AdvSimd.Arm64.TransposeOdd(b1, b5).AsByte();
        r2 = AdvSimd.Arm64.TransposeEven(b2, b6).AsByte();
        r6 = AdvSimd.Arm64.TransposeOdd(b2, b6).AsByte();
        r3 = AdvSimd.Arm64.TransposeEven(b3, b7).AsByte();
        r7 = AdvSimd.Arm64.TransposeOdd(b3, b7).AsByte();
    }

    /// <summary>Loads 4 bytes of 8 rows at <paramref name="first"/> and of 8 rows at <paramref name="second"/>: the bytes <c>k</c> of the 16 rows are in the vector <c>k</c>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void LoadColumns4(ref byte first, ref byte second, int stride, out Vector128<byte> c0, out Vector128<byte> c1, out Vector128<byte> c2, out Vector128<byte> c3)
    {
        var a = LoadRows4(ref first, stride);
        var b = LoadRows4(ref unsafe(Unsafe.Add(ref first, 4 * stride)), stride);
        var c = LoadRows4(ref second, stride);
        var d = LoadRows4(ref unsafe(Unsafe.Add(ref second, 4 * stride)), stride);
        var evenLow = AdvSimd.Arm64.UnzipEven(a, b);
        var oddLow = AdvSimd.Arm64.UnzipOdd(a, b);
        var evenHigh = AdvSimd.Arm64.UnzipEven(c, d);
        var oddHigh = AdvSimd.Arm64.UnzipOdd(c, d);
        c0 = AdvSimd.Arm64.UnzipEven(evenLow, evenHigh);
        c2 = AdvSimd.Arm64.UnzipOdd(evenLow, evenHigh);
        c1 = AdvSimd.Arm64.UnzipEven(oddLow, oddHigh);
        c3 = AdvSimd.Arm64.UnzipOdd(oddLow, oddHigh);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<byte> LoadRows4(ref byte source, int stride)
            => Vector128.Create(
                unsafe(Unsafe.ReadUnaligned<uint>(ref source)),
                unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, stride))),
                unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, 2 * stride))),
                unsafe(Unsafe.ReadUnaligned<uint>(ref Unsafe.Add(ref source, 3 * stride)))).AsByte();
    }

    /// <summary>The inverse of <see cref="LoadColumns4"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreColumns4(ref byte first, ref byte second, int stride, Vector128<byte> c0, Vector128<byte> c1, Vector128<byte> c2, Vector128<byte> c3)
    {
        var low01 = AdvSimd.Arm64.ZipLow(c0, c1).AsUInt16();
        var high01 = AdvSimd.Arm64.ZipHigh(c0, c1).AsUInt16();
        var low23 = AdvSimd.Arm64.ZipLow(c2, c3).AsUInt16();
        var high23 = AdvSimd.Arm64.ZipHigh(c2, c3).AsUInt16();
        StoreRows4(AdvSimd.Arm64.ZipLow(low01, low23).AsUInt32(), ref first, stride);
        StoreRows4(AdvSimd.Arm64.ZipHigh(low01, low23).AsUInt32(), ref unsafe(Unsafe.Add(ref first, 4 * stride)), stride);
        StoreRows4(AdvSimd.Arm64.ZipLow(high01, high23).AsUInt32(), ref second, stride);
        StoreRows4(AdvSimd.Arm64.ZipHigh(high01, high23).AsUInt32(), ref unsafe(Unsafe.Add(ref second, 4 * stride)), stride);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void StoreRows4(Vector128<uint> rows, ref byte destination, int stride)
    {
        unsafe
        {
            Unsafe.WriteUnaligned(ref destination, rows.ToScalar());
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, stride), rows.GetElement(1));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, 2 * stride), rows.GetElement(2));
            Unsafe.WriteUnaligned(ref Unsafe.Add(ref destination, 3 * stride), rows.GetElement(3));
        }
    }

    /// <summary>Transposes a 16x16 block: interleaving the rows <c>r</c> and <c>r + 8</c> four times does it.</summary>
    private static void Transpose16x16(ref byte source, nint sourceStride, ref byte destination, nint destinationStride)
    {
        var s0 = Load(ref source, sourceStride, 0);
        var s1 = Load(ref source, sourceStride, 1);
        var s2 = Load(ref source, sourceStride, 2);
        var s3 = Load(ref source, sourceStride, 3);
        var s4 = Load(ref source, sourceStride, 4);
        var s5 = Load(ref source, sourceStride, 5);
        var s6 = Load(ref source, sourceStride, 6);
        var s7 = Load(ref source, sourceStride, 7);
        var s8 = Load(ref source, sourceStride, 8);
        var s9 = Load(ref source, sourceStride, 9);
        var s10 = Load(ref source, sourceStride, 10);
        var s11 = Load(ref source, sourceStride, 11);
        var s12 = Load(ref source, sourceStride, 12);
        var s13 = Load(ref source, sourceStride, 13);
        var s14 = Load(ref source, sourceStride, 14);
        var s15 = Load(ref source, sourceStride, 15);
        for (var i = 0; i < 4; i++)
        {
            var t0 = AdvSimd.Arm64.ZipLow(s0, s8);
            var t1 = AdvSimd.Arm64.ZipHigh(s0, s8);
            var t2 = AdvSimd.Arm64.ZipLow(s1, s9);
            var t3 = AdvSimd.Arm64.ZipHigh(s1, s9);
            var t4 = AdvSimd.Arm64.ZipLow(s2, s10);
            var t5 = AdvSimd.Arm64.ZipHigh(s2, s10);
            var t6 = AdvSimd.Arm64.ZipLow(s3, s11);
            var t7 = AdvSimd.Arm64.ZipHigh(s3, s11);
            var t8 = AdvSimd.Arm64.ZipLow(s4, s12);
            var t9 = AdvSimd.Arm64.ZipHigh(s4, s12);
            var t10 = AdvSimd.Arm64.ZipLow(s5, s13);
            var t11 = AdvSimd.Arm64.ZipHigh(s5, s13);
            var t12 = AdvSimd.Arm64.ZipLow(s6, s14);
            var t13 = AdvSimd.Arm64.ZipHigh(s6, s14);
            var t14 = AdvSimd.Arm64.ZipLow(s7, s15);
            var t15 = AdvSimd.Arm64.ZipHigh(s7, s15);
            (s0, s1, s2, s3, s4, s5, s6, s7) = (t0, t1, t2, t3, t4, t5, t6, t7);
            (s8, s9, s10, s11, s12, s13, s14, s15) = (t8, t9, t10, t11, t12, t13, t14, t15);
        }

        Store(s0, ref destination, destinationStride, 0);
        Store(s1, ref destination, destinationStride, 1);
        Store(s2, ref destination, destinationStride, 2);
        Store(s3, ref destination, destinationStride, 3);
        Store(s4, ref destination, destinationStride, 4);
        Store(s5, ref destination, destinationStride, 5);
        Store(s6, ref destination, destinationStride, 6);
        Store(s7, ref destination, destinationStride, 7);
        Store(s8, ref destination, destinationStride, 8);
        Store(s9, ref destination, destinationStride, 9);
        Store(s10, ref destination, destinationStride, 10);
        Store(s11, ref destination, destinationStride, 11);
        Store(s12, ref destination, destinationStride, 12);
        Store(s13, ref destination, destinationStride, 13);
        Store(s14, ref destination, destinationStride, 14);
        Store(s15, ref destination, destinationStride, 15);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static Vector128<byte> Load(ref byte source, nint stride, nint row) => unsafe(Vector128.LoadUnsafe(ref Unsafe.Add(ref source, row * stride)));

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static void Store(Vector128<byte> value, ref byte destination, nint stride, nint row)
        {
            unsafe { value.StoreUnsafe(ref Unsafe.Add(ref destination, row * stride)); }
        }
    }
}
