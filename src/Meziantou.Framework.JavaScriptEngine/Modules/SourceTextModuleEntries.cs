using Meziantou.Framework.JavaScriptEngine.Ast;
using Meziantou.Framework.JavaScriptEngine.Compiler;

namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>
/// The entries of the import and export declarations of a source text module ([[RequestedModules]], [[ImportEntries]],
/// [[LocalExportEntries]], [[IndirectExportEntries]], [[StarExportEntries]] and [[OptionalIndirectExportEntries]]),
/// collected when the module is parsed. They are not changed afterward: the module records created from a
/// <see cref="JsPreparedModule"/> share them.
/// </summary>
internal sealed class SourceTextModuleEntries
{
    // The import entries by local name, and the requests by module and phase: only used while the entries are collected
    private Dictionary<string, ImportEntry> _importsByLocalName = new(StringComparer.Ordinal);
    private Dictionary<(ModuleRequest Request, ModulePhase Phase), ModuleRequest> _requests = [];

    private SourceTextModuleEntries()
    {
    }

    /// <summary>[[RequestedModules]]</summary>
    public List<ModuleRequest> RequestedModules { get; } = [];

    /// <summary>[[ImportEntries]]</summary>
    public List<ImportEntry> ImportEntries { get; } = [];

    /// <summary>[[LocalExportEntries]]</summary>
    public List<ExportEntry> LocalExportEntries { get; } = [];

    /// <summary>[[IndirectExportEntries]]</summary>
    public List<ExportEntry> IndirectExportEntries { get; } = [];

    /// <summary>[[StarExportEntries]]</summary>
    public List<ExportEntry> StarExportEntries { get; } = [];

    /// <summary>[[OptionalIndirectExportEntries]]</summary>
    public List<ExportEntry> OptionalIndirectExportEntries { get; } = [];

