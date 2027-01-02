using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The lapped biorthogonal transform of JPEG XR (ITU-T T.832 clause 9.9): the 4x4 and 2x2 core transforms, and the filters
/// that overlap the blocks. Every step is a lifting step on integers, so each forward function is the exact inverse of the
/// function of the decoder: the same steps, undone from the last one.
/// </summary>
/// <remarks>
/// Ported from <c>image/decode/strInvTransform.c</c>, <c>image/encode/strFwdTransform.c</c> and <c>image/sys/strTransform.c</c>
/// of jxrlib (BSD 2-Clause, see THIRD-PARTY-NOTICES.md). The <c>legacy</c> filters are the ones of the files written before the standard (HD Photo): they
/// scale the samples slightly differently, which jxrlib still reads and T.832 does not describe.
/// </remarks>
internal static class JpegXrTransform
{
    /// <summary>The column of each coefficient of a 4x4 block, in the order the first-level transform stores the samples.</summary>
    private static ReadOnlySpan<byte> SampleColumns => [0, 1, 0, 1, 3, 2, 3, 2, 0, 1, 0, 1, 3, 2, 3, 2];

    /// <summary>The row of each coefficient of a 4x4 block, in the order the first-level transform stores the samples.</summary>
    private static ReadOnlySpan<byte> SampleRows => [0, 0, 1, 1, 0, 0, 1, 1, 3, 3, 2, 2, 3, 3, 2, 2];

    /// <summary>Inverts the transform of a 4x4 block and writes its samples to a plane.</summary>
    /// <param name="p">The 16 coefficients; they are modified.</param>
    /// <param name="destination">The first sample of the block.</param>
    /// <param name="stride">The distance between two rows.</param>
    public static void InverseFirstLevel(Span<int> p, Span<int> destination, int stride)
    {
        p = p[..16];
        Hadamard(ref p[0], ref p[1], ref p[2], ref p[3], 1);
        InverseOdd(ref p[5], ref p[4], ref p[7], ref p[6]);
        InverseOdd(ref p[10], ref p[8], ref p[11], ref p[9]);
        InverseOddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        for (var i = 0; i < 4; i++)
        {
            Hadamard(ref p[i], ref p[i + 4], ref p[i + 8], ref p[i + 12], 0);
        }

        for (var i = 0; i < 16; i++)
        {
            destination[(SampleRows[i] * stride) + SampleColumns[i]] = p[i];
        }
    }

    /// <summary>Inverts the second-level transform of the 16 DC and low-pass coefficients of a macroblock, stored column by column.</summary>
    public static void InverseSecondLevel(Span<int> p)
    {
        p = p[..16];
        InverseOdd(ref p[2], ref p[3], ref p[6], ref p[7]);
        InverseOdd(ref p[8], ref p[12], ref p[9], ref p[13]);
        InverseOddOdd(ref p[10], ref p[14], ref p[11], ref p[15]);
        Hadamard(ref p[0], ref p[4], ref p[1], ref p[5], 1);
        Hadamard(ref p[0], ref p[12], ref p[3], ref p[15], 0);
        Hadamard(ref p[4], ref p[8], ref p[7], ref p[11], 0);
        Hadamard(ref p[1], ref p[13], ref p[2], ref p[14], 0);
        Hadamard(ref p[5], ref p[9], ref p[6], ref p[10], 0);
    }

    /// <summary>Inverts the second-level transform of the 4 coefficients of a 4:2:0 chroma macroblock, stored column by column.</summary>
    public static void InverseSecondLevel420(Span<int> p) => Hadamard(ref p[0], ref p[2], ref p[1], ref p[3], 0);

    /// <summary>Inverts the second-level transform of the 8 coefficients of a 4:2:2 chroma macroblock, stored column by column.</summary>
    public static void InverseSecondLevel422(Span<int> p)
    {
        p = p[..8];
        p[0] -= (p[2] + 1) >> 1;
        p[2] += p[0];
        Hadamard(ref p[0], ref p[4], ref p[1], ref p[5], 0);
        Hadamard(ref p[2], ref p[6], ref p[3], ref p[7], 0);
    }

