using System.Diagnostics;

namespace Meziantou.Framework;

/// <summary>Represents a temporary file that is automatically deleted when disposed.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.TemporaryDirectory.Tests/TemporaryDirectoryTests.cs" ref:region="TemporaryFile_Example" ref:dedent="true">
/// // Basic usage with using statement
/// using var tempFile = TemporaryFile.Create();
/// File.WriteAllText(tempFile, "content");
///
/// // Provide a file name
/// using var tempFile2 = TemporaryFile.Create("custom.txt");
/// Assert.Equal("custom.txt", tempFile2.FullPath.Name);
///
/// // Provide a full path. The file must not exist.
/// using var tempFile3 = TemporaryFile.Create(Path.Combine(Path.GetTempPath(), $"custom-{Guid.NewGuid():N}.txt"));
/// </code>
/// </example>
/// <remarks>
/// This class creates a unique temporary file that is automatically cleaned up when disposed.
/// When providing a file name, the file is created under the system temp path in a "MezTF" subdirectory.
/// </remarks>
[DebuggerDisplay("{FullPath}")]
public sealed class TemporaryFile : IDisposable, IAsyncDisposable
{
    // Set when this instance created a directory for the sole purpose of holding the file.
    // Disposing must then remove that directory, not just the file.
    private readonly FullPath _ownedDirectory;
    private bool _disposed;

    /// <summary>Gets the full path to the temporary file.</summary>
    /// <value>The absolute path to the temporary file.</value>
    public FullPath FullPath { get; }

    private TemporaryFile(FullPath fullPath, FullPath ownedDirectory)
    {
        FullPath = fullPath;
        _ownedDirectory = ownedDirectory;
    }

    /// <summary>Creates a new temporary file in the system's default temp location.</summary>
    /// <returns>A new <see cref="TemporaryFile"/> instance.</returns>
    /// <remarks>
    /// The file is created under the system temp path in a "MezTF" subdirectory.
    /// The file name includes a timestamp and GUID to ensure uniqueness.
    /// On Unix, the "MezTF" directory and the file are created so that only the current user can access them.
    /// </remarks>
    /// <exception cref="UnauthorizedAccessException">
    /// On Unix, the "MezTF" directory is a symbolic link, belongs to another user, or is accessible to other users and its permissions cannot be restricted.
    /// Or a directory above it belongs to another user (except root), or is writable by other users and does not have the sticky bit.
    /// </exception>
    /// <exception cref="IOException">The "MezTF" path exists and is not a directory.</exception>
    public static TemporaryFile Create()
    {
        var rootDirectory = FullPath.Combine(Path.GetTempPath(), "MezTF");
        var fileName = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N") + ".tmp";
        TemporaryPaths.EnsureRootDirectory(rootDirectory);
        return Create(rootDirectory / fileName);
    }

    /// <summary>Creates a new temporary file using the specified file name or full path.</summary>
    /// <param name="fileNameOrPath">The file name or full path for the temporary file.</param>
    /// <returns>A new <see cref="TemporaryFile"/> instance.</returns>
    /// <remarks>
    /// If <paramref name="fileNameOrPath"/> is not rooted, it is created in a new unique directory, under the system temp path in a "MezTF" subdirectory.
    /// The resulting path must stay inside this unique directory, so it cannot be escaped using "..".
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="fileNameOrPath"/> is <see langword="null"/>, empty, or contains only white-space characters. Or it is not rooted, and resolves to the unique directory or to a path outside it.</exception>
    /// <exception cref="IOException">The file already exists, or the "MezTF" path exists and is not a directory.</exception>
    /// <exception cref="UnauthorizedAccessException">
    /// On Unix, <paramref name="fileNameOrPath"/> is not rooted, and the "MezTF" directory is a symbolic link, belongs to another user, or is accessible to other users and its permissions cannot be restricted.
    /// Or a directory above it belongs to another user (except root), or is writable by other users and does not have the sticky bit.
    /// </exception>
    public static TemporaryFile Create(string fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
            throw new ArgumentException("The value cannot be null or whitespace.", nameof(fileNameOrPath));

        if (Path.IsPathRooted(fileNameOrPath))
            return Create(FullPath.FromPath(fileNameOrPath));

        var rootDirectory = FullPath.GetTempPath() / "MezTF";
        var ownedDirectory = rootDirectory / CreateUniqueFolderName();

        // The path is checked before anything is created: disposing the instance only deletes the unique directory
        var fullPath = TemporaryPaths.GetPathInDirectory(ownedDirectory, fileNameOrPath, allowDirectory: false, nameof(fileNameOrPath));
        TemporaryPaths.EnsureRootDirectory(rootDirectory);
        TemporaryPaths.CreateFile(fullPath);
        return new TemporaryFile(fullPath, ownedDirectory);
    }

