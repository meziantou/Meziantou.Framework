using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Meziantou.Framework.JavaScriptEngine.Interpreter;

namespace Meziantou.Framework.JavaScriptEngine.Modules;

/// <summary>The state of LoadRequestedModules (GraphLoadingState Record).</summary>
internal sealed class GraphLoadingState(PromiseCapability capability, object? hostDefined)
{
    public PromiseCapability Capability { get; } = capability;

    public bool IsLoading { get; set; } = true;

    public int PendingModulesCount { get; set; } = 1;

    /// <summary>[[Visited]]: the loaded modules, with the names already imported from them.</summary>
    public PreviouslyImportedNames Visited { get; } = new();

    public object? HostDefined { get; } = hostDefined;

    /// <summary>The modules whose dependencies are being loaded, the innermost last (a chain of modules can be long: no recursion).</summary>
    public Stack<ModuleLoading> Path { get; } = new();

    /// <summary>
    /// Whether the dependencies of <see cref="Path"/> are being loaded: the modules that the loader completes during its
    /// call are added to <see cref="CompletedRequests"/>, and their dependencies are loaded once it returns.
    /// </summary>
    public bool IsRunning { get; set; }

    public List<ModuleLoading> CompletedRequests { get; } = [];
}

/// <summary>A module whose dependencies are loaded (InnerModuleLoading), or the error of a request when the module is null.</summary>
internal sealed class ModuleLoading(JsModule? module, JsValue error, NameSet? importedNames, bool loadDependencies)
{
    public JsModule? Module { get; } = module;

    public JsValue Error { get; } = error;

    public NameSet? ImportedNames { get; } = importedNames;

    /// <summary>Gets whether the dependencies of the module are loaded (not for a source phase import).</summary>
    public bool LoadDependencies { get; } = loadDependencies;

    /// <summary>Gets or sets the requests of the module, or null when their loading is not started.</summary>
    public List<ModuleRequest>? Requests { get; set; }

    public int NextRequest { get; set; }
}

/// <summary>The payload of the loading of the module of an <c>import()</c> or <c>import.defer()</c> call.</summary>
internal sealed record DynamicImportPayload(PromiseCapability Capability, ModulePhase Phase);

/// <summary>The value of the onDeferredNamespace parameter of BuildEvaluationList and ReadyForSyncExecution.</summary>
internal enum DeferredNamespaceHandling
{
    /// <summary>~ignore-deferred-namespace~: the requests with the defer phase are ignored.</summary>
    Ignore,

    /// <summary>~gather-async-deps~: the asynchronous dependencies of the deferred modules are collected.</summary>
    GatherAsyncDependencies,
}

/// <summary>The algorithms of the module graphs (https://tc39.es/ecma262/#sec-cyclic-module-records): loading, linking and evaluation.</summary>
internal static class ModuleOperations
{
    private static readonly PropertyKey WithKey = new("with");
    private static readonly PropertyKey ExportsKey = new("exports");

    // ------------------------------------------------------------------------------------------------------------------
    // Loading
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>LoadRequestedModules([importedNames], [hostDefined]): <paramref name="importedNames"/> is null for all the names.</summary>
    public static JsValue LoadRequestedModules(JsModule module, object? hostDefined, NameSet? importedNames = null)
    {
        var capability = PromiseCapability.CreateIntrinsic(module.Realm);
        if (module is not JsCyclicModule)
        {
            capability.Resolve(default);
            return capability.Promise;
        }

        var state = new GraphLoadingState(capability, hostDefined);
        ContinueModuleLoading(state, module, error: default, importedNames);
        return capability.Promise;
    }

    /// <summary>ContinueModuleLoading(state, moduleCompletion)</summary>
    private static void ContinueModuleLoading(GraphLoadingState state, JsModule? module, JsValue error, NameSet? importedNames, bool loadDependencies = true)
    {
        if (!state.IsLoading)
            return;

        var loading = new ModuleLoading(module, error, importedNames, loadDependencies);
        if (state.IsRunning)
        {
            state.CompletedRequests.Add(loading);
            return;
        }

        state.IsRunning = true;
        try
        {
            state.Path.Push(loading);
            while (state.IsLoading && state.Path.TryPeek(out var current))
            {
                InnerModuleLoadingStep(state, current);
            }
        }
        finally
        {
            // An exception of the loader leaves the loading incomplete
            state.IsRunning = false;
            state.Path.Clear();
            state.CompletedRequests.Clear();
        }
    }

    /// <summary>
    /// A step of InnerModuleLoading(state, module, importedNames) for the innermost module of the path: starts it, loads its
    /// next request, or completes it. The dependencies of the module of a source phase import are not loaded. A module is
    /// visited once, but the <c>export defer</c> declarations that provide new imported names are loaded on each visit.
    /// </summary>
    private static void InnerModuleLoadingStep(GraphLoadingState state, ModuleLoading loading)
    {
        if (loading.Module is not { } module)
        {
            FailModuleLoading(state, loading.Error);
            return;
        }

        JsEngine.CountCurrentWork(1);
        var cyclic = loading.LoadDependencies ? module as JsCyclicModule : null;
        if (loading.Requests is null)
        {
            loading.Requests = [];
            if (cyclic is not null)
            {
                if (state.Visited.TryAdd(cyclic) && cyclic.Status == JsModuleStatus.New)
                {
                    loading.Requests.AddRange(cyclic.RequestedModules);
                }

                loading.Requests.AddRange(GetNewOptionalIndirectExportsModuleRequests(cyclic, loading.ImportedNames, NameSet.Empty, state.Visited));
                state.PendingModulesCount += loading.Requests.Count;
            }
        }

        if (loading.NextRequest < loading.Requests.Count)
        {
            var request = loading.Requests[loading.NextRequest++];
            if (!AllImportAttributesSupported(request.Attributes))
            {
                FailModuleLoading(state, module.Realm.CreateError(ErrorType.SyntaxError, "Unsupported import attribute"));
            }
            else if (cyclic!.LoadedModules.TryGetValue(request, out var loaded))
            {
                state.Path.Push(new ModuleLoading(loaded, error: default, request.ImportedNames.All, request.Phase != ModulePhase.Source));
            }
            else
            {
                HostLoadImportedModule(cyclic.Realm, cyclic.Realm, cyclic, request, state.HostDefined, state);

                // The dependencies of the modules completed by the loader are requested before the next request
                for (var i = state.CompletedRequests.Count - 1; i >= 0; i--)
                {
                    state.Path.Push(state.CompletedRequests[i]);
                }

                state.CompletedRequests.Clear();
            }

            return;
        }

        state.Path.Pop();
        state.PendingModulesCount--;
        if (state.PendingModulesCount == 0)
        {
            state.IsLoading = false;
            foreach (var loaded in state.Visited.Modules)
            {
                if (loaded.Status == JsModuleStatus.New)
                {
                    loaded.Status = JsModuleStatus.Unlinked;
                }
            }

            state.Capability.Resolve(default);
        }
    }

    private static void FailModuleLoading(GraphLoadingState state, JsValue error)
    {
        state.IsLoading = false;
        state.Capability.Reject(error);
    }

    /// <summary>AllImportAttributesSupported(attributes): the only supported attribute is <c>type</c>.</summary>
    private static bool AllImportAttributesSupported(IEnumerable<KeyValuePair<string, string>> attributes)
    {
        foreach (var attribute in attributes)
        {
            if (attribute.Key != "type")
                return false;
        }

        return true;
    }

