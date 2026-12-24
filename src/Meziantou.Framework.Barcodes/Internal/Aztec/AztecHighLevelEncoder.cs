using System.Buffers;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Barcodes.Internal.Aztec;

// Converts the data to the bit stream of the character modes (ISO/IEC 24778, 7.3). The encoder follows every useful
// sequence of latches, shifts and binary shifts at once, and keeps the states that no other state beats, so that the bit
// stream is the shortest one.
internal static class AztecHighLevelEncoder
{
    internal const int ModeUpper = 0;
    internal const int ModeLower = 1;
    internal const int ModeDigit = 2;
    internal const int ModeMixed = 3;
    internal const int ModePunct = 4;
    private const int ModeCount = 5;

    // The bits that latch from a mode to another, at index from * ModeCount + to: the number of bits in the upper 16 bits,
    // their value in the lower 16 bits
    private static ReadOnlySpan<int> LatchTable =>
    [
        0, (5 << 16) + 28, (5 << 16) + 30, (5 << 16) + 29, (10 << 16) + (29 << 5) + 30,
        (9 << 16) + (30 << 4) + 14, 0, (5 << 16) + 30, (5 << 16) + 29, (10 << 16) + (29 << 5) + 30,
        (4 << 16) + 14, (9 << 16) + (14 << 5) + 28, 0, (9 << 16) + (14 << 5) + 29, (14 << 16) + (14 << 10) + (29 << 5) + 30,
        (5 << 16) + 29, (5 << 16) + 28, (10 << 16) + (29 << 5) + 30, 0, (5 << 16) + 30,
        (5 << 16) + 31, (10 << 16) + (31 << 5) + 28, (10 << 16) + (31 << 5) + 30, (10 << 16) + (31 << 5) + 29, 0,
    ];

    // The code that shifts from a mode to another for one character, at index from * ModeCount + to, or -1
    private static ReadOnlySpan<int> ShiftTable =>
    [
        -1, -1, -1, -1, 0,
        28, -1, -1, -1, 0,
        15, -1, -1, -1, 0,
        -1, -1, -1, -1, 0,
        -1, -1, -1, -1, -1,
    ];

    // The code of a byte in each mode, at index mode * 256 + byte, or 0 when the mode has no such character
    private static readonly byte[] CharMap = CreateCharMap();

    /// <summary>Gets whether every encoding of the data takes more than a number of bits.</summary>
    /// <remarks>
    /// The shortest code of a character has 4 bits (the Digit mode), and the one of a pair of characters 5 bits (the codes 2
    /// to 5 of the Punct mode).
    /// </remarks>
    public static bool IsLongerThan(ReadOnlySpan<byte> data, int bitCount)
    {
        var minimumBitCount = 0;
        var index = 0;
        while (index < data.Length)
        {
            var isPair = index + 1 < data.Length && (data[index], data[index + 1]) is ((byte)'\r', (byte)'\n') or ((byte)'.' or (byte)',' or (byte)':', (byte)' ');
            minimumBitCount += isPair ? 5 : 4;
            if (minimumBitCount > bitCount)
                return true;

            index += isPair ? 2 : 1;
        }

        return false;
    }

