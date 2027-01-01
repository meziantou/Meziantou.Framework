using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Rendering;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

// The painting of the tables (https://drafts.csswg.org/css-tables-3/#drawing-cell-backgrounds,
// https://drafts.csswg.org/css2/#collapsing-borders): the backgrounds of the column groups, the columns, the row groups and the
// rows are painted in their cells, and the collapsed borders are painted by the table after the backgrounds and the borders of
// its block-level descendants (https://drafts.csswg.org/css-tables-3/#drawing-backgrounds-and-borders).
internal sealed partial class Painter
{
    /// <summary>
    /// The tables whose collapsed borders are painted after a fragment (the key): the last of their block-level descendants
    /// painted with them. The tables of a fragment are painted from the last one: a table nested in another one is first.
    /// </summary>
    private Dictionary<Fragment, List<BoxFragment>>? _pendingCollapsedBorders;

    /// <summary>Whether a box is a row, a row group, a column or a column group: its background is painted in the cells, it has no border of its own.</summary>
    private static bool IsTablePart(ContainerBox box)
        => box.Display.Internal is DisplayInternal.TableRow or DisplayInternal.TableRowGroup or DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup or DisplayInternal.TableColumn or DisplayInternal.TableColumnGroup;

    /// <summary>
    /// Paints the backgrounds of the parts of a table grid in its cells (https://drafts.csswg.org/css-tables-3/#drawing-cell-backgrounds):
    /// for each cell, the backgrounds of its column group, its column, its row group and its row, positioned in the area of the
    /// part and painted in the cell (the whole cell, when it spans other rows or columns than the part: the border box of the
    /// cell is the background painting area). In the collapsing border model, the collapsed borders are painted in the same phase
    /// of the painting order, after the backgrounds and the borders of the block-level descendants of the table (as in Blink and
    /// WebKit, https://github.com/w3c/csswg-drafts/issues/11570: they cover the borders of the blocks of the cells and the
    /// collapsed borders of the tables nested in the cells, and they are below the floats and the inline content).
    /// </summary>
    private void PaintTableGrid(BoxFragment grid)
    {
        if (grid.Box.LayoutState is not TableState state)
            return;

        var model = state.Model;
        Dictionary<ContainerBox, BoxFragment>? columnFragments = null;
        Fragment? lastCell = null;
        var lastCellIsLayer = false;
        foreach (var child in grid.ChildrenSpan)
        {
            if (child is not BoxFragment part)
                continue;

            if (part.Box.Display.Internal == DisplayInternal.TableRow)
            {
                PaintRow(part, section: null);
            }
            else if (part.Box.Display.Internal is DisplayInternal.TableRowGroup or DisplayInternal.TableHeaderGroup or DisplayInternal.TableFooterGroup)
            {
                var paintsShadows = !IsTablePartLayer(part);
                if (paintsShadows)
                {
                    PaintTablePartShadows(part, inset: false, state.CollapsedBorders is not null);
                }

                foreach (var row in part.ChildrenSpan)
                {
                    if (row is BoxFragment rowFragment)
                    {
                        PaintRow(rowFragment, part);
                    }
                }

                if (paintsShadows)
                {
                    PaintTablePartShadows(part, inset: true, state.CollapsedBorders is not null);
                }
            }
        }

        // The clips of the cells are restored (the clips of the table are synchronized again by the next painted fragment)
        SyncClips(GetClipChain(grid, includeSelf: false));
        if (state.CollapsedBorders is not null && lastCell is not null)
        {
            // (a cell that is painted as a layer, or in the layer of its row or of its row group, is painted after the blocks of
            // the table: the borders then follow the last cell, above its background, as in the browsers)
            var last = lastCellIsLayer ? lastCell : PaintOrder.GetLastPaintedBlock(grid) ?? lastCell;
            _pendingCollapsedBorders ??= new(ReferenceEqualityComparer.Instance);
            if (!_pendingCollapsedBorders.TryGetValue(last, out var grids))
            {
                _pendingCollapsedBorders[last] = grids = [];
            }

            grids.Add(grid);
        }

        void PaintRow(BoxFragment row, BoxFragment? section)
        {
            // The shadows of a row are painted with its background: the outer ones below it (and above the backgrounds of the
            // previous rows), the inset ones above it (and below the backgrounds of its cells)
            var paintsShadows = !IsTablePartLayer(row) && (section is null || !IsTablePartLayer(section));
            if (paintsShadows)
            {
                PaintTablePartShadows(row, inset: false, state.CollapsedBorders is not null);
            }

            PaintRowCells(row, section);
            if (paintsShadows)
            {
                PaintTablePartShadows(row, inset: true, state.CollapsedBorders is not null);
            }
        }

        void PaintRowCells(BoxFragment row, BoxFragment? section)
        {
            foreach (var child in row.ChildrenSpan)
            {
                if (child is not BoxFragment cellFragment || cellFragment.Box.Display.Internal != DisplayInternal.TableCell)
                    continue;

                lastCell = cellFragment;
                lastCellIsLayer = IsTablePartLayer(cellFragment) || IsTablePartLayer(row) || (section is not null && IsTablePartLayer(section));
                if (cellFragment.Box.Style.Layout.Visibility != Visibility.Visible || (state.CollapsedBorders is null && IsHiddenEmptyCell(cellFragment)) || IsCellOutsideOfWindow(cellFragment))
                    continue;

                // (the columns that no table-column or table-column-group box makes have no background)
                var column = model.ColumnBoxes.Count > 0 && state.GetCell(cellFragment.Box) is { } cell && cell.Column < model.Columns.Count ? model.Columns[cell.Column] : default;
                var columnGroup = column.Group is { } group ? FindColumnFragment(group) : null;
                var columnFragment = column.Column is { } columnBox ? FindColumnFragment(columnBox) : null;

                // A row or a row group that is painted as a layer (it is positioned, or it establishes a stacking context) paints
                // its background itself, with the backgrounds of the rows of the row group (see PaintTablePartLayer)
                var layerSection = section is not null && IsTablePartLayer(section);
                var paintedSection = layerSection ? null : section;
                var paintedRow = layerSection || IsTablePartLayer(row) ? null : row;
                if (!HasBackground(columnGroup) && !HasBackground(columnFragment) && !HasBackground(paintedSection) && !HasBackground(paintedRow))
                    continue;

                SyncClips(GetClipChain(cellFragment, includeSelf: false));
                var cellRect = GetSnappedBorderBox(cellFragment, GetOffsetInRoot(cellFragment) - _group.Origin);
                _builder.Save();
                _builder.Add(new ClipRectItem(cellRect));
                if (BorderShapeGeometry.Get(cellFragment) is { } cellShape)
                {
                    // The backgrounds of the parts painted in a cell are clipped by the shape of its border, as its own background
                    ClipToPath(PathOperations.Translate(cellShape.BackgroundPath, cellFragment.BorderBoxRect.Translate(GetOffsetInRoot(cellFragment) - _group.Origin).Offset));
                }

                PaintPartBackground(columnGroup, cellRect);
                PaintPartBackground(columnFragment, cellRect);
                PaintPartBackground(paintedSection, cellRect);
                PaintPartBackground(paintedRow, cellRect);
                _builder.Restore();
            }
        }

        BoxFragment? FindColumnFragment(ContainerBox box)
        {
            if (columnFragments is null)
            {
                columnFragments = new(ReferenceEqualityComparer.Instance);
                foreach (var child in grid.ChildrenSpan)
                {
                    if (child is BoxFragment { Box.Display.Internal: DisplayInternal.TableColumn or DisplayInternal.TableColumnGroup } fragment)
                    {
                        columnFragments.TryAdd(fragment.Box, fragment);
                    }
                }
            }

            return columnFragments.GetValueOrDefault(box);
        }

        void PaintPartBackground(BoxFragment? part, PhysicalRect cellRect)
        {
            if (HasBackground(part))
            {
                PaintTablePartBackground(part!, cellRect);
            }
        }

        static bool HasBackground(BoxFragment? fragment) => HasTablePartBackground(fragment);
    }

