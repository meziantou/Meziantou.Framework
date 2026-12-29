using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The layout of a document: builds its box tree (<see cref="Layout.BoxTree"/>) and lays it out into a fragment tree whose
/// root is the fragment of the initial containing block. The layout is lazy: it is computed when something reads the
/// geometry (<see cref="EnsureLayout"/>, a forced layout), and kept up to date by the rendering steps of the event loop once
/// it was requested. A document that never reads the geometry is never laid out.
/// </summary>
/// <remarks>
/// The invalidation is version-based: the layout is computed again when the version
/// of the styles changes (<see cref="Cascade.StyleEngine.Version"/>: the DOM, the state of the elements, the style sheets, the
/// environment including the viewport size, the animations and the fonts), or when <see cref="SetNeedsLayout"/> was called
/// (a change that does not affect the styles, e.g. the natural size of an image). When the styles changed, the box tree is
/// patched with the boxes of the elements that changed (see <see cref="BoxTree.TryPatch"/>), or built again. The boxes that did
/// not change are not laid out again when their constraint space is the same (see <see cref="LayoutResultCache"/>).
/// </remarks>
internal sealed partial class LayoutEngine
{
    private readonly Document _document;
    private BoxTree? _boxTree;
    private BoxFragment? _root;

    /// <summary>The version of the styles the box tree was built with.</summary>
    private int _boxTreeStyleVersion = -1;

    /// <summary>Whether the layout must be computed again, even if the styles did not change.</summary>
    private bool _needsLayout = true;
    private bool _inLayout;
    private bool _updatedByRendering;

    /// <summary>The number of times the current layout was computed again for the first snapshots of the new scroll-state containers and scroll navigation controls.</summary>
    private int _snapshotRelayoutCount;

    /// <summary>The number of times a layout is computed again for the first snapshots (see <see cref="UpdateLayout"/>).</summary>
    private const int MaxSnapshotRelayouts = 3;
    private int _fragmentIndexVersion;

    /// <summary>The version of the last index of the fragment tree that visited all the fragments (see <see cref="IndexFragments"/>).</summary>
    private int _fullFragmentIndexVersion;

    /// <summary>The root of the fragment tree of the last index (see <see cref="IndexFragments"/>), or null when it indexed the pages of a printing.</summary>
    private BoxFragment? _indexedRoot;

    private readonly Stack<Fragment> _fragmentIndexStack = new();
    private readonly Stack<(Fragment Fragment, int NextChild)> _indexedFragmentsStack = new();

    /// <summary>
    /// The sizes of the content boxes of the size containers (see <see cref="LayoutContext.OnSizeContainerLaidOut"/>), kept from
    /// one pass to the next: the container queries use the size of the last layout of a container (see
    /// <see cref="TryGetLaidOutContainerSize"/>). The entries of the containers that were not laid out by the last pass are removed.
    /// </summary>
    private Dictionary<Element, ContainerSize>? _containerSizes;
    private List<BoxFragment>? _stickyFragments;
    private PhysicalSize _initialContainingBlockSize;

    /// <summary>The scroll containers whose automatic scrollbars the last pass assumed to size a box from their intrinsic sizes (see <see cref="DiscardWrongScrollbarGuesses"/>).</summary>
    private List<ScrollState>? _assumedScrollbarStates;

    /// <summary>The instances of the inline layout algorithm (one per nesting level of the inline formatting contexts), kept between the passes to reuse their buffers.</summary>
    private readonly Stack<InlineLayoutAlgorithm> _inlineLayouts = new();

    public LayoutEngine(Document document)
    {
        _document = document;
    }

    /// <summary>The document laid out by this engine.</summary>
    public Document Document => _document;

    /// <summary>The number of layout passes computed so far (for the tests and the diagnostics).</summary>
    public int LayoutCount { get; private set; }

    /// <summary>The number of updates of the box tree that patched it instead of building it again (see <see cref="BoxTree.TryPatch"/>), for the tests and the diagnostics.</summary>
    public int BoxTreePatchCount { get; private set; }

    /// <summary>The number of ancestors walked by the layouts to find the containing blocks of the absolutely positioned boxes (see <see cref="ContainingBlockCache"/>), for the tests.</summary>
    internal long WalkedContainingBlockAncestorCount { get; set; }

    /// <summary>The number of layouts of the boxes, without the results given by the layout result cache (see <see cref="LayoutContext.LayoutBox"/>), for the tests.</summary>
    internal long BoxLayoutCount { get; set; }

    /// <summary>The number of inline items read to find the ruby columns of the reordered lines, for the tests.</summary>
    internal long RubyLineItemReadCount { get; set; }

    /// <summary>The number of vertices and rows of the float areas read by the lines (see <see cref="LayoutContext.ShapeWork"/>), for the tests.</summary>
    internal long ShapeReadCount { get; set; }

    /// <summary>The number of anchor elements with the name of an anchor query read to find its target (see <see cref="AnchorQuery"/>), for the tests.</summary>
    internal long AnchorCandidateReadCount { get; set; }

    /// <summary>
    /// The number of anchor candidates read for each absolutely positioned box before the acceptable ones are kept for the boxes of its
    /// containing block (see <see cref="AcceptableAnchors"/>); the tests change it to compare the two ways.
    /// </summary>
    internal int MaxAnchorCandidatesReadForEachBox { get; set; } = 32;

    /// <summary>The number of break candidates and of unbreakable intervals read to balance the columns (see <see cref="ColumnBreaker"/>), for the tests.</summary>
    internal long ColumnCandidateReadCount { get; set; }

    /// <summary>The number of boxes read to find the contents that start the pages (see <see cref="FindPageStart"/>), for the tests.</summary>
    internal long PageStartReadCount { get; set; }

    /// <summary>The number of fragments read to find the texts next to the decorated ones when the document is painted (see <see cref="Painter"/>), for the tests.</summary>
    internal long DecorationSiblingReadCount { get; set; }

    /// <summary>The number of layouts of the viewport box: a pass lays it out again when its scrollbars change (see <see cref="LayoutViewport(LayoutContext, ContainerBox)"/>), for the tests.</summary>
    internal int ViewportLayoutCount { get; private set; }

    /// <summary>
    /// Whether the incremental updates of the box tree and of the layout are verified (the <c>WEBPLATFORM_VERIFY_INCREMENTAL_LAYOUT</c>
    /// environment variable is <c>1</c>): after each patch of the box tree, the tree is built again and compared with the patched
    /// tree, and an <see cref="InvalidOperationException"/> is thrown when they differ. For the tests: a test that
    /// sets it only changes the layouts of its thread, not the ones of the tests that run in parallel (the verification lays out the
    /// document without the layout result cache, which takes an exponential time for some nested boxes).
    /// </summary>
    internal static bool VerifyIncrementalLayout
    {
        get => s_verifyIncrementalLayout ?? VerifyIncrementalLayoutByDefault;
        set => s_verifyIncrementalLayout = value;
    }

    private static readonly bool VerifyIncrementalLayoutByDefault = System.Environment.GetEnvironmentVariable("WEBPLATFORM_VERIFY_INCREMENTAL_LAYOUT") == "1";

    [ThreadStatic]
    private static bool? s_verifyIncrementalLayout;

    /// <summary>
    /// The generation of the results kept by the layout result cache (see <see cref="LayoutResultCache"/>) and of the intrinsic
    /// sizes kept from one pass to the next: incremented when something that the cache does not track changes (see
    /// <see cref="SetNeedsLayout"/>, the box tree is built again).
    /// </summary>
    internal int LayoutCacheGeneration { get; private set; }

