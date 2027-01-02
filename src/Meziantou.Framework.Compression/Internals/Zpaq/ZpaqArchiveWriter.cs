using System.Diagnostics.CodeAnalysis;
using System.Text;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>
/// Adds a version at the end of an archive. The block <c>c</c> that starts a version is first written with a length of -1:
/// every reader ignores such a version, and what follows it. It is written again, with the length of the data, once the rest of
/// the version is on the disk.
/// </summary>
internal sealed class ZpaqArchiveWriter
{
    private const long IncompleteVersion = -1;
    private const int MaxFileBlockLength = 16_000;
    private const int SmallBlockLength = (1 << 24) - ZpaqBlockEncoder.ReservedLength;
    private const int LargeBlockLength = (1 << 26) - ZpaqBlockEncoder.ReservedLength;

    // The compression of the blocks of the index, as zpaq does
    private static readonly ZpaqContentKind IndexKind = new(Redundancy: 128, IsText: false, IsX86: false);

    private readonly Stream _stream;
    private readonly ZpaqCipher? _cipher;
    private readonly int _level;
    private readonly int _maxBlockLength;
    private readonly int _maxDegreeOfParallelism;

    // The position of the archive in the stream, and the one of the version in the archive
    private readonly long _start;
    private readonly long _versionPosition;
    private readonly long _date;
    private readonly string _datePrefix;

    private readonly Dictionary<ZpaqHashKey, uint> _fragments = [];
    private readonly List<BlockTable> _tables = [];
    private readonly Queue<PendingBlock> _pendingBlocks = [];

    // The current file
    private readonly ZpaqFragmenter _fragmenter = new();
    private readonly List<uint> _fileFragments = [];
    private long _fileLength;
    private long _expectedFileLength;

    // The current block
    private readonly ZpaqBlockStatistics _statistics = new();
    private ZpaqOutputBuffer _block = new();
    private BlockTable _table = new();

    private readonly uint _firstFragment;
    private uint _nextFragment;
    private long _position;
    private bool _isStarted;
    private long _dataPosition;
    private int _versionBlockLength;

    /// <param name="stream">The stream of the archive.</param>
    /// <param name="start">The position of the archive in the stream.</param>
    /// <param name="position">The position in the archive of the version: the end of the previous one, or the start of the archive.</param>
    /// <param name="cipher">The encryption.</param>
    /// <param name="options">The options.</param>
    /// <param name="index">The content of the archive to update, or <see langword="null"/>.</param>
    public ZpaqArchiveWriter(Stream stream, long start, long position, ZpaqCipher? cipher, ZpaqCompressionOptions options, ZpaqIndex? index)
    {
        _stream = stream;
        _start = start;
        _versionPosition = position;
        _position = position;
        _cipher = cipher;
        _level = options.Level;
        _maxBlockLength = options.Level < 2 ? SmallBlockLength : LargeBlockLength;
        _maxDegreeOfParallelism = OperatingSystem.IsBrowser() || OperatingSystem.IsWasi() ? 1
            : options.MaxDegreeOfParallelism is -1 ? Environment.ProcessorCount
            : options.MaxDegreeOfParallelism;

        var date = options.VersionDate ?? DateTimeOffset.UtcNow;
        if (index?.Versions is [.., var last] && ToDate(date) <= ToDate(last.Date))
        {
            date = last.Date.AddSeconds(1);
        }

        _date = ToDate(date);
        _datePrefix = "jDC" + _date.ToString("D14", CultureInfo.InvariantCulture);
        _firstFragment = (uint)(index?.NextFragment ?? 1);
        _nextFragment = _firstFragment;
        foreach (var block in index?.Blocks ?? [])
        {
            for (var i = 0; i < block.FragmentCount; i++)
            {
                // zpaq stores zeros when it does not know the hash
                var hash = block.GetHash(i);
                if (hash.ContainsAnyExcept((byte)0))
                {
                    _fragments.TryAdd(ZpaqHashKey.Create(hash), (uint)(block.FirstFragment + i));
                }
            }
        }
    }

    /// <summary>Gets the date of the version, as the decimal digits <c>yyyyMMddHHmmss</c>.</summary>
    public long Date => _date;

    /// <summary>Gets the error that makes the version impossible to complete.</summary>
    public Exception? Failure { get; private set; }

    /// <summary>Gets the date of a file, or of a version, as the decimal digits <c>yyyyMMddHHmmss</c>.</summary>
    public static long ToDate(DateTimeOffset value)
    {
        var date = value.UtcDateTime;
        return (((((((((date.Year * 100L) + date.Month) * 100) + date.Day) * 100) + date.Hour) * 100) + date.Minute) * 100) + date.Second;
    }

