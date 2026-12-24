using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The syntax elements of the tiles of a frame, in coding order, when they are written after the frame is filtered (a frame
/// with loop restoration codes the parameters of its units with its superblocks, and chooses them last).
/// </summary>
/// <remarks>
/// <para>
/// A value of the tape is an <see cref="int"/>, one of the kinds that the constants describe. A detailed picture has several
/// values per pixel, so they are stored in units of 16 bits: nearly all of them are a symbol or an equiprobable bit, which
/// take one unit.
/// </para>
/// <para>
/// The 12 high bits of a unit are half the offset of the distribution of a symbol, whose value is in the 4 low ones: a
/// distribution has 3 values at least, so two of them never have the same half offset, and the tape keeps the parity of
/// the offset and the size of each one apart. The codes that no distribution has are the ones of the short literals and of
/// the values that follow in two units.
/// </para>
/// <para>
/// The units are in chunks, so that the tape grows without a copy, which would need the old and the new buffers together.
/// </para>
/// </remarks>
internal sealed class Av1SymbolTape : IDisposable
{
    // The values that are not a symbol and its distribution (offset << 10 | size << 5 | symbol): a literal, a bit coded with
    // a probability that is not adapted, the 64x64 block whose CDEF index is written, or the start of a superblock
    // (negative: its row and its column of 4x4 blocks)
    public const int LiteralFlag = 1 << 30;
    public const int BoolFlag = 1 << 29;
    public const int CdefFlag = 1 << 28;

    private const int DistributionCount = (Av1CdfLayout.TotalLength + 1) / 2;
    private const int MaxShortLiteralLength = 4;
    private const int LiteralCode = DistributionCount;
    private const int LongCode = LiteralCode + MaxShortLiteralLength;

    private const int FirstChunkLength = 1 << 16;
    private const int MaxChunkLength = 1 << 22;

    private readonly AllocationScope _scope;
    private readonly List<Av1PooledArray<ushort>> _chunks = [];

    // For each half offset, the parity of the offset and the size of its distribution, or 0 before its first symbol
    private readonly byte[] _distributions = new byte[DistributionCount];
    private Av1PooledArray<ushort>? _chunk;
    private int _chunkIndex = -1;
    private int _position;
    private long _chunkStart;

    public Av1SymbolTape(AllocationScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Debug.Assert(LongCode < 1 << 12);
        _scope = scope;
    }

    /// <summary>Gets the position of the end of the tape, for <see cref="Read"/>.</summary>
    public long Position => _chunkStart + _position;

    /// <summary>Empties the tape, which keeps its buffers for the next frame.</summary>
    public void Reset()
    {
        _chunk = null;
        _chunkIndex = -1;
        _position = 0;
        _chunkStart = 0;
    }

    /// <summary>Appends <paramref name="symbol"/>, coded with the distribution of <paramref name="size"/> values at <paramref name="offset"/>.</summary>
    /// <exception cref="ImageResourceLimitException">The tape exceeds the live-allocation limit.</exception>
    public void AppendSymbol(int offset, int size, int symbol)
    {
        Debug.Assert((uint)offset < Av1CdfLayout.TotalLength && size is > 2 and < 32 && (uint)symbol < 16);
        ref var distribution = ref _distributions[offset >> 1];
        var value = (byte)(((offset & 1) << 5) | size);
        if (distribution != value)
        {
            Debug.Assert(distribution is 0, "Two distributions have the same half offset.");
            distribution = value;
        }

        AppendUnit((offset >> 1 << 4) | symbol);
    }

    /// <summary>Appends an unsigned number of <paramref name="count"/> equiprobable bits.</summary>
    /// <exception cref="ImageResourceLimitException">The tape exceeds the live-allocation limit.</exception>
    public void AppendLiteral(int value, int count)
    {
        Debug.Assert(count is > 0 and <= 24 && (uint)value < 1u << count);
        if (count <= MaxShortLiteralLength)
        {
            AppendUnit(((LiteralCode + count - 1) << 4) | value);
        }
        else
        {
            AppendLong(LiteralFlag | (count << 24) | value);
        }
    }

    /// <summary>Appends a bit coded with a probability that is not adapted: <paramref name="first"/> is the first value of its distribution, 32768 at most.</summary>
    /// <exception cref="ImageResourceLimitException">The tape exceeds the live-allocation limit.</exception>
    public void AppendBool(ushort first, bool value) => AppendLong(BoolFlag | (first << 1) | (value ? 1 : 0));

    /// <summary>Appends the CDEF index of a 64x64 block, which is chosen later.</summary>
    /// <exception cref="ImageResourceLimitException">The tape exceeds the live-allocation limit.</exception>
    public void AppendCdef(int index) => AppendLong(CdefFlag | index);

    /// <summary>Appends the start of a superblock.</summary>
    /// <exception cref="ImageResourceLimitException">The tape exceeds the live-allocation limit.</exception>
    public void AppendSuperblock(int miRow, int miCol) => AppendLong(int.MinValue | (miRow << 15) | miCol);

    /// <summary>Gets the values from the position <paramref name="start"/> to the position <paramref name="end"/>.</summary>
    public Reader Read(long start, long end) => new(this, start, end);

    public void Dispose()
    {
        Reset();
        foreach (var chunk in _chunks)
        {
            chunk.Dispose();
        }

        _chunks.Clear();
    }

    private void AppendLong(int value)
    {
        AppendUnit(LongCode << 4);
        AppendUnit(value & 0xFFFF);
        AppendUnit((value >> 16) & 0xFFFF);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void AppendUnit(int unit)
    {
        var chunk = _chunk;
        if (chunk is null || _position == chunk.Length)
            chunk = MoveToNextChunk();

        chunk.Span[_position++] = (ushort)unit;
    }

    private Av1PooledArray<ushort> MoveToNextChunk()
    {
        // Each chunk is as long as the ones before it together, up to the longest one
        var start = Position;
        if (_chunkIndex + 1 == _chunks.Count)
            _chunks.Add(Av1PooledArray<ushort>.Rent(_scope, Math.Clamp(start, FirstChunkLength, MaxChunkLength), clear: false, AllocationKind.Temporary));

        _chunkStart = start;
        _position = 0;
        _chunk = _chunks[++_chunkIndex];
        return _chunk;
    }

    /// <summary>Reads the values of a part of a tape in order.</summary>
    public ref struct Reader
    {
        private readonly Av1SymbolTape _tape;
        private ReadOnlySpan<ushort> _units;
        private int _position;
        private int _nextChunk;
        private long _remaining;

        internal Reader(Av1SymbolTape tape, long start, long end)
        {
            _tape = tape;
            _remaining = end - start;
            while (_nextChunk < tape._chunks.Count && start >= tape._chunks[_nextChunk].Length)
            {
                start -= tape._chunks[_nextChunk].Length;
                _nextChunk++;
            }

            if (_remaining > 0)
            {
                _units = tape._chunks[_nextChunk++].Span;
                _position = (int)start;
            }
        }

        /// <summary>Reads the next value; returns <see langword="false"/> at the end.</summary>
        public bool TryRead(out int value)
        {
            if (_remaining <= 0)
            {
                value = 0;
                return false;
            }

            int unit = ReadUnit();
            var code = unit >> 4;
            if (code < DistributionCount)
            {
                var distribution = _tape._distributions[code];
                value = (((code << 1) | (distribution >> 5)) << 10) | ((distribution & 0x1F) << 5) | (unit & 0xF);
            }
            else if (code < LongCode)
            {
                value = LiteralFlag | ((code - LiteralCode + 1) << 24) | (unit & 0xF);
            }
            else
            {
                value = ReadUnit();
                value |= ReadUnit() << 16;
            }

            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private ushort ReadUnit()
        {
            if (_position == _units.Length)
            {
                _units = _tape._chunks[_nextChunk++].Span;
                _position = 0;
            }

            _remaining--;
            return _units[_position++];
        }
    }
}
