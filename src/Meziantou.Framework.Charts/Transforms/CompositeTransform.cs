namespace Meziantou.Framework.Charts;

/// <summary>
/// Applies several transforms in order, each one to the rows the previous one returns: a <see cref="GroupTransform"/> then
/// a <see cref="StackTransform"/> stack the totals of each category, a <see cref="BinTransform"/> then a
/// <see cref="CumulativeTransform"/> make a cumulative histogram.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.Framework.Charts.Tests/TransformTests.cs" ref:region="Charts_CompositeTransform" ref:dedent="true">
/// (string Quarter, string Product, int Amount)[] sales =
/// [
///     ("Q1", "Fruits", 10), ("Q1", "Fruits", 20), ("Q1", "Vegetables", 5),
///     ("Q2", "Fruits", 15), ("Q2", "Vegetables", 10), ("Q2", "Vegetables", 10),
/// ];
/// var plot = new Plot { Title = "Sales by quarter" };
/// plot.Add(new BarMark&lt;(string Quarter, string Product, int Amount)&gt;(sales, x: sale =&gt; sale.Quarter, y: sale =&gt; sale.Amount)
/// {
///     Fill = sale =&gt; sale.Product,
///
///     // The total of each product, then the totals on top of each other
///     Transform = new CompositeTransform(new GroupTransform(), new StackTransform()),
/// });
///
/// var svg = plot.ToSvg();
/// </code>
/// </example>
public sealed class CompositeTransform : Transform
{
    /// <summary>Initializes a new instance of the <see cref="CompositeTransform"/> class.</summary>
    /// <param name="transforms">The transforms, in the order they are applied.</param>
    /// <exception cref="ArgumentException">A transform is <see langword="null"/>.</exception>
    public CompositeTransform(params Transform[] transforms)
    {
        ArgumentNullException.ThrowIfNull(transforms);
        if (Array.Exists(transforms, transform => transform is null))
            throw new ArgumentException("A transform is null.", nameof(transforms));

        Transforms = [.. transforms];
    }

    /// <summary>Gets the transforms, in the order they are applied.</summary>
    public IReadOnlyList<Transform> Transforms { get; }

    internal override bool IsStack => Transforms.Any(transform => transform.IsStack);

    internal override MarkData Apply(MarkData data)
    {
        foreach (var transform in Transforms)
        {
            data = transform.Apply(data);
        }

        return data;
    }
}