    private static bool HasTablePartBackground(BoxFragment? fragment) => fragment is not null && fragment.Box.Style.Layout.Visibility == Visibility.Visible && HasBackground(fragment.Box.Style);

    /// <summary>
    /// Paints the background of a part of a table grid in a cell: the area of the part is the background positioning area, the
    /// border box of the cell the background painting area (the clip of the cell is set by the caller).
    /// </summary>
    private void PaintTablePartBackground(BoxFragment part, PhysicalRect cellRect)
    {
        var partRect = GetSnappedBorderBox(part, GetOffsetInRoot(part) - _group.Origin);
        PaintBackground(part, part.Box.Style, partRect, default, default, paintingBox: cellRect);
    }

    /// <summary>
    /// Paints the outer or the inset shadows of a row or of a row group (https://drafts.csswg.org/css-backgrounds/#box-shadow
    /// applies to all the elements: the border box of a row is the area of its cells with the spacing between them). "Outer
    /// shadows have no effect on internal table elements in the collapsing border model."
    /// </summary>
    private void PaintTablePartShadows(BoxFragment part, bool inset, bool collapsedBorders)
    {
        var box = part.Box;
        if (box.IsAnonymous || (collapsedBorders && !inset) || box.Style.Layout.Visibility != Visibility.Visible || box.Style.GetComputedValue("box-shadow") is "none" or "")
            return;

        var reach = GetShadowReach(box.Style.Layout.Paint.BoxShadows);
        if (IsOutsideOfWindow(part.BorderBoxRect.Translate(GetOffsetInRoot(part)).Expand(new Sides<double>(reach, reach, reach, reach))))
            return;

        SyncClips(GetClipChain(part, includeSelf: false));
        PaintBoxShadows(part, GetSnappedBorderBox(part, GetOffsetInRoot(part) - _group.Origin), inset);
    }

