using System.Diagnostics.Metrics;

namespace Meziantou.Framework.WasmEngine;

/// <summary>Options of a <see cref="WasmRuntime"/>.</summary>
public sealed class WasmRuntimeOptions
{
    /// <summary>
    /// Gets the maximum size of the stack of the WebAssembly code, in bytes. The default is 512 KiB. A deeper recursion
    /// traps with <see cref="WasmTrapKind.StackOverflow"/>.
    /// </summary>
    public int MaxStackSize { get; init; } = 512 * 1024;

    /// <summary>
    /// Gets the interval at which the running WebAssembly code calls <see cref="WasmStoreOptions.CheckInterrupt"/>. The
    /// default is 10 milliseconds. A thread shared by the runtimes of the process measures the interval; it runs only while a
    /// store with a <see cref="WasmStoreOptions.CheckInterrupt"/> action exists (it is not disposed or collected). On the
    /// platforms that have no threads (the browser), the running code reads the clock itself.
    /// </summary>
    public TimeSpan InterruptionCheckInterval { get; init; } = TimeSpan.FromMilliseconds(10);

    /// <summary>
    /// Gets the maximum size of a memory, in bytes. The default and the upper limit is the maximum length of a .NET array
    /// (the bytes of the memories are .NET arrays): a memory that would be larger cannot grow. The bytes of a shared memory
    /// are allocated for its maximum size, limited by this value: a shared memory cannot grow beyond.
    /// </summary>
    public long MaxMemorySize { get; init; } = Array.MaxLength;

    /// <summary>
    /// Gets the number of calls after which a function is compiled to .NET code, when the platform supports dynamic code
    /// (see <see cref="System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported"/>); before, and on the
    /// platforms that do not support it (Native AOT), the function is interpreted. The default is 100; 0 compiles the
    /// functions on their first call, and a negative value disables the compilation. A running call whose loops ran 100
    /// times this number of iterations continues in .NET code (on-stack replacement).
    /// </summary>
    public int CompilationThreshold { get; init; } = 100;

    /// <summary>
    /// Gets the maximum size of the binary of a module or of a component, in bytes. The default is 1 GiB, the limit of the
    /// JavaScript API of WebAssembly. The memory of a compiled module can be tens of times the size of its binary (see
    /// <see cref="WasmModule.EstimatedMemorySize"/>): set a smaller limit when the modules are not trusted.
    /// </summary>
    /// <remarks>
    /// A module that exceeds this limit, or one of the other limits of the modules, is not valid: the compilation throws a
    /// <see cref="WasmCompileException"/>, and <see cref="WasmRuntime.Validate(ReadOnlySpan{byte})"/> returns
    /// <see langword="false"/>. The limits apply to each core module of a component.
    /// </remarks>
    public long MaxModuleSize { get; init; } = 1024L * 1024 * 1024;

    /// <summary>
    /// Gets the maximum number of types of a module. The default is 1,000,000, the limit of the JavaScript API of WebAssembly.
    /// </summary>
    public int MaxModuleTypes { get; init; } = 1_000_000;

    /// <summary>
    /// Gets the maximum number of functions of a module, including the imported ones. The default is 1,000,000, the limit of
    /// the JavaScript API of WebAssembly.
    /// </summary>
    public int MaxModuleFunctions { get; init; } = 1_000_000;

    /// <summary>
    /// Gets the maximum number of tables of a module, including the imported ones. The default is 100,000, the limit of the
    /// JavaScript API of WebAssembly.
    /// </summary>
    public int MaxModuleTables { get; init; } = 100_000;

    /// <summary>
    /// Gets the maximum number of memories of a module, including the imported ones. The default is 100, the limit of the
    /// JavaScript API of WebAssembly.
    /// </summary>
    public int MaxModuleMemories { get; init; } = 100;

    /// <summary>The number of loop iterations of an interpreted function after which a running call continues in .NET code (OSR), or null for 100 times <see cref="CompilationThreshold"/> (the tests set it).</summary>
    internal int? OsrThreshold { get; init; }

