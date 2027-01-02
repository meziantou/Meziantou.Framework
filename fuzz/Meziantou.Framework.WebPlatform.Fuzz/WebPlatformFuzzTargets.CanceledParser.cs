using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Html;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Xml;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The parser of a document whose run is canceled at the end tags of its scripts, then resumed by the next run
public static partial class WebPlatformFuzzTargets
{
    private const int CanceledParserMaxLength = 512;

    // The scripts that start with this character write the rest of their text in their document
    private const char CanceledParserWriteMarker = '!';

    private static string[] CanceledParserTokens =>
    [
        "<script>", "</script>", "<script>1</script>", "<script>!", "<script/>", "<script type=module>", "<script src=\"data:,1\">", "<script defer src=\"data:,2\">", "<script async>",
        "<svg>", "</svg>", "<svg xmlns=\"http://www.w3.org/2000/svg\">", "<html xmlns=\"http://www.w3.org/1999/xhtml\">", "</html>", "<!--", "-->", "<![CDATA[", "]]>",
        "<head>", "<body>", "<p>", "</p>", "<table>", "<td>", "<template>", "</template>", "<iframe srcdoc=\"", "<style>", "</style>", "<textarea>", "<plaintext>", "&lt;", "a", "\r\n",
    ];

    /// <summary>
    /// Loads a document whose run is canceled by its scripts, runs its event loop again until the document is loaded, and compares
    /// the scripts that run and the tree with the ones of a load that is not canceled. The options select the parser (HTML or XML),
    /// the length of the chunks of the response (0: a single one), and the scripts that cancel the run.
    /// </summary>
    [FuzzTarget("webplatform-canceled-parser", MaxLength = CanceledParserMaxLength)]
    [FuzzSeedSource(nameof(GetCanceledParserSeeds))]
    [FuzzDictionary(nameof(CanceledParserTokens))]
    public static void CanceledParser(byte options, string input)
    {
        if (input.Length > CanceledParserMaxLength)
        {
            input = input[..CanceledParserMaxLength];
        }

        var contentType = (options & 1) == 0 ? "text/html" : "application/xhtml+xml";
        var chunkLength = (options >> 1) % 32;
        var cancelEvery = (options >> 6) + 1;
        var (expectedScripts, expectedTree) = Load(cancelEvery: 0);
        var (scripts, tree) = Load(cancelEvery);
        FuzzAssert.Equal(expectedScripts, scripts, "The scripts of the resumed parser are not the ones of the document");
        FuzzAssert.Equal(expectedTree, tree, "The tree of the resumed parser is not the one of the document");

        (string Scripts, string Tree) Load(int cancelEvery)
        {
            var bytes = Encoding.UTF8.GetBytes(input);
            var chunks = chunkLength == 0 || bytes.Length == 0 ? [bytes] : bytes.Chunk(chunkLength).ToArray();
            var engine = new CancelingScriptEngine(cancelEvery);
            using var context = new BrowsingContext(new BrowsingContextOptions { ScriptEngine = engine, TimeProvider = FrozenTimeProvider.Instance });
            Run(token => context.NavigateAsync("https://example.com/", _ => new DocumentResource(chunks[0])
            {
                Headers = [new("Content-Type", contentType + "; charset=utf-8")],
                RemainingContentBytes = chunks.Length > 1 ? chunks[1..].Select(static chunk => (ReadOnlyMemory<byte>)chunk).ToAsyncEnumerable() : null,
            }, token));
            Run(token => context.EventLoop.RunUntilIdleAsync(token));

            // (the external scripts can run at another moment)
            var document = context.Window.Document;
            FuzzAssert.Equal(DocumentReadyState.Complete, document.ReadyState, "The document is loaded");

            // The parser moves the elements of the misnested formatting elements, and an iframe that moves is loaded again. Whether its
            // first document runs its scripts before that depends on when the parser is canceled: the unloaded documents are ignored.
            var loadedScripts = engine.Scripts.Where(static script => script.Document.BrowsingContext is not null).Select(static script => script.Text).Order(StringComparer.Ordinal);
            return (string.Join('\n', loadedScripts), string.Concat(document.ChildNodes.Select(static node => XmlSerialization.Serialize(node, requireWellFormed: false))));

            void Run(Func<CancellationToken, Task> run)
            {
                while (true)
                {
                    using var source = new CancellationTokenSource();
                    engine.Source = source;
                    var count = engine.Scripts.Count;
                    try
                    {
                        run(source.Token).GetAwaiter().GetResult();
                        return;
                    }
                    catch (OperationCanceledException) when (source.IsCancellationRequested)
                    {
                        // Each run stops because of a script that it ran
                        FuzzAssert.True(engine.Scripts.Count > count, "The run is canceled by a script");
                        run = context.EventLoop.RunUntilIdleAsync;
                    }
                }
            }
        }
    }

