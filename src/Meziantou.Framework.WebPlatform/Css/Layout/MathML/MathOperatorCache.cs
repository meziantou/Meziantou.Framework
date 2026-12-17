namespace Meziantou.Framework.WebPlatform.Css.Layout;

/// <summary>
/// The embellished operators of the MathML boxes of a layout pass (see <see cref="LayoutContext.MathOperators"/>): the core
/// operator, the space-like status, the outermost embellished operator and the operator properties of each box are computed
/// once, so that the boxes of deeply nested rows are not walked again for each of their ancestors.
/// </summary>
internal sealed class MathOperatorCache
{
    private readonly Dictionary<LayoutBox, bool> _spaceLike = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ContainerBox, ContainerBox?> _coreOperators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ContainerBox, ContainerBox> _outermostEmbellishedOperators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ContainerBox, (ContainerBox? Core, MathOperatorProperties Properties)> _operators = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<ContainerBox, ContainerBox?> _lineBreakingRoots = new(ReferenceEqualityComparer.Instance);
    private readonly List<ContainerBox> _path = [];

    /// <summary>The boxes walked by <see cref="MathLayoutBoxes.GetCoreOperator(LayoutBox?, MathOperatorCache?)"/>: they have the same core operator.</summary>
    internal List<ContainerBox> CoreOperatorPath { get; } = [];

    /// <summary>The rows walked to find the root of the line breaking (see <see cref="MathLineBreaking"/>): they have the same root.</summary>
    internal List<ContainerBox> LineBreakingRootPath { get; } = [];

    public bool TryGetLineBreakingRoot(ContainerBox box, out ContainerBox? root) => _lineBreakingRoots.TryGetValue(box, out root);

    public void SetLineBreakingRoot(ContainerBox box, ContainerBox? root) => _lineBreakingRoots[box] = root;

    public bool TryGetSpaceLike(LayoutBox box, out bool isSpaceLike) => _spaceLike.TryGetValue(box, out isSpaceLike);

    public void SetSpaceLike(LayoutBox box, bool isSpaceLike) => _spaceLike[box] = isSpaceLike;

    public bool TryGetCoreOperator(ContainerBox box, out ContainerBox? core) => _coreOperators.TryGetValue(box, out core);

    public void SetCoreOperator(ContainerBox box, ContainerBox? core) => _coreOperators[box] = core;

    /// <summary>
    /// Returns the core operator and the properties of a box when it is an embellished operator: the properties are the ones of
    /// its outermost embellished operator (the box or one of its ancestors whose core operator is the same).
    /// </summary>
    public (ContainerBox? Core, MathOperatorProperties Properties) GetOperator(ContainerBox box)
    {
        if (_operators.TryGetValue(box, out var result))
            return result;

        if (MathLayoutBoxes.GetCoreOperator(box, this) is { } core)
        {
            var embellished = GetOutermostEmbellishedOperator(box, core);
            if (!_operators.TryGetValue(embellished, out result))
            {
                result = (core, MathLayoutBoxes.GetOperatorProperties(embellished, core, this));
                _operators[embellished] = result;
            }
        }

        _operators[box] = result;
        return result;
    }

    private ContainerBox GetOutermostEmbellishedOperator(ContainerBox box, ContainerBox core)
    {
        // The ancestors that are embellished operators because of the box have the same core operator
        _path.Clear();
        var current = box;
        ContainerBox outermost;
        while (true)
        {
            if (_outermostEmbellishedOperators.TryGetValue(current, out var known))
            {
                outermost = known;
                break;
            }

            _path.Add(current);
            if (current.Parent is { } parent && ReferenceEquals(MathLayoutBoxes.GetCoreOperator(parent, this), core))
            {
                current = parent;
                continue;
            }

            outermost = current;
            break;
        }

        foreach (var item in _path)
        {
            _outermostEmbellishedOperators[item] = outermost;
        }

        return outermost;
    }
}
