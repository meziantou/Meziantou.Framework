using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Tests;

/// <summary>Keeps threads of the pool available for the asynchronous operations that the tests wait for.</summary>
/// <remarks>
/// xUnit.net runs one test per processor at once, on the threads of the pool, and most of the tests run a script or a layout
/// synchronously. By default, the pool starts without delay as many threads as there are processors: the tests can use all of
/// them. The work queued by the other threads (e.g. the event loop of a worker that wakes up the one of the page) and the
/// timers then wait until the pool adds a thread, which takes tens of seconds when other processes use the processors.
/// </remarks>
internal static class ThreadPoolInitializer
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        ThreadPool.GetMinThreads(out var workerThreads, out var completionPortThreads);
        ThreadPool.SetMinThreads(Math.Max(workerThreads, Environment.ProcessorCount * 4), completionPortThreads);
    }
}
