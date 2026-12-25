// A port of the match finders of the LZMA SDK (LzFind.c) by Igor Pavlov, which is in the public domain.
using System.Buffers;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Meziantou.Framework.Compression.Internals.Lzma;

/// <summary>
/// The HC4, HC5 and BT4 match finders of the LZMA SDK. The input is appended to a buffer that keeps the dictionary before the
/// current position; positions in the hash tables are absolute, and are normalized before they overflow.
/// </summary>
internal sealed class LzmaMatchFinder : IDisposable
{
    private const int Hash4Shift = 5;
    private const int Hash5Shift = 10;
    private const int Hash2Size = 1 << 10;
    private const int Hash3Size = 1 << 16;
    private const int Fix3HashSize = Hash2Size;
    private const int Fix4HashSize = Hash2Size + Hash3Size;

    /// <summary>The number of bytes of the buffer that are never filled with input, so that the matches are compared 8 bytes at a time.</summary>
    private const int Padding = sizeof(ulong);

    /// <summary>The positions are normalized before they reach this value.</summary>
    public const uint NormalizeLimit = 0xFFFF_FFF0u;
    private const uint NormalizeMask = ~((1u << 10) - 1);

    private static readonly uint[] CrcTable = CreateCrcTable();

    /// <summary>
    /// The largest size, in bytes, of the arrays rented from the shared pool. The pool rounds the lengths up to a power of two
    /// and keeps the arrays: the larger ones are allocated with their exact length, and the encoders reuse them.
    /// </summary>
    private const int MaxPooledSize = 1 << 20;

    /// <summary>The number of items of the tables of the hashes of 2 and 3 bytes (see <see cref="FindTreeMatches"/>).</summary>
    public const int SmallHashesLength = Fix4HashSize;

    private readonly uint _cutValue;
    private readonly int _matchMaxLength;
    private readonly bool _binaryTree;
    private readonly uint _numHashBytes;
    private readonly int _keepBefore;
    private LzmaMatchFinderThread? _producer;
    private uint[] _hash = [];
    private int _hashLength;
    private uint[] _son = [];
    private int _sonLength;
    private uint _hashMask;
    private uint _cyclicBufferSize;
    private int _keepSizeBefore;
    private byte[] _buffer = [];
    private int _bufferPosition;
    private int _streamEnd;
    private uint _position;
    private uint _cyclicBufferPosition;

    /// <summary>
    /// The number of input bytes a position needs to be inserted in the tables. The nodes of the binary tree are sorted by their
    /// bytes up to the longest match: a position whose next bytes are not all known would be inserted at the wrong place. Once
    /// the input ends, the bytes that are missing are never compared.
    /// </summary>
    private uint _minInsertLength;
    private bool _inputEnded;

    /// <summary>
    /// The number of positions before <see cref="_bufferPosition"/> that are not in the tables, as they did not have enough
    /// input after them. <see cref="_position"/> and <see cref="_cyclicBufferPosition"/> are the ones of the first of them.
    /// </summary>
    private int _pendingCount;

    /// <summary>The number of positions that the tree keeps in addition to the dictionary: 0, unless several threads insert positions (see <see cref="FindTreeMatches"/>).</summary>
    private int _treeSlack;

    /// <param name="dictionarySize">The size of the history.</param>
    /// <param name="keepBefore">The number of bytes to keep before the current position in addition to the dictionary.</param>
    /// <param name="matchMaxLength">The longest match to look for (the nice length).</param>
    /// <param name="cutValue">The maximum number of candidates to check per position.</param>
    /// <param name="kind">The match finder.</param>
    /// <param name="producer">The thread that finds the matches of the same input, or <see langword="null"/> to find them here.</param>
    /// <param name="maxInputLength">The maximum length of the input, or -1 when it is not known.</param>
    /// <param name="treeSlack">The number of positions that the tree keeps in addition to the dictionary.</param>
    public LzmaMatchFinder(int dictionarySize, int keepBefore, int matchMaxLength, int cutValue, LzmaMatchFinderKind kind, LzmaMatchFinderThread? producer = null, long maxInputLength = -1, int treeSlack = 0)
    {
        _treeSlack = treeSlack;
        _binaryTree = kind is LzmaMatchFinderKind.BinaryTree4;
        _numHashBytes = GetHashByteCount(kind);
        _matchMaxLength = matchMaxLength;
        _cutValue = (uint)cutValue;
        _keepBefore = keepBefore;
        _producer = producer;

        dictionarySize = Math.Min(dictionarySize, GetMaxDictionarySize(kind));
        if (producer is null)
        {
            // The items of the tree and of the chains do not need to be cleared: only the items of the hash tables lead to them
            var hashLength = GetHashLength(dictionarySize, _numHashBytes);
            _hash = CreateArray<uint>(hashLength);
            _son = CreateArray<uint>(GetSonLength(dictionarySize + treeSlack, _binaryTree));
        }

        _buffer = CreateArray<byte>(GetBufferLength(dictionarySize, keepBefore, maxInputLength));
        Initialize(dictionarySize);
    }

