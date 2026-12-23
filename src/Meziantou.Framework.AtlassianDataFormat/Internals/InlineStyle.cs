using System.Runtime.InteropServices;

namespace Meziantou.Framework.AtlassianDataFormat;

/// <summary>The marks of an inline node that are written in Markdown, with the destination and the title of its link.</summary>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct InlineStyle(InlineMarks Marks, string? Href = null, string? Title = null)
{
    public bool Has(InlineMarks mark) => (Marks & mark) != InlineMarks.None;

    public InlineStyle Add(InlineMarks mark) => this with { Marks = Marks | mark };

    public InlineStyle WithoutCode() => this with { Marks = Marks & ~InlineMarks.Code };

    /// <summary>Returns the marks that both styles have. The link is kept when it is the same.</summary>
    public InlineStyle Intersect(InlineStyle other)
    {
        var marks = Marks & other.Marks;
        if ((marks & InlineMarks.Link) == InlineMarks.None || !HasSameLink(other))
            return new InlineStyle(marks & ~InlineMarks.Link);

        return this with { Marks = marks };
    }

    /// <summary>Returns whether <paramref name="other"/> has the mark too, with the same destination and title when it is a link.</summary>
    public bool Shares(InlineMarks mark, InlineStyle other) => Has(mark) && other.Has(mark) && (mark is not InlineMarks.Link || HasSameLink(other));

    private bool HasSameLink(InlineStyle other) => string.Equals(Href, other.Href, StringComparison.Ordinal) && string.Equals(Title, other.Title, StringComparison.Ordinal);
}
