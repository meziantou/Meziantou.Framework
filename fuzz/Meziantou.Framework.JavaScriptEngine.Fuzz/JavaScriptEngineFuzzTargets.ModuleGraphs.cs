using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The algorithms of the module graphs do not recurse, and they keep the resolved exports: the loading, the resolution of
/// the exports and the evaluation order are the same as those of the recursive algorithms of the specification.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int ModuleGraphMaxDeclarationCount = 24;
    private static readonly string[] ModuleGraphNames = ["a", "b", "c", "default"];

    // The first byte is the number of modules; then each declaration has 3 bytes: the module that has it, its kind with the
    // name it exports, and the module it requests with the name it imports
    [FuzzTarget("javascript-module-graph", MaxLength = 1 + (ModuleGraphMaxDeclarationCount * 3))]
    [FuzzSeedSource(nameof(GetModuleGraphSeeds))]
    internal static void ModuleGraph(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
            return;

        var graph = SpecificationModuleGraph.Parse(data);
        CheckModuleGraph(graph, completesDuringCall: true);
        CheckModuleGraph(graph, completesDuringCall: false);
    }

    private static void CheckModuleGraph(SpecificationModuleGraph graph, bool completesDuringCall)
    {
        var loader = new GraphModuleLoader(graph, completesDuringCall);
        using var engine = CreateEngine(loader, options: completesDuringCall ? new() { CompilationThreshold = 1 } : new() { EnableCompilation = false });
        var realm = engine.CreateRealm();
        realm.Execute("globalThis.order = [];");
        var main = loader.GetModule(realm, "m0");
        main.LoadRequestedModules();
        loader.CompleteRequests();
        engine.RunJobs();

        // The module of an export * from declaration is also requested for the names imported through it, possibly before the
        // next declaration, and twice when the first request is not completed (https://tc39.es/proposal-deferred-reexports/)
        var expectedRequests = graph.GetLoadRequests();
        var requests = graph.HasStarExports ? loader.Log.Distinct(StringComparer.Ordinal).ToList() : loader.Log.ToList();
        if (!completesDuringCall || graph.HasStarExports)
        {
            expectedRequests.Sort(StringComparer.Ordinal);
            requests.Sort(StringComparer.Ordinal);
        }

        FuzzAssert.Equal(string.Join(',', expectedRequests), string.Join(',', requests), "The modules are not requested as the specification does");

        string? error = null;
        try
        {
            main.Link();
        }
        catch (JsException exception)
        {
            error = exception.Message;
        }

        FuzzAssert.Equal(graph.CanLink(), error is null, "The specification does not give the same result of the linking: " + error);
        if (error is not null)
        {
            FuzzAssert.True(error.StartsWith("SyntaxError", StringComparison.Ordinal), "The error of the linking is not a SyntaxError: " + error);
            FuzzAssert.Equal(JsModuleStatus.Unlinked, main.Status, "The status of the module is not restored when the linking fails");
            return;
        }

        main.Evaluate();
        engine.RunJobs();
        FuzzAssert.False(main.HasEvaluationError, "The evaluation failed");

        // For the same reason, the module of an export * from declaration can be evaluated earlier in a cycle
        var expectedOrder = graph.GetEvaluationOrder();
        var order = realm.Execute("order.join()").AsString().Split(',').ToList();
        if (graph.HasStarExports)
        {
            expectedOrder.Sort(StringComparer.Ordinal);
            order.Sort(StringComparer.Ordinal);
        }

        FuzzAssert.Equal(string.Join(',', expectedOrder), string.Join(',', order), "The modules are not evaluated once each, in depth-first post-order");

        // The names of each namespace object, read twice (the bindings are cached), and their values
        foreach (var (name, module) in loader.Modules)
        {
            using (engine.Enter())
            {
                realm.GlobalObject.SetProperty("ns_" + name, module.GetNamespace());
            }
        }

        // The same accesses, which have an inline cache, read all the namespaces
        realm.Execute("const readExports = ns => ({ a: ns.a, b: ns.b, c: ns.c, default: ns.default });");
        foreach (var (name, _) in loader.Modules)
        {
            var index = int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture);
            var expected = graph.DescribeNamespace(index);
            for (var i = 0; i < 2; i++)
            {
                var actual = realm.Execute($$"""
                    Reflect.ownKeys(ns_{{name}}).filter(key => typeof key === 'string').map(key => {
                      const value = ns_{{name}}[key];
                      if (readExports(ns_{{name}})[key] !== value) return key + ' is different when it is read by a cached access';
                      return key + '=' + (typeof value === 'string' ? value : Object.keys(globalThis).find(global => global.startsWith('ns_') && globalThis[global] === value));
                    }).join()
                    """).AsString();
                FuzzAssert.Equal(expected, actual, "The specification does not give the same exports of the module " + name);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetModuleGraphSeeds()
    {
        const byte Local = 0;
        const byte Named = 1;
        const byte Star = 2;
        const byte Namespace = 3;
        const byte Import = 4;

        static byte[] Create(byte count, params (byte Module, byte Kind, byte Name, byte Target, byte ImportName)[] declarations)
            => [(byte)(count - 1), .. declarations.SelectMany(d => (byte[])[d.Module, (byte)(d.Kind + (d.Name * 5)), (byte)(d.Target + (d.ImportName * 8))])];

        yield return ("named-chain", Create(4, (0, Named, 0, 1, 1), (1, Named, 1, 2, 2), (2, Import, 2, 3, 3), (3, Local, 3, 0, 0)));
        yield return ("star-chain", Create(4, (0, Star, 0, 1, 0), (1, Star, 0, 2, 0), (2, Star, 0, 3, 0), (3, Local, 0, 0, 0), (3, Local, 3, 0, 0)));
        yield return ("star-cycle", Create(3, (0, Star, 0, 1, 0), (1, Star, 0, 2, 0), (2, Star, 0, 0, 0), (0, Local, 0, 0, 0), (1, Local, 1, 0, 0), (2, Local, 2, 0, 0)));
        yield return ("ambiguous", Create(4, (0, Star, 0, 1, 0), (0, Star, 0, 2, 0), (1, Local, 0, 0, 0), (2, Local, 0, 0, 0), (2, Star, 0, 3, 0), (3, Local, 1, 0, 0)));
        yield return ("same-binding-twice", Create(4, (0, Star, 0, 1, 0), (0, Star, 0, 2, 0), (1, Named, 0, 3, 0), (2, Star, 0, 3, 0), (3, Local, 0, 0, 0)));
        yield return ("circular-name", Create(2, (0, Named, 0, 1, 0), (1, Named, 0, 0, 0)));
        yield return ("circular-name-with-star", Create(3, (0, Named, 0, 1, 0), (1, Star, 0, 0, 0), (1, Star, 0, 2, 0), (2, Local, 0, 0, 0)));
        yield return ("ambiguous-in-cycle", Create(5, (0, Star, 0, 1, 0), (0, Star, 0, 3, 0), (1, Star, 0, 0, 0), (1, Star, 0, 4, 0), (3, Local, 0, 0, 0), (4, Local, 0, 0, 0)));
        yield return ("namespace", Create(3, (0, Namespace, 0, 1, 0), (0, Star, 0, 2, 0), (1, Namespace, 1, 0, 0), (2, Namespace, 1, 1, 0)));
        yield return ("star-of-own-namespace", Create(3, (0, Namespace, 1, 0, 0), (0, Import, 3, 1, 3), (1, Namespace, 0, 1, 0), (1, Import, 2, 0, 0), (0, Named, 0, 2, 1), (1, Star, 0, 2, 0)));
        yield return ("missing", Create(2, (0, Named, 0, 1, 1), (1, Local, 0, 0, 0)));
    }

    /// <summary>The recursive algorithms of the specification (https://tc39.es/ecma262/#sec-source-text-module-records).</summary>
    private sealed class SpecificationModuleGraph
    {
        private enum DeclarationKind
        {
            Local,
            Named,
            Star,
            Namespace,
            Import,
        }

        private sealed record Declaration(DeclarationKind Kind, string Name, int Target, string ImportName);

        // The binding of a module, or its namespace object when the name is null; Ambiguous has no module
        private sealed record Resolution(int Module, string? Name);

        private static readonly Resolution Ambiguous = new(-1, Name: null);

        private readonly List<Declaration>[] _modules;

        private SpecificationModuleGraph(int count)
        {
            _modules = new List<Declaration>[count];
            for (var i = 0; i < count; i++)
            {
                _modules[i] = [];
            }
        }

        public bool HasStarExports => _modules.Any(module => module.Exists(d => d.Kind is DeclarationKind.Star));

        public static SpecificationModuleGraph Parse(ReadOnlySpan<byte> data)
        {
            var graph = new SpecificationModuleGraph(1 + (data[0] % 8));
            for (var i = 1; i + 2 < data.Length; i += 3)
            {
                var module = graph._modules[data[i] % graph._modules.Length];
                var kind = (DeclarationKind)(data[i + 1] % 5);
                var name = ModuleGraphNames[data[i + 1] / 5 % ModuleGraphNames.Length];

                // A module exports a name once
                if (kind is DeclarationKind.Star || !module.Exists(d => d.Kind is not DeclarationKind.Star && d.Name == name))
                {
                    module.Add(new Declaration(kind, name, data[i + 2] % 8 % graph._modules.Length, ModuleGraphNames[data[i + 2] / 8 % ModuleGraphNames.Length]));
                }
            }

            return graph;
        }

        public string GetSource(int module)
        {
            var source = new StringBuilder();
            source.Append(CultureInfo.InvariantCulture, $"order.push('m{module}');\n");
            for (var i = 0; i < _modules[module].Count; i++)
            {
                var declaration = _modules[module][i];
                source.Append(declaration.Kind switch
                {
                    DeclarationKind.Local => $"const local{i} = 'm{module}.{declaration.Name}'; export {{ local{i} as {declaration.Name} }};\n",
                    DeclarationKind.Named => $"export {{ {declaration.ImportName} as {declaration.Name} }} from 'm{declaration.Target}';\n",
                    DeclarationKind.Star => $"export * from 'm{declaration.Target}';\n",
                    DeclarationKind.Namespace => $"export * as {declaration.Name} from 'm{declaration.Target}';\n",
                    _ => $"import {{ {declaration.ImportName} as import{i} }} from 'm{declaration.Target}'; export {{ import{i} as {declaration.Name} }};\n",
                });
            }

            return source.ToString();
        }

        private IEnumerable<int> GetRequests(int module) => _modules[module].Where(d => d.Kind is not DeclarationKind.Local).Select(d => d.Target).Distinct();

        /// <summary>The requests to the host, when it completes each of them at once.</summary>
        public List<string> GetLoadRequests()
        {
            var result = new List<string>();
            var visited = new HashSet<int>();
            Visit(0);
            return result;

            void Visit(int module)
            {
                if (!visited.Add(module))
                    return;

                foreach (var request in GetRequests(module))
                {
                    result.Add($"m{module}>m{request}");
                    Visit(request);
                }
            }
        }

        public List<string> GetEvaluationOrder()
        {
            var result = new List<string>();
            foreach (var module in GetModules())
            {
                result.Add("m" + module.ToString(CultureInfo.InvariantCulture));
            }

            return result;
        }

        private List<int> GetModules()
        {
            var result = new List<int>();
            var visited = new HashSet<int>();
            Visit(0);
            return result;

            void Visit(int module)
            {
                if (!visited.Add(module))
                    return;

                foreach (var request in GetRequests(module))
                {
                    Visit(request);
                }

                result.Add(module);
            }
        }

        public bool CanLink()
        {
            foreach (var module in GetModules())
            {
                foreach (var declaration in _modules[module])
                {
                    if (declaration.Kind is DeclarationKind.Named or DeclarationKind.Import && (ResolveExport(module, declaration.Name, []) is not { } resolution || resolution == Ambiguous))
                        return false;
                }
            }

            return true;
        }

        public string DescribeNamespace(int module)
        {
            var names = new List<string>();
            foreach (var name in GetExportedNames(module, []).Order(StringComparer.Ordinal))
            {
                if (ResolveExport(module, name, []) is { } resolution && resolution != Ambiguous)
                {
                    names.Add(name + "=" + (resolution.Name is null ? $"ns_m{resolution.Module}" : $"m{resolution.Module}.{resolution.Name}"));
                }
            }

            return string.Join(',', names);
        }

        private List<string> GetExportedNames(int module, HashSet<int> exportStarSet)
        {
            if (!exportStarSet.Add(module))
                return [];

            var names = _modules[module].Where(d => d.Kind is not DeclarationKind.Star).Select(d => d.Name).ToList();
            foreach (var declaration in _modules[module].Where(d => d.Kind is DeclarationKind.Star))
            {
                names.AddRange(GetExportedNames(declaration.Target, exportStarSet).Where(name => name != "default" && !names.Contains(name)).ToList());
            }

            return names;
        }

        private Resolution? ResolveExport(int module, string exportName, HashSet<(int Module, string Name)> resolveSet)
        {
            if (!resolveSet.Add((module, exportName)))
                return null;

            if (_modules[module].Find(d => d.Kind is not DeclarationKind.Star && d.Name == exportName) is { } declaration)
            {
                return declaration.Kind switch
                {
                    DeclarationKind.Local => new Resolution(module, exportName),
                    DeclarationKind.Namespace => new Resolution(declaration.Target, Name: null),
                    _ => ResolveExport(declaration.Target, declaration.ImportName, resolveSet),
                };
            }

            if (exportName == "default")
                return null;

            Resolution? starResolution = null;
            foreach (var star in _modules[module].Where(d => d.Kind is DeclarationKind.Star))
            {
                var resolution = ResolveExport(star.Target, exportName, resolveSet);
                if (resolution == Ambiguous)
                    return resolution;

                if (resolution is null)
                    continue;

                if (starResolution is null)
                {
                    starResolution = resolution;
                }
                else if (resolution != starResolution)
                {
                    return Ambiguous;
                }
            }

            return starResolution;
        }
    }

    private sealed class GraphModuleLoader(SpecificationModuleGraph graph, bool completesDuringCall) : JsModuleLoader
    {
        private readonly Queue<JsModuleLoadRequest> _requests = [];

        public Dictionary<string, JsModule> Modules { get; } = new(StringComparer.Ordinal);

        public List<string> Log { get; } = [];

        public JsModule GetModule(JsRealm realm, string name)
        {
            if (!Modules.TryGetValue(name, out var module))
            {
                module = realm.ParseModule(graph.GetSource(int.Parse(name.AsSpan(1), CultureInfo.InvariantCulture)), name);
                Modules.Add(name, module);
            }

            return module;
        }

        public void CompleteRequests()
        {
            while (_requests.TryDequeue(out var request))
            {
                request.Complete(GetModule(request.Realm, request.Specifier));
            }
        }

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            Log.Add(request.ReferrerUrl + ">" + request.Specifier);
            if (completesDuringCall)
            {
                request.Complete(GetModule(request.Realm, request.Specifier));
            }
            else
            {
                _requests.Enqueue(request);
            }
        }
    }
}
