#pragma warning disable CA1848 // Use the LoggerMessage delegates
#pragma warning disable IDE1006 // Naming Styles
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Meziantou.Extensions.Logging.Xunit.v3.Tests;

public sealed class WebApplicationFactoryTests
{
    #region XUnitLogger_SharedWebApplicationFactory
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
    #endregion

    #region XUnitLogger_TestOutputHelperAccessor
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
    #endregion

    [Fact]
    public async Task ByDefaultTheApplicationDoesNotKnowTheCurrentTest()
    {
        using var application = new WebApplicationFactory<Program>();
        using var factory = application.WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddXunit()));
        using var client = factory.CreateClient();
        _ = await client.GetStringAsync(new Uri("/?request", UriKind.Relative), TestContext.Current.CancellationToken);

        Assert.DoesNotContain("/?request", TestContext.Current.TestOutputHelper!.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABackgroundServiceWritesToTheOutputReturnedByTheAccessor()
    {
        ITestOutputHelper? current = null;
        using var application = new WebApplicationFactory<Program>();
        using var factory = application.WithWebHostBuilder(builder =>
        {
            builder.ConfigureLogging(logging => logging.AddXunit(() => current));
            builder.ConfigureServices(services => services.AddHostedService<PeriodicService>());
        });

        using var client = factory.CreateClient();
        for (var i = 0; i < 2; i++)
        {
            var output = new InMemoryTestOutputHelper();
            Volatile.Write(ref current, output);
            while (!output.Output.Contains("From the background service", StringComparison.Ordinal))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(10), TestContext.Current.CancellationToken);
            }
        }
    }

    private sealed class PeriodicService(ILogger<PeriodicService> logger) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                logger.LogInformation("From the background service");
                await Task.Delay(TimeSpan.FromMilliseconds(10), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }
}
