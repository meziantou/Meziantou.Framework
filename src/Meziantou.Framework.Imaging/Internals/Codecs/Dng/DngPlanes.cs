using System.Runtime.InteropServices;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// An image of the DNG pipeline, or the rows of it that a stage needs: <see cref="Planes"/> single-precision samples per
/// pixel, interleaved, row by row, in one buffer rented from the allocation scope of the operation (charged before it is
/// rented). The rows keep the coordinates of the image: <see cref="GetRow"/> takes a row from <see cref="FirstRow"/> to
/// <see cref="EndRow"/>.
/// </summary>
internal sealed class DngPlanes : IDisposable
{
    private readonly bool _ownsBuffer;
    private readonly int _bufferRow;
    private PooledBuffer? _buffer;

    private DngPlanes(int width, int height, int planes, PooledBuffer buffer, int capacity, int firstRow, int rowCount, int bufferRow, bool ownsBuffer)
    {
        Width = width;
        Height = height;
        Planes = planes;
        Capacity = capacity;
        FirstRow = firstRow;
        RowCount = rowCount;
        _buffer = buffer;
        _bufferRow = bufferRow;
        _ownsBuffer = ownsBuffer;
    }

    /// <summary>Gets the width of the image.</summary>
    public int Width { get; }

    /// <summary>Gets the height of the image, whatever the rows that are held.</summary>
    public int Height { get; }

    /// <summary>Gets the number of samples of a pixel.</summary>
    public int Planes { get; }

    /// <summary>Gets the first row that is held: 0 for a whole image.</summary>
    public int FirstRow { get; private set; }

    /// <summary>Gets the number of rows that are held: the height of a whole image.</summary>
    public int RowCount { get; private set; }

    /// <summary>Gets the row after the last one that is held.</summary>
    public int EndRow => FirstRow + RowCount;

    /// <summary>Gets the number of rows the buffer can hold.</summary>
    public int Capacity { get; }

    /// <summary>Gets the samples of the rows that are held, pixel after pixel, row after row.</summary>
    public Span<float> Samples => unsafe(MemoryMarshal.Cast<byte, float>(Buffer.Span)).Slice(_bufferRow * RowLength, RowCount * RowLength);

    private int RowLength => Width * Planes;

    private PooledBuffer Buffer => _buffer ?? throw new ObjectDisposedException(nameof(DngPlanes));

    /// <summary>Rents an image whose samples are cleared.</summary>
    /// <exception cref="ImageResourceLimitException">The image is larger than the limits allow.</exception>
    public static DngPlanes Create(ImageCodecContext context, int width, int height, int planes)
        => Create(context, width, height, planes, height, firstRow: 0, rowCount: height, clear: true);

    /// <summary>Rents the buffer of some rows of an image, which holds none of them yet; its samples are not cleared.</summary>
    /// <exception cref="ImageResourceLimitException">The rows are larger than the limits allow.</exception>
    public static DngPlanes CreateWindow(ImageCodecContext context, int width, int height, int planes, int capacity, int firstRow)
        => Create(context, width, height, planes, capacity, firstRow, rowCount: 0, clear: false);

    /// <summary>Gets the samples of a row.</summary>
    public Span<float> GetRow(int y) => Samples.Slice((y - FirstRow) * RowLength, RowLength);

    /// <summary>Gets some of the rows that are held, in the same buffer: the result is used before the rows move, and is not disposed.</summary>
    public DngPlanes GetView(int firstRow, int endRow)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(firstRow, FirstRow);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endRow, EndRow);
        ArgumentOutOfRangeException.ThrowIfLessThan(endRow, firstRow);
        return new DngPlanes(Width, Height, Planes, Buffer, endRow - firstRow, firstRow, endRow - firstRow, _bufferRow + firstRow - FirstRow, ownsBuffer: false);
    }

    /// <summary>
    /// Changes the rows that are held: the ones from <paramref name="firstRow"/> that already are keep their samples, the
    /// samples of the others are undefined.
    /// </summary>
    public void MoveTo(int firstRow, int endRow)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(firstRow, FirstRow);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(endRow - firstRow, Capacity, nameof(endRow));
        if (firstRow != FirstRow)
        {
            var kept = firstRow < EndRow ? Samples[((firstRow - FirstRow) * RowLength)..] : default;
            kept.CopyTo(Samples);
            FirstRow = firstRow;
        }

        RowCount = endRow - firstRow;
    }

    public float this[int x, int y, int plane]
    {
        get => Samples[((((y - FirstRow) * Width) + x) * Planes) + plane];
        set => Samples[((((y - FirstRow) * Width) + x) * Planes) + plane] = value;
    }

    public void Dispose()
    {
        if (_ownsBuffer)
        {
            _buffer?.Dispose();
        }

        _buffer = null;
    }

    private static DngPlanes Create(ImageCodecContext context, int width, int height, int planes, int capacity, int firstRow, int rowCount, bool clear)
    {
        if (!CheckedSizes.TryMultiply((long)width * capacity, (long)planes * sizeof(float), out var length) || length > CheckedSizes.MaxBufferLength)
            throw CheckedSizes.CreateOverflowException(context.Limits);

        var buffer = context.Scope.Rent((int)length, AllocationKind.DecoderState, clear);
        return new DngPlanes(width, height, planes, buffer, capacity, firstRow, rowCount, bufferRow: 0, ownsBuffer: true);
    }
}
