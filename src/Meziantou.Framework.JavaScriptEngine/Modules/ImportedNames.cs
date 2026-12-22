namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>A set of names of exports, in order. A set is not changed once another object has it.</summary>
internal sealed class NameSet : OrderedSet<string>
{
    public NameSet()
    {
    }

    public NameSet(IEnumerable<string> names)
    {
        foreach (var name in names)
        {
            Add(name);
        }
    }

    /// <summary>Gets the shared empty set. It must not be changed.</summary>
    public static NameSet Empty { get; } = new();
}

/// <summary>
/// An ImportedNames Record (https://tc39.es/proposal-deferred-reexports/#importednames-record): the names imported from a
/// module through a module request, used to load, link and evaluate only the <c>export defer</c> declarations that are
/// needed. A null set is ~all~ (every name).
/// </summary>
internal sealed class ImportedNames(NameSet? direct, NameSet? @namespace)
{
    // Whether the sets were created by this object (Add): they can be changed
    private bool _ownsDirect;
    private bool _ownsNamespace;

    /// <summary>[[Direct]]: the names imported as bindings (<c>import { a } from</c>), or null for all of them.</summary>
    public NameSet? Direct { get; private set; } = direct;

    /// <summary>[[Namespace]]: the names imported through a namespace object (<c>import * as ns from</c>), or null for all of them.</summary>
    public NameSet? Namespace { get; private set; } = @namespace;

    public static ImportedNames Empty() => new(NameSet.Empty, NameSet.Empty);

    /// <summary>AllImportedNames(moduleRequest)</summary>
    public NameSet? All => Merge(Direct, Namespace);

    /// <summary>Adds names to this record: MergeImportedNames, without a copy of the names it already has.</summary>
    public void Add(NameSet? direct, NameSet? @namespace)
    {
        Direct = Add(Direct, direct, ref _ownsDirect);
        Namespace = Add(Namespace, @namespace, ref _ownsNamespace);
    }

    private static NameSet? Add(NameSet? target, NameSet? names, ref bool isOwned)
    {
        if (target is null || names is null)
            return null;

        if (names.Count == 0 || ReferenceEquals(target, names))
            return target;

        // The names of another record are shared until this one has more of them
        if (target.Count == 0 && !isOwned)
            return names;

        if (!isOwned)
        {
            target = new NameSet(target);
            isOwned = true;
        }

        foreach (var name in names)
        {
            target.Add(name);
        }

        return target;
    }

    /// <summary>MergeImportedNames(a, b)</summary>
    public static NameSet? Merge(NameSet? a, NameSet? b)
    {
        var isOwned = false;
        return Add(a, b, ref isOwned);
    }

    /// <summary>ExcludeImportedNames(a, b): the names of <paramref name="a"/> that are not in <paramref name="b"/>.</summary>
    public static NameSet? Exclude(NameSet? a, NameSet? b)
    {
        if (b is null)
            return NameSet.Empty;

        if (a is null || a.Count == 0 || b.Count == 0)
            return a;

        return new NameSet(a.Where(name => !b.Contains(name)));
    }

    /// <summary>Gets whether the names contain <paramref name="name"/> (always true for all the names).</summary>
    public static bool Contains(NameSet? names, string name) => names is null || names.Contains(name);
}

/// <summary>
/// The names already requested from each module while loading, linking or evaluating a graph (the [[Visited]] of a
/// GraphLoadingState and the previouslyImportedNames lists of https://tc39.es/proposal-deferred-reexports/).
/// </summary>
internal sealed class PreviouslyImportedNames
{
    private readonly Dictionary<JsCyclicModule, ImportedNames> _names = [];
    private readonly List<JsCyclicModule> _order = [];
    private readonly PreviouslyImportedNames? _parent;

    public PreviouslyImportedNames()
    {
    }

    private PreviouslyImportedNames(PreviouslyImportedNames parent)
    {
        _parent = parent;
    }

    /// <summary>Gets the modules, in the order they were added (not the ones of the list this one is a copy of).</summary>
    public IReadOnlyList<JsCyclicModule> Modules => _order;

    /// <summary>Adds the module with no names, if it is not already in the list.</summary>
    public bool TryAdd(JsCyclicModule module)
    {
        if ((_parent is not null && _parent.Contains(module)) || !_names.TryAdd(module, ImportedNames.Empty()))
            return false;

        _order.Add(module);
        return true;
    }

    private bool Contains(JsCyclicModule module) => _names.ContainsKey(module) || (_parent?.Contains(module) ?? false);

    /// <summary>Gets the names requested from a module of the list, to read them or to add names to them.</summary>
    public ImportedNames Get(JsCyclicModule module)
    {
        if (_names.TryGetValue(module, out var names))
            return names;

        // The names of the original list are not changed
        var parentNames = _parent!.Get(module);
        names = new ImportedNames(parentNames.Direct, parentNames.Namespace);
        _names.Add(module, names);
        return names;
    }

    /// <summary>
    /// CopyPreviouslyImportedNames(previouslyImportedNames): the names are copied when they change. This list must not be
    /// changed while the copy is used.
    /// </summary>
    public PreviouslyImportedNames Copy() => new(this);
}
