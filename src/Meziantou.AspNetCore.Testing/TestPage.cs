using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Meziantou.AspNetCore.Testing.Internals;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Imaging;
using Meziantou.Framework.WebPlatform.Scripting;

namespace Meziantou.AspNetCore.Testing;

/// <summary>
/// A page of a browser engine written in .NET (Meziantou.Framework.WebPlatform), driven by a test: the user input, the
/// queries of the elements, the waits, and the snapshots of the DOM, of the accessibility tree and of the pixels. A
/// <see cref="BrowserPage"/> is a page of an application (see <see cref="WebAppBrowser"/>).
/// </summary>
public abstract class TestPage : LocatorScope, IAsyncDisposable, IDisposable
{
    private static readonly ConditionalWeakTable<Document, TestPage> Pages = [];

    // How long the event loop runs before a wait checks its condition, its timeout and its cancellation token
    private static readonly TimeSpan EventLoopSlice = TimeSpan.FromMilliseconds(50);

    // The maximum delay of a timer of .NET is about 49 days
    private static readonly TimeSpan MaximumDelay = TimeSpan.FromDays(1);

    private readonly BrowsingContext _browsingContext;
    private readonly ScriptEngine? _scriptEngine;
    private readonly List<string> _consoleMessages = [];
    private readonly List<ScriptError> _scriptErrors = [];
    private readonly List<ContentSecurityPolicyViolationReport> _contentSecurityPolicyViolations = [];
    private readonly Queue<PageDialog> _unreadDialogs = [];
    private readonly List<Exception> _dialogFailures = [];
    private readonly Lock _signalLock = new();

    // The document and the event loop of the page are used by one thread at a time: the overlapping operations of a test
    // (Task.WhenAll) take turns. The lock is never held across an await
    private readonly Lock _pageLock = new();
    private TaskCompletionSource _workSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="TestPage"/> class.</summary>
    /// <param name="settings">The settings of the browsing context of the page.</param>
    protected TestPage(TestPageSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        DefaultTimeout = settings.DefaultTimeout;
        TestIdAttribute = settings.TestIdAttribute;
        Dialogs = settings.Dialogs ?? new DialogController();
        _scriptEngine = settings.ScriptEngine;
        var options = new BrowsingContextOptions
        {
            Viewport = settings.Viewport,
            DocumentLoader = settings.DocumentLoader,
            CookieJar = settings.CookieJar,
            RenderingBackend = new ImagingRenderingBackend(),
            ScriptEngine = settings.ScriptEngine,
            WebAssemblyRuntime = settings.WebAssemblyRuntime,
            TimeProvider = settings.TimeProvider,
        };

        if (settings.ConfigureBrowsingContext is { } configure)
        {
            options = configure(options);

            // The page waits for the requests of its loader and calls the functions of its engine (JavaScript interop)
            if (!ReferenceEquals(options.DocumentLoader, settings.DocumentLoader) || !ReferenceEquals(options.ScriptEngine, settings.ScriptEngine))
            {
                (settings.ScriptEngine as IDisposable)?.Dispose();
                throw new InvalidOperationException($"{nameof(TestPageSettings.ConfigureBrowsingContext)} cannot replace the {nameof(BrowsingContextOptions.DocumentLoader)} or the {nameof(BrowsingContextOptions.ScriptEngine)} of the page: set them in the settings of the page instead (the loader of the WebAppBrowser, ComponentTestHostOptions.DocumentLoader, EnableJavaScript).");
            }
        }

        // The page records what it reports, then calls the callbacks of the options
        var consoleMessage = options.ConsoleMessage;
        var unhandledScriptError = options.UnhandledScriptError;
        var contentSecurityPolicyViolation = options.ContentSecurityPolicyViolation;
        var documentActivated = options.DocumentActivated;
        var userPromptHandler = options.UserPromptHandler;
        _browsingContext = new BrowsingContext(options with
        {
            UserPromptHandler = (context, prompt) => Dialogs.Handle(this, context, prompt, userPromptHandler),

            ConsoleMessage = (context, message) =>
            {
                lock (_consoleMessages)
                {
                    _consoleMessages.Add(message.Text);
                }

                consoleMessage?.Invoke(context, message);
            },
            UnhandledScriptError = (context, error) =>
            {
                lock (_scriptErrors)
                {
                    _scriptErrors.Add(error);
                }

                unhandledScriptError?.Invoke(context, error);
            },
            ContentSecurityPolicyViolation = (context, report) =>
            {
                lock (_contentSecurityPolicyViolations)
                {
                    _contentSecurityPolicyViolations.Add(report);
                }

                contentSecurityPolicyViolation?.Invoke(context, report);
            },

            // The elements of the next documents (navigations) find their page too
            DocumentActivated = (context, document) =>
            {
                Pages.AddOrUpdate(document, this);
                documentActivated?.Invoke(context, document);
            },
        });

        _browsingContext.EventLoop.WorkSignal = SignalWork;
        Pages.AddOrUpdate(_browsingContext.Document, this);
    }

