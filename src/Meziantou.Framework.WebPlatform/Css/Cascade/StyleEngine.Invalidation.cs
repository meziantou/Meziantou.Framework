using System.Runtime.InteropServices;
using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Syntax;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

// The invalidation of the computed styles element by element: when only the DOM, the states of the elements and the animated
// values changed since the last update, and the changes are known (Document.StyleInvalidations, DocumentAnimations), the styles
// of the elements that the changes may affect are checked (see StyleInvalidationFeatures), and only the ones whose cascaded
// values changed are computed again, with their descendants. The other changes (the style sheets, the environment, the fonts,
// the changes that are not recorded) invalidate all the styles (see EnsureUpToDate).
internal sealed partial class StyleEngine
{
    /// <summary>
    /// Whether the invalidations by element are verified (the <c>WEBPLATFORM_VERIFY_STYLE_INVALIDATION</c> environment variable is
    /// <c>1</c>): after each update, the cascade of each kept style is computed again and compared with the cascade of the style,
    /// and an <see cref="InvalidOperationException"/> is thrown when they differ (a missing invalidation). For the tests:
    /// a test that sets it only changes the updates of its thread.
    /// </summary>
    internal static bool VerifyInvalidations
    {
        get => s_verifyInvalidations ?? VerifyInvalidationsByDefault;
        set => s_verifyInvalidations = value;
    }

    private static readonly bool VerifyInvalidationsByDefault = System.Environment.GetEnvironmentVariable("WEBPLATFORM_VERIFY_STYLE_INVALIDATION") == "1";

    [ThreadStatic]
    private static bool? s_verifyInvalidations;

    /// <summary>
    /// The names of the pseudo-elements whose styles are computed, by element (to discard them with the style of the element). The
    /// arrays are never modified (a name is added by replacing the array), so the elements share the common ones (see
    /// <see cref="CommonPseudoElementStyleNames"/>). The names of an element with many of them (e.g. the root element of a view
    /// transition) are in a set.
    /// </summary>
    private readonly Dictionary<Element, ICollection<string>> _pseudoElementStyleNames = new(ReferenceEqualityComparer.Instance);

    /// <summary>The number of names above which the names of the pseudo-elements of an element are in a set.</summary>
    private const int MaxPseudoElementStyleNameArrayLength = 16;

    /// <summary>The names of the pseudo-elements whose styles <see cref="RecalculateStyles"/> computes for every element, in its order.</summary>
    private static readonly string[][] CommonPseudoElementStyleNames =
    [
        ["marker"], ["marker", "before"], ["marker", "before", "after"], ["marker", "after"], ["before"], ["before", "after"], ["after"],
    ];

    /// <summary>Whether styles of WebVTT objects were computed (they inherit from their media element, out of the tree).</summary>
    private bool _hasWebVttStyles;

    /// <summary>Whether a style attribute, or a presentation attribute of an SVG or MathML element, uses a tree-counting function (see <see cref="StyleInvalidationFeatures.UsesTreeCountingFunctions"/>).</summary>
    private bool _inlineStylesUseTreeCountingFunctions;

    private void RecordTreeCountingFunctions(List<Om.CssDeclarationEntry> declarations)
    {
        if (!_inlineStylesUseTreeCountingFunctions && StyleInvalidationFeatures.UsesTreeCountingFunction(declarations))
        {
            _inlineStylesUseTreeCountingFunctions = true;
        }
    }

    /// <summary>Whether a keyframe of an effect of a style uses a tree-counting function, since the styles were all invalidated.</summary>
    internal bool EffectsUseTreeCountingFunctions { get; set; }

    /// <summary>The number of updates whose styles were invalidated element by element (for the tests).</summary>
    internal int ElementInvalidationCount { get; private set; }

    /// <summary>The number of updates that invalidated all the styles (for the tests).</summary>
    internal int FullInvalidationCount { get; private set; }

    /// <summary>The number of siblings added for the changes of the elements next to them (for the tests).</summary>
    internal long InvalidationScopeElementCount { get; private set; }

    private void AddPseudoElementStyleName(Element element, string pseudoElement)
    {
        ref var names = ref CollectionsMarshal.GetValueRefOrAddDefault(_pseudoElementStyleNames, element, out _);
        if (names is HashSet<string> set)
        {
            set.Add(pseudoElement);
            return;
        }

        var array = (string[]?)names;
        if (array is not null && Array.IndexOf(array, pseudoElement) >= 0)
            return;

        if (array is { Length: >= MaxPseudoElementStyleNameArrayLength })
        {
            names = new HashSet<string>(array, StringComparer.Ordinal) { pseudoElement };
            return;
        }

        string[] result = array is null ? [pseudoElement] : [.. array, pseudoElement];
        foreach (var common in CommonPseudoElementStyleNames)
        {
            if (common.AsSpan().SequenceEqual(result))
            {
                result = common;
                break;
            }
        }

        names = result;
    }

    private static string[] GetPseudoElementStyleNames(ICollection<string> names) => names as string[] ?? [.. names];

    /// <summary>The changes of the document since the last update of the styles (see <see cref="ConsumeElementInvalidations"/>).</summary>
    private sealed class ElementInvalidations
    {
        public List<StyleInvalidation>? Changes { get; init; }

        public List<(Element Element, string? PseudoElement)>? AnimationTargets { get; init; }

        /// <summary>The rules that gave the <see cref="StyleInvalidation.RemovedHasScope"/> of the changes, or null.</summary>
        public CascadeRuleSet? RemovedHasScopeRules { get; init; }
    }

    /// <summary>
    /// Returns the changes of the document and of the animations since the last update of the styles of the document, and
    /// clears them, or null when they are not known element by element (all the styles are then invalidated).
    /// </summary>
    private ElementInvalidations? ConsumeElementInvalidations(bool domOrStateChanged, bool animationsChanged)
    {
        // Only the style engine of the document records the changes (the other engines, e.g. the one of the printing, invalidate all
        // their styles)
        if (_environmentOverride is not null || PrintViewportSize is not null)
            return null;

        var log = _document.StyleInvalidations;
        List<StyleInvalidation>? changes = null;
        var known = true;
        if (domOrStateChanged)
        {
            if (log.IsFull)
            {
                known = false;
            }
            else if (log.Entries.Count > 0)
            {
                changes = [.. log.Entries];
            }
        }

        if (log.IsFull)
        {
            AddFullBoxTreeChange();
        }
        else
        {
            AddBoxTreeChanges(log.Entries);
        }

        log.Clear();
        var removedHasScopeRules = _removedHasScopeRules;
        _removedHasScopeRules = null;

        List<(Element Element, string? PseudoElement)>? targets = null;
        if (_document.AnimationsOrNull is { } animations)
        {
            var invalidatedTargets = animations.ConsumeStyleInvalidations();
            if (animationsChanged)
            {
                if (invalidatedTargets is null)
                {
                    known = false;
                }
                else
                {
                    targets = invalidatedTargets;
                }
            }
        }

        return known ? new ElementInvalidations { Changes = changes, AnimationTargets = targets, RemovedHasScopeRules = removedHasScopeRules } : null;
    }

    /// <summary>
    /// Returns whether the styles of the document can be invalidated element by element. The documents in quirks mode (some
    /// rules of the user agent depend on other elements), with an active view transition, SMIL animations, WebVTT
    /// cues or declarations of scroll-driven timelines (the timelines are looked up by name in the styles of other elements)
    /// invalidate all their styles.
    /// </summary>
    private bool CanInvalidateElements() =>
        _environmentOverride is null && PrintViewportSize is null && _document.Mode != DocumentMode.Quirks
        && !_document.HasViewTransitionPseudoTrees && _document.SmilOrNull is null && !_hasWebVttStyles
        && !_inlineStylesDeclareTimelines && !GetTreeStyles(_document).Rules.DeclaresTimelines && !_trees.Values.Any(static tree => tree.Rules.DeclaresTimelines);

    /// <summary>Whether a style attribute declares a named scroll-driven timeline or the timeline of an animation (see <see cref="CascadeRuleSet.DeclaresTimelines"/>).</summary>
    private bool _inlineStylesDeclareTimelines;

    /// <summary>
    /// Invalidates the styles of the elements affected by the changes, or returns false when all the styles must be invalidated.
    /// Called by <see cref="EnsureUpToDate"/> once the versions are updated.
    /// </summary>
    private bool TryInvalidateElements(ElementInvalidations invalidations, bool domChanged, bool targetChanged)
    {
        if (!CanInvalidateElements())
            return false;

        // The styles that nothing computed since the last update (e.g. an animation frame without a read of the styles) are checked
        // again: the styles of their descendants still inherit from the previous ones
        List<Element>? pending = null;
        if (_replacedStyles is { Count: > 0 })
        {
            pending = [.. _replacedStyles.Keys];
            foreach (var (element, style) in _replacedStyles)
            {
                _styles[(element, null)] = style;
                _beforeChangeStyles.Remove((element, null));
            }

            _replacedStyles.Clear();
        }

        // Nothing to invalidate (the before-change styles of a previous update wait for the next computation of the styles)
        if (_styles.Count == 0)
        {
            ResourceChanges.SetFull();
            if (domChanged)
            {
                PruneBeforeChangeStyles();
            }

            // (the inserted elements are not added to a pending computation of the styles: the next update of the animations
            // computes the styles of all the elements, see ComputeAnimationStyles)
            if (!_recalcAll)
            {
                _animationStylesComputed = false;
            }

            ElementInvalidationCount++;
            return true;
        }

        // The style sheets of the document or of a shadow tree changed (e.g. a style element was inserted). No style depends on
        // the shadow trees whose rules were not collected.
        if (!_trees.ContainsKey(_document))
            return false;

        foreach (var (root, tree) in _trees.ToArray())
        {
            if (!ReferenceEquals(GetTreeStyles(root), tree))
                return false;
        }

        var work = new InvalidationWork(this);
        if (!work.Collect(invalidations, targetChanged, pending))
            return false;

        // (the styles computed by the cascades of the checks are computed with the current versions: a change of a version is
        // seen by the next update, as in the layout, see SuspendUpdates)
        var previousRecalculating = _recalculating;
        _recalculating = true;
        _updatesSuspended++;
        try
        {
            var mayHaveTransitions = MayHaveTransitions();
            work.Apply(mayHaveTransitions);
            if (domChanged)
            {
                PruneBeforeChangeStyles();
            }

            // The styles before the change are kept for the transitions, and the invalidated styles are computed again at the
            // next style read or animation frame (see InvalidationWork.Apply and RecalculateStyles)
            if (mayHaveTransitions)
            {
                ScheduleRecalculation(all: false);
            }
            else
            {
                _beforeChangeStyles.Clear();
                _animationStylesComputed = false;
                if (work.HasRetargetedAnimationOwners)
                {
                    ScheduleRecalculation(all: false);
                }

            }

            if (VerifyInvalidations)
            {
                VerifyKeptStyles();
            }
        }
        finally
        {
            _updatesSuspended--;
            _recalculating = previousRecalculating;
        }

        ElementInvalidationCount++;
        return true;
    }

