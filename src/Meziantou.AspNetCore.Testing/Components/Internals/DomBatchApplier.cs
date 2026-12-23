using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components.RenderTree;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// Applies the render batches of the renderer to the DOM of a WebPlatform document, as <c>BrowserRenderer.ts</c> of
/// Blazor does in a browser.
/// </summary>
internal sealed class DomBatchApplier(Document document, EventDelegator eventDelegator)
{
    private const string SvgNamespace = "http://www.w3.org/2000/svg";
    private const string MathMLNamespace = "http://www.w3.org/1998/Math/MathML";

    private readonly Dictionary<int, LogicalContainer> _componentContainers = [];

    // The value of a <select> element whose option is not rendered yet. The value is applied once, when the option is inserted
    // or gets its value: applying it again later would override the selection of the user
    private readonly ConditionalWeakTable<HtmlSelectElement, DeferredSelectValue> _deferredSelectValues = [];

    public Document Document { get; } = document;

    public void AttachRootComponent(int componentId, Element host)
    {
        while (host.FirstChild is { } child)
        {
            host.RemoveChild(child);
        }

        _componentContainers[componentId] = new LogicalElement(host);
    }

    public void DetachRootComponent(int componentId)
    {
        if (_componentContainers.Remove(componentId, out var container))
        {
            for (var i = container.Children.Count - 1; i >= 0; i--)
            {
                RemoveLogicalChild(container, i);
            }
        }
    }

    public bool TryGetComponentDomNodes(int componentId, List<Node> nodes)
    {
        if (!_componentContainers.TryGetValue(componentId, out var container))
            return false;

        foreach (var child in container.Children)
        {
            child.CollectDomNodes(nodes);
        }

        return true;
    }

    /// <summary>Determines whether a node is rendered by a component, at the root of the component.</summary>
    /// <param name="node">The node.</param>
    public bool IsRendered(Node node)
    {
        var nodes = new List<Node>();
        foreach (var componentId in _componentContainers.Keys)
        {
            // The container of a root component is an element of the page
            _ = TryGetComponentDomNodes(componentId, nodes);
        }

        return nodes.Contains(node);
    }

    public void ApplyBatch(in RenderBatch batch)
    {
        var updatedComponents = batch.UpdatedComponents;
        for (var i = 0; i < updatedComponents.Count; i++)
        {
            var diff = updatedComponents.Array[i];
            if (!_componentContainers.TryGetValue(diff.ComponentId, out var container))
                throw new InvalidOperationException($"No element is currently associated with component {diff.ComponentId.ToString(CultureInfo.InvariantCulture)}");

            var activeElement = Document.ActiveElement;
            ApplyEdits(batch, diff.ComponentId, container, diff.Edits);

            // An element that moves is removed from the document, then inserted again: it lost the focus
            if (activeElement is HtmlElement previousActiveElement && !ReferenceEquals(Document.ActiveElement, previousActiveElement))
            {
                previousActiveElement.Focus();
            }
        }

        var disposedComponents = batch.DisposedComponentIDs;
        for (var i = 0; i < disposedComponents.Count; i++)
        {
            _componentContainers.Remove(disposedComponents.Array[i]);
        }

        var disposedEventHandlers = batch.DisposedEventHandlerIDs;
        for (var i = 0; i < disposedEventHandlers.Count; i++)
        {
            eventDelegator.RemoveListener(disposedEventHandlers.Array[i]);
        }
    }

