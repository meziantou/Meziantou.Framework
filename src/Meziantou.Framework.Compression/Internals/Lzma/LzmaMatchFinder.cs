// A port of the match finders of the LZMA SDK (LzFind.c) by Igor Pavlov, which is in the public domain.
using System.Buffers;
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

    private const uint NormalizeLimit = 0xFFFF_FFF0u;
    private const uint NormalizeMask = ~((1u << 10) - 1);

    private static readonly uint[] CrcTable = CreateCrcTable();

    private readonly uint[] _hash;
    private readonly int _hashLength;
    private readonly uint[] _son;
    private readonly int _sonLength;
    private readonly uint _hashMask;
    private readonly uint _cyclicBufferSize;
    private readonly uint _cutValue;
    private readonly int _matchMaxLength;
    private readonly bool _binaryTree;
    private readonly uint _numHashBytes;
    private readonly int _keepSizeBefore;
    private byte[] _buffer;
    private int _bufferPosition;
    private int _streamEnd;
    private uint _position;
    private uint _cyclicBufferPosition;

    /// <param name="dictionarySize">The size of the history.</param>
    /// <param name="keepBefore">The number of bytes to keep before the current position in addition to the dictionary.</param>
    /// <param name="matchMaxLength">The longest match to look for (the nice length).</param>
    /// <param name="cutValue">The maximum number of candidates to check per position.</param>
    /// <param name="kind">The match finder.</param>
    public LzmaMatchFinder(int dictionarySize, int keepBefore, int matchMaxLength, int cutValue, LzmaMatchFinderKind kind)
    {
        var binaryTree = kind is LzmaMatchFinderKind.BinaryTree4;
        _binaryTree = binaryTree;
        _numHashBytes = kind is LzmaMatchFinderKind.HashChain5 ? 5u : 4u;
        _matchMaxLength = matchMaxLength;
        _cutValue = (uint)cutValue;

        // The binary tree stores two links per position of the dictionary, and arrays are limited to 2 GB
        var maxDictionary = (binaryTree ? Array.MaxLength / 2 : Array.MaxLength) - 1;
        dictionarySize = Math.Min(dictionarySize, maxDictionary);
        _cyclicBufferSize = (uint)dictionarySize + 1;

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

        if (_numHashBytes == 5)
        {
            hs |= (256 << Hash5Shift) - 1;
        }

        _hashMask = hs;
        _hashLength = (int)hs + 1 + Fix4HashSize;
        _hash = ArrayPool<uint>.Shared.Rent(_hashLength);
        Array.Clear(_hash, 0, _hashLength);

        _sonLength = (int)(binaryTree ? _cyclicBufferSize * 2 : _cyclicBufferSize);
        _son = ArrayPool<uint>.Shared.Rent(_sonLength);

        _keepSizeBefore = dictionarySize + keepBefore + 1;
        var keepSizeAfter = LzmaEncoder.LookAhead;
        var reserve = (dictionarySize / 2) + (1 << 19);
        _buffer = ArrayPool<byte>.Shared.Rent((int)Math.Min((long)_keepSizeBefore + keepSizeAfter + reserve + Padding, Array.MaxLength));

        _position = _cyclicBufferSize;
        _cyclicBufferPosition = 0;
    }

    /// <summary>Gets the buffer that contains the input.</summary>
    public byte[] Buffer => _buffer;

    /// <summary>Gets the position of the current byte in <see cref="Buffer"/>.</summary>
    public int BufferPosition => _bufferPosition;

    /// <summary>Gets the number of input bytes after the current position.</summary>
    public int Available => _streamEnd - _bufferPosition;

    /// <summary>Gets the dictionary size of the match finder.</summary>
    public int DictionarySize => (int)_cyclicBufferSize - 1;

    /// <summary>Appends input after the data of the buffer, discarding the data that is no longer needed when the buffer is full.</summary>
    /// <returns>The number of bytes appended: 0 when the buffer is full of data that is still needed.</returns>
    public int Append(ReadOnlySpan<byte> data)
    {
        var capacity = _buffer.Length - Padding;
        if (_streamEnd == capacity)
        {
            var offset = _bufferPosition - _keepSizeBefore;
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
        return count;
    }

    /// <summary>Finds the matches at the current position, then moves to the next position.</summary>
    /// <param name="distances">Receives the pairs (length, distance - 1), by increasing length.</param>
    /// <returns>The number of values written to <paramref name="distances"/> (twice the number of matches).</returns>
    public int GetMatches(uint[] distances)
    {
        unsafe
        {
            var lenLimit = (uint)Math.Min(_streamEnd - _bufferPosition, _matchMaxLength);
            if (lenLimit < _numHashBytes)
            {
                MovePosition();
                return 0;
            }

            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_buffer), (nint)(uint)_bufferPosition);
            ref var hash = ref MemoryMarshal.GetArrayDataReference(_hash);
            var hashValue = GetHashes(ref cur, out var hash2Value, out var hash3Value);
            ref var hash2 = ref Unsafe.Add(ref hash, (nint)hash2Value);
            ref var hash3 = ref Unsafe.Add(ref hash, (nint)(Fix3HashSize + hash3Value));
            ref var hash4 = ref Unsafe.Add(ref hash, (nint)(Fix4HashSize + hashValue));

            var pos = _position;
            var delta2 = pos - hash2;
            var delta3 = pos - hash3;
            var curMatch = hash4;
            hash2 = pos;
            hash3 = pos;
            hash4 = pos;

            uint maxLen = 1;
            var offset = 0;
            if (delta2 < _cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta2) == cur)
            {
                distances[0] = maxLen = 2;
                distances[1] = delta2 - 1;
                offset = 2;
            }

            if (delta2 != delta3 && delta3 < _cyclicBufferSize && Unsafe.Subtract(ref cur, (nint)delta3) == cur)
            {
                maxLen = 3;
                distances[offset + 1] = delta3 - 1;
                offset += 2;
                delta2 = delta3;
            }

            if (offset != 0)
            {
                maxLen = GetCommonLength(ref Unsafe.Subtract(ref cur, (nint)delta2), ref cur, maxLen, lenLimit);
                distances[offset - 2] = maxLen;
                if (maxLen == lenLimit)
                {
                    if (_binaryTree)
                    {
                        SkipMatchesSpec(lenLimit, curMatch);
                    }
                    else
                    {
                        _son[_cyclicBufferPosition] = curMatch;
                    }

                    MovePosition();
                    return offset;
                }
            }

            maxLen = Math.Max(maxLen, _numHashBytes - 1);
            offset = _binaryTree ? GetMatchesSpecBinaryTree(lenLimit, curMatch, distances, offset, maxLen) : GetMatchesSpecHashChain(lenLimit, curMatch, distances, offset, maxLen);
            MovePosition();
            return offset;
        }
    }

    /// <summary>Inserts the next <paramref name="count"/> positions in the hash tables without returning their matches.</summary>
    public void Skip(uint count)
    {
        if (!_binaryTree && SkipHashChain(count))
            return;

        unsafe
        {
            ref var buffer = ref MemoryMarshal.GetArrayDataReference(_buffer);
            ref var hash = ref MemoryMarshal.GetArrayDataReference(_hash);
            do
            {
                var lenLimit = (uint)Math.Min(_streamEnd - _bufferPosition, _matchMaxLength);
                if (lenLimit >= _numHashBytes)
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
                }

                MovePosition();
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

    private void Normalize()
    {
        var subValue = (_position - _cyclicBufferSize) & NormalizeMask;
        NormalizeItems(_hash.AsSpan(0, _hashLength), subValue);
        NormalizeItems(_son.AsSpan(0, _sonLength), subValue);
        _position -= subValue;

        static void NormalizeItems(Span<uint> items, uint subValue)
        {
            for (var i = 0; i < items.Length; i++)
            {
                var value = items[i];
                items[i] = value <= subValue ? 0 : value - subValue;
            }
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

    private int GetMatchesSpecBinaryTree(uint lenLimit, uint curMatch, uint[] distances, int offset, uint maxLen)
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
                    return offset;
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
                    if (maxLen < len)
                    {
                        distances[offset++] = maxLen = len;
                        distances[offset++] = delta - 1;
                        if (len == lenLimit)
                        {
                            Unsafe.Add(ref son, ptr1) = Unsafe.Add(ref son, pair);
                            Unsafe.Add(ref son, ptr0) = Unsafe.Add(ref son, pair + 1);
                            return offset;
                        }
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
        ArrayPool<uint>.Shared.Return(_hash);
        ArrayPool<uint>.Shared.Return(_son);
        if (_buffer.Length > 0)
        {
            ArrayPool<byte>.Shared.Return(_buffer);
            _buffer = [];
        }
    }
}
