using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Tests;

/// <summary>Creates the browsing contexts of a test, and disposes them (and their event loops) at the end of the test.</summary>
internal sealed class BrowsingContextScope : IDisposable
{
    private readonly List<BrowsingContext> _contexts = [];

    /// <summary>Gets the event loop of the last browsing context created by the scope.</summary>
    public DomEventLoop EventLoop => _contexts[^1].EventLoop;

    public BrowsingContext Create(BrowsingContextOptions? options = null)
    {
        var context = new BrowsingContext(options);
        _contexts.Add(context);
        return context;
    }

    /// <summary>
    /// Runs the tasks of the event loop until the condition is true: the loads, the timers and the reports complete on other
    /// threads, so the test waits for the state it checks instead of a fixed time.
    /// </summary>
    public async Task WaitUntilAsync(Func<bool> condition, Func<string> describe)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (true)
        {
            EventLoop.RunUntilIdle();
            if (condition())
                return;

            if (DateTime.UtcNow > deadline)
                throw new TimeoutException(describe());

            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    public void Dispose()
    {
        foreach (var context in _contexts)
        {
            context.Dispose();
        }

        _contexts.Clear();
    }
}
