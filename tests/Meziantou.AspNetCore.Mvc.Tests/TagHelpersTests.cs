using System.Text.Encodings.Web;
using Meziantou.AspNetCore.Mvc.TagHelpers;
using Meziantou.Framework;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Razor.Runtime.TagHelpers;
using Microsoft.AspNetCore.Razor.TagHelpers;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;

namespace Meziantou.AspNetCore.Mvc.Tests;

public sealed class TagHelpersTests
{
    [Fact]
    public void ShowIf_True_RendersTheElementWithoutTheAttribute()
    {
        var helper = new ShowIfTagHelper { Value = true };
        var output = CreateOutput("div", [new TagHelperAttribute("show-if", "true"), new TagHelperAttribute("class", "alert")]);

        helper.Process(CreateContext(), output);

        Assert.Equal("<div class=\"alert\"></div>", Render(output));
    }

    [Fact]
    public void ShowIf_False_SuppressesTheElement()
    {
        var helper = new ShowIfTagHelper { Value = false };
        var output = CreateOutput("div", [new TagHelperAttribute("show-if", "false")]);

        helper.Process(CreateContext(), output);

        Assert.Empty(Render(output));
    }

    [Fact]
    public void Datetime_IsNormalizedToUtcAndKeepsTheZDesignator()
    {
        var helper = new TimeTagHelper { Datetime = new DateTimeOffset(2024, 1, 15, 10, 30, 45, 123, TimeSpan.FromHours(5)) };
        var output = CreateOutput("time");

        helper.Process(CreateContext(), output);

        // Without the Z designator the value is read as local time and shifted by the reader's UTC offset
        Assert.Equal("<time datetime=\"2024-01-15T05:30:45.123Z\"></time>", Render(output));
    }

    [Fact]
    public void Datetime_Null_RemovesTheAttribute()
    {
        var helper = new TimeTagHelper { Datetime = null };
        var output = CreateOutput("time", [new TagHelperAttribute("datetime", "2024-01-01")]);

        helper.Process(CreateContext(), output);

        Assert.Equal("<time></time>", Render(output));
    }

    [Fact]
    public void RenderOnPageLoad_MaliciousId_IsNotInjectedIntoTheScript()
    {
        var helper = new RenderOnPageLoadTagHelper { Id = "');alert('xss');//" };
        var output = CreateOutput("render-on-page-load");

        helper.Process(CreateContext(), output);

        var html = Render(output);
        var script = html[html.IndexOf("<script>", StringComparison.Ordinal)..];
        Assert.DoesNotContain("alert", script);
        Assert.Contains("id=\"&#x27;);alert(&#x27;xss&#x27;);//\"", html);
    }

    [Fact]
    public void RenderOnPageLoad_WithoutId_DoesNotEmitAnIdAttribute()
    {
        var helper = new RenderOnPageLoadTagHelper();
        var output = CreateOutput("render-on-page-load");

        helper.Process(CreateContext(), output);

        Assert.StartsWith("<noscript></noscript>", Render(output));
    }

    [Fact]
    public void RenderOnPageLoad_SchedulesOnLoadInsteadOfRequestAnimationFrame()
    {
        var helper = new RenderOnPageLoadTagHelper();
        var output = CreateOutput("render-on-page-load");

        helper.Process(CreateContext(), output);

        var html = Render(output);

        // requestAnimationFrame never fires while the document is hidden, so the content was never rendered
        // when the page was opened in a background tab
        Assert.DoesNotContain("requestAnimationFrame", html);
        Assert.Contains("addEventListener('load'", html);
    }

    [Fact]
    public async Task InlineScript_EscapesTheClosingScriptTag()
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("app.js", """var s = "</script>";""");

        var helper = host.CreateScriptTagHelper();
        helper.Src = "app.js";
        var output = CreateOutput("inline-script");

        await helper.ProcessAsync(CreateContext(), output);

        var html = Render(output);

