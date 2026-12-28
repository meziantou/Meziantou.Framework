using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>
/// The tentative extensions of the templates that patch content (the declarative partial updates,
/// https://github.com/WICG/declarative-partial-updates/blob/main/fragment-include-explainer.md): <c>buffer</c>, <c>sanitize</c>
/// and <c>src</c>.
/// </summary>
public sealed class TemplatePatchingTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, WebPlatformFeatures? features = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            DocumentLoader = new PatchLoader(),
            Features = features,
            UnhandledScriptError = (_, error) => _errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => "<!DOCTYPE html><div id=target><?start name=\"x\">old<?end></div>" + html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document;
    }

    /// <summary>Serves the content of the templates with a src attribute.</summary>
    private sealed class PatchLoader : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<DocumentResource?>(new DocumentResource("<i>fetched</i><script>document.title = 'fetched script'</script>") { Headers = [new("Content-Type", "text/html")] });
    }

    private static string Target(Document document) => document.GetElementById("target")!.InnerHtml;

    [Fact]
    public void Buffer_InsertsTheContentAtOnceWhenTheTemplateIsClosed()
    {
        var document = Load("<template for=x buffer><b>1</b><script>document.title = document.querySelectorAll('#target b').length + ' ' + !!document.querySelector('template')</script><b>2</b></template>");

        // The scripts of the content run when it is inserted, before the template is removed
        Assert.Equal("2 true", document.Title);
        Assert.StartsWith("<b>1</b><script>", Target(document), StringComparison.Ordinal);
        Assert.EndsWith("</script><b>2</b>", Target(document), StringComparison.Ordinal);
        Assert.Null(document.QuerySelector("template"));
    }

    [Fact]
    public void Sanitize_RemovesTheUnsafeContent()
    {
        var document = Load("<template for=x sanitize=SANITIZE><b onclick=alert(1)>1</b><script>document.title = 'ran'</script></template>");
        Assert.Equal("", document.Title);
        Assert.Equal("<b>1</b>", Target(document));
    }

    [Fact]
    public void Src_FetchesTheContent()
    {
        var document = Load("<template for=x src=patch.html><u>ignored</u></template>");
        Assert.Equal("fetched script", document.Title);
        Assert.StartsWith("<i>fetched</i><script>", Target(document), StringComparison.Ordinal);
        Assert.Null(document.QuerySelector("template"));
    }

    [Fact]
    public void Markers_ChangedWhileTheDocumentIsParsed_TheFirstOneInTreeOrderIsPatched()
    {
        var document = Load("""
            <section id=a><?marker name="a"><?marker name="b"></section><section id=b></section>
            <template for=unknown></template>
            <script>
                function marker(name) { return document.createProcessingInstruction('marker', `name="${name}"`); }
                const a = document.getElementById('a');
                const b = document.getElementById('b');
                a.before(marker('a'));
                b.append(marker('c'), marker('d'));
                b.lastChild.setAttribute('name', 'e');
                b.prepend(a.lastChild);
            </script>
            <template for=a>1</template><template for=a>2</template><template for=a>3</template>
            <template for=b>4</template><template for=c>5</template><template for=d>6</template><template for=e>7</template>
            <script>
                a.append(marker('f'));
                b.append(marker('f'));
                document.body.moveBefore(b, a);
            </script>
            <template for=f>8</template>
            <div><template for=f>9</template></div>
            <script>b.remove(); const c = document.createElement('div'); c.id = 'c'; document.body.append(c); c.append(marker('f'));</script>
            <template for=f>10</template><template for=f>11</template>
            """);

        Assert.Equal("1", document.GetElementById("target")!.NextSibling!.TextContent);
        Assert.Equal("210", document.GetElementById("a")!.InnerHtml);
        Assert.Equal("11", document.GetElementById("c")!.InnerHtml);
        Assert.Equal(["unknown", "a", "d", "f"], document.QuerySelectorAll("template").Select(template => ((Element)template).GetAttribute("for")));
    }

    [Fact(DisableParallelization = true)]
    public void Markers_ManyMarkersAndTemplates_AreParsedInLinearTime()
    {
        const int Count = 60_000;
        var html = string.Concat(Enumerable.Range(0, Count).Select(i => $"<section><?start name=\"m{i}\"><i>wait</i><?end></section>")) +
            string.Concat(Enumerable.Range(0, Count).Select(i => $"<template for=m{Count - 1 - i}><b>done</b></template><template for=u{i}></template>"));

        var document = CpuTimeBudget.Run("Patching many markers", TimeSpan.FromSeconds(6), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal(Count, document.QuerySelectorAll("section > b").Count);
        Assert.Equal(Count, document.QuerySelectorAll("template").Count);

        var body = HtmlDocumentParser.ParseDocument("").Body!;
        CpuTimeBudget.Run("Patching many markers of a fragment", TimeSpan.FromSeconds(6), () =>
        {
            body.SetHtmlUnsafe(html);
            return true;
        });
        Assert.Equal(Count, body.QuerySelectorAll("section > b").Count);
    }

    [Fact(DisableParallelization = true)]
    public void Markers_ManyMarkersWithTheSameName_AreParsedInLinearTime()
    {
        // The marker that each template adds is the first one in the tree, but the last one added
        const int Count = 20_000;
        const string Template = "<template for=n><?marker name=\"n\">t</template>";
        var html = string.Concat(Enumerable.Repeat("<?marker name=\"n\">" + Template, Count));
        var document = CpuTimeBudget.Run("Patching markers with the same name", TimeSpan.FromSeconds(4), () => HtmlDocumentParser.ParseDocument("<body>" + html));
        Assert.Equal(Count, document.Body!.ChildNodes.OfType<ProcessingInstruction>().Count());
        Assert.Equal(Count, document.Body.TextContent!.Length);

        html = string.Concat(Enumerable.Repeat("<p><?marker name=\"n\"></p>", Count)) + string.Concat(Enumerable.Repeat(Template, Count));
        document = CpuTimeBudget.Run("Patching the first marker of many", TimeSpan.FromSeconds(4), () => HtmlDocumentParser.ParseDocument(html));
        Assert.Equal(Count, document.QuerySelector("p")!.TextContent!.Length);
        Assert.Equal("", document.QuerySelector("p + p")!.TextContent);
    }

    [Fact]
    public void Markers_MovedOrRemovedBetweenTheTemplates_AreFoundInTreeOrder()
    {
        var document = Load("""
            <main><p id=a><?marker name="n"></p><p id=b><?marker name="n"></p><p id=c><?marker name="n"></p><p id=d><?marker name="n"></p></main>
            <template for=n>1</template>
            <script>
            const main = document.querySelector('main');
            main.prepend(document.getElementById('d'));
            main.append(document.getElementById('b'));
            </script>
            <template for=n>2</template>
            <script>document.getElementById('c').remove(); main.insertAdjacentHTML('afterbegin', '<p id=e><?marker name="n"></p>');</script>
            <template for=n>3</template><template for=n>4</template>
            """);
        Assert.Equal("e3 d2 a1 b4", string.Join(' ', document.QuerySelectorAll("p").Select(p => ((Element)p).Id + p.TextContent)));
    }

    // The markers of the content of a template take the place of the marker that the template replaces
    [Theory]
    [InlineData("<?marker name=\"n\"><?marker name=\"n\"><template for=n>1<?marker name=\"n\">2<?marker name=\"n\">3</template><template for=n>a</template><template for=n>b</template><template for=n>c</template>", "1a2b3c")]
    [InlineData("<?marker name=\"n\"><p><?marker name=\"n\"></p><template for=n><b><?marker name=\"n\"></b><?marker name=\"n\"></template><template for=n>a</template><template for=n>b</template><template for=n>c</template>", "<b>a</b>b<p>c</p>")]
    [InlineData("<?marker name=\"n\">-<?marker name=\"m\">-<?marker name=\"n\"><template for=m><?marker name=\"n\">1<?marker name=\"m\"></template><template for=n>a</template><template for=n>b</template><template for=n>c</template><template for=m>d</template>", "a-b1d-c")]
    [InlineData("<i><?marker name=\"n\"></i><?marker name=\"n\"><template for=n>1<?marker name=\"n\"></template><script>document.querySelector('main').append(document.querySelector('i')); document.currentScript.remove()</script><template for=n>a</template><template for=n>b</template>", "a<i>1b</i>")]
    public void Markers_InTheContentOfATemplate_AreFoundInTreeOrder(string html, string expected)
    {
        var document = Load("<main>" + html);
        Assert.Equal(expected, ((Element)document.QuerySelector("main")!).InnerHtml.Trim());
    }

    [Fact]
    public void Src_StreamedBySafeMethod_SanitizesTheContentWithTheSanitizerOfTheStream()
    {
        var document = Load("");
        var stream = document.Body!.StreamAppendHtml(new SetHtmlOptions { Sanitizer = new SanitizerConfig { RemoveElements = ["u"] } });
        stream.Write("<template for=x src=patch.html></template>");
        stream.Close();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("", document.Title);
        Assert.Equal("<i>fetched</i>", Target(document));
        Assert.Null(document.QuerySelector("template"));
    }

    [Fact]
    public void Src_SanitizeStreamedBySafeMethod_SanitizesTheContentWithTheSanitizerOfTheStream()
    {
        var document = Load("");
        var stream = document.Body!.StreamAppendHtml(new SetHtmlOptions { Sanitizer = new SanitizerConfig { RemoveElements = ["i"] } });
        stream.Write("<template for=x src=patch.html sanitize></template>");
        stream.Close();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("", document.Title);
        Assert.Equal("", Target(document));
        Assert.Null(document.QuerySelector("template"));
    }

    [Fact]
    public void Src_StreamedWithoutScripts_DoesNotRunTheScriptsOfTheContent()
    {
        var document = Load("");
        var stream = document.Body!.StreamAppendHtmlUnsafe();
        stream.Write("<template for=x src=patch.html></template>");
        stream.Close();
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("", document.Title);
        Assert.StartsWith("<i>fetched</i><script>", Target(document), StringComparison.Ordinal);
    }

    [Fact]
    public void DisabledFeature_IgnoresTheTentativeAttributes()
    {
        var document = Load("<template for=x buffer sanitize><b>1</b><script>document.title = 'buffer' in HTMLTemplateElement.prototype</script></template>", new WebPlatformFeatures { DeclarativePartialUpdatesEnabled = false });
        Assert.Equal("false", document.Title);
        Assert.StartsWith("<b>1</b><script>", Target(document), StringComparison.Ordinal);
    }

    [Fact]
    public void Stream_IsErroredWhenItsDocumentIsDestroyed()
    {
        var document = Load("<iframe srcdoc='<div id=a></div><template id=t></template>'></iframe><div id=moved></div>");
        var iframe = (HtmlIFrameElement)document.QuerySelector("iframe")!;
        var target = iframe.ContentDocument!.GetElementById("a")!;
        var template = iframe.ContentDocument.GetElementById("t")!;
        var writer = target.StreamAppendHtmlUnsafe();
        var templateWriter = template.StreamAppendHtmlUnsafe();
        var closedWriter = target.StreamAppendHtmlUnsafe();
        closedWriter.Close();
        writer.Write("<p>1</p>");

        // The stream belongs to the document in which it started
        document.GetElementById("moved")!.Append(target);
        iframe.Remove();
        Assert.True(writer.IsCompleted);
        Assert.True(templateWriter.IsCompleted);
        Assert.Throws<InvalidOperationException>(() => writer.Write("<p>2</p>"));
        Assert.Equal("<p>1</p>", target.InnerHtml);

        Assert.Equal("InvalidStateError", Assert.Throws<DomException>(() => template.StreamHtmlUnsafe()).Name);
        target.StreamAppendHtmlUnsafe().Write("<p>3</p>");
        Assert.Equal("<p>1</p><p>3</p>", target.InnerHtml);
    }

    [Fact]
    public void Stream_CustomizedBuiltInTemplate_IsUpgradedAfterItsShadowRootIsAttachedAndDoesNotPatch()
    {
        var document = Load("""
            <div id=out></div>
            <script>
              const log = [];
              customElements.define('x-template', class extends HTMLTemplateElement {
                constructor() {
                  super();
                  log.push(document.querySelector('#host')?.shadowRoot != null);
                }
              }, { extends: 'template' });
              const writer = document.getElementById('out').streamAppendHTMLUnsafe().getWriter();
              writer.write('<div id=host><template is=x-template shadowrootmode=open>shadow</template></div><template is=x-template for=x>new</template>')
                .then(() => document.title = log.join());
            </script>
            """);
        Assert.Equal("true,true", document.Title);
        Assert.Equal("old", document.GetElementById("target")!.TextContent);
        Assert.NotNull(document.QuerySelector("#out > template"));
    }
}
