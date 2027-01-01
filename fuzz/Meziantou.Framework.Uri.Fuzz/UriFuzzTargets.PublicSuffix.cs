using System.Text;
using Meziantou.Framework;
using Meziantou.Framework.Fuzzing;

namespace UriFuzz;

public static partial class UriFuzzTargets
{
    /// <summary>
    /// Decomposes a domain with the Public Suffix List. It never throws, and the string, span, and single-value overloads agree.
    /// The public suffix and the registrable domain are suffixes of the normalized domain on a label boundary, the registrable
    /// domain is one label followed by the public suffix, and the subdomain followed by the registrable domain is the domain.
    /// The decomposition of the normalized domain, with or without a trailing dot or in upper case, is the same.
    /// </summary>
    [FuzzTarget("uri-public-suffix")]
    [FuzzSeedSource(nameof(GetPublicSuffixSeeds))]
    [FuzzDictionary(nameof(DomainTokens))]
    internal static void PublicSuffixTarget(byte sourcesByte, string domain)
    {
        var sources = (PublicSuffixRuleSources)(sourcesByte & (byte)PublicSuffixRuleSources.All);

        var isValid = PublicSuffixList.TryGetDomainInfo(domain, out var info, sources);
        FuzzAssert.Equal(isValid, PublicSuffixList.TryGetDomainInfo(domain.AsSpan(), out var spanInfo, sources), "The string and span overloads disagree on the validity");
        FuzzAssert.Equal(info, spanInfo, "The string and span overloads give different decompositions");
        FuzzAssert.Equal(isValid ? info.PublicSuffix : null, PublicSuffixList.GetPublicSuffix(domain, sources), "GetPublicSuffix disagrees with TryGetDomainInfo");
        FuzzAssert.Equal(isValid ? info.RegistrableDomain : null, PublicSuffixList.GetRegistrableDomain(domain, sources), "GetRegistrableDomain disagrees with TryGetDomainInfo");
        FuzzAssert.Equal(isValid && info.IsKnownPublicSuffix && info.RegistrableDomain is null, PublicSuffixList.IsPublicSuffix(domain, sources), "IsPublicSuffix disagrees with TryGetDomainInfo");
        CheckUriDomainInfo(domain, isValid, sources);
        CheckRelativeUriDomainInfo(domain, sources);
        if (!isValid)
        {
            FuzzAssert.Equal(default, info, "An invalid domain has a decomposition");
            return;
        }

        FuzzAssert.True(sources is not PublicSuffixRuleSources.None, "A domain is valid without any rule source");
        var dotted = domain.Replace('\u3002', '.').Replace('\uFF0E', '.').Replace('\uFF61', '.');
        var expectedDomain = (dotted.EndsWith('.', StringComparison.Ordinal) ? dotted[..^1] : dotted).ToLowerInvariant();
        FuzzAssert.Equal(expectedDomain, info.Domain, "The domain is not normalized");
        if (Ascii.IsValid(info.Domain))
        {
            FuzzAssert.True(info.Domain.Length <= 253 && info.Domain.Split('.').All(label => label.Length is > 0 and <= 63), $"The length of the domain {FuzzAssert.Format(info.Domain)} or of one of its labels is not valid");
        }

        FuzzAssert.False(System.Net.IPAddress.TryParse(info.Domain, out _), $"The IP address {FuzzAssert.Format(info.Domain)} has a decomposition");

        FuzzAssert.Equal(info.IsKnownPublicSuffix, info.Source is not PublicSuffixRuleSources.None, "IsKnownPublicSuffix disagrees with Source");
        FuzzAssert.True((info.Source & ~sources) is PublicSuffixRuleSources.None && info.Source is not PublicSuffixRuleSources.All, $"The source {info.Source} is not one of {sources}");
        FuzzAssert.True(IsLabelSuffix(info.Domain, info.PublicSuffix), $"The public suffix {FuzzAssert.Format(info.PublicSuffix)} is not a suffix of {FuzzAssert.Format(info.Domain)}");
        if (info.RegistrableDomain is null)
        {
            FuzzAssert.Equal(info.Domain, info.PublicSuffix, "A domain without a registrable domain is not a public suffix");
            FuzzAssert.Equal(null, info.Subdomain, "A domain without a registrable domain has a subdomain");
        }
        else
        {
            FuzzAssert.True(IsLabelSuffix(info.Domain, info.RegistrableDomain), $"The registrable domain {FuzzAssert.Format(info.RegistrableDomain)} is not a suffix of {FuzzAssert.Format(info.Domain)}");
            FuzzAssert.True(info.RegistrableDomain.Length > info.PublicSuffix.Length && IsLabelSuffix(info.RegistrableDomain, info.PublicSuffix), $"The registrable domain {FuzzAssert.Format(info.RegistrableDomain)} does not end with the public suffix");
            FuzzAssert.False(info.RegistrableDomain[..^(info.PublicSuffix.Length + 1)].Contains('.', StringComparison.Ordinal), $"The registrable domain {FuzzAssert.Format(info.RegistrableDomain)} has more than one label before the public suffix");
            var expectedSubdomain = info.Domain.Length == info.RegistrableDomain.Length ? null : info.Domain[..^(info.RegistrableDomain.Length + 1)];
            FuzzAssert.Equal(expectedSubdomain, info.Subdomain, "The subdomain is not the labels before the registrable domain");
        }

        FuzzAssert.True(PublicSuffixList.TryGetDomainInfo(info.Domain, out var normalized, sources), $"The normalized domain {FuzzAssert.Format(info.Domain)} is not valid");
        FuzzAssert.Equal(info, normalized, "The normalized domain has another decomposition");
        FuzzAssert.True(PublicSuffixList.TryGetDomainInfo(info.Domain + ".", out var fullyQualified, sources), "The fully-qualified domain is not valid");
        FuzzAssert.Equal(info, fullyQualified, "The fully-qualified domain has another decomposition");

        var upper = string.Create(info.Domain.Length, info.Domain, (span, value) =>
        {
            for (var i = 0; i < value.Length; i++)
            {
                span[i] = char.IsAsciiLetterLower(value[i]) ? (char)(value[i] - 'a' + 'A') : value[i];
            }
        });
        FuzzAssert.True(PublicSuffixList.TryGetDomainInfo(upper, out var upperInfo, sources), "The upper-case domain is not valid");
        FuzzAssert.Equal(info, upperInfo, "The upper-case domain has another decomposition");
    }

