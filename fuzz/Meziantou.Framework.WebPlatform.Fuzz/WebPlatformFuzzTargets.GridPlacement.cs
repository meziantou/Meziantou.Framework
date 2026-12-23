using System.Globalization;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Css;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Fuzz;

/// <summary>
/// The targets of the placement of the grid items: the auto-placement (the items do not overlap, and with the dense packing no free area
/// precedes the one of an item), and the names that the lines of the nested subgrids inherit (the same as the ones copied from
/// parent to child).
/// </summary>
public static partial class WebPlatformFuzzTargets
{
    private const int GridPlacementMaxItems = 48;

    [FuzzTarget("webplatform-grid-placement", MaxLength = 1 + (GridPlacementMaxItems * 2))]
    [FuzzSeedSource(nameof(GetGridPlacementSeeds))]
    internal static void GridPlacementOfItems(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        // Each item is two bytes, one for each axis: the span (3 bits), whether the placement is definite (1 bit), and its start line
        var isDense = (data[0] & 128) != 0;
        var explicitColumns = 1 + (data[0] % 8);
        var count = Math.Min(GridPlacementMaxItems, (data.Length - 1) / 2);
        var columns = new GridAxisPlacement[count];
        var rows = new GridAxisPlacement[count];
        for (var i = 0; i < count; i++)
        {
            columns[i] = GetPlacement(data[1 + (i * 2)]);
            rows[i] = GetPlacement(data[2 + (i * 2)]);
        }

        var (isColumnDefinite, isRowDefinite) = (Array.ConvertAll(columns, column => column.IsDefinite), Array.ConvertAll(rows, row => row.IsDefinite));
        GridPlacement.PlaceItems(columns, rows, explicitColumns, explicitRows: 1, new GridAutoFlow(IsColumn: false, isDense));

        // The items in the order of the algorithm: the ones placed in both axes (they may overlap), the ones locked to a row, the others
        var occupied = new HashSet<(int Column, int Row)>();
        var firstColumn = 0;
        var firstRow = 0;
        var columnEnd = explicitColumns;
        for (var i = 0; i < count; i++)
        {
            if (isColumnDefinite[i])
            {
                firstColumn = Math.Min(firstColumn, columns[i].Start);
                columnEnd = Math.Max(columnEnd, columns[i].End);
            }

            if (isRowDefinite[i])
            {
                firstRow = Math.Min(firstRow, rows[i].Start);
            }
        }

        for (var phase = 0; phase < 3; phase++)
        {
            for (var i = 0; i < count; i++)
            {
                if (phase != (isRowDefinite[i] ? (isColumnDefinite[i] ? 0 : 1) : 2))
                    continue;

                if (phase != 0)
                {
                    FuzzAssert.True(IsFree(i, columns[i].Start, rows[i].Start), string.Create(CultureInfo.InvariantCulture, $"The item {i} overlaps another one"));
                    if (isDense)
                    {
                        CheckNoFreeAreaBefore(i, phase);
                    }
                }

                for (var row = rows[i].Start; row < rows[i].End; row++)
                {
                    for (var column = columns[i].Start; column < columns[i].End; column++)
                    {
                        occupied.Add((column, row));
                    }
                }
            }
        }

        static GridAxisPlacement GetPlacement(byte value)
        {
            var span = 1 + (value & 7);
            var start = (value >> 4) - 2;
            return (value & 8) != 0 ? GridAxisPlacement.Definite(start, start + span) : GridAxisPlacement.Auto(span);
        }

        bool IsFree(int item, int columnStart, int rowStart)
        {
            for (var row = rowStart; row < rowStart + rows[item].Span; row++)
            {
                for (var column = columnStart; column < columnStart + columns[item].Span; column++)
                {
                    if (occupied.Contains((column, row)))
                        return false;
                }
            }

            return true;
        }

        void CheckNoFreeAreaBefore(int item, int phase)
        {
            if (phase == 1)
            {
                for (var column = firstColumn; column < columns[item].Start; column++)
                {
                    FuzzAssert.True(!IsFree(item, column, rows[item].Start), string.Create(CultureInfo.InvariantCulture, $"The item {item} is at the column {columns[item].Start} instead of {column}"));
                }

                return;
            }

            for (var row = firstRow; row <= rows[item].Start; row++)
            {
                var start = isColumnDefinite[item] ? columns[item].Start : firstColumn;
                var end = row == rows[item].Start ? columns[item].Start - 1 : isColumnDefinite[item] ? start : columnEnd - columns[item].Span;
                for (var column = start; column <= end; column++)
                {
                    FuzzAssert.True(!IsFree(item, column, row), string.Create(CultureInfo.InvariantCulture, $"The item {item} is at {columns[item].Start},{rows[item].Start} instead of {column},{row}"));
                }
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetGridPlacementSeeds()
    {
        foreach (var isDense in new[] { false, true })
        {
            var options = (byte)((isDense ? 128 : 0) + 3);
            var suffix = isDense ? "-dense" : "-sparse";
            yield return ("grid-placement-large-spans" + suffix, [options, .. Enumerable.Repeat<byte[]>([2, 7], 20).SelectMany(item => item)]);
            yield return ("grid-placement-mixed-spans" + suffix, [options, .. Enumerable.Range(0, 40).SelectMany(i => new byte[] { (byte)(i % 4), (byte)(i * 5 % 7) })]);
            yield return ("grid-placement-definite" + suffix, [options, 0x28, 0x39, 0x59, 0x01, 1, 0x4A, 0, 0, 0x18, 1, 2, 2, 1, 0x4A, 0, 3]);
        }
    }

    [FuzzTarget("webplatform-subgrid-line-names", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetSubgridLineNamesSeeds))]
    internal static void SubgridLineNamesOfAncestors(ReadOnlySpan<byte> data)
    {
        const int TrackCount = 10;
        const int NameCount = 4;
        if (data.Length < TrackCount + 1)
            return;

        // The names of the lines of the outer grid (one bit for each name), then for each nested subgrid its start line, its span, whether
        // it is reversed, and the names of its own lines
        var parentNames = GetNames(data[..(TrackCount + 1)]);
        SubgridLineNames? inherited = null;
        var expected = Copy(parentNames.Lines);
        var position = TrackCount + 1;
        while (position + 1 < data.Length)
        {
            var parentSpan = expected.Length - 1;
            var start = data[position] % parentSpan;
            var span = 1 + ((data[position] >> 4) % (parentSpan - start));
            var isReversed = (data[position + 1] & 1) != 0;
            position += 2;

            inherited = new SubgridLineNames { ParentNames = parentNames, ParentInheritedNames = inherited, ParentStart = start, Span = span, IsReversed = isReversed };
            var lines = expected[start..(start + span + 1)];
            if (isReversed)
            {
                Array.Reverse(lines);
            }

            expected = Copy(lines);
            for (var name = 0; name < NameCount; name++)
            {
                List<int>? actual = null;
                inherited.AddLines(GetName(name), ref actual);
                var actualLines = (actual ?? []).Distinct().Order().ToArray();
                var expectedLines = Enumerable.Range(0, expected.Length).Where(line => expected[line].Contains(GetName(name))).ToArray();
                FuzzAssert.True(actualLines.AsSpan().SequenceEqual(expectedLines), $"The lines of {GetName(name)} are {string.Join(',', actualLines)} instead of {string.Join(',', expectedLines)}");
            }

            // The names of the subgrid itself, which its own subgrids inherit
            var ownNames = data[position..Math.Min(data.Length, position + span + 1)];
            position += ownNames.Length;
            parentNames = GetNames([.. ownNames, .. new byte[span + 1 - ownNames.Length]]);
            for (var line = 0; line <= span; line++)
            {
                expected[line] = [.. expected[line], .. parentNames.Lines[line] ?? []];
            }
        }

        static string GetName(int index) => ((char)('a' + index)).ToString();

        static string[][] Copy(string[]?[] lines) => Array.ConvertAll(lines, names => names ?? []);

        static GridLineNames GetNames(ReadOnlySpan<byte> values)
        {
            var lines = new string[]?[values.Length];
            for (var line = 0; line < lines.Length; line++)
            {
                var value = values[line];
                lines[line] = (value & 15) == 0 ? null : [.. Enumerable.Range(0, NameCount).Where(name => (value & (1 << name)) != 0).Select(GetName)];
            }

            return new GridLineNames(lines);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSubgridLineNamesSeeds()
    {
        byte[] outer = [1, 2, 4, 0, 3, 0, 5, 8, 0, 1, 15];
        yield return ("subgrid-line-names-nested", [.. outer, 0x62, 0, 1, 0, 0, 2, 0, 4, 0, 8, 0x31, 0, 0, 1]);
        yield return ("subgrid-line-names-reversed", [.. outer, 0x62, 1, 1, 0, 0, 2, 0, 4, 0, 8, 0x31, 1, 0, 1, 0, 0, 0x10, 1]);
        yield return ("subgrid-line-names-mixed", [.. outer, 0x90, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x71, 0, 0, 1, 2, 3, 0, 0, 0, 0, 0, 0x42, 1]);
    }
}
