using System.Text.RegularExpressions;

namespace UnicodeDictionariesGenerator;

/// <summary>Copies the sections of the LICENSE file of ICU that apply to the package into its third-party notices.</summary>
internal static partial class IcuLicense
{
    private const string Fence = "```";
    private const string WordListTitle = "Word Break Dictionary Data";

    private static readonly string Separator = new('-', 70);

    /// <summary>
    /// The titles of the sections of the package: the license of ICU, the one of the code written before ICU 58, and the ones of
    /// the word lists. The other sections are the licenses of components that are not in the package.
    /// </summary>
    private static readonly string[] SectionTitles =
    [
        "UNICODE LICENSE V3",
        "ICU License - ICU 1.8.1 to ICU 57.1",
        "Chinese/Japanese Word Break Dictionary Data (cjdict.txt)",
        "Lao Word Break Dictionary Data (laodict.txt)",
        "Burmese Word Break Dictionary Data (burmesedict.txt)",
    ];

    /// <summary>Replaces the version and the licenses of the notices.</summary>
    /// <param name="notices">The content of THIRD-PARTY-NOTICES.md, whose only code block has the licenses.</param>
    /// <param name="version">The version of ICU.</param>
    /// <param name="license">The content of the LICENSE file of this version.</param>
    /// <exception cref="InvalidDataException">The license has no section for one of the titles, or has a section for a word list that is not known.</exception>
    public static string UpdateNotices(string notices, string version, string license)
    {
        var start = notices.IndexOf(Fence + "\n", StringComparison.Ordinal);
        var end = notices.LastIndexOf("\n" + Fence, StringComparison.Ordinal);
        if (start < 0 || end <= start || !VersionLineRegex().IsMatch(notices))
            throw new InvalidDataException("The third-party notices have no version or no code block for the licenses");

        var content = string.Concat(notices.AsSpan(0, start + Fence.Length + 1), GetSections(license), notices.AsSpan(end));
        return VersionLineRegex().Replace(content, $"- Version: {version} (the data release `icu4c-{version}-data.zip`)");
    }

    private static string GetSections(string license)
    {
        var sections = license.ReplaceLineEndings("\n").Split("\n" + Separator + "\n").Select(section => section.Trim('\n')).ToArray();
        foreach (var section in sections)
        {
            var title = GetTitle(section);
            if (title.Contains(WordListTitle, StringComparison.Ordinal) && !SectionTitles.Contains(title, StringComparer.Ordinal))
                throw new InvalidDataException($"The license of ICU has a new section for a word list: '{title}'. Add it to the sections of the package.");
        }

        var result = SectionTitles.Select(title => sections.SingleOrDefault(section => GetTitle(section) == title) ?? throw new InvalidDataException($"The license of ICU has no section '{title}': check the notices of the package"));
        return string.Join("\n\n" + Separator + "\n\n", result);
    }

    private static string GetTitle(string section) => section.Split('\n', 2)[0].Trim();

    [GeneratedRegex(@"^- Version: .*$", RegexOptions.Multiline | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10000)]
    private static partial Regex VersionLineRegex();
}
