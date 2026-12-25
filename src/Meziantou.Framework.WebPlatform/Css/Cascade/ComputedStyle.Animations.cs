using Meziantou.Framework.WebPlatform.Animations;
using Meziantou.Framework.WebPlatform.Css.Animations;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

// The animation origin of the cascade (https://drafts.csswg.org/css-cascade-5/#cascade-origin-animation): the values of the
// effect stack of the element (https://drafts.csswg.org/web-animations-1/#the-effect-stack), which win over the normal
// declarations and lose to the important declarations
internal sealed partial class ComputedStyle
{
    /// <summary>The keyframe effects that target the element (or the pseudo-element), or null.</summary>
    private readonly List<KeyframeEffect>? _effects;

    /// <summary>
    /// Whether the values of the running transitions apply (https://drafts.csswg.org/css-cascade-5/#cascade-origin-transition);
    /// false for the after-change style (https://drafts.csswg.org/css-transitions-1/#after-change-style).
    /// </summary>
    public bool IncludeTransitions { get; init; } = true;

    /// <summary>
    /// Returns the animated value of a longhand: the value of the running transition (which wins over all the declarations),
    /// or the value of the effect stack of the animations (unless the declaration is important). Returns false when no effect
    /// in effect animates it.
    /// </summary>
    private bool TryGetAnimatedValue(CssPropertyDefinition property, out string value)
    {
        value = "";
        var name = property.Name;
        if (StyleEngine.GetPseudoElementPropertyFilter(PseudoElement) is { } applies && !applies(name))
            return false;

        if (ResolvedAnchorProperties is { } resolved && resolved.Contains(name))
            return false;

        if (!MayBeAnimated(name))
            return false;

        var important = (TryGetCascadedValue(name, out var cascaded) && cascaded.IsImportant) || HasUserAgentImportantOverlay(name);

        // The transitions lose to the important declarations of the user agent and user origins only
        var transition = IncludeTransitions && !cascaded.IsNonAuthorImportant ? GetTransitionEffect(name) : null;
        var effects = important ? null : GetEffectStack(name);
        if (transition is null && effects is null)
            return false;

        // (the values of the transitions replace the values of the animations)
        if (transition is not null)
        {
            (effects ??= []).Add(transition);
        }

        value = ComputeEffectStackValue(property, effects!) ?? "";
        return true;
    }

    /// <summary>Returns the value of a longhand with a list of effects, in the composite order (https://drafts.csswg.org/web-animations-1/#the-effect-stack).</summary>
    private string? ComputeEffectStackValue(CssPropertyDefinition property, List<KeyframeEffect> effects)
    {
        var context = new CssInterpolationContext(this);
        string? result = ComputeUnanimatedProperty(property);
        if (property.Name == "transform" && effects.Count > 1)
            return ComputeTransformStackValue(property, effects, result, context);

        foreach (var effect in effects)
        {
            var underlying = result;
            result = ComputeEffectValue(effect, property.Name, underlying, context, (keyframe, declared) => ComputeKeyframeValue(property, keyframe, declared, underlying));
        }

        return result;
    }

    /// <summary>
    /// Returns the value of <c>transform</c> with several effects. An effect whose values are added to the underlying list appends
    /// its functions to it (https://drafts.csswg.org/css-transforms-2/#combining-transform-lists), and interpolating two lists that
    /// start with the same functions keeps these functions: the value of the effect is computed without the underlying list and
    /// appended to it, so that the functions of the effects below are not parsed and serialized again for each effect.
    /// </summary>
    private string? ComputeTransformStackValue(CssPropertyDefinition property, List<KeyframeEffect> effects, string? unanimated, CssInterpolationContext context)
    {
        var stack = new CssTransformStack(context, unanimated);
        foreach (var effect in effects)
        {
            if (effect.GetIterationProgress() is not { } progress)
                continue;

            if (FindInterval(effect, property.Name, progress) is not { } interval)
                continue;

            // (the final value of the accumulated iterations is the value of the last keyframe)
            if (IsAdded(effect, interval.Start) && (interval.End is not { } end || IsAdded(effect, end))
                && (effect.IterationCompositeValue != IterationCompositeOperation.Accumulate || (interval.Last.Keyframe is not null && !IsRevertKeyword(interval.Last.Declared.Value)))
                && stack.CanAppend)
            {
                stack.Append(ComputeIntervalValue(effect, property.Name, progress, interval, CssTransformStack.None, context, (keyframe, declared) => ComputeKeyframeValue(property, keyframe, declared, CssTransformStack.None)));
                continue;
            }

            var underlying = stack.Value;
            stack.Value = ComputeIntervalValue(effect, property.Name, progress, interval, underlying, context, (keyframe, declared) => ComputeKeyframeValue(property, keyframe, declared, underlying));
        }

        return stack.Value;

        // (the value of a neutral keyframe is the underlying value; the revert keywords refer to it)
        bool IsAdded(KeyframeEffect effect, PropertyKeyframe keyframe) => keyframe.Keyframe is null
            || (GetComposite(effect, keyframe.Keyframe.Composite) == CompositeOperation.Add && !IsRevertKeyword(keyframe.Declared.Value));
    }

    /// <summary>Returns the animated value of a custom property, or false when no effect in effect animates it.</summary>
    private bool TryGetAnimatedCustomPropertyValue(string name, out string? value)
    {
        value = null;
        if (!MayBeAnimated(name))
            return false;

        var transition = IncludeTransitions ? GetTransitionEffect(name) : null;
        var important = _cascaded.TryGetValue(name, out var cascaded) && cascaded.IsImportant;
        var effects = important ? null : GetEffectStack(name);
        if (transition is null && effects is null)
            return false;

        var registration = RegisteredProperties.GetValueOrDefault(name);
        var context = new CssInterpolationContext(this);
        var result = ComputeUnanimatedCustomProperty(name, registration);
        foreach (var effect in (IEnumerable<KeyframeEffect>?)effects ?? [])
        {
            result = ComputeCustomPropertyEffectValue(effect, name, result, registration, context);
        }

        if (transition is not null)
        {
            result = ComputeCustomPropertyEffectValue(transition, name, result, registration, context);
        }

        // A registered custom property whose animated value is invalid at computed-value time (e.g. var(--invalid, invalid)) is
        // unset; it is not the underlying value of the next effects: as in the browsers, they replace it
        value = result ?? GetInvalidValue(name, registration);
        return true;
    }

