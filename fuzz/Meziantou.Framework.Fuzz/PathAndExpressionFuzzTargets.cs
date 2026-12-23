using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.FrameworkFuzz;

/// <summary>The file names are always valid, and the data binding expressions are either evaluated completely or rejected.</summary>
public static class PathAndExpressionFuzzTargets
{
    private static readonly char[] InvalidFileNameChars = Path.GetInvalidFileNameChars();

    private static readonly string[] FileNames =
    [
        "sample.txt", "sample/.txt", "COM1", "con.txt", "NUL.log.bak", "console.txt", "report.", "report ", "report.. ", "...", "a\0b", "a/b/c", "/.",
        "con./../../evil", "nul.txt/..", "aux\\..\\x", "", " ", ".", "..", "LPT9:", "é\uD83D",
    ];

    private static readonly string[] FileNameTokens = ["CON", "PRN", "AUX", "NUL", "COM1", "LPT1", "CLOCK$", "CONIN$", "/", "\\", "..", ".", " ", ":", "\0", "_"];

    private static readonly string[] Expressions =
    [
        "Name", "name", "Name.Length", "Matrix[0]", "Matrix[0][1]", "Matrix(1)[0]", "Matrix[0].Length", "Matrix[0]abc", "Items['a.b']", "Items[\"a]b\"]", "Items[ 'x' ].Length", "Items[1.5]",
        "Nested['a[0]'][\"b.c\"][1]", "Items[\"]", "Items[']", "Items[\"a]", "Items[]", "Items[missing]", "Matrix[9]", "Matrix[-1]", "Null.Name", "Null[0]", "Missing", "Name[0]", "[0]", ".", "Name.", " Name ", "",
    ];

    private static readonly string[] ExpressionTokens = ["Name", "Matrix", "Items", "Nested", "Null", "Length", "[", "]", "(", ")", "'", "\"", ".", "0", "1", "a.b", "a]b", "x", " "];

    [FuzzTarget("framework-valid-file-name")]
    [FuzzSeedSource(nameof(GetFileNameSeeds))]
    [FuzzDictionary(nameof(FileNameTokens))]
    internal static void ToValidFileName(string text)
    {
        var actual = IOUtilities.ToValidFileName(text);
        FuzzAssert.True(actual.AsSpan().IndexOfAny(InvalidFileNameChars) < 0, $"ToValidFileName({FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)}, which has an invalid character");
        FuzzAssert.False(actual is "." or "..", $"ToValidFileName({FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)}");
        FuzzAssert.False(actual[^1] is '.' or ' ', $"ToValidFileName({FuzzAssert.Format(text)}) returns {FuzzAssert.Format(actual)}, whose last character is removed by Windows");

        // The name is the one of a file of the folder
        var folder = Path.GetFullPath("folder");
        FuzzAssert.Equal(folder, Path.GetDirectoryName(Path.GetFullPath(Path.Combine(folder, actual))), "The file is not in the folder");

        FuzzAssert.Equal(actual, IOUtilities.ToValidFileName(actual), "A valid name changed");
    }

    [FuzzTarget("framework-data-binder", MaxLength = 512)]
    [FuzzSeedSource(nameof(GetExpressionSeeds))]
    [FuzzDictionary(nameof(ExpressionTokens))]
    internal static void DataBinderEval(string expression)
    {
        var container = new Container();
        if (!TryEval(container, expression, out var value))
            return;

        // The whole expression is used: no text can be added after an index
        var trimmed = expression.Trim();
        if (value is not null && trimmed[^1] is ']' or ')')
        {
            foreach (var suffix in new[] { "a", "]", "[", "[]", "'" })
            {
                FuzzAssert.False(TryEval(container, trimmed + suffix, out _), $"The expression {FuzzAssert.Format(trimmed + suffix)} is valid");
            }
        }

        // Evaluating the property of the result is the same as evaluating the longer expression
        if (value is int[] array)
        {
            FuzzAssert.True(TryEval(container, trimmed + ".Length", out var length) && length is int intLength && intLength == array.Length, $"The property of {FuzzAssert.Format(trimmed)} is not evaluated");
            FuzzAssert.True(TryEval(container, trimmed + "[0]", out var item) && item is int intItem && intItem == array[0], $"The item of {FuzzAssert.Format(trimmed)} is not evaluated");
        }
    }

    private static bool TryEval(Container container, string expression, out object? value)
    {
        try
        {
            value = DataBinder.Eval(container, expression);
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or IndexOutOfRangeException or TargetInvocationException { InnerException: KeyNotFoundException or ArgumentException or IndexOutOfRangeException })
        {
            // An invalid expression, or an index that does not exist
            value = null;
            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileNameSeeds() => GetSeeds(FileNames);
    private static IEnumerable<(string Name, byte[] Data)> GetExpressionSeeds() => GetSeeds(Expressions);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples)
    {
        for (var i = 0; i < examples.Length; i++)
        {
            yield return FuzzSeed.FromText(string.Create(CultureInfo.InvariantCulture, $"example-{i}"), examples[i]);
        }
    }

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct Point(int X, int Y);

    private sealed class Container
    {
        public string Name { get; } = "name";
        public object? Null { get; }
        public Point Point { get; } = new(1, 2);
        public int[][] Matrix { get; } = [[1, 2], [3, 4, 5]];
        public Dictionary<string, string> Items { get; } = new(StringComparer.Ordinal) { ["a.b"] = "dot", ["a]b"] = "bracket", ["x"] = "quote", ["1.5"] = "number" };
        public Dictionary<string, Dictionary<string, int[]>> Nested { get; } = new(StringComparer.Ordinal) { ["a[0]"] = new(StringComparer.Ordinal) { ["b.c"] = [5, 6] } };
    }
}
