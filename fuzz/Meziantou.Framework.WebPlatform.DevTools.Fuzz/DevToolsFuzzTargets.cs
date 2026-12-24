using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.DevTools.Network;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.DevTools.Transport;

namespace Meziantou.Framework.WebPlatform.DevTools.Fuzz;

/// <summary>
/// The inputs the server reads from its clients: the messages of the protocol (parsing never throws, and accepts exactly the
/// commands that a JSON reader sees as commands), the URL patterns of the interception of the requests (they match as a
/// reference regular expression does), the URLs that a client blocks, the challenges of the HTTP authentication that the servers
/// of the pages send, the bodies of the responses kept for the clients, and the HTTP requests that open a connection (parsing never throws, and the hosts
/// it accepts are IP addresses or <c>localhost</c>), and the sequences of navigations of a page, started by a client and by its scripts
/// (every command gets an answer).
/// </summary>
public static class DevToolsFuzzTargets
{
    private const byte Separator = 0;
    private const int MaxGlobLength = 256;

    private static readonly string[] MessageSeeds =
    [
        """{"id":1,"method":"Browser.getVersion"}""",
        """{"id":2,"method":"Runtime.evaluate","params":{"expression":"1"},"sessionId":"A"}""",
        """{"id":3,"method":"Page.enable","params":null}""",
        """{"method":"Browser.getVersion"}""",
        """{"id":1.5,"method":"Browser.getVersion"}""",
        """{"id":1}""",
        """{"id":1,"method":"A","sessionId":1}""",
        """{"id":1,"method":"A","params":[]}""",
        """[1]""",
        """{"id":""",
        """{"id":4,"method":"Target.attachToTarget","params":{"targetId":"0BC005978161A72847928A31E4237124","flatten":true}}""",
        """{"id":5,"method":"\uDFFD"}""",
        """{"id":7,"\udfff":1,"method":"A","metho\ud800d":"B"}""",
        """{"id":6,"method":"A\"\\\/\b\f\n\r\t\u0041","sessionId":"\ud800\\ud800\ud83d\ude00"}""",
    ];

    /// <summary>The <c>data</c> parameters of <c>Input.dispatchDragEvent</c>.</summary>
    private static readonly string[] DragDataSeeds =
    [
        """{"items":[{"mimeType":"text/plain","data":"text"}],"files":["/tmp/notes.txt","/tmp/folder"],"dragOperationsMask":1}""",
        """{"items":[],"dragOperationsMask":65535}""",
        """{"items":[{"mimeType":"text/uri-list","data":"https://example.com/"},{"mimeType":"TEXT/PLAIN","data":""}],"dragOperationsMask":18}""",
        """{"items":[{"mimeType":1,"data":"x"}],"dragOperationsMask":0}""",
        """{"files":["a/b", "", ".."],"dragOperationsMask":-1}""",
        """{"items":[1]}""",
        """{"items":[{"mimeType":"text/\ud800","data":"\udc00\\ud800"}],"files":["\udfff"]}""",
        """{"\ud800":1,"items":[{"\udc00":"","mimeType":"a","data":"b"}],"files":[]}""",
    ];

    /// <summary>The messages of the server, and the strings they contain.</summary>
    private static readonly string[] OutgoingMessageSeeds =
    [
        """{"id":1,"result":{"data":"iVBORw0KGgoAAAANSUhEUgAA+/+/=="},"sessionId":"8A3F0C1D2E4B5A6978C0D1E2F3A4B5C6"}""",
        """{"method":"Runtime.consoleAPICalled","params":{"type":"log","args":[{"type":"string","value":"<a href=\"x\">&amp;</a>"}],"executionContextId":1,"timestamp":1733650000000.5}}""",
        """{"id":2,"error":{"code":-32601,"message":"'Foo.bar' wasn't found"}}""",
        """{"raw":"é 中文 😀","escaped":"\u00e9 \u003c \ud83d\ude00 \u0000 \t \u2028","n":[1.50e3,-0.0,1e400,null,true]}""",
        """["\udffd",{"\ud800":"\ud83d\ude00 \\ud800 \ud83d"},"\udc00\ud800\udc00"]""",
        "plain text",
        "<script>alert('x' & \"y\")</script>",
        "\u00e9 \u4e2d\u6587 \u00a0 \u2028 \u2029 \ufeff \U0001F600",
        "\0 \u0001 \b \t \n \f \r \u001f \u007f \\ /",
        "",
    ];