    public void ThrowIfFailed()
    {
        if (Failure is { } failure)
            throw new IOException("The ZPAQ archive cannot be completed because a previous write failed: " + failure.Message, failure);
    }

    /// <summary>Starts a file.</summary>
    /// <param name="expectedLength">The length of the content when it is known, or 0.</param>
    public void StartFile(long expectedLength)
    {
        _fragmenter.Reset();
        _fileFragments.Clear();
        _fileLength = 0;
        _expectedFileLength = expectedLength;
    }

    /// <summary>Writes a part of the content of the current file.</summary>
    public async ValueTask WriteAsync(ReadOnlyMemory<byte> data, bool async, CancellationToken cancellationToken)
    {
        ThrowIfFailed();
        while (!data.IsEmpty)
        {
            var count = _fragmenter.Append(data.Span, out var isCompleted);
            data = data[count..];
            _fileLength += count;
            if (isCompleted)
            {
                await AddFragmentAsync(async, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Ends the current file.</summary>
    /// <returns>The fragments of the file, and its length.</returns>
    public async ValueTask<(uint[] Fragments, long Length)> CompleteFileAsync(bool async, CancellationToken cancellationToken)
    {
        ThrowIfFailed();

        // An empty file has an empty fragment, as in zpaq
        if (!_fragmenter.Content.IsEmpty || _fileFragments.Count is 0)
        {
            await AddFragmentAsync(async, cancellationToken).ConfigureAwait(false);
        }

        return ([.. _fileFragments], _fileLength);
    }

    private async ValueTask AddFragmentAsync(bool async, CancellationToken cancellationToken)
    {
        var hash = new byte[ZpaqHash.Length];
        ZpaqHash.Compute(_fragmenter.Content, hash);
        var key = ZpaqHashKey.Create(hash);
        if (!_fragments.TryGetValue(key, out var fragment))
        {
            if (_nextFragment is uint.MaxValue)
                throw new NotSupportedException("A ZPAQ archive cannot have more than 2^32 fragments.");

            if (MustStartBlock())
            {
                await CompleteBlockAsync(async, cancellationToken).ConfigureAwait(false);
            }

            fragment = _nextFragment++;
            _fragments.Add(key, fragment);
            _block.Write(_fragmenter.Content);
            _statistics.Add(_fragmenter);
            _table.Hashes.Write(hash);
            _table.Lengths.Add((uint)_fragmenter.Content.Length);
        }

        _fileFragments.Add(fragment);
        _fragmenter.Reset();
    }

    private bool MustStartBlock()
    {
        var count = _table.Lengths.Count;
        if (count is 0)
            return false;

        // The lengths of the fragments follow them
        if ((long)_block.Length + _fragmenter.Content.Length + 80 + (count * 4) >= _maxBlockLength)
            return true;

        if (_fileFragments.Count > 0)
            return false;

        // A new file starts a block when it does not fit in the current one, or when its content is different
        var length = _block.Length + _expectedFileLength + (_expectedFileLength >> 14) + 4096 + (count * 4);
        return length >= _maxBlockLength
            || (length > _maxBlockLength / 4 && _statistics.IsIncompressible(_block.Length) && !_statistics.IsSimilar(_fragmenter.Predictions));
    }

    /// <summary>Compresses the current block.</summary>
    private async ValueTask CompleteBlockAsync(bool async, CancellationToken cancellationToken)
    {
        var block = _block;
        var table = _table;
        if (table.Lengths.Count is 0)
            return;

        foreach (var length in table.Lengths)
        {
            block.WriteUInt32LittleEndian(length);
        }

        // The identifier of the first fragment is omitted, as zpaq does
        block.WriteUInt32LittleEndian(0);
        block.WriteUInt32LittleEndian((uint)table.Lengths.Count);
        table.FirstFragment = _nextFragment - (uint)table.Lengths.Count;
        var kind = _statistics.GetKind(block.Length);
        var name = GetName('d', table.FirstFragment);
        var level = _level;
        _block = new ZpaqOutputBuffer();
        _table = new BlockTable();
        _statistics.Reset();
        try
        {
            if (_maxDegreeOfParallelism is 1)
            {
                await WriteDataBlockAsync(ZpaqBlockEncoder.Encode(name, block.GetBuffer(), block.Length, level, kind, writeHash: false), table, async, cancellationToken).ConfigureAwait(false);
                return;
            }

            while (_pendingBlocks.Count >= _maxDegreeOfParallelism)
            {
                await WritePendingBlockAsync(async, cancellationToken).ConfigureAwait(false);
            }

            _pendingBlocks.Enqueue(new(Task.Run(() => ZpaqBlockEncoder.Encode(name, block.GetBuffer(), block.Length, level, kind, writeHash: false), CancellationToken.None), table));
        }
        catch (Exception ex)
        {
            Failure = ex;
            throw;
        }
    }

    private async ValueTask WritePendingBlockAsync(bool async, CancellationToken cancellationToken)
    {
        var block = _pendingBlocks.Dequeue();
        var data = async ? await block.Data.ConfigureAwait(false) : WaitForBlock(block.Data);
        await WriteDataBlockAsync(data, block.Table, async, cancellationToken).ConfigureAwait(false);
    }

    [SuppressMessage("Interoperability", "CA1416:Validate platform compatibility", Justification = "A single thread is used on the platforms without threads")]
    private static byte[] WaitForBlock(Task<byte[]> task) => task.GetAwaiter().GetResult();

    private async ValueTask WriteDataBlockAsync(byte[] data, BlockTable table, bool async, CancellationToken cancellationToken)
    {
        await StartAsync(async, cancellationToken).ConfigureAwait(false);
        table.CompressedLength = (uint)data.Length;
        await WriteToStreamAsync(data, async, cancellationToken).ConfigureAwait(false);
        _tables.Add(table);
    }

    /// <summary>Writes the start of the version.</summary>
    private async ValueTask StartAsync(bool async, CancellationToken cancellationToken)
    {
        if (_isStarted)
            return;

        _isStarted = true;

        // What follows the last version is a version that was not completed, or the previous content of the stream
        if (_stream.Length > _start + _versionPosition)
        {
            _stream.SetLength(_start + _versionPosition);
        }

        if (_position is 0 && _cipher is not null)
        {
            _stream.Position = _start;
            await WriteAsync(_stream, _cipher.Salt.ToArray(), async, cancellationToken).ConfigureAwait(false);
            _position = ZpaqCipher.SaltLength;
        }

        // The block is not compressed: its length does not depend on its content
        var block = CreateVersionBlock(IncompleteVersion);
        _versionBlockLength = block.Length;
        await WriteToStreamAsync(block, async, cancellationToken).ConfigureAwait(false);
        _dataPosition = _position;
    }

    private byte[] CreateVersionBlock(long length)
    {
        var content = new ZpaqOutputBuffer();
        content.WriteInt64LittleEndian(length);
        return CreateIndexBlock('c', _firstFragment, content, level: 0);
    }

    private byte[] CreateIndexBlock(char type, long number, ZpaqOutputBuffer content, int level)
    {
        return ZpaqBlockEncoder.Encode(GetName(type, number), content.GetBuffer(), content.Length, level, IndexKind, writeHash: true);
    }

    private string GetName(char type, long number) => _datePrefix + type + number.ToString("D10", CultureInfo.InvariantCulture);

    /// <summary>Writes the index, then marks the version as complete.</summary>
    /// <param name="files">The files and the directories that are added or changed.</param>
    /// <param name="deletedFiles">The files and the directories that are deleted.</param>
    /// <param name="async">Whether the archive is written asynchronously.</param>
    public async ValueTask CompleteAsync(IEnumerable<ZpaqFileItem> files, IEnumerable<ZpaqFileItem> deletedFiles, bool async)
    {
        ThrowIfFailed();
        try
        {
            await CompleteBlockAsync(async, CancellationToken.None).ConfigureAwait(false);
            while (_pendingBlocks.Count > 0)
            {
                await WritePendingBlockAsync(async, CancellationToken.None).ConfigureAwait(false);
            }

            await StartAsync(async, CancellationToken.None).ConfigureAwait(false);
            var dataLength = _position - _dataPosition;
            foreach (var table in _tables)
            {
                var content = new ZpaqOutputBuffer(4 + (table.Lengths.Count * (ZpaqHash.Length + 4)));
                content.WriteUInt32LittleEndian(table.CompressedLength);
                for (var i = 0; i < table.Lengths.Count; i++)
                {
                    content.Write(table.Hashes.Written.Slice(i * ZpaqHash.Length, ZpaqHash.Length));
                    content.WriteUInt32LittleEndian(table.Lengths[i]);
                }

                await WriteToStreamAsync(CreateIndexBlock('h', table.FirstFragment, content, level: 0), async, CancellationToken.None).ConfigureAwait(false);
            }

            await WriteFilesAsync(files, deletedFiles, async).ConfigureAwait(false);

            // The version is complete once everything else is on the disk
            await FlushAsync(async).ConfigureAwait(false);
            var end = _position;
            _position = _dataPosition - _versionBlockLength;
            await WriteToStreamAsync(CreateVersionBlock(dataLength), async, CancellationToken.None).ConfigureAwait(false);
            await FlushAsync(async).ConfigureAwait(false);
            _stream.Position = _start + end;
        }
        catch (Exception ex)
        {
            Failure = ex;
            throw;
        }
    }

    private async ValueTask WriteFilesAsync(IEnumerable<ZpaqFileItem> files, IEnumerable<ZpaqFileItem> deletedFiles, bool async)
    {
        var content = new ZpaqOutputBuffer();
        var number = 0;
        foreach (var (file, isDeleted) in deletedFiles.Select(file => (file, true)).Concat(files.Select(file => (file, false))))
        {
            content.WriteInt64LittleEndian(isDeleted ? 0 : file.Date);
            content.Write(file.RawName ?? Encoding.UTF8.GetBytes(file.Name));
            content.Write(0);
            if (!isDeleted)
            {
                WriteAttributes(content, file.Attributes);
                content.WriteUInt32LittleEndian((uint)file.Fragments.Length);
                foreach (var fragment in file.Fragments)
                {
                    content.WriteUInt32LittleEndian(fragment);
                }
            }

            if (content.Length > MaxFileBlockLength)
            {
                await WriteBlockAsync().ConfigureAwait(false);
            }
        }

        if (content.Length > 0)
        {
            await WriteBlockAsync().ConfigureAwait(false);
        }

        async ValueTask WriteBlockAsync()
        {
            number++;
            await WriteToStreamAsync(CreateIndexBlock('i', number, content, level: 1), async, CancellationToken.None).ConfigureAwait(false);
            content.Clear();
        }
    }

    private static void WriteAttributes(ZpaqOutputBuffer output, ulong attributes)
    {
        // The operating system, then 2 bytes on Unix, or 4 bytes on Windows
        var length = (byte)attributes switch
        {
            0 => 0,
            (byte)'u' => 3,
            (byte)'w' => 5,
            _ => 8,
        };
        output.WriteUInt32LittleEndian((uint)length);
        for (var i = 0; i < length; i++)
        {
            output.Write((byte)(attributes >> (i * 8)));
        }
    }

    private async ValueTask WriteToStreamAsync(byte[] data, bool async, CancellationToken cancellationToken)
    {
        _cipher?.Transform(data, _position);

        // The entries of the archive can be read between two writes
        _stream.Position = _start + _position;
        try
        {
            await WriteAsync(_stream, data, async, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Failure = ex;
            throw;
        }

        _position += data.Length;
    }

    private static async ValueTask WriteAsync(Stream stream, byte[] data, bool async, CancellationToken cancellationToken)
    {
        if (async)
        {
            await stream.WriteAsync(data, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            stream.Write(data);
        }
    }

    private async ValueTask FlushAsync(bool async)
    {
        if (async)
        {
            await _stream.FlushAsync(CancellationToken.None).ConfigureAwait(false);
        }

        if (_stream is FileStream file)
        {
            file.Flush(flushToDisk: true);
        }
        else if (!async)
        {
            _stream.Flush();
        }
    }

    /// <summary>Removes what is written of the version. The readers ignore it when it cannot be removed.</summary>
    public async ValueTask AbortAsync(bool async)
    {
        Failure ??= new InvalidOperationException("The ZPAQ archive is aborted.");
        foreach (var block in _pendingBlocks)
        {
            // The blocks that are being compressed use memory until they are complete
            try
            {
                _ = async ? await block.Data.ConfigureAwait(false) : WaitForBlock(block.Data);
            }
            catch (Exception)
            {
                // The block is not used
            }
        }

        _pendingBlocks.Clear();
        if (_isStarted)
        {
            try
            {
                _stream.SetLength(_start + _versionPosition);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or UnauthorizedAccessException or ObjectDisposedException)
            {
                // The version is not complete: the readers ignore it
            }
        }
    }

    /// <summary>The fragments of a block.</summary>
    private sealed class BlockTable
    {
        public uint FirstFragment { get; set; }

        public uint CompressedLength { get; set; }

        public ZpaqOutputBuffer Hashes { get; } = new();

        public List<uint> Lengths { get; } = [];
    }

    private sealed record PendingBlock(Task<byte[]> Data, BlockTable Table);
}
