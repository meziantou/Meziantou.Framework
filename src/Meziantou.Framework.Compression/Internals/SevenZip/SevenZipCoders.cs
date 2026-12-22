using System.Buffers.Binary;
using System.IO.Compression;
using Meziantou.Framework.Compression.Internals.BZip2;
using Meziantou.Framework.Compression.Internals.Crypto;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Creates the decoder of each coder ID of 7z, and the encoders of the methods the writer supports.</summary>
internal static class SevenZipCoders
{
    /// <summary>Creates the decoder of a coder. The decoder owns its inputs.</summary>
    public static Stream CreateDecoder(SevenZipCoder coder, Stream[] inputs, long unpackSize, SevenZipDecoderContext context, SevenZipPpmdModelCache? modelCache)
    {
        var id = coder.MethodId;
        var expectedInputs = id == SevenZipMethodId.Bcj2 ? 4 : 1;
        if (inputs.Length != expectedInputs)
        {
            if (IsKnown(id))
                throw new InvalidDataException($"The coder {SevenZipMethodId.GetName(id)} of the 7z archive has {inputs.Length} input streams instead of {expectedInputs}.");

            throw Unsupported(id);
        }

        var input = inputs[0];
        var properties = coder.Properties;
        return id switch
        {
            SevenZipMethodId.Copy => input,
            SevenZipMethodId.Deflate => new DeflateStream(input, CompressionMode.Decompress, leaveOpen: false),
            SevenZipMethodId.Deflate64 => new Deflate64DecoderStream(input, deflate64: true, leaveOpen: false),
            SevenZipMethodId.BZip2 => new BZip2Stream(input, CompressionMode.Decompress, leaveOpen: false),
            SevenZipMethodId.Lzma => CreateLzmaDecoder(input, properties, unpackSize, context),
            SevenZipMethodId.Lzma2 => CreateLzma2Decoder(input, properties, unpackSize, context),
            SevenZipMethodId.Ppmd => CreatePpmdDecoder(input, properties, unpackSize, context, modelCache),
            SevenZipMethodId.Delta => new DeltaDecoderStream(input, properties.Length > 0 ? properties[0] + 1 : 1, leaveOpen: false),
            SevenZipMethodId.Swap2 => new SwapDecoderStream(input, unitSize: 2, leaveOpen: false),
            SevenZipMethodId.Swap4 => new SwapDecoderStream(input, unitSize: 4, leaveOpen: false),
            SevenZipMethodId.Bcj2 => new Bcj2DecoderStream(inputs[0], inputs[1], inputs[2], inputs[3], unpackSize, leaveOpen: false),
            SevenZipMethodId.Aes => CreateAesDecoder(input, properties, context),
            _ when GetBranchFilterKind(id) is { } kind => new BranchFilterDecoderStream(input, kind, GetFilterStartOffset(properties), leaveOpen: false),
            _ => throw Unsupported(id),
        };
    }

