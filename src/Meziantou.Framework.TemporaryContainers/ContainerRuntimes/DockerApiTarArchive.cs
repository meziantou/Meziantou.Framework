using System.Formats.Tar;
using System.IO.Pipelines;
using System.Net;
using System.Net.Http.Headers;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Builds and reads the tar payloads the Docker Engine API exchanges: the build context of <c>POST /build</c>, and the body of <c>GET</c> and <c>PUT /containers/{id}/archive</c>.</summary>
internal static class DockerApiTarArchive
{
    /// <summary>The mode of a file written from a stream, which has no mode of its own.</summary>
    internal const UnixFileMode RegularFileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;

    private const UnixFileMode DirectoryMode = RegularFileMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    // Windows has no executable bit to read, so the docker CLI marks everything it sends from a Windows host as
    // executable: a script in a build context must still run once it is copied into a Linux image.
    private const UnixFileMode WindowsFileMode = RegularFileMode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;

    /// <summary>The permissions a file copied from a container keeps. The special bits (setuid, setgid, sticky) are dropped: the content of a container is not trusted.</summary>
    internal const UnixFileMode PermissionsMask = (UnixFileMode)0x1FF;

    /// <summary>Writes an archive holding <paramref name="content"/> as its only file entry.</summary>
    /// <param name="destination">The stream the archive is written to, typically the body of a request. It does not need to be seekable.</param>
    /// <param name="entryName">The name the file takes inside the archive, which is the name it takes in the container.</param>
    /// <param name="content">The content of the file. It must be seekable: the tar entry declares its length before the content. See <see cref="EnsureSeekableAsync"/>.</param>
    /// <param name="mode">The permissions the file gets in the container.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    public static async Task WriteFileAsync(Stream destination, string entryName, Stream content, UnixFileMode mode, CancellationToken cancellationToken)
    {
        await using var writer = new TarWriter(destination, TarEntryFormat.Pax, leaveOpen: true);
        var entry = new PaxTarEntry(TarEntryType.RegularFile, entryName)
        {
            DataStream = content,
            Mode = mode,
        };

        await writer.WriteEntryAsync(entry, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns a seekable stream with the content of <paramref name="content"/>: the stream itself when it is seekable, and a copy in a private temporary file, deleted when the returned stream is disposed, otherwise.</summary>
    /// <remarks>A tar entry declares its length before its content, so a stream whose length is unknown has to be read whole first. A temporary file keeps that copy out of memory.</remarks>
    public static async Task<Stream> EnsureSeekableAsync(Stream content, CancellationToken cancellationToken)
    {
        if (content.CanSeek)
            return content;

        var tempFile = PrivateTemporaryFile.CreatePath();
        try
        {
            await using (var file = PrivateTemporaryFile.Create(tempFile))
                await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);

            return new TemporaryFileStream(tempFile);
        }
        catch
        {
            File.Delete(tempFile);
            throw;
        }
    }

    /// <summary>Creates the body of a request whose content is written by <paramref name="write"/> while the request is sent, so the archive is never held in memory or in a file.</summary>
    public static HttpContent CreateContent(Func<Stream, CancellationToken, Task> write) => new StreamingTarContent(write);

    /// <summary>Gets the permissions a host file keeps once it is copied into a container.</summary>
    public static UnixFileMode GetFileMode(string path)
        => OperatingSystem.IsWindows() ? WindowsFileMode : File.GetUnixFileMode(path);

    /// <summary>Writes an archive of <paramref name="directory"/> and everything below it.</summary>
    /// <param name="destination">The stream the archive is written to, typically the body of a request. It does not need to be seekable.</param>
    /// <param name="directory">The directory to archive.</param>
    /// <param name="entryPrefix">A directory name every entry is placed under, or an empty string to archive the content of <paramref name="directory"/> at the root. When it is not empty, it must end with a slash.</param>
    /// <param name="additionalFile">A file to add to the archive under a name of the caller's choosing, on top of the content of <paramref name="directory"/>.</param>
    /// <param name="ignore">The rules of the <c>.dockerignore</c> file of a build context, or <see langword="null"/> to archive everything.</param>
    /// <param name="onSocketSkipped">A callback that receives the path of the unix sockets, which an archive cannot hold.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    public static async Task WriteDirectoryAsync(Stream destination, string directory, string entryPrefix, (string SourcePath, string EntryName)? additionalFile, DockerIgnore? ignore, Action<string>? onSocketSkipped, CancellationToken cancellationToken)
    {
        await using var writer = new TarWriter(destination, TarEntryFormat.Pax, leaveOpen: true);
        var root = new DirectoryInfo(directory);
        if (entryPrefix.Length > 0)
        {
            await WriteEntryAsync(writer, root.FullName, entryPrefix, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            // BuildKit looks for the header of a file in the first 1024 bytes to tell an archive from a Dockerfile, and
            // the extended attributes of a pax entry come before that header. This entry has none.
            var rootEntry = new UstarTarEntry(TarEntryType.Directory, "./") { Mode = DirectoryMode, ModificationTime = DateTimeOffset.UnixEpoch };
            await writer.WriteEntryAsync(rootEntry, cancellationToken).ConfigureAwait(false);
        }

        // .dockerignore is a client-side filter the daemon never sees, so it is applied here, like the docker CLI does.
        await WriteDirectoryContentAsync(writer, root, entryPrefix, relativePrefix: "", parentMatches: null, ignore, onSocketSkipped, cancellationToken).ConfigureAwait(false);

        if (additionalFile is var (sourcePath, additionalEntryName))
            await WriteEntryAsync(writer, sourcePath, additionalEntryName, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Copies the content of a build context, without the files the ignore file excludes, to another directory of the host.</summary>
    /// <param name="directory">The build context.</param>
    /// <param name="destinationDirectory">An existing, empty directory.</param>
    /// <param name="ignore">The rules of the ignore file.</param>
    /// <param name="onSocketSkipped">A callback that receives the path of the unix sockets, which are not copied.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    public static async Task CopyBuildContextAsync(string directory, string destinationDirectory, DockerIgnore ignore, Action<string>? onSocketSkipped, CancellationToken cancellationToken)
    {
        // The archive goes through a pipe, so the copy holds the files that the Docker Engine API would receive
        var pipe = new Pipe();
        var write = WriteAsync();
        try
        {
            await ExtractToDirectoryAsync(pipe.Reader.AsStream(leaveOpen: true), destinationDirectory, stripFirstSegment: false, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // The writer does not wait for a reader that is done
            await pipe.Reader.CompleteAsync().ConfigureAwait(false);
            await write.ConfigureAwait(false);
        }

        async Task WriteAsync()
        {
            try
            {
                await using var stream = pipe.Writer.AsStream(leaveOpen: true);
                await WriteDirectoryAsync(stream, directory, entryPrefix: "", additionalFile: null, ignore, onSocketSkipped, cancellationToken).ConfigureAwait(false);
                await pipe.Writer.CompleteAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // The reader throws it
                await pipe.Writer.CompleteAsync(ex).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Writes the content of a directory, recursively. A symbolic link is archived as a link, like the docker CLI does, and a linked directory is not walked into.</summary>
    private static async Task WriteDirectoryContentAsync(TarWriter writer, DirectoryInfo directory, string entryPrefix, string relativePrefix, bool[]? parentMatches, DockerIgnore? ignore, Action<string>? onSocketSkipped, CancellationToken cancellationToken)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.None,
        };

        foreach (var item in directory.EnumerateFileSystemInfos("*", options))
        {
            var entryName = entryPrefix + item.Name;
            var relativePath = relativePrefix + item.Name;
            if (item is DirectoryInfo subdirectory && item.LinkTarget is null)
            {
                bool[]? matches = null;
                var excluded = ignore?.IsDirectoryExcluded(relativePath, parentMatches, out matches) is true;

                // An excluded directory is still walked when an exception can bring back something below it. Its own
                // entry is left out: the daemon creates the parent directories of the entries it extracts.
                if (excluded && ignore?.CanIncludeBelow(relativePath) is not true)
                    continue;

                if (!excluded)
                    await WriteEntryAsync(writer, subdirectory.FullName, entryName + "/", cancellationToken).ConfigureAwait(false);

                await WriteDirectoryContentAsync(writer, subdirectory, entryName + "/", relativePath + "/", matches, ignore, onSocketSkipped, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (ignore?.IsExcluded(relativePath, parentMatches) is true)
                continue;

            try
            {
                await WriteEntryAsync(writer, item.FullName, entryName, cancellationToken).ConfigureAwait(false);
            }
            catch (IOException) when (IsUnixSocket(item))
            {
                // A socket only means something to the process that listens on it. The docker CLI leaves it out too.
                onSocketSkipped?.Invoke(item.FullName);
            }
        }
    }

    /// <summary>Determines whether an entry the archive refused is a unix socket. .NET does not report the type of the entry, but a socket is empty and is the only entry that cannot be opened like a file for a reason other than its permissions.</summary>
    private static bool IsUnixSocket(FileSystemInfo item)
    {
        if (OperatingSystem.IsWindows() || item is not FileInfo { Exists: true, Length: 0 })
            return false;

        try
        {
            using var handle = File.OpenHandle(item.FullName);
            return false;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (IOException)
        {
            return true;
        }
    }

    /// <summary>Writes a host file system entry. The entry keeps the type and the permissions of the host entry, so a script stays executable once it reaches the container.</summary>
    private static async Task WriteEntryAsync(TarWriter writer, string path, string entryName, CancellationToken cancellationToken)
    {
        if (!OperatingSystem.IsWindows())
        {
            await writer.WriteEntryAsync(path, entryName, cancellationToken).ConfigureAwait(false);
            return;
        }

        // On Windows, the writer reads the mode from nowhere, so the entry is built here with the mode the docker CLI uses.
        var info = new FileInfo(path);
        if (info.LinkTarget is { } linkTarget)
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.SymbolicLink, entryName) { LinkName = linkTarget.Replace('\\', '/'), Mode = WindowsFileMode }, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (Directory.Exists(path))
        {
            await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.Directory, entryName) { Mode = WindowsFileMode }, cancellationToken).ConfigureAwait(false);
            return;
        }

        await using var content = File.OpenRead(path);
        await writer.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, entryName) { DataStream = content, Mode = WindowsFileMode }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Opens the content of the file an archive returned by <c>GET /containers/{id}/archive</c> holds. The content is read from the archive as the returned stream is read, so the file is never held in memory.</summary>
    /// <param name="archive">The archive returned by the daemon. The returned stream owns it.</param>
    /// <param name="containerPath">The path that was requested, used to report a path that turned out not to be a file.</param>
    /// <param name="owner">An object disposed with the returned stream, such as the response the archive is read from.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A stream, which cannot seek, positioned at the beginning of the content of the file, whose length is known, and the metadata of the file.</returns>
    /// <exception cref="FileNotFoundException">The archive does not hold a file: the path is a directory, or a link that was not resolved.</exception>
    public static async Task<(Stream Content, UnixFileMode Mode, DateTimeOffset ModificationTime)> OpenSingleFileAsync(Stream archive, string containerPath, IDisposable? owner, CancellationToken cancellationToken)
    {
        TarReader? reader = null;
        var transferred = false;
        try
        {
            reader = new TarReader(archive, leaveOpen: true);

            // The daemon archives the requested path as the first entry. A directory comes with everything below it, so
            // the first entry is the only one that says what the path is.
            var entry = await GetNextEntryAsync(reader, cancellationToken).ConfigureAwait(false);
            if (entry is null || !IsRegularFile(entry.EntryType))
                throw new FileNotFoundException($"The path '{containerPath}' does not point to a file in the container.", containerPath);

            // An empty file has no data stream at all. The stream takes the reader, the archive and the owner over.
            var stream = new TarEntryStream(entry.DataStream, entry.Length, reader, archive, owner);
            reader = null;
            transferred = true;
            return (stream, entry.Mode, entry.ModificationTime);
        }
        finally
        {
            reader?.Dispose();
            if (!transferred)
            {
                await archive.DisposeAsync().ConfigureAwait(false);
                owner?.Dispose();
            }
        }
    }

    /// <summary>Extracts an archive returned by <c>GET /containers/{id}/archive</c> below <paramref name="destinationDirectory"/>.</summary>
    /// <param name="archive">The archive returned by the daemon.</param>
    /// <param name="destinationDirectory">The directory the entries are written to.</param>
    /// <param name="stripFirstSegment">Drops the leading directory of every entry, which is how <c>docker cp</c> gives a copied directory the name of a destination that does not exist yet.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task that completes once every entry is written.</returns>
    public static async Task ExtractToDirectoryAsync(Stream archive, string destinationDirectory, bool stripFirstSegment, CancellationToken cancellationToken)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(destinationDirectory));

        // The metadata of a directory is set once its content is written: the content changes its modification time, and
        // the permissions can forbid to write it.
        var directories = new List<(string Path, UnixFileMode Mode, DateTimeOffset ModificationTime)>();

        await using var reader = new TarReader(archive, leaveOpen: true);
        while (await GetNextEntryAsync(reader, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            var entryName = GetEntryName(entry.Name, stripFirstSegment);
            if (entryName.Length == 0)
            {
                // The destination takes the place of the copied directory
                if (stripFirstSegment && entry.EntryType is TarEntryType.Directory)
                    CreateDirectory(root, entry);

                continue;
            }

            // The names come from the container, so nothing is written outside the destination, neither through a
            // name that climbs out of it nor through a link an earlier entry created.
            var destination = GetSafeDestinationPath(root, destinationDirectory, entryName);
            EnsureNoLinkBetween(root, destination, entryName);

            switch (entry.EntryType)
            {
                case TarEntryType.Directory:
                    CreateDirectory(destination, entry);
                    break;

                case TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile:
                    PrepareFileDestination(destination);
                    await WriteHostFileAsync(destination, entry.DataStream, entry.Mode, entry.ModificationTime, cancellationToken).ConfigureAwait(false);
                    break;

                case TarEntryType.SymbolicLink:
                    // The link is recreated as it is, like 'docker cp' does. The check above keeps a later entry from
                    // being written through it, so a link pointing outside the destination is harmless.
                    PrepareFileDestination(destination);
                    File.CreateSymbolicLink(destination, entry.LinkName);
                    break;

                case TarEntryType.HardLink:
                    // The target of a hard link is an earlier entry of the same archive, named from its root.
                    var linkTargetName = GetEntryName(entry.LinkName, stripFirstSegment);
                    var linkTarget = GetSafeDestinationPath(root, destinationDirectory, linkTargetName);
                    EnsureNoLinkBetween(root, linkTarget, linkTargetName);
                    PrepareFileDestination(destination);

                    // A hard link to a symbolic link is another name of the link itself: 'docker cp' links it without
                    // following it, so the entry becomes the same link. Copying would read the file the link points
                    // to, which an earlier entry can place anywhere on the host.
                    if (new FileInfo(linkTarget).LinkTarget is { } symbolicLinkTarget)
                        File.CreateSymbolicLink(destination, symbolicLinkTarget);
                    else
                        File.Copy(linkTarget, destination);

                    break;

                default:
                    // Devices and pipes cannot be recreated by an unprivileged process, and they carry no content.
                    break;
            }
        }

        // From the last one, as setting the metadata of a directory can forbid to access the ones below it
        for (var i = directories.Count - 1; i >= 0; i--)
        {
            var (path, mode, modificationTime) = directories[i];

            // A link would change the metadata of a directory outside of the destination
            if (new DirectoryInfo(path).LinkTarget is not null)
                continue;

            Directory.SetLastWriteTimeUtc(path, modificationTime.UtcDateTime);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, mode & PermissionsMask);
        }

        void CreateDirectory(string path, TarEntry entry)
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(path);
            }
            else
            {
                // The content of a private directory is private while it is written too
                var mode = (entry.Mode & PermissionsMask) | UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
                Directory.CreateDirectory(path, mode);
                if (new DirectoryInfo(path).LinkTarget is null)
                    File.SetUnixFileMode(path, mode);
            }

            directories.Add((path, entry.Mode, entry.ModificationTime));
        }
    }

    /// <summary>Writes a file of the host with the permissions and the modification time it has in the container, like <c>docker cp</c> does. The file never has more permissions than that, even while it is written.</summary>
    public static async Task WriteHostFileAsync(string path, Stream? content, UnixFileMode mode, DateTimeOffset modificationTime, CancellationToken cancellationToken)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.Create,
            Access = FileAccess.Write,
            Share = FileShare.None,
            Options = FileOptions.Asynchronous,
        };

        mode &= PermissionsMask;
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = mode;

            // An earlier copy can have created a file that its owner cannot write
            if (File.Exists(path) && File.GetUnixFileMode(path) is var currentMode && !currentMode.HasFlag(UnixFileMode.UserWrite))
                File.SetUnixFileMode(path, currentMode | UnixFileMode.UserWrite);
        }