    private void ApplyEdits(in RenderBatch batch, int componentId, LogicalContainer container, ArrayBuilderSegment<RenderTreeEdit> edits)
    {
        var referenceFrames = batch.ReferenceFrames.Array;
        var parent = container;
        List<(int From, int To)>? permutations = null;
        for (var i = 0; i < edits.Count; i++)
        {
            ref var edit = ref edits.Array[edits.Offset + i];
            switch (edit.Type)
            {
                case RenderTreeEditType.PrependFrame:
                    InsertFrame(componentId, parent, edit.SiblingIndex, referenceFrames, edit.ReferenceFrameIndex);
                    break;

                case RenderTreeEditType.RemoveFrame:
                    RemoveLogicalChild(parent, edit.SiblingIndex);
                    break;

                case RenderTreeEditType.SetAttribute:
                    if (parent.Children[edit.SiblingIndex] is LogicalElement { Element: var element })
                    {
                        ApplyAttribute(componentId, element, ref referenceFrames[edit.ReferenceFrameIndex]);
                    }
                    else
                    {
                        throw new InvalidOperationException("Cannot set attribute on non-element child");
                    }

                    break;

                case RenderTreeEditType.RemoveAttribute:
                    if (parent.Children[edit.SiblingIndex] is LogicalElement { Element: var elementToUpdate })
                    {
                        SetOrRemoveAttribute(elementToUpdate, edit.RemovedAttributeName!, value: null);
                    }

                    break;

                case RenderTreeEditType.UpdateText:
                    if (parent.Children[edit.SiblingIndex] is LogicalDomNode { Node: Text text })
                    {
                        text.Data = referenceFrames[edit.ReferenceFrameIndex].TextContent;
                    }
                    else
                    {
                        throw new InvalidOperationException("Cannot set text content on non-text child");
                    }

                    break;

                case RenderTreeEditType.UpdateMarkup:
                    RemoveLogicalChild(parent, edit.SiblingIndex);
                    InsertMarkup(parent, edit.SiblingIndex, referenceFrames[edit.ReferenceFrameIndex].MarkupContent);
                    break;

                case RenderTreeEditType.StepIn:
                    parent = (LogicalContainer)parent.Children[edit.SiblingIndex];
                    break;

                case RenderTreeEditType.StepOut:
                    parent = parent.Parent!;
                    break;

                case RenderTreeEditType.PermutationListEntry:
                    (permutations ??= []).Add((edit.SiblingIndex, edit.MoveToSiblingIndex));
                    break;

                case RenderTreeEditType.PermutationListEnd:
                    if (permutations is not null)
                    {
                        Permute(parent, permutations);
                        permutations = null;
                    }

                    break;

                default:
                    throw new InvalidOperationException($"Unknown edit type: {edit.Type}");
            }
        }
    }

    private int InsertFrame(int componentId, LogicalContainer parent, int childIndex, RenderTreeFrame[] frames, int frameIndex)
    {
        ref var frame = ref frames[frameIndex];
        switch (frame.FrameType)
        {
            case RenderTreeFrameType.Element:
                InsertElement(componentId, parent, childIndex, frames, frameIndex);
                return 1;

            case RenderTreeFrameType.Text:
                InsertLogicalChild(new LogicalDomNode(Document.CreateTextNode(frame.TextContent)), parent, childIndex);
                return 1;

            case RenderTreeFrameType.Component:
                var componentContainer = new LogicalFragment();
                InsertLogicalChild(componentContainer, parent, childIndex);
                _componentContainers[frame.ComponentId] = componentContainer;
                return 1;

            case RenderTreeFrameType.Region:
                return InsertFrameRange(componentId, parent, childIndex, frames, frameIndex + 1, frameIndex + frame.RegionSubtreeLength);

            case RenderTreeFrameType.ElementReferenceCapture:
                if (parent is LogicalElement { Element: var element })
                {
                    element.SetAttribute(ElementReferences.GetAttributeName(frame.ElementReferenceCaptureId), "");
                }

                return 0;

            case RenderTreeFrameType.Markup:
                InsertMarkup(parent, childIndex, frame.MarkupContent);
                return 1;

            case RenderTreeFrameType.Attribute:
                throw new InvalidOperationException("Attribute frames should only be present as leading children of element frames.");

            default:
                // ComponentReferenceCapture, NamedEvent, ComponentRenderMode: nothing to render
                return 0;
        }
    }

    private int InsertFrameRange(int componentId, LogicalContainer parent, int childIndex, RenderTreeFrame[] frames, int startIndex, int endIndexExclusive)
    {
        var originalChildIndex = childIndex;
        for (var index = startIndex; index < endIndexExclusive; index++)
        {
            ref var frame = ref frames[index];
            var numChildrenInserted = InsertFrame(componentId, parent, childIndex, frames, index);
            childIndex += numChildrenInserted;

            // Skip over any descendants, since they are already dealt with recursively
            index += GetSubtreeLength(ref frame) - 1;
        }

        return childIndex - originalChildIndex;
    }

    private static int GetSubtreeLength(ref RenderTreeFrame frame) => frame.FrameType switch
    {
        RenderTreeFrameType.Element => frame.ElementSubtreeLength,
        RenderTreeFrameType.Component => frame.ComponentSubtreeLength,
        RenderTreeFrameType.Region => frame.RegionSubtreeLength,
        _ => 1,
    };

