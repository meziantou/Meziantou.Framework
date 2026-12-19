#pragma warning disable MA0048 // File name must match type name: the compiler and its result
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Wgsl;

/// <summary>A compiled WGSL module: the checked syntax tree and the messages of the compilation.</summary>
internal sealed class WgslModule
{
    public WgslModule(WgslDiagnostics diagnostics, WgslTranslationUnit? unit)
    {
        Diagnostics = diagnostics;
        Unit = diagnostics.HasErrors ? null : unit;
    }

    public WgslDiagnostics Diagnostics { get; }

    /// <summary>The checked module, or null when the compilation failed.</summary>
    public WgslTranslationUnit? Unit { get; }

    public bool Success => Unit is not null;

    public IReadOnlyList<WgslMessage> Messages => Diagnostics.Messages;

    /// <summary>Finds an entry point by name and stage; with a null name, the single entry point of the stage.</summary>
    public WgslFunctionDeclaration? FindEntryPoint(string? name, WgslShaderStage stage)
    {
        if (Unit is null)
            return null;

        WgslFunctionDeclaration? result = null;
        foreach (var declaration in Unit.Declarations)
        {
            if (declaration is not WgslFunctionDeclaration { Stage: { } functionStage } function || functionStage != stage)
                continue;

            if (name is not null)
            {
                if (function.Name == name)
                    return function;

                continue;
            }

            if (result is not null)
                return null;

            result = function;
        }

        return result;
    }
}

/// <summary>Compiles WGSL source code (https://gpuweb.github.io/gpuweb/wgsl/).</summary>
internal static class WgslCompiler
{
    /// <summary>Compiles a source, or returns the module of a recent compilation of the same source with the same options (see <see cref="WgslModuleCache"/>).</summary>
    public static WgslModule Compile(string source, WgslCompileOptions options)
    {
        var optionsKey = WgslModuleCache.GetOptionsKey(options);
        if (WgslModuleCache.TryGet(source, optionsKey) is { } cached)
            return cached;

        var module = CompileCore(source, options, out var tooComplex);

        // The result depends on the stack of the thread when the shader is too complex: it is not reused
        if (!tooComplex)
        {
            WgslModuleCache.Add(source, optionsKey, module);
        }

        return module;
    }

    /// <summary>Compiles a source, without the modules of the previous compilations.</summary>
    public static WgslModule CompileCore(string source, WgslCompileOptions options, out bool tooComplex)
    {
        var diagnostics = new WgslDiagnostics(source);
        WgslTranslationUnit? unit = null;
        tooComplex = false;
        try
        {
            unit = WgslParser.Parse(source, diagnostics);
            WgslChecker.Check(unit, diagnostics, options);
        }
        catch (WgslCompileException)
        {
            // The error is in the diagnostics
        }
        catch (InsufficientExecutionStackException)
        {
            // A browser application cannot continue the recursion on another stack
            diagnostics.Error(0, 0, "the shader is too complex");
            tooComplex = true;
        }

        return new WgslModule(diagnostics, unit);
    }
}

/// <summary>
/// The modules compiled recently: compiling the same source with the same options again returns the same module. The
/// applications (and the conformance tests) create the same shader modules again and again, e.g. a module per draw call,
/// and the modules are not changed once compiled (the pipelines and the shader programs read their syntax trees).
/// </summary>
/// <remarks>
/// The modules are weakly referenced: the cache does not keep them alive. The values that the syntax tree computes on first
/// use (the component counts of the structures) are computed before a module is shared with other threads.
/// </remarks>
internal static class WgslModuleCache
{
    /// <summary>The longest source that is cached: the syntax trees of the longer ones take a lot of memory.</summary>
    public const int MaxSourceLength = 64 * 1024;

    private const int Capacity = 256;

    private static readonly Lock Lock = new();

    /// <summary>The entries by the hash of their source and options (an entry replaces the one with the same hash).</summary>
    private static readonly Dictionary<int, Entry> Entries = [];
    private static readonly int[] Hashes = new int[Capacity];
    private static int s_count;
    private static int s_next;

    /// <summary>The options that change the result of a compilation: the allowed extensions and the language features.</summary>
    public static string GetOptionsKey(WgslCompileOptions options)
        => string.Join(',', options.AllowedExtensions.Order(StringComparer.Ordinal)) + "|" + string.Join(',', options.LanguageFeatures.Order(StringComparer.Ordinal));

    public static WgslModule? TryGet(string source, string optionsKey)
    {
        if (source.Length > MaxSourceLength)
            return null;

        // The source is hashed and compared out of the lock: the threads compile many shaders at the same time
        var hash = HashCode.Combine(string.GetHashCode(source, StringComparison.Ordinal), string.GetHashCode(optionsKey, StringComparison.Ordinal));
        Entry? entry;
        lock (Lock)
        {
            if (!Entries.TryGetValue(hash, out entry))
                return null;
        }

        return entry.Source == source && entry.Options == optionsKey && entry.Module.TryGetTarget(out var module) ? module : null;
    }

    public static void Add(string source, string optionsKey, WgslModule module)
    {
        if (source.Length > MaxSourceLength)
            return;

        if (module.Unit is { } unit)
        {
            foreach (var declaration in unit.Declarations)
            {
                if (declaration is WgslStructDeclaration { Type: { } type })
                {
                    _ = type.ComponentCount;
                }
            }
        }

        var hash = HashCode.Combine(string.GetHashCode(source, StringComparison.Ordinal), string.GetHashCode(optionsKey, StringComparison.Ordinal));
        var entry = new Entry(source, optionsKey, new WeakReference<WgslModule>(module));
        lock (Lock)
        {
            if (Entries.ContainsKey(hash))
            {
                Entries[hash] = entry;
                return;
            }

            if (s_count == Capacity)
            {
                Entries.Remove(Hashes[s_next]);
            }
            else
            {
                s_count++;
            }

            Hashes[s_next] = hash;
            Entries[hash] = entry;
            s_next = (s_next + 1) % Capacity;
        }
    }

    private sealed record Entry(string Source, string Options, WeakReference<WgslModule> Module);
}
