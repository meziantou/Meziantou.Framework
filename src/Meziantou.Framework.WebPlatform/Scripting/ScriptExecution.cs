using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.Scripting;

/// <summary>Runs the scripts with the <see cref="ScriptEngine"/> of the browsing contexts.</summary>
internal static class ScriptExecution
{
    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#run-a-classic-script: runs a classic script, reports its
    /// exception, and cleans up after running the script. Returns the completion value, or null when the script cannot
    /// run or throws.
    /// </summary>
    public static object? RunClassicScript(ScriptEngine engine, ClassicScript script) => RunClassicScript(engine, script, out _);

    /// <summary>Runs a classic script; <paramref name="threw"/> is true when the script threw an exception (an abrupt completion, reported to its global object).</summary>
    public static object? RunClassicScript(ScriptEngine engine, ClassicScript script, out bool threw)
    {
        threw = false;

        // https://html.spec.whatwg.org/multipage/webappapis.html#check-if-we-can-run-script
        if (!script.Global.CanRunScript || script.Global.IsScriptExecutionDisabled)
            return null;

        script.Global.HasRunPageScripts = true;

        var measure = WebPlatformTelemetry.StartScript(WebPlatformTelemetry.ScriptTypeClassic, script.Url, nested: engine.IsScriptRunning, script.Global.EventLoop.Metrics);
        Exception? exception = null;
        try
        {
            return RunClassicScriptCore(engine, script, out exception);
        }
        finally
        {
            threw = exception is not null;
            WebPlatformTelemetry.StopScript(measure, WebPlatformTelemetry.ScriptTypeClassic, exception);
        }
    }

    /// <summary>Runs a classic script that can run; <paramref name="exception"/> is the exception the script threw (reported to its global object).</summary>
    private static object? RunClassicScriptCore(ScriptEngine engine, ClassicScript script, out Exception? exception)
    {
        exception = null;
        var eventLoop = script.Global.EventLoop;
        var window = script.Global;
        object? result;

        // https://w3c.github.io/long-animation-frames/#record-classic-script-creation-time: the script is compiled and run in the same task
        if (window is Window scriptWindow && !eventLoop.HasPendingScriptEntryPoint)
        {
            eventLoop.RecordScriptBlock(scriptWindow, ScriptInvokerType.ClassicScript, script.OriginalSourceUrl ?? script.BaseUrl, script.MutedErrors);
        }

        eventLoop.RecordScriptEvaluation(window);
        var previousDocument = Document.CurrentGlobalDocumentOrNull;
        Document.CurrentGlobalDocument = window.EnvironmentDocument;

        // The script, and the tasks and callbacks it schedules, are attributed to its URL (the URL of the document for an inline script)
        using var attribution = TaskAttribution.Enter(script.OriginalSourceUrl ?? script.Url, eventLoop);

        // The exception is reported before cleaning up after running the script: the error event listeners are invoked
        // while the JavaScript execution context stack is not empty, so the microtasks they queue run once all of them return
        using (engine.PrepareToRunScript(window))
        {
            try
            {
                try
                {
                    using (AuthorCodeScope.Enter())
                    {
                        result = engine.ExecuteClassicScript(script);
                    }
                }
#pragma warning disable CA1031 // The exceptions of the scripts are reported
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    exception = ex;
                    result = null;
                }

                if (exception is not null)
                {
                    ScriptErrors.Report(exception, window, script.MutedErrors);
                }
            }
            finally
            {
                Document.CurrentGlobalDocumentOrNull = previousDocument;
            }
        }

        // https://html.spec.whatwg.org/multipage/webappapis.html#clean-up-after-running-script
        if (!engine.IsScriptRunning)
        {
            eventLoop.PerformMicrotaskCheckpoint();
        }

        return result;
    }

    /// <summary>
    /// https://html.spec.whatwg.org/multipage/webappapis.html#run-a-module-script: runs a module script (the engine reports
    /// its errors), and cleans up after running the script.
    /// </summary>
    public static void RunModuleScript(ScriptEngine engine, ModuleScript script)
    {
        if (!script.Global.CanRunScript || script.Global.IsScriptExecutionDisabled)
            return;

        script.Global.HasRunPageScripts = true;

        var measure = WebPlatformTelemetry.StartScript(WebPlatformTelemetry.ScriptTypeModule, script.Url, nested: engine.IsScriptRunning, script.Global.EventLoop.Metrics);
        Exception? exception = null;
        try
        {
            exception = RunModuleScriptCore(engine, script);
        }
        finally
        {
            WebPlatformTelemetry.StopScript(measure, WebPlatformTelemetry.ScriptTypeModule, exception);
        }
    }

    /// <summary>Runs a module script that can run. Returns the exception it threw (reported to its global object), if any.</summary>
    private static Exception? RunModuleScriptCore(ScriptEngine engine, ModuleScript script)
    {
        var window = script.Global;
        Exception? exception = null;

        // https://w3c.github.io/long-animation-frames/#record-module-script-execution-start-time
        if (window is Window scriptWindow && !scriptWindow.EventLoop.HasPendingScriptEntryPoint)
        {
            scriptWindow.EventLoop.RecordScriptBlock(scriptWindow, ScriptInvokerType.ModuleScript, script.BaseUrl, mutedErrors: false);
        }

        window.EventLoop.RecordScriptEvaluation(window);
        var previousDocument = Document.CurrentGlobalDocumentOrNull;
        Document.CurrentGlobalDocument = window.EnvironmentDocument;

        // The module, and the tasks and callbacks it schedules, are attributed to its URL
        using var attribution = TaskAttribution.Enter(script.BaseUrl, window.EventLoop);
        try
        {
            try
            {
                using (AuthorCodeScope.Enter())
                {
                    engine.ExecuteModuleScript(script);
                }
            }
#pragma warning disable CA1031 // The exceptions of the scripts are reported
            catch (Exception ex)
#pragma warning restore CA1031
            {
                exception = ex;
            }

            if (exception is not null)
            {
                ScriptErrors.Report(exception, window);
            }
        }
        finally
        {
            Document.CurrentGlobalDocumentOrNull = previousDocument;
        }

        if (!engine.IsScriptRunning)
        {
            window.EventLoop.PerformMicrotaskCheckpoint();
        }

        return exception;
    }
}
