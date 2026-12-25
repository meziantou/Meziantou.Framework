namespace Meziantou.Framework;

#if PUBLIC_IO_UTILITIES
public
#else
internal
#endif
static partial class IOUtilities
{
    private const int MaxDeleteAttempts = 10;

    /// <summary>Determines whether the specified exception is a sharing violation exception.</summary>
    /// <param name="exception">The exception. May not be null.</param>
    /// <returns>
    /// <see langword="true"/> if the specified exception is a sharing violation exception; otherwise, <see langword="false"/>.
    /// </returns>
    public static bool IsSharingViolation(IOException exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        var hr = exception.HResult;
        return hr == -2147024864; // 0x80070020 ERROR_SHARING_VIOLATION
    }

    /// <summary>Deletes a file, or a directory and its content. Does nothing when the path does not exist.</summary>
    /// <param name="path">The path of the file or of the directory.</param>
    /// <remarks>
    /// On Windows, the path is used as it is written, even when Windows would open something else: a path that ends with <c>a.</c> never deletes
    /// the file <c>a</c>, and a path that ends with <c>NUL</c> names a file and not the device.
    /// </remarks>
    public static void Delete(string path)
    {
        path = GetExactPath(path);
        var di = new DirectoryInfo(path);
        if (di.Exists)
        {
            Delete(di);
            return;
        }

        var fi = new FileInfo(path);
        if (fi.Exists)
        {
            Delete(fi);
        }
    }

