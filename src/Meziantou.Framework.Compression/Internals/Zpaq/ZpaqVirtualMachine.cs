using System.Diagnostics.CodeAnalysis;


namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Runs a ZPAQL program: the one that computes the contexts of a model (HCOMP), or the one that transforms the decoded data
/// (PCOMP). The program runs once for each byte, and keeps its memory and its registers, except A, between the runs.
/// </summary>
/// <remarks>
/// The program comes from the archive, and can never halt. Each run adds to a budget of instructions, which also depends on
/// the memory of the program (a transform of a whole block runs at the end of the block). A byte that is written adds to the
/// budget too: the reader of the block limits the length of the output.
/// </remarks>
internal sealed class ZpaqVirtualMachine
{
    private const int RegisterCount = 256;
    private const long BaseInstructionCount = 1 << 20;
    private const long InstructionsPerMemoryItem = 8;
    private const long InstructionsPerRun = 4096;
    private const long InstructionsPerOutputByte = 64;

    // No run adds more than this to the budget, so that it does not overflow
    private const long MaxInstructionCount = long.MaxValue / 2;

    // An operand can follow the last opcode: two zeros end the program
    private readonly byte[] _program;
    private readonly int _programLength;
    private readonly uint[] _h;
    private readonly byte[] _m;
    private readonly uint[] _r = new uint[RegisterCount];
    private readonly bool _hasOutput;
    private long _instructionCount;
    private uint _a;
    private uint _b;
    private uint _c;
    private uint _d;
    private bool _flag;
    private int _position;

    /// <param name="program">The program.</param>
    /// <param name="hashBits">The base-2 logarithm of the number of items of H.</param>
    /// <param name="memoryBits">The base-2 logarithm of the number of items of M.</param>
    /// <param name="hasOutput">Whether the program writes the output (PCOMP). Otherwise, the instruction that writes a byte does nothing.</param>
    public ZpaqVirtualMachine(ReadOnlySpan<byte> program, int hashBits, int memoryBits, bool hasOutput)
    {
        _programLength = program.Length;
        _program = new byte[program.Length + 2];
        program.CopyTo(_program);
        _h = ZpaqMemory.Allocate<uint>(hashBits);
        _m = ZpaqMemory.Allocate<byte>(memoryBits);
        _hasOutput = hasOutput;
        _instructionCount = BaseInstructionCount + (InstructionsPerMemoryItem * ((long)_h.Length + _m.Length));
    }

    /// <summary>Gets a value indicating whether the program waits for space in the output: call <see cref="Resume"/>.</summary>
    public bool IsSuspended { get; private set; }

    /// <summary>Copies the first items of H, the contexts of the components. The index of an item wraps around.</summary>
    public void CopyContexts(Span<uint> destination)
    {
        var h = _h;
        for (var i = 0; i < destination.Length; i++)
        {
            destination[i] = h[i & (h.Length - 1)];
        }
    }

    /// <summary>Runs the program for a byte, or for <see cref="uint.MaxValue"/> at the end of a segment.</summary>
    /// <exception cref="InvalidDataException">The program is not valid, or it runs for too long.</exception>
    public void Run(uint input, Span<byte> output, ref int written)
    {
        _a = input;
        _position = 0;
        _instructionCount = Math.Min(_instructionCount + InstructionsPerRun, MaxInstructionCount);
        Execute(output, ref written);
    }

    /// <summary>Continues a run that is suspended.</summary>
    public void Resume(Span<byte> output, ref int written) => Execute(output, ref written);

