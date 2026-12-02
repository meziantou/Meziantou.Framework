using System.Text.RegularExpressions;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>
/// Provides extension methods for adding scrubbers to <see cref="InlineSnapshotSettings"/>.
/// </summary>
public static class InlineSnapshotSettingsScrubberExtensions
{
    /// <summary>Adds a scrubber that removes lines matching the specified predicate.</summary>
    public static void ScrubLines(this InlineSnapshotSettings settings, Func<string, bool> predicate) => settings.Scrubbers.Add(new LineFilterScrubber(predicate));

    /// <summary>Adds a scrubber that removes lines containing any of the specified text values (case-insensitive).</summary>
    public static void ScrubLinesContaining(this InlineSnapshotSettings settings, params string[] searchText) => settings.ScrubLinesContaining(StringComparison.OrdinalIgnoreCase, searchText);

    /// <summary>Adds a scrubber that removes lines containing any of the specified text values with the specified comparison.</summary>
    public static void ScrubLinesContaining(this InlineSnapshotSettings settings, StringComparison stringComparison, params string[] searchText)
    {
        if (searchText.Length is 0)
            return;

        // A single scrubber reads the text once, whatever the number of search texts. The array is copied so that
        // later changes to the caller's array do not change the scrubber.
        settings.Scrubbers.Add(new LineContainsScrubber([.. searchText], stringComparison));
    }

    /// <summary>Adds a scrubber that removes lines matching the specified regular expression.</summary>
    public static void ScrubLinesMatching(this InlineSnapshotSettings settings, Regex regex)
    {
        // A type deriving from Regex may come from Regex.CompileToAssembly, whose runner cannot match a span
        settings.Scrubbers.Add(regex.GetType() == typeof(Regex) ? new RegexLineScrubber(regex) : new LineFilterScrubber(regex.IsMatch));
    }

    /// <summary>Adds a scrubber that removes lines matching the specified regular expression pattern.</summary>
    public static void ScrubLinesMatching(this InlineSnapshotSettings settings, [StringSyntax(StringSyntaxAttribute.Regex)] string pattern)
        => ScrubLinesMatching(settings, pattern, RegexOptions.None, Timeout.InfiniteTimeSpan);

    /// <summary>Adds a scrubber that removes lines matching the specified regular expression pattern with options.</summary>
    public static void ScrubLinesMatching(this InlineSnapshotSettings settings, [StringSyntax(StringSyntaxAttribute.Regex)] string pattern, RegexOptions options)
        => ScrubLinesMatching(settings, pattern, options, Timeout.InfiniteTimeSpan);

    /// <summary>Adds a scrubber that removes lines matching the specified regular expression pattern with options and timeout.</summary>
    public static void ScrubLinesMatching(this InlineSnapshotSettings settings, [StringSyntax(StringSyntaxAttribute.Regex)] string pattern, RegexOptions options, TimeSpan matchTimeout)
        => ScrubLinesMatching(settings, new Regex(pattern, options, matchTimeout));

    /// <summary>Adds a scrubber that replaces each line using the specified function.</summary>
    public static void ScrubLinesWithReplace(this InlineSnapshotSettings settings, Func<string, string?> replaceLine) => settings.Scrubbers.Add(new LineReplaceScrubber(replaceLine));

    /// <summary>Adds a scrubber that replaces the machine name with a consistent value.</summary>
    /// <remarks>Only whole words are replaced, ignoring case. Does nothing when <see cref="Environment.MachineName"/> is empty.</remarks>
    public static void ScrubMachineName(this InlineSnapshotSettings settings) => AddWholeWordScrubber(settings, Environment.MachineName, "TheMachineName");

    /// <summary>Adds a scrubber that replaces the user name with a consistent value.</summary>
    /// <remarks>Only whole words are replaced, ignoring case. Does nothing when <see cref="Environment.UserName"/> is empty.</remarks>
    public static void ScrubUserName(this InlineSnapshotSettings settings) => AddWholeWordScrubber(settings, Environment.UserName, "TheUserName");

    /// <summary>
    /// Adds a scrubber that replaces <paramref name="value"/> where it forms a whole word. A user or a machine name is
    /// often a common word - <c>runner</c> on GitHub Actions, <c>root</c> in a container - so replacing every substring
    /// would also change <c>xunit.runner.visualstudio</c> or <c>chroot</c>, only on the machines using that name.
    /// </summary>
    internal static void AddWholeWordScrubber(InlineSnapshotSettings settings, string? value, string replacement)
    {
        // The machine name and the user name can be empty in a container.
        if (string.IsNullOrEmpty(value))
            return;

        // An occurrence spanning two lines is never replaced, as the lines are scrubbed one by one
        settings.Scrubbers.Add(value.AsSpan().ContainsAny('\r', '\n')
            ? new LineReplaceScrubber(line => ScrubberUtilities.ReplaceWholeWord(line, value, replacement))
            : new WholeWordScrubber(value, replacement));
    }
}
