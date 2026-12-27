namespace Meziantou.Framework.Geo.Internals;

/// <summary>Receives the pairs of segments that <see cref="SegmentPairFinder{TVisitor}"/> finds.</summary>
internal interface ISegmentPairVisitor
{
    /// <summary>Visits a pair of segments that may be near each other between two abscissas.</summary>
    /// <param name="first">The index of the first segment. It is smaller than the other one when there is a single set of segments, and in the first set when there are two.</param>
    /// <param name="second">The index of the second segment.</param>
    /// <param name="left">The abscissa from which the segments may be near each other, included.</param>
    /// <param name="right">The abscissa to which the segments may be near each other, excluded.</param>
    /// <returns><see langword="false"/> to stop the search.</returns>
    /// <remarks>The same pair can be visited several times, with intervals that do not overlap.</remarks>
    bool Visit(int first, int second, double left, double right);
}
