using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Flags = Meziantou.Framework.Imaging.Internals.Jpeg2000Tier1DecoderFlags;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The decoder of the coding passes of a code-block (T.800, Annex D): the significance propagation, magnitude refinement
/// and cleanup passes over the bit-planes, with the arithmetic decoder of Annex C or, for the passes that bypass it
/// (D.6), with raw bits.
/// </summary>
/// <remarks>
/// <para>
/// A coefficient is returned as a 32-bit word: its sign in the most significant bit, and in the other bits twice its
/// magnitude, with the bit-planes that were not decoded replaced by half of the range they span (the reconstruction
/// parameter of E.1.1.2 is 1/2). A coefficient that becomes significant at the bit-plane <c>p</c> is <c>3 &lt;&lt; p</c>,
/// that is 1.5 x 2^p; a refinement at the bit-plane <c>p</c> adds or subtracts <c>1 &lt;&lt; p</c>. When every bit-plane is
/// decoded, the word shifted right by one is the magnitude.
/// </para>
/// <para>
/// Each column of a stripe has a word of flags (<see cref="Jpeg2000Tier1DecoderFlags"/>): the significance and the sign of
/// its coefficients and of their neighbors, and the state of its coefficients. A pass computes the set of the rows that it
/// codes from that word, and only visits them. A coefficient that becomes significant updates the words of the columns
/// around it, so that a context is one table lookup.
/// </para>
/// <para>
/// The passes are compiled with <see cref="MethodImplOptions.AggressiveOptimization"/>, for the reason given by
/// <see cref="Jpeg2000Dwt"/>.
/// </para>
/// </remarks>
internal sealed class Jpeg2000Tier1Decoder : IDisposable
{
    private const int ContextMagnitude = Jpeg2000Tier1Tables.ContextMagnitude;
    private const int ContextRunLength = Jpeg2000Tier1Tables.ContextRunLength;
    private const int ContextUniform = Jpeg2000Tier1Tables.ContextUniform;

    private readonly Av1PooledArray<ulong> _flagBuffer;
    private readonly Av1PooledArray<ulong> _wordBuffer;
    private readonly ulong[] _contexts = new ulong[Jpeg2000Tier1Tables.ContextCount];
    private Jpeg2000Tier1MqDecoder _mq;
    private byte[] _rawData = [];
    private int _rawPosition;
    private int _rawEnd;
    private int _rawBits;
    private int _rawByte;
    private int _width;
    private int _height;
    private bool _isVerticallyCausal;

    public Jpeg2000Tier1Decoder(AllocationScope scope)
    {
        _flagBuffer = Av1PooledArray<ulong>.Rent(scope, Flags.MaxCount, clear: false);
        try
        {
            _wordBuffer = Av1PooledArray<ulong>.Rent(scope, Jpeg2000Tier1MqDecoder.WordCount, clear: false);
        }
        catch
        {
            _flagBuffer.Dispose();
            throw;
        }
    }

