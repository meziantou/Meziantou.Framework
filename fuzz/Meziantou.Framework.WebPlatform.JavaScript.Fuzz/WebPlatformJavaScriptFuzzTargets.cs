using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.JavaScript.Fuzz;

/// <summary>
/// Runs scripts in a document, with the limits of an untrusted document (time, memory, statements, recursion): a script
/// fails with a JavaScript exception or is stopped by a limit, nothing else. The tasks and the timers it queues run (with a
/// fake clock), the engine still evaluates code afterwards, and the document can be serialized and parsed again.
/// </summary>
public static class WebPlatformJavaScriptFuzzTargets
{
    // The cost of a script grows with its length: the longer inputs are truncated
    private const int MaxScriptLength = 4096;

    // The tasks and the timers run after the script (a timer that queues itself again never ends)
    private const int MaxTasks = 256;

    private const string Markup = """
        <!DOCTYPE html>
        <html lang="en"><head><title>Document</title><style>p { color: red } .b { display: grid }</style></head>
        <body id="body" class="a">
        <div id="main" data-x="1"><p class="b">Text <b>bold</b> <i lang="fr">it</i><!-- comment --></p>
        <ul><li>1<li class="odd">2<li><a href="https://example.com/a?b#c">3</a></ul>
        <table><caption>c</caption><tr><th>h<td>d</table>
        <form name="f"><input name="q" required pattern="[a-z]+" value="x"><input type="checkbox" checked><select><option>a<option selected>b</select>
        <textarea>t</textarea><button type="submit">Go</button></form>
        <svg viewBox="0 0 10 10"><circle r="1"/><text>t</text></svg>
        <template id="tpl"><p>in template</p></template><details open><summary>s</summary>d</details>
        <canvas id="canvas" width="10" height="10"></canvas><video></video>
        </div>
        </body></html>
        """;

    // The engine is shared by the inputs: each input runs in the window of a new browsing context (a new realm)
    private static readonly Lazy<JavaScriptScriptEngine> Engine = new(() => new JavaScriptScriptEngine(new JavaScriptScriptEngineOptions
    {
        Timeout = TimeSpan.FromSeconds(1),
        MemoryLimit = 64 * 1024 * 1024,
        MaxStatements = 1_000_000,
        RecursionLimit = 128,
        RegexTimeout = TimeSpan.FromMilliseconds(200),
        ScriptCache = null,
    }));

