using System.Buffers.Binary;
using System.IO.Compression;
using System.Numerics;
using System.Runtime.Versioning;
using Meziantou.Framework.Compression.Internals.BZip2;
using Meziantou.Framework.Compression.Internals.Crypto;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.Filters;
using Meziantou.Framework.Compression.Internals.Lzma;
using Meziantou.Framework.Compression.Internals.Ppmd;
using Meziantou.Framework.Compression.Internals.Zstandard;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>Creates the decoder of each coder ID of 7z, and the encoders of the methods the writer supports.</summary>
internal static class SevenZipCoders
{
    /// <summary>The largest window of Zstandard that both 32-bit and 64-bit processes support.</summary>
    private const int MaxZstandardWindowSize = 1 << 30;

    /// <summary>Creates the decoder of a coder. The decoder owns its inputs.</summary>
    /// <param name="coder">The coder.</param>
    /// <param name="inputs">The streams that the decoder reads.</param>
    /// <param name="unpackSize">The size of the output.</param>
    /// <param name="context">The password and the limits.</param>
    /// <param name="growthMemory">The memory that a dictionary that grows can use in addition to its size.</param>
    /// <param name="memoryPool">The pool that keeps the memory of the PPMd model of the previous folder, or <see langword="null"/>.</param>
    public static Stream CreateDecoder(SevenZipCoder coder, Stream[] inputs, long unpackSize, SevenZipDecoderContext context, long growthMemory, PpmdMemoryPool? memoryPool)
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
            SevenZipMethodId.Lzma => CreateLzmaDecoder(input, properties, unpackSize, growthMemory),
            SevenZipMethodId.Lzma2 => CreateLzma2Decoder(input, properties, unpackSize, growthMemory),
            SevenZipMethodId.Ppmd => CreatePpmdDecoder(input, properties, unpackSize, context, memoryPool),
            SevenZipMethodId.Zstandard => ZstandardDecoderFactory.Create(input, growthMemory, leaveOpen: false),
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
    public static SevenZipMemoryUsage GetMemoryUsage(SevenZipCoder coder, long unpackSize)
    {
        var properties = coder.Properties;
        switch (coder.MethodId)
        {
            case SevenZipMethodId.Lzma when properties.Length >= 5 && LzmaDecoder.TryDecodeProperties(properties[0], out var lc, out var lp, out _):
                return GetLzmaMemoryUsage(BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), lc, lp);
            case SevenZipMethodId.Lzma2 when properties.Length >= 1 && properties[0] <= 40:
                return GetLzmaMemoryUsage(LzmaConstants.GetLzma2DictionarySize(properties[0]), lc: 4, lp: 0);
            case SevenZipMethodId.Ppmd when properties.Length >= 5:
                var modelSize = unpackSize is 0 ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1));
                return new(modelSize, modelSize, Buffers: 0, GrowingDictionaryCount: 0);
            case SevenZipMethodId.Zstandard:
                // The blocks, compressed and decompressed. The properties (the version of the encoder and the level) do not give the window
                return new(0, 0, 4 * 128 * 1024, GrowingDictionaryCount: 1, HasUnknownDictionary: true);
            case SevenZipMethodId.BZip2:
                return new(0, 0, 4 * 900_000, 0);
            case SevenZipMethodId.Deflate64 or SevenZipMethodId.Aes:
                return new(0, 0, 2 * 64 * 1024, 0);
            default:
                return default;
        }

        SevenZipMemoryUsage GetLzmaMemoryUsage(uint dictionarySize, int lc, int lp)
        {
            var windowSize = LzmaDecoder.GetWindowSize(dictionarySize, unpackSize);
            return new(windowSize, LzmaDecoder.GetPeakMemoryUsage(windowSize), LzmaDecoder.GetProbabilitiesMemoryUsage(lc, lp), GrowingDictionaryCount: 1);
        }
    }

    private static LzmaDecoderStream CreateLzmaDecoder(Stream input, byte[] properties, long unpackSize, long growthMemory)
    {
        if (properties.Length < 5)
            throw new InvalidDataException("The LZMA properties of the 7z archive are truncated.");

        var windowSize = LzmaDecoder.GetWindowSize(BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), unpackSize);
        return new LzmaDecoderStream(input, properties, unpackSize, leaveOpen: false, windowSize + growthMemory);
    }

    private static Lzma2DecoderStream CreateLzma2Decoder(Stream input, byte[] properties, long unpackSize, long growthMemory)
    {
        if (properties.Length < 1)
            throw new InvalidDataException("The LZMA2 properties of the 7z archive are missing.");

        var property = properties[0];
        if (property > 40)
            throw new InvalidDataException("The LZMA2 dictionary size of the 7z archive is invalid.");

        var windowSize = LzmaDecoder.GetWindowSize(LzmaConstants.GetLzma2DictionarySize(property), unpackSize);
        return new Lzma2DecoderStream(input, property, leaveOpen: false, unpackSize, windowSize + growthMemory);
    }

    private static Ppmd7DecoderStream CreatePpmdDecoder(Stream input, byte[] properties, long unpackSize, SevenZipDecoderContext context, PpmdMemoryPool? memoryPool)
    {
        if (properties.Length < 5)
            throw new InvalidDataException("The PPMd properties of the 7z archive are truncated.");

        return new Ppmd7DecoderStream(input, properties[0], BinaryPrimitives.ReadUInt32LittleEndian(properties.AsSpan(1)), unpackSize, context.MaxMemoryUsage, leaveOpen: false, memoryPool);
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

    /// <summary>Gets the coder of the addresses of the calls and of the jumps of BCJ2: LZMA for values of 4 bytes, as 7-Zip.</summary>
    /// <param name="level">The compression level.</param>
    /// <param name="contentLength">The maximum length of the content of the folder when it is known: the streams are shorter.</param>
    public static SevenZipEncoderSpec CreateBcj2AddressEncoderSpec(int level, long? contentLength)
    {
        var settings = LzmaEncoderSettings.FromSevenZipLevel(level);
        settings.DictionarySize = (int)Math.Clamp(contentLength ?? long.MaxValue, LzmaConstants.MinDictionarySize, Math.Min(settings.DictionarySize, 1 << 20));
        settings.NiceLength = 128;
        settings.LiteralContextBits = 0;
        settings.LiteralPositionBits = 2;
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
    /// <param name="ppmdMemoryPool">The memory of the PPMd models of the previous folders: allocating it costs much more than initializing it again.</param>
    public static SevenZipEncoderSpec CreateMethodEncoderSpec(SevenZipCompressionMethod method, SevenZipCompressionOptions options, long? contentLength, PpmdMemoryPool ppmdMemoryPool)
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
                            var parallelEncoder = new Lzma2ParallelEncoderStream(output, settings, blockSize, options.MaxDegreeOfParallelism, leaveOpen: false, maxInputLength: contentLength);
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
                    return new SevenZipEncoderSpec(SevenZipMethodId.BZip2, output => (new BZip2EncoderStream(output, blockSize, leaveOpen: false, passes: passes, maxDegreeOfParallelism: options.MaxDegreeOfParallelism), () => []));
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
                        memorySize = Ppmd7EncoderStream.ReduceMemorySize(memorySize, length);
                    }

                    var properties = new byte[5];
                    properties[0] = (byte)order;
                    BinaryPrimitives.WriteUInt32LittleEndian(properties.AsSpan(1), memorySize);
                    return new SevenZipEncoderSpec(SevenZipMethodId.Ppmd, output => (new Ppmd7EncoderStream(output, order, memorySize, leaveOpen: false, ppmdMemoryPool), () => properties));
                }

