using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

/// <summary>
/// The built-in functions return their errors to the call instructions, and throw them as .NET exceptions to the other callers,
/// such as a proxy of the function, which is not observable: a call of a function and of its proxy give the same result or the
/// same error (message and stack), and run the conversions of the arguments the same number of times.
/// </summary>
public static partial class JavaScriptEngineFuzzTargets
{
    private const int BuiltinErrorsOperationCount = 16;

    // Each group of three bytes is a call: the function, how it is called, and the arguments
    private const string BuiltinErrorsScript = """
        (() => {
          let conversions = 0;
          const counted = value => ({ toString() { conversions++; return value; } });
          const identity = value => value;
          const functions = [
            JSON.parse, JSON.rawJSON, decodeURI, decodeURIComponent, encodeURI, encodeURIComponent, BigInt, RegExp, Array, Symbol, Map, Set, WeakSet,
            Number.prototype.toFixed, Number.prototype.toString, Number.prototype.toPrecision, BigInt.prototype.toString, Date.prototype.toISOString,
            Array.prototype.reduce, Array.prototype.with, Object.defineProperty, Object.create, Object.setPrototypeOf, Symbol.keyFor,
            String.prototype.normalize, String.prototype.replaceAll, String.fromCodePoint, RegExp.prototype.compile, Function.prototype.bind, Reflect.construct,
          ];
          const values = [
            input, counted(input), -1, 101, 1.5, 2, NaN, 1n, null, undefined, "g", "x", {}, Object.freeze({}), [], [1], [[1, 2]], (a, b) => a, () => { throw new URIError("callback"); },
            new Date(NaN), new Date(0), /a/, Symbol.iterator, Array, { get value() { throw new URIError("getter"); } }, { value: 1 },
          ];
          const calls = [
            (f, t, a, b) => f(a, b),
            (f, t, a, b) => new f(a, b),
            (f, t, a, b) => f(...[a, b]),
            (f, t, a, b) => new f(...[a, b]),
            (f, t, a, b) => Reflect.apply(f, t, [a, b]),
            (f, t, a, b) => Reflect.construct(f, [a, b]),
            (f, t, a, b) => Function.prototype.call.call(f, t, a, b),
            (f, t, a, b) => Function.prototype.bind.call(f, t, a)(b),
            (f, t, a, b) => { "use strict"; return Function.prototype.apply.call(f, t, [a, b]); },
            (f, t, a, b) => identity([identity(1), Function.prototype.call.call(f, t, a, b), identity(2)]),
            (f, t, a, b) => { let n = 1; for (let i = 0; i < 3; i++) { try { n += i; f(a, b); n += 10; } catch { n += 100; continue; } finally { n *= 2; } } return n; },
            (f, t, a, b) => { let n = 0; try { try { n++; identity(f(a, b)); } finally { n += 2; } } catch (e) { e.message += n; throw e; } },
            (f, t, a, b) => { const inner = () => Function.prototype.call.call(f, t, a, b); return [inner(), 1]; },
            (f, t, a, b) => { function* g() { try { yield f(a, b); } catch (e) { yield e.message; } } return [...g()].length; },
            (f, t, a, b) => { class C { constructor() { this.x = f(a, b); } } return typeof new C().x; },
            (f, t, a, b) => { class C extends f { constructor() { super(a, b); } } return typeof new C(); },
          ];
          const format = v => typeof v === "function" ? "function " + v.name : typeof v === "object" && v !== null ? Object.prototype.toString.call(v) + Object.keys(v).join("+") : typeof v + String(v);
          const run = (f, call, t, a, b) => {
            conversions = 0;
            let result;
            try {
              result = format(calls[call](f, t, a, b));
            } catch (e) {
              result = e.name + ": " + e.message + "\n" + e.stack;
            }

            return result + "\n" + conversions;
          };
          const log = [];
          for (let i = 0; i + 2 < operationBytes.length; i += 3) {
            const f = functions[operationBytes[i] % functions.length];
            const call = operationBytes[i + 1] % calls.length;
            const n = operationBytes[i + 2];
            const operands = [values[(n + operationBytes[i + 1]) % values.length], values[n % values.length], values[(n >> 3) % values.length]];
            // One call site: the stacks have the position of the calls
            const [returned, thrown] = [f, new Proxy(f, {})].map(target => run(target, call, ...operands));
            if (returned !== thrown) return "failed: " + f.name + " " + call + "\n" + returned + "\n--- through a proxy ---\n" + thrown;
            log.push(returned);
          }

          return log.join("\n");
        })()
        """;

