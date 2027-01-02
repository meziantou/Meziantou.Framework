namespace Meziantou.Framework.Compression.Internals.Zpaq;

/// <summary>Reads the content of the files of an archive, and keeps the last decoded blocks: several files have fragments in the same block.</summary>
internal sealed class ZpaqContentReader(ZpaqSource source, ZpaqIndex index, long maxMemoryUsage) : IDisposable
{
    // The blocks that zpaq creates have at most 64 MiB
    private const long MaxCacheLength = 256L * 1024 * 1024;

    // The least recently used block is the first one
    private readonly List<ZpaqDecodedBlock> _blocks = [];
    private ZpaqSegmentCursor? _cursor;
    private ZpaqBlockPrefetcher? _prefetcher;
    private long _maxCacheMemoryUsage = maxMemoryUsage;

    public long MaxMemoryUsage { get; } = maxMemoryUsage;

    public Stream Open(ZpaqFileItem file)
    {
        return file.Segments is { } segments ? new ZpaqSegmentStream(this, segments) : new ZpaqFragmentStream(this, file.Fragments);
    }

    /// <summary>
    /// Decodes the blocks of the files on several threads, until the result is disposed. The files are then read in order. Returns
    /// <see langword="null"/> when two blocks cannot be decoded at the same time.
    /// </summary>
    public IDisposable? StartPrefetching(IEnumerable<ZpaqFileItem> files, int maxDegreeOfParallelism)
    {
        if (maxDegreeOfParallelism <= 1 || index.Blocks.Count <= 1 || OperatingSystem.IsBrowser() || OperatingSystem.IsWasi())
            return null;

        // The other half is for the blocks that the files use
        _maxCacheMemoryUsage = MaxMemoryUsage / 2;
        _prefetcher = new ZpaqBlockPrefetcher(source, GetBlocks(files), Math.Min(maxDegreeOfParallelism, index.Blocks.Count), MaxMemoryUsage / 2);
        return new PrefetchScope(this);
    }

    private IEnumerable<ZpaqDataBlock> GetBlocks(IEnumerable<ZpaqFileItem> files)
    {
        ZpaqDataBlock? previous = null;
        foreach (var file in files)
        {
            foreach (var fragment in file.Fragments)
            {
                // The fragments of a file usually follow each other
                if (previous is not null && fragment >= previous.FirstFragment && fragment - previous.FirstFragment < previous.FragmentCount)
                    continue;

                if (index.FindBlock(fragment, out _) is { } block)
                {
                    previous = block;
                    yield return block;
                }
            }
        }
    }

    /// <summary>Gets a fragment, whose hash is checked.</summary>
    public async ValueTask<ReadOnlyMemory<byte>> ReadFragmentAsync(uint fragment, bool async, CancellationToken cancellationToken)
    {
        var block = index.FindBlock(fragment, out var fragmentIndex) ?? throw new InvalidDataException("A fragment of the file is not in the ZPAQ archive.");
        if (block.GetLength(fragmentIndex) is 0)
            return ReadOnlyMemory<byte>.Empty;

        var decodedBlock = await GetBlockAsync(block, async, cancellationToken).ConfigureAwait(false);
        return await decodedBlock.ReadFragmentAsync(fragmentIndex, async, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<ZpaqDecodedBlock> GetBlockAsync(ZpaqDataBlock block, bool async, CancellationToken cancellationToken)
    {
        var position = _blocks.FindLastIndex(item => item.Block == block);
        if (position >= 0)
        {
            var existing = _blocks[position];
            if (position != _blocks.Count - 1)
            {
                _blocks.RemoveAt(position);
                _blocks.Add(existing);
            }

            return existing;
        }

        var result = _prefetcher?.Take(block) ?? await ZpaqDecodedBlock.OpenAsync(source, block, MaxMemoryUsage, async, cancellationToken).ConfigureAwait(false);

        // The blocks that are not completed have a decoder. They are kept when there is enough memory, because several files can
        // be read at the same time
        var memoryUsage = result.MemoryUsage;
        long completedLength = 0;
        for (var i = _blocks.Count - 1; i >= 0; i--)
        {
            var other = _blocks[i];
            memoryUsage += other.MemoryUsage;
            completedLength += other.IsCompleted ? other.Block.Length : 0;
            if (memoryUsage > _maxCacheMemoryUsage || completedLength > MaxCacheLength)
            {
                memoryUsage -= other.MemoryUsage;
                other.Dispose();
                _blocks.RemoveAt(i);
            }
        }

        _blocks.Add(result);
        return result;
    }

    /// <summary>Takes the cursor that the last stream of a streaming archive left, or opens another one, which is at the segment.</summary>
    public async ValueTask<ZpaqSegmentCursor> GetCursorAsync(ZpaqSegment segment, bool async, CancellationToken cancellationToken)
    {
        var cursor = _cursor;
        _cursor = null;
        if (cursor is not null && cursor.BlockPosition == segment.BlockPosition && cursor.NextSegment <= segment.Index)
        {
            await cursor.MoveToAsync(segment.Index, async, cancellationToken).ConfigureAwait(false);
            return cursor;
        }

        cursor?.Dispose();
        cursor = await ZpaqSegmentCursor.OpenAsync(source, segment.BlockPosition, MaxMemoryUsage, async, cancellationToken).ConfigureAwait(false);
        await cursor.MoveToAsync(segment.Index, async, cancellationToken).ConfigureAwait(false);
        return cursor;
    }

    public void ReturnCursor(ZpaqSegmentCursor cursor)
    {
        _cursor?.Dispose();
        _cursor = cursor;
    }

    public void Dispose()
    {
        _prefetcher?.Dispose();
        _prefetcher = null;
        foreach (var block in _blocks)
        {
            block.Dispose();
        }

        _blocks.Clear();
        _cursor?.Dispose();
        _cursor = null;
    }

    private sealed class PrefetchScope(ZpaqContentReader reader) : IDisposable
    {
        public void Dispose()
        {
            reader._prefetcher?.Dispose();
            reader._prefetcher = null;
            reader._maxCacheMemoryUsage = reader.MaxMemoryUsage;
        }
    }
}
