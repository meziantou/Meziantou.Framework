using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meziantou.Framework.Fuzzing;

namespace Meziantou.Framework.SnapshotTesting.Fuzz;

/// <summary>The names of the snapshot files, the comparison of the texts and the scrubbers, on inputs that come from the tests of the users.</summary>
public static partial class SnapshotTestingFuzzTargets
{
    // Separates the texts of an input: it is not a byte of UTF-8
    private const byte Separator = 0xFF;

    private static readonly FullPath SourceFile = FullPath.FromPath(Path.Combine(Path.GetTempPath(), "fuzz", "Tests.cs"));

    private static readonly SnapshotNamingStrategy[] NamingStrategies = [SnapshotNamingStrategies.TestName, SnapshotNamingStrategies.ClassName_TestName, SnapshotNamingStrategies.FullName];

    private static readonly CultureInfo CultureWithDecimalComma = CreateCultureWithDecimalComma();

    private static readonly string[] NameTokens =
    [
        ".verified.", ".actual.", ".VERIFIED.", ".verified", ".actual", "verified.", "~2", "_0", "_1", "_12345678", "_0a1b2c3d", "NUL", "con.", "COM1", "LPT\u00B9.", "AUX",
        "/", "\\", "..", ":", "*", "?", "\"", "<", ">", "|", " ", "\0", "\r\n", "snapshot", "g.cs", "txt", "\ud83d\ude00", "\u0130", "\u540d", "\u0301",
    ];

    private static readonly string[] TextTokens = ["\r\n", "\r", "\n", "\n\r", "\uFEFF", "\u2028", "\u2029", "\u0085", "\f", "runner", "Runner", "-", ".", "_", "@", "/", "\ud83d\ude00"];

    private static readonly byte[][] Separators = [[Separator]];

