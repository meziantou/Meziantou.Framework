using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;
using Meziantou.Framework.WebPlatform.Urls;

#pragma warning disable WEBPLATEXP0015

namespace Meziantou.Framework.WebPlatform.Tests.Urls;

public sealed class UrlPatternTests
{
    [Theory]
    [InlineData("pathname", "/foo/a", "/foo/b", -1)]
    [InlineData("pathname", "/foo/b", "/foo/bar", -1)]
    [InlineData("pathname", "/foo/bar", "/foo/:bar", 1)]
    [InlineData("pathname", "/foo/", "/foo/:bar", 1)]
    [InlineData("pathname", "/foo/:bar", "/foo/*", 1)]
    [InlineData("pathname", "/foo/{bar}", "/foo/(bar)", 1)]
    [InlineData("pathname", "/foo/{bar}", "/foo/{bar}+", 1)]
    [InlineData("pathname", "/foo/{bar}+", "/foo/{bar}?", 1)]
    [InlineData("pathname", "/foo/{bar}?", "/foo/{bar}*", 1)]
    [InlineData("pathname", "/foo/(123)", "/foo/(12)", 1)]
    [InlineData("pathname", "/foo/:b", "/foo/:a", 0)]
    [InlineData("pathname", "*/foo", "*", 1)]
    [InlineData("port", "9", "100", 1)]
    [InlineData("pathname", "foo/:bar?/baz", "foo/{:bar}?/baz", -1)]
    [InlineData("pathname", "foo/:bar?/baz", "foo{/:bar}?/baz", 0)]
    [InlineData("pathname", "foo/:bar?/baz", "fo{o/:bar}?/baz", 1)]
    [InlineData("pathname", "foo/:bar?/baz", "foo{/:bar/}?baz", -1)]
    [InlineData("protocol", "a", "b", -1)]
    [InlineData("username", "a", "b", -1)]
    [InlineData("password", "a", "b", -1)]
    [InlineData("hostname", "a", "b", -1)]
    [InlineData("search", "a", "b", -1)]
    [InlineData("hash", "a", "b", -1)]
    public void CompareComponent(string component, string leftValue, string rightValue, int expected)
    {
        var left = CreatePattern(component, leftValue);
        var right = CreatePattern(component, rightValue);

        Assert.Equal(expected, UrlPattern.CompareComponent(component, left, right));
        Assert.Equal(-expected, UrlPattern.CompareComponent(component, right, left));
        Assert.Equal(0, UrlPattern.CompareComponent(component, left, left));
        Assert.Equal(0, UrlPattern.CompareComponent(component, right, right));
    }

    [Fact]
    public void CompareComponent_UrlInput()
    {
        var left = new UrlPattern("https://a.example.com/b?a");
        var right = new UrlPattern("https://b.example.com/a?b");

        Assert.Equal(1, UrlPattern.CompareComponent("pathname", left, right));
    }

    [Fact]
    public void CompareComponent_InvalidComponent_Throws()
    {
        var pattern = new UrlPattern("/foo", "https://example.com");

        Assert.Throws<TypeErrorException>(() => UrlPattern.CompareComponent("invalid", pattern, pattern));
    }

    [Fact]
    public void Generate()
    {
        Assert.Equal("/foo", new UrlPattern(new UrlPatternInit { Pathname = "/foo" }).Generate("pathname", []));
        Assert.Equal("/bar", new UrlPattern(new UrlPatternInit { Pathname = "/:foo" }).Generate("pathname", new Dictionary<string, string> { ["foo"] = "bar" }));
        Assert.Equal("/%F0%9F%8D%85", new UrlPattern(new UrlPatternInit { Pathname = "/:foo" }).Generate("pathname", new Dictionary<string, string> { ["foo"] = "🍅" }));
        Assert.Equal("xn--fi8h.example.com", new UrlPattern(new UrlPatternInit { Hostname = "{:foo}.example.com" }).Generate("hostname", new Dictionary<string, string> { ["foo"] = "🍅" }));
        Assert.Equal("/%20", new UrlPattern("https://example.com/:foo").Generate("pathname", new Dictionary<string, string> { ["foo"] = " " }));
        Assert.Equal("/ ", new UrlPattern("original-scheme://example.com/:foo").Generate("pathname", new Dictionary<string, string> { ["foo"] = " " }));
    }

