namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>Something that waits for scripts which may be stopped because they exceed a limit (see <see cref="DomEventLoop.AddScriptStopObserver"/>).</summary>
internal interface IScriptStopObserver
{
    /// <summary>Called when a script was stopped, in its task.</summary>
    void OnScriptStopped();

    /// <summary>
    /// Called each time the worker has no task, no timer and no pending operation, once a script was stopped: only another thread
    /// can make it run (e.g. a message of a page).
    /// </summary>
    void OnIdle();
}
