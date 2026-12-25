using System.Text.Json;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.Urls;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Dom;

/// <summary>The Reporting API (https://w3c.github.io/reporting/) and the reports of the CSP <c>report-to</c> directive.</summary>
public sealed class ReportingTests : IDisposable
{
    // A 2x3 PNG (only the header is read)
    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, 0x49, 0x48, 0x44, 0x52, 0, 0, 0, 2, 0, 0, 0, 3, 8, 6, 0, 0, 0];

    private readonly BrowsingContextScope _contexts = new();
    private readonly ScriptEngine _engine = TestScriptEngines.Create();
    private readonly List<DocumentRequest> _requests = [];

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    [Fact]
    public void StructuredFields_Dictionary()
    {
        var dictionary = StructuredFields.ParseDictionary("a=\"x\", b=?0;p=1, c=(1 2);q, a=\"y\",d")!;

        Assert.Equal(["a", "b", "c", "d"], dictionary.Select(entry => entry.Key));
        Assert.Equal("y", dictionary[0].Value.Item!.Value);
        Assert.Equal(false, dictionary[1].Value.Item!.Value);
        Assert.Equal(1L, dictionary[1].Value.Item!.GetParameter("p"));
        Assert.Equal([1L, 2L], dictionary[2].Value.InnerList!.Select(item => item.Value));
        Assert.Equal(true, dictionary[3].Value.Item!.Value);
        Assert.Null(StructuredFields.ParseDictionary("a=1,"));
        Assert.Null(StructuredFields.ParseDictionary("A=1"));
    }

    [Theory]
    [InlineData(":YWJj:", "abc")]
    [InlineData(":YWI=:", "ab")]
    [InlineData(":YWI:", "ab")]
    [InlineData(":YQ:", "a")]
    [InlineData("::", "")]
    [InlineData(": YWJj:", null)]
    [InlineData(":YW\nJj:", null)]
    [InlineData(":YWJj!:", null)]
    [InlineData(":Y:", null)]
    public void StructuredFields_ByteSequence(string input, string? expected)
    {
        // https://www.rfc-editor.org/rfc/rfc8941#name-parsing-a-byte-sequence: no whitespace, optional padding
        var item = StructuredFields.ParseItem(input);
        Assert.Equal(expected, item is null ? null : System.Text.Encoding.ASCII.GetString((byte[])item.Value));
    }

    [Fact]
    public void StructuredFields_ManyDuplicateKeys_AreParsedInLinearTime()
    {
        var keys = Enumerable.Range(0, 50_000).Select(i => "k" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        var dictionary = StructuredFields.ParseDictionary(string.Join(", ", keys.Concat(keys).Select(key => key + "=1")))!;
        Assert.Equal(keys, dictionary.Select(entry => entry.Key));

        var item = StructuredFields.ParseItem("1" + string.Concat(keys.Concat(keys).Select(key => ";" + key)))!;
        Assert.Equal(keys, item.Parameters.Select(parameter => parameter.Key));
    }

    [Fact]
    public void NetworkErrorLogging_ReportsTheRequestsOfAnOriginWithAPolicy()
    {
        #region WebPlatform_NetworkErrorLogging
        // Network Error Logging is disabled by default: give the browsing contexts a cache of the NEL policies
        var networkErrorLogging = new NetworkErrorLoggingCache();
        var options = new BrowsingContextOptions { NetworkErrorLogging = networkErrorLogging };
        #endregion

        Assert.Same(networkErrorLogging, options.NetworkErrorLogging);
        Load("<img src='/image.png'><img src='/missing.png'>", [
            new("NEL", """{"report_to": "nel", "max_age": 86400, "success_fraction": 1.0}"""),
            new("Reporting-Endpoints", "nel=\"/reports\""),
        ], networkErrorLogging);

        var reports = _requests
            .Where(request => request.Url == "https://example.com/reports" && request.Method == "POST")
            .SelectMany(request => JsonDocument.Parse(request.Body!.Value).RootElement.EnumerateArray().Select(report => report.Clone()))
            .ToList();
        Assert.All(reports, report => Assert.Equal("network-error", report.GetProperty("type").GetString()));
        var urls = reports.Select(report => report.GetProperty("url").GetString()).ToList();
        Assert.Contains("https://example.com/", urls);
        Assert.Contains("https://example.com/image.png", urls);
        var image = reports.First(report => report.GetProperty("url").GetString() == "https://example.com/image.png").GetProperty("body");
        Assert.Equal("ok", image.GetProperty("type").GetString());
        Assert.Equal("application", image.GetProperty("phase").GetString());
        Assert.Equal(200, image.GetProperty("status_code").GetInt32());
        Assert.Equal(1.0, image.GetProperty("sampling_fraction").GetDouble());
        Assert.Equal(1, NetworkErrorLoggingPolicyHeader.Parse("""{"max_age": 0}""")!.FailureFraction);
        Assert.Null(NetworkErrorLoggingPolicyHeader.Parse("""{"max_age": 60}"""));

        // (a lone surrogate, which no bytes give, is not JSON)
        Assert.Null(NetworkErrorLoggingPolicyHeader.Parse("{\"report_to\": \"\uDC9F\", \"max_age\": 60}"));

        // (an escaped lone surrogate in a member name or a string)
        Assert.Null(NetworkErrorLoggingPolicyHeader.Parse("""{"report_to": "nel", "max_ag\udddd": 9}"""));
        Assert.Null(NetworkErrorLoggingPolicyHeader.Parse("""{"report_to": "\udddd", "max_age": 9}"""));
    }

    [Fact]
    public void NetworkErrorLogging_ReportsTheElapsedTimeOfTheRequest()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Load("<img src='/image.png'>", [
            new("NEL", """{"report_to": "nel", "max_age": 86400, "success_fraction": 1.0}"""),
            new("Reporting-Endpoints", "nel=\"/reports\""),
        ], new NetworkErrorLoggingCache(), clock, onRequest: request =>
        {
            if (request.Url == "https://example.com/image.png")
            {
                clock.Advance(TimeSpan.FromMilliseconds(250));
            }
        });

        var report = _requests
            .Where(request => request.Url == "https://example.com/reports" && request.Method == "POST")
            .SelectMany(request => JsonDocument.Parse(request.Body!.Value).RootElement.EnumerateArray().Select(report => report.Clone()))
            .First(report => report.GetProperty("url").GetString() == "https://example.com/image.png");
        Assert.Equal(250, report.GetProperty("body").GetProperty("elapsed_time").GetDouble());
    }

    [Theory]
    [InlineData("9223372036854775807")]
    [InlineData("315360000000")]
    public void NetworkErrorLogging_AHugeMaxAgeIsClamped(string maxAge)
    {
        var networkErrorLogging = new NetworkErrorLoggingCache();
        Load("<img src='/image.png'>", [
            new("NEL", "{\"report_to\": \"nel\", \"max_age\": " + maxAge + ", \"success_fraction\": 1.0}"),
            new("Reporting-Endpoints", "nel=\"/reports\""),
        ], networkErrorLogging);

        Assert.Contains(_requests, request => request.Url == "https://example.com/reports" && request.Method == "POST");
        Assert.Equal(1, networkErrorLogging.GetPolicyCount(DateTimeOffset.UtcNow.AddYears(5)));
    }

    [Fact]
    public void NetworkErrorLogging_TheNumberOfPoliciesIsLimited()
    {
        var cache = new NetworkErrorLoggingCache();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        void AddPolicy(string host, int maxAge = 86400, string extra = "")
            => cache.ProcessResponse(Url($"https://{host}/"), [new("NEL", $$"""{"report_to": "nel", "max_age": {{maxAge}}{{extra}}}"""), new("Reporting-Endpoints", "nel=\"/reports\"")], now);

        AddPolicy("example.com", extra: ", \"include_subdomains\": true");
        AddPolicy("short.example", maxAge: 60);
        for (var i = 2; i < 1000; i++)
        {
            AddPolicy($"a{i}.test");
        }

        Assert.Equal(1000, cache.GetPolicyCount(now));
        now = now.AddMinutes(2);

        // The expired policies are evicted first, then the least recently used ones
        AddPolicy("b1.test");
        Assert.Equal(1000, cache.GetPolicyCount(now));
        Assert.Equal("https://example.com", cache.ChoosePolicy(Url("https://a.b.example.com/"), now)?.Policy.Origin);
        AddPolicy("b2.test");
        Assert.Equal(1000, cache.GetPolicyCount(now));
        Assert.NotNull(cache.ChoosePolicy(Url("https://example.com/"), now));
        Assert.Null(cache.ChoosePolicy(Url("https://a2.test/"), now));
        Assert.NotNull(cache.ChoosePolicy(Url("https://a3.test/"), now));
        Assert.NotNull(cache.ChoosePolicy(Url("https://b2.test/"), now));
    }

    [Fact]
    public void NetworkErrorLogging_IsDisabledByDefault()
    {
        Load("<img src='/image.png'>", [
            new("NEL", """{"report_to": "nel", "max_age": 86400, "success_fraction": 1.0}"""),
            new("Reporting-Endpoints", "nel=\"/reports\""),
        ]);

        Assert.DoesNotContain(_requests, request => request.Url == "https://example.com/reports");
    }

    [Theory]
    [InlineData("blocked-destinations=(script)", "inline", "Script", "")]
    [InlineData("blocked-destinations=(script style), sources=(inline), endpoints=(a b)", "inline", "Script Style", "a b")]
    [InlineData("blocked-destinations=script", "inline", "", "")]
    [InlineData("blocked-destinations=(\"script\")", "inline", "", "")]
    [InlineData("blocked-destinations=(script", "inline", "", "")]
    [InlineData("blocked-destinations=(script), sources=(telepathy)", "", "Script", "")]
    [InlineData("", "inline", "", "")]
    public void IntegrityPolicy_Parse(string value, string sources, string blockedDestinations, string endpoints)
    {
        var policy = IntegrityPolicy.Parse(value);

        Assert.Equal(sources, string.Join(' ', policy.Sources));
        Assert.Equal(blockedDestinations, string.Join(' ', policy.BlockedDestinations));
        Assert.Equal(endpoints, string.Join(' ', policy.Endpoints));
        Assert.Equal(sources.Length > 0 && blockedDestinations.Contains("Script", StringComparison.Ordinal), policy.Applies(RequestDestination.Script));
    }

    [Fact]
    public void IntegrityPolicy_BlocksTheScriptsWithoutIntegrityMetadataAndReportsThem()
    {
        var hash = "sha256-" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("document.title += ' b'"u8));
        var document = Load($$"""
            <script>
            document.title = 'start';
            new ReportingObserver(reports => {
              for (const report of reports)
                document.body.dataset.reports = (document.body.dataset.reports ?? '') + report.type + ' ' + report.body.blockedURL + ' ' + report.body.destination + ' ' + report.body.reportOnly + ';';
            }).observe();
            </script>
            <script src="/a.js"></script>
            <script src="/b.js" integrity="{{hash}}" crossorigin="anonymous"></script>
            <script src="/c.js" integrity="{{hash}}"></script>
            """, [new("Integrity-Policy", "blocked-destinations=(script), endpoints=(integrity)"), new("Integrity-Policy-Report-Only", "blocked-destinations=(style), endpoints=(integrity)"), new("Reporting-Endpoints", "integrity=\"/reports\"")]);

        // The scripts without integrity metadata, or that are not CORS requests, are blocked
        Assert.Equal("start b", document.Title);
        Assert.Equal("integrity-violation https://example.com/a.js script false;integrity-violation https://example.com/c.js script false;", document.Body!.GetAttribute("data-reports"));
    }

    [Fact]
    public void IntegrityPolicy_ReportsTheUrlOfTheRequestNotTheTargetOfItsRedirect()
    {
        var document = Load("""
            <script>
            new ReportingObserver(reports => {
              for (const report of reports)
                document.body.dataset.reports = (document.body.dataset.reports ?? '') + report.body.blockedURL + ';';
            }).observe();
            </script>
            <script src="/redirect.js"></script>
            """, [new("Integrity-Policy-Report-Only", "blocked-destinations=(script), endpoints=(integrity)"), new("Reporting-Endpoints", "integrity=\"/reports\"")]);

        Assert.Equal("target", document.Title);
        var reports = document.Body!.GetAttribute("data-reports")!.Split(';', StringSplitOptions.RemoveEmptyEntries);
        Assert.NotEmpty(reports);
        Assert.All(reports, url => Assert.Equal("https://example.com/redirect.js", url));
    }

    [Fact]
    public void IntegrityPolicy_IsInheritedWithThePolicyContainer()
    {
        var hash = "sha256-" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("document.title += ' b'"u8));
        Load($$"""
            <iframe srcdoc="<script src='/a.js'></script><script src='/b.js' integrity='{{hash}}' crossorigin='anonymous'></script>"></iframe>
            <iframe id="blank"></iframe>
            <script>
            const script = blank.contentDocument.createElement('script');
            script.src = '/c.js';
            blank.contentDocument.body.appendChild(script);
            </script>
            """, [new("Integrity-Policy", "blocked-destinations=(script)")]);

        // The srcdoc document and the initial about:blank document inherit the integrity policy of their parent
        Assert.Equal(["https://example.com/b.js"], _requests.Where(request => request.Url.EndsWith(".js", StringComparison.Ordinal)).Select(request => request.Url));
    }

    [Theory]
    [InlineData("(response-origin)", "https://example.com", false, false, null)]
    [InlineData("(response-origin \"https://*.cdn.example/*\");redirects=allow;webrtc=allow;report-to=endpoint", "https://example.com https://*.cdn.example/*", true, true, "endpoint")]
    [InlineData("(\"relative/path\" 1 token \"https://a.example\" \"https://[\")", "https://a.example", false, false, null)]
    [InlineData("()", "", false, false, null)]
    [InlineData("(\"https://a.example\");redirects=\"allow\";report-to=\"endpoint\"", "https://a.example", false, false, null)]
    [InlineData("(\"https://a.example\");redirects=unknown;webrtc=block", "https://a.example", true, false, null)]
    [InlineData("(\"https://a.example\"), (\"https://b.example\")", "https://a.example", false, false, null)]
    public void ConnectionAllowlist_Parse(string value, string patterns, bool allowRedirects, bool allowWebRtc, string? endpoint)
    {
        var allowlist = ConnectionAllowlist.Parse(value, Url("https://example.com/page"), ConnectionAllowlistDisposition.Enforce)!;

        Assert.Equal(patterns, string.Join(' ', allowlist.SerializedPatterns));
        Assert.Equal(allowRedirects, allowlist.AllowRedirects);
        Assert.Equal(allowWebRtc, allowlist.AllowWebRtc);
        Assert.Equal(endpoint, allowlist.ReportingEndpoint);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\"https://a.example\"")]
    [InlineData("(\"https://a.example\"")]
    [InlineData("(\"https://a.example\")\nX-Injected: evil")]
    public void ConnectionAllowlist_Parse_Invalid(string value)
    {
        Assert.Null(ConnectionAllowlist.Parse(value, Url("https://example.com/"), ConnectionAllowlistDisposition.Enforce));
    }

    [Theory]
    [InlineData("https://example.com/data", true)]
    [InlineData("https://example.com:8443/data", false)]
    [InlineData("http://example.com/data", false)]
    [InlineData("https://www.cdn.example/a.js", true)]
    [InlineData("https://cdn.example/a.js", false)]
    [InlineData("data:text/plain,a", true)]
    [InlineData("blob:https://other.example/1", true)]
    [InlineData("about:blank", true)]
    public void ConnectionAllowlist_Matches(string url, bool expected)
    {
        var allowlist = ConnectionAllowlist.Parse("(response-origin \"https://*.cdn.example/*\")", Url("https://example.com/page"), ConnectionAllowlistDisposition.Enforce)!;

        Assert.Equal(expected, allowlist.Matches(Url(url)));
    }

    [Fact]
    public void ConnectionAllowlist_BlocksTheConnectionsAndReportsThem()
    {
        var document = Load("""
            <script>
            document.title = 'start';
            new ReportingObserver(reports => {
              for (const report of reports)
                document.body.dataset.reports = (document.body.dataset.reports ?? '') + report.type + ' ' + report.body.connection + ' ' + report.body.disposition + ' ' + report.body.allowlist.join(',') + ' ' + report.body.url + ';';
            }).observe();
            </script>
            <script src="/a.js"></script>
            <script src="https://other.example/b.js"></script>
            <script src="https://cdn.example/c.js"></script>
            """, [new("Connection-Allowlist", "(response-origin \"https://cdn.example/*\");report-to=allowlist"), new("Connection-Allowlist-Report-Only", "(response-origin);report-to=allowlist"), new("Reporting-Endpoints", "allowlist=\"/reports\"")]);

        // The script of another origin is blocked, the script of the CDN is only reported by the report-only allowlist
        Assert.Equal("start a c", document.Title);
        Assert.Equal(
            "connection-allowlist https://other.example/b.js enforce https://example.com,https://cdn.example/* https://example.com/;connection-allowlist https://cdn.example/c.js report https://example.com https://example.com/;",
            document.Body!.GetAttribute("data-reports"));
    }

    [Theory]
    [InlineData("(response-origin \"https://other.example\")", "start")]
    [InlineData("(response-origin \"https://other.example\");redirects=allow", "start target")]
    public void ConnectionAllowlist_BlocksTheRedirects(string allowlist, string title)
    {
        var document = Load("""
            <script>
            document.title = 'start';
            new ReportingObserver(reports => {
              for (const report of reports)
                document.body.dataset.reports = (document.body.dataset.reports ?? '') + report.body.connection + ';';
            }).observe();
            </script>
            <script src="/redirect.js"></script>
            """, [new("Connection-Allowlist", allowlist + ";report-to=allowlist"), new("Reporting-Endpoints", "allowlist=\"/reports\"")]);

        // By default, a redirect is blocked even when its target is allowed; the report has the URL of the request
        Assert.Equal(title, document.Title);
        Assert.Equal(title == "start" ? "https://example.com/redirect.js;" : null, document.Body!.GetAttribute("data-reports"));
    }

    [Fact]
    public void ConnectionAllowlist_IsInheritedWithThePolicyContainer()
    {
        Load("""
            <iframe srcdoc="<script src='https://other.example/a.js'></script><script src='/b.js'></script>"></iframe>
            <iframe id="blank"></iframe>
            <script>
            const script = blank.contentDocument.createElement('script');
            script.src = 'https://other.example/c.js';
            blank.contentDocument.body.appendChild(script);
            </script>
            """, [new("Connection-Allowlist", "(response-origin)")]);

        // The srcdoc document and the initial about:blank document inherit the allowlist of their parent
        Assert.Equal(["https://example.com/b.js"], _requests.Where(request => request.Url.EndsWith(".js", StringComparison.Ordinal)).Select(request => request.Url));
    }

    [Theory]
    [InlineData("(response-origin)", "(response-origin)", true)]
    [InlineData("(response-origin)", "(\"https://other.example\")", false)]
    [InlineData("(response-origin);redirects=block", "(response-origin);redirects=allow", true)]
    [InlineData("(response-origin);redirects=allow", "(response-origin)", false)]
    [InlineData("(response-origin \"https://other.example\")", "(response-origin)", false)]
    [InlineData("", "(response-origin)", false)]
    [InlineData("not a list", "(response-origin)", false)]
    [InlineData("(response-origin)", null, true)]
    [InlineData("(response-origin)", "not a list", true)]
    public void ConnectionAllowlist_IsValidAttributeValue(string value, string? parentRequired, bool expected)
    {
        Assert.Equal(expected, ConnectionAllowlist.IsValidAttributeValue(value, parentRequired));
    }

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData("(response-origin)", null, null, true)]
    [InlineData("(response-origin)", "*", null, false)]
    [InlineData("(response-origin)", "https://parent.example", null, false)]
    [InlineData("(response-origin)", "https://other.example", null, true)]
    [InlineData("(response-origin)", null, "(response-origin)", false)]
    [InlineData("(response-origin \"https://cdn.example\")", null, "(\"https://cdn.example\")", false)]
    [InlineData("(response-origin)", null, "(response-origin \"https://extra.example\")", true)]
    [InlineData("(response-origin)", null, "(response-origin);redirects=allow", true)]
    [InlineData("not a list", null, null, false)]
    public void ConnectionAllowlist_ShouldBlockByEmbeddedEnforcement(string? requirement, string? allowFrom, string? allowlist, bool expected)
    {
        var headers = new List<KeyValuePair<string, string>>();
        if (allowFrom is not null)
        {
            headers.Add(new("Allow-Connection-Allowlist-From", allowFrom));
        }

        if (allowlist is not null)
        {
            headers.Add(new("Connection-Allowlist", allowlist));
        }

        Assert.Equal(expected, ConnectionAllowlist.ShouldBlockByEmbeddedEnforcement(requirement, headers, Url("https://child.example/"), "https://parent.example"));
    }

    [Fact]
    public void ConnectionAllowlist_ApplyRequired()
    {
        var responseUrl = Url("https://child.example/");
        var own = ConnectionAllowlist.FromHeaders([new("Connection-Allowlist", "(response-origin \"https://cdn.example\")")], responseUrl);

        // The required allowlist is enforced when no enforced allowlist of the response satisfies it
        Assert.Same(own, ConnectionAllowlist.ApplyRequired(own, requirement: null, responseUrl));
        Assert.Same(own, ConnectionAllowlist.ApplyRequired(own, "(response-origin \"https://cdn.example\" \"https://api.example\")", responseUrl));
        var applied = ConnectionAllowlist.ApplyRequired(own, "(response-origin)", responseUrl);
        Assert.Equal(["https://child.example https://cdn.example", "https://child.example"], applied.Select(allowlist => string.Join(' ', allowlist.SerializedPatterns)));
    }

    [Fact]
    public void ConnectionAllowlist_IsBlocked_IgnoresTheReportOnlyAllowlists()
    {
        var allowlists = ConnectionAllowlist.FromHeaders([new("Connection-Allowlist-Report-Only", "()")], Url("https://example.com/"));

        Assert.False(ConnectionAllowlist.IsBlocked(allowlists, Url("https://other.example/")));
        Assert.True(ConnectionAllowlist.IsBlocked(ConnectionAllowlist.FromHeaders([new("Connection-Allowlist", "()")], Url("https://example.com/")), Url("https://other.example/")));
    }

    [Fact]
    public void Endpoints_ReportingEndpointsHeader()
    {
        var endpoints = ReportingEndpoint.Process(
            [new("Reporting-Endpoints", "a=\"/reports\", b=\"http://insecure.example/\", c=token, d=\"http://127.0.0.1/r\", a=\"https://other.example/r\"")],
            Url("https://example.com/page"))!;

        // The last value of a key is used, the URLs are resolved against the URL of the response, the URLs that are not
        // potentially trustworthy and the members that are not strings are ignored
        Assert.Equal(["a https://other.example/r", "d http://127.0.0.1/r"], endpoints.Select(endpoint => endpoint.Name + " " + endpoint.Url.Serialize()));
    }

    [Fact]
    public void Endpoints_InsecureResponse_HasNoEndpoint()
    {
        Assert.Null(ReportingEndpoint.Process([new("Reporting-Endpoints", "a=\"https://example.com/\"")], Url("http://example.com/")));
    }

    [Fact]
    public void Endpoints_ReportToHeader_IsUsedWithoutReportingEndpoints()
    {
        var reportTo = new KeyValuePair<string, string>("Report-To", """{ "group": "g", "max_age": 10, "endpoints": [{ "url": "http://insecure.example/" }, { "url": "/r1" }, { "url": "/r2" }] }, { "max_age": 10, "endpoints": [{ "url": "https://other.example/" }] }""");

        var endpoints = ReportingEndpoint.Process([reportTo], Url("https://example.com/page"))!;
        Assert.Equal(["g https://example.com/r1", "default https://other.example/"], endpoints.Select(endpoint => endpoint.Name + " " + endpoint.Url.Serialize()));

        endpoints = ReportingEndpoint.Process([reportTo, new("Reporting-Endpoints", "x=\"/x\"")], Url("https://example.com/page"))!;
        Assert.Equal(["x https://example.com/x"], endpoints.Select(endpoint => endpoint.Name + " " + endpoint.Url.Serialize()));
    }

    [Fact]
    public void Endpoints_ReportToHeader_LoneSurrogates()
    {
        // JSON.parse() accepts the escapes of lone surrogates, in the names of the members and in the strings
        var endpoints = ReportingEndpoint.Process(
            [new("Report-To", """{ "en\uD800points": 1, "group": "g", "endpoints": [{ "u\uDC00rl": 1, "url": "/r" }] }, { "group": "\uD800", "endpoints": [{ "url": "/\uD800" }] }""")],
            Url("https://example.com/page"))!;
        Assert.Equal(["g https://example.com/r", "\uFFFD https://example.com/%EF%BF%BD"], endpoints.Select(endpoint => endpoint.Name + " " + endpoint.Url.Serialize()));
    }

    [Fact]
    public void ReportTo_ObserverReceivesTheCspViolationReport()
    {
        var document = Load("""
            <script>
            new ReportingObserver((reports, observer) => {
              const report = reports[0];
              document.title = [reports.length, observer instanceof ReportingObserver, report.type, report.url, JSON.stringify(report.body)].join("|");
            }).observe();
            </script>
            <img src="https://other.example/a.png#fragment">
            """, [new("Content-Security-Policy", "img-src 'self'; report-to csp"), new("Reporting-Endpoints", "csp=\"/reports\"")]);

        Assert.Equal("""1|true|csp-violation|https://example.com/|{"blockedURL":"https://other.example/a.png","columnNumber":null,"disposition":"enforce","documentURL":"https://example.com/","effectiveDirective":"img-src","lineNumber":null,"originalPolicy":"img-src 'self'; report-to csp","referrer":"","sample":"","sourceFile":null,"statusCode":200}""", document.Title);
    }

    [Fact]
    public void ReportTo_TheUrlOfTheReportOfASrcdocDocumentIsNotStripped()
    {
        // The report has the URL of the document (https://w3c.github.io/reporting/#generate-a-report), while the body of a
        // csp-violation report strips the URLs that are not HTTP(S) URLs to their scheme
        var document = Load("""
            <iframe srcdoc="<script>new ReportingObserver(reports => parent.document.title = [reports[0].type, reports[0].url, reports[0].body.documentURL].join('|')).observe();</script><img src='https://other.example/a.png#fragment'>"></iframe>
            """, [new("Content-Security-Policy", "img-src 'self'; report-to csp")]);

        Assert.Equal("csp-violation|about:srcdoc|about", document.Title);
    }

    [Fact]
    public void ReportTo_DeliversTheReportsToTheEndpoint()
    {
        Load("""<img src="https://other.example/a.png"><img src="https://other.example/b.png">""", [new("Content-Security-Policy", "img-src 'self'; report-to csp csp2; report-uri /report-uri"), new("Reporting-Endpoints", "csp=\"/reports\", csp2=\"/reports2\"")]);

        // The reports of a task are sent together, report-uri is ignored, and the second token of report-to is ignored
        var request = Assert.Single(_requests, r => r.Destination == RequestDestination.Report);
        Assert.Equal("https://example.com/reports", request.Url);
        Assert.Equal("POST", request.Method);
        Assert.Equal("application/reports+json", request.BodyContentType);
        Assert.True(request.IncludeCredentials);
        using var json = JsonDocument.Parse(request.Body!.Value);
        var reports = json.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, reports.Count);
        Assert.Equal(["age", "type", "url", "user_agent", "body"], reports[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal("csp-violation", reports[0].GetProperty("type").GetString());
        Assert.Equal("https://example.com/", reports[0].GetProperty("url").GetString());
        Assert.Equal(Navigator.DefaultUserAgent, reports[0].GetProperty("user_agent").GetString());
        Assert.Equal("https://other.example/a.png", reports[0].GetProperty("body").GetProperty("blockedURL").GetString());
        Assert.Equal("https://other.example/b.png", reports[1].GetProperty("body").GetProperty("blockedURL").GetString());
    }

    [Fact]
    public void ReportTo_UnknownEndpoint_IsObservedButNotSent()
    {
        var document = Load("""
            <script>new ReportingObserver(reports => document.title = reports[0].type).observe();</script>
            <img src="https://other.example/a.png">
            """, [new("Content-Security-Policy", "img-src 'self'; report-to unknown"), new("Reporting-Endpoints", "csp=\"/reports\"")]);

        Assert.Equal("csp-violation", document.Title);
        Assert.DoesNotContain(_requests, r => r.Destination == RequestDestination.Report);
    }

    [Fact]
    public void ReportTo_AllowedInMeta()
    {
        Load("""<meta http-equiv="Content-Security-Policy" content="img-src 'self'; report-to csp"><img src="https://other.example/a.png">""", [new("Reporting-Endpoints", "csp=\"/reports\"")]);
        Assert.Single(_requests, r => r.Destination == RequestDestination.Report);
    }

    [Fact]
    public void Observer_BufferedTypesAndTakeRecords()
    {
        var document = Load("""<img src="https://other.example/a.png">""", [new("Content-Security-Policy", "img-src 'self'; report-to csp")]);
        var window = document.RelevantWindow!;
        window.GenerateAndQueueReport(new TestReportBody("1"), "test", "default");

        RunScript(document, """
            const describe = reports => reports.map(r => r.type === "test" ? r.body.message : r.type).join(",");
            new ReportingObserver(reports => document.title += "typed:" + describe(reports) + ";", { types: ["test"], buffered: true }).observe();
            new ReportingObserver(reports => document.title += "all:" + describe(reports) + ";", { buffered: true }).observe();
            globalThis.taken = new ReportingObserver(() => document.title += "never;");
            taken.observe();
            """);
        _contexts.EventLoop.RunUntilIdle();

        // The observer whose queue is emptied by takeRecords() is not invoked, and a disconnected observer gets no report
        window.GenerateAndQueueReport(new TestReportBody("2"), "test", "default");
        RunScript(document, """
            document.title += "taken:" + taken.takeRecords().map(r => r.body.message).join(",") + ";";
            taken.disconnect();
            """);
        window.GenerateAndQueueReport(new TestReportBody("3"), "test", "default");
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("typed:1;all:csp-violation,1;taken:2;typed:2,3;all:2,3;", document.Title);
    }

    [Fact]
    public void ReportBuffer_KeepsTheLast100ReportsOfEachType()
    {
        var document = Load("<p>", []);
        var window = document.RelevantWindow!;
        for (var i = 0; i < 110; i++)
        {
            window.GenerateAndQueueReport(new TestReportBody(i.ToString(System.Globalization.CultureInfo.InvariantCulture)), "test", "default");
        }

        var buffer = window.GetReportBuffer();
        Assert.Equal(100, buffer.Length);
        Assert.Equal("10", ((TestReportBody)buffer[0].Body!).Message);
    }

    [Fact]
    public void Deprecation_SynchronousXhr_IsReportedOncePerDocument()
    {
        var document = Load("""
            <script>
            new ReportingObserver(reports => {
              for (const report of reports)
                document.title += [report.type, report.body.id, report.body.anticipatedRemoval, report.body.message.startsWith("Synchronous XMLHttpRequest"), report.body.sourceFile, typeof report.body.lineNumber].join("|") + ";";
            }).observe();
            for (let i = 0; i < 2; i++) {
              const xhr = new XMLHttpRequest();
              xhr.open("GET", "/data", false);
              xhr.send();
            }
            new XMLHttpRequest().open("GET", "/data");
            </script>
            """, [new("Reporting-Endpoints", "default=\"/reports\"")]);

        Assert.Equal("deprecation|XMLHttpRequestSynchronousInNonWorkerOutsideBeforeUnload||true|https://example.com/|number;", document.Title);

        // The report is sent to the default endpoint
        var request = Assert.Single(_requests, r => r.Destination == RequestDestination.Report);
        Assert.Equal("https://example.com/reports", request.Url);
        using var json = JsonDocument.Parse(request.Body!.Value);
        var report = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("deprecation", report.GetProperty("type").GetString());
        Assert.Equal("XMLHttpRequestSynchronousInNonWorkerOutsideBeforeUnload", report.GetProperty("body").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, report.GetProperty("body").GetProperty("anticipatedRemoval").ValueKind);
        Assert.Equal(JsonValueKind.Number, report.GetProperty("body").GetProperty("lineNumber").ValueKind);
    }

    [Fact]
    public void Deprecation_IsReportedOncePerDocumentOfAReusedWindow()
    {
        var document = Load("""
            <iframe id="frame"></iframe>
            <script>
            // The initial about:blank document of the frame sends a synchronous request, then the frame navigates to a
            // same-origin page, which reuses its window
            const xhr = new frame.contentWindow.XMLHttpRequest();
            xhr.open("GET", "/data", false);
            globalThis.initialWindow = frame.contentWindow;
            frame.src = "/frame.html";
            </script>
            """, []);

        Assert.Equal("reused:true;deprecation;", document.Title);
    }

    [Fact]
    public void Intervention_PreventDefaultInADefaultPassiveListener_IsReported()
    {
        var document = Load("""
            <div id="target"></div>
            <script>
            new ReportingObserver(reports => {
              for (const report of reports)
                document.title += report.type + "|" + report.body.id + "|" + (report.body.sourceFile !== null) + ";";
            }).observe();
            const results = [];
            // Passive because the window treats the wheel listeners as passive: an intervention
            addEventListener("wheel", e => { e.preventDefault(); results.push("window:" + e.defaultPrevented); }, { once: true });
            dispatchEvent(new WheelEvent("wheel", { cancelable: true }));
            // Passive because of the option of the listener, or not passive: no intervention
            target.addEventListener("wheel", e => { e.preventDefault(); results.push("passive:" + e.defaultPrevented); }, { passive: true, once: true });
            target.dispatchEvent(new WheelEvent("wheel", { cancelable: true }));
            document.body.addEventListener("touchstart", e => { e.preventDefault(); results.push("active:" + e.defaultPrevented); }, { passive: false });
            document.body.dispatchEvent(new Event("touchstart", { cancelable: true }));
            // An event that is not cancelable: no intervention
            addEventListener("touchmove", e => e.preventDefault());
            dispatchEvent(new Event("touchmove"));
            document.body.dataset.results = results.join(",");
            </script>
            """, []);

        Assert.Equal("window:false,passive:false,active:true", document.Body!.GetAttribute("data-results"));
        Assert.Equal("intervention|PreventDefaultPassive|true;", document.Title);
        Assert.DoesNotContain(_requests, r => r.Destination == RequestDestination.Report);
    }

    [Fact]
    public void Intervention_ReportBody_Json()
    {
        var document = Load("<p>", []);
        document.RelevantWindow!.ReportIntervention("Id", "Message");
        _contexts.EventLoop.RunUntilIdle();

        var report = Assert.Single(document.RelevantWindow!.GetReportBuffer());
        Assert.Equal("intervention", report.Type);
        Assert.Equal("""{"id":"Id","message":"Message","sourceFile":null,"lineNumber":null,"columnNumber":null}""", report.Body!.ToJson());
        Assert.Equal("""{"id":"Id","anticipatedRemoval":"2027-01-02T03:04:05.000Z","message":"Message","sourceFile":null,"lineNumber":null,"columnNumber":null}""", new DeprecationReportBody { Id = "Id", Message = "Message", AnticipatedRemoval = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc) }.ToJson());
    }

    [Fact]
    public void CspHash_ReportsTheHashOfTheScripts()
    {
        var document = Load("""
            <script>new ReportingObserver(() => document.title += "observed;").observe();</script>
            <script src="/a.js"></script>
            """, [new("Content-Security-Policy", "script-src 'self' 'unsafe-inline' 'report-sha256'; report-to hashes"), new("Reporting-Endpoints", "hashes=\"/reports\"")]);
        _contexts.EventLoop.RunUntilIdle();

        // The csp-hash reports are not visible to the observers
        Assert.Equal("a", document.Title);
        var request = Assert.Single(_requests, r => r.Destination == RequestDestination.Report);
        using var json = JsonDocument.Parse(request.Body!.Value);
        var report = Assert.Single(json.RootElement.EnumerateArray());
        Assert.Equal("csp-hash", report.GetProperty("type").GetString());
        var body = report.GetProperty("body");
        Assert.Equal("https://example.com/", body.GetProperty("documentURL").GetString());
        Assert.Equal("https://example.com/a.js", body.GetProperty("subresourceURL").GetString());
        var expectedHash = "sha256-" + Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData("document.title += ' a'"u8));
        Assert.Equal(expectedHash, body.GetProperty("hash").GetString());
        Assert.Equal("script", body.GetProperty("destination").GetString());
        Assert.Equal("subresource", body.GetProperty("type").GetString());
    }

    [Fact]
    public void EmbedderPolicy_CorpViolation_IsReported()
    {
        var document = Load("""
            <script>
            new ReportingObserver(reports => document.title += reports.map(r => r.type + " " + JSON.stringify(r.body)).join(";")).observe();
            fetch("https://other.example/data", { mode: "no-cors" }).catch(() => document.title += "blocked;");
            </script>
            """, [new("Cross-Origin-Embedder-Policy", "require-corp; report-to=\"coep\""), new("Cross-Origin-Embedder-Policy-Report-Only", "require-corp"), new("Reporting-Endpoints", "coep=\"/reports\"")]);
        _contexts.EventLoop.RunUntilIdle();

        Assert.Equal("""blocked;coep {"type":"corp","blockedURL":"https://other.example/data","destination":"","disposition":"reporting"};coep {"type":"corp","blockedURL":"https://other.example/data","destination":"","disposition":"enforce"}""", document.Title);

        // Only the enforced policy names an endpoint
        var request = Assert.Single(_requests, r => r.Destination == RequestDestination.Report);
        using var json = JsonDocument.Parse(request.Body!.Value);
        Assert.Equal("enforce", Assert.Single(json.RootElement.EnumerateArray()).GetProperty("body").GetProperty("disposition").GetString());
    }

    /// <summary>The page of a frame that reports to the title of its parent whether its window is reused and the reports of its synchronous request.</summary>
    private const string FrameHtml = """
        <script>
        parent.document.title += "reused:" + (window === parent.initialWindow) + ";";
        new ReportingObserver(reports => {
          for (const report of reports)
            parent.document.title += report.type + ";";
        }).observe();
        const xhr = new XMLHttpRequest();
        xhr.open("GET", "/data", false);
        </script>
        """;

    private static UrlRecord Url(string url) => UrlParser.Parse(url, baseUrl: null)!;

    private static void RunScript(Document document, string code)
    {
        var script = document.CreateElement("script");
        script.TextContent = code;
        document.Body!.AppendChild(script);
    }

    private Document Load(string html, IReadOnlyList<KeyValuePair<string, string>> headers, NetworkErrorLoggingCache? networkErrorLogging = null, TimeProvider? timeProvider = null, Action<DocumentRequest>? onRequest = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, DocumentLoader = new Loader(this, html, headers, onRequest), NetworkErrorLogging = networkErrorLogging, TimeProvider = timeProvider ?? TimeProvider.System });
        context.Navigate("https://example.com/");
        _contexts.EventLoop.RunUntilIdle();
        return context.Document;
    }

    /// <summary>Serves the document for the navigation, a PNG for the .png URLs, a script that appends its name to the title for the .js URLs, and accepts the reports.</summary>
    private sealed class Loader(ReportingTests test, string html, IReadOnlyList<KeyValuePair<string, string>> headers, Action<DocumentRequest>? onRequest) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            test._requests.Add(request);
            onRequest?.Invoke(request);
            var path = request.Url.Split('?')[0];
            var name = path[(path.LastIndexOf('/', StringComparison.Ordinal) + 1)..];
            DocumentResource resource = request.Destination switch
            {
                _ when path.EndsWith("/frame.html", StringComparison.Ordinal) => new DocumentResource(FrameHtml) { Headers = [new("Content-Type", "text/html")] },
                RequestDestination.Document => new DocumentResource(html) { Headers = [new("Content-Type", "text/html"), .. headers] },
                _ when path.EndsWith("/redirect.js", StringComparison.Ordinal) => new DocumentResource("") { StatusCode = 302, Headers = [new("Location", "https://other.example/target.js?secret")] },
                _ when path.EndsWith(".png", StringComparison.Ordinal) => DocumentResource.Create(Png, "image/png"),
                _ when path.EndsWith(".js", StringComparison.Ordinal) => DocumentResource.Create($"document.title += ' {name[..^3]}'", "text/javascript"),
                _ => DocumentResource.Create("data", "text/plain"),
            };

            return ValueTask.FromResult<DocumentResource?>(resource);
        }
    }
}