    private static byte[] CreateCharMap()
    {
        var map = new byte[ModeCount * 256];
        map[(ModeUpper * 256) + ' '] = 1;
        map[(ModeLower * 256) + ' '] = 1;
        map[(ModeDigit * 256) + ' '] = 1;
        for (var c = 'A'; c <= 'Z'; c++)
        {
            map[(ModeUpper * 256) + c] = (byte)(c - 'A' + 2);
        }

        for (var c = 'a'; c <= 'z'; c++)
        {
            map[(ModeLower * 256) + c] = (byte)(c - 'a' + 2);
        }

        for (var c = '0'; c <= '9'; c++)
        {
            map[(ModeDigit * 256) + c] = (byte)(c - '0' + 2);
        }

        map[(ModeDigit * 256) + ','] = 12;
        map[(ModeDigit * 256) + '.'] = 13;

        ReadOnlySpan<byte> mixed = [0x20, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B, 0x0C, 0x0D, 0x1B, 0x1C, 0x1D, 0x1E, 0x1F, (byte)'@', (byte)'\\', (byte)'^', (byte)'_', (byte)'`', (byte)'|', (byte)'~', 0x7F];
        for (var i = 0; i < mixed.Length; i++)
        {
            map[(ModeMixed * 256) + mixed[i]] = (byte)(i + 1);
        }

        // Codes 2 to 5 are the pairs CR LF, ". ", ", " and ": "
        ReadOnlySpan<byte> punct = [(byte)'\r', 0, 0, 0, 0, (byte)'!', (byte)'"', (byte)'#', (byte)'$', (byte)'%', (byte)'&', (byte)'\'', (byte)'(', (byte)')', (byte)'*', (byte)'+', (byte)',', (byte)'-', (byte)'.', (byte)'/', (byte)':', (byte)';', (byte)'<', (byte)'=', (byte)'>', (byte)'?', (byte)'[', (byte)']', (byte)'{', (byte)'}'];
        for (var i = 0; i < punct.Length; i++)
        {
            if (punct[i] is not 0)
            {
                map[(ModePunct * 256) + punct[i]] = (byte)(i + 1);
            }
        }

        return map;
    }

    public static AztecBitList Encode(ReadOnlySpan<byte> data, int? eci)
    {
        var tokens = new TokenStore();
        try
        {
            var states = new List<State> { State.Initial };
            if (eci is { } value)
            {
                states[0] = states[0].AppendEci(tokens, value);
            }

            var next = new List<State>();
            var simplified = new List<State>();
            for (var index = 0; index < data.Length; index++)
            {
                var nextChar = index + 1 < data.Length ? (char)data[index + 1] : '\0';
                var pairCode = ((char)data[index], nextChar) switch
                {
                    ('\r', '\n') => 2,
                    ('.', ' ') => 3,
                    (',', ' ') => 4,
                    (':', ' ') => 5,
                    _ => 0,
                };

                // The states of the previous character do not change while the next ones are added to another list
                next.Clear();
                if (pairCode > 0)
                {
                    foreach (ref readonly var state in CollectionsMarshal.AsSpan(states))
                    {
                        UpdateStateForPair(tokens, state, index, pairCode, next);
                    }

                    index++;
                }
                else
                {
                    foreach (ref readonly var state in CollectionsMarshal.AsSpan(states))
                    {
                        UpdateStateForChar(tokens, state, data[index], index, next);
                    }
                }

                SimplifyStates(next, simplified);
                (states, simplified) = (simplified, states);
            }

            var best = states[0];
            foreach (var state in states)
            {
                if (state.BitCount < best.BitCount)
                {
                    best = state;
                }
            }

            return best.ToBits(tokens, data);
        }
        finally
        {
            tokens.Dispose();
        }
    }

    private static void UpdateStateForChar(TokenStore tokens, in State state, byte ch, int index, List<State> result)
    {
        var charMap = CharMap;
        var charInCurrentTable = charMap[(state.Mode * 256) + ch] > 0;
        State stateNoBinary = default;
        var hasStateNoBinary = false;
        for (var mode = 0; mode < ModeCount; mode++)
        {
            int charInMode = charMap[(mode * 256) + ch];
            if (charInMode > 0)
            {
                if (!hasStateNoBinary)
                {
                    stateNoBinary = state.EndBinaryShift(tokens, index);
                    hasStateNoBinary = true;
                }

                // When the character is in the current mode, latching to another mode (except to the 4-bit digit mode)
                // costs the same bits after this character, so it is never better
                if (!charInCurrentTable || mode == state.Mode || mode == ModeDigit)
                {
                    result.Add(stateNoBinary.LatchAndAppend(tokens, mode, charInMode));
                }

                if (!charInCurrentTable && ShiftTable[(state.Mode * ModeCount) + mode] >= 0)
                {
                    result.Add(stateNoBinary.ShiftAndAppend(tokens, mode, charInMode));
                }
            }
        }

        // Starting a binary shift is never better when the character is in the current mode
        if (state.BinaryShiftByteCount > 0 || !charInCurrentTable)
        {
            result.Add(state.AddBinaryShiftByte(tokens, index));
        }
    }

