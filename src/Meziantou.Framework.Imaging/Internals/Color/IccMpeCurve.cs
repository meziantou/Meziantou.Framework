namespace Meziantou.Framework.Imaging.Internals;

/// <summary>A one-dimensional curve of a curve set element.</summary>
internal abstract class IccMpeCurve
{
    /// <summary>Gets the number of operations of an evaluation of the curve (see <see cref="IccMpeElement.OperationCount"/>).</summary>
    public virtual long OperationCount => 4;

    /// <summary>Gets the cost of an evaluation of the curve (see <see cref="IccMpeElement.Cost"/>).</summary>
    public virtual long Cost => OperationCount;

    public abstract double Evaluate(double value);
}
