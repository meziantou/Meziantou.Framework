using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.Markdown.Parsing;
using Meziantou.Framework.Markdown.Syntax.InternalSyntax;
using static Meziantou.Framework.Markdown.MarkdownGreenDocument;
using GreenNode = Meziantou.Framework.Language.InternalSyntax.GreenNode;
using GreenToken = Meziantou.Framework.Language.InternalSyntax.SyntaxToken;

namespace Meziantou.Framework.Markdown;

internal static partial class MarkdownGreenHtmlRenderer
{
    internal sealed partial class GreenWriter
    {
        // The attributes that the renderer writes for an element, which generic attributes cannot write again
        private static readonly string[] ImageAttributes = ["src", "alt"];
        private static readonly string[] ImageAttributesWithTitle = ["src", "alt", "title"];
        private static readonly string[] ListAttributesWithType = ["type"];
        private static readonly string[] ListAttributesWithStart = ["start"];
        private static readonly string[] ListAttributesWithTypeAndStart = ["type", "start"];
        private static readonly string[] FrameAttributes = ["src"];
        private static readonly string[] MathAttributes = ["display", "xmlns"];
        private static readonly string[] LinkAttributes = ["href"];
        private static readonly string[] LinkAttributesWithTitle = ["href", "title"];
        private static readonly string[] LinkAttributesWithRel = ["href", "rel"];
        private static readonly string[] LinkAttributesWithTitleAndRel = ["href", "title", "rel"];

        // The attributes of the nodes of the document, or null when none of its features gives attributes: most documents have none
        private Dictionary<MarkdownGreenNodeKey, NodeAttributes>? _nodeAttributes;

        // The attributes of the element of a node: the generic attributes, merged, and the ones that the options add
        private sealed class NodeAttributes
        {
            private bool _ownsClasses;
            private bool _ownsProperties;

            public string? Id { get; set; }

            /// <summary>Gets the classes of the generic attributes, except the ones of the first line of a block.</summary>
            public List<string>? Classes { get; private set; }

            /// <summary>Gets the properties of the generic attributes, in order: only the first one of each name is written.</summary>
            public List<KeyValuePair<string, string?>>? Properties { get; private set; }

            /// <summary>Gets or sets the classes of the attributes of the first line of a block, which come before the classes of the block.</summary>
            public List<string>? BlockLineClasses { get; set; }

            /// <summary>Gets the classes that Bootstrap adds after the generic attributes.</summary>
            public List<string>? ExtraClasses { get; private set; }

            /// <summary>Gets the properties that Bootstrap and the direction of the text add, unless the element has them.</summary>
            public List<KeyValuePair<string, string?>>? ExtraProperties { get; private set; }

            /// <summary>Gets or sets a value indicating whether the node is a paragraph whose attributes are for the next block, which is not written.</summary>
            public bool IsAttributesParagraph { get; set; }

            /// <summary>Gets or sets the id of the pragma line of a node that has no other id.</summary>
            public string? PragmaId { get; set; }

            /// <summary>Gets or sets the id of the pragma line of a block that has another id, which an anchor before the block, or at the start of a heading, has.</summary>
            public string? PragmaAnchor { get; set; }

            // The attributes of a syntax node are kept with its document: they are copied before they are changed
            public void AddClasses(List<string> classes)
            {
                if (classes.Count == 0)
                {
                    return;
                }

                if (Classes is null)
                {
                    Classes = classes;
                    return;
                }

                if (!_ownsClasses)
                {
                    Classes = [.. Classes];
                    _ownsClasses = true;
                }

                Classes.AddRange(classes);
            }

            public void AddClass(string? cssClass)
            {
                if (!string.IsNullOrEmpty(cssClass))
                {
                    AddClasses([cssClass]);
                }
            }

            public void AddProperties(List<KeyValuePair<string, string?>> properties)
            {
                if (properties.Count == 0)
                {
                    return;
                }

                if (Properties is null)
                {
                    Properties = properties;
                    return;
                }

                GetOwnProperties().AddRange(properties);
            }

            /// <summary>Adds a property, unless there is one with its name.</summary>
            public void AddProperty(string name, string? value, bool ifNotEmpty = false)
            {
                if ((!ifNotEmpty || !string.IsNullOrEmpty(value)) && (Properties is null || !Properties.Exists(property => string.Equals(property.Key, name, StringComparison.Ordinal))))
                {
                    GetOwnProperties().Add(new(name, value));
                }
            }

            public List<KeyValuePair<string, string?>> GetOwnProperties()
            {
                if (!_ownsProperties)
                {
                    Properties = [.. Properties ?? []];
                    _ownsProperties = true;
                }

                return Properties!;
            }

