using System.Runtime.ExceptionServices;
using System.Text;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.JavaScriptEngine.Fuzz;

public static partial class JavaScriptEngineFuzzTargets
{
    private const int NestedCodeMaxConstructCount = 8;

    /// <summary>The nesting limit of the parser: each construct below takes at least one level.</summary>
    private const int NestedCodeMaxDepth = 1500;

    /// <summary>The constructs that contain an expression, and that are valid where the grammar expects a left-hand side expression: they nest in any order.</summary>
    private static readonly (string Open, string Close)[] NestedConstructs =
    [
        ("(", ")"),
        ("[", "]"),
        ("(!", ")"),
        ("(0 ? 0 : ", ")"),
        ("(0, ", ")"),
        ("({ a: ", "})"),
        ("({ [", "]: 1 })"),
        ("({ ...", "})"),
        ("({ a() { return ", "; } })"),
        ("[...", "]"),
        ("`${", "}`"),
        ("f`${", "}`"),
        ("f(", ")"),
        ("f[", "]"),
        ("new f(", ")"),
        ("(a => ", ")"),
        ("(function () { return ", "; })"),
        ("(function (a = ", ") { })"),
        ("(function () { if (0) { 0, ", "; } })"),
        ("(class extends ", "{ })"),
        ("class extends ", "{ }"),
        ("class A extends ", "{ }"),
        ("class { a = ", "; }"),
        ("class { [", "]() { } }"),
        ("class { static { 0, ", "; } }"),
    ];

    /// <summary>
    /// The nesting of the code is an error, never a stack overflow, whatever the constructs. The first two bytes are the
    /// depth, the others are the constructs, which are repeated to reach it: the inputs of the other targets are too short.
    /// </summary>
    [FuzzTarget("javascript-nested-code", MaxLength = 2 + NestedCodeMaxConstructCount)]
    [FuzzSeedSource(nameof(GetNestedCodeSeeds))]
    internal static void NestedCode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
            return;

        var depth = (data[0] | (data[1] << 8)) % 6000;
        var constructs = data.Slice(2, Math.Min(data.Length - 2, NestedCodeMaxConstructCount)).ToArray();
        var code = new StringBuilder("x = ");
        for (var i = 0; i < depth; i++)
        {
            code.Append(GetConstruct(i).Open);
        }

        code.Append("null");
        for (var i = depth - 1; i >= 0; i--)
        {
            code.Append(GetConstruct(i).Close);
        }

        var source = code.ToString();
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                CheckNestedCode(source, depth);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
        }, maxStackSize: 1024 * 1024);
        thread.Start();
        thread.Join();
        failure?.Throw();

        (string Open, string Close) GetConstruct(int level) => NestedConstructs[constructs[level % constructs.Length] % NestedConstructs.Length];
    }

    private static void CheckNestedCode(string source, int depth)
    {
        if (JsPreparedScript.TryParse(source, url: null, lineOffset: 0, columnOffset: 0, out _, out var error))
        {
            FuzzAssert.True(depth <= NestedCodeMaxDepth, "The nesting limit of the parser does not apply");
        }
        else
        {
            FuzzAssert.True(error is not null, "TryParse returned false without an error");
            FuzzAssert.True(error.Message.Contains("nested too deeply", StringComparison.Ordinal), "Valid code is rejected: " + error.Message);
            FuzzAssert.True(depth > 20, "Code with few levels is rejected");
            CheckPosition(source, error);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNestedCodeSeeds()
    {
        for (var i = 0; i < NestedConstructs.Length; i++)
        {
            yield return ($"construct-{i}-shallow", [20, 0, (byte)i]);
            yield return ($"construct-{i}-deep", [5999 & 0xFF, 5999 >> 8, (byte)i]);
        }

        yield return ("all-constructs", [20, 0, 1, 4, 7, 10, 13, 16, 19, 22]);
        yield return ("classes", [5999 & 0xFF, 5999 >> 8, 19, 20, 21, 22, 23, 24]);
    }
}
