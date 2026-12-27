using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Hashing;
using System.Runtime.InteropServices;
using Meziantou.Framework.SnapshotTesting.SnapshotUpdateStrategies;
using Meziantou.Framework.SnapshotTesting.Utils;

namespace Meziantou.Framework.SnapshotTesting;

internal static class SnapshotEngine
{
    private const string ApprovalToolPackageName = "Meziantou.Framework.SnapshotTesting.Tool";

    private static readonly UTF8Encoding Utf8WithoutBomExceptionFallback = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private static readonly ConcurrentDictionary<FullPath, VerifiedSnapshotFileCache> VerifiedSnapshotFiles = new();

    // The precision of a directory timestamp: see GetVerifiedSnapshotFiles. FAT stores timestamps with a 2-second precision,
    // and the other file systems take them from a clock that only advances every few milliseconds.
    private static readonly TimeSpan DirectoryTimestampPrecision = TimeSpan.FromSeconds(2);

    // The types whose snapshots a serializer stores in another format: a text snapshot can be a source file (Roslyn), and
    // the frames of a GIF file, the representations of an ICO file and the pages of a PDF document are PNG files.
    private static readonly string[] TypesStoredInAnotherFormat = [SnapshotType.None.Type, SnapshotType.Default.Type, SnapshotType.Gif.Type, SnapshotType.Ico.Type, SnapshotType.Pdf.Type];

    // The actual files this process wrote, so it can tell its own leftovers from the files another process just wrote.
    private static readonly ConcurrentDictionary<FullPath, WrittenActualFile> WrittenActualFiles = new();

    // The diff file this process wrote for each actual file. Its content is in WrittenActualFiles.
    private static readonly ConcurrentDictionary<FullPath, FullPath> WrittenDiffFiles = new();
    private static readonly DateTime StaleActualFileTimeLimitUtc = GetStaleActualFileTimeLimitUtc();

    public static void Validate(SnapshotType? type, object? value, SnapshotSettings settings, string? filePath, int lineNumber, string? memberName, SnapshotTestContext? testContext)
    {
        ArgumentNullException.ThrowIfNull(settings);

        testContext ??= SnapshotTestContext.Get();
        var callerContext = SnapshotCallerContext.Create(filePath, lineNumber, memberName, testContext);
        Validate(type, value, settings, callerContext, testContext);
    }

    /// <summary>
    /// Reads <paramref name="stream" /> asynchronously, from its current position, and validates its content like
    /// <see cref="Validate(SnapshotType?, object?, SnapshotSettings, string?, int, string?, SnapshotTestContext?)" />
    /// validates a stream. The stream is neither rewound nor disposed.
    /// </summary>
    /// <remarks>
    /// Everything that identifies the caller is captured before the first await: the continuation no longer has the
    /// frames of the test on its call stack. No file is read or written until the stream is fully read, so a canceled
    /// or failed read leaves the snapshots untouched.
    /// </remarks>
    public static async Task ValidateAsync(SnapshotType? type, Stream stream, SnapshotSettings settings, string? filePath, int lineNumber, string? memberName, SnapshotTestContext? testContext, CancellationToken cancellationToken)
    {
        testContext ??= SnapshotTestContext.Get();
        var callerContext = SnapshotCallerContext.Create(filePath, lineNumber, memberName, testContext);
        callerContext.CaptureCallStack();

        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        // The buffered content goes through the serializers as a stream, so a serializer registered for streams
        // applies as it does for the synchronous overloads.
        Validate(type, buffer, settings, callerContext, testContext);
    }

    /// <summary>
    /// Enumerates <paramref name="values" /> asynchronously and validates the items as a list. The serializers see a
    /// <see cref="List{T}" />, which the human-readable serializer writes as it writes the asynchronous sequence.
    /// </summary>
    /// <remarks>
    /// As for streams, the caller is captured before the first await, and no file is read or written until the
    /// sequence is fully enumerated.
    /// </remarks>
    public static async Task ValidateAsync<T>(SnapshotType? type, IAsyncEnumerable<T> values, SnapshotSettings settings, string? filePath, int lineNumber, string? memberName, SnapshotTestContext? testContext, CancellationToken cancellationToken)
    {
        testContext ??= SnapshotTestContext.Get();
        var callerContext = SnapshotCallerContext.Create(filePath, lineNumber, memberName, testContext);
        callerContext.CaptureCallStack();

        var items = new List<T>();
        await foreach (var item in values.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            items.Add(item);
        }

        Validate(type, items, settings, callerContext, testContext);
    }

    private static void Validate(SnapshotType? type, object? value, SnapshotSettings settings, SnapshotCallerContext callerContext, SnapshotTestContext testContext)
    {
        type ??= SnapshotType.Default;
        var serialized = Serialize(settings, type, value);

        if (serialized is null || serialized.Count == 0)
            throw new SnapshotException($"The serializer of the '{type.DisplayName}' snapshot returned no data for a value of type '{value?.GetType().FullName ?? "null"}'. A serializer must return at least one '{nameof(SnapshotData)}'.");

        List<SnapshotFile> actualFiles;
        SnapshotNameOwner? owner;
        HashedAssertion? hashedAssertion;
        try
        {
            actualFiles = BuildActualFiles(settings, callerContext, type, serialized, testContext, out owner, out hashedAssertion);
        }
        finally
        {
            // The strategies are the only consumers of the call stack, and they have all run by now.
            callerContext.Freeze();
        }

        var expectedFilePaths = DiscoverExpectedFilePaths(actualFiles, owner, hashedAssertion, out var ambiguousFilePaths, out var filesWithADifferentCase, out var listedFiles);
        var caseReport = RenameFilesWithADifferentCase(settings, callerContext, filesWithADifferentCase);

        // Renaming a file changes the directory, so the listing no longer describes it.
        if (filesWithADifferentCase.Count > 0)
        {
            listedFiles = null;
        }

        var expectedFiles = LoadSnapshotFiles(expectedFilePaths, listedFiles);

        var comparison = Compare(settings, type, actualFiles, expectedFiles);
        var filesToUpdate = BuildSnapshotFilesToUpdate(actualFiles, comparison.PathsToUpdate);
        DeleteStaleActualSnapshots(actualFiles, comparison, ambiguousFilePaths, listedFiles);
        WriteActualSnapshots(filesToUpdate);
        var diffPaths = WriteDiffFiles(filesToUpdate, comparison.Diffs, listedFiles);

        if (!comparison.HasDifferences && !settings.ForceUpdateSnapshots)
        {
            ThrowCaseReport(settings, caseReport);
            return;
        }

        if (!settings.SnapshotUpdateStrategy.CanUpdateSnapshotInternal(settings, callerContext.SourceFilePath, comparison.ExpectedSummary, comparison.ActualSummary))
        {
            if (comparison.HasDifferences)
            {
                ThrowAssertion(AppendUpdatesDisabledReason(settings, AppendCaseReport(BuildMessage(comparison, diffPaths, snapshotsUpdated: false), caseReport)));
            }

            ThrowCaseReport(settings, caseReport);
            return;
        }

        if (settings.ForceUpdateSnapshots)
        {
            // WriteActualSnapshots only wrote the files that differ. A forced update consumes every actual
            // file, so the ones whose snapshot already matched must be written too: otherwise the update
            // either fails on a missing file or promotes whatever an earlier failed run left there.
            var writtenPaths = new HashSet<FullPath>(filesToUpdate.Select(item => item.VerifiedPath));
            var remainingFiles = BuildSnapshotFilesToUpdate(actualFiles, [.. actualFiles.Select(item => item.FilePath).Where(path => !writtenPaths.Contains(path))]);
            WriteActualSnapshots(remainingFiles);
            filesToUpdate.AddRange(remainingFiles);
        }

        ApplySnapshotUpdates(settings, filesToUpdate, ExcludeAmbiguousPaths(comparison.ExtraPaths, ambiguousFilePaths));

        if (comparison.HasDifferences && settings.SnapshotUpdateStrategy.MustReportError(settings, callerContext.SourceFilePath))
        {
            // Overwrite replaced the verified files: the guidance to approve them no longer applies.
            var snapshotsUpdated = settings.SnapshotUpdateStrategy is AlwaysStrategy;
            ThrowAssertion(AppendCaseReport(BuildMessage(comparison, diffPaths, snapshotsUpdated), caseReport));
        }

        ThrowCaseReport(settings, caseReport);
    }

    /// <summary>
    /// Renames the verified files whose name differs from the name of the snapshot by case only, when the strategy allows
    /// updates, and returns the difference to report, if any.
    /// </summary>
    /// <remarks>
    /// Renaming a test by case only - <c>ValidateUrl</c> to <c>ValidateURL</c> - leaves the file named after the old
    /// name. On a case-insensitive file system (the default on Windows and macOS) the file is still found and the test
    /// passes, and on Linux the snapshot is missing. The file is renamed when the strategy allows updates; otherwise the
    /// difference is reported, even when the content matches, so it is not only noticed on a case-sensitive CI agent.
    /// </remarks>
    private static CaseReport? RenameFilesWithADifferentCase(SnapshotSettings settings, SnapshotCallerContext callerContext, IReadOnlyList<SnapshotFileRename> files)
    {
        if (files.Count == 0)
            return null;

        var existingSummary = FormatSummary(files.Select(static file => file.ExistingPath));
        var expectedSummary = FormatSummary(files.Select(static file => file.ExpectedPath));
        if (!settings.SnapshotUpdateStrategy.CanUpdateSnapshotInternal(settings, callerContext.SourceFilePath, existingSummary, expectedSummary))
            return new CaseReport(BuildCaseMessage(files, renamed: false), Renamed: false);

        foreach (var file in files)
        {
            RenameFileCase(file.ExistingPath, file.ExpectedPath);
        }

        if (!settings.SnapshotUpdateStrategy.MustReportError(settings, callerContext.SourceFilePath))
            return null;

        return new CaseReport(BuildCaseMessage(files, renamed: true), Renamed: true);
    }

