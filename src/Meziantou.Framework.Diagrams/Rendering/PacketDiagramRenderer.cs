using System.Globalization;

namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>
/// Draws the packet diagrams as Mermaid does: a box per field in rows of bits, the field cut where it crosses the end of
/// a row, its name in the middle, and the numbers of its first and last bits above it.
/// </summary>
internal static class PacketDiagramRenderer
{
    private const double PaddingX = 5;
    private const double BasePaddingY = 5;

    private const double LabelMargin = 4;

    // Mermaid stops at 10000 rows
    private const int MaxRows = 10_000;

    // A field has a box and its label on each of its rows
    private const int MaxBlocks = 20_000;

    public static SceneBounds Render(PacketDiagram diagram, DiagramRenderContext context, SceneGroup group)
    {
        var theme = context.Theme;
        var bitsPerRow = diagram.BitsPerRow;
        var bitWidth = diagram.BitWidth;
        var rowHeight = diagram.RowHeight;
        var paddingY = BasePaddingY + (diagram.ShowBits ? 10 : 0);
        var fill = theme.IsDark ? theme.NodeBackground : SceneColor.Parse("#efefef");
        var stroke = theme.IsDark ? theme.NodeBorderColor : SceneColor.Black;
        var textColor = theme.IsDark ? theme.TextColor : SceneColor.Black;
        var labelFontSize = context.FontSize * 0.75;
        var bitFont = new SceneFont(context.FontSize * 0.625);
        var bounds = new BoundsBuilder();
        var rows = diagram.Fields.Count is 0 ? 0 : (diagram.Fields.Max(field => field.End) / bitsPerRow) + 1L;
        if (rows > MaxRows)
            throw new InvalidOperationException($"The packet diagram cannot be drawn: it has {rows} rows, more than {MaxRows}.");

        var blockCount = diagram.Fields.Sum(field => (long)(field.End / bitsPerRow) - (field.Start / bitsPerRow) + 1);
        if (blockCount > MaxBlocks)
            throw new InvalidOperationException($"The packet diagram cannot be drawn: its fields take {blockCount} rows in total, more than {MaxBlocks}.");

        // A label wider than its box wraps, and the rows are high enough for all the labels
        var labels = diagram.Fields.Select(CreateLabels).ToList();
        rowHeight = labels.SelectMany(label => label.Values).Select(label => label.Height + LabelMargin).Append(rowHeight).Max();
        for (var i = 0; i < diagram.Fields.Count; i++)
        {
            var field = diagram.Fields[i];
            var fieldGroup = group.Add(new SceneGroup { CssClass = "packet-field" });

            // A field that crosses the end of a row continues on the next one
            foreach (var (start, end) in GetBlocks(field))
            {
                var row = start / bitsPerRow;
                var bits = end - start + 1;
                var firstColumn = start % bitsPerRow;
                var column = diagram.DescendingBitOrder ? bitsPerRow - firstColumn - bits : firstColumn;
                var x = (column * bitWidth) + 1;
                var y = (row * (rowHeight + paddingY)) + paddingY;
                var width = GetWidth(bits);
                var label = labels[i][bits];
                fieldGroup.Add(new SceneRectangle(x, y, width, rowHeight) { Fill = fill, Stroke = stroke, StrokeWidth = 1, CssClass = "packet-block" });
                label.Draw(fieldGroup, x + (width / 2), y + (rowHeight / 2), textColor);
                bounds.Add(new SceneBounds(x, y, width, rowHeight));
                if (diagram.ShowBits)
                {
                    var (leading, trailing) = diagram.DescendingBitOrder ? (end, start) : (start, end);
                    var bitY = y - 2;
                    if (bits == 1)
                    {
                        fieldGroup.Add(new SceneText(x + (width / 2), bitY, leading.ToString(CultureInfo.InvariantCulture), bitFont, textColor) { Anchor = SceneTextAnchor.Middle, CssClass = "packet-bit" });
                    }
                    else
                    {
                        fieldGroup.Add(new SceneText(x, bitY, leading.ToString(CultureInfo.InvariantCulture), bitFont, textColor) { CssClass = "packet-bit start" });
                        fieldGroup.Add(new SceneText(x + width, bitY, trailing.ToString(CultureInfo.InvariantCulture), bitFont, textColor) { Anchor = SceneTextAnchor.End, CssClass = "packet-bit end" });
                    }

                    bounds.Add(new SceneBounds(x, bitY - bitFont.Size, width, bitFont.Size));
                }
            }
        }

        // The diagram is as wide as a row, and has the padding below the last row as Mermaid
        bounds.Add(new SceneBounds(0, 0, (bitWidth * bitsPerRow) + 2, (rows * (rowHeight + paddingY)) + paddingY));
        return bounds.ToBounds();

        double GetWidth(int bits) => Math.Max(1, (bits * bitWidth) - PaddingX);

        IEnumerable<(int Start, int End)> GetBlocks(PacketField field)
        {
            for (var row = field.Start / bitsPerRow; row <= field.End / bitsPerRow; row++)
            {
                yield return (Math.Max(field.Start, row * bitsPerRow), Math.Min(field.End, ((row + 1) * bitsPerRow) - 1));
            }
        }

        // The label of a field for each number of bits its boxes have
        Dictionary<int, TextBlock> CreateLabels(PacketField field)
        {
            var result = new Dictionary<int, TextBlock>();
            var natural = context.Text(field.Label, labelFontSize);
            foreach (var (start, end) in GetBlocks(field))
            {
                var bits = end - start + 1;
                if (!result.ContainsKey(bits))
                {
                    var width = GetWidth(bits);
                    result[bits] = natural.Width <= width ? natural : context.Text(field.Label, labelFontSize, maxWidth: width);
                }
            }

            return result;
        }
    }
}
