#nullable enable
using Microsoft.Build.Framework;

namespace Meziantou.Framework.EmbeddedConstantsGenerator;

[MSBuildMultiThreadableTask]
public sealed class GenerateEmbeddedConstantsTask : Microsoft.Build.Utilities.Task
{
    private const string UnexpectedFailureCode = "MFECG0011";

    [SuppressMessage("Performance", "CA1819:Properties should not return arrays", Justification = "MSBuild task item parameters are represented as arrays.")]
    [Required]
    public ITaskItem[] EmbeddedConstants { get; set; } = [];

    [Required]
    public string OutputPath { get; set; } = string.Empty;

    public string Namespace { get; set; } = "Generated";

    public string ClassName { get; set; } = "EmbeddedConstants";

    public string ClassVisibility { get; set; } = "internal";

    public string MemberVisibility { get; set; } = "public";

    public string? ProjectDirectory { get; set; }

    /// <summary>Gets or sets the version of C# of the project, such as <c>7.3</c>. The generated code uses C# 7.3 when it is not a version number.</summary>
    public string? LanguageVersion { get; set; }

    /// <summary>Gets or sets a value indicating whether the project can use <c>ReadOnlySpan&lt;byte&gt;</c>.</summary>
    public bool SupportReadOnlySpan { get; set; } = true;

    /// <summary>Gets or sets the path of the file that tells whether something changed since the previous build. When it is not set, the files are read on each build.</summary>
    public string? StateFilePath { get; set; }

    public override bool Execute()
    {
        EmbeddedConstantsGeneratorTask.Result result;
        string? inputsState = null;
        var source = "";
        try
        {
            var options = new EmbeddedConstantsGeneratorTask.GeneratorOptions(Namespace, ClassName, ClassVisibility, MemberVisibility, ProjectDirectory, LanguageVersion, SupportReadOnlySpan);
            var files = EmbeddedConstants
                .Select(item => new EmbeddedConstantsGeneratorTask.InputFile(
                    item.ItemSpec,
                    GetMetadata(item, "Meziantou_EmbeddedConstantKind", "EmbeddedConstantKind", "Kind"),
                    GetMetadata(item, "Meziantou_EmbeddedConstantName", "EmbeddedConstantName", "Name"),
                    ProjectDirectory))
                .ToArray();

            if (!string.IsNullOrWhiteSpace(StateFilePath))
            {
                // Before the files are read: a file that changes in the meantime is read again by the next build
                inputsState = EmbeddedConstantsGeneratorState.GetInputs(options, files);
                if (inputsState is not null && IsUpToDate(inputsState))
                {
                    Log.LogMessage(MessageImportance.Low, "The embedded constants are up to date.");
                    return true;
                }
            }

            result = EmbeddedConstantsGeneratorTask.Create(options, files);
            if (!result.HasErrors)
            {
                source = EmbeddedConstantsGeneratorTask.GenerateSource(result.Options, result.Entries);
            }
        }
        catch (Exception ex)
        {
            // Without this the failure surfaces as MSB4018 with a stack trace instead of a documented diagnostic
            LogError(UnexpectedFailureCode, filePath: null, FormattableString.Invariant($"The embedded constants could not be computed: {ex.Message}"));
            return false;
        }

        foreach (var error in result.Errors)
        {
            LogValidationError(error);
        }

        if (result.HasErrors)
            return false;

        try
        {
            var outputPath = GetFullPath(OutputPath);
            WriteFileIfChanged(outputPath, source);
            if (inputsState is not null)
            {
                WriteState(inputsState, outputPath);
            }
        }
        catch (Exception ex)
        {
            LogError(UnexpectedFailureCode, OutputPath, FormattableString.Invariant($"The generated file could not be written: {ex.Message}"));
            return false;
        }

        return !Log.HasLoggedErrors;
    }

    // In multithreaded builds, tasks share the process, so the current directory is not the project directory
    [SuppressMessage("MSBuild.TaskAuthoring", "MSBuildTask0002", Justification = "Relative paths are resolved against ProjectDirectory, which the package targets always set. TaskEnvironment requires MSBuild 18 and the task still supports MSBuild 17.")]
    private string GetFullPath(string path)
    {
        if (Path.IsPathRooted(path) || string.IsNullOrWhiteSpace(ProjectDirectory))
            return path;

        return Path.GetFullPath(Path.Combine(ProjectDirectory, path));
    }

    [SuppressMessage("MSBuild.TaskAuthoring", "MSBuildTask0003", Justification = "Relative paths are resolved against ProjectDirectory, which the package targets always set. TaskEnvironment requires MSBuild 18 and the task still supports MSBuild 17.")]
    private bool IsUpToDate(string inputsState)
    {
        try
        {
            var stateFilePath = GetFullPath(StateFilePath!);
            return File.Exists(stateFilePath)
                && EmbeddedConstantsGeneratorState.AddOutput(inputsState, GetFullPath(OutputPath)) is { } state
                && string.Equals(File.ReadAllText(stateFilePath), state, StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another build may be writing the file
            return false;
        }
    }

    // Without the state, the next build only reads the embedded files again, so a failure is not an error
    private void WriteState(string inputsState, string outputPath)
    {
        try
        {
            if (EmbeddedConstantsGeneratorState.AddOutput(inputsState, outputPath) is { } state)
            {
                WriteFileIfChanged(GetFullPath(StateFilePath!), state);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.LogMessage(MessageImportance.Low, "The next build will read the embedded files again, because the state of this build could not be written: {0}", ex.Message);
        }
    }

    private void LogValidationError(EmbeddedConstantsGeneratorTask.ValidationError error)
    {
        LogError(error.Code, error.FilePath, error.Message);
    }

    private void LogError(string code, string? filePath, string message)
    {
        Log.LogError(
            subcategory: string.Empty,
            errorCode: code,
            helpKeyword: string.Empty,
            file: filePath ?? string.Empty,
            lineNumber: 0,
            columnNumber: 0,
            endLineNumber: 0,
            endColumnNumber: 0,
            message: message);
    }

    private static string? GetMetadata(ITaskItem item, params string[] names)
    {
        foreach (var name in names)
        {
            var value = item.GetMetadata(name);
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    [SuppressMessage("MSBuild.TaskAuthoring", "MSBuildTask0003", Justification = "Relative paths are resolved against ProjectDirectory, which the package targets always set. TaskEnvironment requires MSBuild 18 and the task still supports MSBuild 17.")]
    private static void WriteFileIfChanged(string path, string content)
    {
        var directoryPath = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directoryPath))
        {
            Directory.CreateDirectory(directoryPath);
        }

        if (File.Exists(path) && string.Equals(File.ReadAllText(path), content, StringComparison.Ordinal))
            return;

        File.WriteAllText(path, content, Encoding.UTF8);
    }
}