    /// <summary>Returns whether a rule of a pseudo-element of the user agent, of the presentational hints or of the style sheets of the document is a candidate of the elements with an attribute (see <see cref="CascadeRuleSet.HasPseudoElementRulesByAttribute"/>).</summary>
    private bool MayHavePseudoElementRulesByAttribute(string name) =>
        GetUserAgentRuleSet(_document, _environment!).HasPseudoElementRulesByAttribute(name) || PresentationalHintRuleSet.Value.HasPseudoElementRulesByAttribute(name)
        || GetTreeStyles(_document).Rules.HasPseudoElementRulesByAttribute(name);

    /// <summary>The number of siblings read for the changes of the children of their parent (for the tests).</summary>
    internal long InvalidationSiblingCount { get; private set; }

    /// <summary>
    /// The features of the rules that apply to the elements of the document: the user agent, the presentational hints and the style
    /// sheets of the document and of its shadow trees. The rules of a tree apply to its elements, and also to its host, to the
    /// children of its host and to the parts of the shadow trees of its elements: a change is compared with the features of all the trees.
    /// </summary>
    private StyleInvalidationFeatures[] GetInvalidationFeatures()
    {
        var features = new HashSet<StyleInvalidationFeatures>(ReferenceEqualityComparer.Instance)
        {
            GetUserAgentRuleSet(_document, _environment!).InvalidationFeatures,
            PresentationalHintRuleSet.Value.InvalidationFeatures,
        };
        foreach (var tree in _trees.Values)
        {
            features.Add(tree.Rules.InvalidationFeatures);
        }

        return [.. features];
    }

    /// <summary>
    /// Returns the elements that may inherit from an element (see <see cref="GetInheritanceParent"/>): its children, or the children
    /// of its shadow root and the elements assigned to it when it is a slot.
    /// </summary>
    private IEnumerable<Element> GetInheritanceChildren(Element element)
    {
        if (_document.HasShadowRoots)
        {
            for (var child = element.AttachedShadowRoot?.FirstElementChild; child is not null; child = child.NextElementSibling)
                yield return child;

            if (element is HtmlSlotElement slot)
            {
                foreach (var node in slot.AssignedNodesList)
                {
                    if (node is Element assigned)
                        yield return assigned;
                }
            }
        }

        for (var child = element.FirstElementChild; child is not null; child = child.NextElementSibling)
        {
            if (ReferenceEquals(GetInheritanceParent(child), element))
                yield return child;
        }
    }

    /// <summary>The rules whose features gave the scopes of the elements removed since the last update of the styles (see <see cref="GetHasScopeOfRemovedElement"/>), or null.</summary>
    private CascadeRuleSet? _removedHasScopeRules;

    /// <summary>
    /// Returns the elements whose match of <c>:has()</c> the removal of an element may change, relative to its parent, with the rules
    /// of the last update of the styles: the styles are all invalidated when the style sheets of the document changed since then.
    /// </summary>
    internal InvalidationScope GetHasScopeOfRemovedElement(Element element)
    {
        if (_environment is null || !_trees.TryGetValue(_document, out var tree))
            return InvalidationScope.Global;

        if (!ReferenceEquals(_removedHasScopeRules, tree.Rules))
        {
            if (_removedHasScopeRules is not null)
                return InvalidationScope.Global;

            _removedHasScopeRules = tree.Rules;
        }

        return GetScope(GetUserAgentRuleSet(_document, _environment).InvalidationFeatures) | GetScope(PresentationalHintRuleSet.Value.InvalidationFeatures) | GetScope(tree.Rules.InvalidationFeatures);

        InvalidationScope GetScope(StyleInvalidationFeatures features)
            => features.HasScopeDependsOnElements && _document.StyleInvalidations.HasChangeInSubtree(element) ? features.Has : features.GetHasScope(element);
    }

    /// <summary>The target element of the document (<c>:target</c>) at the last update of the styles, or null: it depends on the ids of the elements.</summary>
    private Element? _targetElement;

    /// <summary>Returns whether the cascaded values are the same.</summary>
    private static bool CascadesEqual(Dictionary<string, CascadedValue> x, Dictionary<string, CascadedValue> y, bool lenient = false)
    {
        if (ReferenceEquals(x, y))
            return true;

        if (x.Count != y.Count)
            return false;

        foreach (var (name, value) in x)
        {
            if (!y.TryGetValue(name, out var other))
                return false;

            // (the verification compares the declared values: their typed representations are not compared)
            if ((lenient ? !string.Equals(value.Value.Value, other.Value.Value, StringComparison.Ordinal) : value.Value != other.Value)
                || value.Rank != other.Rank || value.Position != other.Position || value.IsImportant != other.IsImportant
                || !Equals(value.Source, other.Source) || !ReferenceEquals(value.OriginatingElement, other.OriginatingElement))
            {
                return false;
            }

            // A value that rolls back the cascade references the matched declaration blocks, which are not compared
            if (!lenient && MayRollBack(value))
                return false;
        }

        return true;
    }

    /// <summary>
    /// Whether the substitution of a value may roll back the cascade to another declaration of the property: the value contains the
    /// keyword, or a function whose result may be the keyword (the value of a custom property is not: the property itself rolls back).
    /// </summary>
    private static bool MayRollBack(CascadedValue value)
        => value.RollBackSubstitution is not null && (value.Dependencies != CssValueDependencies.None || value.Mixin is not null || ContainsEscape(value.Value.Value) || ContainsEscape(value.Value.ShorthandValue));

    private static bool ContainsEscape(string? value) => value is not null && value.Contains('\\', StringComparison.Ordinal);

    // ----------------------------------------------------------------------------------------------------------------
    // Styles replaced without the styles of the descendants
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// Whether a style query compared a property other than a custom property of a container since the styles were all invalidated:
    /// the styles of the descendants of an element may depend on any of its properties.
    /// </summary>
    internal bool QueriesStandardPropertiesOfContainers { get; set; }

    /// <summary>
    /// Whether the value of a container query referenced the attributes of a container (e.g. <c>style(--a: attr(data-a))</c>) since
    /// the styles were all invalidated: the styles of the descendants of an element may depend on any of its attributes.
    /// </summary>
    private bool _queriesAttributesOfContainers;

    /// <summary>Records the attributes that a value of a container query references, directly or in a custom function.</summary>
    internal void OnContainerQueryValueSubstituted(string value)
    {
        if (!_queriesAttributesOfContainers && ContainsAttrFunction(CssParser.ParseListOfComponentValues(value), includeCustomFunctions: true))
        {
            _queriesAttributesOfContainers = true;
        }
    }

    /// <summary>
    /// The previous styles of the elements whose style is computed again without the styles of their descendants (see
    /// <see cref="CanReplaceStyle"/>), until the new style is computed: the styles of the children then inherit from it.
    /// </summary>
    private Dictionary<Element, ComputedStyle>? _replacedStyles;

    /// <summary>
    /// Returns whether the styles of the descendants of an element are the same when its style is computed again: the declarations
    /// that changed and the effects of its animations only set properties that affect the element itself (see
    /// <see cref="CssPropertyDependencies.OnlyAffectsElement"/>), and none of its children explicitly inherits them.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="previous">The previous style of the element.</param>
    /// <param name="cascade">The new cascaded values of the element.</param>
    /// <param name="effects">The properties animated by the effects of the element, for its new style.</param>
    private bool CanReplaceStyle(Element element, ComputedStyle previous, Dictionary<string, CascadedValue> cascade, IEnumerable<IReadOnlySet<string>> effects)
    {
        // The properties of the root and body elements apply to the viewport. The children of a details or select element inherit
        // from its pseudo-elements.
        if (QueriesStandardPropertiesOfContainers || ReferenceEquals(element, _document.DocumentElement) || ReferenceEquals(element, _document.Body) || element is HtmlDetailsElement or HtmlSelectElement)
            return false;

        var containerSizes = HasQueriedContainerSizes;
        var changed = GetChangedProperties(previous, cascade, effects, property => CssPropertyDependencies.OnlyAffectsElement(property, containerSizes));
        if (changed is null)
            return false;

        if (changed.Count > 0)
        {
            foreach (var child in GetInheritanceChildren(element))
            {
                if (!_styles.TryGetValue((child, null), out var style))
                    continue;

                foreach (var property in changed)
                {
                    if (style.MayExplicitlyInherit(property))
                        return false;
                }
            }
        }

        return true;
    }

