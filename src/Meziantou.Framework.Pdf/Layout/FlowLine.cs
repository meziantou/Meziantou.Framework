namespace Meziantou.Framework.Pdf.Layout;

/// <summary>A line of a paragraph: its fragments in logical order, its width and its vertical metrics, and the direction of its paragraph.</summary>
internal sealed record FlowLine(List<FlowFragment> Fragments, double Width, double Height, double Ascent, bool EndsParagraph, bool RightToLeft)
{
    private List<FlowFragment>? _words;

    /// <summary>Gets the fragments split into words and spaces, to justify the line.</summary>
    public List<FlowFragment> GetWords()
    {
        if (_words is not null)
            return _words;

        var words = new List<FlowFragment>();
        foreach (var fragment in Fragments)
        {
            var parts = fragment.Text.Split(' ');
            for (var i = 0; i < parts.Length; i++)
            {
                if (parts[i].Length > 0)
                {
                    words.Add(parts.Length == 1 ? fragment : fragment.WithText(parts[i]));
                }

                if (i + 1 < parts.Length)
                {
                    words.Add(fragment.WithText(" "));
                }
            }
        }

        _words = words;
        return words;
    }

    /// <summary>Gets the left of each fragment of a line, in the order of the text: they are displayed in the order of the directions of the text (UAX #9, rule L2).</summary>
    /// <param name="fragments">The fragments, or the words of a justified line.</param>
    /// <param name="x">The left of the line.</param>
    /// <param name="spaceExtra">The width added to the spaces between the words of a justified line.</param>
    public static double[] GetPositions(List<FlowFragment> fragments, double x, double spaceExtra)
    {
        var positions = new double[fragments.Count];
        var order = GetVisualOrder(fragments);
        for (var i = 0; i < positions.Length; i++)
        {
            var index = order is null ? i : order[i];
            positions[index] = x;
            x += GetPlacedWidth(fragments[index], spaceExtra);
        }

        return positions;
    }

    /// <summary>Gets the width of a word of a justified line, or of a space with the width added to it.</summary>
    public static double GetPlacedWidth(FlowFragment fragment, double spaceExtra) => fragment.Width + (fragment.Text == " " ? spaceExtra : 0);

    // The display order of the fragments, or null when it is their order
    private static int[]? GetVisualOrder(List<FlowFragment> fragments)
    {
        if (fragments.Count <= 1 || fragments[0].Level is null)
            return null;

        var levels = new byte[fragments.Count];
        for (var i = 0; i < levels.Length; i++)
        {
            levels[i] = fragments[i].Level ?? 0;
        }

        var order = new int[levels.Length];
        UnicodeBidi.GetVisualOrder(levels, order);
        return order;
    }
}
