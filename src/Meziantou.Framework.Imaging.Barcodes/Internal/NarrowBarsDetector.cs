namespace Meziantou.Framework.Imaging.Barcodes.Internal;

/// <summary>
/// Detects the narrow bars of a small barcode in the runs of the scan lines of an angle, even when their widths are not
/// exact enough to read it: consecutive lines have as many narrow runs, at the same place.
/// </summary>
internal sealed class NarrowBarsDetector(int unitsPerPixel)
{
    // A UPC-E symbol has 33 runs, and the narrowest ones can be missing in a blurred photograph
    private const int MinimumRuns = 25;

    // In pixels: the widest run of a barcode with narrow bars of up to 3 pixels, and the mean of its runs
    private const int MaximumRunWidth = 12;
    private const int MaximumMeanWidth = 5;

    // The lines that cross the same bars: the textures of a photograph change from a line to the next one
    private const int MinimumLines = 6;
    private const int MaximumShift = 4;

    private (int Count, long Start, long End) _previous;
    private int _lines;

    /// <summary>Gets whether the lines cross narrow bars.</summary>
    public bool HasNarrowBars { get; private set; }

    /// <summary>Adds the runs of the next line.</summary>
    public void AddLine(ReadOnlySpan<int> runs)
    {
        if (HasNarrowBars)
            return;

        var current = GetNarrowRuns(runs);
        var isSame = current.Count > 0
            && _previous.Count > 0
            && Math.Abs(current.Count - _previous.Count) <= MaximumShift
            && Math.Abs(current.Start - _previous.Start) <= MaximumShift * unitsPerPixel
            && Math.Abs(current.End - _previous.End) <= MaximumShift * unitsPerPixel;
        _lines = current.Count is 0 ? 0 : isSame ? _lines + 1 : 1;
        _previous = current;
        HasNarrowBars = _lines >= MinimumLines;
    }

    // The most consecutive narrow runs of a line, and their place; no run when there are too few of them
    private (int Count, long Start, long End) GetNarrowRuns(ReadOnlySpan<int> runs)
    {
        (int Count, long Start, long End) best = default;
        var count = 0;
        var position = 0L;
        var start = 0L;
        foreach (var run in runs)
        {
            if (run > MaximumRunWidth * unitsPerPixel)
            {
                count = 0;
                position += run;
                start = position;
                continue;
            }

            count++;
            position += run;
            if (count >= MinimumRuns && count > best.Count && position - start <= (long)count * MaximumMeanWidth * unitsPerPixel)
            {
                best = (count, start, position);
            }
        }

        return best;
    }
}
