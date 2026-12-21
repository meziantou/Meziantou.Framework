using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine;

// The state of the inline caches that belongs to the engine.
public sealed partial class JsEngine
{
    // The number of bits of the index of the recently used shared templates
    private const int RecentSharedTemplateBits = 8;

    // The inline caches of the templates shared by several engines (a JsPreparedScript): the entries reference the objects
    // of the engine, so they cannot be stored in the template
    private Dictionary<FunctionTemplate, PropertyCacheEntry?[]>? _sharedTemplateCaches;

    // The inline caches of the recently used shared templates, by the low bits of their identifier: a call does not look up
    // the dictionary
    private SharedTemplateCaches[]? _recentSharedTemplateCaches;

    // The inline cache of the megamorphic sites (MegamorphicCache, created on first use)
    private MegamorphicCache? _megamorphicCache;

    // The value of InlineCache.DetachedEpoch the epoch of the engine includes
    private int _seenDetachedEpoch = InlineCache.DetachedEpoch;

    /// <summary>
    /// The epoch of the inline caches of the engine: a cache that depends on other objects than the receiver is valid while
    /// it does not change (<see cref="InlineCache"/>). The engine runs on one thread at a time: no other engine changes it.
    /// </summary>
    internal int InlineCacheEpoch { get; set; }

    /// <summary>Gets the shapes of the new function objects (created on first use).</summary>
    internal Interpreter.ClosureShapes ClosureShapes => field ??= new(ShapeRoots);

    /// <summary>Gets the shapes of the new arguments objects (created on first use).</summary>
    internal Interpreter.ArgumentsShapes ArgumentsShapes => field ??= new(ShapeRoots);

    /// <summary>Gets the shape of the arrays RegExp.prototype.exec returns: index, input and groups (created on first use).</summary>
    internal Shape RegExpMatchShape => field ??= RegExpBuiltins.CreateMatchResultShape(ShapeRoots, hasIndices: false);

    /// <summary>Gets the shape of the arrays RegExp.prototype.exec returns with the d flag: index, input, groups and indices (created on first use).</summary>
    internal Shape RegExpMatchWithIndicesShape => field ??= RegExpBuiltins.CreateMatchResultShape(ShapeRoots, hasIndices: true);

    /// <summary>Gets the shape of the iterator result objects: value and done (created on first use).</summary>
    internal Shape IteratorResultShape => field ??= IteratorOperations.CreateIteratorResultShape(ShapeRoots);

    /// <summary>Gets the shape of the new RegExp objects: their own lastIndex (created on first use).</summary>
    internal Shape RegExpShape => field ??= ShapeRoots.GetRoot(ShapeKind.Ordinary).AddProperty(JsRegExpObject.LastIndexKey, PropertyFlags.Writable) ?? throw new InvalidOperationException("The shape of a RegExp object cannot be created");

    /// <summary>Gets the inline caches of the code of a template for the frames of this engine.</summary>
    internal PropertyCacheEntry?[] GetInlineCaches(FunctionTemplate template)
    {
        var caches = template.Caches;
        if (!template.Source.IsShared || caches.Length == 0)
            return caches;

        if (_recentSharedTemplateCaches is { } recent)
        {
            ref readonly var entry = ref recent[template.Id & ((1 << RecentSharedTemplateBits) - 1)];
            if (ReferenceEquals(entry.Template, template))
                return entry.Caches;
        }

        return GetSharedInlineCaches(template, caches.Length);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private PropertyCacheEntry?[] GetSharedInlineCaches(FunctionTemplate template, int length)
    {
        _sharedTemplateCaches ??= [];
        ref var engineCaches = ref CollectionsMarshal.GetValueRefOrAddDefault(_sharedTemplateCaches, template, out _);
        engineCaches ??= new PropertyCacheEntry?[length];
        var recent = _recentSharedTemplateCaches ??= new SharedTemplateCaches[1 << RecentSharedTemplateBits];
        recent[template.Id & ((1 << RecentSharedTemplateBits) - 1)] = new SharedTemplateCaches(template, engineCaches);
        return engineCaches;
    }

    private readonly record struct SharedTemplateCaches(FunctionTemplate? Template, PropertyCacheEntry?[] Caches);

    /// <summary>
    /// Clears the inline caches that belong to the engine rather than to a template: the caches of the shared templates and
    /// the megamorphic cache. Their entries reference the objects of the realms that ran the code (holders, prototypes,
    /// global bindings): a removed realm would stay alive as long as the engine (e.g. the realms of the closed windows of a
    /// long-lived engine). The frames that are running keep the caches they use: they are only not shared anymore.
    /// </summary>
    private void ClearEngineInlineCaches()
    {
        _sharedTemplateCaches = null;
        _recentSharedTemplateCaches = null;
        _megamorphicCache = null;
    }

    /// <summary>Invalidates the inline caches of the engine when an object was changed while no engine was current.</summary>
    private void SyncDetachedInlineCacheInvalidations()
    {
        var detached = InlineCache.DetachedEpoch;
        if (detached != _seenDetachedEpoch)
        {
            _seenDetachedEpoch = detached;
            InlineCacheEpoch++;
        }
    }
}
