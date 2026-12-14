using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Decodes the blocks of one sequential Huffman scan (ITU-T T.81 section F.2): DC prediction, AC run-lengths,
/// dequantization and the inverse DCT; the samples are written into the component planes. When the frame is reconstructed
/// by several workers (<see cref="JpegReconstruction"/>), the quantized coefficients of each block are stored in the
/// coefficient ring of its component instead, and transformed once their MCU row is decoded.
/// </summary>
/// <remarks>
/// Validation (all <see cref="InvalidImageContentException"/>), besides the scan structure of <see cref="JpegScanDecoder"/>:
/// invalid Huffman codes, DC categories above 11 and AC magnitudes above 10 (15 and 14 for 12-bit samples), coefficient
/// runs past the 63rd AC coefficient and DC values outside 16 bits.
/// </remarks>
internal sealed class JpegSequentialScanDecoder : JpegScanDecoder
{
    // The dequantized coefficients of the block being decoded (natural order), or a scratch block of the transform
    private readonly double[] _block = new double[64];

    // The quantized coefficients of the block being decoded (natural order, DC excluded), when they are stored quantized
    private readonly short[] _coefficients = new short[64];
    private readonly bool _deferTransforms;

    /// <summary>
    /// Gets a value indicating whether the AC coefficients are stored quantized (16-bit integers) and dequantized by the
    /// transform, which scales them in registers (<see cref="JpegIdct.TransformQuantized"/> with AVX2 and AVX-512,
    /// <see cref="JpegSingleIdct"/> with AdvSimd), rather than converted and scaled one at a time as they are decoded. Elsewhere
    /// the transform would dequantize them in a pass of its own, which costs more than the conversions of the decoded
    /// coefficients.
    /// </summary>
    private static bool StoresQuantizedCoefficients => Avx2.IsSupported || JpegSingleIdct.IsSupported;

    /// <summary>
    /// Gets a value indicating whether the nonzero coefficients of a block are found by one vector pass once it is decoded
    /// rather than tracked per coefficient: x64 has too few registers to keep one more value in the coefficient loop, which
    /// then spills to the stack.
    /// </summary>
    private static bool ComputesNonzeroMask => StoresQuantizedCoefficients && Vector256.IsHardwareAccelerated;

    /// <param name="components">The scan components with their tables, in scan order.</param>
    /// <param name="reader">The entropy reader (reset by this scan).</param>
    /// <param name="mcusPerLine">For interleaved scans, the MCUs per MCU row of the frame.</param>
    /// <param name="mcuRows">For interleaved scans, the MCU rows of the frame.</param>
    /// <param name="restartInterval">The restart interval in MCUs, or 0.</param>
    /// <param name="mcuRowDecoded">Called after each completed MCU row (block row for a non-interleaved scan) with its index.</param>
    /// <param name="cancellationToken">Checked after each MCU row.</param>
    /// <param name="deferTransforms">Whether the quantized coefficients are stored in the coefficient rings of the components instead of being transformed.</param>
    public JpegSequentialScanDecoder(ScanComponent[] components, JpegEntropyReader reader, int mcusPerLine, int mcuRows, int restartInterval, Action<int>? mcuRowDecoded, CancellationToken cancellationToken, bool deferTransforms = false)
        : base(components, reader, mcusPerLine, mcuRows, restartInterval, mcuRowDecoded, cancellationToken)
    {
        _deferTransforms = deferTransforms;
    }