    /// <summary>Gets the browsing context of the page (viewport, user input, event loop, history...).</summary>
    public BrowsingContext BrowsingContext => _browsingContext;

    /// <summary>Gets the active document of the page.</summary>
    public Document Document => _browsingContext.Document;

    /// <summary>Gets the URL of the active document.</summary>
    public string Url => Document.Url;

    /// <summary>Gets the user input: the mouse, the keyboard and the touch screen.</summary>
    public PageInput Input => field ??= new PageInput(this);

    /// <summary>Gets the messages written by the scripts of the page to the console.</summary>
    public IReadOnlyList<string> ConsoleMessages
    {
        get
        {
            lock (_consoleMessages)
            {
                return [.. _consoleMessages];
            }
        }
    }

    /// <summary>Gets the errors of the scripts of the page that were not handled.</summary>
    public IReadOnlyList<ScriptError> ScriptErrors
    {
        get
        {
            lock (_scriptErrors)
            {
                return [.. _scriptErrors];
            }
        }
    }

    /// <summary>
    /// Gets the violations of the content security policies of the page (the <c>Content-Security-Policy</c> and
    /// <c>Content-Security-Policy-Report-Only</c> headers and the <c>meta</c> elements), as reported by the
    /// <c>securitypolicyviolation</c> events, including the ones raised while the document loads.
    /// </summary>
    public IReadOnlyList<ContentSecurityPolicyViolationReport> ContentSecurityPolicyViolations
    {
        get
        {
            lock (_contentSecurityPolicyViolations)
            {
                return [.. _contentSecurityPolicyViolations];
            }
        }
    }

    /// <summary>
    /// Gets the controller that answers the dialogs of the page (<c>alert()</c>, <c>confirm()</c>, <c>prompt()</c>, and the
    /// confirmation of a <c>beforeunload</c> event) and records them: <see cref="TestPageSettings.Dialogs"/>, or a controller
    /// of the page in <see cref="DialogMode.Strict"/> mode.
    /// </summary>
    public DialogController Dialogs { get; }

    /// <summary>Gets the maximum time the waits of the page wait for (<see cref="Timeout.InfiniteTimeSpan"/> for no limit).</summary>
    public TimeSpan DefaultTimeout { get; }

    /// <summary>Gets the name of the attribute that <see cref="LocatorScope.GetByTestId(string)"/> matches.</summary>
    public string TestIdAttribute { get; }

    /// <summary>Gets whether the page is disposed.</summary>
    protected bool IsDisposed => _disposed;

    /// <summary>Gets the first element of the page that matches a CSS selector, now (see <see cref="LocatorScope.Locator(string)"/> for a locator that waits).</summary>
    /// <param name="selector">The CSS selector.</param>
    /// <returns>The element.</returns>
    /// <exception cref="ElementNotFoundException">No element matches the selector.</exception>
    public Element Find(string selector) => FindOrDefault(selector) ?? throw new ElementNotFoundException($"No element matches the selector '{selector}'");

    /// <summary>Gets the first element of the page of a type that matches a CSS selector, now.</summary>
    /// <typeparam name="TElement">The type of the element.</typeparam>
    /// <param name="selector">The CSS selector.</param>
    /// <returns>The element.</returns>
    /// <exception cref="ElementNotFoundException">No element of type <typeparamref name="TElement"/> matches the selector.</exception>
    public TElement Find<TElement>(string selector)
        where TElement : Element
        => FindAll(selector).OfType<TElement>().FirstOrDefault() ?? throw new ElementNotFoundException($"No {typeof(TElement).Name} matches the selector '{selector}'");

    /// <summary>Gets the first element of the page that matches a CSS selector now, or null.</summary>
    /// <param name="selector">The CSS selector.</param>
    /// <returns>The element, or null.</returns>
    public Element? FindOrDefault(string selector) => FindAll(selector) is [var first, ..] ? first : null;

    /// <summary>Gets the elements of the page that match a CSS selector now, in document order.</summary>
    /// <param name="selector">The CSS selector.</param>
    /// <returns>The elements.</returns>
    public IReadOnlyList<Element> FindAll(string selector) => Locator(selector).GetElements();