    private void InsertElement(int componentId, LogicalContainer parent, int childIndex, RenderTreeFrame[] frames, int frameIndex)
    {
        ref var frame = ref frames[frameIndex];
        var tagName = frame.ElementName;
        var parentElement = GetClosestDomElement(parent);
        var element = tagName switch
        {
            "svg" => Document.CreateElementNS(SvgNamespace, tagName),
            "math" => Document.CreateElementNS(MathMLNamespace, tagName),
            _ when IsForeignContent(parentElement, SvgNamespace) => Document.CreateElementNS(SvgNamespace, tagName),
            _ when parentElement is { NamespaceUri: MathMLNamespace } => Document.CreateElementNS(MathMLNamespace, tagName),
            _ => Document.CreateElement(tagName),
        };

        var logicalElement = new LogicalElement(element);
        InsertLogicalChild(logicalElement, parent, childIndex);
        string? deferredValue = null;

        // Apply the attributes, then insert the child frames
        var descendantsEndIndexExclusive = frameIndex + frame.ElementSubtreeLength;
        for (var descendantIndex = frameIndex + 1; descendantIndex < descendantsEndIndexExclusive; descendantIndex++)
        {
            ref var descendantFrame = ref frames[descendantIndex];
            if (descendantFrame.FrameType == RenderTreeFrameType.Attribute)
            {
                ApplyAttribute(componentId, element, ref descendantFrame);
                if (descendantFrame.AttributeName is "value" && element is HtmlInputElement or HtmlTextAreaElement)
                {
                    deferredValue = NormalizeInputValue(element, GetAttributeValue(descendantFrame.AttributeValue) ?? "");
                }
            }
            else
            {
                InsertFrameRange(componentId, logicalElement, 0, frames, descendantIndex, descendantsEndIndexExclusive);
                break;
            }
        }

        // The value is applied again once the element is complete: the other attributes (min and max) constrain the value, and
        // the options of a <select> element can be markup
        switch (element)
        {
            case HtmlInputElement input when deferredValue is not null:
                input.Value = deferredValue;
                break;

            case HtmlTextAreaElement textArea when deferredValue is not null:
                textArea.Value = deferredValue;
                break;

            case HtmlSelectElement select when _deferredSelectValues.TryGetValue(select, out var selectValue):
                selectValue.ApplyTo(select);
                break;

            case HtmlOptionElement option:
                SelectOptionFromDeferredValue(option);
                break;
        }
    }

    private void InsertMarkup(LogicalContainer parent, int childIndex, string markup)
    {
        var container = new LogicalFragment();
        InsertLogicalChild(container, parent, childIndex);

        var parentElement = GetClosestDomElement(parent);
        Node[] nodes;
        if (IsForeignContent(parentElement, SvgNamespace))
        {
            var svg = Document.CreateElementNS(SvgNamespace, "svg");
            svg.InnerHtml = markup;
            nodes = [.. svg.ChildNodes];
        }
        else
        {
            var template = (HtmlTemplateElement)Document.CreateElement("template");
            template.InnerHtml = markup;
            nodes = [.. template.Content.ChildNodes];
        }

        for (var i = 0; i < nodes.Length; i++)
        {
            nodes[i].ParentNode?.RemoveChild(nodes[i]);
            InsertLogicalChild(new LogicalDomNode(Document.AdoptNode(nodes[i])), container, i);
        }
    }

    // The content of a <foreignObject> element is HTML
    private static bool IsForeignContent(Element? parent, string namespaceUri)
        => parent is not null && parent.NamespaceUri == namespaceUri && !(namespaceUri == SvgNamespace && parent.LocalName == "foreignObject");

    private void ApplyAttribute(int componentId, Element element, ref RenderTreeFrame frame)
    {
        var name = frame.AttributeName;
        if (frame.AttributeEventHandlerId != 0)
        {
            var eventName = StripOnPrefix(name);
            eventDelegator.SetListener(element, eventName, frame.AttributeEventHandlerId, componentId);
            return;
        }

        SetOrRemoveAttribute(element, name, GetAttributeValue(frame.AttributeValue));
    }

    private static string? GetAttributeValue(object? value) => value switch
    {
        null => null,
        string str => str,
        true => "",
        false => null,
        IFormattable formattable => formattable.ToString(format: null, CultureInfo.InvariantCulture),
        _ => value.ToString(),
    };

    private void SetOrRemoveAttribute(Element element, string name, string? value)
    {
        // @onclick:preventDefault and @onclick:stopPropagation
        const string PreventDefaultPrefix = "__internal_preventDefault_";
        const string StopPropagationPrefix = "__internal_stopPropagation_";
        if (name.StartsWith(PreventDefaultPrefix, StringComparison.Ordinal))
        {
            eventDelegator.SetPreventDefault(element, StripOnPrefix(name[PreventDefaultPrefix.Length..]), value is not null);
            return;
        }

        if (name.StartsWith(StopPropagationPrefix, StringComparison.Ordinal))
        {
            eventDelegator.SetStopPropagation(element, StripOnPrefix(name[StopPropagationPrefix.Length..]), value is not null);
            return;
        }

        if (TryApplySpecialProperty(element, name, value))
            return;

        if (value is not null)
        {
            element.SetAttribute(name, value);
        }
        else
        {
            element.RemoveAttribute(name);
        }
    }

