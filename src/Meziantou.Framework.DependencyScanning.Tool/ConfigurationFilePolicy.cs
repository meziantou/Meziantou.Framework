namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>
/// Decides which environment variables the <c>nuget.config</c> and <c>.npmrc</c> files can use. A file of the scanned
/// repository chooses both the server and the variable, so it could send any secret of the environment to any server.
/// The files above the repository belong to the user.
/// </summary>
internal sealed class ConfigurationFilePolicy
{
    public const string OptionName = "--allow-environment-variable";

    private readonly FullPath _repositoryRoot;
    private readonly HashSet<string> _allowedVariables;

    /// <param name="repositoryRoot">The folder whose files are not trusted. When it is empty, no file is trusted.</param>
    /// <param name="allowedVariables">The environment variables that the files of the repository can use.</param>
    public ConfigurationFilePolicy(FullPath repositoryRoot, IEnumerable<string> allowedVariables)
    {
        _repositoryRoot = repositoryRoot;
        _allowedVariables = new HashSet<string>(allowedVariables, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    }

    /// <summary>Gets a policy that trusts no file and allows no environment variable.</summary>
    public static ConfigurationFilePolicy Strict { get; } = new(FullPath.Empty, []);

    public bool IsRepositoryFile(FullPath filePath) => _repositoryRoot.IsEmpty || filePath.IsChildOf(_repositoryRoot);

    public bool IsAllowedVariable(string name) => _allowedVariables.Contains(name);

    public static string GetNotAllowedMessage(IReadOnlyCollection<string> variables)
    {
        var noun = variables.Count is 1 ? "variable" : "variables";
        return $"it uses the environment {noun} {string.Join(", ", variables.Select(static name => $"'{name}'"))}. If you trust the repository with this value, use '{OptionName} {string.Join(' ', variables)}'";
    }
}
