using Meziantou.Framework.Pdf.Objects;

namespace Meziantou.Framework.Pdf.Layout;

/// <summary>A cell of a table placed in the grid of its columns, with its alignment or the one of its first column.</summary>
internal sealed record TableCell(int Row, int Column, int ColumnSpan, int RowSpan, bool IsHeader, PdfTextAlignment? Alignment, List<FlowBlock> Blocks);
