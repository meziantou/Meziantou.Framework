using System.Net;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Meziantou.AspNetCore.ServiceDefaults.AutoRegister.GeneratorTests;

public sealed class Tests
{
    [Fact]
    public async Task CreateBuilderTest()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        var app = builder.Build();

        Assert.NotNull(app.Services.GetService<MeziantouServiceDefaultsOptions>());
        var t = app.RunAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        Assert.Equal("Healthy", await httpClient.GetStringAsync("health", XunitCancellationToken));
    }

    [Fact]
    public async Task Documentation_Usage()
    {
        string[] args = [];

        #region ServiceDefaultsAutoRegister_Usage
        var builder = WebApplication.CreateBuilder(args);
        var app = builder.Build(); // Also calls UseMeziantouConventions and MapMeziantouDefaultEndpoints

        app.MapGet("/", () => "Hello World!");
        #endregion

        app.Urls.Add("http://127.0.0.1:0");
        await app.StartAsync(XunitCancellationToken);
        try
        {
            using var httpClient = new HttpClient() { BaseAddress = new Uri(app.Urls.First()) };
            Assert.Equal("Healthy", await httpClient.GetStringAsync("health", XunitCancellationToken));
            Assert.Equal("Hello World!", await httpClient.GetStringAsync("/", XunitCancellationToken));
        }
        finally
        {
            await app.StopAsync(XunitCancellationToken);
            await app.DisposeAsync();
        }
    }

    [Fact]
    public async Task Documentation_Configure()
    {
        string[] args = [];

        #region ServiceDefaultsAutoRegister_Configure
        var builder = WebApplication.CreateBuilder(args);
        builder.UseMeziantouConventions(options => options.OpenApi.Enabled = false);

        var app = builder.Build(); // Keeps these options: the generated code only adds the conventions when they are missing
        #endregion

        await using (app)
        {
            var options = app.Services.GetRequiredService<MeziantouServiceDefaultsOptions>();
            Assert.False(options.OpenApi.Enabled);
        }
    }

    [Fact]
    public async Task CreateBuilderArgsTest()
    {
        var builder = WebApplication.CreateBuilder([]);
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        var app = builder.Build();

        Assert.NotNull(app.Services.GetService<MeziantouServiceDefaultsOptions>());
        var t = app.RunAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        using var httpClient = new HttpClient() { BaseAddress = new Uri(address) };

        Assert.Equal("Healthy", await httpClient.GetStringAsync("health", XunitCancellationToken));
    }

    [Fact]
    public async Task Build_KeepsTheJsonOptionsOfTheApplication()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(conf => conf.Listen(IPAddress.Loopback, port: 0));
        builder.Services.ConfigureHttpJsonOptions(options =>
        {
            options.SerializerOptions.PropertyNamingPolicy = null;
            options.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        });

        await using var app = builder.Build();
        app.MapGet("/", () => new { MyName = (string?)null, Other = 1 });
        await app.StartAsync(XunitCancellationToken);

        using var httpClient = new HttpClient() { BaseAddress = new Uri(app.Urls.First()) };
        Assert.Equal("""{"MyName":null,"Other":1}""", await httpClient.GetStringAsync("/", XunitCancellationToken));
    }

    [Fact]
    public async Task Build_KeepsTheServiceProviderFactoryOfTheHost()
    {
        var builder = WebApplication.CreateBuilder();
        var factory = new CustomServiceProviderFactory();
        builder.Host.UseServiceProviderFactory(factory);

        await using var app = builder.Build();
        Assert.True(factory.IsUsed);
        Assert.NotNull(app.Services.GetService<MeziantouServiceDefaultsOptions>());
    }

    [Fact]
    public async Task Documentation_Container()
    {
        var factory = new CustomServiceProviderFactory();

        #region ServiceDefaultsAutoRegister_Container
        var builder = WebApplication.CreateBuilder();
        builder.UseMeziantouConventions(options => options.ValidateDependencyContainersOnStartup = false);
        ((IHostApplicationBuilder)builder).ConfigureContainer(factory);

        var app = builder.Build(); // Uses the container of the factory
        #endregion

        await using (app)
        {
            Assert.True(factory.IsUsed);
            Assert.NotNull(app.Services.GetService<MeziantouServiceDefaultsOptions>());
        }
    }

    [Fact]
    public async Task Build_ReplacesTheContainerOfTheBuilderToValidateIt()
    {
        var builder = WebApplication.CreateBuilder();
        var factory = new CustomServiceProviderFactory();
        ((IHostApplicationBuilder)builder).ConfigureContainer(factory);

        await using var app = builder.Build();
        Assert.False(factory.IsUsed);
    }

    [Fact]
    public void Generator_OnlyBindsTheCallsToBuild()
    {
        var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create("compilation",
            [
                CSharpSyntaxTree.ParseText("""
                    using System.Linq;
                    using Microsoft.AspNetCore.Builder;

                    var builder = WebApplication.CreateBuilder(args);
                    var app = builder.Build();
                    var other = builder?.Build();
                    var text = new[] { 1, 2 }.Where(i => i > 1).Select(i => i.ToString()).ToList();
                    new Custom().Build();
                    new Custom().Build(1);

                    class Custom { public void Build() { } public void Build(int value) { } }
                    """, path: "program.cs", cancellationToken: XunitCancellationToken),
            ], references, new CSharpCompilationOptions(OutputKind.ConsoleApplication));

        // The semantic model is only used for these invocations
        var invocations = compilation.SyntaxTrees.Single().GetRoot(XunitCancellationToken).DescendantNodes().Where(ServiceDefaultsSourceGenerator.IsBuildInvocation).Select(node => node.ToString());
        Assert.Equal(["builder.Build()", ".Build()", "new Custom().Build()"], invocations);

        GeneratorDriver driver = CSharpGeneratorDriver.Create([new ServiceDefaultsSourceGenerator().AsSourceGenerator()], driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        var result = Assert.Single(driver.GetRunResult().Results);

        var source = Assert.Single(result.GeneratedSources, source => source.HintName is "Intercepts.g.cs").SourceText.ToString();
        Assert.Contains("Intercept_Build0", source);
        Assert.Contains("Intercept_Build1", source);
        Assert.DoesNotContain("Intercept_Build2", source);

        // An unrelated edit
        compilation = compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("class Unrelated { void Method() => System.Console.WriteLine(); }", path: "unrelated.cs", cancellationToken: XunitCancellationToken));
        driver = driver.RunGenerators(compilation, XunitCancellationToken);
        result = Assert.Single(driver.GetRunResult().Results);
        Assert.All(result.TrackedOutputSteps.SelectMany(step => step.Value).SelectMany(step => step.Outputs), output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }

    private sealed class CustomServiceProviderFactory : IServiceProviderFactory<IServiceCollection>
    {
        public bool IsUsed { get; private set; }

        public IServiceCollection CreateBuilder(IServiceCollection services) => services;

        public IServiceProvider CreateServiceProvider(IServiceCollection containerBuilder)
        {
            IsUsed = true;
            return containerBuilder.BuildServiceProvider();
        }
    }
}
