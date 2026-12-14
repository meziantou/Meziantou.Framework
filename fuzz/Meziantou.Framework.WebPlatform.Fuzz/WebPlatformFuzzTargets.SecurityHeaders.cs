using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The security response headers: Content Security Policy (https://w3c.github.io/webappsec-csp/) and its Trusted Types
// directives, the sandboxing directives (https://html.spec.whatwg.org/multipage/browsers.html#parse-a-sandboxing-directive),
// Referrer Policy (https://w3c.github.io/webappsec-referrer-policy/), and the Cross-Origin-Opener-Policy,
// Cross-Origin-Embedder-Policy and Cross-Origin-Resource-Policy headers
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The modes of <see cref="SecurityHeaders"/>, selected by the first byte of the input.</summary>
    private enum SecurityHeaderMode
    {
        ReferrerPolicyHeader,
        ReferrerPolicyMeta,
        SandboxAttribute,
        OpenerPolicy,
        EmbedderPolicy,
        ResourcePolicy,
    }

    /// <summary>The tokens of the CSP target: the directive names, the source expressions, the keywords and the separators (a property: see <see cref="IntegrityTokens"/>).</summary>
    private static string[] ContentSecurityPolicyTokens =>
    [
        ";", ",", " ", "\t", "\n", "\f", "\v", "\x7F", "'", "*", ":", "/", ":*",
        "default-src", "script-src", "script-src-elem", "script-src-attr", "style-src", "style-src-elem", "style-src-attr", "img-src",
        "connect-src", "font-src", "frame-src", "child-src", "worker-src", "media-src", "object-src", "manifest-src", "base-uri",
        "form-action", "frame-ancestors", "navigate-to", "sandbox", "report-uri", "report-to", "upgrade-insecure-requests",
        "require-trusted-types-for", "trusted-types", "webrtc", "DEFAULT-SRC", "SANDBOX", "REPORT-URI", "FRAME-ANCESTORS",
        "'self'", "'none'", "'unsafe-inline'", "'unsafe-eval'", "'unsafe-hashes'", "'strict-dynamic'", "'report-sample'",
        "'wasm-unsafe-eval'", "'unsafe-allow-redirects'", "'inline-speculation-rules'", "'script'", "'allow-duplicates'",
        "'nonce-", "'sha256-", "'sha384-", "'sha512-", "https:", "http:", "data:", "blob:", "wss:", "https://", "*.example.com",
        "example.com:443", "/path/", "allow-scripts", "allow-same-origin", "allow-popups",
    ];

    /// <summary>The tokens of the security headers target: the sandboxing keywords, the referrer policies and the cross-origin policies.</summary>
    private static string[] SecurityHeadersTokens =>
    [
        " ", "\t", "\n", ",", ";", "=", "\"", "\\",
        "allow-downloads", "allow-forms", "allow-modals", "allow-orientation-lock", "allow-pointer-lock", "allow-popups",
        "allow-popups-to-escape-sandbox", "allow-presentation", "allow-same-origin", "allow-scripts",
        "allow-storage-access-by-user-activation", "allow-top-navigation", "allow-top-navigation-by-user-activation",
        "allow-top-navigation-to-custom-protocols", "ALLOW-SCRIPTS", "allow-ſcripts",
        "no-referrer", "no-referrer-when-downgrade", "same-origin", "origin", "strict-origin", "origin-when-cross-origin",
        "strict-origin-when-cross-origin", "unsafe-url", "never", "default", "always", "origin-when-crossorigin",
        "same-origin-allow-popups", "noopener-allow-popups", "unsafe-none", "require-corp", "credentialless", "same-site",
        "cross-origin", "report-to", "?1",
    ];

    /// <summary>
    /// Parses a serialized content security policy (the first byte of the input selects whether it is delivered by a
    /// <c>meta</c> element and whether it is report-only), and checks the properties of the policy: the directive names
    /// are ASCII lowercase and unique, the values are ASCII tokens, the meta form drops <c>frame-ancestors</c>,
    /// <c>sandbox</c> and <c>report-uri</c>, the serialization of the directives gives the same policy, the policies of a
    /// <c>Content-Security-Policy</c> header are the ones of its comma-separated parts, the sandboxing flags of the header
    /// are the ones of its <c>sandbox</c> directives, and the Trusted Types directives agree with the policy.
    /// </summary>
    [FuzzTarget("webplatform-csp")]
    [FuzzSeedSource(nameof(GetContentSecurityPolicySeeds))]
    [FuzzDictionary(nameof(ContentSecurityPolicyTokens))]
    public static void ContentSecurityPolicyTarget(byte options, string input)
    {
        var fromMeta = (options & 1) != 0;
        var reportOnly = (options & 2) != 0;

        var policy = ContentSecurityPolicy.Parse(input, reportOnly, fromMeta);
        var directives = FormatDirectives(policy.Directives);
        FuzzAssert.Equal(directives, FormatDirectives(ContentSecurityPolicy.Parse(input, reportOnly, fromMeta).Directives), $"The policy {FuzzAssert.Format(input)} parsed twice");
        FuzzAssert.Equal(reportOnly, policy.ReportOnly, $"The disposition of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(!fromMeta, policy.IsHeaderDelivered, $"The source of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(InfraAscii.StripLeadingAndTrailingAsciiWhitespace(input).ToString(), policy.Serialized, $"The serialization of the policy {FuzzAssert.Format(input)}");

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (name, value) in policy.Directives)
        {
            FuzzAssert.True(IsCspToken(name) && !name.AsSpan().ContainsAnyInRange('A', 'Z'), $"The policy {FuzzAssert.Format(input)} has the directive name {FuzzAssert.Format(name)}");
            FuzzAssert.True(names.Add(name), $"The policy {FuzzAssert.Format(input)} has the directive {FuzzAssert.Format(name)} twice");
            FuzzAssert.True(value.TrueForAll(IsCspToken), $"The directive {FuzzAssert.Format(name)} of the policy {FuzzAssert.Format(input)} has an invalid value");
            FuzzAssert.True(ReferenceEquals(value, policy.GetDirectiveValue(name)), $"The value of the directive {FuzzAssert.Format(name)} of the policy {FuzzAssert.Format(input)}");
            if (fromMeta)
            {
                FuzzAssert.False(name is "frame-ancestors" or "sandbox" or "report-uri", $"The policy {FuzzAssert.Format(input)} delivered by a meta element has the directive {FuzzAssert.Format(name)}");
            }
        }

        // The meta form is the header form without the directives that a meta element ignores (the first occurrence of a
        // directive wins in both)
        var headerPolicy = ContentSecurityPolicy.Parse(input, reportOnly, fromMeta: false);
        var metaPolicy = ContentSecurityPolicy.Parse(input, reportOnly, fromMeta: true);
        FuzzAssert.Equal(FormatDirectives(headerPolicy.Directives.Where(directive => directive.Name is not ("frame-ancestors" or "sandbox" or "report-uri"))), FormatDirectives(metaPolicy.Directives), $"The directives of the policy {FuzzAssert.Format(input)} delivered by a meta element");

        // The serialization of the directive set gives the same policy
        var serialized = string.Join("; ", policy.Directives.Select(directive => string.Join(' ', [directive.Name, .. directive.Value])));
        FuzzAssert.Equal(directives, FormatDirectives(ContentSecurityPolicy.Parse(serialized, reportOnly, fromMeta).Directives), $"The serialization {FuzzAssert.Format(serialized)} of the policy {FuzzAssert.Format(input)}");

        // The policies of the headers are the comma-separated parts that have directives: the enforced policies first
        var parts = input.Split(',').Select(part => ContentSecurityPolicy.Parse(part, reportOnly: false, fromMeta: false)).Where(part => part.Directives.Count > 0).ToList();
        var responsePolicies = ContentSecurityPolicy.ParseResponsePolicies([new("content-security-policy-report-only", input), new("Content-Security-Policy", input)]);
        if (parts.Count == 0)
        {
            FuzzAssert.True(responsePolicies is null, $"The headers {FuzzAssert.Format(input)} have policies but no part has a directive");
        }
        else
        {
            FuzzAssert.Equal(parts.Count * 2, responsePolicies?.Count ?? 0, $"The number of policies of the headers {FuzzAssert.Format(input)}");
            for (var i = 0; i < responsePolicies!.Count; i++)
            {
                FuzzAssert.Equal(i >= parts.Count, responsePolicies[i].ReportOnly, $"The disposition of the policy {i} of the headers {FuzzAssert.Format(input)}");
                FuzzAssert.Equal(FormatDirectives(parts[i % parts.Count].Directives), FormatDirectives(responsePolicies[i].Directives), $"The policy {i} of the headers {FuzzAssert.Format(input)}");
            }
        }

        // The CSP-derived sandboxing flags of a header are the flags of the sandbox directive of each policy (the first one)
        var expectedFlags = SandboxingFlags.None;
        foreach (var part in parts)
        {
            if (part.GetDirectiveValue("sandbox") is { } sandbox)
            {
                expectedFlags |= Sandboxing.ParseSandboxingDirective(string.Join(' ', sandbox));
            }
        }

        FuzzAssert.Equal(expectedFlags, Sandboxing.ParseContentSecurityPolicy(input), $"The sandboxing flags of the Content-Security-Policy header {FuzzAssert.Format(input)}");

        // The Trusted Types directives are the ones of the policy
        var trustedTypes = TrustedTypesDirectives.Parse(input, reportOnly);
        var requireTrustedTypesFor = headerPolicy.GetDirectiveValue("require-trusted-types-for");
        FuzzAssert.Equal(requireTrustedTypesFor is not null && requireTrustedTypesFor.Exists(value => InfraAscii.EqualsIgnoreAsciiCase(value, "'script'")), trustedTypes.RequireTrustedTypesForScript, $"The require-trusted-types-for directive of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(FormatValue(headerPolicy.GetDirectiveValue("trusted-types")), FormatValue(trustedTypes.TrustedTypes), $"The trusted-types directive of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(reportOnly, trustedTypes.ReportOnly, $"The disposition of the Trusted Types directives of the policy {FuzzAssert.Format(input)}");

        // The policy of the Trusted Types directives gives the same directives
        var trustedTypesPolicy = trustedTypes.Policy;
        var reparsed = TrustedTypesDirectives.Parse(trustedTypesPolicy.Serialized, reportOnly);
        FuzzAssert.Equal(trustedTypes.RequireTrustedTypesForScript, reparsed.RequireTrustedTypesForScript, $"The require-trusted-types-for directive of the serialization {FuzzAssert.Format(trustedTypesPolicy.Serialized)} of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(FormatValue(trustedTypes.TrustedTypes), FormatValue(reparsed.TrustedTypes), $"The trusted-types directive of the serialization {FuzzAssert.Format(trustedTypesPolicy.Serialized)} of the policy {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(reportOnly, trustedTypesPolicy.ReportOnly, $"The disposition of the policy of the Trusted Types directives of {FuzzAssert.Format(input)}");

        static bool IsCspToken(string value) => value.Length > 0 && System.Text.Ascii.IsValid(value) && !value.AsSpan().ContainsAnyInRange('\0', ' ') && !value.Contains('\x7F', StringComparison.Ordinal);

        static string FormatValue(IEnumerable<string>? value) => value is null ? "(none)" : string.Join(' ', value);

        static string FormatDirectives(IEnumerable<(string Name, List<string> Value)> directives) => string.Join('\n', directives.Select(directive => directive.Name + " " + string.Join(' ', directive.Value)));
    }

    /// <summary>
    /// Parses a security header selected by the first byte of the input (<see cref="SecurityHeaderMode"/>) and checks the
    /// properties of the result: a referrer policy is a known policy or none, the header uses its last valid token and the
    /// meta element compares ASCII case-insensitively, the sandboxing flags do not depend on the case nor on the order of the
    /// keywords and are the ones of a CSP <c>sandbox</c> directive, the report-only cross-origin policies are parsed as the
    /// enforced ones, and the Cross-Origin-Resource-Policy check blocks the responses that its policy does not allow.
    /// </summary>
    [FuzzTarget("webplatform-security-headers")]
    [FuzzSeedSource(nameof(GetSecurityHeadersSeeds))]
    [FuzzDictionary(nameof(SecurityHeadersTokens))]
    public static void SecurityHeaders(byte modeByte, string input)
    {
        var mode = (SecurityHeaderMode)(modeByte % 6);
        switch (mode)
        {
            case SecurityHeaderMode.ReferrerPolicyHeader:
                ReferrerPolicyHeader(input);
                break;

            case SecurityHeaderMode.ReferrerPolicyMeta:
                ReferrerPolicyMeta(input);
                break;

            case SecurityHeaderMode.SandboxAttribute:
                SandboxAttribute(input);
                break;

            case SecurityHeaderMode.OpenerPolicy:
                OpenerPolicyHeader(input);
                break;

            case SecurityHeaderMode.EmbedderPolicy:
                EmbedderPolicyHeader(input);
                break;

            default:
                ResourcePolicyHeader(input);
                break;
        }
    }

    private static void ReferrerPolicyHeader(string input)
    {
        var policy = ReferrerPolicies.ParseHeader([new("Referrer-Policy", input)]);
        FuzzAssert.True(policy.Length == 0 || ReferrerPolicies.IsValid(policy), $"The Referrer-Policy header {FuzzAssert.Format(input)} has the policy {FuzzAssert.Format(policy)}");
        FuzzAssert.Equal(policy, ReferrerPolicies.ParseHeader([new("referrer-policy", input)]), $"The Referrer-Policy header {FuzzAssert.Format(input)} parsed twice");

        // Without quoted strings, the elements are the comma-separated parts stripped of tabs and spaces: a part that is not a
        // token makes the header invalid, and the last valid policy wins (the policies are case-sensitive)
        if (!input.Contains('"', StringComparison.Ordinal))
        {
            var expected = "";
            foreach (var part in input.Split(',').Select(part => part.Trim('\t', ' ')))
            {
                if (part.Length > 0 && !FetchHeaders.IsToken(part))
                {
                    expected = "";
                    break;
                }

                if (ReferrerPolicies.IsValid(part))
                {
                    expected = part;
                }
            }

            FuzzAssert.Equal(expected, policy, $"The policy of the Referrer-Policy header {FuzzAssert.Format(input)}");
        }

        if (policy.Length > 0)
        {
            FuzzAssert.Equal("no-referrer", ReferrerPolicies.ParseHeader([new("Referrer-Policy", input), new("Referrer-Policy", "no-referrer")]), $"The policy of the Referrer-Policy header {FuzzAssert.Format(input)} followed by no-referrer");
            FuzzAssert.Equal(policy, ReferrerPolicies.ParseHeader([new("Referrer-Policy", "unsafe-url"), new("Referrer-Policy", input)]), $"The policy of the Referrer-Policy header {FuzzAssert.Format(input)} preceded by unsafe-url");
        }
    }

    private static void ReferrerPolicyMeta(string input)
    {
        var policy = ReferrerPolicies.ParseMetaContent(input);
        FuzzAssert.True(policy is null || ReferrerPolicies.IsValid(policy), $"The meta referrer {FuzzAssert.Format(input)} has the policy {FuzzAssert.Format(policy)}");
        FuzzAssert.Equal(policy, ReferrerPolicies.ParseMetaContent(InfraAscii.ToAsciiUppercase(input)), $"The policy of the ASCII uppercase meta referrer {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(policy, ReferrerPolicies.ParseMetaContent(InfraAscii.ToAsciiLowercase(input)), $"The policy of the ASCII lowercase meta referrer {FuzzAssert.Format(input)}");

        var lowercase = InfraAscii.ToAsciiLowercase(input);
        var expected = lowercase switch
        {
            "never" => "no-referrer",
            "default" => ReferrerPolicies.Default,
            "always" => "unsafe-url",
            "origin-when-crossorigin" => "origin-when-cross-origin",
            _ when ReferrerPolicies.IsValid(lowercase) => lowercase,
            _ => null,
        };

        FuzzAssert.Equal(expected, policy, $"The policy of the meta referrer {FuzzAssert.Format(input)}");
    }

    private static void SandboxAttribute(string input)
    {
        var flags = Sandboxing.ParseSandboxingDirective(input);
        const SandboxingFlags AlwaysSet = SandboxingFlags.Navigation | SandboxingFlags.Plugins | SandboxingFlags.DocumentDomain;
        var all = Sandboxing.ParseSandboxingDirective("");
        FuzzAssert.Equal(AlwaysSet, flags & AlwaysSet, $"The sandboxing flags of {FuzzAssert.Format(input)} do not contain the flags that no keyword clears");
        FuzzAssert.Equal(flags, flags & all, $"The sandboxing flags of {FuzzAssert.Format(input)} contain a flag that the empty directive does not");

        // The keywords are an unordered set of unique tokens, ASCII case-insensitive
        FuzzAssert.Equal(flags, Sandboxing.ParseSandboxingDirective(InfraAscii.ToAsciiUppercase(input)), $"The sandboxing flags of the ASCII uppercase {FuzzAssert.Format(input)}");
        var tokens = input.Split([' ', '\t', '\n', '\f', '\r'], StringSplitOptions.RemoveEmptyEntries);
        FuzzAssert.Equal(flags, Sandboxing.ParseSandboxingDirective(string.Join(' ', tokens.Reverse().Concat(tokens))), $"The sandboxing flags of the reversed tokens of {FuzzAssert.Format(input)}");

        // A keyword only clears flags
        var withScripts = Sandboxing.ParseSandboxingDirective(input + " allow-scripts");
        FuzzAssert.Equal(withScripts, withScripts & flags, $"The keyword allow-scripts sets sandboxing flags of {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(SandboxingFlags.None, withScripts & (SandboxingFlags.Scripts | SandboxingFlags.AutomaticFeatures), $"The keyword allow-scripts does not allow the scripts of {FuzzAssert.Format(input)}");

        // The sandbox directive of a CSP header with the same tokens gives the same flags (when the tokens are directive values)
        if (!input.AsSpan().ContainsAny(';', ',') && System.Text.Ascii.IsValid(input) && input.All(c => c is > ' ' and < '\x7F' || InfraAscii.IsAsciiWhitespace(c)))
        {
            FuzzAssert.Equal(flags, Sandboxing.ParseContentSecurityPolicy("sandbox " + input), $"The sandboxing flags of the CSP sandbox directive {FuzzAssert.Format(input)}");
        }
    }

    private static void OpenerPolicyHeader(string input)
    {
        FuzzAssert.Equal(OpenerPolicy.Default, OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy", input)], isSecureContext: false), $"The Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)} of a document that is not a secure context");

        var policy = OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy", input)], isSecureContext: true);
        FuzzAssert.Equal(policy, OpenerPolicy.Obtain([new("cross-origin-opener-policy", input)], isSecureContext: true), $"The Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)} parsed twice");
        FuzzAssert.True(policy.Value != OpenerPolicyValue.SameOriginPlusCoep, $"The Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)} is same-origin-plus-coep without embedder policy");
        FuzzAssert.Equal(OpenerPolicyValue.UnsafeNone, policy.ReportOnlyValue, $"The report-only value of the Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)}");

        // The report-only header is parsed as the enforced one
        var reportOnly = OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy-Report-Only", input)], isSecureContext: true);
        FuzzAssert.Equal(OpenerPolicyValue.UnsafeNone, reportOnly.Value, $"The value of the Cross-Origin-Opener-Policy-Report-Only header {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(policy.Value, reportOnly.ReportOnlyValue, $"The Cross-Origin-Opener-Policy-Report-Only header {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(policy.ReportingEndpoint, reportOnly.ReportOnlyReportingEndpoint, $"The endpoint of the Cross-Origin-Opener-Policy-Report-Only header {FuzzAssert.Format(input)}");

        // same-origin becomes same-origin-plus-coep with an embedder policy compatible with cross-origin isolation
        var withCoep = OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy", input), new("Cross-Origin-Embedder-Policy", "require-corp")], isSecureContext: true);
        FuzzAssert.Equal(policy.Value == OpenerPolicyValue.SameOrigin ? OpenerPolicyValue.SameOriginPlusCoep : policy.Value, withCoep.Value, $"The Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)} with an embedder policy");

        if (policy.Value != OpenerPolicyValue.UnsafeNone)
        {
            var serialized = OpenerPolicy.Serialize(policy.Value);
            FuzzAssert.Equal(policy.Value, OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy", serialized)], isSecureContext: true).Value, $"The serialization {FuzzAssert.Format(serialized)} of the Cross-Origin-Opener-Policy header {FuzzAssert.Format(input)}");
        }
    }

    private static void EmbedderPolicyHeader(string input)
    {
        FuzzAssert.Equal(EmbedderPolicy.Default, EmbedderPolicy.Obtain([new("Cross-Origin-Embedder-Policy", input)], isSecureContext: false), $"The Cross-Origin-Embedder-Policy header {FuzzAssert.Format(input)} of a document that is not a secure context");

        var policy = EmbedderPolicy.Obtain([new("Cross-Origin-Embedder-Policy", input)], isSecureContext: true);
        FuzzAssert.Equal(policy, EmbedderPolicy.Obtain([new("cross-origin-embedder-policy", input)], isSecureContext: true), $"The Cross-Origin-Embedder-Policy header {FuzzAssert.Format(input)} parsed twice");
        FuzzAssert.Equal(EmbedderPolicyValue.UnsafeNone, policy.ReportOnlyValue, $"The report-only value of the Cross-Origin-Embedder-Policy header {FuzzAssert.Format(input)}");
        if (policy.Value == EmbedderPolicyValue.UnsafeNone)
        {
            FuzzAssert.True(policy.ReportingEndpoint is null, $"The Cross-Origin-Embedder-Policy header {FuzzAssert.Format(input)} has an endpoint but no value");
        }

        var reportOnly = EmbedderPolicy.Obtain([new("Cross-Origin-Embedder-Policy-Report-Only", input)], isSecureContext: true);
        FuzzAssert.Equal(EmbedderPolicyValue.UnsafeNone, reportOnly.Value, $"The value of the Cross-Origin-Embedder-Policy-Report-Only header {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(policy.Value, reportOnly.ReportOnlyValue, $"The Cross-Origin-Embedder-Policy-Report-Only header {FuzzAssert.Format(input)}");
        FuzzAssert.Equal(policy.ReportingEndpoint, reportOnly.ReportOnlyReportingEndpoint, $"The endpoint of the Cross-Origin-Embedder-Policy-Report-Only header {FuzzAssert.Format(input)}");

        // The opener policy same-origin becomes same-origin-plus-coep when the embedder policy is compatible with cross-origin isolation
        var openerPolicy = OpenerPolicy.Obtain([new("Cross-Origin-Opener-Policy", "same-origin"), new("Cross-Origin-Embedder-Policy", input)], isSecureContext: true);
        FuzzAssert.Equal(EmbedderPolicy.IsCompatibleWithCrossOriginIsolation(policy.Value) ? OpenerPolicyValue.SameOriginPlusCoep : OpenerPolicyValue.SameOrigin, openerPolicy.Value, $"The opener policy same-origin with the Cross-Origin-Embedder-Policy header {FuzzAssert.Format(input)}");
    }

    private static void ResourcePolicyHeader(string input)
    {
        var origin = OriginRecord.FromUrl(UrlParser.Parse("https://example.com/", baseUrl: null)!);
        var sameOrigin = UrlParser.Parse("https://example.com/a.png", baseUrl: null)!;
        var sameSite = UrlParser.Parse("https://cdn.example.com/a.png", baseUrl: null)!;
        var crossSite = UrlParser.Parse("https://other.example/a.png", baseUrl: null)!;
        KeyValuePair<string, string>[] headers = [new("Cross-Origin-Resource-Policy", input)];
        foreach (var embedderPolicy in (ReadOnlySpan<EmbedderPolicyValue>)[EmbedderPolicyValue.UnsafeNone, EmbedderPolicyValue.RequireCorp, EmbedderPolicyValue.Credentialless])
        {
            foreach (var credentials in (ReadOnlySpan<bool>)[false, true])
            {
                // https://fetch.spec.whatwg.org/#cross-origin-resource-policy-internal-check: the header value is compared as is
                var policy = input is "same-origin" or "same-site" or "cross-origin"
                    ? input
                    : embedderPolicy == EmbedderPolicyValue.RequireCorp || (embedderPolicy == EmbedderPolicyValue.Credentialless && credentials) ? "same-origin" : null;

                var message = $"The Cross-Origin-Resource-Policy header {FuzzAssert.Format(input)} with the embedder policy {embedderPolicy} (credentials: {credentials})";
                FuzzAssert.False(CrossOriginResourcePolicy.IsBlocked(origin, embedderPolicy, sameOrigin, headers, forNavigation: false, credentials), $"{message} blocks a same-origin response");
                FuzzAssert.Equal(policy is "same-origin", CrossOriginResourcePolicy.IsBlocked(origin, embedderPolicy, sameSite, headers, forNavigation: false, credentials), $"{message} blocks a same-site response");
                FuzzAssert.Equal(policy is "same-origin" or "same-site", CrossOriginResourcePolicy.IsBlocked(origin, embedderPolicy, crossSite, headers, forNavigation: false, credentials), $"{message} blocks a cross-site response");
            }
        }

        FuzzAssert.False(CrossOriginResourcePolicy.IsBlocked(origin, EmbedderPolicyValue.UnsafeNone, crossSite, headers, forNavigation: true, requestIncludesCredentials: true), $"The Cross-Origin-Resource-Policy header {FuzzAssert.Format(input)} blocks a navigation without embedder policy");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetContentSecurityPolicySeeds()
    {
        string[] inputs =
        [
            "",
            ";;",
            "img-src 'none'",
            "img-src",
            "img-src 'none' https://example.com",
            "img-src * data:",
            "img-src 'self'",
            "img-src *.example",
            "img-src other.example:*",
            "img-src https://other.example/images/",
            "img-src https:",
            "default-src 'none'; img-src *",
            "IMG-SRC 'none'; img-src *",
            "img-src 'none'\u000B",
            "img-src 'none' http:\u0001",
            "img-src 'none'; media-src 'self'\u007F",
            "img-src 'none' café; img-src *",
            "script-src 'nonce-abc' 'strict-dynamic' https:",
            "script-src-elem 'nonce-abc'; script-src 'none'",
            "script-src 'sha256-abc=' 'sha384-def'",
            "script-src 'SHA256-_dHeIAt_XBcmmp30Rj5Py5dY0WWn440VosxSLZQLzTE='",
            "script-src 'unsafe-inline' 'unsafe-eval' 'unsafe-hashes' 'wasm-unsafe-eval' 'report-sample'",
            "script-src-attr 'unsafe-inline'; script-src 'none'",
            "worker-src 'strict-dynamic'",
            "frame-ancestors 'self'; sandbox allow-scripts; report-uri /csp; img-src 'self'",
            "sandbox allow-scripts allow-popups allow-popups-to-escape-sandbox",
            "sandbox",
            "SANDBOX ALLOW-SCRIPTS",
            "sandbox allow-scripts; sandbox",
            "sandbox allow-scripts, sandbox allow-forms",
            "sandbox allow-scripts é",
            "sandbox allow-scripts\u000B",
            "img-src 'self', script-src 'none'",
            "img-src 'self',, ,script-src 'none'",
            "default-src 'self'; script-src 'self' https://cdn.example.com; style-src 'self' 'unsafe-inline'; img-src * data: blob:; connect-src 'self' wss://example.com; frame-ancestors 'none'; base-uri 'self'; form-action 'self'; upgrade-insecure-requests; report-to csp-endpoint",
            "require-trusted-types-for 'script'",
            "REQUIRE-TRUSTED-TYPES-FOR 'SCRIPT'; trusted-types a  b",
            "require-trusted-types-for 'other'; trusted-types",
            "script-src 'none'; trusted-types a; trusted-types b",
            "trusted-types * 'allow-duplicates'",
            "trusted-types 'none'",
            "  \t img-src 'self' \n\f\r ",
        ];

        // Each policy as a header and as a meta element, enforced and report-only
        return inputs.SelectMany((input, index) => Enumerable.Range(0, 4).Select(options => FuzzSeed.FromText($"csp-{index}-{options}", [(byte)options], input)));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSecurityHeadersSeeds()
    {
        (SecurityHeaderMode Mode, string Input)[] inputs =
        [
            (SecurityHeaderMode.ReferrerPolicyHeader, ""),
            (SecurityHeaderMode.ReferrerPolicyHeader, "no-referrer"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "origin"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "ORIGIN"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "unsafe-url, invalid"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "unsafe-url, no-referrer"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "invalid"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "origin, origin no-referrer"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "origin, , unsafe-url"),
            (SecurityHeaderMode.ReferrerPolicyHeader, " \tstrict-origin-when-cross-origin\t "),
            (SecurityHeaderMode.ReferrerPolicyHeader, "\"origin\", same-origin"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "same-origin, \"origin"),
            (SecurityHeaderMode.ReferrerPolicyHeader, "no-referrer-when-downgrade,origin-when-cross-origin,"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "never"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "ALWAYS"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "default"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "origin-when-crossorigin"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "origin"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "No-Referrer"),
            (SecurityHeaderMode.ReferrerPolicyMeta, "invalid"),
            (SecurityHeaderMode.ReferrerPolicyMeta, " origin"),
            (SecurityHeaderMode.ReferrerPolicyMeta, ""),
            (SecurityHeaderMode.SandboxAttribute, ""),
            (SecurityHeaderMode.SandboxAttribute, "allow-scripts"),
            (SecurityHeaderMode.SandboxAttribute, "allow-scripts allow-popups allow-popups-to-escape-sandbox"),
            (SecurityHeaderMode.SandboxAttribute, "ALLOW-SAME-ORIGIN\tallow-forms\nallow-modals"),
            (SecurityHeaderMode.SandboxAttribute, "allow-top-navigation-by-user-activation allow-top-navigation-to-custom-protocols"),
            (SecurityHeaderMode.SandboxAttribute, "allow-downloads allow-orientation-lock allow-pointer-lock allow-presentation allow-storage-access-by-user-activation"),
            (SecurityHeaderMode.SandboxAttribute, "allow-ſcripts"),
            (SecurityHeaderMode.SandboxAttribute, "allow-scripts allow-scripts unknown"),
            (SecurityHeaderMode.SandboxAttribute, "allow-scripts; allow-forms"),
            (SecurityHeaderMode.OpenerPolicy, "same-origin"),
            (SecurityHeaderMode.OpenerPolicy, "same-origin; report-to=\"coop\""),
            (SecurityHeaderMode.OpenerPolicy, "same-origin-allow-popups"),
            (SecurityHeaderMode.OpenerPolicy, "noopener-allow-popups"),
            (SecurityHeaderMode.OpenerPolicy, "unsafe-none"),
            (SecurityHeaderMode.OpenerPolicy, "\"same-origin\""),
            (SecurityHeaderMode.OpenerPolicy, "unknown; report-to=\"coop\""),
            (SecurityHeaderMode.OpenerPolicy, "same-origin, same-origin"),
            (SecurityHeaderMode.EmbedderPolicy, "require-corp"),
            (SecurityHeaderMode.EmbedderPolicy, "credentialless; report-to=\"coep\""),
            (SecurityHeaderMode.EmbedderPolicy, "unsafe-none; report-to=\"coep\""),
            (SecurityHeaderMode.EmbedderPolicy, " require-corp "),
            (SecurityHeaderMode.EmbedderPolicy, "require-corp;report-to=coep"),
            (SecurityHeaderMode.ResourcePolicy, "same-origin"),
            (SecurityHeaderMode.ResourcePolicy, "same-site"),
            (SecurityHeaderMode.ResourcePolicy, "cross-origin"),
            (SecurityHeaderMode.ResourcePolicy, "Same-Origin"),
            (SecurityHeaderMode.ResourcePolicy, " same-origin"),
            (SecurityHeaderMode.ResourcePolicy, ""),
        ];
        return inputs.Select((input, index) => FuzzSeed.FromText($"security-headers-{index}", [(byte)input.Mode], input.Input));
    }
}