    // The attributes name the event as the directive does ("__internal_preventDefault_onclick" for "click")
    private static string StripOnPrefix(string name) => name.StartsWith("on", StringComparison.Ordinal) ? name[2..] : name;

    private bool TryApplySpecialProperty(Element element, string name, string? value)
    {
        switch (name)
        {
            case "value":
                switch (element)
                {
                    case HtmlInputElement input:
                        input.Value = NormalizeInputValue(input, value ?? "");
                        return true;

                    case HtmlTextAreaElement textArea:
                        textArea.Value = value ?? "";
                        return true;

                    case HtmlSelectElement select:
                        var deferredValue = new DeferredSelectValue(select, value);
                        deferredValue.ApplyTo(select);
                        _deferredSelectValues.AddOrUpdate(select, deferredValue);
                        return true;

                    case HtmlOptionElement option:
                        if (value is not null)
                        {
                            option.SetAttribute("value", value);
                        }
                        else
                        {
                            option.RemoveAttribute("value");
                        }

                        SelectOptionFromDeferredValue(option);
                        return true;
                }

                return false;

            case "checked" when element is HtmlInputElement input:
                input.Checked = value is not null;
                return true;

            default:
                return false;
        }
    }

    // The seconds are left out when they are zero, or when the input rounds its value to the minute
    // (https://github.com/dotnet/aspnetcore/blob/main/src/Components/Web.JS/src/Rendering/DomSpecialPropertyUtil.ts)
    private static string NormalizeInputValue(Element element, string value)
    {
        var lengthWithoutSeconds = (element.GetAttribute("type"), value.Length) switch
        {
            ("time", 8) => 5,
            ("datetime-local", 19) => 16,
            _ => value.Length,
        };

        return value.EndsWith("00", StringComparison.Ordinal) || !element.HasAttribute("step") ? value[..lengthWithoutSeconds] : value;
    }

    private void SelectOptionFromDeferredValue(HtmlOptionElement option)
    {
        if (option.Closest("select") is HtmlSelectElement select && _deferredSelectValues.TryGetValue(select, out var value) && value.TrySelect(select, option))
        {
            _deferredSelectValues.Remove(select);
        }
    }

    private static Element? GetClosestDomElement(LogicalContainer container)
    {
        LogicalContainer? current = container;
        while (current is not null)
        {
            if (current is LogicalElement element)
                return element.Element;

            current = current.Parent;
        }

        return null;
    }

    private static Node? FindNextDomSibling(LogicalContainer parent, int index)
    {
        while (true)
        {
            var children = parent.Children;
            var end = Math.Min(children.Count, parent.EmptyChildrenStart);
            for (var i = index; i < end; i++)
            {
                if (children[i].GetFirstDomNode() is { } node)
                    return node;
            }

            if (parent is LogicalElement || parent.Parent is not { } grandParent)
                return null;

            index = GetIndex(grandParent, parent) + 1;
            parent = grandParent;
        }
    }

    private static int GetIndex(LogicalContainer parent, LogicalNode child)
    {
        var children = parent.Children;
        var index = child.IndexHint;
        if ((uint)index < (uint)children.Count && ReferenceEquals(children[index], child))
            return index;

        index = children.IndexOf(child);
        child.IndexHint = index;
        return index;
    }

    private static void InsertLogicalChild(LogicalNode child, LogicalContainer parent, int index)
    {
        parent.Children.Insert(index, child);
        child.Parent = parent;
        child.IndexHint = index;

        // The children after the new child move by one
        if (index < parent.EmptyChildrenStart)
        {
            parent.EmptyChildrenStart++;
        }

        if (child.DomNodeCount > 0)
        {
            AddDomNodes(parent, index, child.DomNodeCount);
        }

        InsertDomNodes(child, parent, index);
    }

    /// <summary>Records that the child at an index of a container has new DOM nodes, in the container and its ancestor fragments.</summary>
    private static void AddDomNodes(LogicalContainer container, int childIndex, int count)
    {
        while (true)
        {
            if (childIndex >= container.EmptyChildrenStart)
            {
                container.EmptyChildrenStart = childIndex + 1;
            }

            if (container is not LogicalFragment fragment)
                return;

            var wasEmpty = fragment.DomNodeCount == 0;
            fragment.AddDomNodeCount(count);
            if (fragment.Parent is not { } parent)
                return;

            // A fragment that already had DOM nodes is already before the empty children of its parent
            childIndex = wasEmpty ? GetIndex(parent, fragment) : -1;
            container = parent;
        }
    }

