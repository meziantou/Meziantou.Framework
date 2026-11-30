using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>The horizontal alignment of the content of a cell of an mtable (<c>columnalign</c>).</summary>
internal enum MathColumnAlignment : byte
{
    Center,
    Left,
    Right,
}

/// <summary>
/// The alignment attributes of the MathML tables (https://w3c.github.io/mathml/#presm_mtable), which MathML Core does not have:
/// <c>columnalign</c> and <c>rowalign</c> of <c>mtable</c>, <c>mtr</c> and <c>mtd</c>, and <c>align</c> of <c>mtable</c>.
/// </summary>
internal static class MathTableAlignment
{
    /// <summary>Returns the alignment of the anonymous mrow of an mtd: the attribute of the cell, else of its row, else of its table.</summary>
    public static MathColumnAlignment GetColumnAlignment(ContainerBox box)
    {
        if (!box.IsAnonymous || box.Parent is not { Display.Internal: DisplayInternal.TableCell, PseudoElement: null } cell || cell.Element is not { NamespaceUri: Namespaces.MathML, LocalName: "mtd" } element)
            return MathColumnAlignment.Center;

        var value = GetListValue(element, "columnalign", 0);
        if (value.IsEmpty && GetAncestor(element, "mtr") is { } row)
        {
            value = GetListValue(row, "columnalign", cell.MathTableColumn);
            if (value.IsEmpty && GetAncestor(row, "mtable") is { } table)
            {
                value = GetListValue(table, "columnalign", cell.MathTableColumn);
            }
        }

        return value switch
        {
            "left" => MathColumnAlignment.Left,
            "right" => MathColumnAlignment.Right,
            _ => MathColumnAlignment.Center,
        };
    }

    /// <summary>
    /// Returns the alignment of a cell in its row by the <c>rowalign</c> attribute of the cell, else of its row, else of its
    /// table, or null when none applies (the properties that align the content of the cell take precedence over it).
    /// </summary>
    public static TableCellAlignment? GetRowAlignment(TableCell cell)
    {
        if (cell.Box.PseudoElement is not null || cell.Box.Element is not { NamespaceUri: Namespaces.MathML, LocalName: "mtd" } element)
            return null;

        var value = GetListValue(element, "rowalign", 0);
        if (value.IsEmpty && GetAncestor(element, "mtr") is { } row)
        {
            value = GetListValue(row, "rowalign", 0);
            if (value.IsEmpty && GetAncestor(row, "mtable") is { } table)
            {
                value = GetListValue(table, "rowalign", cell.Row);
            }
        }

        if (value.IsEmpty || cell.Box.Style.GetComputedValue("align-content") != "normal")
            return null;

        return value switch
        {
            "top" => TableCellAlignment.Top,
            "bottom" => TableCellAlignment.Bottom,
            "center" => TableCellAlignment.Middle,

            // The math axes of the cells are at the same distance from their baselines
            "baseline" or "axis" => TableCellAlignment.Baseline,
            _ => null,
        };
    }

    /// <summary>
    /// Returns the distance from the block-start edge of the table (or of the row that the attribute gives) to its alphabetic
    /// baseline for the <c>align</c> attribute of an mtable: <c>axis</c> by default.
    /// </summary>
    public static double GetBaseline(ContainerBox wrapper, BoxFragment fragment, double axisHeight)
    {
        double start = 0;
        var size = fragment.Size.Height;
        double? rowBaseline = null;
        ReadOnlySpan<char> keyword = "axis";
        if (wrapper.Element?.GetAttributeValue("align") is { } value)
        {
            var text = value.AsSpan().Trim(" \t\n\r\f");
            var length = text.IndexOfAny(" \t\n\r\f");
            keyword = length < 0 ? text : text[..length];
            if (length >= 0 && int.TryParse(text[length..].Trim(" \t\n\r\f"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) && number != 0)
            {
                // A negative number counts the rows from the last one
                var rows = new List<(BoxFragment Row, double Offset)>();
                CollectRows(fragment, 0, rows);
                var index = number > 0 ? number - 1L : rows.Count + (long)number;
                if (index >= 0 && index < rows.Count)
                {
                    start = rows[(int)index].Offset;
                    size = rows[(int)index].Row.Size.Height;
                    rowBaseline = rows[(int)index].Row.FirstBaseline;
                }
            }
        }

        return start + keyword switch
        {
            "top" => 0,
            "bottom" => size,
            "center" => size / 2,
            "baseline" => rowBaseline ?? (size / 2),
            _ => (size / 2) + axisHeight,
        };
    }

    private static void CollectRows(Fragment parent, double offset, List<(BoxFragment Row, double Offset)> rows)
    {
        foreach (var child in parent.ChildrenSpan)
        {
            if (child is not BoxFragment box)
                continue;

            var childOffset = offset + child.Offset.Y;
            if (box.Box.Display.Internal == DisplayInternal.TableRow)
            {
                rows.Add((box, childOffset));
            }
            else if (box.Box.Kind == ContainerBoxKind.TableGrid || box.Box.Display.Internal is DisplayInternal.TableRowGroup or DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup)
            {
                CollectRows(child, childOffset, rows);
            }
        }
    }

    private static Element? GetAncestor(Element element, string localName) => element.ParentElement is { NamespaceUri: Namespaces.MathML } parent && parent.LocalName == localName ? parent : null;

    /// <summary>Returns a value of an attribute that is a list separated by white space (the last value is repeated), or an empty span.</summary>
    private static ReadOnlySpan<char> GetListValue(Element element, string attribute, int index)
    {
        ReadOnlySpan<char> result = [];
        if (element.GetAttributeValue(attribute) is not { } value)
            return result;

        foreach (var range in value.AsSpan().SplitAny(" \t\n\r\f"))
        {
            if (value.AsSpan(range) is not { IsEmpty: false } item)
                continue;

            result = item;
            if (index-- == 0)
                break;
        }

        return result;
    }
}