    /// <summary>Whether a cell is outside of the viewport: the backgrounds of the parts of the table in it are not painted.</summary>
    private bool IsCellOutsideOfWindow(BoxFragment cell) => _culls && IsOutsideOfWindow(cell.BorderBoxRect.Translate(GetOffsetInRoot(cell)));

    /// <summary>
    /// Whether a row or a row group is painted as a layer of the painting order (https://drafts.csswg.org/css2/#elaborate-stacking-contexts):
    /// it is positioned or it establishes a stacking context. Its background is then painted with it, above the content painted
    /// before it (as in the browsers), instead of with the table.
    /// </summary>
    private static bool IsTablePartLayer(BoxFragment part)
        => part.Box is { IsAnonymous: false } box && (box.Style.Layout.IsPositioned || part.EstablishesStackingContext);

    /// <summary>
    /// Paints the background of a row or a row group that is painted as a layer (see <see cref="IsTablePartLayer"/>) in its cells;
    /// a row group also paints the backgrounds of its rows that are not layers.
    /// </summary>
    private void PaintTablePartLayer(BoxFragment part)
    {
        if (!IsTablePartLayer(part))
            return;

        var grid = part.Parent is BoxFragment { Box.Kind: ContainerBoxKind.TableGrid } parent ? parent
            : part.Parent is BoxFragment { Parent: BoxFragment { Box.Kind: ContainerBoxKind.TableGrid } ancestor } ? ancestor : null;
        var collapsedBorders = grid?.Box.LayoutState is TableState { CollapsedBorders: not null };
        var hidesEmptyCells = grid?.Box.LayoutState is TableState { CollapsedBorders: null };
        PaintTablePartShadows(part, inset: false, collapsedBorders);
        if (part.Box.Display.Internal == DisplayInternal.TableRow)
        {
            PaintRow(part, section: null);
        }
        else
        {
            foreach (var child in part.ChildrenSpan)
            {
                if (child is BoxFragment { Box.Display.Internal: DisplayInternal.TableRow } row)
                {
                    // (the shadows of a row that is a layer too are painted by the row)
                    var paintsShadows = !IsTablePartLayer(row);
                    if (paintsShadows)
                    {
                        PaintTablePartShadows(row, inset: false, collapsedBorders);
                    }

                    PaintRow(row, part);
                    if (paintsShadows)
                    {
                        PaintTablePartShadows(row, inset: true, collapsedBorders);
                    }
                }
            }
        }

        PaintTablePartShadows(part, inset: true, collapsedBorders);

        void PaintRow(BoxFragment row, BoxFragment? section)
        {
            // (the row of a row group that is a layer: its background is painted by the row group, unless it is a layer too)
            var paintedRow = section is null || !IsTablePartLayer(row) ? row : null;
            if (!HasTablePartBackground(section) && !HasTablePartBackground(paintedRow))
                return;

            foreach (var child in row.ChildrenSpan)
            {
                if (child is not BoxFragment { Box.Display.Internal: DisplayInternal.TableCell } cellFragment
                    || cellFragment.Box.Style.Layout.Visibility != Visibility.Visible || (hidesEmptyCells && IsHiddenEmptyCell(cellFragment)) || IsCellOutsideOfWindow(cellFragment))
                {
                    continue;
                }

                SyncClips(GetClipChain(cellFragment, includeSelf: false));
                var cellRect = GetSnappedBorderBox(cellFragment, GetOffsetInRoot(cellFragment) - _group.Origin);
                _builder.Save();
                _builder.Add(new ClipRectItem(cellRect));
                if (HasTablePartBackground(section))
                {
                    PaintTablePartBackground(section!, cellRect);
                }

                if (HasTablePartBackground(paintedRow))
                {
                    PaintTablePartBackground(paintedRow!, cellRect);
                }

                _builder.Restore();
            }

            SyncClips(GetClipChain(part, includeSelf: false));
        }
    }