            public void AddExtraClass(string cssClass) => (ExtraClasses ??= []).Add(cssClass);

            public void AddExtraProperty(string name, string value) => (ExtraProperties ??= []).Add(new(name, value));

            /// <summary>Returns a copy, whose generic attributes can change.</summary>
            public NodeAttributes Clone()
            {
                var clone = (NodeAttributes)MemberwiseClone();
                clone._ownsClasses = false;
                clone._ownsProperties = false;
                return clone;
            }
        }

        // The attributes of the nodes of the document that is written
        private void CollectAttributes()
        {
            _nodeAttributes = null;
            if (_document.Root is not { } root)
            {
                return;
            }

            var extensions = _document.Options.Extensions;
            if (extensions.HasFlag(MarkdownExtensions.GenericAttributes) && (root.RareKinds & MarkdownRareKinds.GenericAttributes) != MarkdownRareKinds.None)
            {
                MergeGenericAttributes(GetGenericAttributes(_document));
            }

            if ((extensions & (MarkdownExtensions.Bootstrap | MarkdownExtensions.Globalization)) != MarkdownExtensions.None)
            {
                CollectExtraAttributes(root);
            }
        }

        private NodeAttributes GetOrAddAttributes(MarkdownGreenNodeKey key)
        {
            ref var attributes = ref CollectionsMarshal.GetValueRefOrAddDefault(_nodeAttributes ??= [], key, out _);
            return attributes ??= new NodeAttributes();
        }

        private NodeAttributes? GetAttributes(GreenNode node, int position) => _nodeAttributes?.GetValueOrDefault(new MarkdownGreenNodeKey(node, position));

        // The id of the last attributes wins, their classes are added, and the properties are all kept, in order
        private void MergeGenericAttributes(MarkdownGreenGenericAttributes genericAttributes)
        {
            foreach (var paragraph in genericAttributes.AttributesParagraphs)
            {
                GetOrAddAttributes(paragraph).IsAttributesParagraph = true;
            }

            foreach (var (target, parsed, isBlockLine) in genericAttributes.Items)
            {
                var merged = GetOrAddAttributes(target);
                var (properties, idProperty) = FilterProperties(parsed.Properties);
                merged.AddProperties(properties);
                if (isBlockLine)
                {
                    merged.BlockLineClasses = parsed.Classes;
                }
                else
                {
                    merged.AddClasses(parsed.Classes);
                }

                merged.Id = parsed.Id ?? merged.Id ?? idProperty;
            }
        }

        // The properties that the options allow. An id is the identifier of the element, which has the prefix of the ids, unless a #id
        // gives another one.
        private (List<KeyValuePair<string, string?>> Properties, string? IdProperty) FilterProperties(List<KeyValuePair<string, string?>> properties)
        {
            string? idProperty = null;
            List<KeyValuePair<string, string?>>? filtered = null;
            for (var i = 0; i < properties.Count; i++)
            {
                var property = properties[i];
                var isAllowed = _rendererOptions.AttributeFilter(property.Key);
                var isId = isAllowed && property.Key.Equals("id", StringComparison.OrdinalIgnoreCase);
                if (isId)
                {
                    idProperty ??= property.Value;
                }

                if (!isAllowed || isId)
                {
                    filtered ??= properties[..i];
                }
                else
                {
                    filtered?.Add(property);
                }
            }

            return (filtered ?? properties, idProperty);
        }

        // The generic attributes of a document and the elements that they are for
        private static MarkdownGreenGenericAttributes GetGenericAttributes(MarkdownGreenDocument document)
        {
            if (document.GenericAttributes is { } existing)
            {
                return existing;
            }

            var finder = new AttributeTargetFinder();
            finder.Visit(document.Root!, position: 0, block: null, isInTable: false);
            var genericAttributes = finder.ToGenericAttributes();
            document.GenericAttributes = genericAttributes;
            return genericAttributes;
        }

        // Finds the elements that the generic attributes are for, as MarkdownGenericAttributesSyntax.FindTargets does with the syntax
        // nodes: the attributes of the first line of a block come first, then the other ones
        private sealed class AttributeTargetFinder
        {
            // The blocks after the paragraphs that have only attributes
            private readonly Dictionary<MarkdownGreenNodeKey, MarkdownGreenNodeKey> _nextBlocks = [];
            private readonly List<MarkdownGreenAttributes> _blockLines = [];
            private readonly List<MarkdownGreenAttributes> _inlines = [];

