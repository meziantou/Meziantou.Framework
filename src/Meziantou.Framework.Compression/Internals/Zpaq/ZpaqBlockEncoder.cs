using System.Numerics;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Creates a block with one segment. The methods are the ones that zpaq uses for the same levels and the same content.</summary>
internal static class ZpaqBlockEncoder
{
    /// <summary>The number of bytes of a block that the trailer of zpaq can use: a block has at most 2^n bytes minus this value.</summary>
    public const int ReservedLength = 4096;

    private const int MinBlockBits = 20;
    private const int MaxStoredLength = 64 * 1024;

    // The header of a block whose data are not modeled, and that has no transform
    private static ReadOnlySpan<byte> StoredHeader => [0, 0, 0, 0, 0, 0, 0];

    /// <summary>Creates a block.</summary>
    /// <param name="name">The name of the segment.</param>
    /// <param name="data">The content of the segment. The x86 filter can change it.</param>
    /// <param name="length">The length of the content.</param>
    /// <param name="level">The compression level, from 0 to 5.</param>
    /// <param name="kind">What the content is.</param>
    /// <param name="writeHash">Whether the segment has the hash of its content.</param>
    public static byte[] Encode(string name, byte[] data, int length, int level, ZpaqContentKind kind, bool writeHash)
    {
        Span<byte> hash = stackalloc byte[ZpaqHash.Length];
        if (writeHash)
        {
            ZpaqHash.Compute(data.AsSpan(0, length), hash);
        }

        var (header, program, content) = Prepare(data, length, level, kind);
        var output = new ZpaqOutputBuffer((content.Length / (header[4] is 0 ? 1 : 2)) + 1024);
        output.Write(ZpaqBlockReader.LocatorTag);
        output.Write(ZpaqBlockReader.BlockSignature);

        // A reader of the level 1 of the format does not support the blocks without a model
        output.Write((byte)(header[4] is 0 ? 2 : 1));
        output.Write(1);
        output.Write((byte)header.Length);
        output.Write((byte)(header.Length >> 8));
        output.Write(header);

        output.Write(1);
        output.Write(Encoding.ASCII.GetBytes(name));
        output.Write(0);
        output.Write(Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{length} jDC\u0001")));
        output.Write(0);
        output.Write(0);

        // The type of the transform, then its program
        byte[] prefix = program is null ? [0] : [1, (byte)program.Length, (byte)(program.Length >> 8), .. program];
        if (header[4] is 0)
        {
            WriteStored(output, prefix, content.Span);
        }
        else
        {
            var encoder = new ZpaqArithmeticEncoder(new ZpaqPredictor(ZpaqBlockHeader.Parse(header, level: 1)), output);
            encoder.Encode(prefix);
            encoder.Encode(content.Span);
            encoder.Complete();
        }

        output.WriteUInt32LittleEndian(0);
        if (writeHash)
        {
            output.Write(253);
            output.Write(hash);
        }
        else
        {
            output.Write(254);
        }

        output.Write(255);
        return output.ToArray();
    }

    private static void WriteStored(ZpaqOutputBuffer output, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> content)
    {
        while (prefix.Length + content.Length > 0)
        {
            var length = Math.Min(content.Length, MaxStoredLength - prefix.Length);
            output.WriteUInt32BigEndian((uint)(prefix.Length + length));
            output.Write(prefix);
            output.Write(content[..length]);
            content = content[length..];
            prefix = [];
        }
    }

    private static (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) Prepare(byte[] data, int length, int level, ZpaqContentKind kind)
    {
        // The base-2 logarithm of the size of the block, in MiB
        var blockBits = Math.Max(0, 32 - BitOperations.LeadingZeroCount((uint)length + ReservedLength - 1) - MinBlockBits);
        var hashBits = 19 + blockBits + (blockBits <= 6 ? 1 : 0);
        var redundancy = kind.Redundancy;
        var x86 = kind.IsX86;
        return level switch
        {
            0 => Store(),
            1 => redundancy switch
            {
                < 10 => Store(),
                < 20 => EncodeLz77(minLength: 4, rowBits: 1, tableBits: 15),
                < 32 => EncodeLz77(minLength: 4, rowBits: 2, tableBits: 16),
                < 64 => EncodeLz77(minLength: 4, rowBits: 2, hashBits),
                < 240 => EncodeLz77(minLength: 5, rowBits: 3, hashBits),
                _ => EncodeLz77(minLength: 6, rowBits: 3, hashBits),
            },
            2 => redundancy switch
            {
                < 8 => Store(),
                < 16 => EncodeLz77(minLength: 4, rowBits: 3, hashBits),
                _ => EncodeLz77(minLength: 4, rowBits: null, hashBits),
            },
            3 => redundancy switch
            {
                < 5 => Store(),
                < 12 => EncodeLz77(minLength: 4, rowBits: 3, hashBits),
                >= 160 => EncodeBwt(),
                _ when kind.IsText => EncodeBwt(),
                _ => EncodeByteLz77(minLength: 12, hasChain: true),
            },
            4 => redundancy switch
            {
                < 3 => Store(),
                < 6 => EncodeLz77(minLength: 4, rowBits: 3, hashBits),
                < 12 => EncodeByteLz77(minLength: 5, hasChain: false),
                < 225 => EncodeContextModel(),
                _ => EncodeBwt(),
            },
            _ => EncodeLargeContextModel(),
        };

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) Store()
        {
            return (StoredHeader.ToArray(), null, data.AsMemory(0, length));
        }

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) EncodeLz77(int minLength, int? rowBits, int tableBits)
        {
            Filter();
            ZpaqLz77MatchFinder finder = rowBits is { } bits
                ? new ZpaqHashMatchFinder(data, length, minLength, bits, tableBits)
                : new ZpaqSuffixMatchFinder(data, length, minLength);
            var lowBits = Math.Max(0, blockBits - 4);
            var content = ZpaqLz77Encoder.Encode(data.AsSpan(0, length), finder, minLength, lowBits);
            return ([0, 0, 0, (byte)(blockBits + MinBlockBits), 0, 0, 0], ZpaqTransformPrograms.GetLz77(lowBits, x86), content);
        }

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) EncodeByteLz77(byte minLength, bool hasChain)
        {
            Filter();
            var content = ZpaqLz77Encoder.EncodeBytes(data.AsSpan(0, length), new ZpaqSuffixMatchFinder(data, length, minLength), minLength);
            var program = ZpaqTransformPrograms.GetByteLz77(minLength, x86);
            var model = new ZpaqModelBuilder(blockBits);
            model.ParseLz77Codes(program.Length);
            model.AddContext(masks: ZpaqModelBuilder.Lz77State);
            if (hasChain)
            {
                model.AddChain(2);
            }

            return (model.Build(0, blockBits + MinBlockBits), program, content);
        }

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) EncodeBwt()
        {
            Filter();
            var content = ZpaqBwtEncoder.Encode(data.AsSpan(0, length));
            var model = new ZpaqModelBuilder(blockBits);
            model.AddContext();
            model.AddChain(1);
            return (model.Build(blockBits + MinBlockBits, blockBits + MinBlockBits), ZpaqTransformPrograms.GetBwt(large: blockBits > 4, x86), content);
        }

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) EncodeContextModel()
        {
            Filter();
            var model = new ZpaqModelBuilder(blockBits);
            model.AddContext();
            model.AddChain(1, 1, 1, 1, 2);
            model.AddMatch();
            if (kind.IsText)
            {
                model.AddWords(1);
            }

            model.AddMixer(8);
            return (model.Build(0, 0), x86 ? ZpaqTransformPrograms.GetX86() : null, data.AsMemory(0, length));
        }

        (byte[] Header, byte[]? Program, ReadOnlyMemory<byte> Content) EncodeLargeContextModel()
        {
            var periods = FindPeriods(data.AsSpan(0, length));
            Filter();
            var model = new ZpaqModelBuilder(blockBits);
            if (kind.IsText)
            {
                model.AddWords(2);
                model.AddContext(distanceByte: 10, masks: 255);
                model.AddChain(1);
            }
            else
            {
                model.AddWords(1);
                model.AddChain(1);
            }

            model.AddContext(limit: 255);
            model.AddContext();
            model.AddChain(1, 1, 1, 1, 1, 1, 2);
            model.AddMatch();
            foreach (var period in periods)
            {
                // The byte above, in a table whose rows have the length of the period, then the column
                model.AddContext(skip: period - 1, masks: 255);
                model.AddChain(1);
                if (period <= 255)
                {
                    model.AddContext(period: period);
                    model.AddChain(1);
                }
            }

            model.AddContext(period: 2, masks: [0, 255]);
            model.AddChain(1);
            model.AddContext(period: 3, masks: [0, 0, 255]);
            model.AddChain(1);
            model.AddContext(period: 4, masks: [0, 0, 0, 255]);
            model.AddChain(1);
            model.AddMixer(8);
            model.AddMixer(16);
            model.AddPairMixer(8);
            model.AddEstimator(19);
            model.AddPairMixer(0);
            return (model.Build(0, 0), x86 ? ZpaqTransformPrograms.GetX86() : null, data.AsMemory(0, length));
        }

        void Filter()
        {
            if (x86)
            {
                ZpaqX86Filter.Encode(data.AsSpan(0, length));
            }
        }
    }

    /// <summary>Finds the lengths of the rows of the data that are tables: the most frequent distances between two occurrences of a byte.</summary>
    private static List<int> FindPeriods(ReadOnlySpan<byte> data)
    {
        const int MaxPeriod = 4096;
        Span<int> lastPositions = stackalloc int[256];
        lastPositions.Clear();
        var counts = new int[MaxPeriod];
        for (var i = 0; i < data.Length; i++)
        {
            ref var lastPosition = ref lastPositions[data[i]];
            var distance = i - lastPosition;
            if (distance > 0 && distance < MaxPeriod)
            {
                counts[distance]++;
            }

            lastPosition = i;
        }

        var result = new List<int>();
        var remaining = data.Length - counts[1] - counts[2] - counts[3];
        for (var i = 0; i < 2; i++)
        {
            var period = 0;
            var bestScore = 0d;
            var total = 0;
            for (var j = 5; j < MaxPeriod && total < remaining; j++)
            {
                var score = counts[j] / (256.0 + remaining - total);
                if (score > bestScore)
                {
                    bestScore = score;
                    period = j;
                }

                total += counts[j];
            }

            if (bestScore <= 0.1)
                break;

            result.Add(period);
            remaining -= counts[period];
            counts[period] = 0;
        }

        return result;
    }
}