    private static void UpdateStateForPair(TokenStore tokens, in State state, int index, int pairCode, List<State> result)
    {
        var stateNoBinary = state.EndBinaryShift(tokens, index);
        result.Add(stateNoBinary.LatchAndAppend(tokens, ModePunct, pairCode));
        if (state.Mode != ModePunct)
        {
            result.Add(stateNoBinary.ShiftAndAppend(tokens, ModePunct, pairCode));
        }

        if (pairCode is 3 or 4)
        {
            // The period or the comma, then the space, in the digit mode
            result.Add(stateNoBinary.LatchAndAppend(tokens, ModeDigit, 16 - pairCode).LatchAndAppend(tokens, ModeDigit, 1));
        }

        if (state.BinaryShiftByteCount > 0)
        {
            result.Add(state.AddBinaryShiftByte(tokens, index).AddBinaryShiftByte(tokens, index + 1));
        }
    }

    private static void SimplifyStates(List<State> states, List<State> result)
    {
        result.Clear();
        foreach (var newState in states)
        {
            var add = true;
            for (var i = result.Count - 1; i >= 0; i--)
            {
                var oldState = result[i];
                if (oldState.IsBetterThanOrEqualTo(newState))
                {
                    add = false;
                    break;
                }

                if (newState.IsBetterThanOrEqualTo(oldState))
                {
                    result.RemoveAt(i);
                }
            }

            if (add)
            {
                result.Add(newState);
            }
        }
    }

    // A sequence of bits, or (when BinaryShiftLength > 0) a binary shift of the bytes from BinaryShiftStart. Previous is
    // the index of the previous token in the store, or -1.
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Token(int Previous, int Value, int BitCount, int BinaryShiftStart, int BinaryShiftLength)
    {
        public void AppendTo(AztecBitList bits, ReadOnlySpan<byte> data)
        {
            if (BinaryShiftLength is 0)
            {
                bits.Append(Value, BitCount);
                return;
            }

            for (var i = 0; i < BinaryShiftLength; i++)
            {
                // A length of 32 to 62 bytes is cheaper as two binary shifts (31 bytes, then the rest) than as one
                // binary shift with an 11-bit length
                if (i == 0 || (i == 31 && BinaryShiftLength <= 62))
                {
                    bits.Append(31, 5); // B/S
                    if (BinaryShiftLength > 62)
                    {
                        bits.Append(BinaryShiftLength - 31, 16);
                    }
                    else if (i == 0)
                    {
                        bits.Append(Math.Min(BinaryShiftLength, 31), 5);
                    }
                    else
                    {
                        bits.Append(BinaryShiftLength - 31, 5);
                    }
                }

                bits.Append(data[BinaryShiftStart + i], 8);
            }
        }
    }

    // The tokens of every state, in an array of the pool: the states refer to them by index, so they hold no reference
    // and the states that are dropped cost no allocation
    private sealed class TokenStore : IDisposable
    {
        private Token[] _tokens = ArrayPool<Token>.Shared.Rent(256);
        private int _count;

        public ref readonly Token this[int index] => ref _tokens[index];

        public int Add(int previous, int value, int bitCount, int binaryShiftStart = 0, int binaryShiftLength = 0)
        {
            if (_count == _tokens.Length)
            {
                var tokens = ArrayPool<Token>.Shared.Rent(_count * 2);
                _tokens.AsSpan(0, _count).CopyTo(tokens);
                ArrayPool<Token>.Shared.Return(_tokens);
                _tokens = tokens;
            }

            _tokens[_count] = new Token(previous, value, bitCount, binaryShiftStart, binaryShiftLength);
            return _count++;
        }

        public void Dispose()
        {
            ArrayPool<Token>.Shared.Return(_tokens);
            _tokens = [];
            _count = 0;
        }
    }

