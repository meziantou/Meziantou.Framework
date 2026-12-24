namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Stage 3 of the DNG pipeline before opcode list 3: the demosaicing of a color filter array (<see cref="DngPipeline"/>).</summary>
internal sealed class DngDemosaicSource : DngRowSource
{
    private readonly DngRowSource _stage2;
    private readonly DngRawDescriptor _raw;

    // The window radius each color of each position of the pattern needs inside the image, from the pattern alone, and the
    // offsets of the samples of these windows
    private readonly int[] _radii;
    private readonly int[] _offsets;
    private readonly int[] _starts;

    // A window that reaches this far on the sides that are inside the image covers a period of the pattern, or the image: it
    // holds every color
    private readonly int _largestRadius;

    /// <summary>Creates the stage.</summary>
    /// <param name="stage2">Stage 2, disposed with this stage once it is created.</param>
    /// <param name="raw">The description of the raw image.</param>
    /// <param name="context">The operation context.</param>
    /// <exception cref="InvalidImageContentException">The image holds no sample of a color of its pattern.</exception>
    public DngDemosaicSource(DngRowSource stage2, DngRawDescriptor raw, ImageCodecContext context)
        : base(context, stage2.Width, stage2.Height, raw.Planes)
    {
        _stage2 = stage2;
        _raw = raw;
        _largestRadius = Math.Max(raw.PatternRows, raw.PatternColumns);
        var width = Width;
        var height = Height;
        var planes = raw.Planes;

        // Every color must have a sample in the image, or no window would ever hold one: the pattern repeats, so its first
        // period (clipped to the image) holds every color the image has
        var present = 0;
        for (var y = 0; y < Math.Min(height, raw.PatternRows); y++)
        {
            for (var x = 0; x < Math.Min(width, raw.PatternColumns); x++)
            {
                present |= 1 << raw.GetPlane(x, y);
            }
        }

        for (var plane = 0; plane < planes; plane++)
        {
            if ((present & (1 << plane)) == 0)
                throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The {width}x{height} active area of the DNG file holds no sample of the color {plane} of its color filter array: it cannot be demosaiced."));
        }

        _radii = new int[raw.PatternRows * raw.PatternColumns * planes];
        for (var py = 0; py < raw.PatternRows; py++)
        {
            for (var px = 0; px < raw.PatternColumns; px++)
            {
                for (var plane = 0; plane < planes; plane++)
                {
                    var radius = 0;
                    while (!HasColor(raw, px + (raw.PatternColumns * DngFormat.MaxPatternSize), py + (raw.PatternRows * DngFormat.MaxPatternSize), radius, plane))
                    {
                        radius++;
                    }

                    _radii[(((py * raw.PatternColumns) + px) * planes) + plane] = radius;
                }
            }
        }

        (_offsets, _starts) = GetWindowOffsets(raw, _radii, width);
    }

    protected override void Compute(DngPlanes rows)
    {
        var raw = _raw;
        var width = Width;
        var height = Height;
        var planes = Planes;
        var stage2 = _stage2.GetRows(Math.Max(0, rows.FirstRow - _largestRadius), Math.Min(height, rows.EndRow + _largestRadius));
        ReadOnlySpan<float> cfa = stage2.Samples;
        for (var y = rows.FirstRow; y < rows.EndRow; y++)
        {
            Context.CancellationToken.ThrowIfCancellationRequested();
            var output = rows.GetRow(y);
            var rowStart = (y - stage2.FirstRow) * width;
            for (var x = 0; x < width; x++)
            {
                var own = raw.GetPlane(x, y);
                var patternIndex = ((y % raw.PatternRows) * raw.PatternColumns) + (x % raw.PatternColumns);
                for (var plane = 0; plane < planes; plane++)
                {
                    var target = (x * planes) + plane;
                    if (plane == own)
                    {
                        output[target] = cfa[rowStart + x];
                        continue;
                    }

                    // A window inside the image: its samples of the color are the same for every period of the pattern.
                    // They are added in the order of the scan below, so the sums are the same
                    var key = (patternIndex * planes) + plane;
                    var smallest = _radii[key];
                    if (x >= smallest && y >= smallest && x < width - smallest && y < height - smallest)
                    {
                        var samples = _offsets.AsSpan(_starts[key], _starts[key + 1] - _starts[key]);
                        var center = rowStart + x;
                        var total = 0.0;
                        foreach (var offset in samples)
                        {
                            total += cfa[center + offset];
                        }

                        output[target] = (float)(total / samples.Length);
                        continue;
                    }

                    // The smallest window that holds a sample of the color inside the image
                    for (var radius = smallest; ; radius++)
                    {
                        var sum = 0.0;
                        var count = 0;
                        var top = Math.Max(0, y - radius);
                        var bottom = Math.Min(height - 1, y + radius);
                        var left = Math.Max(0, x - radius);
                        var right = Math.Min(width - 1, x + radius);
                        for (var wy = top; wy <= bottom; wy++)
                        {
                            for (var wx = left; wx <= right; wx++)
                            {
                                if (raw.GetPlane(wx, wy) == plane)
                                {
                                    sum += cfa[((wy - stage2.FirstRow) * width) + wx];
                                    count++;
                                }
                            }
                        }

                        if (count > 0)
                        {
                            output[target] = (float)(sum / count);
                            break;
                        }
                    }
                }
            }
        }

        if (rows.EndRow == height)
        {
            _stage2.Complete();
        }
    }

    protected override void Dispose(bool disposing)
    {
        _stage2.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>
    /// Lists the samples of each color in the smallest window that holds one, for each position of the pattern: their
    /// offsets from the center in a plane of <paramref name="width"/> columns, row by row. The radius is at most the size of
    /// the pattern and the samples are on the border of the window, so the list is short.
    /// </summary>
    private static (int[] Offsets, int[] Starts) GetWindowOffsets(DngRawDescriptor raw, ReadOnlySpan<int> radii, int width)
    {
        var offsets = new List<int>();
        var starts = new int[radii.Length + 1];
        for (var key = 0; key < radii.Length; key++)
        {
            var radius = radii[key];
            var plane = key % raw.Planes;
            var position = key / raw.Planes;

            // A multiple of the pattern keeps the coordinates positive
            var x = (position % raw.PatternColumns) + (raw.PatternColumns * DngFormat.MaxPatternSize);
            var y = (position / raw.PatternColumns) + (raw.PatternRows * DngFormat.MaxPatternSize);
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    if (raw.GetPlane(x + dx, y + dy) == plane)
                    {
                        offsets.Add((dy * width) + dx);
                    }
                }
            }

            starts[key + 1] = offsets.Count;
        }

        return ([.. offsets], starts);
    }

    /// <summary>Determines whether the square window of a radius around a position of the (unbounded) pattern holds a color.</summary>
    private static bool HasColor(DngRawDescriptor raw, int x, int y, int radius, int plane)
    {
        for (var wy = y - radius; wy <= y + radius; wy++)
        {
            for (var wx = x - radius; wx <= x + radius; wx++)
            {
                if ((wx != x || wy != y) && raw.GetPlane(wx, wy) == plane)
                    return true;
            }
        }

        return false;
    }
}
