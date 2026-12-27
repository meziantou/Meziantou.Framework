using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.DnsFilter.Tests;

public sealed class DnsFilterEngineTests
{
    [Fact]
    public void ReadmeExample_HostsFile()
    {
        #region DnsFilter_HostsFile
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            0.0.0.0 ads.example.com
            0.0.0.0 tracking.example.org
            """, DnsFilterListFormat.Hosts);

        var engine = new DnsFilterEngine(ruleSet);
        var result = engine.Evaluate("ads.example.com");
        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Block, result.Action);

        // An unmatched query returns DnsFilterAction.None, never Block.
        Assert.Equal(DnsFilterAction.None, engine.Evaluate("example.com").Action);
        #endregion
    }

    [Fact]
    public void ReadmeExample_AdGuard()
    {
        #region DnsFilter_AdGuard
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||ads.example.com^
            ||tracking.example.org^
            @@||safe.example.com^
            """, DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);

        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ads.example.com").Action);

        // Subdomain match with || syntax
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("sub.ads.example.com").Action);

        // Exception rule
        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("safe.example.com").Action);
        #endregion
    }

    [Fact]
    public void ReadmeExample_CombineLists()
    {
        #region DnsFilter_CombineLists
        var hostsFileContent = "0.0.0.0 ads.example.com";
        var adGuardListContent = "||tracking.example.org^";
        var domainsOnlyContent = "malware.example.net";

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(hostsFileContent, DnsFilterListFormat.Hosts);
        ruleSet.AddFromList(adGuardListContent, DnsFilterListFormat.AdBlock);
        ruleSet.AddFromList(domainsOnlyContent, DnsFilterListFormat.DomainsOnly);

        var engine = new DnsFilterEngine(ruleSet);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ads.example.com").Action);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("tracking.example.org").Action);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("malware.example.net").Action);
        #endregion
    }

    [Fact]
    public void ReadmeExample_DnsType()
    {
        #region DnsFilter_DnsType
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnstype=AAAA", DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);

        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("example.com", DnsFilterQueryType.AAAA).Action);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A).IsMatched);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Client()
    {
        #region DnsFilter_Client
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=192.168.1.0/24", DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);

        var client = new DnsClientInfo { Address = IPAddress.Parse("192.168.1.50") };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("example.com", DnsFilterQueryType.A, client).Action);

        var otherClient = new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") };
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, otherClient).IsMatched);
        #endregion
    }

    [Fact]
    public void ReadmeExample_ClientTag()
    {
        #region DnsFilter_ClientTag
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$ctag=device_phone", DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);

        var phoneClient = new DnsClientInfo { Tags = ["device_phone", "os_android"] };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("example.com", DnsFilterQueryType.A, phoneClient).Action);

        var pcClient = new DnsClientInfo { Tags = ["device_pc"] };
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, pcClient).IsMatched);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Reload()
    {
        #region DnsFilter_Reload
        var initialList = "||ads.example.com^";
        var updatedList = "||tracking.example.org^";

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(initialList);
        var engine = new DnsFilterEngine(ruleSet);

        // Later, replace the rules atomically (thread-safe)
        var newRuleSet = new DnsFilterRuleSet();
        newRuleSet.AddFromList(updatedList);
        engine.Reload(newRuleSet);

        Assert.False(engine.Evaluate("ads.example.com").IsMatched);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("tracking.example.org").Action);
        #endregion
    }

    [Fact]
    public void ReadmeExample_DnsRewrite()
    {
        #region DnsFilter_DnsRewrite
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnsrewrite=1.2.3.4", DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);
        var result = engine.Evaluate("example.com");

        // Not Block: the caller must synthesize an answer
        Assert.Equal(DnsFilterAction.Rewrite, result.Action);
        Assert.NotNull(result.Rewrite);
        Assert.Equal(DnsFilterRewriteResponseCode.NoError, result.Rewrite.ResponseCode);
        Assert.Equal(DnsFilterQueryType.A, result.Rewrite.RecordType);
        Assert.Equal("1.2.3.4", result.Rewrite.Value);
        #endregion
    }

    [Fact]
    public void ReadmeExample_Diagnostics()
    {
        #region DnsFilter_Diagnostics
        var listText = """
            ||ads.example.com^
            ||example.com^$third-party
            """;

        var ruleSet = new DnsFilterRuleSet();
        var diagnostics = ruleSet.AddFromList(listText);

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("Line 2: UnsupportedModifier 'third-party' (||example.com^$third-party)", diagnostic.ToString());
        #endregion
    }

    [Fact]
    public void ReadmeExample_BuildRules()
    {
        #region DnsFilter_BuildRules
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.Add(DnsFilterRule.CreateBlock("ads.example.com", includeSubdomains: true));
        ruleSet.Add(DnsFilterRule.CreateAllow("safe.ads.example.com"));

        var engine = new DnsFilterEngine(ruleSet);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("tracker.ads.example.com").Action);
        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("safe.ads.example.com").Action);
        #endregion
    }

    [Fact]
    public void Documentation_PatternSyntax()
    {
        #region DnsFilter_PatternSyntax
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ! A comment
            ||ads.example.com^
            |exact.example.com^
            ||ads-*.example.net^
            /^track[0-9]+\.example\.org$/
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // ||: the domain and its subdomains
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ads.example.com").Action);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("cdn.ads.example.com").Action);
        Assert.False(engine.Evaluate("badads.example.com").IsMatched);

        // A single |: only the domain itself
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("exact.example.com").Action);
        Assert.False(engine.Evaluate("www.exact.example.com").IsMatched);

        // * matches any characters
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ads-eu.example.net").Action);

        // /regex/ is matched against the whole name
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("track42.example.org").Action);
        Assert.False(engine.Evaluate("tracker.example.org").IsMatched);
        #endregion
    }

    [Fact]
    public void Documentation_Priority()
    {
        #region DnsFilter_Priority
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^
            @@||www.example.com^
            ||cdn.example.com^$important
            @@||safe.cdn.example.com^$important
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // An exception (@@) beats a normal block
        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("www.example.com").Action);

        // $important beats an exception...
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("cdn.example.com").Action);

        // ...unless the exception is $important too
        var result = engine.Evaluate("safe.cdn.example.com");
        Assert.Equal(DnsFilterAction.Allow, result.Action);
        Assert.Equal("@@||safe.cdn.example.com^$important", result.MatchingRule?.OriginalText);
        #endregion
    }

    [Fact]
    public void Documentation_BadFilter()
    {
        #region DnsFilter_BadFilter
        var ruleSet = new DnsFilterRuleSet();

        // A list you do not control
        ruleSet.AddFromList("||cdn.example.com^", DnsFilterListFormat.AdBlock);

        // Your own list: $badfilter disables the rule that has the same text
        ruleSet.AddFromList("||cdn.example.com^$badfilter", DnsFilterListFormat.AdBlock);

        var engine = new DnsFilterEngine(ruleSet);
        Assert.False(engine.Evaluate("cdn.example.com").IsMatched);
        #endregion
    }

    [Fact]
    public void Documentation_DenyAllow()
    {
        #region DnsFilter_DenyAllow
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$denyallow=www.example.com|api.example.com", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ads.example.com").Action);

        // The domains of $denyallow, and their subdomains, are not blocked by this rule
        Assert.False(engine.Evaluate("www.example.com").IsMatched);
        Assert.False(engine.Evaluate("v2.api.example.com").IsMatched);
        #endregion
    }

    [Fact]
    public void Documentation_Exclusions()
    {
        #region DnsFilter_Exclusions
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||ipv6-only.example.com^$dnstype=~AAAA
            ||games.example.com^$ctag=~user_admin
            ||office.example.com^$client=~192.168.1.10
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // ~ excludes a query type, a tag or a client
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("ipv6-only.example.com", DnsFilterQueryType.A).Action);
        Assert.False(engine.Evaluate("ipv6-only.example.com", DnsFilterQueryType.AAAA).IsMatched);

        var child = new DnsClientInfo { Tags = ["user_child"] };
        var admin = new DnsClientInfo { Tags = ["user_admin"] };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("games.example.com", DnsFilterQueryType.A, child).Action);
        Assert.False(engine.Evaluate("games.example.com", DnsFilterQueryType.A, admin).IsMatched);

        var laptop = new DnsClientInfo { Address = IPAddress.Parse("192.168.1.20") };
        var boss = new DnsClientInfo { Address = IPAddress.Parse("192.168.1.10") };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("office.example.com", DnsFilterQueryType.A, laptop).Action);
        Assert.False(engine.Evaluate("office.example.com", DnsFilterQueryType.A, boss).IsMatched);
        #endregion
    }

    [Fact]
    public void Documentation_ClientName()
    {
        #region DnsFilter_ClientName
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||video.example.com^$client='Kids tablet'|10.0.0.0/8", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // The engine does not resolve names: pass the name you know for the client
        var tablet = new DnsClientInfo { Name = "Kids tablet", Address = IPAddress.Parse("192.168.1.30") };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("video.example.com", DnsFilterQueryType.A, tablet).Action);

        var vpnClient = new DnsClientInfo { Address = IPAddress.Parse("10.1.2.3") };
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("video.example.com", DnsFilterQueryType.A, vpnClient).Action);

        // Without client information, a rule scoped on clients does not match
        Assert.False(engine.Evaluate("video.example.com").IsMatched);
        #endregion
    }

    [Fact]
    public void Documentation_RewriteForms()
    {
        #region DnsFilter_RewriteForms
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||nas.example.com^$dnsrewrite=192.168.1.5
            ||nas6.example.com^$dnsrewrite=fd00::5
            ||www.example.org^$dnsrewrite=example.net
            ||blocked.example.com^$dnsrewrite=REFUSED
            ||mail.example.com^$dnsrewrite=NOERROR;MX;10 mx.example.com
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        DnsFilterRewriteRule? Rewrite(string domain) => engine.Evaluate(domain).Rewrite;

        // An address: an A or AAAA answer
        Assert.Equal(DnsFilterQueryType.A, Rewrite("nas.example.com")?.RecordType);
        Assert.Equal(DnsFilterQueryType.AAAA, Rewrite("nas6.example.com")?.RecordType);

        // A domain: a CNAME answer
        Assert.Equal(DnsFilterQueryType.CNAME, Rewrite("www.example.org")?.RecordType);
        Assert.Equal("example.net", Rewrite("www.example.org")?.Value);

        // A response code alone: no answer
        Assert.Equal(DnsFilterRewriteResponseCode.Refused, Rewrite("blocked.example.com")?.ResponseCode);
        Assert.Null(Rewrite("blocked.example.com")?.RecordType);

        // The full form: response code;record type;value
        Assert.Equal(DnsFilterQueryType.MX, Rewrite("mail.example.com")?.RecordType);
        Assert.Equal("10 mx.example.com", Rewrite("mail.example.com")?.Value);
        #endregion
    }

    [Fact]
    public void Documentation_ParseWithDiagnostics()
    {
        #region DnsFilter_ParseWithDiagnostics
        var listText = """
            # A hosts file
            0.0.0.0 ads.example.com tracking.example.com
            127.0.0.1 localhost
            not a hosts line
            """;

        var result = DnsFilterListReader.ParseWithDiagnostics(listText);

        // AutoDetect chose the format from the content of the list
        Assert.Equal(DnsFilterListFormat.Hosts, result.Format);

        // One rule per domain; localhost entries are skipped
        Assert.Equal(["ads.example.com", "tracking.example.com"], result.Rules.Select(rule => rule.ExactDomain));

        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal(4, diagnostic.LineNumber);
        Assert.Equal(DnsFilterParseError.InvalidPattern, diagnostic.Error);

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddRange(result.Rules);
        #endregion

        Assert.Equal(2, ruleSet.Count);
    }

    [Fact]
    public void Evaluate_ExactDomainMatch_Blocked()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("ads.example.com");

        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Block, result.Action);
    }

    [Fact]
    public void Evaluate_ExactDomainMatch_CaseInsensitive()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ADS.Example.COM", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("ads.example.com");

        Assert.True(result.IsMatched);
    }

    [Fact]
    public void Evaluate_NoMatch_ReturnsNotMatched()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("safe.example.com");

        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_SubdomainMatch_WithSuffixRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("sub.example.com");

        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Block, result.Action);
    }

    [Fact]
    public void Evaluate_ExactMatch_WithSuffixRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
    }

    [Fact]
    public void Evaluate_DeepSubdomain_WithSuffixRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("a.b.c.example.com");

        Assert.True(result.IsMatched);
    }

    [Fact]
    public void Evaluate_SuffixRule_DoesNotMatchPartialDomain()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("notexample.com");

        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_ExceptionRule_AllowsBlockedDomain()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^
            @@||safe.example.com^
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var blockedResult = engine.Evaluate("ads.example.com");
        Assert.True(blockedResult.IsMatched);
        Assert.Equal(DnsFilterAction.Block, blockedResult.Action);

        var allowedResult = engine.Evaluate("safe.example.com");
        Assert.True(allowedResult.IsMatched);
        Assert.Equal(DnsFilterAction.Allow, allowedResult.Action);
    }

    [Fact]
    public void Evaluate_ImportantBlock_OverridesException()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^$important
            @@||example.com^
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Block, result.Action);
    }

    [Fact]
    public void Evaluate_ImportantAllow_OverridesNormalBlock()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^
            @@||example.com^$important
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Allow, result.Action);
    }

    [Fact]
    public void Evaluate_DnsType_MatchesSpecificType()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnstype=AAAA", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var aaaaResult = engine.Evaluate("example.com", DnsFilterQueryType.AAAA);
        Assert.True(aaaaResult.IsMatched);

        var aResult = engine.Evaluate("example.com", DnsFilterQueryType.A);
        Assert.False(aResult.IsMatched);
    }

    [Fact]
    public void Evaluate_DnsType_ExcludesSpecificType()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnstype=~AAAA", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var aResult = engine.Evaluate("example.com", DnsFilterQueryType.A);
        Assert.True(aResult.IsMatched);

        var aaaaResult = engine.Evaluate("example.com", DnsFilterQueryType.AAAA);
        Assert.False(aaaaResult.IsMatched);
    }

    [Fact]
    public void Evaluate_DenyAllow_ExcludesDomain()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("*$denyallow=example.com", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var blockedResult = engine.Evaluate("ads.other.com");
        Assert.True(blockedResult.IsMatched);
        Assert.Equal(DnsFilterAction.Block, blockedResult.Action);

        var allowedResult = engine.Evaluate("example.com");
        Assert.False(allowedResult.IsMatched);
    }

    [Fact]
    public void Evaluate_DenyAllow_ExcludesSubdomain()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("*$denyallow=example.com", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("sub.example.com");
        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_DnsRewrite_ReturnsRewriteInfo()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnsrewrite=1.2.3.4", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
        Assert.NotNull(result.Rewrite);
        Assert.Equal(DnsFilterRewriteResponseCode.NoError, result.Rewrite.ResponseCode);
        Assert.Equal(DnsFilterQueryType.A, result.Rewrite.RecordType);
        Assert.Equal("1.2.3.4", result.Rewrite.Value);
    }

    [Fact]
    public void Evaluate_BadFilter_DisablesRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^
            ||example.com^$badfilter
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_RegexPattern_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("/ads[0-9]+\\.example\\.com/", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("ads123.example.com");
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("safe.example.com");
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_RegexWithAlternationAfterUnusualClassOrEscape_Matches()
    {
        // The parentheses are in a character class or after an escape: the alternation is not in a group
        AssertBlocked(@"/tracker[](]|^ads\.example\.com$/");
        AssertBlocked(@"/tracker[^](]|^ads\.example\.com$/");
        AssertBlocked(@"/tracker[a-z-[](]]|^ads\.example\.com$/");
        AssertBlocked(@"/tracker\c[|^ads\.example\.com$/");

        static void AssertBlocked(string rule)
        {
            var ruleSet = new DnsFilterRuleSet();
            Assert.Empty(ruleSet.AddFromList(rule, DnsFilterListFormat.AdBlock));
            var engine = new DnsFilterEngine(ruleSet);

            Assert.True(engine.Evaluate("ads.example.com").IsMatched);
            Assert.False(engine.Evaluate("safe.example.org").IsMatched);
        }
    }

    [Fact]
    public void Evaluate_WildcardPattern_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("ad*.example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("ads.example.com");
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("safe.example.com");
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Client_IpAddress_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=192.168.1.1", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.1") });
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") });
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Client_Cidr_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=192.168.1.0/24", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.50") });
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") });
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Client_Name_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=MyLaptop", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Name = "MyLaptop" });
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Name = "OtherDevice" });
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Client_Exclusion()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=~192.168.1.1", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var excludedResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.1") });
        Assert.False(excludedResult.IsMatched);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") });
        Assert.True(matchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Client_NoClientInfo_DoesNotMatch()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$client=192.168.1.1", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");
        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_Ctag_Matches()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$ctag=device_phone", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["device_phone", "os_android"] });
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["device_pc"] });
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Ctag_Exclusion()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$ctag=~device_phone", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var matchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["device_pc"] });
        Assert.True(matchResult.IsMatched);

        var noMatchResult = engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["device_phone"] });
        Assert.False(noMatchResult.IsMatched);
    }

    [Fact]
    public void Evaluate_Ctag_NoTags_DoesNotMatch()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$ctag=device_phone", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");
        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_TrailingDot_Normalized()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("ads.example.com.");

        Assert.True(result.IsMatched);
    }

    [Fact]
    public void Evaluate_CaseInsensitiveQuery()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("ADS.EXAMPLE.COM");

        Assert.True(result.IsMatched);
    }

    [Fact]
    public void Evaluate_EmptyDomain_ReturnsNotMatched()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("");

        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Reload_ReplacesRules()
    {
        var ruleSet1 = new DnsFilterRuleSet();
        ruleSet1.AddFromList("0.0.0.0 old.example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet1);

        Assert.True(engine.Evaluate("old.example.com").IsMatched);
        Assert.False(engine.Evaluate("new.example.com").IsMatched);

        var ruleSet2 = new DnsFilterRuleSet();
        ruleSet2.AddFromList("0.0.0.0 new.example.com", DnsFilterListFormat.Hosts);
        engine.Reload(ruleSet2);

        Assert.False(engine.Evaluate("old.example.com").IsMatched);
        Assert.True(engine.Evaluate("new.example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_MultipleListsCombined()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 ads.example.com", DnsFilterListFormat.Hosts);
        ruleSet.AddFromList("||tracking.example.com^", DnsFilterListFormat.AdBlock);
        ruleSet.AddFromList("malware.example.com", DnsFilterListFormat.DomainsOnly);
        var engine = new DnsFilterEngine(ruleSet);

        Assert.True(engine.Evaluate("ads.example.com").IsMatched);
        Assert.True(engine.Evaluate("tracking.example.com").IsMatched);
        Assert.True(engine.Evaluate("sub.tracking.example.com").IsMatched);
        Assert.True(engine.Evaluate("malware.example.com").IsMatched);
        Assert.False(engine.Evaluate("safe.example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_HostsRule_DoesNotMatchSubdomain()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 example.com", DnsFilterListFormat.Hosts);
        var engine = new DnsFilterEngine(ruleSet);

        Assert.True(engine.Evaluate("example.com").IsMatched);
        Assert.False(engine.Evaluate("sub.example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_NullDomain_Throws()
    {
        var ruleSet = new DnsFilterRuleSet();
        var engine = new DnsFilterEngine(ruleSet);

        Assert.Throws<ArgumentNullException>(() => engine.Evaluate(null!));
    }

    [Fact]
    public void Constructor_NullRuleSet_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new DnsFilterEngine(null!));
    }

    [Fact]
    public void Reload_NullRuleSet_Throws()
    {
        var ruleSet = new DnsFilterRuleSet();
        var engine = new DnsFilterEngine(ruleSet);

        Assert.Throws<ArgumentNullException>(() => engine.Reload(null!));
    }

    [Fact]
    public void Evaluate_PriorityOrder_ImportantAllowBeatsImportantBlock()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^$important
            @@||example.com^$important
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
        Assert.Equal(DnsFilterAction.Allow, result.Action);
    }

    [Fact]
    public void Evaluate_PriorityOrder_ImportantAllowBeatsImportantBlock_RegardlessOfListOrder()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            @@||example.com^$important
            ||example.com^$important
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("example.com").Action);
    }

    [Fact]
    public void Evaluate_DnsRewrite_NxdomainFullSyntax()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^$dnsrewrite=NXDOMAIN;;", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.True(result.IsMatched);
        Assert.NotNull(result.Rewrite);
        Assert.Equal(DnsFilterRewriteResponseCode.NameError, result.Rewrite.ResponseCode);
    }

    [Fact]
    public void Evaluate_BadFilter_WithModifiers()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||example.com^$important
            ||example.com^$important,badfilter
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        var result = engine.Evaluate("example.com");

        Assert.False(result.IsMatched);
    }

    private static DnsFilterEngine CreateEngine(string list, DnsFilterListFormat format = DnsFilterListFormat.AdBlock)
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(list, format);
        return new DnsFilterEngine(ruleSet);
    }

    [Theory]
    [InlineData("||*.example.com^", "sub.example.com")]
    [InlineData("||*.example.com^", "a.b.example.com")]
    [InlineData("||ads*.example.com^", "ads1.example.com")]
    [InlineData("||ad-host-backup-*.aliyuncs.com^", "ad-host-backup-7.aliyuncs.com")]
    [InlineData("|*.example.com|", "sub.example.com")]
    public void Evaluate_WildcardInsideAnchoredPattern_Matches(string rule, string domain)
    {
        Assert.Equal(DnsFilterAction.Block, CreateEngine(rule).Evaluate(domain).Action);
    }

    [Theory]
    [InlineData("||*.example.com^", "example.org")]
    [InlineData("||ads*.example.com^", "tracker.example.com")]
    public void Evaluate_WildcardInsideAnchoredPattern_DoesNotOverMatch(string rule, string domain)
    {
        Assert.False(CreateEngine(rule).Evaluate(domain).IsMatched);
    }

    [Fact]
    public void Evaluate_WildcardExceptionRule_Allows()
    {
        var engine = CreateEngine("""
            ||tracker.example.com^
            @@||*.tracker.example.com^
            """);

        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("a.tracker.example.com").Action);
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("tracker.example.com").Action);
    }

    [Fact]
    public void Evaluate_NotMatched_ActionIsNone()
    {
        var result = CreateEngine("||example.com^").Evaluate("other.example.org");

        Assert.False(result.IsMatched);
        Assert.Equal(DnsFilterAction.None, result.Action);
        Assert.Equal(DnsFilterAction.None, DnsFilterResult.NotMatched.Action);
    }

    [Fact]
    public void Evaluate_PathologicalRegex_DoesNotThrowOrBlock()
    {
        var engine = CreateEngine("/^(a+)+$/");

        var result = engine.Evaluate(new string('a', 60) + ".example.com");

        Assert.False(result.IsMatched);
    }

    [Fact]
    public void Evaluate_Ctag_MixedInclusionAndExclusion_RequiresBoth()
    {
        var engine = CreateEngine("||example.com^$ctag=user_child|~device_pc");

        // Has neither the required tag nor the excluded one.
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["device_phone"] }).IsMatched);

        // Has the required tag and is not excluded.
        Assert.True(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["user_child"] }).IsMatched);

        // Has the required tag but is excluded.
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Tags = ["user_child", "device_pc"] }).IsMatched);
    }

    [Fact]
    public void Evaluate_Client_ExclusionOnlyRule_DoesNotMatchUnknownClient()
    {
        var engine = CreateEngine("||example.com^$client=~192.168.1.1");

        Assert.False(engine.Evaluate("example.com").IsMatched);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.1") }).IsMatched);
        Assert.True(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.2") }).IsMatched);
    }

    [Fact]
    public void Evaluate_Client_NameExclusion_DoesNotMatchWhenOnlyAddressIsSupplied()
    {
        var engine = CreateEngine("||example.com^$client=~KidsTablet");

        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("10.0.0.5") }).IsMatched);
        Assert.True(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Name = "Desktop" }).IsMatched);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Name = "KidsTablet" }).IsMatched);
    }

    [Fact]
    public void Evaluate_Client_MixedInclusionAndExclusion()
    {
        var engine = CreateEngine("||example.com^$client=192.168.1.0/24|~192.168.1.5");

        Assert.True(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.6") }).IsMatched);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("192.168.1.5") }).IsMatched);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") }).IsMatched);
    }

    [Fact]
    public void Evaluate_DnsRewrite_OutranksAPlainBlockForTheSameDomain()
    {
        foreach (var list in new[]
        {
            "||example.com^\n||example.com^$dnsrewrite=1.2.3.4",
            "||example.com^$dnsrewrite=1.2.3.4\n||example.com^",
            "example.com\n||example.com^$dnsrewrite=1.2.3.4",
        })
        {
            var result = CreateEngine(list).Evaluate("example.com");

            Assert.Equal(DnsFilterAction.Rewrite, result.Action);
            Assert.Equal("1.2.3.4", result.Rewrite!.Value);
        }
    }

    [Fact]
    public void Evaluate_Rewrite_IsNotReportedAsAPlainBlock()
    {
        var result = CreateEngine("||example.com^$dnsrewrite=1.2.3.4").Evaluate("example.com");

        Assert.Equal(DnsFilterAction.Rewrite, result.Action);
        Assert.NotEqual(DnsFilterAction.Block, result.Action);
    }

    [Theory]
    [InlineData("||EXAMPLE.com^", "||example.com^$badfilter")]
    [InlineData("||example.com^$dnstype=A,important", "||example.com^$important,dnstype=A,badfilter")]
    [InlineData("||example.com^$denyallow=badfilter.org", "||example.com^$denyallow=badfilter.org,badfilter")]
    public void Evaluate_BadFilter_IgnoresCasingAndModifierOrder(string rule, string badFilter)
    {
        Assert.False(CreateEngine(rule + "\n" + badFilter).Evaluate("example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_BadFilter_DisablesAHostsFormatRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("0.0.0.0 example.com", DnsFilterListFormat.Hosts);
        ruleSet.AddFromList("example.com$badfilter", DnsFilterListFormat.AdBlock);

        Assert.False(new DnsFilterEngine(ruleSet).Evaluate("example.com").IsMatched);
    }

    [Theory]
    [InlineData(DnsFilterListFormat.Hosts, "0.0.0.0 Example.com", "e:example.com")]
    [InlineData(DnsFilterListFormat.DomainsOnly, "Example.com.", "e:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "Example.com", "e:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "|example.com|", "e:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^", "s:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "@@example.com", "@@e:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "@@||example.com^", "@@s:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "||пример.рф^", "s:xn--e1afmkfd.xn--p1ai")]
    [InlineData(DnsFilterListFormat.AdBlock, "||ads-*.example.com^", @"r:^(?:.*\.)?ads-.*\.example\.com$")]
    [InlineData(DnsFilterListFormat.AdBlock, "ads-*.example.com", @"r:^ads-.*\.example\.com$")]
    [InlineData(DnsFilterListFormat.AdBlock, "@@||ads-*.example.com^", @"@@r:^(?:.*\.)?ads-.*\.example\.com$")]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads[0-9]+\.example\.com/", @"r:ads[0-9]+\.example\.com")]
    [InlineData(DnsFilterListFormat.AdBlock, @"@@/ads\.example\.com/", @"@@r:ads\.example\.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$badfilter", "s:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "@@||example.com^$badfilter", "@@s:example.com")]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads\.example\.com/$badfilter", @"r:ads\.example\.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$important", "s:example.com$important")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$important,badfilter", "s:example.com$important")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$important,dnstype=AAAA|A", "s:example.com$dnstype=1|28,important")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$dnstype=~MX", "s:example.com$dnstype=~15")]
    [InlineData(DnsFilterListFormat.AdBlock, "example.com$denyallow=B.com|a.com", "e:example.com$denyallow=a.com|b.com")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$dnsrewrite=NXDOMAIN", "s:example.com$dnsrewrite=nxdomain")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$client=192.168.1.0/24", "s:example.com$client=192.168.1.0/24")]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$ctag=Device_PC", "s:example.com$ctag=device_pc")]
    [InlineData(DnsFilterListFormat.AdBlock, "@@||ads-*.example.com^$important", @"@@r:^(?:.*\.)?ads-.*\.example\.com$$important")]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads\.example\.com/$important", @"r:ads\.example\.com$important")]
    public void BadFilterKey_IsTheNormalizedPatternAndModifiers(DnsFilterListFormat format, string text, string expectedKey)
    {
        var rule = Assert.Single(DnsFilterListReader.Parse(text, format));

        Assert.Equal(expectedKey, rule.BadFilterKey);

        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { expectedKey.ToUpperInvariant() };
        Assert.True(rule.IsBadFilterKeyIn(keys.GetAlternateLookup<ReadOnlySpan<char>>()));
        keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { expectedKey + "x" };
        Assert.False(rule.IsBadFilterKeyIn(keys.GetAlternateLookup<ReadOnlySpan<char>>()));
    }

    [Theory]
    [InlineData("example.com", false, "example.com")]
    [InlineData("Example.com.", true, "||example.com^")]
    public void BadFilterKey_OfACreatedRuleIsItsText(string domain, bool includeSubdomains, string expectedKey)
    {
        Assert.Equal(expectedKey, DnsFilterRule.CreateBlock(domain, includeSubdomains).BadFilterKey);
        Assert.Equal("@@" + expectedKey, DnsFilterRule.CreateAllow(domain, includeSubdomains).BadFilterKey);
    }

    [Fact]
    public void BadFilterKey_OfARuleWithALongPatternIsNotTruncated()
    {
        var pattern = "/" + string.Concat(Enumerable.Repeat(@"ads\.", 200)) + "example/";
        var rule = Assert.Single(DnsFilterListReader.Parse(pattern, DnsFilterListFormat.AdBlock));
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rule.BadFilterKey };

        Assert.HasCountGreaterThan(512, rule.BadFilterKey);
        Assert.True(rule.IsBadFilterKeyIn(keys.GetAlternateLookup<ReadOnlySpan<char>>()));
    }

    [Theory]
    [InlineData(DnsFilterListFormat.Hosts, "0.0.0.0 example.com", "example.com$badfilter", "example.com", true)]
    [InlineData(DnsFilterListFormat.DomainsOnly, "example.com", "|EXAMPLE.com|$badfilter", "example.com", true)]
    [InlineData(DnsFilterListFormat.Hosts, "0.0.0.0 example.com", "||example.com^$badfilter", "example.com", false)]
    [InlineData(DnsFilterListFormat.Hosts, "0.0.0.0 example.com", "@@example.com$badfilter", "example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, "example.com", "example.com$badfilter", "example.com", true)]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^", "||example.com^$badfilter", "sub.example.com", true)]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^", "example.com$badfilter", "example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^", "||example.com^$important,badfilter", "example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$important", "||example.com^$badfilter", "example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, "||ads-*.example.com^", "||ADS-*.example.com^$badfilter", "ads-1.example.com", true)]
    [InlineData(DnsFilterListFormat.AdBlock, "||ads-*.example.com^", "ads-*.example.com$badfilter", "ads-1.example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads[0-9]+\.example\.com/", @"/ads[0-9]+\.example\.com/$badfilter", "ads1.example.com", true)]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads[0-9]+\.example\.com/", @"/ads[0-9]*\.example\.com/$badfilter", "ads1.example.com", false)]
    [InlineData(DnsFilterListFormat.AdBlock, @"/ads\.example\.com/$dnstype=A", @"/ads\.example\.com/$badfilter,dnstype=A", "ads.example.com", true)]
    [InlineData(DnsFilterListFormat.AdBlock, "||example.com^$client=10.0.0.1", "||example.com^$client=10.0.0.2,badfilter", "example.com", false)]
    public void Evaluate_BadFilter_DisablesOnlyTheRuleWithTheSameKey(DnsFilterListFormat format, string rule, string badFilter, string domain, bool disabled)
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(rule, format);
        ruleSet.AddFromList(badFilter, DnsFilterListFormat.AdBlock);
        var client = new DnsClientInfo { Address = IPAddress.Parse("10.0.0.1") };

        Assert.Equal(!disabled, new DnsFilterEngine(ruleSet).Evaluate(domain, DnsFilterQueryType.A, client).IsMatched);
    }

    [Theory]
    [InlineData("example.com$badfilter")]
    [InlineData("||example.com^$badfilter")]
    public void Evaluate_BadFilter_DoesNotDisableACreatedRule(string badFilter)
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.Add(DnsFilterRule.CreateBlock("example.com"));
        ruleSet.Add(DnsFilterRule.CreateBlock("example.com", includeSubdomains: true));
        ruleSet.AddFromList(badFilter, DnsFilterListFormat.AdBlock);

        Assert.True(new DnsFilterEngine(ruleSet).Evaluate("example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_MoreSpecificRuleWinsWithinTheSamePriority()
    {
        var engine = CreateEngine("""
            ||com^
            ||sub.example.com^
            """);

        Assert.Equal("sub.example.com", engine.Evaluate("sub.example.com").MatchingRule!.DomainSuffix);
    }

    [Fact]
    public void Evaluate_InternationalizedDomain_MatchesPunycodeQuery()
    {
        var engine = CreateEngine("||пример.рф^");

        Assert.True(engine.Evaluate("xn--e1afmkfd.xn--p1ai").IsMatched);
        Assert.True(engine.Evaluate("пример.рф").IsMatched);
    }

    [Fact]
    public void Evaluate_UnknownQueryType_IsComparedNumerically()
    {
        var engine = CreateEngine("||example.com^$dnstype=CAA");

        Assert.True(engine.Evaluate("example.com", DnsFilterQueryType.CAA).IsMatched);
        Assert.False(engine.Evaluate("example.com", DnsFilterQueryType.A).IsMatched);
        Assert.False(engine.Evaluate("example.com", (DnsFilterQueryType)999).IsMatched);
    }

    [Fact]
    public void Evaluate_MalformedDomain_ReturnsNotMatched()
    {
        var engine = CreateEngine("||example.com^");

        Assert.False(engine.Evaluate("   ").IsMatched);
        Assert.False(engine.Evaluate("0.0.0.0 example.com").IsMatched);
    }

    [Fact]
    public void RuleSet_MutatedAfterBuild_DoesNotAffectTheEngine()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("||example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        ruleSet.Clear();

        Assert.True(engine.Evaluate("example.com").IsMatched);
    }

    [Fact]
    public void RuleSet_CreateBlockAndAllowRulesAreUsableByTheEngine()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.Add(DnsFilterRule.CreateBlock("ads.example.com", includeSubdomains: true));
        ruleSet.Add(DnsFilterRule.CreateAllow("safe.ads.example.com"));
        var engine = new DnsFilterEngine(ruleSet);

        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("a.ads.example.com").Action);
        Assert.Equal(DnsFilterAction.Allow, engine.Evaluate("safe.ads.example.com").Action);
    }

    [Fact]
    public void RuleSet_CreateBlock_RejectsAnInvalidDomain()
    {
        Assert.Throws<ArgumentException>(() => DnsFilterRule.CreateBlock("not a domain"));
    }

    [Fact]
    public void Documentation_RewriteException()
    {
        #region DnsFilter_RewriteException
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("""
            ||nas.example.com^$dnsrewrite=192.168.1.5
            ||www.example.com^$dnsrewrite=192.168.1.6

            ! Cancels the rewrites with this value
            @@||nas.example.com^$dnsrewrite=192.168.1.5
            @@||www.example.com^$dnsrewrite=192.168.1.99

            ! Cancels all the rewrites
            ||example.org^
            ||example.org^$dnsrewrite=192.168.1.7
            @@||example.org^$dnsrewrite
            """, DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        Assert.False(engine.Evaluate("nas.example.com").IsMatched);
        Assert.Equal(DnsFilterAction.Rewrite, engine.Evaluate("www.example.com").Action);

        // The exception does not allow the domain: the other rules apply
        Assert.Equal(DnsFilterAction.Block, engine.Evaluate("example.org").Action);
        #endregion
    }

    [Theory]
    [InlineData("192.0.2.1", DnsFilterAction.Block)]
    [InlineData("NOERROR;A;192.0.2.1", DnsFilterAction.Block)]
    [InlineData("192.0.2.9", DnsFilterAction.Rewrite)]
    [InlineData("NXDOMAIN", DnsFilterAction.Rewrite)]
    [InlineData("example.net", DnsFilterAction.Rewrite)]
    public void Evaluate_RewriteException_CancelsTheSameValueOnly(string value, DnsFilterAction expected)
    {
        var rules = new[] { "||example.com^", "||example.com^$dnsrewrite=192.0.2.1", "@@||example.com^$dnsrewrite=" + value };

        Assert.Equal(expected, CreateEngine(string.Join('\n', rules)).Evaluate("example.com").Action);
        Assert.Equal(expected, CreateEngine(string.Join('\n', rules.Reverse())).Evaluate("example.com").Action);
    }

    [Theory]
    [InlineData("fd00::5", "NOERROR;AAAA;FD00:0::5")]
    [InlineData("example.net", "NOERROR;CNAME;Example.NET.")]
    [InlineData("NXDOMAIN", "NXDOMAIN;;")]
    [InlineData("NOERROR;TXT;hello", "NOERROR;TXT;hello")]
    public void Evaluate_RewriteException_ComparesTheMeaningOfTheValues(string value, string exceptionValue)
    {
        Assert.False(CreateEngine($"||example.com^$dnsrewrite={value}\n@@||example.com^$dnsrewrite={exceptionValue}").Evaluate("example.com").IsMatched);
    }

    [Theory]
    [InlineData("||example.com^\n@@||example.com^$dnsrewrite=192.0.2.1", "example.com", DnsFilterAction.Block)]
    [InlineData("||example.com^\n@@||example.com^$dnsrewrite", "example.com", DnsFilterAction.Block)]
    [InlineData("@@||example.com^$dnsrewrite", "example.com", DnsFilterAction.None)]
    [InlineData("||a.example.com^$dnsrewrite=192.0.2.1\n||a.example.com^$dnsrewrite=192.0.2.2\n@@||example.com^$dnsrewrite", "a.example.com", DnsFilterAction.None)]
    [InlineData("||a.example.com^$dnsrewrite=192.0.2.1\n||a.example.com^$dnsrewrite=192.0.2.2\n@@||example.com^$dnsrewrite=192.0.2.1", "a.example.com", DnsFilterAction.Rewrite)]
    [InlineData("||a.example.com^$dnsrewrite=192.0.2.1\n@@||b.example.com^$dnsrewrite", "a.example.com", DnsFilterAction.Rewrite)]
    [InlineData("||a.example.com^$dnsrewrite=192.0.2.1\n@@||a*.example.com^$dnsrewrite", "a.example.com", DnsFilterAction.None)]
    [InlineData("||a.example.com^$dnsrewrite=192.0.2.1\n@@/^a\\./$dnsrewrite", "a.example.com", DnsFilterAction.None)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1\n@@||example.com^$dnsrewrite,dnstype=AAAA", "example.com", DnsFilterAction.Rewrite)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1\n@@||example.com^$dnsrewrite,client=192.0.2.200", "example.com", DnsFilterAction.Rewrite)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1,important\n@@||example.com^$dnsrewrite", "example.com", DnsFilterAction.Rewrite)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1,important\n@@||example.com^$dnsrewrite,important", "example.com", DnsFilterAction.None)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1\n@@||example.com^$dnsrewrite\n@@||example.com^$dnsrewrite,badfilter", "example.com", DnsFilterAction.Rewrite)]
    [InlineData("||example.com^$dnsrewrite=192.0.2.1\n@@||example.com^$dnsrewrite\n@@||example.com^", "example.com", DnsFilterAction.Allow)]
    public void Evaluate_RewriteException_NeverAllowsTheDomain(string list, string domain, DnsFilterAction expected)
    {
        var client = new DnsClientInfo { Address = IPAddress.Parse("192.0.2.100") };

        Assert.Equal(expected, CreateEngine(list).Evaluate(domain, DnsFilterQueryType.A, client).Action);
    }

    [Fact]
    public void RewriteException_IsDescribedByTheRule()
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("@@||example.com^$dnsrewrite\n@@||example.com^$dnsrewrite=192.0.2.1\n@@||example.com^\n||example.com^$dnsrewrite=192.0.2.1", DnsFilterListFormat.AdBlock);

        Assert.Equal([true, true, false, false], ruleSet.Rules.Select(rule => rule.IsRewriteException));
        Assert.Equal([null, "192.0.2.1", null, "192.0.2.1"], ruleSet.Rules.Select(rule => rule.Rewrite?.Value));
    }

    [Theory]
    [InlineData("$client=192.0.2.10", true)]
    [InlineData("$client=::ffff:192.0.2.10", true)]
    [InlineData("$client=192.0.2.0/24", true)]
    [InlineData("$client=::ffff:192.0.2.0/120", true)]
    [InlineData("$client=~192.0.2.10", false)]
    [InlineData("$client=~::ffff:192.0.2.10", false)]
    [InlineData("$client=~192.0.2.0/24", false)]
    [InlineData("$client=192.0.2.11", false)]
    [InlineData("$client=~192.0.2.11", true)]
    [InlineData("$client=198.51.100.0/24", false)]
    [InlineData("$client=2001:db8::1", false)]
    public void Evaluate_Client_IPv4MappedAddressIsTheIPv4Address(string modifier, bool expected)
    {
        var engine = CreateEngine("||example.com^" + modifier);

        foreach (var address in new[] { "192.0.2.10", "::ffff:192.0.2.10" })
        {
            Assert.Equal(expected, engine.Evaluate("example.com", DnsFilterQueryType.A, new DnsClientInfo { Address = IPAddress.Parse(address) }).IsMatched);
        }
    }

    [Fact]
    public void Evaluate_Client_IPv4MappedAddressKeepsTheOtherClientInformation()
    {
        var client = new DnsClientInfo { Address = IPAddress.Parse("::ffff:192.0.2.10"), Name = "laptop", Tags = ["device_pc"] };

        Assert.True(CreateEngine("||example.com^$client=laptop,ctag=device_pc").Evaluate("example.com", DnsFilterQueryType.A, client).IsMatched);
    }

    [Theory]
    [InlineData("||example.com^$client=192.0.2.1|192.0.2.2,badfilter")]
    [InlineData("||example.com^$client=192.0.2.2|192.0.2.1,badfilter")]
    [InlineData("||example.org^$ctag=device_pc|~user_child,badfilter")]
    public void Evaluate_BadFilter_IgnoresTheOrderOfTheValues(string badFilter)
    {
        var client = new DnsClientInfo { Address = IPAddress.Parse("192.0.2.1"), Tags = ["device_pc"] };
        var rule = badFilter.Contains("ctag", StringComparison.Ordinal) ? "||example.org^$ctag=~user_child|device_pc" : "||example.com^$client=192.0.2.2|192.0.2.1";
        var domain = badFilter.Contains("ctag", StringComparison.Ordinal) ? "example.org" : "example.com";

        Assert.True(CreateEngine(rule).Evaluate(domain, DnsFilterQueryType.A, client).IsMatched);
        Assert.False(CreateEngine(rule + "\n" + badFilter).Evaluate(domain, DnsFilterQueryType.A, client).IsMatched);
    }

    [Theory]
    [InlineData("||ads.", "ads.example.com", true)]
    [InlineData("||ads.", "x.ads.example.com", true)]
    [InlineData("||ads.", "ads", false)]
    [InlineData("||ads.", "x.ads", false)]
    [InlineData("||ads.", "badads.example.com", false)]
    [InlineData("||ads-*.", "ads-1.example.com", true)]
    [InlineData("||ads-*.", "ads-1", false)]
    [InlineData("|ads.", "ads.example.com", true)]
    [InlineData("|ads.", "x.ads.example.com", false)]
    [InlineData("||example.com.^", "www.example.com", true)]
    [InlineData("||example.com.^", "example.com.example.org", false)]
    [InlineData("||ads-*.example.com.^", "ads-1.example.com", true)]
    [InlineData("example.com.", "example.com", true)]
    [InlineData("example.com.", "example.com.example.org", false)]
    public void Evaluate_PatternThatEndsWithADot(string rule, string domain, bool expected)
    {
        Assert.Equal(expected, CreateEngine(rule).Evaluate(domain).IsMatched);
    }

    [Theory]
    [InlineData("||ads-*.пример.example^", "ads-1.пример.example")]
    [InlineData("||ads-*.пример.example^", "x.ads-1.xn--e1afmkfd.example")]
    public void Evaluate_InternationalizedWildcardPattern_Matches(string rule, string domain)
    {
        Assert.True(CreateEngine(rule).Evaluate(domain).IsMatched);
    }

    [Theory]
    [InlineData("||a*b*c^", "abc", true)]
    [InlineData("||a*b*c^", "x.a.b.c", true)]
    [InlineData("||a*b*c^", "xa.b.c", false)]
    [InlineData("||a*b*c^", "acb", false)]
    [InlineData("||ab*ba^", "aba", false)]
    [InlineData("||ab*ba^", "abba", true)]
    [InlineData("|ab*ba|", "x.abba", false)]
    [InlineData("||*^", "example.com", true)]
    [InlineData("**ads**", "xadsx.example.com", true)]
    [InlineData("||ads.*.com^", "ads.example.com", true)]
    [InlineData("||ads.*.com^", "ads.com", false)]
    [InlineData("||ADS-*.Example.com^", "ads-1.example.COM", true)]
    public void Evaluate_Wildcard_MatchesAsItsRegularExpression(string rule, string domain, bool expected)
    {
        var engine = CreateEngine(rule);

        Assert.Equal(expected, engine.Evaluate(domain).IsMatched);

        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(rule, DnsFilterListFormat.AdBlock);
        Assert.Equal(expected, Regex.IsMatch(domain, Assert.Single(ruleSet.Rules).PatternText!, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10)));
    }

    [Theory]
    [InlineData("ads.example.com")]
    [InlineData("x.ads.example.com")]
    [InlineData("x=1.ads.example.com")]
    [InlineData("a b.ads.example.com")]
    [InlineData(@"a\032b.ads.example.com")]
    [InlineData("x/y.ads.example.com")]
    [InlineData("x*.ads.example.com")]
    [InlineData("x+=.ADS.example.com.")]
    [InlineData(@"a\.b.ads.example.com")]
    [InlineData(@"a\\.ads.example.com")]
    [InlineData(@"a\046b.ads.example.com")]
    [InlineData(@"\000\010\255.ads.example.com")]
    [InlineData("a\n.ads.example.com")]
    [InlineData(@"\097d\s.example.com")]
    [InlineData(@"x=1.a\d\115.example.com")]
    [InlineData("x=1.пример.ads.example.com")]
    [InlineData("\uD800=.ads.example.com")]
    [InlineData("\uE02E.ads.example.com")]
    [InlineData("x=1.y=2.z=3.ads.example.com")]
    public void Evaluate_UnusualLabel_DoesNotBypassTheRules(string domain)
    {
        foreach (var rule in new[] { "||ads.example.com^", "||a*s.example.com^", "||ads.*.com^", @"/(^|\.)ads\.example\.com$/" })
        {
            Assert.Equal(DnsFilterAction.Block, CreateEngine(rule).Evaluate(domain).Action);
        }

        Assert.Equal(DnsFilterAction.Allow, CreateEngine("||example.com^\n@@||ads.example.com^").Evaluate(domain).Action);
        Assert.False(CreateEngine("||example.com^$denyallow=ads.example.com").Evaluate(domain).IsMatched);
        Assert.Equal(DnsFilterAction.Rewrite, CreateEngine("||ads.example.com^$dnsrewrite=192.0.2.1").Evaluate(domain).Action);
    }

    [Theory]
    [InlineData(@"x\.ads.example.com")]
    [InlineData(@"x\046ads.example.com")]
    [InlineData(@"x\\\.ads.example.com")]
    [InlineData(@"=.x\.ads.example.com")]
    public void Evaluate_EscapedDot_DoesNotSeparateLabels(string domain)
    {
        // The name has a label "x.ads", directly under example.com
        foreach (var rule in new[] { "||ads.example.com^", "||ads*.example.com^", "|ads.example.com^" })
        {
            Assert.False(CreateEngine(rule).Evaluate(domain).IsMatched);
        }

        Assert.Equal(DnsFilterAction.Block, CreateEngine("||example.com^\n@@||ads.example.com^").Evaluate(domain).Action);
        Assert.True(CreateEngine("||example.com^$denyallow=ads.example.com").Evaluate(domain).IsMatched);
    }

    [Theory]
    [InlineData(@"\097ds.example.com")]
    [InlineData(@"\065ds.example.com")]
    [InlineData(@"\a\d\s.example.com")]
    public void Evaluate_EscapedLetters_MatchAnExactRule(string domain)
    {
        Assert.True(CreateEngine("|ads.example.com|").Evaluate(domain).IsMatched);
    }

    [Fact]
    public void Evaluate_UnusualLabel_RegexSeesOneCharacterForEachOctet()
    {
        Assert.True(CreateEngine(@"/^[^.]{4}\.example\.com$/").Evaluate(@"a\.\000\\.example.com").IsMatched);
        Assert.True(CreateEngine(@"/^a=b c\\\.example\.com$/").Evaluate(@"a=b\032c\\.example.com").IsMatched);
    }

    [Fact]
    public void Evaluate_NameOfMaximalLength_Matches()
    {
        var engine = CreateEngine("||example.com^");
        var label = string.Concat(Enumerable.Repeat(@"\255", 63));
        var name = string.Join('.', label, label, label, string.Concat(Enumerable.Repeat(@"\.", 49)), "example.com");

        Assert.True(engine.Evaluate(name).IsMatched);
        Assert.False(engine.Evaluate("a" + name).IsMatched);
    }

    [Theory]
    [InlineData(".")]
    [InlineData("=..example.com")]
    [InlineData(".=.example.com")]
    [InlineData("..")]
    [InlineData("\\")]
    [InlineData(@"\2")]
    [InlineData(@"\999.example.org")]
    [InlineData(@"a\")]
    [InlineData("\uDC00\uD800")]
    public void Evaluate_MalformedName_DoesNotThrow(string domain)
    {
        Assert.False(CreateEngine("||example.com^").Evaluate(domain).IsMatched);
    }

    [Fact]
    public void Evaluate_OrdinaryNameThatDoesNotMatch_DoesNotAllocate()
    {
        var engine = CreateEngine("||example.com^\n||ads-*.example.net^\n0.example.org");
        _ = engine.Evaluate("www.example.org");

        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            _ = engine.Evaluate("www.example.org");
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void Documentation_DisabledRules()
    {
        #region DnsFilter_DisabledRules
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList("/^(a+)+$/", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);

        // The time of this expression doubles with each "a": the evaluation is stopped, and the rule disabled
        Assert.False(engine.Evaluate(new string('a', 60) + ".example.com").IsMatched);

        var disabledRule = Assert.Single(engine.DisabledRules);
        Assert.Equal("/^(a+)+$/", disabledRule.OriginalText);
        #endregion
    }

    [Theory]
    [InlineData("/^(?=a)(a+)+$/", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.example.com")]
    [InlineData("/^(a+)+$/", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa.example.com")]
    [InlineData("/^(.*[ab].{0,60}){30}x$/", "abababababababababababababababababababababababababababababababa.abababababababababababababababababababababababababababababababa.abababababababababababababababababababababababababababababababa")]
    public void Evaluate_RegexThatExceedsTheTimeLimit_IsDisabledUntilReload(string rule, string domain)
    {
        var ruleSet = new DnsFilterRuleSet();
        ruleSet.AddFromList(rule + "\n||ads.example.com^", DnsFilterListFormat.AdBlock);
        var engine = new DnsFilterEngine(ruleSet);
        Assert.Empty(engine.DisabledRules);

        // About 40 ms. The limit of the test only tells it from the seconds of an evaluation without limit
        var stopwatch = Stopwatch.StartNew();
        Assert.False(engine.Evaluate(domain).IsMatched);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"The evaluation took {stopwatch.Elapsed}");

        Assert.Equal([rule], engine.DisabledRules.Select(disabledRule => disabledRule.OriginalText));
        Assert.True(engine.Evaluate("ads.example.com").IsMatched);

        // The rule is not evaluated anymore: these evaluations would take 20 seconds
        stopwatch.Restart();
        for (var i = 0; i < 500; i++)
        {
            Assert.False(engine.Evaluate(domain).IsMatched);
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"The evaluations took {stopwatch.Elapsed}");

        engine.Reload(ruleSet);
        Assert.Empty(engine.DisabledRules);
    }

    [Fact]
    public void Evaluate_WildcardPatternWithManyWildcards_IsFast()
    {
        var engine = CreateEngine("||" + string.Concat(Enumerable.Repeat("a*", 100)) + "b^");
        var label = new string('a', 62);
        var domain = string.Join('.', label, label, label, label);

        var stopwatch = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
        {
            Assert.False(engine.Evaluate(domain).IsMatched);
        }

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(5), $"The evaluations took {stopwatch.Elapsed}");
        Assert.Empty(engine.DisabledRules);
    }
}
