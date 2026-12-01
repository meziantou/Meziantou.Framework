using System.Runtime.CompilerServices;
using Meziantou.Framework.WebPlatform.Css.Layout;

namespace Meziantou.Framework.WebPlatform.Dom;

// The container timing of a document (https://w3c.github.io/container-timing/): the paints of the images and of the texts reported
// by "mark paint timing" are accumulated in the painted region of their container roots, which report a container timing entry
// at the end of each rendering update that painted new content in their subtree
public partial class Document
{
    /// <summary>
    /// Called when the <c>containertiming</c> attribute of an element of the document is set: the paints of the document are computed
    /// from then on (see <see cref="StartPaintTiming"/>), so the paints of a container root are buffered before they are observed.
    /// </summary>
    internal void OnContainerTimingRootRegistered()
    {
        HasContainerTimingRoots = true;
        if (BrowsingContext?.Options.EffectiveFeatures.ContainerTimingEnabled is true)
        {
            StartPaintTiming();
        }
    }

    /// <summary>Whether an element of the document has, or had, a <c>containertiming</c> attribute.</summary>
    internal bool HasContainerTimingRoots { get; private set; }

    /// <summary>
    /// The number of input events and scrolls of the user of the window (<see cref="Window.InputVersion"/>) when a container root was
    /// added: the root is reported until the next one.
    /// </summary>
    private ConditionalWeakTable<HtmlElement, StrongBox<int>>? _containerTimingInputVersions;

    /// <summary>
    /// Starts a container over: its painted region is empty, and it is reported until the next input event or scroll. Called when the
    /// <c>containertiming</c> attribute of an element is set, changed or removed: the content that is already painted is not reported again.
    /// </summary>
    internal void ResetContainerTimingRoot(HtmlElement root)
    {
        _paintTiming?.ContainerTimingRecords.Remove(root);
        _paintTiming?.ReinsertedContainerTimingRoots.Remove(root);
        (_containerTimingInputVersions ??= []).AddOrUpdate(root, new StrongBox<int>(DefaultView?.InputVersion ?? 0));
    }

    /// <summary>
    /// Called when a subtree is inserted in the document or moved in it, when the document has container roots: the container roots of
    /// the subtree start over, and their content is painted again.
    /// </summary>
    internal void OnContainerTimingSubtreeConnected(Node subtree)
    {
        foreach (var node in subtree.WalkShadowIncludingInclusiveDescendants())
        {
            if (node is HtmlElement root && root.GetAttributeValue("containertiming") is not null)
            {
                ResetContainerTimingRoot(root);
                if (_paintTiming is { IsTracking: true } state)
                {
                    state.ReinsertedContainerTimingRoots.Add(root);
                }
            }
        }
    }

