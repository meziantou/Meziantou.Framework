using System.Numerics;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Creates the context models of zpaq: the components, and the bytecode of the program that computes their contexts
/// (HCOMP). The models are the ones that <c>makeConfig</c> generates in libzpaq.cpp, which is in the public domain.
/// </summary>
/// <remarks>
/// The program keeps the last 64 KiB in M, from the end to the start: C is the position of the last byte. H has the contexts
/// of the components, then, from the index 255, the position of the last occurrence of each byte. The comments have the source
/// of the instructions.
/// </remarks>
internal sealed class ZpaqModelBuilder
{
    private const int HashBits = 9;
    private const int MemoryBits = 16;

    /// <summary>The context of a byte of the codes of <see cref="ZpaqByteLz77Transform"/>: the state of the parser, or the previous literal.</summary>
    public const int Lz77State = 511;

    private readonly List<byte> _components = [];
    private readonly List<byte> _program = [];

    // The base-2 logarithm of the memory of a large component
    private readonly int _maxBits;
    private int _count;

    // The number of bits of the last context
    private int _contextBits = 5;

    /// <param name="blockBits">The base-2 logarithm of the size of the block, in MiB.</param>
    public ZpaqModelBuilder(int blockBits)
    {
        _maxBits = blockBits + 20;

        // c-- *c=a a+= 255 d=a *d=c
        _program.AddRange([18, 104, 135, 255, 88, 114]);
    }

    /// <summary>Parses the codes of <see cref="ZpaqByteLz77Transform"/>, for the contexts that use <see cref="Lz77State"/>.</summary>
    /// <param name="programLength">The length of the program of the transform, which precedes the codes.</param>
    public void ParseLz77Codes(int programLength)
    {
        // R1 is 1 + the number of bytes before the next code, R2 is the first byte of the code
        // a=r 1 a== 0 if a= (the program, its type and its length)
        // else a== 1 if a=*c r=a 2 a> 63 if a>>= 6 a++ a++ else a++ a++ endif
        // else a-- endif endif r=a 1
        _program.AddRange([7, 1, 223, 0, 47, 4, 71, (byte)(programLength + 3), 63, 22, 223, 1, 47, 17, 69, 55, 2, 239, 63, 47, 6, 215, 6, 1, 1, 63, 2, 1, 1, 63, 1, 2, 55, 1]);
    }

    /// <summary>Adds a component that predicts a bit from a context.</summary>
    /// <param name="limit">The maximum count of a prediction (CM), or <see langword="null"/> for the bit histories (ICM).</param>
    /// <param name="period">The position modulo the period is in the context, when it is more than 1.</param>
    /// <param name="distanceByte">The distance of the last occurrence of this byte is in the context.</param>
    /// <param name="skip">The number of bytes to skip before the ones of <paramref name="masks"/>.</param>
    /// <param name="masks">The masks of the last bytes that are in the context, or <see cref="Lz77State"/>.</param>
    public void AddContext(int? limit = null, int period = 0, byte? distanceByte = null, int skip = 0, params ReadOnlySpan<int> masks)
    {
        _contextBits = 11 + (distanceByte is not null ? 6 : GetBitLength(period));
        foreach (var mask in masks)
        {
            _contextBits += BitOperations.PopCount((uint)mask) * 3 / 4;
        }

        _contextBits = Math.Min(_contextBits, _maxBits);
        if (limit is { } value)
        {
            _components.AddRange([(byte)ZpaqComponentType.Cm, (byte)(_contextBits - 2), (byte)value]);
        }
        else
        {
            _components.AddRange([(byte)ZpaqComponentType.Icm, (byte)(_contextBits - 6)]);
        }

        // d= (index) *d=0
        var index = (byte)_count;
        _program.AddRange([95, index, 52]);
        if (period > 1)
        {
            // a=c a&= (period - 1) hashd, or a=c a%= (period) hashd
            _program.AddRange(BitOperations.IsPow2(period) ? [66, 175, (byte)(period - 1), 60] : [66, 167, (byte)period, 60]);
        }

        if (distanceByte is { } previous)
        {
            // a= 255 a+= (byte) d=a a=*d a-=c a> 255 if a= 255 endif d= (index) hashd
            _program.AddRange([71, 255, 135, previous, 88, 70, 138, 239, 255, 47, 2, 71, 255, 95, index, 60]);
        }

        if (skip > 0 || masks.Length > 0)
        {
            // b=c
            _program.Add(74);
        }

        if (skip >= 256)
        {
            // a= (high) a<<= 8 a+= (low) a+=b b=a
            _program.AddRange([71, (byte)(skip >> 8), 207, 8, 135, (byte)skip, 129, 72]);
        }
        else if (skip > 0)
        {
            // a= (skip) a+=b b=a
            _program.AddRange([71, (byte)skip, 129, 72]);
        }

        for (var i = 0; i < masks.Length; i++)
        {
            switch (masks[i])
            {
                case 0:
                    break;

                case 255:
                    // a=*b hashd
                    _program.AddRange([68, 60]);
                    break;

                case Lz77State:
                    // a=r 1 a> 1 if a=r 2 a< 64 if a=*b hashd else a>>= 6 hashd a=r 1 hashd endif
                    // else a= 255 hashd a=r 2 hashd endif
                    _program.AddRange([7, 1, 239, 1, 47, 18, 7, 2, 231, 64, 47, 4, 68, 60, 63, 6, 215, 6, 60, 7, 1, 60, 63, 6, 71, 255, 60, 7, 2, 60]);
                    break;

                default:
                    // a=*b a&= (mask) hashd
                    _program.AddRange([68, 175, (byte)masks[i], 60]);
                    break;
            }

            if (i < masks.Length - 1)
            {
                // b++
                _program.Add(9);
            }
        }

        _count++;
    }

