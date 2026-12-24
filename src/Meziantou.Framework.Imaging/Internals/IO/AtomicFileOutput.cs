using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.Imaging.Internals;

/// <summary>
/// A path output published atomically: bytes go to a new temporary file in the destination
/// directory, which replaces the destination (a same-directory rename) only after the output completed successfully.
/// When the path is a symbolic link, the destination is the file it leads to, as for a file opened for writing: the link stays.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item><description>The temporary file is created with <see cref="FileMode.CreateNew"/> (an existing file is never reused or truncated) and a random name, so it is owned by this output.</description></item>
/// <item><description>On failure, cancellation or abort, the temporary file is closed and deleted, and an existing destination is left untouched. Only the owned temporary file is ever deleted.</description></item>
/// <item><description>
/// The new file keeps the permissions of the destination it replaces: on Unix, the temporary file is created with the mode
/// of the destination, so that it is never more readable than the destination, even while it is written, then gets the bits
/// that the umask removed; on Windows, the destination is replaced with <see cref="File.Replace(string, string, string?, bool)"/>,
/// which keeps its access control list. A file that replaces nothing has the default permissions of a new file.
/// </description></item>
/// <item><description>No crash-durability guarantee is made: the data is not flushed to the storage device (no fsync) before the rename.</description></item>
/// </list>
/// </remarks>
internal sealed class AtomicFileOutput
{
    /// <summary>The most symbolic links followed from a path, as on Linux: beyond, the links are considered to form a loop.</summary>
    private const int MaxSymbolicLinks = 40;

    /// <summary>
    /// The most characters of the destination name in the temporary name: at most 3 bytes each in UTF-8, so that the temporary
    /// name is far below the limit of the file systems (255 bytes, 143 on eCryptfs) whatever the length of the destination name.
    /// </summary>
    private const int MaxTemporaryNamePrefixLength = 32;

    private FileStream? _stream;

    private AtomicFileOutput(string destinationPath, string temporaryPath, FileStream stream)
    {
        DestinationPath = destinationPath;
        TemporaryPath = temporaryPath;
        _stream = stream;
    }

    /// <summary>Gets the full path of the file to create or replace: the target of the path when it is a symbolic link.</summary>
    public string DestinationPath { get; }

    /// <summary>Gets the full path of the owned temporary file.</summary>
    public string TemporaryPath { get; }

    /// <summary>Gets the stream of the temporary file.</summary>
    /// <exception cref="ObjectDisposedException">The output was published or aborted.</exception>
    public FileStream Stream => _stream ?? throw new ObjectDisposedException(nameof(AtomicFileOutput));

    /// <summary>Gets a value indicating whether the destination was replaced.</summary>
    public bool IsPublished { get; private set; }

    /// <summary>Gets a value indicating whether the output was aborted: the temporary file is closed and deleted, and is no longer owned.</summary>
    public bool IsAborted { get; private set; }

    /// <summary>Gets a value indicating whether the output was aborted by <see cref="AbortAsync"/> (tests only).</summary>
    internal bool IsAbortedAsynchronously { get; private set; }

    /// <summary>Creates the temporary file next to <paramref name="path"/>, or next to the target of the symbolic link it names.</summary>
    /// <param name="path">The destination path.</param>
    /// <param name="asynchronous">Whether the file is opened for asynchronous I/O.</param>
    /// <returns>The output.</returns>
    /// <exception cref="IOException">The directory does not exist, the file cannot be created, or the symbolic links form a loop.</exception>
    public static AtomicFileOutput Create(string path, bool asynchronous)
    {
        var fullPath = Path.GetFullPath(path);
        if (Path.GetFileName(fullPath).Length == 0)
            throw new ArgumentException($"The path '{path}' does not name a file.", nameof(path));

        var destination = ResolveSymbolicLink(fullPath);
        var directory = Path.GetDirectoryName(destination) ?? throw new ArgumentException($"The path '{path}' has no directory.", nameof(path));
        var name = Path.GetFileName(destination);
        if (name.Length > MaxTemporaryNamePrefixLength)
        {
            name = name[..(char.IsHighSurrogate(name[MaxTemporaryNamePrefixLength - 1]) ? MaxTemporaryNamePrefixLength - 1 : MaxTemporaryNamePrefixLength)];
        }

        var attempts = 0;
        var mode = GetUnixFileMode(destination);
        while (true)
        {
            var temporary = Path.Combine(directory, "." + name + "." + Guid.NewGuid().ToString("N")[..12] + ".tmp");
            try
            {
                var options = new FileStreamOptions
                {
                    Mode = FileMode.CreateNew,
                    Access = FileAccess.Write,
                    Share = FileShare.None,
                    BufferSize = 0,
                    Options = asynchronous ? FileOptions.Asynchronous : FileOptions.None,
                };
                if (mode is { } unixCreateMode && !OperatingSystem.IsWindows())
                {
                    options.UnixCreateMode = unixCreateMode;
                }

                var stream = new FileStream(temporary, options);
                if (mode is { } unixFileMode && !OperatingSystem.IsWindows())
                {
                    RestoreUnixFileMode(stream.SafeFileHandle, unixFileMode);
                }

                return new AtomicFileOutput(destination, temporary, stream);
            }
            catch (IOException) when (++attempts < 5 && File.Exists(temporary))
            {
                // Name collision with a file we do not own: never touch it, try another name
            }
        }
    }

    /// <summary>Closes the temporary file and atomically replaces the destination with it.</summary>
    public void Publish()
    {
        var stream = Stream;
        stream.Flush();
        stream.Dispose();
        _stream = null;
        ReplaceDestination();
        IsPublished = true;
    }

