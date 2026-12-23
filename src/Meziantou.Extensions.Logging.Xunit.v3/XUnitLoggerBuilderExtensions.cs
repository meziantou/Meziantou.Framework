using System.Runtime.CompilerServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Xunit;

#pragma warning disable IDE1006 // Naming Styles
namespace Meziantou.Extensions.Logging.Xunit.v3;
#pragma warning restore IDE1006 // Naming Styles

/// <summary>Provides extension methods for <see cref="ILoggingBuilder"/> to add xUnit.net logging support.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/XunitLoggerTests.cs" ref:region="XUnitLoggerBuilderExtensions_Example" ref:dedent="true">
/// var testOutputHelper = TestContext.Current.TestOutputHelper;
/// using var host = new HostBuilder()
///     .ConfigureLogging(builder =&gt;
///     {
///         builder.AddXunit(testOutputHelper);
///     })
///     .Build();
///
/// var logger = host.Services.GetRequiredService&lt;ILoggerFactory&gt;().CreateLogger("MyCategory");
/// logger.LogInformation("This message will appear in the test output");
/// </code>
/// </example>
public static class XUnitLoggerBuilderExtensions
{
    /// <summary>Adds an xUnit.net logger provider to the logging builder.</summary>
    /// <param name="builder">The <see cref="ILoggingBuilder"/> to add the provider to.</param>
    /// <returns>The <see cref="ILoggingBuilder"/> so that additional calls can be chained.</returns>
    /// <remarks>
    /// Calling this method more than once registers a single provider. The logger resolves the
    /// test output helper from <see cref="TestContext.Current"/> when it writes, so a second
    /// registration would only duplicate the output.
    /// </remarks>
    public static ILoggingBuilder AddXunit(this ILoggingBuilder builder)
    {
        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<ILoggerProvider, XUnitLoggerProvider>());
        return builder;
    }

    /// <summary>Adds an xUnit.net logger provider to the logging builder with the specified test output helper.</summary>
    /// <param name="builder">The <see cref="ILoggingBuilder"/> to add the provider to.</param>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <returns>The <see cref="ILoggingBuilder"/> so that additional calls can be chained.</returns>
    /// <remarks>Each call adds a provider, so calling this method several times with a different test output helper writes the logs several times.</remarks>
    public static ILoggingBuilder AddXunit(this ILoggingBuilder builder, ITestOutputHelper? testOutputHelper)
    {
        builder.Services.AddSingleton<ILoggerProvider>(_ => new XUnitLoggerProvider(testOutputHelper));
        return builder;
    }

    /// <summary>Adds an xUnit.net logger provider to the logging builder with the specified options.</summary>
    /// <param name="builder">The <see cref="ILoggingBuilder"/> to add the provider to.</param>
    /// <param name="options">The logger options.</param>
    /// <returns>The <see cref="ILoggingBuilder"/> so that additional calls can be chained.</returns>
    /// <remarks>Each call adds a provider, so calling this method several times with a different options writes the logs several times.</remarks>
    public static ILoggingBuilder AddXunit(this ILoggingBuilder builder, XUnitLoggerOptions? options)
    {
        builder.Services.AddSingleton<ILoggerProvider>(_ => new XUnitLoggerProvider(options));
        return builder;
    }

    /// <summary>Adds an xUnit.net logger provider to the logging builder with the specified test output helper and options.</summary>
    /// <param name="builder">The <see cref="ILoggingBuilder"/> to add the provider to.</param>
    /// <param name="testOutputHelper">The xUnit.net test output helper.</param>
    /// <param name="options">The logger options.</param>
    /// <returns>The <see cref="ILoggingBuilder"/> so that additional calls can be chained.</returns>
    /// <remarks>Each call adds a provider, so calling this method several times with a different test output helper and options writes the logs several times.</remarks>
    public static ILoggingBuilder AddXunit(this ILoggingBuilder builder, ITestOutputHelper? testOutputHelper, XUnitLoggerOptions? options)
    {
        builder.Services.AddSingleton<ILoggerProvider>(_ => new XUnitLoggerProvider(testOutputHelper, options));
        return builder;
    }

    /// <summary>Adds an xUnit.net logger provider to the logging builder with a function that returns the test output helper.</summary>
    /// <param name="builder">The <see cref="ILoggingBuilder"/> to add the provider to.</param>
    /// <param name="testOutputHelperAccessor">Returns the xUnit.net test output helper to write to. It is called for each entry, from the thread that logs it. When it returns <see langword="null"/>, the entry is written to the test that is running.</param>
    /// <param name="options">The logger options.</param>
    /// <returns>The <see cref="ILoggingBuilder"/> so that additional calls can be chained.</returns>
    /// <remarks>
    /// Use this method for an application shared by several tests, whose code does not run in the execution context of the test,
    /// such as a background service. Each call adds a provider.
    /// </remarks>
    [OverloadResolutionPriority(-1)]
    public static ILoggingBuilder AddXunit(this ILoggingBuilder builder, Func<ITestOutputHelper?> testOutputHelperAccessor, XUnitLoggerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(testOutputHelperAccessor);

        builder.Services.AddSingleton<ILoggerProvider>(_ => new XUnitLoggerProvider(testOutputHelperAccessor, options));
        return builder;
    }
}
