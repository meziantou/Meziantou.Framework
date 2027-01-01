using System.Buffers;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>Finds the matches of every position of the input. The derived classes find those of a position in their window.</summary>
internal abstract class DeflateMatchFinder : IDisposable
{
    /// <summary>The number of bytes to buffer after the positions to search, to find their longest matches.</summary>
    public const int LookAhead = DeflateConstants.MaxMatchLength;

    private const int MinInsertLength = sizeof(uint);

    /// <summary>The number of bytes of the buffer that are never filled with input, so that the matches are compared 8 bytes at a time.</summary>
    private const int Padding = sizeof(ulong);

    // The input moves in the buffer by a multiple of 65,536 bytes: the positions stored on 16 bits remain valid
    private const int MoveAlignment = 1 << 16;

    private readonly int _windowSize;
    private readonly int _maxMatchLength;
    private readonly int _niceLength;
    private readonly int _maxBufferLength;
    private byte[] _buffer = [];
    private int _position;
    private int _end;
    private bool _disposed;

    /// <param name="windowSize">The size of the window.</param>
    /// <param name="maxMatchLength">The length of the longest matches.</param>
    /// <param name="segmentLength">The maximum number of positions searched at once.</param>
    /// <param name="niceLength">The length from which a match is good enough to stop the search, and to skip the positions it covers.</param>
    protected DeflateMatchFinder(int windowSize, int maxMatchLength, int segmentLength, int niceLength)
    {
        _windowSize = windowSize;
        _maxMatchLength = maxMatchLength;
        _niceLength = Math.Min(niceLength, maxMatchLength);
        _maxBufferLength = windowSize + MoveAlignment + (2 * (segmentLength + LookAhead)) + Padding;
    }

    /// <summary>Gets the buffer that contains the input.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets the position in <see cref="Buffer"/> of the next byte to search.</summary>
    public int Position => _position;

    /// <summary>Gets the number of bytes that are not searched yet.</summary>
    public int Available => _end - _position;

    /// <summary>Creates the match finder of Deflate, or of Deflate64.</summary>
    /// <param name="deflate64">Whether to find the matches of Deflate64: its window is larger.</param>
    /// <param name="segmentLength">The maximum number of positions searched at once.</param>
    /// <param name="niceLength">The length from which a match is good enough to stop the search, and to skip the positions it covers.</param>
    /// <param name="depth">The maximum number of candidates to check per position.</param>
    public static DeflateMatchFinder Create(bool deflate64, int segmentLength, int niceLength, int depth)
    {
        if (!deflate64)
            return new DeflateWindowMatchFinder(segmentLength, niceLength, depth);

#if MEZIANTOU_FRAMEWORK_IMAGING
        throw new NotSupportedException("PNG does not use Deflate64.");
#else
        return new Deflate64WindowMatchFinder(segmentLength, niceLength, depth);
#endif
    }

    /// <summary>Appends input, growing the buffer up to its maximum length, then discarding the data before the window when it is full.</summary>
    /// <returns>The number of bytes appended.</returns>
    public int Append(ReadOnlySpan<byte> data)
    {
        var capacity = _buffer.Length - Padding;
        if (capacity - _end < data.Length && _buffer.Length < _maxBufferLength)
        {
            Grow(data.Length);
            capacity = _buffer.Length - Padding;
        }

        if (_end == capacity)
        {
            var offset = (_position - _windowSize) & ~(MoveAlignment - 1);
            if (offset > 0)
            {
                _buffer.AsSpan(offset, _end - offset).CopyTo(_buffer);
                _position -= offset;
                _end -= offset;
                OnMoved(offset);
            }
        }

        var count = Math.Min(data.Length, capacity - _end);
        data[..count].CopyTo(_buffer.AsSpan(_end));
        _end += count;
        return count;
    }