    /// <summary>Decodes the coding passes of a code-block.</summary>
    /// <param name="samples">Receives the coefficients, row by row.</param>
    /// <param name="width">The width of the code-block.</param>
    /// <param name="height">The height of the code-block.</param>
    /// <param name="orientation">The orientation of the sub-band: one of the <c>Orientation</c> constants of <see cref="Jpeg2000Tier1Tables"/>.</param>
    /// <param name="style">The style of the coding passes (<see cref="Jpeg2000CodingStyle.CodeBlockStyle"/>).</param>
    /// <param name="bitPlanes">The number of bit-planes of the code-block: those of its sub-band, less the ones the packet headers declare empty.</param>
    /// <param name="data">The array that holds the codeword segments.</param>
    /// <param name="segments">The codeword segments, in order.</param>
    /// <exception cref="InvalidImageContentException">A segmentation symbol is wrong, or the code-block has more coding passes than its bit-planes allow.</exception>
    public void Decode(Span<int> samples, int width, int height, int orientation, int style, int bitPlanes, byte[] data, ReadOnlySpan<Jpeg2000CodeBlockSegment> segments)
    {
        _width = width;
        _height = height;
        _isVerticallyCausal = (style & Jpeg2000CodingStyle.StyleVerticallyCausal) != 0;
        samples = samples[..(width * height)];
        samples.Clear();
        var flags = _flagBuffer.Span[..Flags.GetCount(width, height)];
        flags.Clear();
        ResetContexts();

        var bypass = (style & Jpeg2000CodingStyle.StyleBypass) != 0;
        var reset = (style & Jpeg2000CodingStyle.StyleReset) != 0;
        var segmentationSymbols = (style & Jpeg2000CodingStyle.StyleSegmentationSymbols) != 0;

        // A codeword segment that is cut after a pass (a layer that is not decoded, or a writer that drops layers) was not
        // flushed there: the symbols that end its last pass, the segmentation symbol included, may not be decodable
        var passCount = 0;
        foreach (var segment in segments)
        {
            passCount += segment.PassCount;
        }

        var lastPass = passCount - 1;
        var isCut = passCount < (3 * bitPlanes) - 2 && !Jpeg2000CodeBlockSegment.IsTerminatedAfter(lastPass, style);
        var zeroCoding = Flags.GetZeroCodingContexts(orientation);
        var pass = 0;
        foreach (var segment in segments)
        {
            // D.6: from the fifth bit-plane, the significance propagation and magnitude refinement passes are raw
            var isRaw = bypass && pass >= Jpeg2000CodeBlockSegment.FirstBypassPass && (pass - 1) % 3 != 2;
            if (isRaw)
            {
                _rawData = data;
                _rawPosition = segment.Offset;
                _rawEnd = segment.Offset + segment.Length;
                _rawBits = 0;
                _rawByte = 0;
            }
            else
            {
                _mq.Initialize(data, segment.Offset, segment.Length, _wordBuffer);
            }

            for (var i = 0; i < segment.PassCount; i++, pass++)
            {
                // The first pass is the cleanup pass of the most significant bit-plane; three passes follow per bit-plane
                var plane = bitPlanes - 1 - ((pass + 2) / 3);
                if (plane < 0)
                    throw Jpeg2000Format.Invalid("a code-block has more coding passes than its bit-planes allow.");

                if (reset && pass > 0)
                {
                    ResetContexts();
                }

                var type = pass == 0 ? 2 : (pass - 1) % 3;
                DecodePass(samples, flags, zeroCoding, plane, type, isRaw);
                if (type == 2 && segmentationSymbols)
                {
                    // D.5: the symbols 1, 0, 1, 0 in the uniform context end each cleanup pass
                    if (DecodeSegmentationSymbol() != 0b1010 && !(isCut && pass == lastPass))
                        throw Jpeg2000Format.Invalid("the segmentation symbol of a code-block is wrong.");
                }
            }
        }
    }

    public void Dispose()
    {
        _flagBuffer.Dispose();
        _wordBuffer.Dispose();
    }

    // Table D.7: the state 0 with 0 as the more probable symbol, but for three of them
    private void ResetContexts()
    {
        _contexts.AsSpan().Fill(Jpeg2000Tier1MqDecoder.GetState(state: 0, moreProbable: 0));
        _contexts[0] = Jpeg2000Tier1MqDecoder.GetState(Jpeg2000MqTables.ZeroNeighborState, moreProbable: 0);
        _contexts[ContextRunLength] = Jpeg2000Tier1MqDecoder.GetState(Jpeg2000MqTables.RunLengthState, moreProbable: 0);
        _contexts[ContextUniform] = Jpeg2000Tier1MqDecoder.GetState(Jpeg2000MqTables.UniformState, moreProbable: 0);
    }

