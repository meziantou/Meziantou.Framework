using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Compiled into Meziantou.Framework.Compression and Meziantou.Framework.Imaging, internal to each, in the namespace of each library.
#if MEZIANTOU_FRAMEWORK_IMAGING
namespace Meziantou.Framework.Imaging.Internals.Deflate;
#else
namespace Meziantou.Framework.Compression.Internals.Deflate;
#endif

/// <summary>
/// Finds the matches of Deflate with a binary tree per hash of 4 bytes, and the closest match of 3 bytes with a hash table.
/// The positions are stored on 16 bits, so that the tables are small: the age of an item is the difference with the current
/// position modulo 65,536. The items older than the window are removed before their age overflows.
/// </summary>
internal sealed class DeflateWindowMatchFinder : DeflateMatchFinder
{
    /// <summary>The longest distance found. The node of a position is reused 32,768 positions later, so the distance 32,768 is not available.</summary>
    private const int MaxDistance = DeflateConstants.WindowSize - 1;

    private const int Hash3Bits = 16;
    private const int Hash4Bits = 16;
    private const uint HashMultiplier = 0x9E3779B1;

    private readonly int _depth;
    private readonly ushort[] _hash3 = ArrayPool<ushort>.Shared.Rent(1 << Hash3Bits);
    private readonly ushort[] _hash4 = ArrayPool<ushort>.Shared.Rent(1 << Hash4Bits);

    /// <summary>The 2 children of each position of the window: the smaller strings, then the greater ones.</summary>
    private readonly ushort[] _children = ArrayPool<ushort>.Shared.Rent(2 * DeflateConstants.WindowSize);

    public DeflateWindowMatchFinder(int segmentLength, int niceLength, int depth)
        : base(DeflateConstants.WindowSize, DeflateConstants.MaxMatchLength, segmentLength, niceLength)
    {
        _depth = depth;
        _hash3.AsSpan().Fill(GetExpiredPosition(0));
        _hash4.AsSpan().Fill(GetExpiredPosition(0));
    }

    public override int FindMatches(int length, int[] starts, DeflateMatch[] matches) => FindMatches(new Tables(this), length, starts, matches);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int Insert<TMode>(byte[] buffer, int position, int maxLength, DeflateMatch[] matches, int count, int repeatedDistance, int repeatedLength)
        where TMode : struct
    {
        unsafe
        {
            if ((position & (DeflateConstants.WindowSize - 1)) == 0)
            {
                RemoveExpiredPositions(position);
            }

            // The positions of the tables within the window are positions of the buffer, and index the nodes of the tree
            ref var cur = ref Unsafe.Add(ref MemoryMarshal.GetArrayDataReference(buffer), position);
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
                if (typeof(TMode) == typeof(SkipMode) && distance == repeatedDistance)
                {
                    length = Math.Max(length, Math.Min(repeatedLength, maxLength) - 1);
                }

                int otherByte = Unsafe.Add(ref other, length);
                int curByte = Unsafe.Add(ref cur, length);
                if (otherByte == curByte)
                {
                    length = (int)CommonPrefix.GetLength(ref other, ref cur, (uint)length + 1, (uint)maxLength);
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

    protected override void ReturnTables()
    {
        ArrayPool<ushort>.Shared.Return(_hash3);
        ArrayPool<ushort>.Shared.Return(_hash4);
        ArrayPool<ushort>.Shared.Return(_children);
    }

    private readonly struct Tables(DeflateWindowMatchFinder finder) : IDeflateMatchTables
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public int Insert<TMode>(byte[] buffer, int position, int maxLength, DeflateMatch[] matches, int count, int repeatedDistance, int repeatedLength)
            where TMode : struct
            => finder.Insert<TMode>(buffer, position, maxLength, matches, count, repeatedDistance, repeatedLength);
    }
}