    private static readonly (string Pattern, string Url)[] GlobSeeds =
    [
        ("*", "https://example.com/"),
        ("", ""),
        ("", "a"),
        ("https://example.com/*", "https://example.com/a/b"),
        ("https://example.com/*", "http://example.com/a"),
        ("*.png", "https://example.com/image.png"),
        ("*.png", "https://example.com/image.png?x=1"),
        ("https://example.com/?", "https://example.com/a"),
        ("*\\*", "a*"),
        ("a\\?b", "a?b"),
        ("a\\", "a\\"),
        ("**a**b**", "xxaxxbxx"),
    ];

    private static readonly (string Urls, string Url)[] BlockedUrlSeeds =
    [
        ("*b.test*", "https://b.test/x"),
        ("*b.test*", "https://c.test/x"),
        ("b.test", "https://b.test/x"),
        ("/x*b.test", "https://b.test/x"),
        ("", "https://b.test/x"),
        ("B.test\nx?", "https://b.test/x"),
        ("a*a", "a"),
        ("**ab**b", "xabxb"),
        (@"\uDDDD", @"\uDDDD"),
    ];

    private static readonly string[] ChallengeSeeds =
    [
        "Basic",
        "Basic realm=\"My \\\"quoted\\\" realm\", charset=\"UTF-8\"",
        "Digest qop=\"auth, realm=x\", REALM = token, nonce=\"1\"",
        "Basic realm=",
        "Basic realm=\"open",
        "Basic realm=\"open\\",
        "Basic a b=c realm=\"x\"",
        "",
    ];

    private static readonly string[] HttpSeeds =
    [
        "GET /json/version HTTP/1.1\r\nHost: 127.0.0.1:9222\r\n\r\n",
        "GET /json/list HTTP/1.1\r\nHost: localhost\r\n\r\n",
        "GET /devtools/browser/abc HTTP/1.1\r\nHost: [::1]:9222\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\nSec-WebSocket-Version: 13\r\n\r\n",
        "GET /json/version HTTP/1.1\r\nHost: example.com\r\n\r\n",
        "GET /json/version?x=1 HTTP/1.1\r\nHost: example.com:9222\r\nHost: second\r\n\r\n",
        "POST / HTTP/1.1\r\n\r\n",
        "GET /\r\n\r\n",
    ];

    private static readonly string[] Tokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "null", "true", "false", "1", "-1", "1.5", "1e3", "9223372036854775807", "9223372036854775808",
        "\"id\"", "\"method\"", "\"params\"", "\"sessionId\"", "\"Browser.getVersion\"", "\"Runtime.evaluate\"",
        "*", "?", "\\", "https://", "http://", "/", ".", "#",
        "\"items\"", "\"files\"", "\"mimeType\"", "\"data\"", "\"dragOperationsMask\"", "65535",
        "Basic ", "Digest ", "realm=", "realm=\"", "\\\"", ", ",
        "GET ", "POST ", " HTTP/1.1", "\r\n", "\r\n\r\n", "Host: ", "Upgrade: websocket", "Sec-WebSocket-Key: ", "localhost", "127.0.0.1", "[::1]", ":9222",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetMessageSeeds() => MessageSeeds.Select((seed, index) => FuzzSeed.FromText("message-" + index, seed));

    private static IEnumerable<(string Name, byte[] Data)> GetGlobSeeds() => GlobSeeds.Select((seed, index) => FuzzSeed.FromText("glob-" + index, seed.Pattern + "\0" + seed.Url));

    private static IEnumerable<(string Name, byte[] Data)> GetBlockedUrlSeeds() => BlockedUrlSeeds.Select((seed, index) => FuzzSeed.FromText("blocked-url-" + index, seed.Urls + "\0" + seed.Url));

    private static IEnumerable<(string Name, byte[] Data)> GetChallengeSeeds() => ChallengeSeeds.Select((seed, index) => FuzzSeed.FromText("challenge-" + index, seed));

    private static IEnumerable<(string Name, byte[] Data)> GetBodyStoreSeeds() => [("replace", [5, 1, 200, 1, 20, 2, 255, 1, 3]), ("evict", [0, 1, 255, 2, 255, 3, 255, 4, 255, 1, 10])];

    private static IEnumerable<(string Name, byte[] Data)> GetHttpSeeds() => HttpSeeds.Select((seed, index) => ("http-" + index, Encoding.Latin1.GetBytes(seed)));

