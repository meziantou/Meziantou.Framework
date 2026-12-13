using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>
/// Finds the matches of every position of the input with a binary tree per hash of 4 bytes, and the closest match of 3 bytes
/// with a hash table. The positions are stored on 16 bits, so that the tables are small: the age of an item is the difference
/// with the current position modulo 65,536. The items older than the window are removed before their age overflows.
/// </summary>
internal sealed class DeflateMatchFinder : IDisposable
{
    /// <summary>The longest distance found. The node of a position is reused 32,768 positions later, so the distance 32,768 is not available.</summary>
    private const int MaxDistance = DeflateConstants.WindowSize - 1;

    /// <summary>The number of bytes to buffer after the positions to search, to find their longest matches.</summary>
    public const int LookAhead = DeflateConstants.MaxMatchLength;

    private const int Hash3Bits = 16;
    private const int Hash4Bits = 16;
    private const uint HashMultiplier = 0x9E3779B1;
    private const int MinInsertLength = sizeof(uint);

    /// <summary>The number of bytes of the buffer that are never filled with input, so that the matches are compared 8 bytes at a time.</summary>
    private const int Padding = sizeof(ulong);

    // The input moves in the buffer by a multiple of 65,536 bytes: the stored positions remain valid
    private const int MoveAlignment = 1 << 16;

    private readonly int _niceLength;
    private readonly int _depth;
    private readonly ushort[] _hash3 = ArrayPool<ushort>.Shared.Rent(1 << Hash3Bits);
    private readonly ushort[] _hash4 = ArrayPool<ushort>.Shared.Rent(1 << Hash4Bits);

    /// <summary>The 2 children of each position of the window: the smaller strings, then the greater ones.</summary>
    private readonly ushort[] _children = ArrayPool<ushort>.Shared.Rent(2 * DeflateConstants.WindowSize);

    private byte[] _buffer;
    private int _position;
    private int _end;

    /// <param name="segmentLength">The maximum number of positions searched at once.</param>
    /// <param name="niceLength">The length from which a match is good enough to stop the search, and to skip the positions it covers.</param>
    /// <param name="depth">The maximum number of candidates to check per position.</param>
    public DeflateMatchFinder(int segmentLength, int niceLength, int depth)
    {
        _niceLength = niceLength;
        _depth = depth;
        _buffer = ArrayPool<byte>.Shared.Rent(DeflateConstants.WindowSize + MoveAlignment + (2 * (segmentLength + LookAhead)) + Padding);
        _hash3.AsSpan().Fill(GetExpiredPosition(0));
        _hash4.AsSpan().Fill(GetExpiredPosition(0));
    }

    /// <summary>Gets the buffer that contains the input.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets the position in <see cref="Buffer"/> of the next byte to search.</summary>
    public int Position => _position;

    /// <summary>Gets the number of bytes that are not searched yet.</summary>
    public int Available => _end - _position;

    /// <summary>Appends input, discarding the data before the window when the buffer is full.</summary>
    /// <returns>The number of bytes appended.</returns>
    public int Append(ReadOnlySpan<byte> data)
    {
        var capacity = _buffer.Length - Padding;
        if (_end == capacity)
        {
            var offset = (_position - DeflateConstants.WindowSize) & ~(MoveAlignment - 1);
            if (offset > 0)
            {
                _buffer.AsSpan(offset, _end - offset).CopyTo(_buffer);
                _position -= offset;
                _end -= offset;
            }
        }

        var count = Math.Min(data.Length, capacity - _end);
        data[..count].CopyTo(_buffer.AsSpan(_end));
        _end += count;
        return count;
    }