    /// <summary>Creates the match finder of the settings of an encoder.</summary>
    public static LzmaMatchFinder Create(LzmaEncoderSettings settings, int dictionarySize, int keepBefore, LzmaMatchFinderThread? producer = null, long maxInputLength = -1, int treeSlack = 0)
    {
        var depth = settings.Depth;
        if (depth == 0)
        {
            depth = settings.MatchFinder is LzmaMatchFinderKind.BinaryTree4 ? 16 + (settings.NiceLength / 2) : 4 + (settings.NiceLength / 4);
        }

        return new LzmaMatchFinder(dictionarySize, keepBefore, settings.NiceLength, depth, settings.MatchFinder, producer, maxInputLength, treeSlack);
    }

    /// <summary>Gets the number of bytes of the tables that a match finder allocates.</summary>
    public static long GetTablesMemoryUsage(LzmaMatchFinderKind kind, int dictionarySize)
    {
        dictionarySize = Math.Min(dictionarySize, GetMaxDictionarySize(kind));
        return GetArraySize((long)GetHashLength(dictionarySize, GetHashByteCount(kind)) * sizeof(uint)) +
            GetArraySize((long)GetSonLength(dictionarySize, kind is LzmaMatchFinderKind.BinaryTree4) * sizeof(uint));
    }

    /// <summary>Gets the number of bytes of the buffer that a match finder allocates.</summary>
    public static long GetBufferMemoryUsage(LzmaMatchFinderKind kind, int dictionarySize, int keepBefore, long maxInputLength) =>
        GetArraySize(GetBufferLength(Math.Min(dictionarySize, GetMaxDictionarySize(kind)), keepBefore, maxInputLength));

    /// <summary>Gets the largest dictionary of a match finder: the binary tree stores two links per position of the dictionary, and arrays are limited to 2 GB.</summary>
    public static int GetMaxDictionarySize(LzmaMatchFinderKind kind) => (kind is LzmaMatchFinderKind.BinaryTree4 ? Array.MaxLength / 2 : Array.MaxLength) - 1;

    private static uint GetHashByteCount(LzmaMatchFinderKind kind) => kind is LzmaMatchFinderKind.HashChain5 ? 5u : 4u;

    private static int GetHashLength(int dictionarySize, uint numHashBytes) => (int)GetHashMask(dictionarySize, numHashBytes) + 1 + Fix4HashSize;

    /// <summary>Gets a value indicating whether a binary tree can have a number of positions in addition to a dictionary.</summary>
    public static bool SupportsTreeSlack(int dictionarySize, int treeSlack) => Math.Min(dictionarySize, GetMaxDictionarySize(LzmaMatchFinderKind.BinaryTree4)) <= GetMaxDictionarySize(LzmaMatchFinderKind.BinaryTree4) - treeSlack;

    private static int GetSonLength(int dictionarySize, bool binaryTree) => (dictionarySize + 1) * (binaryTree ? 2 : 1);

    private static int GetBufferLength(int dictionarySize, int keepBefore, long maxInputLength)
    {
        var reserve = (dictionarySize / 2) + (1 << 19);
        var length = Math.Min((long)dictionarySize + keepBefore + 1 + LzmaEncoder.LookAhead + reserve + Padding, Array.MaxLength);
        return (int)(maxInputLength >= 0 ? Math.Min(length, maxInputLength + Padding) : length);
    }

    private static uint GetHashMask(int dictionarySize, uint numHashBytes)
    {
        var hs = (uint)dictionarySize - 1;
        hs |= hs >> 1;
        hs |= hs >> 2;
        hs |= hs >> 4;
        hs |= hs >> 8;
        hs >>= 1;
        hs |= 0xFFFF;
        if (hs > (1 << 24))
        {
            hs >>= 1;
        }

        if (numHashBytes == 5)
        {
            hs |= (256 << Hash5Shift) - 1;
        }

        return hs;
    }

    private static T[] CreateArray<T>(int length)
        where T : unmanaged
    {
        // The items are read after they are written, or cleared
        return (long)length * Unsafe.SizeOf<T>() <= MaxPooledSize ? ArrayPool<T>.Shared.Rent(length) : unsafe(GC.AllocateUninitializedArray<T>(length));
    }

    private static void ReleaseArray<T>(ref T[] array)
        where T : unmanaged
    {
        // MaxPooledSize is a power of two, so the rented arrays are not larger
        if (array.Length > 0 && (long)array.Length * Unsafe.SizeOf<T>() <= MaxPooledSize)
        {
            ArrayPool<T>.Shared.Return(array);
        }

        array = [];
    }

    private static long GetArraySize(long size) => size <= MaxPooledSize ? (long)BitOperations.RoundUpToPowerOf2((ulong)size) : size;

    /// <summary>Prepares the match finder for another input: it finds the same matches as a new match finder.</summary>
    /// <returns><see langword="false"/> when the tables or the buffer are too small.</returns>
    public bool TryReset(int dictionarySize, LzmaMatchFinderThread? producer, long maxInputLength, int treeSlack = 0)
    {
        dictionarySize = Math.Min(dictionarySize, GetMaxDictionarySize(_binaryTree ? LzmaMatchFinderKind.BinaryTree4 : LzmaMatchFinderKind.HashChain4));
        if (_producer is null != producer is null || _buffer.Length < GetBufferLength(dictionarySize, _keepBefore, maxInputLength))
            return false;

        if (producer is null && (_hash.Length < GetHashLength(dictionarySize, _numHashBytes) || _son.Length < GetSonLength(dictionarySize + treeSlack, _binaryTree)))
            return false;

        _treeSlack = treeSlack;
        _producer = producer;
        Initialize(dictionarySize);
        return true;
    }