    // A value without references: the candidates of a character are copied in lists, and only their tokens are stored
    [StructLayout(LayoutKind.Auto)]
    private readonly struct State
    {
        public static readonly State Initial = new(token: -1, ModeUpper, binaryShiftByteCount: 0, bitCount: 0);

        private readonly int _token;
        private readonly int _binaryShiftCost;

        private State(int token, int mode, int binaryShiftByteCount, int bitCount)
        {
            _token = token;
            Mode = mode;
            BinaryShiftByteCount = binaryShiftByteCount;
            BitCount = bitCount;
            _binaryShiftCost = binaryShiftByteCount switch
            {
                > 62 => 21,
                > 31 => 20,
                > 0 => 10,
                _ => 0,
            };
        }

        public int Mode { get; }

        public int BinaryShiftByteCount { get; }

        public int BitCount { get; }

        // P/S FLG(n), the number of digits, and the digits of the ECI assignment number
        public State AppendEci(TokenStore tokens, int eci)
        {
            var result = ShiftAndAppend(tokens, ModePunct, 0);
            var digits = eci.ToString(CultureInfo.InvariantCulture);
            var token = tokens.Add(result._token, digits.Length, 3);
            foreach (var digit in digits)
            {
                token = tokens.Add(token, digit - '0' + 2, 4);
            }

            return new State(token, Mode, 0, result.BitCount + 3 + (digits.Length * 4));
        }

        public State LatchAndAppend(TokenStore tokens, int mode, int value)
        {
            // The latch and the value are one token: the bits of the latch, then the bits of the value
            var modeBitCount = mode == ModeDigit ? 4 : 5;
            var latch = LatchTable[(Mode * ModeCount) + mode];
            var token = tokens.Add(_token, ((latch & 0xFFFF) << modeBitCount) | value, (latch >> 16) + modeBitCount);
            return new State(token, mode, 0, BitCount + (latch >> 16) + modeBitCount);
        }

        // The shifts go to the upper and the punctuation modes, whose codes have 5 bits
        public State ShiftAndAppend(TokenStore tokens, int mode, int value)
        {
            // The shift and the value are one token
            var modeBitCount = Mode == ModeDigit ? 4 : 5;
            var token = tokens.Add(_token, (ShiftTable[(Mode * ModeCount) + mode] << 5) | value, modeBitCount + 5);
            return new State(token, Mode, 0, BitCount + modeBitCount + 5);
        }

        public State AddBinaryShiftByte(TokenStore tokens, int index)
        {
            var token = _token;
            var mode = Mode;
            var bitCount = BitCount;
            if (mode is ModePunct or ModeDigit)
            {
                // These modes have no B/S
                var latch = LatchTable[(mode * ModeCount) + ModeUpper];
                token = tokens.Add(token, latch & 0xFFFF, latch >> 16);
                bitCount += latch >> 16;
                mode = ModeUpper;
            }

            var deltaBitCount = BinaryShiftByteCount switch
            {
                0 or 31 => 18,
                62 => 9,
                _ => 8,
            };

            var result = new State(token, mode, BinaryShiftByteCount + 1, bitCount + deltaBitCount);
            if (result.BinaryShiftByteCount == 2047 + 31)
            {
                // The longest binary shift
                result = result.EndBinaryShift(tokens, index + 1);
            }

            return result;
        }

        public State EndBinaryShift(TokenStore tokens, int index)
        {
            if (BinaryShiftByteCount is 0)
                return this;

            var token = tokens.Add(_token, value: 0, bitCount: 0, index - BinaryShiftByteCount, BinaryShiftByteCount);
            return new State(token, Mode, 0, BitCount);
        }

        public bool IsBetterThanOrEqualTo(in State other)
        {
            var newModeBitCount = BitCount + (LatchTable[(Mode * ModeCount) + other.Mode] >> 16);
            if (BinaryShiftByteCount < other.BinaryShiftByteCount)
            {
                newModeBitCount += other._binaryShiftCost - _binaryShiftCost;
            }
            else if (BinaryShiftByteCount > other.BinaryShiftByteCount && other.BinaryShiftByteCount > 0)
            {
                // This state may cross the 31-byte boundary where the other one stays below it
                newModeBitCount += 10;
            }

            return newModeBitCount <= other.BitCount;
        }

        public AztecBitList ToBits(TokenStore tokens, ReadOnlySpan<byte> data)
        {
            var order = new List<int>();
            for (var token = EndBinaryShift(tokens, data.Length)._token; token >= 0; token = tokens[token].Previous)
            {
                order.Add(token);
            }

            var bits = new AztecBitList();
            for (var i = order.Count - 1; i >= 0; i--)
            {
                tokens[order[i]].AppendTo(bits, data);
            }

            return bits;
        }
    }
}
