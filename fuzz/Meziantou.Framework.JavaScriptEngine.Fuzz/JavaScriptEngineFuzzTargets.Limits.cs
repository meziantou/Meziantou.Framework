using System.Diagnostics;
using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The limits bound the scripts whose operations work on large values: whatever the operations, a script with a small
/// timeout and a small memory limit stops shortly after the timeout, and allocates at most a few times the memory limit.
/// The scripts are generated from the input: a list of values with their sizes, then the operations on them.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private static readonly TimeSpan LimitsTimeout = TimeSpan.FromMilliseconds(100);
    private const long LimitsMemoryLimit = 32 * 1024 * 1024;

    // Far above what an operation takes between two checks: the machine that runs the target is loaded
    private static readonly TimeSpan LimitsMaxElapsed = TimeSpan.FromSeconds(10);
    private const long LimitsMaxAllocated = 4 * LimitsMemoryLimit;

    // The expressions that create a value from its size n (a power of two)
    private static readonly string[] LimitsValues =
    [
        "'a'.repeat(n)", "'A'.repeat(n)", "'1'.repeat(n)", "' '.repeat(n)", "'i\\u0307\\u03A3'.repeat(n / 4)", "'\\uD83D\\uDE00'.repeat(n / 4)", "'%41'.repeat(n / 4)", "'QUJD'.repeat(n / 4)", "(() => { let s = 'a'; while (s.length < n) s += s; return s; })()",
        "new Uint8Array(n)", "new Float64Array(n / 8)", "new Float32Array(n / 4).fill(NaN)", "new BigInt64Array(n / 8)", "new Uint16Array(n / 2).fill(7)", "new Uint8Array(new SharedArrayBuffer(n))", "new Uint8Array(new ArrayBuffer(n, { maxByteLength: 2 * n }))",
        "new Array(n / 8).fill(1)", "new Array(n)", "Array.from({ length: n / 64 }, (_, i) => 'k' + i)", "Object.fromEntries(Array.from({ length: n / 64 }, (_, i) => ['k' + i, i]))", "(() => { let p = {}; for (let i = 0; i < n / 16; i++) p = Object.create(p); return p; })()",
        "1n << BigInt(n)", "-(1n << BigInt(n)) + 1n", "new String('a'.repeat(n / 16))", "new Proxy({ length: n }, {})",

        // A function that evaluates code in nested environments, and the declarations of private members
        "(() => { let f = eval('(s) => eval(s)'); for (let i = 0; i < n / 1024; i++) f = f('(s) => eval(s)'); return f; })()", "Array.from({ length: n / 64 }, (_, i) => '#k' + i + ';').join('')",
    ];

    // The operations on two values x and y
    private static readonly string[] LimitsOperations =
    [
        "x.toLowerCase()", "x.toUpperCase()", "x.toLocaleUpperCase('tr')", "x.toLocaleLowerCase('lt')", "x.trim()", "x.slice(1)", "x.substring(1)", "x.at(-1)", "x.concat(y)", "x.padEnd(x.length * 2, y)", "x.isWellFormed()", "x.toWellFormed()", "x.normalize('NFD')", "x.localeCompare(y)", "x.startsWith(y)", "x.endsWith(y)",
        "+x", "-x", "~x", "x + y", "x - y", "x & y", "x ^ y", "x >> 1n", "x << 1n", "x / 3n", "x < y", "x == y", "x === y", "Number(x)", "parseFloat(x)", "BigInt(x)", "BigInt.asIntN(64, x)", "BigInt.asUintN(5000, x)", "Date.parse(x)",
        "encodeURI(x)", "encodeURIComponent(x)", "decodeURIComponent(x)", "escape(x)", "unescape(x)", "Symbol(x).toString()", "new Error(x).toString()", "({})[x]", "x in y", "y[x]", "(y[x] = 1)", "String(x)", "`${x}${y}`",
        "x.indexOf(3)", "x.lastIndexOf(3)", "x.includes(NaN)", "x.reverse()", "x.toReversed()", "x.with(0, 1)", "x.with(0, 1n)", "x.fill(1)", "x.fill(1n)", "x.set(y)", "x.slice()", "x.subarray(1).copyWithin(1, 0)", "new x.constructor(y)", "Uint8Array.from(x)", "x.sort((a, b) => 0)", "x.toSorted()", "x.join()", "x.toBase64()", "x.toHex()", "Uint8Array.fromBase64(x)", "Uint8Array.fromHex(x)", "x.setFromBase64(y)", "x.buffer.slice()", "x.buffer.resize(1)", "x.buffer.transfer()",
        "Object.keys(x)", "Object.values(x)", "Object.entries(x)", "Reflect.ownKeys(x)", "Object.getOwnPropertyNames(x)", "Object.getOwnPropertyDescriptors(x)", "Object.defineProperties({}, x)", "Object.create(null, x)", "Object.freeze(x)", "Object.isFrozen(x)", "Object.seal(x)", "Object.assign({}, x)", "Object.assign(x, y)", "({ ...x })", "[...x]", "(({ a, ...rest }) => rest)(x)", "(() => { for (const k in x) return k; })()", "x.missing", "x instanceof Array", "Object.setPrototypeOf({}, x)", "JSON.stringify(x)", "JSON.rawJSON(x)", "Math.max.apply(null, x)",
        "new Intl.NumberFormat('fr').format(x)", "new Intl.Collator('fr').compare(x, y)", "new Intl.Segmenter('fr', { granularity: 'word' }).segment(x).containing(1)", "Temporal.Instant.from(x)",
        "new Intl.ListFormat('en').format(x)", "new Intl.ListFormat('en').formatToParts(x)", "(() => { const wrap = new ShadowRealm().evaluate('f => f'); let f = () => { throw new Error(x); }; for (let i = 0; i < 100; i++) f = wrap(f); f(); })()",
        "'a'.replace('a', x)", "'a'.replace(/(?<n>a)/, x)", "'a'.replace(/(?<n>a)/, '$<'.repeat(x.length))", "'a'.replace('a', '$$'.repeat(x.length))", "x % 7n", "y / x",
        "new RegExp(x)", "new RegExp('(?<' + x + '>a)')", "new RegExp('(?<a>a)\\\\k<' + x + '>')", "new RegExp('a{' + x + '}')", "new RegExp('\\\\u{' + x + '}', 'u')", "new RegExp('\\\\p{' + x + '}', 'u')",
        "parseInt(x, 36)", "JSON.parse(x)", "eval(x)", "eval('var ' + x)", "eval('class A { #' + x + ' }')", "eval('`' + x + '`')", "eval('/' + x + '/')", "eval('/*' + x + '*/')", "x.toString(2)", "x.sort()", "x.toSorted()",
        "new Intl.Segmenter('th', { granularity: 'word' }).segment('\\u0E01'.repeat(x.length)).containing(1)", "new Intl.Segmenter('zh', { granularity: 'word' }).segment('\\u6F22'.repeat(x.length)).containing(1)", "new Intl.Segmenter('en').segment('a' + '\\u0301'.repeat(x.length)).containing(1)", "new Intl.Segmenter('en', { granularity: 'sentence' }).segment(x).containing(1)",
        "Intl.getCanonicalLocales('en' + '-abcde'.repeat(x.length / 8))", "Intl.getCanonicalLocales('en-x' + '-a'.repeat(x.length / 2))", "new Intl.Locale('en', { variants: 'abcde-'.repeat(x.length / 8) + 'abcdf' })", "Temporal.PlainDate.from('2020-01-01' + '[a=b]'.repeat(x.length / 8))", "Temporal.Duration.from('P' + x + 'D')",
        "x * y", "x * x", "x ** 2n", "x ** 3n", "3n ** BigInt(x.length)", "Iterator.from([x, y]).join()", "String.raw({ raw: [x, y] })", "[x, y].toLocaleString()", "x.replace('1', y)", "x.replaceAll('1', '2')", "JSON.stringify([x, y])", "eval('\\'' + x + '\\'')",
        "new Intl.NumberFormat('en').formatToParts(x)", "new Intl.NumberFormat('en').formatRangeToParts(x, y)", "Array.prototype.fill.call({ length: 2 ** 31 }, x)", "new Set(x)", "new Map(Object.entries(x))",
        "x('isNaN,'.repeat(20000) + '1')", "x('typeof missing,'.repeat(20000) + '1')", "x('keep=1,'.repeat(20000) + '1')", "x('delete missing,'.repeat(20000) + '1')", "x('var ' + y.replaceAll('#', '').replaceAll(';', ',') + 'z')",
        "eval('{ let v = 1; (() => v); ' + '{ let w = 1; (() => w); '.repeat(1000) + 'v = 1;'.repeat(20000) + '}'.repeat(1001))",
        "new (eval('(class { ' + x + ' })'))", "eval('(class { ' + x.replaceAll('#', 'static #') + ' })')", "new (eval('(class { ' + x.replaceAll(';', '() { }') + ' })'))", "eval('(class { ' + x.replaceAll('#', 'static #').replaceAll(';', '() { }') + ' })')",
        "new (eval('(class { ' + x.replaceAll('#', 'get #').replaceAll(';', '() { }') + x.replaceAll('#', 'set #').replaceAll(';', '(v) { }') + ' })'))", "new (eval('(class { ' + x + ' r = [' + x.replaceAll('#', 'this.#').replaceAll(';', ',') + ']; })'))", "eval('(class { ' + x + ' static has(o) { return [' + x.replaceAll(';', ' in o,') + ']; } })').has({})",
        "eval(x + 'n')", "eval('({' + x + 'n: 1})')", "eval('(class { ' + x + 'n() { } })')", "new Function('({ ' + x + 'n: value }) => value')",
    ];

    // The operations that an operation is combined with
    private static readonly string[] LimitsStatements =
    [
        "{0};",
        "keep.push({0});",
        "for (let i = 0; i < 50; i++) {0};",
        "for (let i = 0; i < 1000; i++) keep.push({0});",
        "for (;;) keep = [{0}];",
        "v[2] = {0};",
        "Promise.resolve().then(() => {0});",
        "keep.push([1, 2, 3].map(() => {0}));",

        // Without loop nor call, only the operation can check the limits ({1} is the operation in a string literal)
        "eval((({1}) + ',').repeat(20000) + '1');",
    ];

    private static IEnumerable<(string Name, byte[] Data)> GetLimitsSeeds()
    {
        // Each operation in a loop, on large values
        for (var i = 0; i < LimitsOperations.Length; i++)
        {
            yield return ("limits-operation-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i % LimitsValues.Length), 20, (byte)(i * 7 % LimitsValues.Length), 18, 3, (byte)i, 0b0001]);
        }

        // Several operations on each value
        for (var value = 0; value < LimitsValues.Length; value++)
        {
            for (var i = value % 2 * 8; i < LimitsOperations.Length; i += 16)
            {
                yield return ($"limits-value-{value.ToString(CultureInfo.InvariantCulture)}-{i.ToString(CultureInfo.InvariantCulture)}", [(byte)value, 16, (byte)((value + i) % LimitsValues.Length), 16, .. Enumerable.Range(i, 8).SelectMany(operation => new[] { (byte)1, (byte)operation, (byte)0b0001 })]);
            }
        }

        // Each operation in an expression without loop
        for (var i = 0; i < LimitsOperations.Length; i++)
        {
            yield return ("limits-straight-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i * 5 % LimitsValues.Length), 18, (byte)(i * 11 % LimitsValues.Length), 16, (byte)(LimitsStatements.Length - 1), (byte)i, 0b0001]);
        }

        // The products and the powers of BigInt values, below and above the size that is split
        foreach (var size in (byte[])[16, 19, 21])
        {
            foreach (var operation in (string[])["x * y", "x * x", "x ** 2n", "x ** 3n"])
            {
                yield return ($"limits-straight-bigint-{size.ToString(CultureInfo.InvariantCulture)}-{Array.IndexOf(LimitsOperations, operation).ToString(CultureInfo.InvariantCulture)}", [22, size, 22, size, (byte)(LimitsStatements.Length - 1), (byte)Array.IndexOf(LimitsOperations, operation), 0b0001]);
            }
        }

        // The repeated walks of prototype chains of 16 to 1,024 objects
        foreach (var size in (byte[])[8, 12, 14])
        {
            foreach (var operation in (string[])["x in y", "y[x]", "(y[x] = 1)"])
            {
                var chain = (byte)Array.FindIndex(LimitsValues, value => value.Contains("Object.create(p)", StringComparison.Ordinal));
                yield return ($"limits-straight-chain-{size.ToString(CultureInfo.InvariantCulture)}-{Array.IndexOf(LimitsOperations, operation).ToString(CultureInfo.InvariantCulture)}", [0, 1, chain, size, (byte)(LimitsStatements.Length - 1), (byte)Array.IndexOf(LimitsOperations, operation), 0b0001]);
            }
        }

        // The digits of the literals
        for (var i = 1; i <= 4; i++)
        {
            yield return ("limits-bigint-literal-" + i.ToString(CultureInfo.InvariantCulture), [2, 20, 0, 0, 0, (byte)(LimitsOperations.Length - i), 0b0001]);
        }

        // The operations on the nested environments and on the private members, for values of several sizes
        foreach (var size in (byte[])[8, 16, 21])
        {
            for (var i = LimitsOperations.Length - 17; i < LimitsOperations.Length - 4; i++)
            {
                var value = (byte)(LimitsOperations[i].StartsWith("x(", StringComparison.Ordinal) ? LimitsValues.Length - 2 : LimitsValues.Length - 1);
                yield return ($"limits-scopes-{size.ToString(CultureInfo.InvariantCulture)}-{i.ToString(CultureInfo.InvariantCulture)}", [value, size, (byte)(LimitsValues.Length - 1), size, 0, (byte)i, 0b0001]);
            }
        }

        yield return ("limits-chain", [0, 20, 1, 20, 5, 0, 0b0001, 5, 8, 0b1001, 5, 8, 0b1001, 4, 4, 0b0010, 6, 1, 0b0001, 7, 3, 0b0110]);
    }

    // The bytes: the two values (kind, logarithm of the size), then the statements (statement, operation, operands)
    [FuzzTarget("javascript-limits", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetLimitsSeeds))]
    internal static void Limits(ReadOnlySpan<byte> data)
    {
        var code = GenerateLimitsScript(data);
        var elapsed = RunLimits(code);
        if (elapsed >= LimitsMaxElapsed)
        {
            // The time also has the pauses of the thread on a loaded machine: a script that ignores its timeout is slow each time
            elapsed = RunLimits(code);
        }

        FuzzAssert.True(elapsed < LimitsMaxElapsed, $"The script ran for {elapsed} with a timeout of {LimitsTimeout}: {code}");
    }

    /// <summary>Runs a script, then its jobs, and returns the time of the longest of the two.</summary>
    private static TimeSpan RunLimits(string code)
    {
        using var engine = new JsEngine(new JsEngineOptions
        {
            Timeout = LimitsTimeout,
            MemoryLimit = LimitsMemoryLimit,
            RegExpTimeout = LimitsTimeout,
            TimeZone = "UTC",

            MaxBigIntBitLength = 1 << 22,
        });
        var realm = engine.CreateRealm();
        var scriptElapsed = MeasureLimits(() => realm.Execute(code, "limits.js"), code);

        // The limits of the options apply to each job: the ones of a scope apply to all of them
        var jobsElapsed = MeasureLimits(
            () =>
            {
                using var scope = engine.EnterExecutionScope(new JsExecutionLimits { Timeout = LimitsTimeout, MemoryLimit = LimitsMemoryLimit });
                engine.RunJobs();
            },
            code);
        return scriptElapsed > jobsElapsed ? scriptElapsed : jobsElapsed;
    }

    private static TimeSpan MeasureLimits(Action action, string code)
    {
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var start = Stopwatch.GetTimestamp();
        Run(action);
        var elapsed = Stopwatch.GetElapsedTime(start);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        FuzzAssert.True(allocated < LimitsMaxAllocated, $"The script allocated {allocated} bytes with a limit of {LimitsMemoryLimit} bytes: {code}");
        return elapsed;
    }

    private static string GenerateLimitsScript(ReadOnlySpan<byte> data)
    {
        var builder = new StringBuilder("let keep = [];\nconst create = [");
        for (var i = 0; i < 2; i++)
        {
            var value = FuzzReader.Pick(LimitsValues, FuzzReader.ReadByte(ref data));
            var size = 1 << (FuzzReader.ReadByte(ref data) % 23);
            builder.Append(CultureInfo.InvariantCulture, $"[n => {value}, {size}], ");
        }

        builder.Append("];\nconst v = [];\nfor (const [f, n] of create) { try { v.push(f(n)); } catch { v.push('a'); } }\nv.push(1);\n");
        for (var i = 0; i < 8 && !data.IsEmpty; i++)
        {
            var statement = FuzzReader.Pick(LimitsStatements, FuzzReader.ReadByte(ref data));
            var operation = FuzzReader.Pick(LimitsOperations, FuzzReader.ReadByte(ref data));
            var operands = FuzzReader.ReadByte(ref data);
            builder.Append("try { ((x, y) => { ");
            var literal = "'(" + operation.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal) + ")'";
            builder.Append(statement.Replace("{0}", "(" + operation + ")", StringComparison.Ordinal).Replace("{1}", literal, StringComparison.Ordinal));
            builder.Append(CultureInfo.InvariantCulture, $" }})(v[{(operands >> 2) % 3}], v[{(operands & 3) % 3}]); }} catch {{ }}\n");
        }

        return builder.ToString();
    }
}
