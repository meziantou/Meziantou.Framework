using Meziantou.Framework.Internals;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Routing.Patterns;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework;

/// <summary>A mock HTTP server for testing HTTP clients. Use this to simulate HTTP endpoints without requiring a real server.</summary>
/// <remarks>
/// The single-argument constructors all accept a reference type, so a bare <c>null</c> is ambiguous. Use a named
/// argument to select one, for instance <c>new HttpClientMock(configureLogging: null, configureServices: services => ...)</c>.
/// </remarks>
/// <example>
/// Create a mock server with a simple endpoint:
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.HttpClientMock.Tests/MockTests.cs" ref:region="HttpClientMock_Example" ref:dedent="true">
/// await using var mock = new HttpClientMock();
/// mock.MapGet("/api/users", () =&gt; Results.Ok(new { name = "John" }));
/// using var httpClient = mock.CreateHttpClient();
/// using var response = await httpClient.GetAsync(new Uri("/api/users", UriKind.Relative));
/// Assert.Equal(HttpStatusCode.OK, response.StatusCode);
/// Assert.Equal("""{"name":"John"}""", await response.Content.ReadAsStringAsync());
/// </code>
/// </example>
public sealed partial class HttpClientMock : IAsyncDisposable
{
    private readonly Lock _lock = new();
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Task? _runTask;

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class.</summary>
    public HttpClientMock()
        : this(loggerProvider: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with a logger provider.</summary>
    /// <param name="loggerProvider">The logger provider to use for logging HTTP requests and responses.</param>
    public HttpClientMock(ILoggerProvider? loggerProvider)
        : this(loggerProvider is null ? null : builder => builder.AddProvider(loggerProvider))
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with a logger.</summary>
    /// <param name="logger">The logger to use for logging HTTP requests and responses.</param>
    public HttpClientMock(ILogger? logger)
        : this(logger is null ? null : builder => builder.AddProvider(new SingletonLogger(logger)))
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with custom logging configuration.</summary>
    /// <param name="configureLogging">An action to configure logging.</param>
    public HttpClientMock(Action<ILoggingBuilder>? configureLogging)
        : this(configureLogging, configureServices: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with a logger and custom services.</summary>
    /// <param name="logger">The logger to use for logging HTTP requests and responses.</param>
    /// <param name="configureServices">An action to configure services.</param>
    public HttpClientMock(ILogger? logger, Action<IServiceCollection>? configureServices)
        : this(logger is null ? null : builder => builder.AddProvider(new SingletonLogger(logger)), configureServices)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with a logger provider and custom services.</summary>
    /// <param name="loggerProvider">The logger provider to use for logging HTTP requests and responses.</param>
    /// <param name="configureServices">An action to configure services.</param>
    public HttpClientMock(ILoggerProvider? loggerProvider, Action<IServiceCollection>? configureServices)
        : this(loggerProvider is null ? null : builder => builder.AddProvider(loggerProvider), configureServices)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="HttpClientMock"/> class with custom logging and service configuration.</summary>
    /// <param name="configureLogging">An action to configure logging.</param>
    /// <param name="configureServices">An action to configure services.</param>
    public HttpClientMock(Action<ILoggingBuilder>? configureLogging, Action<IServiceCollection>? configureServices)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            ContentRootPath = AppContext.BaseDirectory,
            EnvironmentName = Environments.Production,
        });

        // The mock must not depend on ambient state, so the configuration of the host application
        // ("appsettings.json", "ASPNETCORE_*"/"DOTNET_*" environment variables, command line) is discarded.
        // Use configureServices to add the sources the mock actually needs.
        builder.Configuration.Sources.Clear();

        builder.Services.Configure<ConsoleLifetimeOptions>(opts => opts.SuppressStatusMessages = true);
        builder.Services.AddHttpClient();
        builder.Services.AddSingleton<IHttpMessageHandlerBuilderFilter, DefaultHttpMessageHandlerBuilderFilter>();
        builder.Services.AddSingleton<MatcherPolicy, OriginMatcherPolicy>();
        builder.Services.AddSingleton<MatcherPolicy, QueryStringMatcherPolicy>();
        builder.Services.AddSingleton<RequestCounter>();
        builder.Services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
        builder.Logging.ClearProviders();
        configureLogging?.Invoke(builder.Logging);
        configureServices?.Invoke(builder.Services);

