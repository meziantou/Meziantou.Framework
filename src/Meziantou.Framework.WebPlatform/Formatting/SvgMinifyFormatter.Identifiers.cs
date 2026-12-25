using System.Collections.Frozen;
using System.Text;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Formatting;

public sealed partial class SvgMinifyFormatter
{
    /// <summary>The attributes of all the elements whose value is an identifier or a list of identifiers separated by whitespace: the ARIA attributes.</summary>
    private static readonly FrozenSet<string> IdentifierListAttributes = FrozenSet.Create(StringComparer.Ordinal,
        "aria-actions", "aria-activedescendant", "aria-controls", "aria-describedby", "aria-details", "aria-errormessage", "aria-flowto", "aria-labelledby", "aria-owns");

    /// <summary>
    /// The attributes of the HTML elements whose value is an identifier or a list of identifiers. They have no meaning on the
    /// other elements, where their value is read like the one of an unknown attribute (<c>form="fill:url(#a)"</c> references
    /// <c>a</c>).
    /// </summary>
    private static readonly FrozenSet<string> HtmlIdentifierListAttributes = FrozenSet.Create(StringComparer.Ordinal,
        "for", "form", "list", "headers", "itemref", "popovertarget", "commandfor", "interestfor", "anchor");

    /// <summary>Returns the new name of an identifier that an attribute references, or null to keep it.</summary>
    /// <param name="id">The identifier.</param>
    /// <param name="canReplace">Whether the reference can be rewritten; when it cannot, the returned value is not used.</param>
    private delegate string? IdentifierReplacer(string id, bool canReplace);

    /// <summary>
    /// Calls <paramref name="replace"/> for each identifier that an attribute references, and returns the value of the attribute
    /// with the new names: the fragment of an <c>href</c> attribute, the <c>url()</c> of the presentation attributes and of the
    /// <c>style</c> attribute, the lists of identifiers of the ARIA attributes, and the timing attributes of the animations
    /// (<c>begin="a.end"</c>).
    /// </summary>
    private static string ReplaceIdentifierReferences(Element element, int index, string value, IdentifierReplacer replace)
    {
        var ns = element.GetAttributeNamespace(index);
        var name = element.GetAttributeLocalName(index);
        if (name == "href" && ns is null or Namespaces.XLink)
            return ReplaceUrlFragment(value, canReplace: true, replace) ?? value;

        if (ns is not null)
            return value;

        if (IdentifierListAttributes.Contains(name) || (element.IsHtmlNamespace && HtmlIdentifierListAttributes.Contains(name)))
            return ReplaceIdentifierList(value, replace);

        if (element.IsSvgNamespace && AnimationElements.Contains(element.LocalName))
        {
            if (name is "begin" or "end")
                return ReplaceList(value, item => ReplaceTimingIdentifier(item, replace));

            if (name is "values" or "to" or "from" or "by" &&
                element.GetAttributeValue("attributeName") is { } attributeName && InfraAscii.StripLeadingAndTrailingAsciiWhitespace(attributeName) is "href" or "xlink:href")
            {
                return ReplaceList(value, item => ReplaceUrlFragment(item, canReplace: true, replace));
            }
        }

        // The names of the functions can be escaped (u\72l())
        return value.Contains('(', StringComparison.Ordinal) && (value.Contains("url", StringComparison.OrdinalIgnoreCase) || value.Contains('\\', StringComparison.Ordinal))
            ? ReplaceCssUrls(value, replace)
            : value;

        static string ReplaceList(string value, Func<string, string?> replaceItem)
        {
            var items = value.Split(';');
            var changed = false;
            for (var i = 0; i < items.Length; i++)
            {
                if (replaceItem(items[i]) is { } item)
                {
                    items[i] = item;
                    changed = true;
                }
            }

            return changed ? string.Join(';', items) : value;
        }
    }