    private static void RenameFileCase(FullPath existingPath, FullPath expectedPath)
    {
        // A case-insensitive file system may refuse to rename a file to its own name with a different case, so the
        // file goes through a temporary name. That name matches neither the verified nor the actual naming pattern.
        var temporaryPath = existingPath.Parent / ("." + Guid.NewGuid().ToString("N") + ".snapshot.tmp");
        try
        {
            File.Move(existingPath, temporaryPath);
        }
        catch (FileNotFoundException)
        {
            // Another process validating the same snapshot renamed it first.
            return;
        }
        finally
        {
            InvalidateVerifiedSnapshotFiles(existingPath.Parent);
        }

        try
        {
            File.Move(temporaryPath, expectedPath);
        }
        catch
        {
            try
            {
                File.Move(temporaryPath, existingPath);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }

            throw;
        }
    }

    private static string BuildCaseMessage(IReadOnlyList<SnapshotFileRename> files, bool renamed)
    {
        var sb = new StringBuilder();
        sb.AppendLine(renamed
            ? "Snapshot files were renamed, as their name differed from the snapshot name by case only:"
            : "Snapshot file names differ from the snapshot name by case only:");
        foreach (var file in files.OrderBy(static file => file.ExpectedPath.Value, StringComparer.Ordinal))
        {
            sb.Append("  * ").Append(file.ExistingPath.Value).Append(" => ").AppendLine(file.ExpectedPath.Name);
        }

        if (!renamed)
        {
            sb.AppendLine();
            sb.AppendLine("On a case-insensitive file system (the default on Windows and macOS) the snapshot is still found, but on a case-sensitive one (Linux) it is missing.");
            sb.AppendLine("Rename each file, or re-run the test with the environment variable SNAPSHOTTESTING_STRATEGY=Overwrite (or OverwriteWithoutFailure) to rename them automatically.");
        }

        return sb.ToString().TrimEnd();
    }

    private static string AppendCaseReport(string message, CaseReport? caseReport)
    {
        if (caseReport is null)
            return message;

        return message + Environment.NewLine + Environment.NewLine + caseReport.Value.Message;
    }

    private static void ThrowCaseReport(SnapshotSettings settings, CaseReport? caseReport)
    {
        if (caseReport is not { } report)
            return;

        ThrowAssertion(report.Renamed ? report.Message : AppendUpdatesDisabledReason(settings, report.Message));
    }

    private static IReadOnlyList<SnapshotData> Serialize(SnapshotSettings settings, SnapshotType type, object? value)
    {
        var data = settings.Serializers.Serialize(type, value).Data;
        if (settings.Scrubbers.Count == 0)
            return data;

        var result = new List<SnapshotData>(data.Count);
        foreach (var snapshotData in data)
        {
            result.Add(ApplyScrubbers(type, snapshotData, settings.Scrubbers));
        }

        return result;
    }

    /// <summary>
    /// Applies the scrubbers to a text snapshot. Scrubbers work on lines of text, so a snapshot stored in a binary
    /// format (<c>png</c>, <c>bin</c>, ...) is left untouched, even when its bytes happen to be valid UTF-8. A format
    /// that is neither a known text format nor a known binary one is scrubbed when its content is UTF-8 text.
    /// </summary>
    private static SnapshotData ApplyScrubbers(SnapshotType type, SnapshotData snapshotData, IList<Scrubber> scrubbers)
    {
        var extension = ResolveSnapshotExtension(type, snapshotData);
        if (SnapshotType.IsKnownBinaryType(extension))
            return snapshotData;

        string text;
        try
        {
            text = Utf8WithoutBomExceptionFallback.GetString(snapshotData.Data);
        }
        catch (DecoderFallbackException ex)
        {
            if (!SnapshotType.IsKnownTextType(extension))
                return snapshotData;

            throw new SnapshotException($"Snapshot scrubbers can only be applied to UTF-8 text snapshots, and the '{extension}' snapshot is not valid UTF-8.", ex);
        }

        // Scrubbers work on lines, and a byte order mark would be part of the first one: a pattern anchored at the start
        // of a line would not match it. The text comparer ignores a leading byte order mark, so it is not restored.
        if (text.StartsWith('\uFEFF', StringComparison.Ordinal))
        {
            text = text[1..];
        }

        foreach (var scrubber in scrubbers)
        {
            text = scrubber.Scrub(text);
        }

        return new SnapshotData(snapshotData.Extension, SnapshotEncoding.GetBytes(text));
    }

    private static SnapshotComparisonResult Compare(SnapshotSettings settings, SnapshotType type, List<SnapshotFile> actualFiles, Dictionary<FullPath, SnapshotData> expectedFiles)
    {
        // A single snapshot compared with its verified file is what every test does, and the bookkeeping
        // below - two dictionaries, three sets and a couple of LINQ passes - is only needed to describe a
        // difference between two sets of files. Both outcomes are decided here so that a mismatch does not
        // run the comparer a second time on the same pair.
        if (actualFiles.Count == 1 && expectedFiles.Count == 1)
        {
            var actualFile = actualFiles[0];
            if (expectedFiles.TryGetValue(actualFile.FilePath, out var expectedData))
            {
                var comparer = GetComparer(settings, type, actualFile.Data);
                if (comparer.Equals(expectedData, actualFile.Data, out var mismatchReason))
                    return SnapshotComparisonResult.NoDifference;

                // The two sets hold the same single path, so its content is the only thing that can differ.
                FullPath[] changedPath = [actualFile.FilePath];
                var summary = FormatSummary(changedPath);
                var mismatchReasons = mismatchReason is null ? null : new Dictionary<FullPath, string> { [actualFile.FilePath] = mismatchReason };
                var diffs = comparer.CreateDiff(expectedData, actualFile.Data) is { } diff ? new Dictionary<FullPath, SnapshotData> { [actualFile.FilePath] = diff } : null;
                var textDifferences = settings.ShowTextDiff && comparer is TextSnapshotComparer ? new Dictionary<FullPath, TextDifference> { [actualFile.FilePath] = new(expectedData, actualFile.Data) } : null;
                return new SnapshotComparisonResult(HasDifferences: true, mismatchReasons, diffs, textDifferences, summary, summary, changedPath, [], [], changedPath);
            }
        }

        var actualByPath = actualFiles.ToDictionary(item => item.FilePath, item => item.Data);
        var expectedPaths = new HashSet<FullPath>(expectedFiles.Keys);
        var actualPaths = new HashSet<FullPath>(actualByPath.Keys);

        var missingPaths = actualPaths.Where(path => !expectedPaths.Contains(path)).ToArray();
        var extraPaths = expectedPaths.Where(path => !actualPaths.Contains(path)).ToArray();

        var changedPaths = new List<FullPath>();
        Dictionary<FullPath, string>? changedPathReasons = null;
        Dictionary<FullPath, SnapshotData>? changedPathDiffs = null;
        Dictionary<FullPath, TextDifference>? changedPathTextDifferences = null;
        foreach (var path in expectedPaths.Intersect(actualPaths))
        {
            var actualData = actualByPath[path];
            var comparer = GetComparer(settings, type, actualData);
            if (!comparer.Equals(expectedFiles[path], actualData, out var mismatchReason))
            {
                changedPaths.Add(path);
                if (mismatchReason is not null)
                {
                    (changedPathReasons ??= [])[path] = mismatchReason;
                }

                if (comparer.CreateDiff(expectedFiles[path], actualData) is { } diff)
                {
                    (changedPathDiffs ??= [])[path] = diff;
                }

                if (settings.ShowTextDiff && comparer is TextSnapshotComparer)
                {
                    (changedPathTextDifferences ??= [])[path] = new(expectedFiles[path], actualData);
                }
            }
        }

        if (missingPaths.Length == 0 && extraPaths.Length == 0 && changedPaths.Count == 0)
        {
            return SnapshotComparisonResult.NoDifference;
        }

        FullPath[] changedPathArray = [.. changedPaths];
        var pathsToUpdate = missingPaths.Concat(changedPaths).Distinct().ToArray();
        return new SnapshotComparisonResult(HasDifferences: true, changedPathReasons, changedPathDiffs, changedPathTextDifferences, FormatSummary(expectedPaths), FormatSummary(actualPaths), changedPathArray, missingPaths, extraPaths, pathsToUpdate);
    }

    /// <summary>
    /// Resolves the comparer for a snapshot file. A serializer may store a different format than the one that
    /// was requested - an animated GIF becomes PNG frames, a source generator result becomes C# files - and
    /// the comparison is about the bytes that ended up on disk:
    /// <list type="number">
    /// <item>a comparer registered for the stored format wins;</item>
    /// <item>a custom comparer registered for the requested type applies next, so an explicit registration for it
    /// still applies when nothing is registered for the stored format;</item>
    /// <item>otherwise, the text or binary default is chosen from the stored format. The comparers registered for
    /// <see cref="SnapshotType.Default" /> and <see cref="SnapshotType.None" />, and the built-in comparers, are
    /// these defaults: the text comparer must not accept different binary bytes, and the byte comparer must not
    /// reject text whose line endings changed.</item>
    /// </list>
    /// </summary>
    private static ISnapshotComparer GetComparer(SnapshotSettings settings, SnapshotType requestedType, SnapshotData data)
    {
        if (string.IsNullOrEmpty(data.Extension))
            return settings.Comparers.Get(requestedType);

        var storedType = SnapshotType.Create(data.Extension);
        if (storedType == requestedType)
            return settings.Comparers.Get(requestedType);

        if (settings.Comparers.TryGet(storedType, out var storedComparer))
            return storedComparer;

        if (requestedType != SnapshotType.Default && requestedType != SnapshotType.None &&
            settings.Comparers.TryGet(requestedType, out var requestedComparer) &&
            requestedComparer is not TextSnapshotComparer and not ByteArraySnapshotComparer)
        {
            return requestedComparer;
        }

        return settings.Comparers.Get(storedType);
    }

