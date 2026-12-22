using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.Compression.Internals;

/// <summary>
/// The file that receives the content of an entry. The content is written under a temporary name of the same directory, and
/// the file gets its name when <see cref="Commit"/> is called, once the content is verified: a failed extraction neither
/// changes an existing file nor leaves a file. The rename replaces an existing link, and never writes to its target. The
/// file is created for the current user only, and gets its permissions when it is complete.
/// </summary>
internal sealed class ExtractedFile : IDisposable
{
    private const UnixFileMode PermissionBits = (UnixFileMode)0x1FF;

    private readonly string _path;
    private readonly bool _overwrite;
    private readonly bool _isDevice;
    private readonly bool _replacesLink;
    private readonly DateTimeOffset? _lastWriteTime;
    private readonly UnixFileMode? _permissions;
    private FileStream? _stream;
    private string? _temporaryPath;
    private bool _pathCreated;
    private bool _committed;

    /// <param name="entry">The entry, for its times and its permissions.</param>
    /// <param name="path">The full path of the file.</param>
    /// <param name="overwrite"><see langword="true"/> to replace an existing file or link.</param>
    /// <param name="allowDevice"><see langword="true"/> to write to a device, such as <c>/dev/null</c>, instead of replacing it.</param>
    public ExtractedFile(ArchiveEntry entry, string path, bool overwrite, bool allowDevice = false)
    {
        _path = path;
        _overwrite = overwrite;
        _lastWriteTime = entry.LastWriteTime;
        _permissions = GetPermissions(entry);
        if (allowDevice && overwrite && IsDevicePath(path))
        {
            _isDevice = true;
            return;
        }

        if (!TryGetAttributes(path, out var attributes))
            return;

        if (!overwrite)
            throw new IOException($"The file '{path}' already exists.");

        if (IsLink(path, attributes))
        {
            _replacesLink = true;
            return;
        }

        if (attributes.HasFlag(FileAttributes.Directory))
            throw new IOException($"The file '{path}' cannot be extracted, because a directory has the same path.");

        // The archive does not tell the permissions: the new file keeps those of the file that it replaces
        if (!OperatingSystem.IsWindows())
        {
            _permissions ??= File.GetUnixFileMode(path) & PermissionBits;
        }
    }

    /// <summary>Gets the permissions of an entry, without the setuid, setgid and sticky bits, or <see langword="null"/> when the archive does not store them.</summary>
    public static UnixFileMode? GetPermissions(ArchiveEntry entry)
    {
        return entry.UnixFileMode is { } mode && (mode & PermissionBits) is not UnixFileMode.None and var permissions ? permissions : null;
    }

    /// <summary>Gets the attributes of a file, a directory or a link (not of its target), or returns <see langword="false"/> when nothing exists at the path.</summary>
    public static bool TryGetAttributes(string path, out FileAttributes attributes)
    {
        attributes = new FileInfo(path).Attributes;
        return attributes is not (FileAttributes)(-1);
    }

    public static bool IsLink(string path, FileAttributes attributes) => attributes.HasFlag(FileAttributes.ReparsePoint) && new FileInfo(path).LinkTarget is not null;

    /// <summary>Gets a path that does not exist, in the directory of a file, so that the temporary file can be renamed to the file.</summary>
    public static string GetTemporaryPath(string path) => Path.Join(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");

    /// <summary>Deletes a file or a link. On Windows, a link to a directory is deleted as a directory.</summary>
    public static void DeleteFileOrLink(string path)
    {
        if (OperatingSystem.IsWindows() && TryGetAttributes(path, out var attributes) && attributes.HasFlag(FileAttributes.Directory) && IsLink(path, attributes))
        {
            Directory.Delete(path);
        }
        else
        {
            File.Delete(path);
        }
    }

    /// <summary>Deletes a file of a failed extraction. The error that made the extraction fail matters more than the ones of this method.</summary>
    public static void TryDelete(string path)
    {
        try
        {
            DeleteFileOrLink(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>Creates the file to write.</summary>
    /// <param name="isWholeContentVerified">
    /// <see langword="true"/> when the content is already read to its end, so that a new file can be created under its name.
    /// </param>
    /// <param name="useAsync"><see langword="true"/> to write the file asynchronously.</param>
    public FileStream Create(bool isWholeContentVerified, bool useAsync)
    {
        if (_isDevice)
        {
            _stream = new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 0, useAsync);
            return _stream;
        }

        if (!_overwrite)
        {
            // Reserves the name: the rename would replace a file that another program creates in the meantime
            _stream = CreateNew(_path, useAsync);
            _pathCreated = true;
            if (isWholeContentVerified)
                return _stream;

            _stream.Dispose();
        }

        var temporaryPath = GetTemporaryPath(_path);
        _stream = CreateNew(temporaryPath, useAsync);
        _temporaryPath = temporaryPath;
        return _stream;
    }

    /// <summary>Sets the time and the permissions of the file, then gives it its name.</summary>
    public void Commit()
    {
        if (!_isDevice)
        {
            SetMetadata(_stream!.SafeFileHandle);
        }

        _stream!.Dispose();
        if (_temporaryPath is not null)
        {
            if (_replacesLink && OperatingSystem.IsWindows())
            {
                // Windows does not replace a link to a directory
                DeleteFileOrLink(_path);
            }

            File.Move(_temporaryPath, _path, overwrite: true);
        }

        _committed = true;
    }

    public void Dispose()
    {
        _stream?.Dispose();
        if (_committed)
            return;

        if (_temporaryPath is not null)
        {
            TryDelete(_temporaryPath);
        }

        if (_pathCreated)
        {
            TryDelete(_path);
        }
    }

    public static void TrySetLastWriteTime(Action<DateTime> setLastWriteTimeUtc, DateTimeOffset time)
    {
        try
        {
            setLastWriteTimeUtc(time.UtcDateTime);
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or IOException or UnauthorizedAccessException)
        {
            // A time the file system cannot represent, or a file system that does not support it
        }
    }

    private FileStream CreateNew(string path, bool useAsync)
    {
        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.Write,
            Share = FileShare.None,
            BufferSize = 0,
            Options = useAsync ? FileOptions.Asynchronous : FileOptions.None,
        };

        // The default permissions are kept when nothing tells the ones of the file: they depend on the umask
        if (!OperatingSystem.IsWindows() && _permissions is not null)
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        return new FileStream(path, options);
    }

    private void SetMetadata(SafeFileHandle handle)
    {
        if (_lastWriteTime is { } time)
        {
            TrySetLastWriteTime(value => File.SetLastWriteTimeUtc(handle, value), time);
        }

        if (!OperatingSystem.IsWindows() && _permissions is { } permissions)
        {
            try
            {
                File.SetUnixFileMode(handle, permissions);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A file system that does not support the permissions
            }
        }
    }

    public static bool IsDevicePath(string path)
    {
        if (OperatingSystem.IsWindows())
            return path.StartsWith(@"\\.\", StringComparison.Ordinal);

        return path.StartsWith("/dev/", StringComparison.Ordinal) || path.StartsWith("/proc/", StringComparison.Ordinal);
    }
}
