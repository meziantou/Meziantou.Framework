using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Compression.Internals.Lzma;

namespace Meziantou.Framework.Compression.Internals.Deflate;

/// <summary>
/// Finds the matches of Deflate64 with the tables of <see cref="DeflateWindowMatchFinder"/>. The window has 64 KiB, so the
/// positions are stored on 32 bits: they are those of the buffer, and they change when the input moves.
/// </summary>
internal sealed class Deflate64WindowMatchFinder : DeflateMatchFinder
{
    private const int WindowSize = DeflateConstants.Deflate64WindowSize;

    /// <summary>The longest distance found. The node of a position is reused 65,536 positions later, so the distance 65,536 is not available.</summary>
    private const int MaxDistance = WindowSize - 1;

    /// <summary>A position that is out of the window of all the positions.</summary>
    private const int NoPosition = -WindowSize;

    private const int Hash3Bits = 16;
    private const int Hash4Bits = 17;
    private const uint HashMultiplier = 0x9E3779B1;

    private readonly int _depth;
    private readonly int[] _hash3 = ArrayPool<int>.Shared.Rent(1 << Hash3Bits);
    private readonly int[] _hash4 = ArrayPool<int>.Shared.Rent(1 << Hash4Bits);

    /// <summary>The 2 children of each position of the window: the smaller strings, then the greater ones.</summary>
    private readonly int[] _children = ArrayPool<int>.Shared.Rent(2 * WindowSize);

    public Deflate64WindowMatchFinder(int segmentLength, int niceLength, int depth)
        : base(WindowSize, DeflateConstants.Deflate64MaxMatchLength, segmentLength, niceLength)
    {
        _depth = depth;
        _hash3.AsSpan().Fill(NoPosition);
        _hash4.AsSpan().Fill(NoPosition);

        // A node is written before it is read, but OnMoved reads them all
        _children.AsSpan().Fill(NoPosition);
    }

    public override int FindMatches(int length, int[] starts, DeflateMatch[] matches) => FindMatches(new Tables(this), length, starts, matches);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Insert<TMode>(byte[] buffer, int position, int maxLength, DeflateMatch[] matches, int count, int repeatedDistance, int repeatedLength)
        where TMode : struct
    {
        unsafe
        {
            // The positions of the tables within the window are positions of the buffer, and index the nodes of the tree
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(buffer), position);
            ref var children = ref MemoryMarshal.GetArrayDataReference(_children);
            var bytes = Unsafe.ReadUnaligned<uint>(ref cur);
            var threeBytes = BitConverter.IsLittleEndian ? bytes << 8 : bytes & 0xFFFFFF00;
            ref var hash3 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_hash3), (nint)((threeBytes * HashMultiplier) >> (32 - Hash3Bits)));
            ref var hash4 = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(_hash4), (nint)((bytes * HashMultiplier) >> (32 - Hash4Bits)));
            var closest = hash3;
            var candidate = hash4;
            hash3 = position;
            hash4 = position;

            var bestLength = DeflateConstants.MinMatchLength - 1;
            if (typeof(TMode) == typeof(SearchMode))
            {
                var distance = position - closest - 1;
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
            ref var smaller = ref Unsafe.Add(ref children, (position & (WindowSize - 1)) * 2);
            ref var greater = ref Unsafe.Add(ref smaller, 1);
            var smallerLength = 0;
            var greaterLength = 0;
            var depth = _depth;
            while (true)
            {
                var distance = position - candidate - 1;
                if (distance >= MaxDistance || depth-- == 0)
                {
                    smaller = greater = NoPosition;
                    return count;
                }

                ref var node = ref Unsafe.Add(ref children, (candidate & (WindowSize - 1)) * 2);
                ref var other = ref Unsafe.Subtract(ref cur, distance + 1);

                // The strings of a subtree share the prefix common to its 2 bounds
                var length = Math.Min(smallerLength, greaterLength);
                if (typeof(TMode) == typeof(SkipMode) && distance == repeatedDistance)
                {
                    length = Math.Max(length, Math.Min(repeatedLength, maxLength) - 1);
                }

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
                        smaller = node;
                        greater = Unsafe.Add(ref node, 1);
                        return count;
                    }

                    otherByte = Unsafe.Add(ref other, length);
                    curByte = Unsafe.Add(ref cur, length);
                }

                if (otherByte < curByte)
                {
                    smaller = candidate;
                    smaller = ref Unsafe.Add(ref node, 1);
                    candidate = smaller;
                    smallerLength = length;
                }
                else
                {
                    greater = candidate;
                    greater = ref node;
                    candidate = greater;
                    greaterLength = length;
                }
            }
        }
    }

    protected override void OnMoved(int offset)
    {
        Move(_hash3.AsSpan(0, 1 << Hash3Bits), offset);
        Move(_hash4.AsSpan(0, 1 << Hash4Bits), offset);
        Move(_children.AsSpan(0, 2 * WindowSize), offset);

        static void Move(Span<int> positions, int offset)
        {
            var offsetVector = new Vector<int>(offset);
            var minVector = new Vector<int>(NoPosition);
            while (positions.Length >= Vector<int>.Count)
            {
                Vector.Max(new Vector<int>(positions) - offsetVector, minVector).CopyTo(positions);
                positions = positions[Vector<int>.Count..];
            }

            foreach (ref var item in positions)
            {
                item = Math.Max(item - offset, NoPosition);
            }
        }
    }

    protected override void ReturnTables()
    {
        ArrayPool<int>.Shared.Return(_hash3);
        ArrayPool<int>.Shared.Return(_hash4);
        ArrayPool<int>.Shared.Return(_children);
    }

    private readonly struct Tables(Deflate64WindowMatchFinder finder) : IDeflateMatchTables
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Insert<TMode>(byte[] buffer, int position, int maxLength, DeflateMatch[] matches, int count, int repeatedDistance, int repeatedLength)
            where TMode : struct
            => finder.Insert<TMode>(buffer, position, maxLength, matches, count, repeatedDistance, repeatedLength);
    }
}