    /// <summary>The number of results of the previous passes, and of the discarded layouts of the same pass, used by the layout (see <see cref="LayoutResultCache"/>), for the tests and the diagnostics.</summary>
    public int LayoutCacheHitCount { get; private set; }

    /// <summary>Whether the layout result cache can be used, for the tests (it is used when <see cref="CanUseLayoutCache"/> allows it).</summary>
    internal static bool IsLayoutCacheEnabled
    {
        get => s_isLayoutCacheEnabled ?? IsLayoutCacheEnabledByDefault;
        set => s_isLayoutCacheEnabled = value;
    }

    private static readonly bool IsLayoutCacheEnabledByDefault = System.Environment.GetEnvironmentVariable("WEBPLATFORM_DISABLE_LAYOUT_CACHE") != "1";

    [ThreadStatic]
    private static bool? s_isLayoutCacheEnabled;

    /// <summary>
    /// Whether the next pass uses the results of the previous passes (see <see cref="LayoutResultCache"/>): not for the printing,
    /// nor for the documents with scroll navigation controls (their boxes are collected again by the layout), or with an active
    /// view transition.
    /// </summary>
    private bool CanUseLayoutCache()
        => IsLayoutCacheEnabled && _printSession is null && _boxTree is { ScrollControls: null }
            && _document.ViewTransitionPseudoTree is null && !_document.HasScopedViewTransitions;

    /// <summary>
    /// Lays out the document again without the results of the previous passes and throws when the fragment tree differs from the
    /// one of the incremental layout (see <see cref="VerifyIncrementalLayout"/>). Returns the context of the pass whose fragments
    /// are the ones of the document.
    /// </summary>
    /// <remarks>
    /// A pass that lays out a size container in several sizes (e.g. without, then with the scrollbar of the viewport) builds its
    /// contents again for each of them, and so does the verification: the fragments are then of other instances of the same
    /// boxes. The boxes in the tree are the ones of the verification, whose fragments replace the ones of the incremental layout.
    /// A verification without the cache lays out nested boxes more often than any layout of the document: when it reaches a limit
    /// of the number of these layouts (see <see cref="LayoutContext.ReachedRelayoutLimit"/>), its result is not the one of the
    /// document. The reference is then the first layout of a new document, which only uses the results of its own pass.
    /// </remarks>
    private LayoutContext VerifyIncrementalLayoutResult(Cascade.StyleEngine styleEngine, ContainerBox viewport, LayoutContext context)
    {
        var verificationContext = new LayoutContext(this, _document, styleEngine.Environment) { UsesLayoutCache = false };
        var contentsVersion = _boxTree!.ContentsVersion;
        var full = LayoutViewport(verificationContext, viewport);
        var usesOwnResults = verificationContext.ReachedRelayoutLimit;
        if (usesOwnResults)
        {
            // (a new pass: the sizes measured by the previous one, which are kept for a pass whatever the generation, are not used)
            LayoutCount++;
            LayoutCacheGeneration++;
            verificationContext = new LayoutContext(this, _document, styleEngine.Environment) { UsesLayoutCache = true, ReusesLayoutsOfPass = true };
            full = LayoutViewport(verificationContext, viewport);
        }

        var rebuiltBoxes = _boxTree.ContentsVersion != contentsVersion;
        if (LayoutResultCache.DescribeDifference(_root!, full, rebuiltBoxes) is { } difference)
            throw new InvalidOperationException($"Incremental layout: the fragment tree differs from the layout without the results of the previous passes ({_document.Url}, {context.LayoutCacheHitCount} results used): {difference}");

        // (the boxes keep the results of the reference that used the cache, whose fragments are then the ones of the document; the
        // states of the anchor-positioned boxes refer to the fragments of the last layout too)
        if (!rebuiltBoxes && !usesOwnResults && _anchorPositionedBoxes is not { Count: > 0 })
            return context;

        _root = full;
        return verificationContext;
    }

    /// <summary>Builds the box tree of the document again and throws when it differs from the patched tree (see <see cref="VerifyIncrementalLayout"/>).</summary>
    private void VerifyPatchedBoxTree(BoxTree patched)
    {
        var built = BoxTree.Build(_document);
        if (BoxTreeBuilder.DescribeDifference(patched, built) is { } difference)
            throw new InvalidOperationException($"Incremental layout: the patched box tree differs from the box tree built for the document ({_document.Url}): {difference}");
    }

    /// <summary>Whether the layout was requested at least once: the rendering steps of the event loop then keep it up to date.</summary>
    public bool IsLayoutRequested => _updatedByRendering;

    /// <summary>Whether the layout is out of date: the next geometry read computes it again.</summary>
    public bool NeedsLayout => _needsLayout || _document.GetStyleEngine().Version != _boxTreeStyleVersion;

    /// <summary>Whether the layout is being computed (the fragments of the elements are not indexed yet).</summary>
    public bool IsInLayout => _inLayout;

    /// <summary>The box tree of the last layout (see <see cref="EnsureLayout"/>), or null when the document was never laid out.</summary>
    public BoxTree? BoxTree => _boxTree;

    /// <summary>
    /// Computes the layout when it is out of date (a forced layout, https://drafts.csswg.org/cssom-view/#layout-box) and returns
    /// the root of the fragment tree: the fragment of the initial containing block, or null when the document is not rendered
    /// (no browsing context, or the root element does not generate a box).
    /// </summary>
    public BoxFragment? EnsureLayout()
    {
        // A geometry read during the layout (e.g. from a style computed by the layout) sees the layout being computed
        if (_inLayout)
            return _root;

        RegisterForRenderingUpdates();
        UpdateLayout();
        return _root;
    }

    /// <summary>
    /// Registers the document for the rendering steps without computing the layout (e.g. it has resize observers), and
    /// schedules a rendering update: the layout is computed by the next rendering update, and kept up to date by the next ones.
    /// </summary>
    public void RequestRenderingUpdates()
    {
        RegisterForRenderingUpdates();
        if (_updatedByRendering)
        {
            _document.EventLoop?.RequestRenderingUpdate();
        }
    }

    private void RegisterForRenderingUpdates()
    {
        // (the layout of the printing is not updated by the rendering steps)
        if (!_updatedByRendering && _printSession is null && _document.BrowsingContext is not null && _document.EventLoop is { } eventLoop)
        {
            _updatedByRendering = true;
            eventLoop.AddDocumentWithLayout(_document);
        }
    }

    /// <summary>Marks the layout as out of date, for a change that does not change the computed styles.</summary>
    /// <param name="rebuildBoxTree">Whether the box tree must be built again (the boxes generated by an element changed).</param>
    public void SetNeedsLayout(bool rebuildBoxTree = false)
    {
        _needsLayout = true;

        // (the results of the previous passes may depend on what changed)
        LayoutCacheGeneration++;
        if (rebuildBoxTree)
        {
            // The scroll anchoring selects its anchor nodes in the boxes of the previous pass
            _discardedBoxTree = _boxTree ?? _discardedBoxTree;
            _boxTree = null;
        }

        // The changes of the styles schedule a rendering update, not the other changes of the layout (e.g. an image is loaded):
        // the sizes observed by the resize observers and the intersections observed by the intersection observers may change,
        // and the boxes may shift, and so may the states of the scroll-state query containers
        if (_updatedByRendering && _document.EventLoop is { } eventLoop && (eventLoop.ResizeObserverCount > 0 || eventLoop.IntersectionObserverCount > 0 || _document.IsTrackingLayoutShifts || _document.IsTrackingPaintTiming || _scrollStateQueried || HasScrollMarkerState))
        {
            eventLoop.RequestRenderingUpdate();
        }

        // The scroll-driven timelines depend on the layout
        _document.AnimationsOrNull?.OnScrollOrLayoutChanged();
    }