    /// <summary>
    /// https://w3c.github.io/container-timing/: the images and the texts painted by the rendering update are added to the painted
    /// region of their nearest container root, and of the container roots of its ancestors until an element with a
    /// <c>containertimingignore</c> attribute. Each container root whose painted region grew reports an entry.
    /// </summary>
    private void ReportContainerTiming(PaintTimingState state, LayoutEngine engine, Window window, PaintTimingInfo paintTimingInfo, List<(PendingImageRecord Record, PhysicalRect PaintedRect)> paintedImages, List<Element> paintedTextElements, ContentfulPaintScan scan)
    {
        var records = state.ContainerTimingRecords;

        // The record of a container root is deleted when it is disconnected or its attribute is removed: it starts again from an empty region
        if (records.Count > 0)
        {
            List<HtmlElement>? removed = null;
            foreach (var (root, _) in records)
            {
                if (!root.IsConnected || root.GetAttributeValue("containertiming") is null)
                {
                    (removed ??= []).Add(root);
                }
            }

            if (removed is not null)
            {
                foreach (var root in removed)
                {
                    records.Remove(root);
                }
            }
        }

        List<ContainerTimingRecord>? pendingRecords = null;
        foreach (var (record, paintedRect) in paintedImages)
        {
            HandlePaint(record.Element, GetImageIntersectionRect(engine, record, paintedRect));
        }

        foreach (var element in paintedTextElements)
        {
            HandlePaint(element, GetTextIntersectionRect(state, engine, element));
        }

        // The paint timing reports each image and text once, but the content of a container root that was inserted (again) or moved is
        // painted again
        if (state.ReinsertedContainerTimingRoots.Count > 0)
        {
            foreach (var (element, images) in scan.Images)
            {
                if (IsInReinsertedRoot(element))
                {
                    foreach (var (url, paintedRect) in images)
                    {
                        var isCssImage = element is not (HtmlImageElement or HtmlVideoElement or HtmlInputElement or SvgImageElement);
                        HandlePaint(element, GetImageIntersectionRect(engine, new PendingImageRecord(element, url, 0, 0, 0, 0, isCssImage), paintedRect));
                    }
                }
            }

            HashSet<Element>? owners = null;
            foreach (var (node, _) in scan.Texts)
            {
                if (GetTextOwner(engine, node) is { } owner && IsInReinsertedRoot(owner) && (owners ??= []).Add(owner))
                {
                    HandlePaint(owner, GetTextIntersectionRect(state, engine, owner));
                }
            }

            state.ReinsertedContainerTimingRoots.Clear();
        }

        if (pendingRecords is null)
            return;

        foreach (var record in pendingRecords)
        {
            var bounds = record.Region.Bounds;
            var entry = new PerformanceContainerTiming(window, paintTimingInfo, record.Root.GetAttributeValue("containertiming") ?? "", new DomRectReadOnly(bounds.X, bounds.Y, bounds.Width, bounds.Height),
                (ulong)Math.Max(0, Math.Round(record.Region.Area, MidpointRounding.AwayFromZero)), record.FirstRenderTime, record.LastPaintedElement, record.Root);
            window.Performance.QueueContainerTimingEntry(entry);
            record.IsPending = false;
            record.LastPaintedElement = null;
            record.LastPaintedArea = 0;
        }

        bool IsInReinsertedRoot(Element element)
        {
            for (var current = element; current is not null; current = current.ParentElement)
            {
                if (current is HtmlElement root && state.ReinsertedContainerTimingRoots.Contains(root))
                    return true;
            }

            return false;
        }

        // The new paints of a container root are ignored once the user scrolled or an input event was dispatched after it was added
        bool IsReported(HtmlElement root)
            => (_containerTimingInputVersions is not null && _containerTimingInputVersions.TryGetValue(root, out var version) ? version.Value : 0) == window.InputVersion;

        void HandlePaint(Element element, PhysicalRect intersectionRect)
        {
            if (intersectionRect.IsEmpty || !PaintTimingHelpers.IsExposedForPaintTiming(element, this))
                return;

            // The container roots of the element: the element itself and its ancestors, until an element with containertimingignore
            // (a container root with containertimingignore receives the paints of its subtree, but does not propagate them)
            for (var current = element; current is not null; current = current.ParentElement)
            {
                if (current is HtmlElement root && root.GetAttributeValue("containertiming") is not null && IsReported(root))
                {
                    if (!records.TryGetValue(root, out var record))
                    {
                        record = new ContainerTimingRecord(root, paintTimingInfo.DefaultPaintTimestamp);
                        records.Add(root, record);
                    }

                    if (record.Region.Add(intersectionRect))
                    {
                        // As in the browsers, the reported element is the one with the largest area of its own (the first one for a tie),
                        // not the last one painted nor the one that painted the largest new area
                        var area = intersectionRect.Width * intersectionRect.Height;
                        if (!record.IsPending || area > record.LastPaintedArea)
                        {
                            record.LastPaintedElement = element;
                            record.LastPaintedArea = area;
                        }

                        if (!record.IsPending)
                        {
                            record.IsPending = true;
                            (pendingRecords ??= []).Add(record);
                        }
                    }
                }

                // An ignored subtree is rooted at an HTML element (https://w3c.github.io/container-timing/#ignored-subtree)
                if (current is HtmlElement && current.GetAttributeValue("containertimingignore") is not null)
                    break;
            }
        }
    }

    /// <summary>The container timing record of a container root: its painted region and the paints of the current rendering update.</summary>
    private sealed class ContainerTimingRecord(HtmlElement root, double firstRenderTime)
    {
        public HtmlElement Root { get; } = root;

        /// <summary>The time of the first paint in the container root.</summary>
        public double FirstRenderTime { get; } = firstRenderTime;

        public ContainerTimingRegion Region { get; } = new();

        /// <summary>Whether the painted region grew during the rendering update (an entry is reported at its end).</summary>
        public bool IsPending { get; set; }

        /// <summary>The largest element that painted new content during the rendering update.</summary>
        public Element? LastPaintedElement { get; set; }

        /// <summary>The area of the intersection rect of <see cref="LastPaintedElement"/>.</summary>
        public double LastPaintedArea { get; set; }
    }
}
