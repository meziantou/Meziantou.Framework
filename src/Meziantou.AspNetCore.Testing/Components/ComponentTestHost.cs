using System.Diagnostics;
using System.Runtime.ExceptionServices;
using Meziantou.AspNetCore.Testing.Components.Internals;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Meziantou.AspNetCore.Testing.Components.Navigation;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Infrastructure;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace Meziantou.AspNetCore.Testing.Components;

/// <summary>
/// A browser that renders Blazor components: the components are interactive (as in Blazor WebAssembly), their output is
/// the DOM of a page of Meziantou.Framework.WebPlatform, with its styles, its layout and its user input.
/// </summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../../tests/Meziantou.AspNetCore.Testing.Tests/ComponentTestHostTests.cs" ref:region="ComponentTestHost_Counter" ref:dedent="true">
/// await using var host = new ComponentTestHost();
/// var counter = await host.RenderAsync&lt;Counter&gt;(parameters =&gt; parameters.Add(c =&gt; c.IncrementAmount, 2));
///
/// // A real click: the pointer moves to the center of the button, the hit testing finds the button
/// await counter.Find("button").ClickAsync();
/// await counter.GetByRole("button", "Click me").ClickAsync();
///
/// Assert.Equal("Current count: 4", counter.GetByRole("status").TextContent);
/// Assert.Equal("""
///     &lt;p role="status"&gt;Current count: 4&lt;/p&gt;
///     &lt;button class="btn"&gt;Click me&lt;/button&gt;
///     """, counter.Markup);
/// </code>
/// </example>
public sealed class ComponentTestHost : TestPage
{
    private readonly ComponentTestHostOptions _options;
    private readonly EventLoopDispatcher _dispatcher;
    private readonly PageJSRuntime _pageJSRuntime;
    private readonly TestJSRuntime _jsRuntime;
    private readonly PendingWork _pendingWork = new();
    private ServiceProvider? _serviceProvider;
    private WebPlatformRenderer? _renderer;
    private bool _bodyHostsRootComponent;

    // The renderer and the services are kept after their disposal: a test can read the markup of a component
    private bool _isRendererDisposed;
    private bool _isServiceProviderDisposed;

    /// <summary>Initializes a new instance of the <see cref="ComponentTestHost"/> class.</summary>
    /// <param name="options">The options, or null for the default options.</param>
    public ComponentTestHost(ComponentTestHostOptions? options = null)
        : this(options ?? new ComponentTestHostOptions(), CreateScriptEngine(options ?? new ComponentTestHostOptions()))
    {
    }

    private ComponentTestHost(ComponentTestHostOptions options, ComponentScriptEngine? scriptEngine)
        : base(new TestPageSettings
        {
            Viewport = options.Viewport,
            DocumentLoader = options.DocumentLoader ?? TestDocumentLoaders.FromDirectories(new Uri(options.BaseUrl, UriKind.Absolute), options.StaticFiles),
            ScriptEngine = scriptEngine,
            WebAssemblyRuntime = options.WebAssemblyRuntime,
            TimeProvider = options.TimeProvider,
            DefaultTimeout = options.DefaultTimeout,
            TestIdAttribute = options.TestIdAttribute,
            ConfigureBrowsingContext = options.ConfigureBrowsingContext,
            Dialogs = options.Dialogs,
        })
    {
        _options = options;
        _dispatcher = new EventLoopDispatcher(BrowsingContext.EventLoop);
        JSInterop = new ComponentJSInterop();
        _pageJSRuntime = new PageJSRuntime(scriptEngine, () => BrowsingContext, _dispatcher, _pendingWork, JSInterop);
        _jsRuntime = new TestJSRuntime(JSInterop, _pageJSRuntime, new BlazorScriptFunctions(() => Document, _pageJSRuntime, node => _renderer?.Applier.IsRendered(node) is true), _dispatcher);
        NavigationManager = new TestNavigationManager(_pendingWork, _dispatcher);

        // Load the host page and its resources (style sheets, scripts...)
        var baseUri = new Uri(_options.BaseUrl, UriKind.Absolute);
        using (EnterPage())
        {
            var html = _options.HostPage;
            if (_options.StyleSheets.Count > 0)
            {
                var styles = string.Concat(_options.StyleSheets.Select(css => "<style>" + css + "</style>"));
                var headEnd = html.IndexOf("</head>", StringComparison.OrdinalIgnoreCase);
                html = headEnd >= 0 ? html.Insert(headEnd, styles) : styles + html;
            }

            BrowsingContext.Navigate(baseUri.AbsoluteUri, _ => html);
            RunEventLoop();
        }

        NavigationManager.Initialize(baseUri.AbsoluteUri, baseUri.AbsoluteUri, BrowsingContext.Window);
        Services = new ServiceCollection();
        Services.TryAddSingleton<ILoggerFactory>(NullLoggerFactory.Instance);
        Services.TryAdd(ServiceDescriptor.Singleton(typeof(ILogger<>), typeof(NullLogger<>)));
        Services.AddSingleton<IJSRuntime>(_jsRuntime);
        Services.AddSingleton<NavigationManager>(NavigationManager);
        Services.AddSingleton(NavigationManager);
        var interception = new NavigationInterception(NavigationManager, () => BrowsingContext, () => _dispatcher);
        Services.AddSingleton<INavigationInterception>(interception);
        Services.AddSingleton<IScrollToLocationHash>(interception);

        // The other services that the applications find in the hosts of Blazor
        Services.TryAddSingleton<IErrorBoundaryLogger, ErrorBoundaryLogger>();
        Services.TryAddSingleton<ComponentStatePersistenceManager>();
        Services.TryAddSingleton(provider => provider.GetRequiredService<ComponentStatePersistenceManager>().State);
        Services.AddSupplyValueFromPersistentComponentStateProvider();
        Services.AddSupplyValueFromQueryProvider();
    }