    /// <summary>
    /// Searches the matches of the next <paramref name="length"/> positions, by increasing length, and moves after them. The
    /// matches can end after these positions. It stops earlier when <paramref name="matches"/> is full.
    /// </summary>
    /// <param name="length">The number of positions, at most <see cref="Available"/>.</param>
    /// <param name="starts">Receives the index of the first match of each position in <paramref name="matches"/>, and the number of matches.</param>
    /// <param name="matches">Receives the matches.</param>
    /// <returns>The number of positions searched.</returns>
    public int FindMatches(int length, int[] starts, DeflateMatch[] matches)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Available);
        var count = 0;
        var i = 0;

        // A position has at most one match per length
        var maxCount = matches.Length - DeflateConstants.MaxMatchLength;
        while (i < length && count <= maxCount)
        {
            starts[i++] = count;
            var available = _end - _position;
            if (available < MinInsertLength)
            {
                _position++;
                continue;
            }

            count = Insert<SearchMode>(Math.Min(_niceLength, available), matches, count);
            if (count == starts[i - 1])
                continue;

            ref var longest = ref matches[count - 1];
            if (longest.Length < _niceLength)
                continue;

            // The positions inside a long match are not worth a search
            var position = _position - 1;
            var matchLength = (int)LzmaMatchFinder.GetCommonLength(ref _buffer[position - longest.Distance - 1], ref _buffer[position], (uint)longest.Length, (uint)Math.Min(DeflateConstants.MaxMatchLength, available));
            longest = longest.WithLength(matchLength);
            for (var skipEnd = Math.Min(i + matchLength - 1, length); i < skipEnd; i++)
            {
                starts[i] = count;
                available = _end - _position;
                if (available < MinInsertLength)
                {
                    _position++;
                }
                else
                {
                    Insert<SkipMode>(Math.Min(_niceLength, available), matches, count);
                }
            }
        }

        starts[i] = count;
        return i;
    }

    /// <summary>Inserts the current position in the tables, and moves to the next one.</summary>
    /// <param name="maxLength">The length from which the strings are considered as equal, at most the number of bytes available.</param>
    /// <param name="matches">Receives the matches in the search mode.</param>
    /// <param name="count">The number of matches already in <paramref name="matches"/>.</param>
    /// <returns>The new number of matches.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Insert<TMode>(int maxLength, DeflateMatch[] matches, int count)
        where TMode : struct
    {
        unsafe
        {
            var position = _position++;
            if ((position & (DeflateConstants.WindowSize - 1)) == 0)
            {
                RemoveExpiredPositions(position);
            }

            // The positions of the tables within the window are positions of the buffer, and index the nodes of the tree
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), position);
            ref var children = ref MemoryMarshal.GetArrayDataReference(_children);
            var bytes = Unsafe.ReadUnaligned<uint>(ref cur);
            var threeBytes = BitConverter.IsLittleEndian ? bytes << 8 : bytes & 0xFFFFFF00;
            ref var hash3 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_hash3), (nint)((threeBytes * HashMultiplier) >> (32 - Hash3Bits)));
            ref var hash4 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_hash4), (nint)((bytes * HashMultiplier) >> (32 - Hash4Bits)));
            var closest = hash3;
            int candidate = hash4;
            hash3 = (ushort)position;
            hash4 = (ushort)position;

            var bestLength = DeflateConstants.MinMatchLength - 1;
            if (typeof(TMode) == typeof(SearchMode))
            {
                var distance = (int)(ushort)(position - closest - 1);
                if (distance < MaxDistance)
                {
                    var candidateBytes = Unsafe.ReadUnaligned<uint>(ref Unsafe.Subtract(ref cur, distance + 1));
                    if ((BitConverter.IsLittleEndian ? candidateBytes << 8 : candidateBytes & 0xFFFFFF00) == threeBytes)
                    {
                        bestLength = DeflateConstants.MinMatchLength;
                        matches[count++] = new DeflateMatch(bestLength, distance);
                    }
                }
            }

            // Split the tree in 2: the strings smaller than the current one, and the greater ones
            ref var smaller = ref Unsafe.Add(ref children, (position & (DeflateConstants.WindowSize - 1)) * 2);
            ref var greater = ref Unsafe.Add(ref smaller, 1);
            var smallerLength = 0;
            var greaterLength = 0;
            var depth = _depth;
            while (true)
            {
                var distance = (int)(ushort)(position - candidate - 1);
                if (distance >= MaxDistance || depth-- == 0)
                {
                    // The age of this position is out of the window as long as the node is in the window
                    smaller = greater = (ushort)(position + DeflateConstants.WindowSize);
                    return count;
                }

                ref var node = ref Unsafe.Add(ref children, (candidate & (DeflateConstants.WindowSize - 1)) * 2);
                ref var other = ref Unsafe.Subtract(ref cur, distance + 1);

                // The strings of a subtree share the prefix common to its 2 bounds
                var length = Math.Min(smallerLength, greaterLength);
                int otherByte = Unsafe.Add(ref other, length);
                int curByte = Unsafe.Add(ref cur, length);
                if (otherByte == curByte)
                {
                    length = (int)LzmaMatchFinder.GetCommonLength(ref other, ref cur, (uint)length + 1, (uint)maxLength);
                    if (typeof(TMode) == typeof(SearchMode) && length > bestLength)
                    {
                        bestLength = length;
                        matches[count++] = new DeflateMatch(length, distance);
                    }

                    if (length >= maxLength)
                    {
                        // The current position replaces the equal one
                        smaller = GetChild(node, position);
                        greater = GetChild(Unsafe.Add(ref node, 1), position);
                        return count;
                    }

                    otherByte = Unsafe.Add(ref other, length);
                    curByte = Unsafe.Add(ref cur, length);
                }

                if (otherByte < curByte)
                {
                    smaller = (ushort)candidate;
                    smaller = ref Unsafe.Add(ref node, 1);
                    candidate = smaller;
                    smallerLength = length;
                }
                else
                {
                    greater = (ushort)candidate;
                    greater = ref node;
                    candidate = greater;
                    greaterLength = length;
                }
            }
        }
    }

    /// <summary>Gets the child to copy to the node of another position: an expired one would be within the window again before that node is reused.</summary>
    private static ushort GetChild(ushort child, int position)
        => (ushort)(position - child - 1) < MaxDistance ? child : (ushort)(position + DeflateConstants.WindowSize);

    /// <summary>Removes the positions that are out of the window, every 32,768 positions: the age of the other ones does not overflow until the next time.</summary>
    private void RemoveExpiredPositions(int position)
    {
        Remove(_hash3.AsSpan(0, 1 << Hash3Bits), position);
        Remove(_hash4.AsSpan(0, 1 << Hash4Bits), position);

        static void Remove(Span<ushort> positions, int position)
        {
            var expired = GetExpiredPosition(position);
            var expiredVector = new Vector<ushort>(expired);
            var previousPosition = new Vector<ushort>((ushort)(position - 1));
            var maxDistance = new Vector<ushort>(MaxDistance);
            while (positions.Length >= Vector<ushort>.Count)
            {
                var vector = new Vector<ushort>(positions);
                Vector.ConditionalSelect(Vector.LessThan(previousPosition - vector, maxDistance), vector, expiredVector).CopyTo(positions);
                positions = positions[Vector<ushort>.Count..];
            }

            foreach (ref var item in positions)
            {
                if ((ushort)(position - item - 1) >= MaxDistance)
                {
                    item = expired;
                }
            }
        }
    }

    /// <summary>Gets a position that is out of the window for the 32,768 positions from <paramref name="position"/>.</summary>
    private static ushort GetExpiredPosition(int position) => (ushort)(position + DeflateConstants.WindowSize - 1);

    public void Dispose()
    {
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            ArrayPool<ushort>.Shared.Return(_hash3);
            ArrayPool<ushort>.Shared.Return(_hash4);
            ArrayPool<ushort>.Shared.Return(_children);
            _buffer = [];
        }
    }

    private readonly struct SearchMode;

    private readonly struct SkipMode;
}