    /// <summary>
    /// Parses a document with a token that is canceled when the parser reports an error: the parser stops, unless the error is in the
    /// last token. The options select the error, and the overload (a string or a stream).
    /// </summary>
    [FuzzTarget("webplatform-canceled-parse-async", MaxLength = CanceledParserMaxLength)]
    [FuzzSeedSource(nameof(GetCanceledParseAsyncSeeds))]
    [FuzzDictionary(nameof(CanceledParserTokens))]
    [FuzzDictionary(nameof(HtmlTokens))]
    public static void CanceledParseAsync(byte options, string input)
    {
        if (input.Length > CanceledParserMaxLength)
        {
            input = input[..CanceledParserMaxLength];
        }

        var canceledError = (options >> 1) + 1;
        var expectedErrors = new List<string>();
        var bytes = Encoding.UTF8.GetBytes(input);
        var useStream = (options & 1) != 0;
        var expectedParser = new HtmlDocumentParser(new HtmlParserOptions { ParseErrorHandler = error => expectedErrors.Add(error.ToString()) });
        var expected = useStream ? expectedParser.Parse(bytes) : expectedParser.Parse(input);

        using var source = new CancellationTokenSource();
        var errors = new List<string>();
        var parser = new HtmlDocumentParser(new HtmlParserOptions
        {
            ParseErrorHandler = error =>
            {
                errors.Add(error.ToString());
                if (errors.Count == canceledError)
                {
                    source.Cancel();
                }
            },
        });
        try
        {
            using var stream = new MemoryStream(bytes);
            var document = (useStream ? parser.ParseAsync(stream, source.Token) : parser.ParseAsync(input, source.Token)).GetAwaiter().GetResult();
            FuzzAssert.Equal(XmlSerialization.Serialize(expected, requireWellFormed: false), XmlSerialization.Serialize(document, requireWellFormed: false), "The token does not change the document");
            FuzzAssert.Equal(expectedErrors.Count, errors.Count, "The token does not change the errors");
        }
        catch (OperationCanceledException)
        {
            FuzzAssert.True(source.IsCancellationRequested, "The parser stops when the token is canceled");
            FuzzAssert.True(expectedErrors.Take(errors.Count).SequenceEqual(errors), "The errors reported before the cancellation are the ones of the document");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCanceledParseAsyncSeeds()
    {
        string[] values = ["</b></b></b><p>a", "<!DOCTYPE html><table>a<tr>b</table></p>", "<b><p>a</b>c</p><a><a>", "<svg></p>", "&#0;&x<!-->"];
        for (var i = 0; i < values.Length; i++)
        {
            foreach (var options in new byte[] { 0, 1, 4 })
            {
                yield return ($"canceled-parse-async-{i.ToString(CultureInfo.InvariantCulture)}-{options.ToString(CultureInfo.InvariantCulture)}", [options, .. Encoding.UTF8.GetBytes(values[i])]);
            }
        }
    }

    /// <summary>A script engine that records the texts of the scripts, writes the ones that start with a marker, and cancels the run.</summary>
    private sealed class CancelingScriptEngine(int cancelEvery) : ScriptEngine
    {
        private readonly Queue<Action> _microtasks = new();
        private int _depth;

        public List<(string Text, Document Document)> Scripts { get; } = [];

        public CancellationTokenSource? Source { get; set; }

        protected internal override bool IsScriptRunning => _depth > 0;

        protected internal override void CreateRealm(GlobalScope global)
        {
        }

        protected internal override object? ExecuteClassicScript(ClassicScript script)
        {
            Scripts.Add((script.SourceText, ((Window)script.Global).Document));
            if (cancelEvery > 0 && Scripts.Count % cancelEvery == 0)
            {
                Source!.Cancel();
            }

            _depth++;
            try
            {
                if (script.SourceText is [CanceledParserWriteMarker, ..] && script.Global is Window window)
                {
                    window.Document.Write(script.SourceText[1..]);
                }
            }
            catch (DomException)
            {
                // document.write() of an XML document
            }
            finally
            {
                _depth--;
            }

            return null;
        }

        protected internal override EventHandlerCallback CompileEventHandler(EventHandlerSource source) => throw new InvalidOperationException("The event handlers are not supported");

        protected internal override void QueueMicrotask(Action microtask) => _microtasks.Enqueue(microtask);

        protected internal override void PerformMicrotaskCheckpoint()
        {
            while (_microtasks.TryDequeue(out var microtask))
            {
                microtask();
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetCanceledParserSeeds()
    {
        string[] html =
        [
            "<body><script>1</script><script>2</script><p>a</p><script>3</script>",
            "<body><script>1</script><script>2</script>a</script><p><script>3</script>",
            "<head><script>1</script><title>a</title><script>2</script></head><script>3</script><table><script>4</script><td><script>5</script>a</table>",
            "<svg><script>1</script><script>2</script><text>a</text></svg><script>3</script>",
            "<svg><script>1</script><script href=\"data:,2\" />a</svg><script src=\"data:,3\"></script>b",
            "<script>!<p>a</p><script>1<\0/script>b</script><script>!<b>c</script>d",
            "<script>!<script>!<i>e</i></script>f</script><script>2</script>g",
            "<iframe srcdoc=\"<script>1</script><script>2</script>a\"></iframe><script>3</script><script defer src=\"data:,4\"></script>",
            "<template><script>1</script></template><script>2</script><style>a</style><script>3",
            "<body><script>1</script><p>a<b>c</p>d<table>e<tr><td>f</table><svg><g/></svg><script>2</script><textarea>g",
        ];
        string[] xml =
        [
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><script>1</script><script>2</script>a<p/><script>3</script></body></html>",
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><body><script>1</script><svg xmlns=\"http://www.w3.org/2000/svg\"><script>2</script>a</svg><script><![CDATA[3]]></script></body></html>",
            "<html xmlns=\"http://www.w3.org/1999/xhtml\"><script>1</script><script/><script>!a</script><p></html>",
        ];
        for (var i = 0; i < html.Length + xml.Length; i++)
        {
            var isXml = i >= html.Length;
            var text = Encoding.UTF8.GetBytes(isXml ? xml[i - html.Length] : html[i]);
            foreach (var chunkLength in new[] { 0, 1, 23 })
            {
                yield return ($"canceled-parser-{i.ToString(CultureInfo.InvariantCulture)}-{chunkLength.ToString(CultureInfo.InvariantCulture)}", [(byte)((isXml ? 1 : 0) | (chunkLength << 1)), .. text]);
            }

            yield return ($"canceled-parser-{i.ToString(CultureInfo.InvariantCulture)}-every-2", [(byte)((isXml ? 1 : 0) | (7 << 1) | (1 << 6)), .. text]);
        }
    }
}
