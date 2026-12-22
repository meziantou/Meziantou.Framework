using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.Compression.Internals.Deflate64;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zip;

/// <summary>
/// Reads the local headers of a zip archive one after the other, from a stream that does not need to be seekable, and
/// stops at the central directory. The content of an entry whose local header does not know the compressed size (a
/// streamed entry, with a data descriptor) ends where its decoder ends for deflate and Deflate64, and otherwise at the
/// first data descriptor that matches the bytes before it (see <see cref="ZipDescriptorScanStream"/>).
/// </summary>
/// <remarks>
/// The bytes are consumed from the input once a whole record is read: a read that is canceled can be done again. A record is
/// always followed by at least the end of central directory record, so the reader never waits for bytes after the archive.
/// </remarks>
internal sealed class ZipForwardReader : ArchiveReader
{
    private const uint SplitMarkerSignature = 0x08074B50;
    private const uint TemporarySplitMarkerSignature = 0x30304B50;
    private const uint EndOfCentralDirectorySignature = 0x06054B50;
    private const uint Zip64EndOfCentralDirectorySignature = 0x06064B50;

    private readonly Stream _source;
    private readonly bool _ownsSource;
    private readonly PushbackStream _input;
    private readonly ArchiveReaderOptions _options;
    private EntryState? _current;

    // The decoder of the previous entry with the same method, whose buffers are used again
    private Deflate64DecoderStream? _deflateDecoder;
    private Deflate64DecoderStream? _deflate64Decoder;
    private bool _started;
    private bool _sourceDisposed;
    private int _generation;
    private int _entryCount;

    public ZipForwardReader(Stream stream, ArchiveReaderOptions? options, bool leaveOpen)
    {
        _options = options ?? new ArchiveReaderOptions();
        if (_options.VolumeResolver is { } resolver)
        {
            // The local data of the volumes of a split archive are contiguous
            _source = new ConcatenatedStream(stream, resolver, leaveFirstOpen: leaveOpen);
            _ownsSource = true;
        }
        else
        {
            _source = stream;
            _ownsSource = !leaveOpen;
        }

        _input = new PushbackStream(_source);
    }

    public override ArchiveFormat Format => ArchiveFormat.Zip;

    private protected override ArchiveEntry? ReadNextEntry() => ReadNextEntryAsync(async: false, CancellationToken.None).AsTask().GetAwaiter().GetResult();