    /// <summary>Gets the local and the indirect exports, by export name (a module exports a name once).</summary>
    public Dictionary<string, ExportEntry> Exports { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the exports of the <c>export defer</c> declarations by export name, with their positions in
    /// <see cref="OptionalIndirectExportEntries"/>.
    /// </summary>
    public Dictionary<string, (ExportEntry Entry, int Index)> DeferredExports { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Gets the entries of <see cref="OptionalIndirectExportEntries"/> that are <c>export * from</c> declarations, with
    /// their positions.
    /// </summary>
    public List<(ExportEntry Entry, int Index)> OptionalStarExports { get; } = [];

    /// <summary>Collects the entries of the import and export declarations of the module.</summary>
    public static SourceTextModuleEntries Collect(Ast.Program program)
    {
        var entries = new SourceTextModuleEntries();
        entries.CollectEntries(program);
        entries._importsByLocalName = null!;
        entries._requests = null!;
        return entries;
    }

    private void CollectEntries(Ast.Program program)
    {
        var exportEntries = new List<ExportEntry>();
        foreach (var statement in program.Body)
        {
            switch (statement)
            {
                case ImportDeclaration import:
                    {
                        var request = AddRequest(import.Source, import.Attributes, import.Phase, GetImportedNames(import));
                        foreach (var specifier in import.Specifiers)
                        {
                            AddImport(specifier switch
                            {
                                ImportDefaultSpecifier s when import.Phase == ModulePhase.Source => new ImportEntry(request, ImportName: null, s.Local.Name),
                                ImportDefaultSpecifier s => new ImportEntry(request, "default", s.Local.Name),
                                ImportNamespaceSpecifier s => new ImportEntry(request, ImportName: null, s.Local.Name, GetNames(s.Names)),
                                ImportSpecifier s => new ImportEntry(request, GetName(s.Imported), s.Local.Name),
                                _ => throw new InvalidOperationException("Unknown import specifier"),
                            });
                        }

                        break;
                    }

                case ExportNamedDeclaration { Declaration: { } declaration }:
                    foreach (var name in GetDeclarationNames(declaration))
                    {
                        exportEntries.Add(new ExportEntry(name, moduleRequest: null, ExportImportKind.None, importName: null, name));
                    }

                    break;
                case ExportNamedDeclaration { Source: null } export:
                    foreach (var specifier in export.Specifiers)
                    {
                        exportEntries.Add(new ExportEntry(GetName(specifier.Exported), moduleRequest: null, ExportImportKind.None, importName: null, GetName(specifier.Local)));
                    }

                    break;
                case ExportNamedDeclaration export:
                    {
                        var importedNames = new ImportedNames(new NameSet(export.Specifiers.Select(s => GetName(s.Local))), NameSet.Empty);
                        var request = export.IsDeferred
                            ? CreateRequest(export.Source!, export.Attributes, ModulePhase.Evaluation, importedNames)
                            : AddRequest(export.Source!, export.Attributes, ModulePhase.Evaluation, importedNames);
                        foreach (var specifier in export.Specifiers)
                        {
                            var entry = new ExportEntry(GetName(specifier.Exported), request, ExportImportKind.Name, GetName(specifier.Local), localName: null);
                            if (export.IsDeferred)
                            {
                                OptionalIndirectExportEntries.Add(entry);
                            }
                            else
                            {
                                exportEntries.Add(entry);
                            }
                        }

                        break;
                    }

                case ExportAllDeclaration exportAll:
                    {
                        var filter = GetNames(exportAll.Names);
                        if (exportAll.IsDeferred)
                        {
                            // A deferred re-export of a namespace object is a deferred namespace, like import defer
                            var request = CreateRequest(exportAll.Source, exportAll.Attributes, ModulePhase.Defer, new ImportedNames(NameSet.Empty, filter));
                            OptionalIndirectExportEntries.Add(filter is null
                                ? new ExportEntry(GetName(exportAll.Exported!), request, ExportImportKind.All, importName: null, localName: null)
                                : new ExportEntry(GetName(exportAll.Exported!), request, ExportImportKind.FilteredNamespace, importName: null, localName: null, filter));
                        }
                        else if (exportAll.Exported is null)
                        {
                            // export * from may re-export the export defer bindings of the module: it is also an optional entry
                            var request = AddRequest(exportAll.Source, exportAll.Attributes, ModulePhase.Evaluation, ImportedNames.Empty());
                            var entry = new ExportEntry(exportName: null, request, ExportImportKind.AllButDefault, importName: null, localName: null);
                            exportEntries.Add(entry);
                            OptionalIndirectExportEntries.Add(entry);
                        }
                        else
                        {
                            var request = AddRequest(exportAll.Source, exportAll.Attributes, ModulePhase.Evaluation, new ImportedNames(NameSet.Empty, filter));
                            exportEntries.Add(filter is null
                                ? new ExportEntry(GetName(exportAll.Exported), request, ExportImportKind.All, importName: null, localName: null)
                                : new ExportEntry(GetName(exportAll.Exported), request, ExportImportKind.FilteredNamespace, importName: null, localName: null, filter));
                        }

                        break;
                    }

                case ExportDefaultDeclaration exportDefault:
                    {
                        var localName = exportDefault.Declaration switch
                        {
                            FunctionDeclaration { Function.Id: { } id } => id.Name,
                            ClassDeclaration { Class.Id: { } id } => id.Name,
                            _ => "*default*",
                        };

                        exportEntries.Add(new ExportEntry("default", moduleRequest: null, ExportImportKind.None, importName: null, localName));
                        break;
                    }
            }
        }

        foreach (var entry in exportEntries)
        {
            if (entry.ModuleRequest is null)
            {
                if (!_importsByLocalName.TryGetValue(entry.LocalName!, out var import))
                {
                    LocalExportEntries.Add(entry);
                }
                else if (import.IsNamespace)
                {
                    // The re-export of an imported namespace object
                    IndirectExportEntries.Add(import.NamespaceNamesFilter is null
                        ? new ExportEntry(entry.ExportName, import.ModuleRequest, ExportImportKind.All, importName: null, localName: null)
                        : new ExportEntry(entry.ExportName, import.ModuleRequest, ExportImportKind.FilteredNamespace, importName: null, localName: null, import.NamespaceNamesFilter));
                }
                else
                {
                    // The re-export of an imported binding
                    IndirectExportEntries.Add(new ExportEntry(entry.ExportName, import.ModuleRequest, ExportImportKind.Name, import.ImportName, localName: null));
                }
            }
            else if (entry.ImportKind == ExportImportKind.AllButDefault)
            {
                StarExportEntries.Add(entry);
            }
            else
            {
                IndirectExportEntries.Add(entry);
            }
        }

        IndexExports();
    }

    private void AddImport(ImportEntry entry)
    {
        ImportEntries.Add(entry);
        _importsByLocalName.TryAdd(entry.LocalName, entry);
    }

    private void IndexExports()
    {
        foreach (var entry in LocalExportEntries)
        {
            Exports.Add(entry.ExportName!, entry);
        }

        foreach (var entry in IndirectExportEntries)
        {
            Exports.Add(entry.ExportName!, entry);
        }

        for (var i = 0; i < OptionalIndirectExportEntries.Count; i++)
        {
            var entry = OptionalIndirectExportEntries[i];
            if (entry.ExportName is null)
            {
                OptionalStarExports.Add((entry, i));
            }
            else
            {
                DeferredExports.Add(entry.ExportName, (entry, i));
            }
        }
    }

    /// <summary>The [[ImportedNames]] of the request of an import declaration (DirectImportedNames and FilteredNamespaceImportedNames).</summary>
    private static ImportedNames GetImportedNames(ImportDeclaration import)
    {
        // The source of a module is not its exports
        if (import.Phase == ModulePhase.Source)
            return ImportedNames.Empty();

        var direct = new NameSet();
        var ns = NameSet.Empty;
        foreach (var specifier in import.Specifiers)
        {
            switch (specifier)
            {
                case ImportDefaultSpecifier:
                    direct.Add("default");
                    break;
                case ImportSpecifier s:
                    direct.Add(GetName(s.Imported));
                    break;
                case ImportNamespaceSpecifier s:
                    // A declaration has at most one namespace import
                    ns = GetNames(s.Names);
                    break;
            }
        }

        return new ImportedNames(direct, ns);
    }

    private static NameSet? GetNames(List<Node>? names) => names is null ? null : new NameSet(names.Select(GetName));

    /// <summary>
    /// Adds a request to [[RequestedModules]] (ModuleRequests): the requests of the same module with the same phase are
    /// merged (a module imported deferred and not deferred has a request for each phase), and so are their imported names.
    /// </summary>
    private ModuleRequest AddRequest(StringLiteral source, List<ImportAttribute> attributes, ModulePhase phase, ImportedNames importedNames)
    {
        var request = CreateRequest(source, attributes, phase, importedNames);
        if (_requests.TryGetValue((request, phase), out var existing))
        {
            existing.ImportedNames.Add(importedNames.Direct, importedNames.Namespace);
            return existing;
        }

        _requests.Add((request, phase), request);
        RequestedModules.Add(request);
        return request;
    }

    /// <summary>Creates a request that is not in [[RequestedModules]] (the request of an <c>export defer</c> declaration).</summary>
    private static ModuleRequest CreateRequest(StringLiteral source, List<ImportAttribute> attributes, ModulePhase phase, ImportedNames importedNames)
        => ModuleRequest.Create(source.Value, attributes.Select(a => new KeyValuePair<string, string>(GetName(a.Key), a.Value.Value)), phase, importedNames);

    private static string GetName(Node node) => node switch
    {
        Identifier identifier => identifier.Name,
        StringLiteral literal => literal.Value,
        _ => throw new InvalidOperationException("Unexpected module export name: " + node.Type),
    };

    private static IEnumerable<string> GetDeclarationNames(Node declaration)
    {
        switch (declaration)
        {
            case VariableDeclaration variables:
                foreach (var declarator in variables.Declarations)
                {
                    foreach (var name in ScopeAnalyzer.GetBoundNames(declarator.Id))
                    {
                        yield return name.Name;
                    }
                }

                break;
            case FunctionDeclaration function:
                yield return function.Function.Id!.Name;
                break;
            case ClassDeclaration classDeclaration:
                yield return classDeclaration.Class.Id!.Name;
                break;
        }
    }
}
