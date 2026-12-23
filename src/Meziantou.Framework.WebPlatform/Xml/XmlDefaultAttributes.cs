using System.Buffers;
using System.Runtime.InteropServices;
using System.Xml;

namespace Meziantou.Framework.WebPlatform.Xml;

/// <summary>
/// Limits the default attributes of the document type definitions (https://www.w3.org/TR/xml/#sec-attr-defaults), as the
/// expansion of the entities: a declaration of a few kilobytes adds its attributes to each element of the document. The time that
/// <see cref="XmlReader"/> takes to add them to an element is quadratic, so the declarations are counted before the first element.
/// </summary>
internal static class XmlDefaultAttributes
{
    /// <summary>The maximum number of default attributes that the elements of a document get.</summary>
    public const int MaxCountPerDocument = 1_000_000;

    /// <summary>The maximum number of default attributes declared for an element.</summary>
    public const int MaxCountPerElement = 1_000;

    // The replacement text of a parameter entity can contain declarations, whose characters can be character references: when
    // there are such entities, all the literals of the subset are considered as default values
    private const int MaxLiteralCountWithParameterEntities = 20_000;

    private static readonly SearchValues<char> LiteralChars = SearchValues.Create("\"'&");
    private static readonly SearchValues<char> DeclarationChars = SearchValues.Create("\"'>");

    /// <summary>Checks the internal subset of the current document type declaration.</summary>
    /// <exception cref="XmlException">There are too many default attributes.</exception>
    public static void CheckInternalSubset(XmlReader reader)
    {
        // The shortest attribute definition is: a ID ""
        var subset = reader.Value.AsSpan();
        if (subset.Length < MaxCountPerElement * " a ID ''".Length)
            return;

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var lookup = counts.GetAlternateLookup<ReadOnlySpan<char>>();
        var literalCharCount = 0;
        bool? hasParameterEntities = null;
        while (true)
        {
            var start = subset.IndexOf('<');
            if (start < 0)
                return;

            subset = subset[start..];
            if (subset.StartsWith("<!--", StringComparison.Ordinal))
            {
                subset = SkipAfter(subset, "-->");
                continue;
            }

            if (subset.StartsWith("<?", StringComparison.Ordinal))
            {
                subset = SkipAfter(subset, "?>");
                continue;
            }

            var declaration = subset;
            var literalCount = 0;
            while (true)
            {
                var end = subset.IndexOfAny(DeclarationChars);
                if (end < 0)
                    return;

                var c = subset[end];
                subset = subset[(end + 1)..];
                if (c == '>')
                    break;

                var literalEnd = subset.IndexOf(c);
                if (literalEnd < 0)
                    return;

                literalCount++;
                literalCharCount += 2 + subset[..literalEnd].CountAny(LiteralChars);
                subset = subset[(literalEnd + 1)..];
            }

            // (the subset is searched once: it can have as many declarations as literals)
            if (literalCharCount > 2 * MaxLiteralCountWithParameterEntities && (hasParameterEntities ??= reader.Value.Contains('%', StringComparison.Ordinal)))
                throw CreateException(reader);

            if (declaration.StartsWith("<!ATTLIST", StringComparison.Ordinal))
            {
                var name = declaration["<!ATTLIST".Length..].TrimStart(" \t\r\n");
                name = name[..Math.Max(0, name.IndexOfAny(" \t\r\n>"))];
                ref var count = ref CollectionsMarshal.GetValueRefOrAddDefault(lookup, name, out _);
                count += literalCount;
                if (count > MaxCountPerElement)
                    throw CreateException(reader);
            }
        }

        static ReadOnlySpan<char> SkipAfter(ReadOnlySpan<char> text, string value)
        {
            var index = text.IndexOf(value, StringComparison.Ordinal);
            return index < 0 ? [] : text[(index + value.Length)..];
        }
    }

    public static XmlException CreateException(XmlReader reader)
    {
        var position = reader as IXmlLineInfo;
        return new XmlException("The document type definition adds too many default attributes to the elements", innerException: null, position?.LineNumber ?? 0, position?.LinePosition ?? 0);
    }
}
