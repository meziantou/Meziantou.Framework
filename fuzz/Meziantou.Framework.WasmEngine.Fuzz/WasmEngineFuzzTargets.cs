using System.Diagnostics;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.WasmEngine.Fuzz;

/// <summary>
/// The targets of the WebAssembly engine:
/// <list type="bullet">
/// <item>The validation and the compilation of a module agree, and a compiled module exposes its imports, exports and custom sections.</item>
/// <item>The conversion of the text format returns a binary module or throws a <see cref="FormatException"/>.</item>
/// <item>The instantiation of a compiled module, with imports created from their types, and the calls of its exported
/// functions, only throw the exceptions of the engine (or the interruption of the store), and the memories and the tables
/// do not exceed the limits of the store.</item>
/// <item>The functions compiled to .NET code behave as the interpreted ones: the same results, traps, memories and globals.</item>
/// <item>The code cache of a module loads the same code, and a changed cache is not used; the reader of the code of a
/// cache only throws a <see cref="CodeCacheFormatException"/>. The operands of the instructions, computed again from the
/// binary, match the code.</item>
/// <item>The readers of the source generator agree with the engine (<see cref="WasmSourceGeneratorFuzzTargets"/>).</item>
/// <item>The vector instructions: the functions of a generated module (<see cref="WasmVectorFuzzTargets"/>).</item>
/// <item>The components: their decoding, instantiation and canonical ABI (<see cref="WasmComponentFuzzTargets"/>).</item>
/// </list>
/// </summary>
public static class WasmEngineFuzzTargets
{
    private const int MaxMemorySize = 16 * 1024 * 1024;

    // The magic number and the version, the section ids, the types, and the opcodes of the control instructions, of the
    // legacy exception handling instructions (try, catch, throw, rethrow, delegate, catch_all) and of try_table, and the
    // memory.copy and memory.fill instructions
    internal static readonly byte[][] BinaryTokens = FuzzDictionary.Binary("\0asm\u0001\0\0\0", "\u0001", "\u0002", "\u0003", "\u0004", "\u0005", "\u0006", "\u0007", "\u0008", "\u0009", "\u000A", "\u000B", "\u000C", "\u000D", "\u0002@", "\u0003@", "\u0004@", "\u0006@", "\u0006\u007F", "\u0007\u0000", "\u0008\u0000", "\u0009\u0000", "\u0018\u0000", "\u0018\u0001", "\u0019", "\u001F@", "\u000C\u0000", "\u000E", "`", "i", "\u007F", "~", "}", "|", "{", "p", "o", " \u0000", "A\u0000", "\u0010\u0000", "û", "ü", "ý", "þ", "ü\u000A\u0000\u0000", "ü\u000B\u0000");

    // The keywords of the text format
    internal static readonly string[] TextTokens = ["(module", "(func", "(param", "(result", "(local", "(memory", "(table", "(global", "(export", "(import", "(tag", "(type", "(struct", "(array", "(field", "(mut", "(ref", "(elem", "(data", "(start", "shared", "i32", "i64", "f32", "f64", "v128", "funcref", "externref", "anyref", "exnref", "null", "local.get", "local.set", "global.get", "i32.const", "i64.const", "i32.add", "i32.load", "i32.store", "memory.grow", "memory.copy", "memory.fill", "table.grow", "call", "call_indirect", "return_call", "block", "loop", "if", "else", "end", "br", "br_if", "br_table", "unreachable", "try_table", "catch", "catch_all", "throw", "throw_ref", "try", "delegate", "rethrow", "struct.new", "array.new", "ref.null", "ref.func", "ref.i31", "any.convert_extern", "memory.atomic.notify", "memory.atomic.wait32", "(rec", "(sub", "final", "binary", "quote", "(@name", "(;", ";)", ";;", "nullref", "eqref", "i31ref", ")", "$f", "0", "1", "(type 0)", "(type 1)", "(then", "(else", "(do", "(item", "(offset", "declare", "(@custom", "(before first)", "(after code)", "v128.const", "i8x16", "f32x4", "nan:0x1", "inf", "0x1p-1", "offset=1", "align=1", "select", "br_on_cast"];

