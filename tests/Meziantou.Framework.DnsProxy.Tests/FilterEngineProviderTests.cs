using System.Diagnostics;
using System.Net;
using Meziantou.DnsProxy;
using Meziantou.DnsProxy.Filtering;
using Meziantou.Framework.Diagnostics;
using Meziantou.Framework.DnsFilter;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Meziantou.Framework.DnsProxy.Tests;

public sealed class FilterEngineProviderTests
{
    [Fact]
    public async Task RefreshAsync_WithNoFilters_KeepsRuleSetEmpty()
    {
        var options = Options.Create(new DnsProxyOptions
        {
            Filters = [],
        });

        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK));
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        var provider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);
        await provider.RefreshAsync(CancellationToken.None);

        var result = provider.Engine.Evaluate("example.com", DnsFilterQueryType.A);
        Assert.False(result.IsMatched);
        Assert.Equal(0, provider.RuleCount);
    }

    [Fact]
    public async Task RefreshAsync_LoadsRemoteFiltersWithoutBlockingCalls()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters =
            [
                new FilterListOption
                {
                    Url = "https://filters.example/list.txt",
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        using var serviceProvider = CreateServiceProvider(request =>
        {
            Assert.Equal("https://filters.example/list.txt", request.RequestUri!.ToString());
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("||blocked.example.com^"),
            };
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);

        var result = provider.Engine.Evaluate("blocked.example.com");
        Assert.True(result.IsMatched);
        Assert.Equal(1, provider.RuleCount);
    }

    [Fact]
    public async Task RefreshAsync_LogsTheDisabledRulesOnce()
    {
        const string Rule = "/^(a+)+$/";
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters = [new FilterListOption { Url = "https://filters.example/list.txt", Format = nameof(DnsFilterListFormat.AdBlock) }],
        });
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Rule + "\n||blocked.example.com^") });
        var logger = new ListLogger<FilterEngineProvider>();
        var provider = new FilterEngineProvider(serviceProvider.GetRequiredService<IHttpClientFactory>(), options, logger);
        await provider.RefreshAsync(XunitCancellationToken);

        Assert.False(provider.Engine.Evaluate(new string('a', 60) + ".example.com").IsMatched);
        await provider.RefreshAsync(XunitCancellationToken);
        await provider.RefreshAsync(XunitCancellationToken);

        Assert.Single(logger.Messages, message => message.Contains(Rule, StringComparison.Ordinal));
        Assert.True(provider.Engine.Evaluate("blocked.example.com").IsMatched);
    }

    [Fact]
    public async Task RefreshAsync_AcceptsAListThatBecomesMostlyCosmetic()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters = [new FilterListOption { Url = "https://filters.example/list.txt", Format = nameof(DnsFilterListFormat.AdBlock) }],
        });
        var content = "||first.example.com^";
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(content) });
        var provider = new FilterEngineProvider(serviceProvider.GetRequiredService<IHttpClientFactory>(), options, NullLogger<FilterEngineProvider>.Instance);
        await provider.RefreshAsync(XunitCancellationToken);

        content = "||second.example.com^\n" + string.Join('\n', Enumerable.Repeat("example.com##.banner", 50));
        await provider.RefreshAsync(XunitCancellationToken);

        Assert.True(provider.Engine.Evaluate("second.example.com").IsMatched);
        Assert.False(provider.Engine.Evaluate("example.com").IsMatched);
    }

    [Fact]
    public async Task RefreshAsync_DoesNotReportRulesBeforeTheEngineMatchesThem()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters =
            [
                new FilterListOption
                {
                    Url = "https://filters.example/list.txt",
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        // A large list makes building the engine slow enough for a reader to observe a rule count published before the
        // engine that matches it.
        var listText = string.Join('\n', Enumerable.Range(0, 20_000).Select(i => $"||blocked{i}.example.com^"));
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(listText),
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        // Callers use the rule count as a readiness signal, so the engine must already match the rules it reports.
        using var readerTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var reader = Task.Factory.StartNew(() =>
        {
            while (provider.RuleCount is 0 && !readerTimeout.IsCancellationRequested)
            {
            }

            return provider.Engine.Evaluate("blocked0.example.com").IsMatched;
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

        await provider.RefreshAsync(CancellationToken.None);

        Assert.True(await reader, "The provider reported loaded rules while the engine was still matching the previous rule set.");
    }

    [Fact]
    public async Task RefreshAsync_EmitsActivitiesWhenLoadingRemoteFilters()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var filterUrl = $"https://filters.example/{Guid.NewGuid():N}.txt";
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters =
            [
                new FilterListOption
                {
                    Url = filterUrl,
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        // The scope only reports the activities started by this test, so no extra filtering is needed to ignore the other tests
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions { SourceNames = ["Meziantou.DnsProxy"] });

        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("||blocked.example.com^"),
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);

        var loadActivity = Assert.Single(listener.Activities, activity => activity.OperationName == "dns_proxy.filters.load");
        var refreshActivity = Assert.Single(listener.Activities, activity => activity.OperationName == "dns_proxy.filters.refresh");

        Assert.Equal(refreshActivity.SpanId, loadActivity.ParentSpanId);
        Assert.Equal(ActivityStatusCode.Ok, refreshActivity.Status);
        Assert.Equal(ActivityStatusCode.Ok, loadActivity.Status);
        Assert.Equal(1, Assert.IsType<int>(refreshActivity.GetTagItem("dns_proxy.filter.count")));
        Assert.Equal(1, Assert.IsType<int>(refreshActivity.GetTagItem("dns_proxy.filter.loaded_count")));
        Assert.Equal(0, Assert.IsType<int>(refreshActivity.GetTagItem("dns_proxy.filter.failed_count")));
        Assert.Equal(1, Assert.IsType<int>(refreshActivity.GetTagItem("dns_proxy.rule.count")));
        Assert.Equal(filterUrl, loadActivity.GetTagItem("dns_proxy.filter.url"));
        Assert.Equal(nameof(DnsFilterListFormat.AdBlock), loadActivity.GetTagItem("dns_proxy.filter.format"));
        Assert.Equal(1, Assert.IsType<int>(loadActivity.GetTagItem("dns_proxy.filter.rule_count")));
    }

    [Fact]
    public async Task RefreshAsync_CachesRemoteFiltersAndLoadsCachedFiltersOnStartup()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters =
            [
                new FilterListOption
                {
                    Url = "https://filters.example/list.txt",
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("||cached.example.com^"),
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);

        using var cachedServiceProvider = CreateServiceProvider(_ => throw new InvalidOperationException("Remote refresh failed."));
        var cachedFactory = cachedServiceProvider.GetRequiredService<IHttpClientFactory>();

        var cachedProvider = new FilterEngineProvider(
            cachedFactory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        var result = cachedProvider.Engine.Evaluate("cached.example.com");
        Assert.True(result.IsMatched);
        Assert.Equal(1, cachedProvider.RuleCount);
        Assert.Single(Directory.EnumerateFiles(cacheDirectory.FullPath, "*.txt"));

        await cachedProvider.RefreshAsync(CancellationToken.None);

        result = cachedProvider.Engine.Evaluate("cached.example.com");
        Assert.True(result.IsMatched);
        Assert.Equal(1, cachedProvider.RuleCount);
    }

    [Fact]
    public async Task RefreshAsync_WhenCanceled_ThrowsOperationCanceledException()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters =
            [
                new FilterListOption
                {
                    Url = "https://filters.example/list.txt",
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("||blocked.example.com^"),
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        using var cancellationTokenSource = new CancellationTokenSource();
        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.RefreshAsync(cancellationTokenSource.Token));
    }

    [Fact]
    public async Task FilterEngineRefreshService_RefreshesAtConfiguredInterval()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var requestCount = 0;
        var options = Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            FilterRefreshInterval = TimeSpan.FromMilliseconds(100),
            Filters =
            [
                new FilterListOption
                {
                    Url = "https://filters.example/list.txt",
                    Format = nameof(DnsFilterListFormat.AdBlock),
                },
            ],
        });

        using var serviceProvider = CreateServiceProvider(_ =>
        {
            Interlocked.Increment(ref requestCount);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("||blocked.example.com^"),
            };
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();

        var provider = new FilterEngineProvider(
            factory,
            options,
            NullLogger<FilterEngineProvider>.Instance);

        using var service = new FilterEngineRefreshService(provider, options, NullLogger<FilterEngineRefreshService>.Instance);
        await service.StartAsync(CancellationToken.None);

        try
        {
            var timeout = TimeSpan.FromSeconds(5);
            var stopwatch = Stopwatch.StartNew();
            while (Volatile.Read(ref requestCount) < 2 && stopwatch.Elapsed < timeout)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50));
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.True(Volatile.Read(ref requestCount) >= 2, $"Expected at least 2 refresh attempts, but got {requestCount}");
    }

    [Fact]
    public async Task RefreshAsync_NotModified_KeepsTheEngine()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/list.txt");
        var lastModified = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var requests = new List<(string? EntityTag, DateTimeOffset? ModifiedSince)>();
        using var serviceProvider = CreateServiceProvider(request =>
        {
            requests.Add((request.Headers.IfNoneMatch.SingleOrDefault()?.ToString(), request.Headers.IfModifiedSince));
            if (request.Headers.IfNoneMatch.Count > 0)
                return new HttpResponseMessage(HttpStatusCode.NotModified);

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("||blocked.example.com^") };
            response.Headers.ETag = new("\"v1\"", isWeak: true);
            response.Content.Headers.LastModified = lastModified;
            return response;
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        var provider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);
        var engine = provider.Engine;
        await provider.RefreshAsync(CancellationToken.None);

        Assert.Same(engine, provider.Engine);
        Assert.True(engine.Evaluate("blocked.example.com").IsMatched);

        // The validators are kept next to the cached list, so they are also used after a restart
        var restartedProvider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);
        await restartedProvider.RefreshAsync(CancellationToken.None);

        Assert.True(restartedProvider.Engine.Evaluate("blocked.example.com").IsMatched);
        Assert.Equal([(null, null), ("W/\"v1\"", lastModified), ("W/\"v1\"", lastModified)], requests);
    }

    [Fact]
    public async Task RefreshAsync_CachedListWasModified_DownloadsItAgain()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/list.txt");
        using var serviceProvider = CreateServiceProvider(request =>
        {
            if (request.Headers.IfNoneMatch.Count > 0)
                return new HttpResponseMessage(HttpStatusCode.NotModified);

            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("||blocked.example.com^") };
            response.Headers.ETag = new("\"v1\"");
            return response;
        });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        await new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance).RefreshAsync(CancellationToken.None);
        await File.WriteAllTextAsync(Assert.Single(Directory.GetFiles(cacheDirectory.FullPath, "*.txt")), "||other.example.com^");

        var provider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);
        await provider.RefreshAsync(CancellationToken.None);

        Assert.True(provider.Engine.Evaluate("blocked.example.com").IsMatched);
    }

    [Fact]
    public async Task RefreshAsync_SameContentWithoutValidators_KeepsTheEngine()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/list.txt");
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("||blocked.example.com^") });
        var provider = new FilterEngineProvider(serviceProvider.GetRequiredService<IHttpClientFactory>(), options, NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);
        var engine = provider.Engine;
        await provider.RefreshAsync(CancellationToken.None);

        Assert.Same(engine, provider.Engine);
    }

    [Fact]
    public async Task RefreshAsync_OneListChanged_KeepsTheRulesOfTheOthers()
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/changing.txt", "https://filters.example/stable.txt", "https://filters.example/failing.txt");
        var refreshCount = 0;
        using var serviceProvider = CreateServiceProvider(request => request.RequestUri!.AbsolutePath switch
        {
            "/changing.txt" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"||changing{refreshCount}.example.com^") },
            "/failing.txt" when refreshCount > 0 => new HttpResponseMessage(HttpStatusCode.InternalServerError),
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"||{Path.GetFileNameWithoutExtension(request.RequestUri.AbsolutePath)}.example.com^") },
        });
        var provider = new FilterEngineProvider(serviceProvider.GetRequiredService<IHttpClientFactory>(), options, NullLogger<FilterEngineProvider>.Instance);
        await provider.RefreshAsync(CancellationToken.None);

        // The rules are kept in memory, so the cached files are not needed
        foreach (var file in Directory.GetFiles(cacheDirectory.FullPath))
        {
            File.Delete(file);
        }

        refreshCount++;
        await provider.RefreshAsync(CancellationToken.None);

        Assert.Equal(3, provider.RuleCount);
        Assert.False(provider.Engine.Evaluate("changing0.example.com").IsMatched);
        Assert.True(provider.Engine.Evaluate("changing1.example.com").IsMatched);
        Assert.True(provider.Engine.Evaluate("stable.example.com").IsMatched);
        Assert.True(provider.Engine.Evaluate("failing.example.com").IsMatched);
    }

    [Theory]
    [InlineData("<!doctype html><html><body>Sign in to the network</body></html>", "web page")]
    [InlineData("\r\n  <html>\n<body>\nads.example.net\n</body></html>", "web page")]
    [InlineData("", "no rule")]
    [InlineData("Sign in to the network", "valid rule")]
    [InlineData("example.net\nSign in\nto the\nnetwork to\nuse the\nWi-Fi of\nthe hotel\nor ask\nthe front\ndesk for\nyour own\naccess code\nto the\nnetwork of\nthe hotel\nand the\nmeeting rooms\nof the\nground floor", "valid rules")]
    public async Task RefreshAsync_RejectsTheContentThatIsNotAList(string content, string expectedReason)
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/list.txt");
        var currentContent = "||ads.example.com^";
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentContent) });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        var logger = new ListLogger<FilterEngineProvider>();
        var provider = new FilterEngineProvider(factory, options, logger);
        await provider.RefreshAsync(CancellationToken.None);
        var cachedFile = Assert.Single(Directory.GetFiles(cacheDirectory.FullPath, "*.txt"));
        Assert.Empty(logger.Messages);

        currentContent = content;
        await provider.RefreshAsync(CancellationToken.None);

        Assert.True(provider.Engine.Evaluate("ads.example.com").IsMatched);
        Assert.Equal("||ads.example.com^", await File.ReadAllTextAsync(cachedFile));
        var message = Assert.Single(logger.Messages);
        Assert.Contains("https://filters.example/list.txt", message);
        Assert.Contains(expectedReason, message);
    }

    [Theory]
    [InlineData("<!doctype html><html><body>Sign in to the network</body></html>")]
    [InlineData("")]
    public async Task RefreshAsync_RejectsTheContentThatIsNotAListAtTheFirstStart(string content)
    {
        using var cacheDirectory = TemporaryDirectory.Create();
        var options = CreateOptions(cacheDirectory, "https://filters.example/list.txt");
        var currentContent = content;
        using var serviceProvider = CreateServiceProvider(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(currentContent) });
        var factory = serviceProvider.GetRequiredService<IHttpClientFactory>();
        var provider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);

        await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(0, provider.RuleCount);

        currentContent = "||ads.example.com^";
        await provider.RefreshAsync(CancellationToken.None);
        Assert.Equal(1, provider.RuleCount);

        // A restart while the page is still returned uses the cached list
        currentContent = content;
        var restartedProvider = new FilterEngineProvider(factory, options, NullLogger<FilterEngineProvider>.Instance);
        await restartedProvider.RefreshAsync(CancellationToken.None);
        Assert.True(restartedProvider.Engine.Evaluate("ads.example.com").IsMatched);
    }

    private static IOptions<DnsProxyOptions> CreateOptions(TemporaryDirectory cacheDirectory, params string[] urls)
    {
        return Options.Create(new DnsProxyOptions
        {
            BlockListCacheFolderPath = cacheDirectory.FullPath,
            Filters = [.. urls.Select(url => new FilterListOption { Url = url, Format = nameof(DnsFilterListFormat.AdBlock) })],
        });
    }

    private static ServiceProvider CreateServiceProvider(Func<HttpRequestMessage, HttpResponseMessage> responseFactory)
    {
        var services = new ServiceCollection();
        services
            .AddHttpClient(Options.DefaultName)
            .ConfigurePrimaryHttpMessageHandler(() => new DelegateHttpMessageHandler(responseFactory));
        return services.BuildServiceProvider();
    }

    private sealed class DelegateHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responseFactory) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(responseFactory(request));
        }
    }
}
