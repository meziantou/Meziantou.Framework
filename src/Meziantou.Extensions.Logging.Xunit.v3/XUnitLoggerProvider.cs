using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Xunit;

#pragma warning disable IDE1006 // Naming Styles
namespace Meziantou.Extensions.Logging.Xunit.v3;
#pragma warning restore IDE1006

/// <summary>Provides an implementation of <see cref="ILoggerProvider"/> that creates loggers writing to xUnit.net's <see cref="ITestOutputHelper"/>.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/XunitLoggerTests.cs" ref:region="XUnitLoggerProvider_Example" ref:dedent="true">
/// var testOutputHelper = TestContext.Current.TestOutputHelper;
/// using var provider = new XUnitLoggerProvider(testOutputHelper);
/// using var host = new HostBuilder()
///     .ConfigureLogging(builder =&gt;
///     {
///         builder.Services.AddSingleton&lt;ILoggerProvider&gt;(provider);
///     })
///     .Build();
///
/// var logger = host.Services.GetRequiredService&lt;ILoggerFactory&gt;().CreateLogger("MyCategory");
/// logger.LogInformation("This message will appear in the test output");
/// </code>
/// </example>
[ProviderAlias("XUnit")]
public sealed class XUnitLoggerProvider : ILoggerProvider, ISupportExternalScope
{
    private readonly ITestOutputHelper? _testOutputHelper;
    private readonly Func<ITestOutputHelper?>? _testOutputHelperAccessor;
    private readonly XUnitLoggerOptions _options;
    private readonly ConcurrentDictionary<string, XUnitLogger> _loggers = new(StringComparer.Ordinal);

    private readonly MutableExternalScopeProvider _scopeProvider = new(new LoggerExternalScopeProvider());

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class.</summary>
    public XUnitLoggerProvider()
        : this(testOutputHelper: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class with the specified test output helper.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    public XUnitLoggerProvider(ITestOutputHelper? testOutputHelper)
        : this(testOutputHelper, options: null)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class with the specified test output helper and scope behavior.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="appendScope">Whether to include scopes when logging.</param>
    public XUnitLoggerProvider(ITestOutputHelper? testOutputHelper, bool appendScope)
        : this(testOutputHelper, new XUnitLoggerOptions { IncludeScopes = appendScope })
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class with the specified options.</summary>
    /// <param name="options">The logger options.</param>
    public XUnitLoggerProvider(XUnitLoggerOptions? options)
        : this(testOutputHelper: null, options)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class with the specified test output helper and options.</summary>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="options">The logger options.</param>
    public XUnitLoggerProvider(ITestOutputHelper? testOutputHelper, XUnitLoggerOptions? options)
    {
        _testOutputHelper = testOutputHelper;
        _options = options ?? new XUnitLoggerOptions();
    }

    /// <summary>Initializes a new instance of the <see cref="XUnitLoggerProvider"/> class with a function that returns the test output helper.</summary>
    /// <param name="testOutputHelperAccessor">Returns the xUnit.net test output helper to write to. It is called for each entry, from the thread that logs it. When it returns <see langword="null"/>, the entry is written to the test that is running.</param>
    /// <param name="options">The logger options.</param>
    // The lower priority keeps the calls that pass a null literal compiling: they use the overload that takes an ITestOutputHelper
    [OverloadResolutionPriority(-1)]
    public XUnitLoggerProvider(Func<ITestOutputHelper?> testOutputHelperAccessor, XUnitLoggerOptions? options = null)
        : this(testOutputHelper: null, options)
    {
        ArgumentNullException.ThrowIfNull(testOutputHelperAccessor);
        _testOutputHelperAccessor = testOutputHelperAccessor;
    }

    /// <inheritdoc/>
    public ILogger CreateLogger(string categoryName)
    {
        return _loggers.GetOrAdd(categoryName, static (name, state) => new XUnitLogger(state._testOutputHelper, state._testOutputHelperAccessor, state._scopeProvider, name, state._options), this);
    }

    /// <summary>Sets the external scope provider supplied by the logger factory.</summary>
    /// <param name="scopeProvider">The scope provider the factory uses to track scopes.</param>
    /// <remarks>
    /// Implementing <see cref="ISupportExternalScope"/> is what makes the factory route its scopes
    /// through this provider, including the ones it synthesises from the current activity when
    /// <c>LoggerFactoryOptions.ActivityTrackingOptions</c> is set.
    /// </remarks>
    public void SetScopeProvider(IExternalScopeProvider scopeProvider)
    {
        _scopeProvider.Current = scopeProvider;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