    /// <summary>
    /// Computes the effect value of a keyframe effect for a custom property. The value is attr()-tainted when a keyframe is, or
    /// when the underlying value is and the effect uses it: an effect that replaces the underlying value drops its taint
    /// (https://drafts.csswg.org/css-values-5/#attr-security).
    /// </summary>
    private string? ComputeCustomPropertyEffectValue(KeyframeEffect effect, string name, string? underlying, CustomPropertyRegistration? registration, CssInterpolationContext context)
    {
        var rareData = Rare;
        var underlyingTainted = rareData.CustomPropertyTainted;
        var revertsToUnderlying = false;
        rareData.CustomPropertyTainted = false;
        var result = ComputeEffectValue(effect, name, underlying, context, out var usesUnderlying, (keyframe, declared) =>
        {
            if (IsRevertKeyword(declared.Value))
            {
                revertsToUnderlying = true;
                return underlying;
            }

            if (keyframe.IsAttrTainted)
            {
                Rare.CustomPropertyTainted = true;
            }

            return ComputeCustomProperty(name, new CascadedValue(declared, 0, keyframe.Source), registration, rollbacks: 0, nullWhenInvalid: true);
        });
        rareData.CustomPropertyTainted |= underlyingTainted && (usesUnderlying || revertsToUnderlying);
        return result;
    }

    /// <summary>Returns the after-change style of the element: the same cascade, without the transitions (https://drafts.csswg.org/css-transitions-1/#after-change-style).</summary>
    internal ComputedStyle CreateAfterChangeStyle()
    {
        if (!IncludeTransitions)
            return this;

        if (_rareData?.AfterChangeStyle is { } afterChangeStyle)
            return afterChangeStyle;

        // The inherited values are the ones of the after-change style of the parent
        _cascadedShared = true;
        return Rare.AfterChangeStyle = WithVisitedCascadeOf(new ComputedStyle(Engine, Element, PseudoElement, Parent?.CreateAfterChangeStyle(), _cascaded, cascadedShared: true) { HighlightParent = HighlightParent, IncludeTransitions = false }, sameCascadedValues: true);
    }

    /// <summary>
    /// Returns the after-change style of the element, but inheriting from the current style of the parent (with the values of its
    /// transitions): a value that differs from the after-change value only because of the transitions of the ancestors (e.g. an
    /// em length when the font size of the parent transitions) does not start a transition
    /// (https://drafts.csswg.org/css-transitions-1/#starting: "inherited (directly or indirectly) from another element that is
    /// transitioning the same property").
    /// </summary>
    internal ComputedStyle CreateAfterChangeStyleInheritingCurrentParent()
    {
        _cascadedShared = true;
        return WithVisitedCascadeOf(new ComputedStyle(Engine, Element, PseudoElement, Parent, _cascaded, cascadedShared: true) { HighlightParent = HighlightParent, IncludeTransitions = false }, sameCascadedValues: true);
    }

    /// <summary>
    /// Returns the style with the same cascade and the animations of the element at the current time: the before-change style
    /// of a transition is "the computed values of all properties on the element as of the previous style change event, except
    /// with any styles derived from declarative animations such as CSS Transitions, CSS Animations, and SMIL Animations updated
    /// to the current time" (https://drafts.csswg.org/css-transitions-1/#before-change-style). The animated values of the style
    /// were computed when it was (e.g. by the last rendering update, before a transition ended).
    /// </summary>
    /// <param name="includeNewAnimations">Whether the style is created even when the element had no animations when it was computed (the layout started some).</param>
    internal ComputedStyle WithCurrentAnimations(bool includeNewAnimations = false)
    {
        if (_effects is null && !includeNewAnimations)
            return this;

        _cascadedShared = true;
        var style = new ComputedStyle(Engine, Element, PseudoElement, Parent, _cascaded, cascadedShared: true) { HighlightParent = HighlightParent, IncludeTransitions = IncludeTransitions };
        style._hasOverlayAutoRule = _hasOverlayAutoRule;
        return WithVisitedCascadeOf(style, sameCascadedValues: true);
    }

    /// <summary>Returns the computed value of a longhand without the animations and the transitions.</summary>
    internal string GetUnanimatedComputedValue(string property)
    {
        if (_effects is not { Count: > 0 } || CssPropertyRegistry.Get(property) is not { IsShorthand: false } definition)
            return GetComputedValue(property);

        return ComputeUnanimatedProperty(definition);
    }

    /// <summary>
    /// Returns the style of the element without its animations and its transitions, including the ones of its custom properties
    /// (e.g. <c>display: var(--x)</c> with an animated <c>--x</c>), or the style itself when it has no animation.
    /// </summary>
    private ComputedStyle GetBaseStyle()
    {
        if (_effects is not { Count: > 0 })
            return this;

        _cascadedShared = true;
        return new ComputedStyle(Engine, Element, PseudoElement, Parent, _cascaded, cascadedShared: true, animated: false) { HighlightParent = HighlightParent, IncludeTransitions = false };
    }

