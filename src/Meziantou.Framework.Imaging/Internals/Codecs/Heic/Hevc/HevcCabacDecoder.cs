using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The arithmetic decoding engine of the slice segment data and its context variables (Rec. ITU-T H.265, clauses 9.3.2
/// "Initialization process" and 9.3.4.3 "Arithmetic decoding process").
/// </summary>
/// <remarks>
/// <para>
/// The specification reads the data one bit at a time into <c>ivlOffset</c>. The decoder reads whole bytes ahead instead:
/// <see cref="HevcCabacEngine.Offset"/> holds <c>ivlOffset</c> followed by the <see cref="HevcCabacEngine.ExtraBits"/> bits
/// that the specification has not read yet, so that a renormalization only shifts the registers.
/// The position of the specification in the data stays known, which is where the decoding continues after a bin that
/// terminates it (the PCM samples, the next substream).
/// </para>
/// <para>
/// A context variable is one byte: <c>pStateIdx</c> in the bits 1 to 6, <c>valMps</c> in the bit 0. Reading past the end
/// of the data is <see cref="InvalidImageContentException"/>.
/// </para>
/// </remarks>
internal sealed class HevcCabacDecoder
{
    // The bytes that can be read past the position of BeginReadAhead without reading past the end of the array
    private const int ReadAheadLength = 256;

    private readonly byte[] _contexts = new byte[HevcContextLayout.Count];
    private byte[]? _tail;
    private byte[] _data = [];
    private int _end;

    // The position of the first byte of _data in the data given to Initialize, and the last position from which
    // ReadAheadLength bytes can be read
    private int _dataPosition;
    private int _lastReadAheadPosition;
    private HevcCabacEngine _engine;

    /// <summary>Gets the context variables, in the layout of <see cref="HevcContextLayout"/>.</summary>
    public Span<byte> Contexts => _contexts;

    /// <summary>Gets the registers of the arithmetic decoding engine (<see cref="BeginReadAhead"/>).</summary>
    public ref HevcCabacEngine Engine => ref _engine;

    /// <summary>
    /// Gets the position in the data of the bit that follows the last bit that the arithmetic decoder of the specification
    /// has read.
    /// </summary>
    public long BitPosition => (((long)_dataPosition + _engine.Position) << 3) - _engine.ExtraBits;

    /// <summary>
    /// Initializes the context variables of a slice (clause 9.3.2.2 "Initialization process for context variables").
    /// </summary>
    /// <param name="initType">The initialization type of the slice (Equation 9-7).</param>
    /// <param name="sliceQpY"><c>SliceQpY</c>.</param>
    public void InitializeContexts(int initType, int sliceQpY)
    {
        var initValues = initType switch
        {
            0 => HevcCabacTables.InitValues0,
            1 => HevcCabacTables.InitValues1,
            _ => HevcCabacTables.InitValues2,
        };
        var qp = Math.Clamp(sliceQpY, 0, 51);
        for (var i = 0; i < _contexts.Length; i++)
        {
            // Equations 9-4 to 9-6
            var initValue = initValues[i];
            var slopeIdx = initValue >> 4;
            var offsetIdx = initValue & 15;
            var m = (slopeIdx * 5) - 45;
            var n = (offsetIdx << 3) - 16;
            var preCtxState = Math.Clamp(((m * qp) >> 4) + n, 1, 126);
            var valMps = preCtxState <= 63 ? 0 : 1;
            var pStateIdx = valMps is not 0 ? preCtxState - 64 : 63 - preCtxState;
            _contexts[i] = (byte)((pStateIdx << 1) | valMps);
        }
    }

    /// <summary>
    /// Initializes the arithmetic decoding engine at a byte of the data (clause 9.3.2.6 "Initialization process for the
    /// arithmetic decoding engine").
    /// </summary>
    /// <param name="data">The array that holds the payload of the NAL unit, without emulation prevention bytes.</param>
    /// <param name="position">The position of the first byte to read.</param>
    /// <param name="end">The position of the end of the payload.</param>
    /// <exception cref="InvalidImageContentException">The data are truncated, or start with a value that is not one of an arithmetic codeword.</exception>
    public void Initialize(byte[] data, int position, int end)
    {
        _data = data;
        _end = end;
        _dataPosition = 0;
        _lastReadAheadPosition = data.Length - ReadAheadLength;

        // ivlOffset is read_bits( 9 )
        _engine.Range = 510UL << HevcCabacEngine.Scale;
        _engine.Offset = 0;
        _engine.ExtraBits = -9;
        _engine.Position = position;
        Refill();
        if (_engine.Offset >= _engine.Range)
            throw HevcErrors.Invalid("the arithmetic codeword of a slice segment starts with a forbidden value.");
    }

    /// <summary>Decodes a bin with a context variable (clause 9.3.4.3.2 "Arithmetic decoding process for a binary decision").</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public int DecodeDecision(int ctxIdx)
    {
        var bin = _engine.DecodeDecision(ref _contexts[ctxIdx], ref HevcCabacTables.TransitionsReference);
        if (_engine.ExtraBits < 0)
        {
            Refill();
        }

        return bin;
    }

    /// <summary>Decodes a bin without context (clause 9.3.4.3.4 "Bypass decoding process for binary decisions").</summary>
    public int DecodeBypass()
    {
        ref var engine = ref _engine;
        engine.Offset <<= 1;
        if (--engine.ExtraBits < 0)
        {
            Refill();
        }

        // ivlOffset is less than twice ivlCurrRange: the sign of the difference is the one of the comparison. Most of these
        // bins are hard to predict, like those of HevcCabacEngine.DecodeDecision
        var difference = engine.Offset - engine.Range;
        var zero = (long)difference >> 63;
        engine.Offset = difference + (engine.Range & (ulong)zero);
        return (int)zero + 1;
    }

    /// <summary>Decodes <paramref name="count"/> bypass bins, the first one being the most significant bit of the result.</summary>
    /// <param name="count">The number of bins: 31 at most.</param>
    public int DecodeBypassBits(int count)
    {
        Debug.Assert(count is >= 0 and <= 31);
        ref var engine = ref _engine;
        if (engine.ExtraBits < count)
        {
            // The bits of the bins are read first: when the data end before them, the bins are past the end of the data
            Refill();
            if (engine.ExtraBits < count)
                throw HevcErrors.Truncated();
        }

        // The bins are the binary digits of ivlOffset / ivlCurrRange once the count bits are read into ivlOffset: each
        // bypass bin doubles ivlOffset, adds a bit, and subtracts ivlCurrRange when it is not smaller. ivlOffset stays below
        // ivlCurrRange, so the quotient has count bits, and the remainder is computed modulo 2^64
        var quotient = (engine.Offset >> (HevcCabacEngine.Scale - count)) / (engine.Range >> HevcCabacEngine.Scale);
        engine.Offset = (engine.Offset << count) - (quotient * engine.Range);
        engine.ExtraBits -= count;
        return (int)quotient;
    }

    /// <summary>
    /// Decodes <c>coeff_abs_level_remaining</c> (clause 9.3.3.11): a prefix of at most 4 bins and a suffix of
    /// <paramref name="cRiceParam"/> bins, or a prefix of 4 bins and an Exp-Golomb code of order <paramref name="cRiceParam"/> + 1.
    /// </summary>
    /// <param name="cRiceParam"><c>cRiceParam</c>.</param>
    /// <exception cref="InvalidImageContentException">The value is larger than the levels of transform coefficients.</exception>
    public int DecodeCoeffAbsLevelRemaining(int cRiceParam)
    {
        var prefix = 0;
        while (DecodeBypass() is not 0)
        {
            // The longest codes are those of the largest transform coefficient levels: a longer prefix is not a value
            if (++prefix > 32)
                throw HevcErrors.Invalid("a transform coefficient level is out of range.");
        }

        if (prefix <= 3)
            return (prefix << cRiceParam) + DecodeBypassBits(cRiceParam);

        var length = prefix - 3 + cRiceParam;
        if (length > 30)
            throw HevcErrors.Invalid("a transform coefficient level is out of range.");

        var value = (((1L << (prefix - 3)) + 3 - 1) << cRiceParam) + DecodeBypassBits(length);
        if (value > MaxCoeffAbsLevelRemaining)
            throw HevcErrors.Invalid("a transform coefficient level is out of range.");

        return (int)value;
    }

    /// <summary>The largest value of <c>coeff_abs_level_remaining</c> that <see cref="DecodeCoeffAbsLevelRemaining"/> accepts.</summary>
    public const int MaxCoeffAbsLevelRemaining = 2 * -HevcInverseTransform.CoeffMin;

    /// <summary>
    /// Decodes a bin before termination (clause 9.3.4.3.5 "Decoding process for binary decisions before termination"):
    /// <c>end_of_slice_segment_flag</c>, <c>end_of_subset_one_bit</c> and <c>pcm_flag</c>. After a bin equal to 1, the
    /// arithmetic decoding is terminated and <see cref="BitPosition"/> is the position of the bit that follows the
    /// codeword.
    /// </summary>
    /// <exception cref="InvalidImageContentException">The codeword does not end with a bit equal to 1.</exception>
    public int DecodeTerminate()
    {
        ref var engine = ref _engine;
        engine.Range -= 2UL << HevcCabacEngine.Scale;
        if (engine.Offset >= engine.Range)
        {
            // The last bit read into ivlOffset is rbsp_stop_one_bit or alignment_bit_equal_to_one, and the bit that an
            // encoder writes after pcm_flag (clause 9.3.5.6). It is checked in the data: a bypass bin may have changed it
            // in ivlOffset since it was read
            var lastBit = ((long)engine.Position << 3) - engine.ExtraBits - 1;
            if (((_data[(int)(lastBit >> 3)] >> (7 - (int)(lastBit & 7))) & 1) is 0)
                throw HevcErrors.Invalid("an arithmetic codeword does not end with a bit equal to 1.");

            return 1;
        }

        if (engine.Range < 256UL << HevcCabacEngine.Scale)
        {
            engine.Range <<= 1;
            engine.Offset <<= 1;
            if (--engine.ExtraBits < 0)
            {
                Refill();
            }
        }

        return 0;
    }

    /// <summary>Copies the context variables to <paramref name="destination"/> (clause 9.3.2.4, the storage process).</summary>
    public void SaveContexts(Span<byte> destination) => _contexts.CopyTo(destination);

    /// <summary>Copies the context variables from <paramref name="source"/> (clause 9.3.2.5, the synchronization process).</summary>
    public void LoadContexts(ReadOnlySpan<byte> source) => source.CopyTo(_contexts);

    /// <summary>
    /// Prepares the decoding of bins on a local copy of <see cref="Engine"/>, with <see cref="HevcCabacEngine.RefillUnchecked"/>
    /// and <see cref="HevcCabacEngine.FillUnchecked"/>: <see cref="ReadAheadLength"/> bytes can be read from its position,
    /// whatever the end of the data. The caller decodes at most 1,900 bits (each refill reads 8 bytes and moves by 6 bytes at
    /// most), then calls <see cref="EndReadAhead"/>, which reports the bits that were read past the end of the data.
    /// </summary>
    /// <returns>The first byte of the data.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public ref byte BeginReadAhead()
    {
        if (_engine.Position > _lastReadAheadPosition)
        {
            MoveToTail();
        }

        return ref unsafe(MemoryMarshal.GetArrayDataReference(_data));
    }

    /// <summary>Stores the registers of a loop that started with <see cref="BeginReadAhead"/>.</summary>
    /// <exception cref="InvalidImageContentException">The bins need bits after the end of the data.</exception>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void EndReadAhead(HevcCabacEngine engine)
    {
        _engine = engine;
        if (engine.Position > _end)
        {
            DiscardReadAhead();
        }
    }

    // The bits after the end of the data are not read yet when no bin needed them
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void DiscardReadAhead()
    {
        _engine.ExtraBits -= (_engine.Position - _end) << 3;
        _engine.Position = _end;
        if (_engine.ExtraBits < 0)
            throw HevcErrors.Truncated();
    }

    // Continues in a copy of the last bytes of the data, followed by ReadAheadLength zeros. It starts with the bytes whose
    // bits are in the registers, which DecodeTerminate reads
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void MoveToTail()
    {
        _tail ??= new byte[2 * ReadAheadLength + 8];
        var start = Math.Max(0, _engine.Position - 8);
        var source = _data.AsSpan(start, _end - start);
        source.CopyTo(_tail);
        _tail.AsSpan(source.Length).Clear();
        _data = _tail;
        _end -= start;
        _engine.Position -= start;
        _dataPosition += start;

        // The position is at most the end of the data, which ReadAheadLength zeros follow
        _lastReadAheadPosition = int.MaxValue;
    }

    /// <summary>
    /// Reads the bytes that the specification is reading bits of, and the bytes that follow them while there is room:
    /// the position of the specification must not be past the end of the data.
    /// </summary>
    /// <exception cref="InvalidImageContentException">The data are truncated.</exception>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private void Refill()
    {
        ref var engine = ref _engine;
        while (engine.ExtraBits <= HevcCabacEngine.Scale - 8 && engine.Position < _end)
        {
            engine.Offset |= (ulong)_data[engine.Position++] << (HevcCabacEngine.Scale - 8 - engine.ExtraBits);
            engine.ExtraBits += 8;
        }

        if (engine.ExtraBits < 0)
            throw HevcErrors.Truncated();
    }
}