    /// <summary>Creates a new temporary file at the specified path.</summary>
    /// <param name="filePath">The full path where the temporary file will be created.</param>
    /// <returns>A new <see cref="TemporaryFile"/> instance.</returns>
    /// <remarks>
    /// The file must not already exist. An existing file is never adopted, so disposing the returned instance
    /// cannot delete data that it did not create.
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="filePath"/> is empty.</exception>
    /// <exception cref="IOException">The file already exists.</exception>
    public static TemporaryFile Create(FullPath filePath)
    {
        if (filePath.IsEmpty)
            throw new ArgumentException("The path is empty.", nameof(filePath));

        TemporaryPaths.CreateFile(filePath);
        return new TemporaryFile(filePath, ownedDirectory: default);
    }

    private static string CreateUniqueFolderName()
    {
        return DateTime.UtcNow.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + "_" + Guid.NewGuid().ToString("N");
    }

    /// <summary>Deletes the temporary file.</summary>
    /// <remarks>
    /// When the instance was created from a file name, the unique directory created to hold that file is deleted as well.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        if (_ownedDirectory.IsEmpty)
        {
            IOUtilities.Delete(new FileInfo(TemporaryPaths.GetPathToDelete(FullPath)));
        }
        else
        {
            IOUtilities.Delete(new DirectoryInfo(TemporaryPaths.GetPathToDelete(_ownedDirectory)));
        }
    }

    /// <summary>Asynchronously deletes the temporary file.</summary>
    /// <returns>A task that represents the asynchronous dispose operation.</returns>
    /// <remarks>
    /// When the instance was created from a file name, the unique directory created to hold that file is deleted as well.
    /// </remarks>
    public ValueTask DisposeAsync()
    {
        if (_disposed)
            return ValueTask.CompletedTask;

        _disposed = true;
        if (_ownedDirectory.IsEmpty)
            return IOUtilities.DeleteAsync(new FileInfo(TemporaryPaths.GetPathToDelete(FullPath)), CancellationToken.None);

        return IOUtilities.DeleteAsync(new DirectoryInfo(TemporaryPaths.GetPathToDelete(_ownedDirectory)), CancellationToken.None);
    }

    /// <summary>Implicitly converts a <see cref="TemporaryFile"/> to a <see cref="FullPath"/>.</summary>
    /// <param name="temporaryFile">The temporary file to convert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="temporaryFile"/> is <see langword="null"/>.</exception>
    public static implicit operator FullPath(TemporaryFile temporaryFile)
    {
        ArgumentNullException.ThrowIfNull(temporaryFile);
        return temporaryFile.FullPath;
    }

    /// <summary>Implicitly converts a <see cref="TemporaryFile"/> to a string path.</summary>
    /// <param name="temporaryFile">The temporary file to convert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="temporaryFile"/> is <see langword="null"/>.</exception>
    [SuppressMessage("FullPath", "MFFP0011:Return FullPath instead of string", Justification = "There is another implicit operator to convert to FullPath")]
    public static implicit operator string(TemporaryFile temporaryFile)
    {
        ArgumentNullException.ThrowIfNull(temporaryFile);
        return temporaryFile.FullPath;
    }

    /// <summary>Implicitly converts a <see cref="TemporaryFile"/> to a <see cref="FileInfo"/>.</summary>
    /// <param name="temporaryFile">The temporary file to convert.</param>
    /// <exception cref="ArgumentNullException"><paramref name="temporaryFile"/> is <see langword="null"/>.</exception>
    public static implicit operator FileInfo(TemporaryFile temporaryFile)
    {
        ArgumentNullException.ThrowIfNull(temporaryFile);
        return new FileInfo(temporaryFile.FullPath);
    }
}
