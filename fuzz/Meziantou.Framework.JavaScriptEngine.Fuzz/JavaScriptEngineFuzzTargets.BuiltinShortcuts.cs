using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The shortcuts of the builtins give the results of their general algorithms: <c>replaceAll</c> with a constant
/// replacement and with a function that returns it, <c>apply</c> and a call with a spread argument, <c>instanceof</c> and
/// a call of <c>Function.prototype[Symbol.hasInstance]</c>, <c>fill</c> of an array and of a proxy of the array.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const string BuiltinShortcutsScript = """
        (() => {
          // replaceAll: a function and a replacement with a $ use the general algorithm
          const text = input.repeat(repeat);
          const actual = text.replaceAll(search, replacement);
          if (!replacement.includes("$")) {
            if (actual !== text.replaceAll(search, () => replacement)) return "replaceAll(function)";
            if (search !== "" && actual !== text.split(search).join(replacement)) return "split and join";
          }

          // apply: the list is the code units of the input, and the callees keep their arguments
          const items = input.split("").slice(0, 20);
          const expected = items.join("|") + items.length;
          const log = [];
          const getters = { get length() { log.push("length"); return items.length; } };
          items.forEach((item, i) => Object.defineProperty(getters, i, { get() { log.push(i); return item; } }));
          const format = list => Array.from(list).join("|") + list.length;
          const callees = [function () { return arguments; }, function () { "use strict"; return arguments; }, (...rest) => rest, Array.of, function* () { yield* arguments; }, async function () { return arguments; }];
          for (const callee of callees) {
            const proxy = new Proxy(callee, { apply: (target, thisArg, list) => Array.isArray(list) ? target(...list) : "not an array" });
            const kept = [
              callee(...items), callee.apply(null, items), Reflect.apply(callee, null, items),
              callee.apply(null, getters), Reflect.apply(callee, null, getters),
              callee.bind(null).apply(null, items), proxy.apply(null, items), Reflect.apply(proxy, null, items),
            ];
            callee.apply(null, [search, replacement]);
            if (kept[0] instanceof Promise) continue;
            for (let i = 0; i < kept.length; i++) {
              const list = typeof kept[i].next === "function" ? [...kept[i]] : kept[i];
              if (format(list) !== expected) return "apply " + callees.indexOf(callee) + "." + i + ": " + format(list);
            }
          }

          const order = ["length", ...items.keys()].join();
          if (log.join() !== Array(callees.length * 2).fill(order).join()) return "order of the reads: " + log.join();

          // instanceof: the code units of the search string choose the classes of a chain
          const hasInstance = Function.prototype[Symbol.hasInstance];
          const classes = [class {}];
          for (const c of search.slice(0, 10)) {
            const parent = classes[c.charCodeAt(0) % classes.length];
            classes.push(class extends parent {});
          }

          const invalid = function () {};
          invalid.prototype = 1;
          const targets = [...classes, invalid, Object, classes.at(-1).bind(null), new Proxy(classes.at(-1), {}), () => {}];
          const values = [...classes.map(c => new c()), 1, "", null, {}, Object.create(null), new Proxy(new (classes.at(-1))(), {})];
          const run = callback => { try { return callback(); } catch (e) { return e.name + ": " + e.message; } };
          for (const target of targets) {
            for (const value of values) {
              const result = run(() => value instanceof target);
              if (result !== run(() => hasInstance.call(target, value))) return "instanceof " + targets.indexOf(target) + "." + values.indexOf(value) + ": " + result;
            }
          }

          // fill: an array (its kinds of elements and its holes come from the input) and a proxy, which uses the general algorithm
          const create = () => {
            const array = [];
            items.forEach((item, i) => {
              switch (item.charCodeAt(0) & 3) {
                case 0: array[i] = i; break;
                case 1: array[i] = item; break;
                case 2: array.length = i + 1; break;
                default: array[i] = undefined; break;
              }
            });
            array.length += search.length % 50;
            return array;
          };
          const describe = array => array.length + ":" + Object.keys(array).map(key => key + "=" + typeof array[key] + String(array[key])).join();
          for (const value of [1, NaN, null, undefined, replacement]) {
            for (const [start, end] of [[0, undefined], [search.length % 7, undefined], [replacement.length % 11, -(search.length % 5)]]) {
              const filled = create();
              const general = create();
              filled.fill(value, start, end);
              Array.prototype.fill.call(new Proxy(general, {}), value, start, end);
              for (const array of [filled, general]) { array.push(value, "end"); delete array[1]; }
              if (describe(filled) !== describe(general)) return "fill(" + String(value) + ", " + start + ", " + end + "): " + describe(filled);
            }
          }

          return "ok";
        })()
        """;

    private static string[] BuiltinShortcutsTokens => ["\0", "$", "$$", "$&", "a", "aa", "ab", "<", "&lt;", " ", "\u00AD", "\u0301", "\uD83D", "\uDE00", "\uD83D\uDE00"];

    // The number of copies of the input: the last one gives results over the size limit of the shortcut of replaceAll
    private static readonly int[] BuiltinShortcutsRepeatCounts = [1, 2, 100, 5000];

    // The first byte chooses the number of copies of the input, then the input, the search string and the replacement
    [FuzzTarget("javascript-builtin-shortcuts")]
    [FuzzSeedSource(nameof(GetBuiltinShortcutsSeeds))]
    [FuzzDictionary(nameof(BuiltinShortcutsTokens))]
    internal static void BuiltinShortcuts(ReadOnlySpan<byte> data)
    {
        var repeat = FuzzReader.Pick(BuiltinShortcutsRepeatCounts, FuzzReader.ReadByte(ref data));
        var input = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var search = FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));
        var replacement = FuzzText.Decode(data);

        var outcome = RunScript(realm =>
        {
            using (realm.Engine.Enter())
            {
                realm.GlobalObject.SetProperty("repeat", JsValue.FromNumber(repeat));
                realm.GlobalObject.SetProperty("input", JsValue.FromString(input));
                realm.GlobalObject.SetProperty("search", JsValue.FromString(search));
                realm.GlobalObject.SetProperty("replacement", JsValue.FromString(replacement));
            }

            return realm.Evaluate(BuiltinShortcutsScript);
        });

        // A large input can exceed the limits of the engine
        if (outcome.Kind is ScriptOutcomeKind.Terminated)
            return;

        FuzzAssert.Equal("String:ok", outcome.Text, "A shortcut of a builtin does not give the result of the general algorithm");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetBuiltinShortcutsSeeds()
    {
        (string Input, string Search, string Replacement)[] values =
        [
            ("", "a", "b"), ("", "", "b"), ("abc", "", "-"), ("abcabc", "b", "xyz"), ("abcabc", "bc", ""), ("aaaaa", "aa", "b"), ("abc", "z", "y"), ("abc", "abc", ""),
            ("a\uD83D\uDE00b", "\uD83D", "x"), ("e\u0301e", "e", "\u00E9"), ("a.b.c", ".", "$&$$"), ("12345678", "4", "-"), ("123456789", "9", "--"), ("<a href='x'>&</a>", "<", "&lt;"), ("a\u00ADb", "ab", "c"),
        ];
        for (var i = 0; i < values.Length; i++)
        {
            for (var repeat = 0; repeat < BuiltinShortcutsRepeatCounts.Length; repeat++)
            {
                var (input, search, replacement) = values[i];
                yield return ($"{i}-{repeat}", [(byte)repeat, .. FuzzText.Encode(input), Separator, .. FuzzText.Encode(search), Separator, .. FuzzText.Encode(replacement)]);
            }
        }
    }
}
