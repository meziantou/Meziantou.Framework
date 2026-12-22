namespace Meziantou.Framework.Imaging.Internals;

/// <summary>A segment of a segmented curve.</summary>
internal abstract class IccMpeSegment
{
    /// <summary>Gets the cost of an evaluation of the segment (see <see cref="IccMpeElement.Cost"/>).</summary>
    public virtual long Cost => 4;

    public abstract double Evaluate(double value);
}
