using Meziantou.Framework.Language.InternalSyntax;
using Green = Meziantou.Framework.Language.Xml.Syntax.InternalSyntax;

namespace Meziantou.Framework.Language.Xml;

/// <summary>Compares what two documents say, whatever their layout.</summary>
internal static class XmlDocumentComparer
{
    private enum ItemKind
    {
        StartTag,
        EmptyElement,
        EndTag,
        AttributeName,
        AttributeValue,
        Text,
        CData,
        Comment,
        ProcessingInstructionTarget,
        ProcessingInstructionData,
        DocumentType,
    }

    /// <summary>Determines whether two well-formed documents are the same but for their layout.</summary>
    public static bool AreEquivalent(GreenNode left, GreenNode right) => GetItems(left).SequenceEqual(GetItems(right));

    /// <summary>Lists what a document holds, in document order and without its layout.</summary>
    private static IEnumerable<Item> GetItems(GreenNode document)
    {
        // A stack rather than recursion, so a deep document cannot overflow the call stack.
        var pending = new Stack<Container>();
        var current = new Container(document.GetSlot(0), IsWhitespaceIgnored: true, Index: 0);
        while (true)
        {
            if (current.Index == XmlLayout.GetCount(current.Nodes))
            {
                if (!pending.TryPop(out current))
                    yield break;

                yield return new Item(ItemKind.EndTag, "");
                continue;
            }

            var node = XmlLayout.GetItem(current.Nodes, current.Index);
            current = current with { Index = current.Index + 1 };
            switch ((SyntaxKind)node.RawKind)
            {
                case SyntaxKind.XmlElement:
                    foreach (var item in GetTagItems(ItemKind.StartTag, node.GetRequiredSlot(0)))
                        yield return item;

                    pending.Push(current);
                    // As in the formatter, what is inside an element whose whitespace counts is content too
                    current = new Container(node.GetSlot(1), current.IsWhitespaceIgnored && XmlLayout.HasLayoutWhitespace(node), Index: 0);
                    break;

                case SyntaxKind.XmlEmptyElement:
                    foreach (var item in GetTagItems(ItemKind.EmptyElement, node))
                        yield return item;

                    break;

                case SyntaxKind.XmlText:
                    if (!current.IsWhitespaceIgnored)
                        yield return new Item(ItemKind.Text, Green.CharacterData.Canonicalize(XmlLayout.GetText(node, 0), isAttribute: false));

                    break;

                case SyntaxKind.XmlCDataSection:
                    yield return new Item(ItemKind.CData, Green.CharacterData.NormalizeLineBreaks(XmlLayout.GetText(node, 1)));
                    break;

                case SyntaxKind.XmlComment:
                    yield return new Item(ItemKind.Comment, Green.CharacterData.NormalizeLineBreaks(XmlLayout.GetText(node, 1)));
                    break;

                case SyntaxKind.XmlProcessingInstruction:
                    yield return new Item(ItemKind.ProcessingInstructionTarget, XmlLayout.GetText(node, 1));
                    yield return new Item(ItemKind.ProcessingInstructionData, Green.CharacterData.NormalizeLineBreaks(XmlLayout.GetText(node, 2)));
                    break;

                case SyntaxKind.XmlDocumentType:
                    yield return new Item(ItemKind.DocumentType, CanonicalizeDocumentType(XmlLayout.GetText(node, 1) + node.GetRequiredSlot(2).ToFullString()));
                    break;
            }
        }
    }

    private static IEnumerable<Item> GetTagItems(ItemKind kind, GreenNode tag)
    {
        yield return new Item(kind, XmlLayout.GetText(tag, 1));

        var attributes = tag.GetSlot(2);
        var count = XmlLayout.GetCount(attributes);
        for (var i = 0; i < count; i++)
        {
            var attribute = XmlLayout.GetItem(attributes, i);
            yield return new Item(ItemKind.AttributeName, XmlLayout.GetText(attribute, 0));
            yield return new Item(ItemKind.AttributeValue, Green.CharacterData.Canonicalize(XmlLayout.GetText(attribute, 3), isAttribute: true));
        }
    }

    /// <summary>Writes a document type declaration with as little whitespace as possible, and double quotes where they can be.</summary>
    private static string CanonicalizeDocumentType(string text)
    {
        text = Green.CharacterData.NormalizeLineBreaks(text);
        var result = new StringBuilder(text.Length);
        var index = 0;
        while (index < text.Length)
        {
            var end = text[index] switch
            {
                '"' or '\'' => FindEnd(text[index].ToString(), index + 1),
                '<' when StartsWith("<!--") => FindEnd("-->", index + 4),
                '<' when StartsWith("<?") => FindEnd("?>", index + 2),
                _ => index,
            };

            if (end > index)
            {
                var part = text.AsSpan(index, end - index);
                if (part is ['\'', .. var literal, '\''] && !literal.Contains('"'))
                {
                    result.Append('"').Append(literal).Append('"');
                }
                else
                {
                    result.Append(part);
                }

                index = end;
                continue;
            }

            if (!SyntaxFacts.IsWhitespace(text[index]))
            {
                result.Append(text[index]);
                index++;
                continue;
            }

            while (index < text.Length && SyntaxFacts.IsWhitespace(text[index]))
            {
                index++;
            }

            // Nothing needs whitespace next to the delimiters
            if (result is [.., not ('[' or ']' or '<' or '>')] && index < text.Length && text[index] is not ('[' or ']' or '<' or '>'))
            {
                result.Append(' ');
            }
        }

        return result.ToString();

        bool StartsWith(string value) => string.CompareOrdinal(text, index, value, 0, value.Length) == 0;

        int FindEnd(string value, int start)
        {
            var position = text.IndexOf(value, start, StringComparison.Ordinal);

            return position < 0 ? text.Length : position + value.Length;
        }
    }

    private readonly record struct Item(ItemKind Kind, string Text);

    /// <summary>The nodes being read, and the index of the next one.</summary>
    private readonly record struct Container(GreenNode? Nodes, bool IsWhitespaceIgnored, int Index);
}
