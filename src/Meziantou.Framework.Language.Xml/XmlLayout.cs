using Meziantou.Framework.Language.InternalSyntax;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Language.Xml;

/// <summary>Tells the whitespace that only lays a document out from the whitespace that is part of its content.</summary>
/// <remarks>These read the text as it was written: a space written as a character reference is content (XML 1.0, section 3.2.1).</remarks>
internal static class XmlLayout
{
    /// <summary>Gets the number of nodes in a slot that holds a list, which holds the node itself when there is only one.</summary>
    public static int GetCount(GreenNode? list) => list is null ? 0 : list.IsList ? list.SlotCount : 1;

    /// <summary>Gets a node of a slot that holds a list.</summary>
    public static GreenNode GetItem(GreenNode? list, int index) => list!.IsList ? list.GetRequiredSlot(index) : list;

    /// <summary>Gets the text of a token of <paramref name="node"/>, without its trivia.</summary>
    public static string GetText(GreenNode node, int slot) => ((GreenToken)node.GetRequiredSlot(slot)).Text;

    /// <summary>
    /// Determines whether the whitespace between the children of an element only lays them out: the element has children,
    /// none of which is text or CDATA, and it does not ask for its whitespace to be kept.
    /// </summary>
    public static bool HasLayoutWhitespace(GreenNode element)
    {
        var content = element.GetSlot(1);
        var count = GetCount(content);
        var hasNonText = false;
        for (var i = 0; i < count; i++)
        {
            var node = GetItem(content, i);
            switch ((SyntaxKind)node.RawKind)
            {
                case SyntaxKind.XmlText:
                    if (!IsWhitespace(GetText(node, 0)))
                        return false;

                    break;

                case SyntaxKind.XmlCDataSection:
                    return false;

                default:
                    hasNonText = true;
                    break;
            }
        }

        return hasNonText && !IsSpacePreserved(element.GetRequiredSlot(0).GetSlot(2));
    }

    public static bool IsWhitespace(string text) => !text.AsSpan().ContainsAnyExcept(" \t\r\n");

    private static bool IsSpacePreserved(GreenNode? attributes)
    {
        var count = GetCount(attributes);
        for (var i = 0; i < count; i++)
        {
            var attribute = GetItem(attributes, i);
            if (GetText(attribute, 0) is "xml:space")
                return ((GreenToken)attribute.GetRequiredSlot(3)).ValueText is "preserve";
        }

        return false;
    }
}
