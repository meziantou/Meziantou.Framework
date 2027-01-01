using System.Reflection;

namespace Meziantou.Framework.Uri.Tests;

public sealed class PublicSuffixListTests
{
    public static TheoryData<string?, string?> OfficialTestSuite()
    {
        var data = new TheoryData<string?, string?>();
        using var stream = typeof(PublicSuffixListTests).GetTypeInfo().Assembly.GetManifestResourceStream("public_suffix_tests.txt");
        Assert.NotNull(stream);

        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            line = line.Trim();
            if (line.Length is 0 || line.StartsWith("//", StringComparison.Ordinal))
                continue;

            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            Assert.HasCount(2, parts);
            data.Add(ParseValue(parts[0]), ParseValue(parts[1]));
        }

        return data;

        static string? ParseValue(string value) => value is "null" ? null : value;
    }

    [Theory]
    [MemberData(nameof(OfficialTestSuite))]
    public void GetRegistrableDomain_OfficialTestSuite(string? domain, string? expected)
    {
        Assert.Equal(expected, PublicSuffixList.GetRegistrableDomain(domain));
    }

    [Fact]
    public void ReadmeExample_Usage()
    {
        #region PublicSuffixList_Usage
        // Get the registrable domain (eTLD+1)
        Assert.Equal("example.co.uk", PublicSuffixList.GetRegistrableDomain("www.example.co.uk"));
        Assert.Null(PublicSuffixList.GetRegistrableDomain("co.uk"));

        // Get the public suffix (eTLD)
        Assert.Equal("co.uk", PublicSuffixList.GetPublicSuffix("www.example.co.uk"));

        // Test if a domain is a public suffix
        Assert.True(PublicSuffixList.IsPublicSuffix("co.uk"));
        Assert.False(PublicSuffixList.IsPublicSuffix("example.com"));

        // Decompose a domain name
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.a.example.co.uk", out DomainInfo info));
        Assert.Equal("co.uk", info.PublicSuffix);
        Assert.Equal("example.co.uk", info.RegistrableDomain);
        Assert.Equal("www.a", info.Subdomain);
        Assert.Equal(PublicSuffixRuleSources.Icann, info.Source);
        Assert.True(info.IsKnownPublicSuffix);

        // A Uri can be used directly
        Assert.True(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://www.example.co.uk/path"), out _));
        #endregion
    }

    [Fact]
    public void ReadmeExample_RuleSources()
    {
        #region PublicSuffixList_RuleSources
        // blogspot.com is a private rule
        Assert.Equal("foo.blogspot.com", PublicSuffixList.GetRegistrableDomain("foo.blogspot.com"));
        Assert.Equal("blogspot.com", PublicSuffixList.GetRegistrableDomain("foo.blogspot.com", PublicSuffixRuleSources.Icann));
        #endregion
    }

    [Fact]
    public void GetPublicSuffix_MultiLabelSuffix()
    {
        Assert.Equal("co.uk", PublicSuffixList.GetPublicSuffix("www.example.co.uk"));
    }

    [Fact]
    public void TryGetDomainInfo_SplitsTheDomain()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.a.example.co.uk", out var domainInfo));
        Assert.Equal("www.a.example.co.uk", domainInfo.Domain);
        Assert.Equal("co.uk", domainInfo.PublicSuffix);
        Assert.Equal("example.co.uk", domainInfo.RegistrableDomain);
        Assert.Equal("www.a", domainInfo.Subdomain);
        Assert.Equal(PublicSuffixRuleSources.Icann, domainInfo.Source);
        Assert.True(domainInfo.IsKnownPublicSuffix);
    }

    [Fact]
    public void TryGetDomainInfo_NoSubdomain()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("example.com", out var domainInfo));
        Assert.Equal("example.com", domainInfo.RegistrableDomain);
        Assert.Null(domainInfo.Subdomain);
    }

    [Fact]
    public void TryGetDomainInfo_DomainIsAPublicSuffix()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("co.uk", out var domainInfo));
        Assert.Equal("co.uk", domainInfo.PublicSuffix);
        Assert.Null(domainInfo.RegistrableDomain);
        Assert.Null(domainInfo.Subdomain);
    }

    [Fact]
    public void TryGetDomainInfo_UnknownTopLevelDomainUsesTheImplicitRule()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.example.unknowntld", out var domainInfo));
        Assert.Equal("unknowntld", domainInfo.PublicSuffix);
        Assert.Equal("example.unknowntld", domainInfo.RegistrableDomain);
        Assert.False(domainInfo.IsKnownPublicSuffix);
        Assert.Equal(PublicSuffixRuleSources.None, domainInfo.Source);
    }

    [Fact]
    public void TryGetDomainInfo_WildcardRule()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.example.kawasaki.jp", out var domainInfo));
        Assert.Equal("example.kawasaki.jp", domainInfo.PublicSuffix);
        Assert.Equal("www.example.kawasaki.jp", domainInfo.RegistrableDomain);
    }

    [Fact]
    public void TryGetDomainInfo_ExceptionRule()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.city.kawasaki.jp", out var domainInfo));
        Assert.Equal("kawasaki.jp", domainInfo.PublicSuffix);
        Assert.Equal("city.kawasaki.jp", domainInfo.RegistrableDomain);
    }

    [Fact]
    public void TryGetDomainInfo_TrailingDot()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.example.com.", out var domainInfo));
        Assert.Equal("www.example.com", domainInfo.Domain);
        Assert.Equal("example.com", domainInfo.RegistrableDomain);
    }

    [Fact]
    public void TryGetDomainInfo_Uri()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://www.example.co.uk/path?q=1"), out var domainInfo));
        Assert.Equal("example.co.uk", domainInfo.RegistrableDomain);
    }

    [Fact]
    public void TryGetDomainInfo_UriWithIPAddress()
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://127.0.0.1/"), out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("page")]
    [InlineData("/page")]
    [InlineData("?q=1")]
    [InlineData("example.com")]
    [InlineData("//example.com/")]
    public void TryGetDomainInfo_RelativeUri(string uri)
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(new System.Uri(uri, UriKind.Relative), out var domainInfo));
        Assert.Equal(default, domainInfo);
    }

    [Theory]
    [InlineData("mailto:")]
    [InlineData("file:///")]
    [InlineData("file:///page")]
    [InlineData("urn:isbn:0451450523")]
    public void TryGetDomainInfo_AbsoluteUriWithoutHost(string uri)
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(new System.Uri(uri, UriKind.Absolute), out var domainInfo));
        Assert.Equal(default, domainInfo);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData(".")]
    [InlineData(".com")]
    [InlineData("example..com")]
    public void TryGetDomainInfo_InvalidDomain(string? domain)
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(domain, out _));
        Assert.Null(PublicSuffixList.GetPublicSuffix(domain));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(domain));
        Assert.False(PublicSuffixList.IsPublicSuffix(domain));
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("", ".")]
    [InlineData("", ".com")]
    [InlineData("", ".com.")]
    [InlineData("www.", ".com")]
    [InlineData("www.", "")]
    [InlineData("www.", ".example.com")]
    [InlineData("", ".\u98DF\u72EE.com")]
    public void TryGetDomainInfo_LabelLength(string prefix, string suffix)
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo(prefix + new string('a', 63) + suffix, out _));

        var domain = prefix + new string('a', 64) + suffix;
        Assert.False(PublicSuffixList.TryGetDomainInfo(domain, out var info));
        Assert.Equal(default, info);
        Assert.Null(PublicSuffixList.GetPublicSuffix(domain));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(domain));
        Assert.False(PublicSuffixList.IsPublicSuffix(domain));
    }

    [Fact]
    public void TryGetDomainInfo_LabelLength_UsesTheAsciiForm()
    {
        // The ASCII form of the label has 63 characters with 55 times "a"
        Assert.True(PublicSuffixList.TryGetDomainInfo("\u00E9" + new string('a', 55) + ".com", out _));
        Assert.False(PublicSuffixList.TryGetDomainInfo("\u00E9" + new string('a', 56) + ".com", out _));
    }

    [Fact]
    public void TryGetDomainInfo_UppercaseInternationalizedDomain()
    {
        const string Domain = "WWW.B\u00DCCHER.DE";
        Assert.True(PublicSuffixList.TryGetDomainInfo(Domain, out var info));
        Assert.Equal("www.b\u00FCcher.de", info.Domain);
        Assert.Equal("de", info.PublicSuffix);
        Assert.Equal("b\u00FCcher.de", info.RegistrableDomain);
        Assert.Equal("www", info.Subdomain);
        Assert.Equal("de", PublicSuffixList.GetPublicSuffix(Domain));
        Assert.Equal("b\u00FCcher.de", PublicSuffixList.GetRegistrableDomain(Domain));
        Assert.False(PublicSuffixList.IsPublicSuffix(Domain));
    }

    [Theory]
    [InlineData("")]
    [InlineData(".")]
    public void TryGetDomainInfo_MaximumLength(string suffix)
    {
        // 127 labels of 1 character and 126 dots: 253 characters
        var domain = string.Join('.', Enumerable.Repeat("A", 127));
        Assert.HasCount(253, domain);

        Assert.True(PublicSuffixList.TryGetDomainInfo(domain + suffix, out var info));
        Assert.Equal(domain.ToLowerInvariant(), info.Domain);
        Assert.Equal("a", info.PublicSuffix);
        Assert.Equal("a.a", info.RegistrableDomain);
        Assert.Equal("a", PublicSuffixList.GetPublicSuffix(domain + suffix));
        Assert.Equal("a.a", PublicSuffixList.GetRegistrableDomain(domain + suffix));
    }

    public static TheoryData<string> TooLongDomains() => new()
    {
        "a" + string.Join('.', Enumerable.Repeat("a", 127)), // 254 characters
        string.Join('.', Enumerable.Repeat("a", 128)),
    };

    [Theory]
    [MemberData(nameof(TooLongDomains))]
    public void TryGetDomainInfo_TooLong(string domain)
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(domain, out var info));
        Assert.Equal(default, info);
        Assert.Null(PublicSuffixList.GetPublicSuffix(domain));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(domain));
        Assert.False(PublicSuffixList.IsPublicSuffix(domain));
    }

    [Theory]
    [InlineData("\uD800.com")]
    [InlineData("www.\uDC00.com")]
    public void TryGetDomainInfo_UnpairedSurrogate(string domain)
    {
        AssertIsNotADomain(domain);
    }

    [Theory]
    [InlineData("192.168.1.1")]
    [InlineData("127.0.0.1")]
    [InlineData("127.0.0.1.")]
    [InlineData("127.1")]
    [InlineData("1")]
    [InlineData("0x7f.1")]
    [InlineData("127.0.0.0x1")]
    [InlineData("0X7F000001")]
    // The digits of other scripts are mapped to ASCII
    [InlineData("127.0.0.\uFF11")]
    [InlineData("127\u30020\u30020\u30021")]
    // Not valid IPv4 addresses, but not domain names either
    [InlineData("256.256.256.256")]
    [InlineData("1.2.3.4.5")]
    [InlineData("example.1")]
    [InlineData("example.09")]
    [InlineData("example.0x")]
    public void TryGetDomainInfo_LastLabelIsANumber(string domain)
    {
        AssertIsNotADomain(domain);
        if (System.Uri.TryCreate("https://" + domain + "/", UriKind.Absolute, out var uri))
        {
            Assert.False(PublicSuffixList.TryGetDomainInfo(uri, out _));
        }
    }

    [Theory]
    [InlineData("1.2.3.4.com", "4.com")]
    [InlineData("127.0.0.1.example", "1.example")]
    [InlineData("example.1a", "example.1a")]
    [InlineData("example.0xg", "example.0xg")]
    [InlineData("example.08a", "example.08a")]
    public void GetRegistrableDomain_NumbersInOtherLabels(string domain, string expected)
    {
        Assert.Equal(expected, PublicSuffixList.GetRegistrableDomain(domain));
    }

    [Theory]
    [InlineData("www.example\u3002co\u3002uk")]
    [InlineData("www\uFF0Eexample\uFF0Eco\uFF0Euk\uFF0E")]
    [InlineData("www\uFF61example\uFF61co\uFF61uk\uFF61")]
    public void TryGetDomainInfo_InternationalizedDots(string domain)
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo(domain, out var info));
        Assert.Equal("www.example.co.uk", info.Domain);
        Assert.Equal("co.uk", info.PublicSuffix);
        Assert.Equal("example.co.uk", info.RegistrableDomain);
        Assert.Equal("www", info.Subdomain);
        Assert.False(PublicSuffixList.TryGetDomainInfo("a\u3002." + domain, out _));
    }

    [Theory]
    // Breaks the bidirectional rule
    [InlineData("\u05D0b.com")]
    // A label that is not valid, next to a label that needs the conversion
    [InlineData("xn--a.\u00E9.com")]
    [InlineData("xn--.\u00E9.com")]
    // The ASCII form has more than 253 characters
    [InlineData("\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9.\u00E9")]
    // Mapped to several labels
    [InlineData("a\u2025b.com")]
    public void TryGetDomainInfo_InvalidInternationalizedDomain(string domain)
    {
        AssertIsNotADomain(domain);
    }

    [Fact]
    public void IsPublicSuffix_UnicodeFormOfEveryInternationalizedRule()
    {
        var count = 0;
        foreach (var rule in Encoding.ASCII.GetString([.. PublicSuffixRules.Icann, (byte)' ', .. PublicSuffixRules.Private]).Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (!rule.Contains("xn--", StringComparison.Ordinal) || rule[0] is '*' or '!')
                continue;

            var unicode = UnicodeIdna.ToUnicode(rule, out var hasErrors);
            Assert.False(hasErrors, rule);
            Assert.True(PublicSuffixList.IsPublicSuffix(unicode), rule);
            Assert.True(PublicSuffixList.IsPublicSuffix(rule), rule);
            count++;
        }

        Assert.True(count > 100);
    }

    private static void AssertIsNotADomain(string domain)
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(domain, out var info), domain);
        Assert.Equal(default, info);
        Assert.Null(PublicSuffixList.GetPublicSuffix(domain));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(domain));
        Assert.False(PublicSuffixList.IsPublicSuffix(domain));
    }

    [Fact]
    public void NullDomainDoesNotThrow()
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo(domain: null, out var domainInfo));
        Assert.Null(domainInfo.RegistrableDomain);
        Assert.Null(domainInfo.Subdomain);
        Assert.Equal("", domainInfo.Domain);
        Assert.Equal("", domainInfo.PublicSuffix);
        Assert.Null(PublicSuffixList.GetPublicSuffix(domain: null));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(domain: null));
        Assert.False(PublicSuffixList.IsPublicSuffix(domain: null));
    }

    [Fact]
    public void EmptySpanDoesNotThrow()
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo([], out _));
        Assert.Null(PublicSuffixList.GetPublicSuffix([]));
        Assert.Null(PublicSuffixList.GetRegistrableDomain([]));
        Assert.False(PublicSuffixList.IsPublicSuffix([]));
    }

    [Fact]
    public void TryGetDomainInfo_NullUriThrows()
    {
        Assert.Throws<ArgumentNullException>(() => PublicSuffixList.TryGetDomainInfo((System.Uri)null!, out _));
    }

    [Fact]
    public void GetRegistrableDomain_PrivateRule()
    {
        Assert.Equal("foo.blogspot.com", PublicSuffixList.GetRegistrableDomain("www.foo.blogspot.com"));
    }

    [Fact]
    public void GetRegistrableDomain_PrivateRuleIsIgnoredWhenOnlyIcannIsRequested()
    {
        Assert.Equal("blogspot.com", PublicSuffixList.GetRegistrableDomain("www.foo.blogspot.com", PublicSuffixRuleSources.Icann));
    }

    [Fact]
    public void TryGetDomainInfo_ReportsThePrivateSection()
    {
        Assert.True(PublicSuffixList.TryGetDomainInfo("foo.blogspot.com", out var domainInfo));
        Assert.Equal("blogspot.com", domainInfo.PublicSuffix);
        Assert.Equal(PublicSuffixRuleSources.Private, domainInfo.Source);
    }

    [Fact]
    public void TryGetDomainInfo_NoSourceMatchesNothing()
    {
        Assert.False(PublicSuffixList.TryGetDomainInfo("example.com", out _, PublicSuffixRuleSources.None));
    }

    [Theory]
    [InlineData("com", true)]
    [InlineData("co.uk", true)]
    [InlineData("blogspot.com", true)]
    [InlineData("example.com", false)]
    [InlineData("unknowntld", false)]
    public void IsPublicSuffix(string domain, bool expected)
    {
        Assert.Equal(expected, PublicSuffixList.IsPublicSuffix(domain));
    }

    [Fact]
    public void IsPublicSuffix_PrivateRuleIsIgnoredWhenOnlyIcannIsRequested()
    {
        Assert.False(PublicSuffixList.IsPublicSuffix("blogspot.com", PublicSuffixRuleSources.Icann));
    }

    [Fact]
    public void GetPublicSuffix_IsCaseInsensitive()
    {
        Assert.Equal("com", PublicSuffixList.GetPublicSuffix("WwW.Example.COM"));
    }

    [Fact]
    public void GetPublicSuffix_Span()
    {
        Assert.Equal("co.uk", PublicSuffixList.GetPublicSuffix("www.example.co.uk".AsSpan()));
    }

    [Fact]
    public void EmbeddedListIsLoaded()
    {
        Assert.True(PublicSuffixList.RuleCount > 5000);
        Assert.True(PublicSuffixList.LastUpdated > new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public void Documentation_SameSite()
    {
        #region PublicSuffixList_SameSite
        static bool IsSameSite(string host1, string host2)
        {
            var site1 = PublicSuffixList.GetRegistrableDomain(host1);
            var site2 = PublicSuffixList.GetRegistrableDomain(host2);
            return site1 is not null && site1 == site2;
        }

        Assert.True(IsSameSite("www.example.co.uk", "shop.example.co.uk"));
        Assert.False(IsSameSite("example.co.uk", "contoso.co.uk"));

        // github.io is a public suffix: two sites hosted there are different sites
        Assert.False(IsSameSite("alice.github.io", "bob.github.io"));

        // An IP address has no registrable domain
        Assert.False(IsSameSite("127.0.0.1", "10.0.0.1"));
        #endregion
    }

    [Fact]
    public void Documentation_Normalization()
    {
        #region PublicSuffixList_Normalization
        // The domain is lower-cased and a trailing dot is ignored
        Assert.True(PublicSuffixList.TryGetDomainInfo("WWW.Example.COM.", out var info));
        Assert.Equal("www.example.com", info.Domain);
        Assert.Equal("example.com", info.RegistrableDomain);

        // A top-level domain that is not in the list is still a public suffix, by the implicit "*" rule
        Assert.True(PublicSuffixList.TryGetDomainInfo("www.example.unknowntld", out var unknown));
        Assert.Equal("unknowntld", unknown.PublicSuffix);
        Assert.Equal("example.unknowntld", unknown.RegistrableDomain);
        Assert.False(unknown.IsKnownPublicSuffix);
        Assert.Equal(PublicSuffixRuleSources.None, unknown.Source);
        Assert.False(PublicSuffixList.IsPublicSuffix("unknowntld"));

        // A value that is not a domain name
        Assert.False(PublicSuffixList.TryGetDomainInfo("example..com", out _));
        Assert.Null(PublicSuffixList.GetRegistrableDomain(""));

        // An IP address is not a domain name
        Assert.False(PublicSuffixList.TryGetDomainInfo("192.168.1.1", out _));
        Assert.False(PublicSuffixList.TryGetDomainInfo(new System.Uri("https://192.168.1.1/"), out _));
        #endregion
    }
}
