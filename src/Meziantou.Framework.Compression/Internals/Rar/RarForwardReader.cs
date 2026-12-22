using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Rar;

/// <summary>
/// Reads a RAR archive forward only, from a stream that does not need to be seekable. In a solid archive, the content of
/// the entries that are not read is decoded and discarded, as the next entries depend on it. The volumes of a
/// multi-volume archive come from <see cref="ArchiveReaderOptions.VolumeResolver"/>.
/// </summary>
/// <remarks>The methods with an <c>async</c> parameter return a completed task when it is <see langword="false"/>.</remarks>
internal sealed class RarForwardReader : ArchiveReader, IRarEntrySource
{
    private readonly Stream _stream;
    private readonly bool _leaveOpen;
    private readonly ArchiveReaderOptions _options;
    private readonly RarKeyStore _keys;
    private readonly List<Stream> _volumes = [];
    private int _entryCount;
    private bool _isSolid;

    // Whether a move to the next entry did not complete: it was cancelled, or the stream failed
    private bool _interrupted;

    // The current volume, its end header once it is read, and the next volume while its main header is being read
    private RarHeaderReader? _reader;
    private RarEndHeader? _end;
    private RarHeaderReader? _nextReader;
    private int _volumeIndex;

    // The decoder of the last compressed entry
    private RarUnpacker? _unpacker;

    // The error of an entry of the current solid stream, which the next entries depend on
    private Exception? _solidError;

    // Whether the current solid stream has encrypted entries whose password cannot be checked
    private bool _solidPasswordUnchecked;

    private RarArchiveEntry? _current;
    private PackedStream? _currentPacked;
    private Stream? _currentDecoded;
    private bool _currentOpened;

    public RarForwardReader(Stream stream, ArchiveReaderOptions? options, bool leaveOpen)
    {
        _stream = stream;
        _leaveOpen = leaveOpen;
        _options = options ?? new ArchiveReaderOptions();
        _keys = new RarKeyStore(_options.Password, _options.MaxKeyDerivationIterations);
    }

    public override ArchiveFormat Format => ArchiveFormat.Rar;

    /// <summary>Gets the version of the format of the archive, once the first entry is read.</summary>
    public RarFormatVersion FormatVersion { get; private set; }

    private protected override ArchiveEntry? ReadNextEntry() => ReadNextEntryAsync(async: false, CancellationToken.None).GetCompletedResult();

