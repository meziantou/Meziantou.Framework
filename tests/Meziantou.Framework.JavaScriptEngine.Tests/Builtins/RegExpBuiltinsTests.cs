namespace Meziantou.Framework.JavaScriptEngine.Tests.Builtins;

public sealed class RegExpBuiltinsTests
{
    /// <summary>An engine, a realm, and the engine entered on the current thread.</summary>
    private sealed class Context : IDisposable
    {
        private readonly JsEngine _engine;
        private readonly JsEngineScope _scope;

        public Context()
        {
            _engine = new JsEngine();
            Realm = _engine.CreateRealm();
            _scope = _engine.Enter();
            _engine.CurrentRealm = Realm;
        }

        public JsRealm Realm { get; }

        public JsObject RegExp => Global("RegExp").AsObject();

        public JsValue Global(string name) => Realm.GlobalObject.Get(new PropertyKey(name));

        public JsObject NewRegExp(string pattern, string flags = "") => RegExp.Construct([pattern, flags], RegExp).AsObject();

        public static JsValue Invoke(JsValue target, PropertyKey name, params JsValue[] arguments) => JsOperations.Invoke(target, name, arguments);

        public JsValue StringMethod(string value, string name, params JsValue[] arguments) => Invoke(value, name, arguments);

        public void Dispose()
        {
            _scope.Dispose();
            _engine.Dispose();
        }
    }

    private static string ErrorName(Action action)
    {
        var exception = Assert.Throws<JsException>(action);
        return exception.Value.AsObject().Get(new PropertyKey("name")).AsString();
    }

    private static string?[] ToStrings(JsValue array)
    {
        var obj = array.AsObject();
        var length = (int)JsOperations.LengthOfArrayLike(obj);
        var result = new string?[length];
        for (var i = 0; i < length; i++)
        {
            var value = obj.Get(new PropertyKey((uint)i));
            result[i] = value.IsUndefined ? null : JsOperations.ToString(value);
        }

        return result;
    }

    private static string Pair(JsValue pair) => string.Join(",", ToStrings(pair));

    [Fact]
    public void Constructor()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("a+", "gi");
        Assert.Equal("a+", regexp.Get(new PropertyKey("source")).AsString());
        Assert.Equal("gi", regexp.Get(new PropertyKey("flags")).AsString());
        Assert.Equal(0, regexp.Get(new PropertyKey("lastIndex")).AsNumber());
        Assert.True(regexp.Get(new PropertyKey("global")).AsBoolean());
        Assert.False(regexp.Get(new PropertyKey("sticky")).AsBoolean());

        // RegExp(re) returns re; new RegExp(re) creates a copy, with other flags if any
        Assert.Same(regexp, context.RegExp.Call(JsValue.Undefined, [regexp]).AsObject());
        var copy = context.RegExp.Construct([regexp], context.RegExp).AsObject();
        Assert.NotSame(regexp, copy);
        Assert.Equal("gi", copy.Get(new PropertyKey("flags")).AsString());
        var other = context.RegExp.Construct([regexp, "y"], context.RegExp).AsObject();
        Assert.Equal("y", other.Get(new PropertyKey("flags")).AsString());
        Assert.Equal("(?:)", context.RegExp.Construct([], context.RegExp).AsObject().Get(new PropertyKey("source")).AsString());