    /// <summary>Paints the collapsed borders of the tables whose last block-level descendant was just painted.</summary>
    private void PaintPendingCollapsedBorders(Fragment fragment)
    {
        // (a lookup in the empty dictionary would compute the hash code of every painted fragment)
        if (_pendingCollapsedBorders is null || _pendingCollapsedBorders.Count == 0 || !_pendingCollapsedBorders.Remove(fragment, out var grids))
            return;

        for (var i = grids.Count - 1; i >= 0; i--)
        {
            SyncClips(GetClipChain(grids[i], includeSelf: false));
            PaintCollapsedBorders(grids[i]);
        }
    }

    /// <summary>
    /// Paints the collapsed borders of a table (https://drafts.csswg.org/css2/#collapsing-borders): each segment of the grid lines
    /// with its resolved border, centered on the grid line, the segments by increasing precedence so the winning border covers the
    /// corners (the segments are extended by half of the widest border crossing them). The grid lines are the edges of the border
    /// boxes of the cells: the column lines are positions in the inline axis of the table and the row lines in its block axis (the
    /// horizontal and the vertical axes of a horizontal table, the reverse in a vertical one).
    /// </summary>
    private void PaintCollapsedBorders(BoxFragment grid)
    {
        // (a table without slots, or whose grid is too large for its borders to be resolved, has no border)
        if (grid.Box.LayoutState is not TableState { CollapsedBorders: { RowCount: > 0, ColumnCount: > 0 } borders } state)
            return;

        var model = state.Model;
        var rows = borders.RowCount;
        var columns = borders.ColumnCount;
        var writingDirection = grid.WritingDirection;
        var horizontal = writingDirection.IsHorizontal;
        var columnLines = new double?[columns + 1];

        // The table is fragmented (https://drafts.csswg.org/css-break-3/#box-splitting): the borders of the cells of this fragment
        // of the table are painted; the block-start and block-end edges of the fragments of a cell that is broken are not grid
        // lines (the borders along the cell run up to them, and no border is painted across them)
        var isFragmented = !grid.IsFirstFragment || !grid.IsLastFragment;

        // Only the rows that have a grid line with a position in this fragment are visited: the other ones have no segment in it
        var cellFragments = isFragmented ? GetCellFragments(state, grid) : null;
        TableRowRanges ranges;
        if (cellFragments is not null)
        {
            ranges = GetPaintedRows(state, borders, cellFragments.Keys, includesPreviousRows: false);
        }
        else if (_culls && _group.CanCull)
        {
            // Only the rows that are in the viewport are visited. The column lines are at the edges of the first cell that has one,
            // which may be outside of it
            ranges = GetPaintedRows(state, borders, GetCellsInWindow(), includesPreviousRows: true);
            foreach (var cell in model.Cells)
            {
                if (GetFirstCellFragment(cell.Box) is { } fragment && !IsInCollapsedTracks(cell))
                {
                    AddColumnLines(cell, fragment.BorderBoxRect.Translate(GetOffsetInRoot(fragment) - _group.Origin));
                }
            }
        }
        else
        {
            ranges = new TableRowRanges(rows);
        }

        var paintedRows = ranges.RowCount;
        var rowLines = new double?[ranges.LineCount];
        var sliceStarts = isFragmented ? new double?[paintedRows] : null;
        var sliceEnds = isFragmented ? new double?[paintedRows] : null;

        // The segments inside of a spanning cell are not painted
        var interiorInline = new bool[paintedRows * (columns + 1)];
        var interiorBlock = new bool[ranges.LineCount * columns];
        foreach (var range in ranges.Ranges)
        {
            foreach (var cell in GetCells(range))
            {
                var endColumn = Math.Min(columns, cell.EndColumn + 1);
                var endRow = Math.Min(rows, cell.EndRow + 1);
                for (var row = cell.Row; row < endRow; row++)
                {
                    for (var line = cell.Column + 1; line < endColumn; line++)
                    {
                        interiorInline[(range.GetRowIndex(row) * (columns + 1)) + line] = true;
                    }
                }

                for (var line = cell.Row + 1; line < endRow; line++)
                {
                    for (var column = cell.Column; column < endColumn; column++)
                    {
                        interiorBlock[(range.GetLineIndex(line) * columns) + column] = true;
                    }
                }
            }
        }

        var firstRow = int.MaxValue;
        var lastRowEnd = -1;
        foreach (var range in ranges.Ranges)
        {
            foreach (var cell in GetCells(range))
            {
                AddCellEdges(cell, range);
            }
        }

        // The cells whose rows are in the viewport (with the borders along their edges), wherever they are along the rows: the first
        // cell with an edge on a row line gives the position of the line
        List<TableCell> GetCellsInWindow()
        {
            var width = borders.GetMaxWidth();
            var result = new List<TableCell>();
            foreach (var cell in model.Cells)
            {
                if (GetFirstCellFragment(cell.Box) is not { } fragment)
                    continue;

                var rect = fragment.BorderBoxRect.Translate(GetOffsetInRoot(fragment)).Expand(new Sides<double>(width, width, width, width));
                rect = horizontal
                    ? new PhysicalRect(_window.Left, rect.Y, _window.Right - _window.Left, rect.Height)
                    : new PhysicalRect(rect.X, _window.Top, rect.Width, _window.Bottom - _window.Top);
                if (!IsOutsideOfWindow(rect))
                {
                    result.Add(cell);
                }
            }

            return result;
        }

        void AddColumnLines(TableCell cell, PhysicalRect rect)
        {
            columnLines[cell.Column] ??= GetEdge(rect, writingDirection.InlineStart);
            columnLines[Math.Min(columns, cell.EndColumn + 1)] ??= GetEdge(rect, writingDirection.InlineEnd);
        }

        // The cells that originate in the rows of a range
        ReadOnlySpan<TableCell> GetCells(TableRowRange range)
        {
            var last = model.Rows[range.End - 1];
            var first = model.Rows[range.Start].FirstCell;
            return CollectionsMarshal.AsSpan(model.Cells)[first..(last.FirstCell + last.CellCount)];
        }

        void AddCellEdges(TableCell cell, TableRowRange range)
        {
            // (a cell of collapsed tracks only is not rendered: its box does not end at the grid lines of the visible tracks)
            var cellFragment = cellFragments is null ? GetFirstCellFragment(cell.Box) : cellFragments.GetValueOrDefault(cell);
            if (cellFragment is not { } fragment || IsInCollapsedTracks(cell))
                return;

            firstRow = Math.Min(firstRow, cell.Row);
            lastRowEnd = Math.Max(lastRowEnd, Math.Min(rows, cell.EndRow + 1));

            // The border box of a cell ends at the middle of the grid lines (its borders are half of the collapsed borders)
            var rect = fragment.BorderBoxRect.Translate(GetOffsetInRoot(fragment) - _group.Origin);
            var endRow = Math.Min(rows, cell.EndRow + 1);
            AddColumnLines(cell, rect);
            if (fragment.IsFirstFragment || sliceStarts is null)
            {
                rowLines[range.GetLineIndex(cell.Row)] ??= GetEdge(rect, writingDirection.BlockStart);
            }
            else
            {
                sliceStarts[range.GetRowIndex(cell.Row)] ??= GetEdge(rect, writingDirection.BlockStart);
            }

            if (fragment.IsLastFragment || sliceEnds is null)
            {
                rowLines[range.GetLineIndex(endRow)] ??= GetEdge(rect, writingDirection.BlockEnd);
            }
            else
            {
                sliceEnds[range.GetRowIndex(endRow - 1)] ??= GetEdge(rect, writingDirection.BlockEnd);
            }
        }

        bool IsInCollapsedTracks(TableCell cell)
        {
            var allRowsCollapsed = true;
            for (var row = cell.Row; row < Math.Min(rows, cell.EndRow + 1) && allRowsCollapsed; row++)
            {
                allRowsCollapsed = model.Rows[row].IsCollapsed;
            }

            if (allRowsCollapsed)
                return true;

            for (var column = cell.Column; column < Math.Min(columns, cell.EndColumn + 1); column++)
            {
                if (!model.Columns[column].IsCollapsed)
                    return false;
            }

            return true;
        }

        BoxFragment? GetFirstCellFragment(ContainerBox cell)
        {
            for (var fragment = _engine.GetFirstFragment(cell); fragment is not null; fragment = fragment.NextFragmentOfBox)
            {
                if (fragment is BoxFragment box)
                    return box;
            }

            return null;
        }

        // A grid line inside of a spanning cell that is the edge of no cell (no cell originates in the tracks that the cell spans)
        // has no position: the tracks before it are empty, so the segments of the edges of the spanning cell are painted along
        // the last track that it spans
        // (the cells of the other fragments of the table fill the lines too)
        if (Array.Exists(columnLines, position => position is null))
        {
            foreach (var cell in state.ColumnSpanningCells)
            {
                FillInteriorLines(columnLines, cell.Column, Math.Min(columns, cell.EndColumn + 1));
            }
        }

        foreach (var range in ranges.Ranges)
        {
            foreach (var cell in GetCells(range))
            {
                FillInteriorLines(rowLines, range.GetLineIndex(cell.Row), range.GetLineIndex(Math.Min(rows, cell.EndRow + 1)));
            }
        }

        static void FillInteriorLines(double?[] lines, int start, int end)
        {
            for (var line = start + 1; line < end; line++)
            {
                lines[line] ??= lines[line - 1];
            }
        }

        // The lines on both sides of collapsed tracks are one line (see TableCollapsedBorders), painted once; the segments along
        // the collapsed tracks are not painted
        for (var line = 0; line <= columns; line++)
        {
            columnLines[borders.GetMergedColumnLine(line)] ??= columnLines[line];
        }

        foreach (var range in ranges.Ranges)
        {
            for (var line = range.Start; line <= range.End; line++)
            {
                if (rowLines[range.GetLineIndex(line)] is { } position)
                {
                    rowLines[ranges.GetLineIndex(borders.GetMergedRowLine(line))] ??= position;
                }
            }
        }

        var segments = new List<(TableCollapsedBorders.Edge Edge, PhysicalRect Rect, bool Vertical, int Position)>(Math.Min(interiorInline.Length + interiorBlock.Length, 1024));
        foreach (var range in ranges.Ranges)
        {
            for (var row = range.Start; row < range.End; row++)
            {
                AddInlineSegments(row, range.GetRowIndex(row), range.GetLineIndex(row));
            }
        }

        void AddInlineSegments(int row, int rowIndex, int lineIndex)
        {
            if (model.Rows[row].IsCollapsed || (rowLines[lineIndex] ?? sliceStarts?[rowIndex]) is not { } start || (rowLines[lineIndex + 1] ?? sliceEnds?[rowIndex]) is not { } end)
                return;

            for (var line = 0; line <= columns; line++)
            {
                var edge = borders.GetInlineSegment(row, line);
                if (!edge.IsVisible || borders.GetMergedColumnLine(line) != line || interiorInline[(rowIndex * (columns + 1)) + line] || columnLines[line] is not { } position)
                    continue;

                // Extended by half of the widest border of the row lines at each end (not at the edge of a fragment of the row)
                var (first, last) = start <= end ? (start, end) : (end, start);
                var startWidth = rowLines[lineIndex] is null ? 0 : MaxBlockWidth(row, line);
                var endWidth = rowLines[lineIndex + 1] is null ? 0 : MaxBlockWidth(row + 1, line);
                var before = start <= end ? startWidth : endWidth;
                var after = start <= end ? endWidth : startWidth;
                segments.Add((edge, GetSegmentRect(position, edge.Width, first - (before / 2), last + (after / 2), alongBlockAxis: true), horizontal, (row * (columns + 1)) + line));
            }
        }

        // As in Blink, a row line at a break between two fragments of the table (its border is half in each fragment) meets
        // the column lines of the rows of the fragment only: its segments are extended by half of their borders (not of the
        // borders of the rows of the other fragment); at the block-start edge of a fragment, the border of the column line at
        // the inline-end joint of a segment covers the joint (it is painted after the segment)
        var fragmentStartLine = isFragmented && !grid.IsFirstFragment ? firstRow : -1;
        var fragmentEndLine = isFragmented && !grid.IsLastFragment ? lastRowEnd : -1;
        foreach (var range in ranges.Ranges)
        {
            for (var line = range.Start; line <= range.End; line++)
            {
                AddBlockSegments(line, range.GetLineIndex(line));
            }
        }

        void AddBlockSegments(int line, int lineIndex)
        {
            if (borders.GetMergedRowLine(line) != line || rowLines[lineIndex] is not { } position)
                return;

            for (var column = 0; column < columns; column++)
            {
                var edge = borders.GetBlockSegment(line, column);
                if (!edge.IsVisible || model.Columns[column].IsCollapsed || interiorBlock[(lineIndex * columns) + column] || columnLines[column] is not { } start || columnLines[column + 1] is not { } end)
                    continue;

                var (first, last) = start <= end ? (start, end) : (end, start);
                var above = line != fragmentStartLine;
                var below = line != fragmentEndLine;
                var startJoint = MaxInlineWidth(line, column, above, below);
                var endJoint = line == fragmentStartLine ? -MaxInlineWidth(line, column + 1, above, below) : MaxInlineWidth(line, column + 1, above, below);
                var before = start <= end ? startJoint : endJoint;
                var after = start <= end ? endJoint : startJoint;
                segments.Add((edge, GetSegmentRect(position, edge.Width, first - (before / 2), last + (after / 2), alongBlockAxis: false), !horizontal, (line * (columns + 1)) + column));
            }
        }

        // The rectangle of a segment centered on a grid line: it runs along the block axis of the table (a column line) or along
        // its inline axis (a row line), which is the vertical axis for a column line of a horizontal table and for a row line of a
        // vertical table
        PhysicalRect GetSegmentRect(double position, double width, double start, double end, bool alongBlockAxis)
        {
            var near = SnapToDevicePixels(position - (width / 2));
            var snappedStart = SnapToDevicePixels(start);
            var length = SnapToDevicePixels(end) - snappedStart;
            return alongBlockAxis == horizontal ? new PhysicalRect(near, snappedStart, width, length) : new PhysicalRect(snappedStart, near, length, width);
        }

        static double GetEdge(PhysicalRect rect, PhysicalSide side) => side switch
        {
            PhysicalSide.Top => rect.Top,
            PhysicalSide.Right => rect.Right,
            PhysicalSide.Bottom => rect.Bottom,
            _ => rect.Left,
        };

        // The borders with the lowest precedence first. Between the borders that only differ in color, the one that starts
        // further to the block-start, then to the inline-start, side of the table covers the corner (as in Blink and WebKit, WPT
        // css/CSS2/tables/border-conflict-element-001d.xht: the corner has the color of the border of the cell before it), and the
        // column line is below the row line that starts at the same corner
        segments.Sort((a, b) => TableCollapsedBorders.Compare(a.Edge, b.Edge) is not 0 and var result ? result
            : b.Position.CompareTo(a.Position) is not 0 and var positions ? positions
            : (a.Vertical != horizontal).CompareTo(b.Vertical != horizontal));

        // A border on a grid line that is at a break is half in each fragment of the table: the borders are clipped by the
        // fragment in the block axis
        var gridRect = isFragmented ? grid.BorderBoxRect.Translate(GetOffsetInRoot(grid) - _group.Origin) : default;
        foreach (var (edge, segmentRect, vertical, _) in segments)
        {
            var rect = segmentRect;
            if (isFragmented)
            {
                if (horizontal)
                {
                    var top = Math.Max(rect.Top, gridRect.Top);
                    rect = new PhysicalRect(rect.Left, top, rect.Width, Math.Max(0, Math.Min(rect.Bottom, gridRect.Bottom) - top));
                }
                else
                {
                    var left = Math.Max(rect.Left, gridRect.Left);
                    rect = new PhysicalRect(left, rect.Top, Math.Max(0, Math.Min(rect.Right, gridRect.Right) - left), rect.Height);
                }
            }

            var color = GetColor(edge.Owner!, edge.Side switch
            {
                PhysicalSide.Top => "border-top-color",
                PhysicalSide.Right => "border-right-color",
                PhysicalSide.Bottom => "border-bottom-color",
                _ => "border-left-color",
            });
            if (color.IsTransparent || rect.IsEmpty || IsOutsideOfWindow(rect.Translate(_group.Origin)))
                continue;

            BorderPainter.PaintRule(_builder, rect, vertical, edge.Style, color, edge.Owner!.Element, _devicePixelRatio);
        }

        // The widest border of the segments of a row line that meet a column line
        // (the ones of the visible tracks next to the line: the segments along the collapsed tracks are not painted)
        double MaxBlockWidth(int rowLine, int columnLine)
        {
            var width = 0d;
            var before = columnLine - 1;
            while (before >= 0 && model.Columns[before].IsCollapsed)
            {
                before--;
            }

            if (before >= 0 && borders.GetBlockSegment(rowLine, before) is { IsVisible: true } left)
            {
                width = left.Width;
            }

            var after = columnLine;
            while (after < columns && model.Columns[after].IsCollapsed)
            {
                after++;
            }

            if (after < columns && borders.GetBlockSegment(rowLine, after) is { IsVisible: true } right)
            {
                width = Math.Max(width, right.Width);
            }

            return width;
        }

        // (the segments of the column line before the row line and the ones after it, as requested)
        double MaxInlineWidth(int rowLine, int columnLine, bool includeAbove, bool includeBelow)
        {
            var width = 0d;
            var before = rowLine - 1;
            while (before >= 0 && model.Rows[before].IsCollapsed)
            {
                before--;
            }

            if (includeAbove && before >= 0 && borders.GetInlineSegment(before, columnLine) is { IsVisible: true } above)
            {
                width = above.Width;
            }

            var after = rowLine;
            while (after < rows && model.Rows[after].IsCollapsed)
            {
                after++;
            }

            if (includeBelow && after < rows && borders.GetInlineSegment(after, columnLine) is { IsVisible: true } below)
            {
                width = Math.Max(width, below.Width);
            }

            return width;
        }
    }

