using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>A file holding the environment variables passed to a CLI with <c>--env-file</c>. The values often are secrets, and the command line of a process can be read by every user of the machine, while the file is only readable by the current user.</summary>
internal sealed class EnvironmentFile : IDisposable
{
    /// <summary>The runtimes read the file line by line, and refuse a line of 64 KB.</summary>
    private const int MaxLineLength = 64 * 1024;

    // A variable given to the CLI through its own environment must not change what the CLI does
    private static readonly string[] CliVariablePrefixes = ["DOCKER", "BUILDKIT", "BUILDX", "COMPOSE", "PODMAN", "CONTAINER", "REGISTRY", "STORAGE", "GO", "LD_", "DYLD_", "XDG_", "SSL_", "SSH_", "HTTP_", "HTTPS_", "FTP_", "ALL_PROXY", "NO_PROXY", "OTEL_", "GRPC_", "LC_"];

    private readonly HashSet<string> _names;
    private readonly HashSet<string> _inheritedNames;

    private EnvironmentFile(string? path, HashSet<string> names, HashSet<string> inheritedNames, Dictionary<string, string?> processVariables)
    {
        Path = path;
        _names = names;
        _inheritedNames = inheritedNames;
        ProcessVariables = processVariables;
    }

    /// <summary>The path of the file, or <see langword="null"/> when no variable can be written in a file.</summary>
    public string? Path { get; }

    /// <summary>The variables that a file cannot hold, and that the CLI must find in its own environment: their name only is on the command line.</summary>
    public IReadOnlyDictionary<string, string?> ProcessVariables { get; }

    /// <summary>Determines whether the file holds a variable. The ones it does not hold must still be passed on the command line.</summary>
    public bool Contains(string name) => _names.Contains(name);

    /// <summary>Writes the variables that can be expressed in an environment file. Returns <see langword="null"/> when all of them must be passed on the command line.</summary>
    public static EnvironmentFile? Create(IEnumerable<KeyValuePair<string, string>> variables)
        => Create(variables, OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    /// <param name="variables">The variables.</param>
    /// <param name="processNameComparer">How the host compares the names of the variables of a process.</param>
    internal static EnvironmentFile? Create(IEnumerable<KeyValuePair<string, string>> variables, StringComparer processNameComparer)
    {
        var content = new StringBuilder();
        var names = new HashSet<string>(StringComparer.Ordinal);
        var inheritedNames = new HashSet<string>(StringComparer.Ordinal);
        var processVariables = new Dictionary<string, string?>(processNameComparer);
        foreach (var (name, value) in variables)
        {
            if (!CanBeWritten(name, value))
            {
                // The process of the command line can only hold one of the names that its host does not tell apart
                if (CanBeInherited(name, value) && processVariables.TryAdd(name, value))
                    inheritedNames.Add(name);

                continue;
            }

            content.Append(name).Append('=').Append(value).Append('\n');
            names.Add(name);
        }

        if (names.Count == 0)
            return processVariables.Count == 0 ? null : new EnvironmentFile(path: null, names, inheritedNames, processVariables);

        var path = PrivateTemporaryFile.CreatePath();
        using (var stream = PrivateTemporaryFile.Create(path))
        {
            stream.Write(new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content.ToString()));
        }

        return new EnvironmentFile(path, names, inheritedNames, processVariables);
    }

    /// <summary>A file holds one variable per line, so a value that spans lines cannot be written. The runtimes also disagree on the rest of the syntax: podman removes the quotes around a value and reads a name ending with '*' as a pattern of host variables, and Apple's parser skips comments. A variable that any of them would read differently stays on the command line.</summary>
    internal static bool CanBeWritten(string name, string value)
    {
        // A byte order mark is only a part of the name when it is not at the start of the file
        if (name.Length == 0 || name[0] is '\uFEFF' || name.AsSpan().ContainsAny(" \t\r\n#=*"))
            return false;

        return !value.AsSpan().ContainsAny("\r\n#") && !value.StartsWith('"', StringComparison.Ordinal) && !value.StartsWith('\'', StringComparison.Ordinal) &&
               Encoding.UTF8.GetByteCount(name) + Encoding.UTF8.GetByteCount(value) + "=\n".Length < MaxLineLength;
    }

    /// <summary>Determines whether a variable can be given to the CLI through its own environment, which the other users of the machine cannot read either.</summary>
    internal static bool CanBeInherited(string name, string value)
    {
        if (name.Length == 0 || char.IsAsciiDigit(name[0]) || value.Contains('\0', StringComparison.Ordinal))
            return false;

        foreach (var c in name)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c is not '_')
                return false;
        }

        return Environment.GetEnvironmentVariable(name) is null && !CliVariablePrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Adds environment variables to a command line: through the file for the ones it holds, as <c>--env name=value</c> for the others.</summary>
    public static void AddArguments(List<string> args, IEnumerable<KeyValuePair<string, string>> variables, EnvironmentFile? environmentFile)
    {
        if (environmentFile?.Path is not null)
        {
            args.Add("--env-file");
            args.Add(environmentFile.Path);
        }

        foreach (var (name, value) in variables)
        {
            if (environmentFile?.Contains(name) is true)
                continue;

            args.Add("--env");
            args.Add(environmentFile?._inheritedNames.Contains(name) is true ? name : $"{name}={value}");
        }
    }

    public void Dispose()
    {
        if (Path is null)
            return;

        try
        {
            File.Delete(Path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