    /// <summary>Gets the services of the components. Add services before the first component is rendered.</summary>
    public IServiceCollection Services { get; }

    /// <summary>Gets the services of the components. The first access builds them from <see cref="Services"/>.</summary>
    /// <exception cref="ObjectDisposedException">The host is disposed, and the services were not built before.</exception>
    public IServiceProvider ServiceProvider
    {
        get
        {
            if (_serviceProvider is null)
            {
                ObjectDisposedException.ThrowIf(_isServiceProviderDisposed, this);
                _serviceProvider = Services.BuildServiceProvider();
            }

            return _serviceProvider;
        }
    }

    /// <summary>Gets the JavaScript interop of the components.</summary>
    public ComponentJSInterop JSInterop { get; }

    /// <summary>Gets the navigation manager of the components.</summary>
    public TestNavigationManager NavigationManager { get; }

    internal EventLoopDispatcher Dispatcher => _dispatcher;

    internal WebPlatformRenderer Renderer
    {
        get
        {
            if (_renderer is null)
            {
                ObjectDisposedException.ThrowIf(_isRendererDisposed, this);
                var loggerFactory = ServiceProvider.GetRequiredService<ILoggerFactory>();
                RestoreComponentState(ServiceProvider);
                _renderer = new WebPlatformRenderer(ServiceProvider, loggerFactory, _dispatcher, _pendingWork, Document, _options);
                _renderer.SetElementReferenceContext(new WebElementReferenceContext(_jsRuntime));
            }

            return _renderer;
        }
    }

    /// <summary>
    /// Renders a component, and waits until the component and its descendants are idle (their asynchronous lifecycle
    /// methods and the tasks of the page are completed).
    /// </summary>
    /// <typeparam name="TComponent">The type of the component.</typeparam>
    /// <param name="parameters">Sets the parameters of the component, or null.</param>
    /// <param name="options">Where the component is rendered, or null to render it in the <c>body</c> of the page.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>The rendered component.</returns>
    public async Task<RenderedComponent<TComponent>> RenderAsync<TComponent>(Action<ComponentParameterCollectionBuilder<TComponent>>? parameters = null, RenderOptions? options = null, CancellationToken cancellationToken = default)
        where TComponent : IComponent
    {
        var component = Render(parameters, options);
        await WaitForIdleAsync(timeout: null, cancellationToken).ConfigureAwait(false);
        return component;
    }

