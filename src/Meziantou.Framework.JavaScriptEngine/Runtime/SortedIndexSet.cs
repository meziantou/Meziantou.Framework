namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// A sorted set of array indices: the ones of the property table of a sparse array. The indices are in chunks of a bounded
/// length, so that adding or removing an index in the middle does not move all the next ones (a loop that moves the
/// elements of a sparse array, such as reverse or splice, adds and removes each index).
/// </summary>
internal sealed class SortedIndexSet
{
    private const int MaxChunkLength = 512;

    // The chunks are not empty, and their indices are in ascending order
    private readonly List<Chunk> _chunks;

    /// <summary>Creates a set from its indices, in ascending order and without duplicates.</summary>
    public SortedIndexSet(ReadOnlySpan<uint> sortedIndices)
    {
        // The chunks are half full, so that the next indices do not split each of them
        const int InitialChunkLength = MaxChunkLength / 2;
        _chunks = new List<Chunk>((sortedIndices.Length / InitialChunkLength) + 1);
        while (!sortedIndices.IsEmpty)
        {
            // A small set is a single chunk
            var length = sortedIndices.Length <= MaxChunkLength ? sortedIndices.Length : InitialChunkLength;
            _chunks.Add(new Chunk(sortedIndices[..length]));
            sortedIndices = sortedIndices[length..];
        }
    }

    /// <summary>Adds an index that is not in the set.</summary>
    public void Add(uint index)
    {
        var chunkIndex = FindChunk(index);
        if (chunkIndex == _chunks.Count)
        {
            // After the last index (e.g. push)
            if (chunkIndex == 0 || _chunks[^1].Count == MaxChunkLength)
            {
                _chunks.Add(new Chunk([index]));
                return;
            }

            chunkIndex--;
        }

        var chunk = _chunks[chunkIndex];
        if (chunk.Count == MaxChunkLength)
        {
            var next = chunk.Split();
            _chunks.Insert(chunkIndex + 1, next);
            if (index > chunk.Last)
            {
                chunk = next;
            }
        }

        chunk.Add(index);
    }

    /// <summary>Removes an index of the set.</summary>
    public void Remove(uint index)
    {
        var chunkIndex = FindChunk(index);
        var chunk = _chunks[chunkIndex];
        chunk.Remove(index);
        if (chunk.Count == 0)
        {
            _chunks.RemoveAt(chunkIndex);
        }
    }

    /// <summary>Gets the greatest index, or -1 when the set is empty.</summary>
    public long GetLast() => _chunks.Count == 0 ? -1 : _chunks[^1].Last;

    /// <summary>Gets the first index that is greater than or equal to <paramref name="index"/>, or -1.</summary>
    public long GetNext(uint index)
    {
        var chunkIndex = FindChunk(index);
        if (chunkIndex == _chunks.Count)
            return -1;

        var indices = _chunks[chunkIndex].Indices;
        var position = indices.BinarySearch(index);
        return position >= 0 ? index : indices[~position];
    }

    /// <summary>Gets the last index that is less than or equal to <paramref name="index"/>, or -1.</summary>
    public long GetPrevious(uint index)
    {
        var chunkIndex = FindChunk(index);
        if (chunkIndex < _chunks.Count)
        {
            var indices = _chunks[chunkIndex].Indices;
            var position = indices.BinarySearch(index);
            if (position >= 0)
                return index;

            if (~position > 0)
                return indices[~position - 1];
        }

        return chunkIndex == 0 ? -1 : _chunks[chunkIndex - 1].Last;
    }

    /// <summary>Copies the indices, in ascending order.</summary>
    public uint[] ToArray()
    {
        var count = 0;
        foreach (var chunk in _chunks)
        {
            count += chunk.Count;
        }

        var result = new uint[count];
        var remaining = result.AsSpan();
        foreach (var chunk in _chunks)
        {
            chunk.Indices.CopyTo(remaining);
            remaining = remaining[chunk.Count..];
        }

        return result;
    }

    /// <summary>Finds the first chunk whose last index is greater than or equal to an index: the number of chunks when there is none.</summary>
    private int FindChunk(uint index)
    {
        var low = 0;
        var high = _chunks.Count;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (_chunks[middle].Last < index)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private sealed class Chunk
    {
        private uint[] _indices;

        public Chunk(ReadOnlySpan<uint> indices)
        {
            _indices = new uint[Math.Max(indices.Length, 4)];
            indices.CopyTo(_indices);
            Count = indices.Length;
        }

        public int Count { get; private set; }

        public uint Last => _indices[Count - 1];

        public ReadOnlySpan<uint> Indices => _indices.AsSpan(0, Count);

        public void Add(uint index)
        {
            var position = Last < index ? Count : ~Indices.BinarySearch(index);
            if (Count == _indices.Length)
            {
                Array.Resize(ref _indices, Math.Min(Count * 2, MaxChunkLength));
            }

            Array.Copy(_indices, position, _indices, position + 1, Count - position);
            _indices[position] = index;
            Count++;
        }

        public void Remove(uint index)
        {
            var position = Indices.BinarySearch(index);
            Count--;
            Array.Copy(_indices, position + 1, _indices, position, Count - position);
        }

        /// <summary>Moves the second half of the indices to a new chunk.</summary>
        public Chunk Split()
        {
            var half = Count / 2;
            var next = new Chunk(Indices[half..]);
            Count = half;
            return next;
        }
    }
}