    /// <summary>
    /// Updates the layout when it is out of date, without registering the document for the rendering steps: the "update
    /// layout" of the rendering steps (https://html.spec.whatwg.org/multipage/webappapis.html#update-the-rendering).
    /// </summary>
    internal void UpdateLayout()
    {
        if (_inLayout)
            return;

        var styleEngine = _document.GetStyleEngine();
        var styleVersion = styleEngine.Version;
        if (!_needsLayout && styleVersion == _boxTreeStyleVersion && _boxTree is not null)
            return;

        if (TryKeepLayout(styleEngine))
        {
            _boxTreeStyleVersion = styleVersion;
            return;
        }

        _inLayout = true;
        var suspension = styleEngine.SuspendUpdates();
        var anchoring = false;
        var documentEventLoop = _document.EventLoop;
        var inRenderingUpdate = documentEventLoop is { IsInRenderingUpdate: true };
        var measure = WebPlatformTelemetry.StartLayout(inRenderingUpdate, documentEventLoop?.Metrics);
        var boxTreeMode = WebPlatformTelemetry.BoxTreeReused;
        var passes = 0;
        var cacheHits = 0;
        var boxTreeMeasure = default(WebPlatformTelemetry.Measure);
        Activity? passActivity = null;
        var completed = false;
        try
        {
            _needsLayout = false;

            // https://drafts.csswg.org/css-scroll-anchoring/#scroll-adjustment: the anchor nodes are selected and their positions
            // saved with the previous layout, before the boxes are built again
            var previousBoxTree = _boxTree ?? _discardedBoxTree;
            _discardedBoxTree = null;
            anchoring = _printSession is null && QueueScrollAnchoringAdjustments(previousBoxTree, stylesChanged: _boxTree is null || styleVersion != _boxTreeStyleVersion);

            // The fragments of the previous layout used again by this one are at their position in the flow, as the ones it lays out (the
            // anchor queries read their offsets); the sticky offsets are applied again after the layout
            if (_stickyFragments is not null && _printSession is null)
            {
                StickyPosition.Reset(_stickyFragments);
            }

            if (_boxTree is null || styleVersion != _boxTreeStyleVersion)
            {
                boxTreeMeasure = WebPlatformTelemetry.StartLayoutBoxTree();

                // The box tree is patched with the boxes of the elements that changed since it was built, when the changes are
                // known (see BoxTreeChanges), else it is built again. The changes are recorded from now on: the styles discarded
                // while the tree is built are built again by the next update
                styleEngine.ComputeReplacedStyles();
                var changes = styleEngine.TakeBoxTreeChanges();
                if (_printSession is null)
                {
                    styleEngine.TrackBoxTreeChanges();
                }

                if (_boxTree is not null && _printSession is null && changes is not null && _boxTree.TryPatch(_document, changes))
                {
                    BoxTreePatchCount++;
                    boxTreeMode = WebPlatformTelemetry.BoxTreePatched;
                    UpdateSkippedContents(_boxTree);
                    ResetLaidOutSkippedContents();
                    if (VerifyIncrementalLayout)
                    {
                        VerifyPatchedBoxTree(_boxTree);
                    }
                }
                else
                {
                    _boxTree = BoxTree.Build(_document);
                    boxTreeMode = WebPlatformTelemetry.BoxTreeBuilt;
                    _boxesLayingOutSkippedContents = null;
                    LayoutCacheGeneration++;
                }

                _boxTreeStyleVersion = styleVersion;
                _boxTreeDocumentVersions = GetDocumentVersions();
                if (_elementsWithLastRememberedSize is { Count: > 0 } remembered)
                {
                    LastRememberedSizes.ForgetWithoutAutoKeyword(_boxTree, remembered);
                }
            }
            else
            {
                // The relevance to the user of the elements with content-visibility: auto may have changed (focus, selection, proximity)
                UpdateSkippedContents(_boxTree);
            }

            ApplyLaidOutSkippedContents(_boxTree);
            WebPlatformTelemetry.StopLayoutBoxTree(ref boxTreeMeasure, boxTreeMode);

            // https://drafts.csswg.org/css-overflow-3/#scrollbar-sizing: "To the extent that the presence of scrollbars can affect
            // sizing, UAs must start with the assumption that no scrollbars are needed, and recalculate sizes if it turns out they
            // are": a box lays out its contents again when its scrollbars appear, but the boxes that were sized from its intrinsic
            // sizes before its layout (a shrink-to-fit ancestor, the flex layout of its parent) assumed the scrollbars of its
            // last layout. When the pass displays scrollbars that were not assumed, the document is laid out once more: the
            // scrollbars of a layout are the first guess of the next one. When the first pass does not display scrollbars that it
            // assumed (the ones of the previous layout of the document), the boxes would keep the space of these scrollbars: the
            // layout starts again without guess, as the one of a new document.
            LayoutContext context;
            var discardedScrollbarGuesses = false;
            for (var attempt = 0; ; attempt++)
            {
                ClearAnchorPositionedBoxes();
                context = new LayoutContext(this, _document, styleEngine.Environment) { UsesLayoutCache = CanUseLayoutCache(), ReusesLayoutsOfPass = IsLayoutCacheEnabled };
                passes++;
                passActivity = WebPlatformTelemetry.StartLayoutPass();
                if (_printSession is not null)
                {
                    // The initial containing block of the paged media is the page area of the first page
                    context.ViewportSize = styleEngine.PrintViewportSize ?? context.ViewportSize;
                    _pages = null;
                    _root = _boxTree.Viewport is { } pagedViewport ? LayoutPages(context, pagedViewport) : null;
                }
                else
                {
                    _root = _boxTree.Viewport is { } viewport ? LayoutViewport(context, viewport) : null;
                    LayoutCacheHitCount += context.LayoutCacheHitCount;
                    cacheHits += context.LayoutCacheHitCount;

                    if (VerifyIncrementalLayout && context.LayoutCacheHitCount > 0 && _boxTree.Viewport is { } verifiedViewport)
                    {
                        context = VerifyIncrementalLayoutResult(styleEngine, verifiedViewport, context);
                    }
                }

                LayoutCount++;
                RemoveStaleContainerSizes(context.Pass);
                RemoveStaleAnchoredFallbacks(context.Pass);
                _stickyFragments = IndexFragments(context.Pass, context.LayoutCacheHitCount > 0, out var scrollbarsChangedIntrinsicSizes);

                // The scroll markers were collected again while their groups were laid out (the styles of the contents of a size
                // container were computed again with its size, see BoxTreeBuilder.RebuildContents): the document is laid out
                // once more, with the same sizes of the containers
                if (_boxTree.ScrollControls is { PopulatedDuringLayout: true } scrollControls)
                {
                    scrollControls.PopulatedDuringLayout = false;
                    scrollbarsChangedIntrinsicSizes = true;
                }

                // https://drafts.csswg.org/css-multicol-2/#column-pseudo: the scroll markers of the columns are generated for the
                // number of columns of the previous layout: when it changed, they are collected again and the document is laid
                // out again (the groups have size containment: their markers do not change the columns, unless a group is
                // absolutely positioned, hence the limit)
                var columnsChanged = attempt < 3 && UpdateColumnScrollMarkers();
                WebPlatformTelemetry.StopLayoutPass(ref passActivity, context.LayoutCacheHitCount);
                if (attempt == 0 && !discardedScrollbarGuesses && DiscardWrongScrollbarGuesses())
                {
                    discardedScrollbarGuesses = true;
                    attempt = -1;
                    continue;
                }

                if (!columnsChanged && (!scrollbarsChangedIntrinsicSizes || attempt > 0))
                    break;
            }

            _initialContainingBlockSize = context.InitialContainingBlockSize;
            completed = true;
            if (_printSession is not null)
                return;

            // https://drafts.csswg.org/cssom-view/#run-the-resize-steps: the size of the visual viewport may have changed (e.g.
            // the classic scrollbars of the viewport appeared)
            _document.VisualViewportOrNull?.OnLayout(_initialContainingBlockSize);

            // https://drafts.csswg.org/css-position-3/#sticky-pos: the sticky offsets depend on the positions of the scroll containers
            if (_stickyFragments is not null)
            {
                StickyPosition.Apply(_stickyFragments, _initialContainingBlockSize, ViewportScrollState.Offset);
            }

            // https://drafts.csswg.org/css-anchor-position-1/#scroll: the default scroll shifts of the anchor-positioned boxes
            UpdateAnchorPositionedBoxes();
        }
        catch (InsufficientExecutionStackException)
        {
            _tooDeepVersions = (_document.DomVersion, _document.ElementStateVersion, _document.StyleSheetsVersion);
            throw;
        }
        finally
        {
            suspension.Dispose();
            _inLayout = false;
            if (!completed)
            {
                DiscardInterruptedLayout();
            }

            // The phase that threw is stopped before the layout
            WebPlatformTelemetry.StopLayoutPass(ref passActivity, cacheHits: 0);
            WebPlatformTelemetry.StopLayoutBoxTree(ref boxTreeMeasure, boxTreeMode);
            WebPlatformTelemetry.StopLayout(measure, inRenderingUpdate, boxTreeMode, passes, cacheHits);
        }

        // The scroll anchoring adjusts the scroll positions before the snap containers re-snap: "if the scroll container is
        // currently snapped to an element, scroll anchoring is limited to adjustments that would be allowed by re-snapping"
        // (https://drafts.csswg.org/css-scroll-anchoring/#description): the re-snap follows the snap targets
        if (anchoring)
        {
            PerformScrollAnchoringAdjustments();
        }

        // The scroll containers that were not scrolled yet are scrolled to their initial scroll target, then snapped
        ScrollToInitialScrollTargets();
        ResnapAfterLayout();
        RunPendingScrollsIntoView();

        // The styles are computed again with the first snapshots of the new scroll-state query containers, of the new scroll
        // marker groups and of the new scroll buttons, a few times at most: a style may depend on its own snapshot (e.g. a
        // container whose scroll-target-group depends on the :target-current state of its links), and each snapshot may make
        // new containers (a chain of nested scroll-state containers), which would lay out the document again without end. The
        // next snapshots are left to the rendering steps, as a browser takes them once per rendering update.
        if (_snapshotRelayoutCount >= MaxSnapshotRelayouts)
        {
            _document.EventLoop?.RequestRenderingUpdate();
            return;
        }

        var scrollStateChanged = TakeInitialScrollStateSnapshots();
        if (UpdateScrollMarkerSnapshots(onlyNew: true) || scrollStateChanged)
        {
            _snapshotRelayoutCount++;
            try
            {
                UpdateLayout();
            }
            finally
            {
                _snapshotRelayoutCount--;
            }
        }
    }

