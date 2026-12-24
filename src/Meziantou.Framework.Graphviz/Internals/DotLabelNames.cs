using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.Graphviz.Internals;

/// <summary>The names that replace the escapes of a label: <c>\N</c>, <c>\G</c>, <c>\E</c>, <c>\T</c> and <c>\H</c>. A name the element does not have is replaced by nothing, and so is <c>\L</c>.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct DotLabelNames(string? Node = null, string? Graph = null, string? Tail = null, string? EdgeOperator = null, string? Head = null)
{
    public static bool IsNameEscape(char escape) => escape is 'N' or 'G' or 'E' or 'T' or 'H' or 'L';

    public long GetLength(char escape)
    {
        // The name of an edge is not built: it can be as long as the DOT text, for each edge
        if (escape is 'E')
            return (long)(Tail?.Length ?? 0) + (EdgeOperator?.Length ?? 0) + (Head?.Length ?? 0);

        return GetName(escape)?.Length ?? 0;
    }

    public void AppendTo(StringBuilder builder, char escape)
    {
        if (escape is 'E')
        {
            builder.Append(Tail).Append(EdgeOperator).Append(Head);
        }
        else
        {
            builder.Append(GetName(escape));
        }
    }

    private string? GetName(char escape) => escape switch
    {
        'N' => Node,
        'G' => Graph,
        'T' => Tail,
        'H' => Head,
        _ => null,
    };
}
