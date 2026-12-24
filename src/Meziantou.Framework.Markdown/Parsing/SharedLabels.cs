namespace Meziantou.Framework.Markdown.Parsing;

/// <summary>
/// The labels of the definitions of a document, then the ones of the documents around it. The parts of the document that are
/// parsed alone, such as the cells of a grid table, share them: copying them for each part would take a time that is the number
/// of parts multiplied by the number of definitions.
/// </summary>
internal sealed class SharedLabels(IReadOnlySet<string> labels, SharedLabels? outer)
{
    public bool Contains(string label)
    {
        for (var current = this; current is not null; current = current.Outer)
        {
            if (current.Labels.Contains(label))
            {
                return true;
            }
        }

        return false;
    }

    private IReadOnlySet<string> Labels { get; } = labels;

    private SharedLabels? Outer { get; } = outer;
}