    private void Initialize(int dictionarySize)
    {
        _cyclicBufferSize = (uint)dictionarySize + 1;
        _hashMask = GetHashMask(dictionarySize, _numHashBytes);
        if (_producer is null)
        {
            _hashLength = GetHashLength(dictionarySize, _numHashBytes);
            _sonLength = GetSonLength(dictionarySize + _treeSlack, _binaryTree);
            Array.Clear(_hash, 0, _hashLength);
        }

        _keepSizeBefore = dictionarySize + _keepBefore + 1;
        _bufferPosition = 0;
        _streamEnd = 0;
        _position = _cyclicBufferSize;
        _cyclicBufferPosition = 0;
        _minInsertLength = _binaryTree ? (uint)_matchMaxLength : _numHashBytes;
        _pendingCount = 0;
        _inputEnded = false;
    }

    /// <summary>Gets the buffer that contains the input.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets the position of the current byte in <see cref="Buffer"/>.</summary>
    public int BufferPosition => _bufferPosition;

    /// <summary>Gets the number of input bytes after the current position.</summary>
    public int Available => _streamEnd - _bufferPosition;

    /// <summary>Gets the end of the input in <see cref="Buffer"/>.</summary>
    public int BufferEnd => _streamEnd;

    /// <summary>Gets the dictionary size of the match finder.</summary>
    public int DictionarySize => (int)_cyclicBufferSize - 1;

    /// <summary>Appends input after the data of the buffer, discarding the data that is no longer needed when the buffer is full.</summary>
    /// <returns>The number of bytes appended: 0 when the buffer is full of data that is still needed.</returns>
    public int Append(ReadOnlySpan<byte> data)
    {
        var capacity = _buffer.Length - Padding;
        if (_streamEnd == capacity)
        {
            var offset = _bufferPosition - _pendingCount - _keepSizeBefore;
            if (offset > 0)
            {
                _buffer.AsSpan(offset, _streamEnd - offset).CopyTo(_buffer);
                _bufferPosition -= offset;
                _streamEnd -= offset;
            }
        }

        var count = Math.Min(data.Length, capacity - _streamEnd);
        data[..count].CopyTo(_buffer.AsSpan(_streamEnd));
        _streamEnd += count;
        InsertPendingPositions();
        return count;
    }

    /// <summary>Ends the input: the last positions are inserted in the tables although less than the longest match follows them.</summary>
    public void EndInput()
    {
        _inputEnded = true;
        _minInsertLength = _numHashBytes;
        InsertPendingPositions();
    }

    /// <summary>Inserts in the tables the positions that now have enough input after them.</summary>
    private void InsertPendingPositions()
    {
        var count = _pendingCount;
        if (count != 0)
        {
            _pendingCount = 0;
            _bufferPosition -= count;
            Skip((uint)count);
        }
    }

    /// <summary>Finds the matches at the current position, then moves to the next position.</summary>
    /// <param name="distances">Receives the pairs (length, distance - 1), by increasing length.</param>
    /// <returns>The number of values written to <paramref name="distances"/> (twice the number of matches).</returns>
    public int GetMatches(uint[] distances)
    {
        if (_producer is not null)
        {
            _bufferPosition++;
            return _producer.GetMatches(distances);
        }

        unsafe
        {
            var lenLimit = (uint)Math.Min(_streamEnd - _bufferPosition, _matchMaxLength);
            if (lenLimit < _minInsertLength)
                return GetMatchesWithoutInserting(lenLimit, distances);

            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            ref var hash = ref MemoryMarshal.GetArrayDataReference(_hash);
            var hashValue = GetHashes(ref cur, out var hash2Value, out var hash3Value);
            ref var hash2 = ref Unsafe.Add(ref hash, (nint)hash2Value);
            ref var hash3 = ref Unsafe.Add(ref hash, (nint)(Fix3HashSize + hash3Value));
            ref var hash4 = ref Unsafe.Add(ref hash, (nint)(Fix4HashSize + hashValue));

            var pos = _position;
            var head2 = hash2;
            var head3 = hash3;
            var head4 = hash4;
            hash2 = pos;
            hash3 = pos;
            hash4 = pos;
            return GetMatchesFromHeads(lenLimit, head2, head3, head4, distances, 0);
        }
    }

