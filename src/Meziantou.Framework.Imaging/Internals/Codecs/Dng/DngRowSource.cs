namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A stage of the DNG pipeline that computes its rows from the first one to the last one, when the next stage asks for them,
/// from the rows of the previous stage: an image goes through the pipeline by bands, and no stage holds it whole. A stage
/// keeps the rows that the next one still needs (the neighbors of a demosaicing or of a warp).
/// </summary>
/// <remarks>
/// Every row is computed exactly once, the ones nobody asks for too: an input is malformed whatever the area of the image
/// that is decoded.
/// </remarks>
internal abstract class DngRowSource : IDisposable
{
    /// <summary>The largest number of rows computed at a time, unless the blocks of the file are taller.</summary>
    public const int BandRows = 32;

    private readonly List<DngOpcodePass> _passes = [];
    private DngPlanes? _window;
    private int _end;
    private int _reservedRows;

    protected DngRowSource(ImageCodecContext context, int width, int height, int planes)
    {
        Context = context;
        Width = width;
        Height = height;
        Planes = planes;
    }

    /// <summary>Gets the width of the image.</summary>
    public int Width { get; }

    /// <summary>Gets the height of the image.</summary>
    public int Height { get; }

    /// <summary>Gets the number of samples of a pixel.</summary>
    public int Planes { get; }

    protected ImageCodecContext Context { get; }

    /// <summary>Adds an opcode that modifies the rows once they are computed, each from its own samples only. No row was asked for yet.</summary>
    public virtual void AddPass(DngOpcodePass pass) => _passes.Add(pass);

    /// <summary>Tells the number of rows that will be held at once, so that their buffer is rented once.</summary>
    public void Reserve(int rows) => _reservedRows = Math.Max(_reservedRows, Math.Min(rows, Height));

    /// <summary>Gets rows of the image.</summary>
    /// <param name="first">The first row, which never decreases from a call to the next one: the rows before it are released.</param>
    /// <param name="end">The row after the last one.</param>
    /// <returns>At least the rows asked for, valid until the next call. The caller does not dispose it.</returns>
    public virtual DngPlanes GetRows(int first, int end)
    {
        while (_window is null || _end < end)
        {
            Context.CancellationToken.ThrowIfCancellationRequested();
            var next = Math.Min(GetBandEnd(_end), Height);
            var kept = Math.Min(first, _end);

            // A band of rows that nobody asked for is not kept: only its own rows need a buffer
            var window = GetWindow(kept, next, (next <= first ? next : Math.Max(next, end)) - kept);
#pragma warning disable CA2000 // A view does not own its buffer
            var rows = window.GetView(_end, next);
#pragma warning restore CA2000
            Compute(rows);
            foreach (var pass in _passes)
            {
                pass.Apply(rows, Context);
            }

            _end = next;
        }

        return _window;
    }

    /// <summary>Computes the rows that are left, for their errors.</summary>
    public void Complete() => GetRows(Height, Height);

    /// <summary>Computes the whole image, before any row was asked for, and releases the stage.</summary>
    /// <returns>The image, which the caller disposes.</returns>
    public virtual DngPlanes ToImage()
    {
        try
        {
            var image = GetRows(0, Height);
            _window = null;
            return image;
        }
        finally
        {
            Dispose();
        }
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Gets the end of the band of rows computed together that starts at a row.</summary>
    protected virtual int GetBandEnd(int first) => first + BandRows;

    /// <summary>Computes every sample of some rows, which follow the ones of the previous call.</summary>
    protected abstract void Compute(DngPlanes rows);

    protected virtual void Dispose(bool disposing)
    {
        _window?.Dispose();
        _window = null;
    }

    /// <summary>Gets the rows that are held, up to <paramref name="end"/>, once the ones before <paramref name="first"/> made room for them if needed.</summary>
    private DngPlanes GetWindow(int first, int end, int rows)
    {
        if (_window is { } window && rows <= window.Capacity)
        {
            window.MoveTo(end - window.FirstRow <= window.Capacity ? window.FirstRow : first, end);
            return window;
        }

        var result = DngPlanes.CreateWindow(Context, Width, Height, Planes, Math.Max(rows, _reservedRows), first);
        result.MoveTo(first, end);
        if (_window is { } previous)
        {
            for (var y = first; y < previous.EndRow; y++)
            {
                previous.GetRow(y).CopyTo(result.GetRow(y));
            }

            previous.Dispose();
        }

        _window = result;
        return result;
    }
}
