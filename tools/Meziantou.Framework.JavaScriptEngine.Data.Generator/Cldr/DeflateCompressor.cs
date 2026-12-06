using System.Runtime.InteropServices;

namespace Meziantou.Framework.JavaScriptEngine.Data.Generator.Cldr;

/// <summary>
/// A raw Deflate (RFC 1951) compressor with a preset dictionary, which the compressors of .NET do not support. It uses
/// the algorithm of zlib level 9 (hash chains, lazy matching, a block every 16383 symbols, the smallest of the stored,
/// fixed and dynamic blocks). The output may refer to the dictionary: the decompressor must see the dictionary first
/// (CldrChunkedFile prepends it as a stored block).
/// </summary>
internal static class DeflateCompressor
{
    public const int WindowSize = 32768;
    private const int MinMatch = 3;
    private const int MaxMatch = 258;
    private const int HashBits = 15;
    private const int MaxChain = 4096;
    private const int GoodLength = 32;
    private const int NiceLength = 258;
    private const int TooFar = 4096;
    private const int BlockSymbols = 16383;
    private const int EndOfBlock = 256;
    private const int LiteralLengthCodeCount = 286;
    private const int DistanceCodeCount = 30;

    private static readonly int[] LengthBase = [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] LengthExtraBits = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] DistanceBase = [1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577];
    private static readonly int[] DistanceExtraBits = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    public static byte[] Compress(ReadOnlySpan<byte> data, ReadOnlySpan<byte> dictionary)
    {
        if (dictionary.Length > WindowSize)
            throw new ArgumentException("The dictionary is larger than the window", nameof(dictionary));

        var buffer = new byte[dictionary.Length + data.Length];
        dictionary.CopyTo(buffer);
        data.CopyTo(buffer.AsSpan(dictionary.Length));
        var tokens = FindMatches(buffer, dictionary.Length);

        var output = new BitWriter();
        if (tokens.Count == 0)
        {
            WriteBlock(output, buffer, [], blockStart: dictionary.Length, blockEnd: dictionary.Length, isFinal: true);
        }

        var position = dictionary.Length;
        for (var start = 0; start < tokens.Count; start += BlockSymbols)
        {
            var count = Math.Min(BlockSymbols, tokens.Count - start);
            var block = CollectionsMarshal.AsSpan(tokens).Slice(start, count);
            var length = 0;
            foreach (var token in block)
            {
                length += token.Distance == 0 ? 1 : token.Value;
            }

            WriteBlock(output, buffer, block, position, position + length, isFinal: start + count == tokens.Count);
            position += length;
        }

        return output.ToArray();
    }

    // zlib deflate_slow: hash chains of 3-byte strings and lazy matching
    private static List<Token> FindMatches(byte[] buffer, int start)
    {
        var head = new int[1 << HashBits];
        head.AsSpan().Fill(-1);
        var previous = new int[buffer.Length];
        for (var i = 0; i < start; i++)
        {
            Insert(i);
        }

        var tokens = new List<Token>(buffer.Length - start);
        var matchLength = MinMatch - 1;
        var matchStart = 0;
        var matchAvailable = false;
        var position = start;
        while (position < buffer.Length)
        {
            var hashHead = Insert(position);
            var previousLength = matchLength;
            var previousMatch = matchStart;
            matchLength = MinMatch - 1;
            if (hashHead >= 0 && previousLength < MaxMatch && position - hashHead <= WindowSize)
            {
                (matchLength, matchStart) = LongestMatch(position, hashHead, previousLength);
                if (matchLength == MinMatch && position - matchStart > TooFar)
                {
                    matchLength = MinMatch - 1;
                }
            }

            if (previousLength >= MinMatch && matchLength <= previousLength)
            {
                tokens.Add(new Token((ushort)previousLength, (ushort)(position - 1 - previousMatch)));
                var end = position - 1 + previousLength;
                for (var i = position + 1; i < end; i++)
                {
                    Insert(i);
                }

                position = end;
                matchAvailable = false;
                matchLength = MinMatch - 1;
            }
            else
            {
                if (matchAvailable)
                {
                    tokens.Add(new Token(buffer[position - 1], 0));
                }

                matchAvailable = true;
                position++;
            }
        }

        if (matchAvailable)
        {
            tokens.Add(new Token(buffer[position - 1], 0));
        }

        return tokens;

        // Adds the string at a position to its hash chain, and returns the previous head of the chain
        int Insert(int index)
        {
            if (index + MinMatch > buffer.Length)
                return -1;

            var hash = ((buffer[index] << 10) ^ (buffer[index + 1] << 5) ^ buffer[index + 2]) & ((1 << HashBits) - 1);
            var result = head[hash];
            previous[index] = result;
            head[hash] = index;
            return result;
        }

        (int Length, int Start) LongestMatch(int index, int candidate, int previousLength)
        {
            var chain = previousLength >= GoodLength ? MaxChain >> 2 : MaxChain;
            var maxLength = Math.Min(MaxMatch, buffer.Length - index);
            var bestLength = MinMatch - 1;
            var bestStart = 0;
            var data = buffer.AsSpan();
            while (candidate >= 0 && index - candidate <= WindowSize && chain-- > 0)
            {
                if (data[candidate + bestLength] == data[index + bestLength] || bestLength >= maxLength)
                {
                    var length = data.Slice(candidate, maxLength).CommonPrefixLength(data.Slice(index, maxLength));
                    if (length > bestLength)
                    {
                        bestLength = length;
                        bestStart = candidate;
                        if (length >= NiceLength || length >= maxLength)
                            break;
                    }
                }

                candidate = previous[candidate];
            }

            return (bestLength, bestStart);
        }
    }

    private static void WriteBlock(BitWriter output, byte[] buffer, ReadOnlySpan<Token> tokens, int blockStart, int blockEnd, bool isFinal)
    {
        var literalFrequencies = new int[LiteralLengthCodeCount];
        var distanceFrequencies = new int[DistanceCodeCount];
        foreach (var token in tokens)
        {
            if (token.Distance == 0)
            {
                literalFrequencies[token.Value]++;
            }
            else
            {
                literalFrequencies[257 + GetLengthCode(token.Value)]++;
                distanceFrequencies[GetDistanceCode(token.Distance)]++;
            }
        }

        literalFrequencies[EndOfBlock]++;
        var literalLengths = BuildLengths(literalFrequencies, 15);
        var distanceLengths = BuildLengths(distanceFrequencies, 15);

        // The header of a dynamic block: the code lengths of the two codes, run-length encoded (RFC 1951 3.2.7)
        var literalCount = LiteralLengthCodeCount;
        while (literalCount > 257 && literalLengths[literalCount - 1] == 0)
        {
            literalCount--;
        }

        var distanceCount = DistanceCodeCount;
        while (distanceCount > 1 && distanceLengths[distanceCount - 1] == 0)
        {
            distanceCount--;
        }

        var codeLengthSymbols = EncodeCodeLengths([.. literalLengths.AsSpan(0, literalCount), .. distanceLengths.AsSpan(0, distanceCount)]);
        var codeLengthFrequencies = new int[19];
        foreach (var (symbol, _) in codeLengthSymbols)
        {
            codeLengthFrequencies[symbol]++;
        }

        var codeLengthLengths = BuildLengths(codeLengthFrequencies, 7);
        var codeLengthCount = 19;
        while (codeLengthCount > 4 && codeLengthLengths[CodeLengthOrder[codeLengthCount - 1]] == 0)
        {
            codeLengthCount--;
        }

        long dynamicBits = 3 + 5 + 5 + 4 + (3 * codeLengthCount);
        foreach (var (symbol, _) in codeLengthSymbols)
        {
            dynamicBits += codeLengthLengths[symbol] + symbol switch { 16 => 2, 17 => 3, 18 => 7, _ => 0 };
        }

        dynamicBits += GetDataBits(literalLengths, distanceLengths, literalFrequencies, distanceFrequencies);
        var fixedLiteralLengths = GetFixedLiteralLengths();
        var fixedDistanceLengths = Enumerable.Repeat(5, DistanceCodeCount).ToArray();
        var fixedBits = 3 + GetDataBits(fixedLiteralLengths, fixedDistanceLengths, literalFrequencies, distanceFrequencies);
        var storedLength = blockEnd - blockStart;
        var storedBits = storedLength <= ushort.MaxValue ? 3 + 7 + 32 + (8L * storedLength) : long.MaxValue;

        if (storedBits <= fixedBits && storedBits <= dynamicBits)
        {
            output.WriteBits(isFinal ? 1 : 0, 3);
            output.AlignToByte();
            output.WriteBits(storedLength, 16);
            output.WriteBits(~storedLength & 0xFFFF, 16);
            output.WriteBytes(buffer.AsSpan(blockStart, storedLength));
            return;
        }

        if (fixedBits <= dynamicBits)
        {
            output.WriteBits((isFinal ? 1 : 0) | (1 << 1), 3);
            WriteData(output, tokens, fixedLiteralLengths, fixedDistanceLengths);
            return;
        }

        output.WriteBits((isFinal ? 1 : 0) | (2 << 1), 3);
        output.WriteBits(literalCount - 257, 5);
        output.WriteBits(distanceCount - 1, 5);
        output.WriteBits(codeLengthCount - 4, 4);
        for (var i = 0; i < codeLengthCount; i++)
        {
            output.WriteBits(codeLengthLengths[CodeLengthOrder[i]], 3);
        }

        var codeLengthCodes = GetCanonicalCodes(codeLengthLengths);
        foreach (var (symbol, extra) in codeLengthSymbols)
        {
            output.WriteCode(codeLengthCodes[symbol], codeLengthLengths[symbol]);
            switch (symbol)
            {
                case 16:
                    output.WriteBits(extra, 2);
                    break;
                case 17:
                    output.WriteBits(extra, 3);
                    break;
                case 18:
                    output.WriteBits(extra, 7);
                    break;
            }
        }

        WriteData(output, tokens, literalLengths, distanceLengths);
    }

    private static long GetDataBits(int[] literalLengths, int[] distanceLengths, int[] literalFrequencies, int[] distanceFrequencies)
    {
        long bits = 0;
        for (var i = 0; i < literalFrequencies.Length; i++)
        {
            bits += (long)literalFrequencies[i] * (literalLengths[i] + (i > 256 ? LengthExtraBits[i - 257] : 0));
        }

        for (var i = 0; i < distanceFrequencies.Length; i++)
        {
            bits += (long)distanceFrequencies[i] * (distanceLengths[i] + DistanceExtraBits[i]);
        }

        return bits;
    }

    private static void WriteData(BitWriter output, ReadOnlySpan<Token> tokens, int[] literalLengths, int[] distanceLengths)
    {
        var literalCodes = GetCanonicalCodes(literalLengths);
        var distanceCodes = GetCanonicalCodes(distanceLengths);
        foreach (var token in tokens)
        {
            if (token.Distance == 0)
            {
                output.WriteCode(literalCodes[token.Value], literalLengths[token.Value]);
                continue;
            }

            var lengthCode = GetLengthCode(token.Value);
            output.WriteCode(literalCodes[257 + lengthCode], literalLengths[257 + lengthCode]);
            output.WriteBits(token.Value - LengthBase[lengthCode], LengthExtraBits[lengthCode]);
            var distanceCode = GetDistanceCode(token.Distance);
            output.WriteCode(distanceCodes[distanceCode], distanceLengths[distanceCode]);
            output.WriteBits(token.Distance - DistanceBase[distanceCode], DistanceExtraBits[distanceCode]);
        }

        output.WriteCode(literalCodes[EndOfBlock], literalLengths[EndOfBlock]);
    }

    private static int GetLengthCode(int length)
    {
        var code = Array.BinarySearch(LengthBase, length);
        return code >= 0 ? code : ~code - 1;
    }

    private static int GetDistanceCode(int distance)
    {
        var code = Array.BinarySearch(DistanceBase, distance);
        return code >= 0 ? code : ~code - 1;
    }

    private static int[] GetFixedLiteralLengths()
    {
        var lengths = new int[288];
        for (var i = 0; i < 288; i++)
        {
            lengths[i] = i switch { < 144 => 8, < 256 => 9, < 280 => 7, _ => 8 };
        }

        // All the 288 codes: the canonical codes of 0-285 depend on the lengths of 286 and 287
        return lengths;
    }

    // The code lengths, as the symbols of the code length code: 0-15, 16 (repeat the previous length 3-6 times),
    // 17 (3-10 zeros), 18 (11-138 zeros), with the value of their extra bits
    private static List<(int Symbol, int Extra)> EncodeCodeLengths(int[] lengths)
    {
        var result = new List<(int, int)>();
        var i = 0;
        while (i < lengths.Length)
        {
            var length = lengths[i];
            var run = 1;
            while (i + run < lengths.Length && lengths[i + run] == length)
            {
                run++;
            }

            i += run;
            if (length == 0)
            {
                while (run >= 11)
                {
                    var count = Math.Min(run, 138);
                    result.Add((18, count - 11));
                    run -= count;
                }

                if (run >= 3)
                {
                    result.Add((17, run - 3));
                    run = 0;
                }
            }
            else
            {
                result.Add((length, 0));
                run--;
                while (run >= 3)
                {
                    var count = Math.Min(run, 6);
                    result.Add((16, count - 3));
                    run -= count;
                }
            }

            for (var j = 0; j < run; j++)
            {
                result.Add((length, 0));
            }
        }

        return result;
    }

    // Length-limited Huffman code lengths (package-merge). A code with fewer than 2 symbols gets 2 symbols of length 1,
    // so that every code is complete.
    private static int[] BuildLengths(int[] frequencies, int maxLength)
    {
        var lengths = new int[frequencies.Length];
        var symbols = Enumerable.Range(0, frequencies.Length).Where(i => frequencies[i] > 0).OrderBy(i => frequencies[i]).ThenBy(i => i).ToList();
        if (symbols.Count < 2)
        {
            var first = symbols.Count == 1 ? symbols[0] : 0;
            lengths[first] = 1;
            lengths[first == 0 ? 1 : 0] = 1;
            return lengths;
        }

        var leaves = symbols.Select(symbol => new Node(frequencies[symbol], symbol, null, null)).ToList();
        var list = leaves;
        for (var level = 1; level < maxLength; level++)
        {
            var packages = new List<Node>(list.Count / 2);
            for (var i = 0; i + 1 < list.Count; i += 2)
            {
                packages.Add(new Node(list[i].Weight + list[i + 1].Weight, -1, list[i], list[i + 1]));
            }

            // Merge the leaves and the packages by weight (a leaf first on a tie)
            var merged = new List<Node>(leaves.Count + packages.Count);
            var a = 0;
            var b = 0;
            while (a < leaves.Count || b < packages.Count)
            {
                if (b >= packages.Count || (a < leaves.Count && leaves[a].Weight <= packages[b].Weight))
                {
                    merged.Add(leaves[a++]);
                }
                else
                {
                    merged.Add(packages[b++]);
                }
            }

            list = merged;
        }

        var stack = new Stack<Node>(list.Take((2 * symbols.Count) - 2));
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (node.Symbol >= 0)
            {
                lengths[node.Symbol]++;
            }
            else
            {
                stack.Push(node.Left!);
                stack.Push(node.Right!);
            }
        }

        return lengths;
    }

    // The canonical codes (RFC 1951 3.2.2), bit-reversed: Deflate writes the Huffman codes from their most significant bit
    private static int[] GetCanonicalCodes(int[] lengths)
    {
        var counts = new int[16];
        foreach (var length in lengths)
        {
            counts[length]++;
        }

        counts[0] = 0;
        var nextCode = new int[16];
        var code = 0;
        for (var bits = 1; bits < 16; bits++)
        {
            code = (code + counts[bits - 1]) << 1;
            nextCode[bits] = code;
        }

        var codes = new int[lengths.Length];
        for (var i = 0; i < lengths.Length; i++)
        {
            if (lengths[i] != 0)
            {
                var value = nextCode[lengths[i]]++;
                var reversed = 0;
                for (var bit = 0; bit < lengths[i]; bit++)
                {
                    reversed = (reversed << 1) | ((value >> bit) & 1);
                }

                codes[i] = reversed;
            }
        }

        return codes;
    }

    // A literal (Distance = 0, Value = the byte) or a match (Value = the length)
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Token(ushort Value, ushort Distance);

    private sealed record Node(long Weight, int Symbol, Node? Left, Node? Right);

    private sealed class BitWriter
    {
        private readonly List<byte> _bytes = [];
        private ulong _bits;
        private int _count;

        public void WriteBits(int value, int count)
        {
            _bits |= (ulong)(uint)value << _count;
            _count += count;
            while (_count >= 8)
            {
                _bytes.Add((byte)_bits);
                _bits >>= 8;
                _count -= 8;
            }
        }

        public void WriteCode(int code, int length) => WriteBits(code, length);

        public void AlignToByte()
        {
            if (_count > 0)
            {
                WriteBits(0, 8 - _count);
            }
        }

        public void WriteBytes(ReadOnlySpan<byte> bytes)
        {
            foreach (var value in bytes)
            {
                WriteBits(value, 8);
            }
        }

        public byte[] ToArray()
        {
            AlignToByte();
            return [.. _bytes];
        }
    }
}