            public MarkdownGreenGenericAttributes ToGenericAttributes() => new([.. _blockLines, .. _inlines], [.. _nextBlocks.Keys]);

            // The block is the one that the node is in, or the cell of a table of GFM. The block of a cell of a pipe table is the table.
            public void Visit(GreenNode node, int position, MarkdownGreenNodeKey? block, bool isInTable)
            {
                if (node.GetSlot(0) is not { } slot)
                {
                    return;
                }

                var kind = (SyntaxKind)node.RawKind;
                if (IsBlockSyntax(kind) || (kind == SyntaxKind.TableCell && isInTable))
                {
                    block = new MarkdownGreenNodeKey(node, position);
                }

                isInTable |= kind == SyntaxKind.Table;
                if (IsBlockContainer(kind))
                {
                    FindNextBlocks(slot, position);
                }

                var isAttributesParagraph = kind == SyntaxKind.Paragraph && _nextBlocks.ContainsKey(new MarkdownGreenNodeKey(node, position));
                var hasNodes = false;
                var previousIndex = -1;
                var previousPosition = 0;
                var childPosition = position;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (child.RawKind == (int)SyntaxKind.GenericAttributes)
                    {
                        AddTarget(child, new MarkdownGreenNodeKey(node, position), previousIndex < 0 ? null : GetChild(slot, previousIndex), previousPosition, previousIndex == 0, isAttributesParagraph && i == count - 1, block);
                    }
                    else
                    {
                        previousIndex = i;
                        previousPosition = childPosition;
                        hasNodes |= !child.IsToken;
                    }

                    childPosition += child.FullWidth;
                }

                if (!hasNodes)
                {
                    return;
                }

                childPosition = position;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (child is MarkdownNode { RareKinds: var rareKinds } && (rareKinds & MarkdownRareKinds.GenericAttributes) != MarkdownRareKinds.None)
                    {
                        Visit(child, childPosition, block, isInTable);
                    }

                    childPosition += child.FullWidth;
                }
            }

            private void FindNextBlocks(GreenNode slot, int position)
            {
                MarkdownGreenNodeKey? attributesParagraph = null;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);

                    // The definitions of abbreviations and footnotes are not in their container
                    if (IsBlockSyntax((SyntaxKind)child.RawKind) && child.RawKind is not ((int)SyntaxKind.AbbreviationDefinition or (int)SyntaxKind.FootnoteDefinition))
                    {
                        var key = new MarkdownGreenNodeKey(child, position);
                        if (attributesParagraph is { } paragraph)
                        {
                            _nextBlocks[paragraph] = key;
                        }

                        attributesParagraph = child.RawKind == (int)SyntaxKind.Paragraph && HasOnlyAttributes(child) ? key : null;
                    }

