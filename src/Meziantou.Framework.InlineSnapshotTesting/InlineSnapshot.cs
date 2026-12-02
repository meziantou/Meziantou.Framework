using System.ComponentModel;
using System.Runtime.CompilerServices;
using Meziantou.Framework.HumanReadable;
using Meziantou.Framework.InlineSnapshotTesting.Serialization;
using Meziantou.Framework.SnapshotTesting;

namespace Meziantou.Framework.InlineSnapshotTesting;

/// <summary>Provides methods for validating objects against inline snapshots in test code.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.InlineSnapshotTesting.Tests/InlineSnapshotTests.cs" ref:region="InlineSnapshot_Validate" ref:dedent="true">
/// var data = new { FirstName = "John", LastName = "Doe" };
/// InlineSnapshot.Validate(data, """
///     FirstName: John
///     LastName: Doe
///     """);
/// </code>
/// </example>
public static class InlineSnapshot
{
    /// <summary>
    /// Registers a deterministic source-root mapping so generated paths (for example <c>/_/</c>)
    /// can be resolved back to real source files on disk.
    /// </summary>
    /// <param name="mappedPath">Deterministic mapped prefix emitted by the compiler.</param>
    /// <param name="realPath">Real source-root path on disk.</param>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static void RegisterSourceRootMapping(string mappedPath, string realPath)
    {
        CallerContextUtilities.RegisterSourceRootMapping(mappedPath, realPath);
    }

    /// <summary>Creates a new <see cref="InlineSnapshotBuilder"/> with the specified settings.</summary>
    public static InlineSnapshotBuilder WithSettings(InlineSnapshotSettings? settings) => new(settings);

    /// <summary>Creates a new <see cref="InlineSnapshotBuilder"/> with settings configured by the specified action.</summary>
    public static InlineSnapshotBuilder WithSettings(Action<InlineSnapshotSettings>? configure)
    {
        if (configure is null)
            return new(settings: null);

        var settings = InlineSnapshotSettings.Default with { };
        configure.Invoke(settings);
        return new InlineSnapshotBuilder(settings);
    }

    /// <summary>Creates a new <see cref="InlineSnapshotBuilder"/> with the specified snapshot serializer.</summary>
    public static InlineSnapshotBuilder WithSerializer(SnapshotSerializer serializer)
    {
        var settings = InlineSnapshotSettings.Default with { };
        settings.SnapshotSerializer = serializer;
        return new InlineSnapshotBuilder(settings);
    }

    /// <summary>Creates a new <see cref="InlineSnapshotBuilder"/> with a human-readable serializer configured with the specified options.</summary>
    public static InlineSnapshotBuilder WithSerializer(HumanReadableSerializerOptions? options)
    {
        if (options is null)
            return new(settings: null);

        var settings = InlineSnapshotSettings.Default with { };
        settings.UseHumanReadableSerializer(options);
        return new InlineSnapshotBuilder(settings);
    }

    /// <summary>Creates a new <see cref="InlineSnapshotBuilder"/> with a human-readable serializer configured by the specified action.</summary>
    public static InlineSnapshotBuilder WithSerializer(Action<HumanReadableSerializerOptions>? configure)
    {
        if (configure is null)
            return new(settings: null);

        var settings = InlineSnapshotSettings.Default with { };
        settings.UseHumanReadableSerializer(configure);
        return new InlineSnapshotBuilder(settings);
    }

    /// <summary>
    /// Validates that the serialized representation of the subject matches the expected snapshot.
    /// If the snapshot doesn't match, the source file is updated with the actual value based on the configured update strategy.
    /// </summary>
    /// <param name="subject">The object to validate.</param>
    /// <param name="expected">The expected snapshot value. This parameter will be automatically updated when the snapshot changes.</param>
    /// <param name="filePath">The source file path. Automatically populated by the compiler.</param>
    /// <param name="lineNumber">The line number in the source file. Automatically populated by the compiler.</param>
    [InlineSnapshotAssertion(nameof(expected))]
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static void Validate(object? subject, string? expected = null, [CallerFilePath] string? filePath = null, [CallerLineNumber] int lineNumber = -1)
    {
        Validate(subject, InlineSnapshotSettings.Default, expected, filePath, lineNumber);
    }

