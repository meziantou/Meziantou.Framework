using System.Net;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Reads and writes the files of a container with commands that run inside it. The archive endpoint of the daemon, and the copy commands that use it, only see the file system of the image: not the mounts that exist in the running container only, such as a tmpfs.</summary>
internal static class ContainerFileCommands
{
    // Mounted by the runtimes in every Linux container
    private static readonly string[] RuntimeMounts = ["/proc", "/sys", "/dev"];

    /// <summary>Determines whether a path is on a mount that only exists while the container runs.</summary>
    public static bool IsRequired(ContainerDefinition definition, string path)
    {
        if (!path.StartsWith('/', StringComparison.Ordinal))
            return false;

        var normalizedPath = Normalize(path);
        var isRequired = false;
        var mountLength = -1;
        foreach (var runtimeMount in RuntimeMounts)
            AddMount(runtimeMount, isTmpfs: true);

        foreach (var mount in definition.Mounts)
            AddMount(Normalize(mount.ContainerPath), mount is TmpfsMount);

        return isRequired;

        // The deepest mount is the one the path is on
        void AddMount(string target, bool isTmpfs)
        {
            if (target.Length <= mountLength)
                return;

            if (normalizedPath.StartsWith(target, StringComparison.Ordinal) && (normalizedPath.Length == target.Length || target is "/" || normalizedPath[target.Length] is '/'))
            {
                mountLength = target.Length;
                isRequired = isTmpfs;
            }
        }
    }

    /// <summary>Resolves the <c>.</c> and <c>..</c> segments of a path of a Linux container. <see cref="Path"/> cannot do it: it follows the rules of the host.</summary>
    internal static string Normalize(string path)
    {
        var segments = new List<string>();
        foreach (var segment in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (segment is "..")
            {
                if (segments.Count > 0)
                    segments.RemoveAt(segments.Count - 1);
            }
            else if (segment is not ".")
            {
                segments.Add(segment);
            }
        }

        return "/" + string.Join('/', segments);
    }

    /// <summary>Reads a file with <c>cat</c>. The content is copied to a temporary file, deleted when the returned stream is disposed.</summary>
    public static async Task<Stream> OpenReadAsync(ContainerRuntime runtime, string id, string path, CancellationToken cancellationToken)
    {
        var tempFile = PrivateTemporaryFile.CreatePath();
        try
        {
            await using (var file = PrivateTemporaryFile.Create(tempFile))
            {
                var options = CreateOptions(["cat", "--", path]);
                options.StandardOutput = file;
                var result = await runtime.ExecAsync(id, options, cancellationToken).ConfigureAwait(false);
                if (result.ExitCode != 0)
                    throw CreateException(runtime, $"Unable to read '{path}' from the container", result);
            }

            return new TemporaryFileStream(tempFile);
        }
        catch
        {
            File.Delete(tempFile);
            throw;
        }
    }

    /// <summary>Writes a file.</summary>
    /// <param name="runtime">The runtime of the container.</param>
    /// <param name="id">The id of the container.</param>
    /// <param name="path">The path of the file. When <paramref name="fileName"/> is set and the path is a directory, the file is written in the directory.</param>
    /// <param name="fileName">The name of the file in an existing directory.</param>
    /// <param name="content">The content of the file.</param>
    /// <param name="mode">The permissions of the file.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    public static async Task WriteFileAsync(ContainerRuntime runtime, string id, string path, string? fileName, Stream content, UnixFileMode mode, CancellationToken cancellationToken)
    {
        // A new file is only readable by its owner until its permissions are set. The kernel refuses to change the ones of
        // its settings (/proc/sys), and the ones of a device are not those of a file.
        const string Script = """
            path=$1
            if [ -n "$2" ] && [ -d "$path" ]; then path=${path%/}/$2; fi
            exists=
            if [ -e "$path" ]; then exists=1; fi
            umask 077
            cat > "$path" || exit
            if [ -f "$path" ]; then chmod "$3" "$path" || [ -n "$exists" ]; fi
            """;

        var options = CreateOptions(["sh", "-c", Script.ReplaceLineEndings("\n"), "sh", path, fileName ?? "", Convert.ToString((int)mode, 8)]);
        options.StandardInput = InputSource.FromStream(content);
        var result = await runtime.ExecAsync(id, options, cancellationToken).ConfigureAwait(false);
        if (result.ExitCode != 0)
            throw CreateException(runtime, $"Unable to write '{path}' to the container", result);
    }

    /// <summary>Sets the permissions of a file that was just copied.</summary>
    /// <param name="runtime">The runtime of the container.</param>
    /// <param name="id">The id of the container.</param>
    /// <param name="path">The destination of the copy. When it is a directory, the file is in the directory.</param>
    /// <param name="fileName">The name of the file in an existing directory.</param>
    /// <param name="mode">The permissions of the file.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The result of the command, which fails when the image has no shell or no <c>chmod</c>.</returns>
    public static Task<ExecResult> SetFileModeAsync(ContainerRuntime runtime, string id, string path, string fileName, UnixFileMode mode, CancellationToken cancellationToken)
    {
        const string Script = """
            path=$1
            if [ -d "$path" ]; then path=${path%/}/$2; fi
            chmod "$3" "$path"
            """;

        return runtime.ExecAsync(id, CreateOptions(["sh", "-c", Script.ReplaceLineEndings("\n"), "sh", path, fileName, Convert.ToString((int)mode, 8)]), cancellationToken);
    }

    public static async Task<bool> IsDirectoryAsync(ContainerRuntime runtime, string id, string path, CancellationToken cancellationToken)
    {
        var result = await runtime.ExecAsync(id, CreateOptions(["test", "-d", path]), cancellationToken).ConfigureAwait(false);
        return result.ExitCode == 0;
    }

    /// <summary>Gets the permissions of a file, or the ones of a private file when the image has no command to read them.</summary>
    public static async Task<UnixFileMode> GetFileModeAsync(ContainerRuntime runtime, string id, string path, CancellationToken cancellationToken)
    {
        const UnixFileMode DefaultMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        try
        {
            var result = await runtime.ExecAsync(id, CreateOptions(["stat", "-L", "-c", "%a", path]), cancellationToken).ConfigureAwait(false);
            var text = result.StandardOutput.Trim();
            return result.ExitCode == 0 && text.Length is > 0 and <= 4 && !text.AsSpan().ContainsAnyExceptInRange('0', '7') ? (UnixFileMode)Convert.ToInt32(text, 8) : DefaultMode;
        }
        catch (ContainerRuntimeException)
        {
            return DefaultMode;
        }
    }

    private static ExecOptions CreateOptions(IReadOnlyList<string> command)
    {
        // The other ways of copying a file do not depend on the user of the container
        var options = new ExecOptions { User = "0" };
        foreach (var item in command)
            options.Command.Add(item);

        return options;
    }

    private static ContainerRuntimeException CreateException(ContainerRuntime runtime, string message, ExecResult result)
        => new($"{message}: the path is on a mount that only exists in the running container, and the command that accesses it exited with code {result.ExitCode.ToString(CultureInfo.InvariantCulture)}. {result.StandardError.Trim()} {result.StandardOutput.Trim()}".TrimEnd(), runtime, statusCode: (HttpStatusCode?)null);
}
