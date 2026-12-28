using Meziantou.Framework.WebPlatform.Css.Selectors;
using Meziantou.Framework.WebPlatform.Css.Values;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Css.Cascade;

/// <summary>
/// The elements whose styles may change when a feature of an element (a class, an id, an attribute, a pseudo-class) or the
/// children of an element change, relative to that element (the invalidation sets of the browsers, see
/// <see cref="StyleInvalidationFeatures"/>).
/// </summary>
[Flags]
internal enum InvalidationScope : ushort
{
    None = 0,

    /// <summary>The element.</summary>
    Self = 1 << 0,

    /// <summary>The element and its descendants (also in the shadow trees).</summary>
    Subtree = 1 << 1,

    /// <summary>The following siblings of the element.</summary>
    Siblings = 1 << 2,

    /// <summary>The following siblings of the element and their descendants.</summary>
    SiblingSubtrees = 1 << 3,

    /// <summary>The siblings of the element (preceding and following).</summary>
    AllSiblings = 1 << 4,

    /// <summary>The siblings of the element (preceding and following) and their descendants.</summary>
    AllSiblingSubtrees = 1 << 5,

    /// <summary>The element and its ancestors (the anchors of the relative selectors of <c>:has()</c>).</summary>
    Ancestors = 1 << 6,

    /// <summary>The siblings of the element and of its ancestors (the anchors of the relative selectors of <c>:has()</c> that start with a sibling combinator).</summary>
    AncestorSiblings = 1 << 7,

    /// <summary>All the elements of the document.</summary>
    Global = 1 << 8,
}

/// <summary>
/// The features of the selectors of a rule set that the styles depend on, with the elements whose styles may change when they
/// change (https://chromium.googlesource.com/chromium/src/+/main/third_party/blink/renderer/core/css/invalidation/README.md):
/// the classes, the ids, the attribute names and the pseudo-classes of the compound selectors, and the structural
/// dependencies (the positions of the elements among their siblings, the sibling combinators, <c>:empty</c> and
/// <c>:has()</c>). A feature in the subject compound selector only affects the element; a feature in a compound selector
/// followed by a descendant or child combinator affects its subtree, followed by a sibling combinator its following
/// siblings, and in the argument of <c>:has()</c> the anchors (the ancestors, and their siblings for the sibling relative
/// selectors). The scopes are supersets: the styles of the elements in a scope are checked, and computed again only when
/// their cascaded values changed.
/// </summary>
internal sealed class StyleInvalidationFeatures
{
    private readonly Dictionary<string, InvalidationScope> _classes = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InvalidationScope> _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, InvalidationScope> _attributes = new(StringComparer.OrdinalIgnoreCase);
    private readonly InvalidationScope[] _pseudoClasses = new InvalidationScope[(int)PseudoClass.TargetAfter + 1];
    private List<(string Prefix, InvalidationScope Scope)>? _classPrefixes;

    // The selector lists of the parent rules whose features were collected, by scope: the nesting selectors of the nested rules
    // reference them, and collecting them again would add no feature (and take time exponential in the nesting depth)
    private HashSet<(SelectorList List, InvalidationScope Scope)>? _nestingParents;

    /// <summary>
    /// The scopes of a change of the siblings of an element, relative to each sibling: the pseudo-classes that match the position
    /// of an element (<c>:first-child</c>, <c>:nth-child()</c>...) and the sibling combinators.
    /// </summary>
    private readonly FeatureScopes _siblings = new();

    /// <summary>The scope of a change of the children of an element for <c>:empty</c>, relative to the element.</summary>
    public InvalidationScope Empty { get; private set; }

    /// <summary>The scope of a change of the children of an element for <c>:has()</c>, relative to the element.</summary>
    public InvalidationScope Has { get; private set; }

    /// <summary>
    /// The scopes of the insertion or of the removal of an element for the arguments of <c>:has()</c>. They have no required feature
    /// when the arguments do not require one of the elements they match (e.g. <c>:has(:not(.a))</c>).
    /// </summary>
    private readonly FeatureScopes _hasArguments = new();

    /// <summary>Whether <see cref="GetHasScope"/> depends on the elements.</summary>
    public bool HasScopeDependsOnElements => _hasArguments.DependsOnElements;

