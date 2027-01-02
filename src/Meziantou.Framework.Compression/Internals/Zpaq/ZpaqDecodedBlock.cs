using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>A block of fragments, which is decoded as its fragments are read.</summary>
internal sealed class ZpaqDecodedBlock : IDisposable
{
    private readonly long _maxMemoryUsage;
    private readonly bool[] _verified;
    private byte[] _buffer = [];
    private int _length;
    private ZpaqBlockReader? _reader;
    private ZpaqBlockDecoder? _decoder;

    private ZpaqDecodedBlock(ZpaqDataBlock block, ZpaqBlockReader reader, long maxMemoryUsage)
    {
        Block = block;
        _reader = reader;
        _maxMemoryUsage = maxMemoryUsage;
        _verified = new bool[block.FragmentCount];
    }

    public ZpaqDataBlock Block { get; }

    /// <summary>Gets a value indicating whether every fragment is decoded.</summary>
    public bool IsCompleted => _length == Block.Length;

    /// <summary>Gets the number of bytes that the block and its decoder need.</summary>
    public double MemoryUsage => Block.Length + (_reader?.Header.MemoryUsage ?? 0);

    /// <summary>Reads the header of a block.</summary>
    public static async ValueTask<ZpaqDecodedBlock> OpenAsync(ZpaqSource source, ZpaqDataBlock block, long maxMemoryUsage, bool async, CancellationToken cancellationToken)
    {
        if (block.Length > maxMemoryUsage)
            throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"A block of the archive needs more memory than the maximum ({maxMemoryUsage} bytes)."));

        var reader = new ZpaqBlockReader(source.OpenView(block.Position), block.Position);
        try
        {
            if (!await reader.ReadBlockAsync(async, cancellationToken).ConfigureAwait(false)
                || reader.BlockPosition != block.Position
                || await reader.ReadSegmentHeaderAsync(async, cancellationToken).ConfigureAwait(false) is null)
            {
                throw new InvalidDataException("A block of the ZPAQ archive is not found.");
            }

            reader.Header.EnsureMemoryUsage(maxMemoryUsage - block.Length);
            return new ZpaqDecodedBlock(block, reader, maxMemoryUsage);
        }
        catch
        {
            reader.Dispose();
            throw;
        }
    }

    public async ValueTask<ReadOnlyMemory<byte>> ReadFragmentAsync(int index, bool async, CancellationToken cancellationToken)
    {
        var start = Block.GetStart(index);
        var length = Block.GetLength(index);
        await DecodeAsync(start + length, async, cancellationToken).ConfigureAwait(false);
        var fragment = _buffer.AsMemory(start, length);
        if (!_verified[index])
        {
            if (!ZpaqHash.Matches(fragment.Span, Block.GetHash(index)))
                throw new InvalidDataException("The hash of a fragment of the ZPAQ archive does not match.");

            _verified[index] = true;
        }

        return fragment;
    }

    /// <summary>Decodes the whole block, and checks the hashes of its fragments. The ones that do not match throw when they are read.</summary>
    public void DecodeAll()
    {
        DecodeAsync(Block.Length, async: false, CancellationToken.None).GetCompletedResult();
        for (var i = 0; i < _verified.Length; i++)
        {
            _verified[i] = ZpaqHash.Matches(_buffer.AsSpan(Block.GetStart(i), Block.GetLength(i)), Block.GetHash(i));
        }
    }

    private async ValueTask DecodeAsync(int length, bool async, CancellationToken cancellationToken)
    {
        while (_length < length)
        {
            ObjectDisposedException.ThrowIf(_reader is null, this);
            if (_decoder is null)
            {
                _decoder = new ZpaqBlockDecoder(_reader.Header, _maxMemoryUsage - Block.Length);
                _decoder.StartSegment();
            }

            if (_length == _buffer.Length)
            {
                // The length is not trusted: the buffer grows with the content
                Array.Resize(ref _buffer, (int)Math.Min(Block.Length, Math.Max(_buffer.Length * 2L, 1024 * 1024)));
            }

            var read = await _reader.ReadSegmentAsync(_decoder, _buffer.AsMemory(_length), async, cancellationToken).ConfigureAwait(false);
            if (read is 0)
                throw new InvalidDataException("A block of the ZPAQ archive is shorter than its fragments.");

            _length += read;
        }

        if (IsCompleted)
        {
            Dispose();
        }
    }

    /// <summary>Releases the decoder. The decoded fragments remain.</summary>
    public void Dispose()
    {
        _reader?.Dispose();
        _reader = null;
        _decoder = null;
    }
}