    /// <summary>Gets the HTML of the body of the page, formatted for snapshots.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>The HTML.</returns>
    public string GetMarkup(MarkupOptions? options = null) => DomSnapshot.GetMarkup(Document.Body is { } body ? [.. body.ChildNodes] : [], options);

    /// <summary>Gets the accessibility tree of the page, as a YAML snapshot (the format of the ARIA snapshots of Playwright).</summary>
    /// <returns>The snapshot.</returns>
    public string GetAccessibilitySnapshot() => Document.Body is { } body ? DomSnapshot.GetAccessibilitySnapshot([body]) : "";

    /// <summary>Takes a screenshot of the viewport, encoded as PNG.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    /// <returns>The PNG image.</returns>
    public byte[] TakeScreenshotAsPng(ScreenshotOptions? options = null)
    {
        using (EnterPage())
        {
            return _browsingContext.TakeScreenshotAsPng(options);
        }
    }

    /// <summary>
    /// Runs the event loop of the page until it is idle: no task, no pending network request (see <see cref="IsIdle"/>).
    /// </summary>
    /// <param name="timeout">The maximum time to wait, or null for <see cref="DefaultTimeout"/>.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the page is idle.</returns>
    /// <exception cref="TimeoutException">The page is not idle after <paramref name="timeout"/>.</exception>
    public Task WaitForIdleAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
        => WaitCoreAsync(condition: null, timeout, cancellationToken);

    /// <summary>Runs the event loop of the page until a condition is true.</summary>
    /// <param name="condition">The condition, evaluated each time the event loop has no task to run, and periodically while it has tasks.</param>
    /// <param name="timeout">The maximum time to wait, or null for <see cref="DefaultTimeout"/>.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the condition is true.</returns>
    /// <exception cref="TimeoutException">The condition is false after <paramref name="timeout"/>.</exception>
    public Task WaitForAsync(Func<bool> condition, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(condition);
        return WaitCoreAsync(condition, timeout, cancellationToken);
    }

