using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using Meziantou.Framework.WasmEngine.Components;
using Meziantou.Framework.WasmEngine.Wasi.Internal;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WasmEngine.Wasi.Tests;

public sealed class WasiComponentContextTests
{
    /// <summary>A component of WASI 0.2 that writes "Hello, WASI!" to its standard output.</summary>
    private const string HelloWorldPreview2 = """
        (component
          (import "wasi:io/error@0.2.12" (instance $error
            (export "error" (type (sub resource)))))
          (alias export $error "error" (type $error-type))
          (import "wasi:io/streams@0.2.12" (instance $streams
            (alias outer 1 $error-type (type $error))
            (export "output-stream" (type $output-stream (sub resource)))
            (type $stream-error (variant (case "last-operation-failed" (own $error)) (case "closed")))
            (export "stream-error" (type $stream-error-export (eq $stream-error)))
            (export "[method]output-stream.blocking-write-and-flush"
              (func (param "self" (borrow $output-stream)) (param "contents" (list u8)) (result (result (error $stream-error-export)))))))
          (alias export $streams "output-stream" (type $output-stream))
          (import "wasi:cli/stdout@0.2.12" (instance $stdout
            (alias outer 1 $output-stream (type $output-stream))
            (export "get-stdout" (func (result (own $output-stream))))))

          (core module $Memory (memory (export "memory") 1))
          (core instance $memory (instantiate $Memory))
          (core func $get-stdout (canon lower (func $stdout "get-stdout")))
          (core func $write (canon lower (func $streams "[method]output-stream.blocking-write-and-flush") (memory (core memory $memory "memory"))))
          (core func $drop (canon resource.drop $output-stream))
          (core module $Main
            (import "memory" "memory" (memory 1))
            (import "stdout" "get-stdout" (func $get-stdout (result i32)))
            (import "streams" "write" (func $write (param i32 i32 i32 i32)))
            (import "streams" "drop" (func $drop (param i32)))
            (data (i32.const 16) "Hello, WASI!\n")
            (func (export "run") (result i32)
              (local $stdout i32)
              (local.set $stdout (call $get-stdout))
              ;; The result of the write is at the address 0: its discriminant is 0 (ok) or 1 (error)
              (call $write (local.get $stdout) (i32.const 16) (i32.const 13) (i32.const 0))
              (call $drop (local.get $stdout))
              (i32.load8_u (i32.const 0))))
          (core instance $main (instantiate $Main
            (with "memory" (instance $memory))
            (with "stdout" (instance (export "get-stdout" (func $get-stdout))))
            (with "streams" (instance (export "write" (func $write)) (export "drop" (func $drop))))))
          (type $run-result (result))
          (func $run (result $run-result) (canon lift (core func $main "run")))
          (instance $run-instance (export "run" (func $run)))
          (export "wasi:cli/run@0.2.12" (instance $run-instance)))
        """;

    [Fact]
    public void GettingStarted()
    {
        var text = HelloWorldPreview2;

        #region WasiComponent_GettingStarted
        using var runtime = new WasmRuntime();

        // A component that exports wasi:cli/run, compiled from its binary (File.ReadAllBytes("app.wasm")) or its text
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(text));