    /// <summary>
    /// The Uri overload decomposes the host of the URI when it is a domain name, and nothing else. The string overload does
    /// not decompose a host that a URI reads as an IP address either. The Unicode host and
    /// its ASCII form (<see cref="System.Uri.IdnHost"/>) have the same public suffix rule, which covers the same labels.
    /// </summary>
    private static void CheckUriDomainInfo(string domain, bool isDomainValid, PublicSuffixRuleSources sources)
    {
        if (!System.Uri.TryCreate("http://" + domain + "/", UriKind.Absolute, out var uri))
            return;

        var isValid = PublicSuffixList.TryGetDomainInfo(uri, out var info, sources);
        if (uri.HostNameType is not UriHostNameType.Dns)
        {
            FuzzAssert.False(isDomainValid && uri.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6, $"The IP address {FuzzAssert.Format(domain)} has a decomposition");
            FuzzAssert.False(isValid, $"The host {FuzzAssert.Format(uri.Host)} of type {uri.HostNameType} has a decomposition");
            FuzzAssert.Equal(default, info, "An invalid host has a decomposition");
            return;
        }

        FuzzAssert.Equal(isValid, PublicSuffixList.TryGetDomainInfo(uri.Host, out var hostInfo, sources), $"The Uri overload and the string overload disagree on the validity of the host {FuzzAssert.Format(uri.Host)}");
        FuzzAssert.Equal(hostInfo, info, $"The Uri overload and the string overload give different decompositions of the host {FuzzAssert.Format(uri.Host)}");

        // Uri.IdnHost converts with IdnMapping, whose version of UTS #46 is the one of ICU. Only the hosts that both accept are compared
        string idnHost;
        try
        {
#pragma warning disable MFGS0001
            idnHost = uri.IdnHost;
#pragma warning restore MFGS0001
        }
        catch (UriFormatException)
        {
            // Uri accepts some hosts that its IDNA conversion rejects
            return;
        }

        if (isValid && PublicSuffixList.TryGetDomainInfo(idnHost, out var idnInfo, sources))
        {
            FuzzAssert.Equal(info.Source, idnInfo.Source, $"The host {FuzzAssert.Format(uri.Host)} and its ASCII form {FuzzAssert.Format(idnHost)} do not have the same rule source");
            FuzzAssert.Equal(info.IsKnownPublicSuffix, idnInfo.IsKnownPublicSuffix, $"The host {FuzzAssert.Format(uri.Host)} and its ASCII form {FuzzAssert.Format(idnHost)} disagree on IsKnownPublicSuffix");
            FuzzAssert.Equal(CountLabels(info.PublicSuffix), CountLabels(idnInfo.PublicSuffix), $"The public suffixes of the host {FuzzAssert.Format(uri.Host)} and of its ASCII form {FuzzAssert.Format(idnHost)} do not have the same number of labels");
            FuzzAssert.Equal(info.RegistrableDomain is null, idnInfo.RegistrableDomain is null, $"The host {FuzzAssert.Format(uri.Host)} and its ASCII form {FuzzAssert.Format(idnHost)} disagree on having a registrable domain");
        }

        static int CountLabels(string value) => value.Count(c => c is '.') + 1;
    }

