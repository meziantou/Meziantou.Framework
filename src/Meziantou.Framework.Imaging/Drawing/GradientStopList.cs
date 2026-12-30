namespace Meziantou.Framework.Imaging.Drawing;

/// <summary>
/// The stops of several brushes, validated and copied once: a drawing that paints many shapes with the same gradient creates a
/// brush for each of them, whose cost does not depend on the number of stops.
/// </summary>
internal sealed class GradientStopList
{
    /// <summary>Initializes a new instance of the <see cref="GradientStopList"/> class.</summary>
    /// <param name="stops">The stops, in increasing order of offset. They are copied.</param>
    /// <exception cref="ArgumentException">There is no stop, or the offsets decrease.</exception>
    public GradientStopList(ReadOnlySpan<GradientStop> stops)
    {
        Stops = CopyValidated(stops);
    }

    /// <summary>Gets the stops. The array never changes.</summary>
    public GradientStop[] Stops { get; }

    /// <summary>Validates the stops of a brush and returns a copy of them.</summary>
    /// <exception cref="ArgumentException">There is no stop, or the offsets decrease.</exception>
    public static GradientStop[] CopyValidated(ReadOnlySpan<GradientStop> stops)
    {
        if (stops.IsEmpty)
            throw new ArgumentException("A gradient needs at least one stop.", nameof(stops));

        for (var i = 1; i < stops.Length; i++)
        {
            if (stops[i].Offset < stops[i - 1].Offset)
                throw new ArgumentException("The offsets of the stops must not decrease.", nameof(stops));
        }

        return stops.ToArray();
    }
}
