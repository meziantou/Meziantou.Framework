#pragma warning disable CA5394 // Do not use insecure randomness
using System.Text.RegularExpressions;
using Meziantou.Framework.UrlPatternInternal;

namespace Meziantou.Framework.Tests;

/// <summary>
/// Unit tests for UrlPattern based on WHATWG URL Pattern Spec examples.
/// See: <see href="https://urlpattern.spec.whatwg.org/"/>
/// See: <see href="https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API"/>
/// </summary>
public sealed class UrlPatternTests
{
    [Fact]
    public void ReadmeExample_Usage()
    {
        #region UrlPattern_Usage
        // Create a pattern from a URL pattern init
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/books/:id",
        });

        // Test if a URL matches the pattern
        Assert.True(pattern.IsMatch("https://example.com/books/123"));

        // Create a pattern from a pattern string
        var pattern2 = UrlPattern.Create("https://example.com/api/:version/*");
        Assert.True(pattern2.IsMatch("https://example.com/api/v1/users"));

        // Use wildcards
        var wildcardPattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files/*",
        });
        Assert.True(wildcardPattern.IsMatch("https://example.com/files/a/b/c"));

        // Use modifiers (optional, one-or-more, zero-or-more)
        var optionalPattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/items{/:category}?",
        });
        Assert.True(optionalPattern.IsMatch("https://example.com/items"));
        Assert.True(optionalPattern.IsMatch("https://example.com/items/books"));

        // Case-insensitive matching
        var caseInsensitivePattern = UrlPattern.Create(
            new UrlPatternInit { Pathname = "/Books/:id" },
            new UrlPatternOptions { IgnoreCase = true });
        Assert.True(caseInsensitivePattern.IsMatch("https://example.com/BOOKS/123"));

        // Execute pattern and capture groups
        var pattern3 = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/users/:userId/posts/:postId",
        });
        UrlPatternResult? result = pattern3.Match("https://example.com/users/42/posts/99");
        Assert.NotNull(result);
        Assert.Equal("42", result.Pathname.Groups["userId"]);
        Assert.Equal("99", result.Pathname.Groups["postId"]);
        #endregion
    }

    [Fact]
    public void UrlPattern_Example()
    {
        #region UrlPattern_Example
        // Create a pattern and test if a URL matches
        var pattern = UrlPattern.Create("https://example.com/users/:id");
        Assert.True(pattern.IsMatch("https://example.com/users/123"));

        // Extract captured groups from a URL
        var result = pattern.Match("https://example.com/users/456");
        Assert.NotNull(result);
        Assert.Equal("456", result.Pathname.Groups["id"]);

        // Use wildcards to match any value
        var wildcardPattern = UrlPattern.Create("https://*.example.com/*");
        Assert.True(wildcardPattern.IsMatch("https://api.example.com/data"));
        #endregion
    }

    // https://urlpattern.spec.whatwg.org/#example-1
    [Fact]
    public void Create_WithPatternStringAndBaseUrl_ShouldWork()
    {
        var pattern = UrlPattern.Create("/books/:id", "https://example.com");

        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
        Assert.Equal("/books/:id", pattern.Pathname);
    }

    // https://urlpattern.spec.whatwg.org/#example-2
    [Fact]
    public void Create_WithUrlPatternInit_ShouldWork()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/books/:id",
        });

        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
        Assert.Equal("/books/:id", pattern.Pathname);
    }

    // https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API#matching_url_paths
    [Fact]
    public void IsMatch_WithMatchingUrl_ShouldReturnTrue()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        Assert.True(pattern.IsMatch("https://example.com/books/123"));
    }

    [Fact]
    public void IsMatch_WithNonMatchingUrl_ShouldReturnFalse()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        Assert.False(pattern.IsMatch("https://example.com/articles/123"));
    }

    // https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API#named_groups
    [Fact]
    public void Create_WithNamedGroup_ShouldNormalizePattern()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/product/:id",
        });

        Assert.True(pattern.IsMatch("https://example.com/product/123"));
        Assert.True(pattern.IsMatch("https://example.com/product/abc"));
        Assert.False(pattern.IsMatch("https://example.com/product/")); // Empty segment should not match
        Assert.False(pattern.IsMatch("https://example.com/product")); // Missing segment
    }

    // https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API#wildcards
    [Fact]
    public void Create_WithWildcard_ShouldMatchAnyValue()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/product/*",
        });

        Assert.True(pattern.IsMatch("https://example.com/product/123"));
        Assert.True(pattern.IsMatch("https://example.com/product/abc/def"));
    }

    // https://developer.mozilla.org/en-US/docs/Web/API/URL_Pattern_API#pattern_syntax
    [Fact]
    public void Create_WithOptionalGroup_ShouldMatchWithOrWithout()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books{/:category}?",
        });

        Assert.True(pattern.IsMatch("https://example.com/books"));
        Assert.True(pattern.IsMatch("https://example.com/books/fiction"));
    }

    // Protocol matching
    [Fact]
    public void IsMatch_MatchProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
        });

        Assert.True(pattern.IsMatch("https://example.com"));
        Assert.False(pattern.IsMatch("http://example.com"));
    }

    // Hostname matching
    [Fact]
    public void IsMatch_MatchHostname()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "example.com",
        });

        Assert.True(pattern.IsMatch("https://example.com/path"));
        Assert.False(pattern.IsMatch("https://other.com/path"));
    }

    // Port matching
    [Fact]
    public void IsMatch_MatchPort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Port = "8080",
        });

        Assert.True(pattern.IsMatch("https://example.com:8080/path"));
        Assert.False(pattern.IsMatch("https://example.com:9090/path"));
    }

    // Search/query matching
    [Fact]
    public void IsMatch_MatchSearch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Search = "foo=:value",
        });

        Assert.True(pattern.IsMatch("https://example.com?foo=bar"));
        Assert.True(pattern.IsMatch("https://example.com?foo=123"));
    }

    // Hash/fragment matching
    [Fact]
    public void IsMatch_MatchHash()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hash = "section-:id",
        });

        Assert.True(pattern.IsMatch("https://example.com#section-1"));
        Assert.True(pattern.IsMatch("https://example.com#section-abc"));
    }

    // Case insensitive matching
    [Fact]
    public void IsMatch_IgnoreCase_ShouldMatchCaseInsensitively()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        }, new UrlPatternOptions { IgnoreCase = true });

        Assert.True(pattern.IsMatch("https://example.com/BOOKS/123"));
        Assert.True(pattern.IsMatch("https://example.com/Books/123"));
    }

    [Fact]
    public void IsMatch_IgnoreCase_AppliesToThePathnameSearchAndHash()
    {
        var options = new UrlPatternOptions { IgnoreCase = true };

        Assert.True(UrlPattern.Create(new UrlPatternInit { Pathname = "/Books" }, options)
            .IsMatch("https://example.com/books"));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Search = "Foo=Bar" }, options)
            .IsMatch("https://example.com?foo=bar"));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Hash = "Section" }, options)
            .IsMatch("https://example.com#section"));
    }

    [Fact]
    public void IsMatch_IgnoreCase_DoesNotApplyToTheUsernamePasswordOrPort()
    {
        // Per the spec, ignoreCase only reaches the pathname, search and hash components
        var options = new UrlPatternOptions { IgnoreCase = true };

        Assert.False(UrlPattern.Create(new UrlPatternInit { Username = "Admin" }, options)
            .IsMatch(new UrlPatternInit { Username = "admin" }));

        Assert.False(UrlPattern.Create(new UrlPatternInit { Password = "Secret" }, options)
            .IsMatch(new UrlPatternInit { Password = "secret" }));
    }

    // Full URL pattern string
    [Fact]
    public void Create_WithFullUrlPatternString_ShouldParse()
    {
        var pattern = UrlPattern.Create("https://example.com/books/:id");

        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
        Assert.Equal("/books/:id", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/books/123"));
    }

    // Wildcard protocol
    [Fact]
    public void IsMatch_WildcardProtocol_ShouldMatchAny()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "*",
            Hostname = "example.com",
        });

        Assert.True(pattern.IsMatch("https://example.com"));
        Assert.True(pattern.IsMatch("http://example.com"));
        Assert.True(pattern.IsMatch("ftp://example.com"));
    }

    // Wildcard hostname
    [Fact]
    public void IsMatch_WildcardHostname_ShouldMatchAny()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "*",
        });

        Assert.True(pattern.IsMatch("https://example.com"));
        Assert.True(pattern.IsMatch("https://foo.bar.com"));
    }

    // Multiple path segments
    [Fact]
    public void IsMatch_MultiplePathSegments()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/api/:version/users/:userId/posts/:postId",
        });

        Assert.True(pattern.IsMatch("https://example.com/api/v1/users/123/posts/456"));
        Assert.False(pattern.IsMatch("https://example.com/api/v1/users/123"));
    }

    // HasRegExpGroups property
    [Fact]
    public void HasRegExpGroups_WithNamedGroups_ShouldReturnFalse()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        // Named groups like :id are not regexp groups - they're segment wildcards
        Assert.False(pattern.HasRegExpGroups);
    }

    [Fact]
    public void HasRegExpGroups_WithCustomRegExp_ShouldReturnTrue()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id(\\d+)",
        });

        Assert.True(pattern.HasRegExpGroups);
    }

    // Test with Uri input
    [Fact]
    public void IsMatch_WithUriInput_ShouldWork()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var uri = new System.Uri("https://example.com/books/123");
        Assert.True(pattern.IsMatch(uri));
    }

    [Fact]
    public void IsMatch_WithUrlPatternInitInput_ShouldWork()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
        });

        var result = pattern.IsMatch(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/any/path",
        });

        Assert.True(result);
    }

    // Fixed text pattern
    [Fact]
    public void IsMatch_FixedPathname_ShouldMatchExactly()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/exact/path",
        });

        Assert.True(pattern.IsMatch("https://example.com/exact/path"));
        Assert.False(pattern.IsMatch("https://example.com/exact/path/extra"));
        Assert.False(pattern.IsMatch("https://example.com/wrong/path"));
    }

    // Empty component
    [Fact]
    public void IsMatch_EmptySearch_ShouldMatchNoQueryString()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path",
            Search = "",
        });

        Assert.True(pattern.IsMatch("https://example.com/path"));
        Assert.False(pattern.IsMatch("https://example.com/path?query=value"));
    }

    // Default port handling - https uses 443
    [Fact]
    public void Create_HttpsWithPort443_ShouldNormalizeToEmptyPort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Port = "443",
        });

        // The port should be normalized to empty string for default HTTPS port
        Assert.Equal("", pattern.Port);
    }

    // Default port handling - http uses 80
    [Fact]
    public void Create_HttpWithPort80_ShouldNormalizeToEmptyPort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "http",
            Hostname = "example.com",
            Port = "80",
        });

        Assert.Equal("", pattern.Port);
    }

    // Special scheme handling
    [Theory]
    [InlineData("http")]
    [InlineData("https")]
    [InlineData("ws")]
    [InlineData("wss")]
    [InlineData("ftp")]
    public void IsMatch_SpecialSchemes_ShouldBeRecognized(string scheme)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = scheme,
            Hostname = "example.com",
            Pathname = "/",
        });

        Assert.Equal(scheme, pattern.Protocol);
    }

    // Repeated modifiers
    [Fact]
    public void Create_WithOneOrMoreModifier_ShouldMatchMultiple()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files/:path+",
        });

        Assert.True(pattern.IsMatch("https://example.com/files/a"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b/c"));
        Assert.False(pattern.IsMatch("https://example.com/files"));
    }

    [Fact]
    public void Create_WithZeroOrMoreModifier_ShouldMatchZeroOrMore()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files/:path*",
        });

        Assert.True(pattern.IsMatch("https://example.com/files"));
        Assert.True(pattern.IsMatch("https://example.com/files/a"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b"));
    }

    // Exception tests
    [Fact]
    public void Create_WithInvalidPattern_ShouldThrowUrlPatternException()
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/:name(",  // Unclosed parenthesis
        }));
    }

    [Fact]
    public void Create_WithNullPatternString_ShouldThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => UrlPattern.Create((string)null!));
    }

    [Fact]
    public void Create_WithNullInit_ShouldThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => UrlPattern.Create((UrlPatternInit)null!));
    }

    // Escaped characters
    [Fact]
    public void IsMatch_EscapedCharacters()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path\\:literal",
        });

        Assert.True(pattern.IsMatch("https://example.com/path:literal"));
    }

    // Base URL processing
    [Fact]
    public void Create_WithRelativePatternAndBaseUrl_ShouldResolve()
    {
        var pattern = UrlPattern.Create("/:id", "https://example.com/base");

        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
    }

    // IP address patterns
    [Fact]
    public void IsMatch_IPv4Address()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "127.0.0.1",
        });

        Assert.True(pattern.IsMatch("https://127.0.0.1/path"));
        Assert.False(pattern.IsMatch("https://127.0.0.2/path"));
    }

    // Note: IPv6 address patterns require special handling in the WHATWG spec.
    // The brackets are part of the URL syntax, not the hostname pattern syntax.
    // Testing with actual IPv6 address format.
    [Fact]
    public void IsMatch_IPv6Address()
    {
        // IPv6 addresses in URL patterns should be specified without brackets
        // as the hostname component doesn't include the brackets
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "*", // Use wildcard to match any IPv6 address
        });

        Assert.True(pattern.IsMatch("https://[::1]/path"));
    }

    // Subdomain patterns
    [Fact]
    public void IsMatch_SubdomainWildcard()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "*.example.com",
        });

        Assert.True(pattern.IsMatch("https://www.example.com/path"));
        Assert.True(pattern.IsMatch("https://sub.example.com/path"));
        Assert.True(pattern.IsMatch("https://deep.sub.example.com/path"));
    }

    // URL encoding
    [Fact]
    public void IsMatch_PercentEncodedPath()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path%20with%20spaces",
        });

        Assert.True(pattern.IsMatch("https://example.com/path%20with%20spaces"));
    }

    // Unicode in patterns - patterns match after URL encoding
    [Fact]
    public void IsMatch_UnicodeInPath()
    {
        // Unicode in patterns is percent-encoded during normalization
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/caf%C3%A9",
        });

        Assert.True(pattern.IsMatch("https://example.com/caf%C3%A9"));
    }

    // Complex pattern combinations
    [Fact]
    public void IsMatch_ComplexPatternWithMultipleComponents()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "*.example.com",
            Pathname = "/api/:version/users/:id",
            Search = "format=:format",
        });

        Assert.True(pattern.IsMatch("https://api.example.com/api/v1/users/123?format=json"));
        Assert.False(pattern.IsMatch("http://api.example.com/api/v1/users/123?format=json")); // Wrong protocol
    }

    // Empty patterns - empty string in init becomes wildcard
    [Fact]
    public void IsMatch_EmptyPathname()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/",  // Use explicit root path
        });

        // Root pathname matches root URL
        Assert.True(pattern.IsMatch("https://example.com"));
        Assert.True(pattern.IsMatch("https://example.com/"));
    }

    // Pattern with only wildcards
    [Fact]
    public void IsMatch_AllWildcards()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "*",
            Hostname = "*",
            Pathname = "*",
        });

        Assert.True(pattern.IsMatch("https://example.com/any/path"));
        Assert.True(pattern.IsMatch("http://other.org/different"));
    }

    // Groups and modifiers
    [Fact]
    public void IsMatch_GroupWithOptionalModifier()
    {
        // Each group with modifier applies to that group
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/items{/:category}?{/:subcategory}?",
        });

        Assert.True(pattern.IsMatch("https://example.com/items"));
        Assert.True(pattern.IsMatch("https://example.com/items/electronics"));
        Assert.True(pattern.IsMatch("https://example.com/items/electronics/phones"));
    }

    [Fact]
    public void IsMatch_GroupWithOneOrMoreModifier()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files{/:segment}+",
        });

        Assert.True(pattern.IsMatch("https://example.com/files/a"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b/c"));
        Assert.False(pattern.IsMatch("https://example.com/files"));
    }

    [Fact]
    public void IsMatch_GroupWithZeroOrMoreModifier()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files{/:segment}*",
        });

        Assert.True(pattern.IsMatch("https://example.com/files"));
        Assert.True(pattern.IsMatch("https://example.com/files/a"));
        Assert.True(pattern.IsMatch("https://example.com/files/a/b"));
    }

    // Custom regex patterns
    [Fact]
    public void IsMatch_CustomRegexForNumericId()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/users/:id(\\d+)",
        });

        Assert.True(pattern.IsMatch("https://example.com/users/123"));
        Assert.False(pattern.IsMatch("https://example.com/users/abc"));
    }

    [Fact]
    public void IsMatch_CustomRegexForAlphanumeric()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/items/:code([a-z]{3}\\d{3})",
        });

        Assert.True(pattern.IsMatch("https://example.com/items/abc123"));
        Assert.False(pattern.IsMatch("https://example.com/items/ABC123")); // Case sensitive by default
        Assert.False(pattern.IsMatch("https://example.com/items/ab12")); // Wrong format
    }

    // Port patterns
    [Fact]
    public void IsMatch_WildcardPort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Port = "*",
        });

        Assert.True(pattern.IsMatch("https://example.com:8080/path"));
        Assert.True(pattern.IsMatch("https://example.com:9090/path"));
        Assert.True(pattern.IsMatch("https://example.com/path")); // Default port
    }

    [Fact]
    public void IsMatch_SpecificPort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "example.com",
            Port = "8080",
        });

        Assert.True(pattern.IsMatch("https://example.com:8080/path"));
        Assert.False(pattern.IsMatch("https://example.com:9090/path"));
    }

    // Username and password patterns
    [Fact]
    public void IsMatch_UsernamePattern()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Username = ":user",
        });

        Assert.True(pattern.IsMatch("https://john@example.com/path"));
        Assert.True(pattern.IsMatch("https://jane@example.com/path"));
    }

    [Fact]
    public void IsMatch_PasswordPattern()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Password = ":pass",
        });

        Assert.True(pattern.IsMatch("https://user:secret@example.com/path"));
    }

    [Theory]
    // url, expected username, expected password
    [InlineData("https://example.com/path", "", "")]
    [InlineData("https://john@example.com/path", "john", "")]
    [InlineData("https://john:secret@example.com/path", "john", "secret")]
    [InlineData("https://:secret@example.com/path", "", "secret")]
    // Only the first ":" separates the two; the rest belongs to the password, where it is percent-encoded
    [InlineData("https://john:pa:ss@example.com/path", "john", "pa%3Ass")]
    public void Match_SplitsTheUserInfoIntoUsernameAndPassword(string url, string expectedUsername, string expectedPassword)
    {
        var result = UrlPattern.Create(new UrlPatternInit()).Match(url);

        Assert.NotNull(result);
        Assert.Equal(expectedUsername, result.Username.Input);
        Assert.Equal(expectedPassword, result.Password.Input);
    }

    // Trailing slash handling
    [Fact]
    public void IsMatch_TrailingSlash()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/",
        });

        Assert.True(pattern.IsMatch("https://example.com/path/"));
        Assert.False(pattern.IsMatch("https://example.com/path")); // No trailing slash
    }

    // Double wildcards
    [Fact]
    public void IsMatch_DoubleWildcardInPath()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/*/items/*",
        });

        Assert.True(pattern.IsMatch("https://example.com/category/items/123"));
        Assert.True(pattern.IsMatch("https://example.com/any/items/thing/deep"));
    }

    // Case sensitivity tests
    [Fact]
    public void IsMatch_CaseSensitiveHostname()
    {
        // Hostnames should be case-insensitive by URL spec
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hostname = "example.com",
        });

        Assert.True(pattern.IsMatch("https://EXAMPLE.COM/path"));
        Assert.True(pattern.IsMatch("https://Example.Com/path"));
    }

    [Fact]
    public void IsMatch_CaseSensitiveProtocol()
    {
        // Protocols should be case-insensitive
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
        });

        Assert.True(pattern.IsMatch("HTTPS://example.com/path"));
    }

    // Search parameter patterns
    [Fact]
    public void IsMatch_MultipleSearchParameters()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Search = "foo=:foo&bar=:bar",
        });

        Assert.True(pattern.IsMatch("https://example.com?foo=1&bar=2"));
    }

    [Fact]
    public void IsMatch_WildcardSearch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Search = "*",
        });

        Assert.True(pattern.IsMatch("https://example.com?any=query&string=here"));
        Assert.True(pattern.IsMatch("https://example.com?"));
    }

    // Hash patterns
    [Fact]
    public void IsMatch_WildcardHash()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Hash = "*",
        });

        Assert.True(pattern.IsMatch("https://example.com#anything"));
        Assert.True(pattern.IsMatch("https://example.com#"));
    }

    // Literal special characters
    [Fact]
    public void IsMatch_EscapedWildcard()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/\\*literal",
        });

        Assert.True(pattern.IsMatch("https://example.com/path/*literal"));
        Assert.False(pattern.IsMatch("https://example.com/path/anythingliteral"));
    }

    [Fact]
    public void IsMatch_QuestionMarkInPath()
    {
        // Question marks in the pathname are typically percent-encoded in URLs
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/item%3F",
        });

        Assert.True(pattern.IsMatch("https://example.com/path/item%3F"));
    }

    // Complex patterns with dots
    [Fact]
    public void IsMatch_PatternWithDot()
    {
        // Dots between fixed text parts work normally
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/api/v1.:format",
        });

        Assert.True(pattern.IsMatch("https://example.com/api/v1.json"));
        Assert.True(pattern.IsMatch("https://example.com/api/v1.xml"));
    }

    // Invalid URL handling
    [Fact]
    public void IsMatch_WithInvalidUrl_ShouldReturnFalse()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path",
        });

        Assert.False(pattern.IsMatch("not-a-valid-url"));
    }

    [Theory]
    [InlineData("not-a-valid-url")]
    [InlineData("::::")]
    [InlineData("http://[/")]
    [InlineData("")]
    public void MatchAndIsMatch_WithUnparsableUrl_ReportNoMatch(string url)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/path" });

        Assert.False(pattern.IsMatch(url));
        Assert.Null(pattern.Match(url));
    }

    [Fact]
    public void MatchAndIsMatch_WithUnparsableBaseUrl_ReportNoMatch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/path" });

        Assert.False(pattern.IsMatch("/path", "not-a-valid-base"));
        Assert.Null(pattern.Match("/path", "not-a-valid-base"));
    }

    // File URLs
    [Fact]
    public void IsMatch_FileProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "file",
            Pathname = "/path/to/file.txt",
        });

        Assert.True(pattern.IsMatch("file:///path/to/file.txt"));
    }

    // Data URLs
    [Fact]
    public void IsMatch_DataProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "data",
        });

        Assert.True(pattern.IsMatch("data:text/plain;base64,SGVsbG8="));
    }

    // WebSocket URLs
    [Fact]
    public void IsMatch_WebSocketProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "wss",
            Hostname = "example.com",
            Pathname = "/socket",
        });

        Assert.True(pattern.IsMatch("wss://example.com/socket"));
    }

    // Pattern string parsing tests
    [Fact]
    public void IsMatch_PatternStringWithAllComponents()
    {
        // Note: URL pattern parsing may handle userinfo differently
        var pattern = UrlPattern.Create("https://example.com:8080/path?query#hash");

        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
        Assert.Equal("8080", pattern.Port);
        Assert.Equal("/path", pattern.Pathname);
        Assert.Equal("query", pattern.Search);
        Assert.Equal("hash", pattern.Hash);
    }

    // Edge cases
    [Fact]
    public void IsMatch_EmptyNamedGroup()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/:name",
        });

        // Empty segment should not match a named parameter
        Assert.False(pattern.IsMatch("https://example.com/"));
    }

    [Fact]
    public void IsMatch_NamedGroupWithSlash()
    {
        // Named groups without modifiers don't match across slashes
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/:name",
        });

        Assert.True(pattern.IsMatch("https://example.com/value"));
        Assert.False(pattern.IsMatch("https://example.com/value/extra"));
    }

    // Multiple patterns with same prefix
    [Fact]
    public void IsMatch_OverlappingPatterns()
    {
        var pattern1 = UrlPattern.Create(new UrlPatternInit { Pathname = "/api/users" });
        var pattern2 = UrlPattern.Create(new UrlPatternInit { Pathname = "/api/users/:id" });

        Assert.True(pattern1.IsMatch("https://example.com/api/users"));
        Assert.False(pattern1.IsMatch("https://example.com/api/users/123"));

        Assert.False(pattern2.IsMatch("https://example.com/api/users"));
        Assert.True(pattern2.IsMatch("https://example.com/api/users/123"));
    }

    // Relative URLs with base
    [Fact]
    public void IsMatch_RelativeUrlWithBase()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/:id",
        });

        Assert.True(pattern.IsMatch("/path/123", "https://example.com"));
    }

    // Test with various URL formats
    [Theory]
    [InlineData("https://example.com", true)]
    [InlineData("https://example.com/", true)]
    [InlineData("https://example.com:443", true)]
    [InlineData("https://example.com:443/", true)]
    public void IsMatch_HttpsDefaultPort_Variations(string url, bool expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
        });

        Assert.Equal(expected, pattern.IsMatch(url));
    }

    // Pathname normalization
    [Fact]
    public void IsMatch_PathWithDotSegments()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/a/b/c",
        });

        // URLs are normalized, so /a/./b/../b/c becomes /a/b/c
        Assert.True(pattern.IsMatch("https://example.com/a/./b/../b/c"));
    }

    // ===========================================
    // Exec() Method Tests
    // ===========================================

    // https://urlpattern.spec.whatwg.org/#dom-urlpattern-exec
    // https://developer.mozilla.org/en-US/docs/Web/API/URLPattern/exec
    [Fact]
    public void Match_WithMatchingUrl_ShouldReturnResult()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var result = pattern.Match("https://example.com/books/123");

        Assert.NotNull(result);
        Assert.Equal("/books/123", result.Pathname.Input);
        Assert.Contains("id", result.Pathname.Groups);
        Assert.Equal("123", result.Pathname.Groups["id"]);
    }

    [Fact]
    public void Match_WithNonMatchingUrl_ShouldReturnNull()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var result = pattern.Match("https://example.com/articles/123");

        Assert.Null(result);
    }

    [Fact]
    public void Match_WithMultipleNamedGroups_ShouldCaptureAll()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/users/:userId/posts/:postId",
        });

        var result = pattern.Match("https://example.com/users/42/posts/99");

        Assert.NotNull(result);
        Assert.Equal("42", result.Pathname.Groups["userId"]);
        Assert.Equal("99", result.Pathname.Groups["postId"]);
    }

    [Fact]
    public void Match_WithWildcard_ShouldCaptureWildcardValue()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/files/*",
        });

        var result = pattern.Match("https://example.com/files/path/to/file.txt");

        Assert.NotNull(result);
        // Wildcard creates a group with index "0"
        Assert.Equal("path/to/file.txt", result.Pathname.Groups["0"]);
    }

    [Fact]
    public void Match_WithOptionalGroup_MatchingWithGroup()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books{/:category}?",
        });

        var result = pattern.Match("https://example.com/books/fiction");

        Assert.NotNull(result);
        Assert.Equal("fiction", result.Pathname.Groups["category"]);
    }

    [Fact]
    public void Match_WithOptionalGroup_MatchingWithoutGroup()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books{/:category}?",
        });

        var result = pattern.Match("https://example.com/books");

        Assert.NotNull(result);
        Assert.Null(result.Pathname.Groups["category"]);
    }

    [Fact]
    public void Match_AllComponents_ShouldPopulateAllResults()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = ":protocol",
            Hostname = ":subdomain.example.com",
            Port = ":port",
            Pathname = "/:path",
            Search = ":query",
            Hash = ":hash",
        });

        var result = pattern.Match("https://api.example.com:8080/users?name=test#section");

        Assert.NotNull(result);

        Assert.Equal("https", result.Protocol.Input);
        Assert.Equal("https", result.Protocol.Groups["protocol"]);

        Assert.Equal("api.example.com", result.Hostname.Input);
        Assert.Equal("api", result.Hostname.Groups["subdomain"]);

        Assert.Equal("8080", result.Port.Input);
        Assert.Equal("8080", result.Port.Groups["port"]);

        Assert.Equal("/users", result.Pathname.Input);
        Assert.Equal("users", result.Pathname.Groups["path"]);

        Assert.Equal("name=test", result.Search.Input);
        Assert.Equal("name=test", result.Search.Groups["query"]);

        Assert.Equal("section", result.Hash.Input);
        Assert.Equal("section", result.Hash.Groups["hash"]);
    }

    [Fact]
    public void Match_WithUri_ShouldReturnResult()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var uri = new System.Uri("https://example.com/books/456");
        var result = pattern.Match(uri);

        Assert.NotNull(result);
        Assert.Equal("456", result.Pathname.Groups["id"]);
    }

    [Fact]
    public void Match_WithUrlPatternInit_ShouldReturnResult()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var input = new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/books/789",
        };

        var result = pattern.Match(input);

        Assert.NotNull(result);
        Assert.Equal("789", result.Pathname.Groups["id"]);
    }

    [Fact]
    public void Match_WithBaseUrl_ShouldResolveRelativeUrl()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var result = pattern.Match("/books/999", "https://example.com");

        Assert.NotNull(result);
        Assert.Equal("999", result.Pathname.Groups["id"]);
    }

    [Fact]
    public void Match_InputContainsOriginalUrl()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/path/:segment",
        });

        var result = pattern.Match("https://example.com/path/value");

        Assert.NotNull(result);
        Assert.Single(result.Inputs);
        Assert.Equal("https://example.com/path/value", result.Inputs[0].Url);
    }

    [Fact]
    public void Match_InputContainsUrlPatternInit_WhenUsingInitInput()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        var input = new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/books/123",
        };

        var result = pattern.Match(input);

        Assert.NotNull(result);
        Assert.Single(result.Inputs);
        var inputInit = result.Inputs[0].Init;
        Assert.NotNull(inputInit);
        Assert.Equal("https", inputInit.Protocol);
        Assert.Equal("example.com", inputInit.Hostname);
        Assert.Equal("/books/123", inputInit.Pathname);
    }

    [Fact]
    public void Match_ProtocolMatching_ShouldCaptureProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "http{s}?",
        });

        var httpResult = pattern.Match("http://example.com");
        var httpsResult = pattern.Match("https://example.com");

        Assert.NotNull(httpResult);
        Assert.Equal("http", httpResult.Protocol.Input);

        Assert.NotNull(httpsResult);
        Assert.Equal("https", httpsResult.Protocol.Input);
    }

    [Fact]
    public void Match_WithRegexpGroup_ShouldCapture()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/items/:id(\\d+)",
        });

        var result = pattern.Match("https://example.com/items/42");

        Assert.NotNull(result);
        Assert.Equal("42", result.Pathname.Groups["id"]);

        // Non-matching due to regex constraint
        var nullResult = pattern.Match("https://example.com/items/abc");
        Assert.Null(nullResult);
    }

    [Fact]
    public void Match_WithNamedWildcard_ShouldCapture()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/static/:path*",
        });

        var result = pattern.Match("https://example.com/static/css/styles/main.css");

        Assert.NotNull(result);
        Assert.Equal("css/styles/main.css", result.Pathname.Groups["path"]);
    }

    [Theory]
    [InlineData("/books/:id.json", "/books/:id.json")]
    [InlineData("/assets/*.png", "/assets/*.png")]
    [InlineData("/:name-suffix", "/:name-suffix")]
    [InlineData("/file-:name-v:version.txt", "/file-:name-v:version.txt")]
    [InlineData("/{:name}text", "/{:name}text")]
    public void Create_LiteralFollowingAGroup_KeepsThePathnameUnchanged(string pathname, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = pathname });

        Assert.Equal(expected, pattern.Pathname);
    }

    [Theory]
    [InlineData("/books/:id.json", "https://example.com/books/123.json")]
    [InlineData("/assets/*.png", "https://example.com/assets/logo.png")]
    [InlineData("/:name-suffix", "https://example.com/value-suffix")]
    [InlineData("/file-:name-v:version.txt", "https://example.com/file-report-v2.txt")]
    public void IsMatch_LiteralFollowingAGroup_ShouldMatch(string pathname, string url)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = pathname });

        Assert.True(pattern.IsMatch(url));
    }

    [Fact]
    public void Match_ExtensionAfterAGroup_ShouldCaptureWithoutTheExtension()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id.json" });

        var result = pattern.Match("https://example.com/books/123.json");

        Assert.NotNull(result);
        Assert.Equal("123", result.Pathname.Groups["id"]);
        Assert.False(pattern.IsMatch("https://example.com/books/123/.json"));
    }

    [Fact]
    public void Create_FromPatternString_LiteralFollowingAGroupIsPreserved()
    {
        var pattern = UrlPattern.Create("https://example.com/books/:id.json");

        Assert.Equal("/books/:id.json", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/books/123.json"));
    }

    // https://urlpattern.spec.whatwg.org/ - "https://example.com" matches any URL on that origin
    [Fact]
    public void Create_BareOrigin_MatchesAnyUrlOnThatOrigin()
    {
        var pattern = UrlPattern.Create("https://example.com");

        Assert.Equal("*", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/"));
        Assert.True(pattern.IsMatch("https://example.com/anything"));
        Assert.True(pattern.IsMatch("https://example.com/a/b/c?q=1#h"));
        Assert.False(pattern.IsMatch("https://other.com/anything"));
    }

    [Fact]
    public void Create_BareOriginWithPort_MatchesAnyUrlOnThatOrigin()
    {
        var pattern = UrlPattern.Create("https://example.com:8443");

        Assert.Equal("*", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com:8443/anything"));
        Assert.False(pattern.IsMatch("https://example.com/anything"));
    }

    [Fact]
    public void Create_OriginWithTrailingSlash_MatchesOnlyTheRoot()
    {
        var pattern = UrlPattern.Create("https://example.com/");

        Assert.Equal("/", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/"));
        Assert.False(pattern.IsMatch("https://example.com/anything"));
    }

    [Fact]
    public void Create_OriginWithHash_StillDefaultsThePathnameToTheRoot()
    {
        var pattern = UrlPattern.Create("https://example.com#section");

        Assert.Equal("/", pattern.Pathname);
        Assert.Equal("section", pattern.Hash);
        Assert.True(pattern.IsMatch("https://example.com/#section"));
        Assert.False(pattern.IsMatch("https://example.com/anything#section"));
    }

    [Fact]
    public void Create_WithBaseUrl_InheritsTheSearchAndTheHash()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { BaseUrl = "https://example.com/foo?a=1#h" });

        Assert.Equal("/foo", pattern.Pathname);
        Assert.Equal("a=1", pattern.Search);
        Assert.Equal("h", pattern.Hash);
        Assert.True(pattern.IsMatch("https://example.com/foo?a=1#h"));
        Assert.False(pattern.IsMatch("https://example.com/foo?other=1#h"));
        Assert.False(pattern.IsMatch("https://example.com/foo?a=1#other"));
    }

    [Fact]
    public void Create_WithBaseUrl_DoesNotInheritAComponentLessSpecificThanTheInit()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            BaseUrl = "https://example.com:8443/base",
        });

        Assert.Equal("*", pattern.Hostname);
        Assert.Equal("*", pattern.Port);
        Assert.Equal("*", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://other.example/anything"));
    }

    [Fact]
    public void Create_WithBaseUrl_DoesNotInheritThePathnameWhenThePortIsSpecified()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Port = "8443",
            BaseUrl = "https://example.com:8443/base",
        });

        Assert.Equal("*", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com:8443/anything"));
    }

    [Theory]
    [InlineData("https://example.com/x/:id", "https://example.com/x/:id", "https://example.com/x/anything")]
    [InlineData("https://example.com/a(b)", "https://example.com/a(b)", "https://example.com/aXb")]
    public void Create_WithBaseUrl_TreatsThePathAsLiteralText(string baseUrl, string literalUrl, string patternishUrl)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { BaseUrl = baseUrl });

        Assert.True(pattern.IsMatch(literalUrl));
        Assert.False(pattern.IsMatch(patternishUrl));
    }

    [Fact]
    public void Create_WithBaseUrl_TreatsTheHostAsLiteralText()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { BaseUrl = "https://a.example.com/" });

        Assert.True(pattern.IsMatch("https://a.example.com/"));
        Assert.False(pattern.IsMatch("https://axexample.com/"));
    }

    [Fact]
    public void Create_WithBaseUrl_StillResolvesARelativePathname()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "books/:id",
            BaseUrl = "https://example.com/base/index.html",
        });

        Assert.Equal("/base/books/:id", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/base/books/42"));
    }

    [Fact]
    public void IsMatch_WithBaseUrlOnTheInput_InheritsWithoutEscaping()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/x/*" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { BaseUrl = "https://example.com/x/a(b)" }));
    }

    [Fact]
    public void IsMatch_ComponentWithANewLine_IgnoresIt()
    {
        // The basic URL parser removes every tab and newline from its input before it does anything else,
        // so canonicalizing a component drops them on both sides of a match
        Assert.True(UrlPattern.Create(new UrlPatternInit { Pathname = "/admin" })
            .IsMatch(new UrlPatternInit { Pathname = "/admin\n" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Pathname = "/admin" })
            .IsMatch(new UrlPatternInit { Pathname = "\n/admin" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Hostname = "example.com" })
            .IsMatch(new UrlPatternInit { Hostname = "example.com\n" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Protocol = "https" })
            .IsMatch(new UrlPatternInit { Protocol = "https\n" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Search = "a=1" })
            .IsMatch(new UrlPatternInit { Search = "a=1\n" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Hash = "top" })
            .IsMatch(new UrlPatternInit { Hash = "top\n" }));

        // A username is percent-encoded rather than parsed, so a newline survives as an escape
        Assert.False(UrlPattern.Create(new UrlPatternInit { Username = "john" })
            .IsMatch(new UrlPatternInit { Username = "john\n" }));
    }

    [Fact]
    public void IsMatch_TrailingContentAfterAGroupsFixedSuffix_ShouldNotMatch()
    {
        // The group itself is "[^/]+?", which matches "123x" in JavaScript too, so the trailing text
        // has to be rejected by the literal that follows the group rather than by the group.
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id/edit" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Pathname = "/books/123/edit" }));
        Assert.False(pattern.IsMatch(new UrlPatternInit { Pathname = "/books/123/edit/x" }));
    }

    [Theory]
    [InlineData("HTTPS")]
    [InlineData("https:")]
    [InlineData("HTTPS:")]
    public void IsMatch_InitInput_CanonicalizesTheProtocol(string protocol)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "https" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Protocol = protocol }));
    }

    [Fact]
    public void IsMatch_InitInput_CanonicalizesTheHostname()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = "example.com" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Hostname = "EXAMPLE.com" }));
    }

    [Fact]
    public void IsMatch_InitInput_StripsTheSearchAndHashPrefixes()
    {
        Assert.True(UrlPattern.Create(new UrlPatternInit { Search = "a=1" })
            .IsMatch(new UrlPatternInit { Search = "?a=1" }));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Hash = "top" })
            .IsMatch(new UrlPatternInit { Hash = "#top" }));
    }

    [Fact]
    public void Match_InitInput_CanonicalizesTheInputAndReportsItUnchanged()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "https", Hostname = "example.com" });

        var result = pattern.Match(new UrlPatternInit { Protocol = "HTTPS:", Hostname = "EXAMPLE.com" });

        Assert.NotNull(result);
        Assert.Equal("https", result.Protocol.Input);
        Assert.Equal("example.com", result.Hostname.Input);

        // Inputs reports what the caller supplied, not the canonicalized form
        var suppliedInit = Assert.Single(result.Inputs).Init;
        Assert.NotNull(suppliedInit);
        Assert.Equal("HTTPS:", suppliedInit.Protocol);
        Assert.Equal("EXAMPLE.com", suppliedInit.Hostname);
    }

    [Fact]
    public void IsMatch_InitInput_StillRejectsAValueThatDoesNotMatch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "https" });

        Assert.False(pattern.IsMatch(new UrlPatternInit { Protocol = "http" }));
    }

    [Fact]
    public void Create_PortWithLeadingZeros_DoesNotCollapseLikeTheDefaultPort()
    {
        // A pattern is only stripped of a default port when it is written exactly as the default port is,
        // because the comparison happens before the port component is compiled and canonicalized
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "https", Port = "0443" });

        Assert.Equal("443", pattern.Port);
        Assert.False(pattern.IsMatch("https://example.com/"));
        Assert.True(UrlPattern.Create(new UrlPatternInit { Protocol = "https", Port = "443" }).IsMatch("https://example.com/"));
    }

    [Theory]
    [InlineData("08080", "8080")]
    [InlineData("8080", "8080")]
    [InlineData("0", "0")]
    public void Create_NumericPort_IsNormalized(string port, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = port });

        Assert.Equal(expected, pattern.Port);
    }

    [Fact]
    public void Create_PortWithLeadingZeros_MatchesTheSamePort()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = "08080" });

        Assert.True(pattern.IsMatch("https://example.com:8080/path"));
        Assert.False(pattern.IsMatch("https://example.com:9090/path"));
    }

    [Theory]
    [InlineData("*")]
    [InlineData(":p")]
    public void Create_PortThatIsNotAPlainNumber_IsMatchedAsWritten(string port)
    {
        // These are pattern syntax rather than fixed text, so the encoding callback never sees them
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = port });

        Assert.Equal(port, pattern.Port);
    }

    // Canonicalization
    // https://urlpattern.spec.whatwg.org/#canon-encoding-callbacks

    [Theory]
    // The path percent-encode set: C0 controls, anything above "~", and " \" # < > ? ` { }
    [InlineData("/foo bar", "/foo%20bar")]
    [InlineData("/café", "/caf%C3%A9")]
    [InlineData("/\U0001F600", "/%F0%9F%98%80")]
    [InlineData("/a\"b", "/a%22b")]
    [InlineData("/a<b>c", "/a%3Cb%3Ec")]
    [InlineData("/a\\`b", "/a%60b")]
    [InlineData("/a\\?b", "/a%3Fb")]
    [InlineData("/a\\#b", "/a%23b")]
    [InlineData("/a^b", "/a%5Eb")]
    // "|" is not in the set, so it stays as written
    [InlineData("/a|b", "/a|b")]
    // An escape that is already present is not encoded a second time
    [InlineData("/path%20with%20spaces", "/path%20with%20spaces")]
    public void Create_Pathname_IsPercentEncoded(string pathname, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = pathname });

        Assert.Equal(expected, pattern.Pathname);
    }

    [Theory]
    [InlineData("https://example.com/foo bar")]
    [InlineData("https://example.com/café")]
    [InlineData("https://example.com/\U0001F600")]
    [InlineData("https://example.com/a<b>c")]
    public void IsMatch_PathnameWrittenAsLiteralText_MatchesTheEncodedUrl(string url)
    {
        // The pattern is written the way the URL is, and the two only line up because both are canonicalized
        var pathname = new System.Uri(url).GetComponents(UriComponents.Path, UriFormat.SafeUnescaped);
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/" + pathname });

        Assert.True(pattern.IsMatch(url));
    }

    [Theory]
    // A path is parsed, so its dot segments are resolved and a backslash separates segments
    [InlineData("/a/../b", "/b")]
    [InlineData("/a/./b", "/a/b")]
    [InlineData("/a/..", "/")]
    [InlineData("/a\\\\b", "/a/b")]
    public void Create_Pathname_ResolvesDotSegments(string pathname, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = pathname });

        Assert.Equal(expected, pattern.Pathname);
    }

    [Theory]
    // A relative pathname is canonicalized behind a "/-" prefix, and a ".." segment can remove the "-" segment
    [InlineData("a/..")]
    [InlineData("a/../..")]
    [InlineData("a/b/../../..")]
    public void Create_RelativePathnameThatClimbsAboveItsStart_IsEmpty(string pathname)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = pathname });

        Assert.Equal("", pattern.Pathname);
        Assert.True(pattern.IsMatch(new UrlPatternInit { Pathname = pathname }));
    }

    [Fact]
    public void Create_RepeatedGroupWhoseTextIsEmpty_SeparatesTheTextAroundIt()
    {
        // "{\r}*" is a group whose text canonicalizes to nothing, which is written "{}*", as in the spec. It ends the text
        // before it, so "%2e%2e" is canonicalized alone and is not a ".." segment. "{}*" is read back as no part, so the
        // two texts become one, and the pattern created from the pattern strings resolves the ".." segment.
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/a/{\r}*%2e%2e" });
        var fromPatternStrings = UrlPattern.Create(new UrlPatternInit { Pathname = pattern.Pathname });

        Assert.Equal("/a/{}*%2e%2e", pattern.Pathname);
        Assert.Equal("/a/%2e%2e", fromPatternStrings.Pathname);
        Assert.Equal("/", UrlPattern.Create(new UrlPatternInit { Pathname = fromPatternStrings.Pathname }).Pathname);
    }

    [Fact]
    public void Create_PathnameLiteralAfterAGroup_DoesNotGainASeparator()
    {
        // The callback runs on each fixed-text part, so ".json" is canonicalized on its own. The spec
        // prefixes "/-" before parsing it and removes the two code points afterwards, which is what stops
        // the URL parser from turning "/books/:id.json" into "/books/:id/.json"
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id.json" });

        Assert.Equal("/books/:id.json", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/books/42.json"));
    }

    [Fact]
    public void Create_PathnameLiteralAfterAGroup_KeepsALeadingDot()
    {
        // The "-" of the "/-" prefix is what keeps ".." from being read as a dot segment of the fake path
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/{:id}..json" });

        Assert.Equal("/books/{:id}..json", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/books/42..json"));
    }

    [Fact]
    public void Create_PathnameOfANonSpecialScheme_UsesTheC0ControlSetOnly()
    {
        // An opaque path encodes far less than a "/"-separated one: a space survives as written
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "data", Pathname = "text/plain;a b" });

        Assert.Equal("text/plain;a b", pattern.Pathname);
    }

    [Fact]
    public void Create_PathnameOfANonSpecialScheme_FixedTextStartingWithAHashIsEmpty()
    {
        // A '#' ends an opaque path, so the fixed text "#/" canonicalizes to nothing. The spec then writes the wildcard
        // that follows as "*", which is read back as the modifier of the named group
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "d", Pathname = ":nu#/*?)" });

        Assert.Equal(":nu*?\\)", pattern.Pathname);
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Protocol = "d", Pathname = pattern.Pathname }));
    }

    [Theory]
    // The special-query percent-encode set, because the URL record the spec canonicalizes against is https
    [InlineData("a=b c", "a=b%20c")]
    [InlineData("q='x'", "q=%27x%27")]
    [InlineData("a=\\#b", "a=%23b")]
    [InlineData("a=café", "a=caf%C3%A9")]
    // "?" is not in the query set, so it survives (the pattern string escapes it again)
    [InlineData("a=b\\?c", "a=b\\?c")]
    public void Create_Search_IsPercentEncoded(string search, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Search = search });

        Assert.Equal(expected, pattern.Search);
    }

    [Theory]
    // The fragment percent-encode set, which covers "`" but not "#" or "?"
    [InlineData("a b", "a%20b")]
    [InlineData("a\\`b", "a%60b")]
    [InlineData("a\"b", "a%22b")]
    [InlineData("a\\?b", "a\\?b")]
    [InlineData("café", "caf%C3%A9")]
    public void Create_Hash_IsPercentEncoded(string hash, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hash = hash });

        Assert.Equal(expected, pattern.Hash);
    }

    [Fact]
    public void IsMatch_SearchAndHashWrittenAsLiteralText_MatchTheEncodedUrl()
    {
        Assert.True(UrlPattern.Create(new UrlPatternInit { Search = "a=b c" }).IsMatch("https://example.com/?a=b c"));
        Assert.True(UrlPattern.Create(new UrlPatternInit { Hash = "a b" }).IsMatch("https://example.com/#a b"));
    }

    [Theory]
    // The userinfo percent-encode set, which adds "/ : ; = @ [ \ ] ^ |" to the path set
    [InlineData("jo hn", "jo%20hn")]
    [InlineData("a\\:b", "a%3Ab")]
    [InlineData("a@b", "a%40b")]
    [InlineData("a|b", "a%7Cb")]
    [InlineData("café", "caf%C3%A9")]
    public void Create_Username_IsPercentEncoded(string username, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Username = username });

        Assert.Equal(expected, pattern.Username);
    }

    [Fact]
    public void IsMatch_UsernameAndPasswordWrittenAsLiteralText_MatchTheEncodedUrl()
    {
        Assert.True(UrlPattern.Create(new UrlPatternInit { Username = "jo hn" })
            .IsMatch("https://jo%20hn@example.com/"));

        Assert.True(UrlPattern.Create(new UrlPatternInit { Password = @"pa\:ss" })
            .IsMatch("https://user:pa:ss@example.com/"));
    }

    [Theory]
    // A hostname goes through "domain to ASCII", which lowercases it and applies IDNA label by label
    [InlineData("EXAMPLE.com", "example.com")]
    [InlineData("CAFÉ.example.com", "xn--caf-dma.example.com")]
    [InlineData("%C3%A9.com", "xn--9ca.com")]
    // Hostname state stops at whatever would start the next component
    [InlineData("example.com/ignored", "example.com")]
    [InlineData("example.com\\?ignored", "example.com")]
    [InlineData("example.com\\#ignored", "example.com")]
    public void Create_Hostname_IsCanonicalized(string hostname, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = hostname });

        Assert.Equal(expected, pattern.Hostname);
    }

    [Theory]
    [InlineData("café.example.com")]
    [InlineData("CAFÉ.example.com")]
    [InlineData("xn--caf-dma.example.com")]
    public void IsMatch_HostnameWrittenInUnicode_MatchesTheUnicodeUrl(string hostname)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = hostname });

        Assert.Equal("xn--caf-dma.example.com", pattern.Hostname);
        Assert.True(pattern.IsMatch("https://café.example.com/"));
        Assert.True(pattern.IsMatch("https://CAFÉ.example.com/"));
        Assert.True(pattern.IsMatch("https://xn--caf-dma.example.com/"));
    }

    [Theory]
    // The standard only lowercases an ASCII host, even when a label is not valid Punycode
    [InlineData("XN--a.com", "xn--a.com")]
    [InlineData("xn--zz.com", "xn--zz.com")]
    [InlineData("xn--", "xn--")]
    // A hyphen can start or end a label (CheckHyphens is false)
    [InlineData("\u00E9-.com", "xn----9fa.com")]
    [InlineData("--\u00E9.com", "xn-----cja.com")]
    [InlineData("-a.\u00E9", "-a.xn--9ca")]
    // An empty label is valid
    [InlineData("a.\u3002b", "a..b")]
    [InlineData("a\uFF0Eb\uFF61", "a.b.")]
    [InlineData("\u00E9..com", "xn--9ca..com")]
    // Mapped, and ignored code points
    [InlineData("\uFF25xample.com", "example.com")]
    [InlineData("ex\u00ADample.com", "example.com")]
    [InlineData("fa\u00DF.de", "xn--fa-hia.de")]
    [InlineData("%E2%98%95.example", "xn--53h.example")]
    [InlineData("\u05D0\u05D1.com", "xn--4dbc.com")]
    public void Match_InternationalizedHost(string host, string expected)
    {
        var result = UrlPattern.Create(new UrlPatternInit()).Match("https://" + host + "/");

        Assert.NotNull(result);
        Assert.Equal(expected, result.Hostname.Input);
        Assert.Equal(expected, UrlPattern.Create(new UrlPatternInit { Hostname = host }).Hostname);
    }

    [Theory]
    // Breaks the bidirectional rule
    [InlineData("\u05D0b.com")]
    [InlineData("1\u05D0.com")]
    // Breaks the rules of the joiners
    [InlineData("a\u200Db.com")]
    // A label that is not valid Punycode, next to a non-ASCII label
    [InlineData("xn--a.\u00E9")]
    [InlineData("xn--.\u00E9")]
    [InlineData("xn--te\u0161la")]
    // Disallowed code points
    [InlineData("a\uFFFD.com")]
    [InlineData("a%FF.com")]
    [InlineData("a\uFF05.com")]
    // Nothing is left once the ignored code points are removed
    [InlineData("\u00AD")]
    public void Match_InvalidInternationalizedHost(string host)
    {
        Assert.Null(UrlPattern.Create(new UrlPatternInit()).Match("https://" + host + "/"));
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Hostname = host }));
    }

    [Fact]
    public void Create_HostnameThatContainsAPort_Throws()
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Hostname = @"example.com\:80" }));
    }

    [Fact]
    public void IsMatch_IPv6Hostname_IgnoresTheDottedFormOfUri()
    {
        // Uri writes the last two pieces of "[::ab:1]" as "[::0.171.0.1]", which the URL Standard never does
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = @"[\:\:ab\:1]" });

        Assert.True(pattern.IsMatch("http://[::ab:1]/"));
        Assert.False(pattern.IsMatch("http://[::ab:2]/"));
    }

    [Fact]
    public void Create_IPv6HostnameWithAnInvalidCodePoint_Throws()
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Hostname = "[zz]" }));
    }

    [Theory]
    // A literal part of a hostname that starts with '[' is parsed as an IPv6 address
    [InlineData("http://[/")]
    [InlineData("http://*[1]/")]
    [InlineData("http://*[1:2]/")]
    public void Create_HostnameLiteralThatIsNotAnIPv6Address_Throws(string pattern)
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(pattern));
    }

    [Theory]
    // The URL parser rejects an empty host, which is what is left of these values
    [InlineData("\t")]
    [InlineData("\r\n")]
    [InlineData("/")]
    [InlineData("#a")]
    public void Create_HostnameThatIsEmptyOnceParsed_Throws(string hostname)
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Hostname = "a{" + hostname + "}?" }));
        Assert.False(UrlPattern.Create(new UrlPatternInit()).IsMatch(new UrlPatternInit { Hostname = hostname }));
    }

    [Fact]
    public void IsMatch_IPv6HostnameOfAnInit_IsSerialized()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = @"[\:\:ab]" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Hostname = "[0:0:0:0:0:0:0:AB]" }));
        Assert.False(pattern.IsMatch(new UrlPatternInit { Hostname = "[0:0:0:0:0:0:0:AB" }));
    }

    [Theory]
    [InlineData("HTTPS", "https")]
    [InlineData("https:", "https")]
    [InlineData("HTTPS:", "https")]
    public void Create_Protocol_IsCanonicalized(string protocol, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = protocol });

        Assert.Equal(expected, pattern.Protocol);
    }

    [Theory]
    [InlineData("1http")]
    [InlineData("ht tp")]
    public void Create_ProtocolThatIsNotASchemeName_Throws(string protocol)
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Protocol = protocol }));
    }

    [Fact]
    public void Create_PortThatIsOutOfRange_Throws()
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Port = "99999" }));
    }

    [Theory]
    // Port state keeps the digits it read and stops at the first code point that is not one
    [InlineData("80x", "80")]
    [InlineData("08080", "8080")]
    public void Create_Port_KeepsTheLeadingDigits(string port, string expected)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = port });

        Assert.Equal(expected, pattern.Port);
    }

    [Fact]
    public void Create_EmptyGroupBetweenTwoLiterals_IsCanonicalizedAsASingleValue()
    {
        // A "{foo}" grouping is buffered unencoded so that it joins the text around it, which is what lets
        // the "/" of "{.com/}" end the hostname instead of surviving in the middle of it
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = "{sub.}?example{.com/}foo" });

        Assert.Equal("{sub.}?example.com", pattern.Hostname);
        Assert.True(pattern.IsMatch("https://example.com/foo"));
        Assert.True(pattern.IsMatch("https://sub.example.com/foo"));
    }

    [Fact]
    public void Create_LoneSurrogate_BecomesTheReplacementCharacter()
    {
        // A DOMString becomes a USVString before it is canonicalized
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/\ud83d" });

        Assert.Equal("/%EF%BF%BD", pattern.Pathname);
    }

    [Theory]
    // A name is an ECMAScript identifier, so it is not limited to ASCII: U+2118 is Other_ID_Start and
    // U+10450 is a letter outside the basic multilingual plane
    [InlineData("℘")]
    [InlineData("\U00010450")]
    public void Create_GroupNameOutsideAscii_IsAName(string name)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/:" + name });

        var result = pattern.Match(new UrlPatternInit { Pathname = "/foo" });

        Assert.NotNull(result);
        Assert.Equal("foo", result.Pathname.Groups[name]);
    }

    [Theory]
    [InlineData("8\t0", "80")]
    [InlineData("80x", "80")]
    public void IsMatch_InitInput_CanonicalizesThePort(string port, string patternPort)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = patternPort });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Port = port }));
    }

    [Fact]
    public void IsMatch_InitInput_DropsAPortThatIsTheDefaultOfTheProtocol()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "https", Port = "" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Protocol = "https", Port = "443" }));
        Assert.False(pattern.IsMatch(new UrlPatternInit { Protocol = "https", Port = "8443" }));
    }

    [Fact]
    public void IsMatch_InitInput_ThatCannotBeCanonicalized_DoesNotMatch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Port = "*" });

        Assert.False(pattern.IsMatch(new UrlPatternInit { Port = "invalid80" }));
    }

    [Fact]
    public void IsMatch_InitInput_CanonicalizesThePathname()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/foo bar" });

        Assert.True(pattern.IsMatch(new UrlPatternInit { Pathname = "/foo bar" }));
        Assert.True(pattern.IsMatch(new UrlPatternInit { Pathname = "/foo%20bar" }));
        Assert.True(pattern.IsMatch(new UrlPatternInit { Pathname = "/baz/../foo bar" }));
    }

    [Fact]
    public void Create_WithAnEmptyBaseUrl_Throws()
    {
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Pathname = "/foo", BaseUrl = "" }));
    }

    [Fact]
    public void Match_SpecialSchemeWithoutSlashes_ReportsTheAuthority()
    {
        // The URL Standard reads "https:example.com/books" as "https://example.com/books", which Uri rejects
        var result = UrlPattern.Create("https://example.com/books").Match("https:example.com/books");
        Assert.NotNull(result);
        Assert.Equal("example.com", result.Hostname.Input);
        Assert.Equal("/books", result.Pathname.Input);
    }

    [Fact]
    public void IsMatch_SpecialSchemeWithoutSlashes_ParsesTheAuthority()
    {
        var pattern = UrlPattern.Create(@"https\:foo\:bar@example.com");

        Assert.True(pattern.IsMatch("https:foo:bar@example.com"));
        Assert.True(pattern.IsMatch("https://foo:bar@example.com"));
    }

    [Fact]
    public void IsMatch_SpecialSchemeWithoutSlashes_WithSameSchemeBaseUrl_IsRelative()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = "example.com", Pathname = "/dir/foo" });

        Assert.True(pattern.IsMatch("https:foo", "https://example.com/dir/bar"));
    }

    [Fact]
    public void IsMatch_RelativeUrl_AgainstBaseUrlWithOpaquePath_DoesNotMatch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "*" });

        Assert.False(pattern.IsMatch("foo", "data:data-urls-cannot-be-base-urls"));
        Assert.False(pattern.IsMatch("/foo", "data:data-urls-cannot-be-base-urls"));
        Assert.True(pattern.IsMatch("https://example.com/foo", "data:data-urls-cannot-be-base-urls"));

        // A fragment is the only thing that can be resolved against such a base URL
        Assert.True(pattern.IsMatch("#foo", "data:text"));
    }

    [Theory]
    [InlineData("http://0x7f.1/")]
    [InlineData("http://127.1/")]
    [InlineData("http://2130706433/")]
    [InlineData("http://0177.0.0.1/")]
    public void IsMatch_ShorthandIPv4Address_IsNormalized(string url)
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = "127.0.0.1" });

        var result = pattern.Match(url);

        Assert.NotNull(result);
        Assert.Equal("127.0.0.1", result.Hostname.Input);
    }

    [Fact]
    public void Create_IPv4AddressPattern_IsNotNormalized()
    {
        // The parts of a pattern are canonicalized one at a time, and normalizing "192.168." on its own would
        // turn it into "192.0.0.168"
        var pattern = UrlPattern.Create(new UrlPatternInit { Hostname = "192.168.*.1" });

        Assert.Equal("192.168.*.1", pattern.Hostname);
        Assert.True(pattern.IsMatch("http://192.168.5.1/"));
    }

    [Fact]
    public void IsMatch_PercentEncodedUnreservedCodePoint_IsNotDecoded()
    {
        Assert.True(UrlPattern.Create(new UrlPatternInit { Pathname = "/%41" }).IsMatch("https://example.com/%41"));
        Assert.False(UrlPattern.Create(new UrlPatternInit { Pathname = "/A" }).IsMatch("https://example.com/%41"));
    }

    [Fact]
    public void IsMatch_UriResolvedAgainstABaseUri_Matches()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id" });
        var uri = new System.Uri(new System.Uri("https://example.com/books/"), "123");

        Assert.True(pattern.IsMatch(uri));
        Assert.Equal("123", pattern.Match(uri)?.Pathname.Groups["id"]);
    }

    [Fact]
    public void MatchAndIsMatch_RelativeUri_ReportNoMatch()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "*" });
        var uri = new System.Uri("/books/123", UriKind.Relative);

        Assert.False(pattern.IsMatch(uri));
        Assert.Null(pattern.Match(uri));
    }

    [Fact]
    public void Match_UriWrittenAsAFilePath_UsesTheFileScheme()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Protocol = "file", Pathname = "*/file.txt" });
        var uri = new System.Uri(Path.Combine(Path.GetTempPath(), "file.txt"));

        var result = pattern.Match(uri);

        Assert.NotNull(result);
        Assert.Equal("file", result.Protocol.Input);
    }

    [Fact]
    public void Match_OptionalGroupThatMatchesNothing_IsNull()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "*{}**?" });

        var result = pattern.Match(new UrlPatternInit { Pathname = "foobar" });

        Assert.NotNull(result);
        Assert.Equal("foobar", result.Pathname.Groups["0"]);
        Assert.Null(result.Pathname.Groups["1"]);
    }

    [Fact]
    public void Match_OptionalGroupWithPrefix_IsNullOnlyWhenAbsent()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/foo{/:id}?" });

        Assert.Null(pattern.Match(new UrlPatternInit { Pathname = "/foo" })!.Pathname.Groups["id"]);
        Assert.Equal("1", pattern.Match(new UrlPatternInit { Pathname = "/foo/1" })!.Pathname.Groups["id"]);
    }

    [Fact]
    public void Documentation_CreateFromString()
    {
        #region UrlPattern_CreateFromString
        var pattern = UrlPattern.Create("https://example.com/books/:id");

        // Each component of the URL gets its own pattern
        Assert.Equal("https", pattern.Protocol);
        Assert.Equal("example.com", pattern.Hostname);
        Assert.Equal("/books/:id", pattern.Pathname);

        // A component the string does not mention matches anything
        Assert.Equal("*", pattern.Search);
        Assert.True(pattern.IsMatch("https://example.com/books/123?format=json#reviews"));

        // A relative pattern needs a base URL, which supplies the missing components
        var relativePattern = UrlPattern.Create("/books/:id", "https://example.com");
        Assert.Equal("example.com", relativePattern.Hostname);
        Assert.True(relativePattern.IsMatch("https://example.com/books/123"));
        #endregion
    }

    [Fact]
    public void Documentation_CreateFromInit()
    {
        #region UrlPattern_CreateFromInit
        // Only the pathname is constrained: every other component defaults to "*"
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Pathname = "/books/:id",
        });

        Assert.True(pattern.IsMatch("https://example.com/books/123"));
        Assert.True(pattern.IsMatch("http://localhost:5000/books/123"));
        Assert.False(pattern.IsMatch("https://example.com/authors/123"));
        #endregion
    }

    [Fact]
    public void Documentation_MatchResult()
    {
        #region UrlPattern_MatchResult
        var pattern = UrlPattern.Create("https://:tenant.example.com/orders/:orderId");

        var result = pattern.Match("https://contoso.example.com/orders/42?page=2");
        Assert.NotNull(result);

        // One result per component: the value it was matched against and its groups
        Assert.Equal("contoso", result.Hostname.Groups["tenant"]);
        Assert.Equal("42", result.Pathname.Groups["orderId"]);
        Assert.Equal("/orders/42", result.Pathname.Input);
        Assert.Equal("page=2", result.Search.Input);

        // The URL that was matched, as given
        Assert.Equal("https://contoso.example.com/orders/42?page=2", result.Inputs[0].Url);

        // No match: Match returns null
        Assert.Null(pattern.Match("https://contoso.example.com/invoices/42"));
        #endregion
    }

    [Fact]
    public void Documentation_MatchInputs()
    {
        #region UrlPattern_MatchInputs
        var pattern = UrlPattern.Create("https://example.com/books/:id");

        // A string
        Assert.True(pattern.IsMatch("https://example.com/books/123"));

        // A relative URL and the base URL to resolve it against
        Assert.True(pattern.IsMatch("/books/123", "https://example.com"));

        // A System.Uri. A relative Uri never matches.
        Assert.True(pattern.IsMatch(new System.Uri("https://example.com/books/123")));
        Assert.False(pattern.IsMatch(new System.Uri("/books/123", UriKind.Relative)));

        // The components of a URL, given separately
        Assert.True(pattern.IsMatch(new UrlPatternInit
        {
            Protocol = "https",
            Hostname = "example.com",
            Pathname = "/books/123",
        }));

        // A string that is not a URL does not match, it does not throw
        Assert.False(pattern.IsMatch("not a url"));
        #endregion
    }

    [Fact]
    public void Documentation_NamedGroups()
    {
        #region UrlPattern_NamedGroups
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id" });

        // A named group matches one path segment
        Assert.True(pattern.IsMatch("https://example.com/books/123"));
        Assert.False(pattern.IsMatch("https://example.com/books/123/reviews"));
        Assert.False(pattern.IsMatch("https://example.com/books/"));

        // Fixed text can follow a group in the same segment
        var formatPattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id.:format" });
        var result = formatPattern.Match("https://example.com/books/123.json");
        Assert.NotNull(result);
        Assert.Equal("123", result.Pathname.Groups["id"]);
        Assert.Equal("json", result.Pathname.Groups["format"]);
        #endregion
    }

    [Fact]
    public void Documentation_Wildcards()
    {
        #region UrlPattern_Wildcards
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/files/*" });

        // A wildcard matches any text, "/" included. Its group is named by its index.
        var result = pattern.Match("https://example.com/files/2024/report.pdf");
        Assert.NotNull(result);
        Assert.Equal("2024/report.pdf", result.Pathname.Groups["0"]);

        // A wildcard in the hostname
        var subdomains = UrlPattern.Create("https://*.example.com/*");
        Assert.True(subdomains.IsMatch("https://api.example.com/v1/users"));
        Assert.False(subdomains.IsMatch("https://example.org/v1/users"));
        #endregion
    }

    [Fact]
    public void Documentation_RegexGroups()
    {
        #region UrlPattern_RegexGroups
        // A regular expression constrains what a group matches
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id(\\d+)" });
        Assert.True(pattern.IsMatch("https://example.com/books/123"));
        Assert.False(pattern.IsMatch("https://example.com/books/abc"));
        Assert.True(pattern.HasRegExpGroups);

        // A regular expression without a name is named by its index
        var versionPattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/api/(v1|v2)/*" });
        var result = versionPattern.Match("https://example.com/api/v2/users");
        Assert.NotNull(result);
        Assert.Equal("v2", result.Pathname.Groups["0"]);
        Assert.Equal("users", result.Pathname.Groups["1"]);

        // A group inside a regular expression must be non-capturing
        var imagePattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/images/:name([^/]+\\.(?:png|jpg))" });
        Assert.True(imagePattern.IsMatch("https://example.com/images/logo.png"));
        Assert.False(imagePattern.IsMatch("https://example.com/images/logo.gif"));
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Pathname = "/images/:name([^/]+\\.(png|jpg))" }));
        #endregion
    }

    [Fact]
    public void Documentation_Modifiers()
    {
        #region UrlPattern_Modifiers
        // "?" makes the group optional, with the "/" before it
        var optional = UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id?" });
        Assert.True(optional.IsMatch("https://example.com/books"));
        Assert.True(optional.IsMatch("https://example.com/books/123"));
        Assert.Null(optional.Match("https://example.com/books")!.Pathname.Groups["id"]);

        // "+" repeats the group one or more times
        var oneOrMore = UrlPattern.Create(new UrlPatternInit { Pathname = "/files/:path+" });
        Assert.False(oneOrMore.IsMatch("https://example.com/files"));
        Assert.Equal("a/b/c", oneOrMore.Match("https://example.com/files/a/b/c")!.Pathname.Groups["path"]);

        // "*" repeats the group zero or more times
        var zeroOrMore = UrlPattern.Create(new UrlPatternInit { Pathname = "/files/:path*" });
        Assert.True(zeroOrMore.IsMatch("https://example.com/files"));
        Assert.True(zeroOrMore.IsMatch("https://example.com/files/a/b/c"));
        #endregion
    }

    [Fact]
    public void Documentation_Braces()
    {
        #region UrlPattern_Braces
        // Braces group text so that a modifier applies to all of it
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/book{s}?/:id" });
        Assert.True(pattern.IsMatch("https://example.com/book/123"));
        Assert.True(pattern.IsMatch("https://example.com/books/123"));

        var withCategory = UrlPattern.Create(new UrlPatternInit { Pathname = "/products{/:category}?/list" });
        Assert.True(withCategory.IsMatch("https://example.com/products/list"));
        Assert.Equal("toys", withCategory.Match("https://example.com/products/toys/list")!.Pathname.Groups["category"]);
        #endregion
    }

    [Fact]
    public void Documentation_Escaping()
    {
        #region UrlPattern_Escaping
        // A backslash makes a special character literal
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/search/\\*" });
        Assert.True(pattern.IsMatch("https://example.com/search/*"));
        Assert.False(pattern.IsMatch("https://example.com/search/books"));
        #endregion
    }

    [Fact]
    public void Documentation_Canonicalization()
    {
        #region UrlPattern_Canonicalization
        // The fixed text of a pattern is canonicalized like the URLs it is matched against
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/café" });
        Assert.Equal("/caf%C3%A9", pattern.Pathname);
        Assert.True(pattern.IsMatch("https://example.com/café"));
        Assert.True(pattern.IsMatch("https://example.com/caf%C3%A9"));

        // A group captures the normalized text
        var namePattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/:name" });
        Assert.Equal("caf%C3%A9", namePattern.Match("https://example.com/café")!.Pathname.Groups["name"]);

        // The default port of the protocol is the same as no port
        var portPattern = UrlPattern.Create("https://example.com:443/*");
        Assert.Equal("", portPattern.Port);
        Assert.True(portPattern.IsMatch("https://example.com/books"));
        #endregion
    }

    [Fact]
    public void Documentation_IgnoreCase()
    {
        #region UrlPattern_IgnoreCase
        var caseSensitive = UrlPattern.Create(new UrlPatternInit { Pathname = "/Books/:id" });
        Assert.False(caseSensitive.IsMatch("https://example.com/books/123"));

        // IgnoreCase applies to the pathname, the search and the hash
        var options = new UrlPatternOptions { IgnoreCase = true };
        var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/Books/:id", Search = "lang=en" }, options);
        Assert.True(pattern.IsMatch("https://example.com/BOOKS/123?LANG=EN"));

        // The protocol and the hostname are always compared in lower case
        var hostPattern = UrlPattern.Create("https://example.com/*");
        Assert.True(hostPattern.IsMatch("HTTPS://EXAMPLE.COM/books"));
        #endregion
    }

    [Fact]
    public void Documentation_InvalidPattern()
    {
        #region UrlPattern_InvalidPattern
        // An unclosed regular expression group
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create(new UrlPatternInit { Pathname = "/books/:id(" }));

        // A pattern string without a protocol, and no base URL
        Assert.Throws<UrlPatternException>(() => UrlPattern.Create("/books/:id"));
        #endregion
    }

    [Theory]
    [InlineData("https://example.com/users/:id", false)]
    [InlineData("https://example.com/users/:id", true)]
    [InlineData("*://*:*@*:*/*?*#*", false)]
    [InlineData("(.*)://:user(.*)@{example.com}/:path(.*)", false)]
    [InlineData("https://example.com:8080/Books?Lang=EN#Top", false)]
    [InlineData("https://example.com:8080/Books?Lang=EN#Top", true)]
    [InlineData("https://example.com/a{/b}?/c/*", true)]
    [InlineData("https://{example}{.com}/a\\.b\\*", false)]
    [InlineData("https://example.com/(.*)?", false)]
    [InlineData("https://example.com/:rest(.*)", false)]
    [InlineData("https://example.com/*?*#(.*)", true)]
    public void Component_TrivialMatchAgreesWithRegularExpression(string patternString, bool ignoreCase)
    {
        string[] inputs = ["", "\n", "a\nb", "https\n", "\nhttps", "https", "HTTPS", "example.com", "Example.com", "example.comx", "example.com\n", "8080", "/", "/users/123", "/users/123\n", "/Books", "/books", "Lang=EN", "lang=en", "Top", "top", "/a/b/c/d", "/a.b*", "text/plain,a\nb"];
        var pattern = UrlPattern.Create(patternString, new UrlPatternOptions { IgnoreCase = ignoreCase });
        foreach (var component in pattern.GetComponents())
        {
            foreach (var input in inputs)
            {
                var expected = component.RegularExpression.IsMatch(input);
                Assert.Equal(expected, component.IsMatch(input));
                if (component.CanMatch(input))
                {
                    Assert.Equal(expected, component.ConfirmMatch(input));
                    Assert.Equal(expected, component.TryMatch(input, out var match));
                    if (expected)
                    {
                        AssertSameGroups(component, component.RegularExpression.Match(input), match);
                    }
                }
                else
                {
                    Assert.False(expected);
                }
            }
        }
    }

    private static void AssertSameGroups(UrlPatternComponent component, Match expected, UrlPatternComponentMatch actual)
    {
        Assert.HasCount(component.GroupNameList.Count + 1, expected.Groups);
        for (var i = 0; i < component.GroupNameList.Count; i++)
        {
            var group = expected.Groups[i + 1];
            Assert.Equal(group.Success ? group.Value : null, actual.GetGroup(i));
        }
    }

    [Theory]
    // The patterns that have at most one part that can end at several positions use the regular expression, which is faster
    [InlineData("/books/:id", false)]
    [InlineData("/:a/:b/:c", false)]
    [InlineData("/api/:version/*", false)]
    [InlineData("/*/foo/*", false)]
    [InlineData("/items{/:category}?", false)]
    [InlineData("/:path+", false)]
    [InlineData("/:path*", false)]
    [InlineData("/x:a+!", false)]
    [InlineData("/a{b}*c", false)]
    [InlineData("/*.:ext", true)]
    [InlineData("/:a-:b", true)]
    [InlineData("/*a*b", true)]
    [InlineData("/{a:x}+", true)]
    [InlineData("/*+", true)]
    [InlineData("/{a}*{a}*", true)]
    [InlineData("/:a?/:b?/:c?", true)]
    // The time of a custom regular expression cannot be bounded
    [InlineData("/*a*b(c+)", false)]
    public void Component_UsesPartListMatcher(string pathname, bool expected)
    {
        var component = UrlPattern.Create(new UrlPatternInit { Pathname = pathname }).GetComponents()[5];

        Assert.Equal(expected, component.UsesPartListMatcher);
        Assert.False(component.IsTrivial);
    }

    [Fact]
    public async Task OptionalWildcardsNextToRegExpGroup_IsFast()
    {
        // A pattern with a regexp group uses the regular expression, and its protocol is matched when it is created. With
        // "(.*)?", each wildcard doubles the time to reject an input
        var wildcards = string.Concat(Enumerable.Repeat("{*}?", 30));
        await Task.Run(() =>
        {
            Assert.True(UrlPattern.Create(new UrlPatternInit { Protocol = wildcards + "(b)" }).HasRegExpGroups);

            var pattern = UrlPattern.Create(new UrlPatternInit { Pathname = "/" + wildcards + "(b)" });
            Assert.False(pattern.IsMatch("https://example.com/aac"));
            Assert.True(pattern.IsMatch("https://example.com/aab"));
        }, XunitCancellationToken).WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken);
    }

    [Fact]
    public void Component_PartListMatcherGivesTheMatchOfTheRegularExpression()
    {
        string[] parts = ["a", "b", "/", "*", "{a}?", "{ab}*", "{/}+", ":x", "{:x}?", "{:x}+", "{:x}*", "{/:x}?", "{/:x}+", "{/:x}*", "{a:x}+", "{:xa}*", "{a:x/}+", "{:x/}*", "{/*}+", "{*a}*", "{b*a}?", "{*}*", "{*}?"];
        var random = new Random(8817);
        var matcherCount = 0;
        var matchCount = 0;
        for (var i = 0; i < 4000; i++)
        {
            var groupIndex = 0;
            var pattern = "/" + string.Concat(Enumerable.Range(0, random.Next(1, 6)).Select(_ => "{}" + random.GetItems(parts, 1)[0].Replace(":x", ":x" + (groupIndex++).ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal)));
            UrlPatternComponent component;
            try
            {
                component = UrlPatternComponent.Compile(pattern, encodingCallback: null, PatternOptions.Pathname.WithIgnoreCase(i % 2 is 0));
            }
            catch (UrlPatternException)
            {
                continue;
            }

            if (!component.UsesPartListMatcher)
                continue;

            matcherCount++;
            for (var j = 0; j < 10; j++)
            {
                var input = "/" + new string(random.GetItems("aabbA//\n".AsSpan(), random.Next(0, 9)));
                var expected = component.RegularExpression.Match(input);
                Assert.Equal(expected.Success, component.IsMatch(input), $"{pattern} on {input}");
                Assert.Equal(expected.Success, component.TryMatch(input, out var match), $"{pattern} on {input}");
                if (expected.Success)
                {
                    matchCount++;
                    AssertSameGroups(component, expected, match);
                }
            }
        }

        Assert.True(matcherCount > 1000, "Not enough patterns: " + matcherCount.ToString(CultureInfo.InvariantCulture));
        Assert.True(matchCount > 1000, "Not enough matches: " + matchCount.ToString(CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData("/*a*b*", "/xxayybzz", "xx,yy,zz")]
    [InlineData("/*a*b*", "/aabb", "a,b,")]
    [InlineData("/:x-:y", "/a-b-c", "a,b-c")]
    [InlineData("/{a:x}+", "/a1a2a3", "1a2a3")]
    [InlineData("/{a:x}*b{a:x2}?", "/a1ba2", "1,2")]
    [InlineData("/{a:x}*b{a:x2}?", "/b", "null,null")]
    [InlineData("/*+", "/a/b/c", "a/b/c")]
    [InlineData("/{*}?{*}?b", "/ab", "a,null")]
    [InlineData("/{*}?(b)", "/ab", "a,b")]
    [InlineData("/{*}?(b)", "/b", "null,b")]
    [InlineData("/{*}?{*}?(b)", "/ab", "a,null,b")]
    public void Match_PatternThatBacktracks_Groups(string pathname, string input, string expected)
    {
        var result = UrlPattern.Create(new UrlPatternInit { Pathname = pathname }).Match("https://example.com" + input);

        Assert.NotNull(result);
        Assert.Equal(expected, string.Join(',', result.Pathname.Groups.Values.Select(value => value ?? "null")));
    }

    [Theory]
    [InlineData("https://:sub+.example.com/*", "https://{a63}.example.org/x")]
    [InlineData("https://{:sub.}+example.com/*", "https://{a63}.{a63}.{a63}.example.org/x")]
    [InlineData("https://example.com/x:a+!", "https://example.com/x{a5000}")]
    [InlineData("https://example.com/{a:x}+!", "https://example.com/{a5000}")]
    [InlineData("https://example.com/*+!", "https://example.com/{/5000}")]
    [InlineData("https://example.com/*a*a*a*a!", "https://example.com/{a5000}")]
    [InlineData("https://example.com/{a}*{a}*{a}*{a}*!", "https://example.com/{a5000}")]
    [InlineData("https://example.com/{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?{a}?!", "https://example.com/{a30}")]
    [InlineData("https://ex?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?{*}?!", "https://ex/?{a5000}")]
    [InlineData("https://example.com/\\?id=:id*&x", "https://example.com/?id={a5000}")]
    [InlineData("https://example.com/\\?{&:p}+!", "https://example.com/?{&5000}")]
    [InlineData("https://example.com/#:a:b:c:d!", "https://example.com/#{a5000}")]
    public async Task IsMatch_PatternWithoutRegExpGroup_IsFast(string patternString, string url)
    {
        // "{a63}" is 63 times "a"
        url = Regex.Replace(url, @"\{(?<c>.)(?<count>\d+)\}", match => new string(match.Groups["c"].Value[0], int.Parse(match.Groups["count"].Value, CultureInfo.InvariantCulture)), RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(10));
        var pattern = UrlPattern.Create(patternString);
        Assert.False(pattern.HasRegExpGroups);

        // The regular expressions of the spec take from minutes to centuries, so the timeout can be generous
        await Task.Run(() =>
        {
            Assert.False(pattern.IsMatch(url));
            Assert.Null(pattern.Match(url));
        }, XunitCancellationToken).WaitAsync(TimeSpan.FromSeconds(30), XunitCancellationToken);
    }

    [Fact]
    public void Component_TrivialComponentsRejectWithoutRegularExpression()
    {
        var components = UrlPattern.Create("https://example.com/users/:id").GetComponents();
        var (protocol, username, hostname, port, search) = (components[0], components[1], components[3], components[4], components[6]);

        Assert.False(protocol.CanMatch("http"));
        Assert.False(protocol.CanMatch("https\n"));
        Assert.True(protocol.CanMatch("https"));
        Assert.False(username.CanMatch("\n"));
        Assert.False(username.CanMatch("a\nb"));
        Assert.True(username.CanMatch(""));
        Assert.False(hostname.CanMatch("example.comx"));
        Assert.False(hostname.CanMatch("Example.com"));
        Assert.True(hostname.CanMatch("example.com"));
        Assert.False(port.CanMatch("8080"));
        Assert.True(port.CanMatch(""));
        Assert.True(search.CanMatch("q=1"));
        Assert.False(search.CanMatch("q\n"));
    }

    [Fact]
    public void Match_TrivialComponentsGroups()
    {
        var pattern = UrlPattern.Create(new UrlPatternInit
        {
            Protocol = "https",
            Username = "*",
            Password = "*",
            Hostname = "example.com",
            Port = "",
            Pathname = "/users/:id",
            Search = ":query(.*)",
            Hash = "*",
        });
        var result = pattern.Match("https://user:pass@example.com/users/123?q=1#top");
        Assert.NotNull(result);
        Assert.Empty(result.Protocol.Groups);
        Assert.Equal("user", result.Username.Groups["0"]);
        Assert.Equal("pass", result.Password.Groups["0"]);
        Assert.Empty(result.Hostname.Groups);
        Assert.Empty(result.Port.Groups);
        Assert.Equal("123", result.Pathname.Groups["id"]);
        Assert.Equal("q=1", result.Search.Groups["query"]);
        Assert.Equal("top", result.Hash.Groups["0"]);

        Assert.Null(pattern.Match("https://user:pass@example.comx/users/123?q=1#top"));
        Assert.Null(pattern.Match("http://user:pass@example.com/users/123?q=1#top"));
        Assert.Null(pattern.Match("https://user:pass@example.com:8080/users/123?q=1#top"));
    }
}
