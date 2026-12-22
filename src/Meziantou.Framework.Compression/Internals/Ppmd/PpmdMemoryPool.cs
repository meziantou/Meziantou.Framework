namespace Meziantou.Framework.Compression.Internals.Ppmd;

/// <summary>
/// Keeps the memory of the last PPMd model, so that a reader or a writer that creates a model for each folder or entry does not
/// allocate it again: a new model only writes the start of its memory. The PPMd streams take the memory when they create their
/// model, and return it when they are disposed. The result does not depend on the previous content of the memory.
/// </summary>
/// <remarks>
/// The pool keeps one array, the largest one: several streams can use it at the same time, but only one of them reuses the memory.
/// All the members are thread-safe. The owner of the pool drops it with its reader or writer: there is nothing to dispose.
/// </remarks>
internal sealed class PpmdMemoryPool
{
    private byte[]? _memory;

    /// <summary>Takes the array of the pool when it has at least <paramref name="minimumLength"/> bytes, or allocates a new one.</summary>
    public byte[] Rent(int minimumLength)
    {
        var memory = Interlocked.Exchange(ref _memory, null);
        if (memory is not null && memory.Length >= minimumLength)
            return memory;

        // The array that is too small is dropped: the new one replaces it when it is returned
        return new byte[minimumLength];
    }

    /// <summary>Gives back an array, which the caller must not use anymore.</summary>
    public void Return(byte[] memory)
    {
        var previous = Interlocked.Exchange(ref _memory, memory);
        if (previous is not null && previous.Length > memory.Length)
        {
            _ = Interlocked.CompareExchange(ref _memory, previous, memory);
        }
    }

    /// <summary>
    /// Drops the memory when it is larger than the one of a model of <paramref name="modelSize"/> bytes, so that it is not added
    /// to the memory of the next decoders. The size is 0 when they do not use a model.
    /// </summary>
    public void Trim(uint modelSize)
    {
        var memory = Interlocked.Exchange(ref _memory, null);
        if (memory is not null && modelSize > 0 && (ulong)memory.Length <= PpmdMemory.GetLength(modelSize))
        {
            Return(memory);
        }
    }

    /// <summary>Drops the memory.</summary>
    public void Clear() => _memory = null;
}