        builder.WebHost.UseTestServer();
        Application = builder.Build();
        // WebApplication runs the routing middleware before any middleware added here, so the endpoint is already
        // selected. Counting on the way in means a request is counted even when its handler throws, and that
        // RequestCounter.Get() called from a handler includes the request being handled.
        Application.Use((context, next) =>
        {
            var counter = context.RequestServices.GetRequiredService<RequestCounter>();
            counter.IncrementTotal();
            counter.IncrementEndpoint(context);
            return next();
        });
    }

    /// <summary>Gets the underlying <see cref="WebApplication"/> instance.</summary>
    public WebApplication Application { get; }

    /// <summary>Starts the mock server, and waits until its hosted services are started.</summary>
    /// <remarks>
    /// Calling this method is optional: <see cref="CreateHttpClient"/> and <see cref="CreateHttpMessageHandler"/> start the
    /// server, but they block the current thread until it is started. Map the endpoints before you start the server.
    /// </remarks>
    /// <param name="cancellationToken">A token to stop waiting. It does not stop the server.</param>
    /// <returns>A task that completes when the server is started, or that fails with the error that prevents it from starting.</returns>
    public Task StartAsync(CancellationToken cancellationToken = default) => EnsureStartedAsync().WaitAsync(cancellationToken);

    /// <summary>Creates an <see cref="HttpClient"/> that sends requests to the mock server.</summary>
    /// <remarks>The first call starts the server, and blocks until it is started. Use <see cref="StartAsync"/> to start it without blocking.</remarks>
    /// <returns>An <see cref="HttpClient"/> configured to send requests to the mock server.</returns>
    public HttpClient CreateHttpClient()
    {
        EnsureStartedAsync().GetAwaiter().GetResult();
        return Application.GetTestClient();
    }

    /// <summary>Creates an <see cref="HttpMessageHandler"/> that sends requests to the mock server.</summary>
    /// <remarks>The first call starts the server, and blocks until it is started. Use <see cref="StartAsync"/> to start it without blocking.</remarks>
    /// <returns>An <see cref="HttpMessageHandler"/> configured to send requests to the mock server.</returns>
    public HttpMessageHandler CreateHttpMessageHandler()
    {
        EnsureStartedAsync().GetAwaiter().GetResult();
        return Application.GetTestServer().CreateHandler();
    }

    private async Task EnsureStartedAsync()
    {
        Task runTask;
        lock (_lock)
        {
            runTask = _runTask ??= Run();
        }

        await Task.WhenAny(runTask, _started.Task).ConfigureAwait(false);

        // The host disposes itself when startup fails. Observing the task reports the actual error instead of the
        // ObjectDisposedException that using the disposed application would raise.
        if (runTask.IsCompleted)
        {
            await runTask.ConfigureAwait(false);
        }
    }

    private Task Run()
    {
        // The caller can start the application itself
        if (Application.Lifetime.ApplicationStarted.IsCancellationRequested)
            return Task.CompletedTask;

        Application.Lifetime.ApplicationStarted.Register(() => _started.TrySetResult());

        // A hosted service must not resume on the synchronization context of the caller, which CreateHttpClient blocks
        return Task.Run(() => Application.RunAsync());
    }

    /// <summary>Disposes the mock server asynchronously.</summary>
    /// <returns>A <see cref="ValueTask"/> representing the asynchronous dispose operation.</returns>
    public ValueTask DisposeAsync() => Application.DisposeAsync();

    /// <summary>Configures the mock to forward unmatched requests to the actual upstream server.</summary>
    public void ForwardUnknownRequestsToUpstream()
    {
        Application.Map(RoutePatternFactory.Parse("{**catchAll}"), () => Results.Extensions.ForwardToUpstream());
    }

    /// <summary>Configures the mock to forward unmatched requests to the actual upstream server using the specified <see cref="HttpClient"/>.</summary>
    /// <param name="httpClient">The <see cref="HttpClient"/> to use for forwarding requests.</param>
    public void ForwardUnknownRequestsToUpstream(HttpClient httpClient)
    {
        Application.Map(RoutePatternFactory.Parse("{**catchAll}"), () => Results.Extensions.ForwardToUpstream(httpClient));
    }

    private IEndpointConventionBuilder Map(string[] methods, string path, Delegate handler)
    {
        return MapCore(path, path => Application.MapMethods(path, methods, handler));
    }

    private IEndpointConventionBuilder Map(string[] methods, string path, RequestDelegate handler)
    {
        return MapCore(path, path => Application.MapMethods(path, methods, handler));
    }

    private static IEndpointConventionBuilder MapCore(string path, Func<string, IEndpointConventionBuilder> mapMethodFunc)
    {
        var url = MockUrl.Parse(path);
        var method = mapMethodFunc(url.RouteTemplate);
        var order = 0;

        if (url.Origin is not null)
        {
            method = method.WithMetadata(url.Origin);

            // An absolute URL takes precedence over every relative one, even when the relative one has a query string or a
            // more specific path: "https://example.com/users/{id}" and "/users/1?a=b"
            order -= 2;
        }

        if (url.Query is not null)
        {
            method = method.WithMetadata(new QueryStringMetadata(url.Query));
            order--;
        }

        method.WithOrder(order);
        return method;
    }

    private sealed class SingletonLogger(ILogger logger) : ILoggerProvider
    {
        public ILogger CreateLogger(string categoryName) => logger;
        public void Dispose() { }
    }
}