    internal enum FeatureKind : byte
    {
        Id,
        Class,
        Attribute,
        Type,
    }

    private sealed class FeatureComparer : IEqualityComparer<(FeatureKind Kind, string Name)>
    {
        public static FeatureComparer Instance { get; } = new();

        public bool Equals((FeatureKind Kind, string Name) x, (FeatureKind Kind, string Name) y) => x.Kind == y.Kind && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((FeatureKind Kind, string Name) obj) => HashCode.Combine(obj.Kind, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name));
    }

    /// <summary>
    /// The scopes of the changes that only matter for the elements that have a feature (an id, a class, an attribute or a type): the
    /// compound selectors whose match may change require it. A change of the feature itself has its own scope.
    /// </summary>
    internal sealed class FeatureScopes
    {
        /// <summary>The scope for any element: the compound selectors that require no feature.</summary>
        private InvalidationScope _any;

        private Dictionary<(FeatureKind Kind, string Name), InvalidationScope>? _features;

        /// <summary>The scopes for the children of the elements that have a feature: the compound selectors that also require one of their parent (e.g. <c>ul &gt; :first-child</c>).</summary>
        private Dictionary<(FeatureKind Kind, string Name), FeatureScopes>? _childrenOfFeatures;
        private bool _hasIds;
        private bool _hasClasses;
        private bool _hasAttributes;

        public bool DependsOnElements => _features is not null;

        /// <param name="required">The feature required of the element, or null.</param>
        /// <param name="scope">The scope.</param>
        /// <param name="requiredOfParent">The feature required of the parent of the element, or null.</param>
        public void Add((FeatureKind Kind, string Name)? required, InvalidationScope scope, (FeatureKind Kind, string Name)? requiredOfParent = null)
        {
            if (requiredOfParent is { } parentFeature)
            {
                _childrenOfFeatures ??= new(FeatureComparer.Instance);
                if (!_childrenOfFeatures.TryGetValue(parentFeature, out var children))
                {
                    children = new FeatureScopes();
                    _childrenOfFeatures.Add(parentFeature, children);
                }

                children.Add(required, scope);
                return;
            }

            if (required is not { } feature)
            {
                _any |= scope;
                return;
            }

            _features ??= new(FeatureComparer.Instance);
            _features[feature] = _features.GetValueOrDefault(feature) | scope;
            _hasIds |= feature.Kind == FeatureKind.Id;
            _hasClasses |= feature.Kind == FeatureKind.Class;
            _hasAttributes |= feature.Kind == FeatureKind.Attribute;
        }

        public InvalidationScope GetScope(Element element)
        {
            var scope = _any;
            if (_features is null)
                return scope;

            scope |= GetFeatureScope(FeatureKind.Type, element.LocalName);
            if (_hasIds && element.Id is { Length: > 0 } id)
            {
                scope |= GetFeatureScope(FeatureKind.Id, id);
            }

            if (_hasClasses)
            {
                foreach (var className in element.GetClassNames())
                {
                    scope |= GetFeatureScope(FeatureKind.Class, className);
                }
            }

            if (_hasAttributes)
            {
                for (var i = 0; i < element.AttributeCount; i++)
                {
                    scope |= GetFeatureScope(FeatureKind.Attribute, element.GetAttributeLocalName(i));
                }
            }

            return scope;
        }

        private InvalidationScope GetFeatureScope(FeatureKind kind, string name) => _features!.GetValueOrDefault((kind, name));

        /// <summary>Adds the scopes that may apply to the children of a node: they only depend on the features of each child.</summary>
        /// <param name="parent">The parent, or null when it is not an element.</param>
        /// <param name="scopes">The list the scopes are added to.</param>
        public void AddScopesOfChildren(Element? parent, List<FeatureScopes> scopes)
        {
            if (_any != InvalidationScope.None || _features is not null)
            {
                scopes.Add(this);
            }

            if (_childrenOfFeatures is null || parent is null)
                return;

            Add(FeatureKind.Type, parent.LocalName);
            if (parent.Id is { Length: > 0 } id)
            {
                Add(FeatureKind.Id, id);
            }

            foreach (var className in parent.GetClassNames())
            {
                Add(FeatureKind.Class, className);
            }

            for (var i = 0; i < parent.AttributeCount; i++)
            {
                Add(FeatureKind.Attribute, parent.GetAttributeLocalName(i));
            }

            void Add(FeatureKind kind, string name)
            {
                if (_childrenOfFeatures.TryGetValue((kind, name), out var children))
                {
                    scopes.Add(children);
                }
            }
        }
    }

    /// <summary>
    /// Adds the scopes of a change of the children of a node (the insertion or the removal of one of them), relative to each child:
    /// a compound selector that matches the position of the elements, or on the right of a sibling combinator, only matches the
    /// elements that have the feature it requires, and the children of the elements that have the feature that the selector
    /// requires of their parent. No child is affected when no scope is added.
    /// </summary>
    /// <param name="parent">The parent, or null when it is not an element.</param>
    /// <param name="scopes">The list the scopes are added to.</param>
    public void AddSiblingsScopes(Element? parent, List<FeatureScopes> scopes) => _siblings.AddScopesOfChildren(parent, scopes);

    /// <summary>
    /// Returns the scope of the insertion or of the removal of an element and its descendants for <c>:has()</c>, relative to its
    /// parent: the elements that a relative selector matches are descendants of its anchor, so the match of an anchor only changes
    /// when an inserted or removed element has the feature that the subject of the relative selector requires.
    /// </summary>
    public InvalidationScope GetHasScope(Element root)
    {
        var scope = InvalidationScope.None;
        if (!_hasArguments.DependsOnElements)
            return _hasArguments.GetScope(root);

        for (Node? node = root; node is not null && scope != Has; node = node.GetNextInTreeOrder(root))
        {
            if (node is Element element)
            {
                scope |= _hasArguments.GetScope(element);
            }
        }

        return scope;
    }

    /// <summary>
    /// Adds an argument of <c>:has()</c> whose match affects the elements of a scope relative to the inserted or removed element.
    /// The element that its last compound selector matches is in the inserted or removed subtree (see <see cref="GetHasScope"/>),
    /// or its match changes because of its siblings or of the siblings of one of its ancestors: these match the compound selector
    /// on the right of a sibling combinator (see <see cref="AddSiblingsScopes"/>).
    /// </summary>
    private void AddHasArgument(ComplexSelector relative, InvalidationScope scope)
    {
        _hasArguments.Add(GetRequiredFeature(relative.Compounds[^1]), scope);

        // (the other sibling combinators are added with the selector, see AddSelector)
        if (relative.RelativeCombinator is Combinator.NextSibling or Combinator.SubsequentSibling)
        {
            _siblings.Add(GetRequiredFeature(relative.Compounds[0]), scope);
        }
    }

    /// <summary>Returns the most selective feature that the elements matched by a compound selector have, or null.</summary>
    private static (FeatureKind Kind, string Name)? GetRequiredFeature(CompoundSelector compound)
    {
        (FeatureKind Kind, string Name)? feature = null;
        foreach (var simple in compound.Selectors)
        {
            (FeatureKind Kind, string Name)? candidate = simple switch
            {
                IdSelector id => (FeatureKind.Id, id.Id),
                ClassSelector @class => (FeatureKind.Class, @class.ClassName),
                AttributeSelector attribute => (FeatureKind.Attribute, attribute.LowercaseName),
                TypeSelector { LocalName: { } localName } => (FeatureKind.Type, localName),
                _ => null,
            };

            // (the most selective feature is the first one of the enumeration)
            if (candidate is { } value && (feature is null || value.Kind < feature.Value.Kind))
            {
                feature = value;
            }
        }

        return feature;
    }

    /// <summary>Whether a selector uses <c>:target</c> or <c>:target-within</c> (the target element depends on the ids of the elements).</summary>
    public bool UsesTarget { get; private set; }

    /// <summary>Whether a selector uses <c>:target-within</c> (the ancestors of the target element match it).</summary>
    public bool UsesTargetWithin { get; private set; }

    /// <summary>Whether a declaration uses a tree-counting function (<c>sibling-index()</c>, <c>sibling-count()</c>), whose value depends on the position of the element.</summary>
    public bool UsesTreeCountingFunctions { get; private set; }

    /// <summary>
    /// Whether a rule uses <c>::slotted()</c>: the elements that it matches are children of the shadow host, or are assigned to the
    /// slots among them.
    /// </summary>
    public bool UsesSlotted { get; private set; }

    /// <summary>Whether a rule uses <c>::part()</c>: the elements that it matches are in the shadow tree of the element that the compound selector matches (or in a nested one).</summary>
    public bool UsesPart { get; private set; }

    /// <summary>Returns the scope of a change of a class of an element.</summary>
    public InvalidationScope GetClassScope(string className)
    {
        var scope = _classes.GetValueOrDefault(className);
        if (_classPrefixes is not null)
        {
            foreach (var (prefix, prefixScope) in _classPrefixes)
            {
                if (className.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    scope |= prefixScope;
                }
            }
        }

        return scope;
    }

    /// <summary>Returns the scope of a change of the id of an element.</summary>
    public InvalidationScope GetIdScope(string id) => _ids.GetValueOrDefault(id);

    /// <summary>Returns the scope of a change of an attribute of an element (by local name).</summary>
    public InvalidationScope GetAttributeScope(string localName) => _attributes.GetValueOrDefault(localName);

    /// <summary>The pseudo-classes that match the states of the form controls, and the validity of their forms and fieldsets.</summary>
    private static readonly PseudoClass[] FormControlPseudoClasses =
    [
        PseudoClass.Enabled, PseudoClass.Disabled, PseudoClass.ReadOnly, PseudoClass.ReadWrite, PseudoClass.PlaceholderShown, PseudoClass.Default, PseudoClass.Checked, PseudoClass.Indeterminate,
        PseudoClass.Valid, PseudoClass.Invalid, PseudoClass.InRange, PseudoClass.OutOfRange, PseudoClass.Required, PseudoClass.Optional, PseudoClass.UserValid, PseudoClass.UserInvalid, PseudoClass.Open,
    ];

    /// <summary>Returns the scope of a change of the states of a form control, or of the validity of a form or of a fieldset (see <see cref="FormControlPseudoClasses"/>).</summary>
    public InvalidationScope GetFormControlScope()
    {
        var scope = InvalidationScope.None;
        foreach (var pseudoClass in FormControlPseudoClasses)
        {
            scope |= GetPseudoClassScope(pseudoClass);
        }

        return scope;
    }

    /// <summary>Returns the scope of a change of the state of an element that a pseudo-class matches.</summary>
    public InvalidationScope GetPseudoClassScope(PseudoClass pseudoClass) => _pseudoClasses[(int)pseudoClass];

    /// <summary>Collects the features of the rules of a rule set.</summary>
    public static StyleInvalidationFeatures Create(CascadeRuleSet ruleSet)
    {
        var features = new StyleInvalidationFeatures();
        foreach (var rule in ruleSet.EnumerateRules())
        {
            features.AddSelector(rule.Selector, InvalidationScope.Self);
            if (rule.SlottedSelector is { } slotted)
            {
                features.UsesSlotted = true;
                features.AddSelectorList(slotted, InvalidationScope.Self);
            }

            for (var scope = rule.Scope; scope is not null; scope = scope.Parent)
            {
                // A change of the scoping roots or of the scoping limits changes the scope of the elements of their subtrees
                if (scope.Start is { } start)
                {
                    features.AddSelectorList(start, InvalidationScope.Subtree);
                }

                if (scope.End is { } end)
                {
                    features.AddSelectorList(end, InvalidationScope.Subtree);
                }
            }

            if (!features.UsesTreeCountingFunctions && (UsesTreeCountingFunction(rule.Declarations) || UsesTreeCountingFunction(rule.Containers)))
            {
                features.UsesTreeCountingFunctions = true;
            }
        }

        features.UsesPart = ruleSet.PartRules.Count > 0;
        features._nestingParents = null;
        return features;
    }

    /// <summary>Returns whether a declaration uses a tree-counting function (https://drafts.csswg.org/css-values-5/#tree-counting).</summary>
    internal static bool UsesTreeCountingFunction(List<Om.CssDeclarationEntry> declarations)
    {
        foreach (var declaration in declarations)
        {
            if (UsesTreeCountingFunction(declaration.Value))
                return true;
        }

        return false;
    }

    /// <summary>Returns whether a value uses a tree-counting function.</summary>
    internal static bool UsesTreeCountingFunction(CssLonghandValue value)
        => value.Value.Contains("sibling-", StringComparison.OrdinalIgnoreCase) || (value.ShorthandValue?.Contains("sibling-", StringComparison.OrdinalIgnoreCase) ?? false);

    /// <summary>Returns whether a condition of the @container rules of a rule uses a tree-counting function (the position of the container).</summary>
    private static bool UsesTreeCountingFunction(CascadeContainerQuery? containers)
    {
        for (var query = containers; query is not null; query = query.Parent)
        {
            foreach (var condition in query.Conditions)
            {
                if (condition.QueryText.Contains("sibling-", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private void AddSelectorList(SelectorList list, InvalidationScope scope, (FeatureKind Kind, string Name)? subjectFeature = null, (FeatureKind Kind, string Name)? subjectParentFeature = null)
    {
        // The depth of the nested selectors is multiplied by the depth of the nested rules
        if (!StackGuard.HasSufficientStack)
        {
            AddSelectorListOnNewStack(list, scope, subjectFeature, subjectParentFeature);
            return;
        }

        foreach (var selector in list.Selectors)
        {
            AddSelector(selector, scope, subjectFeature, subjectParentFeature);
        }
    }

    // (a lambda that captures the parameters of a method is allocated by each call of the method: it is in its own method)
    private void AddSelectorListOnNewStack(SelectorList list, InvalidationScope scope, (FeatureKind Kind, string Name)? subjectFeature, (FeatureKind Kind, string Name)? subjectParentFeature)
        => StackGuard.RunOnNewStack(() =>
        {
            AddSelectorList(list, scope, subjectFeature, subjectParentFeature);
            return true;
        });

    /// <summary>Adds the features of a complex selector whose subject is affected with <paramref name="subjectScope"/> by a change of its match.</summary>
    /// <param name="selector">The selector.</param>
    /// <param name="subjectScope">The scope of a change of the match of the selector.</param>
    /// <param name="subjectFeature">The feature required by the compound selector whose pseudo-class has the selector as argument (e.g. <c>.a:not(:first-child)</c>), or null.</param>
    /// <param name="subjectParentFeature">The feature that this compound selector requires of the parent of the element (e.g. <c>.a > :not(:first-child)</c>), or null.</param>
    private void AddSelector(ComplexSelector selector, InvalidationScope subjectScope, (FeatureKind Kind, string Name)? subjectFeature = null, (FeatureKind Kind, string Name)? subjectParentFeature = null)
    {
        var last = selector.Compounds.Length - 1;
        var lastAncestorCombinator = last;
        do
        {
            lastAncestorCombinator--;
        }
        while (lastAncestorCombinator >= 0 && selector.Combinators[lastAncestorCombinator] is not (Combinator.Descendant or Combinator.Child));

        // The feature required of the parent of the elements that the compound selector matches: the compound selectors separated by
        // sibling combinators match children of the same element
        (FeatureKind Kind, string Name)? siblingsParentFeature = null;
        for (var i = 0; i <= last; i++)
        {
            if (i > 0 && selector.Combinators[i - 1] is not (Combinator.NextSibling or Combinator.SubsequentSibling))
            {
                siblingsParentFeature = selector.Combinators[i - 1] == Combinator.Child ? GetRequiredFeature(selector.Compounds[i - 1]) : null;
            }

            var position = Compose(subjectScope, GetPositionScope(selector, i, lastAncestorCombinator));
            if (i < last && selector.Combinators[i] is Combinator.NextSibling or Combinator.SubsequentSibling)
            {
                // A change of the siblings of the elements matched by the compound selector on its right
                _siblings.Add(GetFeature(i + 1), Compose(subjectScope, GetPositionScope(selector, i + 1, lastAncestorCombinator)), GetParentFeature(i + 1));
            }

            var feature = GetFeature(i);
            var parentFeature = GetParentFeature(i);
            foreach (var simple in selector.Compounds[i].Selectors)
            {
                AddSimpleSelector(simple, position, feature, parentFeature);
            }
        }

        (FeatureKind Kind, string Name)? GetFeature(int index) => GetRequiredFeature(selector.Compounds[index]) ?? (index == last ? subjectFeature : null);

        (FeatureKind Kind, string Name)? GetParentFeature(int index) => siblingsParentFeature ?? (index == last ? subjectParentFeature : null);
    }

    /// <summary>
    /// Returns the elements whose match of the subject of a complex selector may change when the match of one of its compound
    /// selectors changes for an element, relative to that element.
    /// </summary>
    /// <param name="selector">The selector.</param>
    /// <param name="index">The index of the compound selector.</param>
    /// <param name="lastAncestorCombinator">The index of the last descendant or child combinator of the selector, or a negative value.</param>
    private static InvalidationScope GetPositionScope(ComplexSelector selector, int index, int lastAncestorCombinator)
    {
        var last = selector.Compounds.Length - 1;
        if (index == last)
            return InvalidationScope.Self;

        if (selector.Combinators[index] is Combinator.Descendant or Combinator.Child)
            return InvalidationScope.Subtree;

        return lastAncestorCombinator > index ? InvalidationScope.SiblingSubtrees : InvalidationScope.Siblings;
    }

    private void AddSimpleSelector(SimpleSelector simple, InvalidationScope scope, (FeatureKind Kind, string Name)? feature, (FeatureKind Kind, string Name)? parentFeature)
    {
        switch (simple)
        {
            case ClassSelector classSelector:
                Add(_classes, classSelector.ClassName, scope);
                break;

            case ClassPrefixSelector prefixSelector:
                (_classPrefixes ??= []).Add((prefixSelector.Prefix, scope));
                break;

            case IdSelector idSelector:
                Add(_ids, idSelector.Id, scope);
                break;

            case AttributeSelector attributeSelector:
                Add(_attributes, attributeSelector.LowercaseName, scope);
                break;

            case NestingSelector { Parent: { } parent }:
                if ((_nestingParents ??= []).Add((parent, scope)))
                {
                    AddSelectorList(parent, scope);
                }

                break;

            case PseudoElementSelector { Argument: { } argument }:
                AddSelectorList(argument, scope);
                break;

            case PseudoClassSelector pseudoClass:
                AddPseudoClass(pseudoClass, scope, feature, parentFeature);
                break;
        }
    }

    private void AddPseudoClass(PseudoClassSelector selector, InvalidationScope scope, (FeatureKind Kind, string Name)? feature, (FeatureKind Kind, string Name)? parentFeature)
    {
        _pseudoClasses[(int)selector.Kind] |= scope;
        switch (selector.Kind)
        {
            case PseudoClass.Has:
            {
                // The anchors of the relative selectors are the ancestors of their subjects (and the preceding siblings of the
                // subjects and of their ancestors for the sibling relative selectors): a change of the children of an
                // element changes the matches of its ancestors and of their siblings
                var anchors = Compose(scope, InvalidationScope.Ancestors | InvalidationScope.AncestorSiblings);
                Has |= anchors;
                foreach (var relative in selector.Argument!.Selectors)
                {
                    var anchorScope = relative.RelativeCombinator is null or Combinator.Descendant or Combinator.Child ? InvalidationScope.Ancestors : InvalidationScope.Ancestors | InvalidationScope.AncestorSiblings;
                    AddSelector(relative, Compose(scope, anchorScope));
                    AddHasArgument(relative, anchors);
                }

                break;
            }

            case PseudoClass.Is or PseudoClass.Where or PseudoClass.Not or PseudoClass.HostFunction or PseudoClass.HostContext:
                if (selector.Argument is { } argument)
                {
                    // (the shadow host is not the element that the compound selector matches)
                    var isSameElement = selector.Kind is PseudoClass.Is or PseudoClass.Where or PseudoClass.Not;

                    // The features of :host-context() are the ones of the ancestors of the shadow host
                    AddSelectorList(argument, selector.Kind == PseudoClass.HostContext ? Compose(scope, InvalidationScope.Self | InvalidationScope.Subtree) : scope, isSameElement ? feature : null, isSameElement ? parentFeature : null);
                }

                break;

            case PseudoClass.NthChild or PseudoClass.NthLastChild:
                _siblings.Add(feature, scope, parentFeature);
                if (selector.Argument is { } filter)
                {
                    // The elements counted by "of S": a change of their match changes the positions of their siblings
                    AddSelectorList(filter, Compose(scope, InvalidationScope.Self | InvalidationScope.AllSiblings));
                }

                break;

            case PseudoClass.FirstChild or PseudoClass.LastChild or PseudoClass.OnlyChild or PseudoClass.FirstOfType or PseudoClass.LastOfType
                or PseudoClass.OnlyOfType or PseudoClass.NthOfType or PseudoClass.NthLastOfType:
                _siblings.Add(feature, scope, parentFeature);
                break;

            case PseudoClass.Empty:
                Empty |= scope;
                break;

            case PseudoClass.Target or PseudoClass.TargetWithin:
                UsesTarget = true;
                UsesTargetWithin |= selector.Kind == PseudoClass.TargetWithin;
                break;
        }
    }

    private static void Add(Dictionary<string, InvalidationScope> map, string key, InvalidationScope scope)
    {
        map.TryGetValue(key, out var existing);
        map[key] = existing | scope;
    }

    /// <summary>
    /// Returns the elements affected by a change of an element through two relations: <paramref name="inner"/> gives the elements
    /// whose match changes relative to the changed element, <paramref name="outer"/> the elements affected by a change of the
    /// match relative to each of them (e.g. a feature of the argument of <c>:is()</c> in a compound selector followed by a
    /// descendant combinator). The result is a superset.
    /// </summary>
    internal static InvalidationScope Compose(InvalidationScope outer, InvalidationScope inner)
    {
        var result = InvalidationScope.None;
        for (var o = 1; o <= (int)InvalidationScope.Global; o <<= 1)
        {
            if (((InvalidationScope)o & outer) == InvalidationScope.None)
                continue;

            for (var i = 1; i <= (int)InvalidationScope.Global; i <<= 1)
            {
                if (((InvalidationScope)i & inner) != InvalidationScope.None)
                {
                    result |= Compose((InvalidationScope)o, (InvalidationScope)i);
                }
            }
        }

        return result;

        static InvalidationScope Compose(InvalidationScope outer, InvalidationScope inner)
        {
            const InvalidationScope Side = InvalidationScope.Siblings | InvalidationScope.SiblingSubtrees | InvalidationScope.AllSiblings | InvalidationScope.AllSiblingSubtrees;
            const InvalidationScope Up = InvalidationScope.Ancestors | InvalidationScope.AncestorSiblings;
            const InvalidationScope WithSubtrees = InvalidationScope.Subtree | InvalidationScope.SiblingSubtrees | InvalidationScope.AllSiblingSubtrees;
            if (outer == InvalidationScope.Global || inner == InvalidationScope.Global)
                return InvalidationScope.Global;

            if (inner == InvalidationScope.Self)
                return outer;

            if (outer == InvalidationScope.Self)
                return inner;

            // The elements of the subtree: the outer relation of an element of the subtree stays in the subtree, or is the
            // outer relation of the element itself (its siblings, its ancestors)
            if (inner == InvalidationScope.Subtree)
                return InvalidationScope.Subtree | outer;

            if ((inner & Side) != InvalidationScope.None)
            {
                var all = (inner & (InvalidationScope.AllSiblings | InvalidationScope.AllSiblingSubtrees)) != InvalidationScope.None;
                var subtrees = (inner & (InvalidationScope.SiblingSubtrees | InvalidationScope.AllSiblingSubtrees)) != InvalidationScope.None;
                if (outer == InvalidationScope.Subtree)
                    return all ? InvalidationScope.AllSiblingSubtrees : InvalidationScope.SiblingSubtrees;

                if ((outer & Side) != InvalidationScope.None)
                    return subtrees || (outer & WithSubtrees) != InvalidationScope.None ? InvalidationScope.AllSiblingSubtrees : InvalidationScope.AllSiblings;

                // The ancestors of the siblings are the ancestors of the element
                return (subtrees ? InvalidationScope.AllSiblingSubtrees : InvalidationScope.AllSiblings) | Up;
            }

            // The ancestors of the element (and their siblings)
            if ((outer & WithSubtrees) != InvalidationScope.None)
                return InvalidationScope.Global;

            return Up;
        }
    }
}
