using System.Globalization;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// Tells a <c>Virtualize</c> component which of its spacers are visible, so that it renders the items of the viewport, and
/// keeps the scroll position when the items change.
/// </summary>
internal sealed class VirtualizeObserver : IDisposable
{
    private const string ReservedHeightAttribute = "data-blazor-virtualize-reserved-height";
    private const string TransformAttribute = "data-blazor-virtualize-loop-breaker-transform";
    private const string RootMargin = "50px";
    private const string RenderingDescription = "the rendering of the items of a Virtualize component";

    private readonly PageJSRuntime _runtime;
    private readonly object _component;
    private readonly HtmlElement _spacerBefore;
    private readonly HtmlElement _spacerAfter;
    private readonly HtmlElement? _scrollContainer;
    private readonly HtmlElement _scrollElement;
    private readonly bool _isTable;
    private readonly bool _reportsReason;
    private readonly IntersectionObserver _intersectionObserver;
    private readonly MutationObserver _mutationObserver;
    private readonly ResizeObserver? _resizeObserver;
    private readonly TaskCompletionSource _firstReport = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private VirtualizeAnchorMode _anchorMode;

    // The scroll position set by the observer: the event of this scroll is not an action of the user
    private double? _ownScrollTop;
    private bool _isUserScroll;
    private bool _isProgrammaticScroll;

    // The user scrolled to the end of the list: the items rendered there can be larger than the space reserved for them
    private bool _reachesBottom;
    private bool _restoreAnchorOnMutation;
    private int? _pendingAlignIndex;
    private AnchorSnapshot? _snapshot;

    public VirtualizeObserver(PageJSRuntime runtime, object component, HtmlElement spacerBefore, HtmlElement spacerAfter, VirtualizeAnchorMode? anchorMode)
    {
        _runtime = runtime;
        _component = component;
        _spacerBefore = spacerBefore;
        _spacerAfter = spacerAfter;
        _reportsReason = anchorMode is not null;
        _anchorMode = anchorMode ?? VirtualizeAnchorMode.None;
        IsFollowingTop = _anchorMode.HasFlag(VirtualizeAnchorMode.Start);
        IsFollowingBottom = _anchorMode.HasFlag(VirtualizeAnchorMode.End);
        _isTable = IsTable(spacerAfter.ParentElement);
        _scrollContainer = FindScrollContainer(spacerBefore);
        _scrollElement = _scrollContainer ?? (HtmlElement)Document.DocumentElement!;

        // The scroll anchoring of the browser would move the viewport each time a spacer is resized
        _scrollElement.Style.SetProperty("overflow-anchor", "none");
        ApplyLayout();

        _intersectionObserver = new IntersectionObserver((entries, _) => OnIntersectionChanged(entries), new IntersectionObserverInit { Root = _scrollContainer, RootMargin = RootMargin });
        _mutationObserver = new MutationObserver((_, _) => OnSpacerMutated());
        ObserveMutations();
        if (_reportsReason)
        {
            _scrollContainer?.SetAttribute("tabindex", _scrollContainer.GetAttribute("tabindex") ?? "-1");
            _resizeObserver = new ResizeObserver((_, _) => ObserveSpacers());
            _resizeObserver.Observe(spacerBefore);
            _resizeObserver.Observe(spacerAfter);
            ScrollTarget.AddEventListener("scroll", OnScroll);
        }

        ObserveSpacers();

        // The component renders no item before the first report. A component that scrolls to an item meanwhile ignores the
        // report, so the scroll never ends
        runtime.WaitForFrame(_firstReport.Task, RenderingDescription);
    }

    public bool IsFollowingTop { get; private set; }

    public bool IsFollowingBottom { get; private set; }

    private Document Document => _spacerBefore.OwnerDocument!;

    private EventTarget ScrollTarget => _scrollContainer is not null ? _scrollContainer : Document.DefaultView!;

    private bool IsAtTop => _scrollElement.ScrollTop < 1;

    private bool IsAtBottom => _scrollElement.ScrollTop + _scrollElement.ClientHeight >= _scrollElement.ScrollHeight - 2;

