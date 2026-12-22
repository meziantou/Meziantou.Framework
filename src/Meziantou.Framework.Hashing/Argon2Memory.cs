using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing;

/// <summary>
/// The blocks of a computation of Argon2, in native memory: the memory is large (64 MiB for a sign-in) and only used during a
/// call. In the managed heap, it would be in the large object heap until a full garbage collection, so the memory of the
/// process would depend on the garbage collector instead of the number of computations in progress.
/// </summary>
internal sealed class Argon2Memory : IDisposable
{
    /// <summary>The size of a block, in bytes (RFC 9106 section 3.2).</summary>
    public const int BlockSize = 1024;

    /// <summary>The number of 64-bit words of a block.</summary>
    public const int WordsPerBlock = BlockSize / 8;

    // The size of a cache line and of the largest vectors: the loads of an unaligned block cross the cache lines
    private const int Alignment = 64;

    private readonly long _blockCount;
    private readonly unsafe void* _allocation;
    private readonly unsafe byte* _blocks;
    private bool _disposed;

    /// <summary>Allocates blocks filled with zeros.</summary>
    /// <exception cref="InsufficientMemoryException">The blocks are larger than the memory available to the process.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    public Argon2Memory(long blockCount)
    {
        // The operating system can accept an allocation that it cannot satisfy, then kill the process when it uses the memory:
        // reject what is larger than the physical memory, or than the limit of the container
        var size = (blockCount * BlockSize) + Alignment;
        var availableMemory = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        if ((ulong)size > nuint.MaxValue || (availableMemory > 0 && size > availableMemory))
        {
#pragma warning disable MA0012 // Do not raise reserved exception type: the allocation would throw an OutOfMemoryException, or succeed and get the process killed
            throw new InsufficientMemoryException($"The memory size of Argon2 ({size} bytes) is larger than the memory available to the process.");
#pragma warning restore MA0012
        }

        _blockCount = blockCount;
        unsafe
        {
            _allocation = NativeMemory.AllocZeroed((nuint)size);
            _blocks = (byte*)(((nuint)_allocation + (Alignment - 1)) & ~(nuint)(Alignment - 1));
        }
    }

    public Span<ulong> GetBlock(long index)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((ulong)index, (ulong)_blockCount, nameof(index));
        unsafe
        {
            return new Span<ulong>(_blocks + (index * BlockSize), WordsPerBlock);
        }
    }

    /// <summary>Clears the blocks, which depend on the password, and releases them.</summary>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        unsafe
        {
            // The length of a span is an int: 1 GiB at a time
            const long MaxBlocksPerSpan = 1024 * 1024;
            for (long index = 0; index < _blockCount; index += MaxBlocksPerSpan)
            {
                CryptographicOperations.ZeroMemory(new Span<byte>(_blocks + (index * BlockSize), (int)(Math.Min(MaxBlocksPerSpan, _blockCount - index) * BlockSize)));
            }

            NativeMemory.Free(_allocation);
        }
    }
}
