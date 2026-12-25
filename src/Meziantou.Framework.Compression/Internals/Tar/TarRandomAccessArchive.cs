using System.Runtime.CompilerServices;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>A tar archive in a seekable stream: the headers are read when it is opened, and the content of each entry is a window of the stream.</summary>
internal sealed class TarRandomAccessArchive : Archive
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly List<ArchiveEntry> _entries = [];

    private TarRandomAccessArchive(Stream stream, bool leaveOpen, CompressionFormat compressionFormat)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        CompressionFormat = compressionFormat;
    }

    /// <summary>Opens an archive, and reads its headers.</summary>
    /// <param name="stream">The archive, decompressed.</param>
    /// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="stream"/> open when the archive is disposed.</param>
    /// <param name="compressionFormat">The compression of the archive.</param>
    /// <param name="options">The options to read the archive.</param>
    /// <param name="async">Whether to read the stream asynchronously. Otherwise, the task is completed.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    public static async ValueTask<TarRandomAccessArchive> CreateAsync(Stream stream, bool leaveOpen, CompressionFormat compressionFormat, ArchiveReaderOptions options, bool async, CancellationToken cancellationToken)
    {
        var archive = new TarRandomAccessArchive(stream, leaveOpen, compressionFormat);
        var entries = archive._entries;

        // The maps of all the sparse files stay in memory
        var remainingMemory = options.MaxMemoryUsage;
        var reader = new TarHeaderReader(stream, options.MaxMemoryUsage);
        while ((async ? await reader.ReadNextAsync(cancellationToken).ConfigureAwait(false) : reader.ReadNext()) is { } header)
        {
            if (header.StoredLength > stream.Length - header.DataOffset)
                throw new InvalidDataException("The tar archive is truncated.");

            if (entries.Count >= options.MaxEntryCount)
                throw ArchiveReader.CreateTooManyEntriesException(options.MaxEntryCount);

            remainingMemory -= (header.SparseMap?.Length ?? 0) * (long)Unsafe.SizeOf<TarSparseSegment>();
            if (remainingMemory < 0)
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The maps of the sparse files of the tar archive need more than the memory limit ({options.MaxMemoryUsage} bytes)."));

            entries.Add(new TarEntryAdapter(header, archive.OpenContent));
        }

        return archive;
    }

    public override ArchiveFormat Format => ArchiveFormat.Tar;

    public CompressionFormat CompressionFormat { get; }

    private protected override IReadOnlyList<ArchiveEntry> GetEntries() => _entries;

    private Stream OpenContent(TarEntryHeader header) => header.CreateContentStream(new BoundedReadStream(_stream, header.DataOffset, header.StoredLength));

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen)
        {
            _stream.Dispose();
        }

        base.Dispose(disposing);
    }
}