    private uint DecodeSegmentationSymbol()
    {
        _mq.Prepare(columns: 1);
        var registers = _mq.Load();
        var symbol = 0u;
        for (var i = 0; i < 4; i++)
        {
            symbol = (symbol << 1) | Jpeg2000Tier1MqDecoder.Decode(ref registers, ref _contexts[ContextUniform], in Jpeg2000Tier1MqDecoder.StateTable, in _mq.Words);
        }

        _mq.Store(in registers);
        return symbol;
    }

    private int ReadRawBit()
    {
        if (_rawBits == 0)
        {
            // D.6: a bit is stuffed after an FF byte; past the end of the segment, the bits are 1
            var previous = _rawByte;
            _rawByte = _rawPosition < _rawEnd ? _rawData[_rawPosition] : 0xFF;
            _rawPosition++;
            _rawBits = previous == 0xFF ? 7 : 8;
        }

        _rawBits--;
        return (_rawByte >> _rawBits) & 1;
    }

    private void DecodePass(Span<int> samples, Span<ulong> flags, ReadOnlySpan<byte> zeroCoding, int plane, int type, bool isRaw)
    {
        var width = _width;
        var height = _height;
        var stride = Flags.GetStride(width);

        // The invariants of the unchecked accesses of the stripes: the buffers hold the code-block and, for the flags, its
        // border. Every context comes from the tables
        if (width * height > Jpeg2000Tier1Tables.MaxSamples || flags.Length < Flags.GetCount(width, height) || samples.Length < width * height || zeroCoding.Length != Flags.WindowCount)
            throw new InvalidOperationException("The buffers of the coding pass do not hold the code-block.");

        ref var zeroCodingContexts = ref unsafe(MemoryMarshal.GetReference(zeroCoding));
        for (int y = 0, first = stride + 1; y < height; y += 4, first += stride)
        {
            var rows = Flags.GetRowMask(height - y);
            for (var x = 0; x < width; x += Jpeg2000Tier1MqDecoder.MaxColumns)
            {
                var columns = Math.Min(Jpeg2000Tier1MqDecoder.MaxColumns, width - x);

                // The first and last words that SetSignificant writes
                Debug.Assert(first + x - stride - 1 >= 0 && first + x + columns + stride < flags.Length);
                ref var flag = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(flags), first + x));
                ref var sample = ref unsafe(Unsafe.Add(ref MemoryMarshal.GetReference(samples), (y * width) + x));
                if (isRaw)
                {
                    if (type == 0)
                    {
                        DecodeRawSignificancePropagation(ref flag, ref sample, columns, rows, plane);
                    }
                    else
                    {
                        DecodeRawMagnitudeRefinement(ref flag, ref sample, columns, rows, plane);
                    }

                    continue;
                }

                _mq.Prepare(columns);
                switch (type)
                {
                    case 0:
                        DecodeSignificancePropagation(ref flag, ref sample, ref zeroCodingContexts, columns, rows, plane);
                        break;

                    case 1:
                        DecodeMagnitudeRefinement(ref flag, ref sample, columns, rows, plane);
                        break;

                    default:
                        DecodeCleanup(ref flag, ref sample, ref zeroCodingContexts, columns, rows, plane);
                        break;
                }
            }
        }
    }

    // The passes over the columns of a stripe: "flag" is the word of the first column and "sample" its first coefficient. The
    // ones that use the arithmetic decoder call nothing, so that its registers and the state of the loops stay in
    // processor registers. The position of the bits of a row in the flags, three times the row, is what the loops over the
    // rows use
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private void DecodeSignificancePropagation(ref ulong flag, ref int sample, ref byte zeroCoding, int columns, ulong rows, int plane)
    {
        ref var contexts = ref unsafe(MemoryMarshal.GetArrayDataReference(_contexts));
        ref readonly var states = ref Jpeg2000Tier1MqDecoder.StateTable;
        ref readonly var words = ref _mq.Words;
        var width = _width;
        var isVerticallyCausal = _isVerticallyCausal;
        var significant = 3u << plane;
        var registers = _mq.Load();
        for (var x = 0; x < columns; x++)
        {
            ref var column = ref unsafe(Unsafe.Add(ref flag, x));
            var value = column;
            var candidates = Flags.GetSignificanceCandidates(value) & rows;
            if (candidates == 0)
                continue;

            do
            {
                var row = BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                var window = value >> row;
                value |= Flags.Visited << row;
                if (DecodeSignificance(ref registers, ref contexts, in states, in words, ref zeroCoding, window) == 0)
                    continue;

                var negative = DecodeSign(ref registers, ref contexts, in states, in words, window);
                ref var coefficient = ref unsafe(Unsafe.Add(ref sample, (Flags.GetRow(row) * width) + x));
                coefficient = (int)(significant | (negative << 31));
                value = Flags.SetSignificant(ref column, value, row, Flags.GetStride(width), negative, isVerticallyCausal);

                // The coefficient below has a significant neighbor now
                candidates |= (Flags.FirstRow << 3 << row) & Flags.GetInsignificant(value) & rows;
            }
            while (candidates != 0);

            column = value;
        }

        _mq.Store(in registers);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecodeRawSignificancePropagation(ref ulong flag, ref int sample, int columns, ulong rows, int plane)
    {
        for (var x = 0; x < columns; x++)
        {
            ref var column = ref unsafe(Unsafe.Add(ref flag, x));
            var value = column;
            var candidates = Flags.GetSignificanceCandidates(value) & rows;
            while (candidates != 0)
            {
                var row = BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                value |= Flags.Visited << row;
                if (ReadRawBit() == 0)
                    continue;

                var negative = (uint)ReadRawBit();
                ref var coefficient = ref unsafe(Unsafe.Add(ref sample, (Flags.GetRow(row) * _width) + x));
                coefficient = (int)((3u << plane) | (negative << 31));
                value = Flags.SetSignificant(ref column, value, row, Flags.GetStride(_width), negative, _isVerticallyCausal);
                candidates |= (Flags.FirstRow << 3 << row) & Flags.GetInsignificant(value) & rows;
            }

            column = value;
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private void DecodeMagnitudeRefinement(ref ulong flag, ref int sample, int columns, ulong rows, int plane)
    {
        ref var contexts = ref unsafe(MemoryMarshal.GetArrayDataReference(_contexts));
        ref readonly var states = ref Jpeg2000Tier1MqDecoder.StateTable;
        ref readonly var words = ref _mq.Words;
        var width = _width;
        var registers = _mq.Load();
        for (var x = 0; x < columns; x++)
        {
            ref var column = ref unsafe(Unsafe.Add(ref flag, x));
            var value = column;
            var candidates = Flags.GetRefinementCandidates(value) & rows;
            if (candidates == 0)
                continue;

            column = value | (candidates * Flags.Refined);
            do
            {
                var row = BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                var window = value >> row;

                // Table D.4
                var context = (window & Flags.Refined) != 0 ? ContextMagnitude + 2 : (window & Flags.NeighborMask) != 0 ? ContextMagnitude + 1 : ContextMagnitude;
                var decision = (int)Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref unsafe(Unsafe.Add(ref contexts, context)), in states, in words);

                // Adds 1 << plane, or subtracts it
                ref var coefficient = ref unsafe(Unsafe.Add(ref sample, (Flags.GetRow(row) * width) + x));
                coefficient += ((decision << 1) - 1) << plane;
            }
            while (candidates != 0);
        }

        _mq.Store(in registers);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void DecodeRawMagnitudeRefinement(ref ulong flag, ref int sample, int columns, ulong rows, int plane)
    {
        for (var x = 0; x < columns; x++)
        {
            ref var column = ref unsafe(Unsafe.Add(ref flag, x));
            var value = column;
            var candidates = Flags.GetRefinementCandidates(value) & rows;
            column = value | (candidates * Flags.Refined);
            while (candidates != 0)
            {
                var row = BitOperations.TrailingZeroCount(candidates);
                candidates &= candidates - 1;
                ref var coefficient = ref unsafe(Unsafe.Add(ref sample, (Flags.GetRow(row) * _width) + x));
                coefficient += ((ReadRawBit() << 1) - 1) << plane;
            }
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private void DecodeCleanup(ref ulong flag, ref int sample, ref byte zeroCoding, int columns, ulong rows, int plane)
    {
        ref var contexts = ref unsafe(MemoryMarshal.GetArrayDataReference(_contexts));
        ref readonly var states = ref Jpeg2000Tier1MqDecoder.StateTable;
        ref readonly var words = ref _mq.Words;
        var width = _width;
        var isVerticallyCausal = _isVerticallyCausal;
        var significant = 3u << plane;
        var registers = _mq.Load();
        for (var x = 0; x < columns; x++)
        {
            ref var column = ref unsafe(Unsafe.Add(ref flag, x));
            var value = column;
            ulong candidates;
            int row;
            if (Flags.IsRunLengthColumn(value) && rows == Flags.AllRows)
            {
                // D.3.4: the four coefficients of the column are insignificant and have no significant neighbor
                if (Jpeg2000Tier1MqDecoder.Decode(ref registers, ref unsafe(Unsafe.Add(ref contexts, ContextRunLength)), in states, in words) == 0)
                    continue;

                ref var uniform = ref unsafe(Unsafe.Add(ref contexts, ContextUniform));
                row = (int)Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref uniform, in states, in words) << 1;
                row |= (int)Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref uniform, in states, in words);
                row *= 3;

                // The rows below are coded one by one
                candidates = Flags.AllRows & (~1UL << row);
            }
            else
            {
                candidates = Flags.GetCleanupCandidates(value) & rows;
                while (true)
                {
                    if (candidates == 0)
                        goto EndOfColumn;

                    row = BitOperations.TrailingZeroCount(candidates);
                    candidates &= candidates - 1;
                    if (DecodeSignificance(ref registers, ref contexts, in states, in words, ref zeroCoding, value >> row) != 0)
                        break;
                }
            }

            while (true)
            {
                // The coefficient of the row is significant
                var negative = DecodeSign(ref registers, ref contexts, in states, in words, value >> row);
                ref var coefficient = ref unsafe(Unsafe.Add(ref sample, (Flags.GetRow(row) * width) + x));
                coefficient = (int)(significant | (negative << 31));
                value = Flags.SetSignificant(ref column, value, row, Flags.GetStride(width), negative, isVerticallyCausal);
                while (true)
                {
                    if (candidates == 0)
                        goto EndOfColumn;

                    row = BitOperations.TrailingZeroCount(candidates);
                    candidates &= candidates - 1;
                    if (DecodeSignificance(ref registers, ref contexts, in states, in words, ref zeroCoding, value >> row) != 0)
                        break;
                }
            }

        EndOfColumn:
            column = value & ~(Flags.AllRows * Flags.Visited);
        }

        _mq.Store(in registers);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DecodeSignificance(ref Jpeg2000Tier1MqDecoder.Registers registers, ref ulong contexts, ref readonly ulong states, ref readonly ulong words, ref byte zeroCoding, ulong window)
    {
        var context = unsafe(Unsafe.Add(ref zeroCoding, (nint)(window & Flags.NeighborMask)));
        return Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref unsafe(Unsafe.Add(ref contexts, context)), in states, in words);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint DecodeSign(ref Jpeg2000Tier1MqDecoder.Registers registers, ref ulong contexts, ref readonly ulong states, ref readonly ulong words, ulong window)
    {
        var entry = Flags.GetSignContext(window);
        return Jpeg2000Tier1MqDecoder.DecodeEquiprobable(ref registers, ref unsafe(Unsafe.Add(ref contexts, entry & 0x7F)), in states, in words) ^ (uint)(entry >> 7);
    }
}
