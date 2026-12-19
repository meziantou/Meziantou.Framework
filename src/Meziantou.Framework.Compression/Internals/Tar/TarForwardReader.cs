using System.Formats.Tar;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Tar;

/// <summary>Reads a tar archive forward only, from a stream that may be compressed and not seekable.</summary>
internal sealed class TarForwardReader : ArchiveReader
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly TarReader _reader;
#if !NET11_0_OR_GREATER
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Usage", "CA2213:Disposable fields should be disposed", Justification = "A view of _stream, which holds no resource of its own")]
    private readonly TarHeaderCheckingStream _headerChecker;
#endif
    private TarEntry? _current;
    private int _generation;

    public TarForwardReader(Stream stream, bool leaveOpen, CompressionFormat compressionFormat)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        CompressionFormat = compressionFormat;
#if NET11_0_OR_GREATER
        _reader = new TarReader(stream, leaveOpen: true);
#else
        // The reader of .NET 10 allocates the content of a metadata entry before reading it, whatever its size. The headers
        // are checked while the reader reads them: the content of the entries is read between two of them.
        _headerChecker = new TarHeaderCheckingStream(stream) { IsReadingHeaders = false };
        _reader = new TarReader(_headerChecker, leaveOpen: true);
#endif
    }

    public override ArchiveFormat Format => ArchiveFormat.Tar;

    public override CompressionFormat CompressionFormat { get; }

    private protected override ArchiveEntry? ReadNextEntry()
    {
        while (true)
        {
            _generation++;
            try
            {
#if NET11_0_OR_GREATER
                _current = _reader.GetNextEntry(copyData: false);
#else
                // On a stream that is not seekable, the reader skips the rest of the content of the previous entry by reading
                // it, by blocks that can be one record: the content is skipped before the headers are checked
                if (!_stream.CanSeek && _current?.DataStream is { } data)
                {
                    data.CopyTo(Stream.Null);
                }

                _headerChecker.IsReadingHeaders = true;
                try
                {
                    _current = _reader.GetNextEntry(copyData: false);
                }
                finally
                {
                    _headerChecker.IsReadingHeaders = false;
                }
#endif
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (InvalidOperationException ex)
            {
                // An extended attributes header larger than allowed, or a time (mtime, atime, ctime) out of the range of a date (fuzz regressions)
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("The tar archive is truncated.", ex);
            }

            if (_current is null)
                return null;

            var generation = _generation;
            var current = _current;
            var adapter = TarEntryAdapter.Create(current, _ => Open(current, generation));
            if (adapter is not null)
                return adapter;
        }
    }

    private protected override async ValueTask<ArchiveEntry?> ReadNextEntryAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            _generation++;
            try
            {
#if NET11_0_OR_GREATER
                _current = await _reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
#else
                if (!_stream.CanSeek && _current?.DataStream is { } data)
                {
                    await data.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
                }

                _headerChecker.IsReadingHeaders = true;
                try
                {
                    _current = await _reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _headerChecker.IsReadingHeaders = false;
                }
#endif
            }
            catch (FormatException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (ObjectDisposedException)
            {
                throw;
            }
            catch (InvalidOperationException ex)
            {
                // An extended attributes header larger than allowed, or a time (mtime, atime, ctime) out of the range of a date (fuzz regressions)
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (OverflowException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (ArgumentOutOfRangeException ex)
            {
                throw new InvalidDataException("The tar archive is corrupted.", ex);
            }
            catch (EndOfStreamException ex)
            {
                throw new InvalidDataException("The tar archive is truncated.", ex);
            }

            if (_current is null)
                return null;

            var generation = _generation;
            var current = _current;
            var adapter = TarEntryAdapter.Create(current, _ => Open(current, generation));
            if (adapter is not null)
                return adapter;
        }
    }

    private Stream Open(TarEntry entry, int generation)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (generation != _generation)
            throw new InvalidOperationException("The reader moved past this entry: its content can no longer be read.");

        if (entry.DataStream is not { } data)
            return TarEntryAdapter.EmptyStream();

        // The content stream of TarReader ends with the archive stream, without an error, when the archive is truncated
        return new ChecksumVerifyingStream(new NonClosingStream(data), entry.Length, expectedCrc: null, encrypted: false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _reader.Dispose();
            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }
}