    private protected override async ValueTask<ArchiveEntry?> ReadNextEntryAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await ReadNextEntryAsync(async: true, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<RarArchiveEntry?> ReadNextEntryAsync(bool async, CancellationToken cancellationToken)
    {
        if (_interrupted)
            throw new InvalidOperationException("The archive cannot be read after a move to the next entry that was cancelled, or that failed to read the stream.");

        _interrupted = true;
        try
        {
            await FinishCurrentAsync(async, cancellationToken).ConfigureAwait(false);
            var entry = await ReadNextEntryCoreAsync(async, cancellationToken).ConfigureAwait(false);
            if (async && entry is not null)
            {
                await entry.LoadLinkTargetAsync(cancellationToken).ConfigureAwait(false);
            }

            _interrupted = false;
            return entry;
        }
        catch (Exception ex) when (RarDecoding.IsFormatException(ex))
        {
            _interrupted = false;
            throw;
        }
    }

    private async ValueTask<RarArchiveEntry?> ReadNextEntryCoreAsync(bool async, CancellationToken cancellationToken)
    {
        if (_reader is null)
        {
            var reader = new RarHeaderReader(new RarInput(_stream), _options, _keys);
            await ReadMainHeaderAsync(reader, async, cancellationToken).ConfigureAwait(false);
            FormatVersion = reader.Format;
            _isSolid = reader.MainHeader.IsSolid;
            _reader = reader;
        }

        while (true)
        {
            var header = await ReadHeaderAsync(async, cancellationToken).ConfigureAwait(false);
            if (header is null)
            {
                if (await TryOpenNextVolumeAsync(async, cancellationToken).ConfigureAwait(false))
                    continue;

                // The volumes of RAR 2.x have no end header: only the next volume tells that it exists
                if (_reader.MainHeader.IsVolume && _end is { HasNextVolume: true })
                    throw new InvalidDataException($"The volume {_volumeIndex + 2} of the RAR archive is missing.");

                _unpacker = null;
                return null;
            }

            if (header is RarFileHeader { Kind: RarHeaderKind.File, SplitBefore: false } file)
            {
                if (_entryCount >= _options.MaxEntryCount)
                    throw new InvalidDataException($"The archive has more than the maximum number of entries ({_options.MaxEntryCount}).");

                _entryCount++;
                var data = new RarEntryData(file, _volumeIndex);
                if (data.IsCompressed && !ContinuesSolidStream(file))
                {
                    _solidError = null;
                    _solidPasswordUnchecked = false;
                }

                _current = new RarArchiveEntry(data, this);
                _currentPacked = new PackedStream(this, data);
                _currentOpened = false;
                return _current;
            }
        }
    }

    private bool ContinuesSolidStream(RarFileHeader header) => _isSolid && header.IsSolid;

    /// <summary>Reads the next header of the current volume, or returns <see langword="null"/> at its end.</summary>
    private async ValueTask<RarHeader?> ReadHeaderAsync(bool async, CancellationToken cancellationToken)
    {
        var header = async ? await _reader!.ReadNextAsync(cancellationToken).ConfigureAwait(false) : _reader!.ReadNext();
        if (header is not RarEndHeader end)
            return header;

        _end = end;
        return null;
    }

    private static async ValueTask ReadMainHeaderAsync(RarHeaderReader reader, bool async, CancellationToken cancellationToken)
    {
        if (async)
        {
            await reader.ReadSignatureAndMainHeaderAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            reader.ReadSignatureAndMainHeader();
        }
    }

    private async ValueTask<bool> TryOpenNextVolumeAsync(bool async, CancellationToken cancellationToken)
    {
        if (!_reader!.MainHeader.IsVolume || _end is { HasNextVolume: false })
            return false;

        if (_nextReader is null)
        {
            var next = _options.VolumeResolver?.Invoke(_volumeIndex + 1);
            if (next is null)
                return false;

            _volumes.Add(next);
            _nextReader = new RarHeaderReader(new RarInput(next), _options, _keys);
        }

        await ReadMainHeaderAsync(_nextReader, async, cancellationToken).ConfigureAwait(false);
        _nextReader.CheckIsNextVolume(FormatVersion, _reader.MainHeader);
        _reader = _nextReader;
        _nextReader = null;
        _end = null;
        _volumeIndex++;
        return true;
    }

    /// <summary>Moves to the next part of the data of an entry split between volumes, and returns its length.</summary>
    private async ValueTask<long> MoveToNextPartAsync(RarEntryData data, bool async, CancellationToken cancellationToken)
    {
        while (true)
        {
            var header = await ReadHeaderAsync(async, cancellationToken).ConfigureAwait(false);
            if (header is null)
            {
                // The entry is split: the volume has a next one, even when its end header says that it does not
                if (_end is { HasNextVolume: false })
                {
                    _end = null;
                }

                if (!await TryOpenNextVolumeAsync(async, cancellationToken).ConfigureAwait(false))
                    throw new InvalidDataException($"The entry '{data.Header.Name}' continues in a volume that is missing.");
            }
            else if (header is RarFileHeader { Kind: RarHeaderKind.File } file)
            {
                if (!data.IsContinuedBy(file, _volumeIndex))
                    throw new InvalidDataException($"The entry '{data.Header.Name}' does not continue in the next volume.");

                data.AddPart(file);
                return file.DataSize;
            }
        }
    }

    ValueTask<Stream> IRarEntrySource.OpenEntryAsync(RarArchiveEntry entry, bool async, CancellationToken cancellationToken)
    {
        // Opening the entry does not read the stream
        return new(OpenEntry(entry));
    }

    private Stream OpenEntry(RarArchiveEntry entry)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        if (entry != _current)
            throw new InvalidOperationException("The reader moved past this entry: its content can no longer be read.");

        if (_currentOpened)
            throw new InvalidOperationException("The content of the entry is already opened: the forward-only reader reads it once.");

        _currentOpened = true;
        var data = entry.Data;
        var header = data.Header;
        if (header.IsDirectory || header.RedirectionType is not RarRedirectionType.None)
            return new MemoryStream([], writable: false);

        Stream decoded;
        byte[]? hashKey;
        try
        {
            decoded = OpenDecoded(data, out hashKey);
        }
        catch (Exception ex) when (_isSolid && data.IsCompressed && RarDecoding.IsFormatException(ex))
        {
            // The next entries of the solid stream depend on this one
            _solidError ??= ex;
            throw;
        }

        var passwordUnchecked = data.IsCompressed ? _solidPasswordUnchecked : data.HasUncheckedPassword;
        return new RarVerifyingStream(new NonClosingStream(decoded), header.Name, header.UnpackedSize, () => (data.Crc32, data.Blake2), data.Blake2 is not null, hashKey, passwordUnchecked);
    }