    public static void Delete(FileSystemInfo fileSystemInfo)
    {
        var exactFileSystemInfo = GetExactFileSystemInfo(fileSystemInfo);
        if (!ReferenceEquals(exactFileSystemInfo, fileSystemInfo))
        {
            Delete(exactFileSystemInfo);
            fileSystemInfo.Refresh();
            return;
        }

        if (!fileSystemInfo.Exists)
            return;

        try
        {
            // A reparse point is deleted as a link. Enumerating it would delete the content of its target instead.
            if (fileSystemInfo is DirectoryInfo directoryInfo && !fileSystemInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // On Unix, removing an entry requires write permission on the directory that contains it
                Retry(() => RemoveReadOnlyAttribute(directoryInfo));

                foreach (var entry in directoryInfo.GetFileSystemInfos())
                {
                    var childInfo = GetExactFileSystemInfo(entry);
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        try
                        {
                            Retry(() => RemoveReadOnlyAttributeOfEntry(childInfo));
                            Retry(() => childInfo.Delete());
                        }
                        catch (FileNotFoundException)
                        {
                        }
                        catch (DirectoryNotFoundException)
                        {
                        }
                    }
                    else
                    {
                        Delete(childInfo);
                    }
                }
            }

            Retry(() => RemoveReadOnlyAttributeOfEntry(fileSystemInfo));
            Retry(() => DeleteFileSystemInfo(fileSystemInfo));
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    // Windows changes the ordinary paths before opening them: "folder\NUL" is a device, and the dots at the end of the names are
    // removed, so "dir.\file" is "dir\file". An enumeration returns the exact names, whose ordinary path can then be the one of
    // another file. An extended path (\\?\) is used as it is.
    private static FileSystemInfo GetExactFileSystemInfo(FileSystemInfo fileSystemInfo)
    {
        if (!OperatingSystem.IsWindows())
            return fileSystemInfo;

        var path = fileSystemInfo.FullName;
        if (Path.GetFullPath(path) == path)
            return fileSystemInfo;

        path = ToExtendedPath(path);
        return fileSystemInfo is DirectoryInfo ? new DirectoryInfo(path) : new FileInfo(path);
    }

    // Returns the path itself, or an extended path when Windows would change the names it contains
    private static string GetExactPath(string path)
    {
        if (!OperatingSystem.IsWindows())
            return path;

        var fullPath = Path.GetFullPath(path);
        if (path.StartsWith(@"\\?\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            return path;

        // The root can be relative: "" (the current directory), "C:" (the current directory of the drive) or "\" (the root of the current drive)
        var root = Path.GetPathRoot(path) ?? "";
        var basePath = ToExtendedPath(Path.GetFullPath(root.Length is 0 ? "." : root));

        // With an extended base path, GetFullPath only resolves the "." and ".." segments and the separators. The "." segment
        // prevents the rest of the path from being read as a rooted path.
        var exactPath = Path.GetFullPath(@".\" + path[root.Length..], basePath);
        return exactPath == ToExtendedPath(fullPath) ? path : exactPath;
    }

    private static string ToExtendedPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) || fullPath.StartsWith(@"\\.\", StringComparison.Ordinal))
            return @"\\?\" + fullPath[4..];

        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\\?\UNC\" + fullPath[2..];

        return @"\\?\" + fullPath;
    }

    private static void Retry(Action action)
    {
        // The exception filters stop matching on the last attempt, so a failure that never clears is
        // reported to the caller instead of being swallowed by the loop.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException ex) when (attempt < MaxDeleteAttempts && IsSharingViolation(ex))
            {
            }
            catch (UnauthorizedAccessException) when (attempt < MaxDeleteAttempts)
            {
            }

            Thread.Sleep(50);
        }
    }

    // Removing an entry only needs write permission on its parent directory on Unix, which is already set. Setting the
    // attributes of an entry there changes a mode that can be used outside the deleted tree: the target of a symbolic
    // link, or a file that has other hard links.
    private static void RemoveReadOnlyAttributeOfEntry(FileSystemInfo fileSystemInfo)
    {
        if (!OperatingSystem.IsWindows())
            return;

        RemoveReadOnlyAttribute(fileSystemInfo);
    }

    private static void RemoveReadOnlyAttribute(FileSystemInfo fileSystemInfo)
    {
        var newAttributes = fileSystemInfo.Attributes & ~FileAttributes.ReadOnly;
        if (fileSystemInfo.Attributes != newAttributes)
        {
            fileSystemInfo.Attributes = newAttributes;
        }
    }

    private static void DeleteFileSystemInfo(FileSystemInfo fsi)
    {
        if (fsi is DirectoryInfo di)
        {
            di.Delete(recursive: true);
        }
        else
        {
            fsi.Delete();
        }
    }

    /// <summary>Asynchronously deletes a file, or a directory and its content. Does nothing when the path does not exist.</summary>
    /// <param name="path">The path of the file or of the directory.</param>
    /// <param name="cancellationToken">A cancellation token to cancel the operation.</param>
    /// <remarks>
    /// On Windows, the path is used as it is written, even when Windows would open something else: a path that ends with <c>a.</c> never deletes
    /// the file <c>a</c>, and a path that ends with <c>NUL</c> names a file and not the device.
    /// </remarks>
    public static ValueTask DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        path = GetExactPath(path);
        var di = new DirectoryInfo(path);
        if (di.Exists)
            return DeleteAsync(di, cancellationToken);

        var fi = new FileInfo(path);
        if (fi.Exists)
            return DeleteAsync(fi, cancellationToken);

        return default;
    }

    public static async ValueTask DeleteAsync(FileSystemInfo fileSystemInfo, CancellationToken cancellationToken = default)
    {
        var exactFileSystemInfo = GetExactFileSystemInfo(fileSystemInfo);
        if (!ReferenceEquals(exactFileSystemInfo, fileSystemInfo))
        {
            await DeleteAsync(exactFileSystemInfo, cancellationToken).ConfigureAwait(false);
            fileSystemInfo.Refresh();
            return;
        }

        if (!fileSystemInfo.Exists)
            return;

        try
        {
            // A reparse point is deleted as a link. Enumerating it would delete the content of its target instead.
            if (fileSystemInfo is DirectoryInfo directoryInfo && !fileSystemInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // On Unix, removing an entry requires write permission on the directory that contains it
                await RetryOnSharingViolationAsync(() => RemoveReadOnlyAttribute(directoryInfo), cancellationToken).ConfigureAwait(false);

                foreach (var entry in directoryInfo.GetFileSystemInfos())
                {
                    var childInfo = GetExactFileSystemInfo(entry);
                    if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        try
                        {
                            await RetryOnSharingViolationAsync(() => RemoveReadOnlyAttributeOfEntry(childInfo),cancellationToken).ConfigureAwait(false);
                            await RetryOnSharingViolationAsync(() => childInfo.Delete(), cancellationToken).ConfigureAwait(false);
                        }
                        catch (FileNotFoundException)
                        {
                        }
                        catch (DirectoryNotFoundException)
                        {
                        }
                    }
                    else
                    {
                        await DeleteAsync(childInfo, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            await RetryOnSharingViolationAsync(() => RemoveReadOnlyAttributeOfEntry(fileSystemInfo),cancellationToken).ConfigureAwait(false);
            await RetryOnSharingViolationAsync(() => DeleteFileSystemInfo(fileSystemInfo), cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
        }
        catch (DirectoryNotFoundException)
        {
        }
    }

    private static async ValueTask RetryOnSharingViolationAsync(Action action, CancellationToken cancellationToken)
    {
        // The exception filters stop matching on the last attempt, so a failure that never clears is
        // reported to the caller instead of being swallowed by the loop.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (IOException ex) when (attempt < MaxDeleteAttempts && IsSharingViolation(ex))
            {
            }
            catch (UnauthorizedAccessException) when (attempt < MaxDeleteAttempts)
            {
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }
    }
}