    /// <summary>Runs the event loop of the page until an assertion passes.</summary>
    /// <param name="assertion">The assertion, which throws when it fails.</param>
    /// <param name="timeout">The maximum time to wait, or null for <see cref="DefaultTimeout"/>.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the assertion passes.</returns>
    /// <exception cref="TimeoutException">The assertion fails after <paramref name="timeout"/>; the inner exception is the last failure.</exception>
    public async Task WaitForAssertionAsync(Action assertion, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(assertion);
        Exception? lastFailure = null;
        try
        {
            await WaitCoreAsync(() =>
            {
                try
                {
                    assertion();
                    return true;
                }
                catch (Exception ex)
                {
                    lastFailure = ex;
                    return false;
                }
            }, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex) when (lastFailure is not null)
        {
            throw new TimeoutException(ex.Message, lastFailure);
        }
    }

    /// <summary>
    /// Runs the event loop of the page until it shows a dialog that this method did not return yet, and returns it with its
    /// answer. The dialog is answered when it is shown, by the handlers of <see cref="Dialogs"/>: set them up before.
    /// </summary>
    /// <param name="timeout">The maximum time to wait, or null for <see cref="DefaultTimeout"/>.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>The dialog.</returns>
    /// <exception cref="TimeoutException">The page shows no new dialog before <paramref name="timeout"/>.</exception>
    public async Task<PageDialog> WaitForDialogAsync(TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        PageDialog? dialog = null;
        try
        {
            await WaitCoreAsync(() =>
            {
                lock (_unreadDialogs)
                {
                    return _unreadDialogs.TryDequeue(out dialog);
                }
            }, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            throw new TimeoutException($"The page shows no dialog after {timeout ?? DefaultTimeout}", ex);
        }

        return dialog!;
    }

    /// <summary>Gets the page of a node of one of its documents.</summary>
    /// <param name="node">The node.</param>
    /// <returns>The page.</returns>
    /// <exception cref="InvalidOperationException">The node does not belong to a document of a <see cref="TestPage"/>.</exception>
    public static TestPage GetPage(Node node)
    {
        ArgumentNullException.ThrowIfNull(node);
        var document = node as Document ?? node.OwnerDocument;
        if (document is not null && Pages.TryGetValue(document, out var page))
            return page;

        throw new InvalidOperationException("The node does not belong to a document of a TestPage");
    }

    /// <summary>
    /// Runs the code that follows on the event loop of the page until the result is disposed: a derived page runs the
    /// continuations of its own asynchronous code on the event loop (for instance the components of Blazor). Returns null by default.
    /// </summary>
    /// <returns>An object that leaves the event loop when disposed, or null.</returns>
    protected internal virtual IDisposable? EnterEventLoop() => null;

    /// <summary>
    /// Returns whether the page is idle: the event loop has no task and no pending network request. A derived page adds its
    /// own pending work.
    /// </summary>
    /// <returns>True when the page is idle.</returns>
    protected virtual bool IsIdle()
    {
        var eventLoop = _browsingContext.EventLoop;
        return !eventLoop.HasPendingWork && !eventLoop.HasPendingOperations;
    }

    /// <summary>Returns the tasks whose completion can make the page idle (a wait wakes up when one completes).</summary>
    /// <returns>The pending tasks.</returns>
    protected virtual IReadOnlyCollection<Task> GetPendingTasks() => [];

    /// <summary>Throws the errors that the page collected while the event loop ran (for instance the unhandled exceptions of the components).</summary>
    protected virtual void ThrowIfFailed()
    {
    }

    /// <summary>Gets the nodes that the queries of the page search: the document element by default.</summary>
    /// <returns>The root nodes.</returns>
    protected virtual IReadOnlyList<Node> GetRoots() => Document.DocumentElement is { } root ? [root] : [];

    private protected override string TestIdAttributeCore => TestIdAttribute;

    private protected override Locator CreateLocator(LocatorStep step) => Testing.Locator.Create(this, GetRoots, step);

    /// <summary>
    /// Describes the work that prevents the page from being idle, for the error of a wait that times out (<c>"the component
    /// 'Clock'"</c>), or returns null.
    /// </summary>
    private protected virtual string? DescribePendingWork() => null;

    /// <summary>Uses the page exclusively, on its event loop (see <see cref="EnterEventLoop"/>), until the result is disposed.</summary>
    internal PageScope EnterPage()
    {
        _pageLock.Enter();
        try
        {
            return new PageScope(this, EnterEventLoop());
        }
        catch
        {
            _pageLock.Exit();
            throw;
        }
    }

    /// <summary>Runs the tasks of the event loop of the page until there is none.</summary>
    /// <exception cref="TimeoutException">The event loop still has tasks after <see cref="DefaultTimeout"/>.</exception>
    protected internal void RunEventLoop()
    {
        var deadline = new Deadline(DefaultTimeout);
        while (!RunEventLoopSlice(out var taskCount))
        {
            if (deadline.IsExpiredWithTasks(taskCount))
                throw new TimeoutException($"The event loop of the page still has tasks to run after {DefaultTimeout}");
        }
    }

    /// <summary>Runs the tasks of the event loop of the page for a short time: a task that always queues another one never ends the event loop.</summary>
    /// <param name="taskCount">The number of tasks that ran.</param>
    /// <returns>True when the event loop has no task left.</returns>
    private bool RunEventLoopSlice(out int taskCount)
    {
        taskCount = 0;
        using (EnterPage())
        {
            var eventLoop = _browsingContext.EventLoop;
            var start = Stopwatch.GetTimestamp();
            eventLoop.PerformMicrotaskCheckpoint();
            eventLoop.PromoteDueTimers();
            while (eventLoop.RunTask())
            {
                taskCount++;
                eventLoop.PromoteDueTimers();
                if (Stopwatch.GetElapsedTime(start) >= EventLoopSlice)
                    return false;
            }

            return true;
        }
    }

    private async Task WaitCoreAsync(Func<bool>? condition, TimeSpan? timeout, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var actualTimeout = timeout ?? DefaultTimeout;
        var deadline = new Deadline(actualTimeout);
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Task signal;
            lock (_signalLock)
            {
                signal = _workSignal.Task;
            }

            var hasNoTask = RunEventLoopSlice(out var taskCount);
            ThrowIfDialogFailed();
            ThrowIfFailed();

            bool done;
            TimeSpan? nextTimer;
            using (EnterPage())
            {
                done = condition is null ? IsIdle() : condition();
                nextTimer = done ? null : _browsingContext.EventLoop.PromoteDueTimers();
            }

            if (done)
            {
                // The pending work can fail on another thread after the first check, and before the evaluation of the condition
                ThrowIfDialogFailed();
                ThrowIfFailed();
                return;
            }

            if (hasNoTask ? deadline.IsExpired : deadline.IsExpiredWithTasks(taskCount))
                throw new TimeoutException(GetTimeoutMessage(condition is null, actualTimeout));

            if (!hasNoTask)
            {
                // The other operations of the test on the page can run between two slices
                await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
                continue;
            }

            // Wake up when a task is queued (a continuation, a response...), when a pending task completes, when the next
            // timer of the page is due, or periodically to evaluate the condition again
            var delay = deadline.Remaining is { } remaining && remaining < MaximumDelay ? remaining : MaximumDelay;
            if (nextTimer < delay)
            {
                delay = nextTimer.Value;
            }

            if (condition is not null && delay > TimeSpan.FromMilliseconds(50))
            {
                delay = TimeSpan.FromMilliseconds(50);
            }

            var waits = new List<Task> { signal, Task.Delay(delay, cancellationToken) };
            if (GetPendingTasks() is { Count: > 0 } pendingTasks)
            {
                waits.Add(Task.WhenAny(pendingTasks));
            }

            await Task.WhenAny(waits).ConfigureAwait(false);
        }
    }

    private string GetTimeoutMessage(bool isIdleWait, TimeSpan timeout)
    {
        if (!isIdleWait)
            return $"The condition is not true after {timeout}";

        var message = $"The page is not idle after {timeout}";
        return DescribePendingWork() is { } pendingWork ? message + ": it waits for " + pendingWork : message;
    }

    internal void OnDialogShown(PageDialog dialog)
    {
        lock (_unreadDialogs)
        {
            _unreadDialogs.Enqueue(dialog);
        }
    }

    internal void ReportDialogFailure(Exception exception)
    {
        lock (_dialogFailures)
        {
            _dialogFailures.Add(exception);
        }
    }

    // The failures of the dialogs (an unexpected dialog, an exception of a handler) fail the action that showed them
    internal void ThrowIfDialogFailed()
    {
        Exception[] failures;
        lock (_dialogFailures)
        {
            if (_dialogFailures.Count == 0)
                return;

            failures = [.. _dialogFailures];
            _dialogFailures.Clear();
        }

        if (failures is [var failure])
        {
            ExceptionDispatchInfo.Throw(failure);
        }

        throw new AggregateException("The dialogs of the page failed", failures);
    }

    private void SignalWork()
    {
        TaskCompletionSource signal;
        lock (_signalLock)
        {
            signal = _workSignal;
            _workSignal = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    /// <summary>Releases the resources of the page.</summary>
    /// <param name="disposing">True when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
            return;

        _disposed = true;
        if (disposing)
        {
            try
            {
                using (EnterPage())
                {
                    _browsingContext.Dispose();
                }
            }
            finally
            {
                (_scriptEngine as IDisposable)?.Dispose();
            }
        }
    }

    /// <summary>Releases the resources of the page asynchronously. Calls <see cref="Dispose(bool)"/> by default.</summary>
    /// <returns>A task completed once the resources are released.</returns>
    protected virtual ValueTask DisposeAsyncCore()
    {
        Dispose(disposing: true);
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        await DisposeAsyncCore().ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <summary>Leaves the event loop of the page, then lets the other operations use the page.</summary>
    internal readonly struct PageScope(TestPage page, IDisposable? eventLoopScope) : IDisposable
    {
        public void Dispose()
        {
            try
            {
                eventLoopScope?.Dispose();
            }
            finally
            {
                page._pageLock.Exit();
            }
        }
    }

    /// <summary>The end of a wait.</summary>
    private sealed class Deadline(TimeSpan timeout)
    {
        // The tasks that run after the timeout: a slow page (the first use of the engine in a process) completes its last
        // tasks, and a page that always queues another task fails soon after the timeout
        private const int MaximumLateTaskCount = 1000;
        private static readonly TimeSpan MaximumLateTime = TimeSpan.FromSeconds(10);

        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private int _lateTaskCount;

        /// <summary>Gets the remaining time, or null for an infinite timeout.</summary>
        public TimeSpan? Remaining => timeout == Timeout.InfiniteTimeSpan ? null : timeout > _stopwatch.Elapsed ? timeout - _stopwatch.Elapsed : TimeSpan.Zero;

        public bool IsExpired => Remaining == TimeSpan.Zero;

        /// <summary>Gets whether the wait ends although the event loop still has tasks.</summary>
        /// <param name="taskCount">The number of tasks that ran since the previous call.</param>
        public bool IsExpiredWithTasks(int taskCount)
        {
            if (!IsExpired)
                return false;

            _lateTaskCount += taskCount;
            return _lateTaskCount >= MaximumLateTaskCount || _stopwatch.Elapsed - timeout >= MaximumLateTime;
        }
    }
}
