namespace Meziantou.Framework.Charts;

/// <summary>
/// A logarithmic scale. Values that are zero or negative are not drawn, except the start of the bars, the rectangles and
/// the areas, which is the start of the axis. A <see cref="ContinuousScale.Minimum"/> or a
/// <see cref="ContinuousScale.Maximum"/> that is zero or negative is ignored.
/// </summary>
public sealed class LogScale : ContinuousScale
{
    private double _base = 10;

    /// <summary>Gets or sets the base of the logarithm. The default is 10.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not greater than 1.</exception>
    public double Base
    {
        get => _base;
        set
        {
            if (!(value > 1) || !double.IsFinite(value))
                throw new ArgumentOutOfRangeException(nameof(value), value, "The base must be a finite number greater than 1.");

            _base = value;
        }
    }
}
