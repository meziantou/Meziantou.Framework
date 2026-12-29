using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Reflection;
using System.Runtime.Intrinsics;
using System.Text;
using Meziantou.Framework.Diagnostics;
using IlOpCode = System.Reflection.Emit.OpCode;
using IlOpCodes = System.Reflection.Emit.OpCodes;
using IlOperandType = System.Reflection.Emit.OperandType;

namespace Meziantou.Framework.WasmEngine.Tests;

public sealed class WasmRuntimeTests
{
    private static readonly WasmRuntime Runtime = new();

    static WasmRuntimeTests()
    {
        // A failure of the compiler to .NET code fails the tests, instead of interpreting the function
        JitOps.ThrowOnInvalidProgram = true;
    }

    private static WasmModule Compile(string text) => Runtime.Compile(WasmRuntime.WatToWasm(text));

    // On .NET 10, a garbage collection can end the process when the method that is throwing has many calls
    // (https://github.com/dotnet/runtime/issues/138328): the loops of the interpreter call a method that throws
    [Theory]
    [InlineData("Execute")]
    [InlineData("ExecuteExtended")]
    public void Interpreter_DoesNotContainThrowInstruction(string methodName)
    {
        var method = typeof(Machine).GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)!;
        var opCodes = GetOpCodes(method);

