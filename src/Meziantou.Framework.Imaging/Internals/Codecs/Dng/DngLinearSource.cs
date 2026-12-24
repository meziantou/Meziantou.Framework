namespace Meziantou.Framework.Imaging.Internals;

/// <summary>Stage 2 of the DNG pipeline before opcode list 2: the stored values of the active area mapped to linear reference values (<see cref="DngPipeline"/>).</summary>
internal sealed class DngLinearSource : DngRowSource
{
    private readonly DngRowSource _stage1;
    private readonly DngRawDescriptor _raw;
    private readonly double[] _scale;

    /// <summary>Creates the stage.</summary>
    /// <param name="stage1">Stage 1, disposed with this stage.</param>
    /// <param name="raw">The description of the raw image.</param>
    /// <param name="context">The operation context.</param>
    public DngLinearSource(DngRowSource stage1, DngRawDescriptor raw, ImageCodecContext context)
        : base(context, raw.ActiveArea.Width, raw.ActiveArea.Height, raw.SamplesPerPixel)
    {
        _stage1 = stage1;
        _raw = raw;
        _scale = new double[raw.SamplesPerPixel];
        for (var sample = 0; sample < _scale.Length; sample++)
        {
            _scale[sample] = 1 / (raw.WhiteLevels[sample] - raw.GetMaxBlackLevel(sample));
        }
    }

    protected override void Compute(DngPlanes rows)
    {
        var raw = _raw;
        var area = raw.ActiveArea;
        var samples = Planes;
        ReadOnlySpan<double> scale = _scale;
        var table = raw.LinearizationTable;
        var levels = raw.BlackLevels;
        var deltaH = raw.BlackLevelDeltaH;
        var deltaV = raw.BlackLevelDeltaV;
        var stage1 = _stage1.GetRows(area.Y + rows.FirstRow, area.Y + rows.EndRow);
        for (var y = rows.FirstRow; y < rows.EndRow; y++)
        {
            Context.CancellationToken.ThrowIfCancellationRequested();
            var source = stage1.GetRow(area.Y + y).Slice(area.X * samples, area.Width * samples);
            var destination = rows.GetRow(y);
            var levelRow = (y % raw.BlackLevelRows) * raw.BlackLevelColumns;
            var rowDelta = deltaV?[y] ?? 0;
            for (var x = 0; x < area.Width; x++)
            {
                var levelIndex = (levelRow + (x % raw.BlackLevelColumns)) * samples;
                var columnDelta = deltaH?[x] ?? 0;
                for (var sample = 0; sample < samples; sample++)
                {
                    double value = source[(x * samples) + sample];
                    if (raw.IsFloatingPoint && !double.IsFinite(value))
                        throw DngFormat.Invalid(string.Create(CultureInfo.InvariantCulture, $"The raw image of the DNG file stores the floating-point sample {value} at ({area.X + x}, {area.Y + y}), which is not a light level."));

                    if (!raw.IsFloatingPoint)
                    {
                        var stored = DngSampleReader.Denormalize((float)value);
                        value = table is null ? stored : table[Math.Min(stored, table.Length - 1)];
                    }

                    var black = levels[levelIndex + sample] + columnDelta + rowDelta;
                    destination[(x * samples) + sample] = (float)Math.Clamp((value - black) * scale[sample], 0, 1);
                }
            }
        }

        if (rows.EndRow == Height)
        {
            // The rows below the active area
            _stage1.Complete();
        }
    }

    protected override void Dispose(bool disposing)
    {
        _stage1.Dispose();
        base.Dispose(disposing);
    }
}
