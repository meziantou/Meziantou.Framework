using Microsoft.Extensions.Logging;
using Xunit;

#pragma warning disable IDE1006 // Naming Styles
namespace Meziantou.Extensions.Logging.Xunit.v3;
#pragma warning restore IDE1006 // Naming Styles

/// <summary>Provides an implementation of <see cref="ILogger"/> that writes logs to xUnit.net's <see cref="ITestOutputHelper"/>.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/XunitLoggerTests.cs" ref:region="XUnitLogger_Example" ref:dedent="true">
/// public sealed class MyTests(ITestOutputHelper testOutputHelper)
/// {
///     [Fact]
///     public void MyTest()
///     {
///         var logger = XUnitLogger.CreateLogger(testOutputHelper);
///         logger.LogInformation("This message will appear in the test output");
///     }
/// }
/// </code>
/// </example>
public class XUnitLogger : ILogger
{
    private readonly ITestOutputHelper? _testOutputHelper;
    private readonly Func<ITestOutputHelper?>? _testOutputHelperAccessor;
    private readonly string? _categoryName;
    private readonly XUnitLoggerOptions _options;
    private readonly IExternalScopeProvider _scopeProvider;

    /// <summary>Creates a new logger instance without a test output helper.</summary>
    /// <returns>A new <see cref="ILogger"/> instance.</returns>
    public static ILogger CreateLogger() => CreateLogger(testOutputHelper: null);

    /// <summary>Creates a new logger instance with the specified test output helper.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <returns>A new <see cref="ILogger"/> instance.</returns>
    public static ILogger CreateLogger(ITestOutputHelper? testOutputHelper) => CreateLogger(testOutputHelper, options: null);

    /// <summary>Creates a new logger instance with the specified test output helper.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="options">The logger options.</param>
    /// <returns>A new <see cref="ILogger"/> instance.</returns>
    public static ILogger CreateLogger(ITestOutputHelper? testOutputHelper, XUnitLoggerOptions? options) => new XUnitLogger(testOutputHelper, new LoggerExternalScopeProvider(), "", options);

    /// <summary>Creates a new typed logger instance without a test output helper.</summary>
    /// <typeparam name="T">The type whose name is used for the logger category.</typeparam>
    /// <returns>A new <see cref="ILogger{T}"/> instance.</returns>
    public static ILogger<T> CreateLogger<T>() => new XUnitLogger<T>(testOutputHelper: null, new LoggerExternalScopeProvider());

    /// <summary>Creates a new typed logger instance with the specified test output helper.</summary>
    /// <typeparam name="T">The type whose name is used for the logger category.</typeparam>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <returns>A new <see cref="ILogger{T}"/> instance.</returns>
    public static ILogger<T> CreateLogger<T>(ITestOutputHelper? testOutputHelper) => CreateLogger<T>(testOutputHelper, options: null);

    /// <summary>Creates a new typed logger instance with the specified test output helper.</summary>
    /// <typeparam name="T">The type whose name is used for the logger category.</typeparam>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="options">The logger options [optional].</param>
    /// <returns>A new <see cref="ILogger{T}"/> instance.</returns>
    public static ILogger<T> CreateLogger<T>(ITestOutputHelper? testOutputHelper, XUnitLoggerOptions? options) => new XUnitLogger<T>(testOutputHelper, new LoggerExternalScopeProvider(), options);