    /// <summary>
    /// Replaces the identifier of a URL that is only a fragment (<c>#a</c>). The fragment of another URL, and the one that is
    /// percent-encoded, may reference an element of the document: their identifier is not replaced. Returns null when the URL is
    /// not changed.
    /// </summary>
    private static string? ReplaceUrlFragment(string value, bool canReplace, IdentifierReplacer replace)
    {
        var url = InfraAscii.StripLeadingAndTrailingAsciiWhitespace(value);
        var hash = url.IndexOf('#');
        if (hash < 0 || hash == url.Length - 1)
            return null;

        var id = url[(hash + 1)..].ToString();
        if (id.Contains('%', StringComparison.Ordinal))
        {
            replace(Encoding.UTF8.GetString(PercentEncoding.PercentDecode(id)), canReplace: false);
            canReplace = false;
        }

        canReplace &= hash == 0;
        return replace(id, canReplace) is { } name && canReplace ? "#" + name : null;
    }

    private static string ReplaceIdentifierList(string value, IdentifierReplacer replace)
    {
        var builder = new StringBuilder(value.Length);
        var position = 0;
        while (position < value.Length)
        {
            var start = position;
            while (position < value.Length && !InfraAscii.IsAsciiWhitespace(value[position]))
            {
                position++;
            }

            if (position > start)
            {
                var id = value[start..position];
                builder.Append(replace(id, canReplace: true) ?? id);
            }

            while (position < value.Length && InfraAscii.IsAsciiWhitespace(value[position]))
            {
                builder.Append(value[position]);
                position++;
            }
        }

        return builder.ToString();
    }

    /// <summary>
    /// Replaces the identifier of a syncbase, event or repeat value (https://svgwg.org/specs/animations/#BeginValueListSyntax):
    /// <c>a.end</c>, <c>a.click+1s</c>, <c>a.repeat(2)</c>. The identifier of a value that has escaped characters, or several dots
    /// before its offset, is not replaced. Returns null when the value is not changed.
    /// </summary>
    private static string? ReplaceTimingIdentifier(string value, IdentifierReplacer replace)
    {
        var dot = value.IndexOf('.', StringComparison.Ordinal);
        var parenthesis = value.IndexOf('(', StringComparison.Ordinal);

        // A clock value (1.5s), an event of the element (click), or a function (accessKey(a), wallclock(...))
        if (dot < 0 || dot == value.Length - 1 || (parenthesis >= 0 && parenthesis < dot))
            return null;

        if (!value.Contains('\\', StringComparison.Ordinal) && IsSeparator(value, dot))
        {
            var id = value[..dot].Trim(' ', '\t', '\n', '\f', '\r');
            return replace(id, canReplace: true) is { } name ? name + value[dot..] : null;
        }

        // The identifier ends at one of the dots
        for (; dot >= 0; dot = IndexOfDot(value, dot + 1))
        {
            replace(value[..dot].Trim(' ', '\t', '\n', '\f', '\r').Replace("\\", "", StringComparison.Ordinal), canReplace: false);
        }

        return null;

        static int IndexOfDot(string value, int start) => value.AsSpan(start).IndexOf('.') is var index && index < 0 ? -1 : start + index;

        // Whether the first dot separates the identifier from the name: the name starts with a letter, and the next dot is in the offset
        static bool IsSeparator(string value, int dot)
        {
            if (!char.IsAsciiLetter(value[dot + 1]))
                return false;

            var nextDot = IndexOfDot(value, dot + 1);
            return nextDot < 0 || value.AsSpan(dot, nextDot - dot).ContainsAny('+', '-', '(');
        }
    }