    /// <summary>Returns the fragments of the cells of a table that are in a fragment of its grid (the first one of each cell).</summary>
    private static Dictionary<TableCell, BoxFragment> GetCellFragments(TableState state, BoxFragment grid)
    {
        var result = new Dictionary<TableCell, BoxFragment>(ReferenceEqualityComparer.Instance);
        AddCells(grid);
        return result;

        void AddCells(BoxFragment parent)
        {
            foreach (var child in parent.ChildrenSpan)
            {
                if (child is not BoxFragment fragment)
                    continue;

                if (fragment.Box.Display.Internal == DisplayInternal.TableCell)
                {
                    if (state.GetCell(fragment.Box) is { } cell)
                    {
                        result.TryAdd(cell, fragment);
                    }
                }
                else if (IsTablePart(fragment.Box))
                {
                    AddCells(fragment);
                }
            }
        }
    }

    /// <summary>
    /// Returns the rows whose grid lines can have a position in a fragment of a table: the rows of its cells and the ones connected
    /// to them by spanning cells (<see cref="TableState.GetRowBlock"/>), the rows after them (the position of their first line is
    /// the one of the lines inside of the cells that start there), and the rows of the lines merged with their lines across
    /// collapsed rows.
    /// </summary>
    /// <param name="includesPreviousRows">Whether the visible rows before the ones of the cells are returned too: the cells that end at the first line of a row give its position before the ones that start there.</param>
    private static TableRowRanges GetPaintedRows(TableState state, TableCollapsedBorders borders, IEnumerable<TableCell> cells, bool includesPreviousRows)
    {
        var ranges = new List<(int Start, int End)>();
        foreach (var cell in cells)
        {
            // (the cells are in the order of the rows: most of them are in the rows of the previous one)
            var (start, end) = state.GetRowBlock(cell.Row);
            if (end < borders.RowCount)
            {
                end = state.GetRowBlock(end).End;
            }

            if (ranges.Count > 0 && ranges[^1].Start <= start && ranges[^1].End >= end)
                continue;

            ranges.Add((start, end));
            var firstLine = AddMergedRows(start);
            if (includesPreviousRows && firstLine > 0)
            {
                var previous = state.GetRowBlock(firstLine - 1);
                ranges.Add(previous);
                AddMergedRows(previous.Start);
            }
        }

        ranges.Sort();
        var merged = new List<(int Start, int End)>();
        foreach (var range in ranges)
        {
            if (merged.Count > 0 && range.Start <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, range.End));
            }
            else
            {
                merged.Add(range);
            }
        }

        return new TableRowRanges(merged);

        // Adds the rows of the line that a line is merged with, and returns the first line of the rows
        int AddMergedRows(int line)
        {
            while (borders.GetMergedRowLine(line) is var mergedLine && mergedLine < line)
            {
                var block = state.GetRowBlock(mergedLine);
                ranges.Add(block);
                line = block.Start;
            }

            return line;
        }
    }

    /// <summary>Consecutive rows of a table: the index of its first row in the rows of a <see cref="TableRowRanges"/>, and the one of its first grid line in their grid lines.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct TableRowRange(int Start, int End, int FirstRowIndex, int FirstLineIndex)
    {
        public int GetRowIndex(int row) => FirstRowIndex + row - Start;

        public int GetLineIndex(int line) => FirstLineIndex + line - Start;
    }

    /// <summary>Some rows of a table, numbered in order, and the grid lines at their edges.</summary>
    private sealed class TableRowRanges
    {
        /// <summary>All the rows of a table.</summary>
        public TableRowRanges(int rows)
        {
            Ranges = [new TableRowRange(0, rows, 0, 0)];
        }

        /// <param name="ranges">The ranges of rows, in order, that neither overlap nor touch.</param>
        public TableRowRanges(List<(int Start, int End)> ranges)
        {
            Ranges = new TableRowRange[ranges.Count];
            var row = 0;
            for (var i = 0; i < ranges.Count; i++)
            {
                Ranges[i] = new TableRowRange(ranges[i].Start, ranges[i].End, row, row + i);
                row += ranges[i].End - ranges[i].Start;
            }
        }

        public TableRowRange[] Ranges { get; }

        public int RowCount => Ranges is [.., var last] ? last.GetRowIndex(last.End) : 0;

        public int LineCount => RowCount + Ranges.Length;

        /// <summary>Returns the index of a grid line at the edge of one of the rows.</summary>
        public int GetLineIndex(int line)
        {
            foreach (var range in Ranges)
            {
                if (line <= range.End)
                    return range.GetLineIndex(line);
            }

            throw new ArgumentOutOfRangeException(nameof(line));
        }
    }
}
