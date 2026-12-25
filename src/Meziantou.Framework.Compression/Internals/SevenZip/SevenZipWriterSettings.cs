using System.IO.Compression;
using System.Security.Cryptography;
using Meziantou.Framework.Compression.Internals.Crypto;
using Meziantou.Framework.Compression.Internals.Deflate;
using Meziantou.Framework.Compression.Internals.Ppmd;

namespace Meziantou.Framework.Compression.Internals.SevenZip;

/// <summary>The coders the writer uses for the options of an archive, and the AES key (derived once: it is slow).</summary>
internal sealed class SevenZipWriterSettings
{
    private static readonly string[] ExecutableExtensions = [".exe", ".dll", ".sys", ".ocx", ".scr", ".cpl", ".com", ".efi", ".drv"];

    /// <summary>The maximum number of filters: the decoder of the LZMA SDK supports 4 coders in a folder.</summary>
    private const int MaxFilterCount = 3;

    private static readonly SevenZipFilter[] NoFilters = [];
    private static readonly SevenZipFilter[] ExecutableFilters = [SevenZipFilter.X86];
    private static readonly SevenZipFilter[] HighLevelExecutableFilters = [SevenZipFilter.Bcj2];

    private readonly PpmdMemoryPool _ppmdMemoryPool = new();

    /// <summary>The filters of all the entries, or <see langword="null"/> to choose them from the name of each entry.</summary>
    private readonly SevenZipFilter[]? _filters;
    private byte[]? _key;

    /// <exception cref="ArgumentException">The options are not valid together.</exception>
    public SevenZipWriterSettings(SevenZipCompressionOptions options)
    {
        Options = options.Clone();
        if (options.EncryptHeaders && string.IsNullOrEmpty(options.Password))
            throw new ArgumentException("The headers can be encrypted only with a password.", nameof(options));

        if (IsEncrypted && OperatingSystem.IsBrowser())
            throw new PlatformNotSupportedException("AES encryption is not supported on the browser.");

        if (!Enum.IsDefined(options.Method))
            throw new ArgumentException($"The compression method {options.Method} is not supported.", nameof(options));

        _filters = GetFilters(options);
        SevenZipCoders.ValidateMethodOptions(GetMethod(), options);
    }

    /// <summary>Gets a copy of the options.</summary>
    public SevenZipCompressionOptions Options { get; }

    private static SevenZipFilter[]? GetFilters(SevenZipCompressionOptions options)
    {
        if (options.Filters is { } filters)
        {
            if (filters.Count > MaxFilterCount)
                throw new ArgumentException($"A 7z archive can use at most {MaxFilterCount} filters.", nameof(options));

            foreach (var filter in filters)
            {
                if (!Enum.IsDefined(filter) || filter is SevenZipFilter.Auto or SevenZipFilter.None)
                    throw new ArgumentException($"The filter {filter} cannot be one of the {nameof(SevenZipCompressionOptions.Filters)}.", nameof(options));
            }

            // It has several outputs
            for (var i = 0; i < filters.Count - 1; i++)
            {
                if (filters[i] is SevenZipFilter.Bcj2)
                    throw new ArgumentException($"The filter {SevenZipFilter.Bcj2} must be the last one of the {nameof(SevenZipCompressionOptions.Filters)}.", nameof(options));
            }

            return [.. filters];
        }

        if (!Enum.IsDefined(options.Filter))
            throw new ArgumentException($"The filter {options.Filter} is not supported.", nameof(options));

        return options.Filter switch
        {
            SevenZipFilter.Auto => null,
            SevenZipFilter.None => NoFilters,
            _ => [options.Filter],
        };
    }

    /// <summary>
    /// Uses the password and the encryption of the headers of the archive to update, unless the options choose another password
    /// (an empty one removes the encryption).
    /// </summary>
    /// <returns><see langword="true"/> when the encrypted folders of the archive cannot be copied, because their password changes.</returns>
    public bool InheritEncryption(SevenZipDatabase database, string? archivePassword)
    {
        // Nothing says whether an archive without content is encrypted: the password shows that its new content must be
        var isEncrypted = database.HasEncryptedHeaders || database.Folders.Exists(folder => folder.IsEncrypted);
        if (string.IsNullOrEmpty(archivePassword) || (!isEncrypted && database.Folders.Count > 0))
            return false;

        Options.Password ??= archivePassword;
        if (IsEncrypted)
        {
            Options.EncryptHeaders |= database.HasEncryptedHeaders;
        }

        return isEncrypted && !string.Equals(Options.Password, archivePassword, StringComparison.Ordinal);
    }

    public bool IsEncrypted => !string.IsNullOrEmpty(Options.Password);