                    position += child.FullWidth;
                }
            }

            private static bool HasOnlyAttributes(GreenNode paragraph)
            {
                if (paragraph.GetSlot(0) is { } slot)
                {
                    var count = slot.IsList ? slot.SlotCount : 1;
                    for (var i = 0; i < count; i++)
                    {
                        if (GetChild(slot, i).RawKind != (int)SyntaxKind.GenericAttributes)
                        {
                            return false;
                        }
                    }
                }

                return true;
            }

            // The previous child is the one before the attributes, without the other attributes
            private void AddTarget(GreenNode attributes, MarkdownGreenNodeKey parent, GreenNode? previous, int previousPosition, bool isPreviousFirst, bool isLastOfAttributesParagraph, MarkdownGreenNodeKey? block)
            {
                // Attributes after a delimiter that is text are for no element, and the ones after whitespace are for the block
                var mark = GetFirstDirectToken(attributes) is Language.InternalSyntax.SyntaxTokenWithValue<int> token ? token.TypedValue : 0;
                if (mark == 1)
                {
                    return;
                }

                if (mark == 3)
                {
                    _blockLines.Add(new MarkdownGreenAttributes(parent, ParseAttributes(attributes), IsBlockLine: true));
                    return;
                }

                if (GetTarget(mark, parent, previous, previousPosition, isPreviousFirst, isLastOfAttributesParagraph, block) is { } target)
                {
                    _inlines.Add(new MarkdownGreenAttributes(target, ParseAttributes(attributes), IsBlockLine: false));
                }
            }

            private MarkdownGreenNodeKey? GetTarget(int mark, MarkdownGreenNodeKey parent, GreenNode? previous, int previousPosition, bool isPreviousFirst, bool isLastOfAttributesParagraph, MarkdownGreenNodeKey? block)
            {
                if (previous is GreenToken previousToken)
                {
                    // The attributes after a character of SmartyPants are for it, and it writes no attributes, except a dash
                    if (mark != 2 && previousToken.RawKind == (int)SyntaxKind.SmartyPantToken && previousToken is not Language.InternalSyntax.SyntaxTokenWithValue<int> { TypedValue: (int)MarkdownSmartyPant.EnDash or (int)MarkdownSmartyPant.EmDash })
                    {
                        return null;
                    }

                    // The ones after an opening delimiter are for the delimiter, which the emphasis replaces
                    if (isPreviousFirst && (SyntaxKind)parent.Node.RawKind is SyntaxKind.Emphasis or SyntaxKind.StrongEmphasis or SyntaxKind.Strikethrough or SyntaxKind.Subscript or SyntaxKind.Superscript or SyntaxKind.Inserted or SyntaxKind.Marked or SyntaxKind.CustomContainerInline or SyntaxKind.Citation)
                    {
                        return null;
                    }

                    // The line endings of a heading are text
                    if (previousToken.RawKind is (int)SyntaxKind.LineEndingToken or (int)SyntaxKind.HardLineBreakToken && block is not { Node.RawKind: (int)SyntaxKind.AtxHeading or (int)SyntaxKind.SetextHeading })
                    {
                        return null;
                    }
                }
                else if (mark != 2 && previous is not null && previous.RawKind > (int)SyntaxKind.ExtensionBlock && previous.RawKind != (int)SyntaxKind.Abbreviation)
                {
                    // The abbreviations are found after the attributes, in the text
                    return new MarkdownGreenNodeKey(previous, previousPosition);
                }

                if (isLastOfAttributesParagraph && block is { } paragraph && _nextBlocks.TryGetValue(paragraph, out var next))
                {
                    return next;
                }

                return block;
            }

            private static ParsedAttributes ParseAttributes(GreenNode attributes)
            {
                var text = "";
                if (attributes.GetSlot(0) is { } slot)
                {
                    var count = slot.IsList ? slot.SlotCount : 1;
                    for (var i = 0; i < count; i++)
                    {
                        // The attributes are most often one token
                        text += GetChild(slot, i) switch
                        {
                            GreenToken { RawKind: (int)SyntaxKind.AttributesToken } token => token.Text,
                            { RawKind: (int)SyntaxKind.LineEndingToken } => "\n",
                            _ => "",
                        };
                    }
                }

                return AttributesScanner.TryParse(text, 0, text.Length, out var parsed) >= 0 ? parsed! : new ParsedAttributes(null, [], []);
            }
        }

        // The attributes that Bootstrap and the direction of the text add
        private void CollectExtraAttributes(MarkdownNode root)
        {
            var extensions = _document.Options.Extensions;
            var collector = new ExtraAttributesCollector(this, extensions.HasFlag(MarkdownExtensions.Bootstrap), extensions.HasFlag(MarkdownExtensions.Globalization), extensions.HasFlag(MarkdownExtensions.PipeTables));
            _ = collector.Visit(root, position: 0);
        }

        private sealed class ExtraAttributesCollector(GreenWriter writer, bool bootstrap, bool globalization, bool pipeTables)
        {
            private MarkdownGreenNodeKey? _lastParagraph;

            // Returns whether the direction of the node is from right to left. The direction of a node is the one of its first child, down
            // to text, whose first strong character gives it.
            public bool Visit(GreenNode node, int position)
            {
                var kind = (SyntaxKind)node.RawKind;
                var key = new MarkdownGreenNodeKey(node, position);
                if (kind == SyntaxKind.Paragraph)
                {
                    _lastParagraph = key;
                }

                var lastParagraph = _lastParagraph;
                var isRightToLeft = VisitChildren(node, kind, position);
                if (bootstrap)
                {
                    AddBootstrapAttributes(node, kind, key, lastParagraph);
                }

                if (isRightToLeft && kind is not (SyntaxKind.TableHeaderRow or SyntaxKind.TableDelimiterRow or SyntaxKind.TableRow or SyntaxKind.TableCell or SyntaxKind.ListItem))
                {
                    var attributes = writer.GetOrAddAttributes(key);
                    attributes.AddExtraProperty("dir", "rtl");
                    if (kind is SyntaxKind.Table or SyntaxKind.PipeTable)
                    {
                        attributes.AddExtraProperty("align", "right");
                    }
                }

                return isRightToLeft;
            }

            private bool VisitChildren(GreenNode node, SyntaxKind kind, int position)
            {
                if (node.GetSlot(0) is not { } slot)
                {
                    return false;
                }

                var isRightToLeft = false;
                var firstContent = globalization && !HasNoDirection(kind) ? GetFirstContent(slot, kind) : -1;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (child is GreenToken token)
                    {
                        if (i == firstContent)
                        {
                            isRightToLeft = (SyntaxKind)token.RawKind switch
                            {
                                SyntaxKind.TextToken or SyntaxKind.EscapedCharacterToken => StartsWithRightToLeft(token, slot, i, count),
                                SyntaxKind.EmojiToken or SyntaxKind.ExtendedAutolinkToken => TextDirection.StartsWithRightToLeft(token.Text),
                                _ => false,
                            };
                        }
                    }
                    else
                    {
                        var isChildRightToLeft = Visit(child, position);
                        if (i == firstContent)
                        {
                            isRightToLeft = isChildRightToLeft;
                        }
                    }

                    position += child.FullWidth;
                }

                return isRightToLeft;
            }

            private void AddBootstrapAttributes(GreenNode node, SyntaxKind kind, MarkdownGreenNodeKey key, MarkdownGreenNodeKey? paragraphBefore)
            {
                switch (kind)
                {
                    case SyntaxKind.Image:
                        writer.GetOrAddAttributes(key).AddExtraClass("img-fluid");
                        break;

                    case SyntaxKind.Table or SyntaxKind.PipeTable or SyntaxKind.GridTable:
                        writer.GetOrAddAttributes(key).AddExtraClass("table");
                        break;

                    case SyntaxKind.BlockQuote:
                        writer.GetOrAddAttributes(key).AddExtraClass("blockquote");
                        break;

                    case SyntaxKind.Figure:
                        writer.GetOrAddAttributes(key).AddExtraClass("figure");
                        break;

                    case SyntaxKind.FigureCaption:
                        writer.GetOrAddAttributes(key).AddExtraClass("figure-caption");
                        break;

                    case SyntaxKind.Alert:
                        var attributes = writer.GetOrAddAttributes(key);
                        attributes.AddExtraClass("alert");
                        var alertKind = GetAlertKind(node);
                        if (alertKind.Length <= 16)
                        {
                            attributes.AddExtraClass(alertKind.ToString().ToUpperInvariant() switch
                            {
                                "NOTE" => "alert-primary",
                                "TIP" => "alert-success",
                                "IMPORTANT" => "alert-info",
                                "WARNING" => "alert-warning",
                                "CAUTION" => "alert-danger",
                                _ => "alert-dark",
                            });
                        }

                        attributes.AddExtraProperty("role", "alert");

                        // The last paragraph of the alert, or of the blocks in it
                        if (_lastParagraph is { } lastParagraph && lastParagraph != paragraphBefore)
                        {
                            writer.GetOrAddAttributes(lastParagraph).AddExtraClass("mb-0");
                        }

                        break;
                }
            }

            private static bool HasNoDirection(SyntaxKind kind) => kind is SyntaxKind.CodeSpan or SyntaxKind.Autolink or SyntaxKind.RawHtml or SyntaxKind.MathInline or SyntaxKind.FootnoteReference or SyntaxKind.Abbreviation or SyntaxKind.FencedCodeBlock or SyntaxKind.IndentedCodeBlock or SyntaxKind.HtmlBlock or SyntaxKind.ThematicBreak or SyntaxKind.MathBlock or SyntaxKind.GridTable or SyntaxKind.LinkReferenceDefinition or SyntaxKind.JiraLink;

            // The index of the first child that is content, or -1: not a marker, a delimiter, a bracket or generic attributes
            private static int GetFirstContent(GreenNode slot, SyntaxKind parentKind)
            {
                // The tokens of a container block are its markers
                var skipsTokens = IsBlockSyntax(parentKind) && parentKind is not (SyntaxKind.Paragraph or SyntaxKind.AtxHeading or SyntaxKind.SetextHeading or SyntaxKind.DefinitionTerm or SyntaxKind.FigureCaption);

                // The index of the last ] of the children, found on the first bracket: a bracket is closed when a ] follows it. Searching
                // for it once keeps the search linear in a paragraph of brackets.
                int? lastClosingBracket = null;
                var count = slot.IsList ? slot.SlotCount : 1;
                for (var i = 0; i < count; i++)
                {
                    var child = GetChild(slot, i);
                    if (!child.IsToken)
                    {
                        if (child.RawKind is not ((int)SyntaxKind.GenericAttributes or (int)SyntaxKind.TableDelimiterRow))
                        {
                            return i;
                        }

                        continue;
                    }

                    if (skipsTokens)
                    {
                        continue;
                    }

                    switch ((SyntaxKind)child.RawKind)
                    {
                        case SyntaxKind.TextToken or SyntaxKind.EscapedCharacterToken or SyntaxKind.EmojiToken or SyntaxKind.EntityToken or SyntaxKind.SmartyPantToken or SyntaxKind.LineEndingToken or SyntaxKind.HardLineBreakToken or SyntaxKind.ExtendedAutolinkToken:
                            return i;

                        // A bracket that a ] closes without a link is a literal, which has no direction, but the content of a bracket
                        // that nothing closes is in it
                        case SyntaxKind.OpenBracketToken or SyntaxKind.ExclamationOpenBracketToken:
                            lastClosingBracket ??= FindLastClosingBracket(slot, count);
                            if (lastClosingBracket > i)
                            {
                                return i;
                            }

                            break;
                    }
                }

                return -1;
            }

            private static int FindLastClosingBracket(GreenNode slot, int count)
            {
                for (var i = count - 1; i >= 0; i--)
                {
                    if (GetChild(slot, i) is GreenToken { RawKind: (int)SyntaxKind.TextToken, Text: [']', ..] })
                    {
                        return i;
                    }
                }

                return -1;
            }

            // The literal of a construct that is not parsed, such as ], ! or a backslash, is merged with the text that follows it, but
            // not an emphasis delimiter that can open or close, nor the text before an escaped character: when the text has no
            // character with a direction, the direction is the one of the text that follows it
            private bool StartsWithRightToLeft(GreenToken token, GreenNode slot, int index, int count)
            {
                var direction = TextDirection.GetDirection(token.RawKind == (int)SyntaxKind.EscapedCharacterToken ? token.Text.AsSpan(1) : token.Text);
                if (direction is not null)
                {
                    return direction.Value;
                }

                if (IsDelimiterRun(token, slot, index, count))
                {
                    return false;
                }

                for (var i = index + 1; i < count && GetChild(slot, i) is GreenToken { RawKind: (int)SyntaxKind.TextToken } next && AreAdjacent(GetChild(slot, i - 1), next) && !IsDelimiterRun(next, slot, i, count); i++)
                {
                    direction = TextDirection.GetDirection(next.Text);
                    if (direction is not null)
                    {
                        return direction.Value;
                    }
                }

                return false;
            }

            private static bool AreAdjacent(GreenNode node, GreenNode next) => node.GetTrailingTriviaWidth() == 0 && next.GetLeadingTriviaWidth() == 0;

            // Whether a text token is a run of emphasis delimiters that can open or close, from the characters around it (inserted and
            // marked text need two delimiters), or a pipe, which is a literal of its own when it is not in a table
            private bool IsDelimiterRun(GreenToken token, GreenNode slot, int index, int count)
            {
                if (token.RawKind != (int)SyntaxKind.TextToken || token.Text is not [var delimiter, ..] text)
                {
                    return false;
                }

                if (pipeTables && delimiter == '|')
                {
                    return true;
                }

                if (delimiter is not ('*' or '_' or '~' or '^' or '+' or '=') || text.AsSpan().ContainsAnyExcept(delimiter) || (delimiter is '+' or '=' && text.Length < 2))
                {
                    return false;
                }

                var previous = index > 0 && GetChild(slot, index - 1) is GreenToken { Text: [.., var last] } before && AreAdjacent(before, token) ? last : ' ';
                var next = index + 1 < count && GetChild(slot, index + 1) is GreenToken { Text: [var first, ..] } after && AreAdjacent(token, after) ? first : ' ';
                var previousIsWhitespace = char.IsWhiteSpace(previous);
                var nextIsWhitespace = char.IsWhiteSpace(next);
                var previousIsPunctuation = char.IsPunctuation(previous) || char.IsSymbol(previous);
                var nextIsPunctuation = char.IsPunctuation(next) || char.IsSymbol(next);
                var leftFlanking = !nextIsWhitespace && (!nextIsPunctuation || previousIsWhitespace || previousIsPunctuation);
                var rightFlanking = !previousIsWhitespace && (!previousIsPunctuation || nextIsWhitespace || nextIsPunctuation);
                return delimiter == '_'
                    ? (leftFlanking && (!rightFlanking || previousIsPunctuation)) || (rightFlanking && (!leftFlanking || nextIsPunctuation))
                    : leftFlanking || rightFlanking;
            }
        }

        // The start tag of an element, with the attributes of its node before the > or the />
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void AppendTag(string tag, GreenNode node, int position)
        {
            if (_nodeAttributes is null)
            {
                _markup.Append(tag);
            }
            else
            {
                AppendTagWithAttributes(tag, node, position);
            }
        }

        private void AppendTagWithAttributes(string tag, GreenNode node, int position)
        {
            var end = tag.EndsWith(" />", StringComparison.Ordinal) ? tag.Length - 3 : tag.Length - 1;
            _markup.Append(tag.AsSpan(0, end));
            AppendAttributes(GetAttributes(node, position));
            _markup.Append(tag.AsSpan(end));
        }

        // The attributes of an element: its id, the classes of the element and the ones of the attributes, and the other attributes,
        // except the ones that the renderer writes for the element, whose names are given. The leading class comes before the ones of
        // the first line of the block, and the trailing one after them.
        private void AppendAttributes(NodeAttributes? attributes, ReadOnlySpan<char> leadingClasses = default, ReadOnlySpan<char> trailingClasses = default, bool hasTrailingClasses = false, string? id = null, ReadOnlySpan<string> renderedAttributes = default)
        {
            id ??= attributes?.Id;
            if (id is not null)
            {
                _markup.Append(" id=\"");
                AppendPrefixedId(id);
                _markup.Append('"');
            }
            else if (attributes?.PragmaId is { } pragmaId)
            {
                // The pragma lines are for the editor of the document, without the prefix of the ids
                _markup.Append(" id=\"").Append(pragmaId).Append('"');
            }

            var writesClass = !leadingClasses.IsEmpty || hasTrailingClasses || attributes is { Classes.Count: > 0 } or { BlockLineClasses.Count: > 0 } or { ExtraClasses.Count: > 0 };
            if (writesClass)
            {
                _markup.Append(" class=\"");
                var first = true;
                if (!leadingClasses.IsEmpty)
                {
                    AppendClass(leadingClasses, ref first);
                }

                AppendClasses(attributes?.BlockLineClasses, ref first);
                if (hasTrailingClasses)
                {
                    AppendClass(trailingClasses, ref first);
                }

                AppendClasses(attributes?.Classes, ref first);
                AppendClasses(attributes?.ExtraClasses, ref first);
                _markup.Append('"');
            }

            if (attributes is { Properties.Count: > 0 } or { ExtraProperties.Count: > 0 })
            {
                AppendProperties(attributes, id is not null, writesClass, renderedAttributes);
            }
        }

        private void AppendClasses(List<string>? classes, ref bool first)
        {
            if (classes is not null)
            {
                foreach (var cssClass in classes)
                {
                    AppendClass(cssClass, ref first);
                }
            }
        }

        // A class of the class attribute, after a space unless it is the first one
        private void AppendClass(ReadOnlySpan<char> cssClass, ref bool first)
        {
            if (!first)
            {
                _markup.Append(' ');
            }

            AppendAttributeEscaped(cssClass);
            first = false;
        }

        // An element has one attribute of each name, as a browser keeps the first one: an attribute that the renderer writes, such as
        // the alt of an image or the rel of a link, is not written again from the generic attributes, so the author cannot change
        // it, and a generic attribute is written once, with its first value
        private void AppendProperties(NodeAttributes attributes, bool hasId, bool hasClass, ReadOnlySpan<string> renderedAttributes)
        {
            var properties = CollectionsMarshal.AsSpan(attributes.Properties);
            var ownNames = new OwnAttributeNames(hasId, hasClass, renderedAttributes);

            // The generic attributes written, in a set past a few of them, so that writing many is not quadratic
            var writtenNames = properties.Length > 8 ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
            for (var i = 0; i < properties.Length; i++)
            {
                var property = properties[i];
                if (!ownNames.Contains(property.Key) && !IsWritten(property.Key, properties[..i], writtenNames))
                {
                    writtenNames?.Add(property.Key);
                    AppendProperty(property);
                }
            }

            // The attributes of Bootstrap and of the direction of the text, unless the element has them
            foreach (var property in CollectionsMarshal.AsSpan(attributes.ExtraProperties))
            {
                if (!ownNames.Contains(property.Key) && !IsWritten(property.Key, properties, writtenNames))
                {
                    AppendProperty(property);
                }
            }

            void AppendProperty(KeyValuePair<string, string?> property)
            {
                _markup.Append(' ').Append(property.Key).Append("=\"");
                AppendAttributeEscaped(property.Value ?? "");
                _markup.Append('"');
            }

            // Whether a generic attribute of this name is written before. The names of HTML attributes ignore case.
            static bool IsWritten(string name, ReadOnlySpan<KeyValuePair<string, string?>> previous, HashSet<string>? names)
            {
                if (names is not null)
                {
                    return names.Contains(name);
                }

                foreach (var property in previous)
                {
                    if (name.Equals(property.Key, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        // The attributes of an element that generic attributes cannot write again: its id and its class when it has them, and the
        // ones that the renderer writes
        private readonly ref struct OwnAttributeNames(bool hasId, bool hasClass, ReadOnlySpan<string> renderedAttributes)
        {
            private readonly ReadOnlySpan<string> _renderedAttributes = renderedAttributes;

            public bool Contains(string name)
            {
                if ((hasId && name.Equals("id", StringComparison.OrdinalIgnoreCase)) || (hasClass && name.Equals("class", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                foreach (var rendered in _renderedAttributes)
                {
                    if (name.Equals(rendered, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                return false;
            }
        }

        // The attributes of a link after its destination: its target, its generic attributes, its title and its rel
        private void AppendLinkAttributes(GreenNode link, int position, string? title, bool optionsRel, bool openInNewWindow)
        {
            optionsRel = optionsRel && _hasLinkRel;
            if (_nodeAttributes is not null && GetAttributes(link, position) is { } attributes)
            {
                AppendGenericLinkAttributes(attributes, title, optionsRel, openInNewWindow);
                return;
            }

            if (openInNewWindow)
            {
                _markup.Append(" target=\"_blank\"");
            }

            AppendTitle(title);
            if (optionsRel)
            {
                AppendRel(_rendererOptions.LinkRel!);
            }
        }

        private void AppendRel(string rel)
        {
            _markup.Append(" rel=\"");
            AppendAttributeEscaped(rel);
            _markup.Append('"');
        }

        // The generic attributes of a link, its title, and its rel: the one of the options when the link has one, otherwise the one of
        // the generic attributes. A page that a link opens in another window gets window.opener, which lets it navigate the page of
        // the link to a copy of it (reverse tabnabbing), unless the link has the noopener or noreferrer keyword. A browser implies
        // noopener for target="_blank" only, and the opener keyword undoes it: the opener keyword is removed from the rel of the
        // generic attributes, and a link whose target comes from the generic attributes gets noopener and noreferrer, even when the
        // filter does not allow rel. The target that the renderer writes is _blank, and the rel of the options is otherwise kept.
        private void AppendGenericLinkAttributes(NodeAttributes attributes, string? title, bool optionsRel, bool openInNewWindow)
        {
            if (openInNewWindow)
            {
                // The target is set before the generic attributes
                attributes = attributes.Clone();
                var ownProperties = attributes.GetOwnProperties();
                ownProperties.RemoveAll(property => string.Equals(property.Key, "target", StringComparison.Ordinal));
                ownProperties.Insert(0, new("target", "_blank"));
            }

            // A browser reads the first attribute of each name, as AppendProperties writes them
            var hasTarget = false;
            var relIndex = -1;
            var properties = CollectionsMarshal.AsSpan(attributes.Properties);
            for (var i = 0; i < properties.Length; i++)
            {
                var name = properties[i].Key;
                if (name.Equals("target", StringComparison.OrdinalIgnoreCase))
                {
                    hasTarget |= !openInNewWindow;
                }
                else if (relIndex < 0 && name.Equals("rel", StringComparison.OrdinalIgnoreCase))
                {
                    relIndex = i;
                }
            }

            if (!optionsRel && relIndex >= 0)
            {
                var rel = properties[relIndex];
                var value = rel.Value ?? "";
                var safeValue = Sanitizers.LinkTypes.GetSafeValue(value, addNoOpener: hasTarget, addNoReferrer: hasTarget);
                if (!ReferenceEquals(safeValue, value))
                {
                    attributes = attributes.Clone();
                    attributes.GetOwnProperties()[relIndex] = new(rel.Key, safeValue);
                }
            }

            AppendAttributes(attributes, renderedAttributes: (string.IsNullOrEmpty(title), optionsRel) switch
            {
                (true, false) => LinkAttributes,
                (false, false) => LinkAttributesWithTitle,
                (true, true) => LinkAttributesWithRel,
                (false, true) => LinkAttributesWithTitleAndRel,
            });
            AppendTitle(title);
            if (optionsRel)
            {
                AppendRel(hasTarget ? Sanitizers.LinkTypes.GetSafeValue(_rendererOptions.LinkRel!, addNoOpener: true, addNoReferrer: true) : _rendererOptions.LinkRel!);
            }
            else if (hasTarget && relIndex < 0)
            {
                _markup.Append(" rel=\"noopener noreferrer\"");
            }
        }
    }
}
