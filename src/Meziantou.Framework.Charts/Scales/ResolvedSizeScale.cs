namespace Meziantou.Framework.Charts;

/// <summary>A size scale with its domain: the radius is proportional to the square root of the value.</summary>
internal sealed class ResolvedSizeScale(double maximum, double maxRadius, ChannelKind kind = ChannelKind.Number)
{
    /// <summary>The kind of the values, for the labels of the legend.</summary>
    public ChannelKind Kind => kind;

    /// <summary>The value drawn with the largest radius.</summary>
    public double Maximum => maximum;

    /// <summary>Maps a value to a radius, or 0 when the value has no size: missing, not positive, or infinite (as an infinite position, it would make the radius infinite or NaN), or when the domain has no finite positive maximum (all the values are infinite).</summary>
    public double Map(double value)
    {
        if (!double.IsFinite(value) || value <= 0 || !double.IsFinite(maximum) || maximum <= 0)
            return 0;

        return maxRadius * Math.Sqrt(value / maximum);
    }
}