    /// <summary>A relative URI has no host, so it has no decomposition, even when its text is a domain name.</summary>
    private static void CheckRelativeUriDomainInfo(string value, PublicSuffixRuleSources sources)
    {
        if (!System.Uri.TryCreate(value, UriKind.Relative, out var uri))
            return;

        FuzzAssert.False(PublicSuffixList.TryGetDomainInfo(uri, out var info, sources), $"The relative URI {FuzzAssert.Format(value)} has a decomposition");
        FuzzAssert.Equal(default, info, "A relative URI has a decomposition");
    }

    private static bool IsLabelSuffix(string domain, string suffix)
        => suffix.Length > 0 && domain.EndsWith(suffix, StringComparison.Ordinal) && (domain.Length == suffix.Length || domain[^(suffix.Length + 1)] is '.');

    private static IEnumerable<(string Name, byte[] Data)> GetPublicSuffixSeeds()
    {
        yield return ("empty", Array.Empty<byte>());
        var source = FuzzResources.ReadText(typeof(UriFuzzTargets).Assembly, "public_suffix_tests.txt");
        foreach (var line in source.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.Length is 0 || trimmed.StartsWith("//", StringComparison.Ordinal))
                continue;

            var domain = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries)[0];
            if (domain is "null")
                continue;

            for (var sources = 1; sources <= 3; sources++)
            {
                yield return FuzzSeed.FromText("psl-" + sources, [(byte)sources], domain);
            }
        }

        foreach (var length in new[] { 63, 64 })
        {
            var label = new string('a', length);
            yield return FuzzSeed.FromText("label-length", [(byte)PublicSuffixRuleSources.All], label + ".com");
            yield return FuzzSeed.FromText("label-length", [(byte)PublicSuffixRuleSources.All], "www." + label);
            yield return FuzzSeed.FromText("label-length", [(byte)PublicSuffixRuleSources.All], label + ".\u98DF\u72EE.com");
        }

        foreach (var host in new[] { "192.168.1.1", "127.1", "0x7f.1", "example.0x1", "1.2.3.4.5", "example.1a", "www.example\u3002co\uFF0Euk\uFF61", "\u05D0b.com", "xn--a.\u00E9" })
        {
            yield return FuzzSeed.FromText("host", [(byte)PublicSuffixRuleSources.All], host);
        }

        foreach (var relativeUri in new[] { "page", "/page", "?q=1", "//example.com/" })
        {
            yield return FuzzSeed.FromText("relative-uri", [(byte)PublicSuffixRuleSources.All], relativeUri);
        }

        foreach (var literal in GetStringLiterals("PublicSuffixListTests.cs"))
        {
            yield return FuzzSeed.FromText("literal", [(byte)PublicSuffixRuleSources.All], literal);
        }
    }
}
