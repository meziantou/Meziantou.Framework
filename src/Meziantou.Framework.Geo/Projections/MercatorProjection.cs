namespace Meziantou.Framework.Geo;

/// <summary>
/// The Mercator projection: conformal (it keeps the angles and the shapes of small areas), it enlarges the areas far from
/// the equator. The poles are at infinity: the latitudes are limited to ±85.05°, where the world map is a square, as on
/// the tiles of web maps.
/// </summary>
public sealed class MercatorProjection : GeoProjection
{
    // atan(sinh(π)): the latitude at which y equals π, as x does at 180°
    private const double LatitudeLimit = 85.05112877980659;

    /// <inheritdoc />
    public override double MaxLatitude => LatitudeLimit;

    /// <inheritdoc />
    protected override (double X, double Y) ProjectRadians(double lambda, double phi) => (lambda, Math.Log(Math.Tan((Math.PI / 4) + (phi / 2))));

    /// <inheritdoc />
    protected override (double Lambda, double Phi)? InvertRadians(double x, double y)
    {
        // The map is a square
        if (Math.Abs(x) > Math.PI + 1e-9 || Math.Abs(y) > Math.PI + 1e-9)
            return null;

        return (Math.Clamp(x, -Math.PI, Math.PI), (2 * Math.Atan(Math.Exp(y))) - (Math.PI / 2));
    }
}
