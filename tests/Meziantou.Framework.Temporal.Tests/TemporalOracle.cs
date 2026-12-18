using System.Text;
using System.Text.Json;
using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Temporal.Tests;

/// <summary>
/// Evaluates Temporal expressions with Meziantou.Framework.JavaScriptEngine, which passes the Temporal tests of test262,
/// and compares them with the results of the same operations of the package.
/// </summary>
internal sealed class TemporalOracle
{
    private readonly List<(string Expression, Func<string> Actual)> _cases = [];

    public void Add(string expression, Func<string> actual) => _cases.Add((expression, actual));

    public void Add(string expression, Func<object> actual) => _cases.Add((expression, () => actual().ToString() ?? ""));

    public void AssertAll()
    {
        var script = new StringBuilder();
        script.AppendLine("const results = [];");
        script.AppendLine("function run(f) { try { results.push(String(f())); } catch (e) { results.push('error:' + e.constructor.name); } }");
        foreach (var (expression, _) in _cases)
        {
            script.Append("run(() => ").Append(expression).AppendLine(");");
        }

        script.AppendLine("JSON.stringify(results);");

        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        var json = realm.Execute(script.ToString()).AsString();
        var expected = JsonSerializer.Deserialize<string[]>(json) ?? [];
        Assert.HasCount(_cases.Count, expected);

        var failures = new List<string>();
        for (var i = 0; i < _cases.Count; i++)
        {
            string actual;
            try
            {
                actual = _cases[i].Actual();
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException or InvalidOperationException)
            {
                actual = "error";
            }

            var expectedValue = expected[i].StartsWith("error:", StringComparison.Ordinal) ? "error" : expected[i];
            if (!string.Equals(expectedValue, actual, StringComparison.Ordinal))
            {
                failures.Add(_cases[i].Expression + " => expected: " + expected[i] + ", actual: " + actual);
            }
        }

        if (failures.Count > 0)
        {
            Assert.Fail(failures.Count + " differences with the JavaScript engine:\n" + string.Join('\n', failures));
        }
    }
}