#if NET11_0_OR_GREATER
            case SevenZipCompressionMethod.Zstandard:
                // ValidateMethodOptions already rejects it: the check is for the platform compatibility analyzer
                if (OperatingSystem.IsBrowser())
                    throw new PlatformNotSupportedException("The Zstandard compression is not supported on the browser.");

                return CreateZstandardSpec(level, dictionarySize, contentLength);
#endif

            default:
                throw new ArgumentOutOfRangeException(nameof(method));
        }
    }

#if NET11_0_OR_GREATER
    [UnsupportedOSPlatform("browser")]
    private static SevenZipEncoderSpec CreateZstandardSpec(int level, int? dictionarySize, long? contentLength)
    {
        var (quality, windowLog) = GetZstandardParameters(level, dictionarySize, contentLength);
        var options = new ZstandardCompressionOptions { Quality = quality, WindowLog2 = windowLog };

        // The properties of the forks of 7-Zip: the version of zstd (1.5), the level, and 2 reserved bytes
        byte[] properties = [1, 5, (byte)quality, 0, 0];
        return new SevenZipEncoderSpec(SevenZipMethodId.Zstandard, output => (new ZstandardStream(output, options, leaveOpen: false), () => properties));
    }

    /// <summary>Gets the level of zstd (from 1 to 19: the next ones need much more memory) and the base-2 logarithm of its window.</summary>
    /// <param name="level">The compression level of the archive, from 1 to 9.</param>
    /// <param name="dictionarySize">The size of the window, or <see langword="null"/> to use the one of the level.</param>
    /// <param name="contentLength">The maximum length of the content when it is known: a larger window is useless, and the decoder would allocate it.</param>
    internal static (int Quality, int WindowLog) GetZstandardParameters(int level, int? dictionarySize, long? contentLength)
    {
        // The windows are the ones that zstd uses by default for these levels
        const int MinWindowLog = 10;
        var (quality, windowLog) = level switch
        {
            <= 1 => (1, 19),
            2 => (2, 20),
            3 => (3, 21),
            4 => (5, 21),
            5 => (7, 21),
            6 => (9, 22),
            7 => (12, 22),
            8 => (16, 22),
            _ => (19, 23),
        };

        if (dictionarySize is { } size)
        {
            windowLog = GetCeilingLog2(size);
        }

        if (contentLength is { } length)
        {
            windowLog = Math.Min(windowLog, GetCeilingLog2(length));
        }

        return (quality, Math.Max(windowLog, MinWindowLog));

        static int GetCeilingLog2(long value) => value <= 1 ? 0 : BitOperations.Log2((ulong)(value - 1)) + 1;
    }
