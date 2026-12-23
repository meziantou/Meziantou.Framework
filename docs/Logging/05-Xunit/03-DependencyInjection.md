---
title: Dependency injection
description: Register the xUnit.net logger in a host or in an ASP.NET Core application under test, and filter its entries.
---

## Register the logger in a host

[AddXunit](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerBuilderExtensions.AddXunit) adds the provider to a logging builder:

<!-- ref:../../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/XunitLoggerTests.cs;region=XUnitLogger_AddXunit;format=md-fenced-code-block;dedent=true -->
```csharp
using var host = new HostBuilder()
    .ConfigureLogging(builder =>
    {
        builder.AddXunit();
    })
    .Build();
```
<!-- endref -->

| Overload | Writes to |
| --- | --- |
| [AddXunit()](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerBuilderExtensions.AddXunit) | The test that is running |
| `AddXunit(options)` | The test that is running, with [output options](02-Options.md) |
| `AddXunit(testOutputHelper)` | That test |
| `AddXunit(testOutputHelper, options)` | That test, with output options |
| `AddXunit(testOutputHelperAccessor, options)` | The `ITestOutputHelper` that the `Func<ITestOutputHelper?>` returns when an entry is logged. When it returns `null`, the test that is running |

Use the parameterless overload to write to whichever test is running, and pass an `ITestOutputHelper` only when you need to target a specific test. The test that is running is only known by [the code that the test calls](01-Overview.md#write-to-the-test-that-is-running). Calling [AddXunit()](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerBuilderExtensions.AddXunit) several times registers a single provider, while each call that takes an argument registers one more.

`ITestOutputHelper` and [XUnitLoggerOptions](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerOptions) are both optional reference types, so `AddXunit(null)` is ambiguous and does not compile. Call [AddXunit()](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerBuilderExtensions.AddXunit), or name the argument (`AddXunit(testOutputHelper: null)`) when you pass a variable that may be `null`. The same applies to the constructors of [XUnitLoggerProvider](cref:Meziantou.Extensions.Logging.Xunit.v3.XUnitLoggerProvider), which you can also register yourself as a singleton `ILoggerProvider`.

## Filter the entries

The provider alias is `XUnit`. The filters of the logging configuration apply as for any provider, so `SetMinimumLevel` sets the levels written to the test output, and the configuration can filter this provider alone:

```json
{
  "Logging": {
    "XUnit": {
      "LogLevel": {
        "Default": "Warning"
      }
    }
  }
}
```

## Test an ASP.NET Core application

With a `WebApplicationFactory` (from the `Microsoft.AspNetCore.Mvc.Testing` package), add the logger in the logging builder of the application:

<!-- ref:../../../samples/Meziantou.Extensions.Logging.Xunit.v3.Samples/UnitTest1.cs;region=XUnitLogger_WebApplicationFactory;format=md-fenced-code-block;dedent=true -->
```csharp
public class UnitTest1(ITestOutputHelper testOutputHelper)
{
    [Fact]
    public async Task Test1()
    {
        using var application = new WebApplicationFactory<Program>();
        using var factory = application.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(builder =>
            {
                // You can override the logging configuration if needed
                //builder.SetMinimumLevel(LogLevel.Trace);
                //builder.AddFilter(_ => true);

                // Register the xUnit logger provider
                builder.AddXunit(testOutputHelper, new XUnitLoggerOptions { IncludeScopes = true });
            });
        });

        using var client = factory.CreateClient();
        _ = await client.GetStringAsync(new Uri("/", UriKind.Relative), TestContext.Current.CancellationToken);
    }
}
```
<!-- endref -->

To also assert on the entries, add the [in-memory logger](../04-InMemory/03-ApplicationTests.md) to the same logging builder.

### Share the application between the tests

When a fixture shares the factory, call `AddXunit()` without a helper, and set `Server.PreserveExecutionContext` to `true`. By default, the test server does not give the execution context of the test to the application, so the logger does not know which test sent the request, and the entries are dropped:

<!-- ref:../../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/WebApplicationFactoryTests.cs;region=XUnitLogger_SharedWebApplicationFactory;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class ApplicationFixture : WebApplicationFactory<Program>
{
    public ApplicationFixture()
    {
        // The code that processes a request must know the test that sent it
        Server.PreserveExecutionContext = true;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(logging => logging.AddXunit());
    }
}

public sealed class SharedApplicationTests(ApplicationFixture application) : IClassFixture<ApplicationFixture>
{
    [Theory]
    [InlineData("/?test=1")]
    [InlineData("/?test=2")]
    public async Task TheLogsOfTheRequestAreInTheOutputOfTheTest(string url)
    {
        using var client = application.CreateClient();
        _ = await client.GetStringAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Contains(url, TestContext.Current.TestOutputHelper!.Output, StringComparison.Ordinal);
    }
}
```
<!-- endref -->

Set the property before creating the clients: a client keeps the value it was created with.

The background services do not process a request, so they never know the test that is running. They keep the execution context in which the host was started: their entries go to the test that started the host, then they are dropped once this test ends. When a fixture starts the host, as in the example above, they are always dropped.

To get these entries too, let each test tell the fixture where to write:

<!-- ref:../../../tests/Meziantou.Extensions.Logging.Xunit.v3.Tests/WebApplicationFactoryTests.cs;region=XUnitLogger_TestOutputHelperAccessor;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class ApplicationWithOutputFixture : WebApplicationFactory<Program>
{
    public ITestOutputHelper? TestOutputHelper { get; set; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureLogging(logging => logging.AddXunit(() => TestOutputHelper));
    }
}

public sealed class SharedApplicationWithOutputTests : IClassFixture<ApplicationWithOutputFixture>, IDisposable
{
    private readonly ApplicationWithOutputFixture _application;

    public SharedApplicationWithOutputTests(ApplicationWithOutputFixture application, ITestOutputHelper testOutputHelper)
    {
        _application = application;
        _application.TestOutputHelper = testOutputHelper;
    }

    public void Dispose() => _application.TestOutputHelper = null;

    // The tests share the property of the fixture, so they must not run in parallel
    [Theory(DisableParallelization = true)]
    [InlineData("/?test=1")]
    [InlineData("/?test=2")]
    public async Task TheLogsOfTheRequestAreInTheOutputOfTheTest(string url)
    {
        using var client = _application.CreateClient();
        _ = await client.GetStringAsync(new Uri(url, UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.Contains(url, TestContext.Current.TestOutputHelper!.Output, StringComparison.Ordinal);
    }
}
```
<!-- endref -->

The fixture holds a single helper, so the tests that share it must not run in parallel. By default, xUnit.net does not run the tests of a class in parallel; `DisableParallelization` is only needed when your configuration does.