    [Fact]
    public void Generate_InvalidInput_Throws()
    {
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/foo" }).Generate("invalid", []));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/:foo" }).Generate("pathname", []));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/:foo" }).Generate("pathname", new Dictionary<string, string> { ["foo"] = "bar/baz" }));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "*" }).Generate("pathname", []));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/{foo}+" }).Generate("pathname", []));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/(regexp)" }).Generate("pathname", []));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Port = "([^\\:]+?)" }).Generate("port", []));
    }

    private static UrlPattern CreatePattern(string component, string value)
    {
        var init = component switch
        {
            "protocol" => new UrlPatternInit { Protocol = value },
            "username" => new UrlPatternInit { Username = value },
            "password" => new UrlPatternInit { Password = value },
            "hostname" => new UrlPatternInit { Hostname = value },
            "port" => new UrlPatternInit { Port = value },
            "pathname" => new UrlPatternInit { Pathname = value },
            "search" => new UrlPatternInit { Search = value },
            "hash" => new UrlPatternInit { Hash = value },
            _ => throw new ArgumentOutOfRangeException(nameof(component)),
        };

        return new UrlPattern(init);
    }

    [Fact]
    public void Exec_NamedGroups()
    {
        var pattern = new UrlPattern("https://example.com/books/:id(\\d+)/:section?");
        var result = pattern.Exec("https://example.com/books/123");

        Assert.NotNull(result);
        Assert.Equal("123", result.Pathname.Groups["id"]);
        Assert.Null(result.Pathname.Groups["section"]);
        Assert.Equal(["https://example.com/books/123"], result.Inputs.Select(i => i.StringValue));
        Assert.True(pattern.HasRegExpGroups);
        Assert.Null(pattern.Exec("https://example.com/books/abc"));
    }

    [Theory]
    [InlineData("/{:a}*{:b}*.txt", "/abc.txt", "abc", "")]
    [InlineData("/{:a}+{:b}+.txt", "/abc.txt", "ab", "c")]
    [InlineData("/{:a}*{:b}+.txt", "/abc.txt", "ab", "c")]
    [InlineData("/:a*/:b*", "/x/y/z", "x/y/z", null)]
    public void Exec_RepeatedSegmentWildcards(string pathname, string input, string? expectedA, string? expectedB)
    {
        var result = new UrlPattern(new UrlPatternInit { Pathname = pathname }).Exec(new UrlPatternInit { Pathname = input });

        Assert.NotNull(result);
        Assert.Equal(expectedA, result.Pathname.Groups["a"]);
        Assert.Equal(expectedB, result.Pathname.Groups.GetValueOrDefault("b"));
    }

    [Theory]
    [InlineData("/foo/**", "/foo/a/b", "a/b")]
    [InlineData("/foo/**", "/foo", null)]
    [InlineData("/foo/*+", "/foo/", "")]
    [InlineData("/foo{/*.}*", "/foo/a.b/c.", "a.b/c")]
    [InlineData("*****", "/a/b", "/a/b")]
    public void Exec_RepeatedFullWildcards(string pathname, string input, string? expected)
    {
        var result = new UrlPattern(new UrlPatternInit { Pathname = pathname }).Exec(new UrlPatternInit { Pathname = input });

        Assert.NotNull(result);
        Assert.Equal(expected, result.Pathname.Groups["0"]);
    }

    [Theory]
    [InlineData("{:a}*{:b}*ps", "/")]
    [InlineData("{:a}*s", "/")]
    [InlineData("{:a}*{:b}*x", "")]
    [InlineData("f{il}?{e}?{tp}?", "/")]
    [InlineData("*e*", "/")]
    [InlineData("*e*e", "")]
    public void Constructor_ProtocolMatchesSpecialScheme(string protocol, string expectedPathname)
    {
        Assert.Equal(expectedPathname, new UrlPattern(protocol + "://example.com?q").Pathname);
    }

    [Fact]
    public void Constructor_ProtocolWithAdjacentWildcards()
    {
        // Found by fuzzing: matching the protocol against the special schemes backtracked through every way to split them
        // between the groups
        var protocol = string.Concat(Enumerable.Range(0, 1000).Select(i => "{:a" + i + "}*"));
        Assert.Equal("", new UrlPattern(protocol + "x://example.com?q").Pathname);
        Assert.Equal("/", new UrlPattern(protocol + "ps://example.com?q").Pathname);
        Assert.Equal("/", new UrlPattern(new string('*', 1000) + "s://example.com?q").Pathname);
    }

    [Fact(Timeout = 60_000)]
    public async Task Test_AdjacentSegmentWildcards_RejectsInLinearTime()
    {
        await Task.Yield();

        // Each group can end at any "-": a backtracking match that fails tries every way to split the input between the groups
        var pattern = new UrlPattern(new UrlPatternInit { Pathname = "/:a-:b-:c-:d" });
        var input = new UrlPatternInit { Pathname = "/" + new string('-', 5_000) + "/" };
        Assert.False(pattern.Test(input));
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Null(pattern.Exec(input));

        var result = pattern.Exec(new UrlPatternInit { Pathname = "/w-x-y-z-z" });
        Assert.NotNull(result);
        Assert.Equal("w", result.Pathname.Groups["a"]);
        Assert.Equal("x", result.Pathname.Groups["b"]);
        Assert.Equal("y", result.Pathname.Groups["c"]);
        Assert.Equal("z-z", result.Pathname.Groups["d"]);
    }

    [Fact(Timeout = 60_000)]
    public async Task Test_RepeatedSegmentWildcardWithPrefix_RejectsInLinearTime()
    {
        await Task.Yield();

        // A segment wildcard matches the prefix of the next iteration: a backtracking match that fails tries every way to split
        // the input between the iterations, which is exponential
        var pattern = new UrlPattern(new UrlPatternInit { Pathname = "/tags{-:tag}+" });
        var input = new UrlPatternInit { Pathname = "/tags" + string.Concat(Enumerable.Repeat("-a", 50)) + "/" };
        Assert.False(pattern.Test(input));
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Null(pattern.Exec(input));

        var result = pattern.Exec(new UrlPatternInit { Pathname = "/tags-a-b-c" });
        Assert.NotNull(result);
        Assert.Equal("a-b-c", result.Pathname.Groups["tag"]);
    }

    [Fact(Timeout = 60_000)]
    public async Task Exec_RepeatedSegmentWildcardWithPrefix_MatchesInLinearTime()
    {
        await Task.Yield();

        // The group must end before "-b": a backtracking match tries every way to split the rest of the input between the
        // iterations of the group before it finds this end
        var pattern = new UrlPattern(new UrlPatternInit { Pathname = "/tags{-:tag}+-b*" });
        var tail = string.Concat(Enumerable.Repeat("-a", 1_000));
        var result = pattern.Exec(new UrlPatternInit { Pathname = "/tags-x-b" + tail });
        Assert.NotNull(result);
        Assert.Equal("x", result.Pathname.Groups["tag"]);
        Assert.Equal(tail, result.Pathname.Groups["0"]);
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();

        pattern = new UrlPattern(new UrlPatternInit { Search = "{:pair&}+x=*" });
        tail = string.Concat(Enumerable.Repeat("&a", 1_000));
        result = pattern.Exec(new UrlPatternInit { Search = "a&x=" + tail });
        Assert.NotNull(result);
        Assert.Equal("a", result.Search.Groups["pair"]);
        Assert.Equal(tail, result.Search.Groups["0"]);
    }

    [Theory]
    [InlineData("/", "/", "/tags{-:tag}+", "-a/b")]
    [InlineData("/", "/", "/tags{-:tag}*", "-a/b")]
    [InlineData("/", "/", "{-:a}+-:b", "-a/b")]
    [InlineData("/", "/", "{-:a}*-b*", "-a/b")]
    [InlineData("/", "/", "{:a-}+{-:b}+-b*", "-a/b")]
    [InlineData("/", "/", "{-:a-}+:b", "-a/b")]
    [InlineData("/", "/", "{a:x}+A*", "aA-/")]
    [InlineData("/", "/", "{-/:x}+-:y", "-a/b")]
    [InlineData("/", "/", "{ab:x}*b:y", "ab-/")]
    [InlineData(".", "", "{:sub-}+.:domain", "-a.b")]
    [InlineData("", "", "{:pair&}+", "&a=b")]
    [InlineData("", "", "{:pair&}*&*", "&a=b")]
    [InlineData("", "", "{&&:pair}+(a.*)", "&a=b")]
    public void Exec_RepeatedSegmentWildcardWithSeparatorInSegments_MatchesAsTheSpecification(string delimiter, string prefix, string pattern, string alphabet)
    {
        // The backtracking regular expression of a repeated segment wildcard is written without nested quantifiers: it must give
        // the same results as the regular expression of the specification, on every input over a few code points
        foreach (var ignoreCase in new[] { false, true })
        {
            var options = new UrlPatternCompileOptions(delimiter, prefix, ignoreCase);
            var component = UrlPatternComponent.Compile(pattern, value => value, options);
            var (specificationRegularExpressionString, _) = UrlPatternParser.GenerateRegularExpressionAndNameList(component.Parts, options);
            var specificationRegularExpression = EcmaScriptRegex.Create(specificationRegularExpressionString, ignoreCase);
            Assert.NotNull(specificationRegularExpression);

            // Without the match timeout of the component: a test run that overloads the machine must not make a match time out
            var regularExpression = new Regex(component.RegularExpression.ToString(), component.RegularExpression.Options);

            var inputs = new List<string> { "" };
            for (var length = 1; length <= 7; length++)
            {
                foreach (var input in inputs.Where(input => input.Length == length - 1).ToList())
                {
                    foreach (var c in alphabet)
                    {
                        inputs.Add(input + c);
                    }
                }
            }

            foreach (var input in inputs)
            {
                var expected = specificationRegularExpression.Match(input);
                var actual = regularExpression.Match(input);
                Assert.True(expected.Success == actual.Success, $"'{pattern}' (ignoreCase: {ignoreCase}) on '{input}'");
                for (var group = 1; group <= component.GroupNameList.Length; group++)
                {
                    Assert.True(expected.Groups[group].Success == actual.Groups[group].Success && expected.Groups[group].Value == actual.Groups[group].Value, $"Group {group} of '{pattern}' (ignoreCase: {ignoreCase}) on '{input}'");
                }
            }
        }
    }

    [Fact(Timeout = 60_000)]
    public async Task Test_RegExpGroupThatNeedsBacktracking_StopsAfterTheMatchTimeout()
    {
        await Task.Yield();

        // The lookahead needs the backtracking engine, and the adjacent loops backtrack polynomially: the match times out
        var pattern = new UrlPattern(new UrlPatternInit { Pathname = "/((?=w)[a-x]*[w-z]*[a-x]*[w-z]*[a-x]*[w-z]*0)" });
        Assert.False(pattern.Test(new UrlPatternInit { Pathname = "/" + new string('w', 1_000) + "1" }));
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.True(pattern.Test(new UrlPatternInit { Pathname = "/wxyz0" }));
    }

    [Fact(Timeout = 60_000)]
    public async Task Constructor_ProtocolRegExpGroupThatNeedsBacktracking_DoesNotMatchTheSpecialSchemes()
    {
        await Task.Yield();

        // The adjacent loops backtrack polynomially on the longest special schemes: their matches time out, and they do not match
        var protocol = "(" + string.Concat(Enumerable.Repeat(".*", 1_000)) + "x)";
        var pattern = new UrlPattern(new UrlPatternInit { Protocol = protocol });
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        Assert.Equal(protocol, pattern.Protocol);
    }

    [Theory]
    [InlineData("*\u0002\0\0/..")]
    [InlineData("a/../..")]
    public void Constructor_RelativePathnameRemovingThePrefix(string pathname)
    {
        // Found by fuzzing: the canonicalization of a pathname without leading slash adds a "/-" prefix, which ".." removes
        _ = new UrlPattern(pathname, "https://example.com/a/b");
        Assert.NotNull(new UrlPattern(new UrlPatternInit { Pathname = pathname }).Pathname);
    }

    [Fact]
    public void Constructor_Init()
    {
        var pattern = new UrlPattern(new UrlPatternInit { Hostname = "{*.}?example.com", Pathname = "/api/*" });

        Assert.Equal("*", pattern.Protocol);
        Assert.Equal("{*.}?example.com", pattern.Hostname);
        Assert.True(pattern.Test("https://api.example.com/api/users"));
        Assert.True(pattern.Test(new UrlPatternInit { Hostname = "example.com", Pathname = "/api/" }));
        Assert.False(pattern.Test("https://example.org/api/users"));
    }

    [Fact]
    public void Constructor_RelativeWithoutBaseUrl_Throws()
    {
        Assert.Throws<TypeErrorException>(() => new UrlPattern("/books/:id"));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit(), "https://example.com"));
        Assert.Equal("/books/:id", new UrlPattern("/books/:id", "https://example.com").Pathname);
    }

    [Fact]
    public void Constructor_InvalidRegExp_Throws()
    {
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/(\\m)" }));
        Assert.Throws<TypeErrorException>(() => new UrlPattern(new UrlPatternInit { Pathname = "/:a/:a" }));
    }

    [Fact]
    public void IgnoreCase()
    {
        var pattern = new UrlPattern(new UrlPatternInit { Pathname = "/Foo/:bar" }, new UrlPatternOptions { IgnoreCase = true });

        Assert.Equal("Baz", pattern.Exec(new UrlPatternInit { Pathname = "/fOO/Baz" })?.Pathname.Groups["bar"]);
        Assert.False(new UrlPattern(new UrlPatternInit { Pathname = "/Foo" }).Test(new UrlPatternInit { Pathname = "/foo" }));
    }

    [Fact]
    public void Exec_Url()
    {
        var pattern = new UrlPattern("https://example.com/:path*");
        var url = new Url("https://example.com/a/b?q=1");

        var result = pattern.Exec(url);

        Assert.NotNull(result);
        Assert.Equal("https://example.com/a/b?q=1", result.Inputs[0].StringValue);
        Assert.Equal("a/b", result.Pathname.Groups["path"]);
    }

    [Theory]
    [InlineData("^(.*)(.*)?$", "foobar", new[] { "foobar", null })] // An empty iteration of a quantifier fails once the minimum is reached
    [InlineData("^(a*)?b$", "b", new string?[] { null })]
    [InlineData("^((a*?))?b$", "ab", new[] { "a", "a" })]
    [InlineData("^(?<x>a)(b)$", "ab", new[] { "a", "b" })] // Named groups are numbered in source order
    [InlineData("^([[a-z]--[aeiou]]+)$", "bcd", new[] { "bcd" })]
    [InlineData("^([\\d&&[0-4]])$", "3", new[] { "3" })]
    [InlineData("^([\\q{abc|d}])$", "abc", new[] { "abc" })]
    [InlineData("^(.)$", "\U0001F345", new[] { "\U0001F345" })] // "." matches a code point
    [InlineData("^([^a])$", "\U0001F345", new[] { "\U0001F345" })]
    [InlineData("^([\\u{1F300}-\\u{1F3FF}])$", "\U0001F345", new[] { "\U0001F345" })]
    [InlineData("^(a)\\1$", "aa", new[] { "a" })]
    [InlineData("^(?<x>a)\\k<x>$", "aa", new[] { "a" })]
    [InlineData("^(\\w+)\\b", "abc def", new[] { "abc" })]
    [InlineData("^(?i:A)(b)$", "ab", new[] { "b" })]
    [InlineData("^(\\p{Lu})$", "A", new[] { "A" })]
    public void EcmaScriptRegex_Match(string pattern, string input, string?[] expectedGroups)
    {
        var regex = EcmaScriptRegex.Create(pattern, ignoreCase: false);

        Assert.NotNull(regex);
        var match = regex.Match(input);
        Assert.True(match.Success);
        Assert.Equal(expectedGroups, Enumerable.Range(1, expectedGroups.Length).Select(i => match.Groups[i].Success ? match.Groups[i].Value : null));
    }

    [Theory]
    [InlineData("^\\d$", "\U0001D7D9")] // \d is ASCII only
    [InlineData("^.$", "\n")]
    [InlineData("^..$", "\U0001F345")]
    [InlineData("^[^a]$", "a")]
    [InlineData("^[\\w--\\d]$", "1")]
    [InlineData("^a$", "a\n")]
    public void EcmaScriptRegex_NoMatch(string pattern, string input)
    {
        var regex = EcmaScriptRegex.Create(pattern, ignoreCase: false);

        Assert.NotNull(regex);
        Assert.DoesNotMatch(regex, input);
    }

    [Theory]
    [InlineData("\\m")] // Identity escapes are limited to the syntax characters with the u and v flags
    [InlineData("a{")]
    [InlineData("a}")]
    [InlineData("]")]
    [InlineData("(?R)")]
    [InlineData("[a-]")]
    [InlineData("[(]")]
    [InlineData("[a&&&b]")]
    [InlineData("[a-z&&b]")]
    [InlineData("\\1")]
    [InlineData("(?<x>a)(?<x>b)")]
    [InlineData("a{2,1}")]
    [InlineData("(?=a)*")]
    [InlineData("(?ii:a)")]
    [InlineData("\\p{Unknown}")]
    [InlineData("(a")]
    [InlineData("a)")]
    public void EcmaScriptRegex_Invalid(string pattern)
    {
        Assert.Null(EcmaScriptRegex.Create(pattern, ignoreCase: false));
    }

    [Theory]
    [InlineData("https://example.com/users/:id", false)]
    [InlineData("https://example.com/users/:id", true)]
    [InlineData("*://*:*@*:*/*?*#*", false)]
    [InlineData("*://*:*@*:*/*?*#*", true)]
    [InlineData("(.*)://:user(.*)@{example.com}/:path(.*)", false)]
    [InlineData("https://example.com:8080/Books?Lang=EN#Top", false)]
    [InlineData("https://example.com:8080/Books?Lang=EN#Top", true)]
    [InlineData("https://example.com/a{/b}?/c/*", true)]
    [InlineData("https://{example}{.com}/a\\.b\\*", false)]
    [InlineData("https://example.com/(.*)?", false)]
    [InlineData("https://example.com/:rest(.*)", false)]
    [InlineData("https://example.com/**", false)]
    [InlineData("https://example.com/*?*#(.*)", true)]
    public void Component_TrivialMatchAgreesWithRegularExpression(string patternString, bool ignoreCase)
    {
        var lineSeparator = ((char)0x2028).ToString();
        var paragraphSeparator = ((char)0x2029).ToString();
        string[] inputs =
        [
            "", "\n", "\r", lineSeparator, paragraphSeparator, "a\nb", "a\rb", "a" + lineSeparator + "b", "a" + paragraphSeparator + "b",
            "https\n", "\nhttps", "https\r", "https", "HTTPS", "example.com", "Example.com", "example.comx", "example.com\n",
            "8080", "/", "/users/123", "/users/123\r", "/Books", "/books", "Lang=EN", "lang=en", "Top", "top", "/a/b/c/d", "/a.b*",
            "😀", "\uD83D", "\uDE00", "a\uD83Db",
        ];
        var pattern = new UrlPattern(patternString, new UrlPatternOptions { IgnoreCase = ignoreCase });
        foreach (var name in Enum.GetValues<UrlPatternComponentName>())
        {
            var component = pattern.GetComponent(name);
            foreach (var input in inputs)
            {
                var expected = component.RegularExpression.Match(input);
                Assert.Equal(expected.Success, component.IsMatch(input));
                if (!component.CanMatch(input))
                {
                    Assert.False(expected.Success);
                    continue;
                }

                Assert.Equal(expected.Success, component.ConfirmMatch(input));
                Assert.Equal(expected.Success, component.TryMatch(input, out var execResult));
                if (expected.Success)
                {
                    Assert.Equal(component.CreateMatchResult(input, expected).Groups, component.CreateMatchResult(input, execResult).Groups);
                }
            }
        }
    }

    [Fact]
    public void Component_TrivialComponentsRejectWithoutRegularExpression()
    {
        var pattern = new UrlPattern("https://example.com/users/:id");
        var protocol = pattern.GetComponent(UrlPatternComponentName.Protocol);
        var username = pattern.GetComponent(UrlPatternComponentName.Username);
        var hostname = pattern.GetComponent(UrlPatternComponentName.Hostname);
        var port = pattern.GetComponent(UrlPatternComponentName.Port);
        var pathname = pattern.GetComponent(UrlPatternComponentName.Pathname);
        var search = pattern.GetComponent(UrlPatternComponentName.Search);

        Assert.True(protocol.IsTrivial);
        Assert.True(username.IsTrivial);
        Assert.True(hostname.IsTrivial);
        Assert.True(port.IsTrivial);
        Assert.False(pathname.IsTrivial);
        Assert.True(search.IsTrivial);

        Assert.False(protocol.CanMatch("http"));
        Assert.False(protocol.CanMatch("https\n"));
        Assert.True(protocol.CanMatch("https"));
        Assert.False(username.CanMatch("\n"));
        Assert.False(username.CanMatch("a\rb"));
        Assert.False(username.CanMatch("a" + (char)0x2028));
        Assert.False(username.CanMatch((char)0x2029 + "a"));
        Assert.True(username.CanMatch(""));
        Assert.False(hostname.CanMatch("example.comx"));
        Assert.False(hostname.CanMatch("Example.com"));
        Assert.True(hostname.CanMatch("example.com"));
        Assert.False(port.CanMatch("8080"));
        Assert.True(port.CanMatch(""));
        Assert.True(pathname.CanMatch("/other"));
        Assert.True(search.CanMatch("q=1"));
        Assert.False(search.CanMatch("q\n"));
    }

    [Fact]
    public void Exec_TrivialComponentsGroups()
    {
        var init = new UrlPatternInit
        {
            Protocol = "https",
            Username = "*",
            Password = "*",
            Hostname = "example.com",
            Port = "",
            Pathname = "/users/:id",
            Search = ":query(.*)",
            Hash = "*",
        };
        var pattern = new UrlPattern(init);

        var result = pattern.Exec("https://user:pass@example.com/users/123?q=1#top");

        Assert.NotNull(result);
        Assert.Empty(result.Protocol.Groups);
        Assert.Equal("user", result.Username.Groups["0"]);
        Assert.Equal("pass", result.Password.Groups["0"]);
        Assert.Empty(result.Hostname.Groups);
        Assert.Empty(result.Port.Groups);
        Assert.Equal("123", result.Pathname.Groups["id"]);
        Assert.Equal("q=1", result.Search.Groups["query"]);
        Assert.Equal("top", result.Hash.Groups["0"]);
        Assert.Equal("", pattern.Exec("https://example.com/users/123")?.Hash.Groups["0"]);
        Assert.True(pattern.Test("https://user:pass@example.com/users/123?q=1#top"));
        Assert.True(pattern.Test(new Url("https://example.com/users/123")));

        Assert.Null(pattern.Exec("https://user:pass@example.comx/users/123?q=1#top"));
        Assert.Null(pattern.Exec("http://user:pass@example.com/users/123?q=1#top"));
        Assert.Null(pattern.Exec("https://user:pass@example.com:8080/users/123?q=1#top"));
        Assert.False(pattern.Test("https://user:pass@example.com:8080/users/123?q=1#top"));
        Assert.False(pattern.Test(new Url("https://example.com/users/")));
        Assert.Equal("a%20b", pattern.Exec(new UrlPatternInit { Protocol = "https", Hostname = "example.com", Pathname = "/users/1", Hash = "a b" })?.Hash.Groups["0"]);
    }
}