        Assert.Contains(IlOpCodes.Switch, opCodes);
        Assert.DoesNotContain(IlOpCodes.Throw, opCodes);
        Assert.DoesNotContain(IlOpCodes.Rethrow, opCodes);
    }

    private static List<IlOpCode> GetOpCodes(MethodInfo method)
    {
        var opCodesByValue = typeof(IlOpCodes).GetFields(BindingFlags.Static | BindingFlags.Public)
            .Select(field => (IlOpCode)field.GetValue(null)!)
            .ToDictionary(opCode => opCode.Value);

        var il = method.GetMethodBody()!.GetILAsByteArray()!;
        var result = new List<IlOpCode>();
        var position = 0;
        while (position < il.Length)
        {
            int value = il[position++];
            if (value == 0xFE)
            {
                value = (value << 8) | il[position++];
            }

            var opCode = opCodesByValue[unchecked((short)value)];
            result.Add(opCode);
            position += opCode.OperandType switch
            {
                IlOperandType.InlineNone => 0,
                IlOperandType.ShortInlineBrTarget or IlOperandType.ShortInlineI or IlOperandType.ShortInlineVar => 1,
                IlOperandType.InlineVar => 2,
                IlOperandType.InlineI8 or IlOperandType.InlineR => 8,
                IlOperandType.InlineSwitch => 4 + (4 * BitConverter.ToInt32(il, position)),
                _ => 4,
            };
        }

        return result;
    }

    /// <summary>Creates the binary of a module from its sections (the text format would be too large for the modules near the limits).</summary>
    private static byte[] CreateModule(params (byte Id, byte[] Content)[] sections)
    {
        var result = new List<byte> { 0x00, 0x61, 0x73, 0x6D, 1, 0, 0, 0 };
        foreach (var (id, content) in sections)
        {
            result.Add(id);
            result.AddRange(U32(content.Length));
            result.AddRange(content);
        }

        return [.. result];
    }

    /// <summary>The binary of a vector whose items are the same.</summary>
    private static byte[] Repeat(int count, params byte[] item) => [.. U32(count), .. Enumerable.Repeat(item, count).SelectMany(bytes => bytes)];

    /// <summary>The binary of a code section with a function.</summary>
    private static byte[] CodeSection(params byte[] body) => [1, .. U32(body.Length), .. body];

    private static byte[] U32(int value)
    {
        var result = new List<byte>();
        for (; value >= 0x80; value >>= 7)
        {
            result.Add((byte)(value | 0x80));
        }

        result.Add((byte)value);
        return [.. result];
    }

    [Fact]
    public void Documentation_GettingStarted()
    {
        #region WasmEngine_GettingStarted
        // A runtime compiles the modules: create one and share it (it can be used from any thread)
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func (export "add") (param i32 i32) (result i32)
                (i32.add (local.get 0) (local.get 1))))
            """));

        // A store holds the instances: use it from one thread at a time
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        var add = instance.GetFunction("add")!;

        var results = add.Call(WasmValue.FromI32(40), WasmValue.FromI32(2));
        Assert.Equal(42, results[0].I32);
        #endregion
    }

    [Fact]
    public void Documentation_HostFunctions()
    {
        #region WasmEngine_HostFunctions
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "log" (func $log (param i32)))
              (func (export "run")
                (call $log (i32.const 1))
                (call $log (i32.const 2))))
            """));

        using var store = runtime.CreateStore();
        var logged = new List<int>();
        var log = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32], []),
            (arguments, results) => logged.Add(arguments[0].I32));

        // The imports are resolved by their module and name
        var instance = store.Instantiate(module, new WasmImports().Define("env", "log", log));
        instance.GetFunction("run")!.Call();

        Assert.Equal([1, 2], logged);
        #endregion
    }

    [Fact]
    public void Documentation_Memory()
    {
        #region WasmEngine_Memory
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory (export "memory") 1 4)
              (data (i32.const 0) "Hello")
              (func (export "grow") (result i32) (memory.grow (i32.const 1))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        var memory = instance.GetMemory("memory")!;
        Assert.Equal("Hello", Encoding.ASCII.GetString(memory.GetSpan()[..5]));

        // The bytes of a memory are a .NET array, replaced when the memory grows
        var changes = 0;
        memory.DataChanged += (sender, e) => changes++;
        instance.GetFunction("grow")!.Call();
        Assert.Equal(2UL, memory.Size); // pages of 64 KiB
        Assert.HasCount(2 * 65536, memory.Data);
        Assert.Equal(1, changes);
        #endregion
    }

    [Fact]
    public void Documentation_GlobalsAndTables()
    {
        #region WasmEngine_GlobalsAndTables
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (global (export "counter") (mut i32) (i32.const 0))
              (table (export "callbacks") 1 funcref)
              (func (export "increment")
                (global.set 0 (i32.add (global.get 0) (i32.const 1)))))
            """));

        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        var counter = instance.GetGlobal("counter")!;
        var callbacks = instance.GetTable("callbacks")!;

        // A table contains references: put the exported function in it
        callbacks.Set(0, WasmValue.FromReference(instance.GetFunction("increment")));
        var increment = (WasmFunction)callbacks.Get(0).Reference!;
        increment.Call();
        increment.Call();
        Assert.Equal(2, counter.Get().I32);

        counter.Set(WasmValue.FromI32(40));
        Assert.Equal(40, counter.Get().I32);
        #endregion
    }

    [Fact]
    public void Documentation_Exceptions()
    {
        #region WasmEngine_Exceptions
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "fail" (func $fail))
              (tag $error (export "error") (param i32))
              (func (export "throw") (param i32) (throw $error (local.get 0)))
              (func (export "catch") (result i32)
                (block $handler (result i32)
                  (try_table (catch $error $handler) (call $fail))
                  (i32.const -1)))
              (func (export "divide") (param i32 i32) (result i32) (i32.div_s (local.get 0) (local.get 1))))
            """));

        using var store = runtime.CreateStore();
        WasmInstance? instance = null;

        // A host function throws an exception in WebAssembly with a WasmThrowException
        var fail = store.CreateFunction(new WasmFunctionType([], []), (arguments, results) =>
            throw new WasmThrowException(store.CreateException(instance!.GetTag("error")!, [WasmValue.FromI32(42)])));
        instance = store.Instantiate(module, [fail]);
        Assert.Equal(42, instance.GetFunction("catch")!.Call()[0].I32);

        // An exception thrown by WebAssembly is a WasmThrowException
        var thrown = Assert.Throws<WasmThrowException>(() => instance.GetFunction("throw")!.Call(WasmValue.FromI32(7)));
        Assert.Same(instance.GetTag("error"), thrown.Exception.Tag);
        Assert.Equal(7, thrown.Exception.GetArgument(0).I32);

        // A trap is a WasmTrapException
        var trap = Assert.Throws<WasmTrapException>(() => instance.GetFunction("divide")!.Call(WasmValue.FromI32(1), WasmValue.FromI32(0)));
        Assert.Equal(WasmTrapKind.Other, trap.TrapKind);
        #endregion
    }

    [Fact]
    public void Documentation_Interruption()
    {
        #region WasmEngine_Interruption
        using var runtime = new WasmRuntime(new WasmRuntimeOptions
        {
            InterruptionCheckInterval = TimeSpan.FromMilliseconds(10),
        });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""));

        // The running code calls CheckInterrupt periodically: the exception it throws stops the code. The action compares the
        // time, so the timeout does not need a thread of the thread pool
        var timeout = TimeSpan.FromMilliseconds(100);
        var start = Stopwatch.GetTimestamp();
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (Stopwatch.GetElapsedTime(start) > timeout)
                    throw new TimeoutException("The WebAssembly code runs for too long");
            },
        });

        var loop = store.Instantiate(module).GetFunction("loop")!;
        Assert.Throws<TimeoutException>(() => loop.Call());
        #endregion
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Interruption_RecursionWithoutLoops_IsInterrupted(int threshold)
    {
        // 2^60 calls without loops: the functions that make calls check the interruption ($leaf does not need to)
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(10) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func $leaf (param i32) (result i32) (i32.add (local.get 0) (i32.const 1)))
              (func $f (export "f") (param i32) (result i32)
                (if (result i32) (i32.eqz (local.get 0))
                  (then (call $leaf (i32.const 0)))
                  (else
                    (i32.add
                      (call $f (i32.sub (local.get 0) (i32.const 1)))
                      (call $f (i32.sub (local.get 0) (i32.const 1))))))))
            """));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested });
        var f = store.Instantiate(module).GetFunction("f")!;
        Assert.Throws<OperationCanceledException>(() => f.Call(WasmValue.FromI32(60)));
    }

    [Theory]
    [InlineData(-1, "null")]
    [InlineData(-1, "non-null")]
    [InlineData(-1, "cast")]
    [InlineData(-1, "cast-fail")]
    [InlineData(0, "null")]
    [InlineData(0, "cast-fail")]
    [InlineData(100, "null")]
    [InlineData(100, "non-null")]
    public void Interruption_LoopsOfReferenceBranches_AreInterrupted(int threshold, string name)
    {
        // The loops whose backward branch is a br_on_null, br_on_non_null, br_on_cast or br_on_cast_fail (the threshold
        // 100 continues the loop in .NET code after some iterations)
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(10) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (elem declare func $nonNull)
              (func (export "null")
                (loop $l (drop (br_on_null $l (ref.null func)))))
              (func $nonNull (export "non-null")
                ref.func $nonNull
                loop $l (param (ref func))
                  br_on_non_null $l
                end)
              (func (export "cast")
                (ref.i31 (i32.const 1))
                loop $l (param i31ref)
                  br_on_cast $l anyref i31ref
                  drop
                end)
              (func (export "cast-fail")
                ref.null any
                loop $l (param anyref)
                  br_on_cast_fail $l anyref (ref i31)
                  drop
                end))
            """));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested });
        var f = store.Instantiate(module).GetFunction(name)!;
        Assert.Throws<OperationCanceledException>(() => f.Call());
    }

    [Theory]
    [InlineData(-1, "thrown")]
    [InlineData(-1, "called")]
    [InlineData(0, "thrown")]
    [InlineData(0, "called")]
    [InlineData(100, "thrown")]
    [InlineData(100, "called")]
    public void Interruption_LoopsOfCatchClauses_AreInterrupted(int threshold, string name)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(10) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (tag $e)
              (func $throw (throw $e))
              (func (export "thrown")
                (loop $l (try_table (catch_all $l) (throw $e)))
                unreachable)
              (func (export "called")
                (loop $l (try_table (catch $e $l) (call $throw)))
                unreachable))
            """));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested });
        var f = store.Instantiate(module).GetFunction(name)!;
        Assert.Throws<OperationCanceledException>(() => f.Call());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(100)]
    public void Interruption_ActionCallsAFunctionOfTheStore_KeepsTheValuesOfTheInterruptedCode(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory (export "memory") 1)
              (func (export "action") (param i32) (result i32)
                (local i32 i32 i32 i32)
                (local.set 1 (i32.const -1)) (local.set 2 (i32.const -1)) (local.set 3 (i32.const -1)) (local.set 4 (i32.const -1))
                (drop (memory.grow (i32.const 1)))
                (i32.add (i32.add (local.get 1) (local.get 2)) (i32.add (local.get 3) (local.get 4))))
              (func (export "count") (result i32)
                (local $i i32) (local $j i32) (local $k i32)
                (i32.const 1000)
                (loop $l
                  (local.set $i (i32.add (local.get $i) (i32.const 1)))
                  (local.set $j (i32.add (local.get $j) (i32.const 2)))
                  (local.set $k (i32.add (local.get $k) (i32.const 3)))
                  (br_if $l (i32.eqz (i32.load (i32.const 0)))))
                (i32.sub (i32.add (local.get $i) (local.get $j)) (local.get $k))
                (i32.add)))
            """));
        WasmInstance? instance = null;
        var calls = 0;
        var isRunning = false;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (instance is null || isRunning)
                    return;

                isRunning = true;
                try
                {
                    Assert.Equal(-4, instance.GetFunction("action")!.Call(WasmValue.FromI32(1))[0].I32);
                }
                finally
                {
                    isRunning = false;
                }

                // The loop ends after some interruptions
                if (++calls == 5)
                {
                    instance.GetMemory("memory")!.GetSpan()[0] = 1;
                }
            },
        });
        instance = store.Instantiate(module);
        Assert.Equal(1000, instance.GetFunction("count")!.Call()[0].I32);
        Assert.True(calls >= 5);
    }

    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(int.MaxValue, 1)]
    public void Interruption_ActionCallsAFunctionAfterAHostFunctionDid_KeepsTheValuesOfTheInterruptedCode(int threshold, int? osrThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, OsrThreshold = osrThreshold, InterruptsAllLoops = true });
        WasmInstance? instance = null;
        var isRunning = false;
        var calls = 0;
        void CallAction()
        {
            if (instance is null || isRunning)
                return;

            isRunning = true;
            try
            {
                calls++;
                Assert.Equal(-4, instance.GetFunction("action")!.Call(WasmValue.FromI32(1))[0].I32);
            }
            finally
            {
                isRunning = false;
            }
        }

        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = CallAction });
        var host = store.CreateFunction(new WasmFunctionType([], []), (arguments, results) => CallAction());
        instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host))
              (func (export "action") (param i32) (result i32)
                (local i32 i32 i32 i32)
                (local.set 1 (i32.const -1)) (local.set 2 (i32.const -1)) (local.set 3 (i32.const -1)) (local.set 4 (i32.const -1))
                (i32.add (i32.add (local.get 1) (local.get 2)) (i32.add (local.get 3) (local.get 4))))
              (func (export "count") (param $n i32) (result i32)
                (local $i i32) (local $j i32) (local $k i32)
                (local.set $k (i32.const 100000))
                (call $host)
                (i32.const 1000) (i32.const 2000) (i32.const 3000)
                (loop $l
                  (local.set $i (i32.add (local.get $i) (i32.const 1)))
                  (local.set $j (i32.add (local.get $j) (i32.const 2)))
                  (br_if $l (i32.lt_s (local.get $i) (local.get $n))))
                (i32.add (i32.add (local.get $i) (local.get $j)) (local.get $k))
                (i32.add) (i32.add) (i32.add)))
            """)), [host]);
        Assert.Equal(106_030, instance.GetFunction("count")!.Call(WasmValue.FromI32(10))[0].I32);
        Assert.True(calls >= 10);
    }

    [Fact]
    public void Interruption_LoopOfAFunctionNearTheMaximumSize_Continues()
    {
        // The method that continues a loop has more code than the compiled method of the function: it reads all the locals
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0, InterruptsAllLoops = true });
        foreach (var size in new[] { 33_000, 34_000, 35_000 })
        {
            using var store = runtime.CreateStore();
            var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm($"""
                (module
                  (func (export "f") (param $n i32) (result i32)
                    (local $sum i32) {string.Concat(Enumerable.Repeat("(local i32)", 1000))}
                    (loop $l
                      {string.Concat(Enumerable.Repeat("(local.set $sum (i32.add (i32.xor (local.get $sum) (i32.const 1000)) (local.get $n)))", size))}
                      (br_if $l (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                    (local.get $sum)))
                """)));
            var expected = 0;
            for (var n = 3; n > 0; n--)
            {
                for (var i = 0; i < size; i++)
                {
                    expected = (expected ^ 1000) + n;
                }
            }

            Assert.Equal(expected, instance.GetFunction("f")!.Call(WasmValue.FromI32(3))[0].I32);
        }
    }

    [Theory]
    [InlineData("(local.set 1 (i32.add (i32.mul (local.get 1) (i32.const 3)) (call_indirect (param i32) (result i32) (i32.div_u (local.get 1) (i32.const 7)) (i32.const 0))))", 1500)]
    [InlineData("(local.set 1 (i32.add (i32.mul (local.get 1) (i32.const 3)) (call_indirect (param i32) (result i32) (i32.div_u (local.get 1) (i32.const 7)) (i32.const 0))))", 6000)]
    [InlineData("(v128.store (i32.const 0) (i32x4.add (v128.load (i32.const 0)) (call $vector (v128.load (i32.const 32)))))", 1500)]
    [InlineData("(v128.store (i32.const 0) (i32x4.add (v128.load (i32.const 0)) (call $vector (v128.load (i32.const 32)))))", 6000)]
    [InlineData("(v128.store (i32.const 0) (i8x16.shuffle 0 17 2 19 4 21 6 23 8 25 10 27 12 29 14 31 (f64x2.add (v128.load (i32.const 16)) (v128.load (local.get 0))) (i32x4.splat (local.get 0))))", 400)]
    [InlineData("(v128.store (i32.const 0) (i8x16.shuffle 0 17 2 19 4 21 6 23 8 25 10 27 12 29 14 31 (f64x2.add (v128.load (i32.const 16)) (v128.load (local.get 0))) (i32x4.splat (local.get 0))))", 1500)]
    [InlineData("(v128.store (i32.const 0) (i8x16.shuffle 0 17 2 19 4 21 6 23 8 25 10 27 12 29 14 31 (f64x2.add (v128.load (i32.const 16)) (v128.load (local.get 0))) (i32x4.splat (local.get 0))))", 12000)]
    [InlineData("(local.set 1 (i32.add (i32.div_s (i32.xor (local.get 1) (i32.const 5)) (i32.or (local.get 0) (i32.const 1))) (i32.trunc_sat_f64_s (f64.min (f64.convert_i32_s (local.get 1)) (f64.nearest (f64.convert_i32_u (local.get 0)))))))", 4000)]
    [InlineData("(local.set 1 (i32.add (i32.div_s (i32.xor (local.get 1) (i32.const 5)) (i32.or (local.get 0) (i32.const 1))) (i32.trunc_sat_f64_s (f64.min (f64.convert_i32_s (local.get 1)) (f64.nearest (f64.convert_i32_u (local.get 0)))))))", 7000)]
    public void MaxStackSize_RecursionOfAFunctionWithALargeFrame_Traps(string call, int count)
    {
        // The JIT of .NET keeps the values of the calls and of the vectors in the frame: it is larger than the locals of the function
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0 });
        var module = runtime.Compile(WasmRuntime.WatToWasm($"""
            (module
              (memory 1)
              (table 1 funcref)
              (elem (i32.const 0) $scalar)
              (func $scalar (param i32) (result i32) (local.get 0))
              (func $vector (param v128) (result v128) (i8x16.neg (local.get 0)))
              (func $f (export "f") (param i32) (result i32)
                (local i32)
                {string.Concat(Enumerable.Repeat(call, count))}
                (i32.add (local.get 1) (call $f (local.get 0)))))
            """));
        using var store = runtime.CreateStore();
        var f = store.Instantiate(module).GetFunction("f")!;
        Assert.Equal("call stack exhausted", Assert.Throws<WasmTrapException>(() => f.Call(WasmValue.FromI32(0))).Message);
    }

    [Fact]
    public void NarrowValues_CompiledCode_RunsAsTheInterpreter()
    {
        // The JIT of .NET merges the operations with the loads of 1 or 2 bytes and with the sign extensions: some merged
        // operations read 4 bytes, or use the number of bits of the narrow value
        string[] values =
        [
            "(i32.load8_u (local.get 0))", "(i32.load8_s (local.get 0))", "(i32.load16_u (local.get 0))", "(i32.load16_s (local.get 0))",
            "(i32.extend8_s (i32.load (local.get 0)))", "(i32.extend16_s (i32.load (local.get 0)))", "(i32.and (i32.load (local.get 0)) (i32.const 255))",
            "(i32.load8_u (i32.const 65535))", "(i32.load16_s (i32.const 65534))", "(i32.wrap_i64 (i64.load8_s (local.get 0)))",
        ];
        string[] operations =
        [
            "(i32.reinterpret_f32 (f32.reinterpret_i32 {0}))", "(i32.reinterpret_f32 (f32.abs (f32.reinterpret_i32 {0})))",
            "(i32x4.extract_lane 3 (f32x4.splat (f32.reinterpret_i32 {0})))", "(i32x4.extract_lane 1 (f32x4.replace_lane 1 (v128.const i32x4 0 0 0 0) (f32.reinterpret_i32 {0})))",
            "(i32.rotl {0} (i32.const 10))", "(i32.rotl {0} (i32.const 0))", "(i32.rotl {0} (i32.const 31))", "(i32.rotl {0} (local.get 1))",
            "(i32.rotr {0} (i32.const 10))", "(i32.rotr {0} (local.get 1))", "(i32.popcnt {0})", "(i32.clz {0})", "(i32.ctz {0})",
            "(i32.shl {0} (i32.const 20))", "(i32.shr_u {0} (i32.const 5))", "(i32.shr_s {0} (i32.const 5))", "(i32.mul {0} {0})", "(i32.xor {0} (i32.const -1))",
            "(i32.wrap_i64 (i64.rotl (i64.extend_i32_u {0}) (i64.const 10)))", "(i32.wrap_i64 (i64.popcnt (i64.extend_i32_s {0})))",
            "(i32.wrap_i64 (i64.reinterpret_f64 (f64.reinterpret_i64 (i64.extend_i32_s {0}))))", "(i32.reinterpret_f32 (f32.convert_i32_s {0}))", "(i32.reinterpret_f32 (f32.convert_i32_u {0}))",
        ];
        var functions = operations.SelectMany(operation => values.Select(value => string.Format(CultureInfo.InvariantCulture, operation, value))).ToArray();
        var bytes = WasmRuntime.WatToWasm("(module (memory 1) (data (i32.const 0) \"\\11\\92\\33\\94\\72\\ff\\ff\\ff\\00\\80\") (data (i32.const 65532) \"\\5a\\a5\\5a\\a5\")"
            + string.Concat(functions.Select((function, index) => $"(func (export \"f{index}\") (param i32 i32) (result i32) {function})\n")) + ")");
        using var interpreter = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = -1 });
        using var compiler = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0 });
        using var interpreterStore = interpreter.CreateStore();
        using var compilerStore = compiler.CreateStore();
        var interpreted = interpreterStore.Instantiate(interpreter.Compile(bytes));
        var compiled = compilerStore.Instantiate(compiler.Compile(bytes));
        for (var i = 0; i < functions.Length; i++)
        {
            var name = "f" + i.ToString(CultureInfo.InvariantCulture);
            for (var address = 0; address < 7; address++)
            {
                WasmValue[] arguments = [WasmValue.FromI32(address), WasmValue.FromI32(10 + address)];
                Assert.Equal((functions[i], address, interpreted.GetFunction(name)!.Call(arguments)[0].I32), (functions[i], address, compiled.GetFunction(name)!.Call(arguments)[0].I32));
            }
        }
    }

    [Theory]
    [InlineData(20)]
    [InlineData(64)]
    [InlineData(65)]
    [InlineData(100)]
    [InlineData(1000)]
    public void MemoryFill_OfAConstantSize_IsReadByTheNextLoad(int size)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0 });
        var module = runtime.Compile(WasmRuntime.WatToWasm($"""
            (module
              (memory 1)
              (func (export "f") (param i32) (result i32)
                (local i32)
                (local.set 1 (i32.load (i32.const 64)))
                (memory.fill (i32.const 60) (local.get 0) (i32.const {size}))
                (i32.sub (i32.load (i32.const 64)) (local.get 1)))
              (func (export "loop") (param i32) (result i32)
                (local i32 i32)
                (loop $l
                  (local.set 2 (i32.add (local.get 2) (i32.load8_u (i32.const 70))))
                  (memory.fill (i32.const 60) (local.get 1) (i32.const {size}))
                  (br_if $l (i32.lt_u (local.tee 1 (i32.add (local.get 1) (i32.const 1))) (local.get 0))))
                (local.get 2)))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        Assert.Equal(0x0505_0505, instance.GetFunction("f")!.Call(WasmValue.FromI32(5))[0].I32);
        Assert.Equal(5 + (99 * 98 / 2), instance.GetFunction("loop")!.Call(WasmValue.FromI32(100))[0].I32);
    }

    [Fact]
    public void Interruption_Timer_RunsWhileStoresCanBeInterrupted()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(10) });
        Assert.False(runtime.Interruptions.IsRunning);

        using (runtime.CreateStore())
        {
            Assert.False(runtime.Interruptions.IsRunning);
        }

        var first = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => { } });
        var second = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => { } });
        Assert.True(runtime.Interruptions.IsRunning);
        first.Dispose();
        Assert.True(runtime.Interruptions.IsRunning);
        second.Dispose();
        Assert.False(runtime.Interruptions.IsRunning);
    }

    /// <summary>The stores leave the timer in any order, by their index in its list.</summary>
    [Fact]
    public void Interruption_Timer_StoresDisposedInAnyOrder_NotifiesTheOtherOnes()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""));
        var stores = Enumerable.Range(0, 20).Select(_ => runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => throw new TimeoutException("Interrupted") })).ToList();
        foreach (var index in (int[])[0, 18, 7, 7, 0, 14, 3])
        {
            stores[index].Dispose();
            stores[index].Dispose();
            stores.RemoveAt(index);
        }

        foreach (var store in stores)
        {
            Assert.Throws<TimeoutException>(() => store.Instantiate(module).GetFunction("loop")!.Call());
        }

        while (stores.Count > 0)
        {
            Assert.True(runtime.Interruptions.IsRunning);
            stores[stores.Count / 2].Dispose();
            stores.RemoveAt(stores.Count / 2);
        }

        Assert.False(runtime.Interruptions.IsRunning);
    }

    [Fact]
    public void Interruption_WhenTheThreadPoolIsBusy_IsInterrupted()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => throw new TimeoutException("Interrupted") });
        var loop = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""))).GetFunction("loop")!;

        // The blocked work items use the threads of the pool, which adds a few threads per second
        using var release = new ManualResetEventSlim();
        ThreadPool.GetMinThreads(out var threads, out _);
        using var blocked = new CountdownEvent(threads + 1000);
        for (var i = 0; i < blocked.InitialCount; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                release.Wait();
                blocked.Signal();
            }, state: null);
        }

        try
        {
            Assert.Throws<TimeoutException>(() => loop.Call());
        }
        finally
        {
            release.Set();
            blocked.Wait();
        }
    }

    /// <summary>The thread of the interruptions references neither the runtimes nor the stores.</summary>
    [Fact]
    public void Interruption_StoresAndRuntimesThatAreNotDisposed_AreCollected()
    {
        var (runtime, store) = Create();
        for (var i = 0; i < 100 && (runtime.IsAlive || store.IsAlive); i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(10);
        }

        Assert.False(store.IsAlive);
        Assert.False(runtime.IsAlive);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static (WeakReference Runtime, WeakReference Store) Create()
        {
#pragma warning disable CA2000 // Dispose objects before losing scope: the test collects objects that are not disposed
            var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
#pragma warning restore CA2000
            var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => { } });
            return (new WeakReference(runtime), new WeakReference(store));
        }
    }

    /// <summary>
    /// The runtime of .NET suspends the threads to collect the garbage: a compiled loop that it cannot suspend blocks the
    /// whole process, and the thread of the interruptions with it. The loop ends by itself after a few seconds: when the
    /// collection waits for its end, the loop is not interrupted.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("(if (i32.eqz (global.get $zero)) (then (call $started)))")]
    [InlineData("(call $function)")]
    [InlineData("(call_indirect (type $empty) (global.get $zero))")]
    [InlineData("(call_indirect (type $empty) (i32.const 1))")]
    [InlineData("(call_ref $empty (ref.func $function))")]
    [InlineData("(if (global.get $zero) (then (call_indirect (type $empty) (global.get $zero))))")]
    public void Interruption_LoopAfterACall_DoesNotBlockTheGarbageCollector(string code)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0, InterruptionCheckInterval = TimeSpan.FromHours(1) });
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => throw new TimeoutException("Interrupted") });
        using var started = new ManualResetEventSlim();
        var module = runtime.Compile(WasmRuntime.WatToWasm($"""
            (module
              (type $empty (func))
              (import "" "started" (func $started))
              (global $zero (mut i32) (i32.const 0))
              (table funcref (elem $function $started))
              (func $function (type $empty) (global.set $zero (i32.const 0)))
              (func (export "run") (local $i i64)
                (call $started)
                {code}
                (loop $l (br_if $l (i64.ne (local.tee $i (i64.add (local.get $i) (i64.const 1))) (i64.const 20000000000))))))
            """));
        var instance = store.Instantiate(module, [store.CreateFunction(new WasmFunctionType([], []), (_, _) => started.Set())]);
        var run = instance.GetFunction("run")!;
        Exception? exception = null;
        var thread = new Thread(() =>
        {
            try
            {
                run.Call();
            }
            catch (TimeoutException ex)
            {
                exception = ex;
            }
        })
        {
            IsBackground = true,
        };
        thread.Start();
        started.Wait(TestContext.Current.CancellationToken);
        Thread.Sleep(50);

        GC.Collect();
        ((ManagedStore)store).Machine.RequestInterruptCheck();
        thread.Join();
        Assert.IsType<TimeoutException>(exception);
    }

    /// <summary>On the platforms that have no threads, the running code reads the clock.</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(int.MaxValue, 1)]
    public void Interruption_WithoutThreads_ReadsTheClock(int threshold, int? osrThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, OsrThreshold = osrThreshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(5), PollsInterruptions = true });
        var start = Stopwatch.GetTimestamp();
        var calls = new List<TimeSpan>();
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                calls.Add(Stopwatch.GetElapsedTime(start));
                if (calls.Count == 4)
                    throw new TimeoutException("Interrupted");
            },
        });
        Assert.False(runtime.Interruptions.IsRunning);
        var loop = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "loop") (loop $l (br $l))))"""))).GetFunction("loop")!;
        Assert.Throws<TimeoutException>(() => loop.Call());
        Assert.HasCount(4, calls);
        Assert.True(calls[3] >= TimeSpan.FromMilliseconds(20));
    }

    /// <summary>A function without loops that calls the action after its bulk instructions, whose results are the ones of a function that is not interrupted.</summary>
    [Theory]
    [InlineData(-1, "memory.fill")]
    [InlineData(0, "memory.fill")]
    [InlineData(-1, "memory.fill64")]
    [InlineData(0, "memory.fill64")]
    [InlineData(-1, "memory.copy")]
    [InlineData(0, "memory.copy")]
    [InlineData(-1, "memory.copy2")]
    [InlineData(0, "memory.copy2")]
    [InlineData(-1, "memory.init")]
    [InlineData(0, "memory.init")]
    [InlineData(-1, "memory.grow")]
    [InlineData(0, "memory.grow")]
    [InlineData(-1, "table.fill")]
    [InlineData(0, "table.fill")]
    [InlineData(-1, "table.copy")]
    [InlineData(0, "table.copy")]
    [InlineData(-1, "table.init")]
    [InlineData(0, "table.init")]
    [InlineData(-1, "table.grow")]
    [InlineData(0, "table.grow")]
    [InlineData(-1, "array.new")]
    [InlineData(0, "array.new")]
    [InlineData(-1, "array.new-ref")]
    [InlineData(0, "array.new-ref")]
    [InlineData(-1, "array.new_default")]
    [InlineData(0, "array.new_default")]
    [InlineData(-1, "array.new_data")]
    [InlineData(0, "array.new_data")]
    [InlineData(-1, "array.new_elem")]
    [InlineData(0, "array.new_elem")]
    [InlineData(-1, "array.fill")]
    [InlineData(0, "array.fill")]
    [InlineData(-1, "array.copy")]
    [InlineData(0, "array.copy")]
    [InlineData(-1, "array.init_data")]
    [InlineData(0, "array.init_data")]
    [InlineData(-1, "array.init_elem")]
    [InlineData(0, "array.init_elem")]
    public void Interruption_AfterTheBulkInstructions_CallsTheAction(int threshold, string name)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptsAllLoops = true });
        var module = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (type $bytes (array (mut i8)))
              (type $refs (array (mut funcref)))
              (memory $m (export "memory") 1 1000)
              (memory $m2 1)
              (memory $m64 i64 1)
              (table $t 1000 100000 funcref)
              (table $t2 1000 funcref)
              (data $d "{{new string('a', 600)}}")
              (elem $e func {{string.Join(' ', Enumerable.Repeat("$action", 600))}})
              (global $a (ref $bytes) (array.new_default $bytes (i32.const 1000)))
              (global $r (ref $refs) (array.new_default $refs (i32.const 1000)))
              (func $action (export "action")
                (drop (memory.grow $m (i32.const 1)))
                (i32.store $m (i32.const 0) (i32.add (i32.load $m (i32.const 0)) (i32.const 1))))
              (func $store (param i32) (i32.store $m (i32.const 4) (local.get 0)))
              (func (export "empty") (param $n i32) (result i32) (i32.const 1000) (call $store (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.fill") (param $n i32) (result i32) (i32.const 1000) (memory.fill $m (i32.const 100) (i32.const 1) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.fill64") (param $n i32) (result i32) (i32.const 1000) (memory.fill $m64 (i64.const 100) (i32.const 1) (i64.extend_i32_u (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.copy") (param $n i32) (result i32) (i32.const 1000) (memory.copy $m $m (i32.const 100) (i32.const 1000) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.copy2") (param $n i32) (result i32) (i32.const 1000) (memory.copy $m $m2 (i32.const 100) (i32.const 1000) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.init") (param $n i32) (result i32) (i32.const 1000) (memory.init $m $d (i32.const 100) (i32.const 0) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "memory.grow") (param $n i32) (result i32) (i32.const 1000) (drop (memory.grow $m (i32.const 1))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "table.fill") (param $n i32) (result i32) (i32.const 1000) (table.fill $t (i32.const 0) (ref.null func) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "table.copy") (param $n i32) (result i32) (i32.const 1000) (table.copy $t $t2 (i32.const 0) (i32.const 0) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "table.init") (param $n i32) (result i32) (i32.const 1000) (table.init $t $e (i32.const 0) (i32.const 0) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "table.grow") (param $n i32) (result i32) (i32.const 1000) (drop (table.grow $t (ref.null func) (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.new") (param $n i32) (result i32) (i32.const 1000) (drop (array.new $bytes (i32.const 1) (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.new-ref") (param $n i32) (result i32) (i32.const 1000) (drop (array.new $refs (ref.null func) (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.new_default") (param $n i32) (result i32) (i32.const 1000) (drop (array.new_default $bytes (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.new_data") (param $n i32) (result i32) (i32.const 1000) (drop (array.new_data $bytes $d (i32.const 0) (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.new_elem") (param $n i32) (result i32) (i32.const 1000) (drop (array.new_elem $refs $e (i32.const 0) (local.get $n))) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.fill") (param $n i32) (result i32) (i32.const 1000) (array.fill $bytes (global.get $a) (i32.const 0) (i32.const 1) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.copy") (param $n i32) (result i32) (i32.const 1000) (array.copy $bytes $bytes (global.get $a) (i32.const 0) (global.get $a) (i32.const 1) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.init_data") (param $n i32) (result i32) (i32.const 1000) (array.init_data $bytes $d (global.get $a) (i32.const 0) (i32.const 0) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add))
              (func (export "array.init_elem") (param $n i32) (result i32) (i32.const 1000) (array.init_elem $refs $e (global.get $r) (i32.const 0) (i32.const 0) (local.get $n)) (i32.load $m (i32.const 0)) (i32.add)))
            """));
        WasmInstance? instance = null;
        var isRunning = false;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (instance is null || isRunning)
                    return;

                // The action grows the memory, whose address is in the locals of the compiled code
                isRunning = true;
                instance.GetFunction("action")!.Call();
                isRunning = false;
            },
        });
        var created = store.Instantiate(module);
        var count = WasmValue.FromI32(600);

        // The start of a function that makes calls checks the interruption: the ones without calls and loops do not
        created.GetFunction(name)!.Call(count);
        instance = created;
        var checksOfTheStart = threshold < 0 ? 1 : 0;
        Assert.Equal(1000 + checksOfTheStart + 1, created.GetFunction(name)!.Call(count)[0].I32);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Interruption_BulkInstructionsWithoutLoops_AreInterrupted(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptsAllLoops = true });
        var checks = 0;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (++checks == 4)
                    throw new TimeoutException("Interrupted");
            },
        });
        var fills = string.Concat(Enumerable.Range(1, 40).Select(i => $"(memory.fill (i32.const 0) (i32.const {i}) (i32.const 65536))"));
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm($"""(module (memory (export "memory") 1) (func (export "f") {fills}))""")));
        Assert.Throws<TimeoutException>(() => instance.GetFunction("f")!.Call());
        Assert.Equal(threshold < 0 ? 3 : 4, instance.GetMemory("memory")!.GetSpan()[0]);
    }

    [Fact]
    public void Interruption_OnlyTheStoresWithAnAction_AreInterrupted()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.FromMilliseconds(10) });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func (export "count") (param i32) (result i32)
                (loop $next
                  (br_if $next (local.tee 0 (i32.sub (local.get 0) (i32.const 1)))))
                (local.get 0))
              (func (export "spin")
                (loop $next (br $next))))
            """));
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        using var interrupted = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = cancellation.Token.ThrowIfCancellationRequested });
        using var other = runtime.CreateStore();
        var count = other.Instantiate(module).GetFunction("count")!;
        var spin = interrupted.Instantiate(module).GetFunction("spin")!;

        // The loop does not end: the call returns only when the store is interrupted, however late the timers of a busy
        // machine run
        Assert.Throws<OperationCanceledException>(() => spin.Call());
        Assert.Equal(0, count.Call(WasmValue.FromI32(1_000_000))[0].I32);
    }

    [Fact]
    public void Documentation_InterruptionOfHostFunctions()
    {
        #region WasmEngine_InterruptionOfHostFunctions
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "host" "wait" (func $wait))
              (func (export "run") (call $wait)))
            """));

        var timeout = TimeSpan.FromMilliseconds(100);
        var start = Stopwatch.GetTimestamp();
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (Stopwatch.GetElapsedTime(start) > timeout)
                    throw new TimeoutException("The WebAssembly code runs for too long");
            },
        });

        // A host function that waits calls CheckInterrupt while it waits: the exception of the action stops the code
        var wait = store.CreateFunction(new WasmFunctionType([], []), (caller, arguments, results) =>
        {
            while (true)
            {
                caller.Store.CheckInterrupt();
                Thread.Sleep(10);
            }
        });
        var run = store.Instantiate(module, [wait]).GetFunction("run")!;
        Assert.Throws<TimeoutException>(() => run.Call());
        #endregion
    }

    [Fact]
    public void Interruption_CheckInterrupt_CallsTheActionOfTheStore()
    {
        using var meterFactory = new TestMeterFactory();
        using var collector = new MetricCollector(meterFactory);
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { MeterFactory = meterFactory });

        // Without an action, CheckInterrupt does nothing
        using var store = runtime.CreateStore();
        store.CheckInterrupt();

        var calls = 0;
        var interrupt = false;
        using var interrupted = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                calls++;
                if (interrupt)
                    throw new OperationCanceledException();
            },
        });
        interrupted.CheckInterrupt();
        Assert.Equal(1, calls);
        Assert.Equal(0, collector.Sum(WasmEngineTelemetry.InterruptionsName));

        // The exception of the action is thrown, and counted as an interruption
        interrupt = true;
        Assert.Throws<OperationCanceledException>(interrupted.CheckInterrupt);
        Assert.Equal(2, calls);
        Assert.Equal(1, collector.Sum(WasmEngineTelemetry.InterruptionsName));
    }

    [Fact]
    public void Documentation_Compilation()
    {
        #region WasmEngine_Compilation
        // A function is interpreted, and compiled to .NET code once it is called CompilationThreshold times (when the
        // platform supports dynamic code)
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 10 });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func $fib (export "fib") (param i32) (result i32)
                (if (result i32) (i32.lt_u (local.get 0) (i32.const 2))
                  (then (local.get 0))
                  (else
                    (i32.add
                      (call $fib (i32.sub (local.get 0) (i32.const 1)))
                      (call $fib (i32.sub (local.get 0) (i32.const 2))))))))
            """));
        using var store = runtime.CreateStore();
        var fib = store.Instantiate(module).GetFunction("fib")!;
        Assert.Equal(6765, fib.Call(WasmValue.FromI32(20))[0].I32);
        #endregion

        Assert.Equal(System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported, ((CodeFunction)fib).Code.Compiled is not null);
    }

    [Fact]
    public void Documentation_CodeCache()
    {
        #region WasmEngine_CodeCache
        var bytes = WasmRuntime.WatToWasm("""
            (module
              (func (export "add") (param i32 i32) (result i32)
                (i32.add (local.get 0) (local.get 1))))
            """);

        // The first run compiles the module from its binary, and saves its code cache (e.g. in a file)
        byte[] codeCache;
        using (var runtime = new WasmRuntime())
        {
            var module = runtime.Compile(bytes);
            Assert.False(module.IsLoadedFromCodeCache);
            codeCache = module.CreateCodeCache();
        }

        // A later run gives the cache with the same binary: the code is not validated and compiled again. A cache that
        // does not match the binary or the build of the engine is ignored: the module is compiled from its binary.
        using (var runtime = new WasmRuntime())
        {
            var module = runtime.Compile(bytes, codeCache);
            Assert.True(module.IsLoadedFromCodeCache);

            using var store = runtime.CreateStore();
            var add = store.Instantiate(module).GetFunction("add")!;
            Assert.Equal(42, add.Call(WasmValue.FromI32(40), WasmValue.FromI32(2))[0].I32);
        }
        #endregion
    }

    private const string CodeCacheModule = """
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
        """;

    [Fact]
    public void CodeCache_LoadsTheSameCode()
    {
        var bytes = WasmRuntime.WatToWasm(CodeCacheModule);
        using var runtime = new WasmRuntime();
        var compiled = (ManagedModule)runtime.Compile(bytes);
        var cache = compiled.CreateCodeCache();

        using var otherRuntime = new WasmRuntime();
        var loaded = (ManagedModule)otherRuntime.Compile(bytes, cache);
        Assert.True(loaded.IsLoadedFromCodeCache);
        Assert.Equal(cache, loaded.CreateCodeCache());

        Assert.HasCount(compiled.Info.Code.Count, loaded.Info.Code);
        for (var i = 0; i < compiled.Info.Code.Count; i++)
        {
            var expected = compiled.Info.Code[i];
            var actual = loaded.Info.Code[i];
            Assert.Equal(expected.Name, actual.Name);
            Assert.Equal(expected.MaxStackHeight, actual.MaxStackHeight);
            Assert.Equal(expected.ParameterCount, actual.ParameterCount);
            Assert.HasCount(expected.Results.Length, actual.Results);

            // The stack is computed from the binary, which both modules have
            var expectedStack = expected.GetStack(compiled.Info);
            var actualStack = actual.GetStack(loaded.Info);
            Assert.NotNull(expectedStack);
            Assert.NotNull(actualStack);
            Assert.HasCount(expected.Code.Length, expectedStack.Heights);
            Assert.Equal(expectedStack.Heights, actualStack.Heights);
            Assert.Equal(expectedStack.Pops, actualStack.Pops);
            Assert.Equal(expected.BranchTables, actual.BranchTables);
            Assert.Equal(expected.Locals.Length, actual.Locals.Length);
            for (var j = 0; j < expected.Locals.Length; j++)
            {
                Assert.Equal(expected.Locals[j].Code, actual.Locals[j].Code);
                Assert.Equal(expected.Locals[j].Nullable, actual.Locals[j].Nullable);
                Assert.Equal(expected.Locals[j].Heap, actual.Locals[j].Heap);
                Assert.Equal(expected.Locals[j].Defined is null, actual.Locals[j].Defined is null);
            }

            Assert.HasCount(expected.Handlers.Length, actual.Handlers);
            for (var j = 0; j < expected.Handlers.Length; j++)
            {
                Assert.Equal(expected.Handlers[j].Start, actual.Handlers[j].Start);
                Assert.Equal(expected.Handlers[j].End, actual.Handlers[j].End);
                Assert.Equal(expected.Handlers[j].Catches, actual.Handlers[j].Catches);
            }

            Assert.HasCount(expected.Code.Length, actual.Code);
            for (var j = 0; j < expected.Code.Length; j++)
            {
                var (e, a) = (expected.Code[j], actual.Code[j]);
                Assert.Equal((e.Op, e.Flags, e.I0, e.I1, e.I2), (a.Op, a.Flags, a.I0, a.I1, a.I2));
            }
        }

        // The instructions refer to the types of the module by index
        var loadedTypes = loaded.Info.Code.SelectMany(code => code.Code).Where(instr => instr.Op is Op.StructNew or Op.StructGet or Op.CallIndirect).Select(instr => loaded.Types[instr.I1]).ToList();
        Assert.Equal([true, false], loadedTypes.Select(type => type.IsStruct).Distinct());
        Assert.Equal(loaded.Info.Types, loaded.Types);

        foreach (var (module, moduleRuntime) in new[] { (compiled, runtime), (loaded, otherRuntime) })
        {
            using var store = moduleRuntime.CreateStore();
            var instance = store.Instantiate(module);
            var run = instance.GetFunction("run")!;
            Assert.Equal(3, run.Call(WasmValue.FromI32(0))[0].I32);
            Assert.Equal(5, run.Call(WasmValue.FromI32(1))[0].I32);
            Assert.Equal(53, run.Call(WasmValue.FromI32(5))[0].I32);
            Assert.Equal(-81985529216486896L, instance.GetFunction("big")!.Call()[0].I64);
        }
    }

    [Fact]
    public void CodeCache_KeepsTheLocalsOfTheExceptions()
    {
        // The compiler adds a local of the type of the last one: they are a single run of locals in the cache too
        var bytes = WasmRuntime.WatToWasm("""
            (module (tag $e)
              (func (export "run") (local exnref)
                (try (do (throw $e)) (catch_all (nop)))))
            """);
        using var runtime = new WasmRuntime();
        var compiled = (ManagedModule)runtime.Compile(bytes);
        var cache = compiled.CreateCodeCache();

        using var otherRuntime = new WasmRuntime();
        var loaded = (ManagedModule)otherRuntime.Compile(bytes, cache);
        Assert.True(loaded.IsLoadedFromCodeCache);
        Assert.Equal(cache, loaded.CreateCodeCache());
        Assert.Equal(compiled.EstimatedMemorySize, loaded.EstimatedMemorySize);
    }

    [Fact]
    public void CodeCache_DecodesTheFunctionsWhenTheyAreUsed()
    {
        var bytes = WasmRuntime.WatToWasm(CodeCacheModule);
        using var runtime = new WasmRuntime();
        var cache = runtime.Compile(bytes).CreateCodeCache();
        var module = (ManagedModule)runtime.Compile(bytes, cache);

        // The module keeps a copy of the cache
        cache.AsSpan().Clear();
        Assert.True(module.Info.ThrowsExceptions);
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        Assert.All(module.Info.Code, code => Assert.False(code.IsDecoded));

        Assert.Equal(3, instance.GetFunction("run")!.Call(WasmValue.FromI32(0))[0].I32);
        Assert.Equal([true, false, true, false], module.Info.Code.Select(code => code.IsDecoded));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void CodeCache_FunctionsDecodedBySeveralThreads(int threshold)
    {
        var bytes = WasmRuntime.WatToWasm(CodeCacheModule);
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var cache = runtime.Compile(bytes).CreateCodeCache();
        for (var i = 0; i < 20; i++)
        {
            var module = runtime.Compile(bytes, cache);
            Assert.True(module.IsLoadedFromCodeCache);
            using var barrier = new Barrier(4);
            var results = new int[4][];
            var threads = Enumerable.Range(0, results.Length).Select(index => new Thread(() =>
            {
                using var store = runtime.CreateStore();
                var run = store.Instantiate(module).GetFunction("run")!;
                barrier.SignalAndWait();
                results[index] = [run.Call(WasmValue.FromI32(0))[0].I32, run.Call(WasmValue.FromI32(1))[0].I32, run.Call(WasmValue.FromI32(5))[0].I32];
            })).ToList();
            threads.ForEach(thread => thread.Start());
            threads.ForEach(thread => thread.Join());
            Assert.All(results, result => Assert.Equal([3, 5, 53], result));
        }
    }

    [Fact]
    public void CodeCache_MalformedCodeWithAValidHash_Throws()
    {
        var bytes = WasmRuntime.WatToWasm("""(module (func (export "f") (result i32) (i32.const 1)))""");
        using var runtime = new WasmRuntime();
        var cache = runtime.Compile(bytes).CreateCodeCache();

        // The number of instructions is the first byte of the code, which is the end of the cache
        var instructions = cache.AsSpan().LastIndexOf([(byte)2, (byte)Op.I32Const]);
        cache[instructions] = 1;
        System.Security.Cryptography.SHA256.HashData(cache.AsSpan(..^CodeCache.HashSize), cache.AsSpan(^CodeCache.HashSize..));
        using var store = runtime.CreateStore();
        var function = store.Instantiate(runtime.Compile(bytes, cache)).GetFunction("f")!;
        Assert.Throws<InvalidOperationException>(() => function.Call());
    }

    [Fact]
    public void EstimatedMemorySize_DependsOnTheContentOfTheModule()
    {
        // 1,000 functions of 1,000 instructions, of 16 bytes each
        byte[] body = [0, .. Enumerable.Repeat<byte[]>([0x41, 0, 0x1A], 500).SelectMany(bytes => bytes), 0x0B];
        var bytes = CreateModule((1, [1, 0x60, 0, 0]), (3, Repeat(1000, 0)), (10, Repeat(1000, [.. U32(body.Length), .. body])));
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(bytes);
        Assert.InRange(module.EstimatedMemorySize, bytes.Length + 16_000_000, bytes.Length + 17_000_000);
        Assert.Equal(module.EstimatedMemorySize, runtime.Compile(bytes, module.CreateCodeCache()).EstimatedMemorySize);

        var empty = runtime.Compile(WasmRuntime.WatToWasm("(module)"));
        Assert.InRange(empty.EstimatedMemorySize, 8, 1000);
    }

    [Theory]
    [InlineData("(module (func (result i32) unreachable))")]
    [InlineData("(module (func (result (ref any)) unreachable unreachable))")]
    [InlineData("(module (func (result i32 i64) (block unreachable) unreachable))")]
    public void GetStack_EndOfUnreachableCodeIsInTheStackOfTheFunction(string text)
    {
        // Fuzz regression: the end of a function returns its results, which no instruction pushed
        using var runtime = new WasmRuntime();
        var module = (ManagedModule)runtime.Compile(WasmRuntime.WatToWasm(text));
        var code = Assert.Single(module.Info.Code);
        var stack = code.GetStack(module.Info);
        Assert.NotNull(stack);
        Assert.Equal(code.Results.Length, stack.Heights[^1]);
        for (var i = 0; i < code.Code.Length; i++)
        {
            Assert.InRange(stack.Pops[i], 0, stack.Heights[i]);
            Assert.InRange(stack.Heights[i], 0, code.MaxStackHeight);
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("truncated")]
    [InlineData("corrupted")]
    [InlineData("other-module")]
    public void CodeCache_WhenItDoesNotMatch_CompilesTheBinary(string kind)
    {
        var bytes = WasmRuntime.WatToWasm(CodeCacheModule);
        using var runtime = new WasmRuntime();
        var cache = runtime.Compile(bytes).CreateCodeCache();
        cache = kind switch
        {
            "empty" => [],
            "truncated" => cache[..^1],
            "corrupted" => [.. cache[..(cache.Length / 2)], (byte)(cache[cache.Length / 2] ^ 1), .. cache[((cache.Length / 2) + 1)..]],
            _ => runtime.Compile(WasmRuntime.WatToWasm("(module (func (export \"f\")))")).CreateCodeCache(),
        };

        var module = runtime.Compile(bytes, cache);
        Assert.False(module.IsLoadedFromCodeCache);
        using var store = runtime.CreateStore();
        Assert.Equal(53, store.Instantiate(module).GetFunction("run")!.Call(WasmValue.FromI32(5))[0].I32);
    }

    [Fact]
    public void CodeCache_WhenTheBinaryIsNotValid_Throws()
    {
        using var runtime = new WasmRuntime();
        var cache = runtime.Compile(WasmRuntime.WatToWasm(CodeCacheModule)).CreateCodeCache();
        Assert.Throws<WasmCompileException>(() => runtime.Compile([0, 0x61, 0x73, 0x6D, 2, 0, 0, 0], cache));
    }

    [Fact]
    public void Compile_AfterAnInvalidFunction_ValidatesTheNextModulesFromAnEmptyState()
    {
        // The validator reuses its blocks and its operand stack: a function that fails in nested blocks, with a value of a
        // concrete reference type on the stack, must not change the validation or the branches of the next functions
        const string Valid = """
            (module
              (func (export "run") (param $n i32) (result i32)
                (block $outer (result i32)
                  (block $inner (result i32)
                    (br_if $outer (i32.const 10) (i32.eqz (local.get $n)))
                    (br_table $inner $outer (i32.const 20) (i32.sub (local.get $n) (i32.const 1))))
                  (i32.const 1)
                  (i32.add))))
            """;
        const string Invalid = """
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
            """;

        using var runtime = new WasmRuntime();
        for (var i = 0; i < 3; i++)
        {
            Assert.Throws<WasmCompileException>(() => runtime.Compile(WasmRuntime.WatToWasm(Invalid)));
            using var store = runtime.CreateStore();
            var run = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm(Valid))).GetFunction("run")!;
            Assert.Equal(10, run.Call(WasmValue.FromI32(0))[0].I32);
            Assert.Equal(21, run.Call(WasmValue.FromI32(1))[0].I32);
            Assert.Equal(20, run.Call(WasmValue.FromI32(2))[0].I32);
        }
    }

    [Fact]
    public void Documentation_CompilationLimits()
    {
        #region WasmEngine_CompilationLimits
        using var runtime = new WasmRuntime(new WasmRuntimeOptions
        {
            MaxModuleSize = 10 * 1024 * 1024,
            MaxModuleFunctions = 50_000,
            MaxModuleMemories = 1,
        });

        // The token cancels a compilation that takes too long
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var module = runtime.Compile(WasmRuntime.WatToWasm("(module (memory 1))"), cancellation.Token);
        Assert.True(module.EstimatedMemorySize < 10_000);

        // A module that exceeds a limit is not valid
        var twoMemories = WasmRuntime.WatToWasm("(module (memory 1) (memory 1))");
        Assert.False(runtime.Validate(twoMemories));
        Assert.Throws<WasmCompileException>(() => runtime.Compile(twoMemories, cancellation.Token));
        #endregion
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Locals_RunsOfSeveralTypes(int threshold)
    {
        // The locals are 2 parameters, then runs of 1, 299, 1, 700 and 10 locals
        static string Local(string type, int count) => "(local " + string.Join(' ', Enumerable.Repeat(type, count)) + ")";
        var bytes = WasmRuntime.WatToWasm($$"""
            (module
              (type $s (struct (field i32)))
              (func (export "run") (param i32 f64) (result i32 i64 f64 i64 i32 i32)
                {{Local("i32", 1)}} {{Local("i64", 299)}} {{Local("f64", 1)}} {{Local("i64", 700)}} {{Local("(ref $s)", 10)}}
                (local.set 2 (i32.add (local.get 2) (local.get 0)))
                (local.set 3 (i64.const 3))
                (local.set 301 (i64.add (local.get 301) (local.get 3)))
                (local.set 302 (f64.add (local.get 302) (local.get 1)))
                (local.set 303 (i64.const 303))
                (local.set 1002 (i64.add (local.get 1002) (local.get 303)))
                (local.set 1012 (struct.new $s (i32.const 1012)))
                (local.get 2) (local.get 301) (local.get 302) (local.get 1002)
                (struct.get $s 0 (local.get 1012))
                (i64.eqz (local.get 1001))))
            """);
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var compiled = runtime.Compile(bytes);
        foreach (var module in new[] { compiled, runtime.Compile(bytes, compiled.CreateCodeCache()) })
        {
            var code = Assert.Single(((ManagedModule)module).Info.Code);
            Assert.Equal(1013, code.Locals.Length);
            Assert.Equal([3, 302, 303, 1003, 1013], code.Locals.Runs.ToArray().Select(run => run.End));
            Assert.Equal([ValueCode.I32, ValueCode.F64, ValueCode.I32, ValueCode.I64, ValueCode.I64, ValueCode.F64, ValueCode.I64, ValueCode.I64, ValueCode.Ref, ValueCode.Ref], new[] { 0, 1, 2, 3, 301, 302, 303, 1002, 1003, 1012 }.Select(index => code.Locals[index].Code));

            using var store = runtime.CreateStore();
            var run = store.Instantiate(module).GetFunction("run")!;
            for (var i = 0; i < 2; i++)
            {
                var results = run.Call(WasmValue.FromI32(7), WasmValue.FromF64(1.5));
                Assert.Equal((7, 3L, 1.5, 303L, 1012, 1), (results[0].I32, results[1].I64, results[2].F64, results[3].I64, results[4].I32, results[5].I32));
            }
        }
    }

    [Theory]
    [InlineData("(local.get 300)", false)]
    [InlineData("(local.set 300 (local.get 0)) (local.get 300)", true)]
    [InlineData("(local.get 0)", true)]
    [InlineData("(local.set 300 (local.get 0)) (local.get 299)", false)]
    [InlineData("(block (local.set 300 (local.get 0))) (local.get 300)", false)]
    [InlineData("(local.set 301 (local.get 0)) (local.get 0)", false)]
    public void Validate_LocalsWithoutDefaultValue_AreSetBeforeTheyAreRead(string code, bool expected)
    {
        // The locals 1 to 300 are not nullable. The validator reuses the state of the locals: the previous functions do not change it
        var locals = string.Concat(Enumerable.Repeat(" (ref $s)", 300));
        var bytes = WasmRuntime.WatToWasm($"(module (type $s (struct)) (func (param (ref $s)) (result (ref $s)) (local{locals}) {code}))");
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(expected, Runtime.Validate(bytes));
        }
    }

    [Fact]
    public void Compile_FunctionsWithManyLocals_UseTheMemoryOfTheirDeclarations()
    {
        // 5,000 functions of 50,000 locals in 40 KB: an array of the types of the locals would use 4 GB
        const int Count = 5000;
        byte[] function = [6, 1, .. U32(50_000), 0x7F, 0x0B];
        var bytes = CreateModule((1, [1, 0x60, 0, 0]), (3, Repeat(Count, 0)), (10, Repeat(Count, function)));
        using var runtime = new WasmRuntime();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(runtime.Validate(bytes));
        var module = runtime.Compile(bytes);
        var cache = module.CreateCodeCache();
        Assert.True(runtime.Compile(bytes, cache).IsLoadedFromCodeCache);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 100_000_000);
        Assert.InRange(cache.Length, 0, 200_000);
        Assert.InRange(module.EstimatedMemorySize, 0, 10_000_000);

        // The maximum is 50,000 locals by function
        Assert.False(runtime.Validate(CreateModule((1, [1, 0x60, 0, 0]), (3, [1, 0]), (10, CodeSection([1, .. U32(50_001), 0x7F, 0x0B])))));
    }

    [Theory]
    [InlineData("parameters", 1000)]
    [InlineData("results", 1000)]
    [InlineData("fields", 10_000)]
    [InlineData("supertypes", 63)]
    [InlineData("supertypes-of-a-group", 63)]
    [InlineData("supertypes-of-two-groups", 63)]
    [InlineData("tables", 100_000)]
    [InlineData("memories", 100)]
    [InlineData("data-segments", 100_000)]
    public void Compile_LimitsOfTheJavaScriptApi(string kind, int maximum)
    {
        Assert.True(Runtime.Validate(Create(maximum)));
        _ = Runtime.Compile(Create(maximum));

        Assert.False(Runtime.Validate(Create(maximum + 1)));
        Assert.Throws<WasmCompileException>(() => Runtime.Compile(Create(maximum + 1)));

        byte[] Create(int count)
        {
            // A struct type without fields, whose supertype is the previous type, except for the first one
            byte[] SubTypes(int start, int count) => [.. Enumerable.Range(start, count).SelectMany(index => index == 0 ? (byte[])[0x50, 0, 0x5F, 0] : [0x50, 1, .. U32(index - 1), 0x5F, 0])];
            return kind switch
            {
                "parameters" => CreateModule((1, [1, 0x60, .. Repeat(count, 0x7F), 0])),
                "results" => CreateModule((1, [1, 0x60, 0, .. Repeat(count, 0x7F)])),
                "fields" => CreateModule((1, [1, 0x5F, .. Repeat(count, 0x7F, 0)])),
                "supertypes" => CreateModule((1, [.. U32(count + 1), .. SubTypes(0, count + 1)])),
                "supertypes-of-a-group" => CreateModule((1, [1, 0x4E, .. U32(count + 1), .. SubTypes(0, count + 1)])),
                "supertypes-of-two-groups" => CreateModule((1, [2, 0x4E, 40, .. SubTypes(0, 40), 0x4E, .. U32(count + 1 - 40), .. SubTypes(40, count + 1 - 40)])),
                "tables" => CreateModule((4, Repeat(count, 0x70, 0, 0))),
                "memories" => CreateModule((5, Repeat(count, 0, 0))),
                _ => CreateModule((11, Repeat(count, 1, 0))),
            };
        }
    }

    [Theory]
    [InlineData("size")]
    [InlineData("types")]
    [InlineData("types-of-a-group")]
    [InlineData("functions")]
    [InlineData("imported-functions")]
    [InlineData("tables")]
    [InlineData("imported-tables")]
    [InlineData("memories")]
    [InlineData("imported-memories")]
    public void Compile_LimitsOfTheOptions(string kind)
    {
        // Each module has 3 items of its kind
        var text = kind switch
        {
            "types" => "(type (func)) (type (struct)) (type (array i32))",
            "types-of-a-group" => "(rec (type (func)) (type (struct)) (type (array i32)))",
            "functions" => "(func) (func) (func)",
            "imported-functions" => """(import "a" "b" (func)) (import "a" "c" (func)) (func)""",
            "tables" => "(table 1 funcref) (table 1 funcref) (table 1 funcref)",
            "imported-tables" => """(import "a" "b" (table 1 funcref)) (import "a" "c" (table 1 funcref)) (table 1 funcref)""",
            "memories" => "(memory 1) (memory 1) (memory 1)",
            "imported-memories" => """(import "a" "b" (memory 1)) (import "a" "c" (memory 1)) (memory 1)""",
            _ => "",
        };
        var bytes = WasmRuntime.WatToWasm("(module " + text + ")");
        var component = WasmRuntime.WatToWasm("(component (core module " + text + "))");
        var cache = Runtime.Compile(bytes).CreateCodeCache();

        using var allowed = new WasmRuntime(CreateOptions(3, component.Length));
        Assert.True(allowed.Validate(bytes));
        Assert.True(allowed.Compile(bytes, cache).IsLoadedFromCodeCache);
        _ = allowed.CompileComponent(component);

        using var limited = new WasmRuntime(CreateOptions(2, bytes.Length - 1));
        Assert.False(limited.Validate(bytes));
        Assert.Throws<WasmCompileException>(() => limited.Compile(bytes));
        Assert.Throws<WasmCompileException>(() => limited.Compile(bytes.AsSpan()));
        Assert.Throws<WasmCompileException>(() => limited.Compile(bytes, cache));
        Assert.Throws<WasmCompileException>(() => limited.CompileComponent(component));

        WasmRuntimeOptions CreateOptions(int count, long size) => kind switch
        {
            "types" or "types-of-a-group" => new() { MaxModuleTypes = count },
            "functions" or "imported-functions" => new() { MaxModuleFunctions = count },
            "tables" or "imported-tables" => new() { MaxModuleTables = count },
            "memories" or "imported-memories" => new() { MaxModuleMemories = count },
            _ => new() { MaxModuleSize = size },
        };
    }

    [Fact]
    public void Validate_CallsThatPushManyResults_HaveAMaximumNumberOfOperands()
    {
        // Each call of 2 bytes pushes 1,000 values. The unreachable instruction removes them: only their number is not valid
        var types = (byte[])[1, 0x60, 0, .. Repeat(1000, 0x7F)];
        byte[] CreateCalls(int count) => CreateModule((1, types), (3, [1, 0]), (10, CodeSection([0, .. Enumerable.Repeat<byte[]>([0x10, 0], count).SelectMany(bytes => bytes), 0x00, 0x0B])));
        Assert.True(Runtime.Validate(CreateCalls(500)));
        Assert.False(Runtime.Validate(CreateCalls(3000)));
        Assert.Contains("too many operands", Assert.Throws<WasmCompileException>(() => Runtime.Compile(CreateCalls(3000))).Message);

        // The values that are dropped are not on the stack
        Assert.True(Runtime.Validate(CreateModule((1, types), (3, [1, 0]), (10, CodeSection([0, .. Enumerable.Repeat<byte[]>([0x10, 0, .. Enumerable.Repeat((byte)0x1A, 1000)], 1000).SelectMany(bytes => bytes), 0x10, 0, 0x0B])))));
    }

    [Fact]
    public void Validate_BranchTableWithManyTargets_ChecksEachLabelOnce()
    {
        // 100,000 targets, whose label has 1,000 values: checking them for each target would allocate 1.6 GB
        byte[] body =
        [
            0, 0x02, 0,
            .. Enumerable.Repeat<byte[]>([0x41, 0], 1001).SelectMany(bytes => bytes),
            0x0E, .. Repeat(100_000, 0), 0,
            0x0B, 0x0B,
        ];
        var bytes = CreateModule((1, [1, 0x60, 0, .. Repeat(1000, 0x7F)]), (3, [1, 0]), (10, CodeSection(body)));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.True(Runtime.Validate(bytes));
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 100_000_000);
    }

    [Theory]
    [InlineData("(block $a (result i32) (block $b (result i64) (br_table $a $a (i32.const 1) (i32.const 0))) (drop) (i32.const 1)) (drop)", true)]
    [InlineData("(block $a (result i32) (block $b (result i64) (br_table $a $a $b (i32.const 1) (i32.const 0))) (drop) (i32.const 1)) (drop)", false)]
    [InlineData("(block $a (result i32) (block $b (result i64) (br_table $a $b $a (unreachable))) (drop) (i32.const 1)) (drop)", true)]
    [InlineData("(block $a (result i32) (block $b (result i64) (br_table $a $b $a (unreachable) (i32.const 1) (i32.const 0))) (drop) (i32.const 1)) (drop)", false)]
    [InlineData("(block $a (result i32) (block $b (br_table $a $b (i32.const 1) (i32.const 0))) (i32.const 1)) (drop)", false)]
    [InlineData("(block $a (result i32 i64) (br_table $a $a (i64.const 1) (i32.const 0))) (drop) (drop)", false)]
    [InlineData("(block $a (result i32 i64) (br_table $a $a (unreachable) (i64.const 1) (i32.const 0))) (drop) (drop)", true)]
    [InlineData("(block $a (result i32 i64) (br_table $a $a (unreachable) (i32.const 1) (i32.const 0))) (drop) (drop)", false)]
    [InlineData("(block $a (result i32) (i32.const 1) (block $b (br_table $a $a (i32.const 0))) (drop) (i32.const 1)) (drop)", false)]
    public void Validate_BranchTable_ChecksTheOperandsOfTheLabels(string code, bool expected)
        => Assert.Equal(expected, Runtime.Validate(WasmRuntime.WatToWasm("(module (func " + code + "))")));

    [Fact]
    public void Compile_CancelledInAFunction_Throws()
    {
        // A function and a constant expression of 10,000 instructions
        var nops = Enumerable.Repeat((byte)0x01, 10_000).ToArray();
        var module = ((ManagedModule)Compile("(module (func))")).Info;
        Assert.Throws<OperationCanceledException>(() =>
        {
            var reader = new WasmReader([.. nops, 0x0B], 0, nops.Length + 1);
            FunctionCompiler.CompileFunction(module, ref reader, module.Functions[0], LocalTypes.Empty, new CancellationToken(canceled: true));
        });

        byte[] additions = [0x41, 0, .. Enumerable.Repeat<byte[]>([0x41, 1, 0x6A], 5000).SelectMany(bytes => bytes), 0x0B];
        Assert.Throws<OperationCanceledException>(() =>
        {
            var reader = new WasmReader(additions, 0, additions.Length);
            FunctionCompiler.CompileConstant(module, ref reader, ValType.I32, globalLimit: 0, new CancellationToken(canceled: true));
        });
    }

    [Fact]
    public void Compile_Cancelled_Throws()
    {
        var bytes = WasmRuntime.WatToWasm(CodeCacheModule);
        var cache = Runtime.Compile(bytes).CreateCodeCache();
        var token = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => Runtime.Validate(bytes, token));
        Assert.Throws<OperationCanceledException>(() => Runtime.Compile(bytes, token));
        Assert.Throws<OperationCanceledException>(() => Runtime.Compile(bytes, cache, token));
    }

    [Fact]
    public void Compile_DataSegments_AreNotCopied()
    {
        const int Size = 50_000_000;
        var bytes = CreateModule((11, [2, 1, .. U32(Size), .. new byte[Size], 1, 0]));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var module = Runtime.Compile(bytes);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 5_000_000);
        Assert.Equal([Size, 0], ((ManagedModule)module).Info.Data.Select(segment => segment.Bytes.Length));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Casts_DeepHierarchyOfSeveralModules(int threshold)
    {
        // The types have 63 supertypes, in groups that both modules have; the second hierarchy has another root
        static string Types(string name, string field) => $"(type ${name}0 (sub (struct (field {field}))))" + string.Concat(Enumerable.Range(1, 63).Select(index => $"(type ${name}{index} (sub ${name}{index - 1} (struct (field {field}))))"));
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var values = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module {{Types("a", "i32")}} {{Types("b", "i64")}}
              (func (export "a63") (result anyref) (struct.new_default $a63))
              (func (export "a31") (result anyref) (struct.new_default $a31))
              (func (export "b63") (result anyref) (struct.new_default $b63)))
            """));
        var tests = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module {{Types("b", "i64")}} {{Types("a", "i32")}}
              (func (export "test") (param anyref) (result i32 i32 i32 i32)
                (ref.test (ref $a0) (local.get 0)) (ref.test (ref $a31) (local.get 0)) (ref.test (ref $a32) (local.get 0)) (ref.test (ref $a63) (local.get 0))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(values);
        var test = store.Instantiate(tests).GetFunction("test")!;
        Assert.Equal([1, 1, 1, 1], Test("a63"));
        Assert.Equal([1, 1, 0, 0], Test("a31"));
        Assert.Equal([0, 0, 0, 0], Test("b63"));

        IEnumerable<int> Test(string name) => test.Call(instance.GetFunction(name)!.Call()[0]).Select(value => value.I32).ToArray();
    }

    [Fact]
    public void Options_WhenNotValid_Throw()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { InterruptionCheckInterval = TimeSpan.Zero }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxStackSize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxMemorySize = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxModuleSize = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxModuleTypes = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxModuleFunctions = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxModuleTables = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasmRuntime(new WasmRuntimeOptions { MaxModuleMemories = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Runtime.CreateStore(new WasmStoreOptions { MaxTableElements = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Runtime.CreateStore(new WasmStoreOptions { MaxTotalMemorySize = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Runtime.CreateStore(new WasmStoreOptions { MaxTotalTableElements = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Runtime.CreateStore(new WasmStoreOptions { MaxInstances = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => Runtime.CreateStore(new WasmStoreOptions { MaxGcObjectsSize = -1 }));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void CompilationThreshold_InterpretsOrCompilesTheFunctions(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory 1)
              (tag $e (param i32))
              (func $thrower (param i32) (throw $e (local.get 0)))
              (func (export "run") (param i32) (result i32)
                (local $sum i32)
                (block $done
                  (loop $next
                    (br_if $done (i32.eqz (local.get 0)))
                    (i32.store (i32.const 0) (i32.add (i32.load (i32.const 0)) (local.get 0)))
                    (local.set 0 (i32.sub (local.get 0) (i32.const 1)))
                    (br $next)))
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (call $thrower (i32.load (i32.const 0))))
                  (i32.const -1))))
            """));
        using var store = runtime.CreateStore();
        var run = store.Instantiate(module).GetFunction("run")!;
        Assert.Equal(5050, run.Call(WasmValue.FromI32(100))[0].I32);
        Assert.Equal(threshold >= 0 && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported, ((CodeFunction)run).Code.Compiled is not null);
    }

    /// <summary>The exception of a host function is not the one of a compiled function that is not valid: the function does not run again.</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(int.MaxValue, 1)]
    public void HostFunction_ThrowingInvalidProgramException_IsCalledOnce(int threshold, int? osrThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, OsrThreshold = osrThreshold });
        using var store = runtime.CreateStore();
        var calls = 0;
        var host = store.CreateFunction(new WasmFunctionType([], []), (arguments, results) =>
        {
            calls++;
#pragma warning disable MA0012 // Do not raise reserved exception type: the test needs the exception that the runtime throws for invalid code
            throw new InvalidProgramException("The exception of the host");
#pragma warning restore MA0012
        });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host))
              (func $call (export "call") (call $host))
              (func (export "nested") (call $call))
              (func (export "loop") (param i32)
                (loop $next
                  (if (i32.eqz (local.get 0)) (then (call $host)))
                  (local.set 0 (i32.sub (local.get 0) (i32.const 1)))
                  (br $next))))
            """)), [host]);
        JitOps.ThrowOnInvalidProgram = false;
        try
        {
            foreach (var (name, arguments) in ((string, WasmValue[])[])[("call", []), ("nested", []), ("loop", [WasmValue.FromI32(10)]), ("call", [])])
            {
                calls = 0;
                Assert.Equal("The exception of the host", Assert.Throws<InvalidProgramException>(() => instance.GetFunction(name)!.Call(arguments)).Message);
                Assert.Equal(1, calls);
            }
        }
        finally
        {
            JitOps.ThrowOnInvalidProgram = true;
        }
    }

    [Fact]
    public void Operations_HaveDistinctValues()
    {
        // The fused operations use values that WebAssembly does not use yet: an operation added later must not reuse one
        var operations = typeof(Op).GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
            .Where(field => field.FieldType == typeof(ushort))
            .GroupBy(field => (ushort)field.GetValue(null)!)
            .Where(group => group.Count() > 1)
            .Select(group => string.Join(", ", group.Select(field => field.Name)))
            .ToList();
        Assert.Empty(operations);
    }

    [Fact]
    public void FusedInstructions_BehaveAsTheInstructions()
    {
        // Every fused operation of the interpreter (InstructionFuser), a br_if that keeps a value, a back edge, and a branch
        // to the second instruction of a fused sequence (the br_if of $mid lands on the local.get after the local.set). The
        // comparisons have their operands in two locals, in a local and a constant, or computed (the comparison alone is
        // fused with the branch).
        string[] comparisons = ["eq", "ne", "lt_s", "lt_u", "gt_s", "gt_u", "le_s", "le_u", "ge_s", "ge_u"];
        string[] operands = ["(local.get $a) (local.get $b)", "(local.get $a) (i32.const 5)", "(i32.xor (local.get $a) (local.get $m)) (local.get $b)"];
        var conditions = comparisons.SelectMany(comparison => operands.Select(operand => $"(i32.{comparison} {operand})"))
            .Append("(i32.eqz (i32.xor (local.get $a) (local.get $m)))");
        var lines = new StringBuilder();
        foreach (var condition in conditions)
        {
            lines.AppendLine($"(block $c (br_if $c {condition}) (local.set $m (i32.add (i32.mul (local.get $m) (i32.const 3)) (i32.const 1))))");
            lines.AppendLine($"(if {condition} (then (local.set $m (i32.add (i32.mul (local.get $m) (i32.const 5)) (i32.const 1)))))");
        }

        foreach (var operation in new[] { "add", "sub", "mul", "and", "or", "xor" })
        {
            lines.AppendLine($"(local.set $x (i32.{operation} (local.get $a) (local.get $b))) (local.set $m (i32.xor (local.get $m) (local.get $x)))");
        }

        foreach (var operation in new[] { "add", "sub", "mul" })
        {
            lines.AppendLine($"(local.set $l (i64.{operation} (local.get $l1) (local.get $l2))) (local.set $acc (i64.xor (local.get $acc) (local.get $l)))");
        }

        foreach (var operation in new[] { "add", "sub", "mul", "div" })
        {
            lines.AppendLine($"(local.set $acc (i64.xor (local.get $acc) (i64.reinterpret_f64 (f64.{operation} (local.get $d1) (local.get $d2)))))");
        }

        // An operation with a constant (in a shift, only its low bits are used), after a local or after a computed number
        foreach (var constant in new[] { 5, 70, -3 })
        {
            foreach (var operation in new[] { "sub", "mul", "and", "or", "xor", "shl", "shr_s", "shr_u", "rotl" })
            {
                foreach (var operand in new[] { "(local.get $a)", "(i32.xor (local.get $a) (local.get $m))" })
                {
                    lines.AppendLine(CultureInfo.InvariantCulture, $"(local.set $m (i32.rotl (i32.xor (i32.{operation} {operand} (i32.const {constant})) (local.get $m)) (i32.const 1)))");
                }
            }

            foreach (var operation in new[] { "add", "sub", "mul", "and", "or", "xor", "shl", "shr_s", "shr_u", "rotl" })
            {
                lines.AppendLine(CultureInfo.InvariantCulture, $"(local.set $acc (i64.rotl (i64.xor (i64.{operation} (i64.xor (local.get $l1) (local.get $acc)) (i64.const {constant})) (local.get $acc)) (i64.const 1)))");
            }

            lines.AppendLine(CultureInfo.InvariantCulture, $"(local.set $m (i32.add (i32.popcnt (local.get $m)) (i32.shl (i32.xor (local.get $m) (local.get $a)) (i32.const {constant}))))");
            lines.AppendLine(CultureInfo.InvariantCulture, $"(local.set $m (i32.xor (local.get $m) (local.tee $x (i32.add (local.get $a) (i32.const {constant})))))");
            lines.AppendLine("(local.set $m (i32.rotl (i32.xor (local.get $m) (local.get $x)) (i32.const 1)))");
        }

        // An operation whose right operand is a local
        foreach (var operation in new[] { "add", "sub", "mul", "and", "or", "xor" })
        {
            lines.AppendLine($"(local.set $m (i32.rotl (i32.{operation} (i32.xor (local.get $a) (local.get $m)) (local.get $b)) (i32.const 1)))");
        }

        foreach (var operation in new[] { "add", "xor" })
        {
            lines.AppendLine($"(local.set $acc (i64.{operation} (i64.rotl (local.get $acc) (i64.const 1)) (local.get $l2)))");
        }

        foreach (var operation in new[] { "add", "mul" })
        {
            lines.AppendLine($"(local.set $acc (i64.xor (local.get $acc) (i64.reinterpret_f64 (f64.{operation} (f64.neg (local.get $d1)) (local.get $d2)))))");
        }

        // The loads whose address is a local
        lines.AppendLine("(local.set $p (i32.and (local.get $b) (i32.const 3)))");
        foreach (var load in new[] { "i64.load offset=16", "i64.load8_u offset=17", "i64.reinterpret_f64 (f64.load offset=15" })
        {
            lines.AppendLine($"(local.set $acc (i64.xor (local.get $acc) ({load} (local.get $p)))){(load.Contains('(', StringComparison.Ordinal) ? ")" : "")}");
        }

        lines.AppendLine("(local.set $m (i32.add (local.get $m) (i32.load8_u offset=18 (local.get $p))))");
        lines.AppendLine("(local.set $m (i32.xor (i32.add (local.get $m) (i32.const 3)) (i32.add (local.get $a) (i32.const -7))))");

        var bytes = WasmRuntime.WatToWasm($$"""
            (module
              (memory 1)
              (data (i32.const 16) "\01\02\03\04\05\06\07\08\09\0a\0b\0c")
              (func (export "run") (param $a i32) (param $b i32) (result i64)
                (local $m i32) (local $x i32) (local $i i32) (local $p i32) (local $l i64) (local $d f64)
                (local $l1 i64) (local $l2 i64) (local $d1 f64) (local $d2 f64) (local $acc i64)
                (local.set $l1 (i64.extend_i32_s (local.get $a)))
                (local.set $l2 (i64.extend_i32_s (local.get $b)))
                (local.set $d1 (f64.convert_i32_s (local.get $a)))
                (local.set $d2 (f64.convert_i32_s (local.get $b)))
                {{lines}}
                (local.set $x (block $r (result i32)
                  (i32.const 99)
                  (br_if $r (i32.const 42) (i32.lt_s (local.get $a) (local.get $b)))
                  (drop)
                  (drop)
                  (i32.const 7)))
                (block $mid
                  (br_if $mid (i32.and (local.get $a) (i32.const 1)))
                  (local.set $x (i32.add (local.get $x) (i32.const 1000))))
                (local.set $x (i32.add (local.get $x) (i32.const 1)))
                (loop $loop
                  (local.set $i (i32.add (local.get $i) (i32.const 1)))
                  (br_if $loop (i32.lt_u (local.get $i) (i32.const 10))))
                (local.set $x (i32.add (i32.mul (local.get $x) (local.get $b)) (i32.const -5)))
                (local.set $x (i32.xor (local.tee $x (i32.rotl (local.get $x) (i32.const 7))) (local.get $a)))
                (local.set $x (i32.rotl (local.get $x) (local.get $a)))
                (local.set $p (i32.and (local.get $b) (i32.const 3)))
                (local.set $m (i32.popcnt (local.get $m)))
                (local.set $x (i32.add (local.get $x) (i32.load offset=16 (local.get $p))))
                (local.set $l (i64.extend_i32_s (local.get $x)))
                (local.set $l (i64.mul (local.get $l) (i64.const -3)))
                (local.set $d (f64.convert_i32_s (local.get $a)))
                (local.set $d (f64.add (local.get $d) (f64.const 0.5)))
                (i64.add
                  (i64.add (i64.extend_i32_u (local.get $m)) (i64.shl (i64.extend_i32_u (i32.add (local.get $x) (local.get $i))) (i64.const 32)))
                  (i64.xor (i64.xor (local.get $l) (local.get $acc)) (i64.reinterpret_f64 (local.get $d)))))
              (func (export "load") (param $address i32) (result i32)
                (i32.load offset=4 (local.get $address)))
              (func (export "load64") (param $address i32) (result i32)
                (i32.wrap_i64 (i64.load (local.get $address))))
              (func (export "load8") (param $address i32) (result i32)
                (i32.load8_u offset=7 (local.get $address))))
            """);
        int[] values = [int.MinValue, int.MinValue + 1, -2, -1, 0, 1, 2, 3, 4, 5, 6, int.MaxValue - 1, int.MaxValue];
        int[] addresses = [0, 12, 65_528, 65_529, 65_532, -4];

        var interpreted = Run(compilationThreshold: -1, out var code);
        var compiled = Run(compilationThreshold: 0, out _);
        Assert.Equal(interpreted, compiled);

        // The interpreted code has every fused operation
        var ops = code.Interpreted.Select(instruction => (int)instruction.Op).ToHashSet();
        foreach (var op in Enumerable.Range(Op.FusedFirst, Op.FusedLast - Op.FusedFirst + 1))
        {
            Assert.Contains(op, ops);
        }

        List<string> Run(int compilationThreshold, out CompiledCode runCode)
        {
            using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
            using var store = runtime.CreateStore();
            var instance = store.Instantiate(runtime.Compile(bytes));
            var run = instance.GetFunction("run")!;
            runCode = ((CodeFunction)run).Code;
            var results = new List<string>();
            foreach (var a in values)
            {
                foreach (var b in values)
                {
                    results.Add(run.Call(WasmValue.FromI32(a), WasmValue.FromI32(b))[0].ToString());
                }
            }

            foreach (var (name, address) in new[] { "load", "load64", "load8" }.SelectMany(name => addresses.Select(address => (name, address))))
            {
                var load = instance.GetFunction(name)!;
                try
                {
                    results.Add(load.Call(WasmValue.FromI32(address))[0].ToString());
                }
                catch (WasmTrapException ex)
                {
                    results.Add("trap: " + ex.Message);
                }
            }

            return results;
        }
    }

    [Fact]
    public void Instructions_Have16Bytes()
    {
        Assert.Equal(16, System.Runtime.CompilerServices.Unsafe.SizeOf<Instr>());
    }

    /// <summary>The operands that do not fit in the fields of an instruction: the second memory of a fused load, the 64-bit offsets, the vectors and the casts.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Instructions_LargeOperands_AreKept(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var bytes = WasmRuntime.WatToWasm("""
            (module
              (type $point (struct (field i32)))
              (type $other (struct (field i64)))
              (memory $first 1)
              (memory $second 1)
              (memory $large i64 1)
              (data (memory $second) (i32.const 8) "\2a\00\00\00")
              (func (export "second") (param i32) (result i32)
                (i32.load $second offset=4 (local.get 0)))
              (func (export "large") (param i64) (result i32)
                (i32.load $large offset=0x123456789abcdef0 (local.get 0)))
              (func (export "lane") (param i32) (result i64)
                (i64x2.extract_lane 1
                  (v128.load32_lane $second offset=4 3 (local.get 0) (v128.const i64x2 0 7))))
              (func (export "shuffle") (param i32) (result i64 i64)
                (local v128)
                (local.set 1
                  (i8x16.shuffle 31 30 29 28 27 26 25 24 7 6 5 4 3 2 1 0
                    (v128.const i64x2 0x0102030405060708 0x1112131415161718)
                    (v128.const i64x2 0x2122232425262728 0x3132333435363738)))
                (i64x2.extract_lane 0 (local.get 1))
                (i64x2.extract_lane 1 (local.get 1)))
              (func $value (param i32) (result anyref)
                (if (i32.eqz (local.get 0)) (then (return (ref.null any))))
                (if (i32.eq (local.get 0) (i32.const 1)) (then (return (struct.new $point (i32.const 10)))))
                (if (i32.eq (local.get 0) (i32.const 2)) (then (return (struct.new $other (i64.const 20)))))
                (ref.i31 (i32.const 30)))
              (func (export "cast") (param i32) (result i32)
                (local $kept i32)
                (local.set $kept
                  (drop (i32.const 1000))
                  (block $isPoint (result i32 (ref null $point))
                    (i32.const 99)
                    (i32.const 5)
                    (br_on_cast $isPoint anyref (ref null $point) (call $value (local.get 0)))
                    (br_on_cast $isPoint anyref (ref null $point))
                    (drop) (drop) (drop)
                    (i32.const 6)
                    (ref.null $point))
                  (drop))
                (i32.add (local.get $kept)
                  (i32.add
                    (i32.mul (ref.test (ref $other) (call $value (local.get 0))) (i32.const 100))
                    (i32.mul (ref.test (ref null i31) (call $value (local.get 0))) (i32.const 1000))))))
            """);
        var cache = runtime.Compile(bytes).CreateCodeCache();
        foreach (var module in new[] { runtime.Compile(bytes), runtime.Compile(bytes, cache) })
        {
            using var store = runtime.CreateStore();
            var instance = store.Instantiate(module);
            Assert.Equal(42, instance.GetFunction("second")!.Call(WasmValue.FromI32(4))[0].I32);

            var large = (CodeFunction)instance.GetFunction("large")!;
            Assert.Equal(0x123456789abcdef0, large.Code.Code.Single(instr => instr.Op == Op.I32Load).L0);
            Assert.Throws<WasmTrapException>(() => large.Call(WasmValue.FromI64(0)));
            Assert.Equal((42L << 32) | 7, instance.GetFunction("lane")!.Call(WasmValue.FromI32(4))[0].I64);

            var shuffled = instance.GetFunction("shuffle")!.Call(WasmValue.FromI32(0));
            Assert.Equal(0x3837363534333231, shuffled[0].I64);
            Assert.Equal(0x0807060504030201, shuffled[1].I64);

            var cast = instance.GetFunction("cast")!;
            Assert.Equal([1005, 5, 106, 1006], new[] { 0, 1, 2, 3 }.Select(value => cast.Call(WasmValue.FromI32(value))[0].I32));
        }
    }

    [Fact]
    public void Compilation_WhenTheBinaryChanged_InterpretsTheFunction()
    {
        var bytes = WasmRuntime.WatToWasm("""(module (func (export "f") (result i32) (i32.const 42)))""");
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0 });
        using var store = runtime.CreateStore();
        var function = store.Instantiate(runtime.Compile(bytes)).GetFunction("f")!;
        bytes.AsSpan(bytes.Length - 4).Fill(0xFF);
        Assert.Equal(42, function.Call()[0].I32);
        Assert.Equal(42, function.Call()[0].I32);
        Assert.True(((CodeFunction)function).Code.CompilationFailed);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Calls_CaughtExceptions_EndTheFramesTheyUnwind(int threshold)
    {
        // One iteration out of two throws through two frames ($middle calls $leaf directly once it returned): the stack would
        // be exhausted if the end of these frames was not counted
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (tag $e (param i32))
              (func $leaf (param i32) (result i32)
                (if (i32.eqz (local.get 0)) (then (throw $e (i32.const 7))))
                (i32.sub (local.get 0) (i32.const 1)))
              (func $middle (param i32) (result i32)
                (call $leaf (call $leaf (local.get 0))))
              (func $catcher (param i32) (result i32)
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (return (call $middle (local.get 0))))
                  (unreachable)))
              (func (export "run") (param $n i32) (result i32)
                (local $sum i32)
                (loop $next
                  (local.set $sum (i32.add (local.get $sum) (call $catcher (i32.add (i32.and (local.get $n) (i32.const 1)) (i32.const 1)))))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (local.get $sum)))
            """));
        using var store = runtime.CreateStore();
        var run = store.Instantiate(module).GetFunction("run")!;
        Assert.Equal(350_000, run.Call(WasmValue.FromI32(100_000))[0].I32);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Calls_ImportedAndIndirect_UseTheInstanceOfTheCallee(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var library = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (global $counter (mut i64) (i64.const 1000))
              (func (export "next") (param i64) (result i64)
                (global.set $counter (i64.add (global.get $counter) (local.get 0)))
                (global.get $counter)))
            """));
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $plain (func (param i64) (result i64)))
              (type $base (sub (func (param i64) (result i64))))
              (type $derived (sub $base (func (param i64) (result i64))))
              (type $other (func (param i32) (result i32)))
              (import "lib" "next" (func $next (type $plain)))
              (global $calls (mut i64) (i64.const 0))
              (table $table 4 funcref)
              (elem (table $table) (i32.const 0) func $next $local $derived_impl)
              (func $local (type $plain)
                (global.set $calls (i64.add (global.get $calls) (i64.const 1)))
                (local.get 0))
              (func $derived_impl (type $derived) (i64.mul (local.get 0) (i64.const 2)))
              (func (export "run") (param $n i32) (result i64)
                (local $sum i64)
                (loop $next_iteration
                  (local.set $sum (i64.add (local.get $sum) (call $next (i64.const 1))))
                  (local.set $sum (i64.add (local.get $sum) (call_indirect $table (type $plain) (i64.const 1) (i32.const 0))))
                  (local.set $sum (i64.add (local.get $sum) (call_indirect $table (type $plain) (i64.const 5) (i32.const 1))))
                  (local.set $sum (i64.add (local.get $sum) (call_indirect $table (type $base) (i64.const 3) (i32.const 2))))
                  (local.set $sum (i64.add (local.get $sum) (call_ref $plain (i64.const 7) (ref.func $local))))
                  (br_if $next_iteration (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (i64.add (local.get $sum) (global.get $calls)))
              (func (export "mismatch") (result i32) (call_indirect $table (type $other) (i32.const 1) (i32.const 0)))
              (func (export "uninitialized") (result i64) (call_indirect $table (type $plain) (i64.const 1) (i32.const 3)))
              (func (export "undefined") (result i64) (call_indirect $table (type $plain) (i64.const 1) (i32.const 9))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module, new WasmImports().Define("lib", store.Instantiate(library)));

        // An iteration k returns 1000 + 2k - 1 and 1000 + 2k (the counter of the library), 5, 6 and 7, and counts 2 calls
        Assert.Equal((2017L * 1000) + (2L * 1000 * 1001) + (2 * 1000), instance.GetFunction("run")!.Call(WasmValue.FromI32(1000))[0].I64);
        for (var i = 0; i < 3; i++)
        {
            Assert.Equal("indirect call type mismatch", Assert.Throws<WasmTrapException>(() => instance.GetFunction("mismatch")!.Call()).Message);
            Assert.Equal("uninitialized element", Assert.Throws<WasmTrapException>(() => instance.GetFunction("uninitialized")!.Call()).Message);
            Assert.Equal("undefined element", Assert.Throws<WasmTrapException>(() => instance.GetFunction("undefined")!.Call()).Message);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Calls_Indirect_ReadTheTableAtEachCall(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $plain (func (param i64) (result i64)))
              (import "env" "triple" (func $triple (type $plain)))
              (table $table 2 funcref)
              (elem (table $table) (i32.const 0) func $add1 $triple)
              (elem declare func $add100)
              (func $add1 (type $plain) (i64.add (local.get 0) (i64.const 1)))
              (func $add100 (type $plain) (i64.add (local.get 0) (i64.const 100)))
              (func $call (export "call") (param $value i64) (param $index i32) (result i64)
                (call_indirect $table (type $plain) (local.get $value) (local.get $index)))
              (func (export "run") (result i64)
                (local $i i32) (local $sum i64)
                (loop $next
                  ;; The element 0 is replaced at the iteration 10, and restored at the iteration 20
                  (if (i32.eq (local.get $i) (i32.const 10)) (then (table.set $table (i32.const 0) (ref.func $add100))))
                  (if (i32.eq (local.get $i) (i32.const 20)) (then (table.set $table (i32.const 0) (ref.func $add1))))
                  (local.set $sum (i64.add (local.get $sum) (call $call (i64.const 1) (i32.const 0))))
                  (local.set $sum (i64.add (local.get $sum) (call $call (i64.const 1) (i32.const 1))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 30))))
                (local.get $sum)))
            """));
        using var store = runtime.CreateStore();
        var triple = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I64], [WasmValueType.I64]),
            (arguments, results) => results[0] = WasmValue.FromI64(arguments[0].I64 * 3));
        var instance = store.Instantiate(module, new WasmImports().Define("env", "triple", triple));

        // 20 calls of $add1 (2), 10 calls of $add100 (101), and 30 calls of the host function (3)
        Assert.Equal((20 * 2L) + (10 * 101L) + (30 * 3L), instance.GetFunction("run")!.Call()[0].I64);

        // The index of a 32-bit table is unsigned: -1 is out of the table
        var call = instance.GetFunction("call")!;
        Assert.Equal("undefined element", Assert.Throws<WasmTrapException>(() => call.Call(WasmValue.FromI64(1), WasmValue.FromI32(-1))).Message);
        Assert.Equal("undefined element", Assert.Throws<WasmTrapException>(() => call.Call(WasmValue.FromI64(1), WasmValue.FromI32(2))).Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void HostFunctions_ReceiveAndReturnTheBitsOfTheNumbers(int threshold)
    {
        // The host functions of 4 values or fewer, of 8 values or fewer, and of more values (their values are in different buffers)
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "small" (func $small (param i32 f32 f64) (result f32)))
              (import "env" "medium" (func $medium (param i32 i64 f32 f64 i32) (result i64 f64)))
              (import "env" "large" (func $large (param i32 i64 f32 f64 i32 i64 f32 f64 i32) (result i64)))
              (import "env" "wrong" (func $wrong (param i32) (result i32)))
              (func (export "small") (result i32)
                (i32.reinterpret_f32 (call $small (i32.const -7) (f32.reinterpret_i32 (i32.const 0x7fa00001)) (f64.reinterpret_i64 (i64.const 0xfff4000000000003)))))
              (func (export "medium") (result i64 i64)
                (call $medium (i32.const -1) (i64.const -2) (f32.reinterpret_i32 (i32.const 0xffc00005)) (f64.const -0.0) (i32.const 0x7fffffff))
                (i64.reinterpret_f64))
              (func (export "large") (result i64)
                (call $large (i32.const 1) (i64.const 2) (f32.const 3) (f64.const 4) (i32.const 5) (i64.const 6) (f32.const 7) (f64.const 8) (i32.const -9)))
              (func (export "wrong") (result i32)
                (call $wrong (i32.const 1))))
            """));
        using var store = runtime.CreateStore();
        var small = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32, WasmValueType.F32, WasmValueType.F64], [WasmValueType.F32]),
            (arguments, results) =>
            {
                Assert.Equal(WasmValueKind.F32, results[0].Kind);
                Assert.Equal(0, results[0].F32Bits);
                Assert.Equal(-7, arguments[0].I32);
                Assert.Equal(-7L, arguments[0].I64);
                Assert.Equal(0x7fa00001, arguments[1].F32Bits);
                Assert.Equal(unchecked((long)0xfff4000000000003), arguments[2].F64Bits);
                results[0] = WasmValue.FromF32Bits(unchecked((int)0xff800001));
            });
        var medium = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32, WasmValueType.I64, WasmValueType.F32, WasmValueType.F64, WasmValueType.I32], [WasmValueType.I64, WasmValueType.F64]),
            (arguments, results) =>
            {
                Assert.Equal(-1, arguments[0].I32);
                Assert.Equal(-2L, arguments[1].I64);
                Assert.Equal(unchecked((int)0xffc00005), arguments[2].F32Bits);
                Assert.Equal(long.MinValue, arguments[3].F64Bits);
                Assert.Equal(int.MaxValue, arguments[4].I32);
                results[0] = WasmValue.FromI64(arguments[0].I32 + arguments[1].I64);
                results[1] = WasmValue.FromF64Bits(0x7ff0000000000009);
            });
        var large = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32, WasmValueType.I64, WasmValueType.F32, WasmValueType.F64, WasmValueType.I32, WasmValueType.I64, WasmValueType.F32, WasmValueType.F64, WasmValueType.I32], [WasmValueType.I64]),
            (arguments, results) => results[0] = WasmValue.FromI64(arguments[0].I32 + arguments[1].I64 + (long)arguments[2].F32 + (long)arguments[3].F64 + arguments[4].I32 + arguments[5].I64 + (long)arguments[6].F32 + (long)arguments[7].F64 + arguments[8].I32));
        var wrong = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32], [WasmValueType.I32]),
            (arguments, results) => results[0] = WasmValue.FromI64(1));
        var instance = store.Instantiate(module, new WasmImports().Define("env", "small", small).Define("env", "medium", medium).Define("env", "large", large).Define("env", "wrong", wrong));

        for (var i = 0; i < 3; i++)
        {
            Assert.Equal(unchecked((int)0xff800001), instance.GetFunction("small")!.Call()[0].I32);
            var mediumResults = instance.GetFunction("medium")!.Call();
            Assert.Equal(-3L, mediumResults[0].I64);
            Assert.Equal(0x7ff0000000000009, mediumResults[1].I64);
            Assert.Equal(27L, instance.GetFunction("large")!.Call()[0].I64);
            Assert.Throws<WasmTypeMismatchException>(() => instance.GetFunction("wrong")!.Call());
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Calls_SmallFunctions_BehaveAsCalls(int threshold)
    {
        // The compiled code inlines these functions: their locals are zero at each call, their returns end the call, and
        // their traps are the ones of the call
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory 1)
              (global $count (mut i32) (i32.const 0))
              (func $accumulate (param i32) (result i32)
                (local $x i32)
                (local.set $x (i32.add (local.get $x) (local.get 0)))
                (local.get $x))
              (func $clamp (param i32) (result i32)
                (if (i32.lt_s (local.get 0) (i32.const 0)) (then (return (i32.const 0))))
                (if (i32.gt_s (local.get 0) (i32.const 10)) (then (return (i32.const 10))))
                (local.get 0))
              (func $store (param i32 i32)
                (i32.store (local.get 0) (local.get 1))
                (global.set $count (i32.add (global.get $count) (i32.const 1))))
              (func $scale (param f64 f32) (result f64)
                (local $t f64)
                (local.set $t (f64.add (local.get $t) (f64.promote_f32 (local.get 1))))
                (f64.mul (local.get 0) (local.get $t)))
              (func $load (param i32) (result i32) (i32.load (local.get 0)))
              (func $fail (param i32) (result i32) (unreachable))
              (func (export "run") (result f64)
                (local $i i32) (local $sum i32) (local $f f64)
                (loop $next
                  (local.set $sum (i32.add (local.get $sum) (call $accumulate (i32.const 3))))
                  (local.set $sum (i32.add (local.get $sum) (call $clamp (i32.sub (local.get $i) (i32.const 5)))))
                  (call $store (i32.mul (local.get $i) (i32.const 4)) (local.get $i))
                  (local.set $f (f64.add (local.get $f) (call $scale (f64.const 2) (f32.const 0.5))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 20))))
                (f64.add (f64.add (f64.convert_i32_s (local.get $sum)) (local.get $f))
                  (f64.convert_i32_s (i32.add (call $load (i32.const 76)) (global.get $count)))))
              (func (export "out_of_bounds") (result i32) (call $load (i32.const 65535)))
              (func (export "unreachable") (result i32) (call $fail (i32.const 1))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);

        // $accumulate: 20 * 3; $clamp of -5..14: 1 + ... + 10 + 4 * 10; $scale: 20 * 1; the value at 76 (19) + 20 stores
        Assert.Equal((20 * 3) + 55 + 40 + 20 + 19 + 20, instance.GetFunction("run")!.Call()[0].F64);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => instance.GetFunction("out_of_bounds")!.Call()).Message);
        Assert.Equal("unreachable", Assert.Throws<WasmTrapException>(() => instance.GetFunction("unreachable")!.Call()).Message);
    }

    [Fact]
    public void Compilation_LongLoops_ContinueInCompiledCode()
    {
        // The functions are called once: their loops continue in .NET code after 100 iterations (CompilationThreshold * 100)
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 1 });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (tag $e (param i32))
              (func (export "sum") (param $n i32) (result f64)
                (local $i i32) (local $total f64)
                (loop $next
                  (local.set $total (f64.add (local.get $total) (f64.convert_i32_s (local.get $i))))
                  (br_if $next (i32.lt_s (local.tee $i (i32.add (local.get $i) (i32.const 1))) (local.get $n))))
                (local.get $total))
              (func (export "count") (param $n i32) (result i32)
                (local $v i32)
                (i32.const 0)
                (loop $next (param i32) (result i32)
                  (local.set $v (i32.add (i32.const 1)))
                  (br_if $next (local.get $v) (i32.lt_s (local.get $v) (local.get $n)))))
              (func $throws (export "throws") (param $n i32) (result i32)
                (local $i i32)
                (loop $next
                  (br_if $next (i32.lt_s (local.tee $i (i32.add (local.get $i) (i32.const 1))) (local.get $n))))
                (throw $e (local.get $i)))
              (func (export "catches") (result i32)
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (drop (call $throws (i32.const 1000))))
                  (i32.const -1))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        Assert.Equal(499_500d, instance.GetFunction("sum")!.Call(WasmValue.FromI32(1000))[0].F64);
        Assert.Equal(1000, instance.GetFunction("count")!.Call(WasmValue.FromI32(1000))[0].I32);
        Assert.Equal(1000, instance.GetFunction("catches")!.Call()[0].I32);

        var compiled = System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;
        Assert.Equal(compiled, ((CodeFunction)instance.GetFunction("sum")!).Code.Osr is not null);
        Assert.Equal(compiled, ((CodeFunction)instance.GetFunction("count")!).Code.Osr is not null);
        Assert.Equal(compiled, ((CodeFunction)instance.GetFunction("throws")!).Code.Osr is not null);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void Calls_StackOverflow_CanBeCalledAgain(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func $runaway (export "runaway") (param i32) (result i32)
                (call $runaway (i32.add (local.get 0) (i32.const 1))))
              (func $sum (export "sum") (param i32) (result i64)
                (if (result i64) (i32.eqz (local.get 0))
                  (then (i64.const 0))
                  (else (i64.add (i64.extend_i32_u (local.get 0)) (call $sum (i32.sub (local.get 0) (i32.const 1))))))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        for (var i = 0; i < 3; i++)
        {
            var exception = Assert.Throws<WasmTrapException>(() => instance.GetFunction("runaway")!.Call(WasmValue.FromI32(0)));
            Assert.Equal(WasmTrapKind.StackOverflow, exception.TrapKind);
            Assert.Equal(500_500L, instance.GetFunction("sum")!.Call(WasmValue.FromI32(1000))[0].I64);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void HostFunctions_CalledRecursively_KeepTheirArguments(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "outer" (func $outer (param i32 i64) (result i64)))
              (import "env" "leaf" (func $leaf (param i64) (result i64)))
              (func (export "inner") (param i64) (result i64)
                (call $leaf (i64.add (local.get 0) (i64.const 1))))
              (func (export "run") (param i32) (result i64)
                (call $outer (local.get 0) (i64.const 100))))
            """));
        using var store = runtime.CreateStore();
        WasmFunction? run = null;
        WasmFunction? inner = null;
        var outer = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32, WasmValueType.I64], [WasmValueType.I64]),
            (arguments, results) =>
            {
                // The nested calls use the buffer of the arguments and the results: they must not overwrite these ones
                var nested = arguments[0].I32 == 0
                    ? inner!.Call(arguments[1])[0].I64
                    : run!.Call(WasmValue.FromI32(arguments[0].I32 - 1))[0].I64 + (arguments[0].I32 * 1000);
                results[0] = WasmValue.FromI64(nested + arguments[1].I64);
            });
        var leaf = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I64], [WasmValueType.I64]),
            (arguments, results) => results[0] = WasmValue.FromI64(arguments[0].I64 * 2));
        var instance = store.Instantiate(module, new WasmImports().Define("env", "outer", outer).Define("env", "leaf", leaf));
        run = instance.GetFunction("run");
        inner = instance.GetFunction("inner");

        // run(0) = inner(100) + 100 = 302, run(n) = run(n - 1) + n * 1000 + 100
        Assert.Equal(302L + (210 * 1000) + (20 * 100), run!.Call(WasmValue.FromI32(20))[0].I64);
    }

    [Fact]
    public void Documentation_HostFunctionCaller()
    {
        #region WasmEngine_HostFunctionCaller
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "print" (func $print (param i32 i32)))
              (memory (export "memory") 1)
              (data (i32.const 16) "Hello, world")
              (func (export "run")
                (call $print (i32.const 16) (i32.const 12))))
            """));

        using var store = runtime.CreateStore();
        var printed = new List<string>();

        // The host function receives its caller: the instance whose code called it, whose memory holds the text
        var print = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32, WasmValueType.I32], []),
            (caller, arguments, results) =>
            {
                var memory = caller.GetMemory("memory")!;
                printed.Add(Encoding.UTF8.GetString(memory.GetSpan().Slice(arguments[0].I32, arguments[1].I32)));
            });

        var instance = store.Instantiate(module, new WasmImports().Define("env", "print", print));
        instance.GetFunction("run")!.Call();

        Assert.Equal(["Hello, world"], printed);
        #endregion
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void HostFunctions_Caller_IsTheInstanceOfTheCallingCode(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var library = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host (param i32)))
              (func (export "relay") (param i32) (call $host (local.get 0))))
            """));
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $t (func (param i32)))
              (import "env" "host" (func $host (type $t)))
              (import "lib" "relay" (func $relay (type $t)))
              (table $table 1 funcref)
              (elem (table $table) (i32.const 0) func $host)
              (elem declare func $host)
              (func $tail (param i32) (return_call $host (local.get 0)))
              (func $tail_indirect (param i32) (return_call_indirect $table (type $t) (local.get 0) (i32.const 0)))
              (func $tail_ref (param i32) (return_call_ref $t (local.get 0) (ref.func $host)))
              (func (export "run") (param $n i32)
                (loop $next
                  (call $host (i32.const 1))
                  (call_indirect $table (type $t) (i32.const 2) (i32.const 0))
                  (call_ref $t (i32.const 3) (ref.func $host))
                  (call $tail (i32.const 4))
                  (call $tail_indirect (i32.const 5))
                  (call $tail_ref (i32.const 6))
                  (call $relay (i32.const 7))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))))
            """));
        using var store = runtime.CreateStore();
        var calls = new List<(int Value, WasmInstance? Caller, WasmStore Store)>();
        var host = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32], []),
            (caller, arguments, results) => calls.Add((arguments[0].I32, caller.Instance, caller.Store)));
        var imports = new WasmImports().Define("env", "host", host);
        var libraryInstance = store.Instantiate(library, imports);
        imports.Define("lib", libraryInstance);
        var first = store.Instantiate(module, imports);
        var second = store.Instantiate(module, imports);

        // The calls of the code of an instance, direct, indirect, by reference or tail calls, give that instance; the
        // function of the library gives the instance of the library
        foreach (var instance in new[] { first, second, first })
        {
            calls.Clear();
            instance.GetFunction("run")!.Call(WasmValue.FromI32(10));
            Assert.HasCount(70, calls);
            foreach (var (value, caller, callerStore) in calls)
            {
                Assert.Same(value == 7 ? libraryInstance : instance, caller);
                Assert.Same(store, callerStore);
            }
        }

        // A call from .NET has no calling instance
        calls.Clear();
        host.Call(WasmValue.FromI32(8));
        var (_, hostCaller, _) = Assert.Single(calls);
        Assert.Null(hostCaller);
    }

    [Fact]
    public void HostFunctions_Caller_OfLongLoopsContinuedInCompiledCode_IsTheInstance()
    {
        // The function is called once: its loop continues in .NET code (OSR) after 100 iterations
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 1 });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host))
              (func (export "run") (param $n i32)
                (loop $next
                  (call $host)
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))))
            """));
        using var store = runtime.CreateStore();
        var callers = new List<WasmInstance?>();
        var host = store.CreateFunction(new WasmFunctionType([], []), (caller, arguments, results) => callers.Add(caller.Instance));
        var instance = store.Instantiate(module, new WasmImports().Define("env", "host", host));
        instance.GetFunction("run")!.Call(WasmValue.FromI32(1000));

        Assert.HasCount(1000, callers);
        Assert.All(callers, caller => Assert.Same(instance, caller));
    }

    [Fact]
    public void HostFunctions_Caller_OfTheStartFunction_IsTheNewInstance()
    {
        var module = Compile("""
            (module
              (import "env" "init" (func $init))
              (memory (export "memory") 1)
              (start $init))
            """);
        using var store = Runtime.CreateStore();
        WasmInstance? startCaller = null;
        var init = store.CreateFunction(
            new WasmFunctionType([], []),
            (caller, arguments, results) =>
            {
                startCaller = caller.Instance;
                caller.GetMemory("memory")!.GetSpan()[0] = 42;
            });
        var instance = store.Instantiate(module, new WasmImports().Define("env", "init", init));

        Assert.Same(instance, startCaller);
        Assert.Equal(42, instance.GetMemory("memory")!.GetSpan()[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    public void HostFunctions_Caller_GrowsTheMemoryOfTheCaller(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "grow" (func $grow (result i32)))
              (memory (export "memory") 1)
              (func (export "run") (result i32)
                (local $i i32) (local $sum i32) (local $address i32)
                (loop $next
                  ;; The host function grows the memory by a page, and writes the index of the iteration in the new page
                  (local.set $address (call $grow))
                  (local.set $sum (i32.add (local.get $sum) (i32.load (local.get $address))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const 5))))
                (i32.add (local.get $sum) (memory.size))))
            """));
        using var store = runtime.CreateStore();
        var iteration = 0;
        var grow = store.CreateFunction(
            new WasmFunctionType([], [WasmValueType.I32]),
            (caller, arguments, results) =>
            {
                var memory = caller.GetMemory("memory")!;
                var page = memory.Grow(1);
                var address = (int)(page * 65536);
                System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(memory.GetSpan()[address..], ++iteration);
                results[0] = WasmValue.FromI32(address);
            });
        var instance = store.Instantiate(module, new WasmImports().Define("env", "grow", grow));

        // 1 + 2 + 3 + 4 + 5, and 6 pages
        Assert.Equal(15 + 6, instance.GetFunction("run")!.Call()[0].I32);
    }

    [Fact]
    public async Task Documentation_SharedMemory()
    {
        #region WasmEngine_SharedMemory
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "memory" (memory 1 1 shared))
              (func (export "wait") (result i32)
                (memory.atomic.wait32 (i32.const 0) (i32.const 0) (i64.const -1))))
            """));

        // A shared memory can be imported by the stores of several threads
        using var store = runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 1, shared: true));

        var waiter = Task.Run(() =>
        {
            using var waiterStore = runtime.CreateStore();
            var instance = waiterStore.Instantiate(module, [memory]);
            return instance.GetFunction("wait")!.Call()[0].I32; // 0: notified
        });

        // Wait until the other thread waits, then wake it
        while (!waiter.IsCompleted && memory.AtomicNotify(address: 0, count: 1) == 0)
        {
            await Task.Delay(10);
        }

        Assert.Equal(0, await waiter);
        #endregion
    }

    [Theory]
    [InlineData(4UL)]
    [InlineData(64UL)]
    public void SharedMemory_AtomicAccesses_AreSequentiallyConsistent(ulong maximum)
    {
        // Store buffering: each thread stores 1 to its location, then loads the location of the other thread. The atomic
        // accesses are sequentially consistent: one of the loads at least returns 1 (an iteration per address)
        const int Iterations = 10_000;
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (import "env" "memory" (memory 4 {{maximum}} shared))
              (func (export "run") (param $me i32)
                (local $i i32) (local $a i32)
                (loop $next
                  (local.set $a (i32.shl (local.get $i) (i32.const 2)))
                  ;; Both threads start the iteration together
                  (drop (i32.atomic.rmw.add offset={{2 * 4 * Iterations}} (local.get $a) (i32.const 1)))
                  (loop $wait (br_if $wait (i32.lt_u (i32.atomic.load offset={{2 * 4 * Iterations}} (local.get $a)) (i32.const 2))))
                  (if (local.get $me)
                    (then
                      (i32.atomic.store offset={{4 * Iterations}} (local.get $a) (i32.const 1))
                      (i32.store offset={{4 * 4 * Iterations}} (local.get $a) (i32.atomic.load (local.get $a))))
                    (else
                      (i32.atomic.store (local.get $a) (i32.const 1))
                      (i32.store offset={{3 * 4 * Iterations}} (local.get $a) (i32.atomic.load offset={{4 * Iterations}} (local.get $a)))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const {{Iterations}})))))
              (func (export "violations") (result i32)
                (local $i i32) (local $a i32) (local $count i32)
                (loop $next
                  (local.set $a (i32.shl (local.get $i) (i32.const 2)))
                  (if (i32.eqz (i32.or (i32.load offset={{3 * 4 * Iterations}} (local.get $a)) (i32.load offset={{4 * 4 * Iterations}} (local.get $a))))
                    (then (local.set $count (i32.add (local.get $count) (i32.const 1)))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (i32.const {{Iterations}}))))
                (local.get $count)))
            """));
        using var store = runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 4, maximum: maximum, shared: true));
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, 2).Select(me => new Thread(() =>
        {
            try
            {
                using var threadStore = runtime.CreateStore();
                threadStore.Instantiate(module, [memory]).GetFunction("run")!.Call(WasmValue.FromI32(me));
            }
            catch (Exception ex)
            {
                failures.Enqueue(ex);
            }
        }) { IsBackground = true }).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }

        // A thread that fails leaves the other one waiting
        foreach (var thread in threads)
        {
            Assert.True(thread.Join(TimeSpan.FromMinutes(1)) || !failures.IsEmpty, "The threads did not end");
        }

        Assert.Empty(failures);
        Assert.Equal(0, store.Instantiate(module, [memory]).GetFunction("violations")!.Call()[0].I32);
    }

    [Fact]
    public void Documentation_Telemetry()
    {
        #region WasmEngine_Telemetry
        // Collect the activities of the current test only (ScopedActivityListener is in Meziantou.Framework)
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.WasmEngine"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (func (export "f")))"""));
        using var store = runtime.CreateStore();
        store.Instantiate(module);

        Assert.Equal(["wasm.compile", "wasm.instantiate"], listener.Activities.Select(activity => activity.OperationName));
        var compile = listener.Activities.First();
        Assert.Equal(module.Bytes.Length, compile.GetTagItem("wasm.module.size"));
        #endregion
    }

    [Theory]
    [InlineData("(func (result (ref extern)) (unreachable) (extern.convert_any))", true)] // The operand is a (ref bot)
    [InlineData("(func (result (ref any)) (unreachable) (any.convert_extern))", true)]
    [InlineData("(func (param anyref) (result (ref extern)) (extern.convert_any (local.get 0)))", false)]
    [InlineData("(func (unreachable) (ref.as_non_null) (drop))", true)]
    [InlineData("(func (result anyref) (unreachable) (ref.as_non_null))", true)]
    [InlineData("(func (result i32) (unreachable) (ref.as_non_null))", false)] // The result is a reference
    [InlineData("(func (unreachable) (ref.as_non_null) (i32.const 0) (select) (drop))", false)] // A select without type of references
    public void Validate_ReferencesOfUnreachableCode(string function, bool expected)
        => Assert.Equal(expected, Runtime.Validate(WasmRuntime.WatToWasm("(module " + function + ")")));

    [Fact]
    public void Validate_And_Compile_RejectInvalidModules()
    {
        byte[] invalid = [0, 97, 115, 109, 1, 0, 0, 0, 1, 2, 3];
        Assert.False(Runtime.Validate(invalid));
        Assert.Throws<WasmCompileException>(() => Runtime.Compile(invalid));

        var valid = WasmRuntime.WatToWasm("(module)");
        Assert.True(Runtime.Validate(valid));
        Assert.Empty(Runtime.Compile(valid).Exports);
    }

    [Fact]
    public void Types_OfDiscardedModules_AreCollected()
    {
        using var runtime = new WasmRuntime();
        var kept = runtime.Compile(StructModule(fieldCount: 1));
        ValidateDistinctModules(runtime, 200);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        runtime.Registry.RemoveCollectedGroups();
        Assert.True(runtime.Registry.Count < 50, $"{runtime.Registry.Count} groups are kept");

        // The types that are used keep their identity: an equal type of another module is the same type
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(kept);
        var other = store.Instantiate(runtime.Compile(StructModule(fieldCount: 1)));
        Assert.Equal(1, other.GetFunction("get")!.Call(instance.GetFunction("new")!.Call()[0])[0].I32);

        static byte[] StructModule(int fieldCount) => WasmRuntime.WatToWasm($$"""
            (module
              (type $s (struct {{string.Concat(Enumerable.Repeat("(field i32) ", fieldCount))}}))
              (func (export "new") (result anyref) (struct.new_default $s))
              (func (export "get") (param anyref) (result i32) (ref.test (ref $s) (local.get 0))))
            """);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void ValidateDistinctModules(WasmRuntime runtime, int count)
        {
            for (var i = 2; i < count + 2; i++)
            {
                Assert.True(runtime.Validate(StructModule(i)));
            }
        }
    }

    [Fact]
    public void WatToWasm_InvalidText_Throws()
    {
        Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm("(module (func (export"));
    }

    [Theory]
    [InlineData(@"(module (func (export ""\u{ff323220}"")))")]
    [InlineData(@"(module (func (export ""\u{110000}"")))")]
    [InlineData(@"(module (func (export ""\u{d800}"")))")]
    public void WatToWasm_EscapeOfAnInvalidCodePoint_Throws(string text)
    {
        // 8 hexadecimal digits are a negative number of 32 bits, not a code point (fuzz regression)
        var exception = Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text));

        Assert.Contains("invalid code point", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(module (func (try (do) (delegate))))", "malformed delegate: expected a label")]
    [InlineData("(module (func (try (do) (delegate 0 1))))", "malformed delegate: expected a label")]
    [InlineData("(module (func (try (do) (delegate 0) (delegate 0))))", "malformed try: a clause follows delegate")]
    [InlineData("(module (func (try (do) (delegate 0) (catch_all))))", "malformed try: a clause follows delegate")]
    [InlineData("(module (tag $e) (func (try (do) (catch))))", "malformed catch: expected a tag")]
    [InlineData("(module (func try delegate))", "expected a label")]
    [InlineData("(module (tag $e) (func try catch))", "expected a tag")]
    [InlineData("(module (import \"m\" \"g\" (global)))", "malformed import: expected a global type")]
    [InlineData("(module (table 1 funcref) (elem (table) (i32.const 0) func))", "malformed table use")]
    [InlineData("(module (func) (table 1 funcref) (elem (table 0) func 0))", "malformed element segment: expected an offset")]
    [InlineData("(module (memory 1) (data (memory) (i32.const 0) \"a\"))", "malformed memory use")]
    public void WatToWasm_MalformedField_ThrowsFormatException(string text, string message)
    {
        var exception = Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text));
        Assert.Contains(message, exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    // A string or an identifier is not a number
    [InlineData("(module (func (drop (i32.const \"5\"))))")]
    [InlineData("(module (func (drop (i32.const $5))))")]
    [InlineData("(module (func (drop (i64.const \"5\"))))")]
    [InlineData("(module (func (drop (f32.const \"5\"))))")]
    [InlineData("(module (func (drop (f64.const $nan))))")]
    [InlineData("(module (func (drop (v128.const \"i64x2\" 1 2))))")]
    [InlineData("(module (func (drop (v128.const i64x2 1 $2))))")]
    [InlineData("(module (func (drop (i8x16.extract_lane_s \"1\" (v128.const i64x2 1 2)))))")]
    [InlineData("(module (memory 1) (func (drop (i32.load \"offset=1\" (i32.const 0)))))")]
    [InlineData("(module (memory 1) (func (drop (i32.load $offset=1 (i32.const 0)))))")]
    [InlineData("(module (func $f) (func (call \"0\")))")]
    [InlineData("(module (memory $m $1))")]
    [InlineData("(module (memory \"1\"))")]
    [InlineData("(module (memory 1 \"2\"))")]
    [InlineData("(module (table \"1\" funcref))")]
    [InlineData("(module (type $a (array i32)) (func (drop (array.new_fixed $a \"1\" (i32.const 0)))))")]
    // The rest of a field
    [InlineData("(module (func (import \"a\" \"b\") (param i32) (local i32) (this is ignored) 1 2 3))")]
    [InlineData("(module (func (import \"a\" \"b\") nop))")]
    [InlineData("(module (global (import \"a\" \"b\") i32 (i32.const 0)))")]
    [InlineData("(module (tag (import \"a\" \"b\") (param i32) nop))")]
    [InlineData("(module (tag (param i32) nop))")]
    [InlineData("(module (table (import \"a\" \"b\") 1 funcref (ref.null func)))")]
    [InlineData("(module (table (import \"a\" \"b\") funcref (elem)))")]
    [InlineData("(module (memory (import \"a\" \"b\") 1 (data \"x\")))")]
    [InlineData("(module (memory (import \"a\" \"b\") (data \"x\")))")]
    [InlineData("(module (memory 1 (data \"x\")))")]
    [InlineData("(module (memory (data \"x\") 1))")]
    [InlineData("(module (func) (table funcref (elem 0) 1))")]
    [InlineData("(module (import \"a\" \"b\" (func (param i32) nop)))")]
    [InlineData("(module (import \"a\" \"b\" (global i32 i32)))")]
    [InlineData("(module (import \"a\" \"b\" (memory 1 2 3)))")]
    [InlineData("(module (import \"a\" \"b\" (table 1 funcref 2)))")]
    [InlineData("(module (import \"a\" \"b\" (tag (param i32) 1)))")]
    [InlineData("(module (func (import \"a\" \"b\") (export \"c\")))")]
    [InlineData("(module (func (export \"c\" \"d\")))")]
    [InlineData("(module (type (struct (field $a i32 i32))))")]
    // A segment with a memory or a table is active
    [InlineData("(module (memory 1) (data (memory 0) \"abc\"))")]
    [InlineData("(module (func) (table 1 funcref) (elem (i32.const 0) func (ref.func 0)))")]
    [InlineData("(module (func) (table 1 funcref) (elem (i32.const 0) funcref 0))")]
    public void WatToWasm_InvalidText_ThrowsFormatException(string text)
    {
        Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text));
    }

    [Fact]
    public void WatToWasm_UnpairedSurrogate_ThrowsFormatException()
    {
        Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm("(module (memory 1) (data (i32.const 0) \"\ud800\"))"));
        Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm("(module (func (export \"a\udc00\")))"));
        Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm("(module (func (export \"\ud800a\")))"));
    }

    [Theory]
    [InlineData("(module (func (drop (f32.const nan))))")]
    [InlineData("(module (func (drop (f64.const -inf))))")]
    [InlineData("(module (func (drop (v128.const f32x4 inf nan:0x1 0x1p-1 -1))))")]
    [InlineData("(module (memory 1) (data 0 (i32.const 0) \"a\"))")]
    [InlineData("(module (func) (table 1 funcref) (elem 0 (i32.const 0) 0))")]
    [InlineData("(module (func) (table 1 funcref) (elem (i32.const 0) 0))")]
    [InlineData("(module (func) (table 1 funcref) (elem (i32.const 0) (ref.func 0)))")]
    [InlineData("(module (func (export \"a\") (export \"b\") (import \"c\" \"d\") (param i32)))")]
    [InlineData("(module (memory 1) (data (i32.const 0) \"\ud83d\ude00\"))")]
    public void WatToWasm_ValidText_IsAValidModule(string text)
    {
        Assert.True(Runtime.Validate(WasmRuntime.WatToWasm(text)));
    }

    [Fact]
    public void WatToWasm_LocalsOfAFunctionWhoseTypeIsImplicit()
    {
        // (type 0) is the type of the parameters and results of $a
        AssertLocalIsZero("(module (func $a (param i32) (result i32) (local.get 0)) (func (export \"f\") (type 0) (local $x i32) (local.get $x)))");

        // The type is added by a function that follows, and by a block
        AssertLocalIsZero("(module (func (export \"f\") (type 0) (local $x i32) (local.get $x)) (func $a (param i32) (result i32) (local.get 0)))");
        AssertLocalIsZero("(module (func (export \"f\") (type 1) (local $x i32) (local.get $x)) (func (i32.const 1) (block (param i32) (result i32)) drop))");

        static void AssertLocalIsZero(string text)
        {
            using var store = Runtime.CreateStore();
            var function = store.Instantiate(Compile(text)).GetFunction("f")!;
            Assert.Equal(0, function.Call(WasmValue.FromI32(5))[0].I32);
        }
    }

    [Theory]
    [InlineData("(module (func (param i32)) (func (type 0) (param i64)))")]
    [InlineData("(module (func (type 0) (param i64)) (func (param i32)))")]
    public void WatToWasm_InlineTypeThatIsNotTheImplicitType_Throws(string text)
    {
        var exception = Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text));
        Assert.Contains("inline function type", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0x1", 25_001, "p-100004", 1.0)]
    [InlineData("0x1", 25_001, "p-100005", 0.5)]
    [InlineData("0x1", 50_000, "p-200000", 1.0)]
    [InlineData("0x0.", 25_000, "1p100004", 1.0)]
    [InlineData("0x1", 25_001, "p-99999999999999999999999999", 0.0)]
    public void WatToWasm_HexadecimalFloatWithALargeExponent(string prefix, int zeros, string suffix, double expected)
    {
        var number = prefix + new string('0', zeros) + suffix;
        using var store = Runtime.CreateStore();
        var function = store.Instantiate(Compile("(module (func (export \"f\") (result f64 f32) (f64.const " + number + ") (f32.const " + number + ")))")).GetFunction("f")!;

        var results = function.Call();
        Assert.Equal(expected, results[0].F64);
        Assert.Equal((float)expected, results[1].F32);
    }

    [Theory]
    [InlineData("(", ")")]
    [InlineData("(block ", ")")]
    [InlineData("block ", "end ")]
    public void WatToWasm_DeeplyNestedText_Throws(string open, string close)
    {
        const int Depth = 1_000_000;
        var text = "(module (func " + string.Concat(Enumerable.Repeat(open, Depth)) + string.Concat(Enumerable.Repeat(close, Depth)) + "))";
        var exception = Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text));
        Assert.Contains("nesting too deep", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("(module (func ", "(block ", ")", "))", 9_998)]
    [InlineData("(module (func ", "block ", "end ", "))", 10_000)]
    [InlineData("(module (func ", "(if (i32.const 1) (then ", "))", "))", 4_999)]
    [InlineData("(module (func (drop ", "(i32.eqz ", ")", ")))", 9_997)]
    [InlineData("(module (global i32 (i32.const 0)) (func (local i32) (local.set 0 ", "(i32.add (global.get 0) ", ")", ")))", 9_997)]
    public void WatToWasm_Nesting_DoesNotDependOnTheStack(string prefix, string open, string close, string suffix, int maximumDepth)
    {
        var content = open.StartsWith("(i32", StringComparison.Ordinal) ? "i32.const 1" : "";
        if (content.Length > 0)
        {
            // The innermost operand is a list too
            content = "(" + content + ")";
            maximumDepth--;
        }

        var result = RunWithStack(256 * 1024, () => WasmRuntime.WatToWasm(CreateText(maximumDepth)));
        Assert.Equal(RunWithStack(16 * 1024 * 1024, () => WasmRuntime.WatToWasm(CreateText(maximumDepth))), result);
        Assert.True(Runtime.Validate(result));

        // The same text is not valid with any stack
        var exception = RunWithStack(16 * 1024 * 1024, () => Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(CreateText(maximumDepth + 1))));
        Assert.Contains("nesting too deep", exception.Message, StringComparison.Ordinal);

        string CreateText(int depth) => prefix + string.Concat(Enumerable.Repeat(open, depth)) + content + string.Concat(Enumerable.Repeat(close, depth)) + suffix;
    }

    private static T RunWithStack<T>(int stackSize, Func<T> action)
    {
        T? value = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                value = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }, stackSize);
        thread.Start();
        thread.Join();
        Assert.Null(error);
        return value!;
    }

    [Theory]
    [InlineData("types")]
    [InlineData("parameters")]
    [InlineData("integer")]
    [InlineData("hexadecimal float")]
    [InlineData("custom sections")]
    [InlineData("labels")]
    public void WatToWasm_LargeText_IsLinear(string kind)
    {
        // Each text takes minutes, or gigabytes, when the time is quadratic
        const int Count = 40_000;
        var text = new StringBuilder("(module ");
        string? error = null;
        switch (kind)
        {
            case "types":
                for (var i = 0; i < Count; i++)
                {
                    // The types of the functions are not the ones of the module
                    text.Append("(type (func (param ").Append(CreateTypes(i)).Append("))) (func (param ").Append(CreateTypes(i)).Append(") (result i32) unreachable)");
                }

                break;

            case "parameters":
                text.Append("(type $t (func (param").Insert(text.Length, " i32", 5 * Count).Append(")))").Insert(text.Length, "(func (type $t))", Count);
                break;

            case "integer":
                text.Append("(func (drop (i32.const ").Append('9', 200 * Count).Append(")))");
                error = "constant out of range";
                break;

            case "hexadecimal float":
                text.Append("(func (drop (f64.const 0x1.").Append('f', 200 * Count).Append(")))");
                break;

            case "custom sections":
                text.Insert(text.Length, "(@custom \"a\" (before code) \"b\")", 15 * Count);
                break;

            default:
                text.Append("(func block $outer ").Insert(text.Length, "block $a ", 9_000).Insert(text.Length, "br $outer ", 50 * Count).Insert(text.Length, "end $a ", 9_000).Append("end)");
                break;
        }

        text.Append(')');
        if (error is not null)
        {
            var exception = Assert.Throws<FormatException>(() => WasmRuntime.WatToWasm(text.ToString()));
            Assert.Contains(error, exception.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.NotEmpty(WasmRuntime.WatToWasm(text.ToString()));
        }

        static string CreateTypes(int value)
        {
            string[] types = ["i32", "i64", "f32", "f64"];
            var result = "";
            for (var i = 0; i < 8; i++, value /= 4)
            {
                result += " " + types[value % 4];
            }

            return result;
        }
    }

    [Fact]
    public async Task WatToWasm_CanBeCancelled()
    {
        Assert.Throws<OperationCanceledException>(() => WasmRuntime.WatToWasm("(module)", new CancellationToken(canceled: true)));

        // A conversion without check of the token during the reading of the text ends normally, at each attempt
        var text = "(module " + string.Concat(Enumerable.Repeat("(func (drop (i32.const 1)))", 1_000_000)) + ")";
        for (var i = 0; i < 100; i++)
        {
            using var cancellation = new CancellationTokenSource();
            using var started = new ManualResetEventSlim();
            var conversion = Task.Factory.StartNew(() =>
            {
                started.Set();
                try
                {
                    Text.SExpressionReader.Parse(text, cancellation.Token);
                    return false;
                }
                catch (OperationCanceledException)
                {
                    return true;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            started.Wait(TestContext.Current.CancellationToken);
            await Task.Delay(1, TestContext.Current.CancellationToken);
            await cancellation.CancelAsync();
            if (await conversion)
                return;
        }

        Assert.Fail("The reading of the text was not cancelled");
    }

    [Theory]
    [InlineData("(module (func ", "(block ", "(drop (i32.const 1))", ")", "))")]
    [InlineData("(module (func ", "(loop ", "br_table 0 0", ")", "))")]
    [InlineData("(component ", "(component ", "(core type (func (param i32)))", ")", ")")]
    [InlineData("(component ", "(component ", "(type (tuple u8 (list u8)))", ")", ")")]
    public void WatToWasm_EncodingCanBeCancelled(string prefix, string open, string item, string close, string suffix)
    {
        // Each list has 1,000 times the same node, on 6 levels: without a check of the token, the encoding never ends
        const int Levels = 6;
        var text = prefix + string.Concat(Enumerable.Repeat(open, Levels)) + item + string.Concat(Enumerable.Repeat(close, Levels)) + suffix;
        var root = Assert.Single(Text.SExpressionReader.Parse(text));
        var list = root.IsListOf("module") ? root.Items![1] : root;
        for (var i = 0; i < Levels; i++)
        {
            var nested = list.Items![^1];
            list.Items.AddRange(Enumerable.Repeat(nested, 1000));
            list = nested;
        }

        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        Assert.Throws<OperationCanceledException>(() => root.IsListOf("component") ? Text.ComponentWatParser.ParseComponent(root, cancellation.Token) : Text.WatParser.EncodeModule(root, cancellationToken: cancellation.Token));
    }

    [Fact]
    public void Module_ExposesImportsExportsAndCustomSections()
    {
        var bytes = WasmRuntime.WatToWasm("""
            (module
              (import "env" "f" (func (param i32) (result i64)))
              (import "env" "m" (memory 1 2 shared))
              (import "env" "t" (table i64 3 externref))
              (import "env" "g" (global (mut f32)))
              (import "env" "e" (tag (param i32)))
              (func (export "h")))
            """);

        // A custom section: id 0, size, name "hello", contents "world"
        byte[] custom = [0, 11, 5, .. "hello"u8, .. "world"u8];
        var module = Runtime.Compile([.. bytes, .. custom]);

        Assert.Equal(["f", "m", "t", "g", "e"], module.Imports.Select(import => import.Name));
        var function = Assert.IsType<WasmFunctionType>(module.Imports[0].Type);
        Assert.Equal([WasmValueType.I32], function.Parameters);
        Assert.Equal([WasmValueType.I64], function.Results);
        var memory = Assert.IsType<WasmMemoryType>(module.Imports[1].Type);
        Assert.Equal((1UL, (ulong?)2UL, false, true), (memory.Minimum, memory.Maximum, memory.Is64, memory.Shared));
        var table = Assert.IsType<WasmTableType>(module.Imports[2].Type);
        Assert.Equal((WasmValueType.ExternRef, 3UL, (ulong?)null, true), (table.ElementType, table.Minimum, table.Maximum, table.Is64));
        var global = Assert.IsType<WasmGlobalType>(module.Imports[3].Type);
        Assert.Equal((WasmValueType.F32, true), (global.ValueType, global.Mutable));
        Assert.Equal([WasmValueType.I32], Assert.IsType<WasmTagType>(module.Imports[4].Type).Parameters);

        var export = Assert.Single(module.Exports);
        Assert.Equal(("h", WasmExternKind.Function), (export.Name, export.Type.Kind));
        Assert.Equal("world", Encoding.ASCII.GetString(Assert.Single(module.GetCustomSections("hello")).Span));
        Assert.Empty(module.GetCustomSections("other"));
    }

    [Fact]
    public void WatToWasm_CustomAnnotations_AreCustomSections()
    {
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (@custom "a" "1") (@"custom" "b" (before first) "2" "3") (func) (@other "c"))"""));
        Assert.Equal("1", Encoding.ASCII.GetString(Assert.Single(module.GetCustomSections("a")).Span));
        Assert.Equal("23", Encoding.ASCII.GetString(Assert.Single(module.GetCustomSections("b")).Span));
        Assert.Empty(module.GetCustomSections("c"));
    }

    [Fact]
    public void Instantiate_MissingOrMismatchedImport_ThrowsLinkException()
    {
        var module = Compile("""(module (import "env" "f" (func (param i32))))""");
        using var store = Runtime.CreateStore();

        var missing = Assert.Throws<WasmLinkException>(() => store.Instantiate(module, new WasmImports()));
        Assert.Contains("'env'.'f'", missing.Message, StringComparison.Ordinal);

        var wrongType = store.CreateFunction(new WasmFunctionType([WasmValueType.I64], []), (_, _) => { });
        Assert.Throws<WasmLinkException>(() => store.Instantiate(module, [wrongType]));
        Assert.Throws<WasmLinkException>(() => store.Instantiate(module));
    }

    [Fact]
    public void Instantiate_ModuleOfAnotherRuntime_Throws()
    {
        using var otherRuntime = new WasmRuntime();
        var module = otherRuntime.Compile(WasmRuntime.WatToWasm("(module)"));
        using var store = Runtime.CreateStore();
        Assert.Throws<ArgumentException>(() => store.Instantiate(module));
    }

    [Fact]
    public void Instance_ReturnsTheSameObjectsForTheSameAddresses()
    {
        var module = Compile("""
            (module
              (func $f (export "f"))
              (export "g" (func $f))
              (memory (export "m") 1))
            """);
        using var store = Runtime.CreateStore();
        var instance = store.Instantiate(module);

        Assert.Same(instance.GetFunction("f"), instance.GetFunction("g"));
        Assert.Same(instance.GetMemory("m"), instance.GetMemory("m"));
        Assert.Null(instance.GetFunction("m"));
        Assert.Null(instance.GetExport("missing"));
    }

    [Fact]
    public void HostFunction_ExceptionIsThrownByTheCall()
    {
        var module = Compile("""
            (module
              (import "env" "f" (func $f))
              (func (export "run") (call $f)))
            """);
        using var store = Runtime.CreateStore();
        var state = new object();
        var function = store.CreateFunction(new WasmFunctionType([], []), (_, _) => throw new InvalidOperationException("host failure"), state);
        Assert.Same(state, function.HostState);

        var run = store.Instantiate(module, [function]).GetFunction("run")!;
        var exception = Assert.Throws<InvalidOperationException>(() => run.Call());
        Assert.Equal("host failure", exception.Message);
    }

    [Fact]
    public void ExternRef_KeepsTheHostValue()
    {
        var module = Compile("""(module (func (export "identity") (param externref) (result externref) (local.get 0)))""");
        using var store = Runtime.CreateStore();
        var identity = store.Instantiate(module).GetFunction("identity")!;

        var value = new object();
        var result = Assert.IsType<WasmHostReference>(identity.Call(WasmValue.FromHostValue(value))[0].Reference);
        Assert.Same(value, result.Value);
        Assert.Null(identity.Call(WasmValue.Null)[0].Reference);
    }

    [Fact]
    public void Invoke_WrongArguments_ThrowsTypeMismatch()
    {
        var module = Compile("""(module (func (export "f") (param i32)))""");
        using var store = Runtime.CreateStore();
        var function = store.Instantiate(module).GetFunction("f")!;
        Assert.Throws<WasmTypeMismatchException>(() => function.Call());
        Assert.Throws<WasmTypeMismatchException>(() => function.Invoke([WasmValue.FromI32(1)], new WasmValue[1]));
    }

    /// <summary>
    /// The exceptions between the functions of a module that throws them, the functions of a module that only calls it, and the
    /// host, with every way to call a function: the compiled functions of the first module return their exceptions, the ones of
    /// the second module receive exceptions of .NET.
    /// </summary>
    [Fact]
    public void Exceptions_BetweenModules()
    {
        // Name, parameters, results, arguments of a call from the parameter $n: a function throws $n when it is negative
        (string Name, string Parameters, string Results, string Arguments)[] functions =
        [
            ("one", "i32", "i32", "(local.get $n)"),
            ("none", "i32", "", "(local.get $n)"),
            ("many", "i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32", "i32", "(local.get $n)" + string.Concat(Enumerable.Repeat(" (i32.const 1)", 13))),
            ("multi", "i32", "i32 i64 i32", "(local.get $n)"),
            ("reference", "i32", "externref", "(local.get $n)"),
            ("vector", "i32", "v128", "(local.get $n)"),
            ("loop", "i32", "i32", "(local.get $n)"),
            ("tail", "i32", "i32", "(local.get $n)"),
            ("host", "i32", "i32", "(local.get $n)"),
            ("nested", "i32", "i32", "(local.get $n)"),
            ("again", "i32", "i32", "(local.get $n)"),
        ];

        var expected = Run(threshold: -1);
        Assert.Contains("one-import-direct(-5): throws -5", expected);
        Assert.Contains("one-table-catch(-5): caught -5", expected);
        Assert.Contains("host-ref-outer(-5): caught -5", expected);
        Assert.Contains("again-import-direct(-5): throws -4", expected);
        foreach (var threshold in new[] { 0, 1, 2, 5 })
        {
            Assert.Equal(expected, Run(threshold));
        }

        List<string> Run(int threshold)
        {
            using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
            using var store = runtime.CreateStore();
            var throwing = """
                (module
                  (import "host" "throw" (func $host_throw (param i32) (result i32)))
                  (tag $e (export "e") (param i32))
                  (type $t (func (param i32) (result i32)))
                  (table 1 funcref)
                  (elem (i32.const 0) $one)
                  (func $check (param $n i32) (if (i32.lt_s (local.get $n) (i32.const 0)) (then (throw $e (local.get $n)))))
                  (func $one (export "one") (param $n i32) (result i32) (call $check (local.get $n)) (i32.add (local.get $n) (i32.const 1)))
                  (func (export "none") (param $n i32) (call $check (local.get $n)))
                  (func (export "many") (param $n i32) (param i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32) (result i32) (call $one (local.get $n)))
                  (func $multi (export "multi") (param $n i32) (result i32 i64 i32) (call $check (local.get $n)) (i32.const 1) (i64.const 2) (local.get $n))
                  (func (export "reference") (param $n i32) (result externref) (call $check (local.get $n)) (ref.null extern))
                  (func (export "vector") (param $n i32) (result v128) (call $check (local.get $n)) (i32x4.splat (local.get $n)))
                  (func (export "loop") (param $n i32) (result i32) (local $i i32)
                    (loop $l (local.set $i (i32.add (local.get $i) (i32.const 1))) (br_if $l (i32.lt_u (local.get $i) (i32.const 30))))
                    (loop $l
                      (if (i32.eq (local.get $i) (i32.const 60)) (then (call $check (local.get $n))))
                      (local.set $i (i32.add (local.get $i) (i32.const 1)))
                      (br_if $l (i32.lt_u (local.get $i) (i32.const 90))))
                    (local.get $i))
                  (func (export "tail") (param $n i32) (result i32) (return_call_indirect (type $t) (local.get $n) (i32.const 0)))
                  (func $from_host (export "host") (param $n i32) (result i32) (i32.add (call $host_throw (local.get $n)) (i32.const 3)))
                  (func (export "nested") (param $n i32) (result i32) (local $r i32)
                    (block $caught (result i32)
                      (try_table (catch $e $caught) (local.set $r (call $one (local.get $n))) (drop (call $from_host (local.get $n))) (call $multi (local.get $n)) (drop) (drop) (drop))
                      (local.get $r))
                    (i32.const 1000) (i32.add))
                  (func (export "again") (param $n i32) (result i32)
                    (block $caught (result i32 exnref)
                      (try_table (catch_ref $e $caught) (return (call $one (local.get $n))))
                      (unreachable))
                    (drop) (local.set $n)
                    (block $again (result exnref)
                      (try_table (catch_all_ref $again) (throw $e (i32.add (local.get $n) (i32.const 1))))
                      (unreachable))
                    (throw_ref)))
                """;

            // The second module has no throw instruction
            var calls = new StringBuilder();
            var outer = new StringBuilder();
            calls.AppendLine("(module (tag $e (import \"lib\" \"e\") (param i32))");
            outer.AppendLine("(module (tag $e (import \"lib\" \"e\") (param i32))");
            foreach (var (name, parameters, results, _) in functions)
            {
                calls.AppendLine($"(import \"lib\" \"{name}\" (func ${name} (param {parameters}) (result {results}))) (type $t_{name} (func (param {parameters}) (result {results})))");
                foreach (var kind in new[] { "import", "table", "ref" })
                {
                    outer.AppendLine($"(import \"calls\" \"{name}-{kind}-direct\" (func ${name}-{kind} (param i32) (result {results})))");
                }
            }

            calls.AppendLine($"(table funcref (elem {string.Join(' ', functions.Select(function => "$" + function.Name))}))");
            for (var i = 0; i < functions.Length; i++)
            {
                var (name, _, results, arguments) = functions[i];
                var clear = string.Concat(Enumerable.Repeat(" (drop)", results.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length));
                foreach (var (kind, call) in new[] { ("import", $"(call ${name} {arguments})"), ("table", $"(call_indirect (type $t_{name}) {arguments} (i32.const {i}))"), ("ref", $"(call_ref $t_{name} {arguments} (ref.func ${name}))") })
                {
                    calls.AppendLine($"(func (export \"{name}-{kind}-direct\") (param $n i32) (result {results}) {call})");
                    calls.AppendLine($"(func (export \"{name}-{kind}-catch\") (param $n i32) (result i32) (block $c (result i32) (try_table (catch $e $c) {call} {clear}) (return (i32.const 77))))");
                    outer.AppendLine($"(func (export \"{name}-{kind}-outer\") (param $n i32) (result i32) (block $c (result i32) (try_table (catch $e $c) (call ${name}-{kind} (local.get $n)) {clear}) (return (i32.const 77))))");
                }
            }

            calls.Append(')');
            outer.Append("(func (export \"throws\") (throw $e (i32.const 1))))");

            WasmTag? tag = null;
            var hostThrow = store.CreateFunction(new WasmFunctionType([WasmValueType.I32], [WasmValueType.I32]), (arguments, results) =>
            {
                if (arguments[0].I32 < 0)
                    throw new WasmThrowException(store.CreateException(tag!, [arguments[0]]));

                results[0] = arguments[0];
            });
            var linker = new Dictionary<(string, string), WasmExtern> { [("host", "throw")] = hostThrow };
            var lib = Instantiate(throwing);
            tag = (WasmTag)lib.Exports.Single(export => export.Name == "e").Value;
            AddExports("lib", lib);
            var callsInstance = Instantiate(calls.ToString());
            AddExports("calls", callsInstance);
            var outerInstance = Instantiate(outer.ToString());

            var log = new List<string>();
            for (var round = 0; round < 3; round++)
            {
                foreach (var instance in new[] { lib, callsInstance, outerInstance })
                {
                    foreach (var (name, value) in instance.Exports)
                    {
                        if (value is not WasmFunction function || function.Type.Parameters.Length == 0)
                            continue;

                        foreach (var n in new[] { 7, -5, 0, -6 })
                        {
                            var arguments = Enumerable.Repeat(WasmValue.FromI32(1), function.Type.Parameters.Length).ToArray();
                            arguments[0] = WasmValue.FromI32(n);
                            string result;
                            try
                            {
                                var values = function.Call(arguments);
                                result = n < 0 && !name.EndsWith("-direct", StringComparison.Ordinal) && name.Contains('-', StringComparison.Ordinal) ? "caught " + values[0].I32.ToString(CultureInfo.InvariantCulture) : string.Join(',', values.Select(item => item.ToString()));
                            }
                            catch (WasmThrowException ex)
                            {
                                result = "throws " + ex.Exception.GetArgument(0).I32.ToString(CultureInfo.InvariantCulture);
                            }

                            log.Add(string.Create(CultureInfo.InvariantCulture, $"{name}({n}): {result}"));
                        }
                    }
                }
            }

            return log;

            WasmInstance Instantiate(string text)
            {
                var module = runtime.Compile(WasmRuntime.WatToWasm(text));
                return store.Instantiate(module, [.. module.Imports.Select(import => linker[(import.Module, import.Name)])]);
            }

            void AddExports(string moduleName, WasmInstance instance)
            {
                foreach (var (name, value) in instance.Exports)
                {
                    linker[(moduleName, name)] = value;
                }
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Invoke_NumbersAndReferences(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func (export "numbers") (param i32 i64 f32 f64) (result f64 f32 i64 i32)
                (local.get 3) (local.get 2) (local.get 1) (local.get 0))
              (func (export "mixed") (param i32 externref) (result externref i32)
                (local.get 1) (local.get 0))
              (func (export "i32") (param i64) (result i32)
                (i32.wrap_i64 (local.get 0)))
              (func (export "null") (param i32) (result externref) (local externref)
                (local.get 1)))
            """)));
        var numbers = instance.GetFunction("numbers")!;
        var mixed = instance.GetFunction("mixed")!;
        var reference = WasmValue.FromHostValue("a");
        for (var i = 0; i < 3; i++)
        {
            // The references and the numbers use the same slots of the stack, one after the other
            WasmValue[] arguments = [WasmValue.FromI32(int.MinValue), WasmValue.FromI64(long.MinValue + 1), WasmValue.FromF32Bits(unchecked((int)0xFFA00001)), WasmValue.FromF64Bits(0x7FF4000000000001)];
            Assert.Equal(arguments.Reverse(), numbers.Call(arguments));
            Assert.Equal([reference, WasmValue.FromI32(-1)], mixed.Call(WasmValue.FromI32(-1), reference));
            Assert.Equal([WasmValue.FromI32(-1)], instance.GetFunction("i32")!.Call(WasmValue.FromI64(0x1234_FFFF_FFFF)));
            Assert.Equal([WasmValue.Null], instance.GetFunction("null")!.Call(WasmValue.FromI32(1)));

            Assert.Throws<WasmTypeMismatchException>(() => numbers.Call(arguments[0], arguments[0], arguments[2], arguments[3]));
            Assert.Throws<WasmTypeMismatchException>(() => numbers.Call(arguments[0], arguments[1], arguments[2], reference));
            Assert.Throws<WasmTypeMismatchException>(() => mixed.Call(reference, reference));
        }
    }

    [Fact]
    public void Recursion_TrapsWithStackOverflow()
    {
        var module = Compile("""(module (func $f (export "f") (call $f)))""");
        using var store = Runtime.CreateStore();
        var exception = Assert.Throws<WasmTrapException>(() => store.Instantiate(module).GetFunction("f")!.Call());
        Assert.Equal(WasmTrapKind.StackOverflow, exception.TrapKind);
    }

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(100, false)]
    [InlineData(-1, true)]
    [InlineData(0, true)]
    public void Recursion_ThroughAHostFunction_TrapsWithStackOverflow(int threshold, bool references)
    {
        // The exception goes through a .NET frame at each level: a frame that catches it and throws it again uses the stack
        // until the end of the unwinding
        var type = references ? "externref" : "i32";
        var valueType = references ? WasmValueType.ExternRef : WasmValueType.I32;
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (import "host" "call" (func $call (param {{type}}) (result {{type}})))
              (func (export "run") (param {{type}}) (result {{type}}) (call $call (local.get 0)))
              (func (export "identity") (param {{type}}) (result {{type}}) (local.get 0)))
            """));
        using var store = runtime.CreateStore();
        WasmFunction? run = null;
        var depth = 0;
        var call = store.CreateFunction(new WasmFunctionType([valueType], [valueType]), (caller, arguments, results) =>
        {
            depth++;
            run!.Invoke(arguments, results);
        });
        var instance = store.Instantiate(module, [call]);
        run = instance.GetFunction("run");

        List<WasmTrapException> exceptions = [];
        var thread = new Thread(() =>
        {
            for (var i = 0; i < 2; i++)
            {
                exceptions.Add(Assert.Throws<WasmTrapException>(() => run!.Call(WasmValue.Default(valueType))));
            }
        }, maxStackSize: 1536 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal([WasmTrapKind.StackOverflow, WasmTrapKind.StackOverflow], exceptions.Select(exception => exception.TrapKind));
        Assert.True(depth > 100, $"The recursion stopped after {depth} calls");
        Assert.Equal(WasmValue.Default(valueType), instance.GetFunction("identity")!.Call(WasmValue.Default(valueType))[0]);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Recursion_ThroughTheStartFunction_TrapsWithStackOverflow(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (import "host" "call" (func $call)) (start $call))"""));
        using var store = runtime.CreateStore();
        WasmFunction? call = null;
        call = store.CreateFunction(new WasmFunctionType([], []), (caller, arguments, results) => caller.Store.Instantiate(module, [call!]));

        WasmTrapException? exception = null;
        var thread = new Thread(() => exception = Assert.Throws<WasmTrapException>(() => store.Instantiate(module, [call])), maxStackSize: 1536 * 1024);
        thread.Start();
        thread.Join();

        Assert.Equal(WasmTrapKind.StackOverflow, exception?.TrapKind);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void HostFunction_CallsWebAssembly_TheCallersContinue(int threshold)
    {
        // The nested loop of the interpreter returns to the host function, then the outer loop continues its frames
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        WasmFunction? inner = null;
        var host = store.CreateFunction(
            new WasmFunctionType([WasmValueType.I32], [WasmValueType.I32]),
            (arguments, results) => results[0] = WasmValue.FromI32(inner!.Call(arguments[0])[0].I32 + 1000));
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host (param i32) (result i32)))
              (tag $e (param i32))
              (func $double (param i32) (result i32) (i32.mul (local.get 0) (i32.const 2)))
              (func $add1 (param i32) (result i32) (i32.add (call $double (local.get 0)) (i32.const 1)))
              (func (export "inner") (param i32) (result i32)
                (if (i32.eqz (local.get 0)) (then (throw $e (i32.const 7))))
                (call $add1 (local.get 0)))
              (func $middle (param i32) (result i32) (i32.add (call $host (local.get 0)) (call $add1 (i32.const 10))))
              (func (export "outer") (param i32) (result i32)
                (block $caught (result i32)
                  (try_table (catch $e $caught)
                    (return (i32.add (call $middle (local.get 0)) (i32.const 100))))
                  (unreachable))))
            """));
        var instance = store.Instantiate(module, [host]);
        inner = instance.GetFunction("inner");
        var outer = instance.GetFunction("outer")!;

        // inner(5) = 11, host = 1011, add1(10) = 21, middle = 1032, outer = 1132
        Assert.Equal(1132, outer.Call(WasmValue.FromI32(5))[0].I32);

        // inner(0) throws through the host function: the handler of outer catches the exception
        Assert.Equal(7, outer.Call(WasmValue.FromI32(0))[0].I32);
        Assert.Equal(1132, outer.Call(WasmValue.FromI32(5))[0].I32);
    }

    [Fact]
    public void BulkMemory_CompiledCode_RunsAsTheInterpreter()
    {
        // memory.copy and memory.fill of a 32-bit memory, of a 64-bit memory, and between the two: the loads after them are
        // inline accesses of the compiled code
        var bytes = WasmRuntime.WatToWasm("""
            (module
              (memory $m32 (export "m32") 1)
              (memory $m64 (export "m64") i64 1)
              (data (memory $m32) (i32.const 0) "\01\02\03\04\05\06\07\08\09\0a\0b\0c\0d\0e\0f\10")
              (data (memory $m32) (i32.const 65520) "\f1\f2\f3\f4\f5\f6\f7\f8\f9\fa\fb\fc\fd\fe\ff\f0")
              (data (memory $m64) (i64.const 0) "\21\22\23\24\25\26\27\28\29\2a\2b\2c\2d\2e\2f\20")
              (data (memory $m64) (i64.const 65520) "\c1\c2\c3\c4\c5\c6\c7\c8\c9\ca\cb\cc\cd\ce\cf\c0")
              (func (export "copy32") (param i32 i32 i32) (result i64)
                (memory.copy $m32 $m32 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m32 (i32.const 0)) (i64.load $m32 (i32.const 65528))))
              (func (export "fill32") (param i32 i32 i32) (result i64)
                (memory.fill $m32 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m32 (i32.const 0)) (i64.load $m32 (i32.const 65528))))
              (func (export "copy64") (param i64 i64 i64) (result i64)
                (memory.copy $m64 $m64 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m64 (i64.const 0)) (i64.load $m64 (i64.const 65528))))
              (func (export "fill64") (param i64 i32 i64) (result i64)
                (memory.fill $m64 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m64 (i64.const 0)) (i64.load $m64 (i64.const 65528))))
              (func (export "copy32to64") (param i64 i32 i32) (result i64)
                (memory.copy $m64 $m32 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m64 (i64.const 0)) (i64.load $m64 (i64.const 65528))))
              (func (export "copy64to32") (param i32 i64 i32) (result i64)
                (memory.copy $m32 $m64 (local.get 0) (local.get 1) (local.get 2))
                (i64.xor (i64.load $m32 (i32.const 0)) (i64.load $m32 (i32.const 65528)))))
            """);

        (string Function, WasmValue[] Arguments)[] calls =
        [
            // Count 0, at the end of the memory (allowed) and after it (a trap)
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(0), WasmValue.FromI32(0)]),
            ("copy32", [WasmValue.FromI32(65536), WasmValue.FromI32(65536), WasmValue.FromI32(0)]),
            ("copy32", [WasmValue.FromI32(65537), WasmValue.FromI32(0), WasmValue.FromI32(0)]),
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(65537), WasmValue.FromI32(0)]),
            ("fill32", [WasmValue.FromI32(65536), WasmValue.FromI32(1), WasmValue.FromI32(0)]),
            ("fill32", [WasmValue.FromI32(65537), WasmValue.FromI32(1), WasmValue.FromI32(0)]),

            // -1 is the last 32-bit address, not a negative one
            ("copy32", [WasmValue.FromI32(-1), WasmValue.FromI32(0), WasmValue.FromI32(1)]),
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(-1), WasmValue.FromI32(1)]),
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(0), WasmValue.FromI32(-1)]),
            ("fill32", [WasmValue.FromI32(-1), WasmValue.FromI32(1), WasmValue.FromI32(1)]),
            ("fill32", [WasmValue.FromI32(0), WasmValue.FromI32(1), WasmValue.FromI32(-1)]),

            // Overlapping ranges, forward and backward
            ("copy32", [WasmValue.FromI32(1), WasmValue.FromI32(0), WasmValue.FromI32(8)]),
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(3), WasmValue.FromI32(8)]),
            ("copy32", [WasmValue.FromI32(65524), WasmValue.FromI32(65520), WasmValue.FromI32(12)]),

            // The last bytes, and one byte more (the memory is not changed by the trap)
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(65530), WasmValue.FromI32(6)]),
            ("copy32", [WasmValue.FromI32(0), WasmValue.FromI32(65530), WasmValue.FromI32(7)]),
            ("copy32", [WasmValue.FromI32(65530), WasmValue.FromI32(0), WasmValue.FromI32(7)]),
            ("fill32", [WasmValue.FromI32(65520), WasmValue.FromI32(0x1ab), WasmValue.FromI32(16)]),
            ("fill32", [WasmValue.FromI32(65521), WasmValue.FromI32(2), WasmValue.FromI32(16)]),
            ("fill32", [WasmValue.FromI32(2), WasmValue.FromI32(-1), WasmValue.FromI32(3)]),

            // 64-bit memory: the high bits of the addresses and of the count are not ignored
            ("copy64", [WasmValue.FromI64(0), WasmValue.FromI64(0), WasmValue.FromI64(0)]),
            ("copy64", [WasmValue.FromI64(65536), WasmValue.FromI64(65536), WasmValue.FromI64(0)]),
            ("copy64", [WasmValue.FromI64(65537), WasmValue.FromI64(0), WasmValue.FromI64(0)]),
            ("copy64", [WasmValue.FromI64(-1), WasmValue.FromI64(0), WasmValue.FromI64(1)]),
            ("copy64", [WasmValue.FromI64(0), WasmValue.FromI64(0), WasmValue.FromI64(-1)]),
            ("copy64", [WasmValue.FromI64(0x1_0000_0000), WasmValue.FromI64(0), WasmValue.FromI64(1)]),
            ("copy64", [WasmValue.FromI64(0), WasmValue.FromI64(0), WasmValue.FromI64(0x1_0000_0004)]),
            ("copy64", [WasmValue.FromI64(2), WasmValue.FromI64(0), WasmValue.FromI64(10)]),
            ("copy64", [WasmValue.FromI64(65520), WasmValue.FromI64(65522), WasmValue.FromI64(14)]),
            ("fill64", [WasmValue.FromI64(65536), WasmValue.FromI32(1), WasmValue.FromI64(0)]),
            ("fill64", [WasmValue.FromI64(-1), WasmValue.FromI32(1), WasmValue.FromI64(1)]),
            ("fill64", [WasmValue.FromI64(0x1_0000_0000), WasmValue.FromI32(1), WasmValue.FromI64(1)]),
            ("fill64", [WasmValue.FromI64(0), WasmValue.FromI32(1), WasmValue.FromI64(0x1_0000_0004)]),
            ("fill64", [WasmValue.FromI64(4), WasmValue.FromI32(0x17f), WasmValue.FromI64(3)]),

            // Between a 32-bit and a 64-bit memory: the count is 32-bit
            ("copy32to64", [WasmValue.FromI64(8), WasmValue.FromI32(0), WasmValue.FromI32(8)]),
            ("copy32to64", [WasmValue.FromI64(0x1_0000_0000), WasmValue.FromI32(0), WasmValue.FromI32(1)]),
            ("copy32to64", [WasmValue.FromI64(0), WasmValue.FromI32(-1), WasmValue.FromI32(1)]),
            ("copy32to64", [WasmValue.FromI64(0), WasmValue.FromI32(0), WasmValue.FromI32(-1)]),
            ("copy64to32", [WasmValue.FromI32(65528), WasmValue.FromI64(0), WasmValue.FromI32(8)]),
            ("copy64to32", [WasmValue.FromI32(0), WasmValue.FromI64(0x1_0000_0000), WasmValue.FromI32(1)]),
            ("copy64to32", [WasmValue.FromI32(0), WasmValue.FromI64(65536), WasmValue.FromI32(0)]),
        ];

        var interpreted = Run(compilationThreshold: -1, out var interpretedMemories);
        var compiled = Run(compilationThreshold: 0, out var compiledMemories);
        Assert.Equal(interpreted, compiled);
        Assert.Equal(interpretedMemories.Memory32, compiledMemories.Memory32);
        Assert.Equal(interpretedMemories.Memory64, compiledMemories.Memory64);

        Assert.Equal("copy32 trap: out of bounds memory access", compiled[2]);
        Assert.Equal("copy32 trap: out of bounds memory access", compiled[6]);
        Assert.Equal("copy64 trap: out of bounds memory access", compiled[25]);
        Assert.Equal("copy32to64 trap: out of bounds memory access", compiled[35]);

        // The overlapping copies move the bytes as if they were copied to a buffer first (bytes 6 to 9)
        byte[] expected = [0xf7, 0xf8, 0xff, 0xff, 0xff, 0xfc, 0x0a, 0x0b, 0x08, 0x0a];
        Assert.Equal(expected, compiledMemories.Memory32[..10]);

        List<string> Run(int compilationThreshold, out (byte[] Memory32, byte[] Memory64) memories)
        {
            using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = compilationThreshold });
            using var store = runtime.CreateStore();
            var instance = store.Instantiate(runtime.Compile(bytes));
            var results = new List<string>();
            foreach (var (function, arguments) in calls)
            {
                try
                {
                    results.Add(function + " " + instance.GetFunction(function)!.Call(arguments)[0].I64.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                catch (WasmTrapException ex)
                {
                    results.Add(function + " trap: " + ex.Message);
                }
            }

            Assert.Equal(compilationThreshold >= 0 && System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported, ((CodeFunction)instance.GetFunction("copy64to32")!).Code.Compiled is not null);
            memories = (instance.GetMemory("m32")!.GetSpan().ToArray(), instance.GetMemory("m64")!.GetSpan().ToArray());
            return results;
        }
    }

    [Fact]
    public void JitOps_NamedAfterAnOperation_HaveTheShapeOfThisOperation()
    {
        // The compiler registers the methods of JitOps whose name is an operation by their parameters: a method named
        // MemoryFill(ManagedMemory, long, long, long) would be taken for a store
        var operations = typeof(Op).GetFields().Where(field => field.IsLiteral).Select(field => field.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var method in typeof(JitOps).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static))
        {
            if (!operations.Contains(method.Name))
                continue;

            var parameters = method.GetParameters();
            if (parameters is [{ ParameterType: var memoryType }, ..] && memoryType == typeof(ManagedMemory) && method.Name is not "MemorySize" and not "MemoryGrow")
            {
                Assert.True(method.Name.Contains("Load", StringComparison.Ordinal) || method.Name.Contains("Store", StringComparison.Ordinal), $"{method.Name} is not a load or a store");
            }
        }

        Assert.Null(typeof(JitOps).GetMethod(nameof(Op.MemoryCopy)));
        Assert.Null(typeof(JitOps).GetMethod(nameof(Op.MemoryFill)));
        Assert.Null(typeof(JitOps).GetMethod(nameof(Op.MemoryInit)));
    }

    /// <summary>The vector instructions without immediates: the compiled code gives the same lanes as the interpreter.</summary>
    [Fact]
    public void Vectors_CompiledCode_RunsAsTheInterpreter()
    {
        // One function per instruction, with the operands of its shape
        var opcodes = new List<(int Opcode, int Shape)>();
        for (var opcode = 0; opcode <= 0x113; opcode++)
        {
            if (FunctionCompiler.GetSimdShapeCode((uint)opcode) is not 0 and var shape)
            {
                opcodes.Add((opcode, shape));
            }
        }

        Assert.HasCountGreaterThan(200, opcodes);
        var functions = opcodes.Select((item, index) => (item.Shape, Code: EncodeVectorFunction(item.Opcode, item.Shape), Name: "f" + index.ToString(CultureInfo.InvariantCulture))).ToArray();
        var binary = EncodeVectorModule(functions);
        using var interpreter = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = -1 });
        using var compiler = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = 0 });
        using var interpreterStore = interpreter.CreateStore();
        using var compilerStore = compiler.CreateStore();
        var interpreted = interpreterStore.Instantiate(interpreter.Compile(binary));
        var compiled = compilerStore.Instantiate(compiler.Compile(binary));
        var values = GetVectorValues();
        for (var index = 0; index < opcodes.Count; index++)
        {
            var name = functions[index].Name;
            for (var i = 0; i < values.Length; i++)
            {
                WasmValue[] arguments = [values[i], values[(i * 7 + 3) % values.Length], values[(i * 5 + 1) % values.Length], WasmValue.FromI32(i * 3)];
                var expected = interpreted.GetFunction(name)!.Call(arguments)[0];
                var actual = compiled.GetFunction(name)!.Call(arguments)[0];
                Assert.True(AreSameLanes(opcodes[index].Opcode, expected, actual), $"0xFD 0x{opcodes[index].Opcode:X} with the values {i}: {expected} is interpreted, {actual} is compiled");
            }
        }

        static byte[] EncodeVectorFunction(int opcode, int shape)
        {
            // The operands: local.get 0, 1 and 2 (the vectors), or local.get 0 and 3 (the count of a shift)
            byte[] operands = shape switch
            {
                1 or 4 => [0x20, 0],
                2 => [0x20, 0, 0x20, 1],
                3 => [0x20, 0, 0x20, 1, 0x20, 2],
                _ => [0x20, 0, 0x20, 3],
            };
            byte[] instruction = opcode < 0x80 ? [0xFD, (byte)opcode] : [0xFD, (byte)(opcode | 0x80), (byte)(opcode >> 7)];
            byte[] body = [0, .. operands, .. instruction, 0x0B];
            return [(byte)body.Length, .. body];
        }

        static byte[] EncodeVectorModule((int Shape, byte[] Code, string Name)[] functions)
        {
            static byte[] Number(int value) => value < 0x80 ? [(byte)value] : value < 0x4000 ? [(byte)(value | 0x80), (byte)(value >> 7)] : [(byte)(value | 0x80), (byte)((value >> 7) | 0x80), (byte)(value >> 14)];
            static byte[] Section(int id, byte[] content) => [(byte)id, .. Number(content.Length), .. content];
            byte[] parameters = [0x60, 4, 0x7B, 0x7B, 0x7B, 0x7F, 1];
            return
            [
                0, (byte)'a', (byte)'s', (byte)'m', 1, 0, 0, 0,
                .. Section(1, [2, .. parameters, 0x7B, .. parameters, 0x7F]),
                .. Section(3, [.. Number(functions.Length), .. functions.Select(function => (byte)(function.Shape == 4 ? 1 : 0))]),
                .. Section(7, [.. Number(functions.Length), .. functions.SelectMany((function, index) => (byte[])[(byte)function.Name.Length, .. Encoding.UTF8.GetBytes(function.Name), 0, .. Number(index)])]),
                .. Section(10, [.. Number(functions.Length), .. functions.SelectMany(function => function.Code)]),
            ];
        }

        static WasmValue[] GetVectorValues()
        {
            uint[] singles = [0, 0x8000_0000, 0x3F80_0000, 0xBF00_0000, 0x7F80_0000, 0xFF80_0000, 0x7FC0_0000, 0x7FA0_0001, 0xFFC1_2345, 1, 0x4F00_0000, 0xCF00_0001, 0x4F80_0000, 0x4020_0000, 0xBFC0_0000, 0x3EFF_FFFF];
            double[] doubles = [0, -0d, 1.5, -2.5, double.PositiveInfinity, double.NegativeInfinity, double.NaN, BitConverter.UInt64BitsToDouble(0x7FF4_0000_0000_0001), int.MaxValue + 0.5, int.MinValue - 1d, uint.MaxValue + 1d, double.Epsilon, 1e300];
            byte[] bytes = [0, 1, 127, 128, 255, 129, 2, 15, 16, 31, 64, 200];
            short[] shorts = [0, 1, short.MaxValue, short.MinValue, -1, 255, 256, 127, 128, -128, -129];
            var result = new List<WasmValue>();
            for (var i = 0; i < 16; i++)
            {
                var step = i;
                Add(Vector128.Create(singles[i], singles[(i + 1) % 16], singles[(i + 5) % 16], singles[(i * 3) % 16]).AsInt64());
                Add(Vector128.Create(doubles[i % 13], doubles[(i + 1) % 13]).AsInt64());
                Add(Vector128.Create([.. Enumerable.Range(0, 16).Select(lane => bytes[((lane * (step + 1)) + step) % 12])]).AsInt64());
                Add(Vector128.Create([.. Enumerable.Range(0, 8).Select(lane => shorts[((lane * (step + 1)) + step) % 11])]).AsInt64());
            }

            return [.. result];

            void Add(Vector128<long> value) => result.Add(WasmValue.FromV128(value.GetElement(0), value.GetElement(1)));
        }

        static bool AreSameLanes(int opcode, WasmValue expected, WasmValue actual)
        {
            if (expected == actual)
                return true;

            // The payload of the NaN of an operation can depend on the order of its operands in the registers
            var x = Vector128.Create(expected.V128Low, expected.V128High);
            var y = Vector128.Create(actual.V128Low, actual.V128High);
            return opcode switch
            {
                0x5E or 0x67 or 0x68 or 0x69 or 0x6A or (>= 0xE3 and <= 0xE9) or 0x105 or 0x106 or 0x10D or 0x10E => Vector128.EqualsAll(CanonicalSingle(x), CanonicalSingle(y)),
                0x5F or 0x74 or 0x75 or 0x7A or 0x94 or (>= 0xEF and <= 0xF5) or 0x107 or 0x108 or 0x10F or 0x110 => Vector128.EqualsAll(CanonicalDouble(x), CanonicalDouble(y)),
                _ => false,
            };
        }

        static Vector128<int> CanonicalSingle(Vector128<long> value) => Vector128.ConditionalSelect(Vector128.Equals(value.AsSingle(), value.AsSingle()).AsInt32(), value.AsInt32(), Vector128.Create(0x7FC0_0000));

        static Vector128<long> CanonicalDouble(Vector128<long> value) => Vector128.ConditionalSelect(Vector128.Equals(value.AsDouble(), value.AsDouble()).AsInt64(), value, Vector128.Create(0x7FF8_0000_0000_0000));
    }

    /// <summary>The compiled code keeps the vectors in locals: the other instructions read and write their bits.</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(int.MaxValue, 1)]
    public void Vectors_WithTheOtherInstructions(int threshold, int? osrThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, OsrThreshold = osrThreshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory $m 1 1)
              (memory $m64 i64 1 1)
              (global $g (mut v128) (v128.const i32x4 1 2 3 4))
              (data (memory $m) (i32.const 0) "\00\01\02\03\04\05\06\07\08\09\0a\0b\0c\0d\0e\0f\f0\f1\f2\f3")
              (func $swap (param v128 v128) (result v128 v128) (local.get 1) (local.get 0))
              ;; The vectors of a loop, a block, a select, a global and a call
              (func (export "sum") (param $n i32) (result i32)
                (local $v v128) (local $w v128)
                (local.set $w (i32x4.splat (i32.const 1)))
                (loop $next
                  (local.set $v (i32x4.add (local.get $v) (i32x4.replace_lane 2 (local.get $w) (local.get $n))))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (global.set $g (i32x4.add (global.get $g) (local.get $v)))
                (local.set $v
                  (block $b (result v128)
                    (drop (br_if $b (global.get $g) (i32x4.extract_lane 0 (local.get $v))))
                    (v128.const i64x2 0 0)))
                (call $swap (local.get $v) (local.get $w))
                (local.set $v) (local.set $w)
                (local.set $v (select (local.get $v) (local.get $w) (i32.const 1)))
                (i32.add
                  (i32.add (i32x4.extract_lane 0 (local.get $v)) (i32x4.extract_lane 1 (local.get $v)))
                  (i32.add (i32x4.extract_lane 2 (local.get $v)) (i32.mul (i32.const 1000000) (i32x4.extract_lane 3 (local.get $w))))))
              (func (export "select") (param i32) (result v128)
                (select (v128.const i32x4 1 2 3 4) (v128.not (v128.const i32x4 1 2 3 4)) (local.get 0)))
              (func (export "select-f64") (param f64 f64 i32) (result f64)
                (select (f64.add (local.get 0) (f64.const 1)) (local.get 1) (local.get 2)))
              (func (export "floats") (param f32 f64) (result f64)
                (f64.add
                  (f64.promote_f32 (f32x4.extract_lane 3 (f32x4.mul (f32x4.splat (local.get 0)) (f32x4.replace_lane 3 (f32x4.splat (f32.const 2)) (local.get 0)))))
                  (f64x2.extract_lane 1 (f64x2.add (f64x2.splat (local.get 1)) (f64x2.replace_lane 0 (f64x2.splat (f64.const 2)) (local.get 1))))))
              (func (export "shuffle") (param v128 v128) (result v128)
                (i8x16.shuffle 0 16 1 17 2 18 3 19 15 31 14 30 13 29 12 28 (local.get 0) (local.get 1)))
              (func (export "shuffle-first") (param v128 v128) (result v128)
                (i8x16.shuffle 15 14 13 12 11 10 9 8 7 6 5 4 3 2 1 0 (local.get 0) (local.get 1)))
              (func (export "shuffle-second") (param v128 v128) (result v128)
                (i8x16.shuffle 31 30 29 28 27 26 25 24 23 22 21 20 19 18 17 16 (local.get 0) (local.get 1)))
              (func (export "load") (param i32) (result v128) (v128.load offset=1 (local.get 0)))
              (func (export "load-lane") (param i32 v128) (result v128) (v128.load16_lane 7 (local.get 0) (local.get 1)))
              (func (export "load-extend") (param i32) (result v128) (v128.load8x8_s (local.get 0)))
              (func (export "store-lane") (param i32 v128) (result i32)
                (v128.store32_lane 1 (local.get 0) (local.get 1))
                (i32.load (local.get 0)))
              (func (export "store") (param i32 v128) (v128.store (local.get 0) (local.get 1)))
              (func (export "memory64") (param i64 v128) (result v128)
                (v128.store $m64 (local.get 0) (local.get 1))
                (v128.load32_splat $m64 offset=4 (local.get 0)))
              (func (export "times-one") (param v128) (result v128)
                (f32x4.mul (f32x4.div (local.get 0) (v128.const f32x4 1 1 1 1)) (v128.const i32x4 0x3f800000 0x3f800000 0x3f800000 0x3f800000)))
              (func (export "times-one-f64") (param v128) (result v128)
                (f64x2.mul (local.get 0) (f64x2.splat (f64.const 1))))
              (func (export "minus-zero") (param v128) (result v128)
                (f32x4.sub (local.get 0) (v128.const i64x2 0 0)))
              (func (export "minus-zero-f64") (param v128) (result v128)
                (f64x2.sub (local.get 0) (f64x2.splat (f64.const 0))))
              (func (export "signaling-lane") (result i32) (local $f f32)
                (local.set $f (f32x4.extract_lane 1 (i32x4.add (v128.const i32x4 0 0x7fa00000 0 0) (v128.const i32x4 0 1 0 0))))
                (i32.reinterpret_f32 (local.get $f)))
              (func (export "plus-zero") (param v128) (result v128)
                (f32x4.add (local.get 0) (f32x4.splat (f32.const -0)))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        WasmValue Call(string name, params WasmValue[] arguments) => instance.GetFunction(name)!.Call(arguments) is [var result] ? result : default;
        static WasmValue I32(int value) => WasmValue.FromI32(value);
        static WasmValue Vector(params int[] lanes)
        {
            var vector = Vector128.Create(lanes).AsInt64();
            return WasmValue.FromV128(vector.GetElement(0), vector.GetElement(1));
        }

        static WasmValue Bytes(params byte[] lanes)
        {
            var vector = Vector128.Create(lanes).AsInt64();
            return WasmValue.FromV128(vector.GetElement(0), vector.GetElement(1));
        }

        // v = (300, 300, 1 + ... + 300, 300), and g = (1, 2, 3, 4) + v; the call swaps v and w = (1, 1, 1, 1)
        Assert.Equal(301 + 302 + 45153 + 1_000_000, Call("sum", I32(300)).I32);
        Assert.Equal(Vector(1, 2, 3, 4), Call("select", I32(1)));
        Assert.Equal(Vector(~1, ~2, ~3, ~4), Call("select", I32(0)));
        Assert.Equal(3.5, Call("select-f64", WasmValue.FromF64(2.5), WasmValue.FromF64(7), I32(1)).F64);
        Assert.Equal(7d, Call("select-f64", WasmValue.FromF64(2.5), WasmValue.FromF64(7), I32(0)).F64);
        Assert.Equal((1.5 * 1.5) + 4.25 + 2, Call("floats", WasmValue.FromF32(1.5f), WasmValue.FromF64(4.25)).F64);

        var first = Bytes(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15);
        var second = Bytes(100, 101, 102, 103, 104, 105, 106, 107, 108, 109, 110, 111, 112, 113, 114, 115);
        Assert.Equal(Bytes(0, 100, 1, 101, 2, 102, 3, 103, 15, 115, 14, 114, 13, 113, 12, 112), Call("shuffle", first, second));
        Assert.Equal(Bytes(15, 14, 13, 12, 11, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1, 0), Call("shuffle-first", first, second));
        Assert.Equal(Bytes(115, 114, 113, 112, 111, 110, 109, 108, 107, 106, 105, 104, 103, 102, 101, 100), Call("shuffle-second", first, second));

        // The accesses, the last valid addresses, and the first ones out of the memory
        Assert.Equal(Bytes(1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 0xF0), Call("load", I32(0)));
        Assert.Equal(Vector(0, 0, 0, 0), Call("load", I32(65519)));
        Assert.Throws<WasmTrapException>(() => Call("load", I32(65520)));
        Assert.Throws<WasmTrapException>(() => Call("load", I32(-1)));
        Assert.Equal(Bytes(0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 0xF0, 0xF1), Call("load-lane", I32(16), first));
        Assert.Throws<WasmTrapException>(() => Call("load-lane", I32(65535), first));
        Assert.Equal(WasmValue.FromV128(0x000B_000A_0009_0008, unchecked((long)0x000F_000E_000D_000C)), Call("load-extend", I32(8)));
        Assert.Throws<WasmTrapException>(() => Call("load-extend", I32(65529)));
        Assert.Equal(0x0706_0504, Call("store-lane", I32(65532), first).I32);
        Assert.Throws<WasmTrapException>(() => Call("store-lane", I32(65533), first));
        Call("store", I32(1000), second);
        Assert.Equal(second, Call("load", I32(999)));
        Assert.Throws<WasmTrapException>(() => Call("store", I32(65521), second));
        Assert.Equal(Bytes(4, 5, 6, 7, 4, 5, 6, 7, 4, 5, 6, 7, 4, 5, 6, 7), Call("memory64", WasmValue.FromI64(65520), first));
        Assert.Throws<WasmTrapException>(() => Call("memory64", WasmValue.FromI64(-8), first));
        Assert.Throws<WasmTrapException>(() => Call("memory64", WasmValue.FromI64(1L << 32), first));

        // The JIT of .NET must not remove an operation that makes a signaling NaN quiet
        var signaling = Vector(0x7FA0_0001, unchecked((int)0xFFA0_0001), 0x7F80_0001, 0x7FBF_FFFF);
        foreach (var name in (string[])["times-one", "minus-zero", "plus-zero"])
        {
            var result = Call(name, signaling);
            var lanes = Vector128.Create(result.V128Low, result.V128High).AsInt32();
            Assert.Equal(Vector128.Create(0x0040_0000), lanes & Vector128.Create(0x0040_0000));
        }

        // It must not make a signaling NaN quiet when it computes the lane of a constant vector
        Assert.Equal(0x7FA0_0001, Call("signaling-lane").I32);

        foreach (var name in (string[])["times-one-f64", "minus-zero-f64"])
        {
            var result = Call(name, WasmValue.FromV128(0x7FF4_0000_0000_0001, unchecked((long)0xFFF0_0000_0000_0001)));
            var lanes = Vector128.Create(result.V128Low, result.V128High);
            Assert.Equal(Vector128.Create(0x0008_0000_0000_0000), lanes & Vector128.Create(0x0008_0000_0000_0000));
        }
    }

    /// <summary>The tail calls do not use the stack, and the ones of the compiled code give the results of the interpreter.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    public void TailCalls(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $s (struct (field (mut i32))))
              (type $step (func (param i32 i64) (result i64)))
              (tag $tag (param i32))
              (table $table 4 funcref)
              (elem (table $table) (i32.const 0) func $even $odd $wrong)
              (elem declare func $even $odd)
              (func $even (type $step)
                (if (i32.eqz (local.get 0)) (then (return (local.get 1))))
                (return_call $odd (i32.sub (local.get 0) (i32.const 1)) (i64.add (local.get 1) (i64.const 3))))
              (func $odd (type $step)
                (if (i32.eqz (local.get 0)) (then (return (i64.sub (i64.const 0) (local.get 1)))))
                (return_call_indirect $table (type $step) (i32.sub (local.get 0) (i32.const 1)) (i64.mul (local.get 1) (i64.const 5)) (i32.const 0)))
              (func $wrong (param i32) (result i32) (local.get 0))
              (func (export "mutual") (param i32) (result i64) (call $even (local.get 0) (i64.const 1)))
              (func (export "ref") (param $n i32) (param $null i32) (result i64)
                (return_call_ref $step (local.get $n) (i64.const 2) (if (result (ref null $step)) (local.get $null) (then (ref.null $step)) (else (ref.func $odd)))))
              (func (export "indirect") (param $index i32) (result i64)
                (return_call_indirect $table (type $step) (i32.const 3) (i64.const 1) (local.get $index)))
              ;; The locals that are not parameters are zero again in each call
              (func $self (param $n i32) (param $d f64) (param $s (ref null $s)) (param $v v128) (result f64)
                (local $count i32) (local $f f32) (local $r (ref null $s)) (local $w v128) (local $x f64)
                (local.set $count (i32.add (local.get $count) (i32.const 1)))
                (local.set $f (f32.add (local.get $f) (f32.const 0.5)))
                (local.set $w (i32x4.add (local.get $w) (local.get $v)))
                (local.set $x (f64.add (local.get $x) (f64.const 2)))
                (if (i32.eqz (local.get $n))
                  (then (return (f64.add (f64.add (local.get $d) (local.get $x)) (f64.convert_i32_s (struct.get $s 0 (local.get $s)))))))
                (if (i32.eqz (ref.is_null (local.get $r))) (then (unreachable)))
                (local.set $r (local.get $s))
                (return_call $self
                  (i32.sub (local.get $n) (i32.const 1))
                  (f64.add (local.get $d) (f64.add (f64.promote_f32 (local.get $f)) (f64.convert_i32_s (local.get $count))))
                  (struct.new $s (i32.add (struct.get $s 0 (local.get $s)) (i32x4.extract_lane 2 (local.get $w))))
                  (i8x16.shuffle 4 5 6 7 8 9 10 11 12 13 14 15 0 1 2 3 (local.get $v) (local.get $v))))
              (func (export "self") (param i32) (result f64)
                (call $self (local.get 0) (f64.const 0.25) (struct.new $s (i32.const 10)) (v128.const i32x4 1 2 3 4)))
              ;; The arguments are read before the parameters are written
              (func $swap (export "swap") (param $n i32) (param $a i32) (param $b i32) (result i32 i32)
                (if (i32.eqz (local.get $n)) (then (return (local.get $a) (local.get $b))))
                (return_call $swap (i32.sub (local.get $n) (i32.const 1)) (local.get $b) (local.get $a)))
              (func $throw (param i32) (result i32) (throw $tag (local.get 0)))
              ;; The handlers of the function do not catch the exceptions of its tail callee
              (func $tail-throw (param i32) (result i32)
                (block $caught (result i32)
                  (try_table (result i32) (catch $tag $caught)
                    (if (i32.eqz (local.get 0)) (then (throw $tag (i32.const 100))))
                    (return_call $throw (local.get 0)))))
              (func (export "exception") (param i32) (result i32)
                (block $caught (result i32)
                  (try_table (result i32) (catch $tag $caught)
                    (i32.add (call $tail-throw (local.get 0)) (i32.const 1000))))))
            """)));

        WasmValue[] CallAll(string name, params int[] arguments) => instance.GetFunction(name)!.Call([.. arguments.Select(WasmValue.FromI32)]);
        WasmValue Call(string name, params int[] arguments) => CallAll(name, arguments)[0];

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(20, Call("mutual", 2).I64);
            Assert.Equal(-23, Call("mutual", 3).I64);
            Assert.Equal(-2, Call("ref", 0, 0).I64);
            Assert.Equal(-23, Call("mutual", 3).I64);
            Assert.Throws<WasmTrapException>(() => Call("ref", 0, 1));
            Assert.Equal(-23, Call("indirect", 0).I64);
            Assert.Throws<WasmTrapException>(() => Call("indirect", 2));
            Assert.Throws<WasmTrapException>(() => Call("indirect", 3));
            Assert.Throws<WasmTrapException>(() => Call("indirect", 4));

            // 0.25 + 3 * 1.5 + 2 + 10 + the lanes 3, 4 and 1
            Assert.Equal(24.75, Call("self", 3).F64);
            Assert.Equal([2, 1], CallAll("swap", 3, 1, 2).Select(value => value.I32));
            Assert.Equal(1100, Call("exception", 0).I32);
            Assert.Equal(7, Call("exception", 7).I32);
        }

        Call("mutual", 1_000_000);
        Assert.Equal([1, 2], CallAll("swap", 1_000_000, 1, 2).Select(value => value.I32));
    }

    /// <summary>The compiled code reads the operands when an instruction uses them: they keep the value that they had when they were pushed.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    public void Operands_KeepTheirValueWhenLocalsChange(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory 1)
              (tag $tag)
              (func $increment (param i32) (result i32) (local.set 0 (i32.add (local.get 0) (i32.const 1))) (local.get 0))
              (func (export "set") (param $a i32) (param $b i32) (result i32)
                local.get $a
                local.get $b
                local.get $a
                local.set $b
                local.set $a
                i32.const 10
                i32.mul
                local.get $b
                i32.const 100
                i32.mul
                i32.add
                local.get $a
                i32.const 1000
                i32.mul
                i32.add)
              (func (export "tee") (param $a i32) (param $b i32) (result i32)
                (i32.sub (local.get $a) (i32.mul (local.tee $a (i32.add (local.get $a) (local.get $b))) (local.get $a))))
              (func (export "select") (param $a i32) (param $b i32) (result i32)
                (i32.add
                  (select (local.get $a) (local.tee $a (local.get $b)) (i32.lt_s (local.get $a) (i32.const 5)))
                  (local.get $a)))
              (func (export "branch") (param $a i32) (param $b i32) (result i32)
                local.get $a
                (if (local.get $b) (then (local.set $a (i32.const 50))))
                local.get $a
                i32.add)
              (func (export "call") (param $a i32) (param $b i32) (result i32)
                (i32.add (i32.mul (local.get $a) (i32.const 7)) (i32.sub (call $increment (local.get $a)) (local.get $a))))
              (func (export "catch") (param $a i32) (param $b i32) (result i32)
                local.get $a
                (block $caught
                  (try_table (catch $tag $caught)
                    (local.set $a (i32.const 50))
                    (throw $tag)))
                local.get $a
                i32.add)
              (func (export "store") (param $a i32) (param $b i32) (result i32)
                (i32.store (local.get $a) (local.tee $a (i32.const 3)))
                (i32.store offset=65532 (i32.const 0) (local.get $b))
                (i32.add (i32.load (i32.const 3)) (i32.load (i32.const 65532))))
              (func (export "bits") (param $a i32) (param $b i32) (result i32)
                (local $f f32) (local $d f64)
                (local.set $f (f32.reinterpret_i32 (i32.const 0x7f800001)))
                (local.set $d (f64.reinterpret_i64 (i64.const 0x7ff0000000000001)))
                (i32.and
                  (i32.eq (i32.reinterpret_f32 (local.get $f)) (i32.const 0x7f800001))
                  (i64.eq (i64.reinterpret_f64 (local.get $d)) (i64.const 0x7ff0000000000001))))
              (func (export "out-of-bounds") (param $a i32) (param $b i32) (result i32)
                (i32.load offset=65533 (i32.const 0))))
            """)));

        int Call(string name, int a, int b) => instance.GetFunction(name)!.Call(WasmValue.FromI32(a), WasmValue.FromI32(b))[0].I32;

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(2330, Call("set", 3, 2));
            Assert.Equal(-22, Call("tee", 3, 2));
            Assert.Equal(5, Call("select", 3, 2));
            Assert.Equal(6, Call("branch", 3, 0));
            Assert.Equal(53, Call("branch", 3, 1));
            Assert.Equal(22, Call("call", 3, 0));
            Assert.Equal(53, Call("catch", 3, 0));
            Assert.Equal(12, Call("store", 3, 9));
            Assert.Equal(1, Call("bits", 0, 0));
            Assert.Throws<WasmTrapException>(() => Call("out-of-bounds", 0, 0));
        }
    }

    /// <summary>The compiled loops leave their method when the host interrupts them, and continue with the same locals and operands.</summary>
    [Theory]
    [InlineData(-1, null)]
    [InlineData(0, null)]
    [InlineData(int.MaxValue, 1)]
    public void Interruption_ContinuesTheLoops(int threshold, int? osrThreshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, OsrThreshold = osrThreshold, InterruptsAllLoops = true });
        var checks = 0;
        var limit = int.MaxValue;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (++checks > limit)
                    throw new OperationCanceledException("The limit is reached");
            },
        });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $s (struct (field (mut i32))))
              (memory 1 2)
              (func $all (export "all") (param $n i32) (param $unused i64) (result f64 i32 i64 v128)
                (local $l i64) (local $f f32) (local $d f64) (local $v v128) (local $r (ref null $s)) (local $dead i64)
                (local.set $r (struct.new $s (i32.const 100)))
                (local.set $f (f32.const -0.5))
                (local.set $l (i64.const -5))
                (loop $next
                  (local.set $dead (i64.const 7))
                  (local.set $l (i64.add (local.get $l) (i64.mul (local.get $dead) (i64.const 0x100000000))))
                  (local.set $f (f32.add (local.get $f) (f32.const 0.25)))
                  (local.set $d (f64.sub (local.get $d) (f64.const 1.5)))
                  (local.set $v (i64x2.add (local.get $v) (v128.const i64x2 1 -2)))
                  (struct.set $s 0 (local.get $r) (i32.add (struct.get $s 0 (local.get $r)) (local.get $n)))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (f64.add (local.get $d) (f64.promote_f32 (local.get $f)))
                (struct.get $s 0 (local.get $r))
                (local.get $l)
                (local.get $v))
              ;; The operands below a loop and its parameters
              (func (export "operands") (param $n i32) (result i32)
                (local $sum i32)
                (i32.const 1000)
                (i32.const 1)
                (loop $next (param i32) (result i32)
                  (i32.mul (i32.const 2))
                  (local.set $sum (i32.add (local.get $sum) (i32.const 1)))
                  (br_if $next (i32.lt_u (local.get $sum) (local.get $n))))
                (i32.add)
                (i32.add (local.get $sum)))
              ;; A call of a function with loops in a loop, and a memory that grows
              (func (export "nested") (param $n i32) (result f64)
                (local $sum f64)
                (loop $next
                  (call $all (local.get $n) (i64.const 0))
                  (drop) (drop) (drop)
                  (local.set $sum (f64.add (local.get $sum)))
                  (drop (memory.grow (i32.eqz (memory.size (;0;)))))
                  (i32.store offset=65532 (i32.const 0) (i32.add (i32.load offset=65532 (i32.const 0)) (local.get $n)))
                  (br_if $next (local.tee $n (i32.sub (local.get $n) (i32.const 1)))))
                (f64.add (local.get $sum) (f64.convert_i32_s (i32.load offset=65532 (i32.const 0)))))
              ;; A tail call of the function itself is a loop
              (func $count (export "count") (param $n i32) (param $sum i64) (result i64)
                (if (i32.eqz (local.get $n)) (then (return (local.get $sum))))
                (return_call $count (i32.sub (local.get $n) (i32.const 1)) (i64.add (local.get $sum) (i64.extend_i32_u (local.get $n)))))
              (func (export "infinite") (loop $next (br $next))))
            """)));

        for (var i = 0; i < 3; i++)
        {
            var results = instance.GetFunction("all")!.Call(WasmValue.FromI32(4), WasmValue.FromI64(0));
            Assert.Equal(-6 + 0.5, results[0].F64);
            Assert.Equal(110, results[1].I32);
            Assert.Equal((4L * 7 * 0x1_0000_0000) - 5, results[2].I64);
            Assert.Equal((4L, -8L), (results[3].V128Low, results[3].V128High));
            Assert.Equal(1000 + 32 + 5, instance.GetFunction("operands")!.Call(WasmValue.FromI32(5))[0].I32);
            Assert.Equal(15, instance.GetFunction("count")!.Call(WasmValue.FromI32(5), WasmValue.FromI64(0))[0].I64);
        }

        // -1.25 * n - 0.5 for each call, then 3 + 2 + 1
        Assert.Equal((-1.25 * 6) - 1.5 + 6, instance.GetFunction("nested")!.Call(WasmValue.FromI32(3))[0].F64);
        Assert.True(checks > 0);

        checks = 0;
        limit = 1000;
        Assert.Throws<OperationCanceledException>(() => instance.GetFunction("infinite")!.Call());
        Assert.Equal(1001, checks);
    }

    /// <summary>The accesses at the end of a memory: the last one that is in the bounds, and the first one that is not.</summary>
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(-1, 1)]
    [InlineData(0, 0)]
    [InlineData(0, 1)]
    public void MemoryAccesses_AtTheEndOfTheMemory(int threshold, int pages)
    {
        (string Name, string Type, int Size)[] accesses =
        [
            ("i32.load8_u", "i32", 1), ("i64.load8_s", "i64", 1), ("i32.load16_u", "i32", 2), ("i64.load16_s", "i64", 2), ("i32.load", "i32", 4), ("f32.load", "f32", 4),
            ("i64.load32_u", "i64", 4), ("i64.load", "i64", 8), ("f64.load", "f64", 8), ("v128.load", "v128", 16),
            ("i32.store8", "i32", 1), ("i32.store16", "i32", 2), ("i32.store", "i32", 4), ("i64.store", "i64", 8), ("f64.store", "f64", 8), ("v128.store", "v128", 16),
        ];
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var functions = new StringBuilder();
        foreach (var (name, type, _) in accesses)
        {
            foreach (var offset in new[] { 0u, 3u, uint.MaxValue })
            {
                var access = string.Create(CultureInfo.InvariantCulture, $"{name} offset={offset}");
                var value = type == "v128" ? "(v128.const i64x2 1 2)" : $"({type}.const 1)";
                var body = name.Contains("store", StringComparison.Ordinal) ? $"({access} (local.get 0) {value})" : $"(drop ({access} (local.get 0)))";
                functions.Append(CultureInfo.InvariantCulture, $"(func (export \"{name}+{offset}\") (param i32) {body})\n");
            }
        }

        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm(string.Create(CultureInfo.InvariantCulture, $"(module (memory {pages}) {functions})"))));
        foreach (var (name, _, size) in accesses)
        {
            foreach (var offset in new[] { 0, 3 })
            {
                var function = instance.GetFunction(string.Create(CultureInfo.InvariantCulture, $"{name}+{offset}"))!;
                var last = (pages * 65536) - size - offset;
                if (last >= 0)
                {
                    function.Call(WasmValue.FromI32(0));
                    function.Call(WasmValue.FromI32(last));
                }

                foreach (var address in new[] { Math.Max(last + 1, 0), pages * 65536, int.MaxValue, int.MinValue, -size, -1 })
                {
                    Assert.Throws<WasmTrapException>(() => function.Call(WasmValue.FromI32(address)));
                }
            }

            foreach (var address in new[] { 0, 1, -1 })
            {
                Assert.Throws<WasmTrapException>(() => instance.GetFunction(string.Create(CultureInfo.InvariantCulture, $"{name}+{uint.MaxValue}"))!.Call(WasmValue.FromI32(address)));
            }
        }
    }

    /// <summary>The compiled code copies and fills the small ranges without the machine: the sizes that are constants and the other ones, and the ranges that overlap.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void MemoryCopyAndFill_OfAllSizes(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var constants = new StringBuilder();
        for (var size = 0; size <= 70; size++)
        {
            constants.Append(CultureInfo.InvariantCulture, $"""
                (func (export "copy{size}") (param i32 i32) (memory.copy (local.get 0) (local.get 1) (i32.const {size})))
                (func (export "fill{size}") (param i32 i32) (memory.fill (local.get 0) (local.get 1) (i32.const {size})))
                """);
        }

        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm($"""
            (module
              (memory (export "memory") 1)
              (func (export "copy") (param i32 i32 i32) (memory.copy (local.get 0) (local.get 1) (local.get 2)))
              (func (export "fill") (param i32 i32 i32) (memory.fill (local.get 0) (local.get 1) (local.get 2)))
              {constants})
            """)));
        var memory = instance.GetMemory("memory")!;
        var expected = new byte[65536];
        for (var size = 0; size <= 140; size++)
        {
            foreach (var (destination, source) in new[] { (300, 100), (100, 101), (101, 100), (100, 107), (107, 100), (100, 116), (116, 100), (100, 133), (133, 100), (100, 100), (65536 - size, 100), (100, 65536 - size) })
            {
                Check("copy", destination, source, size);
            }

            Check("fill", 200, 0x1AB, size);
            Check("fill", 65536 - size, 0, size);
            foreach (var name in new[] { "copy", "fill" })
            {
                Assert.Throws<WasmTrapException>(() => Call(name, 65537 - size, 1, size));
                Assert.Throws<WasmTrapException>(() => Call(name, -1, 1, size));
            }

            Assert.Throws<WasmTrapException>(() => Call("copy", 1, 65537 - size, size));
            Assert.Throws<WasmTrapException>(() => Call("copy", 1, -1, size));
            Assert.Equal(expected, memory.GetSpan().ToArray());
        }

        Assert.Throws<WasmTrapException>(() => Call("copy", 0, 0, -1));
        Assert.Throws<WasmTrapException>(() => Call("fill", 0, 0, -1));

        void Check(string name, int destination, int value, int size)
        {
            foreach (var isConstant in new[] { false, true })
            {
                if (isConstant && size > 70)
                    continue;

                for (var i = 0; i < 512; i++)
                {
                    expected[i] = (byte)(i * 7);
                    expected[^(i + 1)] = (byte)(i * 11);
                }

                expected.CopyTo(memory.GetSpan());
                if (name == "copy")
                {
                    expected.AsSpan(value, size).CopyTo(expected.AsSpan(destination));
                    Call(name, destination, value, size, isConstant);
                }
                else
                {
                    expected.AsSpan(destination, size).Fill((byte)value);
                    Call(name, destination, value, size, isConstant);
                }

                Assert.True(expected.AsSpan().SequenceEqual(memory.GetSpan()), $"{name}({destination}, {value}, {size}), constant: {isConstant}");
            }
        }

        void Call(string name, int destination, int value, int size, bool isConstant = false)
        {
            if (isConstant)
            {
                instance.GetFunction(name + size.ToString(CultureInfo.InvariantCulture))!.Call(WasmValue.FromI32(destination), WasmValue.FromI32(value));
            }
            else
            {
                instance.GetFunction(name)!.Call(WasmValue.FromI32(destination), WasmValue.FromI32(value), WasmValue.FromI32(size));
            }
        }
    }

    /// <summary>The compiled functions pass the references, the vectors and several results to each other without the stack of the machine.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(5)]
    public void Calls_WithParametersAndResultsOfAllTypes(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var library = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (global $calls (mut i32) (i32.const 0))
              (func $f (export "f") (param $n i32) (param $a anyref) (param $b f32) (param $v v128) (param $d f64) (param $l i64) (result v128 anyref f32 i64 f64)
                (global.set $calls (i32.add (global.get $calls) (i32.const 1)))
                (if (local.get $n) (then
                  (return (call $f (i32.sub (local.get $n) (i32.const 1)) (local.get $a) (local.get $b) (i32x4.add (local.get $v) (v128.const i32x4 1 2 3 4)) (local.get $d) (i64.add (local.get $l) (i64.const 1))))))
                (local.get $v) (local.get $a) (local.get $b) (local.get $l) (local.get $d))
              (func (export "calls") (result i32) (global.get $calls)))
            """)));
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $s (struct (field i32)))
              (type $f (func (param i32 anyref f32 v128 f64 i64) (result v128 anyref f32 i64 f64)))
              (type $many (func (param i64 i64 i64 i64 i64 i64 i64 i64 i64 i64 i64 v128 anyref) (result i64)))
              (tag $tag (param anyref))
              (import "lib" "f" (func $f (type $f)))
              (table funcref (elem $f $many $many12))
              (func $sum (param $v v128) (param $a anyref) (param $b f32) (param $l i64) (param $d f64) (result f64)
                (f64.add
                  (f64.add (f64.convert_i32_s (i32x4.extract_lane 3 (local.get $v))) (f64.promote_f32 (local.get $b)))
                  (f64.add
                    (f64.add (f64.convert_i64_s (local.get $l)) (local.get $d))
                    (f64.convert_i32_s (struct.get $s 0 (ref.cast (ref $s) (local.get $a)))))))
              (func (export "import") (param $n i32) (result f64)
                (call $sum (call $f (local.get $n) (struct.new $s (i32.const 1000)) (f32.const 0.5) (v128.const i32x4 10 20 30 40) (f64.const 0.25) (i64.const 100))))
              (func (export "indirect") (param $n i32) (result f64)
                (call $sum (call_indirect (type $f) (local.get $n) (struct.new $s (i32.const 2000)) (f32.const 0.5) (v128.const i32x4 10 20 30 40) (f64.const 0.25) (i64.const 100) (i32.const 0))))
              ;; Too many parameters, then the largest number of them
              (func $many (type $many)
                (if (i64.eqz (local.get 0)) (then (return (i64.add (local.get 10) (i64x2.extract_lane 1 (local.get 11))))))
                (call $many (i64.sub (local.get 0) (i64.const 1)) (local.get 1) (local.get 2) (local.get 3) (local.get 4) (local.get 5) (local.get 6) (local.get 7) (local.get 8) (local.get 9) (i64.add (local.get 10) (local.get 9)) (local.get 11) (local.get 12)))
              (func $many12 (param i64 i64 i64 i64 i64 i64 i64 i64 i64 v128 anyref) (result anyref i64)
                (if (i64.eqz (local.get 0)) (then (return (local.get 10) (i64.add (local.get 8) (i64x2.extract_lane 1 (local.get 9))))))
                (call $many12 (i64.sub (local.get 0) (i64.const 1)) (local.get 1) (local.get 2) (local.get 3) (local.get 4) (local.get 5) (local.get 6) (local.get 7) (i64.add (local.get 8) (local.get 7)) (local.get 9) (local.get 10)))
              (func (export "many") (result i64)
                (call $many (i64.const 2) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 7) (i64.const 1) (v128.const i64x2 5 1000) (ref.null any)))
              (func (export "many12") (result i64) (local $result i64)
                (call $many12 (i64.const 2) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 0) (i64.const 7) (i64.const 1) (v128.const i64x2 5 1000) (struct.new $s (i32.const 50000)))
                (local.set $result)
                (i64.add (i64.extend_i32_s (struct.get $s 0 (ref.cast (ref $s)))) (local.get $result)))
              ;; The results of a function that has handlers
              (func $catch (param $n i32) (param $a anyref) (result anyref v128)
                (block $caught (result anyref)
                  (try_table (catch $tag $caught)
                    (if (i32.eqz (local.get $n)) (then (return (local.get $a) (v128.const i64x2 1 2))))
                    (if (i32.eq (local.get $n) (i32.const 1)) (then (throw $tag (local.get $a))))
                    (return (call $catch (i32.sub (local.get $n) (i32.const 1)) (local.get $a))))
                  (unreachable))
                (v128.const i64x2 3 4))
              (func (export "catch") (param $n i32) (result i64) (local $v v128)
                (call $catch (local.get $n) (struct.new $s (i32.const 70)))
                (local.set $v)
                (i64.add (i64.extend_i32_s (struct.get $s 0 (ref.cast (ref $s)))) (i64x2.extract_lane 1 (local.get $v)))))
            """)), new WasmImports().Define("lib", library));

        WasmValue Call(string name, params int[] arguments) => instance.GetFunction(name)!.Call([.. arguments.Select(WasmValue.FromI32)])[0];

        for (var i = 0; i < 10; i++)
        {
            Assert.Equal(1140.75, Call("import", 0).F64);
            Assert.Equal(1140.75 + (3 * 5), Call("import", 3).F64);
            Assert.Equal(2140.75 + (3 * 5), Call("indirect", 3).F64);
            Assert.Equal(1015, Call("many").I64);
            Assert.Equal(51015, Call("many12").I64);
            Assert.Equal(72, Call("catch", 0).I64);
            Assert.Equal(74, Call("catch", 1).I64);
            Assert.Equal(74, Call("catch", 5).I64);
        }

        Assert.Equal(90, library.GetFunction("calls")!.Call()[0].I32);
    }

    /// <summary>The compiled code reads and writes the GC objects without the machine: the results and the traps are the ones of the interpreter.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void GcObjects_WithTheirStorageTypes(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $empty (struct))
              (type $base (sub (struct (field $i32 (mut i32)))))
              (type $derived (sub $base (struct (field $i32 (mut i32)) (field $i8 (mut i8)) (field $i16 (mut i16)) (field $i64 (mut i64)) (field $f32 (mut f32)) (field $f64 (mut f64)) (field $ref (mut (ref null $base))))))
              (type $other (sub $base (struct (field $i32 (mut i32)) (field f32))))
              (type $vector (struct (field $v (mut v128))))
              (type $bytes (sub (array (mut i8))))
              (type $bytes2 (sub $bytes (array (mut i8))))
              (type $shorts (array (mut i16)))
              (type $ints (array (mut i32)))
              (type $longs (array (mut i64)))
              (type $singles (array (mut f32)))
              (type $doubles (array (mut f64)))
              (type $refs (array (mut anyref)))
              (type $vectors (array (mut v128)))
              (type $function (func (result i32)))
              (table $table 3 anyref)
              (func $f (type $function) (i32.const 7))
              (elem declare func $f)
              (func $create (param $n i32) (result (ref $derived))
                (struct.new $derived (local.get $n) (i32.const 0x1FF) (i32.const 0x18000) (i64.const -5) (f32.const 1.5) (f64.const -2.5) (struct.new $base (i32.const 3))))
              (func (export "fields") (param $n i32) (result i64) (local $s (ref null $derived)) (local $sum i64)
                (local.set $s (call $create (local.get $n)))
                (struct.set $derived $i32 (local.get $s) (i32.add (struct.get $derived $i32 (local.get $s)) (i32.const 1)))
                (local.set $sum (i64.extend_i32_s (struct.get $base $i32 (local.get $s))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 1000)) (i64.extend_i32_s (struct.get_s $derived $i8 (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 1000)) (i64.extend_i32_s (struct.get_u $derived $i8 (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 100000)) (i64.extend_i32_s (struct.get_s $derived $i16 (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 100000)) (i64.extend_i32_s (struct.get_u $derived $i16 (local.get $s)))))
                (struct.set $derived $f64 (local.get $s) (f64.add (struct.get $derived $f64 (local.get $s)) (f64.promote_f32 (struct.get $derived $f32 (local.get $s)))))
                (struct.set $derived $f32 (local.get $s) (f32.mul (struct.get $derived $f32 (local.get $s)) (f32.const 2)))
                (local.set $sum (i64.add (local.get $sum) (i64.trunc_f64_s (f64.add (struct.get $derived $f64 (local.get $s)) (f64.promote_f32 (struct.get $derived $f32 (local.get $s)))))))
                (local.set $sum (i64.add (local.get $sum) (struct.get $derived $i64 (local.get $s))))
                (i64.add (local.get $sum) (i64.extend_i32_s (struct.get $base $i32 (struct.get $derived $ref (local.get $s))))))
              (func (export "default") (result i32)
                (i32.add (struct.get $derived $i32 (struct.new_default $derived)) (ref.is_null (struct.get $derived $ref (struct.new_default $derived)))))
              (func (export "null-field") (result i32) (struct.get $base $i32 (ref.null $base)))
              (func (export "null-set") (struct.set $base $i32 (ref.null $base) (i32.const 1)))
              ;; The function has no vector instruction: only the types of the fields and of the elements are vectors
              (global $source (ref $vector) (struct.new $vector (v128.const i64x2 11 22)))
              (global $target (ref $vector) (struct.new $vector (v128.const i64x2 0 0)))
              (global $vectors (ref $vectors) (array.new_default $vectors (i32.const 4)))
              (func $copy (struct.set $vector $v (global.get $target) (struct.get $vector $v (global.get $source))))
              (func $copy-element
                (array.set $vectors (global.get $vectors) (i32.const 1) (struct.get $vector $v (global.get $source)))
                (array.set $vectors (global.get $vectors) (i32.const 2) (array.get $vectors (global.get $vectors) (i32.const 1))))
              (func (export "vector") (result i64)
                (call $copy)
                (call $copy-element)
                (i64.add
                  (i64.mul (i64x2.extract_lane 1 (struct.get $vector $v (global.get $target))) (i64.const 100))
                  (i64x2.extract_lane 1 (array.get $vectors (global.get $vectors) (i32.const 2)))))
              (func (export "bytes") (param $n i32) (param $value i32) (result i32) (local $a (ref null $bytes))
                (local.set $a (array.new $bytes (local.get $value) (i32.const 4)))
                (array.set $bytes (local.get $a) (i32.const 2) (i32.const 0x1FE))
                (i32.add (i32.mul (array.get_s $bytes (local.get $a) (local.get $n)) (i32.const 1000)) (array.get_u $bytes (local.get $a) (local.get $n))))
              (func (export "shorts") (param $n i32) (param $value i32) (result i32) (local $a (ref null $shorts))
                (local.set $a (array.new_fixed $shorts 3 (i32.const 1) (local.get $value) (i32.const 0x1FFFE)))
                (i32.add (i32.mul (array.get_s $shorts (local.get $a) (local.get $n)) (i32.const 1000)) (array.get_u $shorts (local.get $a) (local.get $n))))
              (func (export "numbers") (param $n i32) (result f64)
                (local $i (ref null $ints)) (local $l (ref null $longs)) (local $f (ref null $singles)) (local $d (ref null $doubles))
                (local.set $i (array.new_fixed $ints 2 (i32.const -3) (i32.const 4)))
                (local.set $l (array.new_default $longs (i32.const 2)))
                (array.set $longs (local.get $l) (local.get $n) (i64.const -9000000000))
                (local.set $f (array.new $singles (f32.const 0.5) (i32.const 2)))
                (local.set $d (array.new_fixed $doubles 2 (f64.const 0.25) (f64.const 100)))
                (f64.add
                  (f64.add (f64.convert_i32_s (array.get $ints (local.get $i) (local.get $n))) (f64.convert_i64_s (array.get $longs (local.get $l) (local.get $n))))
                  (f64.add (f64.promote_f32 (array.get $singles (local.get $f) (local.get $n))) (array.get $doubles (local.get $d) (local.get $n)))))
              (func (export "references") (param $n i32) (result i32) (local $a (ref null $refs))
                (local.set $a (array.new $refs (ref.i31 (i32.const 9)) (i32.const 3)))
                (array.set $refs (local.get $a) (i32.const 1) (call $create (i32.const 42)))
                (array.copy $refs $refs (local.get $a) (i32.const 0) (local.get $a) (i32.const 1) (i32.const 2))
                (i32.add
                  (struct.get $base $i32 (ref.cast (ref $base) (array.get $refs (local.get $a) (local.get $n))))
                  (i31.get_u (ref.cast (ref i31) (array.get $refs (local.get $a) (i32.sub (array.len (local.get $a)) (i32.const 1)))))))
              (func (export "copy") (param $to i32) (param $from i32) (param $count i32) (result i32) (local $a (ref null $bytes))
                (local.set $a (array.new_fixed $bytes 5 (i32.const 1) (i32.const 2) (i32.const 3) (i32.const 4) (i32.const 5)))
                (array.copy $bytes $bytes (local.get $a) (local.get $to) (local.get $a) (local.get $from) (local.get $count))
                (i32.add
                  (i32.mul (i32.const 1000) (array.get_u $bytes (local.get $a) (i32.const 1)))
                  (i32.add (i32.mul (i32.const 100) (array.get_u $bytes (local.get $a) (i32.const 2))) (array.get_u $bytes (local.get $a) (i32.const 3)))))
              (func (export "null-array") (result i32) (array.get $ints (ref.null $ints) (i32.const 0)))
              (func (export "null-length") (result i32) (array.len (ref.null $ints)))
              (func (export "too-large") (result i32) (array.len (array.new_default $ints (i32.const -1))))
              ;; The bits of the tests of a value: each type, then the same types with null
              (func $value (param $n i32) (result anyref)
                (if (i32.eq (local.get $n) (i32.const 1)) (then (return (struct.new_default $base))))
                (if (i32.eq (local.get $n) (i32.const 2)) (then (return (call $create (i32.const 1)))))
                (if (i32.eq (local.get $n) (i32.const 3)) (then (return (struct.new_default $other))))
                (if (i32.eq (local.get $n) (i32.const 4)) (then (return (array.new_default $bytes (i32.const 1)))))
                (if (i32.eq (local.get $n) (i32.const 5)) (then (return (array.new_default $bytes2 (i32.const 1)))))
                (if (i32.eq (local.get $n) (i32.const 6)) (then (return (ref.i31 (i32.const 1)))))
                (ref.null any))
              (func (export "test") (param $n i32) (result i32) (local $v anyref) (local $bits i32)
                (local.set $v (call $value (local.get $n)))
                (local.set $bits (ref.test (ref $base) (local.get $v)))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref $derived) (local.get $v)) (i32.const 1))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref null $base) (local.get $v)) (i32.const 2))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref $bytes) (local.get $v)) (i32.const 3))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref null $bytes2) (local.get $v)) (i32.const 4))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref i31) (local.get $v)) (i32.const 5))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref struct) (local.get $v)) (i32.const 6))))
                (local.set $bits (i32.or (local.get $bits) (i32.shl (ref.test (ref null array) (local.get $v)) (i32.const 7))))
                (i32.or (local.get $bits) (i32.shl (ref.eq (ref.cast (ref null eq) (local.get $v)) (ref.i31 (i32.const 1))) (i32.const 8))))
              (func (export "cast") (param $n i32) (result i32)
                (struct.get $base $i32 (ref.cast (ref null $base) (call $value (local.get $n)))))
              (func (export "branch") (param $n i32) (result i32)
                (block $derived (result (ref $derived))
                  (block $null (result anyref)
                    (br_on_cast_fail $null anyref (ref $base)
                      (br_on_cast $derived anyref (ref $derived) (call $value (local.get $n))))
                    (return (i32.add (struct.get $base $i32) (i32.const 100))))
                  (return (i32.add (ref.is_null) (i32.const 200))))
                (struct.get $derived $i32))
              (func (export "function") (result i32)
                (i32.add (ref.test (ref $function) (ref.func $f)) (ref.test (ref null nofunc) (ref.func $f))))
              (func (export "i31") (param $n i32) (result i64)
                (i64.add
                  (i64.mul (i64.extend_i32_s (i31.get_s (ref.i31 (local.get $n)))) (i64.const 1000000000))
                  (i64.extend_i32_s (i31.get_u (ref.i31 (local.get $n))))))
              (func (export "null-i31") (result i32) (i31.get_s (ref.null i31)))
              (func (export "table") (param $n i32) (result i32)
                (table.set $table (i32.const 1) (ref.i31 (i32.const 5)))
                (table.set $table (local.get $n) (ref.i31 (i32.const 6)))
                (i31.get_s (ref.cast (ref i31) (table.get $table (i32.const 1)))))
              (func (export "table-get") (param $n i32) (result i32) (ref.is_null (table.get $table (local.get $n)))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        WasmValue Call(string name, params int[] arguments) => instance.GetFunction(name)!.Call(Array.ConvertAll(arguments, WasmValue.FromI32)) is [var result] ? result : default;

        // i32 = 11, i8 = 0xFF, i16 = 0x8000, then f64 = -2.5 + 1.5 and f32 = 3, i64 = -5, and the i32 of the reference
        Assert.Equal((((((((11L * 1000) - 1) * 1000) + 255) * 100000) - 32768) * 100000) + 32768 + 2 - 5 + 3, Call("fields", 10).I64);
        Assert.Equal(1, Call("default").I32);
        Assert.Throws<WasmTrapException>(() => Call("null-field"));
        Assert.Throws<WasmTrapException>(() => Call("null-set"));
        Assert.Equal(2222, Call("vector").I64);

        Assert.Equal((-128 * 1000) + 128, Call("bytes", 0, 0x180).I32);
        Assert.Equal((-2 * 1000) + 254, Call("bytes", 2, 0).I32);
        Assert.Throws<WasmTrapException>(() => Call("bytes", 4, 0));
        Assert.Throws<WasmTrapException>(() => Call("bytes", -1, 0));
        Assert.Equal((-32768 * 1000) + 32768, Call("shorts", 1, 0x18000).I32);
        Assert.Equal((-2 * 1000) + 65534, Call("shorts", 2, 0).I32);
        Assert.Throws<WasmTrapException>(() => Call("shorts", 3, 0));
        Assert.Equal(-3 - 9000000000d + 0.5 + 0.25, Call("numbers", 0).F64);
        Assert.Equal(4 - 9000000000d + 0.5 + 100, Call("numbers", 1).F64);
        Assert.Throws<WasmTrapException>(() => Call("numbers", 2));
        Assert.Equal(42 + 9, Call("references", 0).I32);
        Assert.Throws<WasmTrapException>(() => Call("references", 1));
        Assert.Throws<WasmTrapException>(() => Call("references", 3));
        Assert.Equal(1000 + 200 + 3, Call("copy", 1, 0, 4).I32);
        Assert.Equal(3000 + 400 + 5, Call("copy", 0, 1, 4).I32);
        Assert.Equal(2000 + 300 + 4, Call("copy", 5, 5, 0).I32);
        Assert.Throws<WasmTrapException>(() => Call("copy", 2, 0, 4));
        Assert.Throws<WasmTrapException>(() => Call("copy", 0, 2, 4));
        Assert.Throws<WasmTrapException>(() => Call("copy", -1, 0, 2));
        Assert.Throws<WasmTrapException>(() => Call("null-array"));
        Assert.Throws<WasmTrapException>(() => Call("null-length"));
        Assert.Throws<WasmTrapException>(() => Call("too-large"));

        // The bits: base, derived, null base, bytes, null bytes2, i31, struct, null array, i31 of the same value
        int[] expectedTests = [0b0_1001_0100, 0b0_0100_0101, 0b0_0100_0111, 0b0_0100_0101, 0b0_1000_1000, 0b0_1001_1000, 0b1_0010_0000];
        Assert.Equal(expectedTests, Enumerable.Range(0, 7).Select(n => Call("test", n).I32));
        Assert.Equal(1, Call("cast", 2).I32);
        Assert.Equal(0, Call("cast", 3).I32);
        Assert.Throws<WasmTrapException>(() => Call("cast", 0));
        Assert.Throws<WasmTrapException>(() => Call("cast", 4));
        int[] expectedBranches = [201, 100, 1, 100, 200, 200, 200];
        Assert.Equal(expectedBranches, Enumerable.Range(0, 7).Select(n => Call("branch", n).I32));
        Assert.Equal(1, Call("function").I32);
        Assert.Equal((-1 * 1000000000L) + 0x7FFF_FFFF, Call("i31", -1).I64);
        Assert.Equal((-0x4000_0000 * 1000000000L) + 0x4000_0000, Call("i31", 0x4000_0000).I64);
        Assert.Throws<WasmTrapException>(() => Call("null-i31"));
        Assert.Equal(5, Call("table", 0).I32);
        Assert.Equal(6, Call("table", 1).I32);
        Assert.Throws<WasmTrapException>(() => Call("table", 3));
        Assert.Throws<WasmTrapException>(() => Call("table", -1));
        Assert.Equal(1, Call("table-get", 2).I32);
        Assert.Throws<WasmTrapException>(() => Call("table-get", 3));
    }

    /// <summary>The atomic accesses of each size, on a memory that is shared or not.</summary>
    [Theory]
    [InlineData(-1, "")]
    [InlineData(0, "")]
    [InlineData(-1, " shared")]
    [InlineData(0, " shared")]
    public void AtomicAccesses(int threshold, string shared)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var operations = new StringBuilder();
        string[] names = ["add", "sub", "and", "or", "xor", "xchg"];
        (string Type, string Suffix, string Access, int Bits)[] sizes = [("i32", "", "", 32), ("i64", "", "", 64), ("i32", "_u", "8", 8), ("i32", "_u", "16", 16), ("i64", "_u", "8", 8), ("i64", "_u", "16", 16), ("i64", "_u", "32", 32)];
        foreach (var (type, suffix, access, _) in sizes)
        {
            foreach (var name in names)
            {
                operations.Append(CultureInfo.InvariantCulture, $"""(func (export "{type}.{access}.{name}") (param i32 {type}) (result {type}) ({type}.atomic.rmw{access}.{name}{suffix} offset=8 (local.get 0) (local.get 1)))""");
            }

            operations.Append(CultureInfo.InvariantCulture, $"""(func (export "{type}.{access}.cmpxchg") (param i32 {type} {type}) (result {type}) ({type}.atomic.rmw{access}.cmpxchg{suffix} offset=8 (local.get 0) (local.get 1) (local.get 2)))""");
            operations.Append(CultureInfo.InvariantCulture, $"""(func (export "{type}.{access}.load") (param i32) (result {type}) ({type}.atomic.load{access}{suffix} offset=8 (local.get 0)))""");
            operations.Append(CultureInfo.InvariantCulture, $"""(func (export "{type}.{access}.store") (param i32 {type}) ({type}.atomic.store{access} offset=8 (local.get 0) (local.get 1)))""");
        }

        var module = runtime.Compile(WasmRuntime.WatToWasm($"""(module (memory 1 1{shared}) (func (export "read") (result i64) (i64.load (i32.const 16))) (func (export "write") (param i64) (i64.store (i32.const 16) (local.get 0))) {operations})"""));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        const ulong Initial = 0xF1E2_D3C4_B5A6_9788;
        const ulong Operand = 0x8F0F_7F3F_9F1F_CFE7;
        foreach (var (type, _, access, bits) in sizes)
        {
            var mask = bits == 64 ? ulong.MaxValue : (1UL << bits) - 1;
            var initial = Initial & mask;
            foreach (var name in names)
            {
                var expected = name switch { "add" => initial + Operand, "sub" => initial - Operand, "and" => initial & Operand, "or" => initial | Operand, "xor" => initial ^ Operand, _ => Operand };
                AssertAccess(name, expected, initial, Operand);
            }

            // The access compares the bits of its size: the replacement is not written when they differ
            AssertAccess("cmpxchg", Operand, initial, initial, Operand);
            AssertAccess("cmpxchg", initial, initial, initial ^ 1, Operand);
            AssertAccess("load", initial, initial);
            AssertAccess("store", Operand, result: null, Operand);

            void AssertAccess(string name, ulong expectedMemory, ulong? result, params ulong[] operands)
            {
                instance.GetFunction("write")!.Call(WasmValue.FromI64(unchecked((long)Initial)));
                var function = instance.GetFunction($"{type}.{access}.{name}")!;
                WasmValue[] GetArguments(int address) => [WasmValue.FromI32(address), .. operands.Select(operand => type == "i32" ? WasmValue.FromI32(unchecked((int)operand)) : WasmValue.FromI64(unchecked((long)operand)))];
                var results = function.Call(GetArguments(8));
                if (result is { } value)
                {
                    Assert.Equal(type == "i32" ? WasmValue.FromI32(unchecked((int)value)) : WasmValue.FromI64(unchecked((long)value)), Assert.Single(results));
                }

                Assert.Equal((Initial & ~mask) | (expectedMemory & mask), unchecked((ulong)instance.GetFunction("read")!.Call()[0].I64));
                Assert.Contains("out of bounds", Assert.Throws<WasmTrapException>(() => function.Call(GetArguments(65528))).Message, StringComparison.Ordinal);
                Assert.Contains("out of bounds", Assert.Throws<WasmTrapException>(() => function.Call(GetArguments(-8))).Message, StringComparison.Ordinal);
                if (bits > 8)
                {
                    Assert.Contains("unaligned", Assert.Throws<WasmTrapException>(() => function.Call(GetArguments(1))).Message, StringComparison.Ordinal);
                }
            }
        }
    }

    /// <summary>The 128-bit arithmetic: the carry, the borrow, and the high half of the products.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void WideArithmetic(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func (export "add") (param i64 i64 i64 i64) (result i64 i64) (i64.add128 (local.get 0) (local.get 1) (local.get 2) (local.get 3)))
              (func (export "sub") (param i64 i64 i64 i64) (result i64 i64) (i64.sub128 (local.get 0) (local.get 1) (local.get 2) (local.get 3)))
              (func (export "mul_s") (param i64 i64) (result i64 i64) (i64.mul_wide_s (local.get 0) (local.get 1)))
              (func (export "mul_u") (param i64 i64) (result i64 i64) (i64.mul_wide_u (local.get 0) (local.get 1))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        long[] values = [0, 1, -1, long.MinValue, long.MaxValue, 0x0123_4567_89AB_CDEF, unchecked((long)0xFEDC_BA98_7654_3210)];
        foreach (var a in values)
        {
            foreach (var b in values)
            {
                AssertResult((UInt128)((Int128)a * b), "mul_s", a, b);
                AssertResult((UInt128)(ulong)a * (ulong)b, "mul_u", a, b);
                foreach (var c in values)
                {
                    var left = new UInt128((ulong)b, (ulong)a);
                    var right = new UInt128((ulong)a, (ulong)c);
                    AssertResult(unchecked(left + right), "add", a, b, c, a);
                    AssertResult(unchecked(left - right), "sub", a, b, c, a);
                }
            }
        }

        void AssertResult(UInt128 expected, string name, params long[] arguments)
        {
            var results = instance.GetFunction(name)!.Call(Array.ConvertAll(arguments, WasmValue.FromI64));
            Assert.Equal(expected, new UInt128((ulong)results[1].I64, (ulong)results[0].I64));
        }
    }

    /// <summary>The bytes of a memory move to an array when the host asks for them, in the middle of the code that uses the memory.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Memory_BytesReadByAHostFunction_AreTheBytesOfTheRunningCode(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "host" (func $host (param i32)))
              (memory (export "memory") 1 4)
              (data (i32.const 100) "\07")
              (func (export "run") (param $n i32) (result i32)
                (local $i i32)
                (local $sum i32)
                (loop $next
                  (i32.store (i32.const 0) (local.get $i))
                  (call $host (local.get $i))
                  (local.set $sum (i32.add (local.get $sum) (i32.load (i32.const 4))))
                  (if (i32.eq (local.get $i) (i32.const 5)) (then (drop (memory.grow (i32.const 1)))))
                  (br_if $next (i32.lt_u (local.tee $i (i32.add (local.get $i) (i32.const 1))) (local.get $n))))
                (i32.add (local.get $sum) (i32.load8_u (i32.const 100)))))
            """));
        WasmMemory? memory = null;
        byte[]? previous = null;
        var arrays = 0;
        var host = store.CreateFunction(new WasmFunctionType([WasmValueType.I32], []), (arguments, results) =>
        {
            // The first calls do not use the memory: its bytes are still the ones of the engine
            var index = arguments[0].I32;
            if (index < 2)
                return;

            if (!ReferenceEquals(previous, memory!.Data))
            {
                previous = memory.Data;
                arrays++;
            }

            var span = memory.GetSpan();
            Assert.Equal(index, BitConverter.ToInt32(span));
            Assert.True(BitConverter.TryWriteBytes(span[4..], index * 10));
        });
        var instance = store.Instantiate(module, [host]);
        memory = instance.GetMemory("memory")!;
        Assert.Equal(((2 + 3 + 4 + 5 + 6 + 7) * 10) + 7, instance.GetFunction("run")!.Call(WasmValue.FromI32(8))[0].I32);

        // The array is replaced when the memory grows only
        Assert.Equal(2, arrays);
        Assert.Equal(2UL, memory.Size);
        Assert.Equal(7, memory.Data[100]);
    }

    [Fact]
    public void Memory_GrowsBeforeTheHostReadsIt_KeepsItsBytes()
    {
        using var store = Runtime.CreateStore();
        var instance = store.Instantiate(Compile("""
            (module
              (memory (export "memory") 1 6)
              (data (i32.const 65535) "\2a")
              (func (export "grow") (result i32) (memory.grow (i32.const 1)))
              (func (export "store") (param i32 i32) (i32.store8 (local.get 0) (local.get 1)))
              (func (export "load") (param i32) (result i32) (i32.load8_u (local.get 0))))
            """));
        var memory = instance.GetMemory("memory")!;
        var changes = 0;
        memory.DataChanged += (sender, e) => changes++;
        Assert.Equal(1, instance.GetFunction("grow")!.Call()[0].I32);
        Assert.Equal(1, changes);
        Assert.Equal(42, instance.GetFunction("load")!.Call(WasmValue.FromI32(65535))[0].I32);

        // The spare bytes are not accessible until the memory grows, and are zeros then
        for (var pages = 2; pages <= 4; pages++)
        {
            var last = WasmValue.FromI32((pages * 65536) - 1);
            Assert.Equal(0, instance.GetFunction("load")!.Call(last)[0].I32);
            instance.GetFunction("store")!.Call(last, WasmValue.FromI32(pages));
            Assert.Throws<WasmTrapException>(() => instance.GetFunction("store")!.Call(WasmValue.FromI32(pages * 65536), WasmValue.FromI32(1)));
            Assert.Equal(pages, instance.GetFunction("grow")!.Call()[0].I32);
            Assert.Equal(pages, changes);
            Assert.Equal(0, instance.GetFunction("load")!.Call(WasmValue.FromI32(pages * 65536))[0].I32);
        }

        // The copy to the array does not replace an array that the host has
        Assert.Equal([42, 2, 3, 4, 0], Enumerable.Range(1, 5).Select(pages => (int)memory.Data[(pages * 65536) - 1]));
        Assert.HasCount(5 * 65536, memory.Data);
        Assert.Equal(4, changes);
        Assert.Equal(5UL, memory.Grow(1));
        Assert.Equal(42, memory.Data[65535]);
        Assert.Throws<WasmAllocationException>(() => memory.Grow(1));
    }

    [Fact]
    public void Memory_ReadByTheHost_DoesNotChangeTheNextInstances()
    {
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (memory (export "memory") 1 2) (data (i32.const 1) "\2a"))"""));
        for (var i = 0; i < 3; i++)
        {
            var memory = store.Instantiate(module).GetMemory("memory")!;
            Assert.Equal(0, memory.GetSpan()[0]);
            Assert.Equal(42, memory.GetSpan()[1]);
            memory.GetSpan().Fill(1);
            Assert.Equal(1UL, memory.Grow(1));
            Assert.Equal(1, memory.Data[65535]);
            Assert.Equal(0, memory.Data[65536]);
        }
    }

    [Fact]
    public void Memory_OfADisposedStore_HasTheBytesTheHostAskedFor()
    {
        var module = Compile("""(module (memory (export "memory") 1) (data (i32.const 0) "\2a"))""");
        WasmMemory used;
        WasmMemory unused;
        using (var store = Runtime.CreateStore())
        {
            used = store.Instantiate(module).GetMemory("memory")!;
            unused = store.Instantiate(module).GetMemory("memory")!;
            Assert.Equal(42, used.GetSpan()[0]);
        }

        Assert.Equal(42, used.GetSpan()[0]);
        Assert.Equal(1UL, unused.Size);
        Assert.Throws<ObjectDisposedException>(() => unused.Data);
        Assert.Throws<ObjectDisposedException>(() => { _ = unused.GetSpan(); });
    }

    /// <summary>The memory of a store disposed by a host function is not released while the code that called it runs.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Memory_StoreDisposedByAHostFunction_IsUsedByTheRunningCode(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "dispose" (func $dispose))
              (memory (export "memory") 1)
              (func (export "run") (result i32)
                (i32.store (i32.const 0) (i32.const 40))
                (call $dispose)
                (i32.store (i32.const 0) (i32.add (i32.load (i32.const 0)) (i32.const 2)))
                (i32.load (i32.const 0))))
            """));
        var dispose = store.CreateFunction(new WasmFunctionType([], []), (arguments, results) => store.Dispose());
        Assert.Equal(42, store.Instantiate(module, [dispose]).GetFunction("run")!.Call()[0].I32);
    }

    [Fact]
    public void Memory_GrowBeyondMaximum_Throws()
    {
        using var store = Runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 2));
        Assert.Equal(1UL, memory.Grow(1));
        Assert.Throws<WasmAllocationException>(() => memory.Grow(1));
        Assert.Equal(2UL, memory.GrowTo(1));
        Assert.Null(memory.SharedBlock);
        Assert.Throws<NotSupportedException>(() => memory.AtomicNotify(0, 1));
    }

    [Fact]
    public void Memory_MaxMemorySize_LimitsTheGrowth()
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { MaxMemorySize = 2 * 65536 });
        using var store = runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: null));
        memory.Grow(1);
        Assert.Throws<WasmAllocationException>(() => memory.Grow(1));
    }

    /// <summary>The spans and the array that the host has stay valid when the memory grows, and do not give access to the spare bytes.</summary>
    [Fact]
    public void Memory_GrowsAfterTheHostReadsIt_KeepsItsBytes()
    {
        using var store = Runtime.CreateStore();
        var instance = store.Instantiate(Compile("""
            (module
              (memory (export "memory") 1 20)
              (func (export "grow") (result i32) (memory.grow (i32.const 1)))
              (func (export "store") (param i32 i32) (i32.store8 (local.get 0) (local.get 1))))
            """));
        var memory = instance.GetMemory("memory")!;
        for (var pages = 1; pages < 10; pages++)
        {
            var span = memory.GetSpan();
            Assert.HasCount(pages * 65536, span);
            Assert.False(span[^65536..].ContainsAnyExcept((byte)0));
            span[^1] = (byte)pages;
            Assert.Equal(pages, instance.GetFunction("grow")!.Call()[0].I32);
            span[0] = 0;
        }

        // Data is an array of the size of the memory, which another one replaces when the memory grows
        var data = memory.Data;
        Assert.HasCount(10 * 65536, data);
        Assert.Same(data, memory.Data);
        Assert.Equal(Enumerable.Range(1, 9), Enumerable.Range(1, 9).Select(pages => (int)data[(pages * 65536) - 1]));
        instance.GetFunction("store")!.Call(WasmValue.FromI32(1), WasmValue.FromI32(42));
        Assert.Equal(42, data[1]);
        Assert.Equal(42, memory.GetSpan()[1]);
        Assert.Equal(10UL, memory.Grow(1));
        Assert.HasCount(11 * 65536, memory.Data);
        Assert.HasCount(10 * 65536, data);
        Assert.Equal(42, memory.Data[1]);
        Assert.Throws<WasmAllocationException>(() => memory.Grow(10));
        Assert.Equal(11UL, memory.Grow(9));
        Assert.HasCount(20 * 65536, memory.Data);
    }

    /// <summary>
    /// The first collection frees the bytes of an unused memory: when a finalizer keeps them for the next one, the .NET heap can be full
    /// of unused memories, and a small memory cannot be allocated.
    /// </summary>
    [Theory]
    [InlineData("host")]
    [InlineData("host-grown")]
    [InlineData("instance")]
    [InlineData("shared")]
    public void Memory_Unused_IsFreedByTheFirstCollection(string kind)
    {
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""(module (memory (export "memory") 1))"""));
        var bytes = CreateUnusedMemory();
        GC.Collect();
        Assert.False(bytes.IsAlive);

        // (the variables of a method that is not optimized keep their objects until it returns)
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        WeakReference CreateUnusedMemory()
        {
            using var store = runtime.CreateStore();
            var memory = kind switch
            {
                "instance" => store.Instantiate(module).GetMemory("memory")!,
                "shared" => store.CreateMemory(new WasmMemoryType(1, maximum: 2, shared: true)),
                _ => store.CreateMemory(new WasmMemoryType(1, maximum: 2)),
            };
            if (kind is "host-grown")
            {
                memory.Grow(1);
            }

            // The objects that wait for their finalizer are alive too
            return new WeakReference(memory.SharedBlock ?? (object)memory.Data, trackResurrection: true);
        }
    }

    /// <summary>The engine and WASI read the native memory: only the host needs an array.</summary>
    [Fact]
    public void Memory_LeaseOfTheEngine_KeepsTheNativeMemory()
    {
        using var store = Runtime.CreateStore();
        var memory = store.Instantiate(Compile("""(module (memory (export "memory") 1 100) (data (i32.const 1) "\2a"))""")).GetMemory("memory")!;
        using (var lease = memory.Lease())
        {
            using (var other = memory.Lease())
            {
                other.Bytes[2] = 43;
            }

            // The bytes of the lease are the ones before the growth, and are still allocated
            memory.Grow(50);
            memory.GetEngineSpan()[2] = 44;
            Assert.Equal(43, lease.Bytes[2]);
            _ = memory.Data;
            Assert.Equal(43, lease.Bytes[2]);
            Assert.HasCount(65536, lease.Bytes);
        }

        Assert.Equal(42, memory.GetEngineSpan()[1]);
        Assert.Equal(44, memory.Data[2]);

        // The memory of a store that is disposed is released at the end of the lease
        var second = store.Instantiate(Compile("""(module (memory (export "memory") 1) (data (i32.const 1) "\2a"))""")).GetMemory("memory")!;
        using (var lease = second.Lease())
        {
            store.Dispose();
            Assert.Equal(42, lease.Bytes[1]);
        }

        Assert.Throws<ObjectDisposedException>(() => { _ = second.GetEngineSpan(); });
        Assert.Throws<ObjectDisposedException>(() => { using var lease = second.Lease(); });
        Assert.Equal(1UL, second.Size);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Store_MaxTotalMemorySize_LimitsAllTheMemories(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxTotalMemorySize = 20 * 65536 });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory $a 5)
              (memory $b 1 10 shared)
              (func (export "a") (param i32) (result i32) (memory.grow $a (local.get 0)))
              (func (export "b") (param i32) (result i32) (memory.grow $b (local.get 0))))
            """));
        var instance = store.Instantiate(module);

        // The array of the small shared memory has its maximum size
        Assert.Equal(5, Grow("a", 4));
        Assert.Equal(-1, Grow("a", 2));
        Assert.Equal(9, Grow("a", 1));
        Assert.Equal(-1, Grow("a", 1));
        Assert.Equal(1, Grow("b", 9));
        Assert.Throws<WasmAllocationException>(() => store.CreateMemory(new WasmMemoryType(1, maximum: null)));
        Assert.Throws<WasmAllocationException>(() => store.Instantiate(module));
        Assert.Equal(0UL, store.CreateMemory(new WasmMemoryType(0, maximum: null)).Size);

        using var other = runtime.CreateStore(new WasmStoreOptions { MaxTotalMemorySize = 20 * 65536 });
        other.Instantiate(module);

        int Grow(string name, int delta) => instance.GetFunction(name)!.Call(WasmValue.FromI32(delta))[0].I32;
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Store_NativeMemoryAllocating_IsCalledBeforeTheMemoriesGrow(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var allocations = new List<long>();
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            MaxTotalMemorySize = 20 * 65536,
            NativeMemoryAllocating = byteCount =>
            {
                if (byteCount >= 10 * 65536)
                    throw new InvalidOperationException("refused");

                allocations.Add(byteCount);
            },
        });

        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory 5)
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0)))
              (func (export "size") (result i32) (memory.size)))
            """)));
        Assert.Equal(5, Call("grow", 0));
        Assert.Equal(5, Call("grow", 3));

        // The growths that the limit of the store refuses do not call the action
        Assert.Equal(-1, Call("grow", 13));
        Assert.Equal([5 * 65536, 3 * 65536], allocations);

        // The refused bytes do not count in the limit of the store
        Assert.Throws<InvalidOperationException>(() => Call("grow", 12));
        Assert.Throws<InvalidOperationException>(() => Call("grow", 12));
        Assert.Equal(8, Call("size"));
        Assert.Equal(8, Call("grow", 9));
        Assert.Equal(17, Call("grow", 3));
        Assert.Throws<InvalidOperationException>(() => runtime.CreateStore(new WasmStoreOptions { NativeMemoryAllocating = _ => throw new InvalidOperationException("refused") })
            .Instantiate(runtime.Compile(WasmRuntime.WatToWasm("(module (memory 1))"))));

        int Call(string name, params int[] arguments) => instance.GetFunction(name)!.Call([.. arguments.Select(WasmValue.FromI32)])[0].I32;
    }

    /// <summary>The unused instances, memories and tables do not count.</summary>
    [Fact]
    public void Store_LimitsOfTheStore_CountTheObjectsThatAreUsed()
    {
        using var store = Runtime.CreateStore(new WasmStoreOptions { MaxInstances = 5, MaxTotalMemorySize = 5 * 65536, MaxTotalTableElements = 500 });
        var module = Compile("""(module (memory (export "m") 1) (table (export "t") 100 funcref))""");
        CreateUnusedInstances();
        var used = new List<WasmMemory>();
        var exception = Assert.Throws<WasmAllocationException>(() =>
        {
            for (var i = 0; i < 6; i++)
            {
                used.Add(store.Instantiate(module).GetMemory("m")!);
            }
        });
        Assert.Contains("327680 bytes", exception.Message);
        Assert.HasCount(5, used);
        GC.KeepAlive(used);

        // (the variables of a method that is not optimized keep their objects until it returns)
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        void CreateUnusedInstances()
        {
            for (var i = 0; i < 50; i++)
            {
                store.Instantiate(module);
                store.CreateMemory(new WasmMemoryType(1, maximum: null));
            }
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Store_MaxTotalTableElements_LimitsAllTheTables(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxTotalTableElements = 100 });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (table $a 50 funcref)
              (table $b 20 funcref)
              (func (export "a") (param i32) (result i32) (table.grow $a (ref.null func) (local.get 0)))
              (func (export "b") (param i32) (result i32) (table.grow $b (ref.null func) (local.get 0))))
            """));
        var instance = store.Instantiate(module);
        Assert.Equal(50, Grow("a", 10));
        Assert.Equal(-1, Grow("b", 21));
        Assert.Equal(20, Grow("b", 20));
        Assert.Equal(-1, Grow("a", 1));
        Assert.Throws<WasmAllocationException>(() => store.CreateTable(new WasmTableType(WasmValueType.FuncRef, 1, maximum: null), WasmValue.FromReference(null)));
        Assert.Throws<WasmAllocationException>(() => store.Instantiate(module));
        GC.KeepAlive(instance);

        int Grow(string name, int delta) => instance.GetFunction(name)!.Call(WasmValue.FromI32(delta))[0].I32;
    }

    [Fact]
    public void Store_MaxInstances_LimitsTheInstances()
    {
        using var store = Runtime.CreateStore(new WasmStoreOptions { MaxInstances = 3 });
        var module = Compile("(module)");
        var instances = Enumerable.Range(0, 3).Select(_ => store.Instantiate(module)).ToArray();
        Assert.Throws<WasmAllocationException>(() => store.Instantiate(module));
        GC.KeepAlive(instances);
    }

    /// <summary>The objects that the code uses are limited, whatever their kind; the size of the unused ones is not.</summary>
    [Theory]
    [InlineData(-1, "struct")]
    [InlineData(0, "struct")]
    [InlineData(-1, "default")]
    [InlineData(0, "default")]
    [InlineData(-1, "array")]
    [InlineData(0, "array")]
    [InlineData(-1, "large")]
    [InlineData(0, "large")]
    [InlineData(-1, "i31")]
    [InlineData(0, "i31")]
    [InlineData(-1, "exception")]
    [InlineData(0, "exception")]
    public void Store_MaxGcObjectsSize_LimitsTheObjectsThatAreUsed(int threshold, string name)
    {
        const long Limit = 4 * 1024 * 1024;
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxGcObjectsSize = Limit });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $node (struct (field (mut anyref)) (field i64)))
              (type $bytes (array (mut i8)))
              (tag $tag (param i64 i64 i64))
              (table $exceptions 200000 exnref)
              (table $any 200000 anyref)
              (func $struct (export "struct") (param $i i32)
                (table.set $any (local.get $i) (struct.new $node (ref.null any) (i64.const 1))))
              (func $default (export "default") (param $i i32)
                (table.set $any (local.get $i) (struct.new_default $node)))
              (func $array (export "array") (param $i i32)
                (table.set $any (local.get $i) (array.new_default $bytes (i32.const 100))))
              (func $large (export "large") (param $i i32)
                (table.set $any (local.get $i) (array.new $bytes (i32.const 1) (i32.const 100000))))
              (func $i31 (export "i31") (param $i i32)
                (table.set $any (local.get $i) (ref.i31 (i32.add (local.get $i) (i32.const 100000)))))
              (func $exception (export "exception") (param $i i32)
                (table.set $exceptions (local.get $i)
                  (block $handler (result exnref)
                    (try_table (catch_all_ref $handler) (throw $tag (i64.const 1) (i64.const 2) (i64.const 3)))
                    (unreachable)))))
            """)));
        var function = instance.GetFunction(name)!;

        // The unused objects: ten times the limit, except the small i31 references
        for (var i = 0; i < 500_000 && (name != "large" || i < 500); i++)
        {
            function.Call(WasmValue.FromI32(0));
        }

        var count = 0;
        var trap = Assert.Throws<WasmTrapException>(() =>
        {
            for (; count < 200_000; count++)
            {
                function.Call(WasmValue.FromI32(count));
            }
        });
        Assert.Equal("allocation failure: the objects of the store are too large", trap.Message);
        var size = (long)count * name switch
        {
            "struct" or "default" => GcStruct.GetSize(1),
            "array" => 64 + 100,
            "large" => 64 + 100_000,
            "i31" => 24,
            _ => ManagedException.GetSize(3),
        };
        Assert.True(size is > Limit / 2 and < Limit * 2, $"The size of the {count} objects is {size}");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Store_ArrayLargerThanMaxGcObjectsSize_IsNotAllocated(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { MaxGcObjectsSize = 1024 * 1024 });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (type $longs (array (mut i64)))
              (func (export "new") (param i32) (result i32) (array.len (array.new_default $longs (local.get 0)))))
            """)));
        var function = instance.GetFunction("new")!;
        Assert.Equal(1000, function.Call(WasmValue.FromI32(1000))[0].I32);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Assert.Throws<WasmTrapException>(() => function.Call(WasmValue.FromI32(1 << 28)));
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 1024 * 1024);
        Assert.Equal(100_000, function.Call(WasmValue.FromI32(100_000))[0].I32);
    }

    [Fact]
    public void SharedMemory_UsesTheAllocatorOfTheStore()
    {
        var allocations = new List<(ulong ByteLength, ulong Capacity)>();
        using var store = Runtime.CreateStore(new WasmStoreOptions
        {
            SharedMemoryAllocator = (byteLength, capacity) =>
            {
                allocations.Add((byteLength, capacity));
                return new TestSharedMemoryBlock(byteLength, capacity);
            },
        });

        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 3, shared: true));
        Assert.Equal([(65536UL, 3 * 65536UL)], allocations);
        var block = Assert.IsType<TestSharedMemoryBlock>(memory.SharedBlock);
        Assert.Throws<NotSupportedException>(() => memory.Data);

        memory.GetSpan()[10] = 42;
        Assert.Equal(42, block.GetSpan()[10]);
        Assert.Equal(1UL, memory.GrowTo(2));
        Assert.Equal(2 * 65536UL, block.ByteLength);
        Assert.Equal(WasmWaitResult.NotEqual, memory.AtomicWait(16, expected: 1, size: 4, TimeSpan.Zero));
        Assert.Equal(WasmWaitResult.TimedOut, memory.AtomicWait(16, expected: 0, size: 4, TimeSpan.FromMilliseconds(1)));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void SharedMemory_LoadsAndStores_UseTheSizeOfTheBlock(int threshold)
    {
        // The accesses read the size of a shared memory from its block: the host can grow the block
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        TestSharedMemoryBlock? block = null;
        using var store = runtime.CreateStore(new WasmStoreOptions { SharedMemoryAllocator = (byteLength, capacity) => block = new TestSharedMemoryBlock(byteLength, capacity) });
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 2, shared: true));
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "memory" (memory 1 2 shared))
              (func (export "store") (param i32 i32) (i32.store (local.get 0) (local.get 1)))
              (func (export "load") (param i32) (result i32) (i32.load (local.get 0)))
              (func (export "load8") (param i32) (result i32) (i32.load8_u offset=1 (local.get 0))))
            """));
        var instance = store.Instantiate(module, [memory]);
        var storeFunction = instance.GetFunction("store")!;
        var load = instance.GetFunction("load")!;
        var load8 = instance.GetFunction("load8")!;

        storeFunction.Call(WasmValue.FromI32(65532), WasmValue.FromI32(42));
        Assert.Equal(42, load.Call(WasmValue.FromI32(65532))[0].I32);
        Assert.Equal(42, load8.Call(WasmValue.FromI32(65531))[0].I32);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => load.Call(WasmValue.FromI32(65533))).Message);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => load8.Call(WasmValue.FromI32(65535))).Message);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => storeFunction.Call(WasmValue.FromI32(65536), WasmValue.FromI32(1))).Message);

        Assert.True(block!.TryGrow(2 * 65536));
        storeFunction.Call(WasmValue.FromI32(65536), WasmValue.FromI32(7));
        Assert.Equal(7, load.Call(WasmValue.FromI32(65536))[0].I32);
        Assert.Equal(7, block.GetSpan()[65536]);
        Assert.Equal(0, load8.Call(WasmValue.FromI32((2 * 65536) - 2))[0].I32);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => load.Call(WasmValue.FromI32((2 * 65536) - 3))).Message);
    }

    [Fact]
    public void SharedMemory_AllocatorException_IsThrownByTheOperation()
    {
        using var store = Runtime.CreateStore(new WasmStoreOptions
        {
            SharedMemoryAllocator = (_, _) => throw new InvalidOperationException("no shared memory"),
        });

        var exception = Assert.Throws<InvalidOperationException>(() => store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 1, shared: true)));
        Assert.Equal("no shared memory", exception.Message);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void AtomicWait_WithoutNotification_IsInterrupted(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        var checks = 0;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (++checks == 5)
                    throw new TimeoutException("Interrupted");
            },
        });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory (export "memory") 1 1 shared)
              (func (export "wait32") (result i32) (memory.atomic.wait32 (i32.const 0) (i32.const 0) (i64.const -1)))
              (func (export "wait64") (result i32) (memory.atomic.wait64 (i32.const 8) (i64.const 0) (i64.const 0x7fffffffffffffff))))
            """)));
        Assert.Throws<TimeoutException>(() => instance.GetFunction("wait32")!.Call());
        checks = 0;
        Assert.Throws<TimeoutException>(() => instance.GetFunction("wait64")!.Call());

        // The interrupted threads are not waiters anymore
        var memory = instance.GetMemory("memory")!;
        Assert.Equal(0U, memory.AtomicNotify(0, 10));
        Assert.Equal(0U, memory.AtomicNotify(8, 10));
    }

    /// <summary>A thread keeps its place between two calls of the action, and the notifications during the action are not lost.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void AtomicWait_NotifiedDuringTheInterruptionAction_ReturnsInTheOrderOfTheWaiters(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold, InterruptionCheckInterval = TimeSpan.FromMilliseconds(1) });
        WasmInstance? instance = null;
        var checks = 0;
        var signal = new WasmWaitSignal();
        var secondResult = WasmWaitResult.TimedOut;
        Thread? second = null;
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (instance is null || second?.IsAlive == false)
                    return;

                var memory = instance.GetMemory("memory")!;
                checks++;
                if (checks == 2)
                {
                    second = new Thread(() => secondResult = memory.AtomicWait(0, expected: 0, size: 4, timeout: null, signal)) { IsBackground = true };
                    second.Start();
                    SpinWait.SpinUntil(() => signal.IsSet);
                }
                else if (checks == 4)
                {
                    Assert.Equal(1U, memory.AtomicNotify(0, 1));

                    // The function replaces the stack of the machine
                    Assert.Equal(300, instance.GetFunction("recursion")!.Call(WasmValue.FromI32(300))[0].I32);
                }
            },
        });
        instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory (export "memory") 1 1 shared)
              (func $recursion (export "recursion") (param i32) (result i32) (local i64 i64 i64 i64 i64 i64 i64 i64)
                (if (result i32) (local.get 0)
                  (then (i32.add (i32.const 1) (call $recursion (i32.sub (local.get 0) (i32.const 1)))))
                  (else (i32.const 0))))
              (func (export "wait") (result i32)
                (i32.const 1000)
                (memory.atomic.wait32 (i32.const 0) (i32.const 0) (i64.const -1))
                (i32.add)))
            """)));
        Assert.Equal(1000, instance.GetFunction("wait")!.Call()[0].I32);
        Assert.True(second!.IsAlive);
        Assert.Equal(1U, instance.GetMemory("memory")!.AtomicNotify(0, 10));
        second.Join();
        Assert.Equal(WasmWaitResult.Ok, secondResult);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void AtomicWait_WhenBlockingWaitsAreNotAllowed_Traps(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore(new WasmStoreOptions { AllowBlockingWaits = false });
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory 1 1 shared)
              (memory $notShared 1)
              (func (export "wait32") (result i32) (memory.atomic.wait32 (i32.const 0) (i32.const 0) (i64.const -1)))
              (func (export "wait64") (result i32) (memory.atomic.wait64 (i32.const 0) (i64.const 1) (i64.const 0)))
              (func (export "unaligned") (result i32) (memory.atomic.wait32 (i32.const 1) (i32.const 0) (i64.const -1)))
              (func (export "notShared") (result i32) (memory.atomic.wait32 $notShared (i32.const 0) (i32.const 0) (i64.const -1)))
              (func (export "notify") (result i32) (memory.atomic.notify (i32.const 0) (i32.const 1))))
            """)));
        Assert.Equal("atomic wait is not allowed on this thread", Assert.Throws<WasmTrapException>(() => instance.GetFunction("wait32")!.Call()).Message);
        Assert.Equal("atomic wait is not allowed on this thread", Assert.Throws<WasmTrapException>(() => instance.GetFunction("wait64")!.Call()).Message);
        Assert.Equal("unaligned atomic", Assert.Throws<WasmTrapException>(() => instance.GetFunction("unaligned")!.Call()).Message);
        Assert.Equal("expected shared memory", Assert.Throws<WasmTrapException>(() => instance.GetFunction("notShared")!.Call()).Message);
        Assert.Equal(0, instance.GetFunction("notify")!.Call()[0].I32);
    }

    [Fact]
    public void AtomicWait_ConvertsTheTimeouts()
    {
        Assert.Null(AtomicWaiters.GetTimeout(-1));
        Assert.Equal(TimeSpan.Zero, AtomicWaiters.GetTimeout(0));
        Assert.Equal(TimeSpan.FromTicks(1), AtomicWaiters.GetTimeout(1));
        Assert.Equal(TimeSpan.FromTicks(1), AtomicWaiters.GetTimeout(100));
        Assert.Equal(TimeSpan.FromTicks(2), AtomicWaiters.GetTimeout(101));
        Assert.Equal(TimeSpan.FromTicks((long.MaxValue / 100) + 1), AtomicWaiters.GetTimeout(long.MaxValue));

        // The clocks of Windows, and of Linux and macOS
        foreach (var frequency in (long[])[10_000_000, 1_000_000_000])
        {
            Assert.Equal(0, AtomicWaiters.GetMilliseconds(-1, frequency, int.MaxValue));
            Assert.Equal(0, AtomicWaiters.GetMilliseconds(0, frequency, int.MaxValue));
            Assert.Equal(1, AtomicWaiters.GetMilliseconds(1, frequency, int.MaxValue));
            Assert.Equal(1, AtomicWaiters.GetMilliseconds(frequency / 2000, frequency, int.MaxValue));
            Assert.Equal(1, AtomicWaiters.GetMilliseconds(frequency / 1000, frequency, int.MaxValue));
            Assert.Equal(2, AtomicWaiters.GetMilliseconds((frequency / 1000) + 1, frequency, int.MaxValue));
            Assert.Equal(3_600_500, AtomicWaiters.GetMilliseconds((3600 * frequency) + (frequency / 2), frequency, int.MaxValue));
            Assert.Equal(10, AtomicWaiters.GetMilliseconds(frequency, frequency, 10));
            Assert.Equal(int.MaxValue - 1, AtomicWaiters.GetMilliseconds(long.MaxValue, frequency, int.MaxValue - 1));
        }
    }

    [Theory]
    [InlineData(500_000)]
    [InlineData(1)]
    public void AtomicWait_ShortTimeout_DoesNotReturnBeforeTheTimeout(long nanoseconds)
    {
        using var store = Runtime.CreateStore();
        var wait = store.Instantiate(Compile("""
            (module
              (memory 1 1 shared)
              (func (export "wait") (param i64) (result i32) (memory.atomic.wait32 (i32.const 0) (i32.const 0) (local.get 0))))
            """)).GetFunction("wait")!;
        for (var i = 0; i < 20; i++)
        {
            var start = Stopwatch.GetTimestamp();
            Assert.Equal(2, wait.Call(WasmValue.FromI64(nanoseconds))[0].I32);
            Assert.True(Stopwatch.GetElapsedTime(start).TotalNanoseconds >= nanoseconds);
        }
    }

    /// <summary>The waiters of several addresses, some of which leave before they are notified, are notified in their order.</summary>
    [Fact]
    public void AtomicWait_ManyWaiters_AreNotifiedInTheirOrder()
    {
        using var store = Runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 1, is64: false, shared: true));
        const int Count = 12;
        var notified = new List<int>();
        var threads = new List<Thread>();
        var signals = new List<WasmWaitSignal>();
        for (var i = 0; i < Count; i++)
        {
            var index = i;
            var signal = new WasmWaitSignal();
            var thread = new Thread(() =>
            {
                // The first, the last and a middle waiter leave the list
                var leaves = index is 0 or 5 or (Count - 1);
                var result = memory.AtomicWait((ulong)(index % 2) * 4, expected: 0, size: 4, leaves ? TimeSpan.FromMilliseconds(1) : null, signal);
                lock (notified)
                {
                    notified.Add(result == WasmWaitResult.Ok ? index : -1);
                    Monitor.PulseAll(notified);
                }
            }) { IsBackground = true };
            thread.Start();
            SpinWait.SpinUntil(() => signal.IsSet);
            threads.Add(thread);
        }

        WaitForResults(3);
        Assert.Equal([-1, -1, -1], notified);
        var expected = new List<int> { -1, -1, -1 };
        foreach (var index in (int[])[2, 4, 6, 8, 10, 1, 3, 7, 9])
        {
            Assert.Equal(1U, memory.AtomicNotify((ulong)(index % 2) * 4, 1));
            expected.Add(index);
            WaitForResults(expected.Count);
            Assert.Equal(expected, notified);
        }

        Assert.Equal(0U, memory.AtomicNotify(0, uint.MaxValue));
        Assert.Equal(0U, memory.AtomicNotify(4, uint.MaxValue));
        threads.ForEach(thread => thread.Join());

        void WaitForResults(int count)
        {
            lock (notified)
            {
                while (notified.Count < count)
                {
                    Monitor.Wait(notified);
                }
            }
        }
    }

    private static bool CanReserveVirtualMemory => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    [Theory]
    [InlineData(-1, 2UL)]
    [InlineData(0, 2UL)]
    [InlineData(-1, 64UL)]
    [InlineData(0, 64UL)]
    public void SharedMemory_DefaultBlock_GrowsWithinItsMaximum(int threshold, ulong maximum)
    {
        // A small memory is a pinned array, and the virtual memory of a large one is reserved and committed as it grows
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: maximum, shared: true));
        var block = memory.SharedBlock!;
        var address = block.Address;
        Assert.Equal(maximum * 65536, block.Capacity);
        Assert.Equal(65536UL, block.ByteLength);
        if (maximum * 65536 >= ReservedSharedMemoryBlock.MinReservedCapacity && CanReserveVirtualMemory)
        {
            Assert.IsType<ReservedSharedMemoryBlock>(block);
        }
        else
        {
            Assert.IsType<PinnedArraySharedMemoryBlock>(block);
        }

        var module = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (import "env" "memory" (memory 1 {{maximum}} shared))
              (func (export "store") (param i32 i32) (i32.store (local.get 0) (local.get 1)))
              (func (export "load") (param i32) (result i32) (i32.load (local.get 0)))
              (func (export "grow") (param i32) (result i32) (memory.grow (local.get 0)))
              (func (export "size") (result i32) (memory.size)))
            """));
        var instance = store.Instantiate(module, [memory]);
        var storeFunction = instance.GetFunction("store")!;
        var load = instance.GetFunction("load")!;
        var grow = instance.GetFunction("grow")!;

        storeFunction.Call(WasmValue.FromI32(65532), WasmValue.FromI32(42));
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => load.Call(WasmValue.FromI32(65536))).Message);

        Assert.Equal(1, grow.Call(WasmValue.FromI32(1))[0].I32);
        Assert.Equal(2, instance.GetFunction("size")!.Call()[0].I32);
        Assert.Equal(42, load.Call(WasmValue.FromI32(65532))[0].I32);
        Assert.Equal(0, load.Call(WasmValue.FromI32(65536))[0].I32);
        Assert.True(memory.GetSpan()[65536..].IndexOfAnyExcept((byte)0) < 0);
        storeFunction.Call(WasmValue.FromI32((2 * 65536) - 4), WasmValue.FromI32(7));
        Assert.Equal(7, memory.GetSpan()[(2 * 65536) - 4]);

        // The host grows the block, and the memory sees its size
        Assert.False(block.TryGrow(65536));
        Assert.False(block.TryGrow((maximum * 65536) + 1));
        Assert.True(block.TryGrow(maximum * 65536));
        Assert.Equal(maximum, memory.Size);
        Assert.Equal(maximum > 2 ? 0 : 7, load.Call(WasmValue.FromI32((int)(maximum * 65536) - 4))[0].I32);
        storeFunction.Call(WasmValue.FromI32((int)(maximum * 65536) - 4), WasmValue.FromI32(9));
        Assert.Equal(9, block.GetSpan()[(int)(maximum * 65536) - 4]);
        Assert.Equal("out of bounds memory access", Assert.Throws<WasmTrapException>(() => load.Call(WasmValue.FromI32((int)(maximum * 65536) - 3))).Message);

        Assert.Equal(-1, grow.Call(WasmValue.FromI32(1))[0].I32);
        Assert.Throws<WasmAllocationException>(() => memory.Grow(1));
        Assert.Equal(maximum, memory.GrowTo(1));
        Assert.Equal(address, block.Address);
        Assert.Equal(42, load.Call(WasmValue.FromI32(65532))[0].I32);
    }

    [Theory]
    [InlineData(2UL)]
    [InlineData(64UL)]
    public void SharedMemory_DefaultBlock_ConcurrentGrowthsAddEveryPage(ulong maximum)
    {
        // The threads grow the memory a page at a time until it is full: each growth adds one page, and the pages are zeros
        using var runtime = new WasmRuntime();
        var module = runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (import "env" "memory" (memory 1 {{maximum}} shared))
              (func (export "run") (result i32)
                (local $previous i32) (local $count i32)
                (block $full
                  (loop $next
                    (local.set $previous (memory.grow (i32.const 1)))
                    (br_if $full (i32.eq (local.get $previous) (i32.const -1)))
                    ;; The new page is zeros: the thread marks it
                    (if (i32.load (i32.shl (local.get $previous) (i32.const 16))) (then unreachable))
                    (i32.store (i32.shl (local.get $previous) (i32.const 16)) (i32.const 1))
                    (local.set $count (i32.add (local.get $count) (i32.const 1)))
                    (br $next)))
                (local.get $count)))
            """));
        using var store = runtime.CreateStore();
        var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: maximum, shared: true));
        var counts = new int[4];
        var failures = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        var threads = Enumerable.Range(0, counts.Length).Select(index => new Thread(() =>
        {
            try
            {
                using var threadStore = runtime.CreateStore();
                counts[index] = threadStore.Instantiate(module, [memory]).GetFunction("run")!.Call()[0].I32;
            }
            catch (Exception ex)
            {
                failures.Enqueue(ex);
            }
        }) { IsBackground = true }).ToArray();
        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            Assert.True(thread.Join(TimeSpan.FromMinutes(1)), "The threads did not end");
        }

        Assert.Empty(failures);
        Assert.Equal((int)maximum - 1, counts.Sum());
        Assert.Equal(maximum, memory.Size);
        var span = memory.GetSpan();
        for (var page = 1; page < (int)maximum; page++)
        {
            Assert.Equal(1, span[page * 65536]);
        }

        // The span of a shared memory is valid while the memory is alive
        GC.KeepAlive(memory);
    }

    [Fact]
    public void SharedMemory_DefaultBlock_LargeMaximumsDoNotUseTheirMemory()
    {
        // Each memory can grow to 2 GB: the memories use the memory of their pages only, so they can all be created
        global::Xunit.Assert.SkipUnless(CanReserveVirtualMemory && Environment.Is64BitProcess, "The virtual memory is not reserved on this platform");
        using var store = Runtime.CreateStore();
        var memories = new List<WasmMemory>();
        for (var i = 0; i < 32; i++)
        {
            var memory = store.CreateMemory(new WasmMemoryType(minimum: 1, maximum: 32767, shared: true));
            memory.GetSpan()[^1] = (byte)i;
            memories.Add(memory);
        }

        Assert.All(memories, memory => Assert.IsType<ReservedSharedMemoryBlock>(memory.SharedBlock));
        Assert.Equal(Enumerable.Range(0, memories.Count).Select(i => (byte)i), memories.Select(memory => memory.GetSpan()[^1]));
        Assert.Equal(1UL, memories[0].Grow(1));
        Assert.Equal(0, memories[0].GetSpan()[^1]);
        GC.KeepAlive(memories);
    }

    [Fact]
    public void ReservedSharedMemoryBlock_TryCreate()
    {
        Assert.Null(ReservedSharedMemoryBlock.TryCreate(0, ReservedSharedMemoryBlock.MinReservedCapacity - 1));
        Assert.Null(ReservedSharedMemoryBlock.TryCreate(ReservedSharedMemoryBlock.MinReservedCapacity + 1, ReservedSharedMemoryBlock.MinReservedCapacity));
        global::Xunit.Assert.SkipUnless(CanReserveVirtualMemory, "The virtual memory is not reserved on this platform");

        // The lengths do not have to be multiples of the page size
        var block = ReservedSharedMemoryBlock.TryCreate(10, ReservedSharedMemoryBlock.MinReservedCapacity + 3);
        Assert.NotNull(block);
        Assert.Equal(10UL, block.ByteLength);
        Assert.Equal(ReservedSharedMemoryBlock.MinReservedCapacity + 3, block.Capacity);
        Assert.Equal(0, block.Address % 16);
        Assert.HasCount(10, block.GetSpan());
        Assert.False(block.TryGrow(9));
        Assert.True(block.TryGrow(10));
        Assert.True(block.TryGrow(ReservedSharedMemoryBlock.MinReservedCapacity + 3));
        Assert.False(block.TryGrow(ReservedSharedMemoryBlock.MinReservedCapacity + 4));
        Assert.True(block.GetSpan().IndexOfAnyExcept((byte)0) < 0);
        block.GetSpan()[^1] = 1;
        Assert.Equal(1, block.GetSpan()[^1]);
        GC.KeepAlive(block);
    }

    [Fact]
    public void Table_GetSetGrow()
    {
        using var store = Runtime.CreateStore();
        var table = store.CreateTable(new WasmTableType(WasmValueType.ExternRef, minimum: 1, maximum: 3), WasmValue.Null);
        Assert.Equal(1UL, table.Grow(1, WasmValue.FromHostValue("a")));
        Assert.Equal("a", ((WasmHostReference)table.Get(1).Reference!).Value);
        Assert.Throws<WasmAllocationException>(() => { table.Get(2); });
        Assert.Throws<WasmAllocationException>(() => table.Grow(2, WasmValue.Null));
        Assert.Throws<WasmTypeMismatchException>(() => table.Set(0, WasmValue.FromReference(new object())));
    }

    [Fact]
    public void Global_Immutable_CannotBeSet()
    {
        using var store = Runtime.CreateStore();
        var global = store.CreateGlobal(new WasmGlobalType(WasmValueType.I64, mutable: false), WasmValue.FromI64(5));
        Assert.Equal(5, global.Get().I64);
        Assert.Throws<WasmTypeMismatchException>(() => global.Set(WasmValue.FromI64(6)));
    }

    [Fact]
    public void GcArrays_AreReadAndWritten()
    {
        var module = Compile("""
            (module
              (type $chars (array (mut i16)))
              (import "env" "f" (func (param (ref null $chars))))
              (func (export "new") (result (ref $chars)) (array.new $chars (i32.const 65) (i32.const 3)))
              (func (export "i31") (result i31ref) (ref.i31 (i32.const -5))))
            """);
        var import = Assert.IsType<WasmFunctionType>(module.Imports[0].Type);
        Assert.True(module.IsMutableI16ArrayParameter(import, 0));
        Assert.False(module.IsMutableI16ArrayParameter(import, 1));

        using var store = Runtime.CreateStore();
        var f = store.CreateFunction(import, (_, _) => { });
        var instance = store.Instantiate(module, [f]);
        var array = Assert.IsAssignableTo<WasmGcObject>(instance.GetFunction("new")!.Call()[0].Reference);
        Assert.True(array.IsArray);
        Assert.Equal(3, store.GetArrayLength(array));
        store.SetArrayElement(array, 1, WasmValue.FromI32(66), WasmValueType.I32);
        Assert.Equal(66, store.GetArrayElement(array, 1).I32);
        Assert.Throws<WasmTrapException>(() => { store.GetArrayElement(array, 3); });

        Assert.Equal(-5, Assert.IsType<WasmI31Reference>(instance.GetFunction("i31")!.Call()[0].Reference).Value);
    }

    /// <summary>The objects of a store can give access to its functions: another store refuses them, wherever the host gives them.</summary>
    [Fact]
    public void GcObjects_OfAnotherStore_AreRefused()
    {
        var module = Compile("""
            (module
              (type $s (struct (field funcref)))
              (type $a (array (mut anyref)))
              (type $f (func (param anyref)))
              (tag $e (export "tag") (param funcref))
              (table (export "table") 1 10 anyref)
              (table (export "externs") 1 10 externref)
              (global (export "global") (mut anyref) (ref.null any))
              (func $self (export "self"))
              (elem declare func $self)
              (func (export "struct") (result anyref) (struct.new $s (ref.func $self)))
              (func (export "array") (result anyref) (array.new_default $a (i32.const 2)))
              (func (export "extern") (result externref) (extern.convert_any (struct.new $s (ref.func $self))))
              (func (export "exception") (result exnref)
                (block $handler (result exnref)
                  (try_table (catch_all_ref $handler) (throw $e (ref.func $self)))
                  (unreachable)))
              (func (export "i31") (result anyref) (ref.i31 (i32.const 100000)))
              (func (export "any") (param anyref))
              (func (export "externParameter") (param externref))
              (func (export "exn") (param exnref))
              (func (export "call") (param funcref)))
            """);
        using var storeA = Runtime.CreateStore();
        using var storeB = Runtime.CreateStore();
        var a = storeA.Instantiate(module);
        var b = storeB.Instantiate(module);
        var array = b.GetFunction("array")!.Call()[0];
        foreach (var name in (string[])["struct", "array"])
        {
            var value = a.GetFunction(name)!.Call()[0];
            var asExtern = WasmValue.FromReference(value.Reference);
            Assert.Throws<WasmTypeMismatchException>(() => b.GetFunction("any")!.Call(value));
            Assert.Throws<WasmTypeMismatchException>(() => b.GetFunction("externParameter")!.Call(asExtern));
            Assert.Throws<WasmTypeMismatchException>(() => b.GetGlobal("global")!.Set(value));
            Assert.Throws<WasmTypeMismatchException>(() => b.GetTable("table")!.Set(0, value));
            Assert.Throws<WasmTypeMismatchException>(() => b.GetTable("table")!.Grow(1, value));
            Assert.Throws<WasmTypeMismatchException>(() => b.GetTable("externs")!.Set(0, asExtern));
            Assert.Throws<WasmTypeMismatchException>(() => storeB.CreateGlobal(new WasmGlobalType(WasmValueType.AnyRef, mutable: false), value));
            Assert.Throws<WasmTypeMismatchException>(() => storeB.CreateTable(new WasmTableType(WasmValueType.AnyRef, 1, maximum: null), value));
            Assert.Throws<WasmTypeMismatchException>(() => storeB.SetArrayElement((WasmGcObject)array.Reference!, 0, value, WasmValueType.AnyRef));

            // The result of a host function
            var importing = Compile("""(module (import "env" "f" (func $f (result anyref))) (func (export "run") (drop (call $f))))""");
            var host = storeB.CreateFunction(new WasmFunctionType([], [WasmValueType.AnyRef]), (_, results) => results[0] = value);
            Assert.Throws<WasmTypeMismatchException>(() => storeB.Instantiate(importing, [host]).GetFunction("run")!.Call());

            // The store of the object accepts it
            a.GetFunction("any")!.Call(value);
            a.GetTable("externs")!.Set(0, asExtern);
        }

        Assert.Throws<WasmTypeMismatchException>(() => b.GetFunction("externParameter")!.Call(a.GetFunction("extern")!.Call()[0]));
        var exception = a.GetFunction("exception")!.Call()[0];
        Assert.Throws<WasmTypeMismatchException>(() => b.GetFunction("exn")!.Call(exception));
        a.GetFunction("exn")!.Call(exception);

        // The payload of an exception
        var function = WasmValue.FromReference(a.GetFunction("self"));
        Assert.Throws<WasmTypeMismatchException>(() => storeB.CreateException(b.GetTag("tag")!, [function]));

        var arrayA = (WasmGcObject)a.GetFunction("array")!.Call()[0].Reference!;
        Assert.Throws<WasmTrapException>(() => { storeB.GetArrayLength(arrayA); });
        Assert.Throws<WasmTrapException>(() => { storeB.GetArrayElement(arrayA, 0); });
        Assert.Throws<WasmTrapException>(() => storeB.SetArrayElement(arrayA, 0, WasmValue.FromReference(null), WasmValueType.AnyRef));

        // The i31 references are values, and the objects of the host belong to no store
        b.GetFunction("any")!.Call(a.GetFunction("i31")!.Call()[0]);
        b.GetFunction("externParameter")!.Call(WasmValue.FromReference(new WasmHostReference(new object())));
    }

    /// <summary>A host function can throw an exception of another store: it crosses the code, whose clauses cannot read its values.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void Exception_OfAnotherStore_IsNotCaughtByItsTag(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var storeA = runtime.CreateStore();
        using var storeB = runtime.CreateStore();
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (import "env" "f" (func $f))
              (tag $e (export "tag") (param i32))
              (func (export "tagged") (result i32)
                (block $handler (result i32) (try_table (catch $e $handler) (call $f)) (i32.const -1)))
              (func (export "all") (result i32)
                (block $handler (try_table (catch_all $handler) (call $f)) (return (i32.const -1)))
                (i32.const 1)))
            """));
        var a = storeA.Instantiate(module, [storeA.CreateFunction(new WasmFunctionType([], []), (_, _) => { })]);
        var exception = storeA.CreateException(a.GetTag("tag")!, [WasmValue.FromI32(5)]);
        var b = storeB.Instantiate(module, [storeB.CreateFunction(new WasmFunctionType([], []), (_, _) => throw new WasmThrowException(exception))]);
        Assert.Same(exception, Assert.Throws<WasmThrowException>(() => b.GetFunction("tagged")!.Call()).Exception);
        Assert.Equal(1, b.GetFunction("all")!.Call()[0].I32);
    }

    /// <summary>The numbers and the references of a struct are stored apart, at the same positions in the subtypes.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void GcStructs_WithVectorsAndReferences_KeepTheirFields(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var fields = string.Concat(Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? "(field i64)" : "(field anyref)"));
        var values = string.Concat(Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? $"(i64.const {i})" : $"(ref.i31 (i32.const {i}))"));
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm($$"""
            (module
              (type $base (sub (struct (field $a (mut i32)) (field $r (mut anyref)) (field $v (mut v128)) (field $b (mut i64)))))
              (type $derived (sub $base (struct (field $a (mut i32)) (field $r (mut anyref)) (field $v (mut v128)) (field $b (mut i64)) (field $r2 (mut anyref)) (field $v2 (mut v128)) (field $r3 (mut anyref)))))
              (type $large (struct {{fields}}))
              (func $create (result (ref $derived))
                (struct.new $derived (i32.const 1) (ref.i31 (i32.const 2)) (v128.const i64x2 3 4) (i64.const 5) (ref.i31 (i32.const 6)) (v128.const i64x2 7 8) (ref.i31 (i32.const 9))))
              (func $i31 (param anyref) (result i64) (i64.extend_i32_s (i31.get_s (ref.cast i31ref (local.get 0)))))
              (func $read (param $d (ref $derived)) (result i64) (local $s (ref $base)) (local $sum i64)
                (local.set $s (local.get $d))
                (local.set $sum (i64.extend_i32_s (struct.get $base $a (local.get $s))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (call $i31 (struct.get $base $r (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (i64x2.extract_lane 0 (struct.get $base $v (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (i64x2.extract_lane 1 (struct.get $base $v (local.get $s)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (struct.get $base $b (local.get $s))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (call $i31 (struct.get $derived $r2 (local.get $d)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (i64x2.extract_lane 0 (struct.get $derived $v2 (local.get $d)))))
                (local.set $sum (i64.add (i64.mul (local.get $sum) (i64.const 10)) (i64x2.extract_lane 1 (struct.get $derived $v2 (local.get $d)))))
                (i64.add (i64.mul (local.get $sum) (i64.const 10)) (call $i31 (struct.get $derived $r3 (local.get $d)))))
              (func (export "new") (result i64) (call $read (call $create)))
              (func (export "set") (result i64) (local $d (ref $derived))
                (local.set $d (call $create))
                (struct.set $base $a (local.get $d) (i32.const 9))
                (struct.set $base $r (local.get $d) (ref.i31 (i32.const 8)))
                (struct.set $base $v (local.get $d) (v128.const i64x2 7 6))
                (struct.set $base $b (local.get $d) (i64.const 5))
                (struct.set $derived $r2 (local.get $d) (ref.i31 (i32.const 4)))
                (struct.set $derived $v2 (local.get $d) (v128.const i64x2 3 2))
                (struct.set $derived $r3 (local.get $d) (ref.i31 (i32.const 1)))
                (call $read (local.get $d)))
              (func (export "large") (result i64) (local $s (ref $large))
                (local.set $s (struct.new $large {{values}}))
                (i64.add (i64.mul (i64.const 100) (struct.get $large 18 (local.get $s))) (call $i31 (struct.get $large 19 (local.get $s))))))
            """)));
        Assert.Equal(123456789, instance.GetFunction("new")!.Call()[0].I64);
        Assert.Equal(987654321, instance.GetFunction("set")!.Call()[0].I64);
        Assert.Equal(1819, instance.GetFunction("large")!.Call()[0].I64);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void GcI31_OfTheCachedValues_HaveTheirValue(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (func (export "new") (param i32) (result i31ref) (ref.i31 (local.get 0)))
              (func (export "eq") (param i32) (result i32) (ref.eq (ref.i31 (local.get 0)) (ref.i31 (local.get 0))))
              (func (export "get") (param i32) (result i32 i32) (local i31ref)
                (local.set 1 (ref.i31 (local.get 0)))
                (i31.get_s (local.get 1)) (i31.get_u (local.get 1))))
            """)));
        foreach (var value in (int[])[int.MinValue, -(1 << 30), -129, -128, -1, 0, 1, 1022, 1023, 1024, 1025, (1 << 30) - 1, 1 << 30, int.MaxValue])
        {
            var signed = value << 1 >> 1;
            var argument = WasmValue.FromI32(value);
            Assert.Equal(signed, Assert.IsType<WasmI31Reference>(instance.GetFunction("new")!.Call(argument)[0].Reference).Value);
            Assert.Equal(1, instance.GetFunction("eq")!.Call(argument)[0].I32);
            Assert.Equal([signed, value & 0x7FFF_FFFF], instance.GetFunction("get")!.Call(argument).Select(result => result.I32));
        }

        Assert.Same(instance.GetFunction("new")!.Call(WasmValue.FromI32(5))[0].Reference, instance.GetFunction("new")!.Call(WasmValue.FromI32(5))[0].Reference);
    }

    /// <summary>The arrays created from a segment, at an offset that is not aligned, for each size of element.</summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void GcArrays_InitializedFromData_HaveTheBytesOfTheSegment(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        using var store = runtime.CreateStore();
        foreach (var (type, size) in ((string, int)[])[("i8", 1), ("i16", 2), ("i32", 4), ("i64", 8), ("f32", 4), ("f64", 8), ("v128", 16)])
        {
            // The bytes of a float are read as an integer, and a vector as its two halves
            var get = type is "i8" or "i16" ? "array.get_u" : "array.get";
            var read = type switch
            {
                "i64" => "",
                "f32" => "(i64.extend_i32_u (i32.reinterpret_f32",
                "f64" => "(i64.reinterpret_f64",
                "v128" => "(i64x2.extract_lane 1",
                _ => "(i64.extend_i32_u",
            };
            var instance = store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm($$"""
                (module
                  (type $a (array (mut {{type}})))
                  (data $d "{{string.Concat(Enumerable.Range(0, 100).Select(i => $"\\{i:x2}"))}}")
                  (func (export "new") (param $i i32) (result i64)
                    {{read}} ({{get}} $a (array.new_data $a $d (i32.const 3) (i32.const 5)) (local.get $i)){{new string(')', read.Count(c => c == '('))}})
                  (func (export "init") (param $i i32) (result i64) (local $r (ref $a))
                    (local.set $r (array.new_default $a (i32.const 7)))
                    (array.init_data $a $d (local.get $r) (i32.const 1) (i32.const 3) (i32.const 5))
                    {{read}} ({{get}} $a (local.get $r) (local.get $i)){{new string(')', read.Count(c => c == '('))}}))
                """)));
            for (var i = 0; i < 5; i++)
            {
                var expected = 0L;
                var length = Math.Min(size, 8);
                for (var j = length - 1; j >= 0; j--)
                {
                    expected = (expected << 8) | (uint)(3 + ((i + 1) * size) - length + j);
                }

                Assert.Equal(expected, instance.GetFunction("new")!.Call(WasmValue.FromI32(i))[0].I64);
                Assert.Equal(expected, instance.GetFunction("init")!.Call(WasmValue.FromI32(i + 1))[0].I64);
            }

            Assert.Equal(0, instance.GetFunction("init")!.Call(WasmValue.FromI32(0))[0].I64);
            Assert.Equal(0, instance.GetFunction("init")!.Call(WasmValue.FromI32(6))[0].I64);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void LegacyExceptionHandling_IsSupported(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (tag $e (param i32))
              (tag $f)
              (func $throw (param i32) (throw $e (local.get 0)))

              ;; catch receives the values of the tag, catch_all the exceptions of the other tags
              (func (export "catch") (param i32) (result i32)
                (try (result i32)
                  (do
                    (if (local.get 0) (then (throw $f)))
                    (call $throw (i32.const 41))
                    (i32.const 0))
                  (catch $e (i32.add (i32.const 1)))
                  (catch_all (i32.const -1))))

              ;; A try without handler is a block, and a handler can branch out of its try
              (func (export "branch") (result i32)
                (block $out (result i32)
                  (try (do (nop)))
                  (try (result i32)
                    (do (throw $e (i32.const 3)))
                    (catch $e (br $out (i32.mul (i32.const 2)))))))

              ;; The rethrow of an enclosing handler throws its exception
              (func (export "rethrow") (result i32)
                (try (result i32)
                  (do
                    (try
                      (do (throw $e (i32.const 5)))
                      (catch $e
                        (drop)
                        (try (do (throw $f)) (catch_all (rethrow 1)))))
                    (i32.const 0))
                  (catch $e)))

              ;; A delegate gives the exception to the handlers of its label: the outer try, or the try that encloses the if
              (func (export "delegate") (param i32) (result i32)
                (try (result i32)
                  (do
                    (try (result i32)
                      (do
                        (if (local.get 0)
                          (then (try (do (throw $e (i32.const 7))) (delegate 2)))
                          (else (try (do (throw $e (i32.const 7))) (delegate 1))))
                        (i32.const 0))
                      (catch $e (i32.add (i32.const 100)))))
                  (catch $e (i32.add (i32.const 1000)))))

              ;; A delegate to the label of the function gives the exception to the caller
              (func $toCaller (try (do (throw $e (i32.const 9))) (delegate 0)))
              (func (export "caller") (result i32)
                (try (result i32) (do (call $toCaller) (i32.const 0)) (catch $e)))

              ;; A delegate in a handler gives the exception to the handlers that enclose the try of the handler
              (func (export "fromHandler") (result i32)
                (try (result i32)
                  (do
                    (try (result i32)
                      (do (throw $f))
                      (catch_all
                        (try (do (throw $e (i32.const 11))) (delegate 0))
                        (i32.const 0))))
                  (catch $e))))
            """));
        using var store = runtime.CreateStore();
        var instance = store.Instantiate(module);
        Assert.Equal(42, instance.GetFunction("catch")!.Call(WasmValue.FromI32(0))[0].I32);
        Assert.Equal(-1, instance.GetFunction("catch")!.Call(WasmValue.FromI32(1))[0].I32);
        Assert.Equal(6, instance.GetFunction("branch")!.Call()[0].I32);
        Assert.Equal(5, instance.GetFunction("rethrow")!.Call()[0].I32);
        Assert.Equal(1007, instance.GetFunction("delegate")!.Call(WasmValue.FromI32(1))[0].I32);
        Assert.Equal(107, instance.GetFunction("delegate")!.Call(WasmValue.FromI32(0))[0].I32);
        Assert.Equal(9, instance.GetFunction("caller")!.Call()[0].I32);
        Assert.Equal(11, instance.GetFunction("fromHandler")!.Call()[0].I32);
    }

    [Fact]
    public void LegacyExceptionHandling_ManyClausesAndNestedBlocks_AreValidatedInLinearTime()
    {
        // Copying the previous clauses for each clause would allocate 19 GB
        var clauses = CreateModule((1, [1, 0x60, 0, 0]), (3, [1, 0]), (13, [1, 0, 0]), (10, CodeSection([0, 0x06, 0x40, .. Enumerable.Repeat<byte[]>([0x07, 0], 40_000).SelectMany(bytes => bytes), 0x0B, 0x0B])));
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var module = (ManagedModule)Runtime.Compile(clauses);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 500_000_000);
        Assert.HasCount(40_000, Assert.Single(Assert.Single(module.Info.Code).Handlers).Catches);

        // 500,000 nested try without handler: searching each one in the list of the handlers takes minutes
        const int Depth = 500_000;
        var nested = CreateModule((1, [1, 0x60, 0, 0]), (3, [1, 0]), (10, CodeSection([0, .. Enumerable.Repeat<byte[]>([0x06, 0x40], Depth).SelectMany(bytes => bytes), .. Enumerable.Repeat((byte)0x0B, Depth + 1)])));
        Assert.Empty(Assert.Single(((ManagedModule)Runtime.Compile(nested)).Info.Code).Handlers);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    public void LegacyExceptionHandling_HandlersInATryWithoutHandler(int threshold)
    {
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { CompilationThreshold = threshold });
        var bytes = WasmRuntime.WatToWasm("""
            (module
              (tag $e (param i32))
              (tag $f)
              (func (export "run") (param i32) (result i32)
                (try (result i32)
                  (do
                    (try (result i32)
                      (do
                        (try (result i32)
                          (do
                            (if (local.get 0) (then (throw $f)))
                            (throw $e (i32.const 10)))
                          (catch $e (i32.add (i32.const 1)))))))
                  (catch $e)
                  (catch $f (i32.const 20))
                  (catch_all (i32.const 30)))))
            """);
        var compiled = runtime.Compile(bytes);
        foreach (var module in new[] { compiled, runtime.Compile(bytes, compiled.CreateCodeCache()) })
        {
            Assert.Equal([3, 1], Assert.Single(((ManagedModule)module).Info.Code).Handlers.Select(handler => handler.Catches.Length));
            using var store = runtime.CreateStore();
            var run = store.Instantiate(module).GetFunction("run")!;
            Assert.Equal(11, run.Call(WasmValue.FromI32(0))[0].I32);
            Assert.Equal(20, run.Call(WasmValue.FromI32(1))[0].I32);
        }
    }

    [Theory]
    [InlineData("""(module (func (rethrow 0)))""")]
    [InlineData("""(module (func (block (rethrow 0))))""")]
    [InlineData("""(module (func (try (do (rethrow 0)) (delegate 0))))""")]
    [InlineData("""(module (func (try (do) (delegate 1))))""")]
    [InlineData("""(module (tag) (func (try (do) (catch 0 (i32.const 42)))))""")]
    public void LegacyExceptionHandling_InvalidModulesAreRejected(string text)
    {
        var bytes = WasmRuntime.WatToWasm(text);
        Assert.False(Runtime.Validate(bytes));
        Assert.Throws<WasmCompileException>(() => Runtime.Compile(bytes));
    }

    [Fact]
    public void Runtime_Disposed_Throws()
    {
        var runtime = new WasmRuntime();
        runtime.Dispose();
        Assert.Throws<ObjectDisposedException>(() => runtime.Compile(WasmRuntime.WatToWasm("(module)")));
        Assert.Throws<ObjectDisposedException>(() => runtime.CreateStore());
    }

    [Fact]
    public void Values_AreComparedAndFormatted()
    {
        Assert.Equal(WasmValue.FromI32(1), WasmValue.FromI32(1));
        Assert.NotEqual(WasmValue.FromI32(1), WasmValue.FromI64(1));
        Assert.Equal(WasmValue.FromF64Bits(BitConverter.DoubleToInt64Bits(double.NaN)), WasmValue.FromF64(double.NaN));
        Assert.Equal("i32:42", WasmValue.FromI32(42).ToString());
        Assert.Equal("ref.null", WasmValue.Null.ToString());
        Assert.Equal("funcref", WasmValueType.FuncRef.ToString());
        Assert.Equal("(ref any)", new WasmValueType(WasmValueKind.Ref, WasmHeapKind.Any, Nullable: false).ToString());
        Assert.True(WasmValueType.ExnRef.IsExceptionReference);
        Assert.Equal(WasmValueKind.I64, WasmValue.Default(WasmValueType.I64).Kind);
    }

    [Fact]
    public void Telemetry_RecordsTheMetrics()
    {
        using var meterFactory = new TestMeterFactory();
        using var collector = new MetricCollector(meterFactory);
        using var runtime = new WasmRuntime(new WasmRuntimeOptions { MeterFactory = meterFactory });

        var module = runtime.Compile(WasmRuntime.WatToWasm("""
            (module
              (memory (export "memory") 1 2)
              (func (export "trap") unreachable)
              (func $f (export "recurse") (call $f))
              (func (export "loop") (loop $l (br $l))))
            """));
        Assert.Throws<WasmCompileException>(() => runtime.Compile([1, 2, 3]));
        Assert.Equal(2, collector.Count(WasmEngineTelemetry.CompileDurationName));
        Assert.Equal(1, collector.Count(WasmEngineTelemetry.CompileDurationName, WasmEngineTelemetry.ErrorTypeTagName, typeof(WasmCompileException).FullName));
        Assert.Equal(0, collector.Count(WasmEngineTelemetry.CompileDurationName, WasmEngineTelemetry.ErrorTypeTagName, tagValue: null));
        Assert.Equal(1, collector.Count(WasmEngineTelemetry.ModuleSizeName));

        var interrupt = false;
        var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (Volatile.Read(ref interrupt))
                    throw new OperationCanceledException();
            },
        });
        Assert.Equal(1, collector.Sum(WasmEngineTelemetry.ActiveStoresName));

        var instance = store.Instantiate(module);
        Assert.Throws<WasmLinkException>(() => store.Instantiate(runtime.Compile(WasmRuntime.WatToWasm("""(module (import "a" "b" (func)))""")), Array.Empty<WasmExtern>()));
        Assert.Equal(2, collector.Count(WasmEngineTelemetry.InstantiateDurationName));
        Assert.Equal(1, collector.Count(WasmEngineTelemetry.InstantiateDurationName, WasmEngineTelemetry.ErrorTypeTagName, typeof(WasmLinkException).FullName));
        Assert.Equal(0, collector.Count(WasmEngineTelemetry.InstantiateDurationName, WasmEngineTelemetry.ErrorTypeTagName, tagValue: null));
        Assert.Equal(65536, collector.Sum(WasmEngineTelemetry.MemoryUsageName));

        instance.GetMemory("memory")!.Grow(1);
        Assert.Equal(2 * 65536, collector.Sum(WasmEngineTelemetry.MemoryUsageName));

        Assert.Throws<WasmTrapException>(() => instance.GetFunction("trap")!.Call());
        Assert.Throws<WasmTrapException>(() => instance.GetFunction("recurse")!.Call());
        Assert.Equal(1, collector.Count(WasmEngineTelemetry.TrapsName, WasmEngineTelemetry.TrapKindTagName, "other"));
        Assert.Equal(1, collector.Count(WasmEngineTelemetry.TrapsName, WasmEngineTelemetry.TrapKindTagName, "stack_overflow"));

        Volatile.Write(ref interrupt, true);
        Assert.Throws<OperationCanceledException>(() => instance.GetFunction("loop")!.Call());
        Assert.Equal(1, collector.Sum(WasmEngineTelemetry.InterruptionsName));

        store.Dispose();
        Assert.Equal(0, collector.Sum(WasmEngineTelemetry.ActiveStoresName));
        Assert.Equal(0, collector.Sum(WasmEngineTelemetry.MemoryUsageName));
    }

    [Fact]
    public void Telemetry_FailedOperations_HaveAnErrorStatus()
    {
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = [WasmEngineTelemetry.SourceName],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        Assert.Throws<WasmCompileException>(() => Runtime.Compile([1, 2, 3]));
        using var store = Runtime.CreateStore();
        Assert.Throws<WasmTrapException>(() => store.Instantiate(Compile("""(module (func unreachable) (start 0))""")));
        Assert.Throws<OperationCanceledException>(() => Runtime.Compile(WasmRuntime.WatToWasm("(module (func))"), new CancellationToken(canceled: true)));

        var activities = listener.Activities.ToList();
        Assert.Equal(["wasm.compile", "wasm.compile", "wasm.instantiate", "wasm.compile"], activities.Select(activity => activity.OperationName));
        Assert.Equal(ActivityStatusCode.Error, activities[0].Status);
        Assert.Equal(typeof(WasmCompileException).FullName, activities[0].GetTagItem(WasmEngineTelemetry.ErrorTypeTagName));
        Assert.Equal(ActivityStatusCode.Unset, activities[1].Status);
        Assert.Equal(ActivityStatusCode.Error, activities[2].Status);
        Assert.Equal(typeof(WasmTrapException).FullName, activities[2].GetTagItem(WasmEngineTelemetry.ErrorTypeTagName));
        Assert.Equal(ActivityStatusCode.Error, activities[3].Status);
        Assert.Equal(typeof(OperationCanceledException).FullName, activities[3].GetTagItem(WasmEngineTelemetry.ErrorTypeTagName));
    }

    private sealed class TestSharedMemoryBlock : WasmSharedMemoryBlock
    {
        private readonly byte[] _data;
        private ulong _byteLength;

        public TestSharedMemoryBlock(ulong byteLength, ulong capacity)
            : this(GC.AllocateArray<byte>(checked((int)capacity), pinned: true), byteLength)
        {
        }

        private TestSharedMemoryBlock(byte[] data, ulong byteLength)
            : base(System.Runtime.InteropServices.Marshal.UnsafeAddrOfPinnedArrayElement(data, 0), (ulong)data.Length)
        {
            _data = data;
            _byteLength = byteLength;
        }

        public override ulong ByteLength => Volatile.Read(ref _byteLength);

        public override bool TryGrow(ulong newByteLength)
        {
            if (newByteLength > (ulong)_data.Length || newByteLength < ByteLength)
                return false;

            Volatile.Write(ref _byteLength, newByteLength);
            return true;
        }
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly List<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options.Name, options.Version, options.Tags, scope: this);
            lock (_meters)
            {
                _meters.Add(meter);
            }

            return meter;
        }

        public void Dispose()
        {
            lock (_meters)
            {
                foreach (var meter in _meters)
                {
                    meter.Dispose();
                }
            }
        }
    }

    /// <summary>Collects the measurements of the meters of a factory.</summary>
    private sealed class MetricCollector : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<(string Instrument, double Value, KeyValuePair<string, object?>[] Tags)> _measurements = [];

        public MetricCollector(IMeterFactory meterFactory)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Scope == meterFactory)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.Start();
        }

        private void Add(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            lock (_measurements)
            {
                _measurements.Add((instrument.Name, value, tags.ToArray()));
            }
        }

        private List<(string Instrument, double Value, KeyValuePair<string, object?>[] Tags)> Get(string instrument, string? tagName, object? tagValue)
        {
            lock (_measurements)
            {
                return [.. _measurements.Where(item => item.Instrument == instrument && (tagName is null || item.Tags.Any(tag => tag.Key == tagName && Equals(tag.Value, tagValue))))];
            }
        }

        public int Count(string instrument, string? tagName = null, object? tagValue = null) => Get(instrument, tagName, tagValue).Count;

        public double Sum(string instrument, string? tagName = null, object? tagValue = null) => Get(instrument, tagName, tagValue).Sum(item => item.Value);

        public void Dispose() => _listener.Dispose();
    }
}