    /// <summary>Transforms a 4x4 block of samples.</summary>
    /// <param name="source">The first sample of the block.</param>
    /// <param name="stride">The distance between two rows.</param>
    /// <param name="p">Receives the 16 coefficients, in the order that <see cref="InverseFirstLevel"/> reads.</param>
    public static void ForwardFirstLevel(ReadOnlySpan<int> source, int stride, Span<int> p)
    {
        p = p[..16];
        for (var i = 0; i < 16; i++)
        {
            p[i] = source[(SampleRows[i] * stride) + SampleColumns[i]];
        }

        for (var i = 0; i < 4; i++)
        {
            Hadamard(ref p[i], ref p[i + 4], ref p[i + 8], ref p[i + 12], 0);
        }

        ForwardOddOdd(ref p[15], ref p[14], ref p[13], ref p[12]);
        ForwardOdd(ref p[10], ref p[8], ref p[11], ref p[9]);
        ForwardOdd(ref p[5], ref p[4], ref p[7], ref p[6]);
        Hadamard(ref p[0], ref p[1], ref p[2], ref p[3], 1);
    }

    /// <summary>Transforms the 16 DC coefficients of the blocks of a macroblock, stored column by column.</summary>
    public static void ForwardSecondLevel(Span<int> p)
    {
        p = p[..16];
        Hadamard(ref p[5], ref p[9], ref p[6], ref p[10], 0);
        Hadamard(ref p[1], ref p[13], ref p[2], ref p[14], 0);
        Hadamard(ref p[4], ref p[8], ref p[7], ref p[11], 0);
        Hadamard(ref p[0], ref p[12], ref p[3], ref p[15], 0);
        Hadamard(ref p[0], ref p[4], ref p[1], ref p[5], 1);
        ForwardOddOdd(ref p[10], ref p[14], ref p[11], ref p[15]);
        ForwardOdd(ref p[8], ref p[12], ref p[9], ref p[13]);
        ForwardOdd(ref p[2], ref p[3], ref p[6], ref p[7]);
    }

    /// <summary>Transforms the 4 DC coefficients of a 4:2:0 chroma macroblock, stored column by column: this transform is its own inverse.</summary>
    public static void ForwardSecondLevel420(Span<int> p) => InverseSecondLevel420(p);

    /// <summary>Transforms the 8 DC coefficients of a 4:2:2 chroma macroblock, stored column by column.</summary>
    public static void ForwardSecondLevel422(Span<int> p)
    {
        p = p[..8];
        Hadamard(ref p[2], ref p[6], ref p[3], ref p[7], 0);
        Hadamard(ref p[0], ref p[4], ref p[1], ref p[5], 0);
        p[2] -= p[0];
        p[0] += (p[2] + 1) >> 1;
    }