    /// <summary>
    /// Finds the matches at the current position, which does not have enough input after it to be inserted in the tables, then
    /// moves to the next position. The tables do not change, and they do not have the pending positions.
    /// </summary>
    private int GetMatchesWithoutInserting(uint lenLimit, uint[] distances)
    {
        var count = 0;
        var pendingCount = (uint)_pendingCount;
        if (lenLimit >= _numHashBytes && !_inputEnded && NormalizeLimit - _position > pendingCount)
        {
            unsafe
            {
                ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
                var hashValue = GetHashes(ref cur, out var hash2Value, out var hash3Value);
                var pos = _position + pendingCount;
                var delta2 = pos - _hash[hash2Value];
                var delta3 = pos - _hash[Fix3HashSize + hash3Value];
                uint maxLen = 1;
                if (delta2 < _cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta2) == cur)
                {
                    maxLen = GetCommonLength(ref Unsafe.Subtract(ref cur, (nint)delta2), ref cur, 2, lenLimit);
                    distances[count++] = maxLen;
                    distances[count++] = delta2 - 1;
                }

                if (delta2 != delta3 && delta3 < _cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta3) == cur)
                {
                    var len = GetCommonLength(ref Unsafe.Subtract(ref cur, (nint)delta3), ref cur, 3, lenLimit);
                    if (len > maxLen)
                    {
                        maxLen = len;
                        distances[count++] = len;
                        distances[count++] = delta3 - 1;
                    }
                }

                if (maxLen < lenLimit)
                {
                    count = SearchBinaryTree(lenLimit, _hash[Fix4HashSize + hashValue], distances, count, Math.Max(maxLen, _numHashBytes - 1));
                }
            }
        }

        MovePendingPosition();
        return count;
    }

    /// <summary>As <see cref="InsertInTree"/>, without inserting the position, which follows the pending positions.</summary>
    private int SearchBinaryTree(uint lenLimit, uint curMatch, uint[] distances, int offset, uint maxLen)
    {
        unsafe
        {
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            var pendingCount = (uint)_pendingCount;
            uint len0 = 0;
            uint len1 = 0;
            for (var cutValue = _cutValue; cutValue != 0; cutValue--)
            {
                // The distance from the first pending position gives the pair of the tree
                var delta = _position + pendingCount - curMatch;
                if (delta >= _cyclicBufferSize)
                    break;

                var treeDelta = delta - pendingCount;
                var pair = (_cyclicBufferPosition - treeDelta + (treeDelta > _cyclicBufferPosition ? _cyclicBufferSize : 0)) << 1;
                ref var candidate = ref Unsafe.Subtract(ref cur, (nint)delta);
                var len = GetCommonLength(ref candidate, ref cur, Math.Min(len0, len1), lenLimit);
                if (maxLen < len)
                {
                    maxLen = len;
                    distances[offset++] = len;
                    distances[offset++] = delta - 1;
                }

                if (len == lenLimit)
                    break;

                if (Unsafe.Add(ref candidate, (nint)len) < Unsafe.Add(ref cur, (nint)len))
                {
                    curMatch = _son[pair + 1];
                    len1 = len;
                }
                else
                {
                    curMatch = _son[pair];
                    len0 = len;
                }
            }

            return offset;
        }
    }

    /// <summary>Finds the matches at the current position from the heads of the hash tables, then moves to the next position.</summary>
    /// <returns>The index, in <paramref name="distances"/>, that follows the last match.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int GetMatchesFromHeads(uint lenLimit, uint head2, uint head3, uint curMatch, uint[] distances, int start)
    {
        unsafe
        {
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            var pos = _position;
            var offset = start;
            var maxLen = Math.Max(GetShortMatches(ref cur, pos, _cyclicBufferSize, lenLimit, head2, head3, distances, ref offset), _numHashBytes - 1);
            if (_binaryTree)
            {
                offset = InsertInTree(ref MemoryMarshal.GetArrayDataReference(_son), ref cur, pos, _cyclicBufferPosition, _cyclicBufferSize, _cyclicBufferSize, _cutValue, lenLimit, curMatch, distances, offset, maxLen);
            }
            else if (maxLen == lenLimit)
            {
                // The chain has no longer match
                _son[_cyclicBufferPosition] = curMatch;
            }
            else
            {
                offset = GetMatchesSpecHashChain(lenLimit, curMatch, distances, offset, maxLen);
            }

            MovePosition();
            return offset;
        }
    }

    /// <summary>
    /// Finds the matches of a position from the previous positions with the same hash of 2 and 3 bytes, and moves
    /// <paramref name="offset"/> after them.
    /// </summary>
    /// <returns>The length of the longest match, or 1 when there is none.</returns>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint GetShortMatches(ref byte cur, uint pos, uint cyclicBufferSize, uint lenLimit, uint head2, uint head3, uint[] distances, ref int offset)
    {
        unsafe
        {
            var delta2 = pos - head2;
            var delta3 = pos - head3;
            uint maxLen = 1;
            if (delta2 < cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta2) == cur)
            {
                distances[offset] = maxLen = 2;
                distances[offset + 1] = delta2 - 1;
                offset += 2;
            }

            if (delta2 != delta3 && delta3 < cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta3) == cur)
            {
                maxLen = 3;
                distances[offset + 1] = delta3 - 1;
                offset += 2;
                delta2 = delta3;
            }

            if (maxLen != 1)
            {
                maxLen = GetCommonLength(ref Unsafe.Subtract(ref cur, (nint)delta2), ref cur, maxLen, lenLimit);
                distances[offset - 2] = maxLen;
            }

            return maxLen;
        }
    }

    /// <summary>Inserts the next <paramref name="count"/> positions in the hash tables without returning their matches.</summary>
    public void Skip(uint count)
    {
        if (_producer is not null)
        {
            _bufferPosition += (int)count;
            _producer.Skip(count);
            return;
        }

        if (!_binaryTree && SkipHashChain(count))
            return;

        unsafe
        {
            ref var buffer = ref MemoryMarshal.GetArrayDataReference(_buffer);
            ref var hash = ref MemoryMarshal.GetArrayDataReference(_hash);
            do
            {
                var lenLimit = (uint)Math.Min(_streamEnd - _bufferPosition, _matchMaxLength);
                if (lenLimit < _minInsertLength)
                {
                    MovePendingPosition();
                }
                else
                {
                    var hashValue = GetHashes(ref Unsafe.Add(ref buffer, (nint)(uint)_bufferPosition), out var hash2Value, out var hash3Value);
                    var pos = _position;
                    ref var hash4 = ref Unsafe.Add(ref hash, (nint)(Fix4HashSize + hashValue));
                    var curMatch = hash4;
                    Unsafe.Add(ref hash, (nint)hash2Value) = pos;
                    Unsafe.Add(ref hash, (nint)(Fix3HashSize + hash3Value)) = pos;
                    hash4 = pos;
                    if (_binaryTree)
                    {
                        SkipMatchesSpec(lenLimit, curMatch);
                    }
                    else
                    {
                        _son[_cyclicBufferPosition] = curMatch;
                    }

                    MovePosition();
                }
            }
            while (--count != 0);
        }
    }

    /// <summary>Inserts positions in the hash chains, with the position in local variables.</summary>
    /// <returns><see langword="false"/>, without inserting the positions, near the end of the input, of the cyclic buffer, or of the range of the positions.</returns>
    private bool SkipHashChain(uint count)
    {
        var bufferPosition = _bufferPosition;
        var cyclicBufferPosition = _cyclicBufferPosition;
        var pos = _position;
        if (_streamEnd - bufferPosition < (long)count + _numHashBytes || count >= _cyclicBufferSize - cyclicBufferPosition || count >= NormalizeLimit - pos)
            return false;

        _bufferPosition = bufferPosition + (int)count;
        _cyclicBufferPosition = cyclicBufferPosition + count;
        _position = pos + count;
        unsafe
        {
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)bufferPosition);
            ref var son = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_son), (nint)cyclicBufferPosition);
            ref var hash = ref MemoryMarshal.GetArrayDataReference(_hash);
            do
            {
                var hashValue = GetHashes(ref cur, out var hash2Value, out var hash3Value);
                ref var hash4 = ref Unsafe.Add(ref hash, (nint)(Fix4HashSize + hashValue));
                son = hash4;
                Unsafe.Add(ref hash, (nint)hash2Value) = pos;
                Unsafe.Add(ref hash, (nint)(Fix3HashSize + hash3Value)) = pos;
                hash4 = pos;
                pos++;
                cur = ref Unsafe.Add(ref cur, 1);
                son = ref Unsafe.Add(ref son, 1);
            }
            while (--count != 0);
        }

        return true;
    }

    /// <summary>Gets the indices in the hash tables of the 2, the 3, and the 4 or 5 bytes at a position. They are within the tables.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private uint GetHashes(ref byte cur, out uint hash2Value, out uint hash3Value)
    {
        unsafe
        {
            ref var crc = ref MemoryMarshal.GetArrayDataReference(CrcTable);
            var temp = Unsafe.Add(ref crc, (nint)cur) ^ Unsafe.Add(ref cur, 1);
            hash2Value = temp & (Hash2Size - 1);
            temp ^= (uint)Unsafe.Add(ref cur, 2) << 8;
            hash3Value = temp & (Hash3Size - 1);
            temp ^= Unsafe.Add(ref crc, (nint)Unsafe.Add(ref cur, 3)) << Hash4Shift;
            if (_numHashBytes == 5)
            {
                temp ^= Unsafe.Add(ref crc, (nint)Unsafe.Add(ref cur, 4)) << Hash5Shift;
            }

            return temp & _hashMask;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private void MovePosition()
    {
        _bufferPosition++;
        if (++_cyclicBufferPosition == _cyclicBufferSize)
        {
            _cyclicBufferPosition = 0;
        }

        if (++_position == NormalizeLimit)
        {
            Normalize();
        }
    }

    /// <summary>Moves to the next position without inserting the current one, which does not have enough input after it.</summary>
    private void MovePendingPosition()
    {
        if (_inputEnded)
        {
            MovePosition();
        }
        else
        {
            _bufferPosition++;
            _pendingCount++;
        }
    }

    /// <summary>Subtracts the same value from all the positions. The ones that are too far become 0.</summary>
    /// <returns>The value.</returns>
    private uint Normalize()
    {
        var subValue = (_position - _cyclicBufferSize) & NormalizeMask;
        NormalizeItems(_hash.AsSpan(0, _hashLength), subValue);
        NormalizeItems(_son.AsSpan(0, _sonLength), subValue);
        _position -= subValue;
        return subValue;
    }

    /// <summary>Subtracts a value from the positions of a table.</summary>
    public static void NormalizeItems(Span<uint> items, uint subValue)
    {
        for (var i = 0; i < items.Length; i++)
        {
            var value = items[i];
            items[i] = value <= subValue ? 0 : value - subValue;
        }
    }

    private int GetMatchesSpecHashChain(uint lenLimit, uint curMatch, uint[] distances, int offset, uint maxLen)
    {
        unsafe
        {
            ref var son = ref MemoryMarshal.GetArrayDataReference(_son);
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            var pos = _position;
            var cyclicBufferPos = _cyclicBufferPosition;
            var cyclicBufferSize = _cyclicBufferSize;
            var cutValue = _cutValue;
            Unsafe.Add(ref son, (nint)cyclicBufferPos) = curMatch;
            var nextByte = Unsafe.Add(ref cur, (nint)maxLen);
            while (true)
            {
                var delta = pos - curMatch;
                if (cutValue-- == 0 || delta >= cyclicBufferSize)
                    return offset;

                // A distance smaller than the size of the dictionary is a position of the buffer, and an item of the chain
                ref var candidate = ref Unsafe.Subtract(ref cur, (nint)delta);
                curMatch = Unsafe.Add(ref son, (nint)(cyclicBufferPos - delta + (delta > cyclicBufferPos ? cyclicBufferSize : 0)));
                if (Unsafe.Add(ref candidate, (nint)maxLen) == nextByte)
                {
                    var len = GetCommonLength(ref candidate, ref cur, 0, lenLimit);
                    if (maxLen < len)
                    {
                        distances[offset++] = maxLen = len;
                        distances[offset++] = delta - 1;
                        if (len == lenLimit)
                            return offset;

                        nextByte = Unsafe.Add(ref cur, (nint)maxLen);
                    }
                }
            }
        }
    }

    /// <summary>Moves after positions that <see cref="FindTreeMatches"/> inserted.</summary>
    public void MovePositions(int count)
    {
        _bufferPosition += count;
        _position += (uint)count;
        _cyclicBufferPosition = (uint)((_cyclicBufferPosition + (ulong)(uint)count) % TreeSize);
    }

    /// <summary>
    /// Normalizes the positions when there are less than <paramref name="count"/> of them before <paramref name="limit"/>. The
    /// caller normalizes the tables it gives to <see cref="FindTreeMatches"/> with <see cref="NormalizeItems"/>.
    /// </summary>
    /// <returns>The value subtracted from the positions, or 0.</returns>
    public uint NormalizeBefore(int count, uint limit)
    {
        if (limit - _position > (uint)count)
            return 0;

        return Normalize();
    }

    /// <summary>The number of positions of the tree.</summary>
    private uint TreeSize => _cyclicBufferSize + (uint)_treeSlack;

    /// <summary>
    /// Finds the matches of positions, as <see cref="GetMatches"/>, for the ones whose binary tree belongs to a thread, without
    /// moving the current position. The threads can call it at the same time, for different positions: a hash of 4 bytes has its
    /// own item in the hash table and its own tree, and all its positions belong to the same thread. The distance between the
    /// positions of the threads must not exceed the slack of the tree: a thread would write over an item that another one reads.
    /// </summary>
    /// <param name="offset">The index of the first position, after the current one. The previous ones are already inserted by this thread.</param>
    /// <param name="count">The number of positions: the input after them is known up to the longest match, or ends.</param>
    /// <param name="thread">The index of the thread.</param>
    /// <param name="threadCount">The number of threads.</param>
    /// <param name="smallHashes">The tables of the hashes of 2 and 3 bytes of this thread, which have all the positions.</param>
    /// <param name="heads">A buffer of 4 items per position.</param>
    /// <param name="threads">Receives the thread of each position, from the first thread only.</param>
    /// <param name="distances">Receives, for each position of the thread, the number of values, then the pairs (length, distance - 1).</param>
    /// <param name="length">The number of values of <paramref name="distances"/>, which has enough space for <see cref="MaxValuesPerPosition"/> values per position.</param>
    /// <returns>The new number of values of <paramref name="distances"/>.</returns>
    public int FindTreeMatches(int offset, int count, int thread, int threadCount, uint[] smallHashes, uint[] heads, Span<byte> threads, uint[] distances, int length)
    {
        Debug.Assert(_binaryTree && _numHashBytes is 4);
        Debug.Assert(smallHashes.Length >= SmallHashesLength && heads.Length >= count * 4 && distances.Length - length >= count * MaxValuesPerPosition);
        var available = _streamEnd - _bufferPosition - offset;

        // The last positions do not have enough bytes for a hash
        var hashCount = Math.Clamp(available - (int)_numHashBytes + 1, 0, count);
        unsafe
        {
            ref var hash2Table = ref MemoryMarshal.GetArrayDataReference(smallHashes);
            ref var hash3Table = ref Unsafe.Add(ref hash2Table, (nint)Fix3HashSize);
            ref var hash4Table = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_hash), (nint)Fix4HashSize);
            ref var buffer = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)(_bufferPosition + offset));
            ref var firstHead = ref MemoryMarshal.GetArrayDataReference(heads);
            var firstPosition = _position + (uint)offset;
            nint ownCount = 0;
            for (var i = 0; i < hashCount; i++)
            {
                var hashValue = GetHashes(ref Unsafe.Add(ref buffer, (nint)i), out var hash2Value, out var hash3Value);
                ref var hash2 = ref Unsafe.Add(ref hash2Table, (nint)hash2Value);
                ref var hash3 = ref Unsafe.Add(ref hash3Table, (nint)hash3Value);
                var pos = firstPosition + (uint)i;

                // The threads use different cache lines of the hash table
                var owner = (((hashValue >> 6) & 0x3FF) * (uint)threadCount) >> 10;
                if (thread is 0)
                {
                    threads[i] = (byte)owner;
                }

                if (owner == (uint)thread)
                {
                    ref var hash4 = ref Unsafe.Add(ref hash4Table, (nint)hashValue);
                    ref var head = ref Unsafe.Add(ref firstHead, ownCount * 4);
                    head = hash2;
                    Unsafe.Add(ref head, 1) = hash3;
                    Unsafe.Add(ref head, 2) = hash4;
                    Unsafe.Add(ref head, 3) = (uint)i;
                    hash4 = pos;
                    ownCount++;
                }

                hash2 = pos;
                hash3 = pos;
            }

            ref var son = ref MemoryMarshal.GetArrayDataReference(_son);
            var treeSize = TreeSize;
            var firstTreePosition = (uint)((_cyclicBufferPosition + (ulong)(uint)offset) % treeSize);
            for (nint j = 0; j < ownCount; j++)
            {
                ref var head = ref Unsafe.Add(ref firstHead, j * 4);
                var i = Unsafe.Add(ref head, 3);
                var pos = firstPosition + i;
                var treePosition = firstTreePosition + i;
                if (treePosition >= treeSize)
                {
                    treePosition -= treeSize;
                }

                ref var cur = ref Unsafe.Add(ref buffer, (nint)i);
                var lenLimit = (uint)Math.Min(available - (int)i, _matchMaxLength);
                var end = length + 1;
                var maxLen = Math.Max(GetShortMatches(ref cur, pos, _cyclicBufferSize, lenLimit, head, Unsafe.Add(ref head, 1), distances, ref end), _numHashBytes - 1);
                end = InsertInTree(ref son, ref cur, pos, treePosition, _cyclicBufferSize, treeSize, _cutValue, lenLimit, Unsafe.Add(ref head, 2), distances, end, maxLen);
                distances[length] = (uint)(end - length - 1);
                length = end;
            }
        }

        if (thread is 0)
        {
            for (var i = hashCount; i < count; i++)
            {
                threads[i] = 0;
                distances[length++] = 0;
            }
        }

        return length;
    }

    /// <summary>Gets the maximum number of values that <see cref="FindTreeMatches"/> writes for a position: the number of values, then the pairs of the hashes of 2 and 3 bytes, and the ones of the tree, whose lengths increase.</summary>
    public int MaxValuesPerPosition => 1 + (2 * (2 + (int)Math.Min(_cutValue, (uint)_matchMaxLength)));

    /// <summary>Inserts a position at the root of the binary tree of its hash, and finds the matches that are longer than <paramref name="maxLen"/>.</summary>
    /// <param name="son">The tree: two items per position.</param>
    /// <param name="cur">The byte of the position.</param>
    /// <param name="pos">The position.</param>
    /// <param name="cyclicBufferPos">The index of the position in the tree.</param>
    /// <param name="cyclicBufferSize">The first distance that is too far.</param>
    /// <param name="treeSize">The number of positions of the tree, at least <paramref name="cyclicBufferSize"/>.</param>
    /// <param name="cutValue">The maximum number of candidates to check.</param>
    /// <param name="lenLimit">The longest match to look for.</param>
    /// <param name="curMatch">The root of the tree.</param>
    /// <param name="distances">Receives the pairs (length, distance - 1), by increasing length.</param>
    /// <param name="offset">The index of the first pair.</param>
    /// <param name="maxLen">The length of the longest match that is already known.</param>
    /// <returns>The index, in <paramref name="distances"/>, that follows the last match.</returns>
    private static int InsertInTree(ref uint son, ref byte cur, uint pos, uint cyclicBufferPos, uint cyclicBufferSize, uint treeSize, uint cutValue, uint lenLimit, uint curMatch, uint[] distances, int offset, uint maxLen)
    {
        unsafe
        {
            var ptr0 = ((nint)cyclicBufferPos << 1) + 1;
            var ptr1 = (nint)cyclicBufferPos << 1;
            uint len0 = 0;
            uint len1 = 0;
            while (true)
            {
                var delta = pos - curMatch;
                if (cutValue-- == 0 || delta >= cyclicBufferSize)
                {
                    Unsafe.Add(ref son, ptr0) = 0;
                    Unsafe.Add(ref son, ptr1) = 0;
                    return offset;
                }

                // A distance smaller than the size of the dictionary is a position of the buffer, and a pair of the tree
                var pair = (nint)(cyclicBufferPos - delta + (delta > cyclicBufferPos ? treeSize : 0)) << 1;
                ref var candidate = ref Unsafe.Subtract(ref cur, (nint)delta);
                var len = Math.Min(len0, len1);
                uint candidateByte = Unsafe.Add(ref candidate, (nint)len);
                uint curByte = Unsafe.Add(ref cur, (nint)len);
                if (candidateByte == curByte)
                {
                    len = GetCommonLength(ref candidate, ref cur, len + 1, lenLimit);
                    if (maxLen < len)
                    {
                        distances[offset++] = maxLen = len;
                        distances[offset++] = delta - 1;
                    }

                    if (len == lenLimit)
                    {
                        Unsafe.Add(ref son, ptr1) = Unsafe.Add(ref son, pair);
                        Unsafe.Add(ref son, ptr0) = Unsafe.Add(ref son, pair + 1);
                        return offset;
                    }

                    candidateByte = Unsafe.Add(ref candidate, (nint)len);
                    curByte = Unsafe.Add(ref cur, (nint)len);
                }

                if (candidateByte < curByte)
                {
                    Unsafe.Add(ref son, ptr1) = curMatch;
                    ptr1 = pair + 1;
                    curMatch = Unsafe.Add(ref son, ptr1);
                    len1 = len;
                }
                else
                {
                    Unsafe.Add(ref son, ptr0) = curMatch;
                    ptr0 = pair;
                    curMatch = Unsafe.Add(ref son, ptr0);
                    len0 = len;
                }
            }
        }
    }

    private void SkipMatchesSpec(uint lenLimit, uint curMatch)
    {
        unsafe
        {
            ref var son = ref MemoryMarshal.GetArrayDataReference(_son);
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            var pos = _position;
            var cyclicBufferPos = _cyclicBufferPosition;
            var cyclicBufferSize = _cyclicBufferSize;
            var cutValue = _cutValue;
            var ptr0 = ((nint)cyclicBufferPos << 1) + 1;
            var ptr1 = (nint)cyclicBufferPos << 1;
            uint len0 = 0;
            uint len1 = 0;
            while (true)
            {
                var delta = pos - curMatch;
                if (cutValue-- == 0 || delta >= cyclicBufferSize)
                {
                    Unsafe.Add(ref son, ptr0) = 0;
                    Unsafe.Add(ref son, ptr1) = 0;
                    return;
                }

                // A distance smaller than the size of the dictionary is a position of the buffer, and a pair of the tree
                var pair = (nint)(cyclicBufferPos - delta + (delta > cyclicBufferPos ? cyclicBufferSize : 0)) << 1;
                ref var candidate = ref Unsafe.Subtract(ref cur, (nint)delta);
                var len = Math.Min(len0, len1);
                uint candidateByte = Unsafe.Add(ref candidate, (nint)len);
                uint curByte = Unsafe.Add(ref cur, (nint)len);
                if (candidateByte == curByte)
                {
                    len = GetCommonLength(ref candidate, ref cur, len + 1, lenLimit);
                    if (len == lenLimit)
                    {
                        Unsafe.Add(ref son, ptr1) = Unsafe.Add(ref son, pair);
                        Unsafe.Add(ref son, ptr0) = Unsafe.Add(ref son, pair + 1);
                        return;
                    }

                    candidateByte = Unsafe.Add(ref candidate, (nint)len);
                    curByte = Unsafe.Add(ref cur, (nint)len);
                }

                if (candidateByte < curByte)
                {
                    Unsafe.Add(ref son, ptr1) = curMatch;
                    ptr1 = pair + 1;
                    curMatch = Unsafe.Add(ref son, ptr1);
                    len1 = len;
                }
                else
                {
                    Unsafe.Add(ref son, ptr0) = curMatch;
                    ptr0 = pair;
                    curMatch = Unsafe.Add(ref son, ptr0);
                    len0 = len;
                }
            }
        }
    }

    /// <summary>
    /// Returns the length of the common prefix of two positions of <see cref="Buffer"/>, from <paramref name="start"/> up to
    /// <paramref name="limit"/>, which must not exceed the input (<paramref name="start"/> when it is after the limit). It reads at most <see cref="Padding"/> - 1 bytes after the limit.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint GetCommonLength(ref byte a, ref byte b, uint start, uint limit)
    {
        unsafe
        {
            if (start >= limit)
                return start;

            do
            {
                var difference = Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref a, (nint)start)) ^ Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref b, (nint)start));
                if (difference != 0)
                {
                    var bits = BitConverter.IsLittleEndian ? BitOperations.TrailingZeroCount(difference) : BitOperations.LeadingZeroCount(difference);
                    return Math.Min(start + ((uint)bits >> 3), limit);
                }

                start += sizeof(ulong);
            }
            while (start < limit);

            return limit;
        }
    }

    private static uint[] CreateCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var r = i;
            for (var j = 0; j < 8; j++)
            {
                r = (r >> 1) ^ (0xEDB88320u & (0 - (r & 1)));
            }

            table[i] = r;
        }

        return table;
    }

    public void Dispose()
    {
        ReleaseArray(ref _hash);
        ReleaseArray(ref _son);
        ReleaseArray(ref _buffer);
    }
}
