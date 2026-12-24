#nullable enable
namespace Meziantou.Framework.EmbeddedConstantsGenerator;

/// <summary>
/// Describes a build: the options, the items, and the length and the last write time of the files. When nothing changed since the
/// previous build, the generated file is up to date and the embedded files are not read.
/// </summary>
internal static class EmbeddedConstantsGeneratorState
{
    /// <summary>Gets the state of the inputs, or <see langword="null"/> when a change of one of the files could not be detected.</summary>
    public static string? GetInputs(EmbeddedConstantsGeneratorTask.GeneratorOptions options, IReadOnlyList<EmbeddedConstantsGeneratorTask.InputFile> files)
    {
        var sb = new StringBuilder();

        // Another version of the package can generate another code
        AppendValue(sb, typeof(EmbeddedConstantsGeneratorState).Assembly.ManifestModule.ModuleVersionId.ToString());
        AppendValue(sb, options.Namespace);
        AppendValue(sb, options.ClassName);
        AppendValue(sb, options.ClassVisibility);
        AppendValue(sb, options.MemberVisibility);
        AppendValue(sb, options.ProjectDirectory);
        AppendValue(sb, options.LanguageVersion?.ToString());
        AppendValue(sb, options.SupportReadOnlySpan ? "1" : "0");
        foreach (var file in files)
        {
            AppendValue(sb, file.Kind);
            AppendValue(sb, file.ExplicitName);
            if (!TryAppendFile(sb, file.FullPath))
                return null;
        }

        return sb.ToString();
    }

    /// <summary>Gets the state of the build, or <see langword="null"/> when a change of the generated file could not be detected.</summary>
    public static string? AddOutput(string inputs, string outputPath)
    {
        var sb = new StringBuilder(inputs);
        return TryAppendFile(sb, outputPath) ? sb.ToString() : null;
    }

    [SuppressMessage("MSBuild.TaskAuthoring", "MSBuildTask0005", Justification = "The callers resolve the relative paths against ProjectDirectory, which the package targets always set. TaskEnvironment requires MSBuild 18 and the task still supports MSBuild 17.")]
    private static bool TryAppendFile(StringBuilder sb, string path)
    {
        var file = new FileInfo(path);

        // The length and the time of a symbolic link are not the ones of its target
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return false;

        try
        {
            AppendValue(sb, path);
            AppendValue(sb, file.Length.ToString(CultureInfo.InvariantCulture));
            AppendValue(sb, file.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture));
            return true;
        }
        catch (IOException)
        {
            // The file was deleted in the meantime
            return false;
        }
    }

    // The length makes the values unambiguous, whatever they contain
    private static void AppendValue(StringBuilder sb, string? value)
    {
        sb.Append(value is null ? "-" : value.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(value).Append('\n');
    }
}
