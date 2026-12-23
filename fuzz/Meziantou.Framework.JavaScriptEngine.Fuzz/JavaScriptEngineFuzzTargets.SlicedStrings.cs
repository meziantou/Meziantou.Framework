using System.Globalization;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The strings that share the characters of another string (<see cref="JsString.Slice"/>) give the same results as the flat
/// strings of the same characters: the operations of an input run on both, and their results are compared.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    // Each operation is a byte that selects a function, followed by the byte of its argument n (scaled to the length of the
    // string for the positions). "flat" is the identity for the sliced strings, and copies the characters for the flat ones
    private const string SlicedStringsScript =
        """
        (function (flat, text, pattern, flags, operations) {
            const log = [];
            let s = flat(text), previous = flat(text), re;
            try { re = new RegExp(pattern, flags); } catch { re = /b+/g; }
            const at = n => Math.floor(s.length * n / 255);
            const functions = [
                n => { previous = s; s = flat(s.slice(n % 16)); },
                n => { previous = s; s = flat(s.slice(0, -(n % 16) - 1)); },
                n => { previous = s; s = flat(s.substring(at(n >> 4), at(255 - (n & 15)))); },
                n => { previous = s; s = flat(s.substr(n, s.length - 2 * n)); },
                n => { previous = s; s = flat(s.trim()); },
                n => { previous = s; s = flat(s + previous.slice(0, n)); },
                n => { previous = s; s = flat(previous.slice(0, n) + s); },
                n => { previous = s; s = flat(`${n}${s}${previous.slice(n)}`); },
                n => { const t = s; s = previous; previous = t; },
                n => [s.charAt(at(n)), s.charCodeAt(at(n)), s.codePointAt(at(n)), s.at(-n), s[at(n)], s[s.length], s[s.length - 1]],
                n => { const v = s.slice(at(n), at(n) + 5); return [s.indexOf(v), s.lastIndexOf(v), s.includes(v), s.indexOf(v, at(n) + 1), s.lastIndexOf(v, at(n) - 1), s.startsWith(v, at(n)), s.endsWith(v)]; },
                n => [s === previous, s < previous, s.slice(n) === previous.slice(n), Object.is(s, previous), s.localeCompare(previous)],
                n => { const m = new Map([[s, 1], [previous, 2]]); return [m.size, m.get(s), m.has(s.slice(n)), ({ [s]: n })[s]]; },
                n => { re.lastIndex = at(n); const m = re.exec(s); return [m, m?.index, m?.input === s, re.lastIndex]; },
                n => { re.lastIndex = at(n); return [re.test(s), re.lastIndex, RegExp.lastMatch, RegExp.leftContext, RegExp.rightContext, RegExp.$1, RegExp.input === s]; },
                n => { re.lastIndex = 0; return [s.match(re), s.search(re)]; },
                n => { re.lastIndex = 0; return [s.replace(re, "<$&$1$`>".slice(0, n % 8)), s.replace(re, (...a) => a.length + a[0]), s.split(re, n)]; },
                n => re.global ? [...s.matchAll(re)].map(m => [m.index, m[0]]) : null,
                n => [s.toUpperCase(), s.split("b", n), s.replaceAll("a", "-"), s.padEnd(s.length + n, "xy"), [...s].length, s.isWellFormed()],
                n => [parseInt(s), Number(s), JSON.stringify(s), encodeURI(s.toWellFormed())],
            ];
            for (let i = 0; i + 1 < operations.length; i += 2) {
                const index = operations.charCodeAt(i) % functions.length;
                log.push([index, functions[index](operations.charCodeAt(i + 1)), s.length]);
                if (s.length > 5000) s = flat(s.slice(-2000));
            }
            log.push(s, previous);
            return JSON.stringify(log);
        })
        """;

    private static readonly int[] SlicedStringsRepeatCounts = [1, 40, 150, 300, 600];

    // The flags, the number of copies of the text, then the text, the pattern and the operations
    [FuzzTarget("javascript-sliced-strings", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetSlicedStringsSeeds))]
    [FuzzDictionary(nameof(RegExpTokens))]
    internal static void SlicedStrings(ReadOnlySpan<byte> data)
    {
        var flagBits = FuzzReader.ReadByte(ref data);
        var flags = string.Concat(RegExpFlagBits.Where((_, i) => (flagBits & (1 << i)) != 0)) + ((flagBits & 0x40) != 0 ? "u" : "");
        var count = FuzzReader.Pick(SlicedStringsRepeatCounts, FuzzReader.ReadByte(ref data));
        var part = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var pattern = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var text = string.Concat(Enumerable.Repeat(part, count));
        if (text.Length > 4000)
        {
            text = text[..4000];
        }

        // Each operation can take a time proportional to the length of the string
        var operations = string.Create(Math.Min(data.Length, 60), data, static (span, bytes) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                span[i] = (char)bytes[i];
            }
        });

        // The limits stop the two runs at different points (a flat string allocates more): their results are not comparable then
        var sliced = RunSlicedStrings(text, pattern, flags, operations, isFlat: false);
        var flat = RunSlicedStrings(text, pattern, flags, operations, isFlat: true);
        if (sliced is not null && flat is not null)
        {
            FuzzAssert.Equal(flat, sliced, "The operations on a sliced string do not give the results of a flat string");
        }
    }

    /// <summary>Runs the operations; returns null when a limit stopped them. The script throws no error: an uncaught one is a failure.</summary>
    private static string? RunSlicedStrings(string text, string pattern, string flags, string operations, bool isFlat)
    {
        using var engine = CreateEngine(loader: null);
        var realm = engine.CreateRealm();
        using (engine.Enter())
        {
            var flat = realm.CreateFunction("flat", 1, (_, arguments) =>
            {
                if (!isFlat)
                    return arguments[0];

                return JsValue.FromJsString(JsString.Create(new string(arguments[0].AsString().AsSpan())));
            });

            try
            {
                var function = realm.Execute(SlicedStringsScript);
                return engine.Call(function, JsValue.Undefined, flat, text, pattern, flags, operations).AsString();
            }
            catch (JsTerminationException)
            {
                return null;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetSlicedStringsSeeds()
    {
        (string Part, string Pattern)[] values =
        [
            ("abcd", "^\\w{4}"), ("abcd", "(b)c(?=d)"), ("ab", "(?<=a)b$"), ("a b ", "\\b"), (" ab\n", "^(a)|(b)$"), ("\uD83D\uDE00", "."), ("ab", "(?<!a)b|(a)b\\1"), ("12", "\\d+"), ("", ""),
        ];
        byte[][] operations =
        [
            [0, 4, 13, 0, 0, 4, 13, 0, 0, 1, 14, 0, 10, 100],
            [1, 3, 15, 0, 16, 7, 17, 0, 18, 9, 19, 0],
            [2, 0x11, 9, 255, 11, 1, 12, 1, 13, 128, 14, 128],
            [3, 7, 4, 0, 5, 30, 9, 100, 6, 30, 10, 50, 7, 3, 8, 0, 12, 0, 16, 5],
            [0, 1, 8, 0, 0, 1, 11, 0, 12, 0, 5, 200, 0, 1, 13, 255, 15, 0],
        ];
        for (var i = 0; i < values.Length; i++)
        {
            for (var j = 0; j < operations.Length; j++)
            {
                // No flag, "g", "y", "gu" and "gm"
                var flags = new byte[] { 0, 2, 0x20, 0x42, 0x0A }[(i + j) % 5];
                yield return (string.Create(CultureInfo.InvariantCulture, $"{i}-{j}"), [flags, (byte)(1 + (j % 4)), .. FuzzText.Encode(values[i].Part), Separator, .. FuzzText.Encode(values[i].Pattern), Separator, .. operations[j]]);
            }
        }
    }
}