    /// <summary>Describes the differences between the snapshots and the verified files, and how to resolve them.</summary>
    /// <param name="comparison">The differences to describe.</param>
    /// <param name="diffPaths">The diff files that were written, by verified file.</param>
    /// <param name="snapshotsUpdated">Indicates whether the strategy already replaced the verified files with the actual content.</param>
    private static string BuildMessage(SnapshotComparisonResult comparison, Dictionary<FullPath, FullPath>? diffPaths, bool snapshotsUpdated)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Snapshots do not match.");

        if (comparison.ChangedPaths.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Changed snapshot files:");
            var remainingDiffLines = TextSnapshotDiffFormatter.MaxLinesPerMessage;
            foreach (var path in comparison.ChangedPaths.OrderBy(static p => p.Value, StringComparer.Ordinal))
            {
                AppendVerifiedAndActualPaths(sb, '*', path);

                // The diff file is deleted when the strategy promotes the actual file
                if (diffPaths is not null && diffPaths.TryGetValue(path, out var diffPath) && File.Exists(diffPath))
                {
                    sb.Append("    Diff:     ").AppendLine(diffPath.Value);
                }

                // The comparer's explanation, such as a similarity score that did not reach its threshold
                if (comparison.MismatchReasons is not null && comparison.MismatchReasons.TryGetValue(path, out var mismatchReason))
                {
                    sb.Append("    ").AppendLine(mismatchReason);
                }

                if (comparison.TextDifferences is not null && comparison.TextDifferences.TryGetValue(path, out var textDifference))
                {
                    TextSnapshotDiffFormatter.Append(sb, "    ", textDifference.Expected, textDifference.Actual, ref remainingDiffLines);
                }
            }
        }

        if (comparison.MissingPaths.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("New snapshot files (no verified file exists yet):");
            foreach (var path in comparison.MissingPaths.OrderBy(static p => p.Value, StringComparer.Ordinal))
            {
                AppendVerifiedAndActualPaths(sb, '+', path);
            }
        }

        if (comparison.ExtraPaths.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Obsolete snapshot files (the test no longer produces them):");
            foreach (var path in comparison.ExtraPaths.OrderBy(static p => p.Value, StringComparer.Ordinal))
            {
                // Nothing produces this file anymore, so there is no actual file to compare it with.
                sb.Append("  - ").AppendLine(path.Value);
            }
        }