    /// <summary>Replaces the identifiers of the <c>url()</c> functions of a CSS value or a declaration block.</summary>
    private static string ReplaceCssUrls(string value, IdentifierReplacer replace)
    {
        var tokenizer = new CssTokenizer(value);

        // The positions of the tokens are the ones of the preprocessed text
        var canReplace = tokenizer.Input == value;
        var tokens = new List<CssToken>();
        while (tokenizer.ConsumeToken() is { Type: not CssTokenType.EndOfFile } token)
        {
            if (token.Type != CssTokenType.Whitespace)
            {
                tokens.Add(token);
            }
        }

        var builder = new StringBuilder(value.Length);
        var position = 0;
        for (var i = 0; i < tokens.Count; i++)
        {
            var token = tokens[i];
            if (token.Type == CssTokenType.Url)
            {
                Replace(token.Start, token.End, token.Value, canReplace);
            }
            else if (token.Type == CssTokenType.Function && InfraAscii.EqualsIgnoreAsciiCase(token.Value, "url") && i + 1 < tokens.Count && tokens[i + 1].Type == CssTokenType.String)
            {
                // The function can have modifiers after the URL
                var hasEnd = i + 2 < tokens.Count && tokens[i + 2].Type == CssTokenType.RightParenthesis;
                Replace(token.Start, hasEnd ? tokens[i + 2].End : token.End, tokens[i + 1].Value, canReplace && hasEnd);
            }
        }

        return position == 0 ? value : builder.Append(value.AsSpan(position)).ToString();

        void Replace(int start, int end, string url, bool canReplace)
        {
            if (ReplaceUrlFragment(url, canReplace, replace) is { } newUrl)
            {
                builder.Append(value.AsSpan(position, start - position)).Append("url(").Append(newUrl).Append(')');
                position = end;
            }
        }
    }

    /// <summary>Returns the shortest names that are valid identifiers in CSS, in the URLs and in the timing attributes: <c>a</c>, <c>b</c>... <c>Z</c>, <c>aa</c>...</summary>
    private static IEnumerable<string> EnumerateIdentifiers()
    {
        const string Characters = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
        const int LetterCount = 52;
        for (var number = 0; ; number++)
        {
            var name = new StringBuilder();
            name.Append(Characters[number % LetterCount]);
            for (var rest = number / LetterCount; rest > 0; rest = (rest - 1) / Characters.Length)
            {
                name.Append(Characters[(rest - 1) % Characters.Length]);
            }

            yield return name.ToString();
        }
    }

    private sealed partial class Analyzer
    {
        /// <summary>The maximum number of times that the attributes that can be removed are determined again because identifiers are removed.</summary>
        private const int MaxIdentifierPasses = 4;

        /// <summary>Removes the identifiers that nothing references. Returns whether an identifier is removed.</summary>
        private bool RemoveUnreferencedIdentifiers()
        {
            if (CollectIdentifiers() is not { } usage)
                return false;

            var result = false;
            foreach (var (element, index, name) in usage.Identifiers)
            {
                if (!usage.References.Contains(name) && !usage.Reserved.Contains(name))
                {
                    _analysis.RemovedAttributes.Add((element, index));
                    result = true;
                }
            }

            if (RemoveUnreferenceableElements())
            {
                // More values can be rounded when the removed elements had content in fractions of a bounding box
                var hasBoundingBoxContent = Facts.HasBoundingBoxContent;
                UpdateFacts();
                if (hasBoundingBoxContent)
                {
                    RoundValues();
                }
            }

            return result;
        }

        /// <summary>Determines the new names of the identifiers, in the order of the document. The elements that have the same identifier still have the same one.</summary>
        private void RenameIdentifiers()
        {
            if (CollectIdentifiers() is not { } usage)
                return;

            // The references to the identifiers that the document does not have must not reference another element
            var names = usage.Identifiers.Select(identifier => identifier.Name).ToHashSet(StringComparer.Ordinal);
            var keptNames = names.Where(usage.Reserved.Contains).ToHashSet(StringComparer.Ordinal);
            usage.Reserved.UnionWith(usage.References.Where(reference => !names.Contains(reference)));
            using var newNames = EnumerateIdentifiers().Where(name => !usage.Reserved.Contains(name)).GetEnumerator();
            foreach (var (_, _, name) in usage.Identifiers)
            {
                if (name.Length > 0 && !keptNames.Contains(name) && !_analysis.Identifiers.ContainsKey(name))
                {
                    newNames.MoveNext();
                    _analysis.Identifiers.Add(name, newNames.Current);
                }
            }
        }