    public void Dispose()
    {
        _firstReport.TrySetResult();
        _intersectionObserver.Disconnect();
        _mutationObserver.Disconnect();
        _resizeObserver?.Disconnect();
        if (_reportsReason && (_scrollContainer is not null || Document.DefaultView is not null))
        {
            ScrollTarget.RemoveEventListener("scroll", OnScroll);
        }
    }

    public void SetAnchorMode(VirtualizeAnchorMode anchorMode)
    {
        _anchorMode = anchorMode;
        IsFollowingTop = anchorMode.HasFlag(VirtualizeAnchorMode.Start) && IsAtTop;
        IsFollowingBottom = anchorMode.HasFlag(VirtualizeAnchorMode.End);
    }

    public void ScrollToBottom()
    {
        if (IsFollowingBottom)
        {
            PinToBottom();
        }
    }

    /// <summary>The component rendered its items again.</summary>
    /// <param name="refreshViewport">Whether the component needs the visible spacers again.</param>
    public void Refresh(bool refreshViewport)
    {
        ApplyPendingLayout();
        if (refreshViewport)
        {
            ObserveSpacers();
        }

        if (IsFollowingBottom || _reachesBottom)
        {
            PinToBottom();
            _reachesBottom = _reachesBottom && _spacerAfter.OffsetHeight > 0;
        }

        UpdateSnapshot();
    }

    /// <summary>The scroll position is the one of an item that the component is rendering, not of the user.</summary>
    public void BeginProgrammaticScroll()
    {
        _isProgrammaticScroll = true;
        _isUserScroll = false;
        _reachesBottom = false;
        IsFollowingTop = false;
        IsFollowingBottom = false;
    }

    /// <summary>Scrolls so that an item is at the start of the viewport.</summary>
    /// <param name="index">The index of the item in the rendered ones.</param>
    /// <returns>The part of the viewport without items: 0 (none), 1 (before the items), 2 (after), or null when the item is not rendered yet.</returns>
    public int? AlignToItem(int index)
    {
        ApplyPendingLayout();
        _snapshot = null;
        _isProgrammaticScroll = true;
        if (GetItemOffset(index) is not { } offset)
        {
            _pendingAlignIndex = index;
            return null;
        }

        _pendingAlignIndex = null;
        ReportSpacer("OnSpacerBeforeVisible", spacerSize: 0, GetViewport().Height, VisibilityReason.RenderedContentMeasurement);
        if (Math.Abs(offset) > 0.5)
        {
            ScrollTo(_scrollElement.ScrollTop + offset);
        }

        ObserveSpacers();
        return IsVisible(_spacerBefore) ? 1 : IsVisible(_spacerAfter) ? 2 : 0;
    }

    /// <summary>Keeps the first visible item at its place, after items were inserted before it.</summary>
    /// <param name="onNextMutation">Whether the items are inserted by the next render instead of the last one.</param>
    public void RestoreAnchor(bool onNextMutation)
    {
        if (onNextMutation)
        {
            UpdateSnapshot();
            _restoreAnchorOnMutation = true;
            return;
        }

        _restoreAnchorOnMutation = false;
        RestoreSnapshot();
    }

    private void OnSpacerMutated()
    {
        ApplyLayout();
        if (_restoreAnchorOnMutation)
        {
            _restoreAnchorOnMutation = false;
            RestoreSnapshot();
        }

        // The observer reports the changes of visibility only: a spacer that is resized and stays visible must be reported again
        if (!_reportsReason)
        {
            ObserveSpacers();
        }
    }

    private void OnScroll(Event domEvent)
    {
        if (_ownScrollTop is { } ownScrollTop && Math.Abs(ownScrollTop - _scrollElement.ScrollTop) < 1)
        {
            _ownScrollTop = null;
            return;
        }

        _ownScrollTop = null;
        _isProgrammaticScroll = false;
        _isUserScroll = true;
        IsFollowingTop = _anchorMode.HasFlag(VirtualizeAnchorMode.Start) && IsAtTop;
        IsFollowingBottom = _anchorMode.HasFlag(VirtualizeAnchorMode.End) && IsAtBottom;
        _reachesBottom = IsAtBottom && _spacerAfter.OffsetHeight > 0;
        UpdateSnapshot();
    }

