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
        RequestedModules.AddRange(entries.RequestedModules);
        OptionalIndirectExportEntries.AddRange(entries.OptionalIndirectExportEntries);
        ImportEntries = entries.ImportEntries;
        LocalExportEntries = entries.LocalExportEntries;
        IndirectExportEntries = entries.IndirectExportEntries;
        StarExportEntries = entries.StarExportEntries;
    }

    internal SourceText Source { get; }

    internal CompiledModule Code { get; }

    // The entries are shared by the module records created from the same JsPreparedModule: they are not changed
    internal List<ImportEntry> ImportEntries { get; }

    internal List<ExportEntry> LocalExportEntries { get; }

    internal List<ExportEntry> IndirectExportEntries { get; }

    internal List<ExportEntry> StarExportEntries { get; }

    /// <summary>The filtered namespace objects of the <c>export { a } as ns from</c> declarations (the <c>*ns*</c> bindings), created on first use.</summary>
    private Dictionary<ExportEntry, JsObject>? _filteredNamespaceExports;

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

    internal override List<string> GetExportedNames(List<JsModule> exportStarSet)
    {
        if (exportStarSet.Contains(this))
            return [];

        exportStarSet.Add(this);
        var names = GetOwnExportedNames();
        foreach (var entry in StarExportEntries)
        {
            var requested = GetImportedModule(entry.ModuleRequest!);
            foreach (var name in requested.GetExportedNames(exportStarSet))
            {
                if (name != "default" && !names.Contains(name, StringComparer.Ordinal))
                {
                    names.Add(name);
                }
            }
        }

        return names;
    }

    /// <summary>GetOwnExportedNames(module): the names exported by the module, except those of its star exports.</summary>
    private List<string> GetOwnExportedNames()
    {
        var names = new List<string>(LocalExportEntries.Count + IndirectExportEntries.Count + OptionalIndirectExportEntries.Count);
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

        return names;
    }

    internal override ResolvedBinding? ResolveExport(string exportName, List<(JsModule Module, string ExportName)> resolveSet)
    {
        foreach (var (module, name) in resolveSet)
        {
            // A circular import request
            if (module == this && name == exportName)
                return null;
        }

        resolveSet.Add((this, exportName));
        foreach (var entry in LocalExportEntries)
        {
            if (entry.ExportName == exportName)
                return new ResolvedBinding(this, entry.LocalName);
        }

        if (ResolveIndirectExport(IndirectExportEntries, exportName, resolveSet, out var resolution) || ResolveIndirectExport(OptionalIndirectExportEntries, exportName, resolveSet, out resolution))
            return resolution;

        // A default export cannot be provided by export *
        if (exportName == "default")
            return null;

        ResolvedBinding? starResolution = null;
        foreach (var entry in StarExportEntries)
        {
            var imported = GetImportedModule(entry.ModuleRequest!);
            resolution = imported.ResolveExport(exportName, resolveSet);
            if (resolution == ResolvedBinding.Ambiguous)
                return resolution;

            if (resolution is null)
                continue;

            if (starResolution is null)
            {
                starResolution = resolution;
            }
            else if (resolution.Module != starResolution.Module || !string.Equals(resolution.BindingName, starResolution.BindingName, StringComparison.Ordinal) || resolution.NamespacePhase != starResolution.NamespacePhase)
            {
                return ResolvedBinding.Ambiguous;
            }
        }

        return starResolution;
    }

    private bool ResolveIndirectExport(List<ExportEntry> entries, string exportName, List<(JsModule Module, string ExportName)> resolveSet, out ResolvedBinding? resolution)
    {
        foreach (var entry in entries)
        {
            if (entry.ExportName != exportName)
                continue;

            switch (entry.ImportKind)
            {
                case ExportImportKind.All:
                    resolution = new ResolvedBinding(GetImportedModule(entry.ModuleRequest!), bindingName: null, entry.ModuleRequest!.Phase);
                    return true;

                case ExportImportKind.FilteredNamespace:
                    // export { a } as ns from introduces the internal binding *ns* of this module
                    resolution = new ResolvedBinding(this, "*" + exportName + "*", filteredNamespaceExport: entry);
                    return true;

                default:
                    resolution = GetImportedModule(entry.ModuleRequest!).ResolveExport(entry.ImportName!, resolveSet);
                    return true;
            }
        }

        resolution = null;
        return false;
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
    internal override List<ModuleRequest> GetOptionalIndirectExportsModuleRequests(List<string>? importedNames)
    {
        var requests = new List<ModuleRequest>();
        if (OptionalIndirectExportEntries.Count == 0)
            return requests;

        List<string>? ownExportedNames = null;
        foreach (var entry in OptionalIndirectExportEntries)
        {
            List<string>? direct;
            List<string>? ns;
            var isStarExport = false;
            if (entry.ImportKind == ExportImportKind.AllButDefault)
            {
                // export * from: the names that the module does not export itself may be export defer bindings of the module
                ownExportedNames ??= GetOwnExportedNames();
                ns = [];
                direct = ImportedNames.Exclude(ImportedNames.Exclude(importedNames, ["default"]), ownExportedNames);
                if (direct is { Count: 0 })
                    continue;

                isStarExport = true;
            }
            else if (ImportedNames.Contains(importedNames, entry.ExportName!))
            {
                (direct, ns) = entry.ImportKind switch
                {
                    ExportImportKind.Name => ([entry.ImportName!], []),
                    ExportImportKind.FilteredNamespace => ([], entry.NamespaceNamesFilter),
                    _ => (new List<string>(), (List<string>?)null),
                };
            }
            else
            {
                continue;
            }

            var next = entry.ModuleRequest!;
            var existing = requests.Find(r => r.Equals(next) && r.Phase == next.Phase && r.IsStarExport == isStarExport);
            if (existing is null)
            {
                requests.Add(new ModuleRequest(next.Specifier, next.Attributes, next.Phase, new ImportedNames(direct, ns)) { IsStarExport = isStarExport });
            }
            else
            {
                existing.ImportedNames.Direct = ImportedNames.Merge(existing.ImportedNames.Direct, direct);
                existing.ImportedNames.Namespace = ImportedNames.Merge(existing.ImportedNames.Namespace, ns);
            }
        }

        return requests;
    }

    internal override int GetBindingSlot(string bindingName) => Code.Environment.IndexOf(bindingName);
}
