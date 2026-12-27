namespace Meziantou.Framework.Pdf.Filters.Jbig2;

/// <summary>
/// Bounds the work of a JBIG2 stream: the bytes of its bitmaps (the page, the symbols, the patterns, the intermediate
/// regions), of the objects that hold them and of the lines of its Huffman tables, the pixels it decodes, the bytes it places
/// and the codes of the tables it builds. A few bytes of data can declare huge bitmaps, many instances and long tables.
/// </summary>
/// <remarks>
/// <para>
/// The arithmetic decoder decodes any number of decisions past the end of its data (files strip the trailing bytes it
/// would read as 1 bits), so a few bytes can code a huge region: the work is bounded instead, a pixel decoded being one
/// unit and a byte placed one unit. A line of a Huffman table is as many units as the bits it is read from and the bits of
/// its code.
/// </para>
/// <para>
/// A page needs about one unit per pixel for each region that covers it: decoded, placed, refined. The work of a stream
/// is at most three times the pixels of its page, and 16 million units for its dictionaries and small pages; it is also
/// at most 6 units per byte of the limit of the bitmaps.
/// </para>
/// <para>
/// The limits are those of one stream: a page can have many. The work is also reported to <c>chargeWork</c> while the
/// stream is decoded, for the limit of the page.
/// </para>
/// </remarks>
/// <param name="maxMemory">The limit of the bytes of the bitmaps and of the Huffman tables.</param>
/// <param name="chargeWork">What counts the work of all the streams, or <see langword="null"/>. It can throw to stop the decoding.</param>
internal sealed class Jbig2Budget(long maxMemory, Action<long>? chargeWork = null)
{
    // The units of work (pixels decoded, bytes placed) per byte of the limit of the bitmaps
    private const long WorkPerByte = 6;

    // The units of work per pixel of the page, and the units every stream has (its dictionaries, the pages of a few pixels)
    private const long WorkPerPagePixel = 3;
    private const long BaseWork = 1 << 24;

    // The units of work that are reported together
    private const long ReportedWork = 1 << 20;

    private long _memory;
    private long _work;
    private long _pendingWork;
    private long _pageArea;

    /// <summary>Gets the memory charged: the bytes of the bitmaps and of the Huffman tables.</summary>
    public long Memory => _memory;

    /// <summary>Gets the work charged.</summary>
    public long Work => _work;

    public void ChargeMemory(long bytes)
    {
        _memory += bytes;
        if (bytes < 0 || _memory > maxMemory)
            throw new PdfResourceLimitException($"The JBIG2 bitmaps and tables are larger than the limit of {maxMemory} bytes");
    }

    /// <summary>Charges the work of a bitmap: its pixels, and one more per row, so that rows of no pixel are work too.</summary>
    public void ChargeWork(long width, long height) => ChargeWork((Math.Max(width, 0) + 1) * Math.Max(height, 1));

    /// <summary>Charges the placement of a bitmap in another one: its bytes, and one more per row (<see cref="Jbig2Bitmap.Combine"/> works on bytes).</summary>
    public void ChargePlacement(Jbig2Bitmap bitmap) => ChargeWork(((long)bitmap.Stride + 1) * Math.Max(bitmap.Height, 1));

    /// <summary>Sets the pixels of the page, which the work is proportional to; the page of unknown height grows.</summary>
    public void SetPageArea(long pixels) => _pageArea = Math.Max(_pageArea, pixels);

    /// <summary>Charges the copy of a list of symbols, whose length does not depend on the length of the data that asks for it.</summary>
    public void ChargeSymbols(int count)
    {
        ChargeMemory(count * (long)nint.Size);
        ChargeWork(count);
    }

    public void ChargeWork(long pixels)
    {
        pixels = Math.Max(pixels, 1);
        AddWork(pixels);
        _pendingWork += pixels;
        if (_pendingWork >= ReportedWork)
        {
            ReportWork();
        }
    }

    /// <summary>Reports the work that is not reported yet.</summary>
    public void ReportWork()
    {
        var work = _pendingWork;
        _pendingWork = 0;
        chargeWork?.Invoke(work);
    }

    /// <summary>Charges work that was done, and reported, for another stream.</summary>
    public void AddWork(long pixels)
    {
        _work += pixels;
        if (_work > Math.Min(maxMemory * WorkPerByte, BaseWork + (WorkPerPagePixel * _pageArea)))
            throw new PdfResourceLimitException("The JBIG2 data decodes more pixels than its page needs, or than the limit allows");
    }
}
