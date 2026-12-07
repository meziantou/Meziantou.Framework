namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>
/// The time an event loop spent in its tasks, its scripts and its layouts since its metrics were enabled (see
/// <see cref="Dom.DomEventLoop.EnableMetrics"/>), e.g. for the <c>Performance.getMetrics</c> command of the DevTools protocol.
/// They are updated on the thread of the event loop, and must be read on that thread.
/// </summary>
internal sealed class EventLoopMetrics
{
    private long _taskTicks;
    private long _scriptTicks;
    private long _layoutTicks;

    /// <summary>Gets the number of layouts of the documents of the event loop.</summary>
    public long LayoutCount { get; private set; }

    /// <summary>Gets the time spent in the tasks of the event loop (a task that runs while a task spins the event loop is part of it).</summary>
    public TimeSpan TaskDuration => TimeSpan.FromTicks(_taskTicks);

    /// <summary>Gets the time spent running the scripts (a script that runs while a script runs is part of it).</summary>
    public TimeSpan ScriptDuration => TimeSpan.FromTicks(_scriptTicks);

    /// <summary>Gets the time spent in the layouts of the documents.</summary>
    public TimeSpan LayoutDuration => TimeSpan.FromTicks(_layoutTicks);

    internal void AddTask(TimeSpan elapsed) => _taskTicks += elapsed.Ticks;

    internal void AddScript(TimeSpan elapsed) => _scriptTicks += elapsed.Ticks;

    internal void AddLayout(TimeSpan elapsed)
    {
        LayoutCount++;
        _layoutTicks += elapsed.Ticks;
    }
}