    private protected override ValueTask<ArchiveEntry?> ReadNextEntryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ReadNextEntryAsync(async: true, cancellationToken);
    }

    private async ValueTask<ArchiveEntry?> ReadNextEntryAsync(bool async, CancellationToken cancellationToken)
    {
        if (_current is not null)
        {
            await _current.FinishAsync(async, cancellationToken).ConfigureAwait(false);
            _current = null;
        }

        _generation++;

        var signature = await PeekSignatureAsync(async, cancellationToken).ConfigureAwait(false);
        if (!_started)
        {
            if (signature is SplitMarkerSignature or TemporarySplitMarkerSignature)
            {
                _input.Advance(4);
                _started = true;
                signature = await PeekSignatureAsync(async, cancellationToken).ConfigureAwait(false);
            }
            else if (signature is not (ZipEntryInfo.LocalHeaderSignature or EndOfCentralDirectorySignature or Zip64EndOfCentralDirectorySignature))
            {
                // Data prepended to the archive (the stub of a self-extracting archive): the archive starts at the first header
                signature = await SkipToFirstHeaderAsync(async, cancellationToken).ConfigureAwait(false);
            }

            _started = true;
        }

        return signature switch
        {
            ZipEntryInfo.LocalHeaderSignature => await ReadLocalHeaderAsync(async, cancellationToken).ConfigureAwait(false),

            // The central directory, the end of central directory records, a digital signature, or the archive extra data record of an encrypted central directory
            ZipEntryInfo.CentralHeaderSignature or EndOfCentralDirectorySignature or Zip64EndOfCentralDirectorySignature or 0x05054B50 or 0x08064B50 => null,
            _ => throw new InvalidDataException("The stream is not a zip archive, or the archive is corrupted: a local header is expected."),
        };
    }

    private async ValueTask<uint> PeekSignatureAsync(bool async, CancellationToken cancellationToken)
    {
        if (await _input.FillAsync(async, 4, cancellationToken).ConfigureAwait(false) < 4)
            throw new InvalidDataException(_started ? "The zip archive is truncated: its central directory is missing." : "The stream is not a zip archive.");

        return BinaryPrimitives.ReadUInt32LittleEndian(_input.Buffered);
    }

    private async ValueTask<uint> SkipToFirstHeaderAsync(bool async, CancellationToken cancellationToken)
    {
        while (await _input.FillAsync(async, 4, cancellationToken).ConfigureAwait(false) >= 4)
        {
            _input.Advance(FindHeader(_input.Buffered, out var signature));
            if (signature is not 0)
                return signature;
        }

        throw new InvalidDataException("The stream is not a zip archive.");

        // Finds the signature of a local header or of the end of central directory record, or the end of the data that cannot
        // be the start of a signature
        static int FindHeader(ReadOnlySpan<byte> data, out uint signature)
        {
            var position = 0;
            while (true)
            {
                var index = data[position..].IndexOf("PK"u8);
                if (index < 0 || position + index + 4 > data.Length)
                {
                    signature = 0;
                    return data.Length - 3;
                }

                position += index;
                signature = BinaryPrimitives.ReadUInt32LittleEndian(data[position..]);
                if (signature is ZipEntryInfo.LocalHeaderSignature or EndOfCentralDirectorySignature)
                    return position;

                position++;
            }
        }
    }

    private async ValueTask<ZipArchiveEntry> ReadLocalHeaderAsync(bool async, CancellationToken cancellationToken)
    {
        if (_entryCount >= _options.MaxEntryCount)
            throw new InvalidDataException($"The zip archive has more than {_options.MaxEntryCount} entries, the maximum number of entries.");

        var length = ZipEntryInfo.LocalHeaderLength;
        if (await _input.FillAsync(async, length, cancellationToken).ConfigureAwait(false) >= length)
        {
            length += BinaryPrimitives.ReadUInt16LittleEndian(_input.Buffered[26..]) + BinaryPrimitives.ReadUInt16LittleEndian(_input.Buffered[28..]);
        }

        if (await _input.FillAsync(async, length, cancellationToken).ConfigureAwait(false) < length)
            throw new InvalidDataException("Unexpected end of data.");

        var info = ParseLocalHeader(_input.Buffered[..length], _options);
        _input.Advance(length);
        _entryCount++;

        DataMode mode;
        if (!info.HasDataDescriptor)
        {
            mode = DataMode.Known;
        }
        else if (info.Encryption is ZipEncryption.None && (ZipCompressionMethod)info.Method is ZipCompressionMethod.Deflate or ZipCompressionMethod.Deflate64)
        {
            // The decoder finds the end of the data
            mode = DataMode.Decoder;
        }
        else if (info.CompressedSize > 0 && (info.CompressedSize != uint.MaxValue || info.HasZip64Extra))
        {
            // Info-ZIP sets the flag, and writes the sizes, when it writes to a seekable file
            mode = DataMode.Known;
        }
        else
        {
            mode = DataMode.Scan;
        }

        var state = new EntryState(this, info, mode, _generation, _input.Position);
        var entry = new ZipArchiveEntry(archive: null, info, (_, async, cancellationToken) => state.OpenAsync(async, cancellationToken), fromCentralDirectory: false, sizesKnown: !info.HasDataDescriptor);
        state.Entry = entry;
        _current = state;
        return entry;
    }

    private static ZipEntryInfo ParseLocalHeader(ReadOnlySpan<byte> data, ArchiveReaderOptions options)
    {
        var nameLength = BinaryPrimitives.ReadUInt16LittleEndian(data[26..]);
        var variable = data[ZipEntryInfo.LocalHeaderLength..];
        return ZipEntryInfo.ParseLocal(data[4..ZipEntryInfo.LocalHeaderLength], variable[..nameLength], variable[nameLength..], options);
    }

    private Deflate64DecoderStream RentDecoder(bool deflate64)
    {
        ref var cache = ref deflate64 ? ref _deflate64Decoder : ref _deflateDecoder;
        var decoder = cache ?? new Deflate64DecoderStream(_input, deflate64, leaveOpen: true);
        cache = null;
        return decoder;
    }

    /// <summary>Keeps a decoder that decoded its data to their end for the next entries.</summary>
    private void ReturnDecoder(Deflate64DecoderStream decoder, bool deflate64)
    {
        ref var cache = ref deflate64 ? ref _deflate64Decoder : ref _deflateDecoder;
        decoder.Reset();
        cache = decoder;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _deflateDecoder?.Dispose();
            _deflate64Decoder?.Dispose();
            _input.Dispose();
            if (_ownsSource && !_sourceDisposed)
            {
                _sourceDisposed = true;
                _source.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        if (_ownsSource && !_sourceDisposed)
        {
            _sourceDisposed = true;
            await _source.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    private enum DataMode
    {
        /// <summary>The compressed size is known.</summary>
        Known,

        /// <summary>The content ends at the first data descriptor that matches it.</summary>
        Scan,

        /// <summary>The content ends where the deflate decoder ends.</summary>
        Decoder,
    }

    private sealed class EntryState
    {
        private readonly ZipForwardReader _reader;
        private readonly ZipEntryInfo _info;
        private readonly DataMode _mode;
        private readonly int _generation;
        private readonly long _dataStart;
        private Deflate64DecoderStream? _decoder;
        private Stream? _data;
        private bool _opened;
        private bool _finished;

        public EntryState(ZipForwardReader reader, ZipEntryInfo info, DataMode mode, int generation, long dataStart)
        {
            _reader = reader;
            _info = info;
            _mode = mode;
            _generation = generation;
            _dataStart = dataStart;
        }

        public ZipArchiveEntry? Entry { get; set; }

        private bool IsCurrent => !_reader.IsDisposed && _reader._generation == _generation;

        private bool IsDeflate64 => (ZipCompressionMethod)_info.Method is ZipCompressionMethod.Deflate64;

        [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned stream owns the stream of the data")]
        public ValueTask<Stream> OpenAsync(bool async, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_reader.IsDisposed, _reader);
            if (!IsCurrent)
                throw new InvalidOperationException("The reader moved past this entry: its content can no longer be read.");

            if (_opened)
                throw new InvalidOperationException("The content of an entry of a forward-only reader can be opened once.");

            ZipEntryOpener.ThrowIfNotSupported(_info);
            _opened = true;
            var uncompressedSize = _info.HasDataDescriptor ? -1 : _info.UncompressedSize;
            if (_mode is DataMode.Decoder)
                return ZipEntryOpener.OpenAsync(async, _info, Stream.Null, uncompressedSize, _reader._options, OnEndAsync, () => IsCurrent, GetData, cancellationToken);

            return ZipEntryOpener.OpenAsync(async, _info, new NonClosingStream(GetData()), uncompressedSize, _reader._options, OnEndAsync, () => IsCurrent, createDecoder: null, cancellationToken);
        }

        private async ValueTask<(long Length, uint? Crc)?> OnEndAsync(bool async, CancellationToken cancellationToken)
        {
            await FinishAsync(async, cancellationToken).ConfigureAwait(false);
            if (!_info.HasDataDescriptor)
                return null;

            return (_info.UncompressedSize, _info.ExpectedCrc);
        }

        /// <summary>Gets the stream that finds the end of the data: the decoded data of <see cref="DataMode.Decoder"/>, or the raw data.</summary>
        private Stream GetData()
        {
            return _data ??= _mode switch
            {
                DataMode.Known => new BoundedReadStream(_reader._input, _info.CompressedSize),
                DataMode.Scan => new ZipDescriptorScanStream(_reader._input, stored: _info.Method is 0 && _info.Encryption is ZipEncryption.None, zip64: _info.HasZip64Extra),
                _ => new ZipDeflateEndStream(_reader._input, _decoder = _reader.RentDecoder(IsDeflate64)),
            };
        }

        /// <summary>Skips the rest of the content, and reads the data descriptor.</summary>
        public async ValueTask FinishAsync(bool async, CancellationToken cancellationToken)
        {
            if (_finished)
                return;

            var data = GetData();
            if (data is BoundedReadStream { Remaining: 0 })
            {
                // Nothing to skip
            }
            else if (async)
            {
                await data.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                data.CopyTo(Stream.Null);
            }

            if (data is BoundedReadStream { Remaining: > 0 })
                throw new InvalidDataException($"The content of the zip entry '{_info.FullName}' is truncated.");

            if (_info.HasDataDescriptor)
            {
                var descriptor = data is ZipDescriptorScanStream { Descriptor: { } found } ? found : await ReadDescriptorAsync(async, _reader._input.Position - _dataStart, cancellationToken).ConfigureAwait(false);
                _info.CompressedSize = descriptor.CompressedSize;
                _info.UncompressedSize = descriptor.UncompressedSize;
                _info.Crc = descriptor.Crc;
                Entry?.SetSizesKnown();
            }

            _finished = true;
            if (_decoder is not null)
            {
                _reader.ReturnDecoder(_decoder, IsDeflate64);
                _decoder = null;
            }
        }

        private async ValueTask<ZipDataDescriptor> ReadDescriptorAsync(bool async, long compressedSize, CancellationToken cancellationToken)
        {
            var input = _reader._input;
            await input.FillAsync(async, ZipDataDescriptor.MaxLookahead, cancellationToken).ConfigureAwait(false);
            var data = input.Buffered[..Math.Min(input.Buffered.Length, ZipDataDescriptor.MaxLookahead)];
            if (!ZipDataDescriptor.TryMatch(data, compressedSize, crc: null, stored: false, _info.HasZip64Extra, requireNextSignature: true, out var descriptor, out var length)
                && !ZipDataDescriptor.TryMatch(data, compressedSize, crc: null, stored: false, _info.HasZip64Extra, requireNextSignature: false, out descriptor, out length))
            {
                throw new InvalidDataException($"The data descriptor of the zip entry '{_info.FullName}' is invalid.");
            }

            input.Advance(length);
            return descriptor;
        }
    }
}
