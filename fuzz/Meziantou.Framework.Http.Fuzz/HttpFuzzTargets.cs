using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.Http.Fuzz;

/// <summary>
/// A <c>Strict-Transport-Security</c> header that conforms to RFC 6797 must set the policy it describes, and any other
/// header must leave the policy alone or set one it can describe. The HSTS policies must agree with a dictionary that
/// models them, and evicting policies must only take hosts off. The preload list must upgrade a host exactly when the
/// entries it enumerates cover it. The redirects followed with credentials that are not tied to URIs must stay on the
/// origin of the first request. The links of a <c>Link</c> header must parse again to the same links once written in a
/// canonical form.
/// </summary>
public static class HttpFuzzTargets
{
    private const long MaxMaxAgeInSeconds = 100L * 365 * 24 * 60 * 60;

    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly string[] HstsTokens = ["max-age", "max-age=", "includeSubDomains", "preload", ";", "; ", "=", "\"", "\\", "0", "31536000", "99999999999999999999", " ", "\t", "MAX-AGE", "includesubdomains"];

    private static readonly string[] PreloadTokens = [".", "..", "com", "org", "net", "dev", "app", "co.uk", "www.", "github", "google", "accounts.", "xn--", "-", "_", "0", "COM", "\u00E9", "!", "amazonaws.com"];

    private static readonly string[] RedirectTokens = ["http://", "https://", "ws://", "wss://", "example.com", "other.example", "hsts.example", "EXAMPLE.COM", ":80", ":443", ":8080", "/", "//", "\n", "#", "?", "@", "[::1]", "127.0.0.1", "xn--bcher-kva.example", "b\u00FCcher.example", "%2F", "..", "ftp://"];

    private static readonly HttpStatusCode[] RedirectStatusCodes = [HttpStatusCode.MovedPermanently, HttpStatusCode.Found, HttpStatusCode.SeeOther, HttpStatusCode.TemporaryRedirect, HttpStatusCode.PermanentRedirect, HttpStatusCode.MultipleChoices];

    // Fewer than the MaxAutomaticRedirections of SocketsHttpHandler, so the redirect budget never cuts a chain short
    private const int MaxRedirectHops = 8;

    private static readonly string[] LinkTokens = ["<", ">", ";", ",", "=", "\"", "\\", " ", "\t", "\r\n", "rel", "rel=next", "rel=\"prev\"", "title*=UTF-8''", "anchor", "https://example.com/", "</a>; rel=next"];

    // The labels of the hosts of the policy scripts: a few domains, with case variants, and names that are not valid hosts
    private static readonly string[] Labels = ["a", "b", "example", "com", "org", "co", "uk", "EXAMPLE", "Com", "xn--bcher-kva", "", "-", "a-b", "123", "localhost", "\u00E9", "\uFF21", "a b"];

    /// <summary>Sends a request whose response has the header, and reads the policy it leaves for the host.</summary>
    [FuzzTarget("http-hsts-header")]
    [FuzzSeedSource(nameof(GetHstsHeaderSeeds))]
    [FuzzDictionary(nameof(HstsTokens))]
    internal static void HstsHeader(string header)
    {
        var clock = new ManualClock(Start);
        var policies = new HstsDomainPolicyCollection(clock, includePreloadDomains: false);

        // A known policy shows a header that is ignored (it stays) and one with max-age=0 (it is removed)
        var initialExpiration = Start.AddDays(1);
        policies.Add("example.com", initialExpiration, includeSubdomains: false);

        var received = SendAsync(policies, header).GetAwaiter().GetResult();

        var hasPolicy = policies.TryGetPolicy("example.com", out var policy);
        var isUnchanged = hasPolicy && policy!.ExpiresAt == initialExpiration && !policy.IncludeSubdomains;
        FuzzAssert.Equal(hasPolicy && policy!.IncludeSubdomains, policies.MustUpgradeRequest("www.example.com"), "MustUpgradeRequest does not agree with the policy for a subdomain");
        if (received is null)
        {
            FuzzAssert.True(isUnchanged, "A response without the header changes the policy");
            return;
        }

        if (!isUnchanged)
        {
            FuzzAssert.True(received.Contains("max-age", StringComparison.OrdinalIgnoreCase), "A header without max-age changes the policy");
            FuzzAssert.True(!hasPolicy || !policy!.IncludeSubdomains || received.Contains("includeSubDomains", StringComparison.OrdinalIgnoreCase), "A header without includeSubDomains sets a policy that includes the subdomains");
        }

        // The header the handler read is the one the response has; HttpHeaders may have changed the value
        if (received != header)
            return;

        var expected = ParseStrictTransportSecurity(header);
        switch (expected.Kind)
        {
            case HeaderKind.Valid when expected.MaxAge == 0:
                FuzzAssert.False(hasPolicy, $"The valid header '{header}' with max-age=0 does not remove the policy");
                break;

            case HeaderKind.Valid:
                FuzzAssert.True(hasPolicy, $"The valid header '{header}' removes the policy");
                FuzzAssert.Equal(Start.AddSeconds(Math.Min(expected.MaxAge, MaxMaxAgeInSeconds)), policy!.ExpiresAt, $"The valid header '{header}' sets another expiration date");
                FuzzAssert.Equal(expected.IncludeSubdomains, policy.IncludeSubdomains, $"The valid header '{header}' sets another includeSubDomains");
                break;

            case HeaderKind.Invalid:
                FuzzAssert.True(isUnchanged, $"The invalid header '{header}' changes the policy");
                break;
        }
    }

