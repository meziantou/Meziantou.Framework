namespace Meziantou.Framework.Http.Recording.Tests;

public sealed class DefaultHttpRequestMatcherTests
{
    private readonly DefaultHttpRequestMatcher _matcher = DefaultHttpRequestMatcher.Instance;

    [Fact]
    public void SameMethodAndUrl_SameFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api/test", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api/test", StatusCode = 404 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void DifferentMethods_DifferentFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api/test", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/api/test", StatusCode = 200 };

        Assert.NotEqual(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void QueryParamOrder_DoesNotAffectFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api?a=1&b=2", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api?b=2&a=1", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void DifferentQueryParams_DifferentFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api?a=1", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api?a=2", StatusCode = 200 };

        Assert.NotEqual(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void MethodIsCaseInsensitive()
    {
        var entry1 = new HttpRecordingEntry { Method = "get", RequestUri = "https://example.com/api", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void HostIsCaseInsensitive()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://Example.Com/api", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void DifferentPaths_DifferentFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api/a", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api/b", StatusCode = 200 };

        Assert.NotEqual(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void NonDefaultPort_IncludedInFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com:8443/api", StatusCode = 200 };

        Assert.NotEqual(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void NoQueryString_ProducesStableFingerprint()
    {
        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 };

        var fp1 = _matcher.ComputeFingerprint(entry);
        var fp2 = _matcher.ComputeFingerprint(entry);

        Assert.Equal(fp1, fp2);
    }

    [Fact]
    public void UserInfo_IsIgnoredInFingerprint()
    {
        // Credentials are stripped when a request is captured, so a hand-written recording that still carries them
        // must match the same request coming through the handler.
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/api", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://user:password@example.com/api", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void DifferentUserInfo_SameFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://user:password1@example.com/api", StatusCode = 200 };
        var entry2 = new HttpRecordingEntry { Method = "GET", RequestUri = "https://user:password2@example.com/api", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void DifferentRequestBody_DifferentFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/graphql", StatusCode = 200, RequestBody = """{"query":"getUser"}"""u8.ToArray() };
        var entry2 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/graphql", StatusCode = 200, RequestBody = """{"query":"deleteAll"}"""u8.ToArray() };

        Assert.NotEqual(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void SameRequestBody_SameFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/graphql", StatusCode = 200, RequestBody = "payload"u8.ToArray() };
        var entry2 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/graphql", StatusCode = 200, RequestBody = "payload"u8.ToArray() };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void EmptyAndMissingRequestBody_SameFingerprint()
    {
        var entry1 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/api", StatusCode = 200, RequestBody = [] };
        var entry2 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/api", StatusCode = 200 };

        Assert.Equal(_matcher.ComputeFingerprint(entry1), _matcher.ComputeFingerprint(entry2));
    }

    [Fact]
    public void IgnoringRequestBody_DifferentBodies_SameFingerprint()
    {
        var matcher = DefaultHttpRequestMatcher.IgnoringRequestBody;
        var entry1 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/api", StatusCode = 200, RequestBody = "a"u8.ToArray() };
        var entry2 = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/api", StatusCode = 200, RequestBody = "b"u8.ToArray() };

        Assert.Equal(matcher.ComputeFingerprint(entry1), matcher.ComputeFingerprint(entry2));
    }

    [Theory]
    [InlineData("https://example.com/api", "GET https://example.com/api")]
    [InlineData("https://example.com/?", "GET https://example.com/")]
    [InlineData("https://example.com/?b=2&a=1", "GET https://example.com/?a=1&b=2")]
    [InlineData("https://example.com/?a=2&a=1", "GET https://example.com/?a=1&a=2")]
    [InlineData("https://example.com/?b=1&A=2&a=1", "GET https://example.com/?a=1&A=2&b=1")]
    [InlineData("https://example.com/?A=1&a=1", "GET https://example.com/?A=1&a=1")]
    [InlineData("https://example.com/?a=1&A=1", "GET https://example.com/?a=1&A=1")]
    [InlineData("https://example.com/?a=b&a=B", "GET https://example.com/?a=B&a=b")]
    [InlineData("https://example.com/?a=1&", "GET https://example.com/?=&a=1")]
    [InlineData("https://example.com/?b=1&&a=1", "GET https://example.com/?=&a=1&b=1")]
    [InlineData("https://example.com/?&", "GET https://example.com/?=&=")]
    [InlineData("https://example.com/?b&a", "GET https://example.com/?a=&b=")]
    [InlineData("https://example.com/?b=&a==1=2&=3", "GET https://example.com/?=3&a==1=2&b=")]
    [InlineData("https://example.com:8443/?b=1&a=1#fragment", "GET https://example.com:8443/?a=1&b=1")]
    [InlineData("relative?b=1&a=1", "GET relative?b=1&a=1")]
    public void Fingerprint_SortsQueryParameters(string requestUri, string expected)
    {
        var entry = new HttpRecordingEntry { Method = "get", RequestUri = requestUri, StatusCode = 200 };

        Assert.Equal(expected, _matcher.ComputeFingerprint(entry));
    }

    [Fact]
    public void Fingerprint_ManyQueryParameters()
    {
        var names = Enumerable.Range(0, 100).Select(i => "p" + i.ToString("D3", CultureInfo.InvariantCulture) + "=" + i.ToString(CultureInfo.InvariantCulture)).ToArray();
        var entry = new HttpRecordingEntry { Method = "GET", RequestUri = "https://example.com/?" + string.Join('&', names.Reverse()), StatusCode = 200 };

        Assert.Equal("GET https://example.com/?" + string.Join('&', names), _matcher.ComputeFingerprint(entry));
    }

    [Fact]
    public void Fingerprint_ContainsTheSha256OfTheBody()
    {
        var entry = new HttpRecordingEntry { Method = "POST", RequestUri = "https://example.com/?b=1&a=1", StatusCode = 200, RequestBody = "abc"u8.ToArray() };

        Assert.Equal("POST https://example.com/?a=1&b=1 body:BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD", _matcher.ComputeFingerprint(entry));
    }
}
