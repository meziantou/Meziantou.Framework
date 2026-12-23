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

    public static void Delete(string path)
    {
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
        if (!fileSystemInfo.Exists)
            return;

        try
        {
            // A reparse point is deleted as a link. Enumerating it would delete the content of its target instead.
            if (fileSystemInfo is DirectoryInfo directoryInfo && !fileSystemInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // On Unix, removing an entry requires write permission on the directory that contains it
                Retry(() => RemoveReadOnlyAttribute(directoryInfo));

                foreach (var childInfo in directoryInfo.GetFileSystemInfos())
                {
                    if (childInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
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

    public static ValueTask DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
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
        if (!fileSystemInfo.Exists)
            return;

        try
        {
            // A reparse point is deleted as a link. Enumerating it would delete the content of its target instead.
            if (fileSystemInfo is DirectoryInfo directoryInfo && !fileSystemInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                // On Unix, removing an entry requires write permission on the directory that contains it
                await RetryOnSharingViolationAsync(() => RemoveReadOnlyAttribute(directoryInfo), cancellationToken).ConfigureAwait(false);

                foreach (var childInfo in directoryInfo.GetFileSystemInfos())
                {
                    if (childInfo.Attributes.HasFlag(FileAttributes.ReparsePoint))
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
