using System.IO.Compression;

namespace Meziantou.Framework.Compression;

/// <summary>
/// Options to write a zip archive (<see cref="ZipArchive"/> in <see cref="ZipArchiveMode.Create"/> and
/// <see cref="ZipArchiveMode.Update"/> modes): the defaults of the new entries, which <see cref="ZipEntryOptions"/>
/// overrides, and the zip64 policy.
/// </summary>
public sealed class ZipCompressionOptions
{
    /// <summary>
    /// Gets or sets the compression method of the entries. The default is <see cref="ZipCompressionMethod.Deflate"/>. The
    /// methods that can be written are <see cref="ZipCompressionMethod.Stored"/>, <see cref="ZipCompressionMethod.Deflate"/>,
    /// <see cref="ZipCompressionMethod.BZip2"/>, <see cref="ZipCompressionMethod.Lzma"/>, <see cref="ZipCompressionMethod.Ppmd"/>,
    /// <see cref="ZipCompressionMethod.Xz"/> and <see cref="ZipCompressionMethod.Zstandard"/> (on .NET 11 only, whose
    /// System.IO.Compression has a Zstandard encoder); the other methods throw a <see cref="NotSupportedException"/> when an
    /// entry is created. An empty file is always stored.
    /// </summary>
    public ZipCompressionMethod CompressionMethod { get; set; } = ZipCompressionMethod.Deflate;

    /// <summary>
    /// Gets or sets the compression level of the entries. The default is <see cref="System.IO.Compression.CompressionLevel.Optimal"/>.
    /// For Deflate, <see cref="System.IO.Compression.CompressionLevel.SmallestSize"/> uses an encoder that searches for the
    /// smallest data: most files are 3% to 13% smaller than with <see cref="System.IO.Compression.CompressionLevel.Optimal"/>, and
    /// take about 5 to 30 times as long to compress. They take the same time to decompress.
    /// For LZMA and XZ, the levels are the presets 0 (<see cref="System.IO.Compression.CompressionLevel.NoCompression"/>), 1
    /// (<see cref="System.IO.Compression.CompressionLevel.Fastest"/>), 6 (<see cref="System.IO.Compression.CompressionLevel.Optimal"/>)
    /// and 9 (<see cref="System.IO.Compression.CompressionLevel.SmallestSize"/>); for PPMd, the levels 1, 1, 5 and 9 of 7-Zip; for
    /// BZip2, blocks of 100 kB for the fastest levels and of 900 kB otherwise. The level does not change the method: use
    /// <see cref="ZipCompressionMethod.Stored"/> to store the content.
    /// </summary>
    public CompressionLevel CompressionLevel { get; set; } = CompressionLevel.Optimal;

    /// <summary>
    /// Gets or sets the password that encrypts the content of the entries (encoded as UTF-8), or <see langword="null"/> to
    /// not encrypt them. The names, the sizes and the times of the entries are not encrypted. An empty password is rejected
    /// with an <see cref="ArgumentException"/> when the archive is opened, unless <see cref="Encryption"/> is
    /// <see cref="ZipEncryption.None"/>.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the encryption of the entries that have a password. The default is <see cref="ZipEncryption.Aes256"/>.
    /// <see cref="ZipEncryption.None"/> writes the entries without encryption, even with a password.
    /// <see cref="ZipEncryption.ZipCrypto"/> is weak: use it only for the tools that do not read WinZip AES.
    /// </summary>
    public ZipEncryption Encryption { get; set; } = ZipEncryption.Aes256;

    /// <summary>Gets or sets when the zip64 extensions are written. The default is <see cref="Zip64Mode.Auto"/>.</summary>
    public Zip64Mode Zip64 { get; set; }

    /// <summary>
    /// Gets or sets the maximum number of threads that compress the content of an entry with
    /// <see cref="ZipCompressionMethod.BZip2"/>. The default is 1. The other methods use 1 thread.
    /// </summary>
    /// <value>1 to compress on the calling thread, a larger value to compress the blocks on several threads, or -1 to use <see cref="Environment.ProcessorCount"/>.</value>
    /// <remarks>The compressed data is the same for all the values. See <see cref="BZip2CompressionOptions.MaxDegreeOfParallelism"/> for the memory it uses.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The value is 0 or less than -1.</exception>
    public int MaxDegreeOfParallelism
    {
        get;
        set
        {
            if (value is 0 or < -1)
                throw new ArgumentOutOfRangeException(nameof(value), value, "The maximum degree of parallelism must be -1 or a positive number.");

            field = value;
        }
    } = 1;

    /// <exception cref="ArgumentException">The password is empty: the entries would not be encrypted.</exception>
    internal static void Validate(ZipCompressionOptions? compressionOptions)
    {
        if (compressionOptions is { Password: "", Encryption: not ZipEncryption.None })
            throw new ArgumentException("The password of the zip archive is empty: set it to null, or set the encryption to None, to write entries that are not encrypted.", nameof(compressionOptions));
    }

    internal ZipCompressionOptions Clone() => (ZipCompressionOptions)MemberwiseClone();
}
