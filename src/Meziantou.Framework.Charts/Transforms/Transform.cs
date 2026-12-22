namespace Meziantou.Framework.Charts;

/// <summary>Derives the rows a mark draws from its data: stacking, binning, grouping...</summary>
public abstract class Transform
{
    private protected Transform()
    {
    }

    /// <summary>Gets a value that indicates whether the transform stacks the series.</summary>
    internal virtual bool IsStack => false;

    internal abstract MarkData Apply(MarkData data);
}