    /// <summary>Adds components (ISSE), each one refining the prediction of the previous one with a longer context.</summary>
    /// <param name="lengths">The number of bytes that each component adds to the context.</param>
    public void AddChain(params ReadOnlySpan<int> lengths)
    {
        // d= (index - 1) b=c a=*d d++
        _program.AddRange([95, (byte)(_count - 1), 74, 70, 25]);
        for (var i = 0; i < lengths.Length; i++)
        {
            var isLast = i == lengths.Length - 1;
            for (var j = 0; j < lengths[i]; j++)
            {
                // hash b++
                _program.Add(59);
                if (!isLast || j < lengths[i] - 1)
                {
                    _program.Add(9);
                }

                _contextBits += 6;
            }

            // *d=a d++
            _program.Add(112);
            if (!isLast)
            {
                _program.Add(25);
            }

            _contextBits = Math.Min(_contextBits, _maxBits);
            _components.AddRange([(byte)ZpaqComponentType.Isse, (byte)(_contextBits - 6), (byte)(_count - 1)]);
            _count++;
        }
    }

    /// <summary>Adds a component that predicts what followed the last occurrence of a long context.</summary>
    public void AddMatch()
    {
        _components.AddRange([(byte)ZpaqComponentType.Match, (byte)(_maxBits - 2), (byte)_maxBits]);

        // d= (index) a=*d a*= 24 a+=*c a++ *d=a
        _program.AddRange([95, (byte)_count, 70, 151, 24, 133, 1, 112]);
        _count++;
    }

    /// <summary>Adds components whose contexts are the last words: the current one, then it and each previous one.</summary>
    public void AddWords(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _components.AddRange(i is 0
                ? [(byte)ZpaqComponentType.Icm, (byte)(_maxBits - 6)]
                : [(byte)ZpaqComponentType.Isse, (byte)(_maxBits - 6), (byte)(_count + i - 1)]);
        }

        // (A letter is hashed in each context)
        // d= (index), or d++, then a=*d a*= 20 a+=*c a++ *d=a
        List<byte> letter = [];
        for (var i = 0; i < count; i++)
        {
            letter.AddRange(i is 0 ? [95, (byte)_count] : [25]);
            letter.AddRange([70, 151, 20, 133, 1, 112]);
        }

        // (At the end of a word, each context moves to the next component)
        // d= (index + i - 1) a=*d d++ *d=a, then d= (index) *d=0
        List<byte> separator = [];
        for (var i = count - 1; i > 0; i--)
        {
            separator.AddRange([95, (byte)(_count + i - 1), 70, 25, 112]);
        }

        separator.AddRange([95, (byte)_count, 52]);

        // a=*c a&= 223 a-= 65 a&= 255 a< 26 if (letter) else (separator) endif
        _program.AddRange([69, 175, 223, 143, 65, 175, 255, 231, 26, 47, (byte)(letter.Count + 2)]);
        _program.AddRange(letter);
        _program.AddRange([63, (byte)separator.Count]);
        _program.AddRange(separator);
        _count += count;
        _contextBits = _maxBits;
    }

    /// <summary>Adds a component that mixes the predictions of all the previous ones.</summary>
    /// <param name="contextBits">The number of bits of the context that selects the weights, the ones of the current byte included.</param>
    public void AddMixer(int contextBits)
    {
        _components.AddRange([(byte)ZpaqComponentType.Mix, (byte)contextBits, 0, (byte)_count, 24, 255]);
        AddLastBytes(contextBits);
    }

    /// <summary>Adds a component that mixes the predictions of the two previous ones.</summary>
    /// <param name="contextBits">The number of bits of the context that selects the weight.</param>
    public void AddPairMixer(int contextBits)
    {
        _components.AddRange([(byte)ZpaqComponentType.Mix2, (byte)contextBits, (byte)(_count - 1), (byte)(_count - 2), 24, 255]);
        AddLastBytes(contextBits);
    }

    /// <summary>Adds a component that corrects the prediction of the previous one (SSE).</summary>
    /// <param name="contextBits">The number of bits of the context, the ones of the current byte included.</param>
    public void AddEstimator(int contextBits)
    {
        _components.AddRange([(byte)ZpaqComponentType.Sse, (byte)contextBits, (byte)(_count - 1), 32, 255]);
        AddLastBytes(contextBits);
    }

    private void AddLastBytes(int contextBits)
    {
        if (contextBits > 8)
        {
            // d= (index) *d=0 b=c a=0
            _program.AddRange([95, (byte)_count, 52, 74, 4]);
            for (; contextBits >= 16; contextBits -= 8)
            {
                // a<<= 8 a+=*b b++
                _program.AddRange([207, 8, 132]);
                if (contextBits > 16)
                {
                    _program.Add(9);
                }
            }

            if (contextBits > 8)
            {
                // a<<= 8 a+=*b a>>= (16 - contextBits)
                _program.AddRange([207, 8, 132, 215, (byte)(16 - contextBits)]);
            }

            // a<<= 8 *d=a
            _program.AddRange([207, 8, 112]);
        }

        _count++;
    }

    /// <summary>Creates the header of a block.</summary>
    /// <param name="postHashBits">The base-2 logarithm of the length of the memory H of the transform.</param>
    /// <param name="postMemoryBits">The base-2 logarithm of the length of the memory M of the transform.</param>
    public byte[] Build(int postHashBits, int postMemoryBits)
    {
        // The program ends with halt
        return [HashBits, MemoryBits, (byte)postHashBits, (byte)postMemoryBits, (byte)_count, .. _components, 0, .. _program, 56, 0];
    }

    private static int GetBitLength(int value) => 32 - BitOperations.LeadingZeroCount((uint)value);
}