        sb.AppendLine();
        if (snapshotsUpdated)
        {
            AppendUpdatedGuidance(sb);
        }
        else
        {
            AppendResolutionGuidance(sb, comparison);
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendVerifiedAndActualPaths(StringBuilder sb, char marker, FullPath verifiedPath)
    {
        sb.Append("  ").Append(marker).Append(" Verified: ").AppendLine(verifiedPath.Value);
        sb.Append("    Actual:   ").AppendLine(GetActualSnapshotPath(verifiedPath).Value);
    }

    private static void AppendResolutionGuidance(StringBuilder sb, SnapshotComparisonResult comparison)
    {
        sb.AppendLine("Resolution guidance:");
        if (comparison.PathsToUpdate.Count > 0)
        {
            if (comparison.ChangedPaths.Count > 0)
            {
                sb.AppendLine("  - Compare each Verified/Actual pair listed above, for example in a diff tool.");
            }

            sb.AppendLine("  - If the actual content is correct, approve it: rename each .actual file to its .verified file, replacing the existing one.");
            if (GetApprovalToolFolders(comparison.PathsToUpdate) is { } folders)
            {
                sb.AppendLine("    To approve them from the command line, install (or update) the approval tool, then run it on the snapshot folder:");
                sb.Append("      dotnet tool update --global ").AppendLine(ApprovalToolPackageName);
                foreach (var folder in folders)
                {
                    sb.Append("      ").Append(ApprovalToolPackageName).Append(" approve --folder \"").Append(folder.Value).AppendLine("\"");
                }

                sb.AppendLine("    The tool approves every .actual file of the folder, including those of other failed tests.");
            }

            sb.AppendLine("    You can also re-run the test with the environment variable SNAPSHOTTESTING_STRATEGY=Overwrite (or OverwriteWithoutFailure) to update the .verified files automatically.");
            sb.AppendLine("  - If the verified content is correct, fix the code so that it produces the content of the .verified files again.");
        }

        if (comparison.ExtraPaths.Count > 0)
        {
            sb.AppendLine("  - Delete the obsolete .verified files listed above, or re-run the test with the environment variable SNAPSHOTTESTING_STRATEGY=Overwrite to delete them automatically.");
        }

        sb.AppendLine("  - Re-run the test.");
    }

    private static void AppendUpdatedGuidance(StringBuilder sb)
    {
        sb.AppendLine($"The .verified files were updated, as '{nameof(SnapshotSettings)}.{nameof(SnapshotSettings.SnapshotUpdateStrategy)}' is '{nameof(SnapshotUpdateStrategy.Overwrite)}':");
        sb.AppendLine("  - Review the changes, for example with 'git diff', and revert them if the previous content was correct.");
        sb.AppendLine("  - Re-run the test: it passes once the code produces the content of the .verified files.");
        sb.AppendLine($"  - To update snapshots without failing the test, use '{nameof(SnapshotUpdateStrategy.OverwriteWithoutFailure)}' (environment variable SNAPSHOTTESTING_STRATEGY=OverwriteWithoutFailure).");
    }

    /// <summary>
    /// Returns the folders to run the approval tool on, or <see langword="null" /> when the tool cannot approve every
    /// snapshot: it only looks for actual files in the <c>__snapshots__</c> folders, and only knows the default naming.
    /// </summary>
    private static List<FullPath>? GetApprovalToolFolders(IReadOnlyCollection<FullPath> verifiedPaths)
    {
        var folders = new List<FullPath>();
        foreach (var verifiedPath in verifiedPaths)
        {
            var folder = verifiedPath.Parent;
            if (!string.Equals(folder.Name, "__snapshots__", StringComparison.Ordinal))
                return null;

            var actualPath = GetActualSnapshotPath(verifiedPath);
            if (!string.Equals(SnapshotFileName.GetVerifiedFileName(actualPath.Name), verifiedPath.Name, StringComparison.Ordinal))
                return null;

            if (!folders.Contains(folder))
            {
                folders.Add(folder);
            }
        }

        folders.Sort(static (x, y) => string.CompareOrdinal(x.Value, y.Value));
        return folders;
    }

    /// <summary>
    /// Explains that the snapshot was not updated because the environment detection disabled updates. Without it, the
    /// guidance suggests re-running with an update strategy that the detection silently ignores.
    /// </summary>
    private static string AppendUpdatesDisabledReason(SnapshotSettings settings, string message)
    {
        if (!settings.AutoDetectContinuousEnvironment || ContinuousEnvironmentDetector.GetDetectedEnvironmentDescription() is not { } environment)
            return message;

        return message + Environment.NewLine + Environment.NewLine + ContinuousEnvironmentDetector.FormatUpdatesDisabledMessage(environment, SnapshotSettings.AutoDetectContinuousEnvironmentVariableName, nameof(SnapshotSettings));
    }

    private static string? FormatSummary(IEnumerable<FullPath> paths)
    {
        var items = paths.Select(static p => p.Value).OrderBy(static item => item, StringComparer.Ordinal).ToArray();
        if (items.Length == 0)
            return null;

        return string.Join('\n', items);
    }

    /// <param name="expectedPaths">Files to load. A file that does not exist is skipped.</param>
    /// <param name="listedFiles">
    /// Verified files of a directory, as listed while discovering the expected paths. A file that has exactly this name
    /// is read without checking first that it exists, which takes a file system call.
    /// </param>
    private static Dictionary<FullPath, SnapshotData> LoadSnapshotFiles(IEnumerable<FullPath> expectedPaths, ListedVerifiedFiles? listedFiles)
    {
        var result = new Dictionary<FullPath, SnapshotData>();
        foreach (var path in expectedPaths)
        {
            // A file the listing does not have may still exist, under a name differing by case on a case-insensitive
            // file system, or in another directory: only the file system can tell.
            var isListed = listedFiles is { } listed && listed.IsInDirectory(path) && ListedVerifiedFiles.HasFileName(listed.Files.FileNames, path);
            if (!isListed && !File.Exists(path))
                continue;

            // An extension may contain dots ('g.cs'), so it starts after the marker rather than at the last dot.
            string extension;
            if (SnapshotFileName.TryParseVerified(path.Name, out _, out var verifiedExtension))
            {
                extension = verifiedExtension.ToString();
            }
            else
            {
                extension = path.Extension;
                if (extension.Length > 0 && extension[0] == '.')
                {
                    extension = extension[1..];
                }
            }

            // Another process validating the same snapshot may be replacing the file right now
            byte[] content;
            try
            {
                content = SnapshotUpdateStrategy.ReadAllBytesWithRetry(path);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                continue;
            }

            result[path] = new SnapshotData(extension, content);
        }

        return result;
    }

    private static List<SnapshotFile> BuildActualFiles(
        SnapshotSettings settings,
        SnapshotCallerContext callerContext,
        SnapshotType type,
        IReadOnlyList<SnapshotData> serialized,
        SnapshotTestContext? testContext,
        out SnapshotNameOwner? owner,
        out HashedAssertion? hashedAssertion)
    {
        var result = BuildActualFilesForTestContext(settings, callerContext, type, serialized, testContext);
        var resultTestContext = testContext;
        var usesBuiltInNames = SnapshotSettings.UsesBuiltInSnapshotNames(settings);
        owner = usesBuiltInNames ? callerContext.GetNameOwner() : null;
        var isLegacyName = false;

        // Earlier versions derived some test names in ways that gave several tests the same name. The snapshot
        // files they created keep being used while the files for the current name do not exist, so the new naming
        // does not orphan the snapshots users already committed. The legacy name may be the current name of
        // another test - the string "null" was named like null - in which case that test owns the file.
        if (testContext is { LegacyTestName: not null } or { CurrentCultureTestName: not null } && !result.Exists(static file => File.Exists(file.FilePath)))
        {
            // The most recent rules come first
            ReadOnlySpan<string?> legacyTestNames = [testContext.CurrentCultureTestName, testContext.LegacyTestName];
            foreach (var legacyTestName in legacyTestNames)
            {
                if (legacyTestName is null)
                    continue;

                var legacyTestContext = testContext with { TestName = legacyTestName, CurrentCultureTestName = null, LegacyTestName = null };
                var legacyResult = BuildActualFilesForTestContext(settings, callerContext, type, serialized, legacyTestContext);
                if (legacyResult.Exists(static file => File.Exists(file.FilePath)) &&
                    (owner is null || GetSnapshotName(legacyResult) is not { } legacySnapshotName || !SnapshotNameRegistry.IsClaimedByAnotherTest(legacyResult[0].FilePath.Parent, legacySnapshotName, owner)))
                {
                    result = legacyResult;
                    resultTestContext = legacyTestContext;
                    isLegacyName = true;
                    break;
                }
            }
        }

        hashedAssertion = usesBuiltInNames ? GetHashedAssertion(settings, callerContext, type, result, resultTestContext) : null;

        if (owner is not null && GetSnapshotName(result) is { } snapshotName)
        {
            var directory = result[0].FilePath.Parent;
            SnapshotNameRegistry.Claim(directory, snapshotName, owner, isLegacyName);

            // The files of an assertion that produces several snapshots are named 'Name_0', 'Name_1', ...: the name of
            // each file is claimed too, so a test called 'Name_0' is reported instead of sharing the first file.
            if (result.Count > 1)
            {
                foreach (var file in result)
                {
                    if (file.FilePath.Parent == directory && GetVerifiedBaseName(file.FilePath) is { } fileName && !string.Equals(fileName, snapshotName, StringComparison.Ordinal))
                    {
                        SnapshotNameRegistry.Claim(directory, fileName, owner, isLegacyName);
                    }
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Returns the identity of the snapshots of the assertion when the default path strategy added a hash to the name of
    /// one of its files, or <see langword="null" /> otherwise. See <see cref="SnapshotHashedName" />.
    /// </summary>
    private static HashedAssertion? GetHashedAssertion(SnapshotSettings settings, SnapshotCallerContext callerContext, SnapshotType type, List<SnapshotFile> files, SnapshotTestContext? testContext)
    {
        // Parsing the names first avoids computing the hash, which may walk the call stack, for the names without one.
        var fileNames = new List<SnapshotHashedName>();
        foreach (var file in files)
        {
            if (GetVerifiedBaseName(file.FilePath) is { } baseName)
            {
                SnapshotHashedName.Parse(baseName, fileNames);
            }
        }

        if (fileNames.Count == 0)
            return null;

        var context = new SnapshotPathContext(callerContext, type, index: 0, files[0].Data.Extension, testContext, settings, files.Count);
        var hashedName = SnapshotSettings.GetHashedSnapshotName(context);
        return fileNames.Exists(hashedName.Matches) ? new HashedAssertion(hashedName, context) : null;
    }

    private static string? GetSnapshotName(List<SnapshotFile> files)
    {
        if (files.Count == 0 || GetVerifiedBaseName(files[0].FilePath) is not { } firstName)
            return null;

        return GetSnapshotName(firstName, files.Count);
    }

    private static List<SnapshotFile> BuildActualFilesForTestContext(
        SnapshotSettings settings,
        SnapshotCallerContext callerContext,
        SnapshotType type,
        IReadOnlyList<SnapshotData> serialized,
        SnapshotTestContext? testContext)
    {
        var result = new List<SnapshotFile>(serialized.Count);
        for (var index = 0; index < serialized.Count; index++)
        {
            var snapshotData = serialized[index];
            var extension = ResolveSnapshotExtension(type, snapshotData);
            var path = settings.SnapshotPathStrategy(new SnapshotPathContext(
                callerContext,
                type,
                index,
                extension,
                testContext,
                settings,
                serialized.Count));

            // Comparers receive the extension in the same form for both sides: without the leading dot, as the
            // verified file loaded from disk has it.
            if (!string.Equals(snapshotData.Extension, extension, StringComparison.Ordinal))
            {
                snapshotData = snapshotData with { Extension = extension };
            }

            result.Add(new SnapshotFile(path, snapshotData));
        }

        return result;
    }

    private static string ResolveSnapshotExtension(SnapshotType type, SnapshotData snapshotData)
    {
        // A serializer knows the format it actually produced, which may differ from the requested type:
        // an animated GIF is stored as PNG frames, and a source generator result as C# files.
        var extension = string.IsNullOrWhiteSpace(snapshotData.Extension) ? type.Type : snapshotData.Extension;
        extension = extension?.TrimStart('.');

        // Content without a format - SnapshotType.None - is stored as a 'bin' file by the default path strategy. Resolving
        // it here too makes it binary for the scrubbers, and selects the comparer registered for 'bin'.
        return string.IsNullOrWhiteSpace(extension) ? "bin" : extension;
    }

    /// <summary>
    /// Lists the verified files that belong to the assertion: the files it produces, plus the files it left behind
    /// when it produced a different number of snapshots or a different type of snapshot.
    /// </summary>
    /// <param name="actualFiles">Files the assertion produces.</param>
    /// <param name="owner">Test the assertion belongs to, or <see langword="null" /> when its names are not tracked by <see cref="SnapshotNameRegistry" />.</param>
    /// <param name="ambiguousPaths">
    /// Files that are reported as unexpected but must not be deleted, as they may belong to another test. See
    /// <see cref="AddIndexedFilesOfThisAssertion" />.
    /// </param>
    /// <param name="filesWithADifferentCase">
    /// Existing files whose name differs from the name of a file the assertion produces by case only.
    /// </param>
    /// <remarks>
    /// <para>
    /// Every file named after the assertion is claimed, whatever its extension: a test whose snapshot changes type
    /// - a text snapshot becoming a PNG - must not leave its previous file behind. This is sound because another
    /// assertion cannot use the same name: a second assertion of the same test gets an ordinal suffix, and a test
    /// whose name collides with another one is reported by <see cref="SnapshotNameRegistry" />.
    /// </para>
    /// <para>
    /// The exception is a test with several assertions, recognizable by the <c>~2</c>, <c>~3</c>, ... files of its
    /// other assertions. The ordinals follow the order the assertions run, so an assertion that only runs on some
    /// platforms shifts the ones after it: <c>if (OperatingSystem.IsWindows()) Validate(png); Validate(text);</c> names
    /// the text snapshot <c>Name~2</c> on Windows and <c>Name</c> elsewhere. The <c>Name.verified.png</c> file is then
    /// the snapshot of another assertion rather than a file this one left behind, so a file with another extension is
    /// left alone.
    /// </para>
    /// </remarks>
    private static IReadOnlyCollection<FullPath> DiscoverExpectedFilePaths(
        List<SnapshotFile> actualFiles,
        SnapshotNameOwner? owner,
        HashedAssertion? hashedAssertion,
        out IReadOnlyCollection<FullPath> ambiguousPaths,
        out IReadOnlyList<SnapshotFileRename> filesWithADifferentCase,
        out ListedVerifiedFiles? listedFiles)
    {
        ambiguousPaths = [];
        filesWithADifferentCase = [];
        listedFiles = null;
        var actualPaths = new HashSet<FullPath>(actualFiles.Select(f => f.FilePath));
        if (actualFiles.Count == 0)
            return actualPaths;

        var firstFile = actualFiles[0].FilePath;
        var directory = firstFile.Parent;

        // Exists and LastWriteTimeUtc are served by a single stat of the directory.
        var directoryInfo = new DirectoryInfo(directory);
        if (!directoryInfo.Exists)
            return actualPaths.Where(path => File.Exists(path.Value)).ToArray();

        var firstName = GetVerifiedBaseName(firstFile);
        if (firstName is null)
            return actualPaths.Where(path => File.Exists(path.Value)).ToArray();

        var snapshotName = GetSnapshotName(firstName, actualFiles.Count);
        var indexedPrefix = snapshotName + "_";
        var verifiedFiles = GetVerifiedSnapshotFiles(directory, directoryInfo.LastWriteTimeUtc);
        listedFiles = new ListedVerifiedFiles(directory, verifiedFiles);

        // The names of the files the assertion produces, whatever their case: a file whose name only differs by case is
        // the same file on a case-insensitive file system, so it is either this assertion's file or a file to rename, but
        // never a file it left behind. Deleting it would delete the snapshot itself.
        var actualFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actualExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        List<SnapshotFileRename>? renames = null;
        foreach (var actualFile in actualFiles)
        {
            if (actualFile.FilePath.Parent != directory)
                continue;

            var actualFileName = actualFile.FilePath.Name;
            actualFileNames.Add(actualFileName);
            if (!SnapshotFileName.TryParseVerified(actualFileName, out var actualName, out var actualExtension))
                continue;

            actualExtensions.Add(actualExtension.ToString());
            if (FindFileWithADifferentCase(verifiedFiles, actualName.ToString(), actualFileName) is { } existingFileName)
            {
                (renames ??= []).Add(new SnapshotFileRename(directory / existingFileName, actualFile.FilePath));
            }
        }

        if (renames is not null)
        {
            filesWithADifferentCase = renames;
        }

        var expected = new HashSet<FullPath>(actualPaths);
        HashSet<FullPath>? ambiguous = null;
        var hasFileWithoutIndex = false;
        if (verifiedFiles.FilesByName.TryGetValue(GetNameWithoutIndex(snapshotName), out var namedCandidates))
        {
            var hasOtherAssertions = HasOtherAssertions(verifiedFiles, snapshotName);
            foreach (var candidate in namedCandidates)
            {
                if (!string.Equals(candidate.BaseName, snapshotName, StringComparison.OrdinalIgnoreCase))
                    continue;

                hasFileWithoutIndex = true;
                if (actualFileNames.Contains(candidate.FileName) || !string.Equals(candidate.BaseName, snapshotName, StringComparison.Ordinal))
                    continue;

                if (hasOtherAssertions && !actualExtensions.Contains(candidate.Extension))
                    continue;

                // The file without an index is this assertion's own snapshot when it produces a single one,
                // and the file it left behind when it used to produce a single one and now produces several.
                expected.Add(directory / candidate.FileName);
            }
        }

        if (verifiedFiles.FilesByName.TryGetValue(snapshotName, out var indexedFiles))
        {
            Dictionary<int, List<string>>? indexedCandidates = null;
            foreach (var candidate in indexedFiles)
            {
                if (actualFileNames.Contains(candidate.FileName))
                    continue;

                if (TryGetSnapshotIndex(candidate.BaseName, indexedPrefix, out var index))
                {
                    indexedCandidates ??= [];
                    if (!indexedCandidates.TryGetValue(index, out var fileNames))
                    {
                        fileNames = [];
                        indexedCandidates[index] = fileNames;
                    }

                    fileNames.Add(candidate.FileName);
                }
            }

            if (indexedCandidates is not null)
            {
                ambiguous = [];
                AddIndexedFilesOfThisAssertion(actualFiles, directory, owner, indexedPrefix, hasFileWithoutIndex, indexedCandidates, expected, ambiguous);
                ambiguousPaths = ambiguous;
            }
        }

        if (hashedAssertion is not null)
        {
            AddHashedFilesOfThisAssertion(verifiedFiles, directory, hashedAssertion, actualFileNames, actualExtensions, expected, ambiguous);
        }

        return expected;
    }

    /// <summary>
    /// Adds the files of the assertion whose name ends with its hash, whatever the length of their stem: a long stem is
    /// shortened by the length of the rest of the file name, so a file with another extension or another number of
    /// snapshots has a stem of another length, and is not found by its name. See <see cref="SnapshotHashedName" />.
    /// </summary>
    /// <remarks>
    /// The hash is computed from the identity of the test, so another test does not produce it: a file found by its index
    /// that has the hash is not ambiguous. As for the files found by their name, a file with another extension is left
    /// alone when the test has several assertions, as it may be the snapshot of another assertion of the test.
    /// <para>
    /// The hash also depends on the requested type, so the files written before the type changed have another one. The
    /// type is usually the extension of the file, so the hash of the assertion is computed for the extensions of the folder too.
    /// Several types can be validated from the same line - in a loop, through a helper, or when the type depends on the
    /// platform - and each one has its own files. The files of another type are then left alone: they are left behind only
    /// when the assertion has no file yet, and when no assertion of the process uses them.
    /// </para>
    /// </remarks>
    private static void AddHashedFilesOfThisAssertion(
        VerifiedSnapshotFileCache verifiedFiles,
        FullPath directory,
        HashedAssertion hashedAssertion,
        HashSet<string> actualFileNames,
        HashSet<string> actualExtensions,
        HashSet<FullPath> expected,
        HashSet<FullPath>? ambiguous)
    {
        var hashedName = hashedAssertion.Name;
        var hashesOfOtherTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in verifiedFiles.HashedFileExtensions)
        {
            hashesOfOtherTypes.Add(hashedAssertion.GetHashOfType(type));
        }

        foreach (var type in TypesStoredInAnotherFormat)
        {
            hashesOfOtherTypes.Add(hashedAssertion.GetHashOfType(type));
        }

        hashesOfOtherTypes.Remove(hashedName.Hash);

        // The files of every assertion of the test, whatever its type
        var candidates = new List<HashedSnapshotFile>();
        AddCandidates(hashedName.Hash);
        var isNewAssertion = !candidates.Exists(candidate => string.Equals(candidate.Name.OrdinalPart, hashedName.OrdinalPart, StringComparison.Ordinal));
        foreach (var hash in hashesOfOtherTypes)
        {
            AddCandidates(hash);
        }

        var hasOtherAssertions = hashedName.OrdinalPart.Length > 0 || candidates.Exists(candidate => candidate.Name.OrdinalPart.Length > 0);
        foreach (var candidate in candidates)
        {
            if (!string.Equals(candidate.Name.OrdinalPart, hashedName.OrdinalPart, StringComparison.Ordinal) || actualFileNames.Contains(candidate.File.FileName))
                continue;

            var hasAnotherType = !string.Equals(candidate.Name.Hash, hashedName.Hash, StringComparison.Ordinal);
            if (hasAnotherType && (!isNewAssertion || SnapshotNameRegistry.IsClaimed(directory, candidate.File.BaseName)))
                continue;

            if (hasOtherAssertions && !actualExtensions.Contains(candidate.File.Extension))
                continue;

            var path = directory / candidate.File.FileName;
            expected.Add(path);
            ambiguous?.Remove(path);
        }

        void AddCandidates(string hash)
        {
            if (verifiedFiles.FilesByHash.TryGetValue(hash, out var files))
            {
                candidates.AddRange(files.Where(file => hashedName.Stem.StartsWith(file.Name.Stem, StringComparison.Ordinal)));
            }
        }
    }

    /// <summary>
    /// Returns the name of the verified file whose name equals <paramref name="fileName" /> when the case is ignored, but
    /// not otherwise, or <see langword="null" /> when a file has exactly this name or no file has a similar one.
    /// </summary>
    private static string? FindFileWithADifferentCase(VerifiedSnapshotFileCache verifiedFiles, string name, string fileName)
    {
        if (!verifiedFiles.FilesByName.TryGetValue(GetNameWithoutIndex(name), out var candidates))
            return null;

        string? result = null;
        foreach (var candidate in candidates)
        {
            if (string.Equals(candidate.FileName, fileName, StringComparison.Ordinal))
                return null;

            if (string.Equals(candidate.FileName, fileName, StringComparison.OrdinalIgnoreCase))
            {
                result = candidate.FileName;
            }
        }

        return result;
    }

    /// <summary>
    /// Indicates whether the test of the assertion has other assertions, as the files named with another call ordinal
    /// show. The ordinal comes right after the name (<c>Name~2</c>, <c>Name~2_0</c>), so the first assertion is named
    /// <c>Name</c> and the other ones <c>Name~N</c>.
    /// </summary>
    private static bool HasOtherAssertions(VerifiedSnapshotFileCache verifiedFiles, string snapshotName)
    {
        // A snapshot with an ordinal suffix is not the first assertion of its test, so the test has several.
        if (GetCallOrdinalSeparatorIndex(snapshotName) >= 0)
            return true;

        return verifiedFiles.NamesWithCallOrdinals.Contains(snapshotName);
    }

    /// <summary>
    /// Returns the index of the <c>~</c> that starts the call ordinal suffix of a name, or -1 when the name has none.
    /// </summary>
    private static int GetCallOrdinalSeparatorIndex(ReadOnlySpan<char> name)
    {
        var index = name.LastIndexOf('~');
        if (index <= 0 || index == name.Length - 1)
            return -1;

        foreach (var c in name[(index + 1)..])
        {
            if (!char.IsAsciiDigit(c))
                return -1;
        }

        return index;
    }

    /// <summary>
    /// Adds the indexed files that this assertion wrote in an earlier run, when it produced more snapshots
    /// than it does now.
    /// </summary>
    /// <remarks>
    /// <para>
    /// An assertion numbers its files from zero without a gap, so an index only identifies it when every
    /// index below belongs to it too. A lone <c>Name_1.verified.txt</c> sitting next to
    /// <c>Name.verified.txt</c> with no <c>Name_0.verified.txt</c> is the snapshot of a test called
    /// <c>Name_1</c>: reporting it here would fail this assertion for a file it does not own, and deleting it
    /// would take out the other test's baseline.
    /// </para>
    /// <para>
    /// That rule says nothing about index 0, so an assertion that produces a single snapshot only claims the
    /// indexed files while its own <c>Name.verified.*</c> file does not exist yet: that is the run where it went
    /// from several snapshots to one. Once the file exists, <c>Name_0</c>, <c>Name_1</c>, ... are the snapshots of
    /// tests called <c>Name_0</c>, <c>Name_1</c>, ... as often as leftovers - tests that did not run in this process
    /// are invisible - so they are neither reported nor deleted.
    /// </para>
    /// <para>
    /// When <c>Name</c> produces <c>Name_0</c> and <c>Name_1</c>, a <c>Name_2.verified.txt</c> is either a file it
    /// produced in an earlier run or the snapshot of a test called <c>Name_2</c>, and nothing on disk tells which. Such
    /// a file is skipped when another test of the current process uses that name, and otherwise reported without
    /// being deleted: the user decides whether to remove it.
    /// </para>
    /// </remarks>
    private static void AddIndexedFilesOfThisAssertion(
        List<SnapshotFile> actualFiles,
        FullPath directory,
        SnapshotNameOwner? owner,
        string indexedPrefix,
        bool hasFileWithoutIndex,
        Dictionary<int, List<string>> indexedCandidates,
        HashSet<FullPath> expected,
        HashSet<FullPath> ambiguous)
    {
        var actualIndexes = new HashSet<int>();
        foreach (var actualFile in actualFiles)
        {
            var baseName = GetVerifiedBaseName(actualFile.FilePath);
            if (baseName is not null && TryGetSnapshotIndex(baseName, indexedPrefix, out var actualIndex))
            {
                actualIndexes.Add(actualIndex);
            }
        }

        if (actualIndexes.Count == 0 && hasFileWithoutIndex)
            return;

        for (var index = 0; ; index++)
        {
            if (actualIndexes.Contains(index))
                continue;

            if (!indexedCandidates.TryGetValue(index, out var fileNames))
                break;

            var indexedName = indexedPrefix + index.ToString(CultureInfo.InvariantCulture);
            if (owner is null ? SnapshotNameRegistry.IsClaimed(directory, indexedName) : SnapshotNameRegistry.IsClaimedByAnotherTest(directory, indexedName, owner))
                break;

            foreach (var fileName in fileNames)
            {
                var path = directory / fileName;
                expected.Add(path);
                if (actualIndexes.Count > 0)
                {
                    ambiguous.Add(path);
                }
            }
        }
    }

    private static IReadOnlyCollection<FullPath> ExcludeAmbiguousPaths(IReadOnlyCollection<FullPath> paths, IReadOnlyCollection<FullPath> ambiguousPaths)
    {
        if (ambiguousPaths.Count == 0 || paths.Count == 0)
            return paths;

        return [.. paths.Where(path => !ambiguousPaths.Contains(path))];
    }

    /// <summary>
    /// Lists the verified snapshot files of a directory. Enumerating the directory is the most expensive
    /// part of an assertion that has nothing to compare yet, and its cost grows with the number of
    /// snapshots stored next to each other, so the result is cached, and indexed by name so an assertion only
    /// looks at the files named after it.
    /// </summary>
    /// <remarks>
    /// The cache is dropped when the engine itself adds, removes or renames a verified file, and the directory
    /// timestamp is used as a backstop so a change made by anything else is picked up too. Adding or
    /// removing a directory entry updates that timestamp; editing the content of a file does not, which
    /// is what we want since only the set of file names is cached. The engine's own changes to actual files update
    /// the timestamp too, but not the set of verified files: see <see cref="CaptureVerifiedSnapshotFilesTimestamp" />.
    /// <para>
    /// A directory timestamp is not precise: the clock the file system reads only advances every few milliseconds (every
    /// 15.6 ms by default on Windows), and FAT stores it with a 2-second precision. A file added just after the directory
    /// was listed may leave its timestamp unchanged, so a listing made while the timestamp was that recent is not reused.
    /// The directory is listed again until its timestamp is old enough for a later change to give it a new one.
    /// </para>
    /// </remarks>
    private static VerifiedSnapshotFileCache GetVerifiedSnapshotFiles(FullPath directory, DateTime lastWriteTimeUtc)
    {
        if (VerifiedSnapshotFiles.TryGetValue(directory, out var cache) && !cache.IsRacy && cache.LastWriteTimeUtc == lastWriteTimeUtc)
            return cache;

        // Read before listing the directory: a file added during the listing must make the listing racy.
        var isRacy = lastWriteTimeUtc > DateTime.UtcNow - DirectoryTimestampPrecision;

        var filesByName = new Dictionary<string, List<VerifiedSnapshotFile>>(StringComparer.OrdinalIgnoreCase);
        var filesByHash = new Dictionary<string, List<HashedSnapshotFile>>(StringComparer.Ordinal);
        var hashedFileExtensions = new HashSet<string>(StringComparer.Ordinal);
        var hashedNames = new List<SnapshotHashedName>();
        var namesWithCallOrdinals = new HashSet<string>(StringComparer.Ordinal);
        var fileNames = new HashSet<string>(StringComparer.Ordinal);
        var actualFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var diffFileNames = new List<string>();
        foreach (var path in Directory.EnumerateFiles(directory))
        {
            var fileName = Path.GetFileName(path.AsSpan());
            if (!SnapshotFileName.TryParseVerified(fileName, out var name, out var extension))
            {
                if (SnapshotFileName.TryParseActual(fileName, out _, out _))
                {
                    actualFileNames.Add(fileName.ToString());
                }
                else if (SnapshotFileName.IsDiffFile(fileName))
                {
                    diffFileNames.Add(fileName.ToString());
                }

                continue;
            }

            var baseName = name.ToString();
            var nameWithoutIndex = GetNameWithoutIndex(baseName);
            if (!filesByName.TryGetValue(nameWithoutIndex, out var files))
            {
                files = [];
                filesByName[nameWithoutIndex] = files;
            }

            var file = new VerifiedSnapshotFile(fileName.ToString(), baseName, extension.ToString());
            files.Add(file);
            fileNames.Add(file.FileName);

            hashedNames.Clear();
            SnapshotHashedName.Parse(baseName, hashedNames);
            foreach (var hashedName in hashedNames)
            {
                if (!filesByHash.TryGetValue(hashedName.Hash, out var hashedFiles))
                {
                    hashedFiles = [];
                    filesByHash[hashedName.Hash] = hashedFiles;
                }

                hashedFiles.Add(new HashedSnapshotFile(file, hashedName));
                hashedFileExtensions.Add(file.Extension);
            }

            // The call ordinal comes before the index: 'Name~2' or 'Name~2_0'.
            var ordinalIndex = GetCallOrdinalSeparatorIndex(baseName);
            if (ordinalIndex < 0)
            {
                ordinalIndex = GetCallOrdinalSeparatorIndex(nameWithoutIndex);
            }

            if (ordinalIndex >= 0)
            {
                namesWithCallOrdinals.Add(baseName[..ordinalIndex]);
            }
        }

        var result = new VerifiedSnapshotFileCache(lastWriteTimeUtc, isRacy, fileNames, actualFileNames, diffFileNames, filesByName, filesByHash, hashedFileExtensions, namesWithCallOrdinals);
        VerifiedSnapshotFiles[directory] = result;
        return result;
    }

    private static void InvalidateVerifiedSnapshotFiles(FullPath directory) => VerifiedSnapshotFiles.TryRemove(directory, out _);

    /// <summary>
    /// Returns the timestamp of a directory whose cached verified files are up to date, before the engine changes an
    /// actual file in it, or <see langword="null" /> when there is nothing to keep.
    /// </summary>
    /// <remarks>
    /// Writing or deleting an actual file updates the directory timestamp, which would drop the cached listing although
    /// the set of verified files did not change: every failing assertion would then enumerate the directory again.
    /// <see cref="RestoreVerifiedSnapshotFiles" /> gives the cache the new timestamp when it was up to date before the
    /// change. A verified file that another process adds while the actual file is being written is missed until the
    /// directory changes again; the only consequence is that a file left behind is not reported, as the files an
    /// assertion produces are always read from their own path.
    /// </remarks>
    private static DateTime? CaptureVerifiedSnapshotFilesTimestamp(FullPath directory)
    {
        if (!VerifiedSnapshotFiles.TryGetValue(directory, out var cache))
            return null;

        var lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(directory);
        return cache.LastWriteTimeUtc == lastWriteTimeUtc ? lastWriteTimeUtc : null;
    }

    private static void RestoreVerifiedSnapshotFiles(FullPath directory, DateTime? previousLastWriteTimeUtc)
    {
        if (previousLastWriteTimeUtc is not { } previous || !VerifiedSnapshotFiles.TryGetValue(directory, out var cache) || cache.LastWriteTimeUtc != previous)
            return;

        var lastWriteTimeUtc = Directory.GetLastWriteTimeUtc(directory);
        if (lastWriteTimeUtc != previous)
        {
            VerifiedSnapshotFiles.TryUpdate(directory, cache with { LastWriteTimeUtc = lastWriteTimeUtc }, cache);
        }
    }

    private static string? GetVerifiedBaseName(FullPath path)
    {
        if (!SnapshotFileName.TryParseVerified(path.Name, out var name, out _))
            return null;

        return name.ToString();
    }

    /// <summary>
    /// Removes the <c>_&lt;index&gt;</c> suffix a name may have. Whether the suffix is an index or part of the test name
    /// cannot be told from the name alone, so the result is only used to group the files an assertion may own.
    /// </summary>
    private static string GetNameWithoutIndex(string name)
    {
        var separatorIndex = name.LastIndexOf('_', StringComparison.Ordinal);
        if (separatorIndex < 0 || separatorIndex == name.Length - 1)
            return name;

        foreach (var c in name.AsSpan(separatorIndex + 1))
        {
            if (!char.IsAsciiDigit(c))
                return name;
        }

        return name[..separatorIndex];
    }

    /// <summary>
    /// Recovers the name an assertion stores its snapshots under from the name of its first file. Several
    /// snapshots are stored as <c>Name_0</c>, <c>Name_1</c>, ... while a single one keeps the bare
    /// <c>Name</c>, and finding the files written when the assertion produced a different number of
    /// snapshots starts from that common name.
    /// </summary>
    private static string GetSnapshotName(string firstFileName, int actualFileCount)
    {
        if (actualFileCount > 1)
        {
            var separatorIndex = firstFileName.LastIndexOf('_', StringComparison.Ordinal);
            if (separatorIndex >= 0)
            {
                var suffix = firstFileName[(separatorIndex + 1)..];
                if (int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    return firstFileName[..separatorIndex];
            }
        }

        return firstFileName;
    }

    private static bool TryGetSnapshotIndex(string baseName, string indexedPrefix, out int index)
    {
        index = 0;
        if (!baseName.StartsWith(indexedPrefix, StringComparison.Ordinal))
            return false;

        var suffix = baseName.AsSpan(indexedPrefix.Length);

        // '_01' is not how an index is written, and mapping it onto 1 would let two files claim one index.
        if (suffix.Length > 1 && suffix[0] == '0')
            return false;

        return int.TryParse(suffix, NumberStyles.None, CultureInfo.InvariantCulture, out index);
    }

    private static List<SnapshotFileToUpdate> BuildSnapshotFilesToUpdate(IReadOnlyList<SnapshotFile> actualFiles, IReadOnlyCollection<FullPath> pathsToUpdate)
    {
        if (pathsToUpdate.Count == 0)
            return [];

        var actualByPath = actualFiles.ToDictionary(static item => item.FilePath, static item => item.Data.Data);
        var result = new List<SnapshotFileToUpdate>(pathsToUpdate.Count);
        foreach (var path in pathsToUpdate)
        {
            if (!actualByPath.TryGetValue(path, out var data))
                continue;

            result.Add(new SnapshotFileToUpdate(path, GetActualSnapshotPath(path), data));
        }

        return result;
    }

    private static void ApplySnapshotUpdates(SnapshotSettings settings, IReadOnlyList<SnapshotFileToUpdate> filesToUpdate, IReadOnlyCollection<FullPath> filesToDelete)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(filesToUpdate);
        ArgumentNullException.ThrowIfNull(filesToDelete);

        // A strategy that needs the verified file to exist - a merge tool needs two sides to compare - creates
        // it itself, so that it also owns removing it when the update does not happen. The engine only makes
        // sure the directory is there, as a strategy that only replaces files may not create it.
        foreach (var fileToUpdate in filesToUpdate)
        {
            fileToUpdate.VerifiedPath.CreateParentDirectory();
        }

        // Another process may remove an actual file before the strategy promotes it, so the strategy gets its content
        // from memory in that case.
        var actualFileContents = new Dictionary<string, byte[]>(filesToUpdate.Count, StringComparer.Ordinal);
        foreach (var fileToUpdate in filesToUpdate)
        {
            actualFileContents[fileToUpdate.ActualPath.Value] = fileToUpdate.ActualData;
        }

        var previousActualFileContents = SnapshotUpdateStrategy.SetActualFileContents(actualFileContents);
        try
        {
            settings.SnapshotUpdateStrategy.UpdateFiles(
                settings,
                [.. filesToUpdate.Select(item => new SnapshotUpdateFile(item.VerifiedPath, item.ActualPath))],
                [.. filesToDelete.Select(item => item.Value)]);
        }
        finally
        {
            SnapshotUpdateStrategy.SetActualFileContents(previousActualFileContents);

            // A strategy that fails part way through has still changed the set of verified files.
            foreach (var fileToUpdate in filesToUpdate)
            {
                InvalidateVerifiedSnapshotFiles(fileToUpdate.VerifiedPath.Parent);

                // The actual file the strategy promoted is no longer this process's to remove: see DeleteStaleActualSnapshots.
                if (!File.Exists(fileToUpdate.ActualPath))
                {
                    WrittenActualFiles.TryRemove(fileToUpdate.ActualPath, out _);

                    // Nothing is left to review
                    if (WrittenDiffFiles.TryGetValue(fileToUpdate.ActualPath, out var diffPath))
                    {
                        DeleteStaleDiffFile(fileToUpdate.ActualPath, diffPath);
                    }
                }
            }

            foreach (var fileToDelete in filesToDelete)
            {
                InvalidateVerifiedSnapshotFiles(fileToDelete.Parent);
            }
        }
    }

    private static void WriteActualSnapshots(IReadOnlyList<SnapshotFileToUpdate> filesToUpdate)
    {
        foreach (var fileToUpdate in filesToUpdate)
        {
            var directory = fileToUpdate.ActualPath.Parent;
            var cacheTimestamp = CaptureVerifiedSnapshotFilesTimestamp(directory);
            SnapshotUpdateStrategy.WriteAllBytesWithRetry(fileToUpdate.ActualPath, fileToUpdate.ActualData);
            WrittenActualFiles[fileToUpdate.ActualPath] = new WrittenActualFile(fileToUpdate.ActualData.LongLength, XxHash3.HashToUInt64(fileToUpdate.ActualData));
            RestoreVerifiedSnapshotFiles(directory, cacheTimestamp);
        }
    }

    /// <summary>
    /// Writes the diff files next to the actual files, removes the ones of an earlier run, and returns the paths of the
    /// files written, by verified file. A diff file only helps to review a difference, so a file that cannot be written is
    /// skipped: the difference must still be reported.
    /// </summary>
    private static Dictionary<FullPath, FullPath>? WriteDiffFiles(IReadOnlyList<SnapshotFileToUpdate> filesToUpdate, Dictionary<FullPath, SnapshotData>? diffs, ListedVerifiedFiles? listedFiles)
    {
        Dictionary<FullPath, FullPath>? result = null;
        foreach (var fileToUpdate in filesToUpdate)
        {
            FullPath? diffPath = null;
            SnapshotData? diff = null;
            if (diffs is not null && diffs.TryGetValue(fileToUpdate.VerifiedPath, out diff) &&
                SnapshotFileName.GetDiffFileName(fileToUpdate.ActualPath.Name, diff.Extension) is { } diffFileName)
            {
                diffPath = fileToUpdate.ActualPath.Parent / diffFileName;
            }

            DeleteStaleDiffFiles(fileToUpdate.ActualPath, listedFiles, fileToKeep: diffPath);
            if (diff is null || diffPath is not { } path)
                continue;

            var directory = path.Parent;
            var cacheTimestamp = CaptureVerifiedSnapshotFilesTimestamp(directory);
            try
            {
                SnapshotUpdateStrategy.WriteAllBytesWithRetry(path, diff.Data);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            WrittenActualFiles[path] = new WrittenActualFile(diff.Data.LongLength, XxHash3.HashToUInt64(diff.Data));
            WrittenDiffFiles[fileToUpdate.ActualPath] = path;
            RestoreVerifiedSnapshotFiles(directory, cacheTimestamp);
            (result ??= [])[fileToUpdate.VerifiedPath] = path;
        }

        return result;
    }

    /// <summary>
    /// Removes the diff files of an actual file, with the same rules as <see cref="DeleteStaleActualSnapshots" />. The
    /// actual file may already be gone: approving it with another tool leaves its diff file.
    /// </summary>
    private static void DeleteStaleDiffFiles(FullPath actualPath, ListedVerifiedFiles? listedFiles, FullPath? fileToKeep = null)
    {
        // The listing does not have the files written since the directory was listed
        if (WrittenDiffFiles.TryGetValue(actualPath, out var writtenPath) && writtenPath != fileToKeep)
        {
            DeleteStaleDiffFile(actualPath, writtenPath);
        }

        IEnumerable<string> diffFileNames;
        if (listedFiles is { } listed && listed.IsInDirectory(actualPath))
        {
            if (listed.Files.DiffFileNames.Count is 0)
                return;

            diffFileNames = listed.Files.DiffFileNames;
        }
        else
        {
            if (!Directory.Exists(actualPath.Parent))
                return;

            diffFileNames = Directory.GetFiles(actualPath.Parent, "*" + SnapshotFileName.DiffMarker + "*").Select(static path => Path.GetFileName(path));
        }

        foreach (var diffFileName in diffFileNames)
        {
            if (!SnapshotFileName.IsDiffFileOf(diffFileName, actualPath.Name))
                continue;

            var diffPath = actualPath.Parent / diffFileName;
            if (diffPath != fileToKeep)
            {
                DeleteStaleDiffFile(actualPath, diffPath);
            }
        }
    }

    private static void DeleteStaleDiffFile(FullPath actualPath, FullPath diffPath)
    {
        DeleteFileIfStale(diffPath);
        if (!File.Exists(diffPath))
        {
            WrittenDiffFiles.TryRemove(KeyValuePair.Create(actualPath, diffPath));
        }
    }

    /// <summary>
    /// Removes the actual files that an earlier failed run of this assertion left behind for snapshots that now match,
    /// and for snapshots that the assertion no longer produces. Approving the actual files would otherwise replace a
    /// correct verified file with that stale output, or bring back a snapshot that is no longer expected.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The actual file of a verified file that may belong to another test is kept, as the verified file is.
    /// </para>
    /// <para>
    /// A test project that targets several frameworks runs one process per framework, and they validate the same
    /// snapshots at the same time. When the output differs by framework, one process writes the actual file while the
    /// other one finds a matching snapshot: that actual file is not a leftover. So an actual file is only removed when
    /// it predates the current process, or when this process wrote it and nothing replaced it since.
    /// </para>
    /// <para>
    /// Checking whether an actual file exists takes a file system call, and most assertions have none. The check is
    /// skipped when the actual file can be neither: <paramref name="listedFiles" /> has the files of an earlier run, and
    /// <see cref="WrittenActualFiles" /> the files of this process. A file another process writes now is not stale.
    /// </para>
    /// </remarks>
    private static void DeleteStaleActualSnapshots(List<SnapshotFile> actualFiles, SnapshotComparisonResult comparison, IReadOnlyCollection<FullPath> ambiguousPaths, ListedVerifiedFiles? listedFiles)
    {
        foreach (var actualFile in actualFiles)
        {
            if (comparison.PathsToUpdate.Contains(actualFile.FilePath))
                continue;

            DeleteStaleActualSnapshot(actualFile.FilePath, listedFiles);
        }

        foreach (var extraPath in comparison.ExtraPaths)
        {
            if (ambiguousPaths.Contains(extraPath))
                continue;

            DeleteStaleActualSnapshot(extraPath, listedFiles);
        }
    }

    private static void DeleteStaleActualSnapshot(FullPath verifiedPath, ListedVerifiedFiles? listedFiles)
    {
        var actualPath = GetActualSnapshotPath(verifiedPath);
        DeleteStaleDiffFiles(actualPath, listedFiles);

        // The listing ignores case, as a file whose name only differs by case is the same file on a case-insensitive file system.
        if (listedFiles is { } listed && listed.IsInDirectory(actualPath) && !ListedVerifiedFiles.HasFileName(listed.Files.ActualFileNames, actualPath) && !WrittenActualFiles.ContainsKey(actualPath))
            return;

        DeleteFileIfStale(actualPath);
    }

    /// <summary>Removes an actual file or a diff file, unless another process wrote it.</summary>
    private static void DeleteFileIfStale(FullPath actualPath)
    {
        var fileInfo = new FileInfo(actualPath);
        if (!fileInfo.Exists || !IsStaleActualFile(actualPath, fileInfo))
            return;

        var directory = actualPath.Parent;
        var cacheTimestamp = CaptureVerifiedSnapshotFilesTimestamp(directory);
        SnapshotUpdateStrategy.TryDeleteFile(actualPath);
        WrittenActualFiles.TryRemove(actualPath, out _);
        RestoreVerifiedSnapshotFiles(directory, cacheTimestamp);
    }

    private static bool IsStaleActualFile(FullPath actualPath, FileInfo fileInfo)
    {
        if (fileInfo.LastWriteTimeUtc < StaleActualFileTimeLimitUtc)
            return true;

        if (!WrittenActualFiles.TryGetValue(actualPath, out var writtenFile) || writtenFile.Length != fileInfo.Length)
            return false;

        try
        {
            return XxHash3.HashToUInt64(SnapshotUpdateStrategy.ReadAllBytesWithRetry(actualPath)) == writtenFile.Hash;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>
    /// Returns the time before which an actual file was written by an earlier run rather than by a process running now.
    /// </summary>
    /// <remarks>
    /// File timestamps and the process start time do not come from the same clock reading, and some file systems store
    /// timestamps with a coarse precision (2 seconds for FAT), so a margin is taken. It errs on the side of keeping the
    /// file: a leftover that is kept is overwritten or removed by a later run, whereas a file that is deleted by mistake
    /// is the output another process just wrote.
    /// </remarks>
    private static DateTime GetStaleActualFileTimeLimitUtc()
    {
        var margin = TimeSpan.FromSeconds(2);
        try
        {
            using var process = Process.GetCurrentProcess();
            return process.StartTime.ToUniversalTime() - margin;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            // The start time is not available on every platform. The first assertion comes later than the process start,
            // so a file written in between by another process may be taken for a leftover.
            return DateTime.UtcNow - margin;
        }
    }

    private static FullPath GetActualSnapshotPath(FullPath expectedSnapshotPath)
    {
        // An extension may contain dots ('g.cs'), so the actual file name is built from the marker rather than from the
        // last dot: 'Name.verified.g.cs' becomes 'Name.actual.g.cs', as the approval tool expects.
        if (SnapshotFileName.GetActualFileName(expectedSnapshotPath.Name) is { } actualFileName)
            return expectedSnapshotPath.Parent / actualFileName;

        var snapshotName = expectedSnapshotPath.NameWithoutExtension;
        var actualSnapshotName = snapshotName.EndsWith(".verified", StringComparison.Ordinal)
            ? snapshotName[..^".verified".Length] + ".actual"
            : snapshotName + ".actual";

        var extension = expectedSnapshotPath.Extension;
        if (extension.Length == 0)
            return expectedSnapshotPath.Parent / actualSnapshotName;

        return expectedSnapshotPath.Parent / (actualSnapshotName + extension);
    }

    [DoesNotReturn]
    private static void ThrowAssertion(string message)
    {
        throw new SnapshotAssertionException(message);
    }

    private readonly record struct SnapshotComparisonResult(
        bool HasDifferences,
        Dictionary<FullPath, string>? MismatchReasons,
        Dictionary<FullPath, SnapshotData>? Diffs,
        Dictionary<FullPath, TextDifference>? TextDifferences,
        string? ExpectedSummary,
        string? ActualSummary,
        IReadOnlyCollection<FullPath> ChangedPaths,
        IReadOnlyCollection<FullPath> MissingPaths,
        IReadOnlyCollection<FullPath> ExtraPaths,
        IReadOnlyCollection<FullPath> PathsToUpdate)
    {
        public static SnapshotComparisonResult NoDifference { get; } = new(false, null, null, null, null, null, [], [], [], []);
    }

    /// <summary>The text snapshots whose diff is in the message. The diff is only computed when the message is.</summary>
    private readonly record struct TextDifference(SnapshotData Expected, SnapshotData Actual);

    private readonly record struct SnapshotFileToUpdate(FullPath VerifiedPath, FullPath ActualPath, byte[] ActualData);

    private readonly record struct SnapshotFileRename(FullPath ExistingPath, FullPath ExpectedPath);

    private readonly record struct CaseReport(string Message, bool Renamed);

    [StructLayout(LayoutKind.Auto)]
    private readonly record struct WrittenActualFile(long Length, ulong Hash);

    private readonly record struct VerifiedSnapshotFile(string FileName, string BaseName, string Extension);

    /// <param name="LastWriteTimeUtc">Timestamp of the directory when it was listed.</param>
    /// <param name="IsRacy">
    /// Whether the timestamp was too recent, when the directory was listed, for a later change to update it. Such a listing
    /// is not reused: see <see cref="GetVerifiedSnapshotFiles" />.
    /// </param>
    /// <param name="FileNames">Names of the verified files, in their case.</param>
    /// <param name="ActualFileNames">
    /// Names of the actual files, whatever their case. The engine's own changes to actual files do not drop the cache, so
    /// it does not have the actual files written since the directory was listed: see <see cref="WrittenActualFiles" />.
    /// </param>
    /// <param name="DiffFileNames">Names of the diff files. As for the actual files, the ones written since are missing: see <see cref="WrittenDiffFiles" />.</param>
    /// <param name="FilesByName">Verified files, by name without the <c>_&lt;index&gt;</c> suffix, whatever its case.</param>
    /// <param name="FilesByHash">Verified files whose name may end with a hash, by hash. See <see cref="SnapshotHashedName" />.</param>
    /// <param name="HashedFileExtensions">Extensions of the files of <paramref name="FilesByHash" />.</param>
    /// <param name="NamesWithCallOrdinals">Names that have files with a <c>~&lt;ordinal&gt;</c> suffix, without the suffix.</param>
    private readonly record struct VerifiedSnapshotFileCache(
        DateTime LastWriteTimeUtc,
        bool IsRacy,
        HashSet<string> FileNames,
        HashSet<string> ActualFileNames,
        List<string> DiffFileNames,
        Dictionary<string, List<VerifiedSnapshotFile>> FilesByName,
        Dictionary<string, List<HashedSnapshotFile>> FilesByHash,
        HashSet<string> HashedFileExtensions,
        HashSet<string> NamesWithCallOrdinals);

    private readonly record struct ListedVerifiedFiles(FullPath Directory, VerifiedSnapshotFileCache Files)
    {
        // The paths are compared as text, so that the check does not allocate. A path spelled differently is not listed,
        // and the caller asks the file system instead.
        public bool IsInDirectory(FullPath path) => Path.GetDirectoryName(path.Value.AsSpan()).Equals(Directory.Value, StringComparison.Ordinal);

        public static bool HasFileName(HashSet<string> fileNames, FullPath path) => fileNames.GetAlternateLookup<ReadOnlySpan<char>>().Contains(Path.GetFileName(path.Value.AsSpan()));
    }

    private readonly record struct HashedSnapshotFile(VerifiedSnapshotFile File, SnapshotHashedName Name);

    /// <summary>An assertion whose files have a hash in their name.</summary>
    /// <param name="Name">Identity of its files.</param>
    /// <param name="Context">Context the hash is computed from.</param>
    private sealed record HashedAssertion(SnapshotHashedName Name, SnapshotPathContext Context)
    {
        /// <summary>Returns the hash the files of the assertion had if it requested snapshots of another type.</summary>
        public string GetHashOfType(string type) => SnapshotSettings.GetHashedSnapshotName(Context with { Type = SnapshotType.Create(type, mimeType: null, displayName: null) }).Hash;
    }
}