    /// <summary>Whether the machines check the interruption at each iteration of the loops, instead of when the timer asks for it (the tests set it).</summary>
    internal bool InterruptsAllLoops { get; init; }

    /// <summary>Whether the machines read the clock themselves, as on the platforms that have no threads (the tests set it).</summary>
    internal bool PollsInterruptions { get; init; }

    /// <summary>
    /// Gets the factory of the <see cref="Meter"/> of the metrics of the runtime (see the <c>Meziantou.Framework.WasmEngine</c>
    /// meter), or <see langword="null"/> to use a meter shared by the runtimes.
    /// </summary>
    public IMeterFactory? MeterFactory { get; init; }
}

/// <summary>Options of a <see cref="WasmStore"/> (see <see cref="WasmRuntime.CreateStore"/>).</summary>
public sealed class WasmStoreOptions
{
    /// <summary>
    /// Gets the action called periodically while WebAssembly code of the store runs (see
    /// <see cref="WasmRuntimeOptions.InterruptionCheckInterval"/>): it throws to interrupt the code, and the exception is
    /// thrown by the call into WebAssembly (e.g. a timeout, or <see cref="CancellationToken.ThrowIfCancellationRequested"/>).
    /// The host functions that wait call it too (<see cref="WasmStore.CheckInterrupt"/>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// The code calls the action when it starts a function that makes calls or has loops, at the end of an iteration of a loop,
    /// after an instruction that writes a range of a memory, a table or an array, and while it waits
    /// (<c>memory.atomic.wait32</c>, <c>memory.atomic.wait64</c>). One instruction is not interrupted: filling a memory of 2 GiB
    /// takes a part of a second.
    /// </para>
    /// <para>
    /// For a timeout, compare the time in the action. A <see cref="CancellationTokenSource"/> created with a delay is canceled by a
    /// thread of the thread pool: the cancellation is late when the code to interrupt uses all these threads.
    /// </para>
    /// </remarks>
    public Action? CheckInterrupt { get; init; }

    /// <summary>
    /// Gets a value indicating whether the code can block its thread with <c>memory.atomic.wait32</c> and
    /// <c>memory.atomic.wait64</c>. The default is <see langword="true"/>. Otherwise, these instructions trap: set
    /// <see langword="false"/> when the thread must not be blocked by the code, such as the thread of a user interface. They always trap on
    /// the browser, which cannot block a thread.
    /// </summary>
    public bool AllowBlockingWaits { get; init; } = true;

    /// <summary>
    /// Gets the allocator of the bytes of the shared memories created by the store, or <see langword="null"/> for the default
    /// blocks: the virtual memory of a memory of 1 MiB or more is reserved for its maximum size and committed as it grows (on
    /// Windows, Linux and macOS), and the other memories are pinned .NET arrays.
    /// </summary>
    public WasmSharedMemoryAllocator? SharedMemoryAllocator { get; init; }

    /// <summary>
    /// Gets the action called before a memory uses more native memory, when a module is instantiated and by <c>memory.grow</c>,
    /// with the number of bytes that it adds. The host counts them, or throws to refuse them: the exception is thrown by the
    /// instantiation or by the running code. The bytes of the other memories are .NET arrays, or the ones of
    /// <see cref="SharedMemoryAllocator"/>.
    /// </summary>
    internal Action<long>? NativeMemoryAllocating { get; init; }

    /// <summary>
    /// Gets the maximum number of elements of a table: a table that would be larger cannot grow (<c>table.grow</c> returns
    /// -1). The default is 10,000,000, the limit of the JavaScript API of WebAssembly.
    /// </summary>
    public long MaxTableElements { get; init; } = 10_000_000;

