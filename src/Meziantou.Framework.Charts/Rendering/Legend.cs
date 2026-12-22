namespace Meziantou.Framework.Charts;

/// <summary>The options of the legend of the color scale.</summary>
public sealed class Legend
{
    private double? _maxHeight;

    /// <summary>Gets or sets a value that indicates whether the legend is drawn, or <see langword="null"/> for the default: drawn when the color scale has more than one category, or when it is continuous.</summary>
    public bool? Visible { get; set; }

    /// <summary>Gets or sets the title of the legend, or <see langword="null"/> for none.</summary>
    public string? Title { get; set; }

    /// <summary>Gets or sets where the legend is drawn. The default is <see cref="LegendPosition.Top"/>.</summary>
    public LegendPosition Position { get; set; }

    /// <summary>
    /// Gets or sets the largest height of the legend, or <see langword="null"/> for the default: a third of the height of
    /// the chart above or under the plot area, or less when the titles and the legend would take more than half of it
    /// together, and the height of the plot area on its right. When the categories need more
    /// rows, the legend ends with the number of those it does not show, such as <c>+ 200 more</c>. Use
    /// <see cref="double.PositiveInfinity"/> to always show them all.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a positive number.</exception>
    public double? MaxHeight
    {
        get => _maxHeight;
        set
        {
            if (value is { } height && !(height > 0))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The height must be a positive number.");

            _maxHeight = value;
        }
    }
}