    /// <summary>
    /// Validates that the serialized representation of the subject matches the expected snapshot using the provided settings.
    /// If the snapshot doesn't match, the source file is updated with the actual value based on the configured update strategy.
    /// </summary>
    /// <param name="subject">The object to validate.</param>
    /// <param name="settings">The settings to use for validation. If null, <see cref="InlineSnapshotSettings.Default"/> is used.</param>
    /// <param name="expected">The expected snapshot value. This parameter will be automatically updated when the snapshot changes.</param>
    /// <param name="filePath">The source file path. Automatically populated by the compiler.</param>
    /// <param name="lineNumber">The line number in the source file. Automatically populated by the compiler.</param>
    [InlineSnapshotAssertion(nameof(expected))]
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
    public static void Validate(object? subject, InlineSnapshotSettings? settings, string? expected, [CallerFilePath] string? filePath = null, [CallerLineNumber] int lineNumber = -1)
    {
        settings ??= InlineSnapshotSettings.Default;
        ShouldMatchInlineSnapshot(subject, settings, expected, filePath, lineNumber);
    }

    internal static void ShouldMatchInlineSnapshot(object? subject, InlineSnapshotSettings settings, string? expected, string? filePath, int lineNumber)
    {
        var actual = settings.SnapshotSerializer.Serialize(subject);
        if (actual is not null)
        {
            foreach (var scrubber in settings.Scrubbers)
            {
                if (scrubber is not null)
                {
                    actual = scrubber.Scrub(actual);
                }
            }
        }

        CallerContext GetCallerContext() => CallerContext.Get(settings, filePath, lineNumber);

        // The default comparer normalizes both values the same way, so identical values are equal. Normalizing them
        // scans both values, which costs as much as serializing a large snapshot, for the most common case.
        string? normalizedActual = null;
        string? normalizedExpected = null;
        var areEqual = settings.SnapshotComparer == SnapshotComparer.Default && string.Equals(actual, expected, StringComparison.Ordinal);
        if (!areEqual)
        {
            normalizedActual = settings.SnapshotComparer.NormalizeValue(actual);
            normalizedExpected = settings.SnapshotComparer.NormalizeValue(expected);
            areEqual = settings.SnapshotComparer.AreEqual(normalizedActual, normalizedExpected);
        }

        if (!areEqual)
        {
            // Locating the call can fail, for instance without a PDB. That must not hide the snapshot difference when
            // the environment does not allow updating the snapshot anyway.
            if (SnapshotUpdateStrategy.IsUpdateDisabledByEnvironment(settings))
            {
                settings.AssertSnapshot(normalizedExpected, normalizedActual);
            }

            bool mustReportError;
            try
            {
                var context = GetCallerContext();
                if (settings.SnapshotUpdateStrategy.CanUpdateSnapshotInternal(settings, context.FilePath, expected, actual))
                {
                    FileEditor.UpdateFile(context, settings, expected, actual);
                    mustReportError = settings.SnapshotUpdateStrategy.MustReportError(settings, context.FilePath);
                }
                else
                {
                    mustReportError = true;
                }
            }
            catch (InlineSnapshotException ex) when (ex is not InlineSnapshotAssertionException)
            {
                // The reason the snapshot could not be updated is useless without the difference that required the update
                throw new InlineSnapshotException(ex.Message + "\n\n" + settings.FormatSnapshotDifference(normalizedExpected, normalizedActual), ex);
            }

            if (mustReportError)
            {
                settings.AssertSnapshot(normalizedExpected, normalizedActual);
            }
        }
        else if (settings.ForceUpdateSnapshots)
        {
            var context = GetCallerContext();

            // Reformatting a matching snapshot writes to the source file just like updating a failing one, so it
            // must go through the same gate: continuous integration and LLM detection, and the update strategy.
            if (settings.SnapshotUpdateStrategy.CanUpdateSnapshotInternal(settings, context.FilePath, expected, actual))
            {
                FileEditor.UpdateFile(context, settings, expected, actual);
            }
        }
    }
}
