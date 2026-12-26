using System.IO.Compression;

namespace Meziantou.Framework.Globalization.Tests;

/// <summary>
/// The texts of ICU for every locale of the packages, which has another implementation and uses the same version of the CLDR
/// (the resource "IcuTexts.br" of the test project).
/// </summary>
/// <remarks>
/// <c>dotnet run --project tools/Meziantou.Framework.Globalization.Data.Generator -- icu</c> generates the resources, and
/// <c>IcuExpectedTexts.cs</c> of this project describes the cases.
/// </remarks>
internal static class IcuTexts
{
    private const int MaximumReportedDifferences = 100;

    /// <summary>Gets the version of the CLDR of ICU, which the packages must have.</summary>
    public static string CldrVersion
    {
        get
        {
            using var reader = Open();
            return ReadFields(reader)[0];
        }
    }

    /// <inheritdoc cref="AssertSameTexts(string, Func{string, string[], string?}, Func{string, string}?, ReadOnlySpan{KnownDifference})"/>
    public static void AssertSameTexts(string cldrVersion, Func<string, string[], string?> format, params ReadOnlySpan<KnownDifference> knownDifferences)
        => AssertSameTexts(cldrVersion, format, normalizeIcuText: null, knownDifferences);

    /// <summary>Checks that a package gives the same texts as ICU, except for the known differences.</summary>
    /// <param name="cldrVersion">The version of the CLDR of the package.</param>
    /// <param name="format">Gets the text of the package for a locale and the parts of a case, or <see langword="null"/> when it has none.</param>
    /// <param name="normalizeIcuText">Applies to the texts of ICU the changes that the package makes to all the texts, or <see langword="null"/>.</param>
    /// <param name="knownDifferences">The differences that are not defects of the package. Each one must exist.</param>
    public static void AssertSameTexts(string cldrVersion, Func<string, string[], string?> format, Func<string, string>? normalizeIcuText, params ReadOnlySpan<KnownDifference> knownDifferences)
    {
        using var reader = Open();
        var versions = ReadFields(reader);
        if (versions[0] != cldrVersion)
        {
            Assert.Fail($"The expected texts come from ICU {versions[1]}, which has the data of CLDR {versions[0]}, but the package has the data of CLDR {cldrVersion}. Run 'dotnet run --project tools/Meziantou.Framework.Globalization.Data.Generator -- --update', then the same command with 'icu'");
        }

        var cases = ReadFields(reader).Select(item => item.Split('|')).ToArray();
        var locales = 0;
        var differences = new List<string>();
        var found = new bool[knownDifferences.Length];
        while (reader.Peek() >= 0)
        {
            var fields = ReadFields(reader);
            Assert.HasCount(cases.Length + 1, fields);
            locales++;
            for (var i = 0; i < cases.Length; i++)
            {
                var expected = normalizeIcuText is null ? fields[i + 1] : normalizeIcuText(fields[i + 1]);
                var actual = format(fields[0], cases[i]) ?? "<null>";
                if (actual == expected)
                    continue;

                var difference = new Difference(fields[0], cases[i], expected, actual);
                var isKnown = false;
                for (var index = 0; index < knownDifferences.Length; index++)
                {
                    if (knownDifferences[index].IsMatch(difference))
                    {
                        found[index] = true;
                        isKnown = true;
                        break;
                    }
                }

                if (!isKnown)
                {
                    differences.Add($"{fields[0]}: {string.Join('|', cases[i])}: ICU gives \"{Escape(expected)}\", the package gives \"{Escape(actual)}\"");
                }
            }
        }

        Assert.True(locales > 500 && cases.Length > 0, "The file of the expected texts is incomplete");
        if (differences.Count > 0)
        {
            Assert.Fail($"{differences.Count} differences:\n{string.Join('\n', differences.Take(MaximumReportedDifferences))}");
        }

        for (var index = 0; index < found.Length; index++)
        {
            Assert.True(found[index], "This difference does not exist anymore, remove it: " + knownDifferences[index].Reason);
        }
    }

    private static StreamReader Open()
    {
        var stream = typeof(IcuTexts).Assembly.GetManifestResourceStream("IcuTexts.br") ?? throw new InvalidOperationException("The resource 'IcuTexts.br' is missing");
        return new StreamReader(new BrotliStream(stream, CompressionMode.Decompress), Encoding.UTF8);
    }

    private static string[] ReadFields(StreamReader reader) => reader.ReadLine()!.Split('\t');

    // The texts have spaces and marks that are not visible in a message
    private static string Escape(string text)
    {
        var result = new StringBuilder();
        foreach (var c in text)
        {
            if (c is not ' ' && (char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format))
            {
                result.Append(System.Globalization.CultureInfo.InvariantCulture, $"\\u{(int)c:X4}");
            }
            else
            {
                result.Append(c);
            }
        }

        return result.ToString();
    }

    internal sealed record Difference(string Locale, string[] Case, string Expected, string Actual);

    internal sealed record KnownDifference(string Reason, Func<Difference, bool> IsMatch);
}