    private void Execute(Span<byte> output, ref int written)
    {
        var program = _program;
        var programLength = _programLength;
        var h = _h;
        var m = _m;
        var r = _r;
        var hMask = (uint)h.Length - 1;
        var mMask = (uint)m.Length - 1;
        var a = _a;
        var b = _b;
        var c = _c;
        var d = _d;
        var flag = _flag;
        var position = _position;
        var remaining = _instructionCount;
        IsSuspended = false;
        while (true)
        {
            if ((uint)position >= (uint)programLength)
                ThrowInvalidProgram();

            if (--remaining < 0)
                ThrowTooManyInstructions();

            int opcode = program[position++];
            if (opcode >= 64)
            {
                if (opcode is 255)
                {
                    position = program[position] + (program[position + 1] << 8);
                    continue;
                }

                var value = (opcode & 7) switch
                {
                    0 => a,
                    1 => b,
                    2 => c,
                    3 => d,
                    4 => m[b & mMask],
                    5 => m[c & mMask],
                    6 => h[d & hMask],
                    _ => program[position++],
                };

                switch (opcode >> 3)
                {
                    case 8:
                        a = value;
                        break;
                    case 9:
                        b = value;
                        break;
                    case 10:
                        c = value;
                        break;
                    case 11:
                        d = value;
                        break;
                    case 12:
                        m[b & mMask] = (byte)value;
                        break;
                    case 13:
                        m[c & mMask] = (byte)value;
                        break;
                    case 14:
                        h[d & hMask] = value;
                        break;
                    case 16:
                        a += value;
                        break;
                    case 17:
                        a -= value;
                        break;
                    case 18:
                        a *= value;
                        break;
                    case 19:
                        a = value is 0 ? 0 : a / value;
                        break;
                    case 20:
                        a = value is 0 ? 0 : a % value;
                        break;
                    case 21:
                        a &= value;
                        break;
                    case 22:
                        a &= ~value;
                        break;
                    case 23:
                        a |= value;
                        break;
                    case 24:
                        a ^= value;
                        break;
                    case 25:
                        a <<= (int)value;
                        break;
                    case 26:
                        a >>= (int)value;
                        break;
                    case 27:
                        flag = a == value;
                        break;
                    case 28:
                        flag = a < value;
                        break;
                    case 29:
                        flag = a > value;
                        break;
                    default:
                        ThrowInvalidProgram();
                        break;
                }

                continue;
            }

            switch (opcode)
            {
                case 1:
                    a++;
                    break;
                case 2:
                    a--;
                    break;
                case 3:
                    a = ~a;
                    break;
                case 4:
                    a = 0;
                    break;
                case 7:
                    a = r[program[position++]];
                    break;
                case 8:
                    (a, b) = (b, a);
                    break;
                case 9:
                    b++;
                    break;
                case 10:
                    b--;
                    break;
                case 11:
                    b = ~b;
                    break;
                case 12:
                    b = 0;
                    break;
                case 15:
                    b = r[program[position++]];
                    break;
                case 16:
                    (a, c) = (c, a);
                    break;
                case 17:
                    c++;
                    break;
                case 18:
                    c--;
                    break;
                case 19:
                    c = ~c;
                    break;
                case 20:
                    c = 0;
                    break;
                case 23:
                    c = r[program[position++]];
                    break;
                case 24:
                    (a, d) = (d, a);
                    break;
                case 25:
                    d++;
                    break;
                case 26:
                    d--;
                    break;
                case 27:
                    d = ~d;
                    break;
                case 28:
                    d = 0;
                    break;
                case 31:
                    d = r[program[position++]];
                    break;
                case 32:
                    a = Exchange(ref m[b & mMask], a);
                    break;
                case 33:
                    m[b & mMask]++;
                    break;
                case 34:
                    m[b & mMask]--;
                    break;
                case 35:
                    m[b & mMask] ^= 0xFF;
                    break;
                case 36:
                    m[b & mMask] = 0;
                    break;
                case 39:
                    position += flag ? (sbyte)program[position] + 1 : 1;
                    break;
                case 40:
                    a = Exchange(ref m[c & mMask], a);
                    break;
                case 41:
                    m[c & mMask]++;
                    break;
                case 42:
                    m[c & mMask]--;
                    break;
                case 43:
                    m[c & mMask] ^= 0xFF;
                    break;
                case 44:
                    m[c & mMask] = 0;
                    break;
                case 47:
                    position += flag ? 1 : (sbyte)program[position] + 1;
                    break;
                case 48:
                    (a, h[d & hMask]) = (h[d & hMask], a);
                    break;
                case 49:
                    h[d & hMask]++;
                    break;
                case 50:
                    h[d & hMask]--;
                    break;
                case 51:
                    h[d & hMask] = ~h[d & hMask];
                    break;
                case 52:
                    h[d & hMask] = 0;
                    break;
                case 55:
                    r[program[position++]] = a;
                    break;
                case 56:
                    _b = b;
                    _c = c;
                    _d = d;
                    _flag = flag;
                    _instructionCount = remaining;
                    return;
                case 57:
                    if (!_hasOutput)
                        break;

                    if (written >= output.Length)
                    {
                        // The instruction runs again when there is some space
                        _a = a;
                        _b = b;
                        _c = c;
                        _d = d;
                        _flag = flag;
                        _position = position - 1;
                        _instructionCount = remaining;
                        IsSuspended = true;
                        return;
                    }

                    output[written++] = (byte)a;
                    remaining = Math.Min(remaining + InstructionsPerOutputByte, MaxInstructionCount);
                    break;
                case 59:
                    a = (a + m[b & mMask] + 512) * 773;
                    break;
                case 60:
                    h[d & hMask] = (h[d & hMask] + a + 512) * 773;
                    break;
                case 63:
                    position += (sbyte)program[position] + 1;
                    break;
                default:
                    ThrowInvalidProgram();
                    break;
            }
        }
    }

    /// <summary>Exchanges a byte of M with the low byte of A, whose other bytes do not change.</summary>
    private static uint Exchange(ref byte item, uint a)
    {
        var previous = item;
        item = (byte)a;
        return (a & 0xFFFFFF00) | previous;
    }

    [DoesNotReturn]
    private static void ThrowInvalidProgram() => throw new InvalidDataException("A program of a ZPAQ block is not valid.");

    [DoesNotReturn]
    private static void ThrowTooManyInstructions() => throw new InvalidDataException("A program of a ZPAQ block runs for too long.");
}
