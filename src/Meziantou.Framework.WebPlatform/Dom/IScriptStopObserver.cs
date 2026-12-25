namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>Something that waits for scripts which may be stopped because they exceed a limit (see <see cref="DomEventLoop.AddScriptStopObserver"/>).</summary>
internal interface IScriptStopObserver
{
    /// <summary>Called when a script was stopped, in its task.</summary>
    void OnScriptStopped();
}