    /// <summary>Makes room for more input, up to the maximum length: a short input does not use a large buffer.</summary>
    private void Grow(int length)
    {
        var required = Math.Max((long)_end + length + Padding, 2L * _buffer.Length);
        var buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min(required, _maxBufferLength));
        _buffer.AsSpan(0, _end).CopyTo(buffer);
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
        }

        _buffer = buffer;
    }

    /// <summary>
    /// Searches the matches of the next <paramref name="length"/> positions, by increasing length, and moves after them. The
    /// matches can end after these positions. It stops earlier when <paramref name="matches"/> is full.
    /// </summary>
    /// <param name="length">The number of positions, at most <see cref="Available"/>.</param>
    /// <param name="starts">Receives the index of the first match of each position in <paramref name="matches"/>, and the number of matches.</param>
    /// <param name="matches">Receives the matches.</param>
    /// <returns>The number of positions searched.</returns>
    public abstract int FindMatches(int length, int[] starts, DeflateMatch[] matches);

    /// <summary>Implements <see cref="FindMatches(int, int[], DeflateMatch[])"/>: the type of the tables is a structure, so that the search of a position is inlined.</summary>
    protected int FindMatches<TTables>(TTables tables, int length, int[] starts, DeflateMatch[] matches)
        where TTables : struct, IDeflateMatchTables
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, Available);
        var buffer = _buffer;
        var end = _end;
        var niceLength = _niceLength;
        var position = _position;
        var count = 0;
        var i = 0;

        // A position has at most one match per length
        var maxCount = matches.Length - DeflateConstants.MaxMatchLength;
        while (i < length && count <= maxCount)
        {
            starts[i++] = count;
            var available = end - position;
            if (available < MinInsertLength)
            {
                position++;
                continue;
            }

            count = tables.Insert<SearchMode>(buffer, position++, Math.Min(niceLength, available), matches, count, repeatedDistance: 0, repeatedLength: 0);
            if (count == starts[i - 1])
                continue;

            ref var longest = ref matches[count - 1];
            if (longest.Length < niceLength)
                continue;

            // The positions inside a long match are not worth a search
            var matchPosition = position - 1;
            var matchLength = (int)CommonPrefix.GetLength(ref buffer[matchPosition - longest.Distance - 1], ref buffer[matchPosition], (uint)longest.Length, (uint)Math.Min(_maxMatchLength, available));
            longest = longest.WithLength(matchLength);

            // These positions repeat the data at the same distance: they are not compared again with them, up to the end of the repetition
            var distance = longest.Distance;
            var repeatedLength = (int)CommonPrefix.GetLength(ref buffer[matchPosition - distance - 1], ref buffer[matchPosition], (uint)matchLength, (uint)Math.Min(matchLength + niceLength, available));
            for (var skipEnd = Math.Min(i + matchLength - 1, length); i < skipEnd; i++)
            {
                starts[i] = count;
                available = end - position;
                if (available >= MinInsertLength)
                {
                    tables.Insert<SkipMode>(buffer, position, Math.Min(niceLength, available), matches, count, distance, repeatedLength - (position - matchPosition));
                }

                position++;
            }
        }

        starts[i] = count;
        _position = position;
        return i;
    }

    /// <summary>Called when the input moves to the start of the buffer.</summary>
    /// <param name="offset">The number of bytes removed, a multiple of 65,536.</param>
    protected virtual void OnMoved(int offset)
    {
    }

    /// <summary>Returns the tables to the pool.</summary>
    protected abstract void ReturnTables();

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        ReturnTables();
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
        }
    }

    /// <summary>The position is searched.</summary>
    protected readonly struct SearchMode;

    /// <summary>The position is only inserted.</summary>
    protected readonly struct SkipMode;

    /// <summary>The tables that contain the previous positions.</summary>
    protected interface IDeflateMatchTables
    {
        /// <summary>Inserts a position in the tables.</summary>
        /// <param name="buffer">The input.</param>
        /// <param name="position">The position, the one after the previous call.</param>
        /// <param name="maxLength">The length from which the strings are considered as equal, at most the number of bytes available.</param>
        /// <param name="matches">Receives the matches in the search mode.</param>
        /// <param name="count">The number of matches already in <paramref name="matches"/>.</param>
        /// <param name="repeatedDistance">In the skip mode, a distance minus 1 whose match is known.</param>
        /// <param name="repeatedLength">In the skip mode, a length that the match at <paramref name="repeatedDistance"/> has at least.</param>
        /// <returns>The new number of matches.</returns>
        int Insert<TMode>(byte[] buffer, int position, int maxLength, DeflateMatch[] matches, int count, int repeatedDistance, int repeatedLength)
            where TMode : struct;
    }
}