    /// <summary>
    /// Gets the filters of an entry, from its name for <see cref="SevenZipFilter.Auto"/>. The entries with the same filters get
    /// the same array.
    /// </summary>
    public SevenZipFilter[] ResolveFilters(string entryName)
    {
        if (_filters is not null)
            return _filters;

        if (GetMethod() is SevenZipCompressionMethod.Copy)
            return NoFilters;

        foreach (var extension in ExecutableExtensions)
        {
            if (entryName.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
                return Options.Level >= 8 ? HighLevelExecutableFilters : ExecutableFilters;
        }

        return NoFilters;
    }

    /// <summary>Gets the method: level 0 stores the data, as 7-Zip does.</summary>
    public SevenZipCompressionMethod GetMethod() => Options.Level is 0 ? SevenZipCompressionMethod.Copy : Options.Method;

    /// <summary>Creates the encoder of a folder of content: the filters, the compression, and the encryption.</summary>
    /// <param name="output">The archive.</param>
    /// <param name="filters">The filters, in the order they are applied to the content.</param>
    /// <param name="contentLength">The maximum length of the content of the folder when it is known.</param>
    public ISevenZipFolderEncoder CreateFolderEncoder(Stream output, SevenZipFilter[] filters, long? contentLength)
    {
        var method = GetMethod();
        var filterSpecs = new List<SevenZipEncoderSpec>();
        foreach (var filter in filters)
        {
            if (filter is not SevenZipFilter.Bcj2)
            {
                filterSpecs.Add(SevenZipCoders.CreateFilterEncoderSpec(filter, Options.DeltaDistance));
            }
        }

        // Each packed stream is encrypted with its own IV: GetAesSpec creates it with the encoder
        SevenZipEncoderSpec[] encryption = IsEncrypted ? [GetAesSpec()] : [];
        var methodSpec = GetMethodSpec(method, contentLength);
        if (filters is not [.., SevenZipFilter.Bcj2])
            return new SevenZipEncoderChain(output, [.. filterSpecs, methodSpec, .. encryption]);

        var addressSpec = method is SevenZipCompressionMethod.Copy ? SevenZipEncoderSpec.Copy : SevenZipCoders.CreateBcj2AddressEncoderSpec(Options.Level, contentLength);
        return new SevenZipBcj2FolderEncoder(output, filterSpecs, [methodSpec, .. encryption], [addressSpec, .. encryption], encryption);
    }

    /// <summary>Gets the coders of an encoded header: LZMA (as 7-Zip), or Copy, then the encryption.</summary>
    public List<SevenZipEncoderSpec> GetHeaderSpecs(long headerLength)
    {
        var specs = new List<SevenZipEncoderSpec>();
        if (Options.CompressHeaders)
        {
            specs.Add(SevenZipCoders.CreateHeaderEncoderSpec(headerLength));
        }
        else
        {
            // The AES output is padded: the Copy coder gives the length of the header
            specs.Add(SevenZipEncoderSpec.Copy);
        }

        if (Options.EncryptHeaders)
        {
            specs.Add(GetAesSpec());
        }

        return specs;
    }

    private SevenZipEncoderSpec GetMethodSpec(SevenZipCompressionMethod method, long? contentLength)
    {
        return method switch
        {
            SevenZipCompressionMethod.Copy => SevenZipEncoderSpec.Copy,
            SevenZipCompressionMethod.Deflate => GetDeflateSpec(Options.Level),
            SevenZipCompressionMethod.Deflate64 => new SevenZipEncoderSpec(SevenZipMethodId.Deflate64, output => (new DeflateEncoderStream(output, DeflateEncoderSettings.FromSevenZipLevel(Options.Level), leaveOpen: false, deflate64: true), () => [])),
            _ => SevenZipCoders.CreateMethodEncoderSpec(method, Options, contentLength, _ppmdMemoryPool),
        };
    }

    private static SevenZipEncoderSpec GetDeflateSpec(int level)
    {
        // DeflateStream gives about the size of the levels 1 to 4 of 7-Zip, and is faster, but none of its levels gives the size of the other ones
        return new SevenZipEncoderSpec(SevenZipMethodId.Deflate, output =>
        {
            Stream encoder = level <= 4
                ? new DeflateStream(output, CompressionLevel.Optimal, leaveOpen: false)
                : new DeflateEncoderStream(output, DeflateEncoderSettings.FromSevenZipLevel(level), leaveOpen: false);
            return (encoder, () => []);
        });
    }

    private SevenZipEncoderSpec GetAesSpec()
    {
        _key ??= SevenZipAes.DeriveKey(Options.Password!, SevenZipConstants.DefaultAesCyclesPower, []);
        var key = _key;
        return new SevenZipEncoderSpec(SevenZipMethodId.Aes, output =>
        {
            var iv = RandomNumberGenerator.GetBytes(SevenZipAes.BlockSize);
            var properties = SevenZipAes.CreateProperties(SevenZipConstants.DefaultAesCyclesPower, iv);
            return (new AesCbcEncryptStream(output, key, iv, leaveOpen: false), () => properties);
        });
    }
}
