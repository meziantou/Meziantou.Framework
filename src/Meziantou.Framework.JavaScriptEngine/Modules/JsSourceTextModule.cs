using Meziantou.Framework.JavaScriptEngine.Ast;
using Meziantou.Framework.JavaScriptEngine.Compiler;
using Meziantou.Framework.JavaScriptEngine.Interpreter;
using Meziantou.Framework.JavaScriptEngine.Modules;
using Meziantou.Framework.JavaScriptEngine.Text;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>A Source Text Module Record (https://tc39.es/ecma262/#sec-source-text-module-records): a module parsed from JavaScript source text.</summary>
public sealed class JsSourceTextModule : JsCyclicModule
{
    private JsSourceTextModule(JsRealm realm, JsPreparedModule prepared, object? hostDefined)
        : base(realm, prepared.Source.Url, hostDefined)
    {
        Source = prepared.Source;
        Code = prepared.Code;
        var entries = prepared.Entries;
        _entries = entries;
        RequestedModules.AddRange(entries.RequestedModules);
        OptionalIndirectExportEntries.AddRange(entries.OptionalIndirectExportEntries);
        ImportEntries = entries.ImportEntries;
        LocalExportEntries = entries.LocalExportEntries;
        IndirectExportEntries = entries.IndirectExportEntries;
        StarExportEntries = entries.StarExportEntries;
    }

    private readonly SourceTextModuleEntries _entries;

    internal SourceText Source { get; }

    internal CompiledModule Code { get; }

    // The entries are shared by the module records created from the same JsPreparedModule: they are not changed
    internal List<ImportEntry> ImportEntries { get; }

    internal List<ExportEntry> LocalExportEntries { get; }

    internal List<ExportEntry> IndirectExportEntries { get; }

    internal List<ExportEntry> StarExportEntries { get; }

    /// <summary>The filtered namespace objects of the <c>export { a } as ns from</c> declarations (the <c>*ns*</c> bindings), created on first use.</summary>
    private Dictionary<ExportEntry, JsObject>? _filteredNamespaceExports;

    /// <summary>The bindings of the names provided by re-exports, once resolved (<see cref="ExportResolver"/>).</summary>
    internal Dictionary<string, ResolvedBinding> ResolvedExports { get; } = new(StringComparer.Ordinal);

    /// <summary>Whether ValidateOwnNamespaceExports(module, ~all~) succeeded (its result does not change).</summary>
    internal bool NamespaceExportsValidated { get; set; }

    /// <summary>[[HasTLA]]</summary>
    internal override bool HasTopLevelAwait => Code.HasTopLevelAwait;

    /// <summary>The import.meta object ([[ImportMeta]]), created on first use.</summary>
    internal JsObject? ImportMeta { get; set; }

    /// <summary>ParseModule(sourceText, realm, hostDefined)</summary>
    internal static JsSourceTextModule Parse(JsRealm realm, SourceText source, object? hostDefined)
    {
        JsPreparedModule prepared;
        try
        {
            prepared = JsPreparedModule.Compile(source);
        }
        catch (JsSyntaxErrorException ex)
        {
            throw ThrowHelper.CreateSyntaxErrorException(ex);
        }

        return new JsSourceTextModule(realm, prepared, hostDefined);
    }

    /// <summary>Creates a module record from a module parsed by <see cref="JsPreparedModule.Parse(string, string?, int, int)"/>.</summary>
    internal static JsSourceTextModule Create(JsRealm realm, JsPreparedModule prepared, object? hostDefined) => new(realm, prepared, hostDefined);

    /// <summary>
    /// GetExportedNames(): the names of the module, then the ones of its star exports, in depth-first order (without
    /// recursion: a chain of star exports can be long).
    /// </summary>
    internal override IReadOnlyList<string> GetExportedNames()
    {
        var names = new List<string>();
        AddOwnExportedNames(names);
        if (StarExportEntries.Count == 0)
            return names;

        var seen = new HashSet<string>(names, StringComparer.Ordinal);
        var visited = new HashSet<JsModule> { this };
        var modules = new Stack<JsModule>();
        PushStarExports(this);
        while (modules.TryPop(out var module))
        {
            if (!visited.Add(module))
                continue;

            if (module is JsSourceTextModule sourceTextModule)
            {
                var ownNames = new List<string>();
                sourceTextModule.AddOwnExportedNames(ownNames);
                AddNames(ownNames);
                PushStarExports(sourceTextModule);
            }
            else
            {
                AddNames(module.GetExportedNames());
            }
        }

        return names;

        void PushStarExports(JsSourceTextModule module)
        {
            for (var i = module.StarExportEntries.Count - 1; i >= 0; i--)
            {
                modules.Push(module.GetImportedModule(module.StarExportEntries[i].ModuleRequest!));
            }
        }

        void AddNames(IReadOnlyList<string> exportedNames)
        {
            JsEngine.CountCurrentWork(exportedNames.Count + 1);
            foreach (var name in exportedNames)
            {
                // export * from does not export the default export
                if (name != "default" && seen.Add(name))
                {
                    names.Add(name);
                }
            }
        }
    }

    /// <summary>GetOwnExportedNames(module): the names exported by the module, except those of its star exports.</summary>
    private void AddOwnExportedNames(List<string> names)
    {
        names.EnsureCapacity(LocalExportEntries.Count + IndirectExportEntries.Count + _entries.DeferredExports.Count);
        foreach (var entry in LocalExportEntries)
        {
            names.Add(entry.ExportName!);
        }

        foreach (var entry in IndirectExportEntries)
        {
            names.Add(entry.ExportName!);
        }

        foreach (var entry in OptionalIndirectExportEntries)
        {
            if (entry.ExportName is not null)
            {
                names.Add(entry.ExportName);
            }
        }
    }

    internal override ResolvedBinding? ResolveExport(string exportName) => ExportResolver.Resolve(this, exportName);

    /// <summary>Gets the entry of a name exported by the module itself (not by its star exports), or null.</summary>
    internal ExportEntry? FindOwnExport(string exportName) => _entries.Exports.GetValueOrDefault(exportName) ?? FindDeferredExport(exportName);

    /// <summary>Gets the entry of the <c>export defer</c> declaration that provides a name, or null.</summary>
    internal ExportEntry? FindDeferredExport(string exportName) => _entries.DeferredExports.GetValueOrDefault(exportName).Entry;

    private bool? _mayExportDeferredBindings;

    /// <summary>
    /// Gets whether the module, or a module of its star exports, has an <c>export defer</c> declaration. The modules of the
    /// graph must be loaded.
    /// </summary>
    internal bool MayExportDeferredBindings()
    {
        if (_mayExportDeferredBindings is { } result)
            return result;

        result = false;
        var visited = new HashSet<JsSourceTextModule> { this };
        var modules = new Stack<JsSourceTextModule>();
        modules.Push(this);
        while (!result && modules.TryPop(out var module))
        {
            result = module._entries.DeferredExports.Count > 0 || (module._mayExportDeferredBindings ?? false);
            JsEngine.CountCurrentWork(module.StarExportEntries.Count + 1);
            foreach (var entry in module.StarExportEntries)
            {
                if (module.GetImportedModule(entry.ModuleRequest!) is JsSourceTextModule starModule && visited.Add(starModule))
                {
                    modules.Push(starModule);
                }
            }
        }

        _mayExportDeferredBindings = result;
        return result;
    }

    /// <summary>The value of the internal binding of a filtered namespace export (<c>export { a } as ns from</c>), created on first use.</summary>
    internal JsObject GetFilteredNamespaceExport(ExportEntry entry)
    {
        _filteredNamespaceExports ??= [];
        if (!_filteredNamespaceExports.TryGetValue(entry, out var ns))
        {
            ns = ModuleOperations.GetModuleNamespace(GetImportedModule(entry.ModuleRequest!), entry.ModuleRequest!.Phase, entry.NamespaceNamesFilter);
            _filteredNamespaceExports.Add(entry, ns);
        }

        return ns;
    }

    /// <summary>
    /// GetOptionalIndirectExportsModuleRequests(importedNames): the requests of the <c>export defer</c> declarations that
    /// provide <paramref name="importedNames"/> (null for all of them), and of the <c>export * from</c> declarations that
    /// may re-export them from other modules.
    /// </summary>
    internal override List<ModuleRequest> GetOptionalIndirectExportsModuleRequests(NameSet? importedNames)
    {
        if (OptionalIndirectExportEntries.Count == 0 || importedNames is { Count: 0 })
            return [];

        JsEngine.CountCurrentWork(importedNames?.Count ?? OptionalIndirectExportEntries.Count);
        var requests = new List<ModuleRequest>();
        var requestsByKey = new Dictionary<(ModuleRequest Request, ModulePhase Phase, bool IsStarExport), ModuleRequest>();

        // export * from: the names that the module does not export itself may be export defer bindings of the module
        var starNames = importedNames is null ? null : new NameSet(importedNames.Where(name => name != "default" && FindOwnExport(name) is null));
        foreach (var entry in GetOptionalExports(importedNames))
        {
            NameSet? direct;
            var ns = NameSet.Empty;
            var isStarExport = false;
            switch (entry.ImportKind)
            {
                case ExportImportKind.AllButDefault:
                    if (starNames is { Count: 0 })
                        continue;

                    direct = starNames;
                    isStarExport = true;
                    break;
                case ExportImportKind.Name:
                    direct = new NameSet([entry.ImportName!]);
                    break;
                default:
                    direct = NameSet.Empty;
                    ns = entry.ImportKind == ExportImportKind.FilteredNamespace ? entry.NamespaceNamesFilter : null;
                    break;
            }

            var next = entry.ModuleRequest!;
            var key = (next, next.Phase, isStarExport);
            if (requestsByKey.TryGetValue(key, out var existing))
            {
                existing.ImportedNames.Add(direct, ns);
            }
            else
            {
                var request = new ModuleRequest(next.Specifier, next.Attributes, next.Phase, new ImportedNames(direct, ns)) { IsStarExport = isStarExport };
                requestsByKey.Add(key, request);
                requests.Add(request);
            }
        }

        return requests;
    }

    /// <summary>Gets the entries of [[OptionalIndirectExportEntries]] that may provide some names (null for all the names), in order.</summary>
    private IEnumerable<ExportEntry> GetOptionalExports(NameSet? importedNames)
    {
        if (importedNames is null)
            return OptionalIndirectExportEntries;

        // The declarations are found by name: a module can have many of them, and be imported many times
        var entries = new List<(ExportEntry Entry, int Index)>(_entries.OptionalStarExports);
        foreach (var name in importedNames)
        {
            if (_entries.DeferredExports.TryGetValue(name, out var entry))
            {
                entries.Add(entry);
            }
        }

        entries.Sort(static (a, b) => a.Index.CompareTo(b.Index));
        return entries.Select(static entry => entry.Entry);
    }

    internal override int GetBindingSlot(string bindingName) => Code.Environment.IndexOf(bindingName);
}
