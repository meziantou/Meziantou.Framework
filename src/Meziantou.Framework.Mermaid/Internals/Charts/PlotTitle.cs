using Meziantou.Framework.Charts;

namespace Meziantou.Framework.Mermaid.Internals.Charts;

/// <summary>Measures the title of a plot, for the diagrams that set the margins of the plot and must leave it its space.</summary>
internal static class PlotTitle
{
    // Meziantou.Framework.Charts wraps the title on this number of lines at most, and on a third of the height of the plot
    private const int MaxLines = 5;

    /// <summary>The height of the lines of the title, in a plot whose width is <paramref name="width"/> without its padding, and whose height is <paramref name="height"/> without the lines of the title.</summary>
    public static double GetHeight(ITextMeasurer measurer, string title, ChartTheme theme, double width, double height)
    {
        var font = new SceneFont(theme.TitleFontSize, Weight: SceneFont.BoldWeight);
        var lineHeight = measurer.Measure(title, font).Height;
        var maxLines = Math.Min(TextFitting.Wrap(measurer, title, font, width).Count, MaxLines);
        var lines = 1;
        while (lines < maxLines && (lines + 1) * lineHeight <= (height + ((lines + 1) * lineHeight)) / 3)
        {
            lines++;
        }

        return lines * lineHeight;
    }
}