    /// <summary>Sends a request to https://example.com/ whose response has the header, and gives the header the handler reads.</summary>
    private static async Task<string?> SendAsync(HstsDomainPolicyCollection policies, string header)
    {
        using var inner = new HeaderHandler(header);
        using var handler = new HstsClientHandler(inner, policies);
        using var invoker = new HttpMessageInvoker(handler);
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://example.com/");
        using var response = await invoker.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        return response.Headers.TryGetValues("Strict-Transport-Security", out var values) ? values.First() : null;
    }

    /// <summary>
    /// Follows a chain of redirects, whose <c>Location</c> headers are the lines of the input after the first one (the
    /// URI of the request), once with an inner handler that has no credentials and once with one that has. Credentials
    /// that are not a <see cref="CredentialCache"/> must stop the chain at the first hop to another origin, and the
    /// redirect response must be returned; a <see cref="CredentialCache"/> must not change the chain. No hop may carry
    /// the authorization headers of the request, nor be sent over HTTP to a host that has an HSTS policy.
    /// </summary>
    [FuzzTarget("http-hsts-redirect")]
    [FuzzSeedSource(nameof(GetHstsRedirectSeeds))]
    [FuzzDictionary(nameof(RedirectTokens))]
    internal static void HstsRedirect(byte credentialsByte, byte statusCodeIndex, string text)
    {
        var credentials = (RedirectCredentials)(credentialsByte % 4);
        var statusCode = FuzzReader.Pick(RedirectStatusCodes, statusCodeIndex);
        var lines = text.Split('\n');
        if (!TryCreateStartUri(lines[0], out var start) || (start.Scheme != Uri.UriSchemeHttp && start.Scheme != Uri.UriSchemeHttps && start.Scheme != Uri.UriSchemeWs && start.Scheme != Uri.UriSchemeWss))
        {
            start = new Uri("http://example.com/start");
        }

        var locations = lines[1..Math.Min(lines.Length, MaxRedirectHops + 1)];
        var reference = FollowRedirectsAsync(start, statusCode, locations, credentials: null).GetAwaiter().GetResult();
        var actual = FollowRedirectsAsync(start, statusCode, locations, credentials).GetAwaiter().GetResult();
        var synchronous = FollowRedirectsAsync(start, statusCode, locations, credentials, synchronous: true).GetAwaiter().GetResult();
        FuzzAssert.Equal(actual.IsRefused, synchronous.IsRefused, $"The request to '{start}' is refused by Send and not by SendAsync, or the reverse");
        FuzzAssert.Equal(actual.StatusCode, synchronous.StatusCode, $"The redirects from '{start}' do not end with the same status code with Send and SendAsync");
        FuzzAssert.True(actual.Requests.SequenceEqual(synchronous.Requests), $"The redirects from '{start}' do not send the same requests with Send and SendAsync");

        // A request that must be upgraded, but whose URI cannot be written with the https scheme, is not sent at all
        FuzzAssert.Equal(reference.IsRefused, actual.IsRefused, $"The request to '{start}' is refused with the {credentials} credentials and not without, or the reverse");
        if (reference.IsRefused)
            return;

        foreach (var run in (ReadOnlySpan<RedirectRun>)[reference, actual])
        {
            for (var i = 1; i < run.Requests.Count; i++)
            {
                FuzzAssert.False(run.Requests[i].HasAuthorization, $"The hop to '{run.Requests[i].Uri}' carries the authorization headers of the request to '{start}'");
            }
        }

        // The hops of the reference run that stay on the origin of the request, which the credentials were offered to
        var expectedCount = 1;
        if (credentials is RedirectCredentials.CredentialCache)
        {
            expectedCount = reference.Requests.Count;
        }
        else
        {
            while (expectedCount < reference.Requests.Count && IsSameOrigin(reference.Requests[0].Uri, reference.Requests[expectedCount].Uri))
            {
                expectedCount++;
            }
        }

        FuzzAssert.Equal(expectedCount, actual.Requests.Count, $"The {credentials} credentials follow {actual.Requests.Count} of the {reference.Requests.Count} requests of the redirects from '{start}'");
        for (var i = 0; i < expectedCount; i++)
        {
            FuzzAssert.True(string.Equals(reference.Requests[i].Uri.AbsoluteUri, actual.Requests[i].Uri.AbsoluteUri, StringComparison.Ordinal), $"The request {i} is sent to '{actual.Requests[i].Uri}' with the {credentials} credentials, and to '{reference.Requests[i].Uri}' without");
        }

        var expectedStatusCode = expectedCount < reference.Requests.Count ? statusCode : reference.StatusCode;
        FuzzAssert.Equal(expectedStatusCode, actual.StatusCode, $"The redirects from '{start}' with the {credentials} credentials end with another status code");
    }