    /// <summary>Initializes a new instance of the <see cref="XUnitLogger"/> class.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="scopeProvider">The scope provider.</param>
    /// <param name="categoryName">The category name for messages produced by the logger.</param>
    /// <remarks>Scopes are not appended to the messages. Use the overload taking <see cref="XUnitLoggerOptions"/> to change it.</remarks>
    public XUnitLogger(ITestOutputHelper? testOutputHelper, LoggerExternalScopeProvider scopeProvider, string? categoryName)
        : this(testOutputHelper, scopeProvider, categoryName, appendScope: false)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLogger"/> class.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="scopeProvider">The scope provider.</param>
    /// <param name="categoryName">The category name for messages produced by the logger.</param>
    /// <param name="appendScope">Whether to include scopes when logging.</param>
    public XUnitLogger(ITestOutputHelper? testOutputHelper, LoggerExternalScopeProvider scopeProvider, string? categoryName, bool appendScope)
        : this(testOutputHelper, scopeProvider, categoryName, options: new XUnitLoggerOptions { IncludeScopes = appendScope })
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLogger"/> class.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="scopeProvider">The scope provider.</param>
    /// <param name="categoryName">The category name for messages produced by the logger.</param>
    /// <param name="options">The logger options.</param>
    public XUnitLogger(ITestOutputHelper? testOutputHelper, LoggerExternalScopeProvider scopeProvider, string? categoryName, XUnitLoggerOptions? options)
        : this(testOutputHelper, (IExternalScopeProvider)scopeProvider, categoryName, options)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLogger"/> class.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="scopeProvider">The scope provider.</param>
    /// <param name="categoryName">The category name for messages produced by the logger.</param>
    /// <param name="options">The logger options.</param>
    public XUnitLogger(ITestOutputHelper? testOutputHelper, IExternalScopeProvider scopeProvider, string? categoryName, XUnitLoggerOptions? options)
    {
        _testOutputHelper = testOutputHelper;
        _scopeProvider = scopeProvider;
        _categoryName = categoryName;
        _options = options ?? new();
    }

    internal XUnitLogger(ITestOutputHelper? testOutputHelper, Func<ITestOutputHelper?>? testOutputHelperAccessor, IExternalScopeProvider scopeProvider, string? categoryName, XUnitLoggerOptions? options)
        : this(testOutputHelper, scopeProvider, categoryName, options)
    {
        _testOutputHelperAccessor = testOutputHelperAccessor;
    }

    /// <inheritdoc/>
    public bool IsEnabled(LogLevel logLevel) => logLevel is not LogLevel.None;

    /// <inheritdoc/>
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => _scopeProvider.Push(state);

    /// <inheritdoc/>
    [SuppressMessage("ApiDesign", "RS0030:Do not use banned APIs")]
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        if (!IsEnabled(logLevel))
            return;

        var testOutputHelper = _testOutputHelper ?? _testOutputHelperAccessor?.Invoke() ?? TestContext.Current.TestOutputHelper;
        if (testOutputHelper is null)
            return;

        var sb = new StringBuilder();

        if (_options.TimestampFormat is not null)
        {
            var now = _options.UseUtcTimestamp ? DateTimeOffset.UtcNow : DateTimeOffset.Now;
            var timestamp = now.ToString(_options.TimestampFormat, CultureInfo.InvariantCulture);
            sb.Append(timestamp).Append(' ');
        }

        if (_options.IncludeLogLevel)
        {
            sb.Append(GetLogLevelString(logLevel)).Append(' ');
        }

        if (_options.IncludeCategory)
        {
            sb.Append('[').Append(_categoryName).Append("] ");
        }

        sb.Append(formatter(state, exception));

        // Append scopes before the exception, so a long stack trace does not push them out of view
        if (_options.IncludeScopes)
        {
            _scopeProvider.ForEachScope((scope, state) =>
            {
                state.Append(Environment.NewLine).Append(" => ");
                state.Append(scope);
            }, sb);
        }

        if (exception is not null)
        {
            sb.Append(Environment.NewLine).Append(exception);
        }

        try
        {
            testOutputHelper.WriteLine(sb.ToString());
        }
        catch (InvalidOperationException)
        {
            // Xunit.v3.TestOutputHelper throws when the test it belongs to is no longer active.
            // Any other failure belongs to the ITestOutputHelper implementation and is left to surface.
        }
    }

    private static string GetLogLevelString(LogLevel logLevel)
    {
        return logLevel switch
        {
            LogLevel.Trace => "trce",
            LogLevel.Debug => "dbug",
            LogLevel.Information => "info",
            LogLevel.Warning => "warn",
            LogLevel.Error => "fail",
            LogLevel.Critical => "crit",
            _ => logLevel.ToString(),
        };
    }
}
