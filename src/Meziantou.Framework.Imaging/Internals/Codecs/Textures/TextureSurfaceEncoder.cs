namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// Encodes the base level of a face or an array element and the mipmap levels generated from it, one row of blocks per
/// <see cref="Step"/> call (or one level, with several workers), into buffers charged to the scope of the writer.
/// </summary>
/// <remarks>
/// <para>
/// The levels are encoded from the largest one; a level is generated from the previous one (<see cref="TextureMipmaps"/>)
/// once the previous one is encoded, so that only two levels of working samples are alive at a time. The base level is
/// often the rows of the frame themselves (<see cref="TexturePixels.Load"/>), and a generated level whose working samples
/// are the texels of the format is not copied.
/// </para>
/// <para>
/// The blocks do not depend on each other: with several workers, each one takes the next row of blocks of the level that
/// no worker has started, and writes it to its place, so the texels are those of one worker.
/// </para>
/// </remarks>
internal sealed class TextureSurfaceEncoder : IDisposable
{
    private readonly TextureTarget _target;
    private readonly bool _thorough;
    private readonly bool _srgbFilter;
    private readonly int _workers;
    private readonly AllocationScope _scope;
    private readonly PooledBuffer?[] _levels;
    private TexturePixels? _pixels;
    private int _level;
    private int _blockRow;

    /// <summary>Starts the encoding of a surface.</summary>
    /// <param name="pixels">The working samples of the base level; owned by the encoder from now on.</param>
    /// <param name="target">The format.</param>
    /// <param name="levelCount">The number of levels to encode: 1 for the base level only.</param>
    /// <param name="thorough">Whether the block encoders search thoroughly.</param>
    /// <param name="srgbFilter">Whether the integer samples are sRGB-encoded, and the levels averaged in linear light.</param>
    /// <param name="maxDegreeOfParallelism">The largest number of workers that encode the blocks of a surface of at least <see cref="RowBands.MinPixelsForParallelism"/> texels.</param>
    /// <param name="scope">The scope charged for the encoded levels and the working samples.</param>
    public TextureSurfaceEncoder(TexturePixels pixels, TextureTarget target, int levelCount, bool thorough, bool srgbFilter, int maxDegreeOfParallelism, AllocationScope scope)
    {
        _workers = target.IsBlockCompressed && (long)pixels.Width * pixels.Height >= RowBands.MinPixelsForParallelism ? maxDegreeOfParallelism : 1;
        _target = target;
        _thorough = thorough;
        _srgbFilter = srgbFilter;
        _scope = scope;
        _levels = new PooledBuffer?[levelCount];
        _pixels = pixels;
        try
        {
            PrepareLevel(pixels);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>Gets a value indicating whether every level is encoded.</summary>
    public bool IsComplete => _level >= _levels.Length;

    /// <summary>Encodes one row of blocks, or generates the next level.</summary>
    /// <returns><see langword="true"/> when every level is encoded.</returns>
    public bool Step(CancellationToken cancellationToken)
    {
        if (IsComplete)
            return true;

        var pixels = _pixels!;
        var rows = TextureTarget.GetBlockCount(pixels.Height, _target.BlockHeight);
        if (_levels[_level] is { } texels)
        {
            var rowLength = TextureBlockWriter.GetBlockRowLength(_target, pixels.Width);
            using var lease = pixels.AcquireLease();
            if (_workers > 1 && rows > 1)
            {
                RowBands.RunParallelInItemOrder(rows, _workers, (row, _) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TextureBlockWriter.EncodeBlockRow(pixels, _target, _thorough, row, texels.Span.Slice(row * rowLength, rowLength));
                });
                _blockRow = rows;
            }
            else
            {
                TextureBlockWriter.EncodeBlockRow(pixels, _target, _thorough, _blockRow, texels.Span.Slice(_blockRow * rowLength, rowLength));
                _blockRow++;
            }

            if (_blockRow < rows)
                return false;
        }

        _blockRow = 0;
        var next = _level + 1 < _levels.Length ? TextureMipmaps.Downsample(pixels, _srgbFilter, _scope, cancellationToken) : null;
        if (_levels[_level] is null && pixels.TryTakeBuffer(out var samples))
        {
            _levels[_level] = samples;
        }

        pixels.Dispose();
        _pixels = next;
        _level++;
        if (next is null)
            return true;

        PrepareLevel(next);
        return false;
    }

    /// <summary>Encodes every remaining level.</summary>
    public void Complete(CancellationToken cancellationToken)
    {
        while (!Step(cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    /// <summary>Takes the encoded levels, from the largest one: the caller disposes them.</summary>
    public PooledBuffer[] TakeLevels()
    {
        if (!IsComplete)
            throw new InvalidOperationException("The surface is not encoded.");

        var levels = new PooledBuffer[_levels.Length];
        for (var i = 0; i < levels.Length; i++)
        {
            levels[i] = _levels[i]!;
            _levels[i] = null;
        }

        return levels;
    }

    public void Dispose()
    {
        _pixels?.Dispose();
        _pixels = null;
        for (var i = 0; i < _levels.Length; i++)
        {
            _levels[i]?.Dispose();
            _levels[i] = null;
        }
    }

    /// <summary>Rents the texels of the current level, unless its working samples, in a buffer of their own, are its texels.</summary>
    private void PrepareLevel(TexturePixels pixels)
    {
        if (pixels.OwnsBuffer && TextureBlockWriter.IsStoredAsIs(_target.Encoding, pixels.Precision))
            return;

        var length = _target.GetSurfaceLength(pixels.Width, pixels.Height);
        if (length > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(_scope.Limits);

        _levels[_level] = _scope.Rent((int)length, AllocationKind.Temporary, clear: false);
    }
}