    /// <summary>
    /// Gets the memory that the decoder of a coder allocates: its dictionary or its model, which the archive chooses, and its
    /// buffers. The invalid coders use nothing: creating their decoder fails.
    /// </summary>
    public static (long Dictionary, long Buffers) GetMemoryUsage(SevenZipCoder coder, long unpackSize)
    {
        var properties = coder.Properties;
        switch (coder.MethodId)
        {
            case SevenZipMethodId.Lzma when properties.Length >= 5 && LzmaDecoder.TryDecodeProperties(properties[0], out var lc, out var lp, out _):
                return (Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), unpackSize), 2L * (0x300 << (lc + lp)));
            case SevenZipMethodId.Lzma2 when properties.Length >= 1 && properties[0] <= 40:
                return (Math.Min(LzmaConstants.GetLzma2DictionarySize(properties[0]), unpackSize), 0);
            case SevenZipMethodId.Ppmd when properties.Length >= 5:
                return (unpackSize is 0 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), 0);
            case SevenZipMethodId.BZip2:
                return (0, 4 * 900_000);
            case SevenZipMethodId.Deflate64 or SevenZipMethodId.Aes:
                return (0, 2 * 64 * 1024);
            default:
                return (0, 0);
        }
    }

    /// <summary>
    /// Gets the number of bytes that a synchronous read of the decoder of a coder can take from its inputs, or
    /// <see langword="null"/> when the decoder reads its inputs asynchronously in an asynchronous read.
    /// </summary>
    public static SevenZipInputProfile? GetInputProfile(ulong id) => id switch
    {
        // A symbol is searched in at most 65 contexts (the maximum order is 64), and each one takes at most 4 bytes
        SevenZipMethodId.Ppmd => new(32 * 1024, InputPerOutputByte: 4 * 66),

        // A read decodes at most 64 KiB in advance: at most 48 bits for 3 bytes, and the headers of the blocks
        SevenZipMethodId.Deflate64 => new(256 * 1024, MaxOutput: 64 * 1024),

        // A read decodes at most the next block: 900,000 codes of 20 bits, and its header
        SevenZipMethodId.BZip2 => new((900_000 * 20 / 8) + (64 * 1024), MaxOutput: 4 * 1024),

        _ => null,
    };

    private static LzmaDecoderStream CreateLzmaDecoder(Stream input, byte[] properties, long unpackSize, SevenZipDecoderContext context)
    {
        if (properties.Length < 5)
            throw new InvalidDataException("The LZMA properties of the 7z archive are truncated.");

        return new LzmaDecoderStream(input, properties, unpackSize, leaveOpen: false, context.MaxMemoryUsage);
    }

    private static Lzma2DecoderStream CreateLzma2Decoder(Stream input, byte[] properties, long unpackSize, SevenZipDecoderContext context)
    {
        if (properties.Length < 1)
            throw new InvalidDataException("The LZMA2 properties of the 7z archive are missing.");

        var property = properties[0];
        if (property > 40)
            throw new InvalidDataException("The LZMA2 dictionary size of the 7z archive is invalid.");

        return new Lzma2DecoderStream(input, property, leaveOpen: false, unpackSize, context.MaxMemoryUsage);
    }

    private static Ppmd7DecoderStream CreatePpmdDecoder(Stream input, byte[] properties, long unpackSize, SevenZipDecoderContext context, SevenZipPpmdModelCache? modelCache)
    {
        if (properties.Length < 5)
            throw new InvalidDataException("The PPMd properties of the 7z archive are truncated.");

        return new Ppmd7DecoderStream(input, properties[0], BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), unpackSize, context.MaxMemoryUsage, leaveOpen: false, modelCache);
    }

    private static AesCbcDecryptStream CreateAesDecoder(Stream input, byte[] properties, SevenZipDecoderContext context)
    {
        var (cyclesPower, salt, iv) = SevenZipAes.ParseProperties(properties);
        var key = context.GetKey(cyclesPower, salt);
        return new AesCbcDecryptStream(input, key, iv, leaveOpen: false);
    }

    /// <summary>Gets the coder of the compressed headers: LZMA with a dictionary that fits the headers, as 7-Zip.</summary>
    public static SevenZipEncoderSpec CreateHeaderEncoderSpec(long headerLength)
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(5);
        var dictionarySize = 1 << 12;
        while (dictionarySize < headerLength && dictionarySize < settings.DictionarySize)
        {
            dictionarySize <<= 1;
        }

        settings.DictionarySize = dictionarySize;
        return CreateLzmaSpec(settings);
    }

    /// <param name="filter">The filter.</param>
    /// <param name="deltaDistance">The distance of <see cref="SevenZipFilter.Delta"/>, from 1 to 256.</param>
    public static SevenZipEncoderSpec CreateFilterEncoderSpec(SevenZipFilter filter, int deltaDistance)
    {
        if (filter is SevenZipFilter.Delta)
            return new SevenZipEncoderSpec(SevenZipMethodId.Delta, output => (new DeltaEncoderStream(output, deltaDistance, leaveOpen: false), () => [(byte)(deltaDistance - 1)]));

        var (id, kind) = filter switch
        {
            SevenZipFilter.X86 => (SevenZipMethodId.X86, BranchFilterKind.X86),
            SevenZipFilter.PowerPC => (SevenZipMethodId.PowerPC, BranchFilterKind.PowerPC),
            SevenZipFilter.IA64 => (SevenZipMethodId.IA64, BranchFilterKind.IA64),
            SevenZipFilter.Arm => (SevenZipMethodId.Arm, BranchFilterKind.Arm),
            SevenZipFilter.ArmThumb => (SevenZipMethodId.ArmThumb, BranchFilterKind.ArmThumb),
            SevenZipFilter.Sparc => (SevenZipMethodId.Sparc, BranchFilterKind.Sparc),
            SevenZipFilter.Arm64 => (SevenZipMethodId.Arm64, BranchFilterKind.Arm64),
            SevenZipFilter.RiscV => (SevenZipMethodId.RiscV, BranchFilterKind.RiscV),
            _ => throw new ArgumentOutOfRangeException(nameof(filter)),
        };

        return new SevenZipEncoderSpec(id, output => (new BranchFilterEncoderStream(output, kind, startOffset: 0, leaveOpen: false), () => []));
    }

    /// <param name="method">The compression method.</param>
    /// <param name="options">The options of the archive.</param>
    /// <param name="contentLength">The maximum length of the content when it is known.</param>
    /// <param name="ppmdModels">The PPMd models of the writer, which writes one folder at a time, by memory size.</param>
    public static SevenZipEncoderSpec CreateMethodEncoderSpec(SevenZipCompressionMethod method, SevenZipCompressionOptions options, long? contentLength, Dictionary<uint, Ppmd7Model> ppmdModels)
    {
        var level = options.Level;
        var dictionarySize = options.DictionarySize;
        switch (method)
        {
            case SevenZipCompressionMethod.Lzma2:
                {
                    var settings = GetLzmaSettings(level, dictionarySize);
                    return new SevenZipEncoderSpec(SevenZipMethodId.Lzma2, output =>
                    {
                        if (options.MaxDegreeOfParallelism != 1)
                        {
                            var blockSize = options.ParallelBlockSize ?? Lzma2ParallelEncoderStream.GetDefaultBlockSize(settings.DictionarySize);
                            var parallelEncoder = new Lzma2ParallelEncoderStream(output, settings, blockSize, options.MaxDegreeOfParallelism, leaveOpen: false);
                            return (parallelEncoder, () => [parallelEncoder.DictionaryProperty]);
                        }

                        var encoder = new Lzma2EncoderStream(output, settings, leaveOpen: false);
                        return (encoder, () => [encoder.DictionaryProperty]);
                    });
                }

            case SevenZipCompressionMethod.Lzma:
                return CreateLzmaSpec(GetLzmaSettings(level, dictionarySize));

            case SevenZipCompressionMethod.BZip2:
                {
                    // As 7-Zip: blocks of 100,000 bytes at level 1, 500,000 at level 3, and 900,000 from level 5, with several passes from level 7
                    var blockSize = dictionarySize is { } size ? Math.Clamp(size / 100_000, 1, 9) : level switch { <= 2 => 1, <= 4 => 5, _ => 9 };
                    var passes = level switch { >= 9 => 7, >= 7 => 2, _ => 1 };
                    return new SevenZipEncoderSpec(SevenZipMethodId.BZip2, output => (new BZip2EncoderStream(output, blockSize, leaveOpen: false, passes: passes), () => []));
                }

            case SevenZipCompressionMethod.Ppmd:
                {
                    var (order, memorySize) = Ppmd7EncoderStream.GetDefaultParameters(level);
                    if (dictionarySize is { } size)
                    {
                        memorySize = (uint)size;
                    }

                    if (contentLength is { } length)
                    {
                        memorySize = ReducePpmdMemorySize(memorySize, length);
                    }

                    var properties = new byte[5];
                    properties[0] = (byte)order;
                    BinaryPrimitives.WriteUInt32LittleEndian(properties.AsSpan(1), memorySize);
                    return new SevenZipEncoderSpec(SevenZipMethodId.Ppmd, output =>
                    {
                        // Allocating the memory of a model costs much more than initializing it again
                        if (!ppmdModels.TryGetValue(memorySize, out var model))
                        {
                            model = new Ppmd7Model(memorySize);
                            ppmdModels.Add(memorySize, model);
                        }

                        return (new Ppmd7EncoderStream(output, order, model, leaveOpen: false), () => properties);
                    });
                }

            default:
                throw new ArgumentOutOfRangeException(nameof(method));
        }
    }

    /// <summary>Reduces the memory of a PPMd model to a power of 2 of at least 16 times the content and 64 KiB, as 7-Zip.</summary>
    internal static uint ReducePpmdMemorySize(uint memorySize, long contentLength)
    {
        for (var i = 16; i < 32; i++)
        {
            var size = 1u << i;
            if (size >= memorySize)
                break;

            if (contentLength <= size / 16)
                return size;
        }

        return memorySize;
    }

    /// <summary>Throws an <see cref="ArgumentException"/> when the encoder of a method cannot use the options.</summary>
    public static void ValidateMethodOptions(SevenZipCompressionMethod method, SevenZipCompressionOptions options)
    {
        if (options.DictionarySize is not { } size)
            return;

        var maxSize = method switch
        {
            SevenZipCompressionMethod.Lzma or SevenZipCompressionMethod.Lzma2 => LzmaEncoderSettings.MaxDictionarySize,

            // The model, its alignment and a spare unit are one array
            SevenZipCompressionMethod.Ppmd => Array.MaxLength - 4 - PpmdMemory.UnitSize,
            _ => int.MaxValue,
        };

        if (size > maxSize)
            throw new ArgumentException($"The dictionary size of {size} bytes is larger than the maximum of the method {method}, {maxSize} bytes.", nameof(options));
    }

    private static LzmaEncoderSettings GetLzmaSettings(int level, int? dictionarySize)
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        if (dictionarySize is { } size)
        {
            settings.DictionarySize = size;
        }

        return settings;
    }

    private static SevenZipEncoderSpec CreateLzmaSpec(LzmaEncoderSettings settings)
    {
        return new SevenZipEncoderSpec(SevenZipMethodId.Lzma, output =>
        {
            // Without an end marker, as 7-Zip: the decoder stops at the unpack size
            var encoder = new LzmaEncoderStream(output, settings, writeEndMarker: false, leaveOpen: false);
            return (encoder, () => encoder.Properties);
        });
    }

    private static BranchFilterKind? GetBranchFilterKind(ulong id) => id switch
    {
        SevenZipMethodId.X86 => BranchFilterKind.X86,
        SevenZipMethodId.PowerPC => BranchFilterKind.PowerPC,
        SevenZipMethodId.IA64 => BranchFilterKind.IA64,
        SevenZipMethodId.Arm => BranchFilterKind.Arm,
        SevenZipMethodId.ArmThumb => BranchFilterKind.ArmThumb,
        SevenZipMethodId.Sparc => BranchFilterKind.Sparc,
        SevenZipMethodId.Arm64 => BranchFilterKind.Arm64,
        SevenZipMethodId.RiscV => BranchFilterKind.RiscV,
        _ => null,
    };

    /// <summary>Gets the start offset of a branch filter: the optional 4-byte property.</summary>
    internal static uint GetFilterStartOffset(byte[] properties)
    {
        if (properties.Length is 0)
            return 0;

        if (properties.Length is not 4)
            throw new NotSupportedException("The properties of the branch filter of the 7z archive are not supported.");

        return BinaryPrimitives.ReadUInt32LittleEndian(properties);
    }

    private static bool IsKnown(ulong id) => id is SevenZipMethodId.Copy or SevenZipMethodId.Delta or SevenZipMethodId.Lzma or SevenZipMethodId.Lzma2 or SevenZipMethodId.Ppmd
        or SevenZipMethodId.BZip2 or SevenZipMethodId.Deflate or SevenZipMethodId.Deflate64 or SevenZipMethodId.Bcj2 or SevenZipMethodId.Aes
        or SevenZipMethodId.Swap2 or SevenZipMethodId.Swap4 || GetBranchFilterKind(id) is not null;

    private static NotSupportedException Unsupported(ulong id) => new($"The 7z archive uses the method {SevenZipMethodId.Format(id)} ({SevenZipMethodId.GetName(id)}), which is not supported.");
}