    /// <summary>The versions of the document and of its animations when the box tree was last built or patched (see <see cref="TryKeepLayout"/>).</summary>
    private (int Dom, long Animations) _boxTreeDocumentVersions;

    private (int Dom, long Animations) GetDocumentVersions() => (_document.DomVersion, _document.AnimationsOrNull?.Version ?? 0);

    /// <summary>
    /// Returns whether the last layout is still the one of the document when only states of elements changed (e.g. the pointer
    /// moved to another element) and no style of a box did. The documents whose layout depends on something else than their
    /// styles (the relevance of the skipped contents, the scroll markers, the scroll state, the anchors) are laid out again.
    /// </summary>
    private bool TryKeepLayout(Cascade.StyleEngine styleEngine)
    {
        if (_needsLayout || _boxTree is not { ScrollControls: null, ContentVisibilityAutoBoxes.Count: 0 } || _root is null || _printSession is not null
            || _boxesLayingOutSkippedContents is not null || _elementsWithLastRememberedSize is { Count: > 0 } || _scrollStateQueried || _anchorPositionedBoxes is { Count: > 0 }
            || _boxTreeDocumentVersions != GetDocumentVersions())
        {
            return false;
        }

        _inLayout = true;
        var suspension = styleEngine.SuspendUpdates();
        try
        {
            styleEngine.ComputeReplacedStyles();
            return styleEngine.HasNoBoxTreeChange;
        }
        finally
        {
            suspension.Dispose();
            _inLayout = false;
        }
    }

    /// <summary>The versions of the document when its boxes were nested too deep to be laid out.</summary>
    private (int Dom, int ElementState, int StyleSheets)? _tooDeepVersions;

    /// <summary>
    /// Whether the last layout threw an <see cref="InsufficientExecutionStackException"/>, and the document did not change since. The
    /// error was reported once, to the script that read the geometry (which may have caught it) or to the host: the rendering
    /// updates do not lay out the document again until it changes.
    /// </summary>
    internal bool IsTooDeep => _needsLayout && _tooDeepVersions == (_document.DomVersion, _document.ElementStateVersion, _document.StyleSheetsVersion);

    /// <summary>
    /// Called when a layout throws (e.g. an <see cref="InsufficientExecutionStackException"/> for boxes nested too deep): the document is
    /// still out of date, and the next layout starts from a new box tree. The boxes were patched or laid out in part, and their
    /// measures and fragments refer to the state of the interrupted pass, whose number is used up.
    /// </summary>
    private void DiscardInterruptedLayout()
    {
        _needsLayout = true;
        _boxTree = null;
        _discardedBoxTree = null;
        LayoutCount++;
        LayoutCacheGeneration++;
    }

    /// <summary>
    /// Returns the box fragments of an element (or of one of its pseudo-elements), in the order of the fragment tree: the
    /// fragments of its principal box and of its continuations (an inline box split around block-level boxes). The list is
    /// empty when the element does not generate a box. The layout is computed when it is out of date.
    /// </summary>
    public IReadOnlyList<BoxFragment> GetFragments(Element element, string? pseudoElement = null)
    {
        EnsureLayout();
        if (_boxTree is null)
            return [];

        var box = pseudoElement is null ? _boxTree.GetPrincipalBox(element) : _boxTree.GetPseudoElementBox(element, pseudoElement);
        if (box is not null && GetFirstFragment(box) is null && EnsureSkippedContentsLaidOut(box, includeSelf: false))
        {
            // The box tree may have been built again
            box = pseudoElement is null ? _boxTree.GetPrincipalBox(element) : _boxTree.GetPseudoElementBox(element, pseudoElement);
        }

        List<BoxFragment>? result = null;
        for (var part = box; part is not null; part = part.Continuation)
        {
            for (var fragment = GetFirstFragment(part); fragment is not null; fragment = fragment.NextFragmentOfBox)
            {
                (result ??= []).Add((BoxFragment)fragment);
            }
        }

        return result is null ? [] : result;
    }

