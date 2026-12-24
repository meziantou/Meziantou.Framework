using Microsoft.AspNetCore.Components;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// The asynchronous work of the components (lifecycle methods, event handlers, navigations, calls of the page to .NET), and
/// the exceptions that no component handles. The host waits for the work, and the exceptions fail the action of the test.
/// </summary>
internal sealed class PendingWork
{
    private readonly Lock _lock = new();
    private readonly List<(Task Task, string Description)> _tasks = [];
    private readonly List<Exception> _exceptions = [];

    /// <summary>Waits for a task, whose exceptions are reported by the caller.</summary>
    /// <param name="task">The task.</param>
    /// <param name="description">Describes the task in the error of a wait that times out (<c>"an event handler"</c>).</param>
    public void Track(Task task, string description)
    {
        if (task.IsCompleted)
            return;

        lock (_lock)
        {
            _tasks.Add((task, description));
        }
    }

    /// <summary>Waits for a task, and reports its exception.</summary>
    /// <param name="task">The task.</param>
    /// <param name="description">Describes the task in the error of a wait that times out.</param>
    public void TrackAndObserve(Task task, string description) => Track(Observe(task), description);

    /// <summary>Reports the exception of a task, without waiting for the task.</summary>
    /// <param name="task">The task.</param>
    /// <returns>A task that completes when <paramref name="task"/> completes, and never fails.</returns>
    public async Task Observe(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ReportException(ex);
        }
    }

    public void ReportException(Exception exception)
    {
        // The navigation manager wraps the exceptions of the LocationChanged handlers
        if (exception is LocationChangeException { InnerException: { } innerException })
        {
            exception = innerException;
        }

        lock (_lock)
        {
            _exceptions.Add(exception);
        }
    }

    public Task[] GetPendingTasks()
    {
        lock (_lock)
        {
            _tasks.RemoveAll(item => item.Task.IsCompleted);
            return [.. _tasks.Select(item => item.Task)];
        }
    }

    public bool HasPendingTasks
    {
        get
        {
            lock (_lock)
            {
                _tasks.RemoveAll(item => item.Task.IsCompleted);
                return _tasks.Count > 0;
            }
        }
    }

    /// <summary>Gets the distinct descriptions of the pending tasks.</summary>
    public string[] GetPendingDescriptions()
    {
        lock (_lock)
        {
            return [.. _tasks.Where(item => !item.Task.IsCompleted).Select(item => item.Description).Distinct(StringComparer.Ordinal)];
        }
    }

    public Exception[] TakeExceptions()
    {
        lock (_lock)
        {
            if (_exceptions.Count == 0)
                return [];

            var result = _exceptions.ToArray();
            _exceptions.Clear();
            return result;
        }
    }
}