    /// <summary>
    /// Returns whether a new style of an element only differs from a previous one, with the same parent, by properties that place and
    /// blend its box without changing the layout of its contents (see <see cref="CssPropertyDependencies.OnlyPlacesElement"/>).
    /// </summary>
    internal static bool OnlyPlacesElement(ComputedStyle previous, ComputedStyle style)
        => GetChangedProperties(previous, style.InitialCascade, style.EffectProperties ?? [], CssPropertyDependencies.OnlyPlacesElement) is not null;

    /// <summary>Computes the new styles that wait for the next read of the style of their element (see <see cref="_replacedStyles"/>): the changes for the box tree are then complete.</summary>
    internal void ComputeReplacedStyles()
    {
        if (_replacedStyles is not { Count: > 0 } styles)
            return;

        foreach (var element in styles.Keys.ToArray())
        {
            if (element.IsConnected)
            {
                _ = GetStyle(element);
            }
        }
    }

    /// <summary>
    /// Returns the physical properties whose values may be different in two styles of an element: the ones whose declarations changed,
    /// and the ones animated by the effects of its animations. Returns null when one of them is not in the properties of <paramref name="accepts"/>.
    /// </summary>
    private static HashSet<string>? GetChangedProperties(ComputedStyle previous, Dictionary<string, CascadedValue> cascade, IEnumerable<IReadOnlySet<string>> effects, Func<string, bool> accepts)
    {
        var changed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var properties in previous.EffectProperties is { } previousEffects ? effects.Concat(previousEffects) : effects)
        {
            foreach (var property in properties)
            {
                if (!Add(property))
                    return null;
            }
        }

        var initial = previous.InitialCascade;
        if (!ReferenceEquals(initial, cascade))
        {
            var ranksChanged = false;
            foreach (var (name, value) in initial)
            {
                if (!cascade.TryGetValue(name, out var other) || !IsSameValue(value, other))
                {
                    if (!Add(name))
                        return null;
                }
                else
                {
                    ranksChanged |= value.Rank != other.Rank || value.Position != other.Position;
                }
            }

            foreach (var name in cascade.Keys)
            {
                // The ranks order the logical properties and the physical properties that they map to
                if ((!initial.ContainsKey(name) || (ranksChanged && LogicalProperties.IsFlowRelative(name))) && !Add(name))
                    return null;
            }
        }

        return changed;

        bool Add(string property)
        {
            // (the children inherit the physical property)
            var physical = LogicalProperties.GetPhysicalProperty(property, previous) ?? property;
            if (!accepts(physical))
                return false;

            changed.Add(physical);
            return true;
        }