    /// <summary>The 2x2 Hadamard transform with lifting steps, which is its own inverse; <paramref name="rounding"/> is 1 for the "up" variant.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Hadamard(ref int pa, ref int pb, ref int pc, ref int pd, int rounding)
    {
        var a = pa + pd;
        var b = pb - pc;
        var t = (a - b + rounding) >> 1;
        var c = t - pd;
        var d = t - pc;
        pa = a - d;
        pb = b + c;
        pc = c;
        pd = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InverseOdd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        b += d;
        a -= c;
        d -= b >> 1;
        c += (a + 1) >> 1;
        Rotate2(ref a, ref b);
        Rotate2(ref c, ref d);
        c -= (b + 1) >> 1;
        d = ((a + 1) >> 1) - d;
        b += c;
        a -= d;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InverseOddOdd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        d += a;
        c -= b;
        var t1 = d >> 1;
        var t2 = c >> 1;
        a -= t1;
        b += t2;
        a -= ((b * 3) + 3) >> 3;
        b += ((a * 3) + 3) >> 2;
        a -= ((b * 3) + 4) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        (pa, pb, pc, pd) = (a, -b, -c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void InverseOddOddOverlap(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        d += a;
        c -= b;
        var t1 = d >> 1;
        var t2 = c >> 1;
        a -= t1;
        b += t2;
        a -= ((b * 3) + 6) >> 3;
        b += ((a * 3) + 2) >> 2;
        a -= ((b * 3) + 4) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rotate1(ref int a, ref int b)
    {
        a -= (b + 1) >> 1;
        b += (a + 1) >> 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Rotate2(ref int a, ref int b)
    {
        a -= ((b * 3) + 4) >> 3;
        b += ((a * 3) + 4) >> 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ScaleDiagonal(ref int pa, ref int pd, bool legacy)
    {
        var a = pa + pd;
        var d = (a >> 1) - pd;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
        if (!legacy)
        {
            d += a >> 7;
            d -= a >> 10;
        }

        pa = a;
        pd = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ScaleEdge(ref int pa, ref int pd)
    {
        var a = pa + pd;
        var d = (a >> 1) - pd;
        a += (d * 3) >> 3;
        d += (a * 3) >> 4;
        d += a >> 7;
        d -= a >> 10;
        a += ((d * 3) + 4) >> 3;
        d -= a >> 1;
        a += d;
        pa = a;
        pd = -d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ScaleHadamard(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        b -= c;
        a += ((d * 3) + 4) >> 3;
        d -= b >> 1;
        c = ((a - b) >> 1) - c;
        pc = d;
        pd = c;
        pa = a - c;
        pb = b + d;
    }

    /// <summary>Overlaps two blocks along an edge of the image, or the 2x2 samples of a corner.</summary>
    public static void OverlapEdge4(ref int pa, ref int pb, ref int pc, ref int pd, bool legacy)
    {
        var a = pa + pd;
        var b = pb + pc;
        var d = pd - ((a + 1) >> 1);
        var c = pc - ((b + 1) >> 1);
        if (legacy)
        {
            Rotate1(ref c, ref d);
            d += (a + 1) >> 1;
            c += (b + 1) >> 1;
            a -= d - (((d * 3) + 16) >> 5);
            b -= c - (((c * 3) + 16) >> 5);
            d += ((a * 3) + 8) >> 4;
            c += ((b * 3) + 8) >> 4;
            a += ((d * 3) + 16) >> 5;
            b += ((c * 3) + 16) >> 5;
        }
        else
        {
            ScaleEdge(ref a, ref d);
            ScaleEdge(ref b, ref c);
            Rotate1(ref c, ref d);
            d += (a + 1) >> 1;
            c += (b + 1) >> 1;
            a -= d;
            b -= c;
        }

        (pa, pb, pc, pd) = (a, b, c, d);
    }

    /// <summary>Overlaps two chroma blocks of the second level along an edge of the image.</summary>
    public static void OverlapEdge2(ref int pa, ref int pb, bool legacy)
    {
        var (a, b) = (pa, pb);
        if (legacy)
        {
            b += (a + 4) >> 3;
            a += (b + 2) >> 2;
            b += (a + 4) >> 3;
        }
        else
        {
            b += (a + 2) >> 2;
            a += (b + 1) >> 1;
            a += b >> 5;
            a += b >> 9;
            a += b >> 13;
            b += (a + 2) >> 2;
        }

        (pa, pb) = (a, b);
    }

    /// <summary>Overlaps the corners of four chroma blocks of the second level.</summary>
    public static void Overlap2x2(ref int pa, ref int pb, ref int pc, ref int pd, bool legacy)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        b += (a + 2) >> 2;
        a += (b + 1) >> 1;
        if (!legacy)
        {
            a += b >> 5;
            a += b >> 9;
            a += b >> 13;
        }

        b += (a + 2) >> 2;
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    /// <summary>Overlaps the corners of four blocks.</summary>
    /// <param name="r0">The 4 samples of the first row.</param>
    /// <param name="r1">The 4 samples of the second row.</param>
    /// <param name="r2">The 4 samples of the third row.</param>
    /// <param name="r3">The 4 samples of the last row.</param>
    /// <param name="isSecondLevel">Whether the samples are the coefficients of the second level, whose last step is transposed.</param>
    /// <param name="legacy">Whether the filter is the one of the files written before the standard.</param>
    /// <param name="legacyQuantizer">
    /// The high-pass quantizer that decides whether the legacy filter of the first level removes the leak of the DC coefficient,
    /// or <see cref="int.MaxValue"/> when the image has no high-pass coefficients. The other filters ignore it.
    /// </param>
    public static void Overlap4x4(Span<int> r0, Span<int> r1, Span<int> r2, Span<int> r3, bool isSecondLevel, bool legacy, int legacyQuantizer)
    {
        r0 = r0[..4];
        r1 = r1[..4];
        r2 = r2[..4];
        r3 = r3[..4];
        Hadamard(ref r1[1], ref r1[2], ref r2[1], ref r2[2], 0);
        Hadamard(ref r1[0], ref r1[3], ref r2[0], ref r2[3], 0);
        Hadamard(ref r0[1], ref r0[2], ref r3[1], ref r3[2], 0);
        Hadamard(ref r0[0], ref r0[3], ref r3[0], ref r3[3], 0);
        InverseOddOddOverlap(ref r2[2], ref r2[3], ref r3[2], ref r3[3]);
        Rotate1(ref r3[1], ref r3[0]);
        Rotate1(ref r2[1], ref r2[0]);
        Rotate1(ref r1[3], ref r0[3]);
        Rotate1(ref r1[2], ref r0[2]);
        ScaleDiagonal(ref r1[1], ref r2[2], legacy);
        ScaleDiagonal(ref r1[0], ref r2[3], legacy);
        ScaleDiagonal(ref r0[1], ref r3[2], legacy);
        ScaleDiagonal(ref r0[0], ref r3[3], legacy);
        if (isSecondLevel)
        {
            ScaleHadamard(ref r0[0], ref r3[0], ref r0[3], ref r3[3]);
            ScaleHadamard(ref r0[1], ref r3[1], ref r0[2], ref r3[2]);
            ScaleHadamard(ref r1[0], ref r2[0], ref r1[3], ref r2[3]);
            ScaleHadamard(ref r1[1], ref r2[1], ref r1[2], ref r2[2]);
            return;
        }

        ScaleHadamard(ref r1[1], ref r1[2], ref r2[1], ref r2[2]);
        ScaleHadamard(ref r1[0], ref r1[3], ref r2[0], ref r2[3]);
        ScaleHadamard(ref r0[1], ref r0[2], ref r3[1], ref r3[2]);
        ScaleHadamard(ref r0[0], ref r0[3], ref r3[0], ref r3[3]);
        if (legacy)
        {
            CompensateDc(ref r1[1], ref r1[2], ref r2[1], ref r2[2], legacyQuantizer);
            CompensateDc(ref r1[0], ref r1[3], ref r2[0], ref r2[3], legacyQuantizer);
            CompensateDc(ref r0[1], ref r0[2], ref r3[1], ref r3[2], legacyQuantizer);
            CompensateDc(ref r0[0], ref r0[3], ref r3[0], ref r3[3], legacyQuantizer);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardOdd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        a += d;
        b -= c;
        d = ((a + 1) >> 1) - d;
        c += (b + 1) >> 1;
        ForwardRotate2(ref c, ref d);
        ForwardRotate2(ref a, ref b);
        c -= (a + 1) >> 1;
        d += b >> 1;
        a += c;
        b -= d;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardOddOdd(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, -pb, -pc, pd);
        d += a;
        c -= b;
        var t1 = d >> 1;
        var t2 = c >> 1;
        a -= t1;
        b += t2;
        a += ((b * 3) + 4) >> 3;
        b -= ((a * 3) + 3) >> 2;
        a += ((b * 3) + 3) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardOddOddOverlap(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        d += a;
        c -= b;
        var t1 = d >> 1;
        var t2 = c >> 1;
        a -= t1;
        b += t2;
        a += ((b * 3) + 4) >> 3;
        b -= ((a * 3) + 2) >> 2;
        a += ((b * 3) + 6) >> 3;
        b -= t2;
        a += t1;
        c += b;
        d -= a;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardRotate1(ref int a, ref int b)
    {
        b -= (a + 1) >> 1;
        a += (b + 1) >> 1;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardRotate2(ref int a, ref int b)
    {
        b -= ((a * 3) + 4) >> 3;
        a += ((b * 3) + 4) >> 3;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardScaleDiagonal(ref int pa, ref int pd)
    {
        var (a, d) = (pa, pd);
        d += a >> 10;
        d -= a >> 7;
        d -= (a * 3) >> 4;
        a -= (d * 3) >> 3;
        d = (a >> 1) - d;
        pa = a - d;
        pd = d;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardScaleEdge(ref int a, ref int d)
    {
        d = -d;
        a -= d;
        d += a >> 1;
        a -= ((d * 3) + 4) >> 3;
        ForwardScaleDiagonal(ref a, ref d);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ForwardScaleHadamard(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var d = pc;
        var a = pa + pd;
        var b = pb - d;
        var c = ((a - b) >> 1) - pd;
        d += b >> 1;
        pa = a - (((d * 3) + 4) >> 3);
        pb = b + c;
        pc = c;
        pd = d;
    }

    /// <summary>Undoes <see cref="OverlapEdge4"/>.</summary>
    public static void ForwardOverlapEdge4(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var a = pa + pd;
        var b = pb + pc;
        var d = pd - ((a + 1) >> 1);
        var c = pc - ((b + 1) >> 1);
        ForwardRotate1(ref c, ref d);
        ForwardScaleEdge(ref b, ref c);
        ForwardScaleEdge(ref a, ref d);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    /// <summary>Undoes <see cref="OverlapEdge2"/>.</summary>
    public static void ForwardOverlapEdge2(ref int pa, ref int pb)
    {
        var (a, b) = (pa, pb);
        b -= (a + 2) >> 2;
        a -= b >> 13;
        a -= b >> 9;
        a -= b >> 5;
        a -= (b + 1) >> 1;
        b -= (a + 2) >> 2;
        (pa, pb) = (a, b);
    }

    /// <summary>Undoes <see cref="Overlap2x2"/>.</summary>
    public static void ForwardOverlap2x2(ref int pa, ref int pb, ref int pc, ref int pd)
    {
        var (a, b, c, d) = (pa, pb, pc, pd);
        a += d;
        b += c;
        d -= (a + 1) >> 1;
        c -= (b + 1) >> 1;
        ForwardOverlapEdge2(ref a, ref b);
        d += (a + 1) >> 1;
        c += (b + 1) >> 1;
        a -= d;
        b -= c;
        (pa, pb, pc, pd) = (a, b, c, d);
    }

    /// <summary>Undoes <see cref="Overlap4x4"/>.</summary>
    /// <param name="r0">The 4 samples of the first row.</param>
    /// <param name="r1">The 4 samples of the second row.</param>
    /// <param name="r2">The 4 samples of the third row.</param>
    /// <param name="r3">The 4 samples of the last row.</param>
    /// <param name="isSecondLevel">Whether the samples are the coefficients of the second level, whose first step is transposed.</param>
    public static void ForwardOverlap4x4(Span<int> r0, Span<int> r1, Span<int> r2, Span<int> r3, bool isSecondLevel)
    {
        r0 = r0[..4];
        r1 = r1[..4];
        r2 = r2[..4];
        r3 = r3[..4];
        if (isSecondLevel)
        {
            ForwardScaleHadamard(ref r0[0], ref r3[0], ref r0[3], ref r3[3]);
            ForwardScaleHadamard(ref r0[1], ref r3[1], ref r0[2], ref r3[2]);
            ForwardScaleHadamard(ref r1[0], ref r2[0], ref r1[3], ref r2[3]);
            ForwardScaleHadamard(ref r1[1], ref r2[1], ref r1[2], ref r2[2]);
        }
        else
        {
            ForwardScaleHadamard(ref r1[1], ref r1[2], ref r2[1], ref r2[2]);
            ForwardScaleHadamard(ref r1[0], ref r1[3], ref r2[0], ref r2[3]);
            ForwardScaleHadamard(ref r0[1], ref r0[2], ref r3[1], ref r3[2]);
            ForwardScaleHadamard(ref r0[0], ref r0[3], ref r3[0], ref r3[3]);
        }

        ForwardScaleDiagonal(ref r0[0], ref r3[3]);
        ForwardScaleDiagonal(ref r0[1], ref r3[2]);
        ForwardScaleDiagonal(ref r1[0], ref r2[3]);
        ForwardScaleDiagonal(ref r1[1], ref r2[2]);
        ForwardRotate1(ref r1[2], ref r0[2]);
        ForwardRotate1(ref r1[3], ref r0[3]);
        ForwardRotate1(ref r2[1], ref r2[0]);
        ForwardRotate1(ref r3[1], ref r3[0]);
        ForwardOddOddOverlap(ref r2[2], ref r2[3], ref r3[2], ref r3[3]);
        Hadamard(ref r0[0], ref r0[3], ref r3[0], ref r3[3], 0);
        Hadamard(ref r0[1], ref r0[2], ref r3[1], ref r3[2], 0);
        Hadamard(ref r1[0], ref r1[3], ref r2[0], ref r2[3], 0);
        Hadamard(ref r1[1], ref r1[2], ref r2[1], ref r2[2], 0);
    }

    private static void CompensateDc(ref int a, ref int b, ref int c, ref int d, int quantizer)
    {
        var leak = (((a + b + c + d) >> 1) * 595 + 65536) >> 17;
        if (quantizer <= 20 || (quantizer != int.MaxValue && Magnitude(leak) >= quantizer))
            return;

        var alternate = (a - b - c + d) >> 1;
        leak = leak switch
        {
            > 0 when alternate > 0 => Math.Min(leak, alternate),
            < 0 when alternate < 0 => Math.Max(leak, alternate),
            _ => 0,
        };
        leak >>= 1;
        a -= leak;
        d -= leak;
        b += leak;
        c += leak;
    }

    /// <summary>Gets the absolute value, which wraps for <see cref="int.MinValue"/>: the coefficients of a malformed file can overflow.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static int Magnitude(int value)
    {
        var sign = value >> 31;
        return (value ^ sign) - sign;
    }
}
