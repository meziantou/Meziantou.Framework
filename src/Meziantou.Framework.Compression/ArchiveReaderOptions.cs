using System.Text;

namespace Meziantou.Framework.Compression;

/// <summary>Options to read an archive.</summary>
public sealed class ArchiveReaderOptions
{
    /// <summary>Gets or sets the password of an encrypted archive.</summary>
    public string? Password { get; set; }

    /// <summary>
    /// Gets or sets the encoding of the entry names and comments that the archive does not store as Unicode (the names of
    /// zip that are not marked as UTF-8, the OEM names of RAR 2.9). <see langword="null"/> decodes them with the code page
    /// 437 in zip, as the zip tools write them, and in RAR as UTF-8 when they are valid UTF-8, or Latin-1 otherwise.
    /// </summary>
    public Encoding? EntryNameEncoding { get; set; }

    /// <summary>
    /// Gets or sets a function that returns the volume of a multi-volume archive whose 0-based index it receives (the first
    /// volume, index 0, is the stream the archive is opened from), or <see langword="null"/> when there is no such volume.
    /// The archive disposes the streams it returns. The methods that open an archive from a path find the volumes next to
    /// the first one when this property is <see langword="null"/>.
    /// </summary>
    public Func<int, Stream?>? VolumeResolver { get; set; }

    /// <summary>
    /// Gets or sets the number of bytes the decoders may allocate for a dictionary or a model (LZMA dictionaries, PPMd
    /// models, RAR and Zstandard windows) and for the maps of the sparse files of a tar archive. Data that need more are
    /// rejected with an <see cref="InvalidDataException"/>. In a 7z archive, the limit applies to all the decoders of a
    /// folder (a solid block) together, and to the objects created for the entries. In a ZPAQ archive, it applies to the
    /// decoder and the content of the blocks that are kept in memory, and to the list of the entries. The default is 2 GiB.
    /// </summary>
    public long MaxMemoryUsage { get; set; } = 2L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets or sets the maximum number of entries of an archive. Opening an archive that has more entries, or moving past
    /// this number of entries with an <see cref="ArchiveReader"/>, throws an <see cref="InvalidDataException"/>. There is no
    /// limit by default.
    /// </summary>
    public int MaxEntryCount { get; set; } = int.MaxValue;

    /// <summary>
    /// Gets or sets the maximum size, in bytes, of a temporary file created to read an archive: a compressed tar archive
    /// opened for random access is decompressed to a temporary file. An archive that needs more is rejected with an
    /// <see cref="InvalidDataException"/>. There is no limit by default.
    /// </summary>
    public long MaxTemporaryFileSize { get; set; } = long.MaxValue;

    /// <summary>
    /// Gets or sets the total number of iterations that the key derivations of an encrypted 7z or RAR archive may use. Each
    /// salt of the archive needs its own derivation, and the archive chooses the number of iterations; a derivation of
    /// RAR 2.9-4.x counts for 2<sup>15</sup> iterations. An archive that needs more is rejected with an
    /// <see cref="InvalidDataException"/>. The default is 2<sup>30</sup>.
    /// </summary>
    public long MaxKeyDerivationIterations { get; set; } = 1L << 30;

    /// <summary>
    /// Gets or sets the encoding of the password of the zip entries encrypted with ZipCrypto, whose tools used the code page
    /// of the system. <see langword="null"/> encodes it in UTF-8.
    /// </summary>
    public Encoding? ZipCryptoPasswordEncoding { get; set; }

    internal ArchiveReaderOptions Clone() => (ArchiveReaderOptions)MemberwiseClone();
}
