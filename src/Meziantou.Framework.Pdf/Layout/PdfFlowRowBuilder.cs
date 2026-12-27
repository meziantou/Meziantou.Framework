using Meziantou.Framework.Pdf.Layout;

namespace Meziantou.Framework.Pdf;

/// <summary>Builds the cells of a row of a table of a flow document.</summary>
public sealed class PdfFlowRowBuilder
{
    private readonly PdfFlowOptions _options;

    internal PdfFlowRowBuilder(PdfFlowOptions options)
    {
        _options = options;
    }

    internal List<FlowCell> Cells { get; } = [];

    /// <summary>Adds a cell that holds a text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="columnSpan">The number of columns the cell spans.</param>
    /// <param name="rowSpan">The number of rows the cell spans.</param>
    /// <returns>The builder.</returns>
    public PdfFlowRowBuilder Cell(string text, int columnSpan = 1, int rowSpan = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AddCell(content => AddText(content, text), alignment: null, columnSpan, rowSpan);
    }

    /// <summary>Adds a cell that holds a text, with its alignment.</summary>
    /// <param name="text">The text.</param>
    /// <param name="alignment">The alignment of the text, instead of the one of the column (<see cref="PdfFlowTableBuilder.ColumnAlignments"/>).</param>
    /// <param name="columnSpan">The number of columns the cell spans.</param>
    /// <param name="rowSpan">The number of rows the cell spans.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A span is not positive.</exception>
    public PdfFlowRowBuilder Cell(string text, PdfTextAlignment alignment, int columnSpan = 1, int rowSpan = 1)
    {
        ArgumentNullException.ThrowIfNull(text);
        return AddCell(content => AddText(content, text), alignment, columnSpan, rowSpan);
    }

    /// <summary>Adds a cell that holds blocks: paragraphs, lists, images, nested tables...</summary>
    /// <param name="content">The function that adds the blocks of the cell.</param>
    /// <param name="columnSpan">The number of columns the cell spans.</param>
    /// <param name="rowSpan">The number of rows the cell spans.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A span is not positive.</exception>
    public PdfFlowRowBuilder Cell(Action<PdfFlowContainer> content, int columnSpan = 1, int rowSpan = 1) => AddCell(content, alignment: null, columnSpan, rowSpan);

    /// <summary>Adds a cell that holds blocks, with the alignment of their text: the paragraphs, the headings and the lists.</summary>
    /// <param name="content">The function that adds the blocks of the cell.</param>
    /// <param name="alignment">The alignment of the text, instead of the one of the column (<see cref="PdfFlowTableBuilder.ColumnAlignments"/>). The paragraphs that have an alignment in their style keep it.</param>
    /// <param name="columnSpan">The number of columns the cell spans.</param>
    /// <param name="rowSpan">The number of rows the cell spans.</param>
    /// <returns>The builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A span is not positive.</exception>
    public PdfFlowRowBuilder Cell(Action<PdfFlowContainer> content, PdfTextAlignment alignment, int columnSpan = 1, int rowSpan = 1) => AddCell(content, alignment, columnSpan, rowSpan);

    private static void AddText(PdfFlowContainer content, string text) => content.Paragraph(text, new PdfParagraphStyle { SpaceAfter = 0 });

    private PdfFlowRowBuilder AddCell(Action<PdfFlowContainer> content, PdfTextAlignment? alignment, int columnSpan, int rowSpan)
    {
        ArgumentNullException.ThrowIfNull(content);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(columnSpan);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(rowSpan);
        var container = new PdfFlowContainer(_options);
        content(container);
        Cells.Add(new FlowCell(container.Blocks, columnSpan, rowSpan, alignment));
        return this;
    }
}