        /// <summary>
        /// Collects the identifiers of the written SVG elements and the references to them. Returns null when all the identifiers
        /// are kept: the document has scripts, or a style sheet that is not known or that tests the <c>id</c> attribute. An
        /// identifier is reserved, so it is kept, when a reference to it cannot be rewritten: in a style sheet, in an attribute
        /// written as is, in an element that is not an SVG element or that is not written.
        /// </summary>
        private IdentifierUsage? CollectIdentifiers()
        {
            var facts = Facts;
            if (_analysis.KeepAttributeValues || facts.HasScripts || _analysis.IsAttributeValueKept("id"))
                return null;

            var identifiers = new List<(Element Element, int Index, string Name)>();
            var references = new HashSet<string>(StringComparer.Ordinal);

            // The case is ignored as the style sheets match the identifiers without case in the documents in quirks mode
            var reserved = new HashSet<string>(facts.StyleSheetReferences, StringComparer.OrdinalIgnoreCase);
            foreach (var element in EnumerateElements(root, _analysis.RemovedElements.Contains))
            {
                if (!_analysis.RemovedElements.Contains(element))
                {
                    AddElement(element, canReplace: element.IsSvgNamespace);
                }
            }

            // The elements that are not written
            var document = root as Document ?? root.NodeDocument;
            var treeRoot = root.GetRootNode();
            if (!ReferenceEquals(treeRoot, root))
            {
                foreach (var element in EnumerateElements(treeRoot, element => ReferenceEquals(element, root)))
                {
                    if (!ReferenceEquals(element, root))
                    {
                        AddElement(element, canReplace: false);
                    }
                }
            }

            if (!ReferenceEquals(treeRoot, document))
            {
                foreach (var element in EnumerateElements(document))
                {
                    AddElement(element, canReplace: false);
                }
            }

            return new IdentifierUsage(identifiers, references, reserved);

            void AddElement(Element element, bool canReplace)
            {
                for (var i = 0; i < element.AttributeCount; i++)
                {
                    if (_analysis.IsAttributeRemoved(element, i))
                        continue;

                    var value = element.GetAttributeValue(i);
                    var name = element.GetAttributeLocalName(i);
                    if (element.IsHtmlNamespace && name == "name")
                    {
                        // The fragment of a URL also references an element by its name (<a name="a">), after the identifiers
                        reserved.Add(value);
                    }

                    if (name == "id" && element.GetAttributeNamespace(i) is null)
                    {
                        if (canReplace)
                        {
                            identifiers.Add((element, i, value));
                        }
                        else
                        {
                            reserved.Add(value);
                        }

                        continue;
                    }

                    var canReplaceValue = canReplace && !_analysis.IsAttributeValueKept(name);
                    ReplaceIdentifierReferences(element, i, value, (id, canReplaceReference) =>
                    {
                        // (an element whose id attribute is empty has no identifier: nothing references it, e.g. begin=".click")
                        if (id.Length > 0)
                        {
                            (canReplaceValue && canReplaceReference ? references : reserved).Add(id);
                        }

                        return null;
                    });
                }
            }
        }

        /// <summary>The identifiers of the document and their references.</summary>
        /// <param name="Identifiers">The identifiers of the written SVG elements, in tree order.</param>
        /// <param name="References">The identifiers that are only referenced from places that can be rewritten.</param>
        /// <param name="Reserved">The identifiers that must keep their name, and that cannot be given to another element.</param>
        private sealed record IdentifierUsage(List<(Element Element, int Index, string Name)> Identifiers, HashSet<string> References, HashSet<string> Reserved);
    }
}