    /// <summary>Returns the text fragments of a text node (of all its text runs), in the order of the fragment tree. The layout is computed when it is out of date.</summary>
    public IReadOnlyList<TextFragment> GetTextFragments(Text text)
    {
        EnsureLayout();
        if (_boxTree is null)
            return [];

        if (_boxTree.GetFirstTextRun(text) is { } firstRun && GetFirstFragment(firstRun) is null)
        {
            EnsureSkippedContentsLaidOut(firstRun, includeSelf: false);
            if (_boxTree is null)
                return [];
        }

        List<TextFragment>? result = null;
        for (var run = _boxTree.GetFirstTextRun(text); run is not null; run = run.NextRunOfNode)
        {
            for (var fragment = GetFirstFragment(run); fragment is not null; fragment = fragment.NextFragmentOfBox)
            {
                (result ??= []).Add((TextFragment)fragment);
            }
        }

        return result is null ? [] : result;
    }

    /// <summary>
    /// Returns the border box of an element in the coordinates of the viewport: the rectangle of its first fragment united with
    /// the non-empty rectangles of the other ones, or null when the element does not generate a box.
    /// </summary>
    public PhysicalRect? GetBorderBoxRect(Element element)
    {
        var fragments = GetFragments(element);
        if (fragments.Count == 0)
            return null;

        var rect = fragments[0].GetRectInRoot();
        for (var i = 1; i < fragments.Count; i++)
        {
            rect = rect.Union(fragments[i].GetRectInRoot());
        }

        return ToViewport(rect);
    }

    /// <summary>
    /// Converts a rectangle relative to the root of the fragment tree (see <see cref="Fragment.GetRectInRoot"/>) to the
    /// coordinates of the viewport (https://drafts.csswg.org/cssom-view/#css-layout-viewport).
    /// </summary>
    /// <remarks>The scroll position of the viewport is subtracted (the scroll positions of the scroll containers are already applied by <see cref="Fragment.GetOffsetInRoot"/>).</remarks>
    public PhysicalRect ToViewport(PhysicalRect rect)
    {
        var offset = _viewportScrollState?.Offset ?? PhysicalOffset.Zero;
        return offset == PhysicalOffset.Zero ? rect : rect.Translate(-offset);
    }

    /// <summary>
    /// Returns the size of the content box of a size container computed by the last layout (see
    /// <see cref="LayoutContext.OnSizeContainerLaidOut"/>), and whether its block size was known before its contents were laid
    /// out (<c>container-type: size</c>, or a definite block size).
    /// </summary>
    public bool TryGetContainerSize(Element element, out PhysicalSize size, out bool hasBlockSize)
    {
        EnsureLayout();
        return TryGetLaidOutContainerSize(element, out size, out hasBlockSize);
    }

    /// <summary>
    /// Returns the size of the content box of a size container computed by its last layout, without computing the layout (the
    /// container queries are evaluated while the styles are computed, possibly by the layout itself): during a layout pass, the
    /// size computed by the current pass once the container is laid out, else the size of the previous pass.
    /// </summary>
    public bool TryGetLaidOutContainerSize(Element element, out PhysicalSize size, out bool hasBlockSize)
    {
        if (_containerSizes is not null && _containerSizes.TryGetValue(element, out var value))
        {
            size = value.Size;
            hasBlockSize = value.HasBlockSize;
            return true;
        }

        size = default;
        hasBlockSize = false;
        return false;
    }

    internal InlineLayoutAlgorithm RentInlineLayout() => _inlineLayouts.TryPop(out var algorithm) ? algorithm : new InlineLayoutAlgorithm();

    internal void ReturnInlineLayout(InlineLayoutAlgorithm algorithm) => _inlineLayouts.Push(algorithm);

    internal void RecordContainerSize(Element element, PhysicalSize size, bool hasBlockSize, int pass) => (_containerSizes ??= new(ReferenceEqualityComparer.Instance))[element] = new ContainerSize(size, hasBlockSize, pass);

    /// <summary>Removes the sizes of the containers that the pass did not lay out (removed from the document, no longer size containers or not rendered).</summary>
    private void RemoveStaleContainerSizes(int pass)
    {
        if (_containerSizes is null || _containerSizes.Count == 0)
            return;

        List<Element>? stale = null;
        foreach (var (element, size) in _containerSizes)
        {
            if (size.Pass != pass)
            {
                (stale ??= []).Add(element);
            }
        }

        if (stale is not null)
        {
            foreach (var element in stale)
            {
                _containerSizes.Remove(element);

                // The styles of the descendants of a container that is no longer rendered queried its last size: they are computed
                // again without it, as the ones of a container that was never laid out
                if (element.IsConnected && _boxTree?.GetPrincipalBox(element) is null && _document.GetStyleEngine() is var styleEngine && styleEngine.IsQueriedWithAnotherSize(element, width: null, height: null))
                {
                    styleEngine.InvalidateQueryContainerDescendants(element);
                }
            }
        }
    }

    /// <summary>Returns a text representation of the fragment tree (see <see cref="FragmentTree.Dump(Fragment)"/>), after computing the layout.</summary>
    public string Dump() => EnsureLayout() is { } root ? FragmentTree.Dump(root) : "";

    /// <summary>
    /// Lays out the viewport box: the initial containing block, whose child is the principal box of the root element. The
    /// viewport is a scroll container whose <c>overflow</c> is propagated from the root or the body element
    /// (https://drafts.csswg.org/css-overflow-3/#overflow-propagation): its classic scrollbars take space from the initial
    /// containing block (https://drafts.csswg.org/css-overflow-3/#scrollbar-sizing).
    /// </summary>
    private BoxFragment LayoutViewport(LayoutContext context, ContainerBox viewport)
    {
        var (overflowStyle, rootStyle) = ScrollContainers.GetViewportStyles(viewport);
        var overflow = ScrollContainers.GetViewportOverflow(overflowStyle);
        var thickness = ScrollContainers.GetScrollbarThickness(context, rootStyle);
        if (thickness <= 0 || ScrollContainers.HidesViewportScrollbars(context.Document))
            return LayoutViewport(context, viewport, default, Scrollbars.None);

        // The scrollbars of the viewport are on the right and at the bottom; scrollbar-gutter applies to the inline edges of
        // the root element
        var writingDirection = rootStyle is null ? WritingDirection.HorizontalLtr : new WritingDirection(rootStyle.WritingMode, Direction.Ltr);
        var gutter = rootStyle?.Overflow.ScrollbarGutter ?? ScrollbarGutter.Auto;
        var scrollbars = ScrollContainers.GetForcedScrollbars(overflow);
        var guessedVerticalScrollbar = false;
        if (_viewportScrollState is { } previous)
        {
            scrollbars |= previous.Scrollbars & ((overflow.X == OverflowKind.Auto ? Scrollbars.Horizontal : Scrollbars.None) | (overflow.Y == OverflowKind.Auto ? Scrollbars.Vertical : Scrollbars.None));
        }
        else if (overflow.Y == OverflowKind.Auto && writingDirection.IsHorizontal && (scrollbars & Scrollbars.Vertical) == Scrollbars.None
            && context.ViewportSize.Width > thickness && context.ViewportSize.Height > 0
            && EstimateTextBlockSize(viewport, context.ViewportSize.Width, 2 * context.ViewportSize.Height) >= 2 * context.ViewportSize.Height)
        {
            // The first layout of a document starts without scrollbars, which a long document then lays out again with its
            // vertical scrollbar (the layout result cache keeps nothing once the initial containing block is narrower): the
            // vertical scrollbar is assumed when the text of the document cannot fit in the viewport
            scrollbars |= Scrollbars.Vertical;
            guessedVerticalScrollbar = true;
        }

        var root = LayoutViewport(context, viewport, ScrollContainers.GetScrollbarSides(scrollbars, overflow, writingDirection, gutter, thickness), scrollbars);

        // The guess holds when the document overflows the viewport by far: the 15px or so of the scrollbar cannot make it fit.
        // Else the layout starts again without scrollbars, as the specification requires.
        if (guessedVerticalScrollbar && root.GetScrollingArea().Height < 1.5 * root.PaddingBoxRect.Height)
        {
            scrollbars &= ~Scrollbars.Vertical;
            root = LayoutViewport(context, viewport, ScrollContainers.GetScrollbarSides(scrollbars, overflow, writingDirection, gutter, thickness), scrollbars);
        }

        var triedScrollbars = ScrollContainers.AddTriedScrollbars(0, scrollbars);
        for (var pass = 0; pass < ScrollContainers.MaxScrollbarPasses; pass++)
        {
            var needed = ScrollContainers.GetNextScrollbars(ScrollContainers.GetNeededScrollbars(overflow, root.GetScrollingArea(), root.PaddingBoxRect), scrollbars, triedScrollbars);
            if (needed == scrollbars)
                break;

            scrollbars = needed;
            triedScrollbars = ScrollContainers.AddTriedScrollbars(triedScrollbars, scrollbars);
            root = LayoutViewport(context, viewport, ScrollContainers.GetScrollbarSides(scrollbars, overflow, writingDirection, gutter, thickness), scrollbars);
        }

        return root;
    }