    /// <summary>
    /// Gets the maximum size, in bytes, of all the memories that the store creates: its instances, and
    /// <see cref="WasmStore.CreateMemory"/>. The default is 16 GiB. When a memory would exceed it, <c>memory.grow</c> returns -1, and
    /// the instantiation throws a <see cref="WasmAllocationException"/>.
    /// </summary>
    /// <remarks>
    /// The size of a memory is the one that the code sees: the host uses more while a memory grows (its bytes are copied to a larger
    /// block, which has at most 64 MiB of spare bytes). A shared memory whose bytes are a pinned .NET array counts for its maximum
    /// size. A memory counts until it is collected: when the limit is reached, the store collects the memories that are not used anymore before it fails.
    /// </remarks>
    public long MaxTotalMemorySize { get; init; } = 16L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum number of elements of all the tables that the store creates: its instances, and
    /// <see cref="WasmStore.CreateTable(WasmTableType, WasmValue)"/>. The default is 50,000,000 (each element uses 8 bytes). When a table would exceed
    /// it, <c>table.grow</c> returns -1, and the instantiation throws a <see cref="WasmAllocationException"/>. A table counts until it is
    /// collected, with the instance that creates it.
    /// </summary>
    public long MaxTotalTableElements { get; init; } = 50_000_000;

    /// <summary>
    /// Gets the maximum number of instances of the store. The default is 100,000. The instantiation throws a
    /// <see cref="WasmAllocationException"/> when there are more. An instance counts until it is collected: when the limit is reached, the
    /// store collects the instances that are not used anymore before it fails.
    /// </summary>
    public int MaxInstances { get; init; } = 100_000;

    /// <summary>
    /// Gets the maximum size, in bytes, of the structs, the arrays, the exceptions and the <c>i31</c> references that the code of the store
    /// creates and still uses. The default is 4 GiB. The instruction that creates an object traps when the objects are larger.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The limit is approximate. The .NET garbage collector manages these objects, and does not tell which ones it
    /// frees. The store estimates their size from a random sample of the allocations: the error is usually less than 10%, and the
    /// estimate includes the headers of the .NET objects. The objects can also exceed the limit by an eighth between two checks.
    /// An array of 1 KiB or more that is larger than the limit is not allocated.
    /// </para>
    /// <para>
    /// When the estimate reaches the limit, the store runs the garbage collector to find the objects that are still used. A limit
    /// close to the size that the code really uses makes these collections frequent: they also collect the objects of the host.
    /// </para>
    /// </remarks>
    public long MaxGcObjectsSize { get; init; } = 4L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum size, in bytes, of the .NET objects of the values that a call copies from the memory of a component:
    /// the arguments of a function that the component imports, the result of a function that it exports, or the elements that
    /// one read of a stream or a future takes. The size is approximate, and it is checked before the objects are created: the
    /// call traps when the values are larger. The default is 512 MiB. A component can describe a huge number of values with a
    /// small memory (nested lists that have the same address): a larger limit lets it use more memory of the host.
    /// </summary>
    public long MaxComponentValuesSize { get; init; } = 512L * 1024 * 1024;

    /// <summary>
    /// Gets the maximum number of component instances that one call to <see cref="WasmStore.InstantiateComponent"/> creates: the
    /// instance of the component and the ones of the components it contains or imports. The call traps when the component has
    /// more instances. The default is 10,000. A component of a few hundred bytes can describe billions of instances (each
    /// nested component instantiates the previous one twice).
    /// </summary>
    public int MaxComponentInstances { get; init; } = 10_000;

    /// <summary>
    /// Gets the maximum number of handles that the components of the store have at the same time: the resources, the streams, the
    /// futures, the waitable sets, the error contexts, the asynchronous calls and the threads. The function that would create
    /// another one traps. The default is 1,000,000.
    /// </summary>
    public int MaxComponentHandles { get; init; } = 1_000_000;

    /// <summary>
    /// Gets the maximum number of operating system threads that the components of the store use at the same time. A thread of a
    /// component and an asynchronous call use one while their code is suspended before it returns; a function that waits with
    /// its callback does not use one. The call that would need another one traps. The default is 1,024.
    /// </summary>
    public int MaxComponentThreads { get; init; } = 1_024;

    /// <summary>
    /// Gets the maximum size, in bytes, of the messages of the error contexts that the components of the store have at the same
    /// time. The size is approximate, and a message counts once per handle. The function that would create a larger one traps.
    /// The default is 64 MiB.
    /// </summary>
    public long MaxComponentErrorContextsSize { get; init; } = 64L * 1024 * 1024;
}
