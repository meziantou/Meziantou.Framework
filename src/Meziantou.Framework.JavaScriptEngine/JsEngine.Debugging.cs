using System.Diagnostics;
using Meziantou.Framework.JavaScriptEngine.Interpreter;

namespace Meziantou.Framework.JavaScriptEngine;

// The events of the debugger of the engine (JsEngineOptions.Debugger).
public sealed partial class JsEngine
{
    private bool _isInDebuggerCallback;

    // Incremented when a callback of the debugger returns: the frames given to a callback are pooled, they cannot be used after it
    private long _debugEventVersion;

    /// <summary>Gets whether the callback of the debugger that received the event <paramref name="version"/> is running.</summary>
    internal bool IsDebugEventActive(long version) => _isInDebuggerCallback && _debugEventVersion == version;

    /// <summary>Calls the debugger for the instruction at the position of <paramref name="frame"/> (a statement, or a debugger statement).</summary>
    internal void RaiseDebugEvent(Frame frame, bool isDebuggerStatement)
    {
        // The code run by the callbacks raises no event
        if (Options.Debugger is not { } debugger || _isInDebuggerCallback)
            return;

        // The callback must not restart an entry that was terminated (a host function caught the termination)
        ThrowIfTerminationPending();

        // The callback (e.g. a debugger paused by the user, or the code it evaluates) does not count in the limits of the
        // script: it has its own limits, like a new entry into JavaScript
        var options = Options;
        var executionStart = _executionStart;
        var executionStartCounter = _executionStartCounter;
        var executionStartAllocatedBytes = _executionStartAllocatedBytes;
        var interruptCounter = _interruptCounter;
        var nextInterruptCheck = _nextInterruptCheck;

        // An entry canceled before it starts does not run: the debugger is not called, and the script stops
        StartExecution();
        var callbackStart = executionStart == 0 ? 0 : Stopwatch.GetTimestamp();
        var callbackAllocatedBytes = _executionStartAllocatedBytes;
        _isInDebuggerCallback = true;
        try
        {
            var debugEvent = new JsDebugEvent(this, frame, _debugEventVersion, _frames.Count);
            if (isDebuggerStatement)
            {
                debugger.OnDebuggerStatement(debugEvent);
            }
            else
            {
                debugger.OnStatement(debugEvent);
            }

            // The callback caught the termination of the code it ran (e.g. an expression that exceeded the time limit): it
            // is not the one of the script
            _pendingTermination = null;
        }
        catch (JsTerminationException exception) when (RecordTermination(exception))
        {
            throw;
        }
        finally
        {
            _isInDebuggerCallback = false;
            _debugEventVersion++;
            var callbackInterruptPoints = _interruptCounter - interruptCounter;
            _executionStart = executionStart == 0 ? 0 : executionStart + (Stopwatch.GetTimestamp() - callbackStart);
            _executionStartCounter = executionStartCounter + callbackInterruptPoints;
            _executionStartAllocatedBytes = options.MemoryLimit is null ? executionStartAllocatedBytes : executionStartAllocatedBytes + (GetAllocatedBytesForCurrentThread() - callbackAllocatedBytes);

            // The next check stays at the distance it had before the callback: a loop that contains a statement raises an
            // event at each iteration, so a check postponed by each event would never happen
            var next = _pendingTermination is null ? nextInterruptCheck + callbackInterruptPoints : 0;
            _nextInterruptCheck = Math.Min(next, GetNextInterruptCheck(options));
        }
    }
}
