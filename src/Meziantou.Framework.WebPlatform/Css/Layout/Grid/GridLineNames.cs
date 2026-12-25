namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>The explicitly-assigned names of the lines of an axis of a grid (https://drafts.csswg.org/css-grid-2/#named-lines).</summary>
/// <param name="lines">The names of each line (null when a line has none), without duplicates.</param>
internal sealed class GridLineNames(string[]?[] lines)
{
    private Dictionary<string, List<int>>? _linesByName;

    /// <summary>The names of each line, null when a line has none.</summary>
    public string[]?[] Lines => lines;

    /// <summary>Returns the lines (in increasing order) that have a name, or null.</summary>
    public List<int>? GetLines(string name)
    {
        // (the index is only needed by the grids whose items use a line name)
        if (_linesByName is null)
        {
            _linesByName = new Dictionary<string, List<int>>(StringComparer.Ordinal);
            for (var line = 0; line < lines.Length; line++)
            {
                foreach (var lineName in lines[line] ?? [])
                {
                    if (!_linesByName.TryGetValue(lineName, out var linesOfName))
                    {
                        _linesByName[lineName] = linesOfName = [];
                    }

                    // (a list of line names may repeat a name)
                    if (linesOfName.Count == 0 || linesOfName[^1] != line)
                    {
                        linesOfName.Add(line);
                    }
                }
            }
        }

        return _linesByName.GetValueOrDefault(name);
    }

    /// <summary>Returns whether two axes have the same names on the same lines.</summary>
    public static bool HaveSameContent(GridLineNames? names, GridLineNames? other)
    {
        if (ReferenceEquals(names, other))
            return true;

        if (names is null || other is null || names.Lines.Length != other.Lines.Length)
            return false;

        for (var line = 0; line < names.Lines.Length; line++)
        {
            var (lineNames, otherNames) = (names.Lines[line], other.Lines[line]);
            if (!ReferenceEquals(lineNames, otherNames) && (lineNames is null || otherNames is null || !lineNames.AsSpan().SequenceEqual(otherNames)))
                return false;
        }

        return true;
    }
}

/// <summary>
/// The names that the lines of a subgridded axis receive from the parent grid: the explicitly-assigned line names of the
/// corresponding lines of the parent (https://drafts.csswg.org/css-grid-2/#subgrid-line-name-inheritance), which the parent may
/// itself inherit, and the implicitly-assigned names of the named areas of the parent that the subgrid overlaps
/// (https://drafts.csswg.org/css-grid-2/#subgrid-area-inheritance).
/// </summary>
/// <remarks>
/// The names are not copied: the instance refers to the names of the parent, and the lines are searched when an item of the subgrid
/// uses a name. A grid may have thousands of named lines and thousands of subgrids.
/// </remarks>
internal sealed class SubgridLineNames
{
    /// <summary>The explicitly-assigned names of the parent grid, by its explicit lines, or null.</summary>
    public GridLineNames? ParentNames { get; init; }

    /// <summary>The names that the parent grid inherits when it is itself a subgrid in the axis, by its explicit lines, or null.</summary>
    public SubgridLineNames? ParentInheritedNames { get; init; }

    /// <summary>The explicit line of the parent grid at the first line of the subgrid, or at its last line when <see cref="IsReversed"/> is true.</summary>
    public int ParentStart { get; init; }

    /// <summary>The number of tracks of the subgrid.</summary>
    public int Span { get; init; }

    /// <summary>Whether the lines of the subgrid are numbered in the opposite direction of the lines of the parent grid.</summary>
    public bool IsReversed { get; init; }

    /// <summary>The named areas of the parent grid that the subgrid overlaps, in the lines of the subgrid, or null.</summary>
    public List<(string Name, int Start, int End)>? Areas { get; init; }

    /// <summary>Adds the lines of the subgrid that have a name to a list (not sorted, a line may be added several times).</summary>
    public void AddLines(string name, ref List<int>? lines)
    {
        // (the areas that the parent grid itself inherits are in the areas of the subgrid when it overlaps them)
        foreach (var area in Areas ?? [])
        {
            if (IsEdgeName(name, area.Name, "-start"))
            {
                (lines ??= []).Add(area.Start);
            }

            if (IsEdgeName(name, area.Name, "-end"))
            {
                (lines ??= []).Add(area.End);
            }
        }

        // The line of the subgrid at a line of the current ancestor is (direction * line) + offset, for the lines from first to last
        var (direction, offset) = (1, 0);
        var (first, last) = (0, Span);
        for (var names = this; names is not null && first <= last; names = names.ParentInheritedNames)
        {
            // The lines of the ancestor in the lines of its parent
            var (parentFirst, parentLast) = names.IsReversed ? (names.Span - last, names.Span - first) : (first, last);
            (first, last) = (names.ParentStart + parentFirst, names.ParentStart + parentLast);
            if (names.IsReversed)
            {
                offset += direction * (names.ParentStart + names.Span);
                direction = -direction;
            }
            else
            {
                offset -= direction * names.ParentStart;
            }

            if (names.ParentNames?.GetLines(name) is { } parentLines)
            {
                var index = parentLines.BinarySearch(first);
                for (var i = index < 0 ? ~index : index; i < parentLines.Count && parentLines[i] <= last; i++)
                {
                    (lines ??= []).Add((direction * parentLines[i]) + offset);
                }
            }
        }

        static bool IsEdgeName(string name, string areaName, string suffix)
            => name.Length == areaName.Length + suffix.Length && name.StartsWith(areaName, StringComparison.Ordinal) && name.EndsWith(suffix, StringComparison.Ordinal);
    }

    /// <summary>Returns whether two subgrids inherit the same names on the same lines.</summary>
    public static bool HaveSameContent(SubgridLineNames? names, SubgridLineNames? other)
    {
        // (the subgrids of the same layout of a grid refer to the same names)
        while (!ReferenceEquals(names, other))
        {
            if (names is null || other is null
                || names.ParentStart != other.ParentStart || names.Span != other.Span || names.IsReversed != other.IsReversed
                || !HaveSameAreas(names.Areas, other.Areas)
                || !GridLineNames.HaveSameContent(names.ParentNames, other.ParentNames))
            {
                return false;
            }

            names = names.ParentInheritedNames;
            other = other.ParentInheritedNames;
        }

        return true;
    }

    private static bool HaveSameAreas(List<(string Name, int Start, int End)>? areas, List<(string Name, int Start, int End)>? otherAreas)
        => ReferenceEquals(areas, otherAreas) || (areas is not null && otherAreas is not null && areas.SequenceEqual(otherAreas));
}
