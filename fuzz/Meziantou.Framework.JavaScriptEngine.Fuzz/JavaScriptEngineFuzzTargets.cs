using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The parser reports an invalid script or module with a <see cref="JsSyntaxErrorException"/> whose position lies in the
/// source, and parses the same source the same way twice. The scripts and the modules that run may throw a
/// <see cref="JsException"/> (an uncaught JavaScript error) or be stopped by a limit (<see cref="JsTerminationException"/>),
/// nothing else: any other exception is an internal error of the engine. A regular expression either is rejected with a
/// SyntaxError or matches without any other error; exec, test, search, matchAll and replace agree with each other, and the
/// program without the shortcuts of the matchers finds the same matches. A script gives the same result run as a string,
/// as a prepared script and (for its syntax errors) as an indirect eval; the line and column offsets of a source only
/// shift its error positions. A JSON module exports the value of JSON.parse, and the text and bytes modules export their
/// content unchanged.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // Separates the parts of the inputs that hold several texts: JavaScript source and regular expressions accept no raw NUL here
    private const byte Separator = 0;

    private const string JsonTestSuitePrefix = "JSONTestSuite.";

    private static readonly string[] Tokens =
    [
        "var ", "let ", "const ", "function ", "function* ", "async ", "await ", "yield ", "class ", "extends ", "super", "new ", "this", "return ", "throw ", "try ", "catch ", "finally ", "if ", "else ", "for ", "while ", "do ", "switch ", "case ", "default:", "break", "continue", "label:", "with ", "debugger",
        "typeof ", "void ", "delete ", "in ", "of ", "instanceof ", "import ", "export ", "from ", "as ", "static ", "get ", "set ", "target", "new.target", "import.meta", "import(", "using ", "await using ",
        "=>", "...", "?.", "??", "??=", "||=", "&&=", "**", "**=", ">>>", ">>>=", "<<=", "++", "--", "===", "!==", "`", "${", "}", "#x", "#x in ", "@", "\\u{41}", "\\u0041", "\\x41", "0b1", "0o7", "0xF", "1_0", "1n", ".5", "1e3", "<!--", "-->", "/*", "*/", "//", "#!",
        "(", ")", "[", "]", "{", "}", ";", ",", ".", ":", "?", "=", "+", "-", "*", "/", "%", "&", "|", "^", "~", "!", "<", ">", "\"", "'", "\\", "\n", "\r\n", "\u2028", "\u2029", " ", "\t",
        "Symbol.iterator", "Symbol.asyncIterator", "Promise.resolve()", "new Proxy({}, {})", "Reflect.ownKeys(", "JSON.stringify(", "JSON.parse(", "Object.defineProperty(", "Object.setPrototypeOf(", "Object.freeze(", "Object.create(", "__proto__", "Array.from(", "new Map()", "new Set()", "new WeakRef({})", "new Date(", "Temporal.Now.instant()", "new Intl.DateTimeFormat(", "new ArrayBuffer(", "new Uint8Array(", "new DataView(", "Atomics.", ".indexOf(", ".lastIndexOf(", ".includes(", "[1, , NaN, -0]", "BigInt(", "eval(", "new Function(", "globalThis", "arguments", "async function* ",
        "'use strict';", "import './a.js';", "import x from './a.js';", "import * as ns from './a.js';", "export * from './a.js';", "export { x } from './a.js';", "export default ", "export const x = 1;",
        "defer ", "import defer * as ns from './barrel.js';", "export defer { x } from './a.js';", "export defer * as ns from './b.js';", "import { x, y } as ns from './barrel.js';", "export { y } as ns from './b.js';",
        "import { x } from './barrel.js';", "import * as ns from './proxy.js';", "{ exports: ['x'] }",
        "import { value, count, read, late } from './host.js';", "import * as host from './host.js';", "host.uninitialized", "export { count } from './host.js';", "import { value } from './host-missing.js';", "import './host-missing.js';",
    ];

    private static readonly string[] RegExpTokens =
    [
        "^", "$", ".", "*", "+", "?", "|", "(", ")", "(?:", "(?=", "(?!", "(?<=", "(?<!", "(?<n>", "\\k<n>", "(?i:", "(?-i:", "(?<n>a)|(?<n>b)", "[", "]", "[^", "-", "{", "}", "{2}", "{1,}", "{2,3}", "*?", "+?", "??", "{1,2}?", "\\", "\\b", "\\B", "\\d", "\\D", "\\w", "\\W", "\\s", "\\S", "\\1", "\\0", "\\cA", "\\u{1F600}", "\\uD83D\\uDE00", "\\x41", "\\p{L}", "\\P{Lu}", "\\p{Script=Greek}", "\\p{RGI_Emoji}", "\\q{ab|c}", "[\\p{L}--[a-z]]", "[a-z&&[^b]]", "&&", "--",
        "\u00DF", "\u017F", "\u212A", "\u0130", "\uD83D", "\uDE00", "\uD83D\uDE00",
    ];

    private static readonly string[] JsonTokens =
    [
        "{", "}", "[", "]", ":", ",", "\"", "\\", "\\u", "\\u0000", "\\uD800", "\\uDC00", "\\n", "\\/", "true", "false", "null", "-", "+", ".", "e", "E", "e+", "e-", "0", "-0", "1e309", "5e-324", "9007199254740993", " ", "\t", "\n", "\r", "\u2028", "\uFEFF",
        "\"__proto__\"", "\"constructor\"", "\"length\"", "\"0\"", "\"4294967295\"", "\"-0\"", "[[[[[[[[", "]]]]]]]]",
    ];

    private static readonly string[] EngineOptionsTokens =
    [
        "\0", "UTC", "Etc/UTC", "Etc/GMT+5", "Etc/GMT-14", "GMT", "Z", "+05:30", "-00:00", "+14:00", "Europe/Paris", "America/New_York", "Asia/Kolkata", "Australia/Lord_Howe", "Pacific/Chatham", "America/Argentina/Buenos_Aires", "Asia/Calcutta", "US/Eastern", "EST5EDT", "Romance Standard Time", "Pacific Standard Time", "/", "..", "europe/paris",
        "en-US", "fr-FR", "de", "ja-JP-u-ca-japanese", "zh-Hant-TW", "ar-EG-u-nu-arab", "und", "root", "i-klingon", "x-private", "en-u-hc-h23", "-u-", "-t-", "-x-", "en_US", "C", "POSIX", "tr", "az-Latn", "sr-Cyrl-RS", "en-GB-oed", "art-lojban",
    ];

    // The flags of a RegExp input are a byte: one bit for each of these flags, and the two high bits for the mode (none,
    // "u", "v", or both, a SyntaxError)
    private const string RegExpFlagBits = "dgimsy";

    // The imports of the fuzzed modules resolve to these modules; any other specifier fails
    private static readonly Dictionary<string, string> ModuleSources = new(StringComparer.Ordinal)
    {
        ["a.js"] = "export const x = 1; export default function f() { return x; } export * from './b.js';",
        ["b.js"] = "export let y = 2; export function g() { return y; }",
        ["barrel.js"] = "export defer { x } from './a.js'; export defer { y as z } from './b.js'; export defer * as all from './b.js'; export defer { g } as some from './b.js'; export { x as eager } from './a.js'; export { y } as filtered from './b.js';",
        ["proxy.js"] = "export * from './barrel.js'; export defer { x as again } from './barrel.js';",

        // Imports host.js (a host-defined module, see DictionaryModuleLoader), which imports it back: a cycle
        ["host-user.js"] = "import { value } from './host.js'; export function read() { return value; } export let late = 3;",
        ["json.json"] = "{\"a\":[1,2,3]}",
    };

    [FuzzTarget("javascript-parse")]
    [FuzzSeedSource(nameof(GetScriptSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Parse(ReadOnlySpan<byte> data)
    {
        var code = FuzzText.Decode(data);

        // The source is also parsed as a part of a document: the offsets come from the input, which keeps its shape (a source text)
        var lineOffset = data.IsEmpty ? 1 : data[0] + 1;
        var columnOffset = data.IsEmpty ? 1 : (data[^1] * 7) + 1;

        var isScript = JsPreparedScript.TryParse(code, url: null, lineOffset: 0, columnOffset: 0, out var script, out var error);
        var isShiftedScript = JsPreparedScript.TryParse(code, "page.html", lineOffset, columnOffset, out _, out var shiftedError);
        FuzzAssert.Equal(isScript, isShiftedScript, "The offsets of the source change whether the script is valid");
        if (isScript)
        {
            FuzzAssert.True(script is not null, "TryParse returned true without a script");
            FuzzAssert.True(JsPreparedScript.TryParse(code, url: null, lineOffset: 0, columnOffset: 0, out _, out _), "A script that parsed does not parse the second time");
        }
        else
        {
            FuzzAssert.True(error is not null, "TryParse returned false without an error");
            CheckPosition(code, error);
            FuzzAssert.False(JsPreparedScript.TryParse(code, url: null, lineOffset: 0, columnOffset: 0, out _, out _), "A script that was rejected parses the second time");

            FuzzAssert.True(shiftedError is not null, "TryParse returned false without an error");
            CheckPosition(code, shiftedError);
            FuzzAssert.Equal(error.Message, shiftedError.Message, "The offsets of the source change the syntax error");
            FuzzAssert.Equal(error.Offset, shiftedError.Offset, "The offsets of the source change the offset of the syntax error");
            FuzzAssert.Equal("page.html", shiftedError.Url, "The syntax error does not have the URL of the script");
            var (expectedLine, expectedColumn) = ShiftPosition(error.Line, error.Column, lineOffset, columnOffset);
            FuzzAssert.Equal(expectedLine, shiftedError.Line, $"The line of the syntax error is not shifted by the line offset {lineOffset}");
            FuzzAssert.Equal(expectedColumn, shiftedError.Column, $"The column of the syntax error is not shifted by the column offset {columnOffset}");
        }

        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        var moduleError = ParseModuleError(realm, code, lineOffset: 0, columnOffset: 0);
        var shiftedModuleError = ParseModuleError(realm, code, lineOffset, columnOffset);
        FuzzAssert.Equal(moduleError is null, shiftedModuleError is null, "The offsets of the source change whether the module is valid");
        if (moduleError is not null && shiftedModuleError is not null)
        {
            FuzzAssert.Equal(moduleError.Message, shiftedModuleError.Message, "The offsets of the source change the syntax error of the module");
            FuzzAssert.Equal(moduleError.Location is null, shiftedModuleError.Location is null, "The offsets of the source change whether the syntax error of the module has a location");
            if (moduleError.Location is { } location && shiftedModuleError.Location is { } shiftedLocation)
            {
                FuzzAssert.True(location.Line > 0 && location.Column > 0, $"The location {location} of the syntax error of the module is not 1-based");
                var (expectedLine, expectedColumn) = ShiftPosition(location.Line, location.Column, lineOffset, columnOffset);
                FuzzAssert.Equal(new JsSourceLocation("module.js", expectedLine, expectedColumn), shiftedLocation, $"The location of the syntax error of the module is not shifted by the offsets {lineOffset}:{columnOffset}");
            }
        }
    }

    // The line offset shifts every line; the column offset only shifts the first line. A position-less error (line 0) stays position-less
    private static (int Line, int Column) ShiftPosition(int line, int column, int lineOffset, int columnOffset)
    {
        if (line is 0)
            return (0, column);

        return (line + lineOffset, line is 1 ? column + columnOffset : column);
    }

    // ParseModule reports an invalid module as a SyntaxError of the realm, located at the error
    private static JsException? ParseModuleError(JsRealm realm, string code, int lineOffset, int columnOffset)
    {
        try
        {
            _ = realm.ParseModule(code, "module.js", hostDefined: null, lineOffset, columnOffset);
            return null;
        }
        catch (JsException exception)
        {
            FuzzAssert.True(exception.Message.StartsWith("SyntaxError", StringComparison.Ordinal), "ParseModule threw an error that is not a SyntaxError: " + exception.Message);
            return exception;
        }
    }

    // The script runs as a string, as a prepared script in two engines (the compiled code is shared), and as an indirect eval
    [FuzzTarget("javascript-execute")]
    [FuzzSeedSource(nameof(GetScriptSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void Execute(string code)
    {
        var started = Stopwatch.GetTimestamp();
        string? stackTrace = null;
        var expected = RunScript(realm => realm.Execute(code, "script.js"), onCaught: exception => stackTrace = exception.JavaScriptStackTrace);

        // A built-in function does not count statements: a script whose built-in functions take long (the digits of a BigInt
        // of millions of bits) runs once, or the four runs would make a slow unit (fuzz regression)
        if (Stopwatch.GetElapsedTime(started) > TimeSpan.FromSeconds(1))
            return;

        if (JsPreparedScript.TryParse(code, "script.js", lineOffset: 0, columnOffset: 0, out var script, out var error))
        {
            // The stack of an error is formatted when it is read: it is the same when it is read after the jobs, which reuse the
            // frames of the script
            string? lateStackTrace = null;
            var prepared = RunScript(realm => realm.Execute(script), onCompleted: exception => lateStackTrace = exception.JavaScriptStackTrace);
            CheckSameOutcome(expected, prepared, "The prepared script and the script run differently");
            if (expected.Kind is ScriptOutcomeKind.Exception && prepared.Kind is ScriptOutcomeKind.Exception)
            {
                FuzzAssert.Equal(stackTrace, lateStackTrace, "The stack of the error depends on when it is read");
            }

            CheckSameOutcome(expected, RunScript(realm => realm.Execute(script)), "The prepared script runs differently in a second engine");
        }
        else
        {
            var location = error.Line > 0 ? new JsSourceLocation(error.Url, error.Line, error.Column) : (JsSourceLocation?)null;
            FuzzAssert.Equal(new ScriptOutcome(ScriptOutcomeKind.Exception, FormatSyntaxError(error), location), expected, "Execute does not report the syntax error of TryParse");
        }

        var evaluated = RunScript(realm => realm.Evaluate(code));
        if (error is not null)
        {
            // The code of an indirect eval is parsed as a script too: its syntax errors are the same, without the location
            FuzzAssert.Equal(ScriptOutcomeKind.Exception, evaluated.Kind, "Evaluate accepts a script that TryParse rejects: " + error.Message);
            FuzzAssert.Equal(FormatSyntaxError(error), evaluated.Text, "Evaluate does not report the syntax error of TryParse");
        }
    }

    private static string FormatSyntaxError(JsSyntaxErrorException error) => string.IsNullOrEmpty(error.Message) ? "SyntaxError" : "SyntaxError: " + error.Message;

    // Runs a script in a fresh engine, where the clock and Math.random are fixed so that two runs give the same result. The
    // exception of the script is given to onCaught before the jobs run, and to onCompleted after them
    private static ScriptOutcome RunScript(Func<JsRealm, JsValue> run, JsEngineOptions? options = null, Action<JsException>? onCaught = null, Action<JsException>? onCompleted = null)
    {
        using var engine = CreateEngine(loader: null, FixedTimeProvider.Instance, options: options);
        var realm = CreateDeterministicRealm(engine);
        ScriptOutcome outcome;
        JsException? error = null;
        try
        {
            var value = run(realm);
            outcome = new ScriptOutcome(ScriptOutcomeKind.Value, value.Kind + ":" + value.ToString(), Location: null);
        }
        catch (JsException exception)
        {
            error = exception;
            onCaught?.Invoke(exception);
            outcome = new ScriptOutcome(ScriptOutcomeKind.Exception, exception.Message, exception.Location);
        }
        catch (JsTerminationException exception)
        {
            outcome = new ScriptOutcome(ScriptOutcomeKind.Terminated, exception.Reason.ToString(), Location: null);
        }

        Run(() => RunJobs(engine));
        if (error is not null)
        {
            onCompleted?.Invoke(error);
        }

        return outcome;
    }

    // A realm whose Math.random is fixed: with FixedTimeProvider, a script gives the same result twice
    private static JsRealm CreateDeterministicRealm(JsEngine engine)
    {
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var math = realm.GlobalObject.GetProperty("Math").AsObject();
            math.SetProperty("random", realm.CreateFunction("random", 0, (_, _) => 0.5));
        }

        return realm;
    }

    private static void CheckSameOutcome(ScriptOutcome expected, ScriptOutcome actual, string message)
    {
        // The limits other than the statement count (time, memory) do not stop two runs at the same point
        if (IsNondeterministicTermination(expected) || IsNondeterministicTermination(actual))
            return;

        FuzzAssert.Equal(expected, actual, message);

        static bool IsNondeterministicTermination(ScriptOutcome outcome) => outcome.Kind is ScriptOutcomeKind.Terminated && outcome.Text != nameof(JsTerminationReason.StatementLimit);
    }

    [FuzzTarget("javascript-module")]
    [FuzzSeedSource(nameof(GetModuleSeeds))]
    [FuzzDictionary(nameof(Tokens))]
    internal static void ExecuteModule(string code)
    {
        using var engine = CreateEngine(new DictionaryModuleLoader());
        var realm = engine.CreateRealm();
        Run(() =>
        {
            var module = realm.ParseModule(code, "main.js");
            module.LoadRequestedModules();
            RunJobs(engine);

            // A module whose graph failed to load stays New: linking it is a misuse of the API
            if (module.Status is not JsModuleStatus.Unlinked)
                return;

            module.Link();
            module.Evaluate();
            RunJobs(engine);
            CheckNamespaceKeys(engine, module.GetNamespace());
        });
        Run(() => RunJobs(engine));
    }

    // The string keys of a namespace object are its export names, in code unit order and without duplicates. A new realm
    // reads them: the fuzzed module can replace the built-ins of its own realm
    private static void CheckNamespaceKeys(JsEngine engine, JsValue ns)
    {
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("ns", ns);
        }

        var sorted = realm.Execute("const keys = Reflect.ownKeys(ns).filter(k => typeof k === 'string'); keys.every((k, i) => i === 0 || keys[i - 1] < k)", "check.js");
        FuzzAssert.True(sorted.IsBoolean && sorted.AsBoolean(), "The keys of the namespace object are not sorted or contain duplicates");
    }

    // The input is a pattern, NUL, the flags (see RegExpFlagBits), and the subject. An invalid pattern is a SyntaxError,
    // and the results of the methods of RegExp agree with each other; the program without the shortcuts of the matchers
    // finds the same matches as the program the engine runs
    [FuzzTarget("javascript-regexp", MaxLength = 8 * 1024)]
    [FuzzSeedSource(nameof(GetRegExpSeeds))]
    [FuzzDictionary(nameof(RegExpTokens))]
    internal static void RegExpMatch(ReadOnlySpan<byte> data)
    {
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var flags = DecodeRegExpFlags(FuzzReader.ReadByte(ref data));
        var subject = FuzzText.Decode(data);

        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("pattern", pattern);
            realm.GlobalObject.SetProperty("flags", flags);
            realm.GlobalObject.SetProperty("subject", subject);
        }

        try
        {
            // An invalid pattern must be a SyntaxError. Any other error, thrown by the match or by a failed check, is a bug
            realm.Execute(
                """
                const check = (condition, message) => { if (!condition) throw new Error("Inconsistent match result: " + message); };
                const sameMatch = (a, b) => a.index === b.index && a.length === b.length && Array.prototype.every.call(a, (value, i) => value === b[i]);
                let re;
                try { re = new RegExp(pattern, flags); }
                catch (e) { if (!(e instanceof SyntaxError)) throw e; }
                if (re) {
                    const updatesLastIndex = re.global || re.sticky;
                    const match = re.exec(subject);
                    if (match === null) {
                        check(!updatesLastIndex || re.lastIndex === 0, "a failed match does not reset lastIndex");
                    } else {
                        const end = match.index + match[0].length;
                        check(match.index >= 0 && end <= subject.length, "the match is outside the subject");
                        check(subject.slice(match.index, end) === match[0], "the match is not the text at its index");
                        check(!re.sticky || match.index === 0, "a sticky match does not start at lastIndex");
                        check(!updatesLastIndex || re.lastIndex === end, "lastIndex is not the end of the match");
                        if (re.hasIndices) {
                            for (let i = 0; i < match.length; i++) {
                                const pair = match.indices[i];
                                check(match[i] === undefined ? pair === undefined : pair !== undefined && subject.slice(pair[0], pair[1]) === match[i], "the indices of capture " + i + " are not its text");
                            }

                            for (const name in match.groups ?? {}) {
                                const pair = match.indices.groups[name];
                                const value = match.groups[name];
                                check(value === undefined ? pair === undefined : pair !== undefined && subject.slice(pair[0], pair[1]) === value, "the indices of group " + name + " are not its text");
                            }
                        }
                    }

                    // \p{Lu} is a short form of \p{gc=Lu}
                    if (re.unicode || re.unicodeSets) {
                        const longPattern = pattern.replace(/\\(?:([pP])\{(L|LC|Lu|Ll|Lt|Lm|Lo|M|N|P|S|Z|C)\}|[^])/g, (text, escape, category) => category ? `\\${escape}{gc=${category}}` : text);
                        if (longPattern !== pattern) {
                            const longMatch = new RegExp(longPattern, flags).exec(subject);
                            check(match === null ? longMatch === null : longMatch !== null && sameMatch(match, longMatch), "a category does not match as its long form");
                        }
                    }

                    re.lastIndex = 0;
                    check(re.test(subject) === (match !== null), "test does not agree with exec");
                    re.lastIndex = 1;
                    check(subject.search(re) === (match === null ? -1 : match.index), "search does not agree with exec");
                    check(re.lastIndex === 1, "search does not restore lastIndex");
                    subject.replace(re, "[$&|$1|$<n>]");

                    // A species constructor makes split use the observable algorithm: a sticky match at each position
                    const observable = new RegExp(pattern, flags);
                    observable.constructor = { [Symbol.species]: function (p, f) { return new RegExp(p, f); } };
                    for (const limit of [undefined, 1, 3]) {
                        const [actual, expected] = [re, observable].map(separator => {
                            /(r)eset/.exec("<reset>");
                            const items = subject.split(separator, limit);
                            return JSON.stringify([items.map(item => item ?? null), RegExp.lastMatch, RegExp.leftContext, RegExp.rightContext, RegExp.lastParen, RegExp.$1]);
                        });
                        check(actual === expected, "split does not agree with its observable algorithm (limit " + limit + ")");
                    }

                    const global = new RegExp(pattern, flags.includes("g") ? flags : flags + "g");
                    let previous = null;
                    for (const m of subject.matchAll(global)) {
                        check(subject.slice(m.index, m.index + m[0].length) === m[0], "a match of matchAll is not the text at its index");
                        if (previous === null) {
                            check(match !== null && sameMatch(m, match), "the first match of matchAll is not the match of exec");
                        } else {
                            const previousEnd = previous.index + previous[0].length;
                            check(m.index >= previousEnd && (previous[0] !== "" || m.index > previous.index), "the matches of matchAll overlap or do not advance");
                        }

                        previous = m;
                    }

                    check(previous !== null || match === null, "matchAll does not find the match of exec");
                    check(subject.replace(global, "$&") === subject, "replace with $& changes the subject");
                    check(subject.replaceAll(global, (m) => m) === subject, "replaceAll with the match changes the subject");

                    // The match result has the properties of RegExpBuiltinExec, and its groups object agrees with the one of
                    // the indices and with the one the replacer function gets
                    const fail = (message) => { throw new Error("Inconsistent match result: " + message); };
                    const m = new RegExp(pattern, flags.includes("d") ? flags : flags + "d").exec(subject);
                    if (m !== null) {
                        const keys = Reflect.ownKeys(m).filter(k => !/^\d+$/.test(k)).join();
                        if (keys !== "length,index,input,groups,indices") fail("keys " + keys);
                        if (m.input !== subject || Object.getPrototypeOf(m) !== Array.prototype || m.length !== m.indices.length) fail("input, prototype or length");
                        if (m.index !== m.indices[0][0] || m[0] !== subject.slice(m.indices[0][0], m.indices[0][1])) fail("index");
                        if ((m.groups === undefined) !== (m.indices.groups === undefined)) fail("groups and indices.groups");
                        if (m.groups !== undefined) {
                            if (Object.getPrototypeOf(m.groups) !== null) fail("prototype of groups");
                            const names = Reflect.ownKeys(m.groups);
                            if (names.join() !== Reflect.ownKeys(m.indices.groups).join()) fail("names of groups and indices.groups");
                            for (const name of names) {
                                const pair = m.indices.groups[name];
                                if (pair === undefined ? m.groups[name] !== undefined : m.groups[name] !== subject.slice(pair[0], pair[1])) fail("group " + name);
                            }

                            let replacerGroups;
                            subject.replace(new RegExp(pattern, flags.replace("g", "")), (...args) => { replacerGroups ??= args.at(-1); return ""; });
                            if (replacerGroups !== undefined && Reflect.ownKeys(replacerGroups).join() !== names.join()) fail("names of the groups of the replacer function");
                        }
                    }
                }
                """,
                "regexp.js");
        }
        catch (JsTerminationException)
        {
            // A match that exceeds a limit (catastrophic backtracking) stops the script
            return;
        }
        catch (JsException exception) when (exception.Message.Contains("Inconsistent match result", StringComparison.Ordinal))
        {
            FuzzAssert.Fail(exception.Message);
        }
        catch (JsException exception)
        {
            FuzzAssert.Fail("The regular expression threw an error that is not a SyntaxError of the pattern: " + exception.Message);
        }

        CompareWithUnoptimizedProgram(engine, pattern, flags, subject);
    }

    // The shortcuts of the matchers (the search for a prefix or a first character, the string literals, the loops of one
    // character, the loops that do not give characters back) must not change the matches: compare with the program that
    // runs the algorithms of the specification, from several positions, with and without the sticky mode
    private static void CompareWithUnoptimizedProgram(JsEngine engine, string pattern, string flags, string subject)
    {
        if (!RegExpFlagsExtensions.TryParse(flags, out var parsedFlags))
            return;

        var optimized = RegExpProgram.Compile(pattern, parsedFlags, out _);
        var unoptimized = RegExpProgram.CompileUnoptimized(pattern, parsedFlags, out _);
        FuzzAssert.True((optimized is null) == (unoptimized is null), "The pattern compiles in only one of the two modes");
        if (optimized is null || unoptimized is null)
            return;

        int[] starts = [0, 1, subject.Length / 2, subject.Length - 1, subject.Length];
        foreach (var start in starts)
        {
            if (start < 0 || start > subject.Length)
                continue;

            foreach (var sticky in (ReadOnlySpan<bool>)[false, true])
            {
                int[]? expected = null;
                int[]? actual;
                var hasExpected = true;
                try
                {
                    try
                    {
                        expected = unoptimized.Exec(subject, start, sticky, engine);
                    }
                    catch (InvalidOperationException exception) when (exception.Message == RegExpRunner.StackLimitMessage)
                    {
                        // The unoptimized program runs every mandatory iteration, even the ones that match the empty string:
                        // the 2^31 - 1 iterations of (?:){2147483647,} exceed the limit of the backtracking stack, which the
                        // optimized program does not reach. There is nothing to compare its match with.
                        hasExpected = false;
                    }

                    actual = optimized.Exec(subject, start, sticky, engine);
                }
                catch (JsTerminationException)
                {
                    return; // a match that exceeds the time limit
                }
                catch (InvalidOperationException exception) when (!hasExpected && exception.Message == RegExpRunner.StackLimitMessage)
                {
                    return; // both programs exceed the limit; when only the optimized one does, it is a failure
                }

                // The other positions would fill the stack again
                if (!hasExpected)
                    return;

                if (expected is null ? actual is not null : actual is null || !expected.AsSpan().SequenceEqual(actual))
                {
                    FuzzAssert.Fail($"The optimized program finds {Format(actual)} from {start} (sticky: {sticky}), the unoptimized program {Format(expected)}");
                }
            }
        }

        static string Format(int[]? slots) => slots is null ? "no match" : "[" + string.Join(", ", slots) + "]";
    }

    private static string DecodeRegExpFlags(byte value)
    {
        var builder = new StringBuilder(8);
        for (var i = 0; i < RegExpFlagBits.Length; i++)
        {
            if ((value & (1 << i)) != 0)
            {
                builder.Append(RegExpFlagBits[i]);
            }
        }

        var mode = value >> 6;
        if ((mode & 1) != 0)
        {
            builder.Append('u');
        }

        if ((mode & 2) != 0)
        {
            builder.Append('v');
        }

        return builder.ToString();
    }

    private static byte EncodeRegExpFlags(string flags)
    {
        var value = 0;
        foreach (var flag in flags)
        {
            value |= flag switch
            {
                'u' => 1 << 6,
                'v' => 2 << 6,
                _ => RegExpFlagBits.Contains(flag, StringComparison.Ordinal) ? 1 << RegExpFlagBits.IndexOf(flag, StringComparison.Ordinal) : 0,
            };
        }

        return (byte)value;
    }

    // The input is a JSON text: the default export of its JSON module is the value JSON.parse returns, and its text and bytes
    // modules export the text and the bytes unchanged
    [FuzzTarget("javascript-json-module")]
    [FuzzSeedSource(nameof(GetJsonSeeds))]
    [FuzzDictionary(nameof(JsonTokens))]
    internal static void JsonModule(ReadOnlySpan<byte> data)
    {
        var json = FuzzText.Decode(data);
        var loader = new SyntheticModuleLoader();
        using var engine = CreateEngine(loader);
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("expectedText", json);
            realm.GlobalObject.SetProperty("expectedBytes", realm.CreateArrayBuffer(data));
        }

        JsException? parseError = null;
        try
        {
            realm.Execute("globalThis.parsed = JSON.parse(expectedText);", "parse.js");
        }
        catch (JsException exception)
        {
            parseError = exception;
        }
        catch (JsTerminationException)
        {
            return;
        }

        JsSyntheticModule? jsonModule = null;
        try
        {
            jsonModule = realm.CreateJsonModule(json, "data.json");
            FuzzAssert.True(parseError is null, "CreateJsonModule accepts a text that JSON.parse rejects: " + parseError?.Message);
        }
        catch (JsException exception)
        {
            FuzzAssert.True(parseError is not null, "CreateJsonModule rejects a text that JSON.parse accepts: " + exception.Message);
            FuzzAssert.Equal(parseError.Message, exception.Message, "CreateJsonModule and JSON.parse report different errors");
        }

        loader.Modules["./data.json"] = jsonModule;
        loader.Modules["./data.txt"] = realm.CreateTextModule(json, "data.txt");
        loader.Modules["./data.bin"] = realm.CreateBytesModule(data, "data.bin");

        // The values are compared without recursion: the depth of the JSON value is only bounded by the statement limit
        var main = (jsonModule is null ? "const data = undefined;\n" : "import data from './data.json' with { type: 'json' };\n") +
            """
            import text from './data.txt' with { type: 'text' };
            import bytes from './data.bin' with { type: 'bytes' };
            function check() {
                if (text !== expectedText) return 'the text module does not export the text';
                if (!(bytes instanceof Uint8Array)) return 'the bytes module does not export a Uint8Array';
                const expected = new Uint8Array(expectedBytes);
                if (bytes.length !== expected.length) return 'the bytes module exports ' + bytes.length + ' bytes instead of ' + expected.length;
                for (let i = 0; i < expected.length; i++) {
                    if (bytes[i] !== expected[i]) return 'the byte ' + i + ' of the bytes module is ' + bytes[i] + ' instead of ' + expected[i];
                }

                if (!('parsed' in globalThis)) return 'ok';
                const pending = [[data, parsed, '$']];
                while (pending.length > 0) {
                    const [actual, value, path] = pending.pop();
                    if (typeof actual !== 'object' || actual === null || typeof value !== 'object' || value === null) {
                        if (!Object.is(actual, value)) return path + ' is ' + String(actual) + ' instead of ' + String(value);
                        continue;
                    }

                    if (Array.isArray(actual) !== Array.isArray(value)) return path + ' is not an array in both values';
                    if (Object.getPrototypeOf(actual) !== Object.getPrototypeOf(value)) return path + ' does not have the same prototype';
                    const actualKeys = Reflect.ownKeys(actual);
                    const keys = Reflect.ownKeys(value);
                    if (actualKeys.length !== keys.length) return path + ' has ' + actualKeys.length + ' keys instead of ' + keys.length;
                    for (let i = 0; i < keys.length; i++) {
                        if (actualKeys[i] !== keys[i]) return 'the key ' + i + ' of ' + path + ' is ' + String(actualKeys[i]) + ' instead of ' + String(keys[i]);
                        const actualDescriptor = Object.getOwnPropertyDescriptor(actual, keys[i]);
                        const descriptor = Object.getOwnPropertyDescriptor(value, keys[i]);
                        if (actualDescriptor.writable !== descriptor.writable || actualDescriptor.enumerable !== descriptor.enumerable || actualDescriptor.configurable !== descriptor.configurable) return path + '.' + String(keys[i]) + ' does not have the same attributes';
                        pending.push([actualDescriptor.value, descriptor.value, path + '.' + String(keys[i])]);
                    }
                }

                return 'ok';
            }

            globalThis.checkResult = check();
            """;

        try
        {
            var module = realm.ParseModule(main, "main.js");
            module.LoadRequestedModules();
            engine.RunJobs();
            FuzzAssert.Equal(JsModuleStatus.Unlinked, module.Status, "The synthetic modules were not loaded");
            module.Link();
            module.Evaluate();
            engine.RunJobs();
            if (module.HasEvaluationError)
            {
                using (engine.Enter())
                {
                    FuzzAssert.Fail("The module that imports the synthetic modules failed: " + new JsException(module.EvaluationError, location: null).Message);
                }
            }

            using (engine.Enter())
            {
                var result = realm.GlobalObject.GetProperty("checkResult");
                FuzzAssert.Equal("ok", result.IsString ? result.AsString() : result.ToString(), "The synthetic modules do not export their content");
            }
        }
        catch (JsTerminationException)
        {
            // A large value exceeds the statement limit of the comparison
        }
    }

    // The input is a time zone and a default locale, separated by NUL: an identifier that is not valid or not known falls
    // back to a default (UTC, en-US), so the engine works with any value
    [FuzzTarget("javascript-engine-options")]
    [FuzzSeedSource(nameof(GetEngineOptionsSeeds))]
    [FuzzDictionary(nameof(EngineOptionsTokens))]
    internal static void EngineOptions(ReadOnlySpan<byte> data)
    {
        var timeZone = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var locale = FuzzText.Decode(data);

        using var engine = new JsEngine(new JsEngineOptions
        {
            MaxStatements = 100_000,
            Timeout = TimeSpan.FromSeconds(10),
            RecursionLimit = 1_000,
            TimeZone = timeZone,
            DefaultLocale = locale,
            TimeProvider = FixedTimeProvider.Instance,
        });
        var realm = engine.CreateRealm();
        try
        {
            var result = realm.Execute(
                """
                (() => {
                    const options = new Intl.DateTimeFormat().resolvedOptions();
                    if (typeof options.locale !== 'string' || Intl.getCanonicalLocales(options.locale)[0] !== options.locale) return 'the default locale ' + options.locale + ' is not a canonical language tag';
                    if (new Intl.NumberFormat().resolvedOptions().locale !== options.locale) return 'Intl.NumberFormat does not use the default locale';
                    if (typeof options.timeZone !== 'string') return 'the time zone is not a string';
                    if (new Intl.DateTimeFormat('en', { timeZone: options.timeZone }).resolvedOptions().timeZone !== options.timeZone) return 'the time zone ' + options.timeZone + ' is not a canonical time zone';
                    if (Temporal.Now.timeZoneId() !== options.timeZone) return 'Temporal.Now.timeZoneId() is ' + Temporal.Now.timeZoneId() + ' instead of ' + options.timeZone;
                    const date = new Date(2026, 0, 15, 12, 30);
                    if (date.getHours() !== 12 || date.getMinutes() !== 30) return 'the local time does not round trip';
                    const offset = date.getTimezoneOffset();
                    if (!Number.isFinite(offset)) return 'the offset of the time zone is ' + offset;
                    const zoned = Temporal.Now.zonedDateTimeISO();
                    if (zoned.timeZoneId !== options.timeZone) return 'the zoned date time is in ' + zoned.timeZoneId;
                    [date.toString(), date.toLocaleString(), (1234.5).toLocaleString(), 'I'.toLocaleLowerCase(), ['b', 'a'].sort(new Intl.Collator().compare), new Intl.PluralRules().select(1), new Intl.RelativeTimeFormat().format(1, 'day'), new Intl.ListFormat().format(['a', 'b'])];
                    return 'ok';
                })()
                """,
                "options.js");
            FuzzAssert.Equal("ok", result.IsString ? result.AsString() : result.ToString(), $"The engine does not work with the time zone '{FuzzText.Escape(timeZone)}' and the locale '{FuzzText.Escape(locale)}'");
        }
        catch (JsException exception)
        {
            FuzzAssert.Fail($"The engine does not work with the time zone '{FuzzText.Escape(timeZone)}' and the locale '{FuzzText.Escape(locale)}': {exception.Message}");
        }
        catch (InvalidOperationException exception) when (exception.Message.Contains(nameof(JsEngineOptions.TimeZone), StringComparison.Ordinal))
        {
            // A time zone that is not in the IANA database is a misconfiguration of the host, reported when the scripts first use the local time zone
            FuzzAssert.False(IsNamedTimeZone(timeZone), $"The engine rejects the time zone '{FuzzText.Escape(timeZone)}' that Intl.DateTimeFormat accepts: {exception.Message}");
        }
    }

    // Whether Intl.DateTimeFormat accepts the identifier as an IANA time zone (not an offset time zone such as +05:30)
    private static bool IsNamedTimeZone(string timeZone)
    {
        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            realm.GlobalObject.SetProperty("timeZone", timeZone);
        }

        var result = realm.Execute(
            """
            (() => {
                try { return !/^[+-]/.test(new Intl.DateTimeFormat('en', { timeZone }).resolvedOptions().timeZone); }
                catch (e) { if (e instanceof RangeError) return false; throw e; }
            })()
            """,
            "timezone.js");
        return result.IsBoolean && result.AsBoolean();
    }

    private static JsEngine CreateEngine(JsModuleLoader? loader, TimeProvider? timeProvider = null, JsDebugger? debugger = null, JsEngineOptions? options = null)
    {
        options ??= new JsEngineOptions();

        // The statement limit bounds the work deterministically; the timeout is only a safety net, as is the memory limit
        options.MaxStatements = 100_000;
        options.Timeout = TimeSpan.FromSeconds(10);
        options.RegExpTimeout = TimeSpan.FromSeconds(1);
        options.MemoryLimit = 128 * 1024 * 1024;

        // The statements do not bound the work of one BigInt operation: under the default limit (2^30 bits),
        // 6n ** 30n ** 5n computes 63 million bits for seconds. The limit of SpiderMonkey bounds it to milliseconds.
        options.MaxBigIntBitLength = 1 << 20;
        options.RecursionLimit = 1_000;
        options.TimeZone = "UTC";
        options.ModuleLoader = loader;
        options.TimeProvider = timeProvider ?? TimeProvider.System;
        options.Debugger = debugger;
        return new JsEngine(options);
    }

    // The limits of the options apply to each job, not to the drain: jobs that enqueue jobs, such as an await in an endless
    // loop (do -await 0; while (1) in a module), keep RunJobs running forever. The execution scope makes the drain one
    // entry, which the limits of the options bound as a whole (fuzz regression)
    private static void RunJobs(JsEngine engine)
    {
        using var scope = engine.EnterExecutionScope();
        engine.RunJobs();
    }

    private static void Run(Action action)
    {
        try
        {
            action();
        }
        catch (JsException)
        {
            // An uncaught JavaScript error
        }
        catch (JsSyntaxErrorException)
        {
            // An invalid script or module
        }
        catch (JsTerminationException)
        {
            // A limit stopped the script
        }
    }

    private static void CheckPosition(string code, JsSyntaxErrorException error)
    {
        FuzzAssert.True(error.Offset >= 0 && error.Offset <= code.Length, $"The offset {error.Offset} of the syntax error is outside the source (length {code.Length})");
        FuzzAssert.True(error.Line >= 0 && error.Column >= 0, $"The position {error.Line}:{error.Column} of the syntax error is negative");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScriptSeeds()
    {
        foreach (var (name, code) in JavaScriptSeeds.Scripts)
        {
            yield return FuzzSeed.FromText(name, code);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetModuleSeeds()
    {
        foreach (var (name, code) in JavaScriptSeeds.Modules)
        {
            yield return FuzzSeed.FromText(name, code);
        }
    }

    // The patterns of the regular expression corpora of the tests (tests/Meziantou.Framework.JavaScriptEngine.Tests/Corpus),
    // each with one of its subjects
    private static IEnumerable<(string Name, byte[] Data)> GetRegExpSeeds()
    {
        // The V8 corpus holds 6,000 random patterns and the PCRE corpus 1,189 written by hand: about a thousand are enough
        // to start from
        foreach (var (resource, name, step) in new[] { ("RegExpV8.jsonl", "v8", 8), ("RegExpPcre.jsonl", "pcre", 4) })
        {
            using var stream = FuzzResources.Open(typeof(JavaScriptEngineFuzzTargets).Assembly, resource);
            using var reader = new StreamReader(stream);
            var index = 0;
            while (reader.ReadLine() is { Length: > 0 } line)
            {
                if (index++ % step != 0)
                    continue;

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                var pattern = DecodeUnits(root.GetProperty("p").GetString()!);
                var flags = root.GetProperty("f").GetString()!;
                var subject = "";
                if (root.TryGetProperty("t", out var tests) && tests.GetArrayLength() > 0)
                {
                    subject = DecodeUnits(tests[index % tests.GetArrayLength()].GetProperty("s").GetString()!);
                }

                yield return ($"{name}-{index}", [.. FuzzText.Encode(pattern), Separator, EncodeRegExpFlags(flags), .. FuzzText.Encode(subject)]);
            }
        }

        // The shortcuts of the matcher that the corpora do not cover: the mandatory iterations that match the empty string,
        // and the loops at the start of the pattern
        foreach (var (pattern, flags, subject) in RegExpShortcutSeeds)
        {
            yield return ("shortcut-" + pattern, [.. FuzzText.Encode(pattern), Separator, EncodeRegExpFlags(flags), .. FuzzText.Encode(subject)]);
        }
    }

    private static readonly (string Pattern, string Flags, string Subject)[] RegExpShortcutSeeds =
    [
        ("[^\\p{Lu}]", "iv", "cC1"),
        ("\\P{Ll}+", "iv", "aB1"),
        ("[\\p{Lu}&&[^c]]", "iv", "cCd"),
        ("[[a-z]--\\p{L}]|\\p{Lt}", "iv", "a\u01C5"),
        ("^(?:|a|aab){2}(?=$|b)", "", "aab"),
        ("^(?:|(a)){3}$", "", "a"),
        ("^(?:(a)|){2}\\1b", "", "aab"),
        ("(?:(a)|b|){20}$", "", "abab"),
        ("(?:(?=(a)|)a?){5}b", "", "aab"),
        ("(?<=(a?){9})b", "", "aab"),
        ("(?:\\b|a){4}", "", "aab"),
        ("(\\s+)$", "", "a  b  "),
        ("((a+?)(b*))c", "", "aabaabc"),
        ("(?<x>a+)\\k<x>b", "", "aaab"),
        ("(?:(?:(?<a>x)|b)c|(?<a>e))\\k<a>", "", "ee"),
        ("(?:(?<a>x)|(?:(?<a>y)|(?<a>z)))|(?<a>w)", "", "z"),
        ("(?:(?:(?<a>x)|b)c|d)(?<a>e)", "", "de"),
        ("[\\p{L}--[a-z]--[A-Y]]+", "v", "abZY"),
        ("[\\q{ab|cd|e}&&\\q{ab|e}&&\\q{e|ab|x}]+", "v", "cdabex"),
        ("[\\w--[a-y]]\\w[^\\W]", "iv", "ab_ab"),
        ("(\\u{1F600}+)$", "u", "\U0001F600\U0001F600x\U0001F600"),
    ];

    // In the corpus, %XXXX is a UTF-16 code unit: the JSON readers reject the lone surrogates
    private static string DecodeUnits(string value)
    {
        var builder = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '%' && i + 5 <= value.Length && ushort.TryParse(value.AsSpan(i + 1, 4), System.Globalization.NumberStyles.AllowHexSpecifier, provider: null, out var unit))
            {
                builder.Append((char)unit);
                i += 4;
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }

    // The test_parsing files of JSONTestSuite, and the JSON texts of the seeds of the other targets
    private static IEnumerable<(string Name, byte[] Data)> GetJsonSeeds()
    {
        var assembly = typeof(JavaScriptEngineFuzzTargets).Assembly;
        foreach (var name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (!name.StartsWith(JsonTestSuitePrefix, StringComparison.Ordinal))
                continue;

            using var stream = FuzzResources.Open(assembly, name);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            yield return ("jsontestsuite-" + Path.GetFileNameWithoutExtension(name[JsonTestSuitePrefix.Length..]), memory.ToArray());
        }

        foreach (var (name, json) in JavaScriptSeeds.Json)
        {
            yield return FuzzSeed.FromText(name, json);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEngineOptionsSeeds()
    {
        foreach (var (name, timeZone, locale) in JavaScriptSeeds.EngineOptions)
        {
            yield return (name, [.. FuzzText.Encode(timeZone), Separator, .. FuzzText.Encode(locale)]);
        }
    }

    private enum ScriptOutcomeKind
    {
        Value,
        Exception,
        Terminated,
    }

    // How a script ends: its completion value (kind and string), its uncaught error (message and location), or the limit that stopped it
    private readonly record struct ScriptOutcome(ScriptOutcomeKind Kind, string Text, JsSourceLocation? Location);

    // The clock of the scripts that must give the same result twice; the timestamps (timers, timeouts) still use the system clock
    private sealed class FixedTimeProvider : TimeProvider
    {
        public static FixedTimeProvider Instance { get; } = new();

        public override DateTimeOffset GetUtcNow() => new(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    private sealed class SyntheticModuleLoader : JsModuleLoader
    {
        public Dictionary<string, JsModule?> Modules { get; } = new(StringComparer.Ordinal);

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            if (Modules.GetValueOrDefault(request.Specifier) is { } module)
            {
                request.Complete(module);
            }
            else
            {
                request.Fail("Cannot find the module '" + request.Specifier + "'");
            }
        }
    }

    private sealed class DictionaryModuleLoader : JsModuleLoader
    {
        private readonly Dictionary<string, JsModule> _modules = new(StringComparer.Ordinal);

        protected internal override void LoadImportedModule(JsModuleLoadRequest request)
        {
            var name = request.Specifier.StartsWith("./", StringComparison.Ordinal) ? request.Specifier[2..] : request.Specifier;
            if (name is "host.js" or "host-missing.js")
            {
                if (!_modules.TryGetValue(name, out var hostModule))
                {
                    hostModule = name == "host.js" ? CreateHostModule(request.Realm) : CreateHostModuleWithAMissingImport(request.Realm);
                    _modules[name] = hostModule;
                }

                request.Complete(hostModule);
                return;
            }

            if (!ModuleSources.TryGetValue(name, out var source))
            {
                request.Fail("Cannot find the module '" + request.Specifier + "'");
                return;
            }

            if (!_modules.TryGetValue(name, out var module))
            {
                module = name.EndsWith(".json", StringComparison.Ordinal) ? request.Realm.CreateJsonModule(source, name) : request.Realm.ParseModule(source, name);
                _modules[name] = module;
            }

            request.Complete(module);
        }

        // A host-defined cyclic module: it reads the exports of the modules it imports (host-user.js imports it back, so
        // its let binding may not be initialized yet), and exports a value, a live binding, the imported bindings, and a
        // binding that it never initializes
        private static JsHostDefinedModule CreateHostModule(JsRealm realm)
        {
            var count = 0;
            return realm.CreateHostDefinedModule(["./a.js", "./host-user.js"], ["value", "count", "read", "late", "uninitialized"], module =>
            {
                module.SetExport("value", module.GetImport("./a.js", "x").GetValue());
                module.SetExport("read", module.GetImport("./host-user.js", "read").GetValue());
                var late = module.GetImport("./host-user.js", "late");
                FuzzAssert.Equal(late.BindingName, "late", "The binding of an import is not the exported binding");
                module.SetExport("late", late.TryGetValue(out var lateValue) ? lateValue : JsValue.Null);
                module.SetExportGetter("count", () => ++count);
            }, "host.js", importedNames: [new("./a.js", "x"), new("./host-user.js", "read"), new("./host-user.js", "late")]);
        }

        // A host-defined module that declares an import that its module does not export: linking its graph is a
        // SyntaxError, so no module of the graph runs, and it is never evaluated
        private static JsHostDefinedModule CreateHostModuleWithAMissingImport(JsRealm realm)
        {
            return realm.CreateHostDefinedModule(["./b.js"], ["value"], _ => FuzzAssert.Fail("A host-defined module whose import is missing was evaluated"), "host-missing.js", importedNames: [new("./b.js", "y"), new("./b.js", "missing")]);
        }
    }
}
