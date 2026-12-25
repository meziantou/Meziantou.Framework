using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WasmEngine;

/// <summary>
/// A WebAssembly runtime written in .NET: it decodes and validates the modules (<see cref="Compile(byte[])"/>), and creates
/// the stores where they are instantiated (<see cref="CreateStore"/>). The code is interpreted, and the functions that run
/// often are compiled to .NET code when the platform supports dynamic code.
/// </summary>
/// <remarks>
/// <para>
/// The WebAssembly 3.0 features are enabled (the reference types, the typed function references, the GC types, the
/// exceptions, the tail calls, memory64, the multiple memories, the SIMD and relaxed SIMD instructions, the wide
/// arithmetic), and the threads (the shared memories and the atomic instructions).
/// </para>
/// <para>
/// The bytes of a memory are a .NET array (<see cref="WasmMemory.Data"/>), replaced when the memory grows. The bytes of a
/// shared memory are reserved once for the maximum size of the memory, and never move (<see cref="WasmStoreOptions.SharedMemoryAllocator"/>):
/// the stores of every thread can import it.
/// </para>
/// <para>
/// The runtime and the modules can be used from any thread; a store is used by one thread at a time. The running code
/// calls <see cref="WasmStoreOptions.CheckInterrupt"/> periodically, so that the host can interrupt it.
/// </para>
/// </remarks>
public sealed class WasmRuntime : IDisposable
{
    private static readonly WasmStoreOptions DefaultStoreOptions = new();

    private readonly WasmEngineTelemetry _telemetry;
    private int _disposed;

    /// <summary>Creates a runtime.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    /// <exception cref="ArgumentOutOfRangeException">The interval of the interruption checks or the maximum sizes are not positive, or a maximum number is negative.</exception>
    public WasmRuntime(WasmRuntimeOptions? options = null)
    {
        Options = options ?? new WasmRuntimeOptions();
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Options.InterruptionCheckInterval, TimeSpan.Zero, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Options.MaxStackSize, 0, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxMemorySize, nameof(options));
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Options.MaxModuleSize, 0, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxModuleTypes, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxModuleFunctions, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxModuleTables, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(Options.MaxModuleMemories, nameof(options));
        _telemetry = WasmEngineTelemetry.Get(Options.MeterFactory);