    // The text of the errors: the first byte is the number of calls, then the calls, then the text that the functions parse
    [FuzzTarget("javascript-builtin-errors")]
    [FuzzSeedSource(nameof(GetBuiltinErrorsSeeds))]
    [FuzzDictionary(nameof(BuiltinErrorsTokens))]
    internal static void BuiltinErrors(ReadOnlySpan<byte> data)
    {
        var count = Math.Min(((FuzzReader.ReadByte(ref data) % BuiltinErrorsOperationCount) + 1) * 3, data.Length);
        var script = $"const operationBytes = [{string.Join(',', data[..count].ToArray())}];\n{BuiltinErrorsScript}";
        var input = FuzzText.Decode(data[count..]);

        var interpreted = Run(new JsEngineOptions { EnableCompilation = false });
        var compiled = Run(new JsEngineOptions { CompilationThreshold = 1 });
        CheckSameOutcome(interpreted, compiled, "The compiled code gives other errors than the interpreter");

        ScriptOutcome Run(JsEngineOptions options)
        {
            var outcome = RunScript(realm =>
            {
                using (realm.Engine.Enter())
                {
                    realm.GlobalObject.SetProperty("input", JsValue.FromString(input));
                }

                return realm.Execute(script);
            }, options);
            FuzzAssert.True(outcome.Kind is ScriptOutcomeKind.Value or ScriptOutcomeKind.Terminated, $"The script failed: {outcome.Text}");
            FuzzAssert.False(outcome.Text.StartsWith("String:failed", StringComparison.Ordinal), $"An error is not the same when it is returned and when it is thrown: {outcome.Text}");
            return outcome;
        }
    }

    private static string[] BuiltinErrorsTokens => ["{", "}", "[", "]", "\"", "\\", "\\u", ":", ",", "-", ".", "e", "true", "false", "null", "%", "%C3%A9", "%E0%A4", "(", "(?", "[a-", "{1", "0x", "\uD800"];

    private static IEnumerable<(string Name, byte[] Data)> GetBuiltinErrorsSeeds()
    {
        string[] texts = ["{", "[1,", "\"a\\q\"", "tru", "1.", "%", "%C3", "(", "a{2,1}", "1x", "", "\uD800"];
        const int FunctionCount = 30;
        const int CallCount = 16;
        for (var call = 0; call < CallCount; call++)
        {
            for (var start = 0; start < FunctionCount; start += BuiltinErrorsOperationCount - 1)
            {
                var operations = Enumerable.Range(start, BuiltinErrorsOperationCount).SelectMany(function => (byte[])[(byte)function, (byte)call, (byte)((function * 7) + call)]);
                yield return ($"call-{call}-{start}", [BuiltinErrorsOperationCount - 1, .. operations, .. Encoding.UTF8.GetBytes(texts[call % texts.Length])]);
            }
        }

        // The parsers with each text
        for (var i = 0; i < texts.Length; i++)
        {
            yield return ($"text-{i}", [BuiltinErrorsOperationCount - 1, .. Enumerable.Range(0, BuiltinErrorsOperationCount).SelectMany(call => (byte[])[(byte)((call + i) % 8), (byte)call, 0]), .. Encoding.UTF8.GetBytes(texts[i])]);
        }
    }
}
