namespace Meziantou.Framework.FileConversionTool;

/// <summary>
/// The temporary files and folders of the running conversion, so that they are deleted when the process is forced to end: the
/// <c>finally</c> blocks do not run then.
/// </summary>
internal static class TemporaryFiles
{
    private static readonly Lock Lock = new();
    private static readonly HashSet<string> Paths = new(StringComparer.Ordinal);
    private static bool s_closed;

    /// <summary>Creates a temporary file or folder, and registers its path. Call <see cref="Remove"/> once it is moved or deleted.</summary>
    /// <exception cref="OperationCanceledException">The process is ending: no temporary file must be created anymore.</exception>
    public static T Create<T>(string path, Func<T> create)
    {
        lock (Lock)
        {
            if (s_closed)
                throw new OperationCanceledException();

            var result = create();
            Paths.Add(path);
            return result;
        }
    }

    /// <summary>Registers the path of a temporary file or folder that is created later.</summary>
    /// <exception cref="OperationCanceledException">The process is ending: no temporary file must be created anymore.</exception>
    public static void Register(string path) => Create<object?>(path, () => null);

    /// <summary>Removes a path from the ones to delete.</summary>
    public static void Remove(string path)
    {
        lock (Lock)
        {
            Paths.Remove(path);
        }
    }

    /// <summary>Deletes the registered files and folders, and prevents the creation of others. The process must end after this call.</summary>
    public static void DeleteAllAndClose()
    {
        lock (Lock)
        {
            s_closed = true;
            foreach (var path in Paths)
            {
                try
                {
                    if (Directory.Exists(path))
                    {
                        Directory.Delete(path, recursive: true);
                    }
                    else
                    {
                        File.Delete(path);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // A file that is still open cannot be deleted on Windows
                }
            }
        }
    }
}