    /// <summary>Asynchronously flushes and closes the temporary file, then atomically replaces the destination with it.</summary>
    public async ValueTask PublishAsync(CancellationToken cancellationToken)
    {
        var stream = Stream;
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        await stream.DisposeAsync().ConfigureAwait(false);
        _stream = null;
        cancellationToken.ThrowIfCancellationRequested();
        ReplaceDestination();
        IsPublished = true;
    }

    /// <summary>
    /// Gets the file that a path leads to: the path itself, or the final target of the symbolic link it names, which may not
    /// exist (opening a link to a missing file for writing creates this file).
    /// </summary>
    /// <param name="fullPath">The full path.</param>
    /// <returns>The full path of the file.</returns>
    /// <exception cref="IOException">The links form a loop.</exception>
    private static string ResolveSymbolicLink(string fullPath)
    {
        if (new FileInfo(fullPath).LinkTarget is null)
            return fullPath;

        if (!OperatingSystem.IsWindows())
            return ResolveUnixPath(fullPath);

        if (File.ResolveLinkTarget(fullPath, returnFinalTarget: true) is not { } target)
            return fullPath;

        // .NET removes the "\\?\" prefix of the final path, which leaves "UNC\server\share" for a file of a network share
        const string UncPrefix = @"UNC\";
        var targetPath = target.ToString();
        return targetPath.StartsWith(UncPrefix, StringComparison.Ordinal) ? string.Concat(@"\\", targetPath.AsSpan(UncPrefix.Length)) : target.FullName;
    }

    /// <summary>
    /// Follows every symbolic link of a path, its directories included, as the system does: ".." in the target of a link is the
    /// parent of the directory that really contains the link, whereas <see cref="File.ResolveLinkTarget(string, bool)"/>
    /// removes it with the previous name of the path, which may itself be a link to another place.
    /// </summary>
    private static string ResolveUnixPath(string fullPath)
    {
        var names = new Stack<string>();
        Push(names, fullPath);
        var current = "/";
        var linkCount = 0;
        while (names.TryPop(out var name))
        {
            if (name is ".")
                continue;

            if (name is "..")
            {
                current = Path.GetDirectoryName(current) ?? "/";
                continue;
            }

            var next = Path.Combine(current, name);
            if (new FileInfo(next).LinkTarget is not { } target)
            {
                current = next;
                continue;
            }

            if (++linkCount > MaxSymbolicLinks)
                throw new IOException($"The path '{fullPath}' has too many levels of symbolic links.");

            if (target is ['/', ..])
            {
                current = "/";
            }

            Push(names, target);
        }

        return current;

        static void Push(Stack<string> names, string path)
        {
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            for (var i = parts.Length - 1; i >= 0; i--)
            {
                names.Push(parts[i]);
            }
        }
    }

    /// <summary>
    /// Gives the temporary file the bits of the mode that the umask removed. Best effort: a file system that has no permissions
    /// may refuse, and the file is then only less accessible than the one it replaces.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    private static void RestoreUnixFileMode(SafeFileHandle handle, UnixFileMode mode)
    {
        try
        {
            if (File.GetUnixFileMode(handle) != mode)
            {
                File.SetUnixFileMode(handle, mode);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // See the summary
        }
    }

    /// <summary>Gets the mode of an existing destination on Unix, or <see langword="null"/>: the default mode of a new file.</summary>
    private static UnixFileMode? GetUnixFileMode(string destination)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(destination))
            return null;

        try
        {
            return File.GetUnixFileMode(destination);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Renames the temporary file to the destination; on Windows, an existing destination keeps its access control list.</summary>
    private void ReplaceDestination()
    {
        if (OperatingSystem.IsWindows() && File.Exists(DestinationPath))
        {
            try
            {
                File.Replace(TemporaryPath, DestinationPath, destinationBackupFileName: null, ignoreMetadataErrors: true);
                return;
            }
            catch (FileNotFoundException) when (!File.Exists(DestinationPath) && File.Exists(TemporaryPath))
            {
                // The destination was deleted in the meantime: the temporary file becomes it
            }
        }

        File.Move(TemporaryPath, DestinationPath, overwrite: true);
    }

    /// <summary>
    /// Closes and deletes the temporary file, leaving the destination untouched. Best effort: never throws. Only the first
    /// abort deletes the file: once deleted, its name is no longer owned.
    /// </summary>
    public void Abort()
    {
        if (IsPublished || IsAborted)
            return;

        IsAborted = true;

        try
        {
            _stream?.Dispose();
        }
        catch (IOException)
        {
            // Closing may flush buffered bytes to a failing device; the file is deleted anyway
        }

        _stream = null;
        DeleteTemporaryFile();
    }

    /// <summary>Asynchronously closes and deletes the temporary file, like <see cref="Abort"/>. Best effort: never throws.</summary>
    public async ValueTask AbortAsync()
    {
        if (IsPublished || IsAborted)
            return;

        IsAborted = true;
        IsAbortedAsynchronously = true;

        try
        {
            if (_stream is not null)
            {
                await _stream.DisposeAsync().ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            // See Abort
        }

        _stream = null;
        DeleteTemporaryFile();
    }

    private void DeleteTemporaryFile()
    {
        try
        {
            File.Delete(TemporaryPath);
        }
        catch (IOException)
        {
            // Best effort: the temporary file is hidden and its name starts like the one of the destination
        }
        catch (UnauthorizedAccessException)
        {
            // Same
        }
    }
}