    private static IEnumerable<(string Name, byte[] Data)> GetDragDataParameterSeeds() => DragDataSeeds.Select((seed, index) => FuzzSeed.FromText("drag-data-" + index, seed));

    private static IEnumerable<(string Name, byte[] Data)> GetOutgoingMessageSeeds() => OutgoingMessageSeeds.Select((seed, index) => FuzzSeed.FromText("outgoing-message-" + index, seed));


    /// <summary>
    /// Writes a message of the server: the bytes sent to the client are the ones of <c>Encoding.UTF8.GetBytes(message.ToJsonString())</c>,
    /// and a JSON reader reads them back as the same message. The input is the text of a string of the message (any UTF-16,
    /// unpaired surrogates included, as the strings of the pages), and, when it is JSON, a value of the message, parsed as the
    /// server parses the result of <c>JSON.stringify</c> (whose strings can have escaped lone surrogates).
    /// </summary>
    [FuzzTarget("devtools-outgoing-message")]
    [FuzzSeedSource(nameof(GetOutgoingMessageSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void OutgoingMessage(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        AssertSerializedAsToJsonString(new JsonObject
        {
            ["id"] = 1,
            ["result"] = new JsonObject { ["value"] = text, [text] = new JsonArray(text, 1.5, null) },
            ["sessionId"] = text,
        });

        JsonNode? value;
        try
        {
            value = JsonExtensions.ParseNode(text);
        }
        catch (JsonException)
        {
            return;
        }

        // A lone surrogate (one character) is replaced with U+FFFD, and an escaped one (6 characters) with \uFFFD
        var replaced = JsonExtensions.ReplaceLoneSurrogates(text);
        FuzzAssert.Equal(text.Length, replaced.Length, "the replacement of the lone surrogates changes the length of the text");
        FuzzAssert.True(System.Text.Unicode.Utf8.FromUtf16(replaced, new byte[replaced.Length * 3], out _, out _, replaceInvalidSequences: false) == System.Buffers.OperationStatus.Done, "the text has a lone surrogate after their replacement");
        FuzzAssert.True(ReferenceEquals(replaced, JsonExtensions.ReplaceLoneSurrogates(replaced)), "the replacement of the lone surrogates changes a text that has none");
        AssertSerializedAsToJsonString(new JsonObject { ["id"] = 1, ["result"] = new JsonObject { ["value"] = value } });

        static void AssertSerializedAsToJsonString(JsonNode message)
        {
            using var buffer = CdpConnection.Serialize(message);
            var json = message.ToJsonString();
            FuzzAssert.True(buffer.WrittenMemory.Span.SequenceEqual(Encoding.UTF8.GetBytes(json)), "the bytes of the message differ from the ones of ToJsonString");

            // The client reads every string of the message (a lone surrogate written as an escape would make it throw)
            FuzzAssert.True(JsonNode.Parse(buffer.WrittenMemory.Span, documentOptions: new JsonDocumentOptions { MaxDepth = 256 })!.ToJsonString() == json, "the message does not read back as the same message");
        }
    }
    /// <summary>The input is a message of a client: it is a command exactly when a JSON reader sees an object with an integer id and a string method.</summary>
    /// <summary>
    /// Reads the drag data of <c>Input.dispatchDragEvent</c> (the files are not read from the disk): it is accepted or rejected
    /// with a <see cref="ProtocolException"/>, and the data has the strings of the items and a valid effectAllowed.
    /// </summary>
    [FuzzTarget("devtools-drag-data")]
    [FuzzSeedSource(nameof(GetDragDataParameterSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void DragDataParameter(ReadOnlySpan<byte> data)
    {
        // The parameter is part of a message, and the server rejects a message that is not valid UTF-8 before reading it
        // (the JSON reader only validates the strings it decodes)
        if (!System.Text.Unicode.Utf8.IsValid(data))
            return;

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(data.ToArray());
        }
        catch (JsonException)
        {
            return;
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return;

            var files = new List<string>();
            Dom.DragData dragData;
            try
            {
                dragData = Targets.PageSession.ReadDragData(document.RootElement, (_, path) =>
                {
                    FuzzAssert.True(path is not null, "a file path is null");
                    files.Add(path);
                });
            }
            catch (ProtocolException)
            {
                return;
            }

            var items = TryGetExpectedProperty(document.RootElement, "items", out var itemsElement) && itemsElement.ValueKind == JsonValueKind.Array ? itemsElement.GetArrayLength() : 0;
            FuzzAssert.True(dragData.Strings.Count <= items, "the drag data has more strings than items");
            FuzzAssert.True(dragData.EffectAllowed is "none" or "copy" or "copyLink" or "copyMove" or "link" or "linkMove" or "move" or "all", "the effectAllowed is not valid");
            var fileCount = TryGetExpectedProperty(document.RootElement, "files", out var filesElement) && filesElement.ValueKind == JsonValueKind.Array ? filesElement.GetArrayLength() : 0;
            FuzzAssert.Equal(fileCount, files.Count, "every file of the parameter is read");
        }
    }

    [FuzzTarget("devtools-message")]
    [FuzzSeedSource(nameof(GetMessageSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Message(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var isCommand = CdpMessage.TryParse(bytes, out var message, out var id, out var errorCode, out var errorMessage);
        var expected = GetExpectedCommand(bytes);
        FuzzAssert.Equal(expected.ErrorCode, isCommand ? 0 : errorCode, "the error of the message differs from the reference");
        if (isCommand)
        {
            FuzzAssert.Equal(expected.Id, (long?)message.Id, "the id of the command differs from the reference");
            FuzzAssert.Equal(expected.Method, message.Method, "the method of the command differs from the reference");
            FuzzAssert.Equal(expected.SessionId, message.SessionId, "the session of the command differs from the reference");
        }
        else
        {
            FuzzAssert.True(errorMessage is { Length: > 0 }, "an invalid message has no error message");
            FuzzAssert.Equal(expected.Id, id, "the id of an invalid message differs from the reference");
        }
    }

    private static (int ErrorCode, long? Id, string? Method, string? SessionId) GetExpectedCommand(byte[] bytes)
    {
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetCharCount(bytes);
        }
        catch (DecoderFallbackException)
        {
            return (CdpMessage.ParseError, null, null, null);
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 256 });
        }
        catch (JsonException)
        {
            return (CdpMessage.ParseError, null, null, null);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return (CdpMessage.ParseError, null, null, null);

            if (!TryGetExpectedProperty(root, "id", out var idElement) || idElement.ValueKind != JsonValueKind.Number || !idElement.TryGetInt64(out var id))
                return (CdpMessage.InvalidRequest, null, null, null);

            if (!TryGetExpectedProperty(root, "method", out var method) || method.ValueKind != JsonValueKind.String)
                return (CdpMessage.InvalidRequest, id, null, null);

            string? sessionId = null;
            if (TryGetExpectedProperty(root, "sessionId", out var session))
            {
                if (session.ValueKind != JsonValueKind.String)
                    return (CdpMessage.InvalidRequest, id, null, null);

                sessionId = GetExpectedString(session.GetRawText());
            }

            if (TryGetExpectedProperty(root, "params", out var parameters) && parameters.ValueKind is not (JsonValueKind.Null or JsonValueKind.Object))
                return (CdpMessage.InvalidRequest, id, null, null);

            return (0, id, GetExpectedString(method.GetRawText()), sessionId);
        }
    }

    /// <summary>
    /// Reads a JSON string (with its quotes) as JSON.parse does: an escaped lone surrogate is kept, where JsonElement.GetString
    /// throws. The escape sequences of JSON are ones of the regular expressions, with the same meaning.
    /// </summary>
    private static string GetExpectedString(string quoted) => Regex.Unescape(quoted[1..^1]);

    /// <summary>
    /// Finds the last property of a name, as JSON.parse does, where JsonElement.TryGetProperty throws when a name of the
    /// object has an escaped lone surrogate.
    /// </summary>
    private static bool TryGetExpectedProperty(JsonElement element, string name, out JsonElement value)
    {
        var found = false;
        value = default;
        foreach (var property in element.EnumerateObject())
        {
            var rawName = Encoding.UTF8.GetString(System.Runtime.InteropServices.JsonMarshal.GetRawUtf8PropertyName(property));
            if (string.Equals(Regex.Unescape(rawName), name, StringComparison.Ordinal))
            {
                value = property.Value;
                found = true;
            }
        }

        return found;
    }

    /// <summary>The input is a pattern and a URL separated by a zero byte: the pattern matches as the reference regular expression does.</summary>
    [FuzzTarget("devtools-url-glob")]
    [FuzzSeedSource(nameof(GetGlobSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Glob(ReadOnlySpan<byte> data)
    {
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var url = FuzzText.Decode(data);
        if (pattern.Length > MaxGlobLength || url.Length > MaxGlobLength)
            return;

        var expected = Regex.IsMatch(url, ToRegex(pattern), RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        FuzzAssert.Equal(expected, UrlGlob.IsMatch(pattern, url), "the pattern " + FuzzText.Escape(pattern) + " and the reference disagree on " + FuzzText.Escape(url));

        static string ToRegex(string pattern)
        {
            var builder = new StringBuilder("^");
            for (var i = 0; i < pattern.Length; i++)
            {
                var c = pattern[i];
                switch (c)
                {
                    case '*':
                        builder.Append(".*");
                        break;

                    case '?':
                        builder.Append('.');
                        break;

                    case '\\' when i + 1 < pattern.Length:
                        builder.Append(Regex.Escape(pattern[++i].ToString()));
                        break;

                    default:
                        builder.Append(Regex.Escape(c.ToString()));
                        break;
                }
            }

            // \z, not $: $ also matches before a final new line
            return builder.Append("\\z").ToString();
        }
    }

    /// <summary>The input is the URLs blocked by a client (one per line) and a URL, separated by a zero byte: they match as the reference regular expression does.</summary>
    [FuzzTarget("devtools-blocked-urls")]
    [FuzzSeedSource(nameof(GetBlockedUrlSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void BlockedUrls(ReadOnlySpan<byte> data)
    {
        var urls = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator)).Split('\n');
        var url = FuzzText.Decode(data);
        if (urls.Length > 16 || urls.Any(item => item.Length > MaxGlobLength) || url.Length > MaxGlobLength)
            return;

        using var parameters = JsonDocument.Parse(new JsonObject { ["urls"] = new JsonArray([.. urls.Select(item => (JsonNode)item)]) }.ToJsonString());
        var blockList = new UrlBlockList(parameters.RootElement);

        // The JSON text has U+FFFD instead of the lone surrogates
        var expected = urls.Any(item => Regex.IsMatch(url, string.Join(".*", Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(item)).Split('*').Select(Regex.Escape)), RegexOptions.Singleline | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking));
        FuzzAssert.Equal(expected, blockList.IsMatch(url), "the blocked URLs and the reference disagree on " + FuzzText.Escape(url));
    }

    /// <summary>
    /// Parses a challenge of the HTTP authentication (the <c>WWW-Authenticate</c> header of any server): it never throws, and the
    /// realm of a well-formed challenge that has the text as its realm is the text.
    /// </summary>
    [FuzzTarget("devtools-auth-challenge")]
    [FuzzSeedSource(nameof(GetChallengeSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void AuthChallenge(ReadOnlySpan<byte> data)
    {
        var text = FuzzText.Decode(data);
        var (scheme, realm) = ContextLoader.ParseChallenge(text);
        FuzzAssert.True(!scheme.AsSpan().ContainsAny(' ', '\t'), "the scheme has a space");
        FuzzAssert.True(realm.Length <= text.Length, "the realm is longer than the challenge");

        var quoted = "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        FuzzAssert.Equal(("basic", text), ContextLoader.ParseChallenge("Basic charset=\"UTF-8\", realm=" + quoted + ", a=b"), "the realm of the challenge differs from its text");
        if (!text.Contains("realm", StringComparison.OrdinalIgnoreCase))
        {
            FuzzAssert.Equal(("digest", "x"), ContextLoader.ParseChallenge("Digest nonce=" + quoted + ", realm=x"), "the realm after the quoted parameter is not found");
        }
    }

    /// <summary>
    /// The input is the limit of the store, then pairs of an identifier and of the size of its body: the store keeps the last
    /// bodies whose total size does not exceed the limit, as a list that is searched from its end.
    /// </summary>
    [FuzzTarget("devtools-body-store")]
    [FuzzSeedSource(nameof(GetBodyStoreSeeds))]
    internal static void Bodies(ReadOnlySpan<byte> data)
    {
        if (data.Length is 0 or > 4096)
            return;

        var limit = (data[0] + 1) * 256L;
        var store = new BodyStore(limit);
        var expected = new List<(string Id, StoredBody Body)>();
        for (var i = 1; i + 1 < data.Length; i += 2)
        {
            var id = (data[i] % 32).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var body = new StoredBody(new ResponseBody("", default), PostData: null, data[i + 1] * 64L);
            store.Add(id, body);
            expected.RemoveAll(item => item.Id == id);
            if (body.Length + BodyStore.EntrySize <= limit)
            {
                expected.Add((id, body));
                while (expected.Sum(item => item.Body.Length + BodyStore.EntrySize) > limit)
                {
                    expected.RemoveAt(0);
                }
            }

            FuzzAssert.Equal(expected.Count, store.Count, "the number of bodies differs from the reference");
        }

        foreach (var (id, body) in expected)
        {
            FuzzAssert.True(store.TryGetValue(id, out var actual) && ReferenceEquals(actual, body), "the body " + id + " is not the last one");
        }
    }

    /// <summary>The commands of <see cref="Navigations"/>: a method, and the URL or the script it gets.</summary>
    private static readonly (string Method, string? Argument)[] NavigationCommands =
    [
        ("Page.navigate", "https://test.local/page"),
        ("Page.navigate", "https://test.local/other"),
        ("Page.navigate", "https://test.local/hang"),
        ("Page.navigate", "https://test.local/page#fragment"),
        ("Page.navigate", "https://test.local/no-content"),
        ("Page.navigate", "https://test.local/external"),
        ("Page.navigate", "https://test.local/redirect"),
        ("Page.navigate", "https://test.local/frame"),
        ("Page.navigate", "about:blank"),
        ("Page.navigate", "about:blank#fragment"),
        ("Page.navigate", "data:text/html,data"),
        ("Page.navigate", "javascript:location.href = '/other'"),
        ("Page.navigate", "https://["),
        ("Page.reload", null),
        ("Page.stopLoading", null),
        ("Runtime.evaluate", "location.href = 'https://test.local/other'"),
        ("Runtime.evaluate", "location.href = 'https://test.local/hang'"),
        ("Runtime.evaluate", "location.hash = 'script'"),
        ("Runtime.evaluate", "history.pushState(null, '', '#state')"),
        ("Runtime.evaluate", "setTimeout(() => history.replaceState(null, '', '#timer'))"),
        ("Runtime.evaluate", "history.back()"),
        ("Runtime.evaluate", "location.reload()"),
        ("Runtime.evaluate", "window.stop()"),
        ("Runtime.evaluate", "document.open(); document.write('written'); document.close()"),
        ("Runtime.evaluate", "onbeforeunload = () => { history.replaceState(null, '', '#beforeunload'); }"),
        ("Runtime.evaluate", "onbeforeunload = () => { location.href = 'https://test.local/other'; }"),
        ("Runtime.evaluate", "onhashchange = () => { location.href = 'https://test.local/other'; }"),
        ("Runtime.evaluate", "onpopstate = () => { location.href = 'https://test.local/hang'; }"),
        ("Runtime.evaluate", "onpagehide = () => { location.href = 'file:///blocked'; }"),
        ("Runtime.evaluate", "navigation.onnavigate = e => { if (e.cancelable) e.preventDefault(); }"),
        ("Runtime.evaluate", "navigation.onnavigate = e => { if (e.canIntercept) e.intercept(); }"),
        ("Runtime.evaluate", "for (const end = Date.now() + 5; Date.now() < end;) { }"),
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetNavigationSeeds() =>
    [
        ("beforeunload-history", GetSequence("onbeforeunload = () => { history", "https://test.local/other")),
        ("hashchange-navigation", GetSequence("onhashchange", "https://test.local/page#fragment")),
        ("popstate-navigation", GetSequence("onpopstate", "https://test.local/page#fragment")),
        ("fragment-then-navigation", GetSequence("for (", "https://test.local/page#fragment", "https://test.local/other")),
        ("replaced", GetSequence("https://test.local/hang", "https://test.local/other")),
        ("replaced-by-fragment", GetSequence("https://test.local/hang", "https://test.local/page#fragment")),
        ("replaced-by-script", GetSequence("https://test.local/hang", "location.href = 'https://test.local/other'")),
        ("replaced-reload", GetSequence("location.href = 'https://test.local/hang'", "Page.reload", "https://test.local/other")),
        ("without-document", GetSequence("https://test.local/external", "https://test.local/redirect", "https://test.local/no-content")),
        ("stopped", GetSequence("https://test.local/hang", "Page.stopLoading", "https://test.local/hang", "window.stop()")),
        ("traversal", GetSequence("https://test.local/other", "history.back()", "https://test.local/other")),
        ("canceled", GetSequence("navigation.onnavigate = e => { if (e.cancelable)", "https://test.local/page#fragment", "https://test.local/other")),
        ("intercepted", GetSequence("navigation.onnavigate = e => { if (e.canIntercept)", "https://test.local/page#fragment")),
        ("pagehide", GetSequence("onpagehide", "https://test.local/other")),
    ];

    /// <summary>The bytes of the first commands whose method or argument starts with the texts: the client does not wait for their answers.</summary>
    private static byte[] GetSequence(params string[] commands)
        => [.. commands.Select(text => (byte)Array.FindIndex(NavigationCommands, command => command.Method == text || command.Argument?.StartsWith(text, StringComparison.Ordinal) == true))];

    /// <summary>
    /// The input is a sequence of navigations of a page, by the client and by its scripts (each byte is a command, whose high bit
    /// tells whether the client waits for its answer): each command gets an answer, a navigation of the client ends with the
    /// identifier of its document unless its URL has a fragment, and the page has no pending navigation once it stops loading.
    /// </summary>
    [FuzzTarget("devtools-navigations", MaxLength = 16)]
    [FuzzSeedSource(nameof(GetNavigationSeeds))]
    internal static void Navigations(ReadOnlySpan<byte> data) => RunNavigationsAsync(data.ToArray()).GetAwaiter().GetResult();

    private static async Task RunNavigationsAsync(byte[] data)
    {
        // An answer does not depend on the time: a command that is not answered after this time never is
        var timeout = TimeSpan.FromSeconds(20);
        using var connection = new CdpConnection(new DevToolsServerOptions { DocumentLoader = new NavigationLoader() });
        var created = await connection.RootSession.InvokeAsync("Target.createTarget", Parse(new JsonObject { ["url"] = "about:blank" })).ConfigureAwait(false);
        var attached = await connection.RootSession.InvokeAsync("Target.attachToTarget", Parse(new JsonObject { ["targetId"] = (string)created!["targetId"]! })).ConfigureAwait(false);
        var session = (Targets.PageSession)connection.FindSession((string)attached!["sessionId"]!)!;
        await session.InvokeAsync("Page.navigate", Parse(new JsonObject { ["url"] = "https://test.local/page" })).WaitAsync(timeout).ConfigureAwait(false);

        var answers = new List<(string Command, Task Answer)>();
        foreach (var value in data)
        {
            var (method, argument) = NavigationCommands[(value & 0x7F) % NavigationCommands.Length];
            var parameters = argument is null ? new JsonObject() : new JsonObject { [method is "Page.navigate" ? "url" : "expression"] = argument };
            var answer = InvokeAsync(method, argument, session.InvokeAsync(method, Parse(parameters)));
            answers.Add((method + " " + argument, answer));
            if (value >= 0x80 && argument?.EndsWith("/hang", StringComparison.Ordinal) != true)
            {
                await Task.WhenAny(answer, Task.Delay(TimeSpan.FromMilliseconds(100))).ConfigureAwait(false);
            }
        }

        // The commands are answered without the help of the client, unless a response never ends: the client then stops the page,
        // which can start other navigations meanwhile (a timer, a hashchange event...)
        var canHang = answers.Exists(item => item.Command.Contains("/hang", StringComparison.Ordinal));
        var start = Environment.TickCount64;
        while (answers.Exists(item => !item.Answer.IsCompleted))
        {
            FuzzAssert.True(Environment.TickCount64 - start < timeout.TotalMilliseconds, "a command is not answered: " + string.Join(", ", answers.Where(item => !item.Answer.IsCompleted).Select(item => item.Command)));
            if (canHang)
            {
                await session.InvokeAsync("Page.stopLoading", default).WaitAsync(timeout).ConfigureAwait(false);
            }

            await Task.WhenAny(Task.WhenAll(answers.Select(item => item.Answer)), Task.Delay(TimeSpan.FromMilliseconds(100))).ConfigureAwait(false);
        }

        await Task.WhenAll(answers.Select(item => item.Answer)).ConfigureAwait(false);
        await session.InvokeAsync("Page.stopLoading", default).WaitAsync(timeout).ConfigureAwait(false);
        var isPending = await session.Target.Context.Engine.InvokeAsync(() =>
        {
            session.Target.StopLoading();
            return session.Target.GetFrames().Any(frame => frame.BrowsingContext!.IsNavigating || frame.IsLoading || frame.PendingLoaderId is not null);
        }).ConfigureAwait(false);
        FuzzAssert.False(isPending, "the page has a pending navigation once it stopped loading");

        static JsonElement Parse(JsonObject parameters)
        {
            using var document = JsonDocument.Parse(parameters.ToJsonString());
            return document.RootElement.Clone();
        }

        static async Task InvokeAsync(string method, string? argument, Task<JsonObject?> command)
        {
            JsonObject? result;
            try
            {
                result = await command.ConfigureAwait(false);
            }
            catch (ProtocolException)
            {
                FuzzAssert.True(method != "Page.navigate" || argument == "https://[", "the navigation to " + argument + " is an error of the protocol");
                return;
            }

            if (method == "Page.navigate" && !argument!.StartsWith("javascript:", StringComparison.Ordinal) && !argument.Contains('#', StringComparison.Ordinal))
            {
                FuzzAssert.True(result!["loaderId"] is not null, "the navigation to " + argument + " has no document");
            }
        }
    }

    /// <summary>A loader that answers from another thread: <c>/hang</c> never ends.</summary>
    private sealed class NavigationLoader : Dom.DocumentLoader
    {
        public override async ValueTask<Dom.DocumentResource?> LoadAsync(Dom.DocumentRequest request, CancellationToken cancellationToken)
        {
            var path = new Uri(request.Url).AbsolutePath;
            if (path is "/hang")
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
            }

            await Task.Yield();
            return path switch
            {
                "/no-content" => new Dom.DocumentResource("") { StatusCode = 204 },
                "/external" => new Dom.DocumentResource("") { StatusCode = 302, Headers = [new("Location", "mailto:a@example.com")] },
                "/redirect" => new Dom.DocumentResource("") { StatusCode = 302, Headers = [new("Location", "/other")] },
                "/frame" => new Dom.DocumentResource("<iframe src='/hang'></iframe><iframe src='/external'></iframe><iframe src='/other'></iframe>") { Headers = [new("Content-Type", "text/html")] },
                _ => new Dom.DocumentResource("<p id='fragment'>" + path + "</p>") { Headers = [new("Content-Type", "text/html")] },
            };
        }
    }

    /// <summary>The input is the beginning of a connection: parsing never throws, and the accepted hosts are IP addresses or <c>localhost</c>.</summary>
    [FuzzTarget("devtools-http-request")]
    [FuzzSeedSource(nameof(GetHttpSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Http(ReadOnlySpan<byte> data)
    {
        var request = ReadRequest(data.ToArray());
        if (request is null)
            return;

        FuzzAssert.True(request.Method.Length > 0 && !request.Method.Contains(' ', StringComparison.Ordinal), "the method of the request is empty or has a space");
        FuzzAssert.True(request.Target.StartsWith(request.Path, StringComparison.Ordinal) && !request.Path.Contains('?', StringComparison.Ordinal), "the path of the request is not the beginning of its target");
        var host = request.GetHeader("Host");
        if (DevToolsServer.IsAllowedHost(host) && !string.IsNullOrEmpty(host))
        {
            var name = host.StartsWith('[', StringComparison.Ordinal) ? host : host.Split(':')[0];
            FuzzAssert.True(name.StartsWith('[', StringComparison.Ordinal) || name.Equals("localhost", StringComparison.OrdinalIgnoreCase) || EndsInANumber(name), "the host " + FuzzText.Escape(host) + " is accepted but it is not an IP address");
        }
    }

    /// <summary>Whether the browsers parse the host as an IPv4 address, and never resolve it (https://url.spec.whatwg.org/#ends-in-a-number-checker): <c>127.0x0.1</c> is one.</summary>
    private static bool EndsInANumber(string host)
    {
        var last = host.Split('.')[^1];
        return last.Length > 0 && (last.All(char.IsAsciiDigit) || (last.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && last[2..].All(char.IsAsciiHexDigit)));
    }

    private static HttpRequest? ReadRequest(byte[] bytes) => ReadRequestAsync(bytes).GetAwaiter().GetResult();

    private static async Task<HttpRequest?> ReadRequestAsync(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        return await HttpRequest.ReadAsync(stream, CancellationToken.None).ConfigureAwait(false);
    }
}