    private static readonly WasmRuntime Runtime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024 });

    // Loads the code caches: its registry canonicalizes the types again
    private static readonly WasmRuntime CodeCacheRuntime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024 });

    private static byte[]? s_codeCacheReaderModule;

    internal static IEnumerable<(string Name, byte[] Data)> GetSeeds()
    {
        foreach (var (name, text) in Modules)
        {
            yield return (name, WasmRuntime.WatToWasm(text));
        }
    }

    /// <summary>The module whose code the reader target reads: its types are used by the code of the cache.</summary>
    private static byte[] CodeCacheReaderModule => s_codeCacheReaderModule ??= WasmRuntime.WatToWasm(Modules.Single(module => module.Name == "code-cache").Text);

    /// <summary>The code of the caches of the code-cache module (the bytes between the header and the hash).</summary>
    private static IEnumerable<(string Name, byte[] Data)> GetCodeCacheSeeds()
    {
        var cache = Runtime.Compile(CodeCacheReaderModule).CreateCodeCache();
        yield return ("code-cache", cache[CodeCache.HeaderSize..^CodeCache.HashSize]);
        yield return ("empty", [0]);
    }

    internal static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        foreach (var (name, text) in Modules)
        {
            yield return (name, FuzzText.Encode(text));
        }
    }

    [FuzzTarget("wasm-validate-compile")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void ValidateCompileTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var valid = Runtime.Validate(bytes);
        WasmModule module;
        try
        {
            module = Runtime.Compile(bytes);
        }
        catch (WasmCompileException)
        {
            FuzzAssert.False(valid, "Validate returns true, but Compile throws");
            return;
        }

        FuzzAssert.True(valid, "Validate returns false, but Compile succeeds");
        CheckModule(module);
    }

    private static void CheckModule(WasmModule module)
    {
        foreach (var import in module.Imports)
        {
            FuzzAssert.True(import.Type is not null, "An import has no type");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var export in module.Exports)
        {
            FuzzAssert.True(names.Add(export.Name), $"The export {FuzzAssert.Format(export.Name)} is duplicated");
        }

        foreach (var section in module.GetCustomSections("name"))
        {
            FuzzAssert.True(section.Length <= module.Bytes.Length, "A custom section is larger than the module");
        }
    }

    [FuzzTarget("wasm-code-cache")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void CodeCacheTarget(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        WasmModule module;
        try
        {
            module = Runtime.Compile(bytes);
        }
        catch (WasmCompileException)
        {
            return;
        }

        var cache = module.CreateCodeCache();
        var loaded = CodeCacheRuntime.Compile(bytes, cache);
        FuzzAssert.True(loaded.IsLoadedFromCodeCache, "The code cache of the module is not used");
        FuzzAssert.True(loaded.CreateCodeCache().AsSpan().SequenceEqual(cache), "The code cache of the module loaded from its cache is not the same");
        FuzzAssert.Equal(module.Imports.Count, loaded.Imports.Count, "The module loaded from its cache does not have the imports of the module");
        FuzzAssert.Equal(module.Exports.Count, loaded.Exports.Count, "The module loaded from its cache does not have the exports of the module");
        FuzzAssert.Equal(module.EstimatedMemorySize, loaded.EstimatedMemorySize, "The module loaded from its cache does not have the size of the module");
        FuzzAssert.True(module.EstimatedMemorySize >= bytes.Length, "The size of a module is smaller than its binary");

        CheckStack((ManagedModule)module);
        CheckStack((ManagedModule)loaded);

        // A changed cache is not used: the module is compiled from its binary
        cache[cache.Length / 2] ^= 1;
        FuzzAssert.False(CodeCacheRuntime.Compile(bytes, cache).IsLoadedFromCodeCache, "A changed code cache is used");
    }

    /// <summary>The operands of the instructions, computed from the binary when a function is compiled to .NET code, match the code of the module.</summary>
    private static void CheckStack(ManagedModule module)
    {
        foreach (var code in module.Info.Code)
        {
            var stack = code.GetStack(module.Info);
            FuzzAssert.True(stack is not null, "The stack of a valid function cannot be computed");
            FuzzAssert.Equal(code.Code.Length, stack.Heights.Length, "An instruction has no height");
            for (var i = 0; i < code.Code.Length; i++)
            {
                FuzzAssert.True(stack.Pops[i] >= 0 && stack.Pops[i] <= stack.Heights[i] && stack.Heights[i] <= code.MaxStackHeight, "The stack of an instruction is out of the stack of its function");
            }
        }
    }

    /// <summary>The reader of the code of a cache, without the checks of the header and of the hash: a malformed code only throws a <see cref="CodeCacheFormatException"/>.</summary>
    [FuzzTarget("wasm-code-cache-reader")]
    [FuzzSeedSource(nameof(GetCodeCacheSeeds))]
    internal static void CodeCacheReaderTarget(ReadOnlySpan<byte> data)
    {
        var context = new CompilationContext(CodeCacheRuntime.Options, CancellationToken.None);
        var module = ModuleDecoder.DecodeWithoutCode(CodeCacheReaderModule, CodeCacheRuntime.Registry, context);
        try
        {
            CodeCache.ReadPayload(data.ToArray(), module, context);

            // The code of a function is decoded when it is used
            foreach (var code in module.Code)
            {
                _ = CodeCache.Decode(code.Cached);
            }
        }
        catch (CodeCacheFormatException)
        {
            return;
        }

        FuzzAssert.Equal(module.Functions.Count - module.ImportedFunctionCount, module.Code.Count, "The cache does not have the code of every function");
    }

    [FuzzTarget("wasm-wat2wasm")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void WatToWasmTarget(string text)
    {
        byte[] bytes;
        try
        {
            bytes = WasmRuntime.WatToWasm(text);
        }
        catch (FormatException)
        {
            return;
        }

        // The bytes of a module in the binary form, (module binary "..."), are written as they are, without the magic number
        // when they do not have it (fuzz regression: (module binary) is empty)
        FuzzAssert.True(bytes.AsSpan().StartsWith("\0asm"u8) || text.Contains("binary", StringComparison.Ordinal), "The binary of a module in the text format does not start with the magic number");

        // A module of the text format may still be invalid (e.g. a type mismatch): the validation and the compilation agree
        var valid = Runtime.Validate(bytes);
        try
        {
            CheckModule(Runtime.Compile(bytes));
            FuzzAssert.True(valid, "Validate returns false, but Compile succeeds");
        }
        catch (WasmCompileException)
        {
            FuzzAssert.False(valid, "Validate returns true, but Compile throws");
        }
    }

    /// <summary>
    /// The time and the allocations of an instantiation or of a call: the infinite loops are interrupted. The fuzzer reports the
    /// inputs that allocate a lot of memory, even when the objects are collected, as the ones that a loop creates.
    /// </summary>
    private sealed class ExecutionBudget
    {
        private const long MaxAllocatedBytes = 256 * 1024 * 1024;

        private long _deadline;
        private long _maxAllocatedBytes;

        public void Restart()
        {
            _deadline = Stopwatch.GetTimestamp() + (Stopwatch.Frequency / 5);
            _maxAllocatedBytes = GC.GetAllocatedBytesForCurrentThread() + MaxAllocatedBytes;
        }

        public void Check()
        {
            if (Stopwatch.GetTimestamp() > _deadline || GC.GetAllocatedBytesForCurrentThread() > _maxAllocatedBytes)
                throw new OperationCanceledException("The execution is too long");
        }
    }

    private const int MaxTotalMemorySize = 2 * MaxMemorySize;
    private const int MaxTotalTableElements = 1_000_000;

    [FuzzTarget("wasm-instantiate")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void InstantiateTarget(ReadOnlySpan<byte> data)
    {
        WasmModule module;
        try
        {
            module = Runtime.Compile(data.ToArray());
        }
        catch (WasmCompileException)
        {
            return;
        }

        // Each instantiation and each call can run for a short time: the infinite loops are interrupted
        var budget = new ExecutionBudget();
        using var store = Runtime.CreateStore(new WasmStoreOptions
        {
            MaxTotalMemorySize = MaxTotalMemorySize,
            MaxTotalTableElements = MaxTotalTableElements,
            MaxInstances = 1,
            MaxGcObjectsSize = 16 * 1024 * 1024,
            CheckInterrupt = budget.Check,
        });

        var imports = new List<WasmExtern>();
        foreach (var import in module.Imports)
        {
            if (CreateImport(store, import.Type) is not { } value)
                return;

            imports.Add(value);
        }

        WasmInstance instance;
        try
        {
            budget.Restart();
            instance = store.Instantiate(module, imports);
        }
        catch (Exception ex) when (ex is WasmException or OperationCanceledException)
        {
            return;
        }

        FuzzAssert.Equal(module.Exports.Count, instance.Exports.Count, "The instance does not have the exports of the module");
        foreach (var (name, value) in instance.Exports)
        {
            switch (value)
            {
                case WasmMemory { Type.Shared: false } memory:
                    FuzzAssert.Equal(memory.Size * WasmMemoryType.PageSize, (ulong)memory.Data.LongLength, $"The size of the memory {FuzzAssert.Format(name)} does not match its bytes");
                    break;

                case WasmFunction function:
                    try
                    {
                        budget.Restart();
                        var arguments = Array.ConvertAll(function.Type.Parameters, WasmValue.Default);
                        var results = function.Call(arguments);
                        FuzzAssert.Equal(function.Type.Results.Length, results.Length, "The function does not return its results");
                    }
                    catch (Exception ex) when (ex is WasmException or OperationCanceledException)
                    {
                    }

                    break;
            }
        }

        // An object can have several exports
        var objects = instance.Exports.Select(export => export.Value).Distinct().ToList();
        var memorySize = objects.OfType<WasmMemory>().Aggregate(0UL, (sum, memory) => sum + (memory.Size * WasmMemoryType.PageSize));
        FuzzAssert.True(memorySize <= MaxTotalMemorySize, $"The memories have {memorySize} bytes");
        var tableElements = objects.OfType<WasmTable>().Aggregate(0UL, (sum, table) => sum + table.Size);
        FuzzAssert.True(tableElements <= MaxTotalTableElements, $"The tables have {tableElements} elements");
    }

    /// <summary>
    /// Runs the exported functions of a module with the interpreter, with the functions compiled to .NET code, and with
    /// the calls continuing in .NET code from their first loop iteration (OSR): the results, the traps and the exported memories and globals agree, until a call is interrupted or exhausts the stack
    /// (the compiled code uses the stack of .NET, so the limits are reached at another depth).
    /// </summary>
    [FuzzTarget("wasm-compiled-interpreted")]
    [FuzzSeedSource(nameof(GetSeeds))]
    [FuzzDictionary(nameof(BinaryTokens))]
    internal static void CompiledInterpretedTarget(ReadOnlySpan<byte> data)
    {
        // A failure of the compiler to .NET code is a failure of the target, instead of interpreting the function
        JitOps.ThrowOnInvalidProgram = true;
        CompareWithInterpreter(data.ToArray());
    }

    /// <summary>Runs a module with the interpreter, with the compiled code, and with the calls that continue in compiled code (OSR) and with the interruptions of the loops, and checks that the outcomes agree.</summary>
    internal static void CompareWithInterpreter(byte[] bytes)
    {
        CompareWithInterpreter(bytes, CompiledRuntime);
        CompareWithInterpreter(bytes, OsrRuntime);
        CompareWithInterpreter(bytes, InterruptedRuntime);
    }

    /// <summary>Runs a module with the interpreter and with another runtime, and checks that the outcomes agree.</summary>
    private static void CompareWithInterpreter(byte[] bytes, WasmRuntime otherRuntime)
    {
        WasmModule interpretedModule;
        WasmModule compiledModule;
        try
        {
            interpretedModule = InterpretedRuntime.Compile(bytes);
            compiledModule = otherRuntime.Compile(bytes);
        }
        catch (WasmCompileException)
        {
            return;
        }

        var budget = new ExecutionBudget();
        var options = new WasmStoreOptions
        {
            CheckInterrupt = budget.Check,
        };
        using var interpretedStore = InterpretedRuntime.CreateStore(options);
        using var compiledStore = otherRuntime.CreateStore(options);
        if (CreateImports(interpretedStore, interpretedModule) is not { } interpretedImports || CreateImports(compiledStore, compiledModule) is not { } compiledImports)
            return;

        budget.Restart();
        var interpreted = Run(() => interpretedStore.Instantiate(interpretedModule, interpretedImports));
        budget.Restart();
        var compiled = Run(() => compiledStore.Instantiate(compiledModule, compiledImports));
        if (interpreted.Stop || compiled.Stop)
            return;

        FuzzAssert.Equal(interpreted.Outcome, compiled.Outcome, "The instantiation differs");
        if (interpreted.Value is not WasmInstance interpretedInstance || compiled.Value is not WasmInstance compiledInstance)
            return;

        for (var i = 0; i < interpretedInstance.Exports.Count; i++)
        {
            var (name, value) = interpretedInstance.Exports[i];
            if (value is not WasmFunction function)
                continue;

            var arguments = Array.ConvertAll(function.Type.Parameters, WasmValue.Default);
            budget.Restart();
            interpreted = Run(() => function.Call(arguments));
            budget.Restart();
            compiled = Run(() => ((WasmFunction)compiledInstance.Exports[i].Value).Call(arguments));
            if (interpreted.Stop || compiled.Stop)
                return;

            FuzzAssert.Equal(interpreted.Outcome, compiled.Outcome, $"The call of {FuzzAssert.Format(name)} differs");
            FuzzAssert.Equal(DescribeExports(interpretedInstance), DescribeExports(compiledInstance), $"The exports differ after the call of {FuzzAssert.Format(name)}");
        }
    }

    private static readonly WasmRuntime InterpretedRuntime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024, CompilationThreshold = -1 });

    private static readonly WasmRuntime CompiledRuntime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024, CompilationThreshold = 0 });

    // The calls continue in .NET code from the first iteration of their loops (OSR)
    private static readonly WasmRuntime OsrRuntime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024, CompilationThreshold = int.MaxValue, OsrThreshold = 1 });

    // The compiled loops leave their method at each iteration, and continue in the OSR method
    private static readonly WasmRuntime InterruptedRuntime = new(new WasmRuntimeOptions { MaxMemorySize = MaxMemorySize, MaxStackSize = 256 * 1024, CompilationThreshold = 0, InterruptsAllLoops = true });

    private static List<WasmExtern>? CreateImports(WasmStore store, WasmModule module)
    {
        var imports = new List<WasmExtern>();
        foreach (var import in module.Imports)
        {
            if (CreateImport(store, import.Type) is not { } value)
                return null;

            imports.Add(value);
        }

        return imports;
    }

    /// <summary>Runs an action: its value, a description of its results or of its exception, and whether the comparison must stop (an interruption or the exhaustion of the stack).</summary>
    private static (object? Value, string Outcome, bool Stop) Run(Func<object> action)
    {
        try
        {
            var value = action();
            return (value, value is WasmValue[] results ? string.Join(' ', results.Select(Describe)) : "ok", Stop: false);
        }
        catch (OperationCanceledException)
        {
            return (null, "interrupted", Stop: true);
        }
        catch (WasmTrapException ex)
        {
            return (null, "trap: " + ex.Message, ex.TrapKind == WasmTrapKind.StackOverflow);
        }
        catch (WasmException ex)
        {
            return (null, ex.GetType().Name + ": " + ex.Message, Stop: false);
        }
    }

    private static string Describe(WasmValue value) => value.Kind switch
    {
        WasmValueKind.Ref => value.Reference is null ? "null" : "ref",
        WasmValueKind.V128 => value.V128Low.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value.V128High.ToString(System.Globalization.CultureInfo.InvariantCulture),
        _ => value.I64.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>The contents of the exported memories that are not shared and the values of the exported globals.</summary>
    private static string DescribeExports(WasmInstance instance)
    {
        var description = new System.Text.StringBuilder();
        foreach (var (name, value) in instance.Exports)
        {
            switch (value)
            {
                case WasmMemory { Type.Shared: false } memory:
                    description.Append(name).Append('=').Append(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(memory.Data))).Append(';');
                    break;
                case WasmGlobal global:
                    description.Append(name).Append('=').Append(Describe(global.Get())).Append(';');
                    break;
            }
        }

        return description.ToString();
    }

    /// <summary>Creates a value of an import type, or returns null when the type has no default value (e.g. a non-nullable reference).</summary>
    private static WasmExtern? CreateImport(WasmStore store, WasmExternType type)
    {
        try
        {
            return type switch
            {
                WasmFunctionType function => store.CreateFunction(function, (_, results) =>
                {
                    for (var i = 0; i < results.Length; i++)
                    {
                        results[i] = WasmValue.Default(function.Results[i]);
                    }
                }),
                WasmMemoryType memory => store.CreateMemory(memory),
                WasmTableType table => store.CreateTable(table, WasmValue.Null),
                WasmGlobalType global => store.CreateGlobal(global, WasmValue.Default(global.ValueType)),
                WasmTagType tag => store.CreateTag(tag),
                _ => null,
            };
        }
        catch (WasmException)
        {
            return null;
        }
        catch (NotSupportedException)
        {
            // A concrete heap type cannot be created from its description
            return null;
        }
    }

    // The modules of the tests of the WebAssembly API (WebAssemblyTests.LegacyExceptionHandlingModule) and of the engine
    // (WasmRuntimeTests: the compilation to .NET code)
    private static readonly (string Name, string Text)[] Modules =
    [
        ("fib", """
            (module
              (func $fib (export "fib") (param i32) (result i32)
                (if (result i32) (i32.lt_u (local.get 0) (i32.const 2))
                  (then (local.get 0))
                  (else
                    (i32.add
                      (call $fib (i32.sub (local.get 0) (i32.const 1)))
                      (call $fib (i32.sub (local.get 0) (i32.const 2)))))))
              (func (export "fib20") (result i32) (call $fib (i32.const 20))))
            """),
        ("runs-of-locals", """
            (module
              (type $s (struct (field i32)))
              (func (export "run") (param i32 f64) (result i32)
                (local i32 i32 i32 i64 i64 f32 v128 v128 externref) (local (ref $s) (ref $s) i32)
                (local.set 11 (struct.new $s (local.get 0)))
                (local.set 4 (struct.get $s 0 (local.get 11)))
                (local.set 13 (i32.add (local.get 4) (i32.wrap_i64 (local.get 6))))
                (local.get 13)))
            """),
        ("branch-tables", """
            (module
              (func (export "run") (param i32) (result i32 i64)
                (block $a (result i32 i64)
                  (block $b (result i32 i64)
                    (loop $c (param i32 i64) (result i32 i64)
                      (br_table $a $b $a $b $a (i32.const 1) (i64.const 2) (local.get 0))))))
              (func (export "unreachable") (result i32)
                (block $a (result i32) (block $b (result i32) (br_table $a $b $a (unreachable))))))
            """),
        ("nested-legacy-handlers", """
            (module
              (tag $e (param i32))
              (tag $f)
              (func (export "run") (param i32) (result i32)
                (try (result i32)
                  (do
                    (try (result i32)
                      (do
                        (try (result i32)
                          (do (if (local.get 0) (then (throw $f))) (throw $e (i32.const 10)))
                          (catch $e (i32.add (i32.const 1)))))))
                  (catch $e)
                  (catch $f (i32.const 20))
                  (catch_all (i32.const 30)))))
            """),
        ("unreachable-references", """
            (module
              (type $s (struct (field i32)))
              (func (export "bottom") (result (ref extern)) (unreachable) (extern.convert_any))
              (func (export "non_null") (result anyref) (unreachable) (ref.as_non_null))
              (func (export "branch") (result i32) (block $b (unreachable) (br_on_null $b) (drop)) (i32.const 1))
              (func (export "convert") (result i32)
                (struct.get $s 0 (ref.cast (ref $s) (any.convert_extern (extern.convert_any (struct.new $s (i32.const 42))))))))
            """),
        ("typed-calls", """
            (module
              (tag $e (param i64))
              (func $even (param i32) (result i32)
                (if (result i32) (i32.eqz (local.get 0)) (then (i32.const 1)) (else (call $odd (i32.sub (local.get 0) (i32.const 1))))))
              (func $odd (param i32) (result i32)
                (if (result i32) (i32.eqz (local.get 0)) (then (i32.const 0)) (else (call $even (i32.sub (local.get 0) (i32.const 1))))))
              (func $mix (param i32 i64 f32 f64 i32 i64 f32 f64) (result f64)
                (f64.add (f64.add (f64.convert_i32_s (local.get 0)) (f64.convert_i64_s (local.get 1)))
                  (f64.add (f64.promote_f32 (local.get 2)) (f64.mul (local.get 3) (f64.convert_i32_u (local.get 4))))))
              (func $many (param i32 i32 i32 i32 i32 i32 i32 i32 i32) (result i32)
                (i32.add (local.get 0) (local.get 8)))
              (func $throw_if (param i64) (result i64)
                (if (i64.eqz (local.get 0)) (then (throw $e (i64.const 42))))
                (i64.sub (local.get 0) (i64.const 1)))
              (func $catch (param i64) (result i64)
                (block $caught (result i64)
                  (try_table (catch $e $caught)
                    (return (call $throw_if (call $throw_if (local.get 0)))))
                  (unreachable)))
              (type $step (func (param i32) (result i32)))
              (table $table 3 funcref)
              (elem (table $table) (i32.const 0) func $even $odd)
              (func (export "indirect") (result i32)
                (local $i i32) (local $sum i32)
                (loop $next
                  (local.set $sum (i32.add (local.get $sum)
                    (call_indirect $table (type $step) (local.get $i) (i32.and (local.get $i) (i32.const 1)))))
                  (local.set $sum (i32.add (local.get $sum) (call_ref $step (local.get $i) (ref.func $odd))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 20))))
                (local.get $sum))
              (func (export "indirect_mismatch") (result f64)
                (call_indirect $table (param i32) (result f64) (i32.const 1) (i32.const 0)))
              (func (export "indirect_uninitialized") (result i32)
                (call_indirect $table (type $step) (i32.const 1) (i32.const 2)))
              (func (export "indirect_swap") (result i32)
                (local $sum i32)
                (local.set $sum (call_indirect $table (type $step) (i32.const 4) (i32.const 0)))
                (table.set $table (i32.const 0) (ref.func $odd))
                (local.set $sum (i32.add (local.get $sum) (call_indirect $table (type $step) (i32.const 4) (i32.const 0))))
                (table.set $table (i32.const 0) (ref.func $even))
                (local.get $sum))
              (func (export "indirect_negative") (result i32)
                (call_indirect $table (type $step) (i32.const 1) (i32.const -1)))
              (func (export "even") (result i32) (call $even (i32.const 101)))
              (func (export "mix") (result f64)
                (call $mix (i32.const -3) (i64.const 5) (f32.const 1.5) (f64.const 2.25) (i32.const 4) (i64.const 0) (f32.const 0) (f64.const 0)))
              (func (export "many") (result i32)
                (call $many (i32.const 1) (i32.const 2) (i32.const 3) (i32.const 4) (i32.const 5) (i32.const 6) (i32.const 7) (i32.const 8) (i32.const 9)))
              (func (export "catch") (result i64)
                (local $i i64) (local $sum i64)
                (loop $next
                  (local.set $sum (i64.add (local.get $sum) (call $catch (i64.and (local.get $i) (i64.const 3)))))
                  (br_if $next (i64.lt_u (local.tee $i (i64.add (local.get $i) (i64.const 1))) (i64.const 50))))
                (local.get $sum)))
            """),
        ("floats-memory-inlining", """
            (module
              (memory (export "memory") 1)
              (global $g (export "g") (mut f64) (f64.const 0))
              (func $square (param f64) (result f64) (f64.mul (local.get 0) (local.get 0)))
              (func $store (param i32 f32) (f32.store offset=4 (local.get 0) (local.get 1)))
              (func $nan (result f32) (f32.const nan:0x200000))
              (func (export "run") (param $n i32) (result f64)
                (local $i i32) (local $x f64) (local $y f32)
                (f64.const 0.5)
                (loop $next (param f64) (result f64)
                  (local.set $x (f64.add (call $square (local.get $x)) (f64.convert_i32_u (local.get $i))))
                  (call $store (i32.mul (local.get $i) (i32.const 8)) (f32.demote_f64 (local.get $x)))
                  (local.set $y (f32.load offset=4 (i32.mul (local.get $i) (i32.const 8))))
                  (f64.store (i32.const 1024) (f64.promote_f32 (local.get $y)))
                  (f64.add (f64.load (i32.const 1024)))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (local.get $n))))
                (global.set $g (local.get $x))
                (f64.add (f64.convert_i32_s (i32.reinterpret_f32 (call $nan)))))
              (func (export "compare") (result i32)
                (i32.add
                  (i32.add (f64.lt (f64.const nan) (f64.const 1)) (f64.le (f64.const 1) (f64.const 1)))
                  (i32.add (f32.ge (f32.const -0) (f32.const 0)) (f64.ne (f64.const nan) (f64.const nan)))))
              (func (export "out_of_bounds") (result f64) (f64.load (i32.const 65530)))
              (func (export "fifty") (result f64) (call 3 (i32.const 50))))
            """),
        ("loop-memory-exceptions", """
            (module
              (memory (export "memory") 1)
              (global $count (export "count") (mut i64) (i64.const 0))
              (tag $e (param i32))
              (func $thrower (param i32) (throw $e (local.get 0)))
              (func $run (param i32) (result i32)
                (local $sum i32)
                (block $done
                  (loop $next
                    (br_if $done (i32.eqz (local.get 0)))
                    (i32.store (i32.const 0) (i32.add (i32.load (i32.const 0)) (local.get 0)))
                    (global.set $count (i64.add (global.get $count) (i64.const 1)))
                    (local.set 0 (i32.sub (local.get 0) (i32.const 1)))
                    (br $next)))
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (call $thrower (i32.load (i32.const 0))))
                  (i32.const -1)))
              (func (export "run") (result i32) (call $run (i32.const 100)))
              (func (export "float") (result f64)
                (f64.add (f64.sqrt (f64.const 2)) (f64.convert_i32_s (i32.trunc_sat_f32_s (f32.const 1e10)))))
              (func (export "select") (result i64)
                (select (i64.const 1) (i64.const 2) (i32.load8_u (i32.const 0)))))
            """),
        ("catch", """
            (module
              (tag $e (param i32))
              (tag $f (param i64 i64))
              (import "env" "fail" (func $fail))
              (func (result i64)
                try (result i64)
                  i64.const 2
                  i64.const 40
                  throw $f
                catch $e
                  drop
                  i64.const -1
                catch $f
                  i64.add
                catch_all
                  call $fail
                  i64.const -2
                end))
            """),
        ("rethrow", """
            (module
              (tag $e (param i32))
              (func
                try
                  i32.const 1
                  throw $e
                catch $e
                  drop
                  try
                    i32.const 2
                    throw $e
                  catch $e
                    drop
                    rethrow 1
                  end
                end))
            """),
        ("delegate", """
            (module
              (tag $e (param i32))
              (func (result i32)
                try (result i32)
                  try (result i32)
                    try (result i32)
                      i32.const 7
                      throw $e
                    delegate 1
                  catch $e
                    drop
                    try (result i32)
                      i32.const 2
                      throw $e
                    delegate 0
                  end
                catch $e
                end)
              (func (result i32)
                try (result i32)
                  i32.const 3
                  throw $e
                delegate 0)
              (func (param i32) (result i32) (local i32)
                local.get 0
                if (result i32)
                  loop
                    try
                      local.get 1
                      throw $e
                    delegate 0
                  end
                  i32.const 1
                else
                  try (result i32)
                    i32.const 5
                    throw $e
                  delegate 0
                end))
            """),
        ("branches", """
            (module
              (type $s (struct (field i32)))
              (tag $e (param i32))
              (func (param i32) (result i32)
                local.get 0
                try (param i32) (result i32)
                  i32.const 1
                  i32.add
                  local.get 0
                  i32.eqz
                  br_if 0
                  throw $e
                catch $e
                  i32.const 100
                  i32.add
                  br 0
                end)
              (func (param i32) (result i32)
                try (result i32)
                  block $b1
                    block $b0
                      local.get 0
                      br_table $b0 $b1 $b1
                    end
                    block $h (result i32)
                      try_table (catch $e $h)
                        i32.const 10
                        throw $e
                      end
                      unreachable
                    end
                    v128.const i32x4 1 2 3 4
                    i32x4.extract_lane 2
                    i32.add
                    throw $e
                  end
                  block $cast (result (ref $s))
                    i32.const 20
                    struct.new $s
                    br_on_cast $cast (ref $s) (ref $s)
                    unreachable
                  end
                  struct.get $s 0
                  throw $e
                catch $e
                end))
            """),

        // The modules of the tests of the engine (WasmRuntimeTests)
        ("imports", """
            (module
              (import "env" "f" (func $f (param i32) (result i32)))
              (import "env" "m" (memory 1 2))
              (import "env" "t" (table 1 funcref))
              (import "env" "g" (global (mut i32)))
              (import "env" "e" (tag (param i32)))
              (func (export "run") (param i32) (result i32) (call $f (local.get 0))))
            """),
        ("memory", """
            (module
              (memory (export "memory") 1 2)
              (func (export "grow") (result i32) (memory.grow (i32.const 1)))
              (func (export "store") (param i32 i32) (i32.store (local.get 0) (local.get 1))))
            """),
        ("bulk-memory", """
            (module
              (memory $m32 (export "m32") 1)
              (memory $m64 (export "m64") i64 1)
              (data (memory $m32) (i32.const 0) "\01\02\03\04\05\06\07\08\09\0a\0b\0c\0d\0e\0f\10")
              (data (memory $m64) (i64.const 65520) "\f1\f2\f3\f4\f5\f6\f7\f8\f9\fa\fb\fc\fd\fe\ff\f0")
              (func (export "copy_overlap") (result i64)
                (memory.copy $m32 $m32 (i32.const 1) (i32.const 0) (i32.const 8))
                (memory.copy $m32 $m32 (i32.const 0) (i32.const 3) (i32.const 8))
                (i64.load $m32 (i32.const 0)))
              (func (export "copy_end") (memory.copy $m32 $m32 (i32.const 65536) (i32.const 0) (i32.const 0)))
              (func (export "copy_out_of_bounds") (memory.copy $m32 $m32 (i32.const 65530) (i32.const 0) (i32.const 7)))
              (func (export "copy_minus_one") (memory.copy $m32 $m32 (i32.const 0) (i32.const -1) (i32.const 1)))
              (func (export "fill") (result i64)
                (memory.fill $m32 (i32.const 4) (i32.const 0x1ab) (i32.const 6))
                (i64.load $m32 (i32.const 0)))
              (func (export "fill_out_of_bounds") (memory.fill $m32 (i32.const 0) (i32.const 1) (i32.const -1)))
              (func (export "copy64") (result i64)
                (memory.copy $m64 $m64 (i64.const 65522) (i64.const 65520) (i64.const 14))
                (i64.load $m64 (i64.const 65528)))
              (func (export "copy64_high_bits") (memory.copy $m64 $m64 (i64.const 0x100000000) (i64.const 0) (i64.const 1)))
              (func (export "fill64_high_bits") (memory.fill $m64 (i64.const 0) (i32.const 1) (i64.const 0x100000004)))
              (func (export "copy_between") (result i64)
                (memory.copy $m32 $m64 (i32.const 32) (i64.const 65520) (i32.const 16))
                (memory.copy $m64 $m32 (i64.const 0) (i32.const 0) (i32.const 48))
                (i64.load $m64 (i64.const 40))))
            """),
        ("large-bulk-instructions", """
            (module
              (type $bytes (array (mut i8)))
              (type $refs (array (mut funcref)))
              (memory $a (export "a") 1 4)
              (memory $b (export "b") 1)
              (table $t (export "t") 300 1000 funcref)
              (data $d "0123456789abcdef")
              (func $f)
              (elem $e func $f $f $f)
              (global $g (ref $bytes) (array.new_default $bytes (i32.const 1000)))
              (func (export "memories") (param i32) (result i32)
                (memory.fill $a (i32.const 1) (i32.const 7) (i32.const 1000))
                (memory.copy $b $a (i32.const 5) (i32.const 0) (i32.const 900))
                (memory.init $b $d (i32.const 2) (i32.const 3) (i32.const 10))
                (drop (memory.grow $a (i32.const 2)))
                (memory.fill $a (i32.const 65530) (i32.const 9) (i32.const 1000))
                (i32.add (i32.load $a (i32.const 65529)) (i32.load $b (i32.const 10))))
              (func (export "tables") (result i32)
                (table.fill $t (i32.const 0) (ref.func $f) (i32.const 290))
                (table.copy $t $t (i32.const 10) (i32.const 0) (i32.const 280))
                (table.init $t $e (i32.const 1) (i32.const 0) (i32.const 3))
                (table.grow $t (ref.null func) (i32.const 500)))
              (func (export "arrays") (result i32) (local $r (ref $refs))
                (array.fill $bytes (global.get $g) (i32.const 1) (i32.const 3) (i32.const 900))
                (array.copy $bytes $bytes (global.get $g) (i32.const 0) (global.get $g) (i32.const 1) (i32.const 900))
                (array.init_data $bytes $d (global.get $g) (i32.const 1) (i32.const 2) (i32.const 8))
                (local.set $r (array.new $refs (ref.func $f) (i32.const 400)))
                (array.init_elem $refs $e (local.get $r) (i32.const 1) (i32.const 0) (i32.const 2))
                (i32.add (array.get_u $bytes (global.get $g) (i32.const 4)) (array.len (local.get $r))))
              (func (export "garbage") (result i32) (local i32)
                (loop $next (br_if $next (i32.lt_u (local.tee 0 (i32.add (local.get 0) (array.len (array.new_default $bytes (i32.const 5000))))) (i32.const 1000000))))
                (local.get 0)))
            """),
        ("loop", """(module (func (export "loop") (loop $l (br $l))))"""),
        ("recursion", """(module (func $f (export "f") (call $f)))"""),
        ("shared-memory", """
            (module
              (memory (export "memory") 1 1 shared)
              (func (export "notify") (result i32) (memory.atomic.notify (i32.const 0) (i32.const 1))))
            """),
        ("gc", """
            (module
              (type $a (array (mut i16)))
              (func (export "new") (result (ref $a)) (array.new $a (i32.const 7) (i32.const 3))))
            """),
        ("tail-calls", """
            (module
              (type $step (func (param i32 i64) (result i64)))
              (table $table 1 funcref)
              (elem (table $table) (i32.const 0) func $even)
              (elem declare func $even)
              (func $even (type $step)
                (if (i32.eqz (local.get 0)) (then (return (local.get 1))))
                (return_call $odd (i32.sub (local.get 0) (i32.const 1)) (i64.add (local.get 1) (i64.const 3))))
              (func $odd (type $step)
                (if (i32.eqz (local.get 0)) (then (return (i64.const 0))))
                (return_call_indirect $table (type $step) (i32.sub (local.get 0) (i32.const 1)) (local.get 1) (i32.const 0)))
              (func (export "ref") (param i32) (result i64)
                (return_call_ref $step (i32.and (local.get 0) (i32.const 15)) (i64.const 2) (ref.func $even)))
              (func $swap (export "swap") (param $n i32) (param $a v128) (param $b f64) (result v128 f64) (local $c f64)
                (if (i32.eqz (local.tee $n (i32.and (local.get $n) (i32.const 15)))) (then (return (local.get $a) (f64.add (local.get $b) (local.get $c)))))
                (local.set $c (f64.const 1))
                (return_call $swap (i32.sub (local.get $n) (i32.const 1)) (f64x2.splat (local.get $b)) (f64x2.extract_lane 1 (local.get $a)))))
            """),
        ("gc-objects", """
            (module
              (type $base (sub (struct (field (mut i32)))))
              (type $derived (sub $base (struct (field (mut i32)) (field (mut i8)) (field (mut i16)) (field (mut f64)) (field (mut (ref null $base))))))
              (type $vector (struct (field (mut v128))))
              (type $bytes (array (mut i8)))
              (type $shorts (array (mut i16)))
              (type $singles (array (mut f32)))
              (type $longs (array (mut i64)))
              (type $refs (array (mut anyref)))
              (type $vectors (array (mut v128)))
              (table $t 2 anyref)
              (global $v (export "v") (mut v128) (v128.const i64x2 1 2))
              (func $create (result (ref $derived))
                (struct.new $derived (i32.const 1) (i32.const 0x1FF) (i32.const 0x18000) (f64.const 1.5) (struct.new_default $base)))
              (func (export "struct") (result i32 i32 f64 i32) (local $s (ref null $derived))
                (local.set $s (call $create))
                (struct.set $derived 0 (local.get $s) (i32.const 5))
                (i32.add (struct.get_s $derived 1 (local.get $s)) (struct.get_u $derived 2 (local.get $s)))
                (struct.get $base 0 (local.get $s))
                (struct.get $derived 3 (local.get $s))
                (struct.get $base 0 (struct.get $derived 4 (local.get $s))))
              (func (export "vector") (result v128) (local $a (ref null $vectors))
                (local.set $a (array.new $vectors (global.get $v) (i32.const 2)))
                (array.set $vectors (local.get $a) (i32.const 1) (struct.get $vector 0 (struct.new $vector (global.get $v))))
                (array.get $vectors (local.get $a) (i32.const 1)))
              (func (export "arrays") (param $n i32) (result i32 f32 i64) (local $b (ref null $bytes)) (local $s (ref null $shorts))
                (local.set $b (array.new_fixed $bytes 3 (i32.const 1) (i32.const 0x180) (i32.const 3)))
                (local.set $s (array.new_default $shorts (i32.const 2)))
                (array.set $shorts (local.get $s) (local.get $n) (i32.const -2))
                (array.copy $bytes $bytes (local.get $b) (i32.const 0) (local.get $b) (i32.const 1) (i32.const 2))
                (i32.add (array.get_s $bytes (local.get $b) (local.get $n)) (array.get_u $shorts (local.get $s) (local.get $n)))
                (array.get $singles (array.new $singles (f32.const 2.5) (i32.const 1)) (local.get $n))
                (array.get $longs (array.new_default $longs (i32.const 1)) (local.get $n)))
              (func $value (param $n i32) (result anyref) (local $a (ref null $refs))
                (local.set $a (array.new $refs (ref.null any) (i32.const 4)))
                (array.set $refs (local.get $a) (i32.const 1) (call $create))
                (array.set $refs (local.get $a) (i32.const 2) (ref.i31 (i32.const -1)))
                (array.set $refs (local.get $a) (i32.const 3) (local.get $a))
                (table.set $t (i32.const 0) (array.get $refs (local.get $a) (local.get $n)))
                (table.get $t (i32.const 0)))
              (func (export "test") (param $n i32) (result i32 i32 i32 i32)
                (ref.test (ref $base) (call $value (i32.const 1)))
                (ref.test (ref null $bytes) (call $value (i32.const 3)))
                (i31.get_u (ref.cast (ref i31) (call $value (i32.const 2))))
                (ref.eq (ref.cast (ref null eq) (call $value (local.get $n))) (ref.i31 (i32.const -1))))
              (func (export "cast") (param $n i32) (result i32)
                (array.len (ref.cast (ref array) (call $value (local.get $n)))))
              (func (export "branch") (result i32)
                (block $ok (result (ref $derived))
                  (drop (br_on_cast $ok anyref (ref $derived) (call $value (i32.const 1))))
                  (return (i32.const -1)))
                (struct.get $derived 0)))
            """),
        ("trap", """
            (module
              (func (export "trap") unreachable)
              (func (export "div") (param i32) (result i32) (i32.div_s (i32.const 1) (local.get 0))))
            """),
        ("code-cache", """
            (module
              (type $point (struct (field $x (mut i32)) (field $y i32)))
              (type $bin (func (param i32 i32) (result i32)))
              (global $g (mut i32) (i32.const 7))
              (table 2 funcref)
              (elem (i32.const 0) $add $sub)
              (tag $e (param i32))
              (func $add (type $bin) (i32.add (local.get 0) (local.get 1)))
              (func $sub (type $bin) (i32.sub (local.get 0) (local.get 1)))
              (func (export "run") (param i32) (result i32)
                (local $p (ref null $point))
                (local.set $p (struct.new $point (i32.mul (local.get 0) (i32.const 10)) (i32.const 3)))
                (block $default
                  (block $one
                    (block $zero
                      (br_table $zero $one $default (local.get 0)))
                    (return (call_indirect (type $bin) (i32.const 1) (i32.const 2) (i32.const 0))))
                  (return (call_indirect (type $bin) (global.get $g) (i32.const 2) (i32.const 1))))
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (throw $e (i32.add (struct.get $point $x (local.get $p)) (struct.get $point $y (local.get $p)))))
                  (i32.const -1)))
              (func (export "big") (result i64) (i64.const -81985529216486896)))
            """),
        ("globals-tables", """
            (module
              (global (export "counter") (mut i32) (i32.const 1))
              (table (export "table") 2 10 funcref)
              (tag (export "tag") (param i32))
              (func (export "throw") (param i32) (throw 0 (local.get 0))))
            """),

        // The sequences that the interpreter fuses (InstructionFuser): comparisons of locals and constants followed by
        // br_if or if, the arithmetic of two locals, the copies of locals, and a load of the address of a local
        ("fused-instructions", """
            (module
              (memory 1)
              (data (i32.const 0) "\01\02\03\04\05\06\07\08")
              (func (export "run") (result i64)
                (local $i i32) (local $a i32) (local $b i32) (local $m i32) (local $x i32) (local $l i64) (local $d f64)
                (loop $next
                  (local.set $a (i32.mul (local.get $i) (i32.const 0x9E3779B9)))
                  (local.set $b (i32.xor (local.get $a) (i32.shr_u (local.get $a) (i32.const 7))))
                  (block $c (br_if $c (i32.lt_s (local.get $a) (local.get $b))) (local.set $m (i32.add (local.get $m) (i32.const 1))))
                  (block $c (br_if $c (i32.ge_u (local.get $a) (i32.const 5))) (local.set $m (i32.add (local.get $m) (i32.const 3))))
                  (block $c (br_if $c (i32.eqz (i32.and (local.get $a) (local.get $b)))) (local.set $m (i32.add (local.get $m) (i32.const 7))))
                  (if (i32.le_u (local.get $a) (local.get $b)) (then (local.set $m (i32.mul (local.get $m) (i32.const 3)))))
                  (if (i32.gt_s (local.get $b) (i32.const -5)) (then (local.set $m (i32.sub (local.get $m) (i32.const 1)))))
                  (if (i32.ne (i32.xor (local.get $a) (local.get $m)) (local.get $b)) (then (local.set $m (i32.rotl (local.get $m) (i32.const 3)))))
                  (local.set $x (i32.sub (local.get $a) (local.get $b)))
                  (local.set $x (i32.xor (local.tee $m (i32.or (local.get $m) (local.get $x))) (local.get $i)))
                  (local.set $l (i64.add (i64.mul (i64.extend_i32_s (local.get $x)) (i64.const -3)) (local.get $l)))
                  (local.set $d (f64.div (f64.convert_i32_s (local.get $a)) (f64.convert_i32_s (local.get $b))))
                  (local.set $l (i64.xor (local.get $l) (i64.reinterpret_f64 (local.get $d))))
                  (local.set $x (i32.add (local.get $x) (i32.load (i32.and (local.get $i) (i32.const 3)))))
                  (local.set $i (i32.add (local.get $i) (i32.const 1)))
                  (br_if $next (i32.lt_u (local.get $i) (i32.const 64))))
                (i64.add (local.get $l) (i64.extend_i32_u (i32.add (local.get $m) (local.get $x))))))
            """),
        ("nested-branches", """
            (module
              (func (export "run") (param $n i32) (result i32)
                (block $outer (result i32)
                  (block $inner (result i32)
                    (br_if $outer (i32.const 10) (i32.eqz (local.get $n)))
                    (br_table $inner $outer (i32.const 20) (i32.sub (local.get $n) (i32.const 1))))
                  (i32.const 1)
                  (i32.add))))
            """),
        ("invalid-nested-blocks", """
            (module
              (type $t (func))
              (func $f (type $t))
              (elem declare func $f)
              (func (result i32)
                (block (result i32)
                  (loop (result i32)
                    (if (result i32) (i32.const 1)
                      (then (ref.func $f) (i32.const 1))
                      (else (i32.const 2)))))))
            """),
    ];
}
