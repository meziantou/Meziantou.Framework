using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Svg;

/// <summary>
/// The bounding boxes of the elements of a document whose measure reads other elements (the containers, the use elements), or
/// samples curves (the strokes of the paths). The box of a container depends on the transforms of its children, and a transform
/// depends on the box of its element (<c>transform-box: fill-box</c>): without a cache, each level of nested elements measures its
/// content twice.
/// </summary>
/// <remarks>
/// The boxes measured for a viewport from an up-to-date layout are kept until the styles or the layout change. The other ones are
/// only kept until the end of the operation that measures them (see <see cref="BeginOperation"/>).
/// </remarks>
internal sealed class SvgBoundingBoxCache(Document document)
{
    private readonly Dictionary<Key, SvgBoundingBox.Box?> _boxes = [];
    private readonly Dictionary<Key, SvgBoundingBox.Box?> _operationBoxes = [];
    private readonly Dictionary<Element, bool> _nonScalingStrokes = [];
    private readonly HashSet<Element> _measuredElements = [];
    private (int Style, int Layout) _version;
    private int _operationCount;

    /// <summary>
    /// Whether the boxes measured by the current operation cannot be used by the next ones: the measure stopped at
    /// <see cref="Css.Layout.Painter.MaxSvgElementInstances"/>, or it read another document, whose changes are not tracked.
    /// </summary>
    private bool _isOperationResultTransient;

    /// <summary>The number of boxes measured so far (for the tests and the diagnostics).</summary>
    public int MeasureCount { get; private set; }

    public static SvgBoundingBoxCache Get(Element element) => element.NodeDocument.SvgBoundingBoxCache ??= new SvgBoundingBoxCache(element.NodeDocument);

    /// <summary>
    /// Begins an operation that measures boxes: the document does not change until the returned scope is disposed. An operation in
    /// another one is a part of it.
    /// </summary>
    public OperationScope BeginOperation()
    {
        _operationCount++;
        return new OperationScope(this);
    }

    /// <summary>The scope returned by <see cref="BeginOperation"/>.</summary>
    [StructLayout(LayoutKind.Auto)]
    internal readonly ref struct OperationScope(SvgBoundingBoxCache cache)
    {
        public void Dispose()
        {
            if (--cache._operationCount > 0)
                return;

            cache._operationBoxes.Clear();
            if (cache._isOperationResultTransient)
            {
                cache._boxes.Clear();
                cache._isOperationResultTransient = false;
            }
        }
    }

    /// <summary>
    /// Returns the viewport of the outermost svg element of an element when it is known without computing the layout, or null: the
    /// boxes measured without viewport read the same one from the layout when they need it.
    /// </summary>
    public SvgOutermostViewport? GetCurrentViewport(Element element)
        => document.LayoutEngineOrNull is { IsInLayout: false, NeedsLayout: false } && SvgUserSpace.GetOutermostSvgElement(element) is { } outermost ? SvgUserSpace.GetOutermostViewport(outermost) : null;

    /// <summary>Returns the box of an element measured in the current operation, or since the last change of the document (null when the element has no geometry).</summary>
    public bool TryGetBox(Element element, bool fill, bool stroke, SvgOutermostViewport? viewport, out SvgBoundingBox.Box? box)
    {
        RemoveOutdatedBoxes();
        return GetBoxes(viewport).TryGetValue(new Key(element, fill, stroke, viewport, IsInLayout), out box);
    }

    public void AddBox(Element element, bool fill, bool stroke, SvgOutermostViewport? viewport, SvgBoundingBox.Box? box)
    {
        MeasureCount++;
        RemoveOutdatedBoxes();
        GetBoxes(viewport)[new Key(element, fill, stroke, viewport, IsInLayout)] = box;
    }

    /// <summary>Marks the boxes measured by the current operation as unusable by the next ones (see <see cref="_isOperationResultTransient"/>).</summary>
    public void SetOperationResultTransient() => _isOperationResultTransient = _operationCount > 0;

    /// <summary>Whether the content of an element is being measured.</summary>
    public bool IsMeasuring(Element element) => _measuredElements.Contains(element);

    /// <summary>Marks the content of an element as being measured, until <see cref="EndMeasure"/>; returns false when it is already.</summary>
    public bool BeginMeasure(Element element) => _measuredElements.Add(element);

    public void EndMeasure(Element element) => _measuredElements.Remove(element);

    /// <summary>Returns whether an element or one of its descendants has a non-scaling stroke, when it is known since the last change of the document.</summary>
    public bool TryGetNonScalingStroke(Element element, out bool value)
    {
        RemoveOutdatedBoxes();
        return _nonScalingStrokes.TryGetValue(element, out value);
    }

    public void AddNonScalingStroke(Element element, bool value) => _nonScalingStrokes[element] = value;

    private bool IsInLayout => document.LayoutEngineOrNull is { IsInLayout: true };

    // (the changes of a document without layout engine, e.g. the images loaded in an external resource document, are not tracked)
    private Dictionary<Key, SvgBoundingBox.Box?> GetBoxes(SvgOutermostViewport? viewport) => viewport is null || document.LayoutEngineOrNull is null ? _operationBoxes : _boxes;

    private void RemoveOutdatedBoxes()
    {
        var version = (document.GetStyleEngine().Version, document.LayoutEngineOrNull?.LayoutCacheGeneration ?? 0);
        if (version == _version)
            return;

        _version = version;
        _boxes.Clear();
        _operationBoxes.Clear();
        _nonScalingStrokes.Clear();
    }

    /// <param name="Element">The measured element.</param>
    /// <param name="Fill">Whether the box contains the fill of the shapes.</param>
    /// <param name="Stroke">Whether the box contains the stroke of the shapes.</param>
    /// <param name="Viewport">The viewport of the outermost svg element, or null when the measure reads it from the layout.</param>
    /// <param name="IsInLayout">Whether the box is measured during the layout, which has no viewport yet.</param>
    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Key(Element Element, bool Fill, bool Stroke, SvgOutermostViewport? Viewport, bool IsInLayout);
}
