using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>
/// The limits of the running script (its timeout, its memory limit, the cancellation of the host), for the work of the
/// platform that a script starts: the engine checks them by itself only between two instructions of the script.
/// </summary>
internal static class RunningScript
{
    /// <summary>
    /// Gets the action to call periodically by a long operation: it throws when the running script must stop. It is null when
    /// no script is running (the operation is called by the host).
    /// </summary>
    public static Action? InterruptCheck => Engine is { } engine ? engine.CheckInterrupt : null;

    /// <summary>Throws when allocating <paramref name="byteCount"/> bytes would exceed the memory limit of the running script.</summary>
    public static void EnsureCanAllocate(long byteCount) => Engine?.EnsureCanAllocate(byteCount);

    private static ScriptEngine? Engine => (ScriptEngine.RunningEngine ?? GlobalScope.Current?.ScriptEngine) is { IsScriptRunning: true } engine ? engine : null;
}
