using System.Runtime.ExceptionServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// An XZ block that is decompressed on the thread pool. The reader collects the compressed block, starts the job, and reads
/// its output once it is completed. The buffers can be used for another block afterward.
/// </summary>
internal sealed class XzBlockJob
{
    private byte[] _compressed = [];
    private byte[] _output = [];
    private readonly byte[] _endOfData = new byte[1];
    private int _compressedLength;
    private int _expectedCompressedLength;
    private int _outputLength;
    private int _outputPosition;
    private XzBlockHeader? _header;
    private int _checkType;
    private long _windowMemoryUsage;
    private Task _task = Task.CompletedTask;
    private Exception? _failure;

    /// <summary>Gets the number of bytes the job allocates, or keeps allocated.</summary>
    public long MemoryUsage => _compressed.Length + (long)_output.Length + _windowMemoryUsage;

    /// <summary>Gets a value indicating whether the output can be read without waiting.</summary>
    public bool IsCompleted => _task.IsCompleted;

    /// <summary>Gets the task to wait for before the output can be read. It never fails.</summary>
    public Task Completion => _task;

    /// <summary>Gets the memory that a job needs for a block, or -1 when the block cannot be decompressed by a job (its sizes are not declared, or are too large).</summary>
    public static long GetMemoryUsage(XzBlockHeader header, int checkSize)
    {
        if (header.CompressedSize < 0 || header.UncompressedSize < 0)
            return -1;

        if (header.UncompressedSize > Array.MaxLength || header.CompressedSize > Array.MaxLength - LzmaInputBuffer.Padding - checkSize - 3)
            return -1;

        return GetCompressedLength(header, checkSize) + LzmaInputBuffer.Padding + header.UncompressedSize + GetWindowSize(header);
    }

    /// <summary>Gets the size of the block without its header.</summary>
    private static int GetCompressedLength(XzBlockHeader header, int checkSize) => (int)header.CompressedSize + XzBlockDecoder.GetPadding(header.CompressedSize) + checkSize;

    private static long GetWindowSize(XzBlockHeader header) => Math.Min(Math.Max(header.DictionarySize, LzmaConstants.MinDictionarySize), Math.Max(header.UncompressedSize, 1));

    /// <summary>Prepares the buffers of a block. The output of the previous block must have been read.</summary>
    public void Initialize(XzBlockHeader header, int checkType, int checkSize)
    {
        _header = header;
        _checkType = checkType;
        _compressedLength = 0;
        _expectedCompressedLength = GetCompressedLength(header, checkSize);
        _outputLength = 0;
        _outputPosition = 0;
        _failure = null;
        _windowMemoryUsage = GetWindowSize(header);
        if (_compressed.Length < _expectedCompressedLength + LzmaInputBuffer.Padding)
        {
            _compressed = unsafe(GC.AllocateUninitializedArray<byte>(_expectedCompressedLength + LzmaInputBuffer.Padding));
        }

        if (_output.Length < header.UncompressedSize)
        {
            _output = unsafe(GC.AllocateUninitializedArray<byte>((int)header.UncompressedSize));
        }
    }

    /// <summary>Copies the buffered bytes of the block.</summary>
    /// <returns><see langword="true"/> when all the bytes of the block were copied.</returns>
    public bool Collect(LzmaInputBuffer input)
    {
        var count = Math.Min(input.Available, _expectedCompressedLength - _compressedLength);
        input.ReadExactly(count).CopyTo(_compressed.AsSpan(_compressedLength));
        _compressedLength += count;
        return _compressedLength == _expectedCompressedLength;
    }

    /// <summary>Decompresses the bytes that were collected. A truncated block fails after the data that can be decompressed.</summary>
    public void Start(CancellationToken cancellationToken) => _task = Task.Run(() => Run(cancellationToken), CancellationToken.None);

    private void Run(CancellationToken cancellationToken)
    {
        try
        {
            var header = _header!;
            using var input = new LzmaInputBuffer(_compressed, _compressedLength);
            using var check = new XzFormat.Check(_checkType);
            using var block = new XzBlockDecoder(header, input, check, GetWindowSize(header));
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // The data must end with the output: another byte is an error, which Append reports
                var destination = _output.AsSpan(_outputLength, (int)header.UncompressedSize - _outputLength);
                if (destination.IsEmpty)
                {
                    destination = _endOfData;
                }

                var read = block.Data.Read(destination);
                if (read == 0)
                    break;

                block.Append(destination[..read]);
                _outputLength += read;
            }

            block.ReadTrailer();
        }
        catch (Exception ex)
        {
            // The reader throws it after the data that were decompressed before it
            _failure = ex;
        }
    }

    /// <summary>Reads the output of a completed job.</summary>
    /// <returns>The number of bytes, or 0 at the end of the block.</returns>
    /// <exception cref="InvalidDataException">The block is corrupt. The data before the corruption was returned.</exception>
    public int Read(Span<byte> buffer)
    {
        var count = Math.Min(buffer.Length, _outputLength - _outputPosition);
        if (count == 0 && _failure is not null)
            ExceptionDispatchInfo.Throw(_failure);

        _output.AsSpan(_outputPosition, count).CopyTo(buffer);
        _outputPosition += count;
        return count;
    }
}