    private Stream OpenDecoded(RarEntryData data, out byte[]? hashKey)
    {
        var header = data.Header;
        RarDecoding.CheckSupported(header);
        hashKey = null;
        Stream packed = _currentPacked!;
        if (header.IsEncrypted)
        {
            packed = RarDecoding.Decrypt(packed, header, _keys, out hashKey);
        }

        var solid = false;
        RarUnpacker? unpacker = null;
        if (data.IsCompressed)
        {
            if (ContinuesSolidStream(header))
            {
                if (_solidError is not null)
                    throw RarDecoding.CreateDependencyException(header.Name, _solidError);

                solid = RarDecoding.CanContinue(_unpacker, header);
            }

            _solidPasswordUnchecked |= data.HasUncheckedPassword;
            unpacker = RarDecoding.GetUnpacker(_unpacker, header, _options.MaxMemoryUsage);
            _unpacker = unpacker;
        }

        _currentDecoded = RarDecoding.OpenDecoded(packed, header, unpacker, solid);
        return _currentDecoded;
    }

    /// <summary>Skips what remains of the current entry. In a solid archive, it is decoded.</summary>
    private async ValueTask FinishCurrentAsync(bool async, CancellationToken cancellationToken)
    {
        if (_current is null)
            return;

        var data = _current.Data;
        var packed = _currentPacked!;
        _current = null;
        _currentPacked = null;
        if (_isSolid && data.IsCompressed && _solidError is null)
        {
            try
            {
                if (!_currentOpened)
                {
                    _currentPacked = packed;
                    OpenDecoded(data, out _);
                    _currentPacked = null;
                }

                if (_currentDecoded is RarUnpackStream decoded)
                {
                    await RarDecoding.DrainAsync(decoded, data.Header.Name, _solidPasswordUnchecked, async, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (RarDecoding.IsFormatException(ex))
            {
                _solidError = ex;
            }
        }

        var currentDecoded = _currentDecoded;
        _currentDecoded = null;
        currentDecoded?.Dispose();
        if (currentDecoded is RarUnpackStream { CanReuseUnpacker: false })
            throw new InvalidOperationException("A read of the content of the entry is pending.");

        await packed.SkipToEndAsync(async, cancellationToken).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _currentDecoded?.Dispose();
            _currentPacked?.Dispose();
            foreach (var volume in _volumes)
            {
                volume.Dispose();
            }

            if (!_leaveOpen)
            {
                _stream.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    protected override async ValueTask DisposeAsyncCore()
    {
        if (_currentDecoded is not null)
        {
            await _currentDecoded.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var volume in _volumes)
        {
            await volume.DisposeAsync().ConfigureAwait(false);
        }

        if (!_leaveOpen)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }

        await base.DisposeAsyncCore().ConfigureAwait(false);
    }

    /// <summary>The compressed data of the current entry, in the volumes. Disposing it does nothing: the reader skips the rest.</summary>
    private sealed class PackedStream(RarForwardReader reader, RarEntryData data) : ReadOnlyStreamBase
    {
        private long _remaining = data.Header.DataSize;

        protected override int ReadCore(Span<byte> buffer)
        {
            if (buffer.IsEmpty || !MoveToDataAsync(async: false, CancellationToken.None).GetCompletedResult())
                return 0;

            return Consume(reader._reader!.Input.Read(buffer[..(int)Math.Min(buffer.Length, _remaining)]));
        }

        protected override async ValueTask<int> ReadAsyncCore(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            if (buffer.IsEmpty || !await MoveToDataAsync(async: true, cancellationToken).ConfigureAwait(false))
                return 0;

            return Consume(await reader._reader!.Input.ReadAsync(buffer[..(int)Math.Min(buffer.Length, _remaining)], cancellationToken).ConfigureAwait(false));
        }

        /// <summary>Moves to the next part of the entry when the current one is read; returns <see langword="false"/> after the last one.</summary>
        private async ValueTask<bool> MoveToDataAsync(bool async, CancellationToken cancellationToken)
        {
            while (_remaining is 0)
            {
                if (!data.IsSplitAfter)
                    return false;

                _remaining = await reader.MoveToNextPartAsync(data, async, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }

        private int Consume(int read)
        {
            if (read is 0)
                throw new InvalidDataException("The RAR archive is truncated.");

            _remaining -= read;
            return read;
        }

        public async ValueTask SkipToEndAsync(bool async, CancellationToken cancellationToken)
        {
            while (await MoveToDataAsync(async, cancellationToken).ConfigureAwait(false))
            {
                var input = reader._reader!.Input;
                if (!(async ? await input.SkipAsync(_remaining, cancellationToken).ConfigureAwait(false) : input.Skip(_remaining)))
                    throw new InvalidDataException("The RAR archive is truncated.");

                _remaining = 0;
            }
        }
    }
}