        // An unescaped sequence ends the <script> element early, whatever the JavaScript syntax around it
        Assert.Contains("""<\/script>""", html);
        Assert.Equal(1, CountOccurrences(html, "</script>"));
    }

    [Fact]
    public async Task InlineStyle_EscapesTheClosingStyleTag()
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("site.css", """a::after { content: "</style>"; }""");

        var helper = host.CreateStyleTagHelper();
        helper.Href = "site.css";
        var output = CreateOutput("inline-style");

        await helper.ProcessAsync(CreateContext(), output);

        var html = Render(output);
        Assert.Contains("""<\/style>""", html);
        Assert.Equal(1, CountOccurrences(html, "</style>"));
    }

    [Fact]
    public async Task InlineImg_RendersTheContentOnceAsADataUri()
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("logo.png", "fake-png-bytes");
        var expected = Convert.ToBase64String(File.ReadAllBytes(host.Directory / "logo.png"));

        var helper = host.CreateImgTagHelper();
        helper.Src = "logo.png";
        var output = CreateOutput("inline-img");

        await helper.ProcessAsync(CreateContext(), output);

        Assert.Equal($"<img src=\"data:image/png;base64,{expected}\" />", Render(output));
    }

    [Fact]
    public async Task SamePathInlinedAsTextAndAsBase64_DoNotShareACacheEntry()
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("shared.css", "body{color:red}");

        var img = host.CreateImgTagHelper();
        img.Src = "shared.css";
        var imgOutput = CreateOutput("inline-img");
        await img.ProcessAsync(CreateContext(), imgOutput);

        var style = host.CreateStyleTagHelper();
        style.Href = "shared.css";
        var styleOutput = CreateOutput("inline-style");
        await style.ProcessAsync(CreateContext(), styleOutput);

        // A shared key made the second helper serve whichever encoding was computed first
        Assert.Contains("data:text/css;base64,", Render(imgOutput));
        Assert.Contains("body{color:red}", Render(styleOutput));
    }

    [Fact]
    public async Task InlineFile_IsCachedWhenTheApplicationConfiguresASizeLimit()
    {
        using var host = new TestHost(new MemoryCacheOptions { SizeLimit = 1024 });
        host.Directory.CreateTextFile("app.js", "console.log(1)");

        var helper = host.CreateScriptTagHelper();
        helper.Src = "app.js";
        var output = CreateOutput("inline-script");

        await helper.ProcessAsync(CreateContext(), output);

        Assert.Contains("console.log(1)", Render(output));
    }

    [Fact]
    public async Task CachedContent_CanBeEvictedUnderMemoryPressure()
    {
        using var host = new TestHost(watchFiles: false);
        host.Directory.CreateTextFile("app.js", "console.log(1)");

        var helper = host.CreateScriptTagHelper();
        helper.Src = "app.js";
        await helper.ProcessAsync(CreateContext(), CreateOutput("inline-script"));

        Assert.NotEqual(0, host.Cache.Count);

        // Entries must not use CacheItemPriority.NeverRemove, which Compact never evicts
        host.Cache.Compact(1.0);
        Assert.Equal(0, host.Cache.Count);
    }

    [Fact]
    public async Task MissingFile_SuppressesTheOutputAndLogsAWarning()
    {
        using var host = new TestHost();

        var helper = host.CreateScriptTagHelper();
        helper.Src = "does-not-exist.js";
        var output = CreateOutput("inline-script");

        await helper.ProcessAsync(CreateContext(), output);

        Assert.Empty(Render(output));
        var message = Assert.Single(host.ScriptLogger.Messages);
        Assert.Contains("does-not-exist.js", message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShowIf_False_HidesTheContentOfTheOtherTagHelpers(bool showIfFirst)
    {
        // As <partial show-if="false" />, whatever the order of the @addTagHelper directives
        var executionContext = new TagHelperExecutionContext(
            "partial",
            TagMode.SelfClosing,
            new Dictionary<object, object>(),
            uniqueId: "id",
            executeChildContentAsync: () => Task.CompletedTask,
            startTagHelperWritingScope: _ => { },
            endTagHelperWritingScope: () => new DefaultTagHelperContent());
        var showIf = new ShowIfTagHelper { Value = false };
        var content = new ContentTagHelper();
        executionContext.Add(showIfFirst ? showIf : content);
        executionContext.Add(showIfFirst ? content : showIf);

        await new TagHelperRunner().RunAsync(executionContext);

        Assert.Empty(Render(executionContext.Output));

        // Razor only executes the children when no tag helper has set the content
        Assert.True(executionContext.Output.IsContentModified);
    }

    [Theory]
    [InlineData("var html = '<!-- <script>';", "var html = '<!-- \\u003Cscript>';")]
    [InlineData("var html = '<!-- <SCRIPT src=a>';", "var html = '<!-- \\u003CSCRIPT src=a>';")]
    [InlineData("var html = '<!--<script/><script\t>';", "var html = '<!--\\u003Cscript/>\\u003Cscript\t>';")]
    [InlineData("var html = '<!-- \\<script>';", "var html = '<!-- \\u003Cscript>';")]
    [InlineData("var html = '<!-- \\\\<script>';", "var html = '<!-- \\\\\\u003Cscript>';")]
    [InlineData("var html = '<!-- --><script>';", "var html = '<!-- --><script>';")]
    [InlineData("var html = '<!--><script>';", "var html = '<!--><script>';")]
    [InlineData("var html = '<!-- a --><!-- <script></script>';", "var html = '<!-- a --><!-- \\u003Cscript><\\/script>';")]
    [InlineData("var html = '<!-- <script></script> -->';", "var html = '<!-- <script><\\/script> -->';")]
    [InlineData("var html = '<script></SCRIPT>';", "var html = '<script><\\/SCRIPT>';")]
    [InlineData("<!-- comment\nfor (var i = 0; i<scripts.length; i++) { a = i<script.length }", "<!-- comment\nfor (var i = 0; i<scripts.length; i++) { a = i<script.length }")]
    [InlineData("if (a<!--b) { }", "if (a<!--b) { }")]
    public void EscapeScript(string content, string expected)
    {
        Assert.Equal(expected, InlineTagHelper.EscapeScript(content));
    }

    [Theory]
    [InlineData("<!-- <script>")]
    [InlineData("<!-- <ScRiPt>")]
    [InlineData("<!--<script src='a'></script>")]
    [InlineData("<!-- </script> <script>")]
    [InlineData("</script>")]
    [InlineData("</SCRIPT >")]
    [InlineData("<script>")]
    [InlineData("<!--")]
    public async Task InlineScript_ClosesTheElementAndKeepsTheStrings(string value)
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("tpl.js", $"window.values = [\"{value}\", `{value}`, /{value.Replace("/", "\\/", StringComparison.Ordinal)}/.test(\"{value}\")];");

        var helper = host.CreateScriptTagHelper();
        helper.Src = "tpl.js";
        var output = CreateOutput("inline-script");
        await helper.ProcessAsync(CreateContext(), output);

        await using var page = await Page.Create($"<p id=before>before</p>{Render(output)}<p id=after>after</p>");
        Assert.Equal("after", page.Evaluate("document.getElementById('after').textContent"));
        Assert.Equal("1", page.Evaluate("document.scripts.length"));
        Assert.Equal(value, page.Evaluate("window.values[0]"));
        Assert.Equal(value, page.Evaluate("window.values[1]"));
        Assert.Equal("true", page.Evaluate("window.values[2]"));
        Assert.Empty(page.Errors);
    }

    [Fact]
    public async Task InlineScript_Json()
    {
        const string Json = """{"html":"<!-- <script></script>"}""";
        using var host = new TestHost();
        host.Directory.CreateTextFile("data.json", Json);

        var helper = host.CreateScriptTagHelper();
        helper.Src = "data.json";
        var output = CreateOutput("inline-script", [new TagHelperAttribute("type", "application/json")]);
        await helper.ProcessAsync(CreateContext(), output);

        await using var page = await Page.Create(Render(output));
        Assert.Equal("<!-- <script></script>", page.Evaluate("JSON.parse(document.scripts[0].text).html"));
    }

    [Fact]
    public async Task InlineFile_SupportsPathsThatStartWithTheWebRoot()
    {
        using var host = new TestHost();
        host.Directory.CreateTextFile("assets/file.css", "content");

        var script = host.CreateScriptTagHelper();
        script.Src = "~/assets/file.css";
        var scriptOutput = CreateOutput("inline-script");
        await script.ProcessAsync(CreateContext(), scriptOutput);
        Assert.Equal("<script>content</script>", Render(scriptOutput));

        var style = host.CreateStyleTagHelper();
        style.Href = "~/assets/file.css";
        var styleOutput = CreateOutput("inline-style");
        await style.ProcessAsync(CreateContext(), styleOutput);
        Assert.Equal("<style>content</style>", Render(styleOutput));

        var img = host.CreateImgTagHelper();
        img.Src = "~/assets/file.css";
        var imgOutput = CreateOutput("inline-img");
        await img.ProcessAsync(CreateContext(), imgOutput);
        Assert.StartsWith("<img src=\"data:text/css;base64,", Render(imgOutput));
    }

    [Fact]
    public async Task RenderOnPageLoad_RunsTheScriptsOnceInOrderAfterTheLoadEvent()
    {
        var html = RenderDeferredContent("""
            <script>log('inline 1');</script>
            <script src="/external1.js" onload="log('onload attribute')"></script>
            <script type="text/plain" src="/data.txt">data block</script>
            <script nomodule src="/nomodule.js"></script>
            <script src="/missing.js"></script>
            <template><script>log('template');</script></template>
            <script type="module" src="/module.js"></script>
            <script src="/external2.js" data-value="kept"></script>
            <script>log('inline 2');</script>
            <b id="deferred">deferred</b>
            """);

        await using var page = await Page.Create($$"""
            <script>
              var logs = [];
              function log(value) { logs.push(value); }
              window.addEventListener('load', () => log('load'));
            </script>
            {{html}}
            """,
            new(StringComparer.Ordinal)
            {
                ["/external1.js"] = "log('external 1');",
                ["/external2.js"] = "log('external 2 ' + document.currentScript.dataset.value);",
                ["/nomodule.js"] = "log('nomodule');",
                ["/module.js"] = "log('module');",
            });

        Assert.Equal("load|inline 1|external 1|onload attribute|module|external 2 kept|inline 2", page.Evaluate("logs.join('|')"));
        Assert.Equal("deferred", page.Evaluate("document.getElementById('deferred').textContent"));
        Assert.Equal("null", page.Evaluate("String(document.querySelector('noscript'))"));
    }

    [Fact]
    public async Task RenderOnPageLoad_Nonce()
    {
        var html = RenderDeferredContent("""
            <script>window.withoutNonce = true;</script>
            <script nonce="abc&quot;">window.withNonce = true;</script>
            <b id="deferred">deferred</b>
            """, nonce: "abc\"");
        Assert.Contains("<script nonce=\"abc&quot;\">", html);

        // The policy applies to the script of the tag helper and to the scripts of the content
        await using var page = await Page.Create(html, headers: [new("Content-Security-Policy", "script-src 'nonce-abc\"'")]);
        var expectedPage = page.Evaluate("[typeof window.withoutNonce, typeof window.withNonce, document.querySelectorAll('#deferred').length].join()");
        Assert.Equal("undefined,undefined,0", expectedPage);

        html = html.Replace("&quot;", "", StringComparison.Ordinal);
        await using var allowedPage = await Page.Create(html, headers: [new("Content-Security-Policy", "script-src 'nonce-abc'")]);
        Assert.Equal("undefined,boolean,1", allowedPage.Evaluate("[typeof window.withoutNonce, typeof window.withNonce, document.querySelectorAll('#deferred').length].join()"));
    }

    private static string RenderDeferredContent(string content, string? nonce = null)
    {
        var helper = new RenderOnPageLoadTagHelper { Nonce = nonce };
        var output = CreateOutput("render-on-page-load");
        output.Content.SetHtmlContent(content);
        helper.Process(CreateContext(), output);
        return Render(output);
    }

    private static int CountOccurrences(string value, string substring)
    {
        return value.Split(substring).Length - 1;
    }

    private static string Render(TagHelperOutput output)
    {
        using var writer = new StringWriter();
        output.WriteTo(writer, HtmlEncoder.Default);
        return writer.ToString();
    }

    private static TagHelperContext CreateContext()
    {
        return new TagHelperContext([], new Dictionary<object, object>(), "test");
    }

    private static TagHelperOutput CreateOutput(string tagName, TagHelperAttributeList? attributes = null)
    {
        return new TagHelperOutput(tagName, attributes ?? [], (useCachedResult, encoder) => Task.FromResult<TagHelperContent>(new DefaultTagHelperContent()));
    }

    private sealed class ContentTagHelper : TagHelper
    {
        public override void Process(TagHelperContext context, TagHelperOutput output)
        {
            output.TagName = null;
            output.Content.SetHtmlContent("content");
        }
    }

    /// <summary>A page that runs its scripts, as in a browser.</summary>
    private sealed class Page : IAsyncDisposable
    {
        private readonly JavaScriptScriptEngine _engine = new(new JavaScriptScriptEngineOptions { Timeout = TimeSpan.FromSeconds(30) });
        private readonly BrowsingContext _context;

        private Page(DocumentLoader loader)
        {
            _context = new BrowsingContext(new BrowsingContextOptions
            {
                ScriptEngine = _engine,
                DocumentLoader = loader,
                UnhandledScriptError = (_, error) => Errors.Add(error.ToString() ?? ""),
            });
        }

        public List<string> Errors { get; } = [];

        public static async Task<Page> Create(string html, Dictionary<string, string>? scripts = null, KeyValuePair<string, string>[]? headers = null)
        {
            var page = new Page(new InMemoryLoader("<!DOCTYPE html><body>" + html, scripts ?? [], headers ?? []));
            page._context.Navigate("https://example.com/");
            do
            {
                await page._context.EventLoop.RunUntilIdleAsync(XunitCancellationToken);
            }
            while (await page._context.EventLoop.WaitForNextTimerAsync(XunitCancellationToken));

            return page;
        }

        public string Evaluate(string script) => _engine.Evaluate(_context.Window, "String(" + script + ")").AsString();

        public ValueTask DisposeAsync()
        {
            _context.Dispose();
            _engine.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class InMemoryLoader(string html, Dictionary<string, string> scripts, KeyValuePair<string, string>[] headers) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var path = new Uri(request.Url).AbsolutePath;
            var resource = path is "/" ? new DocumentResource(html) { Headers = [new("Content-Type", "text/html"), .. headers] }
                : scripts.TryGetValue(path, out var script) ? new DocumentResource(script) { Headers = [new("Content-Type", "text/javascript")] }
                : new DocumentResource("Not found") { StatusCode = 404 };
            return ValueTask.FromResult<DocumentResource?>(resource);
        }
    }

    private sealed class TestHost : IDisposable
    {
        private readonly PhysicalFileProvider _fileProvider;
        private readonly IWebHostEnvironment _environment;

        public TestHost(MemoryCacheOptions? options = null, bool watchFiles = true)
        {
            Directory = TemporaryDirectory.Create();
            Cache = new MemoryCache(options ?? new MemoryCacheOptions());
            _fileProvider = new PhysicalFileProvider(Directory.FullPath);
            _environment = new TestWebHostEnvironment(Directory.FullPath, watchFiles ? _fileProvider : new NonWatchingFileProvider(_fileProvider));
        }

        public TemporaryDirectory Directory { get; }

        public MemoryCache Cache { get; }

        public CollectingLogger<InlineScriptTagHelper> ScriptLogger { get; } = new();

        public InlineScriptTagHelper CreateScriptTagHelper() => new(_environment, Cache, ScriptLogger);

        public InlineStyleTagHelper CreateStyleTagHelper() => new(_environment, Cache, new CollectingLogger<InlineStyleTagHelper>());

        public InlineImgTagHelper CreateImgTagHelper() => new(_environment, Cache, new CollectingLogger<InlineImgTagHelper>());

        public void Dispose()
        {
            _fileProvider.Dispose();
            Cache.Dispose();
            Directory.Dispose();
        }
    }

    // PhysicalFileProvider.Watch hands out a token that expires on its own: the watcher starts after the test has
    // written the file, and macOS FSEvents replays that write to the newly created stream about 10ms later. Tests
    // asserting on the cache content use this wrapper so no entry is evicted behind their back.
    private sealed class NonWatchingFileProvider : IFileProvider
    {
        private readonly IFileProvider _fileProvider;

        public NonWatchingFileProvider(IFileProvider fileProvider)
        {
            _fileProvider = fileProvider;
        }

        public IDirectoryContents GetDirectoryContents(string subpath) => _fileProvider.GetDirectoryContents(subpath);

        public IFileInfo GetFileInfo(string subpath) => _fileProvider.GetFileInfo(subpath);

        public IChangeToken Watch(string filter) => NullChangeToken.Singleton;
    }

    private sealed class TestWebHostEnvironment : IWebHostEnvironment
    {
        public TestWebHostEnvironment(FullPath root, IFileProvider fileProvider)
        {
            WebRootPath = root;
            ContentRootPath = root;
            WebRootFileProvider = fileProvider;
            ContentRootFileProvider = fileProvider;
        }

        public string ApplicationName { get; set; } = "Tests";
        public string EnvironmentName { get; set; } = "Test";
        public string WebRootPath { get; set; }
        public IFileProvider WebRootFileProvider { get; set; }
        public string ContentRootPath { get; set; }
        public IFileProvider ContentRootFileProvider { get; set; }
    }

    private sealed class CollectingLogger<T> : ILogger<T>
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }
}