#endif

    /// <summary>Checks that the method can be written, and that its encoder can use the options.</summary>
    /// <exception cref="ArgumentException">The encoder of the method cannot use the options.</exception>
    /// <exception cref="NotSupportedException">The version of .NET, or the platform, has no encoder for the method.</exception>
    public static void ValidateMethodOptions(SevenZipCompressionMethod method, SevenZipCompressionOptions options)
    {
        if (method is SevenZipCompressionMethod.Zstandard)
        {
#if NET11_0_OR_GREATER
            if (OperatingSystem.IsBrowser())
                throw new PlatformNotSupportedException("The Zstandard compression is not supported on the browser.");
#else
            throw new NotSupportedException("Writing a 7z archive compressed with Zstandard needs .NET 11 or later, whose System.IO.Compression has a Zstandard encoder.");
#endif
        }

        if (options.DictionarySize is not { } size)
            return;

        var maxSize = method switch
        {
            SevenZipCompressionMethod.Lzma or SevenZipCompressionMethod.Lzma2 => LzmaEncoderSettings.MaxDictionarySize,

            // The model, its alignment and a spare unit are one array
            SevenZipCompressionMethod.Ppmd => Array.MaxLength - 4 - PpmdMemory.UnitSize,
            SevenZipCompressionMethod.Zstandard => MaxZstandardWindowSize,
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
        or SevenZipMethodId.Swap2 or SevenZipMethodId.Swap4 or SevenZipMethodId.Zstandard || GetBranchFilterKind(id) is not null;

    private static NotSupportedException Unsupported(ulong id) => new($"The 7z archive uses the method {SevenZipMethodId.Format(id)} ({SevenZipMethodId.GetName(id)}), which is not supported.");
}