    /// <summary>HostLoadImportedModule(referrer, moduleRequest, hostDefined, payload)</summary>
    private static void HostLoadImportedModule(JsRealm realm, JsRealm currentRealm, IScriptOrModule? referrer, ModuleRequest request, object? hostDefined, object payload)
    {
        var loadRequest = new JsModuleLoadRequest(realm, currentRealm, referrer, request, hostDefined, payload);
        if (realm.Engine.Options.ModuleLoader is not { } loader)
        {
            loadRequest.Fail("Cannot load the module '" + request.Specifier + "': the engine has no module loader");
            return;
        }

        loadRequest.Load(loader);
    }

    /// <summary>FinishLoadingImportedModule(referrer, moduleRequest, payload, result)</summary>
    public static void FinishLoadingImportedModule(IScriptOrModule? referrer, ModuleRequest request, object payload, JsModule? module, JsValue error)
    {
        if (module is not null && referrer is JsCyclicModule referrerModule)
        {
            if (!referrerModule.LoadedModules.TryAdd(request, module) && referrerModule.LoadedModules[request] != module)
                throw new InvalidOperationException("The module loader returned a different module for the same request");
        }

        if (payload is GraphLoadingState state)
        {
            ContinueModuleLoading(state, module, error, request.ImportedNames.All, request.Phase != ModulePhase.Source);
        }
        else
        {
            ContinueDynamicImport((DynamicImportPayload)payload, module, error, request.ImportedNames.All);
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Linking
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Link([importedNames]): <paramref name="importedNames"/> is null for all the names.</summary>
    public static void Link(JsModule module, NameSet? importedNames = null)
    {
        if (module is JsSyntheticModule synthetic)
        {
            synthetic.LinkCore();
            return;
        }

        var cyclic = (JsCyclicModule)module;
        if (cyclic.Status is JsModuleStatus.New or JsModuleStatus.Linking or JsModuleStatus.Evaluating)
            throw new InvalidOperationException("The module cannot be linked: its status is " + cyclic.Status);

        var stack = new List<JsCyclicModule>();
        try
        {
            InnerModuleLinking(cyclic, stack);
        }
        catch (Exception) when (ResetLinkingModules(stack))
        {
            throw new UnreachableException();
        }

        // The modules of the export defer declarations that provide the imported names (https://tc39.es/proposal-deferred-reexports/)
        var optionalRequests = cyclic.GetOptionalIndirectExportsModuleRequests(importedNames);
        var linkingList = new OrderedSet<JsModule>();
        var previouslyImportedNames = new PreviouslyImportedNames();
        BuildLinkingList(linkingList, cyclic, optionalRequests, previouslyImportedNames);
        foreach (var required in linkingList)
        {
            // Without imported names, the link of a module does not link other modules this way: the recursion is bounded
            Link(required, importedNames: NameSet.Empty);
        }

        ValidateAllRequestedOptionalNamespaceExports(previouslyImportedNames);
        ValidateRequestedOptionalIndirectExports(cyclic, importedNames);
        if (importedNames is null)
        {
            ValidateOwnNamespaceExports(cyclic, names: null);
        }
    }

    /// <summary>
    /// An exception filter that resets the status of the modules being linked when the linking fails, and does not catch
    /// the exception (a catch block that rethrows nests the exception dispatch).
    /// </summary>
    private static bool ResetLinkingModules(List<JsCyclicModule> stack)
    {
        foreach (var m in stack)
        {
            m.Status = JsModuleStatus.Unlinked;
        }

        return false;
    }

    /// <summary>A module of the path of a depth-first traversal of the graph (linking and evaluation).</summary>
    private sealed class ModuleVisit(JsCyclicModule module, OrderedSet<JsModule> requiredModules, PreviouslyImportedNames previouslyImportedNames)
    {
        public JsCyclicModule Module { get; } = module;

        public OrderedSet<JsModule> RequiredModules { get; } = requiredModules;

        public PreviouslyImportedNames PreviouslyImportedNames { get; } = previouslyImportedNames;

        public int NextRequiredModule { get; set; }
    }

    /// <summary>
    /// InnerModuleLinking(module, stack, index), without recursion: a chain of modules can be long. The modules of
    /// <paramref name="stack"/> are the ones whose strongly connected component is not linked yet.
    /// </summary>
    private static void InnerModuleLinking(JsCyclicModule root, List<JsCyclicModule> stack)
    {
        if (IsLinkingStarted(root))
            return;

        var index = 0;
        var path = new Stack<ModuleVisit>();
        path.Push(StartVisit(root));
        while (path.TryPeek(out var visit))
        {
            JsEngine.CountCurrentWork(1);
            var cyclic = visit.Module;
            if (visit.NextRequiredModule < visit.RequiredModules.Count)
            {
                var required = visit.RequiredModules[visit.NextRequiredModule++];
                if (required is not JsCyclicModule requiredCyclic)
                {
                    ((JsSyntheticModule)required).LinkCore();
                }
                else if (IsLinkingStarted(requiredCyclic))
                {
                    UpdateAncestorIndex(cyclic, requiredCyclic);
                }
                else
                {
                    path.Push(StartVisit(requiredCyclic));
                }

                continue;
            }

            if (cyclic is JsSourceTextModule sourceTextModule)
            {
                InitializeEnvironment(sourceTextModule);
            }
            else
            {
                ((JsHostDefinedModule)cyclic).InitializeEnvironment();
            }

            ValidateAllRequestedOptionalNamespaceExports(visit.PreviouslyImportedNames);
            if (cyclic.DfsAncestorIndex == cyclic.DfsIndex)
            {
                JsCyclicModule linked;
                do
                {
                    linked = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    linked.Status = JsModuleStatus.Linked;
                }
                while (linked != cyclic);
            }

            path.Pop();
            if (path.TryPeek(out var parent))
            {
                UpdateAncestorIndex(parent.Module, cyclic);
            }
        }

        // A module that is being evaluated is linked: a host function that it calls can link a module that imports it
        static bool IsLinkingStarted(JsCyclicModule module) => module.Status is not (JsModuleStatus.New or JsModuleStatus.Unlinked);

        static void UpdateAncestorIndex(JsCyclicModule module, JsCyclicModule required)
        {
            if (required.Status == JsModuleStatus.Linking)
            {
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            }
        }

        ModuleVisit StartVisit(JsCyclicModule module)
        {
            module.Status = JsModuleStatus.Linking;
            module.DfsIndex = index;
            module.DfsAncestorIndex = index;
            index++;
            stack.Add(module);
            var linkingList = new OrderedSet<JsModule>();
            var previouslyImportedNames = new PreviouslyImportedNames();
            BuildLinkingList(linkingList, module, module.RequestedModules, previouslyImportedNames);
            return new ModuleVisit(module, linkingList, previouslyImportedNames);
        }
    }

    /// <summary>
    /// The requests of a module being processed by a depth-first traversal: the requests of the <c>export defer</c>
    /// declarations of the requested modules are processed after each request. The traversals do not recurse, because a
    /// chain of re-exports can be long.
    /// </summary>
    private sealed class RequestList(JsCyclicModule referrer, List<ModuleRequest> requests)
    {
        private int _nextRequest;

        public JsCyclicModule Referrer { get; } = referrer;

        public bool TryGetNext([NotNullWhen(true)] out ModuleRequest? request)
        {
            if (_nextRequest == requests.Count)
            {
                request = null;
                return false;
            }

            JsEngine.CountCurrentWork(1);
            request = requests[_nextRequest++];
            return true;
        }
    }

    /// <summary>
    /// BuildLinkingList(linkingList, referrer, moduleRequests, previouslyImportedNames): the modules to link for the
    /// requests, and for the <c>export defer</c> declarations that provide the names they import. The module of a source
    /// phase import is not linked.
    /// </summary>
    private static void BuildLinkingList(OrderedSet<JsModule> linkingList, JsCyclicModule referrer, List<ModuleRequest> moduleRequests, PreviouslyImportedNames previouslyImportedNames)
    {
        var path = new Stack<RequestList>();
        path.Push(new RequestList(referrer, moduleRequests));
        while (path.TryPeek(out var list))
        {
            if (!list.TryGetNext(out var request))
            {
                path.Pop();
                continue;
            }

            if (request.Phase == ModulePhase.Source)
                continue;

            var required = list.Referrer.GetImportedModule(request);
            linkingList.Add(required);
            if (required is JsCyclicModule requiredCyclic)
            {
                var optionalRequests = GetNewOptionalIndirectExportsModuleRequests(requiredCyclic, request.ImportedNames.Direct, request.ImportedNames.Namespace, previouslyImportedNames);
                if (optionalRequests.Count > 0)
                {
                    path.Push(new RequestList(requiredCyclic, optionalRequests));
                }
            }
        }
    }

    /// <summary>ValidateAllRequestedOptionalNamespaceExports(previouslyImportedNames)</summary>
    private static void ValidateAllRequestedOptionalNamespaceExports(PreviouslyImportedNames previouslyImportedNames)
    {
        foreach (var module in previouslyImportedNames.Modules)
        {
            var names = previouslyImportedNames.Get(module);
            if (names.Namespace is null)
            {
                ValidateOwnNamespaceExports(module, names: null);
            }

            ValidateRequestedOptionalIndirectExports(module, names.All);
        }
    }

    /// <summary>
    /// ValidateOwnNamespaceExports(module, names): the names of a namespace object of the module (null for all of them)
    /// must be resolvable; the names of a filtered namespace must not be ambiguous.
    /// </summary>
    private static void ValidateOwnNamespaceExports(JsModule module, NameSet? names)
    {
        if (names is null)
        {
            // Only the export defer declarations and the star exports of a source text module can be invalid: the other
            // exports are validated by the InitializeEnvironment of the module
            if (module is not JsSourceTextModule { NamespaceExportsValidated: false, OptionalIndirectExportEntries.Count: > 0 } cyclic)
                return;

            if (TryValidateNamespaceExports(cyclic))
                return;

            foreach (var name in cyclic.GetExportedNames())
            {
                EnsureResolvableBinding(cyclic, name, allowAmbiguous: true);
            }

            cyclic.NamespaceExportsValidated = true;
            return;
        }

        foreach (var name in names)
        {
            EnsureResolvableBinding(module, name, allowAmbiguous: false);
        }
    }

    /// <summary>
    /// Validates the names of the namespace objects of a module and of all the modules of its star exports at once: they
    /// are valid when each module resolves the names it exports itself, because a name that a star export resolves can be
    /// resolved from the module too. Returns false when a name cannot be resolved: it can still be valid (another star
    /// export can provide it).
    /// </summary>
    private static bool TryValidateNamespaceExports(JsSourceTextModule module)
    {
        var visited = new HashSet<JsSourceTextModule> { module };
        var modules = new Stack<JsSourceTextModule>();
        modules.Push(module);
        while (modules.TryPop(out var current))
        {
            JsEngine.CountCurrentWork(current.IndirectExportEntries.Count + current.OptionalIndirectExportEntries.Count + 1);
            foreach (var entry in current.IndirectExportEntries)
            {
                if (current.ResolveExport(entry.ExportName!) is null)
                    return false;
            }

            foreach (var entry in current.OptionalIndirectExportEntries)
            {
                if (entry.ExportName is not null && current.ResolveExport(entry.ExportName) is null)
                    return false;
            }

            foreach (var entry in current.StarExportEntries)
            {
                if (current.GetImportedModule(entry.ModuleRequest!) is JsSourceTextModule { NamespaceExportsValidated: false } starModule && visited.Add(starModule))
                {
                    modules.Push(starModule);
                }
            }
        }

        foreach (var validated in visited)
        {
            validated.NamespaceExportsValidated = true;
        }

        return true;
    }

    /// <summary>
    /// ValidateRequestedOptionalIndirectExports(module, importedNames): the <c>export defer</c> declarations that provide
    /// <paramref name="importedNames"/> (null for all the names) must be resolvable.
    /// </summary>
    private static void ValidateRequestedOptionalIndirectExports(JsCyclicModule module, NameSet? importedNames)
    {
        if (module.OptionalIndirectExportEntries.Count == 0)
            return;

        if (importedNames is null)
        {
            foreach (var entry in module.OptionalIndirectExportEntries)
            {
                ValidateDeferredExport(module, entry);
            }

            return;
        }

        foreach (var name in importedNames)
        {
            ValidateDeferredExport(module, (module as JsSourceTextModule)?.FindDeferredExport(name));
        }

        static void ValidateDeferredExport(JsCyclicModule module, ExportEntry? entry)
        {
            // Not an entry of an export * from declaration
            if (entry?.ExportName is not { } name)
                return;

            EnsureResolvableBinding(module, name, allowAmbiguous: false);
            if (entry.ImportKind == ExportImportKind.FilteredNamespace)
            {
                ValidateOwnNamespaceExports(module.GetImportedModule(entry.ModuleRequest!), entry.NamespaceNamesFilter);
            }
        }
    }

    /// <summary>EnsureResolvableBinding(module, name, onAmbiguous): throws a SyntaxError when the module does not export the name.</summary>
    private static void EnsureResolvableBinding(JsModule module, string name, bool allowAmbiguous)
    {
        var resolution = module.ResolveExport(name);
        if (resolution is null || (!allowAmbiguous && resolution == ResolvedBinding.Ambiguous))
            ThrowHelper.ThrowSyntaxError(GetResolutionError(name, resolution, module));
    }

    /// <summary>InitializeEnvironment() of a Source Text Module Record.</summary>
    private static void InitializeEnvironment(JsSourceTextModule module)
    {
        foreach (var entry in module.IndirectExportEntries)
        {
            EnsureResolvableBinding(module, entry.ExportName!, allowAmbiguous: false);

            // The re-export of the source of a module (import source s from; export { s }): the exports of the module are
            // not used, and its dependencies are not loaded
            if (entry.ModuleRequest!.Phase == ModulePhase.Source)
                continue;

            switch (entry.ImportKind)
            {
                case ExportImportKind.All:
                    ValidateOwnNamespaceExports(module.GetImportedModule(entry.ModuleRequest!), names: null);
                    break;
                case ExportImportKind.FilteredNamespace:
                    ValidateOwnNamespaceExports(module.GetImportedModule(entry.ModuleRequest!), entry.NamespaceNamesFilter);
                    break;
            }
        }

        var realm = module.Realm;
        var environment = new DeclarativeEnvironment(module.Code.Environment, realm.GlobalEnvironment);
        module.Environment = environment;
        foreach (var entry in module.ImportEntries)
        {
            JsEngine.CountCurrentWork(1);
            var imported = module.GetImportedModule(entry.ModuleRequest);
            var slot = module.GetBindingSlot(entry.LocalName);
            if (entry.IsNamespace)
            {
                if (entry.ModuleRequest.Phase != ModulePhase.Source)
                {
                    ValidateOwnNamespaceExports(imported, entry.NamespaceNamesFilter);
                }

                environment.Slots[slot] = entry.NamespaceNamesFilter is { } filter
                    ? GetModuleNamespace(imported, entry.ModuleRequest.Phase, filter)
                    : GetModuleNamespaceOrSource(imported, entry.ModuleRequest.Phase);
                continue;
            }

            var resolution = imported.ResolveExport(entry.ImportName!);
            if (resolution is null || resolution == ResolvedBinding.Ambiguous)
                ThrowHelper.ThrowSyntaxError(GetResolutionError(entry.ImportName!, resolution, imported));

            environment.Slots[slot] = resolution switch
            {
                { FilteredNamespaceExport: { } export } => ((JsSourceTextModule)resolution.Module).GetFilteredNamespaceExport(export),
                { IsNamespace: true } => GetModuleNamespaceOrSource(resolution.Module, resolution.NamespacePhase),
                _ => new JsValue(new ImportBindingCell(resolution.Module, resolution.Module.GetBindingSlot(resolution.BindingName!))),
            };
        }

        // The function declarations are instantiated now: the other modules of a cycle can call them before this module runs
        var frame = new Frame(module.Code.Initialization, realm, environment, [])
        {
            Script = module,
        };

        JsInterpreter.Run(frame);
    }

    internal static string GetResolutionError(string name, ResolvedBinding? resolution, JsModule module)
    {
        var url = module.Url is null ? "the module" : "'" + module.Url + "'";
        return resolution is null
            ? "The requested module " + url + " does not provide an export named '" + name + "'"
            : "The requested module " + url + " contains conflicting star exports for name '" + name + "'";
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Evaluation
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>Evaluate()</summary>
    public static JsValue Evaluate(JsModule module)
    {
        if (module is JsSyntheticModule synthetic)
            return synthetic.EvaluateCore();

        var cyclic = (JsCyclicModule)module;
        if (cyclic.Status is not (JsModuleStatus.Linked or JsModuleStatus.EvaluatingAsync or JsModuleStatus.Evaluated))
            throw new InvalidOperationException("The module cannot be evaluated: its status is " + cyclic.Status);

        if (cyclic.Status is JsModuleStatus.EvaluatingAsync or JsModuleStatus.Evaluated)
        {
            cyclic = cyclic.CycleRoot ?? cyclic;
        }

        if (cyclic.TopLevelCapability is { } existing)
            return existing.Promise;

        var stack = new List<JsCyclicModule>();
        var capability = PromiseCapability.CreateIntrinsic(cyclic.Realm);
        cyclic.TopLevelCapability = capability;
        Exception? abort = null;
        try
        {
            InnerModuleEvaluation(cyclic, stack);
        }
        catch (JsException ex)
        {
            abort = null;
            SetEvaluationError(stack, ex.Value, ex.Location);
            capability.Reject(ex.Value);
            return capability.Promise;
        }
        catch (Exception ex) when (JsInterpreter.RecordAbort(ex, out abort))
        {
            throw new UnreachableException();
        }
        finally
        {
            if (abort is not null)
            {
                // A termination or a .NET exception: the modules being evaluated cannot complete, they are evaluated with an
                // error that describes it, and the exception goes to the host (not caught and rethrown: the evaluation of a
                // module can evaluate other modules, through the deferred namespaces)
                var error = JsInterpreter.CreateAbortError(cyclic.Realm, abort);
                SetEvaluationError(stack, error, location: null);
                capability.Reject(error);
            }
        }

        if (!cyclic.IsAsyncEvaluation)
        {
            capability.Resolve(default);
        }

        return capability.Promise;
    }

    private static void SetEvaluationError(List<JsCyclicModule> stack, JsValue error, JsSourceLocation? location)
    {
        foreach (var m in stack)
        {
            m.Status = JsModuleStatus.Evaluated;
            m.EvaluationError = error;
            m.EvaluationErrorLocation = location;
            m.HasEvaluationError = true;

            // An asynchronous dependency of the module that completes later finds the error of its strongly connected component
            m.CycleRoot ??= m;
        }
    }

    /// <summary>
    /// InnerModuleEvaluation(module, stack, index), without recursion: a chain of modules can be long. The modules of
    /// <paramref name="stack"/> are the ones whose strongly connected component is not evaluated yet.
    /// </summary>
    private static void InnerModuleEvaluation(JsCyclicModule root, List<JsCyclicModule> stack)
    {
        // A module evaluated as a dependency of another one
        if (root.Status is JsModuleStatus.EvaluatingAsync or JsModuleStatus.Evaluated)
        {
            if (root.HasEvaluationError)
                throw new JsException(root.EvaluationError);

            return;
        }

        var index = 0;
        var path = new Stack<ModuleVisit>();
        path.Push(StartVisit(root));
        while (path.TryPeek(out var visit))
        {
            JsEngine.CountCurrentWork(1);
            var cyclic = visit.Module;
            if (visit.NextRequiredModule < visit.RequiredModules.Count)
            {
                var required = visit.RequiredModules[visit.NextRequiredModule++];
                if (required is not JsCyclicModule requiredCyclic)
                {
                    var promise = (JsPromise)((JsSyntheticModule)required).EvaluateCore();
                    if (promise.State == PromiseState.Rejected)
                        throw new JsException(promise.Result);
                }
                else if (requiredCyclic.Status is JsModuleStatus.EvaluatingAsync or JsModuleStatus.Evaluated or JsModuleStatus.Evaluating)
                {
                    if (requiredCyclic.HasEvaluationError)
                        throw new JsException(requiredCyclic.EvaluationError);

                    CompleteRequiredModule(cyclic, requiredCyclic);
                }
                else
                {
                    path.Push(StartVisit(requiredCyclic));
                }

                continue;
            }

            if (cyclic.PendingAsyncDependencies > 0 || cyclic.HasTopLevelAwait)
            {
                cyclic.AsyncEvaluationOrder = ++cyclic.Realm.Engine.ModuleAsyncEvaluationCount;
                if (cyclic.PendingAsyncDependencies == 0)
                {
                    ExecuteAsyncModule((JsSourceTextModule)cyclic);
                }
            }
            else
            {
                ExecuteModule(cyclic);
            }

            if (cyclic.DfsAncestorIndex == cyclic.DfsIndex)
            {
                JsCyclicModule evaluated;
                do
                {
                    evaluated = stack[^1];
                    stack.RemoveAt(stack.Count - 1);
                    evaluated.Status = evaluated.IsAsyncEvaluation ? JsModuleStatus.EvaluatingAsync : JsModuleStatus.Evaluated;
                    evaluated.CycleRoot = cyclic;
                }
                while (evaluated != cyclic);
            }

            path.Pop();
            if (path.TryPeek(out var parent))
            {
                CompleteRequiredModule(parent.Module, cyclic);
            }
        }

        ModuleVisit StartVisit(JsCyclicModule module)
        {
            module.Status = JsModuleStatus.Evaluating;
            module.DfsIndex = index;
            module.DfsAncestorIndex = index;
            module.PendingAsyncDependencies = 0;
            index++;
            stack.Add(module);

            // The deferred modules are not evaluated, only their asynchronous dependencies (https://tc39.es/proposal-defer-import-eval/),
            // and the modules of the export defer declarations that provide the imported names are evaluated after the module
            // that re-exports them (https://tc39.es/proposal-deferred-reexports/)
            var evaluationList = new OrderedSet<JsModule>();
            var previouslyImportedNames = new PreviouslyImportedNames();
            BuildEvaluationList(evaluationList, module, module.RequestedModules, previouslyImportedNames, DeferredNamespaceHandling.GatherAsyncDependencies);
            return new ModuleVisit(module, evaluationList, previouslyImportedNames);
        }

        // The steps of InnerModuleEvaluation after the evaluation of a required module
        static void CompleteRequiredModule(JsCyclicModule module, JsCyclicModule required)
        {
            if (required.Status == JsModuleStatus.Evaluating)
            {
                module.DfsAncestorIndex = Math.Min(module.DfsAncestorIndex, required.DfsAncestorIndex);
            }
            else
            {
                required = required.CycleRoot!;
                if (required.HasEvaluationError)
                    throw new JsException(required.EvaluationError);
            }

            if (required.IsAsyncEvaluation)
            {
                module.PendingAsyncDependencies++;
                required.AsyncParentModules.Add(module);
            }
        }
    }

    /// <summary>
    /// BuildEvaluationList(evaluationList, referrer, moduleRequests, previouslyImportedNames, onDeferredNamespace): the
    /// modules to evaluate for the requests, in depth-first pre-order, and for the <c>export defer</c> declarations that
    /// provide the names they import. The asynchronous dependencies of the deferred modules are gathered, or the deferred
    /// requests are ignored, depending on <paramref name="onDeferredNamespace"/>.
    /// </summary>
    private static void BuildEvaluationList(OrderedSet<JsModule> evaluationList, JsCyclicModule referrer, List<ModuleRequest> moduleRequests, PreviouslyImportedNames previouslyImportedNames, DeferredNamespaceHandling onDeferredNamespace)
    {
        var path = new Stack<RequestList>();
        path.Push(new RequestList(referrer, moduleRequests));
        while (path.TryPeek(out var list))
        {
            if (!list.TryGetNext(out var request))
            {
                path.Pop();
                continue;
            }

            if (request.Phase == ModulePhase.Source || (request.Phase == ModulePhase.Defer && onDeferredNamespace == DeferredNamespaceHandling.Ignore))
                continue;

            var required = list.Referrer.GetImportedModule(request);
            if (request.Phase == ModulePhase.Defer)
            {
                // The names requested while gathering the asynchronous dependencies are recorded in a copy: a later request
                // with the evaluation phase for the same names must still add their modules to the list
                GatherAsynchronousTransitiveDependencies(evaluationList, required, previouslyImportedNames.Copy());
            }
            else
            {
                evaluationList.Add(required);
            }

            if (required is not JsCyclicModule requiredCyclic)
                continue;

            previouslyImportedNames.TryAdd(requiredCyclic);
            if (onDeferredNamespace == DeferredNamespaceHandling.GatherAsyncDependencies && request.ImportedNames.Namespace is not { Count: 0 })
            {
                // The export defer declarations reached through a namespace object are evaluated on access: only their
                // asynchronous dependencies are evaluated now
                var namespaceRequests = GetNewOptionalIndirectExportsModuleRequests(requiredCyclic, NameSet.Empty, request.ImportedNames.Namespace, previouslyImportedNames);
                if (namespaceRequests.Count > 0)
                {
                    GatherAsynchronousTransitiveDependenciesForRequests(evaluationList, requiredCyclic, namespaceRequests, [], previouslyImportedNames.Copy());
                }
            }

            var optionalRequests = GetNewOptionalIndirectExportsModuleRequests(requiredCyclic, request.ImportedNames.Direct, NameSet.Empty, previouslyImportedNames);
            if (optionalRequests.Count > 0)
            {
                path.Push(new RequestList(requiredCyclic, optionalRequests));
            }
        }
    }

    /// <summary>
    /// GetNewOptionalIndirectExportsModuleRequests(module, importedNames, previouslyImportedNames): the requests of the
    /// <c>export defer</c> declarations for the names (imported directly and through a namespace) that were not already
    /// requested from the module, which are recorded.
    /// </summary>
    private static List<ModuleRequest> GetNewOptionalIndirectExportsModuleRequests(JsCyclicModule module, NameSet? directNames, NameSet? namespaceNames, PreviouslyImportedNames previouslyImportedNames)
    {
        previouslyImportedNames.TryAdd(module);

        // The names requested from a module without optional entries are not used: its exports are validated by its own
        // InitializeEnvironment
        if (module.OptionalIndirectExportEntries.Count == 0)
            return [];

        var previous = previouslyImportedNames.Get(module);
        var newDirect = ImportedNames.Exclude(directNames, previous.Direct);
        var newNamespace = ImportedNames.Exclude(namespaceNames, previous.Namespace);
        previous.Add(newDirect, newNamespace);
        return module.GetOptionalIndirectExportsModuleRequests(ImportedNames.Merge(newDirect, newNamespace));
    }

    /// <summary>
    /// GatherAsynchronousTransitiveDependencies(module, [seen], [previouslyImportedNames]): adds to
    /// <paramref name="result"/> the modules with a top-level await that a deferred module depends on, including through
    /// the export defer declarations that it uses.
    /// </summary>
    private static void GatherAsynchronousTransitiveDependencies(OrderedSet<JsModule> result, JsModule module, PreviouslyImportedNames previouslyImportedNames)
    {
        var seen = new HashSet<JsModule>();
        if (GetModuleToGather(result, module, seen) is { } cyclic)
        {
            GatherAsynchronousTransitiveDependenciesForRequests(result, cyclic, cyclic.RequestedModules, seen, previouslyImportedNames);
        }
    }

    /// <summary>
    /// The first steps of GatherAsynchronousTransitiveDependencies: adds a module with a top-level await to the result, or
    /// returns the module when the dependencies of its requests must be gathered.
    /// </summary>
    private static JsCyclicModule? GetModuleToGather(OrderedSet<JsModule> result, JsModule module, HashSet<JsModule> seen)
    {
        if (!seen.Add(module) || module is not JsCyclicModule cyclic || cyclic.Status == JsModuleStatus.Evaluating || IsModuleSccEvaluated(cyclic))
            return null;

        if (cyclic.HasTopLevelAwait)
        {
            result.Add(cyclic);
            return null;
        }

        return cyclic;
    }

    /// <summary>GatherAsynchronousTransitiveDependenciesForRequests(referrer, moduleRequests, seen, previouslyImportedNames)</summary>
    private static void GatherAsynchronousTransitiveDependenciesForRequests(OrderedSet<JsModule> result, JsCyclicModule referrer, List<ModuleRequest> moduleRequests, HashSet<JsModule> seen, PreviouslyImportedNames previouslyImportedNames)
    {
        // The optional requests of a requested module are processed after its own requests: they are computed at this time
        var path = new Stack<(RequestList? Requests, JsCyclicModule? OptionalRequestsModule, ImportedNames? ImportedNames)>();
        path.Push((new RequestList(referrer, moduleRequests), null, null));
        while (path.TryPeek(out var current))
        {
            if (current.Requests is not { } list)
            {
                path.Pop();
                var optionalRequests = GetNewOptionalIndirectExportsModuleRequests(current.OptionalRequestsModule!, current.ImportedNames!.Direct, current.ImportedNames.Namespace, previouslyImportedNames);
                if (optionalRequests.Count > 0)
                {
                    path.Push((new RequestList(current.OptionalRequestsModule!, optionalRequests), null, null));
                }

                continue;
            }

            if (!list.TryGetNext(out var request))
            {
                path.Pop();
                continue;
            }

            if (request.Phase == ModulePhase.Source)
                continue;

            var required = list.Referrer.GetImportedModule(request);
            if (required is JsCyclicModule requiredCyclic)
            {
                path.Push((null, requiredCyclic, request.ImportedNames));
            }

            if (GetModuleToGather(result, required, seen) is { } cyclic)
            {
                path.Push((new RequestList(cyclic, cyclic.RequestedModules), null, null));
            }
        }
    }

    /// <summary>IsModuleSCCEvaluated(module): whether the whole strongly connected component of the module is evaluated.</summary>
    private static bool IsModuleSccEvaluated(JsCyclicModule module) => (module.CycleRoot ?? module).Status == JsModuleStatus.Evaluated;

    /// <summary>
    /// ReadyForSyncExecution(module, importedNames, onDeferredNamespace, [seen]): whether a module, and the export defer
    /// declarations that provide <paramref name="importedNames"/> (null for all of them), can be evaluated synchronously.
    /// </summary>
    private static bool ReadyForSyncExecution(JsModule module, NameSet? importedNames, DeferredNamespaceHandling onDeferredNamespace)
    {
        if (module is not JsCyclicModule root)
            return true;

        // A module is not ready when one of its dependencies is not: the traversal stops at the first one
        var path = new Stack<ReadinessCheck>();
        path.Push(new ReadinessCheck(root, importedNames, onDeferredNamespace, new PreviouslyImportedNames()));
        while (path.TryPeek(out var check))
        {
            var cyclic = check.Module;
            if (check.Requests is null)
            {
                check.Requests = new RequestList(cyclic, []);
                if (check.Seen.TryAdd(cyclic) && !IsModuleSccEvaluated(cyclic))
                {
                    if (cyclic.Status is JsModuleStatus.Evaluating or JsModuleStatus.EvaluatingAsync || cyclic.HasTopLevelAwait)
                        return false;

                    check.Requests = new RequestList(cyclic, cyclic.RequestedModules);
                    check.SeenByRequests = check.OnDeferredNamespace == DeferredNamespaceHandling.GatherAsyncDependencies ? check.Seen : new PreviouslyImportedNames();
                }
            }

            if (check.Requests.TryGetNext(out var request))
            {
                if (request.Phase != ModulePhase.Source && cyclic.GetImportedModule(request) is JsCyclicModule required)
                {
                    path.Push(new ReadinessCheck(required, request.ImportedNames.All, DeferredNamespaceHandling.GatherAsyncDependencies, check.SeenByRequests!));
                }

                continue;
            }

            check.OptionalRequests ??= new RequestList(cyclic, GetNewOptionalIndirectExportsModuleRequests(cyclic, check.ImportedNames, NameSet.Empty, check.Seen));
            if (!check.OptionalRequests.TryGetNext(out request))
            {
                path.Pop();
                continue;
            }

            if (request.Phase == ModulePhase.Evaluation)
            {
                if (cyclic.GetImportedModule(request) is JsCyclicModule required)
                {
                    path.Push(new ReadinessCheck(required, request.ImportedNames.All, check.OnDeferredNamespace, check.Seen));
                }

                continue;
            }

            var asyncDependencies = new OrderedSet<JsModule>();
            if (check.OnDeferredNamespace == DeferredNamespaceHandling.GatherAsyncDependencies)
            {
                GatherAsynchronousTransitiveDependenciesForRequests(asyncDependencies, cyclic, [request], [], check.Seen.Copy());
            }
            else
            {
                GatherAsynchronousTransitiveDependencies(asyncDependencies, cyclic.GetImportedModule(request), new PreviouslyImportedNames());
            }

            if (asyncDependencies.Count > 0)
                return false;
        }

        return true;
    }

    /// <summary>A call of ReadyForSyncExecution, whose requests are checked one by one (without recursion: a chain of modules can be long).</summary>
    private sealed class ReadinessCheck(JsCyclicModule module, NameSet? importedNames, DeferredNamespaceHandling onDeferredNamespace, PreviouslyImportedNames seen)
    {
        public JsCyclicModule Module { get; } = module;

        public NameSet? ImportedNames { get; } = importedNames;

        public DeferredNamespaceHandling OnDeferredNamespace { get; } = onDeferredNamespace;

        public PreviouslyImportedNames Seen { get; } = seen;

        public PreviouslyImportedNames? SeenByRequests { get; set; }

        public RequestList? Requests { get; set; }

        public RequestList? OptionalRequests { get; set; }
    }

    /// <summary>
    /// EvaluateModuleSync(module, [importedNames]): evaluates a module synchronously (the module of a deferred namespace on
    /// access, or of an export defer declaration), with the export defer declarations that provide the direct imported names.
    /// </summary>
    public static void EvaluateModuleSync(JsModule module, ImportedNames? importedNames = null)
    {
        // The code of a module can access the namespace of another deferred module, which is evaluated by a nested call
        module.Realm.Engine.CheckCallDepth();
        importedNames ??= ImportedNames.Empty();
        if (!ReadyForSyncExecution(module, importedNames.All, DeferredNamespaceHandling.Ignore))
            ThrowHelper.ThrowTypeError("The deferred module '" + module.Url + "' cannot be evaluated synchronously: it or one of its dependencies is being evaluated or has a top-level await");

        var evaluationList = new OrderedSet<JsModule>();
        evaluationList.Add(module);
        if (module is JsCyclicModule cyclic)
        {
            var previouslyImportedNames = new PreviouslyImportedNames();
            previouslyImportedNames.TryAdd(cyclic);
            var optionalRequests = GetNewOptionalIndirectExportsModuleRequests(cyclic, importedNames.Direct, NameSet.Empty, previouslyImportedNames);
            BuildEvaluationList(evaluationList, cyclic, optionalRequests, previouslyImportedNames, DeferredNamespaceHandling.Ignore);
        }

        foreach (var moduleToEvaluate in evaluationList)
        {
            var promise = (JsPromise)Evaluate(moduleToEvaluate).Cell!;
            if (promise.State == PromiseState.Rejected)
            {
                if (!promise.IsHandled)
                {
                    JsEngine.Current!.TrackPromiseRejection(promise, JsPromiseRejectionOperation.Handle);
                }

                promise.IsHandled = true;
                throw new JsException(promise.Result);
            }
        }
    }

    /// <summary>
    /// EnsureDeferredExportEvaluated(module, exportName, seen): evaluates the <c>export defer</c> declaration that provides
    /// an export of a namespace object, on access (https://tc39.es/proposal-deferred-reexports/).
    /// </summary>
    public static void EnsureDeferredExportEvaluated(JsSourceTextModule module, string exportName)
    {
        if (!module.MayExportDeferredBindings())
            return;

        var names = new NameSet([exportName]);
        var seen = new HashSet<JsModule> { module };
        var path = new Stack<RequestList>();
        path.Push(new RequestList(module, module.GetOptionalIndirectExportsModuleRequests(names)));
        while (path.TryPeek(out var list))
        {
            if (!list.TryGetNext(out var request))
            {
                path.Pop();
                continue;
            }

            if (request.Phase != ModulePhase.Evaluation)
                continue;

            var requested = list.Referrer.GetImportedModule(request);
            if (!request.IsStarExport)
            {
                EvaluateModuleSync(requested, request.ImportedNames);
            }
            else if (requested is JsSourceTextModule { OptionalIndirectExportEntries.Count: > 0 } requestedModule && seen.Add(requestedModule))
            {
                path.Push(new RequestList(requestedModule, requestedModule.GetOptionalIndirectExportsModuleRequests(names)));
            }
        }
    }

    /// <summary>ExecuteModule() without a capability: runs the body of a module that has no top-level await, or the evaluation steps of a host-defined module.</summary>
    private static void ExecuteModule(JsCyclicModule cyclic)
    {
        if (cyclic is not JsSourceTextModule module)
        {
            ((JsHostDefinedModule)cyclic).ExecuteModule();
            return;
        }

        var frame = new Frame(module.Code.Body, module.Realm, module.Environment!, [])
        {
            Script = module,
        };

        JsInterpreter.RunWithDepth(module.Realm.Engine, frame);
    }

    /// <summary>ExecuteAsyncModule(module)</summary>
    private static void ExecuteAsyncModule(JsSourceTextModule module)
    {
        var capability = PromiseCapability.CreateIntrinsic(module.Realm);
        JsPromise.PerformPromiseThen(
            (JsPromise)capability.Promise,
            static (state, _) => AsyncModuleExecutionFulfilled((JsCyclicModule)state!),
            static (state, error) => AsyncModuleExecutionRejected((JsCyclicModule)state!, error),
            module);

        var frame = new Frame(module.Code.Body, module.Realm, module.Environment!, [])
        {
            Script = module,
        };

        JsInterpreter.StartAsyncBlock(frame, capability, module);
    }

    /// <summary>
    /// GatherAvailableAncestors(module, execList): the modules that were only waiting for <paramref name="module"/>, in any
    /// order (the caller sorts them).
    /// </summary>
    private static List<JsCyclicModule> GatherAvailableAncestors(JsCyclicModule module)
    {
        var execList = new List<JsCyclicModule>();
        var completed = new Stack<JsCyclicModule>();
        completed.Push(module);
        while (completed.TryPop(out var current))
        {
            foreach (var parent in current.AsyncParentModules)
            {
                // A module of the list has no pending dependency: it is not added twice
                if (parent.PendingAsyncDependencies == 0 || parent.CycleRoot!.HasEvaluationError)
                    continue;

                parent.PendingAsyncDependencies--;
                if (parent.PendingAsyncDependencies == 0)
                {
                    execList.Add(parent);
                    if (!parent.HasTopLevelAwait)
                    {
                        completed.Push(parent);
                    }
                }
            }
        }

        return execList;
    }

    /// <summary>AsyncModuleExecutionFulfilled(module)</summary>
    private static void AsyncModuleExecutionFulfilled(JsCyclicModule module)
    {
        if (module.Status == JsModuleStatus.Evaluated)
            return;

        module.AsyncEvaluationOrder = -1;
        module.Status = JsModuleStatus.Evaluated;
        module.TopLevelCapability?.Resolve(default);

        var execList = GatherAvailableAncestors(module);
        execList.Sort(static (a, b) => a.AsyncEvaluationOrder.CompareTo(b.AsyncEvaluationOrder));
        for (var i = 0; i < execList.Count; i++)
        {
            var m = execList[i];
            if (m.Status == JsModuleStatus.Evaluated)
                continue;

            try
            {
                if (m.HasTopLevelAwait)
                {
                    ExecuteAsyncModule((JsSourceTextModule)m);
                    continue;
                }

                ExecuteModule(m);
            }
            catch (JsException ex) when (!m.HasTopLevelAwait)
            {
                AsyncModuleExecutionRejected(m, ex.Value);
                continue;
            }
            catch (Exception ex) when (ex is not JsException)
            {
                // A termination or a .NET exception: the modules that were ready to run will not run
                var error = JsInterpreter.CreateAbortError(m.Realm, ex);
                for (var j = i; j < execList.Count; j++)
                {
                    AsyncModuleExecutionRejected(execList[j], error);
                }

                throw;
            }

            m.AsyncEvaluationOrder = -1;
            m.Status = JsModuleStatus.Evaluated;
            m.TopLevelCapability?.Resolve(default);
        }
    }

    /// <summary>AsyncModuleExecutionRejected(module, error)</summary>
    internal static void AsyncModuleExecutionRejected(JsCyclicModule module, JsValue error)
    {
        // The modules that depend on the module are rejected in depth-first order
        var modules = new Stack<JsCyclicModule>();
        modules.Push(module);
        while (modules.TryPop(out var current))
        {
            if (current.Status == JsModuleStatus.Evaluated)
                continue;

            current.EvaluationError = error;
            current.HasEvaluationError = true;
            current.Status = JsModuleStatus.Evaluated;
            current.AsyncEvaluationOrder = -1;

            // The promise of the module is rejected before the ones of the modules that depend on it
            current.TopLevelCapability?.Reject(error);
            for (var i = current.AsyncParentModules.Count - 1; i >= 0; i--)
            {
                modules.Push(current.AsyncParentModules[i]);
            }
        }
    }

    // ------------------------------------------------------------------------------------------------------------------
    // Namespaces, import() and import.meta
    // ------------------------------------------------------------------------------------------------------------------

    /// <summary>The value of a namespace import (GetModuleNamespace) or of a source phase import (GetModuleSource).</summary>
    public static JsValue GetModuleNamespaceOrSource(JsModule module, ModulePhase phase, ErrorType missingSourceError = ErrorType.SyntaxError) => phase == ModulePhase.Source ? GetModuleSource(module, missingSourceError) : GetModuleNamespace(module, phase, importedNames: null);

    /// <summary>
    /// The [[ModuleSource]] of a module (e.g. a WebAssembly.Module), set by the host. The source of a JavaScript module or of a
    /// JSON module is not available: a SyntaxError is thrown (a ReferenceError for the [[Get]] of a namespace object).
    /// </summary>
    public static JsValue GetModuleSource(JsModule module, ErrorType missingSourceError = ErrorType.SyntaxError)
    {
        if (module.ModuleSource is { } moduleSource)
            return moduleSource;

        var url = module.Url is null ? "the module" : "the module '" + module.Url + "'";
        throw ThrowHelper.CreateException(missingSourceError, "The source phase import of " + url + " is not supported: it has no source representation");
    }

    /// <summary>
    /// GetModuleNamespace(module, phase, importedNames): the namespace object of the module, or a filtered namespace with
    /// some of its exports (https://tc39.es/proposal-deferred-reexports/), which is a new object for each call.
    /// </summary>
    public static JsObject GetModuleNamespace(JsModule module, ModulePhase phase = ModulePhase.Evaluation, NameSet? importedNames = null)
    {
        var deferred = phase == ModulePhase.Defer;
        if (importedNames is null && (deferred ? module.DeferredNamespace : module.Namespace) is { } existing)
            return existing;

        var exports = new List<(string Name, ResolvedBinding Binding)>();
        foreach (var name in module.GetExportedNames())
        {
            // A deferred namespace is not a thenable
            if (!ImportedNames.Contains(importedNames, name) || (deferred && name == "then"))
                continue;

            var resolution = module.ResolveExport(name);
            if (resolution is not null && resolution != ResolvedBinding.Ambiguous)
            {
                exports.Add((name, resolution));
            }
        }

        var ns = new ModuleNamespaceObject(module, exports, deferred);
        if (importedNames is null)
        {
            if (deferred)
            {
                module.DeferredNamespace = ns;
            }
            else
            {
                module.Namespace = ns;
            }
        }

        return ns;
    }

    /// <summary>EvaluateImportCall: the promise of <c>import(specifier, options)</c> or <c>import.defer(specifier, options)</c>.</summary>
    public static JsValue EvaluateImportCall(JsRealm realm, IScriptOrModule? referrer, JsValue specifier, JsValue options, ModulePhase phase = ModulePhase.Evaluation)
    {
        var capability = PromiseCapability.CreateIntrinsic(realm);
        ModuleRequest request;
        try
        {
            var specifierString = JsOperations.ToString(specifier);
            var attributes = new List<KeyValuePair<string, string>>();
            if (!options.IsUndefined)
            {
                if (options.TryGetObject() is not { } optionsObject)
                    return Reject(capability, realm, "The second argument of import() must be an object");

                var attributesValue = optionsObject.Get(WithKey);
                if (!attributesValue.IsUndefined)
                {
                    if (attributesValue.TryGetObject() is not { } attributesObject)
                        return Reject(capability, realm, "The 'with' option of import() must be an object");

                    foreach (var key in PropertyOperations.EnumerableOwnProperties(attributesObject, EnumerableOwnPropertiesKind.Key))
                    {
                        var value = attributesObject.Get(new PropertyKey(key.AsString()));
                        if (!value.IsString)
                            return Reject(capability, realm, "The value of the import attribute '" + key.AsString() + "' must be a string");

                        attributes.Add(new(key.AsString(), value.AsString()));
                    }
                }
            }

            if (!AllImportAttributesSupported(attributes))
                return Reject(capability, realm, "Unsupported import attribute");

            // The exports option lists the names of a filtered namespace (https://tc39.es/proposal-deferred-reexports/)
            NameSet? importedNames = null;
            if (options.TryGetObject() is { } optionsObj && optionsObj.Get(ExportsKey) is { IsUndefined: false } exports)
            {
                if (!exports.IsObject)
                    return Reject(capability, realm, "The 'exports' option of import() must be an iterable object");

                importedNames = new NameSet();
                var iterator = IteratorOperations.GetIterator(exports);
                while (IteratorOperations.IteratorStepValue(iterator, out var next))
                {
                    if (!next.IsString)
                    {
                        var error = realm.CreateError(ErrorType.TypeError, "The names of the 'exports' option of import() must be strings");
                        IteratorOperations.IteratorCloseOnThrow(iterator);
                        capability.Reject(error);
                        return capability.Promise;
                    }

                    importedNames.Add(next.AsString());
                }
            }

            request = ModuleRequest.Create(specifierString, attributes, phase, new ImportedNames(NameSet.Empty, importedNames));
        }
        catch (JsException ex)
        {
            capability.Reject(ex.Value);
            return capability.Promise;
        }

        HostLoadImportedModule(referrer?.Realm ?? realm, realm, referrer, request, hostDefined: null, new DynamicImportPayload(capability, phase));
        return capability.Promise;
    }

    private static JsValue Reject(PromiseCapability capability, JsRealm realm, string message)
    {
        capability.Reject(realm.CreateError(ErrorType.TypeError, message));
        return capability.Promise;
    }

    /// <summary>ContinueDynamicImport(payload, moduleCompletion, importedNames)</summary>
    private static void ContinueDynamicImport(DynamicImportPayload payload, JsModule? module, JsValue error, NameSet? importedNames)
    {
        var capability = payload.Capability;
        if (module is null)
        {
            capability.Reject(error);
            return;
        }

        // import.source(): the module is not linked nor evaluated, and its dependencies are not loaded
        if (payload.Phase == ModulePhase.Source)
        {
            try
            {
                capability.Resolve(GetModuleSource(module));
            }
            catch (JsException ex)
            {
                capability.Reject(ex.Value);
            }

            return;
        }

        var loadPromise = (JsPromise)LoadRequestedModules(module, hostDefined: null, importedNames).Cell!;
        JsPromise.PerformPromiseThen(loadPromise, static (state, _) => LinkAndEvaluate((DynamicImportState)state!), static (state, reason) => ((DynamicImportState)state!).Capability.Reject(reason), new DynamicImportState(capability, module, payload.Phase, importedNames));
    }

    private static void LinkAndEvaluate(DynamicImportState state)
    {
        var module = state.Module;
        try
        {
            Link(module, state.ImportedNames);
        }
        catch (JsException ex)
        {
            state.Capability.Reject(ex.Value);
            return;
        }

        // The names of a filtered namespace must be exported
        if (state.ImportedNames is { } importedNames)
        {
            foreach (var name in importedNames)
            {
                var resolution = module.ResolveExport(name);
                if (resolution is null || resolution == ResolvedBinding.Ambiguous)
                {
                    state.Capability.Reject(module.Realm.CreateError(ErrorType.ReferenceError, GetResolutionError(name, resolution, module)));
                    return;
                }
            }
        }

        // import.defer(): only the asynchronous dependencies are evaluated. The export defer declarations are evaluated on
        // access to the namespace, only their asynchronous dependencies are evaluated now
        var evaluationList = new OrderedSet<JsModule>();
        if (state.Phase == ModulePhase.Defer)
        {
            GatherAsynchronousTransitiveDependencies(evaluationList, module, new PreviouslyImportedNames());
        }
        else
        {
            evaluationList.Add(module);
        }

        if (module is JsCyclicModule cyclic)
        {
            var optionalRequests = cyclic.GetOptionalIndirectExportsModuleRequests(state.ImportedNames);
            GatherAsynchronousTransitiveDependenciesForRequests(evaluationList, cyclic, optionalRequests, [], new PreviouslyImportedNames());
        }

        if (evaluationList.Count == 0)
        {
            state.Capability.Resolve(GetModuleNamespace(module, state.Phase, state.ImportedNames));
            return;
        }

        JsPromise evaluatePromise;
        if (evaluationList.Count == 1)
        {
            evaluatePromise = (JsPromise)Evaluate(evaluationList[0]).Cell!;
        }
        else
        {
            // SafePerformPromiseAll of the promises of the evaluations
            var all = PromiseCapability.CreateIntrinsic(module.Realm);
            var allState = new PromiseAllState(all, evaluationList.Count);
            foreach (var dependency in evaluationList)
            {
                JsPromise.PerformPromiseThen(
                    (JsPromise)Evaluate(dependency).Cell!,
                    static (s, _) =>
                    {
                        var promiseAll = (PromiseAllState)s!;
                        if (--promiseAll.Remaining == 0)
                        {
                            promiseAll.Capability.Resolve(default);
                        }
                    },
                    static (s, reason) => ((PromiseAllState)s!).Capability.Reject(reason),
                    allState);
            }

            evaluatePromise = (JsPromise)all.Promise;
        }

        JsPromise.PerformPromiseThen(
            evaluatePromise,
            static (s, _) =>
            {
                var importState = (DynamicImportState)s!;
                importState.Capability.Resolve(GetModuleNamespace(importState.Module, importState.Phase, importState.ImportedNames));
            },
            static (s, reason) => ((DynamicImportState)s!).Capability.Reject(reason),
            state);
    }

    private sealed record DynamicImportState(PromiseCapability Capability, JsModule Module, ModulePhase Phase, NameSet? ImportedNames);

    private sealed class PromiseAllState(PromiseCapability capability, int remaining)
    {
        public PromiseCapability Capability { get; } = capability;

        public int Remaining { get; set; } = remaining;
    }

    /// <summary>The import.meta object of a module (created on first use).</summary>
    public static JsObject GetImportMeta(JsSourceTextModule module)
    {
        if (module.ImportMeta is { } existing)
            return existing;

        var importMeta = new JsObject(prototype: null);
        module.ImportMeta = importMeta;
        module.Realm.Engine.Options.ModuleLoader?.InitializeImportMeta(module, importMeta);
        return importMeta;
    }
}
