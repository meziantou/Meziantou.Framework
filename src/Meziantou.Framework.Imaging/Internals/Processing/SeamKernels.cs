using System.Numerics;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// The loops of the search of a seam (<see cref="SeamGrid"/>) over the cells of a line, on 32-bit or 64-bit costs, a vector
/// at a time. The costs are integers: the vectors and the scalar loops give the same results.
/// </summary>
internal static class SeamKernels
{
    private static bool IsVectorized => Vector.IsHardwareAccelerated && !Resampler.TestForceScalar;

    /// <summary>Adds the absolute difference of two features to every sum.</summary>
    public static void AddDifferences<TCost>(ReadOnlySpan<ushort> first, ReadOnlySpan<ushort> second, Span<TCost> sums)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        second = second[..first.Length];
        sums = sums[..first.Length];
        var i = 0;
        if (IsVectorized)
        {
            for (; i <= first.Length - Vector<ushort>.Count; i += Vector<ushort>.Count)
            {
                var a = new Vector<ushort>(first[i..]);
                var b = new Vector<ushort>(second[i..]);
                Vector.Widen(Vector.Max(a, b) - Vector.Min(a, b), out var low, out var high);
                if (typeof(TCost) == typeof(int))
                {
                    AddTo(sums[i..], Vector.As<uint, TCost>(low));
                    AddTo(sums[(i + Vector<uint>.Count)..], Vector.As<uint, TCost>(high));
                }
                else
                {
                    Vector.Widen(low, out var first64, out var second64);
                    Vector.Widen(high, out var third64, out var fourth64);
                    AddTo(sums[i..], Vector.As<ulong, TCost>(first64));
                    AddTo(sums[(i + Vector<ulong>.Count)..], Vector.As<ulong, TCost>(second64));
                    AddTo(sums[(i + (2 * Vector<ulong>.Count))..], Vector.As<ulong, TCost>(third64));
                    AddTo(sums[(i + (3 * Vector<ulong>.Count))..], Vector.As<ulong, TCost>(fourth64));
                }
            }
        }

        for (; i < first.Length; i++)
        {
            sums[i] += TCost.CreateTruncating(Math.Abs(first[i] - second[i]));
        }

        static void AddTo(Span<TCost> sums, Vector<TCost> values) => (new Vector<TCost>(sums) + values).CopyTo(sums);
    }

    /// <summary>
    /// Sets the cost of the best path to every cell of a line from the costs of the line above, and its last move: 0 for a
    /// path that comes straight from above, -1 from the left, 1 from the right. The straight path wins a tie, then the one
    /// from the left.
    /// </summary>
    public static void Relax<TCost>(ReadOnlySpan<TCost> previous, ReadOnlySpan<TCost> up, ReadOnlySpan<TCost> left, ReadOnlySpan<TCost> right, Span<TCost> costs, Span<TCost> moves)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        var length = previous.Length;
        up = up[..length];
        left = left[..length];
        right = right[..length];
        costs = costs[..length];
        moves = moves[..length];
        RelaxCell(previous, up, left, right, costs, moves, 0);
        var position = 1;
        if (IsVectorized)
        {
            for (; position < length - Vector<TCost>.Count; position += Vector<TCost>.Count)
            {
                var straight = new Vector<TCost>(previous[position..]);
                var fromLeft = new Vector<TCost>(previous[(position - 1)..]) + new Vector<TCost>(left[position..]);
                var fromRight = new Vector<TCost>(previous[(position + 1)..]) + new Vector<TCost>(right[position..]);

                // A mask of ones is -1, the move to the left
                var best = Vector.Min(straight, fromLeft);
                var move = Vector.ConditionalSelect(Vector.LessThan(fromRight, best), Vector<TCost>.One, Vector.LessThan(fromLeft, straight));
                move.CopyTo(moves[position..]);
                (Vector.Min(best, fromRight) + new Vector<TCost>(up[position..])).CopyTo(costs[position..]);
            }
        }

        for (; position < length; position++)
        {
            RelaxCell(previous, up, left, right, costs, moves, position);
        }
    }

    /// <summary>Stores the moves of a line as bytes.</summary>
    public static void NarrowMoves<TCost>(ReadOnlySpan<TCost> moves, Span<sbyte> destination)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        destination = destination[..moves.Length];
        var i = 0;
        if (IsVectorized)
        {
            for (; i <= moves.Length - Vector<sbyte>.Count; i += Vector<sbyte>.Count)
            {
                Vector.Narrow(LoadShorts(moves[i..]), LoadShorts(moves[(i + Vector<short>.Count)..])).CopyTo(destination[i..]);
            }
        }

        for (; i < moves.Length; i++)
        {
            destination[i] = sbyte.CreateTruncating(moves[i]);
        }

        static Vector<short> LoadShorts(ReadOnlySpan<TCost> moves)
        {
            if (typeof(TCost) == typeof(int))
                return Vector.Narrow(Vector.As<TCost, int>(new Vector<TCost>(moves)), Vector.As<TCost, int>(new Vector<TCost>(moves[Vector<int>.Count..])));

            return Vector.Narrow(LoadInts(moves), LoadInts(moves[Vector<int>.Count..]));
        }

        static Vector<int> LoadInts(ReadOnlySpan<TCost> moves)
            => Vector.Narrow(Vector.As<TCost, long>(new Vector<TCost>(moves)), Vector.As<TCost, long>(new Vector<TCost>(moves[Vector<long>.Count..])));
    }

    private static void RelaxCell<TCost>(ReadOnlySpan<TCost> previous, ReadOnlySpan<TCost> up, ReadOnlySpan<TCost> left, ReadOnlySpan<TCost> right, Span<TCost> costs, Span<TCost> moves, int position)
        where TCost : unmanaged, IBinaryInteger<TCost>
    {
        var best = previous[position];
        var move = TCost.Zero;
        if (position > 0 && previous[position - 1] + left[position] < best)
        {
            best = previous[position - 1] + left[position];
            move = -TCost.One;
        }

        if (position + 1 < previous.Length && previous[position + 1] + right[position] < best)
        {
            best = previous[position + 1] + right[position];
            move = TCost.One;
        }

        costs[position] = best + up[position];
        moves[position] = move;
    }
}