    /// <summary>
    /// The input is the options, then the extension, the class name and two test names. A file is directly in the snapshot folder,
    /// its name is within the limits and valid on Windows, two names give two files, and the name can be parsed.
    /// </summary>
    [FuzzTarget("snapshot-name")]
    [FuzzSeedSource(nameof(GetNameSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    [FuzzDictionary(nameof(Separators))]
    internal static void Name(byte options, byte length, byte index, ReadOnlySpan<byte> data)
    {
        var settings = new SnapshotSettings
        {
            SnapshotNamingStrategy = FuzzReader.Pick(NamingStrategies, options),
            MaxSnapshotFileNameLength = 32 + length,
        };
        var extension = ReadText(ref data);
        var className = ReadText(ref data);
        var firstTestName = ReadText(ref data);
        var secondTestName = FuzzText.Decode(data);

        var firstContext = CreateContext(firstTestName);
        var secondContext = CreateContext(secondTestName);
        var firstFileName = GetFileName(firstContext);
        var secondFileName = GetFileName(secondContext);
        if (firstFileName is null || secondFileName is null)
            return;

        // Only a custom strategy gives an empty name, which has the file of the name 'snapshot'
        if (settings.SnapshotNamingStrategy(firstContext).Length is 0 || settings.SnapshotNamingStrategy(secondContext).Length is 0)
            return;

        // The hash is computed from the UTF-8 text, which replaces the unpaired surrogates: the assertions report the two tests
        // that only differ by them
        var firstRawName = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(settings.SnapshotNamingStrategy(firstContext)));
        var secondRawName = Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(settings.SnapshotNamingStrategy(secondContext)));

        // A test can have the name of another test followed by its hash: the assertions report the two tests too
        if (IsNameWithHash(firstRawName) || IsNameWithHash(secondRawName))
            return;

        FuzzAssert.True(
            string.Equals(firstRawName, secondRawName, StringComparison.Ordinal) || !string.Equals(firstFileName, secondFileName, StringComparison.Ordinal),
            $"The names {FuzzText.Escape(firstTestName)} and {FuzzText.Escape(secondTestName)} give the same file {firstFileName}.");

        bool IsNameWithHash(string rawName) => NameWithHashRegex().IsMatch(rawName) && firstFileName.StartsWith(rawName, StringComparison.Ordinal);

        SnapshotPathContext CreateContext(string testName)
        {
            return new SnapshotPathContext(SourceFile, className, "Method", LineNumber: 1, SnapshotType.Default, index, extension, new SnapshotTestContext(testName), settings, SnapshotCount: (options & 0x80) is 0 ? 1 : 256);
        }
    }

    /// <summary>The input is the name of a file: the names of the verified file and of the actual file are the inverse of each other, and a diff file is neither of them.</summary>
    [FuzzTarget("snapshot-file-name")]
    [FuzzSeedSource(nameof(GetFileNameSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    internal static void FileName(string fileName)
    {
        var actualFileName = SnapshotFileName.GetActualFileName(fileName);
        var verifiedFileName = SnapshotFileName.GetVerifiedFileName(fileName);
        FuzzAssert.True(actualFileName is null || verifiedFileName is null, $"{FuzzText.Escape(fileName)} is a verified file and an actual file.");

        if (verifiedFileName is not null)
        {
            CheckActualFileName(verifiedFileName, fileName);
        }

        // The name of an earlier version can have several markers: its actual file is then not told from a verified one. An
        // extension that has a marker is not supported
        if (actualFileName is not null && !actualFileName.Contains(SnapshotFileName.VerifiedMarker, StringComparison.Ordinal) &&
            SnapshotFileName.TryParseVerified(fileName, out _, out var extension) && !extension.StartsWith("actual.", StringComparison.Ordinal) && !extension.Contains(SnapshotFileName.ActualMarker, StringComparison.Ordinal))
        {
            FuzzAssert.Equal(fileName, SnapshotFileName.GetVerifiedFileName(actualFileName), "The verified file of the actual file is another file.");
        }

        FuzzAssert.True(!SnapshotFileName.IsDiffFile(fileName) || (actualFileName is null && verifiedFileName is null), $"{FuzzText.Escape(fileName)} is a diff file and another file.");
        if (verifiedFileName is not null)
        {
            CheckDiffFileName(fileName, "png");
            CheckDiffFileName(fileName, diffExtension: null);
            CheckDiffFileName(fileName, Path.GetExtension(fileName));
        }

        var hashedNames = new List<SnapshotHashedName>();
        SnapshotHashedName.Parse(fileName, hashedNames);
        foreach (var hashedName in hashedNames)
        {
            FuzzAssert.True(hashedName.Stem.Length > 0 && hashedName.Hash.Length is SnapshotHashedName.HashLength, $"The parts of {FuzzText.Escape(fileName)} are not valid.");
            FuzzAssert.True(fileName.StartsWith(hashedName.Stem + "_" + hashedName.Hash + hashedName.OrdinalPart, StringComparison.Ordinal), $"The parts of {FuzzText.Escape(fileName)} are not in the name.");
            FuzzAssert.True(hashedName.Matches(hashedName), $"The parts of {FuzzText.Escape(fileName)} do not match themselves.");
        }
    }

    private static void CheckDiffFileName(string actualFileName, string? diffExtension)
    {
        if (SnapshotFileName.GetDiffFileName(actualFileName, diffExtension) is not { } diffFileName)
            return;

        FuzzAssert.True(SnapshotFileName.IsDiffFileOf(diffFileName, actualFileName), $"{FuzzText.Escape(diffFileName)} is not the diff file of {FuzzText.Escape(actualFileName)}.");
        FuzzAssert.True(!SnapshotFileName.TryParseActual(diffFileName, out _, out _), $"{FuzzText.Escape(diffFileName)} would be approved.");
        FuzzAssert.True(!SnapshotFileName.TryParseVerified(diffFileName, out _, out _), $"{FuzzText.Escape(diffFileName)} is a verified file.");
        FuzzAssert.True(!SnapshotFileName.IsDiffFileOf(diffFileName, "a" + actualFileName), $"{FuzzText.Escape(diffFileName)} is the diff file of another snapshot.");
    }

    /// <summary>
    /// The input is the kinds of the arguments, then their values: the text of the arguments of a test does not depend on the
    /// current culture, and the arguments of two cases have different texts, unless they are reported as ambiguous.
    /// </summary>
    [FuzzTarget("snapshot-test-arguments")]
    [FuzzSeedSource(nameof(GetArgumentSeeds))]
    [FuzzDictionary(nameof(NameTokens))]
    [FuzzDictionary(nameof(ArgumentTokens))]
    [FuzzDictionary(nameof(Separators))]
    internal static void Arguments(byte count, byte kinds, short number, ReadOnlySpan<byte> data)
    {
        var first = new object?[1 + count % 3];
        var second = new object?[first.Length];
        for (var i = 0; i < first.Length; i++)
        {
            var kind = kinds >> (i * 2) & 3;
            first[i] = ReadArgument(kind, ref data);
            second[i] = ReadArgument(kind, ref data);
        }

        var firstText = SnapshotTestContext.FormatArguments(first);
        var secondText = SnapshotTestContext.FormatArguments(second);
        FuzzAssert.True(
            firstText.IsAmbiguous || secondText.IsAmbiguous || AreEqual(first, second) || !string.Equals(firstText.Text, secondText.Text, StringComparison.Ordinal),
            $"Two test cases have the same arguments without a report: {FuzzText.Escape(firstText.Text)}");

        first = [.. first, new Value(number / 4d, first), (number / 4d, first[0])];
        var expected = Format(CultureInfo.InvariantCulture, first);
        var actual = Format(CultureWithDecimalComma, first);
        FuzzAssert.Equal(expected.Text, actual.Text, "The text of the arguments depends on the current culture.");
        FuzzAssert.Equal(expected.Text, expected.CurrentCultureText, "The texts are different with the invariant culture.");
        FuzzAssert.Equal(expected.IsAmbiguous, actual.IsAmbiguous, "The ambiguity depends on the current culture.");
    }

    /// <summary>
    /// The input is two texts: the comparison is symmetric, and ignores only the line endings and the byte order mark, as the
    /// reference that normalizes the texts.
    /// </summary>
    [FuzzTarget("snapshot-text-comparer")]
    [FuzzSeedSource(nameof(GetTextSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    [FuzzDictionary(nameof(Separators))]
    internal static void Compare(ReadOnlySpan<byte> data)
    {
        var first = FuzzReader.ReadUntil(ref data, Separator).ToArray();
        var second = data.ToArray();

        CheckComparison(first, second);

        // The random texts are rarely equal: compare a text with itself after a change of its line endings
        var normalized = Normalize(first);
        CheckComparison(first, normalized);
        CheckComparison(first, [0xEF, 0xBB, 0xBF, .. normalized]);
        CheckComparison(first, Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(normalized).Replace("\n", "\r\n", StringComparison.Ordinal)));
        CheckComparison(first, [.. normalized, (byte)'\n']);
    }

    /// <summary>
    /// The input is two texts: the diff of the failure message is within its limits, and gives the actual text when it is
    /// applied to the verified one, unless a note or an ellipsis says that it is not complete.
    /// </summary>
    [FuzzTarget("snapshot-text-diff")]
    [FuzzSeedSource(nameof(GetTextDiffSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    [FuzzDictionary(nameof(Separators))]
    internal static void Diff(byte lineBudget, ReadOnlySpan<byte> data)
    {
        var expected = new SnapshotData("txt", FuzzReader.ReadUntil(ref data, Separator).ToArray());
        var actual = new SnapshotData("txt", data.ToArray());
        if (TextSnapshotComparer.Instance.Equals(expected, actual))
            return;

        const string Indentation = "    ";
        var sb = new StringBuilder();
        var remainingLines = (int)lineBudget;
        TextSnapshotDiffFormatter.Append(sb, Indentation, expected, actual, ref remainingLines);

        var output = sb.ToString().Replace(Environment.NewLine, "\n", StringComparison.Ordinal);
        FuzzAssert.True(output.EndsWith("\n", StringComparison.Ordinal), "The diff does not end with a new line.");
        var lines = output[..^1].Split('\n');
        FuzzAssert.True(lines.All(line => line.StartsWith(Indentation, StringComparison.Ordinal)), "A line is not indented.");
        FuzzAssert.True(lines.All(line => line.Length <= Indentation.Length + 1 + TextSnapshotDiffFormatter.MaxLineLength + 2), "A line is too long.");
        FuzzAssert.True(lines.All(line => line.All(c => c is '\t' || (c >= ' ' && c is not '\u007F'))), "A line has a control character.");
        FuzzAssert.True(output.EnumerateRunes().All(rune => rune != Rune.ReplacementChar) || Encoding.UTF8.GetString(expected.Data).Contains('\uFFFD', StringComparison.Ordinal) || Encoding.UTF8.GetString(actual.Data).Contains('\uFFFD', StringComparison.Ordinal), "A surrogate pair is split.");

        lines = [.. lines.Select(line => line[Indentation.Length..])];
        var diffLines = lines.Where(line => !line.StartsWith(TextSnapshotDiffFormatter.NotePrefix, StringComparison.Ordinal)).ToArray();
        var lineCount = diffLines.Count(line => line[0] is not '\\');
        FuzzAssert.True(lineCount <= Math.Min((int)lineBudget, TextSnapshotDiffFormatter.MaxLinesPerFile), "The diff has too many lines.");
        FuzzAssert.True(remainingLines >= 0 && lineCount <= lineBudget - remainingLines, "The number of remaining lines is not valid.");

        var (oldText, newText) = TextSnapshotDiffFormatter.GetTexts(expected, actual);

        // The lines of context after the last change are dropped without a note when there is no room for them
        var isExact = lineCount < Math.Min((int)lineBudget, TextSnapshotDiffFormatter.MaxLinesPerFile) && !lines.Any(line => line.StartsWith(TextSnapshotDiffFormatter.NotePrefix + "the ", StringComparison.Ordinal)) && !HasReplacedText(oldText) && !HasReplacedText(newText);
        if (isExact)
        {
            FuzzAssert.Equal(newText, UnifiedDiff.Apply(oldText, "--- a\n+++ b\n" + string.Join('\n', diffLines) + "\n"), "The diff does not give the actual text.");
        }

        static bool HasReplacedText(string text) => text.Split('\n').Any(line => line.Length >= TextSnapshotDiffFormatter.MaxLineLength || line.Any(c => c is not '\t' and (< ' ' or '\u007F')));
    }

    /// <summary>
    /// The input is a text to search, a text to scrub: the scrubbers give the result of a reference that creates a string per
    /// line, and return the same instance when they match nothing.
    /// </summary>
    [FuzzTarget("snapshot-scrubbers")]
    [FuzzSeedSource(nameof(GetScrubberSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    [FuzzDictionary(nameof(Separators))]
    internal static void Scrub(byte options, ReadOnlySpan<byte> data)
    {
        var searchText = ReadText(ref data);
        var text = FuzzText.Decode(data);
        var ignoreCase = (options & 1) is 0;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        CheckLineScrubber(settings => settings.ScrubLinesContaining(comparison, searchText, "runner"), line => line.Contains(searchText, comparison) || line.Contains("runner", comparison));
        CheckLineScrubber(settings => settings.ScrubLinesMatching(RunnerRegex()), line => RunnerRegex().IsMatch(line));

        // The text is escaped, so that the regular expression is always valid
        var regex = new Regex(Regex.Escape(searchText) + ((options & 2) is 0 ? "" : "$"), ignoreCase ? RegexOptions.IgnoreCase | RegexOptions.CultureInvariant : RegexOptions.CultureInvariant, TimeSpan.FromSeconds(10));
        CheckLineScrubber(settings => settings.ScrubLinesMatching(regex), regex.IsMatch);

        var wordSettings = new SnapshotSettings();
        SnapshotSettingsScrubberExtensions.AddWholeWordScrubber(wordSettings, searchText, "<replaced>");
        if (wordSettings.Scrubbers.Count > 0)
        {
            var result = wordSettings.Scrubbers[0].Scrub(text);
            var expected = string.Concat(GetLines(text).Select(line => ScrubberUtilities.ReplaceWholeWord(line.Text, searchText, "<replaced>") + line.EndOfLine));
            FuzzAssert.Equal(expected, result, "The result depends on whether the words are replaced line by line.");
            FuzzAssert.True(text.Contains(searchText, StringComparison.OrdinalIgnoreCase) || ReferenceEquals(text, result), "The text without the word is changed.");
        }

        void CheckLineScrubber(Action<SnapshotSettings> configure, Func<string, bool> isRemoved)
        {
            var settings = new SnapshotSettings();
            configure(settings);
            var result = settings.Scrubbers[0].Scrub(text);
            var lines = GetLines(text);
            var kept = lines.Where(line => !isRemoved(line.Text)).ToArray();
            FuzzAssert.Equal(string.Concat(kept.Select(line => line.Text + line.EndOfLine)), result, "The scrubber does not remove the lines the reference removes.");
            FuzzAssert.True(kept.Length != lines.Count || ReferenceEquals(text, result), "The scrubber copies a text without a line to remove.");
        }
    }

    /// <summary>The input is a text: its snapshot is valid UTF-8, and the only change is the escape sequence of the unpaired surrogates.</summary>
    [FuzzTarget("snapshot-encoding")]
    [FuzzSeedSource(nameof(GetEncodingSeeds))]
    [FuzzDictionary(nameof(TextTokens))]
    internal static void EncodeText(string text)
    {
        var strictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var expected = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (Rune.TryGetRuneAt(text, i, out var rune))
            {
                expected.Append(text, i, rune.Utf16SequenceLength);
                i += rune.Utf16SequenceLength - 1;
            }
            else
            {
                expected.Append(CultureInfo.InvariantCulture, $"\\u{(int)text[i]:x4}");
            }
        }

        FuzzAssert.Equal(expected.ToString(), strictUtf8.GetString(SnapshotEncoding.GetBytes(text)), "The snapshot does not have the text.");
    }

    [GeneratedRegex("_[0-9a-f]{8}\\z", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex NameWithHashRegex();

    [GeneratedRegex("runner", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex RunnerRegex();

    private static string[] ArgumentTokens => ["null", "\"null\"", "\"", "\", \"", ", ", "[", "]", "_", "..."];

    private static string ReadText(ref ReadOnlySpan<byte> data) => FuzzText.Decode(FuzzReader.ReadUntil(ref data, Separator));

    /// <summary>Gets the name of the file of a snapshot, after checking it, or <see langword="null"/> when the extension leaves no room for the name.</summary>
    private static string? GetFileName(SnapshotPathContext context)
    {
        FullPath path;
        try
        {
            path = context.Settings.SnapshotPathStrategy(context);
        }
        catch (SnapshotException)
        {
            return null;
        }

        var fileName = path.Name!;
        FuzzAssert.True(path.Parent == SourceFile.Parent / "__snapshots__", $"The file {FuzzText.Escape(path.Value)} is not in the snapshot folder.");
        FuzzAssert.True(fileName.Length <= context.Settings.MaxSnapshotFileNameLength, $"The name {FuzzText.Escape(fileName)} is longer than {context.Settings.MaxSnapshotFileNameLength} characters.");
        FuzzAssert.True(Encoding.UTF8.GetByteCount(fileName) <= 255, $"The name {FuzzText.Escape(fileName)} is longer than 255 bytes.");
        FuzzAssert.True(fileName.All(c => c >= ' ' && !"<>:\"/\\|?*".Contains(c, StringComparison.Ordinal)), $"The name {FuzzText.Escape(fileName)} has a character that is not valid on Windows.");
        FuzzAssert.True(fileName[^1] is not ('.' or ' '), $"Windows removes the last character of {FuzzText.Escape(fileName)}.");
        FuzzAssert.False(IsDeviceName(fileName), $"The name {FuzzText.Escape(fileName)} is the one of a device.");
        FuzzAssert.True(SnapshotFileName.TryParseVerified(fileName, out var name, out _), $"The name {FuzzText.Escape(fileName)} is not the one of a verified file.");

        // An extension that has a marker is not supported, see SnapshotFileName
        if (!context.Extension!.Contains("verified", StringComparison.OrdinalIgnoreCase) && !context.Extension.Contains("actual", StringComparison.OrdinalIgnoreCase))
        {
            var actualFileName = SnapshotFileName.GetActualFileName(fileName);
            FuzzAssert.True(actualFileName is not null, $"The verified file {FuzzText.Escape(fileName)} has no actual file.");
            CheckActualFileName(fileName, actualFileName);

            // The files of an assertion are found by the hash in their name
            var hashedName = SnapshotSettings.GetHashedSnapshotName(context);
            var isHashed = !name.StartsWith(hashedName.Stem, StringComparison.Ordinal) || (name.Length > hashedName.Stem.Length + 8 && name[hashedName.Stem.Length..].StartsWith("_" + hashedName.Hash, StringComparison.Ordinal));
            var parsedNames = new List<SnapshotHashedName>();
            SnapshotHashedName.Parse(name.ToString(), parsedNames);
            FuzzAssert.True(!isHashed || parsedNames.Exists(hashedName.Matches), $"The hash of {FuzzText.Escape(fileName)} is not found.");
        }

        return fileName;
    }

    private static void CheckActualFileName(string verifiedFileName, string actualFileName)
    {
        FuzzAssert.Equal(verifiedFileName, SnapshotFileName.GetVerifiedFileName(actualFileName), "The verified file of the actual file is another file.");
        FuzzAssert.Equal(actualFileName, SnapshotFileName.GetActualFileName(verifiedFileName), "The actual file of the verified file is another file.");
        FuzzAssert.Equal(expected: null, SnapshotFileName.GetVerifiedFileName(verifiedFileName), "The verified file is taken for an actual file.");
        FuzzAssert.Equal(expected: null, SnapshotFileName.GetActualFileName(actualFileName), "The actual file is taken for a verified file.");
    }

    private static bool IsDeviceName(string fileName)
    {
        var name = fileName.Split('.')[0].ToUpperInvariant();
        return name is "CON" or "PRN" or "AUX" or "NUL" || (name.Length is 4 && name[..3] is "COM" or "LPT" && name.Length is 4 && "0123456789\u00B9\u00B2\u00B3".Contains(name[3], StringComparison.Ordinal));
    }

    private static object? ReadArgument(int kind, ref ReadOnlySpan<byte> data) => kind switch
    {
        0 or 1 => ReadNullableText(ref data),
        2 => new List<string?> { ReadNullableText(ref data) },
        _ => new[] { ReadNullableText(ref data), ReadNullableText(ref data) },
    };

    // The byte 1 at the start of a text stands for null
    private static string? ReadNullableText(ref ReadOnlySpan<byte> data)
    {
        var text = ReadText(ref data);
        return text is "\u0001" ? null : text;
    }

    private static bool AreEqual(object? first, object? second) => (first, second) switch
    {
        (IReadOnlyList<object?> firstList, IReadOnlyList<object?> secondList) => firstList.Count == secondList.Count && firstList.Zip(secondList).All(item => AreEqual(item.First, item.Second)),
        _ => Equals(first, second),
    };

    private static SnapshotTestContext.FormattedArguments Format(CultureInfo culture, object?[] arguments)
    {
        var currentCulture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = culture;
        try
        {
            var result = SnapshotTestContext.FormatArguments(arguments);
            FuzzAssert.True(ReferenceEquals(culture, CultureInfo.CurrentCulture), "The current culture is not restored.");
            return result;
        }
        finally
        {
            CultureInfo.CurrentCulture = currentCulture;
        }
    }

    private static CultureInfo CreateCultureWithDecimalComma()
    {
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        culture.NumberFormat.NegativeSign = "~";
        return culture;
    }

    private static void CheckComparison(byte[] first, byte[] second)
    {
        var firstData = new SnapshotData("txt", first);
        var secondData = new SnapshotData("txt", second);
        var expected = Normalize(first).AsSpan().SequenceEqual(Normalize(second));
        FuzzAssert.Equal(expected, TextSnapshotComparer.Instance.Equals(firstData, secondData), "The comparison is not the one of the normalized texts.");
        FuzzAssert.Equal(expected, TextSnapshotComparer.Instance.Equals(secondData, firstData), "The comparison is not symmetric.");
    }

    private static byte[] Normalize(byte[] data)
    {
        // A Latin-1 character is a byte, so the text can be invalid UTF-8
        var text = Encoding.Latin1.GetString(data is [0xEF, 0xBB, 0xBF, ..] ? data[3..] : data);
        return Encoding.Latin1.GetBytes(text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n'));
    }

    /// <summary>Splits a text at its <c>\r\n</c>, <c>\r</c> and <c>\n</c>, one character at a time.</summary>
    private static List<(string Text, string EndOfLine)> GetLines(string text)
    {
        var result = new List<(string Text, string EndOfLine)>();
        var line = new StringBuilder();
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] is not ('\r' or '\n'))
            {
                line.Append(text[i]);
                continue;
            }

            var endOfLine = text[i] is '\r' && i + 1 < text.Length && text[i + 1] is '\n' ? "\r\n" : text[i].ToString();
            result.Add((line.ToString(), endOfLine));
            line.Clear();
            i += endOfLine.Length - 1;
        }

        if (line.Length > 0)
        {
            result.Add((line.ToString(), ""));
        }

        return result;
    }

    private static byte[] Join(ReadOnlySpan<byte> prefix, params ReadOnlySpan<string> texts)
    {
        var result = new List<byte>([.. prefix]);
        for (var i = 0; i < texts.Length; i++)
        {
            if (i > 0)
            {
                result.Add(Separator);
            }

            result.AddRange(FuzzText.Encode(texts[i]));
        }

        return [.. result];
    }

    private static IEnumerable<(string Name, byte[] Data)> GetNameSeeds()
    {
        yield return ("simple", Join([0, 96, 0], "txt", "C", "M", "N"));
        yield return ("sanitized", Join([0, 96, 0], "g.cs", "C", "Case_a/b", "Case_a?b"));
        yield return ("path", Join([0, 96, 0], "txt", "", "../../a", "..\\..\\a"));
        yield return ("devices", Join([0, 96, 0], "txt", "", "NUL", "NUL.report"));
        yield return ("device-superscript", Join([0, 96, 0], "txt", "", "COM\u00B9.a", "lpt0"));
        yield return ("markers", Join([1, 96, 0], "txt", "Parse", "actual.value", "a.verified.b.ACTUAL.c"));
        yield return ("reserved", Join([2, 96, 0], ".json", "Ns.C", "a.verified", "a.actual"));
        yield return ("long", Join([0x80, 18, 200], "txt", "C", new string('n', 200), new string('n', 201)));
        yield return ("long-utf8", Join([0x80, 255, 1], "txt", "C", new string('\u540d', 90), new string('\u540d', 91)));
        yield return ("long-extension", Join([0, 0, 0], new string('e', 60), "C", "M", "N"));
        yield return ("extension-dots", Join([0, 96, 0], "..a..", "C", "M", ""));
        yield return ("empty", Join([0, 96, 0], "", "", "", "_"));
        yield return ("index", Join([0x80, 96, 1], "txt", "C", "M_1", "M"));
        yield return ("already-hashed", Join([0x80, 96, 1], "txt", "", "M_0123abcd", "M_12345678_1"));
        yield return ("hash-of-the-other-name", Convert.FromHexString("5F3074FF43FF435F3061376163666463FF435F"));
        yield return ("class-included", Join([1, 96, 0], "txt", "C", "C_M", "M"));
        yield return ("unpaired-surrogates", Join([0, 96, 0], "txt", "C", "a\ud800", "a\udc12"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileNameSeeds()
    {
        foreach (var name in new[] { "C_M.verified.txt", "C_M.actual.g.cs", "Parse.actual.value.verified.txt", "a.verified.b.verified.txt", "a.verified.actual.txt", "a.actual.verified.txt", "a.verified.b.actual.", ".verified.txt", "a.verified.", "a.VERIFIED.txt", "C_M_0a1b2c3d", "C_M_0a1b2c3d~2_1", "C_12345678_12345678", "_0a1b2c3d", "a_0a1b2c3d~", "" })
        {
            yield return FuzzSeed.FromText(name.Length is 0 ? "empty" : name.Replace('.', '-').Replace('~', '-'), name);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetArgumentSeeds()
    {
        yield return ("one", Join([0, 0, 6, 0], "a", "b"));
        yield return ("null", Join([0, 0, 6, 0], "\u0001", "null"));
        yield return ("quoted-null", Join([0, 0, 6, 0], "null", "\"null\""));
        yield return ("two", Join([1, 0, 6, 0], "a_b", "a", "c", "b_c"));
        yield return ("list", Join([0, 3, 0xFB, 0xFF], "a", "\u0001", "a", "null"));
        yield return ("list-quotes", Join([0, 2, 6, 0], "a\", \"b", "a"));
        yield return ("three", Join([2, 0b11_10_00, 0, 0], "a", "b", "c", "d", "e", "f", "g", "h"));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextSeeds()
    {
        yield return ("line-endings", Join([], "a\r\nb\rc\n", "a\nb\nc\r\n"));
        yield return ("different-line-count", Join([], "a\n\nb", "a\r\nb"));
        yield return ("carriage-returns", Join([], "a\r\r\n", "a\n\n"));
        yield return ("byte-order-mark", Join([], "\uFEFFa", "a"));
        yield return ("two-byte-order-marks", Join([], "\uFEFF\uFEFFa", "\uFEFFa"));
        yield return ("last-line-ending", Join([], "a\n", "a"));
        yield return ("not-utf8", Join([], "a\ud800\nb", "a\udc00\nb"));
        yield return ("empty", []);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetTextDiffSeeds()
    {
        yield return ("changed-line", Join([50], "Id: 1\nName: John\nRole: Admin", "Id: 1\nName: Jane\nRole: Admin"));
        yield return ("line-endings", Join([50], "\uFEFFa\r\nb\rc", "a\nB\nc"));
        yield return ("added-line", Join([50], "a", "a\nb"));
        yield return ("last-line-ending", Join([50], "a", "a\n"));
        yield return ("empty", Join([50], "", "a"));
        yield return ("trailing-whitespace", Join([50], "a\nb\n", "a\nb \n"));
        yield return ("control-characters", Join([50], "a\tb", "a\t\0\u001B\u007F"));
        yield return ("two-hunks", Join([50], "1\n2\n3\n4\n5\n6\n7\n8\n9", "0\n2\n3\n4\n5\n6\n7\n8\n0"));
        yield return ("small-budget", Join([3], "1\n2\n3\n4\n5\n6\n7\n8\n9", "0\n2\n3\n4\n5\n6\n7\n8\n0"));
        yield return ("budget-without-last-context", Join([4], "\uFEFFa\r\nb\rc", "a\nB\nc"));
        yield return ("no-budget", Join([0], "a", "b"));
        yield return ("truncated", Join([255], string.Concat(Enumerable.Repeat("a\n", 100)), "b"));
        yield return ("long-line", Join([50], new string('a', 300) + "1" + new string('b', 300), new string('a', 300) + "2" + new string('b', 300)));
        yield return ("long-line-surrogates", Join([50], string.Concat(Enumerable.Repeat("\ud83d\ude00", 200)) + "1", string.Concat(Enumerable.Repeat("\ud83d\ude00", 200)) + "2"));
        yield return ("not-utf8", [50, (byte)'a', 0x80, Separator, (byte)'a', 0x81]);
    }

    private static IEnumerable<(string Name, byte[] Data)> GetScrubberSeeds()
    {
        yield return ("lines", Join([0], "line2", "Line1\nLine2\r\nLine3"));
        yield return ("last-line", Join([1], "Line2", "Line1\nLine2"));
        yield return ("end-anchor", Join([3], "Line2", "Line2\rLine2a\n\nLine2"));
        yield return ("no-match", Join([0], "x", "Line1\u2028Line2\fLine3\n"));
        yield return ("words", Join([0], "runner", "/home/runner/work xunit.runner.visualstudio Runner@host\nrunner."));
        yield return ("word-at-end-of-line", Join([0], "a", "a.\nb a-\r\na"));
        yield return ("multi-line-search", Join([0], "a\nb", "a\nb"));
        yield return ("empty-search", Join([0], "", "a\nb"));
        yield return ("empty-text", Join([0], "a", ""));
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEncodingSeeds()
    {
        yield return FuzzSeed.FromText("text", "h\u00e9llo \u540d");
        yield return FuzzSeed.FromText("pair", "\ud83d\ude00");
        yield return FuzzSeed.FromText("high", "a\ud800");
        yield return FuzzSeed.FromText("low", "a\udc12b");
        yield return FuzzSeed.FromText("reversed-pair", "\ude00\ud83d\ud83d\ude00");
        yield return FuzzSeed.FromText("byte-order-mark", "\uFEFFa");
        yield return FuzzSeed.FromText("empty", "");
    }

    private sealed record Value(double Number, object?[] Items)
    {
        // The arrays do not override ToString
        public override string ToString() => $"{Number} {Items.Length}";
    }
}