    /// <summary>
    /// Returns a rough lower estimate of the block size of the text of the in-flow boxes of a horizontal document laid out in a
    /// viewport of the given width, stopping once it reaches <paramref name="limit"/>: the area of the characters (half an em wide,
    /// 1.2em tall) divided by the width. The contents of the boxes that clip their overflow or skip their contents, and of the
    /// absolutely positioned boxes, are ignored.
    /// </summary>
    private static double EstimateTextBlockSize(ContainerBox viewport, double width, double limit)
    {
        const double AverageCharacterWidth = 0.5;
        const double LineHeight = 1.2;
        var area = 0d;
        var areaLimit = limit * width;
        LayoutBox? box = viewport.FirstChild;
        while (box is not null)
        {
            if (box is TextRun run)
            {
                if (!run.IsCollapsibleWhiteSpace)
                {
                    var fontSize = run.Style.FontSize;
                    area += run.Length * AverageCharacterWidth * LineHeight * fontSize * fontSize;
                    if (area >= areaLimit)
                        return limit;
                }
            }
            else if (box is ContainerBox { FirstChild: { } firstChild, SkipsContents: false } container && !PositionedLayout.IsAbsolutelyPositioned(container)
                && ScrollContainers.GetUsedOverflow(container) is (OverflowKind.Visible, OverflowKind.Visible))
            {
                box = firstChild;
                continue;
            }

            // The next box in tree order that is not a descendant of the box
            while (box is not null && box.NextSibling is null)
            {
                box = box.Parent is { } parent && !ReferenceEquals(parent, viewport) ? parent : null;
            }

            box = box?.NextSibling;
        }

        return area / width;
    }

    private BoxFragment LayoutViewport(LayoutContext context, ContainerBox viewport, Sides<double> scrollbarSides, Scrollbars scrollbars)
    {
        // https://drafts.csswg.org/css-exclusions/#exclusions-processing-model: the viewport is laid out again when the exclusion
        // areas of the absolutely positioned boxes of the initial containing block changed (see WrappingContext)
        var root = LayoutViewportOnce(context, viewport, scrollbarSides, scrollbars);
        for (var relayout = 0; relayout < WrappingContext.MaxRelayouts && context.TakeAllowedWrapRelayout(viewport); relayout++)
        {
            context.WrapRelayoutDepth++;
            root = LayoutViewportOnce(context, viewport, scrollbarSides, scrollbars);
            context.WrapRelayoutDepth--;
        }

        return root;
    }

    private BoxFragment LayoutViewportOnce(LayoutContext context, ContainerBox viewport, Sides<double> scrollbarSides, Scrollbars scrollbars)
    {
        ViewportLayoutCount++;

        // (a layout of the viewport replaces the previous one: it balances the same lines when it only changes the scrollbars)
        context.BalancedLineLayoutCount = 0;

        // https://drafts.csswg.org/css-display/#initial-containing-block: the root element is laid out in the initial
        // containing block, which has the size of the viewport (without its scrollbars) and the writing mode of the root element
        var size = new PhysicalSize(Math.Max(0, context.ViewportSize.Width - scrollbarSides.HorizontalSum()), Math.Max(0, context.ViewportSize.Height - scrollbarSides.VerticalSum()));

        // https://drafts.csswg.org/css-sizing-4/#responsive-iframes: a document that opted into responsive embedded sizing
        // records the size of its initial containing block at its first layout, and uses it for the next layouts
        if (context.Document.ResponsiveEmbeddedSizingFlag == true && context.Document.BrowsingContext is { Parent: not null } && _printSession is null)
        {
            size = context.Document.LockedEmbeddedIcbSize ??= size;
        }

        context.InitialContainingBlockSize = size;
        var writingDirection = WritingDirection.FromStyle(viewport.Style.Layout);
        var logicalSize = writingDirection.ToLogical(size);
        var space = ConstraintSpace.ForContentBox(writingDirection, logicalSize.Inline, logicalSize.Block);
        var builder = new FragmentBuilder(writingDirection);

        // The next sibling is read after the layout of a child: the layout of a size container may build again the boxes of
        // the top layer that follow the root box (see BoxTree.RebuildContents)
        for (var child = viewport.FirstChild; child is not null; child = child.NextSibling)
        {
            if (child is not ContainerBox box)
                continue;

            // An absolutely positioned root element and the boxes of the top layer, whose "static position for left, right, and
            // top is zero" (https://drafts.csswg.org/css-position-4/#top-layer), are laid out in the initial containing block
            // (or the viewport for the fixed positioned boxes)
            if (PositionedLayout.IsAbsolutelyPositioned(box))
            {
                builder.AddOutOfFlowCandidate(box, LogicalOffset.Zero);
                continue;
            }

            // https://www.w3.org/TR/SVG11/coords.html#ViewportSpace: the viewport of an SVG document embedded by reference (an
            // object or embed element) is the box of the element, which is sized with the natural dimensions of the document:
            // the width and height of the outermost svg element only give these natural dimensions (as in the browsers)
            var childSpace = space;
            if (box.Kind == ContainerBoxKind.Replaced && box.Element is { } element && ReferenceEquals(element, context.Document.DocumentElement) && BoxGeneration.IsSvgRoot(element)
                && context.Document.BrowsingContext?.Container is HtmlObjectElement or HtmlEmbedElement)
            {
                childSpace = space with { FixedInlineSize = logicalSize.Inline, FixedBlockSize = logicalSize.Block };
            }

            var fragment = context.LayoutBox(box, childSpace);
            var margin = writingDirection.ToLogical(fragment.Margin);
            var inlineOffset = margin.InlineStart;

            // https://drafts.csswg.org/css2/#float-position: a floating root element is shifted to the line-left or line-right
            // edge of the initial containing block
            var layout = box.Style.Layout;
            if (layout.IsFloating && (ExclusionSpace.GetFloatSide(layout.Float, writingDirection) == FloatSide.LineLeft) == writingDirection.IsRightToLeft)
            {
                inlineOffset = logicalSize.Inline - writingDirection.ToLogical(fragment.Size).Inline - margin.InlineEnd;
            }

            builder.AddChild(fragment, new LogicalOffset(inlineOffset, margin.BlockStart));
        }

        var root = new BoxFragment(viewport, size, default, default, default, builder.Build(size))
        {
            ScrollbarsDisplayed = scrollbars,
            Offset = new PhysicalOffset(scrollbarSides.Left, scrollbarSides.Top),
        };

        // The margin box of the root element is the in-flow contents of the viewport (its scrollable overflow includes the
        // block-end margin of the root element, as in the browsers)
        var inFlow = root.LocalRect;
        foreach (var child in root.ChildrenSpan)
        {
            if (child is BoxFragment rootFragment)
            {
                inFlow = BoxFragment.UnionWithEmpty(inFlow, rootFragment.MarginBoxRect.Translate(rootFragment.Offset - rootFragment.RelativeOffset));
            }
        }

        root.InFlowBounds = inFlow;
        PositionedLayout.LayoutOutOfFlowDescendants(context, viewport, root, builder);
        return root;
    }

