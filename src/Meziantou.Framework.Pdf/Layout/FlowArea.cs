namespace Meziantou.Framework.Pdf.Layout;

/// <summary>
/// Where the blocks of a flow document are laid out: the columns of the pages, which break to the next column or page,
/// or a cell of a table, which grows without bound or breaks between the parts of a row split between columns. <see cref="Y"/> is the top of the next block; the coordinates are
/// those of the page (the y axis goes up).
/// </summary>
internal abstract class FlowArea
{
    /// <summary>Gets the left of the content: the column, after the indentation of the enclosing blocks (the bodies of the list items).</summary>
    public double Left => ColumnLeft + Indent;

    public double Width => Math.Max(1, ColumnWidth - Indent);

    /// <summary>Gets or sets the indentation of the content from the left of the column, kept when the content breaks to the next column.</summary>
    public double Indent { get; set; }

    protected double ColumnLeft { get; set; }

    protected double ColumnWidth { get; set; }

    public double Y { get; set; }

    /// <summary>Gets a value indicating whether nothing was placed since the top of the column: a block that does not fit is placed anyway, rather than breaking to an empty column.</summary>
    public bool AtTop { get; set; } = true;

    public abstract double Bottom { get; }

    public double Available => Y - Bottom;

    public abstract bool CanBreak { get; }

    /// <summary>Gets the index of the page, or -1 for a cell: the place of the headings, for the outline and the table of contents.</summary>
    public abstract int PageIndex { get; }

    /// <summary>Gets the height of the content of a full column: a block taller than it is scaled down or split.</summary>
    public abstract double FullHeight { get; }

    /// <summary>Gets the alignment of the paragraphs that have none in their style (the one of a cell), or <see langword="null"/> for the start of their lines.</summary>
    public virtual PdfTextAlignment? TextAlignment => null;

    /// <summary>Moves to the top of the next column, or of a new page.</summary>
    public abstract void Break();

    public abstract void Add(DrawCommand command);

    /// <summary>
    /// Gets the height available in the column the area would be in after a number of breaks (0: the rest of the current
    /// column), and whether that column is the first one of a new page, where the header rows of a table are repeated.
    /// </summary>
    public abstract (double Height, bool NewPage) PeekBreaks(int count);

    /// <summary>
    /// Breaks to a column that holds a height when the rest of the current one does not: the next column, or the first of
    /// the following ones that is high enough, as the columns that start below other blocks are lower than those of the
    /// next page. A block that fits no column starts at the top of a column.
    /// </summary>
    /// <param name="height">The height of the block.</param>
    /// <param name="minimum">The height the block can be reduced to at the top of a column, or <see langword="null"/>.</param>
    public void EnsureSpace(double height, double? minimum = null)
    {
        if (height <= Available || !CanBreak)
            return;

        if (!AtTop)
        {
            Break();
        }

        if ((minimum ?? height) <= Available)
            return;

        for (var breaks = FindBreaks(minimum ?? height); breaks > 0; breaks--)
        {
            Break();
        }
    }

    /// <summary>Gets the number of breaks to the first of the next columns that holds a height, or 0 when none does.</summary>
    public int FindBreaks(double height)
    {
        // The columns after those of this page and of the next one are not higher
        for (var count = 1; count <= PdfFlowOptions.MaxColumnCount + 1; count++)
        {
            if (PeekBreaks(count).Height >= height)
                return count;
        }

        return 0;
    }

    /// <summary>
    /// Gets the lowest <see cref="Y"/> a block reached, without the spaces after the blocks: for a cell that grows without
    /// bound, the bottom of its content without the space after its last block, which a column can leave out.
    /// </summary>
    public double ContentBottom { get; private set; }

    /// <summary>Moves down after a block.</summary>
    public void Advance(double height)
    {
        Y -= height;
        ContentBottom = Math.Min(ContentBottom, Y);
        AtTop = false;
    }
}