    protected override void DecodeBlock(ScanComponent scanComponent, int blockRow, int blockColumn)
    {
        if (_deferTransforms)
        {
            DecodeCoefficients(scanComponent, blockRow, blockColumn);
            return;
        }

        // The destination is computed first: one value instead of two to keep alive through the loop
        var offset = scanComponent.GetBlockOffset(blockRow, blockColumn);
        var reader = Reader.GetCursor();

        // DC: difference from the prediction (T.81 F.2.2.1)
        var category = reader.DecodeHuffman(scanComponent.DcTable!);
        if (category > MaxDcCategory)
            throw CreateDcCategoryException();

        var dc = scanComponent.Predictor + (category == 0 ? 0 : reader.ReceiveExtend(category));
        if (dc is < short.MinValue or > short.MaxValue)
            throw Invalid("The JPEG DC coefficient is out of range.");

        scanComponent.Predictor = dc;

        // AC: run-length/size symbols in zig-zag order (T.81 F.2.2.2). Each entry of the table gives the natural index of
        // a zig-zag position and its quantization value
        ref var coefficients = ref unsafe(MemoryMarshal.GetArrayDataReference(_coefficients));
        ref var block = ref unsafe(MemoryMarshal.GetArrayDataReference(_block));
        var zigZagQuantization = scanComponent.ZigZagQuantization;
        var acTable = scanComponent.AcTable!;
        var fastAc = acTable.FastAc;

        // The natural indexes of the non-zero AC coefficients ORed together (an AC coefficient has a nonzero index)
        var naturalIndexes = 0;
        for (var k = 1; k < 64;)
        {
            // Short codes with small magnitudes: symbol and magnitude in one lookup
            var fast = reader.TryDecodeFastAc(fastAc);
            if (fast != 0)
            {
                k += (fast >> 4) & 0x0F;
                if (k > 63)
                    throw CreateRunException();

                naturalIndexes |= StoreCoefficient(ref coefficients, ref block, zigZagQuantization[k], fast >> 8);
                k++;
                continue;
            }

            var symbol = reader.DecodeHuffman(acTable);
            var run = symbol >> 4;
            var size = symbol & 0x0F;
            if (size == 0)
            {
                if (run != 15)
                    break; // EOB

                k += 16; // ZRL
                continue;
            }

            k += run;
            if (k > 63)
                throw CreateRunException();

            if (size > MaxAcCategory)
                throw CreateAcCategoryException();

            naturalIndexes |= StoreCoefficient(ref coefficients, ref block, zigZagQuantization[k], reader.ReceiveExtend(size));
            k++;
        }

        reader.Commit();

        // The DC coefficient is read back from the predictor: one value less to keep alive in the loop
        Transform(scanComponent, blockRow, blockColumn, offset, scanComponent.Predictor, naturalIndexes != 0, JpegIdct.IsSparse(naturalIndexes));
    }