    /// <summary>
    /// Returns whether the element is not rendered: its display is none (without the animations of the element, which do not
    /// cancel themselves, including the ones of the custom properties it uses), or the display of an ancestor is none.
    /// </summary>
    internal bool IsDisplayNoneForAnimations()
    {
        if (GetUnanimatedComputedValue("display") == "none" && GetBaseStyle().GetComputedValue("display") == "none")
            return true;

        // A ::before or ::after pseudo-element whose content is none (or normal) does not exist
        if (PseudoElement is "before" or "after" && GetUnanimatedComputedValue("content") is "none" or "normal")
            return true;

        // A ::marker pseudo-element exists only when its originating element is a list item
        if (PseudoElement == "marker" && Parent is { } originating && !originating.GetComputedValue("display").Contains("list-item", StringComparison.Ordinal))
            return true;

        for (var style = Parent; style is not null; style = style.Parent)
        {
            if (style.GetComputedValue("display") == "none")
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the properties targeted by the effects of the element that are current or in effect and whose animation is not
    /// removed, or null: "the user agent must act as if the will-change property on the target element includes the property"
    /// (https://drafts.csswg.org/web-animations-1/#side-effects-section).
    /// </summary>
    internal HashSet<string>? GetRelevantAnimatedProperties()
    {
        if (_effects is not { Count: > 0 } effects)
            return null;

        HashSet<string>? result = null;
        foreach (var effect in effects)
        {
            if (effect.Animation is not { ReplaceState: not AnimationReplaceState.Removed } || !effect.IsRelevant)
                continue;

            foreach (var property in effect.AnimatedProperties)
            {
                if (!CssPropertyRegistry.IsCustomProperty(property))
                {
                    (result ??= new HashSet<string>(StringComparer.Ordinal)).Add(property);
                }
            }
        }

        return result;
    }

    /// <summary>Returns whether a property is animated by an effect in effect that is not a CSS transition.</summary>
    internal bool IsAnimatedByAnimations(string property) => _effects is { Count: > 0 } && !HasUserAgentImportantOverlay(property) && GetEffectStack(property) is not null;

    /// <summary>
    /// Returns the value of a property with the effects of the animations up to <paramref name="animation"/> in the composite
    /// order, including its effect when it was removed (https://drafts.csswg.org/web-animations-1/#dom-animation-commitstyles).
    /// </summary>
    internal string? ComputeCommittedValue(string property, Animation animation)
    {
        // The effect of the animation is committed even when it is not in the effect stack of the target (e.g. an effect of zero
        // duration, which is not in effect at its end, but is with the endpoint-inclusive active interval)
        var candidates = _effects ?? [];
        if (animation.EffectValue is KeyframeEffect own && !candidates.Contains(own))
        {
            candidates = [.. candidates, own];
        }

        var effects = new List<KeyframeEffect>();
        foreach (var effect in candidates)
        {
            if (effect.Animation is not { } effectAnimation || !Animates(effect, property) || effect.GetIterationProgress() is null)
                continue;

            if (effectAnimation.ReplaceState == AnimationReplaceState.Removed && !ReferenceEquals(effectAnimation, animation))
                continue;

            if (effectAnimation.CompareCompositeOrder(animation) <= 0)
            {
                effects.Add(effect);
            }
        }

        effects.Sort(static (a, b) => a.Animation!.CompareCompositeOrder(b.Animation!));
        var context = new CssInterpolationContext(this);
        if (CssPropertyRegistry.IsCustomProperty(property))
        {
            var registration = RegisteredProperties.GetValueOrDefault(property);
            var customResult = ComputeUnanimatedCustomProperty(property, registration);
            foreach (var effect in effects)
            {
                var underlying = customResult;
                customResult = ComputeEffectValue(effect, property, underlying, context, (keyframe, declared) => IsRevertKeyword(declared.Value) ? underlying : ComputeCustomProperty(property, new CascadedValue(declared, 0, keyframe.Source), registration, rollbacks: 0));
            }

            return customResult;
        }

        if (CssPropertyRegistry.Get(property) is not { IsShorthand: false } definition)
            return null;

        return ComputeEffectStackValue(definition, effects);
    }

    /// <summary>Adds the names of the custom properties animated by the effects in effect.</summary>
    private void AddAnimatedCustomPropertyNames(SortedSet<string> names)
    {
        if (_effects is not { Count: > 0 } effects)
            return;

        foreach (var effect in effects)
        {
            if (!effect.IsInEffect)
                continue;

            foreach (var property in effect.AnimatedProperties)
            {
                if (CssPropertyRegistry.IsCustomProperty(property))
                {
                    names.Add(property);
                }
            }
        }
    }

    /// <summary>
    /// Returns the tree of the declaration of the animated value of a property: the tree of the @keyframes rule of the top
    /// effect that animates it (its tree-scoped references, e.g. a counter style name, are resolved in this tree,
    /// https://drafts.csswg.org/css-scoping/#shadow-names). Returns false when no effect animates the property.
    /// </summary>
    internal bool TryGetAnimatedTreeScope(string property, out Dom.Node? treeScope)
    {
        treeScope = null;
        if (_effects is not { Count: > 0 } || !MayBeAnimated(property) || GetEffectStack(property) is not { } effects)
            return false;

        for (var i = effects.Count - 1; i >= 0; i--)
        {
            foreach (var keyframe in effects[i].Keyframes)
            {
                if (keyframe.Longhands.ContainsKey(property) && keyframe.Source is { } source)
                {
                    treeScope = source.TreeScope;
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>
    /// Returns the effects in effect that animate a property (a physical longhand or a custom property), sorted by the
    /// composite order of their animations, or null when there is none.
    /// </summary>
    private List<KeyframeEffect>? GetEffectStack(string property)
    {
        List<KeyframeEffect>? result = null;
        foreach (var effect in _effects!)
        {
            if (effect.Animation is not { ReplaceState: not AnimationReplaceState.Removed } animation || animation is CssTransition || IsInactiveWhilePrinting(animation) || !Animates(effect, property) || effect.GetIterationProgress() is null)
                continue;

            (result ??= []).Add(effect);
        }

        if (result is { Count: > 1 })
        {
            result.Sort(static (a, b) => a.Animation!.CompareCompositeOrder(b.Animation!));
        }

        return result;
    }

    /// <summary>
    /// Whether the timeline of an animation is inactive in the printed pages: the scroll progress timeline of the root scroller of
    /// the printed document, whose content is fully in view in the pages (https://github.com/w3c/csswg-drafts/issues/8226).
    /// </summary>
    private bool IsInactiveWhilePrinting(Animation animation)
        => Engine.PrintViewportSize is not null && animation.Timeline is ScrollTimeline and not ViewTimeline && ((ScrollTimeline)animation.Timeline).Source is { } source && ReferenceEquals(source, Engine.Document.ScrollingElement);

    /// <summary>
    /// Returns whether the style has the same after-change computed values as another style of the same element (e.g. its
    /// before-change style): the elements of the inheritance chain are the same, with the same cascaded values, and neither the
    /// element nor its ancestors have an animation other than the CSS transitions that may change the values of the element.
    /// </summary>
    internal bool HasSameComputedValuesAs(ComputedStyle other)
    {
        var acrossStyleSheets = false;
        if (!Engine.BeforeChangeComparableByCascade)
        {
            acrossStyleSheets = Engine.BeforeChangeComparableByCascadeAcrossStyleSheets;
            if (!acrossStyleSheets)
                return false;
        }

        if (HasEffectsInEffect() || other.HasEffectsInEffect() || !HasSameDeclarationsAs(other, acrossStyleSheets))
            return false;

        var (parent, otherParent) = (Parent, other.Parent);
        if (parent is null || otherParent is null)
            return parent is null && otherParent is null;

        if (InheritsFromEffectsOf(parent) || InheritsFromEffectsOf(otherParent))
            return false;

        // (the last comparison is compared by reference: the styles do not change in a generation)
        var last = Engine.LastParentComparison;
        if (!ReferenceEquals(last.Style, parent) || !ReferenceEquals(last.Other, otherParent))
        {
            last = (parent, otherParent, parent.InheritsSameValuesAs(otherParent, acrossStyleSheets));
            Engine.LastParentComparison = last;
        }

        return last.Result;
    }

    /// <summary>
    /// Returns whether the descendants of an element inherit the same values from this style of the element as from another one
    /// (see <see cref="HasSameComputedValuesAs"/>). The values of the properties that only affect the element itself may differ.
    /// </summary>
    private bool InheritsSameValuesAs(ComputedStyle other, bool acrossStyleSheets)
    {
        var (a, b) = (this, other);
        while (true)
        {
            if (!a.HasOnlyEffectsNeutralToDescendants() || !b.HasOnlyEffectsNeutralToDescendants() || !a.HasSameDeclarationsAs(b, acrossStyleSheets))
                return false;

            if (a.Parent is not { } parent || b.Parent is not { } otherParent)
                return a.Parent is null && b.Parent is null;

            if (a.InheritsFromEffectsOf(parent) || b.InheritsFromEffectsOf(otherParent))
                return false;

            (a, b) = (parent, otherParent);
        }
    }

    private bool HasSameDeclarationsAs(ComputedStyle other, bool acrossStyleSheets)
    {
        // (the overlay of an element depends on whether it is in the top layer, not on its cascaded values)
        if (!ReferenceEquals(Element, other.Element) || PseudoElement != other.PseudoElement || _hasOverlayAutoRule != other._hasOverlayAutoRule)
            return false;

        // The values that depend on the element (attr(), the tree-counting functions) or on the size of a container are not the same
        // values because their declarations are the same (the two styles often share their cascaded values)
        var dependencies = CssValueDependencies.Element | CssValueDependencies.ContainerSize;
        if (acrossStyleSheets)
        {
            dependencies |= CssValueDependencies.StyleSheets;
        }

        return (CascadeDependencies & dependencies) == CssValueDependencies.None && HaveSameCascadedValues(_cascaded, other._cascaded);
    }

    private CssValueDependencies? _cascadeDependencies;

    /// <summary>
    /// What the computed values depend on, other than the cascaded values: found once by style, so the comparison of the styles of
    /// the descendants of an element (see <see cref="InheritsSameValuesAs"/>) does not enumerate its cascaded values each time.
    /// </summary>
    private CssValueDependencies CascadeDependencies
    {
        get
        {
            if (_cascadeDependencies is { } dependencies)
                return dependencies;

            dependencies = CssValueDependencies.None;
            foreach (var value in _cascaded.Values)
            {
                // (the arguments of a mixin and its local variables may depend on the element, or on other rules)
                dependencies |= value.Mixin is null ? value.Dependencies : CssValueDependencies.Element | CssValueDependencies.StyleSheets;
            }

            _cascadeDependencies = dependencies;
            return dependencies;
        }
    }

    /// <summary>
    /// Whether the effects in effect of the element, other than the ones of its CSS transitions, only animate properties whose value
    /// changes no computed value of the descendants, unless they explicitly inherit it (see <see cref="InheritsFromEffectsOf"/>).
    /// The descendants inherited the values of the effects that were in effect when the style was computed: an animation canceled
    /// since then, or whose keyframes changed, still counts.
    /// </summary>
    private bool HasOnlyEffectsNeutralToDescendants()
    {
        if (_rareData?.PropertiesInEffect is { } propertiesInEffect)
        {
            foreach (var properties in propertiesInEffect)
            {
                foreach (var property in properties)
                {
                    if (!CssPropertyDependencies.OnlyAffectsPaintingOfElement(property))
                        return false;
                }
            }
        }

        if (_effects is not { Count: > 0 } effects)
            return true;

        foreach (var effect in effects)
        {
            if (effect.Animation is CssTransition || !effect.IsInEffect)
                continue;

            foreach (var property in effect.AnimatedProperties)
            {
                if (!CssPropertyDependencies.OnlyAffectsPaintingOfElement(property))
                    return false;
            }
        }

        return true;
    }

    /// <summary>Whether a declaration of the style may inherit the value of a property animated by an effect of its parent.</summary>
    private bool InheritsFromEffectsOf(ComputedStyle parent)
    {
        if (parent._rareData?.PropertiesInEffect is { } propertiesInEffect)
        {
            foreach (var properties in propertiesInEffect)
            {
                foreach (var property in properties)
                {
                    if (MayExplicitlyInherit(property))
                        return true;
                }
            }
        }

        if (parent._effects is not { Count: > 0 } effects)
            return false;

        foreach (var effect in effects)
        {
            if (effect.Animation is CssTransition || !effect.IsInEffect)
                continue;

            foreach (var property in effect.AnimatedProperties)
            {
                if (MayExplicitlyInherit(property))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether the value of a property that is not inherited may be the one of the parent: its declaration (or the one of
    /// <c>all</c>) or a keyframe is <c>inherit</c>, or contains a substitution function that may result in it, or that may roll back
    /// the cascade to another declaration, which may inherit.
    /// </summary>
    internal bool MayExplicitlyInherit(string property)
    {
        if ((TryGetCascadedValue(property, out var cascaded) || _cascaded.TryGetValue("all", out cascaded)) && (cascaded.RollBackSubstitution is not null || MayInherit(cascaded.Value)))
            return true;

        if (_effects is not { Count: > 0 } effects)
            return false;

        foreach (var effect in effects)
        {
            // (the keyframes of a transition are computed values)
            if (effect.Animation is CssTransition || !Animates(effect, property))
                continue;

            foreach (var keyframe in effect.Keyframes)
            {
                foreach (var (_, value) in keyframe.Longhands)
                {
                    if (MayInherit(value))
                        return true;
                }
            }
        }

        return false;

        static bool MayInherit(CssLonghandValue value) => ContainsInherit(value.Value) || ContainsInherit(value.ShorthandValue);

        static bool ContainsInherit(string? text) => text is not null && (text.Contains("inherit", StringComparison.OrdinalIgnoreCase) || text.Contains("--", StringComparison.Ordinal) || text.Contains("attr(", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Whether an effect other than a CSS transition is in effect (the transitions are not part of the after-change style).</summary>
    private bool HasEffectsInEffect()
    {
        if (_effects is not { Count: > 0 } effects)
            return false;

        foreach (var effect in effects)
        {
            if (effect.Animation is not CssTransition && effect.IsInEffect)
                return true;
        }

        return false;
    }

    private static bool HaveSameCascadedValues(Dictionary<string, CascadedValue> a, Dictionary<string, CascadedValue> b)
    {
        if (ReferenceEquals(a, b))
            return true;

        if (a.Count != b.Count)
            return false;

        foreach (var (name, value) in a)
        {
            if (!b.TryGetValue(name, out var other) || !value.Value.Equals(other.Value) || !Equals(value.Source, other.Source) || value.IsImportant != other.IsImportant)
                return false;
        }

        return true;
    }

    /// <summary>Returns the effect of the CSS transition in effect that animates a property (the last one in the composite order), or null.</summary>
    private KeyframeEffect? GetTransitionEffect(string property)
    {
        // The transitions of the screen do not run in the printed pages, which have the after-change style
        if (_effects is not { Count: > 0 } effects || Engine.PrintViewportSize is not null)
            return null;

        KeyframeEffect? result = null;
        foreach (var effect in effects)
        {
            if (effect.Animation is not CssTransition transition || !Animates(effect, property) || effect.GetIterationProgress() is null)
                continue;

            if (result is null || transition.CompareCompositeOrder(result.Animation!) > 0)
            {
                result = effect;
            }
        }

        return result;
    }

    /// <summary>The properties of the keyframes of the effects (see <see cref="MayBeAnimated"/>), or null when they are not collected yet.</summary>
    private HashSet<string>? _keyframeProperties;

    /// <summary>The version of the animations of the document and the number of effects when <see cref="_keyframeProperties"/> was collected.</summary>
    private (int Version, int Count) _keyframePropertiesVersion;

    /// <summary>Whether a keyframe of the effects has a flow-relative longhand, whose physical property depends on the writing mode.</summary>
    private bool _keyframesHaveFlowRelativeLonghands;

    /// <summary>
    /// Returns whether a keyframe of the effects of the style may have a value of a property (a physical longhand or a custom
    /// property): the properties of all the keyframes are collected once, so the properties that no effect animates are not
    /// looked up in each effect.
    /// </summary>
    private bool MayBeAnimated(string property)
    {
        if (_propertiesWithoutAnimation is { } ignored && ignored.Contains(property))
            return false;

        var effects = _effects!;
        if (effects is [var single])
            return single.HasFlowRelativeLonghands || single.AnimatedProperties.Contains(property);

        var version = (Engine.Document.AnimationsOrNull?.Version ?? 0, effects.Count);
        if (_keyframeProperties is null || version != _keyframePropertiesVersion)
        {
            var properties = new HashSet<string>(StringComparer.Ordinal);
            var flowRelative = false;
            foreach (var effect in effects)
            {
                foreach (var name in effect.AnimatedProperties)
                {
                    properties.Add(name);
                }

                flowRelative |= effect.HasFlowRelativeLonghands;
            }

            _keyframeProperties = properties;
            _keyframesHaveFlowRelativeLonghands = flowRelative;
            _keyframePropertiesVersion = version;
        }

        return _keyframesHaveFlowRelativeLonghands || _keyframeProperties.Contains(property);
    }

    private bool Animates(KeyframeEffect effect, string property)
    {
        if (!effect.HasFlowRelativeLonghands)
            return effect.AnimatedProperties.Contains(property);

        foreach (var keyframe in effect.Keyframes)
        {
            if (GetKeyframeValue(keyframe, property) is not null)
                return true;
        }

        return false;
    }

    /// <summary>
    /// Returns the value of a property in a keyframe: its value, or the value of the logical property that maps to it. When
    /// both are set, the later declaration wins in a keyframe of an @keyframes rule (https://drafts.csswg.org/css-logical-1/#box);
    /// otherwise the value of an implicit keyframe (the underlying value) loses, then a longhand wins over a shorthand, and a
    /// physical property over a logical property (https://drafts.csswg.org/web-animations-1/#calculating-computed-keyframes).
    /// </summary>
    private CssLonghandValue? GetKeyframeValue(ProcessedKeyframe keyframe, string property)
    {
        var hasPhysical = keyframe.Longhands.TryGetValue(property, out var physical);
        if (!keyframe.HasFlowRelativeLonghands || CssPropertyRegistry.IsCustomProperty(property))
            return hasPhysical ? physical : null;

        string? logicalName = null;
        CssLonghandValue logical = default;
        foreach (var (name, longhand) in keyframe.Longhands)
        {
            if (LogicalProperties.IsFlowRelative(name) && LogicalProperties.GetPhysicalProperty(name, this) == property)
            {
                logicalName = name;
                logical = longhand;
                break;
            }
        }

        if (logicalName is null)
            return hasPhysical ? physical : null;

        if (!hasPhysical)
            return logical;

        // The values of the implicit keyframes are not declared (their position is -1)
        if (keyframe.DeclarationOrder is { } order)
            return order.GetValueOrDefault(logicalName, -1) > order.GetValueOrDefault(property, -1) ? logical : physical;

        var physicalIsImplicit = physical.Value == Animations.CssKeyframesResolver.NeutralValue;
        var logicalIsImplicit = logical.Value == Animations.CssKeyframesResolver.NeutralValue;
        if (physicalIsImplicit != logicalIsImplicit)
            return physicalIsImplicit ? logical : physical;

        // As in the browsers (WPT css/css-logical/animation-001.html), the number of longhands of the shorthands does not
        // matter between a logical and a physical property: a physical shorthand wins over a logical shorthand
        var fromShorthands = keyframe.LonghandsFromShorthands;
        return fromShorthands is not null && !fromShorthands.Contains(logicalName) && fromShorthands.Contains(property) ? logical : physical;
    }

    /// <summary>
    /// Computes the value of a property in a keyframe: revert-layer is the underlying value (the animation origin has no layer),
    /// revert-rule too (https://drafts.csswg.org/css-cascade-5/#revert-rule-keyword: the keyframe has no previous declaration in
    /// the animation origin, so the cascade rolls back to the value of the property without the animation), and revert rolls back the cascade to the user origin, as in the author origin (https://drafts.csswg.org/css-cascade-5/#default).
    /// </summary>
    private string? ComputeKeyframeValue(CssPropertyDefinition property, ProcessedKeyframe keyframe, CssLonghandValue value, string? underlying)
    {
        if (IsRevertKeyword(value.Value))
        {
            if (InfraAscii.ToAsciiLowercase(value.Value.Trim()) != "revert")
                return underlying;

            return Engine.GetUserOriginCascadedValue(this, property.Name) is { } reverted
                ? ComputeCascadedValue(property, reverted, property.Inherited, rollbacks: 0)
                : Default(property, inherit: property.Inherited);
        }

        // A longhand of a pending-substitution shorthand keeps its name (it is looked up in the substituted shorthand). The
        // infinite calculations are clamped after the interpolation (see IsInfinite).
        var declared = value.ShorthandName is null ? value with { Name = property.Name } : value;
        var keepsInfiniteCalculations = CssValueComputer.KeepsInfiniteCalculations;
        CssValueComputer.KeepsInfiniteCalculations = true;
        var fontSizeOrigin = _fontSizeOrigin;
        try
        {
            var result = ComputeCascadedValue(property, new CascadedValue(declared, 0, keyframe.Source), property.Inherited, rollbacks: 0);

            // A font size keyword of a keyframe is mapped with the default font size of the generic family, as a declared one
            return property.Name == "font-size" ? AdjustFontSizeToGenericFamily(result) : result;
        }
        finally
        {
            CssValueComputer.KeepsInfiniteCalculations = keepsInfiniteCalculations;
            _fontSizeOrigin = fontSizeOrigin;
        }
    }

    /// <summary>
    /// Computes the values of the properties of a keyframe of a CSS animation, as they are exposed to the scripts: the computed
    /// values without the animations of the element, with the custom properties of the keyframe. The custom properties are not part
    /// of the result.
    /// </summary>
    internal Dictionary<string, string> ComputeKeyframe(ProcessedKeyframe keyframe)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        ComputedStyle? context = null;
        foreach (var name in keyframe.Longhands.Keys)
        {
            if (CssPropertyRegistry.IsCustomProperty(name))
                continue;

            var property = LogicalProperties.IsFlowRelative(name) ? LogicalProperties.GetPhysicalProperty(name, this) ?? name : name;
            if (result.ContainsKey(property) || CssPropertyRegistry.Get(property) is not { IsShorthand: false } definition || GetKeyframeValue(keyframe, property) is not { } declared)
                continue;

            // The percentages of the filter functions are kept, as in the browsers, when the value does not depend on the element
            if (property is "filter" or "backdrop-filter" && declared.ShorthandName is null && !IsRevertKeyword(declared.Value) && IsContextFreeFilter(Syntax.CssParser.ParseListOfComponentValues(declared.Value)))
            {
                result[property] = declared.Value;
                continue;
            }

            context ??= CreateKeyframeContext(keyframe);
            var underlying = context.GetComputedValue(property);
            var value = context.ComputeKeyframeValue(definition, keyframe, declared, underlying) ?? underlying;
            value = context.ResolveColorKeywords(property, value);

            // The vertical translation is omitted when it is zero, as in the browsers
            result[property] = property == "transform" ? OmitZeroVerticalTranslations(value) : value;
        }

        return result;
    }

    private static string OmitZeroVerticalTranslations(string value)
    {
        const string Function = "translate(";
        const string Zero = ", 0px";
        for (var index = value.IndexOf(Function, StringComparison.Ordinal); index >= 0; index = value.IndexOf(Function, index + Function.Length, StringComparison.Ordinal))
        {
            var end = value.IndexOf(')', index, StringComparison.Ordinal);
            if (end >= 0 && value.AsSpan(index + Function.Length, end - index - Function.Length).EndsWith(Zero, StringComparison.Ordinal))
            {
                value = value.Remove(end - Zero.Length, Zero.Length);
            }
        }

        return value;
    }

    private static bool IsContextFreeFilter(List<Syntax.CssComponentValue> values) => values.TrueForAll(value => value switch
    {
        Syntax.CssFunction function => !CssCalc.IsMathFunction(function.Name) && !ValueMatcher.ContainsSubstitutionFunction([function]) && IsContextFreeFilter(function.Value),
        Syntax.CssPreservedToken { Type: Syntax.CssTokenType.Dimension } dimension => dimension.Value.Equals("px", StringComparison.OrdinalIgnoreCase) || dimension.Value.Equals("deg", StringComparison.OrdinalIgnoreCase),
        Syntax.CssPreservedToken { Type: Syntax.CssTokenType.Ident } ident => ident.IsIdent("none"),
        Syntax.CssPreservedToken { Type: Syntax.CssTokenType.Url } => false,
        _ => true,
    });

    /// <summary>The style of the element without its animations, with the custom properties that a keyframe declares.</summary>
    private ComputedStyle CreateKeyframeContext(ProcessedKeyframe keyframe)
    {
        Dictionary<string, CascadedValue>? cascaded = null;
        foreach (var (name, longhand) in keyframe.Longhands)
        {
            if (!CssPropertyRegistry.IsCustomProperty(name) || longhand.Value == Animations.CssKeyframesResolver.NeutralValue)
                continue;

            cascaded ??= new Dictionary<string, CascadedValue>(_cascaded, StringComparer.Ordinal);
            cascaded[name] = new CascadedValue(longhand, 0, keyframe.Source);
        }

        if (cascaded is null)
            return GetBaseStyle();

        return new ComputedStyle(Engine, Element, PseudoElement, Parent, cascaded, animated: false) { HighlightParent = HighlightParent, IncludeTransitions = false };
    }

    private static bool IsRevertKeyword(string value) => InfraAscii.ToAsciiLowercase(value.Trim()) is "revert" or "revert-layer" or "revert-rule";

    /// <summary>
    /// Computes the effect value of a keyframe effect for a property (https://drafts.csswg.org/web-animations-1/#the-effect-value-of-a-keyframe-animation-effect):
    /// the property-specific keyframes, with neutral keyframes at the offsets 0 and 1 when they are missing, are interpolated at the
    /// iteration progress, after the composite operations with the underlying value.
    /// </summary>
    private string? ComputeEffectValue(KeyframeEffect effect, string property, string? underlying, CssInterpolationContext context, Func<ProcessedKeyframe, CssLonghandValue, string?> computeValue) =>
        ComputeEffectValue(effect, property, underlying, context, out _, computeValue);

    /// <param name="usesUnderlying">Whether the effect value depends on the underlying value: a keyframe is neutral, or is not composited with <c>replace</c>.</param>
    private string? ComputeEffectValue(KeyframeEffect effect, string property, string? underlying, CssInterpolationContext context, out bool usesUnderlying, Func<ProcessedKeyframe, CssLonghandValue, string?> computeValue)
    {
        usesUnderlying = true;
        if (effect.GetIterationProgress() is not { } progress || FindInterval(effect, property, progress) is not { } interval)
            return underlying;

        usesUnderlying = interval.UsesUnderlying;
        return ComputeIntervalValue(effect, property, progress, interval, underlying, context, computeValue);
    }

    /// <summary>A property-specific keyframe: the value of a property in a keyframe, or a neutral keyframe (whose value is the underlying value) when <see cref="Keyframe"/> is null.</summary>
    private readonly record struct PropertyKeyframe(double Offset, ProcessedKeyframe? Keyframe, CssLonghandValue Declared);

    /// <summary>The property-specific keyframes that the effect value is interpolated from.</summary>
    /// <param name="Start">The first interval endpoint.</param>
    /// <param name="End">The second interval endpoint, or null when the effect value is the one of <paramref name="Start"/>.</param>
    /// <param name="Last">The last property-specific keyframe, whose value is the final value of the iterations.</param>
    /// <param name="UsesUnderlying">Whether a property-specific keyframe uses the underlying value.</param>
    private readonly record struct KeyframeInterval(PropertyKeyframe Start, PropertyKeyframe? End, PropertyKeyframe Last, bool UsesUnderlying);

    /// <summary>
    /// Finds the interval endpoints of a property at an iteration progress, or null when no keyframe has a value of the property.
    /// Only the values of the endpoints are computed (see <see cref="ComputeIntervalValue"/>): the effects may have many keyframes.
    /// </summary>
    private KeyframeInterval? FindInterval(KeyframeEffect effect, string property, double progress)
    {
        // The keyframes with a timeline offset are positioned by their computed offset, possibly outside [0, 1], and ignored when it
        // is not resolved (https://drafts.csswg.org/scroll-animations-1/#named-range-keyframes)
        IEnumerable<ProcessedKeyframe>? sorted = null;
        if (effect.HasTimelineOffsets)
        {
            effect.ResolveTimelineOffsets();
            sorted = effect.Keyframes.Where(static keyframe => !double.IsNaN(keyframe.ComputedOffset)).OrderBy(static keyframe => keyframe.ComputedOffset);
        }

        PropertyKeyframe? first = null;
        PropertyKeyframe last = default;
        var hasStart = false;
        var hasEnd = false;
        var zeroCount = 0;
        var oneCount = 0;
        var usesUnderlying = false;

        // The candidates of the first endpoint, with the keyframe that follows each of them: the last keyframe at or before the
        // progress (and before 1), the last keyframe at 0 and the first keyframe
        IntervalCandidate atProgress = default;
        IntervalCandidate atZero = default;
        IntervalCandidate atFirst = default;
        foreach (var keyframe in sorted ?? effect.Keyframes)
        {
            var offset = keyframe.ComputedOffset;
            if (double.IsNaN(offset) || GetKeyframeValue(keyframe, property) is not { } declared)
                continue;

            var current = new PropertyKeyframe(offset, keyframe, declared);
            atProgress.Next ??= current;
            atZero.Next ??= current;
            atFirst.Next ??= current;
            if (first is null)
            {
                first = current;
                atFirst = new IntervalCandidate { Keyframe = current };
            }

            if (offset <= progress && offset < 1)
            {
                atProgress = new IntervalCandidate { Keyframe = current };
            }

            if (offset == 0)
            {
                atZero = new IntervalCandidate { Keyframe = current };
                zeroCount++;
            }

            oneCount += offset == 1 ? 1 : 0;
            hasStart |= offset <= 0;
            hasEnd |= offset >= 1;
            usesUnderlying |= GetComposite(effect, keyframe.Composite) != CompositeOperation.Replace;
            last = current;
        }

        if (first is not { } firstKeyframe)
            return null;

        // The neutral keyframes are only added when no keyframe is at or before 0 (at or after 1)
        usesUnderlying |= !hasStart || !hasEnd;
        var neutralEnd = new PropertyKeyframe(1, null, default);
        if (!hasEnd)
        {
            last = neutralEnd;
        }

        if (progress < 0 && zeroCount > 1)
            return new KeyframeInterval(firstKeyframe, null, last, usesUnderlying);

        if (progress >= 1 && oneCount > 1)
            return new KeyframeInterval(last, null, last, usesUnderlying);

        IntervalCandidate start;
        if (atProgress.Keyframe is not null)
        {
            start = atProgress;
        }
        else if (!hasStart)
        {
            start = new IntervalCandidate { Keyframe = new PropertyKeyframe(0, null, default), Next = firstKeyframe };
        }
        else
        {
            start = atZero.Keyframe is not null ? atZero : atFirst;
        }

        return new KeyframeInterval(start.Keyframe!.Value, start.Next ?? (hasEnd ? null : neutralEnd), last, usesUnderlying);
    }

    /// <summary>A candidate of the first interval endpoint, and the property-specific keyframe that follows it (see <see cref="FindInterval"/>).</summary>
    private struct IntervalCandidate
    {
        public PropertyKeyframe? Keyframe;
        public PropertyKeyframe? Next;
    }

    /// <summary>Computes the effect value from the interval endpoints: their values are composited with the underlying value and interpolated.</summary>
    private string? ComputeIntervalValue(KeyframeEffect effect, string property, double progress, KeyframeInterval interval, string? underlying, CssInterpolationContext context, Func<ProcessedKeyframe, CssLonghandValue, string?> computeValue)
    {
        var composited = false;
        var startValue = ComputeEndpoint(interval.Start, ref composited);
        if (interval.End is not { } end)
            return (composited || IsInfinite(startValue)) && startValue is not null ? Canonicalize(property, startValue) : startValue;

        var endValue = ComputeEndpoint(end, ref composited);
        var intervalDistance = (progress - interval.Start.Offset) / (end.Offset - interval.Start.Offset);
        var easing = interval.Start.Keyframe?.EasingFunction ?? CssEasing.Linear;
        var transformedDistance = easing.Evaluate(intervalDistance, effect.GetBeforeFlag());
        return Interpolate(property, startValue, endValue, transformedDistance, context, composited);

        // The value of a keyframe after the iteration composite operation and its composite operation
        string? ComputeEndpoint(PropertyKeyframe endpoint, ref bool composited)
        {
            if (endpoint.Keyframe is not { } keyframe)
                return underlying;

            var value = computeValue(keyframe, endpoint.Declared);
            if (value is null)
                return null;

            var currentIteration = effect.GetComputedIteration();
            if (effect.IterationCompositeValue == IterationCompositeOperation.Accumulate && currentIteration > 0)
            {
                var last = interval.Last;
                var finalValue = ReferenceEquals(last.Keyframe, keyframe) ? value : last.Keyframe is null ? underlying : computeValue(last.Keyframe, last.Declared);
                if (finalValue is not null)
                {
                    // The accumulated value is not clamped to the range of the property until it is interpolated (e.g. an opacity of 1.2)
                    value = CssInterpolation.AccumulateIterations(context, property, finalValue, currentIteration, value);
                    composited = true;
                }
            }

            var composite = GetComposite(effect, keyframe.Composite);
            if (composite == CompositeOperation.Replace || underlying is null)
                return value;

            // The values out of the range of the property (e.g. the channels of the colors) are kept until they are interpolated
            composited = true;
            return composite == CompositeOperation.Add
                ? CssInterpolation.Add(context, property, underlying, value)
                : CssInterpolation.Accumulate(context, property, underlying, value);
        }
    }

    /// <summary>The composite operation of a keyframe: its own one, or the one of the effect.</summary>
    private static CompositeOperation GetComposite(KeyframeEffect effect, CompositeOperationOrAuto composite) => composite switch
    {
        CompositeOperationOrAuto.Replace => CompositeOperation.Replace,
        CompositeOperationOrAuto.Add => CompositeOperation.Add,
        CompositeOperationOrAuto.Accumulate => CompositeOperation.Accumulate,
        _ => effect.Composite,
    };

    private string? Interpolate(string property, string? from, string? to, double progress, CssInterpolationContext context, bool composited)
    {
        if (from is null || to is null)
        {
            var value = progress < 0.5 ? from : to;
            return composited && value is not null ? Canonicalize(property, value) : value;
        }

        var result = CssInterpolation.Prepare(context, property, from, to).Interpolate(progress);
        return !composited && !IsInfinite(result) && (ReferenceEquals(result, from) || ReferenceEquals(result, to)) ? result : Canonicalize(property, result);
    }

    /// <summary>Whether a keyframe value contains an infinite calculation (see <see cref="CssValueComputer.KeepsInfiniteCalculations"/>): it is clamped when it is the animated value.</summary>
    private static bool IsInfinite(string? value) => value is not null && value.Contains("infinity", StringComparison.OrdinalIgnoreCase);

    /// <summary>Computes a combined value again: e.g. a calc() is simplified (the values are already computed, so this is idempotent).</summary>
    private string Canonicalize(string property, string value)
    {
        if (CssPropertyRegistry.IsCustomProperty(property))
            return RegisteredProperties.GetValueOrDefault(property) is { Syntax.IsUniversal: false } registration ? registration.Syntax.Compute(this, value, baseUrl: null) ?? value : value;

        return CssPropertyRegistry.Get(property) is { } definition ? CssValueComputer.Compute(this, definition, value, baseUrl: null) : value;
    }
}
