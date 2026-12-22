namespace Meziantou.Framework.Charts;

/// <summary>
/// Polar coordinates: the x scale gives the angle and the y scale gives the radius (swapped when
/// <see cref="Coordinates.Transposed"/>). Angles are in degrees, clockwise, from 12 o'clock.
/// </summary>
public sealed class PolarCoordinates : Coordinates
{
    private const double MaxAngle = 3_600;
    private double _startAngle;
    private double _endAngle = 360;

    /// <summary>Gets or sets the angle of the start of the angular scale. The default is 0, 12 o'clock.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between -3,600 and 3,600.</exception>
    public double StartAngle
    {
        get => _startAngle;
        set => _startAngle = ValidateAngle(value);
    }

    /// <summary>Gets or sets the angle of the end of the angular scale. The default is 360, a full circle. Use -90 and 90 for a half-circle gauge.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not between -3,600 and 3,600.</exception>
    public double EndAngle
    {
        get => _endAngle;
        set => _endAngle = ValidateAngle(value);
    }

    /// <summary>Gets or sets the radius where the radial scale starts, as a fraction of the outer radius, from 0 to 1. Use it for donuts. The default is 0.</summary>
    public double InnerRadius { get; set; }

    /// <summary>Gets or sets the shape of the grid lines of the radial scale. The default is <see cref="PolarGridShape.Auto"/>.</summary>
    public PolarGridShape GridShape { get; set; }

    private static double ValidateAngle(double value)
    {
        if (!(value is >= -MaxAngle and <= MaxAngle))
            throw new ArgumentOutOfRangeException(nameof(value), value, "The angle must be between -3,600 and 3,600 degrees.");

        return value;
    }
}
