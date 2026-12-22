namespace Meziantou.Framework.Charts;

/// <summary>Fits labels in the shapes of a chart.</summary>
internal static class LabelFitting
{
    /// <summary>The largest width of a label next to a circle, so that the labels on both sides leave at least half of the width to the circle.</summary>
    public static double GetMaxLabelWidth(double availableWidth) => Math.Max(0, (availableWidth / 4) - 10);

    /// <summary>Truncates a label that is wider than a width.</summary>
    public static (string Text, TextMetrics Metrics) Fit(ITextMeasurer measurer, string text, SceneFont font, double maxWidth)
    {
        var fitted = TextFitting.Truncate(measurer, text, font, maxWidth) ?? TextFitting.Ellipsis;
        return (fitted, measurer.Measure(fitted, font));
    }

    /// <summary>Indicates whether a centered label of a width and a height fits in a circle.</summary>
    public static bool FitsInCircle(TextMetrics metrics, double radius)
    {
        var halfWidth = metrics.Width / 2;
        var halfHeight = metrics.Height / 2;
        return (halfWidth * halfWidth) + (halfHeight * halfHeight) <= radius * radius;
    }
}
