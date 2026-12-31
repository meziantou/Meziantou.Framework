using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The arithmetic decoder of T.800, Annex C, arranged for the coding passes of a code-block: it takes the decisions of
/// <see cref="Jpeg2000MqDecoder"/>, which follows the flow charts of C.3, for every codeword segment, valid or not.
/// </summary>
/// <remarks>
/// <para>
/// A and Chigh are in the bits 47 to 62 of 64-bit registers, and the bits that are read ahead are under Chigh: a decision
/// compares whole registers, because these bits are a fraction of the unit of Chigh, and a comparison is the sign of a
/// subtraction. A carry out of Chigh is lost, as in the 32-bit register of Annex C.
/// </para>
/// <para>
/// The bytes of the segment are first cut into words without stuffed bits (<see cref="Prepare"/>), so that reading them in a
/// coding pass is one load and one addition: the passes have no call, and every register stays in a processor register.
/// </para>
/// </remarks>
[StructLayout(LayoutKind.Auto)]
internal struct Jpeg2000Tier1MqDecoder
{
    /// <summary>The largest number of columns of a stripe that a call of <see cref="Prepare"/> covers.</summary>
    public const int MaxColumns = 64;

    /// <summary>The number of words that <see cref="Initialize"/> needs.</summary>
    public const int WordCount = 2048;

    // The probability estimate is at the place of A in the register
    private const int ProbabilityShift = 47;
    private const ulong ProbabilityMask = 0xFFFFUL << ProbabilityShift;

    // A word: the number of its bits in the bits 0 to 5; whether another word follows in the bit 6; its bits, at most 48,
    // from the bit 62 down; in the bit 63, the carry to add to the last bit of the word before
    private const ulong WordLengthMask = 0x3F;
    private const int WordNextShift = 6;
    private const int WordBitsShift = 15;

    private const int StateTableLength = 512;

    /// <summary>
    /// The states that follow a state, four entries for each context byte of <see cref="Jpeg2000MqTables.ContextTransitions"/>
    /// (the state of Table C.2 and the more probable symbol): after a more probable symbol with a renormalization, after a
    /// less probable symbol, and after a more probable symbol without a renormalization (the state itself). The last
    /// one is not used. A state is a word: Qe at the place of A in the register, and the index of the entries of the states that
    /// follow it in the bits 2 to 8, whose lowest bit is the more probable symbol.
    /// </summary>
    private static readonly ulong[] NextStates = CreateNextStates();

    private byte[] _data;
    private int _position;
    private int _end;
    private Av1PooledArray<ulong> _words;
    private int _wordEnd;
    private bool _isExhausted;
    private Registers _registers;

    /// <summary>The registers of the decoder: a coding pass works on a copy, which stays in processor registers.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal struct Registers
    {
        /// <summary>A.</summary>
        public long Interval;

        /// <summary>C.</summary>
        public long Code;

        /// <summary>The number of bits read ahead, under Chigh.</summary>
        public int Count;

        /// <summary>The index of the next word.</summary>
        public int Word;
    }

    /// <summary>Gets the states that follow each state, for <see cref="Decode"/>.</summary>
    public static ref readonly ulong StateTable => ref unsafe(MemoryMarshal.GetArrayDataReference(NextStates));

    /// <summary>Gets the words, for <see cref="Decode"/>.</summary>
    public readonly ref readonly ulong Words => ref unsafe(MemoryMarshal.GetReference(_words.Span));

    /// <summary>Gets the word of a context in a state of Table C.2.</summary>
    public static ulong GetState(int state, int moreProbable) => CreateState((state << 1) | moreProbable);

    /// <summary>Starts the decoding of a codeword segment (INITDEC).</summary>
    /// <param name="data">The array that holds the segment.</param>
    /// <param name="offset">The offset of the segment.</param>
    /// <param name="length">The length of the segment.</param>
    /// <param name="words">A buffer of <see cref="WordCount"/> words, used until the next call.</param>
    public void Initialize(byte[] data, int offset, int length, Av1PooledArray<ulong> words)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(words.Length, WordCount);
        _data = data;
        _position = offset;
        _end = offset + length;
        _words = words;
        _wordEnd = 0;
        _isExhausted = false;