        using var output = new MemoryStream();
        var wasi = new WasiComponentContext(new WasiOptions
        {
            Arguments = ["app.wasm"],
            StandardOutput = output,
        });

        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());
        var exitCode = WasiComponentContext.Run(instance);

        Assert.Equal(0, exitCode);
        Assert.Equal("Hello, WASI!\n", Encoding.UTF8.GetString(output.ToArray()));
        #endregion
    }

    [Theory]
    [InlineData("0.2.0")]
    [InlineData("0.2.9")]
    public void OlderMinorVersion(string version)
    {
        // A component that imports an older version of WASI 0.2 uses the interfaces of the newest one
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(HelloWorldPreview2.Replace("@0.2.12", "@" + version, StringComparison.Ordinal)));
        using var output = new MemoryStream();
        var wasi = new WasiComponentContext(new WasiOptions { StandardOutput = output });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        Assert.Equal(0, WasiComponentContext.Run(instance));
        Assert.Equal("Hello, WASI!\n", Encoding.UTF8.GetString(output.ToArray()));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void Preview2_LongSleepIsInterruptedByTheStore(bool clockThatNeverAdvances, bool exceptionOfWasi)
    {
        // The component blocks on a pollable of the monotonic clock for a minute: only the interruption action of the store
        // ends the wait sooner
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "wasi:io/poll@0.2.12" (instance $poll
                (export "pollable" (type $pollable (sub resource)))
                (export "[method]pollable.block" (func (param "self" (borrow $pollable))))))
              (alias export $poll "pollable" (type $pollable))
              (import "wasi:clocks/monotonic-clock@0.2.12" (instance $clock
                (alias outer 1 $pollable (type $pollable))
                (export "subscribe-duration" (func (param "when" u64) (result (own $pollable))))))

              (core func $subscribe (canon lower (func $clock "subscribe-duration")))
              (core func $block (canon lower (func $poll "[method]pollable.block")))
              (core func $drop (canon resource.drop $pollable))
              (core module $Main
                (import "clock" "subscribe-duration" (func $subscribe (param i64) (result i32)))
                (import "poll" "block" (func $block (param i32)))
                (import "poll" "drop" (func $drop (param i32)))
                (func (export "run") (result i32)
                  (local $pollable i32)
                  (local.set $pollable (call $subscribe (i64.const 60000000000)))
                  (call $block (local.get $pollable))
                  (call $drop (local.get $pollable))
                  (i32.const 0)))
              (core instance $main (instantiate $Main
                (with "clock" (instance (export "subscribe-duration" (func $subscribe))))
                (with "poll" (instance (export "block" (func $block)) (export "drop" (func $drop))))))
              (type $run-result (result))
              (func $run (result $run-result) (canon lift (core func $main "run")))
              (instance $run-instance (export "run" (func $run)))
              (export "wasi:cli/run@0.2.12" (instance $run-instance)))
            """));

        var wasi = new WasiComponentContext(new WasiOptions { TimeProvider = clockThatNeverAdvances ? new FakeTimeProvider() : TimeProvider.System });
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        using var store = runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => WasiContextTests.ThrowIfInterrupted(exceptionOfWasi, cancellation.Token) });
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        var stopwatch = Stopwatch.StartNew();
        if (exceptionOfWasi)
        {
            Assert.Throws<IOException>(() => WasiComponentContext.Run(instance));
        }
        else
        {
            Assert.Throws<OperationCanceledException>(() => WasiComponentContext.Run(instance));
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task StandardInput_AComponentWaitsForTheBytes()
    {
        var pipe = new Pipe();
        using var input = pipe.Reader.AsStream();
        var options = new WasiOptions { StandardInput = input };
        foreach (var function in new[] { "streams#[method]input-stream.blocking-read", "poll#[method]pollable.block", "poll#poll" })
        {
            var stop = false;
            using var interrupted = new WasiComponentHarness(options, () => ThrowIfStopped(stop));
            var stream = interrupted.Get("stdin#get-stdin");
            var pollable = interrupted.Get("streams#[method]input-stream.subscribe", stream);
            Assert.False(interrupted.Get("poll#[method]pollable.ready", pollable).AsBool());

            // A read that does not block has no byte yet, and is not the end of the stream
            Assert.Empty(interrupted.Get("streams#[method]input-stream.read", stream, ComponentValue.FromU64(10)).AsBytes());
            ComponentValue[] arguments = function switch
            {
                "poll#poll" => [ComponentValue.FromList([pollable])],
                "poll#[method]pollable.block" => [pollable],
                _ => [stream, ComponentValue.FromU64(10)],
            };
            stop = true;
            Assert.Throws<IOException>(() => interrupted.Call(function, arguments));
        }

        // The same stream for WASI 0.3: the read of the component ends with the store, and its bytes are for the next one
        var stopReader = false;
        using (var interrupted = new WasiComponentHarness(options, () => ThrowIfStopped(stopReader)))
        {
            var reader = interrupted.Get("stdin3#read-via-stream").AsRecord()[0].AsStreamReader();
            stopReader = true;
            Assert.Throws<IOException>(() => interrupted.Instance.Run(() => reader.ReadAsync(new byte[10]).AsTask()));
        }

        await pipe.Writer.WriteAsync("hello world"u8.ToArray());
        using (var first = new WasiComponentHarness(options))
        {
            var stream = first.Get("stdin#get-stdin");
            var pollable = first.Get("streams#[method]input-stream.subscribe", stream);
            var deadline = first.Get("clock#subscribe-duration", ComponentValue.FromU64(3_600_000_000_000));
            Assert.Equal([1u], first.Get("poll#poll", ComponentValue.FromList([deadline, pollable])).AsList().Select(index => index.AsU32()));
            Assert.True(first.Get("poll#[method]pollable.ready", pollable).AsBool());
            Assert.Equal("hello", Encoding.ASCII.GetString(first.Get("streams#[method]input-stream.read", stream, ComponentValue.FromU64(5)).AsBytes()));
        }

        // A component that reads a part of the bytes and drops the stream leaves the other ones
        using (var second = new WasiComponentHarness(options))
        {
            var reader = second.Get("stdin3#read-via-stream").AsRecord()[0].AsStreamReader();
            var buffer = new byte[3];
            Assert.Equal(3, second.Instance.Run(() => reader.ReadAsync(buffer).AsTask()));
            Assert.Equal(" wo", Encoding.ASCII.GetString(buffer));
            second.Instance.Run(() =>
            {
                reader.Dispose();
                return Task.FromResult(0);
            });
        }

        await pipe.Writer.CompleteAsync();
        using var third = new WasiComponentHarness(options);
        var remaining = third.Get("stdin3#read-via-stream").AsRecord()[0].AsStreamReader();
        Assert.Equal("rld", Encoding.ASCII.GetString(third.Instance.Run(() => WasiComponentHarness.ReadToEndAsync(remaining))));

        static void ThrowIfStopped(bool stopped)
        {
            if (stopped)
                throw new IOException("The component is stopped");
        }
    }

    [Fact]
    public void Preview2_TheZeroesAreLimited()
    {
        using var output = new MemoryStream();
        using var harness = new WasiComponentHarness(new WasiOptions { StandardOutput = output });
        var stream = harness.Get("stdout#get-stdout");
        harness.Get("streams#[method]output-stream.write-zeroes", stream, ComponentValue.FromU64(1000));
        Assert.Equal(1000, output.Length);
        Assert.Throws<WasmTrapException>(() => harness.Call("streams#[method]output-stream.write-zeroes", stream, ComponentValue.FromU64(ulong.MaxValue)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preview2_AnOutputStreamCanBeDroppedAfterItsDescriptor(bool host)
    {
        using var directory = TemporaryDirectory.Create();
        WasiFileSystem files = host ? new WasiHostFileSystem(directory.FullPath) : new WasiInMemoryFileSystem();
        using var harness = new WasiComponentHarness(new WasiOptions { PreopenedDirectories = [new WasiPreopenedDirectory("/", files)] });
        var root = harness.Get("preopens#get-directories").AsList()[0].AsRecord()[0];
        var descriptor = harness.Get(
            "files#[method]descriptor.open-at",
            root,
            ComponentValue.FromFlags([]),
            WasiComponentHarness.Text("a.txt"),
            ComponentValue.FromFlags(["create"]),
            ComponentValue.FromFlags(["read", "write"]));
        var stream = harness.Get("files#[method]descriptor.write-via-stream", descriptor, ComponentValue.FromU64(0));
        harness.Get("streams#[method]output-stream.write", stream, WasiComponentHarness.Bytes("hello"));
        harness.Drop("descriptor", descriptor);
        harness.Drop("output-stream", stream);
        Assert.Equal(5UL, files.GetStat("a.txt")!.Value.Size);
    }

    [Fact]
    public void StandardOutputDiscarded()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(HelloWorldPreview2));
        var wasi = new WasiComponentContext();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        Assert.Equal(0, WasiComponentContext.Run(instance));
    }

    [Fact]
    public void Preview3_ArgumentsAndExit()
    {
        // run is an asynchronous function of WASI 0.3, lifted with the synchronous ABI: it exits with the number of arguments
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "wasi:cli/environment@0.3.2" (instance $environment
                (export "get-arguments" (func (result (list string))))))
              (import "wasi:cli/exit@0.3.2" (instance $exit
                (export "exit-with-code" (func (param "status-code" u8)))))
              (core module $Memory
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  (local.set $pointer (i32.and (i32.add (global.get $heap) (i32.const 7)) (i32.const -8)))
                  (global.set $heap (i32.add (local.get $pointer) (local.get 3)))
                  (local.get $pointer)))
              (core instance $memory (instantiate $Memory))
              (core func $get-arguments (canon lower (func $environment "get-arguments") (memory (core memory $memory "memory")) (realloc (core func $memory "realloc"))))
              (core func $exit (canon lower (func $exit "exit-with-code")))
              (core module $Main
                (import "memory" "memory" (memory 1))
                (import "host" "get-arguments" (func $get-arguments (param i32)))
                (import "host" "exit" (func $exit (param i32)))
                (func (export "run") (result i32)
                  (call $get-arguments (i32.const 0))
                  (call $exit (i32.load (i32.const 4)))
                  unreachable))
              (core instance $main (instantiate $Main
                (with "memory" (instance $memory))
                (with "host" (instance (export "get-arguments" (func $get-arguments)) (export "exit" (func $exit))))))
              (type $run-result (result))
              (func $run async (result $run-result) (canon lift (core func $main "run")))
              (instance $run-instance (export "run" (func $run)))
              (export "wasi:cli/run@0.3.2" (instance $run-instance)))
            """));

        var wasi = new WasiComponentContext(new WasiOptions { Arguments = ["app.wasm", "a", "b"] });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        Assert.Equal(3, WasiComponentContext.Run(instance));
    }

    [Fact]
    public void Preview3_WriteViaStream()
    {
        // The component writes to its standard output through a stream<u8>, which the host copies to the .NET stream
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "wasi:cli/stdout@0.3.2" (instance $stdout
                (type $error-code (enum "io" "illegal-byte-sequence" "pipe"))
                (export "error-code" (type $error-code-export (eq $error-code)))
                (export "write-via-stream" (func (param "data" (stream u8)) (result (future (result (error $error-code-export))))))))
              (alias export $stdout "error-code" (type $error-code))
              (type $status (result (error $error-code)))
              (type $bytes (stream u8))
              (type $done (future $status))
              (core module $Memory (memory (export "memory") 1))
              (core instance $memory (instantiate $Memory))
              (core func $write-via-stream (canon lower (func $stdout "write-via-stream")))
              (core func $stream-new (canon stream.new $bytes))
              (core func $stream-write (canon stream.write $bytes (memory (core memory $memory "memory"))))
              (core func $stream-drop (canon stream.drop-writable $bytes))
              (core func $future-drop (canon future.drop-readable $done))
              (core module $Main
                (import "memory" "memory" (memory 1))
                (import "host" "write-via-stream" (func $write-via-stream (param i32) (result i32)))
                (import "host" "stream.new" (func $stream-new (result i64)))
                (import "host" "stream.write" (func $stream-write (param i32 i32 i32) (result i32)))
                (import "host" "stream.drop-writable" (func $stream-drop (param i32)))
                (import "host" "future.drop-readable" (func $future-drop (param i32)))
                (data (i32.const 16) "Hello, WASI 0.3!\n")
                (func (export "run") (result i32)
                  (local $ends i64)
                  (local $writable i32)
                  (local $future i32)
                  (local.set $ends (call $stream-new))
                  (local.set $writable (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))))
                  (local.set $future (call $write-via-stream (i32.wrap_i64 (local.get $ends))))
                  ;; The write blocks until the host reads the 17 bytes: the result is COMPLETED (0) and the count
                  (if (i32.ne (call $stream-write (local.get $writable) (i32.const 16) (i32.const 17)) (i32.const 0x110))
                    (then unreachable))
                  (call $stream-drop (local.get $writable))
                  (call $future-drop (local.get $future))
                  (i32.const 0)))
              (core instance $main (instantiate $Main
                (with "memory" (instance $memory))
                (with "host" (instance
                  (export "write-via-stream" (func $write-via-stream))
                  (export "stream.new" (func $stream-new))
                  (export "stream.write" (func $stream-write))
                  (export "stream.drop-writable" (func $stream-drop))
                  (export "future.drop-readable" (func $future-drop))))))
              (type $run-result (result))
              (func $run async (result $run-result) (canon lift (core func $main "run")))
              (instance $run-instance (export "run" (func $run)))
              (export "wasi:cli/run@0.3.2" (instance $run-instance)))
            """));

        using var output = new MemoryStream();
        var wasi = new WasiComponentContext(new WasiOptions { StandardOutput = output });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        Assert.Equal(0, WasiComponentContext.Run(instance));
        Assert.Equal("Hello, WASI 0.3!\n", Encoding.UTF8.GetString(output.ToArray()));
    }

    /// <summary>A component that stats "a.txt" in its preopened directory, and exits with the size of the file.</summary>
    private static int RunStatComponent(string version, bool isAsync, string secondsType)
    {
        var asyncKeyword = isAsync ? "async" : "";
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm($$"""
            (component
              (import "wasi:filesystem/types@{{version}}" (instance $types
                (export "descriptor" (type $descriptor (sub resource)))
                (type $instant (record (field "seconds" {{secondsType}}) (field "nanoseconds" u32)))
                (export "instant" (type $instant-export (eq $instant)))
                (type $descriptor-type (variant (case "block-device") (case "character-device") (case "directory") (case "fifo") (case "symbolic-link") (case "regular-file") (case "socket") (case "other" (option string))))
                (export "descriptor-type" (type $descriptor-type-export (eq $descriptor-type)))
                (type $stat (record (field "type" $descriptor-type-export) (field "link-count" u64) (field "size" u64)
                  (field "data-access-timestamp" (option $instant-export)) (field "data-modification-timestamp" (option $instant-export)) (field "status-change-timestamp" (option $instant-export))))
                (export "descriptor-stat" (type $stat-export (eq $stat)))
                (type $path-flags (flags "symlink-follow"))
                (export "path-flags" (type $path-flags-export (eq $path-flags)))
                (type $error-code (variant (case "access") (case "no-entry") (case "other" (option string))))
                (export "error-code" (type $error-code-export (eq $error-code)))
                (export "[method]descriptor.stat-at" (func {{asyncKeyword}} (param "self" (borrow $descriptor)) (param "path-flags" $path-flags-export) (param "path" string) (result (result $stat-export (error $error-code-export)))))))
              (alias export $types "descriptor" (type $descriptor))
              (import "wasi:filesystem/preopens@{{version}}" (instance $preopens
                (alias outer 1 $descriptor (type $descriptor))
                (export "get-directories" (func (result (list (tuple (own $descriptor) string)))))))
              (import "wasi:cli/exit@{{version}}" (instance $exit
                (export "exit-with-code" (func (param "status-code" u8)))))
              (core module $Memory
                (memory (export "memory") 1)
                (global $heap (mut i32) (i32.const 1024))
                (func (export "realloc") (param i32 i32 i32 i32) (result i32)
                  (local $pointer i32)
                  (local.set $pointer (i32.and (i32.add (global.get $heap) (i32.const 7)) (i32.const -8)))
                  (global.set $heap (i32.add (local.get $pointer) (local.get 3)))
                  (local.get $pointer)))
              (core instance $memory (instantiate $Memory))
              (core func $get-directories (canon lower (func $preopens "get-directories") (memory (core memory $memory "memory")) (realloc (core func $memory "realloc"))))
              (core func $stat-at (canon lower (func $types "[method]descriptor.stat-at") (memory (core memory $memory "memory")) (realloc (core func $memory "realloc"))))
              (core func $exit (canon lower (func $exit "exit-with-code")))
              (core module $Main
                (import "memory" "memory" (memory 1))
                (import "host" "get-directories" (func $get-directories (param i32)))
                (import "host" "stat-at" (func $stat-at (param i32 i32 i32 i32 i32)))
                (import "host" "exit" (func $exit (param i32)))
                (data (i32.const 100) "a.txt")
                (func (export "run") (result i32)
                  ;; The list of the directories is at 0: its first element is the handle of the descriptor and the name
                  (call $get-directories (i32.const 0))
                  ;; The result of stat-at is at 200: the discriminant, then the record (the size is at offset 24 of the record)
                  (call $stat-at (i32.load (i32.load (i32.const 0))) (i32.const 0) (i32.const 100) (i32.const 5) (i32.const 200))
                  (if (i32.load8_u (i32.const 200)) (then unreachable))
                  (call $exit (i32.wrap_i64 (i64.load (i32.const 232))))
                  unreachable))
              (core instance $main (instantiate $Main
                (with "memory" (instance $memory))
                (with "host" (instance (export "get-directories" (func $get-directories)) (export "stat-at" (func $stat-at)) (export "exit" (func $exit))))))
              (type $run-result (result))
              (func $run {{asyncKeyword}} (result $run-result) (canon lift (core func $main "run")))
              (instance $run-instance (export "run" (func $run)))
              (export "wasi:cli/run@{{version}}" (instance $run-instance)))
            """));

        var fileSystem = new WasiInMemoryFileSystem();
        fileSystem.AddFile("a.txt", "hello"u8.ToArray());
        var wasi = new WasiComponentContext(new WasiOptions { PreopenedDirectories = [new WasiPreopenedDirectory("/", fileSystem)] });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());
        return WasiComponentContext.Run(instance);
    }

    [Fact]
    public void Preview3_FileSystem() => Assert.Equal(5, RunStatComponent("0.3.2", isAsync: true, secondsType: "s64"));

    [Fact]
    public void Preview2_FileSystem() => Assert.Equal(5, RunStatComponent("0.2.12", isAsync: false, secondsType: "u64"));

    [Fact]
    public void Run_WithoutRunExport()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("(component)"));
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, new WasiComponentContext().DefineImports());

        Assert.Throws<InvalidOperationException>(() => WasiComponentContext.Run(instance));
    }

    [Fact]
    public void DefineImports_Interfaces()
    {
        var imports = new WasiComponentContext().DefineImports(new ComponentImports());

        Assert.Contains("wasi:cli/stdout@0.2.12", imports.Names);
        Assert.Contains("wasi:cli/stdout@0.3.2", imports.Names);
        Assert.Contains("wasi:filesystem/types@0.3.2", imports.Names);
        Assert.Contains("wasi:io/streams@0.2.12", imports.Names);
    }

    [Fact]
    public void InvalidEnvironmentVariable()
    {
        Assert.Throws<ArgumentException>(() => new WasiComponentContext(new WasiOptions { EnvironmentVariables = { ["a=b"] = "c" } }));
    }

    // ------------------------------------------------------------------------------------------------------------
    // wasi:sockets
    // ------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task HostNetwork_ChecksTheAddresses()
    {
        #region WasiNetwork_HostNetwork
        // The component can only use the loopback addresses (the services of this machine), and cannot look up names
        var network = new WasiHostNetwork(new WasiHostNetworkOptions
        {
            AddressCheck = WasiHostNetworkOptions.AllowLoopback,
            AllowNameLookup = false,
            AllowUdp = false,
        });

        var wasi = new WasiComponentContext(new WasiOptions { Network = network });
        #endregion

        Assert.NotNull(wasi);
        using var socket = network.CreateTcpSocket(AddressFamily.InterNetwork);
        Assert.Equal(SocketError.AccessDenied, Assert.Throws<SocketException>(() => socket.Bind(new IPEndPoint(IPAddress.Any, 0))).SocketErrorCode);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Assert.Equal(IPAddress.Loopback, socket.LocalEndPoint!.Address);
        Assert.NotEqual(0, socket.LocalEndPoint.Port);

        using var client = network.CreateTcpSocket(AddressFamily.InterNetwork);
        var outside = await Assert.ThrowsAsync<SocketException>(async () => await client.ConnectAsync(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 80), CancellationToken.None));
        Assert.Equal(SocketError.AccessDenied, outside.SocketErrorCode);
        Assert.Equal(SocketError.AccessDenied, Assert.Throws<SocketException>(() => network.CreateUdpSocket(AddressFamily.InterNetwork)).SocketErrorCode);
        var lookup = await Assert.ThrowsAsync<SocketException>(async () => await network.ResolveAddressesAsync("localhost", CancellationToken.None));
        Assert.Equal(SocketError.AccessDenied, lookup.SocketErrorCode);

        // Without a check, every address is denied
        var denied = new WasiHostNetwork(new WasiHostNetworkOptions());
        using var deniedSocket = denied.CreateTcpSocket(AddressFamily.InterNetwork);
        Assert.Equal(SocketError.AccessDenied, Assert.Throws<SocketException>(() => deniedSocket.Bind(new IPEndPoint(IPAddress.Loopback, 0))).SocketErrorCode);
    }

    [Fact]
    public async Task InMemoryNetwork_ConnectsTheHostAndTheComponents()
    {
        #region WasiNetwork_InMemoryNetwork
        // A network inside the process: the host listens and connects next to the components, without the network of the machine
        var network = new WasiInMemoryNetwork();
        using var listener = network.Listen(new IPEndPoint(IPAddress.Loopback, 8080));

        await using var client = await network.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 8080));
        await using var server = await listener.AcceptAsync();
        await client.WriteAsync("ping"u8.ToArray());

        var buffer = new byte[4];
        await server.ReadExactlyAsync(buffer);
        Assert.Equal("ping", Encoding.ASCII.GetString(buffer));

        var wasi = new WasiComponentContext(new WasiOptions { Network = network });
        #endregion

        Assert.NotNull(wasi);

        // The port is in use, the other addresses are not addresses of the network, and no socket listens on 8081
        Assert.Equal(SocketError.AddressAlreadyInUse, Assert.Throws<SocketException>(() => network.Listen(new IPEndPoint(IPAddress.Any, 8080))).SocketErrorCode);
        Assert.Equal(SocketError.AddressNotAvailable, Assert.Throws<SocketException>(() => network.Listen(new IPEndPoint(IPAddress.Parse("192.0.2.1"), 80))).SocketErrorCode);
        Assert.Equal(SocketError.ConnectionRefused, (await Assert.ThrowsAsync<SocketException>(async () => await network.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 8081)))).SocketErrorCode);

        // The end of the data, after the peer shuts down its side
        client.Dispose();
        Assert.Equal(0, await server.ReadAsync(buffer));
    }

    [Fact]
    public async Task Sockets_DisposingTheStoreClosesASocketWhoseSendWaitsForThePeer()
    {
        // The component connects to the host and sends 64 KiB: the network holds them, and the send waits for the host to
        // read them, which it does not do before the store is disposed
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("""
            (component
              (import "wasi:sockets/types@0.3.2" (instance $types
                (export "tcp-socket" (type $tcp-socket (sub resource)))
                (type $error-code (variant (case "access-denied") (case "invalid-state") (case "connection-refused")))
                (export "error-code" (type $error-code-export (eq $error-code)))
                (type $family (enum "ipv4" "ipv6"))
                (export "ip-address-family" (type $family-export (eq $family)))
                (type $ipv4-socket-address (record (field "port" u16) (field "address" (tuple u8 u8 u8 u8))))
                (export "ipv4-socket-address" (type $ipv4-socket-address-export (eq $ipv4-socket-address)))
                (type $ipv6-socket-address (record (field "port" u16) (field "flow-info" u32) (field "address" (tuple u16 u16 u16 u16 u16 u16 u16 u16)) (field "scope-id" u32)))
                (export "ipv6-socket-address" (type $ipv6-socket-address-export (eq $ipv6-socket-address)))
                (type $ip-socket-address (variant (case "ipv4" $ipv4-socket-address-export) (case "ipv6" $ipv6-socket-address-export)))
                (export "ip-socket-address" (type $ip-socket-address-export (eq $ip-socket-address)))
                (export "[static]tcp-socket.create" (func (param "address-family" $family-export) (result (result (own $tcp-socket) (error $error-code-export)))))
                (export "[method]tcp-socket.connect" (func async (param "self" (borrow $tcp-socket)) (param "remote-address" $ip-socket-address-export) (result (result (error $error-code-export)))))
                (export "[method]tcp-socket.send" (func (param "self" (borrow $tcp-socket)) (param "data" (stream u8)) (result (future (result (error $error-code-export))))))))
              (alias export $types "tcp-socket" (type $tcp-socket))
              (type $bytes (stream u8))
              (core module $Memory (memory (export "memory") 2))
              (core instance $memory (instantiate $Memory))
              (core func $create (canon lower (func $types "[static]tcp-socket.create") (memory (core memory $memory "memory"))))
              (core func $connect (canon lower (func $types "[method]tcp-socket.connect") (memory (core memory $memory "memory"))))
              (core func $send (canon lower (func $types "[method]tcp-socket.send")))
              (core func $stream-new (canon stream.new $bytes))
              (core func $stream-write (canon stream.write $bytes (memory (core memory $memory "memory"))))
              (core module $Main
                (import "memory" "memory" (memory 2))
                (import "host" "create" (func $create (param i32 i32)))
                (import "host" "connect" (func $connect (param i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32 i32)))
                (import "host" "send" (func $send (param i32 i32) (result i32)))
                (import "host" "stream.new" (func $stream-new (result i64)))
                (import "host" "stream.write" (func $stream-write (param i32 i32 i32) (result i32)))
                (func (export "run") (result i32)
                  (local $socket i32)
                  (local $ends i64)
                  (local $writable i32)
                  (local $written i32)
                  (local $result i32)
                  ;; The result of create is at 0: ok (0) and the handle of the socket at 4
                  (call $create (i32.const 0) (i32.const 0))
                  (if (i32.load8_u (i32.const 0)) (then unreachable))
                  (local.set $socket (i32.load (i32.const 4)))
                  ;; Connect to 127.0.0.1:8080 (the case ipv4, and the unused slots of the case ipv6): the result is at 16
                  (call $connect (local.get $socket)
                    (i32.const 0) (i32.const 8080) (i32.const 127) (i32.const 0) (i32.const 0) (i32.const 1)
                    (i32.const 0) (i32.const 0) (i32.const 0) (i32.const 0) (i32.const 0) (i32.const 0)
                    (i32.const 16))
                  (if (i32.load8_u (i32.const 16)) (then unreachable))
                  (local.set $ends (call $stream-new))
                  (local.set $writable (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))))
                  (drop (call $send (local.get $socket) (i32.wrap_i64 (local.get $ends))))
                  ;; 64 KiB at 65536: each write completes when the host takes the bytes
                  (block $done
                    (loop $write
                      (br_if $done (i32.ge_u (local.get $written) (i32.const 65536)))
                      (local.set $result (call $stream-write (local.get $writable) (i32.add (i32.const 65536) (local.get $written)) (i32.sub (i32.const 65536) (local.get $written))))
                      (if (i32.and (local.get $result) (i32.const 0xf)) (then unreachable))
                      (local.set $written (i32.add (local.get $written) (i32.shr_u (local.get $result) (i32.const 4))))
                      (br $write)))
                  (i32.const 0)))
              (core instance $main (instantiate $Main
                (with "memory" (instance $memory))
                (with "host" (instance
                  (export "create" (func $create))
                  (export "connect" (func $connect))
                  (export "send" (func $send))
                  (export "stream.new" (func $stream-new))
                  (export "stream.write" (func $stream-write))))))
              (type $run-result (result))
              (func $run async (result $run-result) (canon lift (core func $main "run")))
              (instance $run-instance (export "run" (func $run)))
              (export "wasi:cli/run@0.3.2" (instance $run-instance)))
            """));

        var network = new WasiInMemoryNetwork();
        using var listener = network.Listen(new IPEndPoint(IPAddress.Loopback, 8080));
        var wasi = new WasiComponentContext(new WasiOptions { Network = network });
        var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());
        Assert.Equal(0, WasiComponentContext.Run(instance));
        await using var server = await listener.AcceptAsync();

        // Once the store is disposed, the socket of the component is closed: the host reads the data, and then the end of
        // the connection, instead of waiting for the rest of a send that does not continue
        store.Dispose();
        var buffer = new byte[4096];
        var total = 0;
        int read;
        while ((read = await server.ReadAsync(buffer).AsTask().WaitAsync(TimeSpan.FromSeconds(30))) > 0)
        {
            total += read;
        }

        Assert.Equal(65536, total);
    }

    [Theory]
    [InlineData("::1%7", "::1")]
    [InlineData("::%1", "::")]
    [InlineData("2001:db8::1%3", "2001:db8::1")]
    [InlineData("::ffff:127.0.0.1", "127.0.0.1")]
    [InlineData("::ffff:127.0.0.1%4", "127.0.0.1")]
    [InlineData("::ffff:0.0.0.0%4", "0.0.0.0")]
    [InlineData("fe80::1%3", "fe80::1%3")]
    [InlineData("ff02::1%3", "ff02::1%3")]
    [InlineData("127.0.0.1", "127.0.0.1")]
    public void Addresses_TheUnusedScopeIsRemoved(string address, string expected)
    {
        var normalized = WasiAddresses.Normalize(IPAddress.Parse(address));
        Assert.Equal(IPAddress.Parse(expected), normalized);
        Assert.Equal(expected is "::" or "0.0.0.0", WasiAddresses.IsUnspecified(normalized));
        Assert.Equal(expected is "::1" or "127.0.0.1", IPAddress.IsLoopback(normalized));
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("100.63.255.255", true)]
    [InlineData("100.64.0.1", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("10.1.2.3", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("172.15.0.1", true)]
    [InlineData("172.31.0.1", false)]
    [InlineData("192.168.1.1", false)]
    [InlineData("198.19.0.1", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("255.255.255.255", false)]
    [InlineData("2606:4700::1111", true)]
    [InlineData("::", false)]
    [InlineData("::1", false)]
    [InlineData("::1%7", false)]
    [InlineData("::127.0.0.1", false)]
    [InlineData("::ffff:127.0.0.1", false)]
    [InlineData("::ffff:8.8.8.8", true)]
    [InlineData("64:ff9b::7f00:1", false)]
    [InlineData("64:ff9b::808:808", true)]
    [InlineData("64:ff9b:1::1", false)]
    [InlineData("2002:7f00:1::", false)]
    [InlineData("2001::1", false)]
    [InlineData("2001:db8::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("fd12:3456::1", false)]
    [InlineData("fe80::1%2", false)]
    [InlineData("ff02::1", false)]
    public void HostNetwork_AllowPublicAddresses(string address, bool expected) => Assert.Equal(expected, WasiHostNetworkOptions.AllowPublicAddresses(new IPEndPoint(IPAddress.Parse(address), 443), WasiSocketAddressUse.TcpConnect));

    [Fact]
    public void HostNetwork_AScopeIdDoesNotHideALoopbackAddress()
    {
        // The rules deny the loopback addresses: the component writes them with a scope id, which .NET compares
        var checkedAddresses = new ConcurrentQueue<IPAddress>();
        using var harness = new WasiComponentHarness(new WasiOptions
        {
            Network = new WasiHostNetwork(new WasiHostNetworkOptions
            {
                AddressCheck = (endPoint, use) =>
                {
                    checkedAddresses.Enqueue(endPoint.Address);
                    return !IPAddress.IsLoopback(endPoint.Address);
                },
            }),
        });

        var socket = harness.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetworkV6));
        Assert.Equal("access-denied", harness.GetError("sockets#[method]tcp-socket.connect", socket, WasiComponentHarness.Address("[::1%7]:80")));
        Assert.Equal(IPAddress.IPv6Loopback, Assert.Single(checkedAddresses));

        socket = harness.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetworkV6));
        Assert.Equal("invalid-argument", harness.GetError("sockets#[method]tcp-socket.connect", socket, WasiComponentHarness.Address("[::%1]:80")));
        Assert.Equal("invalid-argument", harness.GetError("sockets#[method]tcp-socket.connect", socket, WasiComponentHarness.Address("[::ffff:127.0.0.1%1]:80")));
        Assert.Equal("access-denied", harness.GetError("sockets#[method]tcp-socket.bind", socket, WasiComponentHarness.Address("[::1%7]:0")));
    }

    [Fact]
    public async Task HostNetwork_ChecksTheAcceptedConnectionsAndTheReceivedDatagrams()
    {
        var allowedPort = 0;
        var network = new WasiHostNetwork(new WasiHostNetworkOptions
        {
            AddressCheck = (endPoint, use) => use is not (WasiSocketAddressUse.TcpAccept or WasiSocketAddressUse.UdpIncomingDatagram) || endPoint.Port == Volatile.Read(ref allowedPort),
        });

        using var listener = network.CreateTcpSocket(AddressFamily.InterNetwork);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(10);
        using var denied = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        await denied.ConnectAsync(listener.LocalEndPoint!);
        using var allowed = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        allowed.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Volatile.Write(ref allowedPort, ((IPEndPoint)allowed.LocalEndPoint!).Port);
        await allowed.ConnectAsync(listener.LocalEndPoint!);

        // The connection that is not allowed is closed, and the next one is accepted
        using var accepted = await listener.AcceptAsync(CancellationToken.None);
        Assert.Equal(allowed.LocalEndPoint, accepted.RemoteEndPoint);
        var buffer = new byte[100];
        Assert.Equal(0, await ReceiveOrResetAsync(denied, buffer));

        using var receiver = network.CreateUdpSocket(AddressFamily.InterNetwork);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var other = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        await other.SendToAsync("denied"u8.ToArray(), receiver.LocalEndPoint!);
        using var peer = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        peer.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        Volatile.Write(ref allowedPort, ((IPEndPoint)peer.LocalEndPoint!).Port);
        await peer.SendToAsync("allowed"u8.ToArray(), receiver.LocalEndPoint!);
        var (length, _) = await receiver.ReceiveFromAsync(buffer, CancellationToken.None);
        Assert.Equal("allowed", Encoding.ASCII.GetString(buffer, 0, length));

        static async Task<int> ReceiveOrResetAsync(Socket socket, byte[] buffer)
        {
            try
            {
                return await socket.ReceiveAsync(buffer);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                return 0;
            }
        }
    }

    [Fact]
    public async Task HostNetwork_AUdpSocketThatIsNotBoundCanSendToAnAllowedAddress()
    {
        var network = new WasiHostNetwork(new WasiHostNetworkOptions { AddressCheck = WasiHostNetworkOptions.AllowLoopback });
        using var receiver = network.CreateUdpSocket(AddressFamily.InterNetwork);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));

        using var sender = network.CreateUdpSocket(AddressFamily.InterNetwork);
        Assert.Equal(SocketError.AccessDenied, (await Assert.ThrowsAsync<SocketException>(async () => await sender.SendToAsync(new byte[1], new IPEndPoint(IPAddress.Parse("192.0.2.1"), 80), CancellationToken.None))).SocketErrorCode);
        await sender.SendToAsync("hello"u8.ToArray(), receiver.LocalEndPoint!, CancellationToken.None);
        var buffer = new byte[100];
        var (length, source) = await receiver.ReceiveFromAsync(buffer, CancellationToken.None);
        Assert.Equal("hello", Encoding.ASCII.GetString(buffer, 0, length));
        Assert.Equal(sender.LocalEndPoint!.Port, source.Port);

        using var connected = network.CreateUdpSocket(AddressFamily.InterNetwork);
        connected.Connect(receiver.LocalEndPoint!);
        Assert.NotNull(connected.LocalEndPoint);

        // A bind that the component asks for is checked
        using var bound = network.CreateUdpSocket(AddressFamily.InterNetwork);
        Assert.Equal(SocketError.AccessDenied, Assert.Throws<SocketException>(() => bound.Bind(new IPEndPoint(IPAddress.Any, 0))).SocketErrorCode);
    }

    [Fact]
    public void HostNetwork_TheBuffersOfTheSocketsAreLimited()
    {
        using var harness = new WasiComponentHarness(new WasiOptions { Network = new WasiHostNetwork(new WasiHostNetworkOptions { AddressCheck = WasiHostNetworkOptions.AllowLoopback }) });
        var socket = harness.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
        harness.Get("sockets#[method]tcp-socket.set-receive-buffer-size", socket, ComponentValue.FromU64(ulong.MaxValue));
        var size = harness.Get("sockets#[method]tcp-socket.get-receive-buffer-size", socket).AsU64();
        Assert.True(size is > 0 and <= WasiHostNetwork.MaxSocketBufferSize, "The size is " + size);

        var network = new WasiHostNetwork(new WasiHostNetworkOptions());
        using var tcp = network.CreateTcpSocket(AddressFamily.InterNetwork);
        using var udp = network.CreateUdpSocket(AddressFamily.InterNetwork);
        tcp.SendBufferSize = int.MaxValue;
        udp.SendBufferSize = int.MaxValue;
        udp.ReceiveBufferSize = int.MaxValue;
        Assert.True(tcp.SendBufferSize <= WasiHostNetwork.MaxSocketBufferSize);
        Assert.True(udp.SendBufferSize <= WasiHostNetwork.MaxSocketBufferSize);
        Assert.True(udp.ReceiveBufferSize <= WasiHostNetwork.MaxSocketBufferSize);
    }

    [Fact]
    public async Task HostNetwork_ChecksTheNamesOfTheLookups()
    {
        var network = new WasiHostNetwork(new WasiHostNetworkOptions { AllowNameLookup = true, NameLookupCheck = WasiHostNetworkOptions.AllowNames("LocalHost") });
        Assert.NotEmpty(await network.ResolveAddressesAsync("localhost", CancellationToken.None));
        Assert.Equal(SocketError.AccessDenied, (await Assert.ThrowsAsync<SocketException>(async () => await network.ResolveAddressesAsync("secret.localhost", CancellationToken.None))).SocketErrorCode);

        var check = WasiHostNetworkOptions.AllowNames("api.example.com", "example.org.");
        Assert.True(check("API.example.com."));
        Assert.True(check("example.org"));
        Assert.False(check("data.api.example.com"));

        // The check does not allow the lookups by itself
        var denied = new WasiHostNetwork(new WasiHostNetworkOptions { NameLookupCheck = _ => true });
        Assert.Equal(SocketError.AccessDenied, (await Assert.ThrowsAsync<SocketException>(async () => await denied.ResolveAddressesAsync("localhost", CancellationToken.None))).SocketErrorCode);
    }

    [Fact]
    public void Sockets_TheOpenSocketsAreLimited()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiOptions { MaxOpenSockets = -1 });
        var context = new WasiComponentContext(new WasiOptions { Network = new WasiInMemoryNetwork(), MaxOpenSockets = 2 });
        using var harness = new WasiComponentHarness(context);
        using (var other = new WasiComponentHarness(context))
        {
            other.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
            var udp = harness.Get("sockets#[static]udp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
            Assert.Equal("out-of-memory", harness.GetError("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork)));

            // A socket that is dropped leaves its place
            harness.Drop("udp-socket", udp);
            harness.Get("sockets#[static]udp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
            Assert.Equal("out-of-memory", harness.GetError("sockets#[static]udp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork)));
        }

        // So does a socket of a store that is disposed
        harness.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
    }

    [Fact]
    public async Task Sockets_AListenerWaitsForAPlaceToAcceptAConnection()
    {
        var network = new WasiInMemoryNetwork();
        using var harness = new WasiComponentHarness(new WasiOptions { Network = network, MaxOpenSockets = 2 });
        var listener = harness.Get("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork));
        harness.Get("sockets#[method]tcp-socket.bind", listener, WasiComponentHarness.Address("127.0.0.1:8080"));
        var connections = harness.Get("sockets#[method]tcp-socket.listen", listener).AsStreamReader();
        await using var first = await network.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 8080));
        await using var second = await network.ConnectAsync(new IPEndPoint(IPAddress.Loopback, 8080));

        var accepted = Assert.Single(harness.Instance.Run(() => connections.ReadAsync(1).AsTask()));
        Assert.Equal("out-of-memory", harness.GetError("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork)));
        harness.Drop("tcp-socket", accepted);
        Assert.Single(harness.Instance.Run(() => connections.ReadAsync(1).AsTask()));
    }

    /// <summary>A network whose operations do not end before their token is cancelled.</summary>
    private sealed class PendingNetwork : WasiNetwork
    {
        public ConcurrentQueue<CancellationToken> Tokens { get; } = [];

        public string? Error { get; init; }

        public override WasiTcpSocket CreateTcpSocket(AddressFamily addressFamily) => throw new IOException("/home/user/secret");

        public override WasiUdpSocket CreateUdpSocket(AddressFamily addressFamily) => throw new SocketException((int)SocketError.TooManyOpenSockets, "/home/user/secret");

        public override async ValueTask<IReadOnlyList<IPAddress>> ResolveAddressesAsync(string name, CancellationToken cancellationToken)
        {
            Tokens.Enqueue(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return [];
        }
    }

    [Fact]
    public void Sockets_TheNameLookupsAreLimitedAndEndWithTheStore()
    {
        var network = new PendingNetwork();
        var context = new WasiComponentContext(new WasiOptions { Network = network, MaxConcurrentNameLookups = 1 });
        using var second = new WasiComponentHarness(context);
        using (var first = new WasiComponentHarness(context, () => ThrowWhen(!network.Tokens.IsEmpty)))
        {
            Assert.Throws<OperationCanceledException>(() => first.Call("lookup#resolve-addresses", WasiComponentHarness.Text("example.com")));
            Assert.Equal("temporary-resolver-failure", second.GetError("lookup#resolve-addresses", WasiComponentHarness.Text("example.com")));
            Assert.False(Assert.Single(network.Tokens).IsCancellationRequested);
        }

        Assert.True(Assert.Single(network.Tokens).IsCancellationRequested);
    }

    private static void ThrowWhen(bool condition)
    {
        if (condition)
            throw new OperationCanceledException("The test stops the store");
    }

    [Fact]
    public void Sockets_TheErrorsHaveNoDetailOfTheHost()
    {
        using var harness = new WasiComponentHarness(new WasiOptions { Network = new PendingNetwork() });
        var error = harness.Call("sockets#[static]tcp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork))!.Value.Payload!.Value;
        Assert.Equal("other", error.CaseName);
        Assert.Equal("IOException", error.Payload!.Value.Payload!.Value.AsString());
        error = harness.Call("sockets#[static]udp-socket.create", WasiComponentHarness.Family(AddressFamily.InterNetwork))!.Value.Payload!.Value;
        Assert.Equal("TooManyOpenSockets", error.Payload!.Value.Payload!.Value.AsString());
    }

    [Fact]
    public async Task InMemoryNetwork_AllocatesTheFreePorts()
    {
        var network = new WasiInMemoryNetwork();
        var sockets = new List<WasiUdpSocket>();
        try
        {
            // All the ports of the range: the allocation does not depend on the number of sockets
            var ports = new HashSet<int>();
            for (var i = 0; i < 16384; i++)
            {
                var socket = network.CreateUdpSocket(AddressFamily.InterNetwork);
                sockets.Add(socket);
                socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                Assert.True(ports.Add(socket.LocalEndPoint!.Port));
            }

            Assert.Equal(49152, ports.Min());
            using var extra = network.CreateUdpSocket(AddressFamily.InterNetwork);
            Assert.Equal(SocketError.AddressAlreadyInUse, Assert.Throws<SocketException>(() => extra.Bind(new IPEndPoint(IPAddress.Loopback, 0))).SocketErrorCode);

            // The ports of the other family and of the other protocol are free, and so is the port of a closed socket
            using var ipv6 = network.CreateUdpSocket(AddressFamily.InterNetworkV6);
            ipv6.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
            using var tcp = network.CreateTcpSocket(AddressFamily.InterNetwork);
            tcp.Bind(new IPEndPoint(IPAddress.Any, 50000));
            var closed = sockets[1234].LocalEndPoint!.Port;
            sockets[1234].Dispose();
            extra.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            Assert.Equal(closed, extra.LocalEndPoint!.Port);

            // A datagram goes to the socket of its port
            await sockets[0].SendToAsync("a"u8.ToArray(), extra.LocalEndPoint, CancellationToken.None);
            Assert.Equal(sockets[0].LocalEndPoint!.Port, (await extra.ReceiveFromAsync(new byte[10], CancellationToken.None)).RemoteEndPoint.Port);
        }
        finally
        {
            foreach (var socket in sockets)
            {
                socket.Dispose();
            }
        }
    }

    [Fact]
    public void InMemoryNetwork_TwoAddressesHaveTheSamePort()
    {
        var network = new WasiInMemoryNetwork();
        using var first = network.Listen(new IPEndPoint(IPAddress.Parse("127.0.0.1"), 80));
        using var second = network.Listen(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 80));
        Assert.Throws<SocketException>(() => network.Listen(new IPEndPoint(IPAddress.Any, 80)));
        first.Dispose();
        Assert.Throws<SocketException>(() => network.Listen(new IPEndPoint(IPAddress.Any, 80)));
        second.Dispose();
        using var any = network.Listen(new IPEndPoint(IPAddress.Any, 80));
        Assert.Equal(80, any.LocalEndPoint.Port);
    }

    [Fact]
    public async Task InMemoryNetwork_ASocketClosedDuringAReadEndsTheRead()
    {
        // The memory of the connection goes back to its pool when the socket is closed: a read of another thread does not
        // use it anymore. Each byte that a read returns is a byte that the peer sent
        var network = new WasiInMemoryNetwork();
        using var listener = network.Listen(new IPEndPoint(IPAddress.Loopback, 0));
        var data = new byte[8192];
        data.AsSpan().Fill(42);
        for (var i = 0; i < 200; i++)
        {
            var client = await network.ConnectAsync(listener.LocalEndPoint);
            var server = await listener.AcceptAsync();
            var read = Task.Run(async () =>
            {
                var buffer = new byte[4096];
                try
                {
                    while (true)
                    {
                        var count = await server.ReadAsync(buffer);
                        Assert.False(buffer.AsSpan(0, count).ContainsAnyExcept((byte)42));
                    }
                }
                catch (SocketException ex)
                {
                    return ex.SocketErrorCode;
                }
            });
            var write = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await client.WriteAsync(data);
                    }
                }
                catch (SocketException ex)
                {
                    return ex.SocketErrorCode;
                }
            });

            await Task.Yield();
            server.Dispose();
            Assert.True(await read is SocketError.Shutdown or SocketError.OperationAborted);
            Assert.Equal(SocketError.ConnectionReset, await write);
            client.Dispose();
        }
    }

    [Fact]
    public async Task InMemoryNetwork_Datagrams()
    {
        var network = new WasiInMemoryNetwork();
        using var receiver = network.CreateUdpSocket(AddressFamily.InterNetwork);
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var sender = network.CreateUdpSocket(AddressFamily.InterNetwork);
        await sender.SendToAsync("hello"u8.ToArray(), receiver.LocalEndPoint!, CancellationToken.None);

        var buffer = new byte[65536];
        var (length, source) = await receiver.ReceiveFromAsync(buffer, CancellationToken.None);
        Assert.Equal("hello", Encoding.ASCII.GetString(buffer, 0, length));
        Assert.Equal(sender.LocalEndPoint!.Port, source.Port);
        Assert.Equal(IPAddress.Loopback, source.Address);

        // A connected socket receives only the datagrams of its peer
        using var other = network.CreateUdpSocket(AddressFamily.InterNetwork);
        receiver.Connect(new IPEndPoint(IPAddress.Loopback, sender.LocalEndPoint.Port));
        Assert.Equal(IPAddress.Loopback, receiver.LocalEndPoint!.Address);
        await other.SendToAsync("ignored"u8.ToArray(), receiver.LocalEndPoint, CancellationToken.None);
        await sender.SendToAsync("again"u8.ToArray(), receiver.LocalEndPoint, CancellationToken.None);
        (length, _) = await receiver.ReceiveFromAsync(buffer, CancellationToken.None);
        Assert.Equal("again", Encoding.ASCII.GetString(buffer, 0, length));

        Assert.Equal([IPAddress.Loopback, IPAddress.IPv6Loopback], await network.ResolveAddressesAsync("LOCALHOST", CancellationToken.None));
        Assert.Equal(SocketError.HostNotFound, (await Assert.ThrowsAsync<SocketException>(async () => await network.ResolveAddressesAsync("example.com", CancellationToken.None))).SocketErrorCode);
    }

    [Fact]
    public async Task InMemoryNetwork_LimitsTheQueues()
    {
        // A connection beyond the backlog of a listener is refused, as on a machine
        var network = new WasiInMemoryNetwork();
        using var listener = network.CreateTcpSocket(AddressFamily.InterNetwork);
        listener.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        listener.Listen(2);
        using var first = network.CreateTcpSocket(AddressFamily.InterNetwork);
        await first.ConnectAsync(listener.LocalEndPoint!, CancellationToken.None);
        using var second = network.CreateTcpSocket(AddressFamily.InterNetwork);
        await second.ConnectAsync(listener.LocalEndPoint!, CancellationToken.None);
        using var refused = network.CreateTcpSocket(AddressFamily.InterNetwork);
        Assert.Equal(SocketError.ConnectionRefused, (await Assert.ThrowsAsync<SocketException>(async () => await refused.ConnectAsync(listener.LocalEndPoint!, CancellationToken.None))).SocketErrorCode);
        Assert.Null(refused.RemoteEndPoint);

        // Once the listener accepts a connection, another one fits in the queue
        using var accepted = await listener.AcceptAsync(CancellationToken.None);
        using var third = network.CreateTcpSocket(AddressFamily.InterNetwork);
        await third.ConnectAsync(listener.LocalEndPoint!, CancellationToken.None);

        // A datagram that does not fit in the receive buffer of its destination is lost, as on a network: each datagram
        // uses 256 bytes in addition to its data
        using var receiver = network.CreateUdpSocket(AddressFamily.InterNetwork);
        receiver.ReceiveBufferSize = 1000;
        receiver.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        using var sender = network.CreateUdpSocket(AddressFamily.InterNetwork);
        await sender.SendToAsync(new byte[600], receiver.LocalEndPoint!, CancellationToken.None);
        await sender.SendToAsync(new byte[100], receiver.LocalEndPoint!, CancellationToken.None);
        var buffer = new byte[65536];
        Assert.Equal(600, (await receiver.ReceiveFromAsync(buffer, CancellationToken.None)).Length);

        // An empty queue accepts a datagram, even when it is larger than the buffer
        await sender.SendToAsync(new byte[5000], receiver.LocalEndPoint!, CancellationToken.None);
        await sender.SendToAsync(new byte[1], receiver.LocalEndPoint!, CancellationToken.None);
        Assert.Equal(5000, (await receiver.ReceiveFromAsync(buffer, CancellationToken.None)).Length);
        await sender.SendToAsync(new byte[3], receiver.LocalEndPoint!, CancellationToken.None);
        Assert.Equal(3, (await receiver.ReceiveFromAsync(buffer, CancellationToken.None)).Length);
    }

    // ------------------------------------------------------------------------------------------------------------
    // wasi:http
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>A component of the world wasi:http/service: its handler responds 201 (Created), without body.</summary>
    private const string HttpServiceComponent = """
        (component
          (import "wasi:http/types@0.3.2" (instance $types
            (export "fields" (type $fields (sub resource)))
            (export "request" (type $request (sub resource)))
            (export "response" (type $response (sub resource)))
            (type $error-code (variant (case "internal-error" (option string))))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (export "[constructor]fields" (func (result (own $fields))))
            (export "[static]response.new" (func (param "headers" (own $fields)) (param "contents" (option (stream u8)))
              (param "trailers" (future (result (option (own $fields)) (error $error-code-export))))
              (result (tuple (own $response) (future (result (error $error-code-export)))))))
            (export "[method]response.set-status-code" (func (param "self" (borrow $response)) (param "status-code" u16) (result (result))))))
          (alias export $types "fields" (type $fields))
          (alias export $types "request" (type $request))
          (alias export $types "response" (type $response))
          (alias export $types "error-code" (type $error-code))
          (type $trailers (future (result (option (own $fields)) (error $error-code))))
          (type $handle-result (result (own $response) (error $error-code)))
          (core module $Memory (memory (export "memory") 1))
          (core instance $memory (instantiate $Memory))
          (core func $fields-new (canon lower (func $types "[constructor]fields")))
          (core func $response-new (canon lower (func $types "[static]response.new") (memory (core memory $memory "memory"))))
          (core func $set-status (canon lower (func $types "[method]response.set-status-code")))
          (core func $request-drop (canon resource.drop $request))
          (core func $trailers-new (canon future.new $trailers))
          (core func $trailers-write (canon future.write $trailers async (memory (core memory $memory "memory"))))
          (core func $task-return (canon task.return (result $handle-result) (memory (core memory $memory "memory"))))
          (core module $M
            (import "" "memory" (memory 1))
            (import "" "fields-new" (func $fields-new (result i32)))
            (import "" "response-new" (func $response-new (param i32 i32 i32 i32 i32)))
            (import "" "set-status" (func $set-status (param i32 i32) (result i32)))
            (import "" "request-drop" (func $request-drop (param i32)))
            (import "" "trailers-new" (func $trailers-new (result i64)))
            (import "" "trailers-write" (func $trailers-write (param i32 i32) (result i32)))
            (import "" "task-return" (func $task-return (param i32 i32 i32 i32 i32)))
            (func (export "handle") (param $request i32)
              (local $ends i64)
              (local $response i32)
              (call $request-drop (local.get $request))
              (local.set $ends (call $trailers-new))
              ;; The response without body: its handle and the future of its transmission are at 16
              (call $response-new (call $fields-new) (i32.const 0) (i32.const 0) (i32.wrap_i64 (local.get $ends)) (i32.const 16))
              (local.set $response (i32.load (i32.const 16)))
              (drop (call $set-status (local.get $response) (i32.const 201)))
              ;; The trailers are ok(none) (zeros at 0): the write completes when the host reads them
              (drop (call $trailers-write (i32.wrap_i64 (i64.shr_u (local.get $ends) (i64.const 32))) (i32.const 0)))
              (call $task-return (i32.const 0) (local.get $response) (i32.const 0) (i32.const 0) (i32.const 0))))
          (core instance $m (instantiate $M (with "" (instance
            (export "memory" (memory $memory "memory"))
            (export "fields-new" (func $fields-new))
            (export "response-new" (func $response-new))
            (export "set-status" (func $set-status))
            (export "request-drop" (func $request-drop))
            (export "trailers-new" (func $trailers-new))
            (export "trailers-write" (func $trailers-write))
            (export "task-return" (func $task-return))))))
          (func $handle async (param "request" (own $request)) (result $handle-result) (canon lift (core func $m "handle") async (memory (core memory $memory "memory"))))
          (instance $handler (export "handle" (func $handle)))
          (export "wasi:http/handler@0.3.2" (instance $handler)))
        """;

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The response owns the request")]
    public async Task HttpService()
    {
        var text = HttpServiceComponent;

        #region WasiHttp_Service
        using var runtime = new WasmRuntime();

        // A component of the world wasi:http/service: it exports wasi:http/handler
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(text));
        var wasi = new WasiComponentContext();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());

        // Each call handles a request on the thread of the store: a server of the host calls it for each request
        using var request = new HttpRequestMessage(HttpMethod.Post, "http://localhost/items");
        using var response = wasi.HandleHttpRequest(instance, request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        #endregion

        using var second = wasi.HandleHttpRequest(instance, new HttpRequestMessage(HttpMethod.Get, "http://localhost/"));
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.Empty(await second.Content.ReadAsByteArrayAsync());
    }

    /// <summary>
    /// A component of the world wasi:http/service: its handler responds with a body of <paramref name="chunks"/> chunks
    /// of 16 bytes (or until the host drops the body), and the field content-length when it is not null.
    /// </summary>
    private static string HttpBodyComponent(int chunks, string? contentLength) => $$"""
        (component
          (import "wasi:http/types@0.3.2" (instance $types
            (export "fields" (type $fields (sub resource)))
            (export "request" (type $request (sub resource)))
            (export "response" (type $response (sub resource)))
            (type $error-code (variant (case "internal-error" (option string)) (case "HTTP-response-body-size" (option u64))))
            (export "error-code" (type $error-code-export (eq $error-code)))
            (type $header-error (variant (case "invalid-syntax") (case "forbidden") (case "immutable")))
            (export "header-error" (type $header-error-export (eq $header-error)))
            (export "[constructor]fields" (func (result (own $fields))))
            (export "[method]fields.append" (func (param "self" (borrow $fields)) (param "name" string) (param "value" (list u8)) (result (result (error $header-error-export)))))
            (export "[static]response.new" (func (param "headers" (own $fields)) (param "contents" (option (stream u8)))
              (param "trailers" (future (result (option (own $fields)) (error $error-code-export))))
              (result (tuple (own $response) (future (result (error $error-code-export)))))))))
          (alias export $types "fields" (type $fields))
          (alias export $types "request" (type $request))
          (alias export $types "response" (type $response))
          (alias export $types "error-code" (type $error-code))
          (type $trailers (future (result (option (own $fields)) (error $error-code))))
          (type $bytes (stream u8))
          (type $handle-result (result (own $response) (error $error-code)))
          (core module $Memory (memory (export "memory") 1))
          (core instance $memory (instantiate $Memory))
          (core func $fields-new (canon lower (func $types "[constructor]fields")))
          (core func $fields-append (canon lower (func $types "[method]fields.append") (memory (core memory $memory "memory"))))
          (core func $response-new (canon lower (func $types "[static]response.new") (memory (core memory $memory "memory"))))
          (core func $request-drop (canon resource.drop $request))
          (core func $body-new (canon stream.new $bytes))
          (core func $body-write (canon stream.write $bytes (memory (core memory $memory "memory"))))
          (core func $body-drop (canon stream.drop-writable $bytes))
          (core func $trailers-new (canon future.new $trailers))
          (core func $trailers-write (canon future.write $trailers async (memory (core memory $memory "memory"))))
          (core func $task-return (canon task.return (result $handle-result) (memory (core memory $memory "memory"))))
          (core module $M
            (import "" "memory" (memory 1))
            (import "" "fields-new" (func $fields-new (result i32)))
            (import "" "fields-append" (func $fields-append (param i32 i32 i32 i32 i32 i32)))
            (import "" "response-new" (func $response-new (param i32 i32 i32 i32 i32)))
            (import "" "request-drop" (func $request-drop (param i32)))
            (import "" "body-new" (func $body-new (result i64)))
            (import "" "body-write" (func $body-write (param i32 i32 i32) (result i32)))
            (import "" "body-drop" (func $body-drop (param i32)))
            (import "" "trailers-new" (func $trailers-new (result i64)))
            (import "" "trailers-write" (func $trailers-write (param i32 i32) (result i32)))
            (import "" "task-return" (func $task-return (param i32 i32 i32 i64 i32)))
            (data (i32.const 64) "0123456789abcdef")
            (data (i32.const 128) "content-length")
            (data (i32.const 160) "{{contentLength}}")
            (func (export "handle") (param $request i32)
              (local $body i64)
              (local $trailers i64)
              (local $fields i32)
              (local $i i32)
              (call $request-drop (local.get $request))
              (local.set $body (call $body-new))
              (local.set $trailers (call $trailers-new))
              ;; The trailers are ok(none) (zeros at 256): the write completes when the host reads them
              (drop (call $trailers-write (i32.wrap_i64 (i64.shr_u (local.get $trailers) (i64.const 32))) (i32.const 256)))
              (local.set $fields (call $fields-new))
              (if (i32.const {{(contentLength is null ? 0 : 1)}})
                (then (call $fields-append (local.get $fields) (i32.const 128) (i32.const 14) (i32.const 160) (i32.const {{contentLength?.Length ?? 0}}) (i32.const 32))))
              ;; The response with the readable end of the body: its handle and the future of its transmission are at 16
              (call $response-new (local.get $fields) (i32.const 1) (i32.wrap_i64 (local.get $body)) (i32.wrap_i64 (local.get $trailers)) (i32.const 16))
              (call $task-return (i32.const 0) (i32.load (i32.const 16)) (i32.const 0) (i64.const 0) (i32.const 0))
              ;; The chunks of the body: each write completes when the host reads it, or reports that it dropped the body
              (block $done
                (loop $write
                  (br_if $done (i32.ge_u (local.get $i) (i32.const {{chunks}})))
                  (br_if $done (i32.and (call $body-write (i32.wrap_i64 (i64.shr_u (local.get $body) (i64.const 32))) (i32.const 64) (i32.const 16)) (i32.const 0xf)))
                  (local.set $i (i32.add (local.get $i) (i32.const 1)))
                  (br $write)))
              (call $body-drop (i32.wrap_i64 (i64.shr_u (local.get $body) (i64.const 32))))))
          (core instance $m (instantiate $M (with "" (instance
            (export "memory" (memory $memory "memory"))
            (export "fields-new" (func $fields-new))
            (export "fields-append" (func $fields-append))
            (export "response-new" (func $response-new))
            (export "request-drop" (func $request-drop))
            (export "body-new" (func $body-new))
            (export "body-write" (func $body-write))
            (export "body-drop" (func $body-drop))
            (export "trailers-new" (func $trailers-new))
            (export "trailers-write" (func $trailers-write))
            (export "task-return" (func $task-return))))))
          (func $handle async (param "request" (own $request)) (result $handle-result) (canon lift (core func $m "handle") async (memory (core memory $memory "memory"))))
          (instance $handler (export "handle" (func $handle)))
          (export "wasi:http/handler@0.3.2" (instance $handler)))
        """;

    [Theory]
    [InlineData("GET", 3, null, HttpStatusCode.OK, 48)]
    [InlineData("GET", 62, null, HttpStatusCode.OK, 992)]
    [InlineData("GET", 63, null, HttpStatusCode.InternalServerError, 0)]
    [InlineData("GET", 1000, null, HttpStatusCode.InternalServerError, 0)]
    [InlineData("GET", 3, "48", HttpStatusCode.OK, 48)]
    [InlineData("GET", 3, "47", HttpStatusCode.InternalServerError, 0)]
    [InlineData("GET", 3, "49", HttpStatusCode.InternalServerError, 0)]
    [InlineData("GET", 3, "4x", HttpStatusCode.InternalServerError, 0)]
    [InlineData("GET", 0, "-0", HttpStatusCode.InternalServerError, 0)]
    [InlineData("HEAD", 0, "48", HttpStatusCode.OK, 0)]
    [InlineData("HEAD", 3, "48", HttpStatusCode.InternalServerError, 0)]
    public async Task HttpService_ResponseBodyIsLimitedAndMatchesItsContentLength(string method, int chunks, string? contentLength, HttpStatusCode expectedStatus, int expectedLength)
    {
        Assert.Equal(64L * 1024 * 1024, new WasiOptions().MaxHttpResponseBodySize);
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiOptions { MaxHttpResponseBodySize = -1 });

        // The body is read in memory: a larger body, or a body whose length is not its content-length, is an error 500
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm(HttpBodyComponent(chunks, contentLength)));
        var wasi = new WasiComponentContext(new WasiOptions { MaxHttpResponseBodySize = 1000 });
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());
        using var request = new HttpRequestMessage(new HttpMethod(method), "http://localhost/");
        using var response = wasi.HandleHttpRequest(instance, request);
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.HasCount(expectedLength, await response.Content.ReadAsByteArrayAsync());
        if (expectedStatus == HttpStatusCode.OK && contentLength is not null)
        {
            Assert.Equal(long.Parse(contentLength, System.Globalization.CultureInfo.InvariantCulture), response.Content.Headers.ContentLength);
        }
    }

    [Theory]
    [InlineData("0", 0L)]
    [InlineData("48", 48L)]
    [InlineData(" 48\t", 48L)]
    [InlineData("999999999999999999", 999999999999999999L)]
    [InlineData("1000000000000000000", null)]
    [InlineData("", null)]
    [InlineData("-1", null)]
    [InlineData("+1", null)]
    [InlineData("4 8", null)]
    [InlineData("48, 48", null)]
    [InlineData("0x10", null)]
    public void HttpSyntax_ContentLength(string value, long? expected)
    {
        var valid = Components.WasiHttpSyntax.TryParseContentLength(Encoding.ASCII.GetBytes(value), out var length);
        Assert.Equal(expected is not null, valid);
        if (expected is { } expectedLength)
        {
            Assert.Equal(expectedLength, length);
        }
    }

    [Fact]
    public void Preview2_ErrorDebugStringHasNoDetailOfTheHost()
    {
        // The message of an exception of the host can contain the path of a file on the disk
        var debugString = Components.WasiPreview2.GetDebugString(new IOException("Disk full : /home/user/secret/data.bin"));
        Assert.DoesNotContain("secret", debugString, StringComparison.Ordinal);
        Assert.EndsWith("(IOException)", debugString, StringComparison.Ordinal);
        Assert.Equal("access (UnauthorizedAccessException)", Components.WasiPreview2.GetDebugString(new UnauthorizedAccessException("Access to the path '/home/user/secret' is denied.")));
        Assert.Equal("insufficient-space (WasiException)", Components.WasiPreview2.GetDebugString(new WasiException(WasiErrno.NoSpace)));
    }

    [Fact]
    public void HttpService_WithoutHandler()
    {
        using var runtime = new WasmRuntime();
        var component = runtime.CompileComponent(WasmRuntime.WatToWasm("(component)"));
        var wasi = new WasiComponentContext();
        using var store = runtime.CreateStore();
        var instance = store.InstantiateComponent(component, wasi.DefineImports());
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
        Assert.Throws<InvalidOperationException>(() => wasi.HandleHttpRequest(instance, request));
    }

    [Theory]
    [InlineData("0.3.9", "0.3.10", "0.3.10")]
    [InlineData("0.3.0-rc.9", "0.3.0-rc.10", "0.3.0-rc.10")]
    [InlineData("0.3.0-rc-2025-09-16", "0.3.0", "0.3.0")]
    [InlineData("0.3.1", "0.3.2+build.1", "0.3.2+build.1")]
    [InlineData("0.3.1", "0.3.2+build-1", "0.3.2+build-1")]
    [InlineData("0.3.0-alpha", "0.3.0-1", "0.3.0-alpha")]
    public void Exports_TheLatestVersionIsCalled(string first, string second, string expected)
    {
        // The versions are ordered by the precedence of semantic versioning, in any order of the exports
        string[] names = ["wasi:cli/run@" + first, "wasi:cli/run@" + second, "wasi:cli/run@0.2.6", "wasi:http/handler@0.3.99"];
        Assert.Equal("wasi:cli/run@" + expected, WasiComponentContext.FindLatestVersion(names, "wasi:cli/run@", "0.3."));
        Assert.Equal("wasi:cli/run@" + expected, WasiComponentContext.FindLatestVersion(names.Reverse(), "wasi:cli/run@", "0.3."));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The clients dispose the requests")]
    public async Task HttpClients()
    {
        #region WasiHttp_InMemoryClient
        // The requests of the component go to a function of the process, without the network
        var client = new WasiInMemoryHttpClient((request, cancellationToken) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("Hello from " + request.RequestUri!.Host),
        }));

        var wasi = new WasiComponentContext(new WasiOptions { HttpClient = client });
        #endregion

        Assert.NotNull(wasi);
        using (var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://api.example.com/"), CancellationToken.None))
        {
            Assert.Equal("Hello from api.example.com", await response.Content.ReadAsStringAsync());
        }

        // The client of the host denies every request by default, and the requests to the hosts that are not allowed
        using var denied = new WasiHostHttpClient(new WasiHostHttpClientOptions());
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => denied.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://localhost/"), CancellationToken.None));
        using var restricted = new WasiHostHttpClient(new WasiHostHttpClientOptions { RequestCheck = WasiHostHttpClientOptions.AllowHosts("api.example.com") });
        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => restricted.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://other.example.com/"), CancellationToken.None));
        Assert.True(WasiHostHttpClientOptions.AllowHosts("API.example.com")(new HttpRequestMessage(HttpMethod.Get, "https://api.example.com:8443/a")));
        Assert.True(WasiHostHttpClientOptions.AllowHosts("::1")(new HttpRequestMessage(HttpMethod.Get, "http://[::1]:8080/")));
        Assert.True(WasiHostHttpClientOptions.AllowHosts("[::1]")(new HttpRequestMessage(HttpMethod.Get, "http://[::1]/")));

        // Without address check, the connections to this machine are denied: a check allows them
        using var allowed = new WasiHostHttpClient(new WasiHostHttpClientOptions { RequestCheck = WasiHostHttpClientOptions.AllowAll });
        foreach (var url in new[] { "http://127.0.0.1:1/", "http://localhost:1/", "http://[::1]:1/", "http://[::1%251]:1/", "http://[::ffff:169.254.169.254]/" })
        {
            var prohibited = await Assert.ThrowsAsync<HttpRequestException>(() => allowed.SendAsync(new HttpRequestMessage(HttpMethod.Get, url), CancellationToken.None));
            Assert.Equal(HttpRequestError.ConnectionError, prohibited.HttpRequestError);
            Assert.Equal(SocketError.AccessDenied, Assert.IsType<SocketException>(prohibited.InnerException).SocketErrorCode);
        }

        #region WasiHttp_LocalService
        // The component can only send requests to a service of this machine
        using var local = new WasiHostHttpClient(new WasiHostHttpClientOptions
        {
            RequestCheck = WasiHostHttpClientOptions.AllowHosts("http://localhost:5000"),
            AddressCheck = WasiHostNetworkOptions.AllowLoopback,
        });
        #endregion

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => local.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://localhost:5001/"), CancellationToken.None));
        using (var server = new LoopbackServer("HTTP/1.1 204 No Content\r\n\r\n"))
        {
            using var response = await CreateLoopbackClient().SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://localhost:" + server.Port + "/"), CancellationToken.None);
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        }

        // The address check runs on the addresses of the connections: a name of a denied address fails
        using var loopbackOnly = new WasiHostHttpClient(new WasiHostHttpClientOptions { RequestCheck = WasiHostHttpClientOptions.AllowAll, AddressCheck = (endPoint, use) => false });
        await Assert.ThrowsAsync<HttpRequestException>(() => loopbackOnly.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://127.0.0.1:1/"), CancellationToken.None));

        // An IPv4-mapped IPv6 address is checked as the IPv4 address that the client connects to
        var checkedEndPoints = new ConcurrentQueue<IPEndPoint>();
        using var mapped = new WasiHostHttpClient(new WasiHostHttpClientOptions
        {
            RequestCheck = WasiHostHttpClientOptions.AllowAll,
            AddressCheck = (endPoint, use) =>
            {
                checkedEndPoints.Enqueue(endPoint);
                return false;
            },
        });
        await Assert.ThrowsAsync<HttpRequestException>(() => mapped.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://[::ffff:127.0.0.1]:1/"), CancellationToken.None));
        Assert.Equal(new IPEndPoint(IPAddress.Loopback, 1), Assert.Single(checkedEndPoints));
    }

    /// <summary>A server on a loopback port that sends the same bytes to each request, and keeps the connection open or closes it.</summary>
    private sealed class LoopbackServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cancellation = new();
        private readonly TaskCompletionSource _connectionClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public LoopbackServer(string? response, bool close = false)
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = RunAsync(response, close);
        }

        public int Port { get; }

        public string Authority => "127.0.0.1:" + Port;

        /// <summary>The bytes that the server received.</summary>
        public ConcurrentQueue<string> Received { get; } = [];

        /// <summary>Completes when a client closes its connection.</summary>
        public Task ConnectionClosed => _connectionClosed.Task;

        private async Task RunAsync(string? response, bool close)
        {
            try
            {
                while (true)
                {
                    var client = await _listener.AcceptTcpClientAsync(_cancellation.Token);
                    _ = Task.Run(() => ServeAsync(client, response, close));
                }
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
            }
        }

        private async Task ServeAsync(TcpClient client, string? response, bool close)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var buffer = new byte[65536];
                    var request = "";
                    var answered = false;
                    int read;
                    while ((read = await stream.ReadAsync(buffer, _cancellation.Token)) > 0)
                    {
                        var text = Encoding.Latin1.GetString(buffer, 0, read);
                        Received.Enqueue(text);
                        request += text;
                        if (!answered && response is not null && request.Contains("\r\n\r\n", StringComparison.Ordinal))
                        {
                            answered = true;
                            await stream.WriteAsync(Encoding.Latin1.GetBytes(response), _cancellation.Token);
                            if (close)
                                return;
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException)
                {
                }
            }

            _connectionClosed.TrySetResult();
        }

        public void Dispose()
        {
            _cancellation.Cancel();
            _listener.Dispose();
            _cancellation.Dispose();
        }
    }

    private static WasiHostHttpClient CreateLoopbackClient(TimeSpan? connectTimeout = null, TimeSpan? requestTimeout = null) => new(new WasiHostHttpClientOptions
    {
        RequestCheck = WasiHostHttpClientOptions.AllowAll,
        AddressCheck = WasiHostNetworkOptions.AllowLoopback,
        ConnectTimeout = connectTimeout ?? Timeout.InfiniteTimeSpan,
        RequestTimeout = requestTimeout ?? Timeout.InfiniteTimeSpan,
    });

    [Theory]
    [InlineData("api.example.com", "https://api.example.com:8443/a", true)]
    [InlineData("api.example.com", "http://api.example.com/", true)]
    [InlineData("api.example.com", "http://data.api.example.com/", false)]
    [InlineData("api.example.com:8443", "https://API.example.com:8443/", true)]
    [InlineData("api.example.com:8443", "http://api.example.com:8443/", true)]
    [InlineData("api.example.com:8443", "https://api.example.com/", false)]
    [InlineData("https://api.example.com", "https://api.example.com/a?b", true)]
    [InlineData("https://api.example.com", "http://api.example.com/", false)]
    [InlineData("https://api.example.com", "http://api.example.com:443/", false)]
    [InlineData("https://api.example.com", "https://api.example.com:8443/", false)]
    [InlineData("HTTPS://api.example.com:8443/", "https://api.example.com:8443/", true)]
    [InlineData("::1", "http://[::1]:8080/", true)]
    [InlineData("[0:0:0:0:0:0:0:1]:8080", "http://[::1]:8080/", true)]
    [InlineData("[::1]:8080", "http://[::1]:8081/", false)]
    [InlineData("http://[::1]:8080", "http://[::1]:8080/", true)]
    public void HttpClient_AllowHosts(string host, string url, bool expected)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        Assert.Equal(expected, WasiHostHttpClientOptions.AllowHosts("other.example.com", host)(request));
    }

    [Theory]
    [InlineData("api.example.com:")]
    [InlineData("api.example.com:0")]
    [InlineData("api.example.com:65536")]
    [InlineData("api.example.com:http")]
    [InlineData("ftp://api.example.com")]
    [InlineData("https://api.example.com/path")]
    [InlineData("https://user@api.example.com")]
    [InlineData("//\u202E/:://\u202E")]
    [InlineData("https://\u202E")]
    [InlineData("https://[1:2:3:4:5:6:7:8:/64]")]
    [InlineData("https://[0:0:0:0:0:0:0:1:/:1%3]:80")]
    public void HttpClient_AllowHosts_Invalid(string host) => Assert.Throws<ArgumentException>(() => WasiHostHttpClientOptions.AllowHosts(host));

    [Theory]
    [InlineData("", "http://\u202E/")]
    [InlineData("\u202E", "http://\u202E/")]
    [InlineData("[1:2:3:4:5:6:7:8:/64]", "http://[1:2:3:4:5:6:7:8:/64]/")]
    [InlineData("1:2:3:4:5:6:7:8", "http://[1:2:3:4:5:6:7:8:/64]/")]
    [InlineData("[0:0:0:0:0:0:0:1e:/:1]", "http://[0:0:0:0:0:0:0:1e:/:1]/")]
    public void HttpClient_AllowHosts_UriWithoutValidHost(string host, string url)
    {
        // .NET 11 does not create a URI for the IPv6 addresses that are not valid
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return;

        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        Assert.False(WasiHostHttpClientOptions.AllowHosts(host)(request));
    }

    [Fact]
    public void HttpClient_TheTraceContextOfTheHostIsNotSent()
    {
        using var server = new LoopbackServer("HTTP/1.1 204 No Content\r\n\r\n");
        using var client = CreateLoopbackClient();
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        using var activity = new Activity("host");
        activity.AddBaggage("tenant", "secret");
        activity.TraceStateString = "vendor=secret";
        activity.Start();

        // The headers that the component writes are sent: the bytes of the values do not change
        var (request, _) = harness.CreateRequest(server.Authority, harness.CreateFields(("traceparent", "of-the-component"), ("x-name", "caf\u00E9")));
        harness.Get("client#send", request);
        var text = string.Concat(server.Received);
        Assert.Contains("traceparent: of-the-component\r\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("x-name: caf\u00E9\r\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("baggage", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(activity.TraceId.ToHexString(), text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void HttpClient_TheConnectTimeoutIncludesTheTlsHandshake(bool hostTimeout, bool componentTimeout)
    {
        // The server accepts the connection and never answers to the TLS handshake. The timeout of the component cannot be
        // longer than the one of the host
        using var server = new LoopbackServer(response: null);
        using var client = CreateLoopbackClient(connectTimeout: hostTimeout ? TimeSpan.FromMilliseconds(300) : null);
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        ComponentValue? options = null;
        if (componentTimeout)
        {
            options = harness.Get("http#[constructor]request-options");
            harness.Get("http#[method]request-options.set-connect-timeout", options.Value, ComponentValue.Some(ComponentValue.FromU64(hostTimeout ? ulong.MaxValue : 300_000_000)));
        }

        var (request, _) = harness.CreateRequest(server.Authority, harness.CreateFields(), scheme: "HTTPS", options: options);
        Assert.Equal("connection-timeout", harness.GetError("client#send", request));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void HttpClient_TheConnectTimeoutElapsedBeforeTheConnection(bool hostTimeout, bool componentTimeout)
    {
        using var server = new LoopbackServer(response: null);
        using var client = new WasiHostHttpClient(new WasiHostHttpClientOptions
        {
            RequestCheck = WasiHostHttpClientOptions.AllowAll,
            AddressCheck = (_, _) =>
            {
                Thread.Sleep(500);
                return true;
            },
            ConnectTimeout = hostTimeout ? TimeSpan.FromMilliseconds(50) : Timeout.InfiniteTimeSpan,
        });
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        ComponentValue? options = null;
        if (componentTimeout)
        {
            options = harness.Get("http#[constructor]request-options");
            harness.Get("http#[method]request-options.set-connect-timeout", options.Value, ComponentValue.Some(ComponentValue.FromU64(50_000_000)));
        }

        var (request, _) = harness.CreateRequest(server.Authority, harness.CreateFields(), options: options);
        Assert.Equal("connection-timeout", harness.GetError("client#send", request));
    }

    [Fact]
    public async Task HttpClient_TheConnectTimeoutIsNotTheErrorOfARequestSentByAnotherConnection()
    {
        // The second connection waits for the check of its address, longer than its timeout
        using var secondConnection = new SemaphoreSlim(0);
        using var endOfCheck = new ManualResetEventSlim();
        var connections = 0;
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var client = new WasiHostHttpClient(new WasiHostHttpClientOptions
        {
            RequestCheck = WasiHostHttpClientOptions.AllowAll,
            AddressCheck = (_, _) =>
            {
                if (Interlocked.Increment(ref connections) > 1)
                {
                    secondConnection.Release();
                    endOfCheck.Wait();
                }

                return true;
            },
        });

        var uri = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port + "/";
        using var firstRequest = new HttpRequestMessage(HttpMethod.Get, uri);
        var firstResponse = client.SendAsync(firstRequest, CancellationToken.None);
        using var server = await listener.AcceptTcpClientAsync();
        var stream = server.GetStream();
        var buffer = new byte[65536];
        Assert.NotEqual(0, await stream.ReadAsync(buffer));

        using var content = new StringContent("order");
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = content };
        request.Options.Set(WasiHttpClient.ConnectTimeoutOption, TimeSpan.FromMilliseconds(100));
        var secondResponse = client.SendAsync(request, CancellationToken.None);
        try
        {
            // The first connection becomes free, and sends the second request
            Assert.True(await secondConnection.WaitAsync(TimeSpan.FromMinutes(1)));
            await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\n"u8.ToArray());
            using (await firstResponse)
            {
                var received = "";
                while (!received.EndsWith("order", StringComparison.Ordinal))
                {
                    var read = await stream.ReadAsync(buffer);
                    Assert.NotEqual(0, read);
                    received += Encoding.ASCII.GetString(buffer, 0, read);
                }
            }

            // The server fails once the timeout of the second connection is elapsed
            await Task.Delay(300);
            await stream.WriteAsync("HTTP/1.1 2"u8.ToArray());
            server.Close();
            var exception = await Assert.ThrowsAsync<HttpRequestException>(() => secondResponse);
            Assert.NotEqual(HttpRequestError.ConnectionError, exception.HttpRequestError);
        }
        finally
        {
            endOfCheck.Set();
        }
    }

    [Fact]
    public async Task HttpClient_TheRequestTimeoutIncludesTheBody()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiHostHttpClientOptions { RequestTimeout = TimeSpan.Zero });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiHostHttpClientOptions { ConnectTimeout = TimeSpan.FromSeconds(-1) });

        using var client = CreateLoopbackClient(requestTimeout: TimeSpan.FromSeconds(1));
        using var silent = new LoopbackServer(response: null);
        using (var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client }))
        {
            Assert.Equal("HTTP-response-timeout", harness.GetError("client#send", harness.CreateRequest(silent.Authority, harness.CreateFields()).Request));
        }

        // The time is elapsed during the body, or before the headers on a slow machine
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc");
        var exception = await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            using var response = await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "http://" + server.Authority + "/"), CancellationToken.None);
            using var stream = await response.Content.ReadAsStreamAsync();
            await stream.CopyToAsync(Stream.Null);
        });
        Assert.IsType<TimeoutException>(exception.InnerException);

        // The body is read until its end otherwise
        using var complete = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 3\r\nContent-Type: text/plain\r\n\r\nabc");
        using var slowClient = CreateLoopbackClient(requestTimeout: TimeSpan.FromHours(1));
        using var completeRequest = new HttpRequestMessage(HttpMethod.Get, "http://" + complete.Authority + "/");
        using var completeResponse = await slowClient.SendAsync(completeRequest, CancellationToken.None);
        Assert.Equal("text/plain", completeResponse.Content.Headers.ContentType?.MediaType);
        Assert.Equal("abc", await completeResponse.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("4", "5", false)]
    [InlineData("4", "4, 5", false)]
    [InlineData("+4", null, false)]
    [InlineData("4", "4", true)]
    [InlineData("4", null, true)]
    public void HttpClient_TheContentLengthIsASingleValue(string first, string? second, bool valid)
    {
        using var server = new LoopbackServer("HTTP/1.1 204 No Content\r\n\r\n");
        using var client = CreateLoopbackClient();
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        var fields = harness.CreateFields(second is null ? [("content-length", first)] : [("content-length", first), ("Content-Length", second)]);
        using var writer = ComponentStreamWriter.Create(ComponentPrimitiveType.U8, out var contents);
        var (request, _) = harness.CreateRequest(server.Authority, fields, contents, method: "post");
        if (!valid)
        {
            Assert.Equal("HTTP-protocol-error", harness.GetError("client#send", request));
            Assert.Empty(server.Received);
            writer.Dispose();
            return;
        }

        var write = harness.Instance.Run(() => Task.FromResult(WriteAsync()));
        harness.Get("client#send", request);
        harness.Instance.Run(async () =>
        {
            await write;
            return 0;
        });
        var headers = string.Concat(server.Received).Split("\r\n");
        Assert.Equal("Content-Length: 4", Assert.Single(headers, header => header.StartsWith("content-length", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain("Transfer-Encoding: chunked", headers);

        async Task WriteAsync()
        {
            await writer.WriteAsync("test"u8.ToArray());
            writer.Dispose();
        }
    }

    [Fact]
    public void HttpClient_TheHeadersOfTheContentOfARequestWithoutBody()
    {
        using var server = new LoopbackServer("HTTP/1.1 204 No Content\r\n\r\n");
        using var client = CreateLoopbackClient();
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        harness.Get("client#send", harness.CreateRequest(server.Authority, harness.CreateFields(("content-type", "text/plain"), ("x-a", "b"))).Request);
        var text = string.Concat(server.Received);
        Assert.Contains("content-type: text/plain\r\n", text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("x-a: b\r\n", text, StringComparison.OrdinalIgnoreCase);

        // The server would wait for a body that is not sent
        Assert.Equal("HTTP-protocol-error", harness.GetError("client#send", harness.CreateRequest(server.Authority, harness.CreateFields(("content-length", "5"))).Request));
    }

    [Fact]
    public void HttpClient_TheFieldsOfAResponseAreNotSplit()
    {
        const string Server = "Apache/2.4.1 (Unix; a, b) OpenSSL/1.0.2g";
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nServer: " + Server + "\r\nCache-Control: max-age=60, private\r\nVary: a, b\r\nSet-Cookie: a=1\r\nSet-Cookie: b=2\r\nx-name: caf\u00E9\r\nDate: not a date\r\nContent-Length: 0\r\n\r\n");
        using var client = CreateLoopbackClient();
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        var response = harness.Get("client#send", harness.CreateRequest(server.Authority, harness.CreateFields()).Request);
        var fields = WasiComponentHarness.ToList(harness.Get("http#[method]fields.copy-all", harness.Get("http#[method]response.get-headers", response)));
        Assert.Contains(("server", Server), fields);
        Assert.Contains(("cache-control", "max-age=60, private"), fields);
        Assert.Contains(("vary", "a, b"), fields);
        Assert.Contains(("set-cookie", "a=1"), fields);
        Assert.Contains(("set-cookie", "b=2"), fields);
        Assert.Contains(("x-name", "caf\u00E9"), fields);
        Assert.Contains(("date", "not a date"), fields);
        Assert.Contains(("content-length", "0"), fields);
    }

    [Fact]
    public void HttpService_TheFieldsOfARequestAreNotSplit()
    {
        const string UserAgent = "Mozilla/5.0 (X11; Linux x86_64) Gecko/20100101 Firefox/140.0";
        using var harness = new WasiComponentHarness(new WasiOptions());
        (string Name, string Value)[] fields = [];
        harness.Handler = request =>
        {
            fields = WasiComponentHarness.ToList(harness.Get("http#[method]fields.copy-all", harness.Get("http#[method]request.get-headers", request)));
            return ValueTask.FromResult<ComponentValue?>(ComponentValue.Ok(harness.CreateResponse(harness.CreateFields(), contents: null)));
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
        request.Headers.UserAgent.ParseAdd(UserAgent);
        request.Headers.TryAddWithoutValidation("Cache-Control", "no-cache, max-age=0");
        using var response = harness.Context.HandleHttpRequest(harness.Instance, request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal([("user-agent", UserAgent), ("cache-control", "no-cache, max-age=0")], fields);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HttpService_AnErrorInTheTrailersIsNotASuccess(bool failed)
    {
        using var harness = new WasiComponentHarness(new WasiOptions());
        harness.Handler = request =>
        {
            var writer = ComponentStreamWriter.Create(ComponentPrimitiveType.U8, out var contents);
            _ = WriteAsync(writer);
            var trailers = failed
                ? ComponentValue.Error(ComponentValue.FromCase("HTTP-response-incomplete"))
                : ComponentValue.Ok(ComponentValue.Some(harness.CreateFields(("x-checksum", "1234"))));
            return ValueTask.FromResult<ComponentValue?>(ComponentValue.Ok(harness.CreateResponse(harness.CreateFields(), contents, trailers)));
        };

        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
        using var response = harness.Context.HandleHttpRequest(harness.Instance, request);
        if (failed)
        {
            Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
            Assert.Empty(await response.Content.ReadAsByteArrayAsync());
        }
        else
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("partial", await response.Content.ReadAsStringAsync());
            Assert.Equal("1234", Assert.Single(response.TrailingHeaders.GetValues("x-checksum")));
        }

        static async Task WriteAsync(ComponentStreamWriter writer)
        {
            await writer.WriteAsync("partial"u8.ToArray());
            writer.Dispose();
        }
    }

    [Theory]
    [InlineData("Content-Length: 100\r\n\r\npartial", false)]
    [InlineData("Transfer-Encoding: chunked\r\n\r\n7\r\npartial\r\n", false)]
    [InlineData("Content-Length: 8\r\n\r\ncomplete", true)]
    [InlineData("Transfer-Encoding: chunked\r\n\r\n8\r\ncomplete\r\n0\r\n\r\n", true)]
    public async Task HttpService_AForwardedResponseThatIsCutIsNotASuccess(string answer, bool complete)
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\n" + answer, close: true);
        using var client = CreateLoopbackClient();
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        var forwarded = harness.Get("client#send", harness.CreateRequest(server.Authority, harness.CreateFields()).Request);
        harness.Handler = _ => ValueTask.FromResult<ComponentValue?>(ComponentValue.Ok(forwarded));
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
        using var response = harness.Context.HandleHttpRequest(harness.Instance, request);
        Assert.Equal(complete ? HttpStatusCode.OK : HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal(complete ? "complete" : "", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public void HttpService_ExitIsAnError(int exitCode)
    {
        using var harness = new WasiComponentHarness(new WasiOptions());
        harness.Handler = _ => throw new WasiExitException(exitCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "http://localhost/");
        using var response = harness.Context.HandleHttpRequest(harness.Instance, request);
        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
    }

    [Fact]
    public void HttpFields_TheSizeIsLimited()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiOptions { MaxHttpFieldsSize = -1 });

        // A field counts for its name, its value and 64 bytes: 4 fields of 100 bytes
        var context = new WasiComponentContext(new WasiOptions { MaxHttpFieldsSize = 400 });
        using var harness = new WasiComponentHarness(context);
        var name = WasiComponentHarness.Text("name");
        var value = WasiComponentHarness.Bytes(new string('a', 32));
        var fields = harness.CreateFields(("name", new string('a', 32)), ("name", new string('b', 32)));
        var clone = harness.Get("http#[method]fields.clone", fields);
        Assert.Equal("size-exceeded", harness.GetError("http#[method]fields.append", fields, name, value));
        Assert.Equal("size-exceeded", harness.GetError("http#[method]fields.set", fields, name, ComponentValue.FromList([value, value, value])));
        Assert.HasCount(2, WasiComponentHarness.ToList(harness.Get("http#[method]fields.copy-all", fields)));
        Assert.Equal("size-exceeded", harness.GetError("http#[static]fields.from-list", ComponentValue.FromList([ComponentValue.FromTuple(name, value)])));

        // The fields that are deleted or dropped leave their place
        harness.Get("http#[method]fields.delete", fields, name);
        harness.Get("http#[method]fields.append", fields, name, value);
        harness.Drop("fields", clone);
        harness.CreateFields(("name", new string('a', 32)), ("name", new string('b', 32)), ("name", new string('c', 32)));
        Assert.Equal("size-exceeded", harness.GetError("http#[method]fields.append", fields, name, value));

        // The function has no error for the limit
        Assert.Throws<WasmTrapException>(() => harness.Call("http#[method]fields.clone", fields));
    }

    /// <summary>A content that never ends, and counts the instances that are open.</summary>
    private sealed class OpenContent : HttpContent
    {
        private readonly StrongBox<int> _open;
        private bool _disposed;

        public OpenContent(StrongBox<int> open)
        {
            _open = open;
            Interlocked.Increment(ref open.Value);
        }

        protected override Task<Stream> CreateContentReadStreamAsync() => Task.FromResult<Stream>(new ZeroStream());

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => throw new NotSupportedException();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_disposed)
            {
                _disposed = true;
                Interlocked.Decrement(ref _open.Value);
            }

            base.Dispose(disposing);
        }

        private sealed class ZeroStream : MemoryStream
        {
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                buffer.Span.Clear();
                return ValueTask.FromResult(buffer.Length);
            }
        }
    }

    [Fact]
    public void HttpClient_TheOpenRequestsAreLimitedAndClosedWithTheStore()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiOptions { MaxConcurrentHttpRequests = -1 });
        var open = new StrongBox<int>();
        var client = new WasiInMemoryHttpClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new OpenContent(open) }));
        var context = new WasiComponentContext(new WasiOptions { HttpClient = client, MaxConcurrentHttpRequests = 2 });
        for (var i = 0; i < 3; i++)
        {
            using var harness = new WasiComponentHarness(context);
            var first = harness.Get("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request);
            var second = harness.Get("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request);
            Assert.Equal("connection-limit-reached", harness.GetError("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request));
            Assert.Equal(2, open.Value);
            harness.Drop("response", first);
            Assert.Equal(1, open.Value);

            // One body is open and not consumed, the other one is read by the component when the store is disposed
            harness.ConsumeBody(second);
            harness.Get("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request);
            Assert.Equal(2, open.Value);
            harness.Dispose();
            Assert.Equal(0, open.Value);
        }
    }

    [Fact]
    public async Task HttpClient_DisposingTheStoreClosesTheConnections()
    {
        using var server = new LoopbackServer("HTTP/1.1 200 OK\r\nContent-Length: 10\r\n\r\nabc");
        using var client = CreateLoopbackClient();
        using (var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client }))
        {
            harness.Get("client#send", harness.CreateRequest(server.Authority, harness.CreateFields()).Request);
            Assert.False(server.ConnectionClosed.IsCompleted);
        }

        await server.ConnectionClosed.WaitAsync(TimeSpan.FromSeconds(30));

        // The request that waits for its response is cancelled too
        using var silent = new LoopbackServer(response: null);
        using (var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client }, () => ThrowWhen(!silent.Received.IsEmpty)))
        {
            var request = harness.CreateRequest(silent.Authority, harness.CreateFields()).Request;
            Assert.Throws<OperationCanceledException>(() => harness.Call("client#send", request));
            Assert.False(silent.ConnectionClosed.IsCompleted);
        }

        await silent.ConnectionClosed.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void HttpClient_TheMemoryOfTheBodiesThatAreNotReadIsLimited()
    {
        var client = new WasiInMemoryHttpClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new OpenContent(new StrongBox<int>()) }));
        var limits = new Components.WasiComponentLimits();
        var http = new Components.WasiHttp(client, maxResponseBodySize: 0, limits);
        using var harness = new WasiComponentHarness(new WasiComponentContext(), configure: imports => http.Define(imports, name => name + "@0.3.2"));
        var readers = new List<ComponentStreamReader>();
        for (var i = 0; i < 200; i++)
        {
            readers.Add(harness.ConsumeBody(harness.Get("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request)).Body);
        }

        // The host does not read a body before the component does
        Assert.Equal(0, limits.ReadBuffers.Size);
        harness.Instance.Run(async () =>
        {
            foreach (var reader in readers)
            {
                Assert.Equal(1, await reader.ReadAsync(new byte[1]));
            }

            return 0;
        });

        Assert.True(limits.ReadBuffers.Size is > 0 and <= Components.WasiReadBuffers.MaxSize + (200 * Components.WasiReadBuffers.MinChunkSize), "The size is " + limits.ReadBuffers.Size);
        Assert.Equal(1000, harness.Instance.Run(async () =>
        {
            var total = 0;
            while (total < 1000)
            {
                total += await readers[^1].ReadAsync(new byte[1000 - total]);
            }

            return total;
        }));
        harness.Dispose();
        Assert.Equal(0, limits.ReadBuffers.Size);
    }

    [Fact]
    public void HttpClient_AClientThatDoesNotReadTheBodyDoesNotBlockTheComponent()
    {
        var client = new WasiInMemoryHttpClient((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        var writer = ComponentStreamWriter.Create(ComponentPrimitiveType.U8, out var contents);
        var (request, transmission) = harness.CreateRequest("example.com", harness.CreateFields(), contents, method: "post");
        harness.Get("client#send", request);
        harness.Instance.Run(async () =>
        {
            while (!writer.IsReaderDropped)
            {
                await writer.WriteAsync(new byte[1000]);
            }

            return 0;
        });
        writer.Dispose();
        Assert.True(harness.Instance.Run(() => transmission.AsFutureReader().ReadAsync().AsTask())!.Value.IsCase("ok"));
    }

    [Fact]
    public void HttpClient_TheErrorsHaveNoDetailOfTheHost()
    {
        var client = new WasiInMemoryHttpClient((_, _) => throw new InvalidOperationException("/home/user/secret"));
        using var harness = new WasiComponentHarness(new WasiOptions { HttpClient = client });
        var error = harness.Call("client#send", harness.CreateRequest("example.com", harness.CreateFields()).Request)!.Value.Payload!.Value;
        Assert.Equal("internal-error", error.CaseName);
        Assert.Equal("InvalidOperationException", error.Payload!.Value.Payload!.Value.AsString());
    }

    [Theory]
    [InlineData("clock3#wait-for")]
    [InlineData("client#send")]
    [InlineData("lookup#resolve-addresses")]
    public void DisposingTheStoreReleasesTheMemoryOfThePendingFunctions(string function)
    {
        // The timer, the task of the client and the one of the network stay reachable: they do not keep the store
        var time = new FakeTimeProvider();
        var network = new PendingNetwork();
        var requests = new ConcurrentQueue<Task>();
        var client = new WasiInMemoryHttpClient((_, _) =>
        {
            var response = new TaskCompletionSource<HttpResponseMessage>();
            requests.Enqueue(response.Task);
            return response.Task;
        });
        var store = RunAndDispose(function, new WasiOptions { TimeProvider = time, Network = network, HttpClient = client });
        for (var i = 0; i < 100 && store.IsAlive; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Thread.Sleep(10);
        }

        GC.KeepAlive(time);
        GC.KeepAlive(network);
        GC.KeepAlive(requests);
        Assert.False(store.IsAlive);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static WeakReference RunAndDispose(string function, WasiOptions options)
        {
            var stop = false;
            using var harness = new WasiComponentHarness(options, () => ThrowWhen(stop));
            var argument = function switch
            {
                "clock3#wait-for" => ComponentValue.FromU64(1_000_000_000_000),
                "client#send" => harness.CreateRequest("example.com", harness.CreateFields()).Request,
                _ => WasiComponentHarness.Text("example.com"),
            };
            stop = true;
            Assert.Throws<OperationCanceledException>(() => harness.Call(function, argument));
            return new WeakReference(harness.Store);
        }
    }

    [Theory]
    [InlineData("content-type", true)]
    [InlineData("X-Custom_1!", true)]
    [InlineData("", false)]
    [InlineData("bad name", false)]
    [InlineData("bad:name", false)]
    public void HttpSyntax_FieldNames(string name, bool valid) => Assert.Equal(valid, Components.WasiHttpSyntax.IsValidFieldName(name));

    [Theory]
    [InlineData("[fe80::1%3]", true)]
    [InlineData("[fe80::1%eth0]:8080", true)]
    [InlineData("user@[fe80::1%25en0.1]:443", true)]
    [InlineData("[fe80::1%a-._~!$&'()*+,;=:b]", true)]
    [InlineData("[::ffff:192.0.2.1]", true)]
    [InlineData("user@[::%\0\v\0" + "1]:443", false)]
    [InlineData("[fe80::1%a\r\nb]", false)]
    [InlineData("[fe80::1%a\tb]", false)]
    [InlineData("[fe80::1%a b]", false)]
    [InlineData("[fe80::1%a/b]", false)]
    [InlineData("[fe80::1%a?b]", false)]
    [InlineData("[fe80::1%a#b]", false)]
    [InlineData("[fe80::1%a\\b]", false)]
    [InlineData("[fe80::1%a[b]", false)]
    [InlineData("[fe80::1%a\u007Fb]", false)]
    [InlineData("[fe80::1%aéb]", false)]
    public void HttpSyntax_AuthorityWithIPv6Address(string authority, bool valid) => Assert.Equal(valid, Components.WasiHttpSyntax.IsValidAuthority(authority));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_OpenDirectoryReplacedByASymbolicLinkCannotLeaveTheDirectory(bool rename)
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("secret.txt", "secret");
        try
        {
            File.CreateSymbolicLink(directory.GetFullPath("probe"), "target");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        var fileSystem = new WasiHostFileSystem(directory.CreateDirectory("root"));
        var root = new Components.WasiFileDescriptor(fileSystem, "", isDirectory: true, stream: null, canRead: true, canWrite: false, canMutate: true);
        Components.WasiComponentFiles.CreateDirectoryAt(root, "w");
        Components.WasiComponentFiles.CreateDirectoryAt(root, "w/a");
        var held = Components.WasiComponentFiles.OpenAt(root, follow: false, "w/a", create: false, mustBeDirectory: true, exclusive: false, truncate: false, read: true, write: false, mutate: true);
        if (rename)
        {
            Components.WasiComponentFiles.RenameAt(root, "w/a", root, "moved");
        }
        else
        {
            Components.WasiComponentFiles.RemoveDirectoryAt(root, "w/a");
        }

        Components.WasiComponentFiles.RemoveDirectoryAt(root, "w");

        // The component puts a link to the parent of the root at the path of the directory it holds open: the link is
        // created in a deeper directory, where its target is inside the root, then its directory is moved up
        Components.WasiComponentFiles.CreateDirectoryAt(root, "deep");
        Components.WasiComponentFiles.CreateDirectoryAt(root, "deep/w");
        Components.WasiComponentFiles.SymlinkAt(root, "../..", "deep/w/a");
        Components.WasiComponentFiles.RenameAt(root, "deep/w", root, "w");

        // A link moved alone is checked again: its target must stay inside the root from its new directory
        Components.WasiComponentFiles.CreateDirectoryAt(root, "d");
        Components.WasiComponentFiles.SymlinkAt(root, "..", "d/link");
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.RenameAt(root, "d/link", root, "link")).Errno);

        // The descriptor holds the directory itself, which was moved or removed, or its path, which is a link
        var errno = fileSystem.KeepsOpenDirectories ? WasiErrno.NoEntry : WasiErrno.NotCapable;
        Assert.Equal(errno, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.OpenAt(held, follow: true, "secret.txt", create: false, mustBeDirectory: false, exclusive: false, truncate: false, read: true, write: false, mutate: false)).Errno);
        Assert.Equal(errno, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.StatAt(held, follow: true, "secret.txt")).Errno);
        if (fileSystem.KeepsOpenDirectories && rename)
        {
            Components.WasiComponentFiles.OpenAt(held, follow: true, "created.txt", create: true, mustBeDirectory: false, exclusive: false, truncate: true, read: false, write: true, mutate: false).Close();
            Assert.Equal("created.txt", Assert.Single(Components.WasiComponentFiles.ReadDirectory(held)).Name);
            Assert.Equal(WasiFileType.RegularFile, fileSystem.GetStat("moved/created.txt")?.Type);
        }
        else
        {
            Assert.Equal(errno, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.OpenAt(held, follow: true, "created.txt", create: true, mustBeDirectory: false, exclusive: false, truncate: true, read: false, write: true, mutate: false)).Errno);
        }

        if (!fileSystem.KeepsOpenDirectories)
        {
            Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.ReadDirectory(held)).Errno);
        }

        Assert.False(File.Exists(directory.GetFullPath("created.txt")));
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.SymlinkAt(root, "../secret.txt", "escape")).Errno);
    }

    private static Components.WasiFileDescriptor OpenRoot(WasiFileSystem fileSystem, int maxOpenFiles = 100) =>
        Components.WasiFileDescriptor.CreatePreopened(fileSystem, new Components.WasiComponentFileLimits(maxOpenFiles, int.MaxValue), store: null);

    private static Components.WasiFileDescriptor OpenFile(Components.WasiFileDescriptor directory, string path, bool create) =>
        Components.WasiComponentFiles.OpenAt(directory, follow: true, path, create, mustBeDirectory: false, exclusive: false, truncate: false, read: true, write: create, mutate: false);

    [Fact]
    public void Files_ThePathsAndTheTargetsAreLimited()
    {
        var root = OpenRoot(new WasiInMemoryFileSystem());
        var path = string.Concat(Enumerable.Repeat("./", WasiImplementation.MaxPathLength / 2));
        Assert.Equal(WasiFileType.Directory, Components.WasiComponentFiles.StatAt(root, follow: true, path).Type);
        var errno = Assert.Throws<WasiException>(() => Components.WasiComponentFiles.StatAt(root, follow: true, path + ".")).Errno;
        Assert.Equal(WasiErrno.NameTooLong, errno);
        Assert.Equal("name-too-long", Components.WasiComponentFiles.GetErrorCode(errno));

        Components.WasiComponentFiles.SymlinkAt(root, path, "link");
        Assert.Equal(WasiFileType.Directory, Components.WasiComponentFiles.StatAt(root, follow: true, "link").Type);
        Assert.Equal(WasiErrno.NameTooLong, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.SymlinkAt(root, path + ".", "link2")).Errno);

        // The limit is in bytes
        Assert.Equal(WasiErrno.NameTooLong, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.SymlinkAt(root, new string('é', 2049), "link2")).Errno);
    }

    [Fact]
    public void Files_TheOpenFilesAreLimited()
    {
        var files = new WasiInMemoryFileSystem();
        var root = OpenRoot(files, maxOpenFiles: 3);
        var first = OpenFile(root, "a.txt", create: true);
        var directory = Components.WasiComponentFiles.OpenAt(root, follow: false, ".", create: false, mustBeDirectory: true, exclusive: false, truncate: false, read: true, write: false, mutate: true);

        // The descriptors that a directory opens count together, and the refused file is not created
        var errno = Assert.Throws<WasiException>(() => OpenFile(directory, "b.txt", create: true)).Errno;
        Assert.Equal(WasiErrno.TooManyOpenFiles, errno);
        Assert.Equal("insufficient-memory", Components.WasiComponentFiles.GetErrorCode(errno));
        Assert.Null(files.GetStat("b.txt"));

        // A failure does not count, and a descriptor counts until it is closed
        first.Close();
        first.Close();
        Assert.Equal(WasiErrno.NoEntry, Assert.Throws<WasiException>(() => OpenFile(root, "missing", create: false)).Errno);
        using (var stream = OpenFile(root, "b.txt", create: true).GetStream())
        {
            Assert.Equal(3, root.Limits.OpenFileCount);
        }

        Assert.Throws<WasiException>(() => OpenFile(root, "a.txt", create: false));

        // The descriptors of the preopened directories count too: the function that returns them has no error
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore();
        using var storeDisposed = new CancellationTokenSource();
        var state = new Components.WasiComponentState(new WasiOptions { MaxOpenFiles = 3, PreopenedDirectories = [new WasiPreopenedDirectory("/a", files), new WasiPreopenedDirectory("/b", files)] });
        var preopens = state.OpenPreopens(store, storeDisposed.Token).ToList();
        Assert.Equal(["/a", "/b"], preopens.Select(preopen => preopen.GuestPath));
        Assert.Throws<WasmTrapException>(() => state.OpenPreopens(store, storeDisposed.Token));
        preopens[0].Descriptor.Close();
        preopens[1].Descriptor.Close();
        preopens = state.OpenPreopens(store, storeDisposed.Token).ToList();

        // The store closes the descriptors that the component keeps
        var file = OpenFile(preopens[0].Descriptor, "a.txt", create: false);
        Assert.Equal(3, state.FileLimits.OpenFileCount);
        storeDisposed.Cancel();
        Assert.Equal(0, state.FileLimits.OpenFileCount);
        Assert.True(file.IsClosed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Files_RenameToTheSameEntry(bool host)
    {
        using var directory = TemporaryDirectory.Create();
        WasiFileSystem files = host ? new WasiHostFileSystem(directory.FullPath) : new WasiInMemoryFileSystem();
        var root = OpenRoot(files);
        Components.WasiComponentFiles.CreateDirectoryAt(root, "foo");
        OpenFile(root, "foo/a.txt", create: true).Close();

        // The case of a name changes, also where the file system ignores it
        Components.WasiComponentFiles.RenameAt(root, "foo", root, "Foo");
        Assert.Equal("Foo", Assert.Single(files.EnumerateDirectory("")).Name);
        Assert.Equal("a.txt", Assert.Single(files.EnumerateDirectory("Foo")).Name);

        // The hard links of a file stay
        Components.WasiComponentFiles.LinkAt(root, follow: false, "Foo/a.txt", root, "b.txt");
        Components.WasiComponentFiles.RenameAt(root, "Foo/a.txt", root, "b.txt");
        Assert.Equal(["Foo", "b.txt"], files.EnumerateDirectory("").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(2UL, files.GetStat("Foo/a.txt")!.Value.LinkCount);
        var first = OpenFile(root, "Foo/a.txt", create: false);
        var second = OpenFile(root, "b.txt", create: false);
        Assert.True(Components.WasiComponentFiles.IsSameObject(first, second));
        first.Close();
        second.Close();
        Assert.False(Components.WasiComponentFiles.IsSameObject(root, Components.WasiComponentFiles.OpenAt(root, follow: false, "Foo", create: false, mustBeDirectory: true, exclusive: false, truncate: false, read: true, write: false, mutate: true)));
    }

    [Fact]
    public void Files_SameObjectWithoutSerialNumbers()
    {
        // The file system of the application does not give the serial numbers of its files: only their paths are compared
        var root = OpenRoot(new FileSystemWithoutInodes());
        Components.WasiComponentFiles.CreateDirectoryAt(root, "d");
        Components.WasiFileDescriptor OpenDirectory() => Components.WasiComponentFiles.OpenAt(root, follow: false, "d", create: false, mustBeDirectory: true, exclusive: false, truncate: false, read: true, write: false, mutate: true);
        var directory = OpenDirectory();
        var file = OpenFile(root, "d/a.txt", create: true);
        var other = OpenFile(root, "b.txt", create: true);
        Assert.True(Components.WasiComponentFiles.IsSameObject(file, OpenFile(directory, "a.txt", create: false)));
        Assert.True(Components.WasiComponentFiles.IsSameObject(directory, OpenDirectory()));
        Assert.False(Components.WasiComponentFiles.IsSameObject(file, other));
        Assert.False(Components.WasiComponentFiles.IsSameObject(file, directory));
        Assert.False(Components.WasiComponentFiles.IsSameObject(root, directory));
    }

    private sealed class FileSystemWithoutInodes : WasiFileSystem
    {
        private readonly WasiInMemoryFileSystem _files = new();

        public override WasiFileStat? GetStat(string path) => _files.GetStat(path) is { } stat ? stat with { Inode = 0 } : null;

        public override string ReadSymbolicLink(string path) => _files.ReadSymbolicLink(path);

        public override Stream OpenFile(string path, FileMode mode, FileAccess access) => _files.OpenFile(path, mode, access);

        public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path) => _files.EnumerateDirectory(path).Select(entry => entry with { Inode = 0 });

        public override void CreateDirectory(string path) => _files.CreateDirectory(path);

        public override void DeleteDirectory(string path) => _files.DeleteDirectory(path);

        public override void DeleteFile(string path) => _files.DeleteFile(path);

        public override void Move(string sourcePath, string destinationPath) => _files.Move(sourcePath, destinationPath);

        public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => _files.SetTimes(path, lastAccessTime, lastWriteTime);
    }

    [Fact]
    public void Files_ListingKeepsTheEntriesThatAreDeleted()
    {
        var files = new WasiInMemoryFileSystem();
        for (var i = 0; i < 100; i++)
        {
            files.AddFile($"file{i:D3}", "a"u8);
        }

        var root = OpenRoot(files);
        using (var listing = Components.WasiComponentFiles.ListDirectory(root))
        {
            Assert.NotEqual(0, root.Limits.ListingSize);
            for (var i = 0; i < 100; i++)
            {
                var name = listing.Next()!.Value.Name;
                Assert.Equal($"file{i:D3}", name);
                Components.WasiComponentFiles.UnlinkFileAt(root, name);
            }

            Assert.Null(listing.Next());
        }

        Assert.Equal(0, root.Limits.ListingSize);
        Assert.Equal(0, files.EntryCount);
    }

    [Fact]
    public void Files_TheListingsOfTheDirectoriesAreLimited()
    {
        var limits = new Components.WasiComponentFileLimits(maxOpenFiles: 10, maxTransferSize: 10);
        List<WasiDirectoryEntry> entries = [.. Enumerable.Repeat(new WasiDirectoryEntry(new string('n', 1024 * 1024), WasiFileType.RegularFile, 0), 20)];
        var first = new Components.WasiDirectoryListing(limits, entries);
        Assert.Equal(WasiErrno.NoMemory, Assert.Throws<WasiException>(() => new Components.WasiDirectoryListing(limits, entries)).Errno);
        first.Dispose();
        first.Dispose();
        new Components.WasiDirectoryListing(limits, entries).Dispose();
        Assert.Equal(0, limits.ListingSize);
    }

    [Fact]
    public void HttpSyntax()
    {
        Assert.True(Components.WasiHttpSyntax.IsValidFieldValue("text/plain; charset=utf-8\t"u8));
        Assert.False(Components.WasiHttpSyntax.IsValidFieldValue("a\r\nb"u8));
        Assert.False(Components.WasiHttpSyntax.IsValidFieldValue([0x7F]));
        Assert.True(Components.WasiHttpSyntax.IsForbiddenHeader("Transfer-Encoding"));
        Assert.False(Components.WasiHttpSyntax.IsForbiddenHeader("content-length"));

        Assert.True(Components.WasiHttpSyntax.IsValidPathWithQuery("/a/b?c=d&e"));
        Assert.True(Components.WasiHttpSyntax.IsValidPathWithQuery("?foo"));
        Assert.True(Components.WasiHttpSyntax.IsValidPathWithQuery("/café"));
        Assert.False(Components.WasiHttpSyntax.IsValidPathWithQuery("a/b"));
        Assert.False(Components.WasiHttpSyntax.IsValidPathWithQuery("/a b"));
        Assert.False(Components.WasiHttpSyntax.IsValidPathWithQuery("/<"));
        Assert.Equal("/a", Components.WasiHttpSyntax.RemoveFragment("/a#b"));

        Assert.True(Components.WasiHttpSyntax.IsValidAuthority("example.com:8080"));
        Assert.True(Components.WasiHttpSyntax.IsValidAuthority("user@[::1]:443"));
        Assert.False(Components.WasiHttpSyntax.IsValidAuthority("example.com/path"));
        Assert.False(Components.WasiHttpSyntax.IsValidAuthority("example.com:99999"));
        Assert.False(Components.WasiHttpSyntax.IsValidAuthority("[not-ipv6]"));

        Assert.True(Components.WasiHttpSyntax.IsValidScheme("coap+tcp"));
        Assert.False(Components.WasiHttpSyntax.IsValidScheme("1http"));
        Assert.True(Components.WasiHttpSyntax.IsValidStatusCode(599));
        Assert.False(Components.WasiHttpSyntax.IsValidStatusCode(600));
    }
}