    private void OnIntersectionChanged(IReadOnlyList<IntersectionObserverEntry> entries)
    {
        // The page becomes idle after this method, which starts the rendering of the items
        _firstReport.TrySetResult();
        if (!_spacerBefore.IsConnected || !_spacerAfter.IsConnected)
            return;

        var isUserScroll = _isUserScroll;
        var isProgrammaticScroll = _isProgrammaticScroll;
        _isUserScroll = false;
        _isProgrammaticScroll = false;

        // An element has several entries when it was observed again
        var before = entries.LastOrDefault(entry => ReferenceEquals(entry.Target, _spacerBefore));
        var after = entries.LastOrDefault(entry => ReferenceEquals(entry.Target, _spacerAfter));
        var isBeforeVisible = before is { IsIntersecting: true };
        if (isBeforeVisible)
        {
            var reason = isUserScroll ? VisibilityReason.UserScroll : isProgrammaticScroll ? VisibilityReason.ProgrammaticScroll : VisibilityReason.ViewportFill;
            ReportSpacer("OnSpacerBeforeVisible", before!.IntersectionRect.Top - before.BoundingClientRect.Top, before.RootBounds?.Height ?? 0, reason);
        }

        // Both spacers are visible when no item is rendered yet: one report is enough to load the first ones
        if (after is { IsIntersecting: true } && _spacerAfter.OffsetHeight > 0 && (!isBeforeVisible || !_reportsReason))
        {
            ReportSpacer("OnSpacerAfterVisible", after.BoundingClientRect.Bottom - after.IntersectionRect.Bottom, after.RootBounds?.Height ?? 0, isUserScroll ? VisibilityReason.UserScroll : VisibilityReason.ViewportFill);
        }

        // The component ignores the spacers while it scrolls: report the ones that are still visible afterwards
        if (isProgrammaticScroll)
        {
            ObserveSpacers();
        }
    }

    private void ReportSpacer(string method, double spacerSize, double containerSize, VisibilityReason reason)
    {
        // The component computes the average height of the items from the distance between the spacers
        var range = Document.CreateRange();
        range.SetStartAfter(_spacerBefore);
        range.SetEndBefore(_spacerAfter);
        var separation = range.GetBoundingClientRect().Height;

        if (_reportsReason)
        {
            _runtime.InvokeDotNet(_component, method, RenderingDescription, spacerSize, separation, containerSize, (int)reason);
        }
        else
        {
            _runtime.InvokeDotNet(_component, method, RenderingDescription, spacerSize, separation, containerSize);
        }
    }

    private void RestoreSnapshot()
    {
        ApplyPendingLayout();
        if (_pendingAlignIndex is { } index)
        {
            _ = AlignToItem(index);
            return;
        }

        if (_snapshot is not { } snapshot)
            return;

        _snapshot = null;
        if (_anchorMode.HasFlag(VirtualizeAnchorMode.Start) && snapshot.ScrollTop < 1)
        {
            // The list shows its new first items
            ScrollTo(0);
            ObserveSpacers();
        }
        else if (GetItemOffset(snapshot.ItemIndex) is { } offset && Math.Abs(offset - snapshot.Offset) > 1)
        {
            ScrollTo(_scrollElement.ScrollTop + offset - snapshot.Offset);
        }
    }

    private void UpdateSnapshot()
    {
        _snapshot = null;
        var top = GetViewport().Top;
        var index = 0;
        foreach (var item in GetItems())
        {
            var rect = item.GetBoundingClientRect();
            if (rect.Bottom > top)
            {
                _snapshot = new AnchorSnapshot(index, rect.Top - top, _scrollElement.ScrollTop);
                return;
            }

            index++;
        }
    }

    private void PinToBottom()
    {
        ScrollTo(_scrollElement.ScrollHeight);
        ObserveSpacers();
    }

    private void ScrollTo(double top)
    {
        var previous = _scrollElement.ScrollTop;
        _scrollElement.ScrollTop = top;
        var current = _scrollElement.ScrollTop;
        if (Math.Abs(current - previous) >= 0.01)
        {
            _ownScrollTop = current;
        }
    }

    private void ObserveSpacers()
    {
        foreach (var spacer in (ReadOnlySpan<HtmlElement>)[_spacerBefore, _spacerAfter])
        {
            _intersectionObserver.Unobserve(spacer);
            _intersectionObserver.Observe(spacer);
        }
    }

