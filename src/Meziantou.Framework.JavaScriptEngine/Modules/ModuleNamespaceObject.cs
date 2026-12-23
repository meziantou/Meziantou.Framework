using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.JavaScriptEngine.Interpreter;

namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>
/// A module namespace exotic object (https://tc39.es/ecma262/#sec-module-namespace-exotic-objects): the exports of a
/// module, as live bindings. A deferred namespace (<c>import defer</c>, https://tc39.es/proposal-defer-import-eval/)
/// evaluates its module on the first access to an export. The access to an export provided by an <c>export defer</c>
/// declaration evaluates the module of the declaration (https://tc39.es/proposal-deferred-reexports/).
/// </summary>
internal sealed class ModuleNamespaceObject : JsObject
{
    private readonly JsModule _module;
    private readonly NamespaceExport[] _exports;
    private readonly Dictionary<string, NamespaceExport> _exportsByName;
    private readonly bool _deferred;
    private bool _isEvaluated;

    // The binding of an export does not change once the graph of the module is loaded
    public ModuleNamespaceObject(JsModule module, List<(string Name, ResolvedBinding Binding)> exports, bool deferred = false)
        : base(prototype: null, ObjectClass.ModuleNamespace)
    {
        _module = module;
        _deferred = deferred;
        _isEvaluated = !deferred;
        exports.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        _exports = new NamespaceExport[exports.Count];
        _exportsByName = new Dictionary<string, NamespaceExport>(exports.Count, StringComparer.Ordinal);
        for (var i = 0; i < _exports.Length; i++)
        {
            var export = new NamespaceExport(exports[i].Name, exports[i].Binding);
            _exports[i] = export;
            _exportsByName.Add(export.Name, export);
        }

        Flags |= ObjectFlags.Exotic;
        DefineBuiltIn(WellKnownSymbols.ToStringTag, deferred ? "Deferred Module" : "Module", PropertyFlags.None);
        Flags &= ~ObjectFlags.Extensible;
    }

    /// <summary>Gets the module of the namespace ([[Module]]).</summary>
    public JsModule Module => _module;

    /// <summary>IsSymbolLikeNamespaceKey(P, O): a symbol, or "then" for a deferred namespace (so that it is not a thenable).</summary>
    private bool IsSymbolLikeKey(in PropertyKey key) => key.IsSymbol || (_deferred && key.AsString() == "then");

    /// <summary>GetModuleExportsList(O): evaluates the module of a deferred namespace.</summary>
    private void EnsureEvaluated()
    {
        // A module is evaluated once: an evaluation that fails throws its error each time
        if (!_isEvaluated)
        {
            ModuleOperations.EvaluateModuleSync(_module);
            _isEvaluated = true;
        }
    }

    private bool TryGetExport(in PropertyKey key, [NotNullWhen(true)] out NamespaceExport? export) => _exportsByName.TryGetValue(key.AsString(), out export);

    internal override JsObject? GetPrototypeOf() => null;

    internal override bool SetPrototypeOf(JsObject? prototype) => prototype is null;

    internal override bool IsExtensible() => false;

    internal override bool PreventExtensions() => true;

    internal override bool GetOwnProperty(in PropertyKey key, out PropertyDescriptor descriptor)
    {
        if (IsSymbolLikeKey(key))
            return OrdinaryGetOwnProperty(key, out descriptor);

        EnsureEvaluated();
        if (!TryGetExport(key, out var export))
        {
            descriptor = default;
            return false;
        }

        descriptor = PropertyDescriptor.Data(GetExportValue(export), PropertyFlags.Writable | PropertyFlags.Enumerable);
        return true;
    }

    internal override bool DefineOwnProperty(in PropertyKey key, in PropertyDescriptor descriptor)
    {
        if (IsSymbolLikeKey(key))
            return OrdinaryDefineOwnProperty(key, descriptor);

        if (!GetOwnProperty(key, out var current))
            return false;

        if (descriptor.HasConfigurable && descriptor.Configurable)
            return false;

        if (descriptor.HasEnumerable && !descriptor.Enumerable)
            return false;

        if (descriptor.IsAccessorDescriptor)
            return false;

        if (descriptor.HasWritable && !descriptor.Writable)
            return false;

        if (descriptor.HasValue)
            return JsOperations.SameValue(descriptor.Value, current.Value);

        return true;
    }