        Interruptions = new InterruptionTimer(Options.InterruptionCheckInterval);
    }

    /// <summary>Gets the options of the runtime.</summary>
    public WasmRuntimeOptions Options { get; }

    internal WasmEngineTelemetry Telemetry => _telemetry;

    internal TypeRegistry Registry { get; } = new();

    /// <summary>The timer that asks the running code to call <see cref="WasmStoreOptions.CheckInterrupt"/>.</summary>
    internal InterruptionTimer Interruptions { get; }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

    /// <summary>Validates a module (https://webassembly.github.io/spec/core/appendix/embedding.html#mathrm-module-validate-xref-syntax-modules-syntax-module-mathit-module). It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the module.</param>
    /// <returns>Whether the module is valid.</returns>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public bool Validate(ReadOnlySpan<byte> bytes) => Validate(bytes, CancellationToken.None);

    /// <summary>Validates a module, as <see cref="Validate(ReadOnlySpan{byte})"/> does. It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the module.</param>
    /// <param name="cancellationToken">The token that cancels the validation.</param>
    /// <returns>Whether the module is valid.</returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public bool Validate(ReadOnlySpan<byte> bytes, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        if (bytes.Length > Options.MaxModuleSize)
            return false;

        try
        {
            Decode(bytes.ToArray(), cancellationToken);
            return true;
        }
        catch (WasmDecodeException)
        {
            return false;
        }
    }

    private ModuleInfo Decode(byte[] bytes, CancellationToken cancellationToken) => ModuleDecoder.Decode(bytes, Registry, new CompilationContext(Options, cancellationToken));

    /// <summary>Compiles a module. It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the module. The module keeps the array: do not change it.</param>
    /// <returns>The module, which can be instantiated by the stores of the runtime.</returns>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmModule Compile(byte[] bytes) => Compile(bytes, codeCache: default, CancellationToken.None);

    /// <summary>Compiles a module, as <see cref="Compile(byte[])"/> does. It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the module. The module keeps the array: do not change it.</param>
    /// <param name="cancellationToken">The token that cancels the compilation.</param>
    /// <returns>The module, which can be instantiated by the stores of the runtime.</returns>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmModule Compile(byte[] bytes, CancellationToken cancellationToken) => Compile(bytes, codeCache: default, cancellationToken);

    /// <summary>
    /// Compiles a module, with the code of its functions from a code cache (<see cref="WasmModule.CreateCodeCache"/>)
    /// when the cache was created for this binary by this build of the engine: the validation and the compilation of
    /// the code are skipped. Otherwise, the module is compiled from its binary (<see cref="WasmModule.IsLoadedFromCodeCache"/>
    /// is false). It can be called from any thread.
    /// </summary>
    /// <remarks>
    /// A code cache is trusted like a compiled assembly: its code is not validated again. Store it where only the
    /// application can write. The cache detects the changes of the binary, of the engine and the corruptions, but not
    /// a cache written on purpose to match the binary.
    /// </remarks>
    /// <param name="bytes">The binary of the module. The module keeps the array: do not change it.</param>
    /// <param name="codeCache">The code cache of the module, or an empty span.</param>
    /// <returns>The module, which can be instantiated by the stores of the runtime.</returns>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmModule Compile(byte[] bytes, ReadOnlySpan<byte> codeCache) => Compile(bytes, codeCache, CancellationToken.None);

    /// <summary>
    /// Compiles a module, with the code of its functions from a code cache, as <see cref="Compile(byte[], ReadOnlySpan{byte})"/>
    /// does. It can be called from any thread.
    /// </summary>
    /// <param name="bytes">The binary of the module. The module keeps the array: do not change it.</param>
    /// <param name="codeCache">The code cache of the module, or an empty span.</param>
    /// <param name="cancellationToken">The token that cancels the compilation.</param>
    /// <returns>The module, which can be instantiated by the stores of the runtime.</returns>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmModule Compile(byte[] bytes, ReadOnlySpan<byte> codeCache, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ThrowIfDisposed();
        using var activity = WasmEngineTelemetry.StartCompile(bytes.Length);
        var start = Stopwatch.GetTimestamp();
        try
        {
            CheckSize(bytes.Length, "module");
            var module = TryLoadFromCodeCache(bytes, codeCache, cancellationToken);
            if (module is null)
            {
                ModuleInfo info;
                try
                {
                    info = Decode(bytes, cancellationToken);
                }
                catch (WasmDecodeException ex)
                {
                    throw new WasmCompileException(ex.Message, ex);
                }

                module = new ManagedModule(this, info, bytes);
            }

            _telemetry.RecordCompile(Stopwatch.GetElapsedTime(start), bytes.Length, exception: null);
            return module;
        }
        catch (Exception ex) when (ex is WasmCompileException or OperationCanceledException)
        {
            WasmEngineTelemetry.SetError(activity, ex);
            _telemetry.RecordCompile(Stopwatch.GetElapsedTime(start), bytes.Length, ex);
            throw;
        }
    }

    private void CheckSize(int size, string kind)
    {
        if (size > Options.MaxModuleSize)
            throw new WasmCompileException("The size of the " + kind + " is larger than the maximum size of the modules (" + Options.MaxModuleSize.ToString(CultureInfo.InvariantCulture) + " bytes)");
    }

    private ManagedModule? TryLoadFromCodeCache(byte[] bytes, ReadOnlySpan<byte> codeCache, CancellationToken cancellationToken)
    {
        if (codeCache.IsEmpty || !CodeCache.IsValid(bytes, codeCache))
            return null;

        try
        {
            var context = new CompilationContext(Options, cancellationToken);
            var info = ModuleDecoder.DecodeWithoutCode(bytes, Registry, context);
            CodeCache.ReadCode(codeCache, info, context);
            return new ManagedModule(this, info, bytes) { LoadedFromCodeCache = true };
        }
        catch (Exception ex) when (ex is WasmDecodeException or CodeCacheFormatException)
        {
            // A cache of this build for this binary is always readable: the module is compiled from its binary anyway
            return null;
        }
    }

    /// <summary>
    /// Compiles a component of the component model (https://github.com/WebAssembly/component-model): its core modules
    /// are compiled, and it is instantiated by <see cref="WasmStore.InstantiateComponent"/>. It can be called from any thread.
    /// </summary>
    /// <param name="bytes">The binary of the component. The component keeps the array: do not change it.</param>
    /// <returns>The component.</returns>
    /// <exception cref="WasmCompileException">The component is not valid.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public Components.WasmComponent CompileComponent(byte[] bytes) => CompileComponent(bytes, CancellationToken.None);

    /// <summary>Compiles a component, as <see cref="CompileComponent(byte[])"/> does. It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the component. The component keeps the array: do not change it.</param>
    /// <param name="cancellationToken">The token that cancels the compilation.</param>
    /// <returns>The component.</returns>
    /// <exception cref="WasmCompileException">The component is not valid.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public Components.WasmComponent CompileComponent(byte[] bytes, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        ThrowIfDisposed();
        CheckSize(bytes.Length, "component");
        return Components.WasmComponent.Compile(this, bytes, new CompilationContext(Options, cancellationToken));
    }

    /// <summary>Returns whether a binary is a component (and not a core module): the layer of its preamble is 1.</summary>
    /// <param name="bytes">The binary.</param>
    public static bool IsComponent(ReadOnlySpan<byte> bytes) => Components.Binary.ComponentDecoder.IsComponent(bytes);

    /// <summary>Compiles a module. It can be called from any thread.</summary>
    /// <param name="bytes">The binary of the module, which is copied.</param>
    /// <returns>The module, which can be instantiated by the stores of the runtime.</returns>
    /// <exception cref="WasmCompileException">The module is not valid.</exception>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmModule Compile(ReadOnlySpan<byte> bytes)
    {
        ThrowIfDisposed();
        CheckSize(bytes.Length, "module");
        return Compile(bytes.ToArray());
    }

    /// <summary>Creates a store, where the modules of the runtime are instantiated. A store is used by one thread at a time.</summary>
    /// <param name="options">The options of the store, or null for the default options.</param>
    /// <returns>The store. Dispose it when it is no longer used.</returns>
    /// <exception cref="ObjectDisposedException">The runtime is disposed.</exception>
    public WasmStore CreateStore(WasmStoreOptions? options = null)
    {
        ThrowIfDisposed();
        options ??= DefaultStoreOptions;
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxTableElements, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxTotalMemorySize, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxTotalTableElements, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxInstances, nameof(options));
        ArgumentOutOfRangeException.ThrowIfNegative(options.MaxGcObjectsSize, nameof(options));
        return new ManagedStore(this, options);
    }

    /// <summary>
    /// Converts the text format of a module (https://webassembly.github.io/spec/core/text/index.html) or of a component
    /// (<c>(component ...)</c>, https://github.com/WebAssembly/component-model/blob/main/design/mvp/Explainer.md) to its binary format.
    /// </summary>
    /// <param name="text">The text of the module or of the component.</param>
    /// <returns>
    /// The binary of the module, or the binary of the component when the text is a component. It is not validated: a module
    /// in the binary form, <c>(module binary "...")</c>, gives its bytes as they are.
    /// </returns>
    /// <remarks>
    /// The nesting of the text is limited to 10,000 lists and 10,000 instructions, whatever the stack of the thread, and to 100
    /// components and types in a component.
    /// </remarks>
    /// <exception cref="FormatException">The text is not valid, or its nesting is too deep.</exception>
    public static byte[] WatToWasm(string text) => WatToWasm(text, CancellationToken.None);

    /// <summary>Converts the text format of a module or of a component to its binary format, as <see cref="WatToWasm(string)"/> does.</summary>
    /// <param name="text">The text of the module or of the component.</param>
    /// <param name="cancellationToken">The token that cancels the conversion.</param>
    /// <returns>The binary of the module or of the component. It is not validated.</returns>
    /// <exception cref="FormatException">The text is not valid.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is cancelled.</exception>
    public static byte[] WatToWasm(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        try
        {
            var nodes = Text.SExpressionReader.Parse(text, cancellationToken);
            if (nodes is [var node] && node.IsListOf("component"))
                return Text.ComponentWatParser.ParseComponent(node, cancellationToken);

            return Text.WatParser.ParseModule(nodes, cancellationToken: cancellationToken);
        }
        catch (Text.WatException ex)
        {
            throw new FormatException(ex.Message, ex);
        }
    }

    /// <summary>Releases the timer of the interruptions. The stores and the modules must not be used afterwards.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        Interruptions.Dispose();
    }
}