        // The first byte, then seven bits of what follows
        _registers = new Registers { Interval = 0x8000L << ProbabilityShift, Code = (long)ByteAt(offset) << (ProbabilityShift + 7), Count = -7 };
        Prepare(columns: 1);
        ReadWords(ref _registers, in Words);
    }

    /// <summary>Gets a copy of the registers; <see cref="Store"/> puts it back.</summary>
    public readonly Registers Load() => _registers;

    public void Store(in Registers registers) => _registers = registers;

    /// <summary>Makes sure that the words hold what a coding pass reads in some columns of a stripe.</summary>
    /// <param name="columns">The number of columns, at most <see cref="MaxColumns"/>.</param>
    /// <remarks>
    /// A pass takes at most ten decisions in a column of a stripe (the run-length mode of the cleanup pass: the run length,
    /// the two bits of the row, its sign, then the significance and the sign of the three other coefficients), and a decision
    /// consumes at most 15 bits, because Qe is at least 1. Two consecutive words have at least 23 bits: one is only cut short
    /// before a carry, which follows an FF byte, and the word that starts with the carry has then at least 15 bits. So a
    /// column reads less than 14 words, and the last word, which repeats, is never passed.
    /// </remarks>
    public void Prepare(int columns)
    {
        Debug.Assert(columns <= MaxColumns);
        if (!_isExhausted && _wordEnd - _registers.Word < (14 * columns) + 4)
        {
            FillWords();
        }
    }

    /// <summary>Decodes one decision in a context (DECODE).</summary>
    /// <param name="registers">The registers.</param>
    /// <param name="context">The state of the context; it is updated.</param>
    /// <param name="states"><see cref="StateTable"/>.</param>
    /// <param name="words"><see cref="Words"/>.</param>
    /// <returns>The decision, 0 or 1.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint Decode(ref Registers registers, ref ulong context, ref readonly ulong states, ref readonly ulong words)
    {
        var state = context;
        var probability = (long)(state & ProbabilityMask);
        var interval = registers.Interval - probability;
        var code = registers.Code - probability;

        // The more probable symbol without a renormalization: A - Qe has its most significant bit, and C - Qe is positive
        if ((interval & ~(code >> 1) & (0x8000L << ProbabilityShift)) != 0)
        {
            registers.Interval = interval;
            registers.Code = code;
            return (uint)(state >> 2) & 1;
        }

        // The conditions are unpredictable: they are computed, not branched on. Chigh < Qe is the less probable sub-interval,
        // the lower one. The symbol is then the less probable one, unless A - Qe < Qe: the conditional exchanges of Figures
        // C.16 and C.17
        var exchange = interval - probability;
        var isLessProbable = (ulong)(code ^ exchange) >> 63;
        var isLower = code >> 63;
        interval -= exchange & isLower;
        code += probability & isLower;
        Debug.Assert((state & 0x1FC) + isLessProbable < StateTableLength);
        context = unsafe(Unsafe.Add(ref Unsafe.AsRef(in states), (nint)((state & 0x1FC) + isLessProbable)));
        Renormalize(ref registers, interval, code, in words);
        return (uint)((state >> 2) ^ isLessProbable) & 1;
    }

    /// <summary>Decodes one decision in a context, as <see cref="Decode"/> does, without a branch on the kind of decision.</summary>
    /// <remarks>
    /// This is the faster one when a decision is about as likely to need a renormalization as not: the contexts whose symbols are
    /// nearly equiprobable.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint DecodeEquiprobable(ref Registers registers, ref ulong context, ref readonly ulong states, ref readonly ulong words)
    {
        var state = context;
        var probability = (long)(state & ProbabilityMask);
        var interval = registers.Interval - probability;
        var code = registers.Code - probability;

        // 1 for the more probable symbol without a renormalization, which does not change the state
        var isUnchanged = (ulong)(interval & ~(code >> 1)) >> 62;
        var exchange = interval - probability;
        var isLessProbable = (ulong)(code ^ exchange) >> 63;
        var isLower = code >> 63;
        interval -= exchange & isLower;
        code += probability & isLower;
        Debug.Assert((state & 0x1FC) + isLessProbable < StateTableLength);
        context = unsafe(Unsafe.Add(ref Unsafe.AsRef(in states), (nint)((state & 0x1FC) + (isUnchanged << 1) + isLessProbable)));
        Renormalize(ref registers, interval, code, in words);
        return (uint)((state >> 2) ^ isLessProbable) & 1;
    }

    // RENORMD
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Renormalize(ref Registers registers, long interval, long code, ref readonly ulong words)
    {
        var shift = BitOperations.LeadingZeroCount((ulong)interval) - 1;
        registers.Interval = interval << shift;
        registers.Code = (code << shift) & long.MaxValue;
        registers.Count -= shift;
        if (registers.Count < 0)
        {
            ReadWords(ref registers, in words);
        }
    }

    // BYTEIN: the bits that Chigh misses, and the next ones
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void ReadWords(ref Registers registers, ref readonly ulong words)
    {
        do
        {
            // Prepare: the word is in the buffer
            Debug.Assert((uint)registers.Word < WordCount);
            var word = unsafe(Unsafe.Add(ref Unsafe.AsRef(in words), registers.Word));
            registers.Word += (int)(word >> WordNextShift) & 1;

            // The first bit goes to the bit 46 - Count: ~Count is -Count - 1
            registers.Code = (registers.Code + (long)((word >> WordBitsShift) << ~registers.Count)) & long.MaxValue;
            registers.Count += (int)(word & WordLengthMask);
        }
        while (registers.Count < 0);
    }

    private readonly uint ByteAt(int position) => position < _end ? _data[position] : 0xFFu;

    /// <summary>Cuts the next bytes of the segment into words, after the words that were not read.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private void FillWords()
    {
        var words = _words.Span[..WordCount];
        var count = _wordEnd - _registers.Word;
        words[_registers.Word.._wordEnd].CopyTo(words);
        _registers.Word = 0;

        // The position is the one of the last byte that was read
        var position = _position;
        var segment = _data.AsSpan(0, _end);
        while (count < words.Length)
        {
            if (segment.Length - position >= sizeof(ulong))
            {
                // The six next bytes have no stuffed bit when neither the last one that was read nor the first five of them
                // are FF: no byte of the complement is zero
                var bytes = BinaryPrimitives.ReadUInt64BigEndian(segment[position..]);
                if ((((~bytes | 0xFFFF) - 0x0101_0101_0101_0101UL) & bytes & 0x8080_8080_8080_0000UL) == 0)
                {
                    words[count++] = (((bytes << 8) >> 16) << WordBitsShift) | (1UL << WordNextShift) | 48;
                    position += 6;
                    continue;
                }
            }

            var bits = 0UL;
            var length = 0;
            do
            {
                var next = ByteAt(position + 1);
                if (ByteAt(position) != 0xFF)
                {
                    bits = (bits << 8) | next;
                    length += 8;
                    position++;
                }
                else if (next > 0x8F)
                {
                    // A marker: the segment is over, 1 bits are fed
                    if (length == 0)
                    {
                        words[count++] = (((1UL << 48) - 1) << WordBitsShift) | 48;
                        _isExhausted = true;
                        _wordEnd = count;
                        return;
                    }

                    bits = (bits << 8) | 0xFF;
                    length += 8;
                }
                else if (next < 0x80 || length == 0)
                {
                    // The bit stuffed after an FF byte. When it is set, it is a carry
                    bits = (bits << 7) | next;
                    length += 7;
                    position++;
                }
                else
                {
                    // A carry changes Chigh: Annex C adds it once the bits before it are consumed, as the first bit of a word is
                    break;
                }
            }
            while (length <= 40);

            words[count++] = (bits << (63 - length)) | (1UL << WordNextShift) | (uint)length;
        }

        _position = position;
        _wordEnd = count;
    }

    private static ulong CreateState(int context) => ((ulong)(Jpeg2000MqTables.ContextTransitions[context] & 0xFFFF) << ProbabilityShift) | ((uint)context << 2);

    private static ulong[] CreateNextStates()
    {
        var states = new ulong[StateTableLength];
        for (var context = 0; context < 2 * Jpeg2000MqTables.StateCount; context++)
        {
            var transitions = Jpeg2000MqTables.ContextTransitions[context];
            states[4 * context] = CreateState((int)(transitions >> 16) & 0xFF);
            states[(4 * context) + 1] = CreateState((int)(transitions >> 24));
            states[(4 * context) + 2] = CreateState(context);
        }

        return states;
    }
}