        Assert.Equal("SyntaxError", ErrorName(() => context.NewRegExp("a", "gg")));
        Assert.Equal("SyntaxError", ErrorName(() => context.NewRegExp("a", "uv")));
        Assert.Equal("SyntaxError", ErrorName(() => context.NewRegExp("(")));
        Assert.Equal("SyntaxError", ErrorName(() => context.NewRegExp("\\p{Foo}", "u")));
    }

    [Fact]
    public void Properties()
    {
        using var context = new Context();
        var regexp = context.RegExp;
        Assert.Equal(2, regexp.Get(new PropertyKey("length")).AsNumber());
        Assert.Equal("RegExp", regexp.Get(new PropertyKey("name")).AsString());
        Assert.Same(regexp, regexp.Get(new PropertyKey(WellKnownSymbols.Species)).AsObject());
        var prototype = regexp.Get(new PropertyKey("prototype")).AsObject();
        Assert.True(prototype.GetOwnProperty(new PropertyKey("prototype"), out _) is false);
        Assert.True(regexp.GetOwnProperty(new PropertyKey("prototype"), out var descriptor));
        Assert.False(descriptor.Writable || descriptor.Configurable || descriptor.Enumerable);

        // The getters return undefined for %RegExp.prototype% itself
        Assert.True(prototype.Get(new PropertyKey("global")).IsUndefined);
        Assert.Equal("(?:)", prototype.Get(new PropertyKey("source")).AsString());
        Assert.Equal("", prototype.Get(new PropertyKey("flags")).AsString());
        Assert.Equal("/(?:)/", JsOperations.ToString(Context.Invoke(prototype, "toString")));

        Assert.True(prototype.GetOwnProperty(new PropertyKey(WellKnownSymbols.Split), out descriptor));
        Assert.Equal("[Symbol.split]", descriptor.Value.AsObject().Get(new PropertyKey("name")).AsString());
        Assert.Equal(2, descriptor.Value.AsObject().Get(new PropertyKey("length")).AsNumber());
        Assert.True(prototype.GetOwnProperty(new PropertyKey("flags"), out descriptor));
        Assert.Equal("get flags", descriptor.Get.AsObject().Get(new PropertyKey("name")).AsString());
        Assert.True(regexp.GetOwnProperty(new PropertyKey("$1"), out descriptor));
        Assert.Equal("get $1", descriptor.Get.AsObject().Get(new PropertyKey("name")).AsString());
        Assert.True(descriptor.Set.IsUndefined);
        Assert.True(regexp.GetOwnProperty(new PropertyKey("input"), out descriptor));
        Assert.Equal("set input", descriptor.Set.AsObject().Get(new PropertyKey("name")).AsString());

        var regexpObject = context.NewRegExp("a");
        Assert.True(regexpObject.GetOwnProperty(new PropertyKey("lastIndex"), out descriptor));
        Assert.True(descriptor.Writable);
        Assert.False(descriptor.Enumerable || descriptor.Configurable);
    }

    [Fact]
    public void Flags()
    {
        using var context = new Context();
        Assert.Equal("dgimsvy", context.NewRegExp("a", "ysvmigd").Get(new PropertyKey("flags")).AsString());
        Assert.Equal("u", context.NewRegExp("a", "u").Get(new PropertyKey("flags")).AsString());
        Assert.True(context.NewRegExp("a", "v").Get(new PropertyKey("unicodeSets")).AsBoolean());
        Assert.True(context.NewRegExp("a", "d").Get(new PropertyKey("hasIndices")).AsBoolean());
        Assert.True(context.NewRegExp("a", "s").Get(new PropertyKey("dotAll")).AsBoolean());
    }

    [Theory]
    [InlineData("/", "", "\\/")]
    [InlineData("[/]", "", "[/]")]
    [InlineData("\\/", "", "\\/")]
    [InlineData("a\nb", "", "a\\nb")]
    [InlineData("\r\u2028\u2029", "", "\\r\\u2028\\u2029")]
    [InlineData("[[a]]/", "v", "[[a]]\\/")]
    [InlineData("[[/]/", "", "[[/]\\/")]
    [InlineData("", "", "(?:)")]
    public void Source(string pattern, string flags, string expected)
    {
        using var context = new Context();
        Assert.Equal(expected, context.NewRegExp(pattern, flags).Get(new PropertyKey("source")).AsString());
    }

    [Fact]
    public void Exec()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("(?<year>\\d{4})-(?<month>\\d{2})(x)?", "d");
        var result = Context.Invoke(regexp, "exec", "on 2024-05!").AsObject();
        Assert.Equal(["2024-05", "2024", "05", null], ToStrings(result));
        Assert.Equal(3, result.Get(new PropertyKey("index")).AsNumber());
        Assert.Equal("on 2024-05!", result.Get(new PropertyKey("input")).AsString());
        var groups = result.Get(new PropertyKey("groups")).AsObject();
        Assert.Null(groups.PrototypeSlot);
        Assert.Equal("2024", groups.Get(new PropertyKey("year")).AsString());
        Assert.Equal(["year", "month"], groups.OwnPropertyKeys().Select(key => key.ToString()));

        var indices = result.Get(new PropertyKey("indices")).AsObject();
        Assert.Equal("3,10", Pair(indices.Get(new PropertyKey(0u))));
        Assert.Equal("8,10", Pair(indices.Get(new PropertyKey(2u))));
        Assert.True(indices.Get(new PropertyKey(3u)).IsUndefined);
        Assert.Equal("3,7", Pair(indices.Get(new PropertyKey("groups")).AsObject().Get(new PropertyKey("year"))));

        Assert.Equal(["0", "1", "2", "3", "length", "index", "input", "groups", "indices"], result.OwnPropertyKeys().Select(key => key.ToString()));

        Assert.True(Context.Invoke(context.NewRegExp("x"), "exec", "abc").IsNull);
        Assert.True(Context.Invoke(context.NewRegExp("a"), "exec", "abc").AsObject().Get(new PropertyKey("groups")).IsUndefined);
        Assert.Equal("TypeError", ErrorName(() => JsOperations.Call(context.RegExp.Get(new PropertyKey("prototype")).AsObject().Get(new PropertyKey("exec")), JsValue.Null, ["a"])));
    }

    [Fact]
    public void Exec_DuplicateNamedGroups()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("(?<a>x)|(?<a>y)", "d");
        var result = Context.Invoke(regexp, "exec", "y").AsObject();
        Assert.Equal(["y", null, "y"], ToStrings(result));
        Assert.Equal("y", result.Get(new PropertyKey("groups")).AsObject().Get(new PropertyKey("a")).AsString());
        Assert.Equal("0,1", Pair(result.Get(new PropertyKey("indices")).AsObject().Get(new PropertyKey("groups")).AsObject().Get(new PropertyKey("a"))));

        result = Context.Invoke(regexp, "exec", "x").AsObject();
        Assert.Equal("x", result.Get(new PropertyKey("groups")).AsObject().Get(new PropertyKey("a")).AsString());
    }

    [Fact]
    public void Exec_LastIndex()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("a", "g");
        var lastIndex = new PropertyKey("lastIndex");
        Assert.Equal(0, Context.Invoke(regexp, "exec", "aba").AsObject().Get(new PropertyKey("index")).AsNumber());
        Assert.Equal(1, regexp.Get(lastIndex).AsNumber());
        Assert.Equal(2, Context.Invoke(regexp, "exec", "aba").AsObject().Get(new PropertyKey("index")).AsNumber());
        Assert.Equal(3, regexp.Get(lastIndex).AsNumber());
        Assert.True(Context.Invoke(regexp, "exec", "aba").IsNull);
        Assert.Equal(0, regexp.Get(lastIndex).AsNumber());

        var sticky = context.NewRegExp("a", "y");
        Assert.True(Context.Invoke(sticky, "test", "ba").AsBoolean() is false);
        Assert.Equal(0, sticky.Get(lastIndex).AsNumber());
        sticky.Set(lastIndex, 1, throwOnFailure: true);
        Assert.True(Context.Invoke(sticky, "test", "ba").AsBoolean());
        Assert.Equal(2, sticky.Get(lastIndex).AsNumber());

        // Without g and y, lastIndex is ignored and not written
        var plain = context.NewRegExp("a");
        plain.Set(lastIndex, 5, throwOnFailure: true);
        Assert.True(Context.Invoke(plain, "test", "a").AsBoolean());
        Assert.Equal(5, plain.Get(lastIndex).AsNumber());

        var unicode = context.NewRegExp(".", "gu");
        Context.Invoke(unicode, "exec", "\U0001D306");
        Assert.Equal(2, unicode.Get(lastIndex).AsNumber());
    }

    [Fact]
    public void ToStringAndTest()
    {
        using var context = new Context();
        Assert.Equal("/a\\/b/gi", JsOperations.ToString(Context.Invoke(context.NewRegExp("a/b", "ig"), "toString")));
        Assert.True(Context.Invoke(context.NewRegExp("b"), "test", "abc").AsBoolean());
        Assert.False(Context.Invoke(context.NewRegExp("d"), "test", "abc").AsBoolean());
    }

    [Theory]
    [InlineData("a.b", "\\x61\\.b")]
    [InlineData("foo bar", "\\x66oo\\x20bar")]
    [InlineData("1+1", "\\x31\\+1")]
    [InlineData("_a", "_a")]
    [InlineData("\n", "\\n")]
    [InlineData(",-=<>#&!%:;@~'`\"", "\\x2c\\x2d\\x3d\\x3c\\x3e\\x23\\x26\\x21\\x25\\x3a\\x3b\\x40\\x7e\\x27\\x60\\x22")]
    [InlineData("\u2028\uFEFF\u00A0\u3000", "\\u2028\\ufeff\\xa0\\u3000")]
    [InlineData("\U0001F600", "\U0001F600")]
    [InlineData("^$\\.*+?()[]{}|/", "\\^\\$\\\\\\.\\*\\+\\?\\(\\)\\[\\]\\{\\}\\|\\/")]
    public void Escape(string value, string expected)
    {
        using var context = new Context();
        Assert.Equal(expected, Context.Invoke(context.RegExp, "escape", value).AsString());
    }

    [Fact]
    public void Escape_LoneSurrogate()
    {
        using var context = new Context();
        Assert.Equal("\\ud83d", Context.Invoke(context.RegExp, "escape", "\uD83D").AsString());
        Assert.Equal("TypeError", ErrorName(() => Context.Invoke(context.RegExp, "escape", 1)));
    }

    [Theory]
    [InlineData("aXbX", "X", "g", "-", "a-b-")]
    [InlineData("aXbX", "X", "", "-", "a-bX")]
    [InlineData("abc", "b", "", "[$&]", "a[b]c")]
    [InlineData("abc", "b", "", "[$`]", "a[a]c")]
    [InlineData("abc", "b", "", "[$']", "a[c]c")]
    [InlineData("abc", "b", "", "$$", "a$c")]
    [InlineData("abc", "(b)", "", "[$1]", "a[b]c")]
    [InlineData("abc", "(b)", "", "[$01]", "a[b]c")]
    [InlineData("abc", "(b)", "", "[$10]", "a[b0]c")]
    [InlineData("abc", "(b)", "", "[$2]", "a[$2]c")]
    [InlineData("abc", "(b)", "", "[$0]", "a[$0]c")]
    [InlineData("abc", "(b)(x)?", "", "[$2]", "a[]c")]
    [InlineData("abc", "(?<n>b)", "", "[$<n>]", "a[b]c")]
    [InlineData("abc", "(?<n>b)", "", "[$<x>]", "a[]c")]
    [InlineData("abc", "(b)", "", "[$<n>]", "a[$<n>]c")]
    [InlineData("abc", "(?<n>b)", "", "[$<n]", "a[$<n]c")]
    [InlineData("abc", "", "g", "-", "-a-b-c-")]
    [InlineData("\U0001F600", "", "gu", "-", "-\U0001F600-")]
    [InlineData("aaa", "a*?", "g", "-", "-a-a-a-")]
    public void Replace(string input, string pattern, string flags, string replacement, string expected)
    {
        using var context = new Context();
        Assert.Equal(expected, context.StringMethod(input, "replace", context.NewRegExp(pattern, flags), replacement).AsString());
    }

    [Fact]
    public void Replace_Function()
    {
        using var context = new Context();
        var arguments = new List<string>();
        var replacer = context.Realm.CreateBuiltinFunction("replacer", 0, (_, _, args, _) =>
        {
            arguments.Add(string.Join("|", args.ToArray().Select(a => a.IsUndefined ? "undefined" : a.IsObject ? "object" : JsOperations.ToString(a))));
            return "<" + JsOperations.ToString(args[0]) + ">";
        });

        Assert.Equal("a<b>c<b>", context.StringMethod("abcb", "replace", context.NewRegExp("(b)(x)?", "g"), replacer).AsString());
        Assert.Equal(["b|b|undefined|1|abcb", "b|b|undefined|3|abcb"], arguments);

        arguments.Clear();
        Assert.Equal("a<b>c", context.StringMethod("abc", "replace", context.NewRegExp("(?<n>b)"), replacer).AsString());
        Assert.Equal(["b|b|1|abc|object"], arguments);

        arguments.Clear();
        Assert.Equal("a<b>cb", context.StringMethod("abcb", "replace", "b", replacer).AsString());
        Assert.Equal(["b|1|abcb"], arguments);
    }

    [Theory]
    [InlineData("'aa'.replace(/a/g, 'b') + 'xyz'.replace(/a/g, 'b')", "bbxyz")]
    [InlineData("const re = /a/g; Object.defineProperty(re, 'flags', { value: '' }); 'aa'.replace(re, 'b')", "ba")]
    [InlineData("const re = /a/g; re.global = 1; Object.defineProperty(re, 'global', { value: false }); 'aa'.replace(re, 'b')", "ba")]
    [InlineData("const re = /a/g; Object.setPrototypeOf(re, Object.create(RegExp.prototype, { flags: { value: '' } })); 'aa'.replace(re, 'b')", "ba")]
    [InlineData("Object.defineProperty(RegExp.prototype, 'global', { get() { return false; } }); 'aa'.replace(/a/g, 'b') + /a/g.flags", "ba")]
    [InlineData("const first = 'aa'.replace(/a/g, 'b'); Object.defineProperty(RegExp.prototype, 'global', { get() { return false; } }); first + 'aa'.replace(/a/g, 'b')", "bbba")]
    [InlineData("const first = /a/gy.flags; delete RegExp.prototype.sticky; first + ',' + /a/gy.flags + ',' + 'a-a'.split(/-/y).length", "gy,g,2")]
    [InlineData("const first = /a/gi.flags; Object.defineProperty(RegExp.prototype, 'flags', { get() { return ''; } }); first + 'aa'.replace(/a/g, 'b')", "giba")]
    [InlineData("const first = [...'a1b2'.matchAll(/\\d/g)].length; Object.defineProperty(RegExp.prototype, 'unicode', { get() { throw new Error('read'); } }); try { 'a'.match(/a/g); } catch (e) { first + e.message; }", "2read")]
    public void Flags_GettersAreObservable(string script, string expected)
    {
        using var context = new Context();
        Assert.Equal(expected, JsOperations.ToString(context.Realm.Execute(script)));
    }

    [Theory]
    [InlineData("a,b,,c", ",", "", new[] { "a", "b", "", "c" })]
    [InlineData("a1b2c", "(\\d)", "", new[] { "a", "1", "b", "2", "c" })]
    [InlineData("abc", "", "", new[] { "a", "b", "c" })]
    [InlineData("", "", "", new string[0])]
    [InlineData("", "x", "", new[] { "" })]
    [InlineData("\U0001F600\U0001F600", "", "u", new[] { "\U0001F600", "\U0001F600" })]
    [InlineData("ab", "a*?", "", new[] { "a", "b" })]
    [InlineData("ab", "a*", "", new[] { "", "b" })]
    [InlineData("A<B>bold</B>and<CODE>coded</CODE>", "<(\\/)?([^<>]+)>", "", new[] { "A", null, "B", "bold", "/", "B", "and", null, "CODE", "coded", "/", "CODE", "" })]
    public void Split(string input, string pattern, string flags, string?[] expected)
    {
        using var context = new Context();
        Assert.Equal(expected, ToStrings(context.StringMethod(input, "split", context.NewRegExp(pattern, flags))));
    }

    [Fact]
    public void Split_Limit()
    {
        using var context = new Context();
        Assert.Equal(["a", "b"], ToStrings(context.StringMethod("a,b,c", "split", context.NewRegExp(","), 2)));
        Assert.Equal(["a", ","], ToStrings(context.StringMethod("a,b,c", "split", context.NewRegExp("(,)"), 2)));
        Assert.Equal([], ToStrings(context.StringMethod("a,b,c", "split", context.NewRegExp(","), 0)));
        Assert.Equal(["a", "b", "c"], ToStrings(context.StringMethod("a,b,c", "split", ",")));
        Assert.Equal(["a", "b"], ToStrings(context.StringMethod("abc", "split", "", 2)));
        Assert.Equal(["abc"], ToStrings(context.StringMethod("abc", "split")));
        Assert.Equal([""], ToStrings(context.StringMethod("", "split", ",")));

        // The legacy static properties follow the matches of the splitter
        Assert.Equal(["a", "1", "b", "2", "c"], ToStrings(context.StringMethod("a1b2c", "split", context.NewRegExp("(\\d)"))));
        Assert.Equal("2", context.RegExp.Get(new PropertyKey("$1")).AsString());
        Assert.Equal("a1b", context.RegExp.Get(new PropertyKey("leftContext")).AsString());
    }

    [Fact]
    public void Match()
    {
        using var context = new Context();
        Assert.Equal(["a", "a", "a"], ToStrings(context.StringMethod("aba a", "match", context.NewRegExp("a", "g"))));
        Assert.True(context.StringMethod("bcd", "match", context.NewRegExp("a", "g")).IsNull);
        Assert.Equal(["", "", ""], ToStrings(context.StringMethod("ab", "match", context.NewRegExp("x*", "g"))));
        var result = context.StringMethod("xab", "match", context.NewRegExp("(a)b")).AsObject();
        Assert.Equal(["ab", "a"], ToStrings(result));
        Assert.Equal(1, result.Get(new PropertyKey("index")).AsNumber());

        // A string is a pattern
        Assert.Equal(["b"], ToStrings(context.StringMethod("abc", "match", "b")));
        Assert.Equal(["true"], ToStrings(context.StringMethod("atruebtruec", "match", JsValue.True)));
        Assert.Equal(1, context.StringMethod("abc", "search", "b").AsNumber());
        Assert.Equal(-1, context.StringMethod("abc", "search", context.NewRegExp("d")).AsNumber());
    }

    [Fact]
    public void Search_RestoresLastIndex()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("b", "g");
        regexp.Set(new PropertyKey("lastIndex"), 2, throwOnFailure: true);
        Assert.Equal(1, context.StringMethod("abc", "search", regexp).AsNumber());
        Assert.Equal(2, regexp.Get(new PropertyKey("lastIndex")).AsNumber());
    }

    [Fact]
    public void MatchAll()
    {
        using var context = new Context();
        var iterator = context.StringMethod("a1b22", "matchAll", context.NewRegExp("\\d+", "g")).AsObject();
        Assert.Equal("RegExp String Iterator", iterator.Get(new PropertyKey(WellKnownSymbols.ToStringTag)).AsString());
        var values = new List<string>();
        while (true)
        {
            var result = Context.Invoke(iterator, "next").AsObject();
            if (result.Get(new PropertyKey("done")).AsBoolean())
                break;

            var match = result.Get(new PropertyKey("value")).AsObject();
            values.Add(JsOperations.ToString(match.Get(new PropertyKey(0u))) + "@" + JsOperations.ToString(match.Get(new PropertyKey("index"))));
        }

        Assert.Equal(["1@1", "22@3"], values);
        Assert.Equal("TypeError", ErrorName(() => context.StringMethod("a", "matchAll", context.NewRegExp("a"))));

        // A string is a global pattern; empty matches advance
        iterator = context.StringMethod("ab", "matchAll", "").AsObject();
        var count = 0;
        while (!Context.Invoke(iterator, "next").AsObject().Get(new PropertyKey("done")).AsBoolean())
        {
            count++;
        }

        Assert.Equal(3, count);
    }

    [Fact]
    public void ReplaceAll()
    {
        using var context = new Context();
        Assert.Equal("bbb", context.StringMethod("aaa", "replaceAll", "a", "b").AsString());
        Assert.Equal("-a-b-", context.StringMethod("ab", "replaceAll", "", "-").AsString());
        Assert.Equal("x$x", context.StringMethod("x.x", "replaceAll", ".", "$$").AsString());
        Assert.Equal("[a][a]", context.StringMethod("aa", "replaceAll", "a", "[$&]").AsString());
        Assert.Equal("b-b", context.StringMethod("a-a", "replaceAll", context.NewRegExp("a", "g"), "b").AsString());
        Assert.Equal("TypeError", ErrorName(() => context.StringMethod("aaa", "replaceAll", context.NewRegExp("a"), "b")));
        var replace = context.Realm.Intrinsics.StringPrototype.Get(new PropertyKey("replace"));
        Assert.Equal("TypeError", ErrorName(() => JsOperations.Call(replace, JsValue.Null, ["a", "b"])));
    }

    [Fact]
    public void LegacyStaticProperties()
    {
        using var context = new Context();
        var regexp = context.RegExp;
        Assert.Equal("", regexp.Get(new PropertyKey("$1")).AsString());
        Assert.Equal("", regexp.Get(new PropertyKey("lastMatch")).AsString());

        Context.Invoke(context.NewRegExp("(b)(c)"), "exec", "abcd");
        Assert.Equal("b", regexp.Get(new PropertyKey("$1")).AsString());
        Assert.Equal("c", regexp.Get(new PropertyKey("$2")).AsString());
        Assert.Equal("", regexp.Get(new PropertyKey("$3")).AsString());
        Assert.Equal("bc", regexp.Get(new PropertyKey("lastMatch")).AsString());
        Assert.Equal("bc", regexp.Get(new PropertyKey("$&")).AsString());
        Assert.Equal("c", regexp.Get(new PropertyKey("lastParen")).AsString());
        Assert.Equal("a", regexp.Get(new PropertyKey("leftContext")).AsString());
        Assert.Equal("d", regexp.Get(new PropertyKey("rightContext")).AsString());
        Assert.Equal("d", regexp.Get(new PropertyKey("$'")).AsString());
        Assert.Equal("abcd", regexp.Get(new PropertyKey("input")).AsString());

        regexp.Set(new PropertyKey("$_"), 42, throwOnFailure: true);
        Assert.Equal("42", regexp.Get(new PropertyKey("input")).AsString());

        // A match of an instance of a subclass makes them unavailable
        var subclassTarget = context.Global("Error").AsObject();
        var subclassInstance = regexp.Construct(["x"], subclassTarget).AsObject();
        JsOperations.Call(regexp.Get(new PropertyKey("prototype")).AsObject().Get(new PropertyKey("exec")), subclassInstance, ["x"]);
        Assert.Equal("TypeError", ErrorName(() => regexp.Get(new PropertyKey("$1"))));
        Assert.Equal("TypeError", ErrorName(() => regexp.Get(new PropertyKey("input"))));

        // The accessors only work on %RegExp% itself
        Assert.True(regexp.GetOwnProperty(new PropertyKey("$1"), out var descriptor));
        Assert.Equal("TypeError", ErrorName(() => JsOperations.Call(descriptor.Get, subclassTarget, [])));
    }

    [Fact]
    public void Compile()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("a", "g");
        regexp.Set(new PropertyKey("lastIndex"), 3, throwOnFailure: true);
        Assert.Same(regexp, Context.Invoke(regexp, "compile", "b+", "i").AsObject());
        Assert.Equal("b+", regexp.Get(new PropertyKey("source")).AsString());
        Assert.Equal("i", regexp.Get(new PropertyKey("flags")).AsString());
        Assert.Equal(0, regexp.Get(new PropertyKey("lastIndex")).AsNumber());
        Context.Invoke(regexp, "compile", context.NewRegExp("c", "y"));
        Assert.Equal("y", regexp.Get(new PropertyKey("flags")).AsString());
        Assert.Equal("TypeError", ErrorName(() => Context.Invoke(regexp, "compile", context.NewRegExp("c"), "g")));
        Assert.Equal("SyntaxError", ErrorName(() => Context.Invoke(regexp, "compile", "(")));

        var subclassInstance = context.RegExp.Construct(["x"], context.Global("Error").AsObject()).AsObject();
        Assert.Equal("TypeError", ErrorName(() => JsOperations.Call(context.RegExp.Get(new PropertyKey("prototype")).AsObject().Get(new PropertyKey("compile")), subclassInstance, ["y"])));
    }

    [Fact]
    public void RegExpCreate_LiteralsCreateNewObjects()
    {
        using var context = new Context();
        var site = new Compiler.RegExpLiteralSite("a+", "g");
        var a = RegExpBuiltins.RegExpCreate(context.Realm, site);
        a.Set(JsRegExpObject.LastIndexKey, 5, throwOnFailure: true);
        var b = RegExpBuiltins.RegExpCreate(context.Realm, site);
        Assert.NotSame(a, b);
        Assert.Same(a.Matcher, site.Program);
        Assert.Same(a.Matcher, b.Matcher);
        Assert.Equal(0, b.Get(JsRegExpObject.LastIndexKey).AsNumber());
        Assert.Equal("/a+/g", JsOperations.ToString(Context.Invoke(a, "toString")));
        Assert.Equal("/a+/g", JsOperations.ToString(Context.Invoke(b, "toString")));
    }

    [Fact]
    public void Literal_EachEvaluationCreatesAnObject()
    {
        using var context = new Context();
        Assert.Equal("true,0,0,true,g,true", JsOperations.ToString(context.Realm.Execute("""
            const results = [];
            for (let i = 0; i < 3; i++) {
              const r = /a/g;
              r.lastIndex = 1;
              r.extra = i;
              results.push(r);
            }
            const fresh = (() => /a/g)();
            [
              results[0] !== results[1],
              fresh.lastIndex,
              Object.keys(fresh).length,
              Object.getOwnPropertyDescriptor(fresh, 'lastIndex').writable && !Object.getOwnPropertyDescriptor(fresh, 'lastIndex').enumerable && !Object.getOwnPropertyDescriptor(fresh, 'lastIndex').configurable,
              fresh.flags,
              results[2].extra === 2 && results[0].test('ba') && results[0].lastIndex === 2,
            ].join()
            """)));
    }

    // The replacer function can compile another pattern in the RegExp: the groups of the matches are the ones of the
    // pattern that matched
    [Theory]
    [InlineData("var re = /(?<a>.)(?<b>.)/g; 'abcdef'.replace(re, () => { re.compile('(?<x>.)', 'g'); return '-'; })", "---")]
    [InlineData("var re = /(?<a>.)(?<b>.)/g, o = []; 'abcd'.replace(re, (...args) => { re.compile('.', 'g'); o.push(JSON.stringify(args.at(-1))); return ''; }); o.join()", """{"a":"a","b":"b"},{"a":"c","b":"d"}""")]
    [InlineData("var re = /./g, o = []; 'ab'.replace(re, (...args) => { re.compile('(?<x>.)', 'g'); o.push(args.length); return ''; }); o.join()", "3,3")]
    public void Replace_CompileInTheReplacer(string code, string expected)
    {
        using var context = new Context();
        Assert.Equal(expected, JsOperations.ToString(context.Realm.Execute(code)));
    }

    // The script chooses the length of the result of a custom exec
    [Fact]
    public void CustomExec_LengthOfTheResult()
    {
        using var context = new Context();
        Assert.Equal("RangeError,RangeError,RangeError,0,b,500003", JsOperations.ToString(context.Realm.Execute("""
            let reads = 0;
            const replace = (length, replacement) => {
              const re = /a/;
              re.exec = () => ({ length, get 0() { reads++; return 'a'; }, index: 0 });
              try { return 'a'.replace(re, replacement); } catch (e) { return e.name; }
            };
            const tooLong = [replace(2 ** 40, 'b'), replace(2 ** 53, () => 'b'), replace(500_002, () => 'b')];
            const tooLongReads = reads;
            [...tooLong, tooLongReads, replace(600_000, 'b'), replace(500_001, (...args) => args.length)].join()
            """)));
    }

    [Fact]
    public void InvalidPatternOrFlags_LongMessageIsTruncated()
    {
        using var context = new Context();
        Assert.Equal("SyntaxError,true,SyntaxError,true,SyntaxError,true", JsOperations.ToString(context.Realm.Execute("""
            const error = (f) => { try { f(); } catch (e) { return [e.name, e.message.length > 1000 && e.message.length < 1100]; } };
            const long = 'x'.repeat(100_000);
            [error(() => new RegExp('a', long)), error(() => new RegExp('(' + long)), error(() => eval('/(' + long + '/'))].join()
            """)));
    }

    [Fact]
    public void CustomExec()
    {
        using var context = new Context();
        var regexp = context.NewRegExp("a");
        var calls = 0;
        regexp.CreateDataPropertyOrThrow(new PropertyKey("exec"), context.Realm.CreateBuiltinFunction("exec", 1, (_, _, _, _) =>
        {
            calls++;
            return JsValue.Null;
        }));

        Assert.False(Context.Invoke(regexp, "test", "a").AsBoolean());
        Assert.Equal(1, calls);

        regexp.CreateDataPropertyOrThrow(new PropertyKey("exec"), context.Realm.CreateBuiltinFunction("exec", 1, (_, _, _, _) => 1));
        Assert.Equal("TypeError", ErrorName(() => Context.Invoke(regexp, "test", "a")));
    }

    // Searching the > of each $< until the end of the template took minutes (#7050)
    [Theory]
    [InlineData("(?<n>x)", "'$<'.repeat(4e6)", "'$<'.repeat(4e6)")]
    [InlineData("(?<n>x)", "'$<n>' + '$<'.repeat(4e6)", "'x' + '$<'.repeat(4e6)")]
    [InlineData("x", "'$<'.repeat(4e6) + '>'", "'$<'.repeat(4e6) + '>'")]
    [InlineData("(?<n>x)", "'$<n>$<$<n>$<m>$<n'", "'x$<n'")]
    public void Replace_TemplateWithManyNamedReferences(string pattern, string template, string expected)
    {
        using var engine = new JsEngine();
        Assert.True(engine.CreateRealm().Execute($"'x'.replace(/{pattern}/, {template}) === {expected}").AsBoolean());
    }

    // The expected values are the results of Node.js: an empty pattern, a splitter that runs the intrinsic exec, and the
    // observable algorithm (a species constructor, an overridden exec or flags) give the results of the specification
    [Theory]
    [InlineData("['abc'.split(/(?:)/), 'abc'.split(new RegExp('')), 'abc'.split(/(?:)/gimsy)]", "[[\"a\",\"b\",\"c\"],[\"a\",\"b\",\"c\"],[\"a\",\"b\",\"c\"]]")]
    [InlineData("[0, 1, 2, 3, 4, -1, 2 ** 32, 2 ** 32 + 1, NaN, '2', undefined, null].map(n => 'abc'.split(/(?:)/, n).join())", "[\"\",\"a\",\"a,b\",\"a,b,c\",\"a,b,c\",\"a,b,c\",\"\",\"a\",\"\",\"a,b\",\"a,b,c\",\"\"]")]
    [InlineData("[0, 1, 2, 3, 4, 5, 6].map(n => 'a1b2c'.split(/(\\d)/, n))", "[[],[\"a\"],[\"a\",\"1\"],[\"a\",\"1\",\"b\"],[\"a\",\"1\",\"b\",\"2\"],[\"a\",\"1\",\"b\",\"2\",\"c\"],[\"a\",\"1\",\"b\",\"2\",\"c\"]]")]
    [InlineData("[/(?:)/, /()/, /x*/, /x/, /^/, /$/, /(?:)/u].map(re => ''.split(re))", "[[],[],[],[\"\"],[],[],[]]")]
    [InlineData("'\u00E9\u4E2D\\u{1F600}\u6587'.split(/(?:)/)", "[\"\u00E9\",\"\u4E2D\",\"\\ud83d\",\"\\ude00\",\"\u6587\"]")]
    [InlineData("['\u00E9\u4E2D\\u{1F600}\u6587'.split(/(?:)/u), '\u00E9\u4E2D\\u{1F600}\u6587'.split(/(?:)/v), '\\u{1F600}'.split(/(?:)/, 1)]", "[[\"\u00E9\",\"\u4E2D\",\"\U0001F600\",\"\u6587\"],[\"\u00E9\",\"\u4E2D\",\"\U0001F600\",\"\u6587\"],[\"\\ud83d\"]]")]
    [InlineData("['\\u{1F600}\u00E9\\u{1F600}'.split(/x*/), '\\u{1F600}\u00E9\\u{1F600}'.split(/x*/u), '\\u{1F600}\u00E9\\u{1F600}'.split(/()/v)]", "[[\"\\ud83d\",\"\\ude00\",\"\u00E9\",\"\\ud83d\",\"\\ude00\"],[\"\U0001F600\",\"\u00E9\",\"\U0001F600\"],[\"\U0001F600\",\"\",\"\u00E9\",\"\",\"\U0001F600\"]]")]
    [InlineData("['\\uDE00\\uD83D'.split(/(?:)/u), '\\uD83D\\u{1F600}'.split(/(?:)/u), '\\u{1F600}'.split(/\\uD83D/), '\\u{1F600}'.split(/\\uD83D/u)]", "[[\"\\ude00\",\"\\ud83d\"],[\"\\ud83d\",\"\U0001F600\"],[\"\",\"\\ude00\"],[\"\U0001F600\"]]")]
    [InlineData("['\u00E9a\u00E9b\u00E9'.split(/(\u00E9)|(b)/), '\u4E2D\u6587\u4E2D'.split(/(\u6587)/), '\u00E9\u00E9'.split(/(?=(\u00E9))/), 'a\u00E9b'.split(/(?<=(\u00E9))/)]", "[[\"\",\"\u00E9\",null,\"a\",\"\u00E9\",null,\"\",null,\"b\",\"\",\"\u00E9\",null,\"\"],[\"\u4E2D\",\"\u6587\",\"\u4E2D\"],[\"\u00E9\",\"\u00E9\",\"\u00E9\"],[\"a\u00E9\",\"\u00E9\",\"b\"]]")]
    [InlineData("[/(?=b)/, /(?<=b)/, /\\b/, /b|/, /|b/, /b*/, /b*?/, /(b)*/, /$/, /^/].map(re => 'abba bb'.split(re))", "[[\"a\",\"b\",\"ba \",\"b\",\"b\"],[\"ab\",\"b\",\"a b\",\"b\"],[\"abba\",\" \",\"bb\"],[\"a\",\"\",\"a\",\" \",\"\",\"\"],[\"a\",\"b\",\"b\",\"a\",\" \",\"b\",\"b\"],[\"a\",\"a\",\" \",\"\"],[\"a\",\"b\",\"b\",\"a\",\" \",\"b\",\"b\"],[\"a\",\"b\",\"a\",null,\" \",\"b\",\"\"],[\"abba bb\"],[\"abba bb\"]]")]
    [InlineData("['aXbxc'.split(/x/i), 'a\\nb\\nc'.split(/^/m), 'a\\nb\\nc'.split(/$/m), 'a\\nb'.split(/./s), 'a\\nb'.split(/./)]", "[[\"a\",\"b\",\"c\"],[\"a\\n\",\"b\\n\",\"c\"],[\"a\",\"\\nb\",\"\\nc\"],[\"\",\"\",\"\",\"\"],[\"\",\"\\n\",\"\"]]")]
    [InlineData("['abc'.split(/b/y), 'abc'.split(/(?:)/y), 'bbabb'.split(/b/y)]", "[[\"a\",\"c\"],[\"a\",\"b\",\"c\"],[\"\",\"\",\"a\",\"\",\"\"]]")]
    [InlineData("(() => { const re = /b/gy; re.lastIndex = 2; const r = 'abcb'.split(re); return [r, re.lastIndex]; })()", "[[\"a\",\"c\",\"\"],2]")]
    [InlineData("(() => { const re = /(?:)/g; re.lastIndex = 2; const r = 'abcb'.split(re); return [r, re.lastIndex]; })()", "[[\"a\",\"b\",\"c\",\"b\"],2]")]
    [InlineData("(() => { const r = []; for (const [s, re, n] of [['abc', /(?:)/], ['abc', /(?:)/, 1], ['abc', /(?:)/, 2], ['abc', /(?:)/, 3], ['a', /(?:)/], ['\u00E9\u4E2D', /(?:)/, 0], ['a1b2c', /(\\d)/], ['a1b2c', /(\\d)/, 2], ['a1b2c', /(\\d)/, 3], ['axb', /x*/], ['abc', /z/], ['ab', /$/], ['\\u{1F600}b', /(?:)/u]]) { /(p)re/.exec('<pre>'); s.split(re, n); r.push([RegExp.lastMatch, RegExp.leftContext, RegExp.rightContext, RegExp.$1, RegExp.input]); } return r; })()", "[[\"\",\"ab\",\"c\",\"\",\"abc\"],[\"\",\"a\",\"bc\",\"\",\"abc\"],[\"\",\"ab\",\"c\",\"\",\"abc\"],[\"\",\"ab\",\"c\",\"\",\"abc\"],[\"\",\"\",\"a\",\"\",\"a\"],[\"pre\",\"<\",\">\",\"p\",\"<pre>\"],[\"2\",\"a1b\",\"c\",\"2\",\"a1b2c\"],[\"1\",\"a\",\"b2c\",\"1\",\"a1b2c\"],[\"2\",\"a1b\",\"c\",\"2\",\"a1b2c\"],[\"\",\"ax\",\"b\",\"\",\"axb\"],[\"pre\",\"<\",\">\",\"p\",\"<pre>\"],[\"pre\",\"<\",\">\",\"p\",\"<pre>\"],[\"\",\"\U0001F600\",\"b\",\"\",\"\U0001F600b\"]]")]
    [InlineData("(() => { const log = []; class C extends RegExp { static get [Symbol.species]() { log.push('species'); return function (re, flags) { log.push(flags); return new RegExp('b', flags); }; } } return ['abc'.split(new C('(?:)')), log]; })()", "[[\"a\",\"c\"],[\"species\",\"y\"]]")]
    [InlineData("(() => { class C extends RegExp { } const re = new C('(?:)'); return ['abc'.split(re), 'a1b'.split(new C('(\\\\d)', 'g'))]; })()", "[[\"a\",\"b\",\"c\"],[\"a\",\"1\",\"b\"]]")]
    [InlineData("(() => { const re = /(?:)/; re.constructor = undefined; return 'abc'.split(re); })()", "[\"a\",\"b\",\"c\"]")]
    [InlineData("(() => { const log = []; class C extends RegExp { exec(s) { log.push(this.lastIndex); return super.exec(s); } } return ['abc'.split(new C('(?:)')), 'a\u00E9b'.split(new C('\u00E9')), log]; })()", "[[\"a\",\"b\",\"c\"],[\"a\",\"b\"],[0,1,1,2,2,0,1,2]]")]
    [InlineData("(() => { const re = /(?:)/; const log = []; Object.defineProperty(re, 'flags', { get() { log.push('flags'); return 'u'; } }); return ['a\\u{1F600}'.split(re), log]; })()", "[[\"a\",\"\U0001F600\"],[\"flags\"]]")]
    [InlineData("(() => { const re = /(?:)/; re.exec = () => { throw new Error('exec of the pattern'); }; return 'abc'.split(re); })()", "[\"a\",\"b\",\"c\"]")]
    [InlineData("(() => { const exec = RegExp.prototype.exec; const log = []; RegExp.prototype.exec = function (s) { log.push(this.lastIndex); return exec.call(this, s); }; try { return ['abc'.split(/(?:)/), 'abc'.split(/b/), log]; } finally { RegExp.prototype.exec = exec; } })()", "[[\"a\",\"b\",\"c\"],[\"a\",\"c\"],[0,1,1,2,2,0,1,2]]")]
    [InlineData("(() => { const re = /(?:)/; return ['abc'.split(re, { valueOf() { re.compile('b'); return 5; } }), 'abc'.split(re)]; })()", "[[\"a\",\"b\",\"c\"],[\"a\",\"c\"]]")]
    [InlineData("(() => { const r = '\u00E91'.repeat(3000).split(/(?:)/); r.push('x', 1); r[6010] = 'y'; delete r[0]; return [r.length, r[1], r[2], r[5998], r[5999], r[6000], r[6001], 0 in r, 6005 in r, r.slice(1, 6000).join('') === '\u00E91'.repeat(3000).slice(1), Object.keys(r).length]; })()", "[6011,\"1\",\"\u00E9\",\"\u00E9\",\"1\",\"x\",1,false,false,true,6002]")]
    [InlineData("(() => { const s = ('ab' + '\u00E9'.repeat(598) + 'bc').slice(1, -1); return [s.split(/(?:)/).length, s.split(/(?:)/).at(-1), s.split(/\u00E9+/), s.split(/(?=b)/).length]; })()", "[600,\"b\",[\"b\",\"b\"],2]")]
    [InlineData("[[/(?:(a)b){0}/, /(?:(a)b){0}/u].map(re => 'x\u00E9y'.split(re)), 'ab'.split(/(?:ab){0}/), 'abc'.split(/(a){0}/, 2)]", "[[[\"x\",null,\"\u00E9\",null,\"y\"],[\"x\",null,\"\u00E9\",null,\"y\"]],[\"a\",\"b\"],[\"a\",null]]")]
    public void Split_MatchesNode(string expression, string expected)
    {
        using var context = new BuiltinsTestContext();
        Assert.Equal(expected, context.Realm.Execute("JSON.stringify(" + expression + ")").AsString());
    }

    [Theory]
    [InlineData("/(?:)/")]
    [InlineData("/x*/")]
    public void Split_ChecksTheMemoryLimitWhileTheArrayIsBuilt(string pattern)
    {
        const long MemoryLimit = 64 * 1024 * 1024;
        using var engine = new JsEngine(new JsEngineOptions { MemoryLimit = MemoryLimit });
        var realm = engine.CreateRealm();
        realm.Execute("var s = '\u4E2D'.repeat(1 << 22)");

        var before = GC.GetAllocatedBytesForCurrentThread();
        var exception = Assert.Throws<JsTerminationException>(() => realm.Execute($"s.split({pattern})"));
        Assert.Equal(JsTerminationReason.MemoryLimit, exception.Reason);
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before < 2 * MemoryLimit);

        // The runner of the thread can be used again
        Assert.Equal("a,b", realm.Execute($"'ab'.split({pattern}).join()").AsString());
    }

    // The matcher reads the characters of a slice in the original string: it must not see the characters around them
    [Theory]
    [InlineData("/^b/.exec(s).index", "0")]
    [InlineData("/b$/.exec(s).index", "599")]
    [InlineData("/(?<=a)b/.exec(s).index", "599")]
    [InlineData("/(?<!a)b/.exec(s).index", "0")]
    [InlineData("/b(?!a)(?!c)/.exec(s).index", "599")]
    [InlineData("/b(?=c)/.exec(s)", "null")]
    [InlineData("[...s.matchAll(/\\b/g)].map(m => m.index).join()", "0,600")]
    [InlineData("/(b)a+\\1/.exec(s)[0] === s", "true")]
    [InlineData("var re = /b/y; re.lastIndex = 600; re.test(s)", "false")]
    [InlineData("var re = /b/g; re.lastIndex = 1; re.exec(s).index", "599")]
    [InlineData("/a+/.exec(s); [RegExp.leftContext, RegExp.rightContext, RegExp.lastMatch.length, RegExp.input === s].join()", "b,b,598,true")]
    [InlineData("s.match(/a+/g).join('') + s.replace(/a+/, '-') + s.split(/a+/).join()", null)]
    public void SlicedString_IsMatchedAlone(string code, string? expected)
    {
        using var context = new BuiltinsTestContext();
        context.Realm.Execute("var s = ('ab' + 'a'.repeat(598) + 'bc').slice(1, -1)");
        Assert.Equal(expected ?? new string('a', 598) + "b-bb,b", JsOperations.ToString(context.Realm.Execute(code)));
    }

    [Fact]
    public void Replace_MatchedText()
    {
        using var engine = new JsEngine();
        var result = engine.CreateRealm().Execute("""
            const input = 'x'.repeat(300) + '-ab-' + 'y'.repeat(300);
            const kept = [];
            [
              input.replace(/x+/, '[$&]') === '[' + input.slice(0, 300) + ']' + input.slice(300),
              input.replace(/-(a)(b)-/, "<$&|$1$2|$$>").slice(299, 313),
              input.replace(/-ab-/, '$`').length, input.replace(/-ab-/, "$'").slice(-1),
              input.replace(/[xy]+/g, m => { kept.push(m); return m.length; }), kept[0] === 'x'.repeat(300), kept[1] === 'y'.repeat(300),
              'aXbX'.replace(/x/gi, (...a) => a.join('|')), 'abc'.replace(/(?:)/g, '[$&]'),
              RegExp.prototype[Symbol.replace].call({ flags: '', exec() { return { length: 2, 0: 12, 1: null, index: 1 }; } }, 'abcd', '<$&$1>'),
              RegExp.prototype[Symbol.replace].call({ flags: '', exec() { return { length: 1, 0: 12, index: 1 }; } }, 'abcd', (m, i) => typeof m + m + i),
            ].join()
            """);
        Assert.Equal("true,x<-ab-|ab|$>yy,900,y,300-ab-300,true,true,aX|1|aXbXbX|3|aXbX,[]a[]b[]c[],a<12null>d,astring121d", result.AsString());
    }

    [Fact]
    public void Replace_DoesNotCopyTheMatchedText()
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        realm.Execute("var s = 'x'.repeat(100000); s.replace(/x+/, '');");
        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(0, realm.Execute("var n = 0; for (var i = 0; i < 100; i++) n += s.replace(/x+/, '').length; n").AsNumber());
        var allocated = GC.GetAllocatedBytesForCurrentThread() - allocatedBefore;

        // A copy of the matched text at each call is 20 MB
        Assert.InRange(allocated, 0, 5_000_000);
    }

    [Fact]
    public void LegacyAccessors_KeepTheirOrderAndDescriptors()
    {
        using var engine = new JsEngine();
        var first = engine.CreateRealm();
        const string Code = """
            [Reflect.ownKeys(RegExp).map(String).join(' '),
             Object.entries(Object.getOwnPropertyDescriptors(RegExp)).length,
             ['input', '$_', '$&', '$9'].map(n => { const d = Object.getOwnPropertyDescriptor(RegExp, n); return [d.get.name, d.get.length, d.set?.name, d.enumerable, d.configurable].join() }).join(';'),
             Object.getOwnPropertyDescriptor(RegExp, '$1').get === Object.getOwnPropertyDescriptor(RegExp, '$2').get].join('|')
            """;
        const string Expected = "length name prototype escape input $_ lastMatch $& lastParen $+ leftContext $` rightContext $' $1 $2 $3 $4 $5 $6 $7 $8 $9 Symbol(Symbol.species)";
        var text = first.Execute(Code).AsString();
        Assert.StartsWith(Expected + "|23|", text);
        Assert.EndsWith("|false", text);

        // The callbacks are shared by the realms, and not the matches
        var second = engine.CreateRealm();
        Assert.Equal(text, second.Execute(Code).AsString());
        first.Execute("/(a)(b)/.exec('-ab+')");
        second.Execute("/(c)/.exec('c')");
        Assert.Equal("a,b,,ab,b,-,+,-ab+", first.Execute("[RegExp.$1, RegExp.$2, RegExp.$3, RegExp.lastMatch, RegExp['$+'], RegExp['$`'], RegExp[\"$'\"], RegExp.$_].join()").AsString());
        Assert.Equal("c", second.Execute("RegExp.$1").AsString());
    }
}
