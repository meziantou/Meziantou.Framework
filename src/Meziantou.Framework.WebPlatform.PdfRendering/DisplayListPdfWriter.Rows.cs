using Meziantou.Framework.Pdf;
using Meziantou.Framework.WebPlatform.Css.Layout;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.PdfRendering;

internal sealed partial class DisplayListPdfWriter
{
    /// <summary>The fewest drawings of a row: the operators that move the origin are larger than what they save on fewer drawings.</summary>
    private const int MinRowLength = 4;

    /// <summary>The most items of a scope that is a drawing of a row.</summary>
    private const int MaxRowScopeLength = 8;

    /// <summary>The vertical position of the origin of the content stream in the coordinates of the items: 0 outside of a row.</summary>
    private double _originY;
    private bool _isInRow;

    /// <summary>
    /// Finds the row that starts at an index of the current scope: consecutive drawings at the same vertical position, such
    /// as the borders of the cells of a row of a table, or their texts. A row is written from its own origin, so that the
    /// rows of a long table are written with the same bytes, and compress well.
    /// </summary>
    /// <returns>The index after the last item of the row, and its vertical position; null when no row starts at the index.</returns>
    private (int End, double Y)? FindRow(int index)
    {
        if (!TryReadRowDrawing(index, out var end, out var y) || y == 0 || !double.IsFinite(y))
            return null;

        var length = 1;
        while (length < MinRowLength)
        {
            if (!TryReadRowDrawing(end, out var next, out var nextY) || nextY != y)
                return null;

            end = next;
            length++;
        }

        // The marked content is closed around a row: the content of a structure element stays one sequence. This is checked
        // before the rest of the row is read: a long line of one element would be read again for each of its texts.
        var items = _list.Items;
        if (_markedContentOpen && _markedElement is { } element && IsContinued(element, _markedPosition, items[index]))
            return null;

        while (TryReadRowDrawing(end, out var next, out var nextY) && nextY == y)
        {
            end = next;
            length++;
        }

        while (end < items.Length && GetContentElement(items[end - 1]) is { } last && IsContinued(last, _owner.Structure.GetPosition(items[end - 1], _state.ImageSource), items[end]))
        {
            end--;
            length--;
            if (length < MinRowLength)
                return null;
        }

        return (end, y);
    }

    private PdfStructureElement? GetContentElement(DisplayItem item)
        => _taggedPage is null || item is SaveItem or SaveLayerItem or RestoreItem ? null : _owner.Structure.GetContentElement(item, _state.ImageSource, out _);

    /// <summary>Whether an item is written in the marked-content sequence of the content before it.</summary>
    private bool IsContinued(PdfStructureElement element, long position, DisplayItem item)
        => GetContentElement(item) == element && _owner.Structure.IsContinuous(element, position, _owner.Structure.GetPosition(item, _state.ImageSource));

    /// <summary>
    /// Reads a drawing that can be in a row: an item, or a scope that only clips its items. The others (the images, the
    /// gradients, the shadows, the transforms) are written in the coordinates of the items.
    /// </summary>
    private bool TryReadRowDrawing(int index, out int end, out double y)
    {
        var items = _list.Items;
        end = index + 1;
        y = 0;
        if (index >= items.Length)
            return false;

        if (items[index] is not SaveItem)
            return TryGetRowPosition(items[index], out y);

        // The position of a scope is the one of its first item
        var isFirst = true;
        for (; end < items.Length && end - index <= MaxRowScopeLength; end++)
        {
            double itemY;
            switch (items[end])
            {
                case RestoreItem:
                    end++;
                    return !isFirst;

                case ClipRectItem clip:
                    itemY = clip.Rect.Y;
                    break;

                case var item when TryGetRowPosition(item, out itemY):
                    break;

                default:
                    return false;
            }

            if (isFirst)
            {
                y = itemY;
                isFirst = false;
            }
        }

        return false;
    }

    private static bool TryGetRowPosition(DisplayItem item, out double y)
    {
        y = 0;
        if (PdfGeometry.GetPaint(item) is not { Shader: null } paint || paint.BlurSigma > 0 || paint.Color.IsTransparent)
            return false;

        switch (item)
        {
            case DrawRectItem draw:
                y = draw.Rect.Y;
                return true;

            case DrawRoundedRectItem draw:
                y = draw.Rect.Rect.Y;
                return true;

            case DrawRingItem draw:
                y = draw.Outer.Rect.Y;
                return true;

            case DrawLineItem draw:
                y = draw.Start.Y;
                return true;

            case DrawGlyphsItem { Run.Positions: [var position, ..] }:
                y = position.Y;
                return true;

            default:
                return false;
        }
    }

    private void BeginRow(double y)
    {
        CloseMarkedContent();
        SaveState();
        MoveOrigin(y);
        _isInRow = true;
    }

    private void EndRow()
    {
        CloseMarkedContent();
        RestoreState();
        _originY = 0;
        _isInRow = false;
    }

    private void MoveOrigin(double y)
    {
        _builder.Transform(PdfMatrix.CreateTranslation(0, y - _originY));
        _originY = y;
    }
}