        await using (var file = new FileStream(path, options))
        {
            // The mode of a new file depends on the umask, and an existing file keeps its own
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(file.SafeFileHandle, mode);

            if (content is not null)
                await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
        }

        File.SetLastWriteTimeUtc(path, modificationTime.UtcDateTime);
    }

    private static async Task<TarEntry?> GetNextEntryAsync(TarReader reader, CancellationToken cancellationToken)
    {
        while (await reader.GetNextEntryAsync(copyData: false, cancellationToken).ConfigureAwait(false) is { } entry)
        {
            if (entry is not PaxGlobalExtendedAttributesTarEntry)
                return entry;
        }

        return null;
    }

    private static bool IsRegularFile(TarEntryType entryType)
        => entryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.ContiguousFile;

    private static string GetEntryName(string name, bool stripFirstSegment)
    {
        // A backslash is a separator on Windows only. Elsewhere, it is a character of the name.
        var entryName = (OperatingSystem.IsWindows() ? name.Replace('\\', '/') : name).TrimStart('/');
        if (stripFirstSegment)
        {
            var separatorIndex = entryName.IndexOf('/', StringComparison.Ordinal);
            entryName = separatorIndex < 0 ? "" : entryName[(separatorIndex + 1)..];
        }

        return entryName.TrimEnd('/');
    }

    /// <summary>Removes what a previous entry left at the destination of a file, so a link is replaced instead of being written through.</summary>
    private static void PrepareFileDestination(string destination)
    {
        if (Path.GetDirectoryName(destination) is { } parent)
            Directory.CreateDirectory(parent);

        var existing = new FileInfo(destination);
        if (existing.LinkTarget is not null || existing.Exists)
            existing.Delete();
    }

    /// <summary>Resolves an entry name below <paramref name="root"/>. The names come from the container, so an entry that escapes the destination is rejected instead of overwriting a file of the host.</summary>
    internal static string GetSafeDestinationPath(string root, string destinationDirectory, string entryName)
    {
        // The root of a drive keeps its trailing separator, every other directory has none.
        var prefix = Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar;
        var destination = Path.GetFullPath(Path.Combine(root, entryName.Replace('/', Path.DirectorySeparatorChar)));
        if (!string.Equals(destination, root, StringComparison.Ordinal) && !destination.StartsWith(prefix, StringComparison.Ordinal))
            throw new InvalidOperationException($"The archive entry '{entryName}' points outside of '{destinationDirectory}'.");

        return destination;
    }

    /// <summary>Rejects a destination one of whose parent directories below the root is a symbolic link: writing there would follow the link out of the destination.</summary>
    private static void EnsureNoLinkBetween(string root, string destination, string entryName)
    {
        var current = Path.GetDirectoryName(destination);
        while (current is not null && current.Length > root.Length)
        {
            if (new DirectoryInfo(current).LinkTarget is not null)
                throw new InvalidOperationException($"The archive entry '{entryName}' is written through the symbolic link '{current}'.");

            current = Path.GetDirectoryName(current);
        }
    }

    /// <summary>A request body written while the request is sent.</summary>
    private sealed class StreamingTarContent : HttpContent
    {
        private readonly Func<Stream, CancellationToken, Task> _write;

        public StreamingTarContent(Func<Stream, CancellationToken, Task> write)
        {
            _write = write;
            Headers.ContentType = new MediaTypeHeaderValue("application/x-tar");
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) => _write(stream, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) => _write(stream, cancellationToken);

        // The length of the archive is only known once it is written: the body is sent with a chunked encoding.
        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    /// <summary>The content of a tar entry, read from the archive as it is read. Disposing it disposes the archive and what it was read from.</summary>
    private sealed class TarEntryStream(Stream? data, long length, TarReader reader, Stream archive, IDisposable? owner) : Stream
    {
        private long _position;
        private bool _disposed;

        public override bool CanRead => !_disposed;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => length;

        public override long Position
        {
            get => _position;
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (data is null)
                return 0;

            var read = data.Read(buffer);
            _position += read;
            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (data is null)
                return 0;

            var read = await data.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            _position += read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (!_disposed && disposing)
            {
                _disposed = true;
                reader.Dispose();
                archive.Dispose();
                owner?.Dispose();
            }

            base.Dispose(disposing);
        }

        public override async ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                await reader.DisposeAsync().ConfigureAwait(false);
                await archive.DisposeAsync().ConfigureAwait(false);
                owner?.Dispose();
            }

            await base.DisposeAsync().ConfigureAwait(false);
        }
    }
}