        static bool IsSameValue(CascadedValue value, CascadedValue other)
            => value.Value == other.Value && value.IsImportant == other.IsImportant && Equals(value.Source, other.Source) && ReferenceEquals(value.OriginatingElement, other.OriginatingElement) && !MayRollBack(value);
    }

    /// <summary>Makes the styles of the children and of the pseudo-elements of an element inherit from its new style (see <see cref="_replacedStyles"/>).</summary>
    private void MoveStylesOfChildren(Element element, ComputedStyle previous, ComputedStyle style)
    {
        if (!CanReplaceStyle(element, previous, style.InitialCascade, style.EffectProperties ?? []))
        {
            // The new style has other effects (e.g. a transition that starts): the styles of the descendants are computed again
            RecomputeDescendants(element);
            return;
        }

        foreach (var child in GetInheritanceChildren(element))
        {
            if (_styles.TryGetValue((child, null), out var childStyle))
            {
                childStyle.ReplaceParent(style);
            }
        }

        // (the ones kept by CanKeepPseudoElementStyles; the new style may have other effects)
        if (!_pseudoElementStyleNames.TryGetValue(element, out var names))
            return;

        if (MayPseudoElementsExplicitlyInherit(element, names, previous, style.InitialCascade, style.EffectProperties ?? []))
        {
            DiscardPseudoElementStyles(element, MayHaveTransitions());
            return;
        }

        foreach (var name in names)
        {
            if (_styles.TryGetValue((element, name), out var pseudoElementStyle) && ReferenceEquals(pseudoElementStyle.Parent, previous))
            {
                pseudoElementStyle.ReplaceParent(style);
            }
        }
    }

    /// <summary>
    /// Returns whether the styles of the pseudo-elements of an element are the ones a new cascade gives: they are the ones of the
    /// generated content (<c>::before</c>, <c>::after</c>, <c>::marker</c>), whose cascaded values are the same.
    /// </summary>
    private bool CanKeepPseudoElementStyles(Element element, ComputedStyle style, bool attributesChanged, bool usesFunctions)
    {
        if (!_pseudoElementStyleNames.TryGetValue(element, out var names))
            return true;

        // (the keyframes of the animations may reference the attributes of the element, and may have changed)
        if (_document.AnimationsOrNull?.GetElementAnimations(element) is not null)
            return false;

        foreach (var name in names)
        {
            if (name is not ("before" or "after" or "marker") || !_styles.TryGetValue((element, name), out var pseudoElementStyle)
                || !ReferenceEquals(pseudoElementStyle.Parent, style) || !pseudoElementStyle.IsCascadeOfRules || pseudoElementStyle.VisitedLink is not null || pseudoElementStyle.HasAnimationEffects
                || (attributesChanged && (usesFunctions || ReferencesAttributes(pseudoElementStyle)))
                || !CascadesEqual(pseudoElementStyle.InitialCascade, Cascade(element, name, style, out _)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Returns whether a pseudo-element of an element may explicitly inherit a property that is different in its new style.</summary>
    private bool MayPseudoElementsExplicitlyInherit(Element element, IEnumerable<string> names, ComputedStyle previous, Dictionary<string, CascadedValue> cascade, IEnumerable<IReadOnlySet<string>> effects)
    {
        var changed = GetChangedProperties(previous, cascade, effects, static _ => true)!;
        foreach (var name in names)
        {
            if (!_styles.TryGetValue((element, name), out var style))
                continue;

            foreach (var property in changed)
            {
                if (style.MayExplicitlyInherit(property))
                    return true;
            }
        }

        return false;
    }

    private void RecomputeDescendants(Element element)
    {
        AddBoxTreeChange(element);
        DiscardPseudoElementStyles(element, MayHaveTransitions());
        ResourceChanges.Add(element, subtree: true);
        var mayHaveTransitions = MayHaveTransitions();
        var descendants = new List<Element>();
        var stack = new Stack<Element>(GetInheritanceChildren(element).Reverse());
        while (stack.TryPop(out var descendant))
        {
            if (!_styles.Remove((descendant, null), out var style))
                continue;

            descendants.Add(descendant);
            if (mayHaveTransitions)
            {
                _beforeChangeStyles[(descendant, null)] = style;
            }

            DiscardPseudoElementStyles(descendant, mayHaveTransitions);
            foreach (var child in GetInheritanceChildren(descendant).Reverse())
            {
                stack.Push(child);
            }
        }

        if (mayHaveTransitions)
        {
            foreach (var descendant in descendants)
            {
                _ = GetStyleCore(descendant, pseudoElement: null);
            }
        }
    }

    /// <summary>
    /// Returns whether an attribute without namespace of an element is only read, for the styles and the boxes, by the
    /// selectors and by <c>attr()</c> (in the styles of the element): the data attributes, the ARIA attributes, and the global
    /// attributes of the HTML elements that only the accessibility, the user interaction (focus, access keys, drag and drop,
    /// virtual keyboard) and the microdata read. A change of one only changes the styles of the elements that the selectors
    /// referencing it match, and the boxes of the elements whose styles changed. The title of a link or a style element names
    /// the style sheet set of its style sheet, and the elements of the head of the document change the style sheets: their
    /// attributes are not in the list. The <c>alt</c>, <c>src</c>, <c>srcset</c> and <c>loading</c> attributes change the
    /// boxes of the images, and <c>lang</c>, <c>dir</c>, <c>hidden</c>, <c>slot</c>, <c>part</c> and the attributes of the
    /// forms and the tables change the styles or the boxes of other elements: they are not in the list either.
    /// </summary>
    internal static bool IsSelectorOnlyAttribute(Element element, string name)
    {
        if (name.StartsWith("data-", StringComparison.Ordinal) || name.StartsWith("aria-", StringComparison.Ordinal))
            return true;

        return element.IsHtmlNamespace && element.TagId is not (TagId.Link or TagId.Style or TagId.Meta or TagId.Base)
            && name is "title" or "role" or "translate" or "accesskey" or "draggable" or "autocapitalize" or "inputmode" or "enterkeyhint"
                or "itemprop" or "itemscope" or "itemtype" or "itemid" or "itemref" or "tabindex";
    }

    /// <summary>Returns whether the cascaded values of a style reference the attributes of the element (attr()).</summary>
    private static bool ReferencesAttributes(ComputedStyle style)
    {
        foreach (var value in style.InitialCascade.Values)
        {
            if (Contains(value.Value.Value) || Contains(value.Value.ShorthandValue) || Contains(value.Value.ComputationValue))
                return true;
        }

        return false;

        // (the name of a function can contain escapes, e.g. a\74tr() is attr(): a value with an escape is parsed, as in
        // CssSubstitution.MayContainSubstitution)
        static bool Contains(string? value) => value is not null
            && (value.Contains("attr(", StringComparison.OrdinalIgnoreCase) || (value.Contains('\\', StringComparison.Ordinal) && ContainsAttrFunction(CssParser.ParseListOfComponentValues(value))));
    }

    /// <summary>Returns whether component values contain an <c>attr()</c> function, or a custom function, whose result may use one.</summary>
    private static bool ContainsAttrFunction(List<CssComponentValue> values, bool includeCustomFunctions = false)
    {
        foreach (var value in values)
        {
            switch (value)
            {
                case CssFunction function when Infra.InfraAscii.EqualsIgnoreAsciiCase(function.Name, "attr") || (includeCustomFunctions && function.Name.StartsWith("--", StringComparison.Ordinal)) || ContainsAttrFunction(function.Value, includeCustomFunctions):
                    return true;

                case CssSimpleBlock block when ContainsAttrFunction(block.Value, includeCustomFunctions):
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the style of an element is the parent of the styles of other elements through a pseudo-element: the children of a
    /// details element inherit from its <c>::details-content</c>, the contents of a select element from its <c>::picker(select)</c>,
    /// and the highlight pseudo-elements from the ones of the parent element.
    /// </summary>
    private bool HasInheritedPseudoElementStyles(Element element)
    {
        if (!_pseudoElementStyleNames.TryGetValue(element, out var names))
            return false;

        foreach (var name in GetPseudoElementStyleNames(names))
        {
            if (name.StartsWith(DetailsContent, StringComparison.Ordinal) || name.StartsWith(SelectPicker, StringComparison.Ordinal) || IsHighlightPseudoElement(name))
                return true;
        }

        return false;
    }

    /// <summary>Removes the styles of the pseudo-elements of an element; returns false when the element had none.</summary>
    private bool DiscardPseudoElementStyles(Element element, bool keepBeforeChange)
    {
        if (!_pseudoElementStyleNames.Remove(element, out var names))
            return false;

        AddBoxTreeChange(element);
        ResourceChanges.Add(element, subtree: false);
        foreach (var name in GetPseudoElementStyleNames(names))
        {
            if (_styles.Remove((element, name), out var style) && keepBeforeChange)
            {
                _beforeChangeStyles[(element, name)] = style;
            }
        }

        return true;
    }

    /// <summary>
    /// Checks that the cascaded values of each kept style are the ones a new cascade gives, that its parent is the style of its
    /// parent element, and that its computed values are the ones that a new style computes (see <see cref="VerifyInvalidations"/>).
    /// </summary>
    private void VerifyKeptStyles()
    {
        // (the selectors are matched again too)
        ClearSelectorMatchingCache();
        foreach (var ((element, pseudoElement), style) in _styles.ToArray())
        {
            if (pseudoElement is "before" or "after" or "marker" && style.IsCascadeOfRules && element.IsConnected && ReferenceEquals(element.NodeDocument, _document)
                && _styles.GetValueOrDefault((element, null)) is { } originatingStyle && GetInheritanceParent(element) is not null && !IsInDetailsContent(element))
            {
                if (!ReferenceEquals(style.Parent, originatingStyle))
                    throw new InvalidOperationException($"Style invalidation: the style of <{element.LocalName} id='{element.Id}'>::{pseudoElement} was kept, but not the style of the element");

                var cascade = Cascade(element, pseudoElement, style.Parent, out _);
                style.VerifyComputedValues();
                if (!CascadesEqual(style.InitialCascade, cascade, lenient: true))
                    throw new InvalidOperationException($"Style invalidation: the style of <{element.LocalName} id='{element.Id}'>::{pseudoElement} was kept, but its cascaded values changed: {DescribeDifference(style.InitialCascade, cascade)}");

                continue;
            }

            if (pseudoElement is not null || !element.IsConnected || !ReferenceEquals(element.NodeDocument, _document) || element is WebVtt.WebVttElement)
                continue;

            if (!_styles.TryGetValue((element, null), out var current) || !ReferenceEquals(current, style))
                continue;

            var parentElement = GetInheritanceParent(element);
            var expectedParent = parentElement is null ? null : IsInDetailsContent(element) || IsInSelectPicker(element) ? null : _styles.GetValueOrDefault((parentElement, null));
            if (parentElement is not null && expectedParent is not null && !ReferenceEquals(style.Parent, expectedParent))
                throw new InvalidOperationException($"Style invalidation: the style of <{element.LocalName}> was kept, but not the style of its parent <{parentElement.LocalName}> (generations: style {style.Generation}, its parent {style.Parent?.Generation}, current parent {expectedParent.Generation}, engine {_version})");

            if (style.IsCascadeOfRules && element is not HtmlSelectElement && !HasControlBaseAppearance(style))
            {
                var cascade = Cascade(element, pseudoElement: null, style.Parent, out _);
                style.VerifyComputedValues();
                if (!CascadesEqual(style.InitialCascade, cascade, lenient: true))
                    throw new InvalidOperationException($"Style invalidation: the style of <{element.LocalName} id='{element.Id}' class='{element.GetAttributeValue("class")}'> was kept, but its cascaded values changed: {DescribeDifference(style.InitialCascade, cascade)}");
            }
        }
    }

    private static string DescribeDifference(Dictionary<string, CascadedValue> x, Dictionary<string, CascadedValue> y)
    {
        var result = new System.Text.StringBuilder();
        foreach (var name in x.Keys.Union(y.Keys, StringComparer.Ordinal))
        {
            var hasX = x.TryGetValue(name, out var valueX);
            var hasY = y.TryGetValue(name, out var valueY);
            if (hasX && hasY && valueX.Value == valueY.Value && valueX.Rank == valueY.Rank && valueX.Position == valueY.Position && Equals(valueX.Source, valueY.Source))
                continue;

            result.Append(name).Append(": ").Append(hasX ? valueX.Value.Value + "@" + valueX.Rank.ToString(System.Globalization.CultureInfo.InvariantCulture) : "(none)").Append(" -> ").Append(hasY ? valueY.Value.Value + "@" + valueY.Rank.ToString(System.Globalization.CultureInfo.InvariantCulture) : "(none)").Append("; ");
        }

        return result.ToString();
    }

    /// <summary>
    /// Returns whether the insertion or the removal of an element (or a change of its id) may change the styles of other
    /// elements than its siblings and ancestors, beyond the selectors: the elements of the head of the document (the style
    /// sheets, the base URL, the color scheme), the root and body elements, the forms, the labels and the options (see
    /// <see cref="Document.OnElementInsertedOrRemovedForStyles"/> for the form controls), the slots and the shadow hosts (the elements of the shadow trees
    /// and the assigned nodes are not their descendants), and the SVG style elements. The styles of the instances of the elements
    /// referenced by the SVG use elements are not kept between the updates (see <see cref="GetUseInstanceStyle"/>).
    /// </summary>
    internal static bool IsSensitiveNode(Element element)
    {
        if (element is HtmlSlotElement || element.AttachedShadowRoot is not null)
            return true;

        if (element.IsHtmlNamespace)
        {
            return element.TagId is TagId.Base or TagId.Meta or TagId.Link or TagId.Style or TagId.Html or TagId.Head or TagId.Body
                or TagId.Form or TagId.Label or TagId.Option or TagId.Optgroup or TagId.Select or TagId.Object
                || (element is HtmlElement { IsCustomizedFormAssociatedCustomElement: true });
        }

        return element is SvgStyleElement || !(element is SvgElement || element.NamespaceUri == Namespaces.MathML);
    }

    /// <summary>
    /// Whether an attribute of the SVG elements describes their geometry: no computed style depends on it (it is read by the
    /// layout and the painting, even for the elements where it is not a presentation attribute).
    /// </summary>
    private static bool IsSvgGeometryAttribute(string name)
        => name is "points" or "x" or "y" or "dx" or "dy" or "rotate" or "x1" or "y1" or "x2" or "y2" or "width" or "height" or "viewBox"
            or "preserveAspectRatio" or "offset" or "pathLength" or "textLength" or "lengthAdjust" or "startOffset";

    /// <summary>The elements whose styles are checked or discarded for a set of changes.</summary>
    private sealed class InvalidationWork(StyleEngine engine)
    {
        /// <summary>The elements whose own styles are checked.</summary>
        private readonly HashSet<Element> _checks = new(ReferenceEqualityComparer.Instance);

        /// <summary>The elements whose styles and the styles of their descendants are checked.</summary>
        private readonly List<Element> _subtrees = [];

        /// <summary>The elements whose styles are computed again, even when their cascaded values are the same (e.g. their animations changed).</summary>
        private readonly HashSet<Element> _forced = new(ReferenceEqualityComparer.Instance);

        /// <summary>The elements whose attributes (or the ones of their shadow hosts) changed: their styles are computed again when they reference their attributes.</summary>
        private readonly HashSet<Element> _attributesChanged = new(ReferenceEqualityComparer.Instance);

        /// <summary>The nodes removed from the document or inserted in it: their styles are discarded.</summary>
        private readonly List<Node> _removed = [];

        /// <summary>The elements whose styles were checked.</summary>
        private readonly HashSet<Element> _checked = new(ReferenceEqualityComparer.Instance);

        private StyleInvalidationFeatures[] _features = [];
        private bool _usesTreeCountingFunctions;

        /// <summary>
        /// Whether there are custom functions or mixins: the values of the declarations that use them may depend on the attributes or
        /// on the position of the element (<c>attr()</c>, <c>sibling-index()</c>), which their text does not show (e.g. the body of
        /// a function, the arguments or the default values of the parameters of a mixin).
        /// </summary>
        private bool _usesFunctions;

        private bool _usesSlotted;
        private bool _usesPart;

        /// <summary>The shadow roots whose slotted elements are checked (see <see cref="CheckSlottedElements"/>).</summary>
        private readonly HashSet<ShadowRoot> _slottedChecked = new(ReferenceEqualityComparer.Instance);

        /// <summary>Whether the <see cref="StyleInvalidation.RemovedHasScope"/> of the changes are the ones of the rules of the document.</summary>
        private bool _areRemovedHasScopesValid;
        private bool _rootChanged;

        /// <summary>Collects the elements affected by the changes; returns false when all the styles must be invalidated.</summary>
        /// <param name="invalidations">The changes.</param>
        /// <param name="targetChanged">Whether the target element changed.</param>
        /// <param name="pending">The elements whose style must be computed again since a previous update, or null.</param>
        public bool Collect(ElementInvalidations invalidations, bool targetChanged, List<Element>? pending)
        {
            foreach (var element in pending ?? [])
            {
                _checks.Add(element);
                _animated.Add(element);
            }

            _features = engine.GetInvalidationFeatures();
            if (targetChanged && _features.Any(static features => features.UsesTarget))
                return false;

            var treeStyles = engine.GetTreeStyles(engine._document);
            _areRemovedHasScopesValid = invalidations.RemovedHasScopeRules is null || ReferenceEquals(invalidations.RemovedHasScopeRules, treeStyles.Rules);
            _usesFunctions = engine._trees.Values.Any(static tree => tree.FunctionRules.Count > 0 || tree.MixinRules.Count > 0);
            _usesSlotted = engine._document.HasShadowRoots && _features.Any(static features => features.UsesSlotted);
            _usesPart = engine._document.HasShadowRoots && _features.Any(static features => features.UsesPart);
            _usesTreeCountingFunctions = _usesFunctions || engine._inlineStylesUseTreeCountingFunctions || engine.EffectsUseTreeCountingFunctions || _features.Any(static features => features.UsesTreeCountingFunctions);
            if (invalidations.Changes is { } changes)
            {
                foreach (var change in changes)
                {
                    var result = change.Kind switch
                    {
                        StyleInvalidationKind.Attribute => CollectAttribute(change),
                        StyleInvalidationKind.ChildInserted or StyleInvalidationKind.ChildRemoved => CollectChild(change),
                        StyleInvalidationKind.Text => CollectText(change),
                        StyleInvalidationKind.State => CollectState(change),
                        _ => false,
                    };

                    if (!result)
                        return false;
                }
            }

            if (invalidations.AnimationTargets is { } targets)
            {
                foreach (var (element, _) in targets)
                {
                    // (the effects may target the elements of another document, whose styles are invalidated by their engine)
                    if (!element.IsConnected || !ReferenceEquals(element.NodeDocument, engine._document))
                        continue;

                    _checks.Add(element);
                    _animated.Add(element);
                }
            }

            return true;
        }

        private InvalidationScope GetScope(Func<StyleInvalidationFeatures, InvalidationScope> selector)
        {
            var scope = InvalidationScope.None;
            foreach (var features in _features)
            {
                scope |= selector(features);
            }

            return scope;
        }

        /// <summary>The scopes of the changes of the children of the parent that <see cref="CollectChildren"/> visits.</summary>
        private readonly List<StyleInvalidationFeatures.FeatureScopes> _siblingsScopes = [];

        /// <summary>Collects the elements affected by a change of their siblings. The children are only read when a rule may match one of them: a document changed step by step would read them for each step.</summary>
        private bool CollectSiblings(Node parent)
        {
            _siblingsScopes.Clear();
            foreach (var features in _features)
            {
                features.AddSiblingsScopes(parent as Element, _siblingsScopes);
            }

            if (_siblingsScopes.Count == 0 && !_usesTreeCountingFunctions)
                return true;

            for (var sibling = GetFirstElementChild(parent); sibling is not null; sibling = sibling.NextElementSibling)
            {
                engine.InvalidationSiblingCount++;
                var scope = InvalidationScope.None;
                foreach (var scopes in _siblingsScopes)
                {
                    scope |= scopes.GetScope(sibling);
                }

                if (!Apply(scope, sibling))
                    return false;

                // sibling-index() and sibling-count() depend on the position of the element (also in the keyframes of its animations)
                if (_usesTreeCountingFunctions)
                {
                    _checks.Add(sibling);
                    _forced.Add(sibling);
                }
            }

            return true;
        }

        private bool CollectAttribute(StyleInvalidation change)
        {
            if (change.Target is not Element element || !element.IsConnected)
                return true;

            // (a container query that reads an attribute applies to the descendants of the element)
            if (change.Namespace is not null || engine._queriesAttributesOfContainers)
                return false;

            var name = change.Name!;
            var scope = GetScope(features => features.GetAttributeScope(name));
            switch (name)
            {
                case "class":
                    foreach (var className in GetChangedClasses(change.OldValue, change.NewValue))
                    {
                        scope |= GetScope(features => features.GetClassScope(className));
                    }

                    break;

                case "id":
                    // The id of the form-associated elements, of the forms and of the labeled controls relate them to other
                    // elements (the target element, which is looked up by id, is compared: see _targetElement)
                    if (IsSensitiveNode(element) || element is HtmlElement { IsListed: true })
                        return false;

                    if (change.OldValue is { Length: > 0 } oldId)
                    {
                        scope |= GetScope(features => features.GetIdScope(oldId));
                    }

                    if (change.NewValue is { Length: > 0 } newId)
                    {
                        scope |= GetScope(features => features.GetIdScope(newId));
                    }

                    break;

                case "style":
                    // The timelines of the animations are looked up by name in the styles of other elements
                    if (ContainsTimeline(change.OldValue) || ContainsTimeline(change.NewValue))
                        return false;

                    // (a pseudo-element whose style was not computed may now generate a box, as for the attributes below)
                    if (engine.MayHavePseudoElementRulesByAttribute(name))
                    {
                        engine.AddBoxTreeChange(element);
                    }

                    break;

                case "hidden" when element.IsHtmlNamespace && element.TagId is not (TagId.Link or TagId.Style or TagId.Meta or TagId.Base):
                    break;

                case "href" when element.IsHtmlNamespace && element.TagId is TagId.A or TagId.Area:
                    // The visited style of the elements of the link depends on its URL
                    if (engine.HasVisitedLinks)
                        return false;

                    scope |= GetScope(static features => features.GetPseudoClassScope(PseudoClass.AnyLink) | features.GetPseudoClassScope(PseudoClass.Link) | features.GetPseudoClassScope(PseudoClass.Visited));
                    break;

                case "disabled" or "readonly" or "required" or "placeholder" or "checked" or "value" when element is HtmlInputElement or HtmlTextAreaElement or HtmlButtonElement:
                case "disabled" when element is HtmlFieldSetElement or HtmlSelectElement:
                    if (!CollectFormControl(element, disabledChanged: true))
                        return false;

                    break;

                default:
                    // The other attributes may change the states of other elements (e.g. lang, dir), the
                    // presentational hints of other elements (e.g. the attributes of a table, of a body element) or the style
                    // sheets: only the attributes that only the selectors and attr() read (see IsSelectorOnlyAttribute) are
                    // invalidated element by element, the presentation attributes of the SVG elements, which only declare the
                    // properties of their element (as its style attribute), and the attributes of their geometry
                    if (IsSelectorOnlyAttribute(element, name))
                    {
                        // The boxes of the element are not built again for the change (see AddBoxTreeChanges), but its candidate
                        // rules depend on the names of its attributes: a pseudo-element whose style was not computed may now
                        // generate a box (see MayHaveGeneratedContent), so the boxes of the element are built again when a rule of
                        // a pseudo-element is a candidate of the elements with the attribute (e.g. [title]::after)
                        if (engine.MayHavePseudoElementRulesByAttribute(name))
                        {
                            engine.AddBoxTreeChange(element);
                        }
                    }
                    else if (!(element is SvgElement && (PresentationalHints.IsSvgPresentationAttribute(element, name) || IsSvgGeometryAttribute(name))))
                    {
                        return false;
                    }

                    break;
            }

            // The element itself: its style attribute, attr()...
            _checks.Add(element);
            _attributesChanged.Add(element);

            // The attr() of the rules with ::part() reads the attributes of the shadow host
            if (_usesPart && element.AttachedShadowRoot is not null)
            {
                _subtrees.Add(element);
                foreach (var node in element.ShadowIncludingInclusiveDescendants())
                {
                    if (node is Element descendant)
                    {
                        _attributesChanged.Add(descendant);
                    }
                }
            }

            return Apply(scope, element);
        }

        private static bool ContainsTimeline(string? value) => value is not null && value.Contains("timeline", StringComparison.OrdinalIgnoreCase);

        private static IEnumerable<string> GetChangedClasses(string? oldValue, string? newValue)
        {
            var oldClasses = Split(oldValue);
            var newClasses = Split(newValue);
            foreach (var className in oldClasses)
            {
                if (!newClasses.Contains(className))
                    yield return className;
            }

            foreach (var className in newClasses)
            {
                if (!oldClasses.Contains(className))
                    yield return className;
            }

            static HashSet<string> Split(string? value) => value is null ? [] : [.. value.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries)];
        }

        /// <summary>The scope of the pseudo-classes of the form controls (see <see cref="StyleInvalidationFeatures.GetFormControlScope"/>), once it is computed.</summary>
        private InvalidationScope? _formControlScope;

        /// <summary>The elements collected by <see cref="AddFormControlElement"/>.</summary>
        private readonly HashSet<Element> _formControls = new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// Collects the elements affected by a change of the states of a form control (its value, its checkedness, its disabledness,
        /// its validity...): the control, the radio buttons of its group (a radio button is valid when another one of its group is
        /// checked), the controls of a fieldset, and the forms and the fieldsets that contain them, which are valid when their
        /// controls are.
        /// </summary>
        /// <param name="control">The control, or a form or a fieldset whose controls changed.</param>
        /// <param name="disabledChanged">Whether the control may have been disabled or enabled, with its descendants.</param>
        private bool CollectFormControl(Element control, bool disabledChanged)
        {
            if (!AddFormControlElement(control))
                return false;

            switch (control)
            {
                case HtmlInputElement { InputType: InputType.Radio } radio:
                    foreach (var member in radio.GetRadioButtonGroup())
                    {
                        if (!(AddFormControlElement(member) && CollectFormOwners(member)))
                            return false;
                    }

                    break;

                // (the options are disabled with their select element)
                case HtmlFieldSetElement or HtmlSelectElement when disabledChanged:
                    for (var node = control.FirstChild; node is not null; node = node.GetNextInTreeOrder(control))
                    {
                        if (node is Element descendant && (HtmlElementStates.IsEnabledCandidate(descendant) || descendant is HtmlFormElement) && !(AddFormControlElement(descendant) && CollectFormOwners(descendant)))
                            return false;
                    }

                    break;

                // (the default button is the first submit button of the form)
                case HtmlFormElement form when GetScope(static features => features.GetPseudoClassScope(PseudoClass.Default)) != InvalidationScope.None:
                    foreach (var element in form.GetAssociatedElements())
                    {
                        if (HtmlElementStates.IsSubmitButton(element) && !AddFormControlElement(element))
                            return false;
                    }

                    break;
            }

            return CollectFormOwners(control);
        }

        /// <summary>The ancestors of the form controls whose fieldsets were collected by <see cref="CollectFormOwners"/>: the controls of a large group share most of their ancestors.</summary>
        private readonly HashSet<Element> _formControlAncestors = new(ReferenceEqualityComparer.Instance);

        /// <summary>Collects the form owner of a form control and the fieldsets that contain it: their validity depends on it.</summary>
        private bool CollectFormOwners(Element control)
        {
            if (control is HtmlElement { FormOwner: { } form } && !AddFormControlElement(form))
                return false;

            for (var ancestor = control.ParentElement; ancestor is not null && _formControlAncestors.Add(ancestor); ancestor = ancestor.ParentElement)
            {
                if (ancestor is HtmlFieldSetElement && !AddFormControlElement(ancestor))
                    return false;
            }

            return true;
        }

        private bool AddFormControlElement(Element element)
        {
            if (!_formControls.Add(element))
                return true;

            // The boxes of a control (its text, its placeholder, its indicator) depend on its states, the ones of the containers do not
            if (element is not (HtmlFormElement or HtmlFieldSetElement))
            {
                engine.AddBoxTreeChange(element);
            }

            // The directionality of a text control with auto directionality depends on its value
            if (element is HtmlInputElement or HtmlTextAreaElement && FindAutoDirectionalityRoot(element) is not null)
            {
                _subtrees.Add(element);
                if (!Apply(GetScope(static features => features.GetPseudoClassScope(PseudoClass.Dir)), element))
                    return false;
            }

            return Apply(_formControlScope ??= GetScope(static features => features.GetFormControlScope()), element);
        }

        private bool CollectChild(StyleInvalidation change)
        {
            var child = change.Child;
            var shadowRoot = change.Target as ShadowRoot;
            if ((change.Target as Element ?? (shadowRoot is not null && ReferenceEquals(shadowRoot.Host.AttachedShadowRoot, shadowRoot) ? shadowRoot.Host : null)) is not { } parent)
            {
                // The children of the document: the root element changes all the styles (the comments and the doctype do not
                // change the styles; the style sheets of the xml-stylesheet processing instructions are compared)
                return change.Target is Dom.Document && child is not Element;
            }

            // (the nodes inserted in or removed from the element one after the other, see StyleInvalidationLog.Add)
            var changed = false;
            var elementChanged = false;
            var hasScope = InvalidationScope.None;
            for (var i = -1; i < (change.NextChildren?.Count ?? 0); i++)
            {
                var node = i < 0 ? child : change.NextChildren![i];
                if (node is not (Element or Text))
                    continue;

                if (shadowRoot is null && IsSensitiveParent(parent) && !(parent is HtmlLabelElement && node is Text))
                    return false;

                // The styles of a removed node are discarded, and so are the styles of an inserted node: it may have been moved from a
                // node removed before (its removal from the removed node is not recorded)
                _removed.Add(node);
                changed = true;
                if (node is Element changedElement)
                {
                    elementChanged = true;
                    if (change.Kind == StyleInvalidationKind.ChildInserted)
                    {
                        hasScope |= GetScope(features => features.GetHasScope(changedElement));
                    }
                }
            }

            if (!changed || !parent.IsConnected)
                return true;

            if (elementChanged && change.Kind == StyleInvalidationKind.ChildRemoved)
            {
                // (the scope of the removed elements is the one of the rules of the document)
                hasScope = _areRemovedHasScopesValid && !engine._document.HasShadowRoots ? change.RemovedHasScope : GetScope(static features => features.Has);
            }

            return CollectHas(change.Target, hasScope) && CollectChildren(change.Target, elementChanged);
        }

        private bool CollectText(StyleInvalidation change)
        {
            if (change.Target is not (Element or ShadowRoot) || !change.Target.IsConnected)
                return true;

            if (change.Target is Element element and not HtmlLabelElement && IsSensitiveParent(element))
                return false;

            return CollectChildren(change.Target, elementChanged: false);
        }

        /// <summary>The scopes of <c>:has()</c> that were collected for the changes of the children of the elements (see <see cref="CollectHas"/>).</summary>
        private readonly Dictionary<Node, InvalidationScope> _hasScopes = new(ReferenceEqualityComparer.Instance);

        /// <summary>Collects the elements whose match of <c>:has()</c> a change of the children of an element may change: the anchors are the ancestors of the children and their siblings.</summary>
        private bool CollectHas(Node parent, InvalidationScope scope)
        {
            ref var collected = ref CollectionsMarshal.GetValueRefOrAddDefault(_hasScopes, parent, out _);
            if ((collected | scope) == collected)
                return true;

            collected |= scope;
            return Apply(scope, GetFirstElementChild(parent) ?? parent as Element ?? ((ShadowRoot)parent).Host);
        }

        /// <summary>The elements whose changes of children were collected (see <see cref="CollectChildren"/>), and whether an element child changed.</summary>
        private readonly Dictionary<Node, bool> _childrenChanged = new(ReferenceEqualityComparer.Instance);

        /// <summary>Collects the elements affected by a change of the children of an element (an element or a text node inserted or removed, the data of a text changed).</summary>
        private bool CollectChildren(Node parent, bool elementChanged)
        {
            // The elements affected by a change of the children of an element are the same for all its changes (in the document as
            // it is now): they are collected once (e.g. for the rows of a table body inserted one by one)
            if (_childrenChanged.TryGetValue(parent, out var collectedElementChange) && (collectedElementChange || !elementChanged))
                return true;

            _childrenChanged[parent] = elementChanged;
            // An element that contains the target element may have been moved
            if (elementChanged && engine._targetElement is not null && _features.Any(static features => features.UsesTargetWithin))
                return false;

            var parentElement = parent as Element;
            if (parentElement is not null && !Apply(GetScope(static features => features.Empty), parentElement))
                return false;

            // A node assigned to a slot (or that was assigned to it), or the fallback content of a slot, which may be assigned to another slot
            if ((parentElement is HtmlSlotElement || parentElement?.AttachedShadowRoot is not null) && GetScope(static features => features.GetPseudoClassScope(PseudoClass.HasSlotted)) != InvalidationScope.None)
                return false;

            // The directionality of the elements with auto directionality depends on the text of their descendants
            var autoRoot = FindAutoDirectionalityRoot(parentElement);
            if (autoRoot is not null && !CollectDirectionality(autoRoot))
                return false;

            if (engine._document.HasShadowRoots && !CollectSlotDirectionality(parentElement))
                return false;

            // A change of a text only changes the match of the arguments of :has() with :empty (their scopes are in features.Empty) or
            // :dir(); see CollectHas for the inserted and the removed elements
            if (autoRoot is not null && !CollectHas(parent, GetScope(static features => features.Has)))
                return false;

            return !elementChanged || CollectSiblings(parent);
        }

        private static Element? GetFirstElementChild(Node parent) => parent is ShadowRoot shadowRoot ? shadowRoot.FirstElementChild : (parent as Element)?.FirstElementChild;

        /// <summary>Collects the elements affected by a change of the directionality of an element.</summary>
        private bool CollectDirectionality(Element element)
        {
            _subtrees.Add(element);
            return Apply(GetScope(static features => features.GetPseudoClassScope(PseudoClass.Dir)), element);
        }

        /// <summary>Collects the slots with auto directionality whose assigned nodes contain the changed children of an element: their directionality depends on the text of these nodes.</summary>
        private bool CollectSlotDirectionality(Element? parent)
        {
            for (var host = parent; host is not null; host = host.ParentElement)
            {
                if (host.AttachedShadowRoot is not { } shadowRoot)
                    continue;

                for (var node = shadowRoot.FirstChild; node is not null; node = node.GetNextInTreeOrder(shadowRoot))
                {
                    if (node is HtmlSlotElement slot && ReferenceEquals(FindAutoDirectionalityRoot(slot, inclusiveAncestors: false), slot) && !CollectDirectionality(slot))
                        return false;
                }
            }

            return true;
        }

        private bool CollectState(StyleInvalidation change)
        {
            if (change.Target is not Element element || !element.IsConnected)
                return true;

            var states = change.States;
            if (states == StyleInvalidationStates.FormControl)
                return CollectFormControl(element, disabledChanged: false);

            var scope = InvalidationScope.None;
            if ((states & StyleInvalidationStates.Hover) != StyleInvalidationStates.None)
            {
                scope |= GetScope(static features => features.GetPseudoClassScope(PseudoClass.Hover));
            }

            if ((states & StyleInvalidationStates.Active) != StyleInvalidationStates.None)
            {
                scope |= GetScope(static features => features.GetPseudoClassScope(PseudoClass.Active));

                // The color of an active link may be the alink attribute of the body element (a presentational hint)
                if (HtmlElementStates.IsLink(element))
                {
                    scope |= InvalidationScope.Self;
                }
            }

            if ((states & StyleInvalidationStates.Focus) != StyleInvalidationStates.None)
            {
                scope |= GetScope(static features => features.GetPseudoClassScope(PseudoClass.Focus) | features.GetPseudoClassScope(PseudoClass.FocusVisible) | features.GetPseudoClassScope(PseudoClass.FocusWithin));
            }

            if ((states & StyleInvalidationStates.CustomState) != StyleInvalidationStates.None)
            {
                scope |= GetScope(static features => features.GetPseudoClassScope(PseudoClass.State));
            }

            return Apply(scope, element);
        }

        /// <summary>Adds the elements of a scope relative to an element; returns false for the global scope.</summary>
        private bool Apply(InvalidationScope scope, Element element)
        {
            if (scope == InvalidationScope.None)
                return true;

            if ((scope & InvalidationScope.Global) != InvalidationScope.None)
                return false;

            CheckSlottedElements(element);
            if ((scope & InvalidationScope.Self) != InvalidationScope.None)
            {
                AddCheck(element);
            }

            if ((scope & InvalidationScope.Subtree) != InvalidationScope.None)
            {
                _subtrees.Add(element);
            }

            if ((scope & (InvalidationScope.Siblings | InvalidationScope.SiblingSubtrees)) != InvalidationScope.None)
            {
                var added = scope & InvalidationScope.SiblingSubtrees;
                AddNextSiblings(element, added != InvalidationScope.None ? added : InvalidationScope.Siblings);
            }

            if ((scope & (InvalidationScope.AllSiblings | InvalidationScope.AllSiblingSubtrees)) != InvalidationScope.None && element.ParentNode is { } parent)
            {
                AddOtherChildren(parent, element, subtrees: (scope & InvalidationScope.AllSiblingSubtrees) != InvalidationScope.None);
            }

            if ((scope & (InvalidationScope.Ancestors | InvalidationScope.AncestorSiblings)) != InvalidationScope.None)
            {
                AddAncestors(element, scope & (InvalidationScope.Ancestors | InvalidationScope.AncestorSiblings));
            }

            return true;
        }

        /// <summary>
        /// The scopes that contain the next siblings and the ancestors of elements, once these elements were added: the scopes of the
        /// changes of many siblings or descendants overlap, and each element is added once for all of them.
        /// </summary>
        private readonly Dictionary<Element, InvalidationScope> _addedScopes = new(ReferenceEqualityComparer.Instance);

        /// <summary>The nodes whose element children were added, by whether their subtrees were, with the only one that was not (see <see cref="AddOtherChildren"/>).</summary>
        private readonly Dictionary<(Node Parent, bool Subtrees), Element?> _addedChildren = [];

        /// <summary>Records that the elements of a scope of an element are added; returns false when they already were.</summary>
        private bool AddScope(Element element, InvalidationScope scope)
        {
            ref var added = ref CollectionsMarshal.GetValueRefOrAddDefault(_addedScopes, element, out _);
            if ((added & scope) == scope)
                return false;

            added |= scope;
            return true;
        }

        private void AddSibling(Element sibling, bool subtree)
        {
            engine.InvalidationScopeElementCount++;
            if (subtree)
            {
                _subtrees.Add(sibling);
            }
            else
            {
                AddCheck(sibling);
            }
        }

        /// <summary>Adds the next siblings of an element.</summary>
        /// <param name="element">The element.</param>
        /// <param name="scope"><see cref="InvalidationScope.Siblings"/> or <see cref="InvalidationScope.SiblingSubtrees"/>.</param>
        private void AddNextSiblings(Element element, InvalidationScope scope)
        {
            // (the siblings after an element whose next siblings were added are added too)
            for (var current = element; AddScope(current, scope) && current.NextElementSibling is { } sibling; current = sibling)
            {
                AddSibling(sibling, subtree: scope == InvalidationScope.SiblingSubtrees);
            }
        }

        /// <summary>Adds the element children of a node, except one.</summary>
        private void AddOtherChildren(Node parent, Element? except, bool subtrees)
        {
            ref var missing = ref CollectionsMarshal.GetValueRefOrAddDefault(_addedChildren, (parent, subtrees), out var exists);
            if (exists)
            {
                if (missing is not null && !ReferenceEquals(missing, except))
                {
                    AddSibling(missing, subtrees);
                    missing = null;
                }

                return;
            }

            missing = except;
            for (var child = parent.FirstChild; child is not null; child = child.NextSibling)
            {
                if (child is Element childElement && !ReferenceEquals(childElement, except))
                {
                    AddSibling(childElement, subtrees);
                }
            }
        }

        /// <summary>Adds an element and its ancestors.</summary>
        /// <param name="element">The element.</param>
        /// <param name="scope"><see cref="InvalidationScope.Ancestors"/>, or <see cref="InvalidationScope.AncestorSiblings"/> to add their siblings too.</param>
        private void AddAncestors(Element element, InvalidationScope scope)
        {
            // (the ancestors of the summary of the user agent shadow tree of a details element are the details element and its ancestors)
            for (var ancestor = element; ancestor is not null && AddScope(ancestor, scope); ancestor = ancestor.ParentElement ?? (ancestor.ParentNode as ShadowRoot)?.Host)
            {
                AddCheck(ancestor);
                if ((scope & InvalidationScope.AncestorSiblings) != InvalidationScope.None && ancestor.ParentNode is { } parent)
                {
                    AddOtherChildren(parent, except: null, subtrees: false);
                }
            }
        }

        /// <summary>Adds an element whose match of a compound selector may change: its style is checked, and the ones of the parts of its shadow tree (<c>::part()</c>).</summary>
        private void AddCheck(Element element)
        {
            if (_usesPart && element.AttachedShadowRoot is not null)
            {
                _subtrees.Add(element);
            }
            else
            {
                _checks.Add(element);
            }
        }

        /// <summary>
        /// Adds the elements that <c>::slotted()</c> may match when the match of the elements of a shadow tree changes: the children of
        /// its host, and the elements assigned to the slots among them.
        /// </summary>
        private void CheckSlottedElements(Element element)
        {
            if (!_usesSlotted)
                return;

            for (var root = element.GetRoot() as ShadowRoot; root is not null && _slottedChecked.Add(root); root = root.Host.GetRoot() as ShadowRoot)
            {
                for (var child = root.Host.FirstElementChild; child is not null; child = child.NextElementSibling)
                {
                    AddCheck(child);
                }
            }
        }

        /// <summary>
        /// Returns whether a change of the children of an element may change the styles of other elements than its children,
        /// its siblings and its ancestors, beyond the selectors: the contents of the select, option, datalist and details
        /// elements (they are rendered in pseudo-elements, their first summary, their selected options), the first legend of a
        /// fieldset, the default value of a textarea, the text of a style element (HTML or SVG), the sources of the media and picture
        /// elements, the areas of an image map, the frames of a frameset and the labeled control of a label (which its texts do not change).
        /// </summary>
        private static bool IsSensitiveParent(Element element)
        {
            if (element.IsHtmlNamespace)
            {
                return element.TagId is TagId.Select or TagId.Option or TagId.Optgroup or TagId.Datalist or TagId.Details or TagId.Fieldset
                    or TagId.Textarea or TagId.Style or TagId.Object or TagId.Picture or TagId.Video or TagId.Audio or TagId.Map or TagId.Frameset
                    or TagId.Label;
            }

            return element is SvgStyleElement || !(element is SvgElement || element.NamespaceUri == Namespaces.MathML);
        }

        /// <summary>Returns the outermost inclusive ancestor of the element with auto directionality (https://html.spec.whatwg.org/multipage/dom.html#auto-directionality), or null.</summary>
        private static Element? FindAutoDirectionalityRoot(Element? element, bool inclusiveAncestors = true)
        {
            Element? result = null;
            for (var ancestor = element; ancestor is not null; ancestor = inclusiveAncestors ? ancestor.ParentElement : null)
            {
                if (!ancestor.IsHtmlNamespace)
                    continue;

                var dir = ancestor.GetAttributeValue("dir");
                if ((dir is not null && dir.Equals("auto", StringComparison.OrdinalIgnoreCase)) || (ancestor.TagId == TagId.Bdi && dir is null))
                {
                    result = ancestor;
                }
            }

            return result;
        }

        /// <summary>
        /// Discards the styles of the removed nodes, then checks the styles of the affected elements. When the styles may have
        /// transitions, the discarded styles are kept as the before-change styles, and the elements whose styles were discarded
        /// and the inserted elements are added to the styles computed again by the next style read (see <see cref="RecalculateStyles"/>).
        /// </summary>
        public void Apply(bool mayHaveTransitions)
        {
            // (a node inserted again, e.g. by moveBefore(), keeps its styles as the before-change styles; an inserted element
            // without styles transitions from its starting style, and starts its animations: Discard adds it to the styles
            // computed again)
            foreach (var node in _removed)
            {
                if (node is Element element)
                {
                    Discard(element, keepBeforeChange: mayHaveTransitions && element.IsConnected, isInserted: element.IsConnected);
                }
            }

            foreach (var subtree in _subtrees)
            {
                CheckSubtree(subtree, mayHaveTransitions);
            }

            foreach (var element in _checks)
            {
                if (!element.IsConnected)
                    continue;

                if (!engine._styles.TryGetValue((element, null), out var style))
                {
                    engine.ResourceChanges.Add(element, subtree: true);
                }
                else if (_checked.Add(element))
                {
                    Check(element, style, mayHaveTransitions);
                }
            }

            if (_replaced is not null)
            {
                ReplaceStyles(_replaced, mayHaveTransitions);
            }

            // The viewport-percentage lengths depend on the scrollbar gutters of the root and body elements (see GetViewportUnitSize)
            if (_rootChanged && engine._document.DocumentElement is { } root)
            {
                engine._viewportUnitGutters = null;
                Discard(root, mayHaveTransitions);
            }
        }

        /// <summary>The elements whose styles are computed again although their cascaded values are the same: the targets of the effects of the animations that changed.</summary>
        private readonly HashSet<Element> _animated = new(ReferenceEqualityComparer.Instance);

        /// <summary>The elements whose style is computed again without the styles of their descendants, with their style.</summary>
        private List<(Element Element, ComputedStyle Style)>? _replaced;

        /// <summary>
        /// Discards the styles of elements, but not the ones of their descendants, which inherit from the new styles once they are
        /// computed: with the other styles when they may start transitions (see <see cref="RecalculateStyles"/>), otherwise now.
        /// </summary>
        private void ReplaceStyles(List<(Element Element, ComputedStyle Style)> replaced, bool mayHaveTransitions)
        {
            var isDeferred = mayHaveTransitions && engine._document.BrowsingContext is not null;
            foreach (var (element, style) in replaced)
            {
                // (the style of an ancestor may have been discarded since then, with the ones of its descendants)
                if (!engine._styles.TryGetValue((element, null), out var current) || !ReferenceEquals(current, style))
                    continue;

                engine._styles.Remove((element, null));
                (engine._replacedStyles ??= new(ReferenceEqualityComparer.Instance))[element] = style;
                engine.AddBoxTreeStyleChange(element);
                engine.ResourceChanges.Add(element, subtree: false);
                if (mayHaveTransitions)
                {
                    engine._beforeChangeStyles[(element, null)] = style;
                }

                if (isDeferred)
                {
                    engine.AddRecalculationRoot(element, subtree: false);
                }
            }

            if (!isDeferred && engine._replacedStyles is { } styles)
            {
                foreach (var (element, _) in replaced)
                {
                    if (styles.ContainsKey(element))
                    {
                        _ = engine.GetStyleCore(element, pseudoElement: null);
                    }
                }
            }
        }

        private void CheckSubtree(Element root, bool mayHaveTransitions)
        {
            if (!root.IsConnected)
                return;

            var node = (Node?)root;
            while (node is not null)
            {
                if (node is Element element)
                {
                    if (!engine._styles.TryGetValue((element, null), out var style))
                    {
                        engine.ResourceChanges.Add(element, subtree: true);
                    }
                    else if ((_checked.Contains(element) || (_checked.Add(element) && !Check(element, style, mayHaveTransitions))) && GetFirstChild(element) is { } firstChild)
                    {
                        // (an element whose style is discarded is skipped with its descendants)
                        node = firstChild;
                        continue;
                    }
                }

                node = NextSkippingChildren(node, root);
            }
        }

        /// <summary>Returns the first child of the shadow root of an element, or its first child (the children of the element follow the ones of its shadow root, see <see cref="NextSkippingChildren"/>).</summary>
        private static Node? GetFirstChild(Element element) => element.AttachedShadowRoot?.FirstChild ?? element.FirstChild;

        private static Node? NextSkippingChildren(Node node, Node root)
        {
            for (var current = node; current is not null && !ReferenceEquals(current, root); current = current.ParentNode)
            {
                if (current.NextSibling is { } next)
                    return next;

                if (current.ParentNode is ShadowRoot { Host: var host })
                {
                    if (host.FirstChild is { } child && ReferenceEquals(host.AttachedShadowRoot, current.ParentNode))
                        return child;

                    // (the host itself was visited)
                    current = host;
                    if (ReferenceEquals(host, root))
                        return null;

                    if (host.NextSibling is { } nextOfHost)
                        return nextOfHost;
                }
            }

            return null;
        }

        /// <summary>
        /// Checks the style of an element: when its cascaded values are the same, the style is kept (the styles of its
        /// pseudo-elements are discarded); otherwise the styles of the element and of its descendants are discarded, or only the
        /// style of the element when its descendants do not depend on the values that changed (see <see cref="CanReplaceStyle"/>).
        /// Returns whether the styles of the descendants were discarded.
        /// </summary>
        private bool Check(Element element, ComputedStyle style, bool mayHaveTransitions)
        {
            engine.CountStyleWork();
            var change = GetChange(element, style);
            if (change == StyleChange.Subtree)
            {
                Discard(element, mayHaveTransitions);
                return true;
            }

            // The descendants of an element inherit from some of its pseudo-elements (e.g. ::details-content)
            if (engine.HasInheritedPseudoElementStyles(element))
            {
                Discard(element, mayHaveTransitions);
                return true;
            }

            if (engine.CanKeepPseudoElementStyles(element, style, _attributesChanged.Contains(element), _usesFunctions))
            {
                // (the pseudo-elements whose styles were not computed, e.g. ::first-letter, may now have images)
                engine.ResourceChanges.Add(element, subtree: false);
            }
            else if (engine.DiscardPseudoElementStyles(element, mayHaveTransitions) && mayHaveTransitions)
            {
                engine.AddRecalculationRoot(element, subtree: false);
            }

            if (change == StyleChange.Element)
            {
                (_replaced ??= []).Add((element, style));
            }

            return false;
        }

        private enum StyleChange
        {
            None,

            /// <summary>The style of the element changed, but not the values that its descendants depend on.</summary>
            Element,
            Subtree,
        }

        private StyleChange GetChange(Element element, ComputedStyle style)
        {
            if (_forced.Contains(element))
                return StyleChange.Subtree;

            // The visited style of a link, attr(), the custom functions and the mixins (they may reference the attributes) are not compared
            if (style.VisitedLink is not null || !style.IsCascadeOfRules)
                return StyleChange.Subtree;

            var attributesChanged = _attributesChanged.Contains(element);
            if (attributesChanged && (_usesFunctions || ReferencesAttributes(style)))
                return StyleChange.Subtree;

            // (the keyframes of the animations may reference the attributes of the element)
            var animationsChanged = _animated.Contains(element) || (style.HasAnimationEffects && attributesChanged);
            var cascade = engine.Cascade(element, pseudoElement: null, style.Parent, out _);
            if (!animationsChanged && CascadesEqual(style.InitialCascade, cascade))
                return StyleChange.None;

            // (the new style of an element whose animations are retargeted invalidates the styles of their targets, see Discard)
            var animations = engine._document.AnimationsOrNull;
            if (animations is { HasDeclarativeAnimations: true } && animations.HasRetargetedDeclarativeAnimations(element))
                return StyleChange.Subtree;

            var effects = animations?.GetElementAnimations(element)?.Get(pseudoElement: null)?.Select(static effect => effect.AnimatedProperties) ?? [];
            return engine.CanReplaceStyle(element, style, cascade, effects) ? StyleChange.Element : StyleChange.Subtree;
        }

        /// <summary>Whether a discarded style is the one of an element whose animations are retargeted to other elements (see <see cref="WebPlatform.Animations.DocumentAnimations.HasRetargetedDeclarativeAnimations"/>).</summary>
        public bool HasRetargetedAnimationOwners { get; private set; }

        /// <summary>Discards the styles of an element, of its pseudo-elements and of its descendants.</summary>
        /// <param name="root">The element.</param>
        /// <param name="keepBeforeChange">Whether the discarded styles are kept as the before-change styles.</param>
        /// <param name="isInserted">
        /// Whether the element was inserted: an element without style can contain elements with styles, that were moved into it
        /// before its insertion (e.g. a new element that wraps elements of the document).
        /// </param>
        private void Discard(Element root, bool keepBeforeChange, bool isInserted = false)
        {
            // (the boxes of the descendants are built again with the boxes of the element). A removed element has no box anymore,
            // and an element without style (e.g. an inserted element) has no box yet: the boxes of their parent are built again
            // (its children changed), which may be many (e.g. the rows of a table body inserted by innerHTML)
            if (root.IsConnected && engine._styles.ContainsKey((root, null)))
            {
                engine.AddBoxTreeChange(root);
            }

            if (root.IsConnected)
            {
                engine.ResourceChanges.Add(root, subtree: true);
            }

            if (keepBeforeChange && root.IsConnected)
            {
                engine.AddRecalculationRoot(root, subtree: true);
            }

            var animations = engine._document.AnimationsOrNull is { HasDeclarativeAnimations: true } value ? value : null;

            // (the elements assigned to the slots inherit from them, out of the subtree)
            Stack<Element>? assigned = null;
            var node = (Node?)root;
            while (node is not null)
            {
                if (node is Element element && engine._styles.Remove((element, null), out var style))
                {
                    if (keepBeforeChange && element.IsConnected)
                    {
                        engine._beforeChangeStyles[(element, null)] = style;
                    }
                    else if (animations is not null && element.IsConnected && animations.HasRetargetedDeclarativeAnimations(element))
                    {
                        // (the new style of the element updates its animations, which invalidates the styles of their targets)
                        engine.AddRecalculationRoot(element, subtree: false);
                        HasRetargetedAnimationOwners = true;
                    }

                    engine.DiscardPseudoElementStyles(element, keepBeforeChange && element.IsConnected);
                    if (ReferenceEquals(element, engine._document.DocumentElement) || ReferenceEquals(element, engine._document.Body))
                    {
                        _rootChanged |= element.IsConnected;
                    }

                    // The summary of the user agent shadow tree of a details element inherits from it (see HtmlDetailsElement.ImplicitSummary)
                    if (element is HtmlDetailsElement { CreatedImplicitSummary: { } implicitSummary })
                    {
                        Discard(implicitSummary, keepBeforeChange);
                    }

                    if (element is HtmlSlotElement { AssignedNodesList: { Count: > 0 } assignedNodes })
                    {
                        foreach (var assignedNode in assignedNodes)
                        {
                            if (assignedNode is Element assignedElement)
                            {
                                (assigned ??= []).Push(assignedElement);
                                engine.ResourceChanges.Add(assignedElement, subtree: true);
                            }
                        }
                    }

                    if (GetFirstChild(element) is { } firstChild)
                    {
                        node = firstChild;
                        continue;
                    }
                }

                // (the other descendants of an element without style have no style: the styles of the ancestors are computed first)
                node = isInserted ? node.GetNextInTreeOrder(root) : NextSkippingChildren(node, root);
                if (node is null && assigned is not null && assigned.TryPop(out var next))
                {
                    (root, node, isInserted) = (next, next, false);
                }
            }
        }
    }
}