    private static void RemoveDomNodeCount(LogicalContainer container, int count)
    {
        // The empty children of the ancestors stay empty: their start is still valid
        for (var current = container as LogicalFragment; current is not null; current = current.Parent as LogicalFragment)
        {
            current.AddDomNodeCount(-count);
        }
    }

    private static void InsertDomNodes(LogicalNode child, LogicalContainer parent, int index)
    {
        var domParent = GetClosestDomElement(parent) ?? throw new InvalidOperationException("The logical tree has no DOM parent");
        var before = FindNextDomSibling(parent, index + 1);
        InsertDomNodes(child, domParent, before);
    }

    private static void InsertDomNodes(LogicalNode node, Element domParent, Node? before)
    {
        switch (node)
        {
            case LogicalElement element:
                domParent.InsertBefore(element.Element, before);
                break;

            case LogicalDomNode domNode:
                domParent.InsertBefore(domNode.Node, before);
                break;

            case LogicalFragment fragment:
                foreach (var child in fragment.Children)
                {
                    InsertDomNodes(child, domParent, before);
                }

                break;
        }
    }

    private static void RemoveDomNodes(LogicalNode node)
    {
        switch (node)
        {
            case LogicalElement element:
                element.Element.ParentNode?.RemoveChild(element.Element);
                break;

            case LogicalDomNode domNode:
                domNode.Node.ParentNode?.RemoveChild(domNode.Node);
                break;

            case LogicalFragment fragment:
                foreach (var child in fragment.Children)
                {
                    RemoveDomNodes(child);
                }

                break;
        }
    }

    private static void RemoveLogicalChild(LogicalContainer parent, int index)
    {
        var child = parent.Children[index];
        RemoveDomNodes(child);
        parent.Children.RemoveAt(index);
        child.Parent = null;

        // The children after the removed child move by one
        if (index < parent.EmptyChildrenStart)
        {
            parent.EmptyChildrenStart--;
        }

        if (child.DomNodeCount > 0)
        {
            RemoveDomNodeCount(parent, child.DomNodeCount);
        }
    }

    private static void Permute(LogicalContainer parent, List<(int From, int To)> permutations)
    {
        // The permutation is a bijection between the source and the destination indexes: detach the nodes that move,
        // place them at their new logical indexes, then reinsert their DOM nodes from the last one (so the next sibling
        // of each node is already in the DOM)
        var moved = new (int To, LogicalNode Node)[permutations.Count];
        for (var i = 0; i < permutations.Count; i++)
        {
            moved[i] = (permutations[i].To, parent.Children[permutations[i].From]);
            RemoveDomNodes(moved[i].Node);
        }

        foreach (var (to, node) in moved)
        {
            parent.Children[to] = node;
            node.IndexHint = to;
        }

        // The children with DOM nodes may have moved after the empty children
        parent.EmptyChildrenStart = parent.Children.Count;

        Array.Sort(moved, (a, b) => b.To.CompareTo(a.To));
        foreach (var (to, node) in moved)
        {
            InsertDomNodes(node, parent, to);
        }
    }

    /// <summary>The value set on a <c>select</c> element: the values of its selected options, or null.</summary>
    private sealed class DeferredSelectValue
    {
        private readonly bool _multiple;
        private readonly string? _value;
        private readonly string?[] _values;

        public DeferredSelectValue(HtmlSelectElement select, string? value)
        {
            _multiple = select.Multiple;
            _value = value;
            _values = value switch
            {
                null or "" => [],

                // @bind serializes an array
                ['[', ..] when _multiple => JsonSerializer.Deserialize<string?[]>(value) ?? [],
                _ => [value],
            };
        }

        public void ApplyTo(HtmlSelectElement select)
        {
            if (!_multiple)
            {
                select.Value = _value ?? "";
                return;
            }

            foreach (var option in select.QuerySelectorAll<HtmlOptionElement>("option"))
            {
                option.Selected = _values.Contains(option.Value, StringComparer.Ordinal);
            }
        }

        /// <summary>Selects an option that is inserted, or whose value changes.</summary>
        /// <returns>True when the value is applied and must not be applied to the next options.</returns>
        public bool TrySelect(HtmlSelectElement select, HtmlOptionElement option)
        {
            if (_multiple)
            {
                option.Selected = _values.Contains(option.Value, StringComparer.Ordinal);
                return false;
            }

            if (!string.Equals(_value, option.Value, StringComparison.Ordinal))
                return false;

            select.Value = option.Value;
            return true;
        }
    }
}