    /// <summary>
    /// Decodes the next MCUs like <see cref="DecodeBlock"/> when their bytes are buffered (<see cref="JpegScanDecoder.UncheckedReads"/>):
    /// one lookup of <see cref="JpegHuffmanTable.FastLookup"/> per symbol, which also gives the coefficient when its
    /// magnitude bits fit, and no check of the end of the data. The other symbols are validated in the order of the
    /// regular path.
    /// </summary>
    /// <remarks>
    /// The blocks of the MCUs whose bytes are buffered share one <see cref="JpegEntropyReader.UncheckedCursor"/>, up to the
    /// end of their row.
    /// </remarks>
    protected override int DecodeMcus(int mcuX, int mcuY, int count)
    {
        if (_deferTransforms)
            return base.DecodeMcus(mcuX, mcuY, count);

        var reader = Reader;
        var cursor = reader.GetUncheckedCursor();
        var decoded = 0;
        do
        {
            var x = mcuX + decoded;
            if (!IsInterleaved)
            {
                DecodeBlockUnchecked(ref cursor, Components[0], mcuY, x);
            }
            else
            {
                foreach (var scanComponent in Components)
                {
                    var component = scanComponent.Component;
                    var h = component.HorizontalSampling;
                    var v = component.VerticalSampling;
                    for (var by = 0; by < v; by++)
                    {
                        for (var bx = 0; bx < h; bx++)
                        {
                            DecodeBlockUnchecked(ref cursor, scanComponent, (mcuY * v) + by, (x * h) + bx);
                        }
                    }
                }
            }

            decoded++;
        }
        while (decoded < count && HasUncheckedBytes(cursor));

        cursor.Commit(reader);
        return decoded;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void DecodeBlockUnchecked(ref JpegEntropyReader.UncheckedCursor cursor, ScanComponent scanComponent, int blockRow, int blockColumn)
    {
        // Everything the loops need is loaded first: they make no call, so that the state stays in registers
        var offset = scanComponent.GetBlockOffset(blockRow, blockColumn);
        var dcTable = scanComponent.DcTable!;
        var acTable = scanComponent.AcTable!;
        Debug.Assert(scanComponent.DcLookup.Length == 1 << JpegHuffmanTable.FastLookupBits && scanComponent.AcLookup.Length == 1 << JpegHuffmanTable.FastLookupBits);
        ref var dcLookup = ref unsafe(MemoryMarshal.GetArrayDataReference(scanComponent.DcLookup));
        ref var acLookup = ref unsafe(MemoryMarshal.GetArrayDataReference(scanComponent.AcLookup));

        // DC: difference from the prediction (T.81 F.2.2.1)
        cursor.Refill();
        var entry = cursor.Lookup(ref dcLookup);
        int difference;
        if ((entry & JpegHuffmanTable.FastLookupComplete) != 0)
        {
            cursor.Consume(entry);
            difference = entry >> JpegHuffmanTable.FastLookupValueShift;
        }
        else
        {
            int category;
            if (entry != 0)
            {
                cursor.Consume(entry);
                category = (entry >> JpegHuffmanTable.FastLookupSymbolShift) & 0xFF;
            }
            else
            {
                category = cursor.DecodeLongCode(dcTable);
            }

            if (category > MaxDcCategory)
                throw CreateDcCategoryException();

            difference = category == 0 ? 0 : cursor.ReceiveExtend(category);
        }

        var dc = scanComponent.Predictor + difference;
        if (dc is < short.MinValue or > short.MaxValue)
            throw Invalid("The JPEG DC coefficient is out of range.");

        scanComponent.Predictor = dc;

        // AC: run-length/size symbols in zig-zag order (T.81 F.2.2.2)
        // The natural index of a zig-zag position, with its quantization value unless the coefficients are stored quantized
        Debug.Assert(_coefficients.Length >= 64 && _block.Length >= 64 && JpegIdct.ZigZag.Length == 64 && scanComponent.ZigZagQuantization.Length >= 64);
        ref var coefficients = ref unsafe(MemoryMarshal.GetArrayDataReference(_coefficients));
        ref var block = ref unsafe(MemoryMarshal.GetArrayDataReference(_block));
        ref var naturalOrder = ref unsafe(MemoryMarshal.GetReference(JpegIdct.ZigZag));
        ref var zigZagQuantization = ref unsafe(MemoryMarshal.GetArrayDataReference(scanComponent.ZigZagQuantization));

        // The natural indexes of the non-zero AC coefficients ORed together (an AC coefficient has a nonzero index), unless
        // the mask of the nonzero coefficients is computed once the block is decoded
        var naturalIndexes = 0;
        var k = 1;
        do
        {
            cursor.Refill();
            entry = cursor.Lookup(ref acLookup);
            int symbol;
            var coefficient = 0;
            if ((entry & JpegHuffmanTable.FastLookupComplete) != 0)
            {
                cursor.Consume(entry);
                symbol = (entry >> JpegHuffmanTable.FastLookupSymbolShift) & 0xFF;
                coefficient = entry >> JpegHuffmanTable.FastLookupValueShift;
            }
            else
            {
                if (entry != 0)
                {
                    cursor.Consume(entry);
                    symbol = (entry >> JpegHuffmanTable.FastLookupSymbolShift) & 0xFF;
                }
                else
                {
                    symbol = cursor.DecodeLongCode(acTable);
                }

                var size = symbol & 0x0F;
                if (size != 0)
                {
                    if (k + (symbol >> 4) > 63)
                        throw CreateRunException();

                    if (size > MaxAcCategory)
                        throw CreateAcCategoryException();

                    coefficient = cursor.ReceiveExtend(size);
                }
            }

            if ((symbol & 0x0F) == 0)
            {
                if (symbol != 0xF0)
                    break; // EOB

                k += 16; // ZRL
                continue;
            }

            k += symbol >> 4;
            if (k > 63)
                throw CreateRunException();

            // The natural index is at most 63 and the block has 64 coefficients
            var natural = StoreCoefficient(ref coefficients, ref block, StoresQuantizedCoefficients ? unsafe(Unsafe.Add(ref naturalOrder, k)) : unsafe(Unsafe.Add(ref zigZagQuantization, k)), coefficient);
            if (!ComputesNonzeroMask)
            {
                naturalIndexes |= natural;
            }

            k++;
        }
        while (k < 64);

        if (ComputesNonzeroMask)
        {
            var nonzero = JpegIdct.GetNonzeroMask(_coefficients);
            Transform(scanComponent, blockRow, blockColumn, offset, dc, nonzero != 0, JpegIdct.IsSparse(nonzero));
        }
        else
        {
            Transform(scanComponent, blockRow, blockColumn, offset, dc, naturalIndexes != 0, JpegIdct.IsSparse(naturalIndexes));
        }
    }

    /// <summary>
    /// Writes the samples of a decoded block (<see cref="JpegScanDecoder.TransformBlock(ScanComponent, int, double[], int, bool, bool)"/>),
    /// with the case of 8-bit samples at full scale inline.
    /// </summary>
    /// <param name="scanComponent">The component of the block.</param>
    /// <param name="blockRow">The block row in the component's block grid.</param>
    /// <param name="blockColumn">The block column in the component's block grid.</param>
    /// <param name="offset">The offset of the first sample of the block in the plane of the component.</param>
    /// <param name="dc">The quantized DC coefficient.</param>
    /// <param name="hasAc">Whether an AC coefficient is not zero.</param>
    /// <param name="sparse">Whether every coefficient outside the top-left 4x4 corner is zero.</param>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void Transform(ScanComponent scanComponent, int blockRow, int blockColumn, int offset, int dc, bool hasAc, bool sparse)
    {
        if (scanComponent.Component.SkipsBlock(blockRow, blockColumn))
        {
            // A block outside the area that is decoded (ImageDecodeRequest.Region) is not transformed
            if (hasAc)
            {
                ClearCoefficients();
            }

            return;
        }

        if (!scanComponent.IsFullScale8Bit)
        {
            if (StoresQuantizedCoefficients)
            {
                // The dequantized block, cleared when there is no AC coefficient; TransformBlock gives the DC its value
                JpegIdct.Dequantize(_coefficients, scanComponent.Scales, _block);
                if (hasAc)
                {
                    JpegIdct.ClearCoefficients(_coefficients);
                }
            }

            TransformBlock(scanComponent, offset, _block, dc, hasAc, sparse);
            return;
        }

        var samples = scanComponent.Samples.AsSpan(offset);
        var stride = scanComponent.Component.Stride;
        if (!hasAc)
        {
            JpegIdct.TransformDcOnly((long)dc * scanComponent.Quantization[0], samples, stride);
        }
        else if (StoresQuantizedCoefficients)
        {
            // The quantized DC coefficient fits: it is checked to be in the range of 16-bit integers
            _coefficients[0] = (short)dc;
            if (!JpegSingleIdct.TryTransform(_coefficients, scanComponent.SingleTable, samples, stride, sparse))
            {
                JpegIdct.TransformQuantized(_coefficients, scanComponent.Scales, _block, samples, stride, sparse);
            }

            JpegIdct.ClearCoefficients(_coefficients);
        }
        else
        {
            _block[0] = dc * (double)scanComponent.Quantization[0];
            JpegIdct.Transform(_block, samples, stride, sparse);
            JpegIdct.ClearBlock(_block);
        }
    }

    /// <summary>
    /// Stores a decoded AC coefficient: quantized when <see cref="StoresQuantizedCoefficients"/>, otherwise multiplied by
    /// its quantization value.
    /// </summary>
    /// <param name="coefficients">The first quantized coefficient of the block.</param>
    /// <param name="block">The first dequantized coefficient of the block.</param>
    /// <param name="zigZagEntry">The natural index of the coefficient (at most 63), with the quantization value above bit 6 unless the coefficients are stored quantized.</param>
    /// <param name="coefficient">The coefficient (a magnitude of at most 14 bits).</param>
    /// <returns>The natural index of the coefficient.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int StoreCoefficient(ref short coefficients, ref double block, int zigZagEntry, int coefficient)
    {
        var natural = zigZagEntry & 63;
        if (StoresQuantizedCoefficients)
        {
            unsafe { Unsafe.Add(ref coefficients, natural) = (short)coefficient; }
        }
        else
        {
            unsafe { Unsafe.Add(ref block, natural) = coefficient * (double)(zigZagEntry >> 6); }
        }

        return natural;
    }

    /// <summary>Clears the AC coefficients of a block that is not transformed.</summary>
    private void ClearCoefficients()
    {
        if (StoresQuantizedCoefficients)
        {
            JpegIdct.ClearCoefficients(_coefficients);
        }
        else
        {
            JpegIdct.ClearBlock(_block);
        }
    }

    /// <summary>
    /// Decodes the next block like <see cref="DecodeBlock"/>, but stores its quantized coefficients (natural order) in the
    /// coefficient ring of the component: the transform of <see cref="JpegReconstruction"/> gives the samples of
    /// <see cref="JpegScanDecoder.TransformBlock(ScanComponent, int, double[], int, bool, bool)"/>.
    /// </summary>
    private void DecodeCoefficients(ScanComponent scanComponent, int blockRow, int blockColumn)
    {
        var component = scanComponent.Component;
        var coefficients = scanComponent.GetCoefficients(blockRow % component.CoefficientBlockRows, blockColumn);
        coefficients.Clear();
        ref var block = ref unsafe(MemoryMarshal.GetReference(coefficients));
        var reader = Reader.GetCursor();
        var category = reader.DecodeHuffman(scanComponent.DcTable!);
        if (category > MaxDcCategory)
            throw CreateDcCategoryException();

        var dc = scanComponent.Predictor + (category == 0 ? 0 : reader.ReceiveExtend(category));
        if (dc is < short.MinValue or > short.MaxValue)
            throw Invalid("The JPEG DC coefficient is out of range.");

        scanComponent.Predictor = dc;
        block = (short)dc;
        var zigZagQuantization = scanComponent.ZigZagQuantization;
        var acTable = scanComponent.AcTable!;
        var fastAc = acTable.FastAc;
        for (var k = 1; k < 64;)
        {
            var fast = reader.TryDecodeFastAc(fastAc);
            if (fast != 0)
            {
                k += (fast >> 4) & 0x0F;
                if (k > 63)
                    throw CreateRunException();

                // The natural index is at most 63 and the block has 64 coefficients; a magnitude of at most 14 bits fits
                unsafe { Unsafe.Add(ref block, zigZagQuantization[k] & 63) = (short)(fast >> 8); }
                k++;
                continue;
            }

            var symbol = reader.DecodeHuffman(acTable);
            var run = symbol >> 4;
            var size = symbol & 0x0F;
            if (size == 0)
            {
                if (run != 15)
                    break; // EOB

                k += 16; // ZRL
                continue;
            }

            k += run;
            if (k > 63)
                throw CreateRunException();

            if (size > MaxAcCategory)
                throw CreateAcCategoryException();

            unsafe { Unsafe.Add(ref block, zigZagQuantization[k] & 63) = (short)reader.ReceiveExtend(size); }
            k++;
        }

        reader.Commit();
    }

    // The exceptions are created out of line, which keeps their message formatting out of the frame of DecodeBlock
    private InvalidImageContentException CreateDcCategoryException() => Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG DC coefficient category is greater than {MaxDcCategory}."));

    private InvalidImageContentException CreateAcCategoryException() => Invalid(string.Create(CultureInfo.InvariantCulture, $"The JPEG AC coefficient magnitude category is greater than {MaxAcCategory}."));

    private static InvalidImageContentException CreateRunException() => Invalid("The JPEG AC coefficients run past the end of the block.");
}