    internal Fragment? GetFirstFragment(LayoutBox box) => box.FragmentIndexVersion >= _fullFragmentIndexVersion ? box.FirstFragment : null;

    /// <summary>
    /// Links the fragments of each box (<see cref="LayoutBox.FirstFragment"/>, <see cref="Fragment.NextFragmentOfBox"/>), in the
    /// order of the fragment tree, associates the scroll containers with their scrolling boxes (see <see cref="ScrollState"/>),
    /// and returns the fragments of the sticky positioned boxes in that order (or null).
    /// </summary>
    /// <remarks>
    /// When the pass used the results of the previous passes (see <see cref="LayoutResultCache"/>), the index is incremental: the
    /// subtrees of the fragments kept from the previous index are not visited again (the links of their boxes are kept), unless
    /// they contain a fragment that each index collects (see <see cref="NeedsIndexing"/>); then the fragments of the previous
    /// index that are not in the new tree are visited, and their boxes that have no fragment anymore lose their links. The links
    /// of a box are valid when it was indexed after the last full index (see <see cref="GetFirstFragment"/>).
    /// </remarks>
    /// <param name="pass">The layout pass that built the fragment tree.</param>
    /// <param name="reusedFragments">Whether the pass used fragments of the previous passes.</param>
    /// <param name="scrollbarsChangedIntrinsicSizes">
    /// Whether the pass displayed scrollbars of a scroll container that it did not assume when it sized a box from the intrinsic
    /// sizes of that container (see <see cref="ContainerBox.ScrollbarGuttersPass"/>).
    /// </param>
    private List<BoxFragment>? IndexFragments(int pass, bool reusedFragments, out bool scrollbarsChangedIntrinsicSizes)
    {
        scrollbarsChangedIntrinsicSizes = false;
        _assumedScrollbarStates?.Clear();
        var version = ++_fragmentIndexVersion;
        _viewportPaintOrder = null;
        _scrollStateContainers?.Clear();
        _initialScrollTargetBoxes?.Clear();
        var previousRoot = _indexedRoot;
        _indexedRoot = _pages is null ? _root : null;
        if (_root is null)
        {
            _fullFragmentIndexVersion = version;
            DiscardScrollStates();
            return null;
        }

        // (the fragments kept from the previous index are the ones it reached, with the version before this one)
        var incremental = reusedFragments && previousRoot is not null && _pages is null;
        if (!incremental)
        {
            _fullFragmentIndexVersion = version;
        }

        List<BoxFragment>? sticky = null;
        var stack = _fragmentIndexStack;
        stack.Clear();
        if (_pages is { } pages)
        {
            // (the fragments of the pages of a document being printed, in the order of the pages)
            for (var i = pages.Count - 1; i >= 0; i--)
            {
                stack.Push(pages[i].Content);
            }
        }
        else
        {
            UpdateScrollState(ViewportScrollState, _root);
            stack.Push(_root);
        }

        while (stack.TryPop(out var fragment))
        {
            var previousVersion = fragment.IndexVersion;
            if (previousVersion == version)
            {
                // (a fragment linked to itself would make the loops on the fragments of its box endless)
                Debug.Assert(condition: false, "A fragment is several times in the fragment tree");
                continue;
            }

            fragment.IndexVersion = version;
            if (fragment.Box is { } box)
            {
                // The subtree of a fragment kept from the previous index (the only fragment of its box: the fragments of the boxes it
                // contains are in it, see LayoutResultCache) is indexed when nothing in it is collected by each index
                if (incremental && previousVersion == version - 1 && fragment is BoxFragment && ReferenceEquals(box.FirstFragment, fragment) && ReferenceEquals(box.LastFragment, fragment)
                    && box.FragmentIndexVersion >= _fullFragmentIndexVersion && !HasIndexedFragments(fragment))
                {
                    continue;
                }

                fragment.NextFragmentOfBox = null;
                if (box.FragmentIndexVersion != version)
                {
                    box.FragmentIndexVersion = version;
                    box.FirstFragment = fragment;

                    // The scroll-state query containers (https://drafts.csswg.org/css-conditional-5/#scroll-state-container)
                    if (fragment is BoxFragment { Box: { PseudoElement: null, Element: { } containerElement } } containerFragment
                        && (box.Style.Layout.ContainerType & ContainerType.ScrollState) != ContainerType.Normal
                        && ReferenceEquals(_boxTree!.GetPrincipalBox(containerElement), box))
                    {
                        (_scrollStateContainers ??= []).Add(containerFragment);
                    }

                    // The candidate initial scroll targets (https://drafts.csswg.org/css-scroll-snap-2/#initial-scroll-target), in tree order
                    if (box is ContainerBox candidate && candidate.Style.Layout.IsScrollInitialTarget)
                    {
                        (_initialScrollTargetBoxes ??= []).Add(candidate);
                    }
                }
                else
                {
                    box.LastFragment!.NextFragmentOfBox = fragment;
                }

                box.LastFragment = fragment;
                if (fragment is BoxFragment { Box: { Kind: not ContainerBoxKind.TableGrid, Style.Layout.Position: PositionKind.Sticky } } boxFragment)
                {
                    (sticky ??= []).Add(boxFragment);
                }

                // (the scroll containers generated by the pseudo-elements, e.g. ::before or ::scroll-marker-group, have their own scrolling box)
                if (fragment is BoxFragment { IsScrollContainer: true, Box: { ScrollingElement: null, Element: { } originating, PseudoElement: { } pseudoElement, Kind: not ContainerBoxKind.Viewport } } pseudoScrollContainer)
                {
                    var state = GetOrCreateScrollState(originating, pseudoElement);
                    if (state.LayoutVersion != _fragmentIndexVersion)
                    {
                        UpdateScrollState(state, pseudoScrollContainer);
                    }
                }

                if (fragment is BoxFragment { IsScrollContainer: true, Box: { ScrollingElement: { } element, Kind: not ContainerBoxKind.Viewport } } scrollContainer)
                {
                    var state = GetOrCreateScrollState(element);
                    if (state.LayoutVersion != _fragmentIndexVersion)
                    {
                        UpdateScrollState(state, scrollContainer);
                        if (scrollContainer.Box is { } container && container.ScrollbarGuttersPass == pass)
                        {
                            scrollbarsChangedIntrinsicSizes |= (scrollContainer.ScrollbarsDisplayed & ~container.AssumedScrollbars) != Scrollbars.None;
                            if ((container.AssumedScrollbars & ~ScrollContainers.GetForcedScrollbars(state.Overflow)) != Scrollbars.None)
                            {
                                (_assumedScrollbarStates ??= []).Add(state);
                            }
                        }
                    }
                }
            }

            var children = fragment.ChildrenSpan;
            for (var i = children.Length - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }

        if (incremental)
        {
            // The fragments of the previous index that are not in the new tree: their ancestors are not in it either (the subtree of
            // a fragment does not change), and the boxes that were not indexed again have no fragment anymore
            stack.Push(previousRoot!);
            while (stack.TryPop(out var fragment))
            {
                if (fragment.Box is { } box && box.FragmentIndexVersion != version)
                {
                    box.FragmentIndexVersion = 0;
                }

                foreach (var child in fragment.ChildrenSpan)
                {
                    if (child.IndexVersion != version)
                    {
                        stack.Push(child);
                    }
                }
            }

            if (VerifyIncrementalLayout)
            {
                VerifyFragmentIndex(sticky);
            }
        }

        DiscardScrollStates();
        return sticky;
    }

    /// <summary>
    /// When the last pass did not display an automatic scrollbar that it assumed to size a box from the intrinsic sizes of a scroll
    /// container (see <see cref="IntrinsicSizing.GetScrollbarGutters"/>), discards the scrollbars of the scroll containers sized this
    /// way, so that the next pass assumes none of them, and returns <see langword="true"/>.
    /// </summary>
    private bool DiscardWrongScrollbarGuesses()
    {
        if (_assumedScrollbarStates is not { Count: > 0 } states || !states.Exists(static state => (state.Fragment!.Box.AssumedScrollbars & ~state.Scrollbars) != Scrollbars.None))
            return false;

        foreach (var state in states)
        {
            state.Scrollbars = Scrollbars.None;
            LayoutResultCache.Invalidate(state.Fragment!.Box);
        }

        return true;
    }

    /// <summary>
    /// Returns whether a fragment or one of its descendants is collected by each index of the fragment tree (see
    /// <see cref="NeedsIndexing"/>): the result is kept in the fragments, whose subtrees do not change once they are laid out.
    /// </summary>
    private bool HasIndexedFragments(Fragment fragment)
    {
        if (fragment.HasIndexedFragments is { } known)
            return known;

        // (in post-order, without recursion: the fragment tree can be deep)
        var stack = _indexedFragmentsStack;
        stack.Clear();
        stack.Push((fragment, 0));
        while (stack.TryPop(out var item))
        {
            var (current, next) = item;
            var children = current.ChildrenSpan;
            while (next < children.Length && children[next].HasIndexedFragments is not null)
            {
                next++;
            }

            if (next < children.Length)
            {
                stack.Push((current, next + 1));
                stack.Push((children[next], 0));
                continue;
            }

            var result = NeedsIndexing(current);
            foreach (var child in children)
            {
                result |= child.HasIndexedFragments is true;
            }

            current.HasIndexedFragments = result;
        }

        return fragment.HasIndexedFragments is true;
    }

    /// <summary>
    /// Whether a fragment is collected by each index of the fragment tree (see <see cref="IndexFragments"/>): the sticky positioned
    /// boxes, the scroll containers, the scroll-state query containers and the candidate initial scroll targets.
    /// </summary>
    private static bool NeedsIndexing(Fragment fragment)
    {
        if (fragment is not BoxFragment boxFragment)
            return false;

        if (boxFragment.IsScrollContainer)
            return true;

        var layout = boxFragment.Box.Style.Layout;
        return layout.Position == PositionKind.Sticky || layout.IsScrollInitialTarget || (layout.ContainerType & ContainerType.ScrollState) != ContainerType.Normal;
    }

    /// <summary>
    /// Indexes the fragment tree again without the previous index and throws when the links of the boxes or the collected
    /// fragments differ from the ones of the incremental index (see <see cref="VerifyIncrementalLayout"/>).
    /// </summary>
    private void VerifyFragmentIndex(List<BoxFragment>? sticky)
    {
        var expected = new Dictionary<LayoutBox, List<Fragment>>(ReferenceEqualityComparer.Instance);
        var expectedSticky = new List<BoxFragment>();
        var expectedTargets = new List<ContainerBox>();
        var expectedContainers = new List<BoxFragment>();
        var stack = new Stack<Fragment>();
        stack.Push(_root!);
        while (stack.TryPop(out var fragment))
        {
            if (fragment.Box is { } box)
            {
                if (!expected.TryGetValue(box, out var fragments))
                {
                    expected.Add(box, fragments = []);
                    if (fragment is BoxFragment { Box: { PseudoElement: null, Element: { } containerElement } } containerFragment
                        && (box.Style.Layout.ContainerType & ContainerType.ScrollState) != ContainerType.Normal
                        && ReferenceEquals(_boxTree!.GetPrincipalBox(containerElement), box))
                    {
                        expectedContainers.Add(containerFragment);
                    }

                    if (box is ContainerBox { Style.Layout.IsScrollInitialTarget: true } candidate)
                    {
                        expectedTargets.Add(candidate);
                    }
                }

                fragments.Add(fragment);
                if (fragment is BoxFragment { Box: { Kind: not ContainerBoxKind.TableGrid, Style.Layout.Position: PositionKind.Sticky } } boxFragment)
                {
                    expectedSticky.Add(boxFragment);
                }
            }

            var children = fragment.ChildrenSpan;
            for (var i = children.Length - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }

        foreach (var (box, fragments) in expected)
        {
            var index = 0;
            for (var fragment = GetFirstFragment(box); fragment is not null; fragment = fragment.NextFragmentOfBox)
            {
                if (index >= fragments.Count || !ReferenceEquals(fragments[index], fragment))
                    throw new InvalidOperationException($"Incremental layout: the fragment {index} of {BoxTree.Dump(box).Split('\n')[0].Trim()} differs from the index of the fragment tree ({_document.Url})");

                index++;
            }

            if (index != fragments.Count || !ReferenceEquals(box.LastFragment, fragments[^1]))
                throw new InvalidOperationException($"Incremental layout: {BoxTree.Dump(box).Split('\n')[0].Trim()} has {index} indexed fragments instead of {fragments.Count} ({_document.Url})");
        }

        if (_boxTree?.Viewport is { } viewport)
        {
            var boxes = new Stack<LayoutBox>();
            boxes.Push(viewport);
            while (boxes.TryPop(out var box))
            {
                if (!expected.ContainsKey(box) && GetFirstFragment(box) is not null)
                    throw new InvalidOperationException($"Incremental layout: {BoxTree.Dump(box).Split('\n')[0].Trim()} has indexed fragments that are not in the fragment tree ({_document.Url})");

                if (box is ContainerBox container)
                {
                    foreach (var child in container.Children)
                    {
                        boxes.Push(child);
                    }
                }
            }
        }

        if (!expectedSticky.SequenceEqual(sticky ?? []) || !expectedTargets.SequenceEqual(_initialScrollTargetBoxes ?? []) || !expectedContainers.SequenceEqual(_scrollStateContainers ?? []))
            throw new InvalidOperationException($"Incremental layout: the sticky boxes, the initial scroll targets or the scroll-state containers differ from the index of the fragment tree ({_document.Url})");
    }

    /// <summary>The size of the content box of a size container (physical, zoomed px), whether its block size is known, and the pass that computed it.</summary>
    private readonly record struct ContainerSize(PhysicalSize Size, bool HasBlockSize, int Pass);
}
