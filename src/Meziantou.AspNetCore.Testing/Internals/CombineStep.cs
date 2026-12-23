using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.AspNetCore.Testing.Internals;

/// <summary>
/// Combines a locator with another one: the elements that both find, or that either finds. The other locator searches its own
/// page or component; in a filter (<see cref="LocatorFilterOptions.Has"/>), it searches the filtered element.
/// </summary>
internal sealed class CombineStep(Locator other, bool union) : LocatorStep
{
    public override List<Element> Apply(LocatorEvaluator evaluator, SearchScope initialScope, SearchScope scope, List<Element> elements)
    {
        var others = evaluator.Evaluate(other.Steps, initialScope.IncludeNodes ? other.GetRootScope() : initialScope);
        if (union)
            return evaluator.SortInDocumentOrder(elements.Concat(others));

        var set = others.ToHashSet();
        return [.. elements.Where(set.Contains)];
    }

    public override string ToString() => (union ? "Or(" : "And(") + other + ")";
}
