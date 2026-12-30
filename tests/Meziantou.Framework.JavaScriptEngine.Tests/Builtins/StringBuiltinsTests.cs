namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class StringBuiltinsTests
{
    [Fact]
    public void Constructor_CalledAndConstructed()
    {
        using var context = new BuiltinsTestContext();
        var stringConstructor = context.Global("String");
        Assert.Equal("", stringConstructor.Call(JsValue.Undefined, []).AsString());
        Assert.Equal("12", stringConstructor.Call(JsValue.Undefined, [12]).AsString());

        var symbol = new JsSymbol("desc");
        Assert.Equal("Symbol(desc)", stringConstructor.Call(JsValue.Undefined, [symbol]).AsString());
        context.AssertThrows("TypeError", () => JsOperations.Construct(stringConstructor, [symbol]));

        var wrapper = JsOperations.Construct(stringConstructor, ["abc"]).AsObject();
        Assert.Equal(ObjectClass.String, wrapper.Class);
        Assert.Equal(3, wrapper.Get(new PropertyKey("length")).AsNumber());
        Assert.Equal("b", wrapper.Get(new PropertyKey(1)).AsString());
        Assert.Same(context.Realm.Intrinsics.StringPrototype, wrapper.GetPrototypeOf());
    }

    [Fact]
    public void FromCharCodeAndFromCodePoint()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("AB\uFFFF\u0000", context.CallStatic("String", "fromCharCode", 65, 65602, -1, 65536).AsString());
        Assert.Equal("a\U0001F600", context.CallStatic("String", "fromCodePoint", 97, 0x1F600).AsString());
        context.AssertThrows("RangeError", () => context.CallStatic("String", "fromCodePoint", 0x110000));
        context.AssertThrows("RangeError", () => context.CallStatic("String", "fromCodePoint", 1.5));
        context.AssertThrows("RangeError", () => context.CallStatic("String", "fromCodePoint", -1));
        context.AssertThrows("RangeError", () => context.CallStatic("String", "fromCodePoint", double.NaN));
    }

    [Fact]
    public void Raw()
    {
        using var context = new BuiltinsTestContext();
        var template = context.Object();
        template.CreateDataPropertyOrThrow("raw", context.Array("a", "b", "c"));
        Assert.Equal("a1b2c", context.CallStatic("String", "raw", template, 1, 2, 3).AsString());
        Assert.Equal("abc", context.CallStatic("String", "raw", template).AsString());

        var empty = context.Object();
        empty.CreateDataPropertyOrThrow("raw", context.Object());
        Assert.Equal("", context.CallStatic("String", "raw", empty).AsString());
    }

    [Theory]
    [InlineData("abc", 0, "a")]
    [InlineData("abc", -1, "c")]
    [InlineData("abc", 3, "undefined")]
    [InlineData("abc", -4, "undefined")]
    public void At(string value, double index, string expected)
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(expected, context.CallPrototype("String", "at", value, index).ToString());
    }

    [Fact]
    public void Rope_AppendAndIndex_ScalesLinearly()
    {
        // Each read used to flatten the rope: a copy of the whole string at each step
        var result = BuiltinsTestContext.ExecuteWithinBudget("""
            const chunk = 'abcdefgh'.repeat(8);
            let s = '';
            let sum = 0;
            for (let i = 0; i < 64000; i++) {
              s += chunk;
              sum += s.charCodeAt(i * 64 + (i & 63)) + s[i].length;
            }
            [s.length, sum, s.slice(-3)].join()
            """);
        Assert.Equal("4096000,6496000,fgh", result);
    }

    [Fact]
    public void Rope_ReadByIndexOnce_FlattensToAString()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var s = 'x'.repeat(100000), n = 0; (s + 'y')[5]; (s + 'y').indexOf('y');");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(20_002_000, realm.Execute("for (var i = 0; i < 100; i++) { const t = s + 'y'; n += t.charCodeAt(5) + t.indexOf('y') + t.lastIndexOf('y') - 100; } n").AsNumber());
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // 20 MB for the strings; the buffer that can be extended took 40 MB more
        Assert.InRange(allocated, 20_000_000, 30_000_000);
    }

    [Fact]
    public void Rope_ReadByIndexThenExtended()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const a = 'x'.repeat(50) + 'a';
            const r = [a[50]];

            // Two strings extend a: the second one cannot use the buffer of the first one after its characters
            const b = a + 'b', c = a + 'c', d = 'd' + a;
            r.push(b[51], c[51], d[0], d[51], b[51], a[50], a[51]);
            const e = b + 'e', f = b + 'f' + c;
            r.push(e[52], f[52], f.at(-1), e.slice(-3), f.slice(50, 54), a === 'x'.repeat(50) + 'a', b + 'e' === e, f.length);
            r.join()
            """);
        Assert.Equal("a,b,c,d,a,b,a,,e,f,c,abe,abfx,true,true,105", result.AsString());
    }

    [Fact]
    public void Rope_ReadByIndex()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const t = 'x'.repeat(100) + '\uD83D';
            const u = t + '\uDE00';
            const c1 = t.charCodeAt(100);

            // u extends the buffer of t; v cannot (u uses the characters after t), it gets its own buffer
            const cp = u.codePointAt(100);
            const v = t + 'y';
            const c2 = v.charCodeAt(101);
            const c3 = u.charCodeAt(101);

            // Deep ropes, never flattened before the first read
            let left = '';
            for (let i = 0; i < 100000; i++) left += String.fromCharCode(48 + i % 10);
            let right = '';
            for (let i = 0; i < 100000; i++) right = String.fromCharCode(48 + i % 10) + right;
            [c1, cp, c2, c3, left[99999], left.charCodeAt(12345), right[0], right.at(-1), left === right.split('').reverse().join(''), t + u === t + t + '\uDE00', u === t + '\uDE00', v.length, u.charAt(101) === '\uDE00'].join()
            """);
        Assert.Equal("55357,128512,121,56832,9,53,9,0,true,true,true,102,true", engine.ToString(result));
    }

    [Fact]
    public void CodePoints()
    {
        using var context = new BuiltinsTestContext();
        const string Value = "a\U0001F600\uD800";
        Assert.Equal(0x1F600, context.CallPrototype("String", "codePointAt", Value, 1).AsNumber());
        Assert.Equal(0xDE00, context.CallPrototype("String", "codePointAt", Value, 2).AsNumber());
        Assert.Equal(0xD800, context.CallPrototype("String", "codePointAt", Value, 3).AsNumber());
        Assert.True(context.CallPrototype("String", "codePointAt", Value, 4).IsUndefined);
        Assert.Equal(0xD83D, context.CallPrototype("String", "charCodeAt", Value, 1).AsNumber());
        Assert.True(double.IsNaN(context.CallPrototype("String", "charCodeAt", Value, 9).AsNumber()));
        Assert.Equal("", context.CallPrototype("String", "charAt", Value, -1).AsString());

        Assert.False(context.CallPrototype("String", "isWellFormed", Value).AsBoolean());
        Assert.True(context.CallPrototype("String", "isWellFormed", "a\U0001F600").AsBoolean());
        Assert.Equal("a\U0001F600\uFFFD\uFFFDb", context.CallPrototype("String", "toWellFormed", "a\U0001F600\uDC00\uD800b").AsString());

        var symbolIterator = context.Realm.Intrinsics.StringPrototype.Get(new PropertyKey(WellKnownSymbols.Iterator)).AsObject();
        var values = BuiltinsTestContext.Iterate(symbolIterator.Call(Value, []));
        Assert.Equal(["a", "\U0001F600", "\uD800"], values.Select(v => v.AsString()).ToArray());
    }

    [Fact]
    public void SearchMethods()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(3, context.CallPrototype("String", "indexOf", "abcabc", "a", 1).AsNumber());
        Assert.Equal(6, context.CallPrototype("String", "indexOf", "abcabc", "", 10).AsNumber());
        Assert.Equal(3, context.CallPrototype("String", "lastIndexOf", "abcabc", "a").AsNumber());
        Assert.Equal(0, context.CallPrototype("String", "lastIndexOf", "abcabc", "a", 2).AsNumber());
        Assert.Equal(6, context.CallPrototype("String", "lastIndexOf", "abcabc", "").AsNumber());
        Assert.Equal(-1, context.CallPrototype("String", "lastIndexOf", "ab", "abc").AsNumber());
        Assert.Equal(3, context.CallPrototype("String", "lastIndexOf", "abcabc", "a", double.NaN).AsNumber());
        Assert.True(context.CallPrototype("String", "includes", "abcabc", "ca").AsBoolean());
        Assert.True(context.CallPrototype("String", "startsWith", "abcabc", "ca", 2).AsBoolean());
        Assert.True(context.CallPrototype("String", "endsWith", "abcabc", "ab", 5).AsBoolean());
        Assert.False(context.CallPrototype("String", "endsWith", "abcabc", "ab").AsBoolean());

        // IsRegExp: an object whose Symbol.match is truthy
        var regExpLike = context.Object();
        regExpLike.CreateDataPropertyOrThrow(WellKnownSymbols.Match, true);
        context.AssertThrows("TypeError", () => context.CallPrototype("String", "includes", "abc", regExpLike));
        context.AssertThrows("TypeError", () => context.CallPrototype("String", "includes", JsValue.Null, "a"));
    }

    [Fact]
    public void SliceSubstringSubstr()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("cd", context.CallPrototype("String", "slice", "abcdef", 2, -2).AsString());
        Assert.Equal("", context.CallPrototype("String", "slice", "abcdef", 4, 2).AsString());
        Assert.Equal("cd", context.CallPrototype("String", "substring", "abcdef", 4, 2).AsString());
        Assert.Equal("ab", context.CallPrototype("String", "substring", "abcdef", double.NaN, 2).AsString());
        Assert.Equal("ef", context.CallPrototype("String", "substr", "abcdef", -2).AsString());
        Assert.Equal("bc", context.CallPrototype("String", "substr", "abcdef", 1, 2).AsString());
        Assert.Equal("", context.CallPrototype("String", "substr", "abcdef", 1, -2).AsString());
    }

    [Fact]
    public void PadAndRepeat()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("abcab1", context.CallPrototype("String", "padStart", "1", 6, "abc").AsString());
        Assert.Equal("1abcab", context.CallPrototype("String", "padEnd", "1", 6, "abc").AsString());
        Assert.Equal("    1", context.CallPrototype("String", "padStart", "1", 5).AsString());
        Assert.Equal("1", context.CallPrototype("String", "padStart", "1", 5, "").AsString());
        Assert.Equal("abcabc", context.CallPrototype("String", "padStart", "", 6, "abc").AsString());
        Assert.Equal("xyzab", context.CallPrototype("String", "padEnd", "xyz", 5, "abc").AsString());
        Assert.Equal("xyz", context.CallPrototype("String", "padEnd", "xyz", 2, "abc").AsString());
        context.AssertThrows("RangeError", () => context.CallPrototype("String", "padStart", "1", double.PositiveInfinity, "a"));

        Assert.Equal("ababab", context.CallPrototype("String", "repeat", "ab", 3).AsString());
        Assert.Equal("", context.CallPrototype("String", "repeat", "", 1e9).AsString());
        context.AssertThrows("RangeError", () => context.CallPrototype("String", "repeat", "ab", -1));
        context.AssertThrows("RangeError", () => context.CallPrototype("String", "repeat", "ab", double.PositiveInfinity));
        context.AssertThrows("RangeError", () => context.CallPrototype("String", "repeat", "ab", 1 << 30));
    }

    [Fact]
    public void Trim()
    {
        using var context = new BuiltinsTestContext();
        const string Value = "\uFEFF\u00A0\u2028 \t a b \u3000\n\r";
        Assert.Equal("a b", context.CallPrototype("String", "trim", Value).AsString());
        Assert.Equal("a b \u3000\n\r", context.CallPrototype("String", "trimStart", Value).AsString());
        Assert.Equal("\uFEFF\u00A0\u2028 \t a b", context.CallPrototype("String", "trimEnd", Value).AsString());

        // U+180E is not a white space anymore
        Assert.Equal("\u180Ea", context.CallPrototype("String", "trim", "\u180Ea").AsString());

        var prototype = context.Realm.Intrinsics.StringPrototype;
        Assert.Same(prototype.Get(new PropertyKey("trimStart")).AsObject(), prototype.Get(new PropertyKey("trimLeft")).AsObject());
        Assert.Same(prototype.Get(new PropertyKey("trimEnd")).AsObject(), prototype.Get(new PropertyKey("trimRight")).AsObject());
        Assert.Equal("trimStart", BuiltinsTestContext.Get(prototype.Get(new PropertyKey("trimLeft")), "name").AsString());
    }

    [Theory]
    [InlineData("Hello World", "hello world", "HELLO WORLD")]
    [InlineData("stra\u00DFe", "stra\u00DFe", "STRASSE")]
    [InlineData("\u0130", "i\u0307", "\u0130")]
    [InlineData("\uFB03", "\uFB03", "FFI")]
    [InlineData("\u0149", "\u0149", "\u02BCN")]
    [InlineData("\u1F80", "\u1F80", "\u1F08\u0399")]
    [InlineData("\U00010400", "\U00010428", "\U00010400")]
    public void CaseMappings(string value, string lower, string upper)
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(lower, context.CallPrototype("String", "toLowerCase", value).AsString());
        Assert.Equal(upper, context.CallPrototype("String", "toUpperCase", value).AsString());
        Assert.Equal(lower, context.CallPrototype("String", "toLocaleLowerCase", value).AsString());
        Assert.Equal(upper, context.CallPrototype("String", "toLocaleUpperCase", value).AsString());
    }

    [Theory]
    [InlineData("\u03A3", "\u03C3")]
    [InlineData("A\u03A3", "a\u03C2")]
    [InlineData("A\u03A3B", "a\u03C3b")]
    [InlineData("A.\u03A3", "a.\u03C2")]
    [InlineData("A\u00AD\u03A3", "a\u00AD\u03C2")]
    [InlineData("\u0345\u03A3", "\u0345\u03C3")]
    [InlineData("\u0391\u0345\u03A3", "\u03B1\u0345\u03C2")]
    [InlineData("A\u03A3\u0345", "a\u03C2\u0345")]
    [InlineData("A\u03A3\u0345\u0391", "a\u03C3\u0345\u03B1")]
    [InlineData("A\u03A3.b", "a\u03C3.b")]
    [InlineData("\u2160\u03A3", "\u2170\u03C2")]
    [InlineData("\u039F\u0394\u03A5\u03A3\u03A3\u0395\u03A5\u03A3", "\u03BF\u03B4\u03C5\u03C3\u03C3\u03B5\u03C5\u03C2")]
    public void FinalSigma(string value, string expected)
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(expected, context.CallPrototype("String", "toLowerCase", value).AsString());
    }

    [Fact]
    public void FinalSigma_SupplementaryCodePoints()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("\U0001D4A2\u03C2", context.CallPrototype("String", "toLowerCase", "\U0001D4A2\u03A3").AsString());
        Assert.Equal("a\U0001D242\u03C2", context.CallPrototype("String", "toLowerCase", "A\U0001D242\u03A3").AsString());
        Assert.Equal("a\u03C3\U0001D4A2", context.CallPrototype("String", "toLowerCase", "A\u03A3\U0001D4A2").AsString());
        Assert.Equal("\uD800a", context.CallPrototype("String", "toLowerCase", "\uD800A").AsString());
    }

    [Theory]
    [InlineData("\u1E9B\u0323", null, "\u1E9B\u0323")]
    [InlineData("\u1E9B\u0323", "NFC", "\u1E9B\u0323")]
    [InlineData("\u1E9B\u0323", "NFD", "\u017F\u0323\u0307")]
    [InlineData("\u1E9B\u0323", "NFKC", "\u1E69")]
    [InlineData("\u1E9B\u0323", "NFKD", "s\u0323\u0307")]
    [InlineData("e\u0301", "NFC", "\u00E9")]
    public void Normalize(string value, string? form, string expected)
    {
        using var context = new BuiltinsTestContext();
        var result = form is null ? context.CallPrototype("String", "normalize", value) : context.CallPrototype("String", "normalize", value, form);
        Assert.Equal(expected, result.AsString());
    }

    [Fact]
    public void Normalize_InvalidForm()
    {
        using var context = new BuiltinsTestContext();
        context.AssertThrows("RangeError", () => context.CallPrototype("String", "normalize", "a", "nfc"));
        Assert.Equal("\uD800", context.CallPrototype("String", "normalize", "\uD800", "NFKD").AsString());
    }

    [Fact]
    public void LocaleCompare()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(0, context.CallPrototype("String", "localeCompare", "\u00E9", "e\u0301").AsNumber());
        Assert.Equal(-1, context.CallPrototype("String", "localeCompare", "a", "b").AsNumber());
        Assert.Equal(1, context.CallPrototype("String", "localeCompare", "b", "a").AsNumber());
    }

    [Fact]
    public void Html()
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal("<a name=\"x&quot;y\">t</a>", context.CallPrototype("String", "anchor", "t", "x\"y").AsString());
        Assert.Equal("<b>t</b>", context.CallPrototype("String", "bold", "t").AsString());
        Assert.Equal("<font size=\"undefined\">t</font>", context.CallPrototype("String", "fontsize", "t").AsString());
        context.AssertThrows("TypeError", () => context.CallPrototype("String", "big", JsValue.Undefined));
    }

    [Fact]
    public void ThisStringValue()
    {
        using var context = new BuiltinsTestContext();
        var wrapper = JsOperations.ToObject("abc");
        Assert.Equal("abc", context.CallPrototype("String", "valueOf", wrapper).AsString());
        Assert.Equal("abc", context.CallPrototype("String", "toString", "abc").AsString());
        context.AssertThrows("TypeError", () => context.CallPrototype("String", "valueOf", context.Object()));
    }

    [Theory]
    [InlineData("'abcabc'.replaceAll('b', 'xyz')", "axyzcaxyzc")]
    [InlineData("'abcabc'.replaceAll('bc', 'x')", "axax")]
    [InlineData("'abcabc'.replaceAll('bc', '')", "aa")]
    [InlineData("'abc'.replaceAll('abc', '')", "")]
    [InlineData("'aaaaa'.replaceAll('aa', 'b')", "bba")]
    [InlineData("'aaa'.replaceAll('a', 'aa')", "aaaaaa")]
    [InlineData("'abc'.replaceAll('z', 'y')", "abc")]
    [InlineData("''.replaceAll('a', 'b')", "")]
    [InlineData("''.replaceAll('', 'b')", "b")]
    [InlineData("'ab'.replaceAll('', '-')", "-a-b-")]
    [InlineData("'a.b.c'.replaceAll('.', '$&$&')", "a..b..c")]
    [InlineData("'a.b.c'.replaceAll('.', '$$')", "a$b$c")]
    [InlineData("'a.b'.replaceAll('.', '$')", "a$b")]
    [InlineData("'\\uD83D\\uDE00a\\uD83D'.replaceAll('\\uD83D', 'x') === 'x\\uDE00ax'", "true")]
    [InlineData("'e\\u0301e'.replaceAll('e', 'a') === 'a\\u0301a'", "true")]
    [InlineData("'a\\u00ADb'.replaceAll('ab', 'c') === 'a\\u00ADb'", "true")]
    [InlineData("'a\\0b\\0'.replaceAll('\\0', '0')", "a0b0")]
    [InlineData("'a1b1'.replaceAll(1, null)", "anullbnull")]
    public void ReplaceAll_StringPattern(string code, string expected)
    {
        using var engine = new JsEngine();
        Assert.Equal(expected, engine.ToString(engine.CreateRealm().Execute(code)));
    }

    // The inputs and the results of 42500 characters and more (JsEngine.LargeAllocationBytes) use the general algorithm
    [Theory]
    [InlineData("", "a", "b")]
    [InlineData("abc", "z", "y")]
    [InlineData("abcabc", "b", "xyz")]
    [InlineData("abcabc", "bc", "")]
    [InlineData("abcabc", "a", "")]
    [InlineData("aaaaa", "aa", "b")]
    [InlineData("x", "x", "ab", 21249)]
    [InlineData("x", "x", "ab", 21250)]
    [InlineData("x", "x", "ab", 21251)]
    [InlineData("x", "x", "y", 42499)]
    [InlineData("x", "x", "y", 42500)]
    [InlineData("xy", "x", "", 21249)]
    [InlineData("xy", "x", "", 21250)]
    [InlineData("x", "z", "y", 50000)]
    public void ReplaceAll_CountsTheWorkOfTheGeneralAlgorithm(string input, string search, string replacement, int repeat = 1)
    {
        var text = string.Concat(Enumerable.Repeat(input, repeat));
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("text", text);
            realm.GlobalObject.SetProperty("search", search);
            realm.GlobalObject.SetProperty("replacement", replacement);
        }

        var (fastResult, fastWork) = Measure("text.replaceAll(search, replacement)");
        var (generalResult, generalWork) = Measure("text.replaceAll(search, () => replacement)");
        Assert.Equal(generalResult, fastResult);
        Assert.Equal(text.Replace(search, replacement, StringComparison.Ordinal), fastResult);
        Assert.Equal(generalWork, fastWork);

        (string Result, long Work) Measure(string code)
        {
            var start = engine.WorkCounter;
            var result = realm.Execute(code).AsString();
            return (result, engine.WorkCounter - start);
        }
    }

    // The searches of the short and the long strings, and the Two-Way algorithm, give the results of .NET. The strings of
    // two letters have many partial matches and periods
    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Test data, with a fixed seed")]
    public void StringSearch_GivesTheResultsOfDotNet()
    {
        var random = new Random(42);
        for (var iteration = 0; iteration < 20_000; iteration++)
        {
            var text = CreateText(random, random.Next(400));
            string value;
            if (random.Next(2) == 0 && text.Length > 0)
            {
                // A part of the text, maybe with another last character
                var start = random.Next(text.Length);
                value = text.Substring(start, random.Next(text.Length - start) + 1);
                value = random.Next(3) == 0 ? value[..^1] + "c" : value;
            }
            else
            {
                value = CreateText(random, random.Next(1, 200));
            }

            var from = random.Next(text.Length + 1);
            var end = random.Next(from, text.Length + 1);
            var message = $"'{value}' in '{text}' [{from}, {end})";
            var first = text.AsSpan(from, end - from).IndexOf(value, StringComparison.Ordinal);
            var last = text.AsSpan(from, end - from).LastIndexOf(value, StringComparison.Ordinal);
            Assert.Equal(first, StringSearch.TwoWay(text.AsSpan(from, end - from), value, last: false), message);
            Assert.Equal(last, StringSearch.TwoWay(text.AsSpan(from, end - from), value, last: true), message);
            Assert.Equal(first < 0 ? -1 : first + from, StringSearch.IndexOf(text, from, end, value), message);
            Assert.Equal(last < 0 ? -1 : last + from, StringSearch.LastIndexOf(text, from, end, value), message);
        }

        static string CreateText(Random random, int length)
        {
            // A period, repeated with some errors
            var period = new char[random.Next(1, 12)];
            for (var i = 0; i < period.Length; i++)
            {
                period[i] = random.Next(2) == 0 ? 'a' : 'b';
            }

            return string.Create(length, (random, period), static (span, state) =>
            {
                for (var i = 0; i < span.Length; i++)
                {
                    span[i] = state.random.Next(60) == 0 ? 'b' : state.period[i % state.period.Length];
                }
            });
        }
    }

    // The matches at and across the limits of the chunks of a long search
    [Theory]
    [InlineData("z")]
    [InlineData("zyx")]
    [InlineData("zaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaay")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaz")]
    public void StringSearch_AcrossChunks(string value)
    {
        const int Length = (StringSearch.ChunkLength * 2) + 1000;
        foreach (var chunkEnd in (ReadOnlySpan<int>)[StringSearch.ChunkLength, StringSearch.ChunkLength * 2, Length - StringSearch.ChunkLength])
        {
            for (var position = chunkEnd - value.Length - 1; position <= chunkEnd + 1; position++)
            {
                var text = new string('a', position) + value + new string('a', Length - position - value.Length);
                Assert.Equal(position, StringSearch.IndexOf(text, value, 0));
                Assert.Equal(position, StringSearch.LastIndexOf(text, 0, text.Length, value));
                Assert.Equal(-1, StringSearch.IndexOf(text, value, position + 1));
                Assert.Equal(-1, StringSearch.LastIndexOf(text, 0, position + value.Length - 1, value));
            }
        }
    }

    // A periodic string matches a part of itself at half of the positions of the text: comparing it at each of them takes
    // minutes (#7050)
    [Theory]
    [InlineData("text.indexOf(value)", "-1")]
    [InlineData("text.lastIndexOf(value)", "-1")]
    [InlineData("text.includes(value)", "false")]
    [InlineData("text.replace(value, '') === text", "true")]
    [InlineData("text.replaceAll(value, '') === text", "true")]
    [InlineData("text.split(value).length", "1")]
    [InlineData("(text + value + text).indexOf(value) === text.length", "true")]
    [InlineData("(text + value + text).lastIndexOf(value) === text.length", "true")]
    public void SearchOfAPeriodicString_TakesALinearTime(string code, string expected)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var k = 1000000, value = 'ab'.repeat(k) + 'bb' + 'ab'.repeat(k), text = 'ab'.repeat(8000000)");
        var start = engine.WorkCounter;
        Assert.Equal(expected, realm.Execute("String(" + code + ")").AsString());
        Assert.True(engine.WorkCounter - start > 1_000_000, "The search counts its work");
    }

    [Fact]
    public void SearchOfALongString_CanBeStopped()
    {
        using var cancellation = new CancellationTokenSource();
        using var engine = new JsEngine(new JsEngineOptions { CancellationToken = cancellation.Token });
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("cancel", realm.CreateFunction("cancel", 0, (_, _) => { cancellation.Cancel(); return default; }));
        }

        realm.Execute("var text = 'a'.repeat(1000000)");
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("cancel(); text.indexOf('b')"));
        Assert.Equal(JsTerminationReason.Canceled, exception.Reason);
    }

    // The strings are the most common objects of many scripts: a new field must not make them larger
    [Fact]
    public void ObjectSize()
    {
        var value = "value";
        _ = JsString.Create(value);
        var start = GC.GetAllocatedBytesForCurrentThread();
        var str = JsString.Create(value);
        Assert.Equal(IntPtr.Size == 8 ? 56 : 32, GC.GetAllocatedBytesForCurrentThread() - start);
        GC.KeepAlive(str);
    }

    [Fact]
    public void Slice_SharesTheCharactersOfALongString()
    {
        var text = string.Concat(Enumerable.Range(0, 1000).Select(i => (char)('a' + (i % 26))));
        var str = JsString.Create(text);
        Assert.Same(str, str.Slice(0, text.Length));
        Assert.Same(JsString.Empty, str.Slice(500, 0));

        // A slice of a slice refers to the original string
        var slice = str.Slice(100, 850).Slice(10, 800);
        slice.GetSegment(out var segment, out var offset);
        Assert.Same(text, segment);
        Assert.Equal(110, offset);
        Assert.Equal(800, slice.Length);
        Assert.Equal(text[110], slice[0]);
        Assert.Equal(text[909], slice[799]);
        Assert.Throws<ArgumentOutOfRangeException>(() => slice[800]);

        // The same characters give the same hash code, and the comparison does not flatten the slice
        var copy = JsString.Create(text.Substring(110, 800));
        Assert.True(slice.Equals(copy) && copy.Equals(slice));
        Assert.Equal(copy.GetHashCode(), slice.GetHashCode());
        Assert.NotEqual(str.Slice(111, 800), slice);
        slice.GetSegment(out segment, out _);
        Assert.Same(text, segment);

        // Once flattened, a slice does not keep the original string alive
        Assert.Equal(text.Substring(110, 800), slice.ToString());
        slice.GetSegment(out segment, out offset);
        Assert.Same(slice.ToString(), segment);
        Assert.Equal(0, offset);
        Assert.Equal(text[110], slice[0]);
    }

    [Theory]
    [InlineData(1000, 499, false)]
    [InlineData(1000, 500, true)]
    [InlineData(300, 255, false)]
    [InlineData(300, 256, true)]
    [InlineData(1_000_000, 300, false)]
    public void Slice_DoesNotKeepAMuchLongerStringAlive(int length, int sliceLength, bool isShared)
    {
        var text = new string('a', length);

        // The rule applies to the original string, not to the slice that is sliced
        var slice = JsString.Create(text).Slice(1, length - 1).Slice(0, sliceLength);
        slice.GetSegment(out var segment, out _);
        Assert.HasCount(isShared ? length : sliceLength, segment);
    }

    // Each step copied the rest of the string: 10 GB for these 200,000 characters (#7084)
    [Theory]
    [InlineData("while (s) { if (/^\\w{4}/.exec(s)[0] !== 'abcd') throw 0; s = s.slice(4); n++; }")]
    [InlineData("while (s) { if (!/^\\w{4}/.test(s)) throw 0; s = s.substring(4); n++; }")]
    [InlineData("while (s) { if (s.search(/abcd/) !== 0 || s.match(/^\\w{4}/).input !== s) throw 0; s = s.substr(4); n++; }")]
    [InlineData("while (s) { if (!s.startsWith('abcd') || s.indexOf('b') !== 1 || s.charAt(3) !== 'd' || s[2] !== 'c') throw 0; s = s.slice(4).trimStart(); n++; }")]
    [InlineData("while (s) { if (!s.endsWith('abcd') || !s.includes('b')) throw 0; s = s.slice(0, -4).trimEnd(); n++; }")]
    public void ConsumingALongString_DoesNotCopyTheRestEachTime(string code)
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 256 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        Assert.Equal(50_000, realm.Execute("var s = 'abcd'.repeat(50000), n = 0; " + code + " n").AsNumber());
    }

    [Fact]
    public void FlatteningASlice_ChecksTheMemoryLimit()
    {
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = 64 * 1024 * 1024 });
        var realm = engine.CreateRealm();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute("var s = 'abcd'.repeat(1000000); for (var i = 1; i < 1000; i++) s.slice(i).toUpperCase()"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
    }
}