    internal override bool HasProperty(in PropertyKey key)
    {
        if (IsSymbolLikeKey(key))
            return OrdinaryHasProperty(key);

        EnsureEvaluated();
        return TryGetExport(key, out _);
    }

    internal override JsValue Get(in PropertyKey key, JsValue receiver)
    {
        if (IsSymbolLikeKey(key))
            return OrdinaryGet(key, receiver);

        EnsureEvaluated();
        if (!TryGetExport(key, out var export))
            return default;

        return GetExportValue(export);
    }

    private JsValue GetExportValue(NamespaceExport export)
    {
        if (!export.IsEvaluated)
        {
            if (_module is JsSourceTextModule sourceTextModule)
            {
                ModuleOperations.EnsureDeferredExportEvaluated(sourceTextModule, export.Name);
            }

            export.IsEvaluated = true;
        }

        var binding = export.Binding;
        var target = binding.Module;
        if (binding.FilteredNamespaceExport is { } filteredNamespaceExport)
            return ((JsSourceTextModule)target).GetFilteredNamespaceExport(filteredNamespaceExport);

        if (binding.IsNamespace)
            return ModuleOperations.GetModuleNamespaceOrSource(target, binding.NamespacePhase, ErrorType.ReferenceError);

        if (target.Environment is not { } environment)
            return ThrowHelper.ThrowReferenceError<JsValue>("Cannot access '" + export.Name + "' before initialization");

        // The environment is not stored: a module whose linking failed gets another one when it is linked again
        if (export.Slot < 0)
        {
            export.Slot = target.GetBindingSlot(binding.BindingName!);
        }

        return ImportBindingCell.Read(environment.Slots[export.Slot], new PropertyKey(export.Name));
    }

    /// <summary>
    /// Creates the inline cache entry of a Get, or returns null when the access cannot be cached: only the bindings of the
    /// JavaScript modules are (the slots of the other modules can hold an indirection), once reading them has no effect.
    /// </summary>
    internal PropertyCacheEntry? CreateGetEntry(in PropertyKey key, int epoch)
    {
        if (IsSymbolLikeKey(key) || !_isEvaluated || !TryGetExport(key, out var export) || !export.IsEvaluated || export.Slot < 0)
            return null;

        // The environment of a module changes until the module is linked
        if (export.Binding.Module is not JsSourceTextModule { Status: >= JsModuleStatus.Linked, Environment: { } environment })
            return null;

        return new PropertyCacheEntry { Map = Map, Kind = PropertyCacheKind.ModuleExport, Holder = this, ModuleSlots = environment.Slots, Position = export.Slot, Epoch = epoch };
    }

    internal override bool Set(in PropertyKey key, JsValue value, JsValue receiver) => false;

    internal override bool Delete(in PropertyKey key)
    {
        if (IsSymbolLikeKey(key))
            return OrdinaryDelete(key);

        EnsureEvaluated();
        return !TryGetExport(key, out _);
    }

    internal override List<PropertyKey> OwnPropertyKeys()
    {
        EnsureEvaluated();
        var keys = new List<PropertyKey>(_exports.Length + 1);
        foreach (var export in _exports)
        {
            keys.Add(new PropertyKey(export.Name));
        }

        foreach (var key in OrdinaryOwnPropertyKeys())
        {
            if (key.IsSymbol)
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    private sealed class NamespaceExport(string name, ResolvedBinding binding)
    {
        public string Name { get; } = name;

        public ResolvedBinding Binding { get; } = binding;

        /// <summary>Gets or sets the slot of the binding in the environment of its module, or -1 when it was not read.</summary>
        public int Slot { get; set; } = -1;

        /// <summary>Gets or sets whether the modules of the <c>export defer</c> declarations that provide the export are evaluated.</summary>
        public bool IsEvaluated { get; set; }
    }
}
