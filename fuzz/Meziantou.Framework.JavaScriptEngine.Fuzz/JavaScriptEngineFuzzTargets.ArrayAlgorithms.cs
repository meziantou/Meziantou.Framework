using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The methods of the arrays give the results of the general algorithms of the specification: the same operations run on an
/// array (dense elements, holes, sparse elements, accessors, read-only elements), whose methods have shortcuts, and on a
/// proxy of another array, which uses the general algorithms. The errors and the calls of the accessors are the same too.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const string ArrayAlgorithmsScript = """
        (() => {
          "use strict";
          const log = [[], []];
          const arrays = [[], []];
          const targets = [arrays[0], new Proxy(arrays[1], {})];
          let position = 0;
          const next = () => bytes[position++] ?? 0;

          // Mostly small indices, and some indices far enough for the elements to be sparse
          const nextIndex = () => { const b = next(); return b < 160 ? b % 40 : b < 230 ? b * 4 : 3000 + b; };
          const nextValue = () => { const b = next(); return [b, "s" + b, undefined, NaN, null, -0][b % 6]; };

          // The assignment of the length, for the array behind the proxy: one deletion at a time, from the end
          const setLength = (array, length) => {
            const isWritable = Object.getOwnPropertyDescriptor(array, "length").writable;
            for (let i = array.length - 1; isWritable && i >= length; i--) {
              if (!Reflect.deleteProperty(array, i)) {
                array.length = i + 1;
                throw new TypeError();
              }
            }

            array.length = length;
          };

          const describe = array => array.length + ":" + Reflect.ownKeys(array).map(key => {
            const d = Object.getOwnPropertyDescriptor(array, key);
            return String(key) + "=" + (d.get ? "get" : typeof d.value + (Object.is(d.value, -0) ? "-0" : String(d.value))) + (d.writable ? "w" : "") + (d.enumerable ? "e" : "") + (d.configurable ? "c" : "");
          }).join();
          const format = result => Array.isArray(result) ? describe(result) : typeof result + (Object.is(result, -0) ? "-0" : String(result));

          const run = operation => {
            const results = targets.map((target, i) => {
              try { return format(operation(target, i)); } catch (e) { return e.name; }
            });
            if (results[0] !== results[1]) return results.join(" / ");
            if (describe(arrays[0]) !== describe(arrays[1])) return describe(arrays[0]) + " / " + describe(arrays[1]);
            if (log[0].join() !== log[1].join()) return "log " + log[0].join() + " / " + log[1].join();
          };

          const A = Array.prototype;
          for (let count = 0; count < 60 && position < bytes.length; count++) {
            const code = next() % 24;
            const x = nextIndex(), y = nextIndex(), value = nextValue();
            let operation;
            switch (code) {
              case 0: operation = t => { t[x] = value; }; break;
              case 1: operation = t => { for (let i = 0; i < y % 50; i++) t[x + i] = value; }; break;
              case 2: operation = t => { delete t[x]; }; break;
              case 3: operation = t => { for (let i = x; i < x + y; i += 1 + (y % 3)) delete t[i]; }; break;
              case 4: operation = (t, i) => { i === 0 ? t.length = y : setLength(arrays[1], y); }; break;
              case 5: operation = (t, i) => { const length = Math.max(t.length - 1 - (y % 3), 0); i === 0 ? t.length = length : setLength(arrays[1], length); }; break;
              case 6: operation = t => A.reverse.call(t).length; break;
              case 7: operation = t => A.splice.call(t, x, y); break;
              case 8: operation = t => A.splice.call(t, x, y % 5, value, x, value); break;
              case 9: operation = t => A.shift.call(t); break;
              case 10: operation = t => A.unshift.call(t, value, y); break;
              case 11: operation = t => A.pop.call(t); break;
              case 12: operation = t => A.push.call(t, value, x); break;
              case 13: operation = t => A.copyWithin.call(t, x, y, y + (value === null ? 1000 : 20)).length; break;
              case 14: operation = t => A.fill.call(t, value, x, y).length; break;
              case 15: operation = t => A.indexOf.call(t, value, x); break;
              case 16: operation = t => A.lastIndexOf.call(t, value, -x); break;
              case 17: operation = t => A.includes.call(t, value, x); break;
              case 18: operation = t => A.reduceRight.call(t, (a, v, k) => a + k + v, ""); break;
              case 19: operation = t => A.join.call(t); break;
              case 20:
                // An accessor, which may change the array while a method runs
                operation = (t, i) => {
                  Object.defineProperty(t, x, {
                    get() {
                      log[i].push("get" + x);
                      if (y % 4 === 0) t[y] = "added";
                      if (y % 4 === 1) delete t[y];
                      return value;
                    },
                    set(v) { log[i].push("set" + x + String(v)); },
                    enumerable: true, configurable: y % 5 !== 0,
                  });
                };
                break;
              case 21: operation = t => { Object.defineProperty(t, x, { value, writable: y % 2 === 0, enumerable: y % 3 !== 0, configurable: y % 7 !== 0 }); }; break;
              case 22: operation = (t, i) => { if (y % 4 === 0) Object.setPrototypeOf(t, Object.create(A, { [x]: { get() { log[i].push("proto"); return value; }, set(v) { log[i].push("setproto"); } } })); }; break;
              default: operation = t => {
                if (y % 16 === 0) Object.preventExtensions(t);
                if (y % 16 === 1) Object.defineProperty(t, "length", { writable: false });
              };
            }

            const failure = run(operation);
            if (failure) return "operation " + count + " (" + code + ", " + x + ", " + y + ", " + String(value) + "): " + failure;
          }

          return "ok";
        })()
        """;

    // Each operation is 4 bytes: its code, two indices and a value
    [FuzzTarget("javascript-array-algorithms")]
    [FuzzSeedSource(nameof(GetArrayAlgorithmsSeeds))]
    internal static void ArrayAlgorithms(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var outcome = RunScript(realm =>
        {
            using (realm.Engine.Enter())
            {
                realm.GlobalObject.SetProperty("bytes", JsValue.FromObject(realm.CreateArray(Array.ConvertAll(bytes, value => JsValue.FromNumber(value)))));
            }

            return realm.Evaluate(ArrayAlgorithmsScript);
        });

        // The general algorithms can exceed the limits of the engine
        if (outcome.Kind is ScriptOutcomeKind.Terminated)
            return;

        FuzzAssert.Equal("String:ok", outcome.Text, "A method of an array does not give the result of the general algorithm");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArrayAlgorithmsSeeds()
    {
        // Elements with holes, then each method
        byte[] holes = [1, 0, 49, 6, 3, 3, 30, 0, 0, 170, 0, 0];
        byte[] accessor = [20, 7, 1, 1];
        byte[] sparse = [0, 240, 0, 0, 0, 250, 0, 1];
        byte[] readOnly = [21, 9, 7, 0];
        for (byte code = 0; code < 24; code++)
        {
            byte[] operation = [code, 4, 8, 6, code, 0, 0, 1];
            yield return ($"holes-{code}", [.. holes, .. operation]);
            yield return ($"accessor-{code}", [.. holes, .. accessor, .. operation]);
            yield return ($"sparse-{code}", [.. holes, .. sparse, .. operation]);
            yield return ($"read-only-{code}", [.. holes, .. sparse, .. readOnly, .. operation]);
        }
    }
}