    /// <summary>The tokens of the DOM APIs and of JavaScript.</summary>
    private static readonly string[] ScriptTokens =
    [
        "document", "window", "navigator", "location", "history", "navigation", "self", "globalThis", "customElements",
        ".getElementById(", ".querySelector(", ".querySelectorAll(", ".createElement(", ".createElementNS(", ".createTextNode(",
        ".createDocumentFragment(", ".createRange()", ".appendChild(", ".insertBefore(", ".removeChild(", ".replaceChildren(",
        ".append(", ".prepend(", ".before(", ".after(", ".remove()", ".moveBefore(", ".cloneNode(true)", ".importNode(", ".adoptNode(",
        ".innerHTML", ".outerHTML", ".textContent", ".innerText", ".setHTMLUnsafe(", ".setHTML(", ".insertAdjacentHTML(",
        ".setAttribute(", ".getAttribute(", ".removeAttribute(", ".toggleAttribute(", ".classList", ".dataset", ".style",
        ".attachShadow({mode:'open'})", ".shadowRoot", ".firstChild", ".lastChild", ".nextSibling", ".parentNode", ".children",
        ".addEventListener(", ".removeEventListener(", ".dispatchEvent(", "new Event(", "new CustomEvent(", "new MouseEvent(",
        ".click()", ".focus()", ".blur()", ".submit()", ".requestSubmit()", ".reset()", ".checkValidity()", ".value", ".checked",
        ".open()", ".write(", ".close()", ".getComputedStyle(", ".getBoundingClientRect()", ".scrollIntoView()", ".animate(",
        "new MutationObserver(", ".observe(", "new ResizeObserver(", "new IntersectionObserver(", "new AbortController()",
        "setTimeout(", "setInterval(", "clearTimeout(", "queueMicrotask(", "requestAnimationFrame(", "requestIdleCallback(",
        "Promise.resolve()", ".then(", "await ", "async ", "structuredClone(", "postMessage(", "new MessageChannel()",
        "new URL(", "new URLSearchParams(", "new URLPattern(", "new TextEncoder()", "new TextDecoder(", "new Blob(", "new FormData(",
        "new Headers(", "new Response(", "new Request(", "fetch(", "new ReadableStream(", "new CompressionStream(", "new DecompressionStream(",
        "crypto.getRandomValues(", "crypto.subtle", "atob(", "btoa(", "document.cookie", "localStorage", "sessionStorage",
        ".getContext('2d')", ".fillRect(", ".toDataURL()", "CSS.supports(", "matchMedia(", "new DOMParser()", ".parseFromString(",
        "new XMLSerializer()", "document.evaluate(", "new Range()", "getSelection()", "document.execCommand(", "new Proxy(",
        "Symbol.iterator", "function", "=>", "class ", "new ", "for (", "while (", "try {", "} catch (e) {", "throw ", "return ",
        "let ", "const ", "var ", "null", "undefined", "'div'", "'p'", "'#main'", "'click'", "'<b>x</b>'", "[]", "{}", "0", "-1",
    ];

    [FuzzTarget("webplatform-script")]
    [FuzzSeedSource(nameof(GetWebplatformScriptSeeds))]
    [FuzzDictionary(nameof(ScriptTokens))]
    internal static void WebplatformScript(ReadOnlySpan<byte> data) => Script(FuzzText.Decode(data.Length > MaxScriptLength ? data[..MaxScriptLength] : data));

    private static IEnumerable<(string Name, byte[] Data)> GetWebplatformScriptSeeds() => GetSeeds("webplatform-script");

    /// <summary>Runs a script in a document, then the tasks and the timers it queued.</summary>
    public static void Script(string source)
    {
        var errors = new List<ScriptError>();
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            ScriptEngine = Engine.Value,
            TimeProvider = clock,
            UnhandledScriptError = (_, error) => errors.Add(error),
        });

        var document = context.Navigate("https://example.com/", _ => Markup);
        var script = document.CreateElement("script");
        script.TextContent = source;
        document.Body!.AppendChild(script);

        for (var i = 0; i < MaxTasks; i++)
        {
            if (context.EventLoop.RunTask())
                continue;

            if (context.EventLoop.PromoteDueTimers() is not { } nextTimer)
                break;

            clock.Advance(nextTimer);
        }

        foreach (var error in errors)
        {
            FuzzAssert.True(error.Error is not Exception exception || exception is JsException or JsTerminationException or JsSyntaxErrorException, $"The script failed with a .NET exception: {error.Error}");
        }

        // The engine still evaluates code in the window, which may be another window if the script navigated
        var result = Engine.Value.Evaluate(context.Window, "1 + 1");
        FuzzAssert.True(result.IsNumber && result.AsNumber() == 2, "The engine does not evaluate code after the script");

        // The document that the script modified can be serialized and parsed again
        _ = HtmlDocumentParser.ParseDocument(context.Document.ToHtml()).DocumentElement?.OuterHtml;
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string directory)
    {
        var assembly = typeof(WebPlatformJavaScriptFuzzTargets).Assembly;
        var prefix = "Seeds/" + directory + "/";
        // The names of the resources use the directory separator of the OS that built the project (%(RecursiveDir))
        foreach (var name in assembly.GetManifestResourceNames().Where(name => name.Replace('\\', '/').StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return (name[prefix.Length..], memory.ToArray());
        }
    }
}