    private void ObserveMutations()
    {
        // The previous versions of the component set the style attribute of the spacers
        var options = _reportsReason
            ? new MutationObserverInit { AttributeFilter = [ReservedHeightAttribute, TransformAttribute] }
            : new MutationObserverInit { Attributes = true };
        _mutationObserver.Observe(_spacerBefore, options);
        _mutationObserver.Observe(_spacerAfter, options);
    }

    private void ApplyPendingLayout()
    {
        if (_mutationObserver.TakeRecords().Count > 0)
        {
            ApplyLayout();
        }
    }

    /// <summary>Sets the size of the spacers and of the placeholders, which the component writes in attributes since .NET 11.</summary>
    private void ApplyLayout()
    {
        if (_isTable)
        {
            _spacerBefore.Style.SetProperty("display", "table-row");
            _spacerAfter.Style.SetProperty("display", "table-row");
            if (!_reportsReason)
            {
                // Ignore the changes above. The method is called before the observer is created too
                _ = _mutationObserver?.TakeRecords();
            }
        }

        foreach (var element in (IEnumerable<Element>)[_spacerBefore, .. GetItems(), _spacerAfter])
        {
            if (element is HtmlElement htmlElement && (element.HasAttribute(ReservedHeightAttribute) || element.HasAttribute(TransformAttribute)))
            {
                htmlElement.Style.SetProperty("flex-shrink", "0");
                SetStyle(htmlElement, ReservedHeightAttribute, "height", "{0}px");
                SetStyle(htmlElement, TransformAttribute, "transform", "translateY({0}px)");
            }
        }

        static void SetStyle(HtmlElement element, string attribute, string property, string format)
        {
            if (double.TryParse(element.GetAttribute(attribute), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value))
            {
                element.Style.SetProperty(property, string.Format(CultureInfo.InvariantCulture, format, value));
            }
            else
            {
                element.Style.RemoveProperty(property);
            }
        }
    }

    private IEnumerable<Element> GetItems()
    {
        for (var element = _spacerBefore.NextElementSibling; element is not null && !ReferenceEquals(element, _spacerAfter); element = element.NextElementSibling)
        {
            yield return element;
        }
    }

    private double? GetItemOffset(int index) => GetItems().ElementAtOrDefault(index) is { } item ? item.GetBoundingClientRect().Top - GetViewport().Top : null;

    private (double Top, double Height) GetViewport()
    {
        if (_scrollContainer is null)
            return (0, _scrollElement.ClientHeight);

        return (_scrollContainer.GetBoundingClientRect().Top + _scrollContainer.ClientTop, _scrollContainer.ClientHeight);
    }

    private bool IsVisible(HtmlElement spacer)
    {
        var rect = spacer.GetBoundingClientRect();
        var (top, height) = GetViewport();
        return Math.Min(rect.Bottom, top + height) > Math.Max(rect.Top, top);
    }

    private static HtmlElement? FindScrollContainer(HtmlElement spacer)
    {
        var document = spacer.OwnerDocument!;
        for (Element? element = spacer; element is not null && !ReferenceEquals(element, document.Body) && !ReferenceEquals(element, document.DocumentElement); element = element.ParentElement)
        {
            if (element is HtmlElement htmlElement && document.DefaultView?.GetComputedStyle(element).GetPropertyValue("overflow-y") is not ("visible" or "hidden" or "clip" or null))
                return htmlElement;
        }

        // The viewport
        return null;
    }

    private static bool IsTable(Element? element) => element is HtmlElement htmlElement && htmlElement.Style.GetPropertyValue("display") switch
    {
        "" => element is HtmlTableElement or HtmlTableSectionElement,
        "table" or "table-row-group" => true,
        _ => false,
    };

    /// <summary>Why a spacer is visible (<c>SpacerVisibilityReason</c> of ASP.NET Core).</summary>
    private enum VisibilityReason
    {
        UserScroll = 0,
        ProgrammaticScroll = 1,
        ViewportFill = 2,
        RenderedContentMeasurement = 3,
    }

    /// <summary>The first visible item.</summary>
    /// <param name="ItemIndex">Its index in the rendered items.</param>
    /// <param name="Offset">Its distance to the start of the viewport.</param>
    /// <param name="ScrollTop">The scroll position.</param>
    private sealed record AnchorSnapshot(int ItemIndex, double Offset, double ScrollTop);
}