    /// <summary>
    /// Renders a component without waiting for its asynchronous lifecycle methods: the result shows the first render
    /// (for instance a loading indicator). Use <see cref="TestPage.WaitForIdleAsync"/> or <see cref="TestPage.WaitForAsync"/> afterwards.
    /// </summary>
    /// <typeparam name="TComponent">The type of the component.</typeparam>
    /// <param name="parameters">Sets the parameters of the component, or null.</param>
    /// <param name="options">Where the component is rendered, or null to render it in the <c>body</c> of the page.</param>
    /// <returns>The rendered component.</returns>
    public RenderedComponent<TComponent> Render<TComponent>(Action<ComponentParameterCollectionBuilder<TComponent>>? parameters = null, RenderOptions? options = null)
        where TComponent : IComponent
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);
        var builder = new ComponentParameterCollectionBuilder<TComponent>();
        parameters?.Invoke(builder);

        RenderedComponent<TComponent> result;
        using (EnterPage())
        {
            var renderer = Renderer;
            var container = GetContainer(options);
            var component = (TComponent)renderer.CreateComponent(typeof(TComponent));
            var componentId = renderer.AssignRootComponentId(component);
            renderer.Applier.AttachRootComponent(componentId, container);
            renderer.RenderRoot(componentId, builder.Build());
            result = new RenderedComponent<TComponent>(this, componentId, component);
            RunEventLoop();
        }

        ThrowIfDialogFailed();
        ThrowIfFailed();
        return result;
    }

    /// <summary>Renders a fragment (for instance <c>@&lt;MyComponent Value="1" /&gt;</c> in a Razor test), and waits until it is idle.</summary>
    /// <param name="fragment">The fragment.</param>
    /// <param name="options">Where the fragment is rendered, or null to render it in the <c>body</c> of the page.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>The rendered fragment.</returns>
    public Task<RenderedComponent<FragmentContainer>> RenderAsync(RenderFragment fragment, RenderOptions? options = null, CancellationToken cancellationToken = default)
        => RenderAsync<FragmentContainer>(parameters => parameters.Add(container => container.ChildContent, fragment), options, cancellationToken);

    /// <summary>Gets the element of an <see cref="ElementReference"/> captured by a component.</summary>
    /// <param name="reference">The reference.</param>
    /// <returns>The element, or null when it is not in the document.</returns>
    public Element? GetElement(ElementReference reference) => _jsRuntime.GetElement(reference);

    /// <summary>Navigates to a URL of the application, as a click on a link does (the router renders the page of the URL).</summary>
    /// <param name="uri">The URL, relative to the base URL.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the components are idle.</returns>
    public Task NavigateAsync(string uri, CancellationToken cancellationToken = default)
        => InvokeAsync(() => NavigationManager.NavigateTo(uri), cancellationToken);

    /// <summary>Runs code on the dispatcher of the components (as <c>ComponentBase.InvokeAsync</c>), then waits until the components are idle.</summary>
    /// <param name="action">The code.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the components are idle.</returns>
    public Task InvokeAsync(Action action, CancellationToken cancellationToken = default) => InvokeAsync(() =>
    {
        action();
        return Task.CompletedTask;
    }, cancellationToken);

    /// <summary>Runs code on the dispatcher of the components (as <c>ComponentBase.InvokeAsync</c>), then waits until the components are idle.</summary>
    /// <param name="action">The code.</param>
    /// <param name="cancellationToken">A token to cancel the wait.</param>
    /// <returns>A task completed once the components are idle.</returns>
    public async Task InvokeAsync(Func<Task> action, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(action);
        Task task;
        using (EnterPage())
        {
            task = action();
        }

        await WaitForAsync(() => task.IsCompleted, timeout: null, cancellationToken).ConfigureAwait(false);
        await task.ConfigureAwait(false);
        await WaitForIdleAsync(timeout: null, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected internal override IDisposable? EnterEventLoop() => _dispatcher?.Enter();

    /// <inheritdoc />
    protected override bool IsIdle() => base.IsIdle() && !_pendingWork.HasPendingTasks;

    /// <inheritdoc />
    protected override IReadOnlyCollection<Task> GetPendingTasks() => _pendingWork.GetPendingTasks();

    private protected override string? DescribePendingWork()
    {
        var descriptions = _pendingWork.GetPendingDescriptions();
        if (descriptions.Length == 0)
            return null;

        return string.Join(", ", descriptions) + $". Complete the task, or set {nameof(ComponentTestHostOptions)}.{nameof(ComponentTestHostOptions.IsLongRunningComponent)} for a component whose lifecycle methods never complete";
    }

    /// <inheritdoc />
    protected override void ThrowIfFailed()
    {
        if (_pendingWork.TakeExceptions() is { Length: > 0 } exceptions)
        {
            if (exceptions.Length == 1)
                throw new ComponentException(exceptions[0].Message, exceptions[0]);

            throw new ComponentException("The components threw unhandled exceptions", new AggregateException(exceptions));
        }
    }

    private static ComponentScriptEngine? CreateScriptEngine(ComponentTestHostOptions options)
        => options.EnableJavaScript ? new ComponentScriptEngine(new JavaScriptScriptEngineOptions { Timeout = options.DefaultTimeout == Timeout.InfiniteTimeSpan ? null : options.DefaultTimeout, TimeProvider = options.TimeProvider }) : null;

    private Element GetContainer(RenderOptions? options)
    {
        if (options?.Container is { } container)
            return container;

        if (options?.ContainerSelector is { } selector)
            return Document.QuerySelector(selector) ?? throw new InvalidOperationException($"No element matches the selector '{selector}'");

        var body = Document.Body ?? throw new InvalidOperationException("The host page has no body");
        if (!_bodyHostsRootComponent)
        {
            _bodyHostsRootComponent = true;
            return body;
        }

        var div = Document.CreateElement("div");
        body.AppendChild(div);
        return div;
    }

    // A test can restore a state before the first render (ComponentStatePersistenceManager.RestoreStateAsync), and the state
    // is restored once: the components get an empty state otherwise, as in an application that was not prerendered
    private static void RestoreComponentState(IServiceProvider serviceProvider)
    {
        try
        {
            _ = serviceProvider.GetRequiredService<PersistentComponentState>().TryTakeFromJson<object>("", out _);
        }
        catch (InvalidOperationException)
        {
            var task = serviceProvider.GetRequiredService<ComponentStatePersistenceManager>().RestoreStateAsync(new EmptyComponentStateStore());
            Debug.Assert(task.IsCompleted, "The store is synchronous");
        }
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (IsDisposed || !disposing)
        {
            base.Dispose(disposing);
            return;
        }

        // Each step runs even when the previous one fails
        var exceptions = new List<Exception>();
        if (!Interlocked.Exchange(ref _isRendererDisposed, true))
        {
            Run(() => _renderer?.Dispose());
        }

        if (!Interlocked.Exchange(ref _isServiceProviderDisposed, true))
        {
            Run(() => _serviceProvider?.Dispose());
        }

        Run(() => _pageJSRuntime.Dispose());
        Run(() => base.Dispose(disposing));
        ThrowDisposeExceptions(exceptions);

        void Run(Action action)
        {
            try
            {
                using (EnterPage())
                {
                    action();
                }

                ThrowIfFailed();
            }
            catch (Exception ex)
            {
                exceptions.Add(ex);
            }
        }
    }

    /// <inheritdoc />
    protected override async ValueTask DisposeAsyncCore()
    {
        var exceptions = new List<Exception>();
        if (!IsDisposed)
        {
            // The components and the services release their JavaScript objects when they are disposed: the calls run on
            // the event loop of the page, so the event loop runs until the disposal completes
            if (!Interlocked.Exchange(ref _isRendererDisposed, true) && _renderer is { } renderer)
            {
                await RunDisposeAsync(renderer, exceptions).ConfigureAwait(false);
            }

            if (!Interlocked.Exchange(ref _isServiceProviderDisposed, true) && _serviceProvider is { } serviceProvider)
            {
                await RunDisposeAsync(serviceProvider, exceptions).ConfigureAwait(false);
            }
        }

        try
        {
            await base.DisposeAsyncCore().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            exceptions.Add(ex);
        }

        ThrowDisposeExceptions(exceptions);
    }

    /// <summary>Disposes an object, and runs the event loop until the disposal completes. The exceptions are added to the list.</summary>
    private async Task RunDisposeAsync(IAsyncDisposable disposable, List<Exception> exceptions)
    {
        var stopwatch = Stopwatch.StartNew();
        Task? task = null;
        while (true)
        {
            try
            {
                if (task is null)
                {
                    using (EnterPage())
                    {
                        task = disposable.DisposeAsync().AsTask();
                    }
                }

                var timeout = DefaultTimeout;
                if (timeout != Timeout.InfiniteTimeSpan)
                {
                    timeout = timeout > stopwatch.Elapsed ? timeout - stopwatch.Elapsed : TimeSpan.Zero;
                }

                await WaitForAsync(() => task.IsCompleted, timeout).ConfigureAwait(false);
                await task.ConfigureAwait(false);
                ThrowIfFailed();
                return;
            }
            catch (TimeoutException) when (task is { IsCompleted: false })
            {
                // The page does not answer anymore (for instance a script that never resolves its promise): the disposal
                // must not block the test
                return;
            }
            catch (Exception ex)
            {
                // An exception of a component is reported before the end of the disposal of the other components
                exceptions.Add(ex);
                if (task is null or { IsCompleted: true })
                    return;
            }
        }
    }

    private static void ThrowDisposeExceptions(List<Exception> exceptions)
    {
        if (exceptions is [var exception])
        {
            ExceptionDispatchInfo.Throw(exception);
        }

        if (exceptions.Count > 1)
            throw new AggregateException("The disposal of the host failed", exceptions);
    }

    private sealed class EmptyComponentStateStore : IPersistentComponentStateStore
    {
        public Task<IDictionary<string, byte[]>> GetPersistedStateAsync() => Task.FromResult<IDictionary<string, byte[]>>(new Dictionary<string, byte[]>(StringComparer.Ordinal));

        public Task PersistStateAsync(IReadOnlyDictionary<string, byte[]> state) => Task.CompletedTask;
    }
}