    // System.Uri of .NET 10 throws an IndexOutOfRangeException for some inputs, such as "//\u202E", instead of
    // returning false. The start URI is the setup of the target, not an input of the library.
    private static bool TryCreateStartUri(string value, [NotNullWhen(true)] out Uri? uri)
    {
        try
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri);
        }
        catch (IndexOutOfRangeException)
        {
            uri = null;
            return false;
        }
    }

    /// <summary>Sends a request to <paramref name="start"/> whose responses redirect to the locations, and records the requests the inner handler receives.</summary>
    private static async Task<RedirectRun> FollowRedirectsAsync(Uri start, HttpStatusCode statusCode, string[] locations, RedirectCredentials? credentials, bool synchronous = false)
    {
        var policies = new HstsDomainPolicyCollection(includePreloadDomains: false);
        policies.Add("hsts.example", TimeSpan.FromDays(1), includeSubdomains: true);

        // The redirects never reach the primary handler: the recorder answers them, but the take-over finds it under the recorder
        var network = new NetworkCredential("user", "password");
        HttpMessageHandler primary = credentials switch
        {
            null => new SocketsHttpHandler(),
            RedirectCredentials.NetworkCredential => new SocketsHttpHandler { Credentials = network },
            RedirectCredentials.DefaultCredentials => new HttpClientHandler { UseDefaultCredentials = true },
            RedirectCredentials.CredentialCache => new SocketsHttpHandler { Credentials = new CredentialCache { { start, "Basic", network } } },
            _ => new SocketsHttpHandler { AllowAutoRedirect = false, Credentials = network },
        };

        using var recorder = new RedirectRecorder(statusCode, locations) { InnerHandler = primary };
        using var handler = credentials is RedirectCredentials.ExplicitRedirections
            ? new HstsClientHandler(recorder, policies, maxAutomaticRedirections: 50)
            : new HstsClientHandler(recorder, policies);
        using var invoker = new HttpMessageInvoker(handler, disposeHandler: false);
        using var request = new HttpRequestMessage(HttpMethod.Get, start);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "secret");
        request.Headers.ProxyAuthorization = new AuthenticationHeaderValue("Basic", "proxy-secret");

        HttpResponseMessage response;
        try
        {
            response = synchronous ? invoker.Send(request, CancellationToken.None) : await invoker.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
        }
        catch (HttpRequestException)
        {
            // The handler refuses a request it must upgrade but cannot: it must not have sent it in cleartext
            FuzzAssert.Equal(0, recorder.Requests.Count, $"The request to '{start}' is refused after {recorder.Requests.Count} requests");
            return new RedirectRun(recorder.Requests, StatusCode: default, IsRefused: true);
        }

        using (response)
        {
            foreach (var (uri, _) in recorder.Requests)
            {
                FuzzAssert.False((uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeWs) && GetIdnHost(uri) is { } host && policies.MustUpgradeRequest(host), $"The request to '{uri}' is sent in cleartext, but its host has an HSTS policy");
            }

            return new RedirectRun(recorder.Requests, response.StatusCode, IsRefused: false);
        }
    }

    // https://datatracker.ietf.org/doc/html/rfc6454#section-4
    // A host that IDNA cannot convert is not the same origin as any other, as in the handler
    private static bool IsSameOrigin(Uri left, Uri right)
        => string.Equals(left.Scheme, right.Scheme, StringComparison.OrdinalIgnoreCase)
        && GetIdnHost(left) is { } leftHost
        && string.Equals(leftHost, GetIdnHost(right), StringComparison.OrdinalIgnoreCase)
        && left.Port == right.Port;

    // Uri.IdnHost throws for a host that IDNA cannot convert, such as one that contains U+2028
    private static string? GetIdnHost(Uri uri)
    {
        try
        {
#pragma warning disable MFGS0001 // The handler converts the hosts with the same IDNA mapping, so the checks agree with it whatever the ICU version
            return uri.IdnHost;
#pragma warning restore MFGS0001
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    /// <summary>
    /// Runs a script of operations (add, remove, look up, move the clock forward, clear) on collections of policies, and
    /// checks the answers against a dictionary of the policies.
    /// </summary>
    [FuzzTarget("http-hsts-policies")]
    [FuzzSeedSource(nameof(GetHstsPoliciesSeeds))]
    internal static void HstsPolicies(ReadOnlySpan<byte> data)
    {
        var clock = new ManualClock(Start);
        var policies = new HstsDomainPolicyCollection(clock, includePreloadDomains: false);
        var maxLearnedPolicies = (FuzzReader.ReadByte(ref data) % 8) + 1;
        var bounded = new HstsDomainPolicyCollection(clock, includePreloadDomains: false, maxLearnedPolicies);
        var preloaded = new HstsDomainPolicyCollection(clock, includePreloadDomains: true);
        var model = new Dictionary<string, (DateTimeOffset ExpiresAt, bool IncludeSubdomains)>(StringComparer.Ordinal);

        // A host that is not ASCII is converted to Punycode, which the model does not do: once one is added, the
        // model only checks that the operations do not fail
        var isModelExact = true;
        for (var operations = 0; !data.IsEmpty && operations < 512; operations++)
        {
            var operation = FuzzReader.ReadByte(ref data);
            var host = ReadHost(ref data);
            var key = GetModelKey(host);
            switch (operation % 8)
            {
                case 0 or 1:
                    {
                        var includeSubdomains = (operation & 0x10) != 0;
                        var minutes = (sbyte)FuzzReader.ReadByte(ref data);
                        var expiresAt = clock.Now.AddMinutes(minutes);
                        if (!TryAdd(policies, host, expiresAt, includeSubdomains, useMaxAge: operation % 8 == 0, clock))
                        {
                            FuzzAssert.False(TryAdd(bounded, host, expiresAt, includeSubdomains, useMaxAge: false, clock), $"The bounded collection accepts the host '{host}'");
                            break;
                        }

                        FuzzAssert.True(TryAdd(bounded, host, expiresAt, includeSubdomains, useMaxAge: false, clock), $"The bounded collection rejects the host '{host}'");
                        FuzzAssert.True(TryAdd(preloaded, host, expiresAt, includeSubdomains, useMaxAge: false, clock), $"The preloaded collection rejects the host '{host}'");
                        if (key is null)
                        {
                            isModelExact = false;
                        }
                        else
                        {
                            model[key] = (expiresAt, includeSubdomains);
                        }

                        FuzzAssert.True(bounded.Count() <= maxLearnedPolicies, $"The bounded collection keeps more than {maxLearnedPolicies} policies");
                        break;
                    }

                case 2:
                    {
                        var removed = policies.Remove(host);
                        bounded.Remove(host);

                        // A host that is not ASCII can be the Punycode or the ASCII form of a policy of the model
                        if (key is null && removed)
                        {
                            isModelExact = false;
                        }
                        else if (isModelExact && key is not null)
                        {
                            if (!model.Remove(key, out var removedPolicy))
                            {
                                FuzzAssert.False(removed, $"Remove removes a policy for '{host}', which has none");
                            }
                            else if (removedPolicy.ExpiresAt >= clock.Now)
                            {
                                // An expired policy may already be gone
                                FuzzAssert.True(removed, $"Remove does not remove the policy of '{host}'");
                            }
                        }

                        break;
                    }

                case 3 or 4:
                    {
                        var mustUpgrade = operation % 8 == 3 ? policies.MustUpgradeRequest(host) : policies.MustUpgradeRequest(host.AsSpan());
                        FuzzAssert.Equal(mustUpgrade, policies.MustUpgradeRequest(host.AsSpan()), $"The overloads of MustUpgradeRequest do not agree for '{host}'");
                        if (isModelExact && key is not null)
                        {
                            FuzzAssert.Equal(ModelMustUpgrade(model, key, clock.Now), mustUpgrade, $"MustUpgradeRequest('{host}') does not agree with the model");
                        }

                        FuzzAssert.True(!bounded.MustUpgradeRequest(host) || mustUpgrade, $"The bounded collection upgrades '{host}', which the collection does not");
                        FuzzAssert.True(!mustUpgrade || preloaded.MustUpgradeRequest(host), $"The preloaded collection does not upgrade '{host}'");
                        break;
                    }

                case 5:
                    {
                        var hasPolicy = policies.TryGetPolicy(host, out var policy);
                        if (isModelExact && key is not null)
                        {
                            var expected = model.TryGetValue(key, out var modelPolicy) && modelPolicy.ExpiresAt >= clock.Now;
                            FuzzAssert.Equal(expected, hasPolicy, $"TryGetPolicy('{host}') does not agree with the model");
                            if (expected)
                            {
                                FuzzAssert.Equal(key, policy!.Host, $"The policy of '{host}' has another host");
                                FuzzAssert.Equal(modelPolicy.ExpiresAt, policy.ExpiresAt, $"The policy of '{host}' has another expiration date");
                                FuzzAssert.Equal(modelPolicy.IncludeSubdomains, policy.IncludeSubdomains, $"The policy of '{host}' has another includeSubDomains");
                                FuzzAssert.False(policy.IsPreloaded, $"The policy of '{host}' is preloaded");
                            }
                        }

                        _ = preloaded.TryGetPolicy(host, out _);
                        break;
                    }

                case 6:
                    clock.Now = clock.Now.AddMinutes(FuzzReader.ReadByte(ref data));
                    break;

                default:
                    policies.ClearLearnedPolicies();
                    bounded.ClearLearnedPolicies();
                    preloaded.ClearLearnedPolicies();
                    model.Clear();
                    isModelExact = true;
                    break;
            }
        }

        if (!isModelExact)
            return;

        // The enumeration may still have expired policies, but has every policy in effect
        var enumerated = policies.ToDictionary(policy => policy.Host, StringComparer.Ordinal);
        foreach (var (host, policy) in enumerated)
        {
            FuzzAssert.True(model.ContainsKey(host), $"The enumeration has the policy of '{host}', which the model does not have");
        }

        foreach (var (host, policy) in model.Where(entry => entry.Value.ExpiresAt >= clock.Now))
        {
            FuzzAssert.True(enumerated.ContainsKey(host), $"The enumeration does not have the policy of '{host}'");
        }
    }

    /// <summary>
    /// Looks a host up in the preload list, which is searched where it is stored, and checks the answer against a
    /// dictionary of the entries the list enumerates.
    /// </summary>
    [FuzzTarget("http-hsts-preload")]
    [FuzzSeedSource(nameof(GetHstsPreloadSeeds))]
    [FuzzDictionary(nameof(PreloadTokens))]
    internal static void HstsPreload(string host)
    {
        var policies = PreloadModel.Policies;
        var mustUpgrade = policies.MustUpgradeRequest(host);
        FuzzAssert.Equal(mustUpgrade, policies.MustUpgradeRequest(host.AsSpan()), $"The overloads of MustUpgradeRequest do not agree for '{host}'");

        var hasPolicy = policies.TryGetPolicy(host, out var policy);
        if (hasPolicy)
        {
            FuzzAssert.True(policy!.IsPreloaded, $"The policy of '{host}' is not preloaded");
            FuzzAssert.True(PreloadModel.Entries.TryGetValue(policy.Host, out var includeSubdomains), $"The policy of '{host}' is for '{policy.Host}', which the list does not enumerate");
            FuzzAssert.Equal(includeSubdomains, policy.IncludeSubdomains, $"The policy of '{host}' has another includeSubDomains than its entry");
            FuzzAssert.True(mustUpgrade, $"'{host}' has a policy but is not upgraded");
        }

        // A host that is not ASCII is converted to Punycode, which the model does not do
        var key = GetModelKey(host);
        if (key is null)
            return;

        FuzzAssert.Equal(PreloadModel.Entries.ContainsKey(key), hasPolicy, $"TryGetPolicy('{host}') does not agree with the entries of the list");
        FuzzAssert.Equal(ModelMustUpgrade(PreloadModel.Model, key, Start), mustUpgrade, $"MustUpgradeRequest('{host}') does not agree with the entries of the list");
    }

    /// <summary>Parses a Link header, writes its links in a canonical form, and parses them again.</summary>
    [FuzzTarget("http-link-header")]
    [FuzzSeedSource(nameof(GetLinkHeaderSeeds))]
    [FuzzDictionary(nameof(LinkTokens))]
    internal static void LinkHeader(string header)
    {
        var links = LinkHeaderValue.Parse(header).ToList();
        FuzzAssert.True(links.Count <= header.AsSpan().Count('<'), "There are more links than '<'");
        foreach (var link in links)
        {
            FuzzAssert.True(header.Contains(link.Url, StringComparison.Ordinal), $"The URL '{link.Url}' is not in the header");
            FuzzAssert.False(link.Url.AsSpan().ContainsAny('<', '>'), $"The URL '{link.Url}' has a '<' or a '>'");
            FuzzAssert.Equal(link.Url.Trim(), link.Url, "The URL is not trimmed");
            FuzzAssert.Equal(link.GetParameterValue("rel") ?? "", link.Rel, "Rel is not the rel parameter");
            foreach (var relation in link.Rel.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries))
            {
                var expected = links.Find(candidate => candidate.GetParameterValue("anchor") is null && candidate.Rel.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries).Contains(relation, StringComparer.OrdinalIgnoreCase));
                FuzzAssert.True(ReferenceEquals(expected, links.GetLink(relation)), $"GetLink does not return the first link of the response that has the relation '{relation}'");
            }

            foreach (var (name, _) in link.Parameters)
            {
                FuzzAssert.True(name.Length > 0, "A parameter has no name");
                FuzzAssert.False(name.AsSpan().ContainsAny(" \t\r\n=;,"), $"The parameter name '{name}' has a separator");
                FuzzAssert.Equal(name.ToLowerInvariant(), name, $"The parameter name '{name}' is not lowercase");
            }
        }

        var formatted = Format(links);
        var reparsed = LinkHeaderValue.Parse(formatted).ToList();
        FuzzAssert.Equal(formatted, Format(reparsed), "The links written in a canonical form parse to other links");

        using var response = new HttpResponseMessage();
        if (response.Headers.TryAddWithoutValidation("Link", header) && response.Headers.TryGetValues("Link", out var values) && values.SingleOrDefault() == header)
        {
            FuzzAssert.Equal(formatted, Format([.. LinkHeaderValue.Parse(response)]), "The links of the response are not the links of the header");
        }
    }

    private static string Format(List<LinkHeaderValue> links)
    {
        var result = new StringBuilder();
        foreach (var link in links)
        {
            if (result.Length > 0)
            {
                result.Append(", ");
            }

            result.Append('<').Append(link.Url).Append('>');
            foreach (var (name, value) in link.Parameters)
            {
                result.Append("; ").Append(name).Append("=\"").Append(value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"');
            }
        }

        return result.ToString();
    }

    private static bool TryAdd(HstsDomainPolicyCollection policies, string host, DateTimeOffset expiresAt, bool includeSubdomains, bool useMaxAge, ManualClock clock)
    {
        try
        {
            if (useMaxAge)
            {
                policies.Add(host, expiresAt - clock.Now, includeSubdomains);
            }
            else
            {
                policies.Add(host, expiresAt, includeSubdomains);
            }

            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private static string ReadHost(ref ReadOnlySpan<byte> data)
    {
        // 1 to 4 labels, and up to 2 trailing dots
        var shape = FuzzReader.ReadByte(ref data);
        var host = new StringBuilder();
        for (var i = 0; i <= (shape & 3); i++)
        {
            if (i > 0)
            {
                host.Append('.');
            }

            host.Append(FuzzReader.Pick(Labels, FuzzReader.ReadByte(ref data)));
        }

        host.Append('.', (shape >> 2) % 3);
        return host.ToString();
    }

    /// <summary>Gets the key of an ASCII host in the model: lowercase, without its trailing dots.</summary>
    private static string? GetModelKey(string host)
    {
        if (!Ascii.IsValid(host))
            return null;

        return host.TrimEnd('.').ToLowerInvariant();
    }

    /// <summary>A host is upgraded when a policy in effect is for the host itself, or for a parent domain and includes the subdomains.</summary>
    private static bool ModelMustUpgrade(Dictionary<string, (DateTimeOffset ExpiresAt, bool IncludeSubdomains)> model, string host, DateTimeOffset now)
    {
        var start = 0;
        while (true)
        {
            if (model.TryGetValue(host[start..], out var policy) && policy.ExpiresAt >= now && (policy.IncludeSubdomains || start == 0))
                return true;

            var dot = host.AsSpan(start).IndexOf('.');
            if (dot < 0)
                return false;

            start += dot + 1;
        }
    }

    /// <summary>
    /// Parses a header with the grammar of RFC 6797 (section 6.1) and RFC 7230 (tokens, quoted strings, optional
    /// whitespace): <see cref="HeaderKind.Unknown"/> is a header that does not follow the grammar, or that the RFC
    /// leaves open, such as a repeated extension directive or an escape in max-age.
    /// </summary>
    private static (HeaderKind Kind, long MaxAge, bool IncludeSubdomains) ParseStrictTransportSecurity(string header)
    {
        var directives = new List<(string Name, string? Value, bool HasEscape)>();
        var position = 0;
        while (true)
        {
            SkipWhitespace(header, ref position);
            if (position == header.Length)
                break;

            if (header[position] == ';')
            {
                position++;
                continue;
            }

            var name = ReadToken(header, ref position);
            if (name is null)
                return default;

            SkipWhitespace(header, ref position);
            string? value = null;
            var hasEscape = false;
            if (position < header.Length && header[position] == '=')
            {
                position++;
                SkipWhitespace(header, ref position);
                value = position < header.Length && header[position] == '"' ? ReadQuotedString(header, ref position, out hasEscape) : ReadToken(header, ref position);
                if (value is null)
                    return default;

                SkipWhitespace(header, ref position);
            }

            if (position < header.Length && header[position] != ';')
                return default;

            directives.Add((name.ToLowerInvariant(), value, hasEscape));
        }

        var maxAge = directives.Where(directive => directive.Name == "max-age").ToList();
        var includeSubdomains = directives.Where(directive => directive.Name == "includesubdomains").ToList();
        if (maxAge.Count > 1 || includeSubdomains.Count > 1)
            return (HeaderKind.Invalid, 0, false);

        if (directives.GroupBy(directive => directive.Name, StringComparer.Ordinal).Any(group => group.Count() > 1) || includeSubdomains.Any(directive => directive.Value is not null))
            return default;

        if (maxAge.Count == 0)
            return (HeaderKind.Invalid, 0, false);

        var (_, maxAgeValue, maxAgeHasEscape) = maxAge[0];
        if (maxAgeHasEscape || maxAgeValue is null)
            return default;

        if (maxAgeValue.Length == 0 || maxAgeValue.AsSpan().ContainsAnyExceptInRange('0', '9'))
            return (HeaderKind.Invalid, 0, false);

        // delta-seconds has no upper bound
        var seconds = maxAgeValue.TrimStart('0').Length > 18 ? long.MaxValue : long.Parse(maxAgeValue, System.Globalization.CultureInfo.InvariantCulture);
        return (HeaderKind.Valid, seconds, includeSubdomains.Count == 1);

        static void SkipWhitespace(string header, ref int position)
        {
            while (position < header.Length && header[position] is ' ' or '\t')
            {
                position++;
            }
        }

        static string? ReadToken(string header, ref int position)
        {
            var start = position;
            while (position < header.Length && IsTokenCharacter(header[position]))
            {
                position++;
            }

            return position == start ? null : header[start..position];
        }

        static string? ReadQuotedString(string header, ref int position, out bool hasEscape)
        {
            hasEscape = false;
            var value = new StringBuilder();
            position++;
            while (position < header.Length)
            {
                var c = header[position++];
                if (c == '"')
                    return value.ToString();

                if (c == '\\')
                {
                    if (position == header.Length || !IsQuotedPairCharacter(header[position]))
                        return null;

                    hasEscape = true;
                    value.Append(header[position++]);
                }
                else if (c is '\t' or ' ' or '!' or (>= '\x23' and <= '\x5B') or (>= '\x5D' and <= '\x7E') or (>= '\x80' and <= '\xFF'))
                {
                    value.Append(c);
                }
                else
                {
                    return null;
                }
            }

            return null;
        }

        static bool IsTokenCharacter(char c) => char.IsAsciiLetterOrDigit(c) || "!#$%&'*+-.^_`|~".Contains(c, StringComparison.Ordinal);

        static bool IsQuotedPairCharacter(char c) => c is '\t' or ' ' or (>= '\x21' and <= '\x7E') or (>= '\x80' and <= '\xFF');
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHstsHeaderSeeds()
    {
        string[] headers =
        [
            "max-age=31536000",
            "max-age=31536000; includeSubDomains",
            "max-age=31536000; includeSubDomains; preload",
            "max-age=0",
            "MAX-AGE = \"600\" ; INCLUDESUBDOMAINS",
            "includeSubDomains; max-age=63072000",
            "max-age=1; max-age=2",
            "max-age=10; includeSubDomains; includeSubDomains",
            "max-age=99999999999999999999",
            "max-age=abc",
            "max-age=",
            "max-age=60; ext=\"a;includeSubDomains\"",
            "max-age=60; ext=\"a\\\"b\"",
            ";; max-age=60 ;",
            "includeSubDomains",
            "",
        ];
        return headers.Select((header, index) => FuzzSeed.FromText($"header-{index}", header));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHstsPoliciesSeeds()
    {
        // The limit, then operations: an operation byte, a host (shape, labels) and the operands of the operation
        yield return ("add-then-look-up", [3, 0x10, 1, 2, 3, 60, 3, 2, 0, 2, 3, 5, 1, 2, 3, 4, 1, 2, 3]);
        yield return ("expire", [1, 0, 0, 2, 10, 6, 0, 0, 20, 3, 0, 2, 5, 0, 2]);
        yield return ("subdomains", [2, 0x10, 1, 2, 3, 100, 0, 1, 3, 100, 3, 2, 0, 2, 3, 3, 3, 1, 2, 3, 2, 1, 2, 3, 3, 2, 0, 2, 3]);
        yield return ("evict", [0, 0, 0, 0, 10, 0, 0, 1, 10, 0, 0, 4, 10, 0, 1, 1, 3, 10, 3, 0, 0, 3, 0, 1, 7, 0, 0]);
        yield return ("idn", [4, 0, 1, 15, 3, 20, 3, 1, 9, 3, 5, 1, 16, 3, 7, 0, 0]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHstsPreloadSeeds()
    {
        string[] hosts =
        [
            "github.com",
            "www.github.com",
            "sub.github.com",
            "GitHub.COM",
            "github.com.",
            "accounts.google.com",
            "google.com",
            "dev",
            "example.dev",
            "com",
            "example.com",
            "xn--bcher-kva.example",
            "b\u00FCcher.example",
            "a..github.com",
            ".github.com",
            "githu.com",
            "githubb.com",
            "github.co",
            "zzzzzzzz.zzz",
            "0.0",
            "",

            // MustUpgradeRequest encodes the host once and searches its suffixes as prefixes of that encoding: a
            // character no name uses only rules out the suffixes that hold it, and a suffix that no name extends
            // rules out the longer ones
            "a!b.github.com",
            "github.a!b",
            "x.y.z.w.github.com",
            "bbc.co.uk",
            "news.bbc.co.uk",
            "www.example.com",
            "api.contoso.com",
            "bucket.s3.amazonaws.com",
            "10.0.0.1",
            string.Concat(Enumerable.Repeat("a.", 120)) + "github.com",
        ];
        return hosts.Select((host, index) => FuzzSeed.FromText($"host-{index}", host));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetHstsRedirectSeeds()
    {
        string[] chains =
        [
            "http://example.com/start\nhttp://other.example/final",
            "http://example.com/start\nhttps://example.com/final",
            "http://example.com/start\nhttp://example.com:8080/final",
            "http://example.com/start\n/final",
            "http://example.com/start\nhttp://EXAMPLE.com:80/final",
            "http://example.com/start\nhttp://hsts.example/final",
            "http://hsts.example/start\nhttp://hsts.example/final",
            "http://hsts.example/start\nhttps://hsts.example:443/final",
            "https://example.com/start\nhttp://example.com/final",
            "http://example.com/start\n/a\n/b\nhttp://other.example/c\n/d",
            "http://example.com/start\nhttp://other.example/a\nhttp://example.com/b",
            "http://b\u00FCcher.example/\nhttp://xn--bcher-kva.example/x",
            "http://example.com/#fragment\n/x",
            "http://[::1]:8080/\nhttp://[::1]:8080/x\nhttp://127.0.0.1:8080/y",
            "http://user:password@example.com/\nhttp://other@example.com/x",
            "http://example.com/start\nftp://example.com/x",
            "http://example.com/start\n//other.example/x",
            "http://example.com/start\n",
            "not a uri\nhttp://other.example/",
            "ws://hsts.example/start\nhttp://hsts.example/final",
            "ws://example.com:80/start\nhttps://example.com/final",
            "wss://example.com/start\nhttp://example.com/final",
            "wss://hsts.example:8080/start\n/final\nws://hsts.example/x",
        ];

        for (var i = 0; i < chains.Length; i++)
        {
            for (byte credentials = 0; credentials < 4; credentials++)
            {
                yield return FuzzSeed.FromText($"redirect-{i}-{credentials}", [credentials, (byte)(i % RedirectStatusCodes.Length)], chains[i]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetLinkHeaderSeeds()
    {
        string[] headers =
        [
            "</style.css>; rel=preload; as=style; fetchpriority=\"high\"",
            "<sample>; rel=abc, <plop>; rel\t=\"d\\\"e;f,\"; title = test title; abc",
            "<a>; rel=prev, <b>;rel=next",
            "<https://api.github.com/repositories/1/issues?page=2>; rel=\"next\", <https://api.github.com/repositories/1/issues?page=5>; rel=\"last\"",
            "<http://example.org/>; rel=\"start http://example.net/relation/other\"",
            "<a>; abc\r\n; def",
            "<a>; Rel=next; TITLE=hello",
            "<a,b>; rel=\"x\\\\\", junk, <c",
            "<>; =v; ;; rel=",
            "</TheBook/chapter2>; rel=\"previous\"; title*=UTF-8'de'letztes%20Kapitel",
            "</other/2>; rel=\"next\"; anchor=\"/other\", </page2>; rel=\"next\"",
        ];
        return headers.Select((header, index) => FuzzSeed.FromText($"link-{index}", header));
    }

    private enum HeaderKind
    {
        Unknown,
        Valid,
        Invalid,
    }

    private enum RedirectCredentials
    {
        NetworkCredential,
        DefaultCredentials,
        CredentialCache,
        ExplicitRedirections,
    }

    private sealed record RedirectRun(List<(Uri Uri, bool HasAuthorization)> Requests, HttpStatusCode StatusCode, bool IsRefused);

    /// <summary>Answers the requests with redirects to the locations, in order, then with 200, and records them.</summary>
    private sealed class RedirectRecorder(HttpStatusCode statusCode, string[] locations) : DelegatingHandler
    {
        public List<(Uri Uri, bool HasAuthorization)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Send(request, cancellationToken));

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request.RequestUri!, request.Headers.Authorization is not null || request.Headers.ProxyAuthorization is not null));

            var index = Requests.Count - 1;
            var response = new HttpResponseMessage(index < locations.Length ? statusCode : HttpStatusCode.OK) { RequestMessage = request };
            if (index < locations.Length)
            {
                // The header is parsed as it is when it comes from the network: an invalid value reads as no Location
                response.Headers.TryAddWithoutValidation("Location", locations[index]);
            }

            return response;
        }
    }

    /// <summary>A collection that has only the preload list, and the entries the list enumerates, built once.</summary>
    private static class PreloadModel
    {
        public static readonly HstsDomainPolicyCollection Policies = new(includePreloadDomains: true);

        public static readonly Dictionary<string, bool> Entries = Policies.ToDictionary(policy => policy.Host, policy => policy.IncludeSubdomains, StringComparer.Ordinal);

        public static readonly Dictionary<string, (DateTimeOffset ExpiresAt, bool IncludeSubdomains)> Model = Entries.ToDictionary(entry => entry.Key, entry => (DateTimeOffset.MaxValue, entry.Value), StringComparer.Ordinal);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Answers every request with a response that has the header.</summary>
    private sealed class HeaderHandler(string header) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.OK) { RequestMessage = request };
            response.Headers.TryAddWithoutValidation("Strict-Transport-Security", header);
            return Task.FromResult(response);
        }
    }
}
