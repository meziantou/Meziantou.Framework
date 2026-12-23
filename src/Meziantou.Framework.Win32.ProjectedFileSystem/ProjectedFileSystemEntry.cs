using System.Buffers;

namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>Represents a file or directory entry in a virtual file system.</summary>
public sealed class ProjectedFileSystemEntry
{
    private const int MaximumNameLength = 255;

    // The characters that Windows does not accept in a file name. Path.GetInvalidFileNameChars depends on the current platform.
    private static readonly SearchValues<char> InvalidNameCharacters = SearchValues.Create([.. Enumerable.Range(0, 32).Select(value => (char)value), '"', '*', '/', ':', '<', '>', '?', '\\', '|']);

    private ProjectedFileSystemEntry(string name, bool isDirectory, long length)
    {
        ValidateName(name);

        IsDirectory = isDirectory;
        Name = name;
        Length = length;
    }

    private static void ValidateName(string name)
    {
        // Windows stops listing a directory at the first entry it rejects, so an invalid name would hide the other entries
        ArgumentException.ThrowIfNullOrEmpty(name);

        if (name is "." or "..")
            throw new ArgumentException($"The name '{name}' is reserved by Windows", nameof(name));

        if (name.Length > MaximumNameLength)
            throw new ArgumentException($"The name '{name}' has {name.Length} characters, but Windows accepts at most {MaximumNameLength}", nameof(name));

        var index = name.AsSpan().IndexOfAny(InvalidNameCharacters);
        if (index >= 0)
            throw new ArgumentException($"The name '{name}' contains the character U+{(int)name[index]:X4} at index {index}, which Windows does not accept in a file name", nameof(name));
    }

    /// <summary>Creates a file entry.</summary>
    /// <param name="name">The name of the file, without its directory. It has 1 to 255 characters, and none of <c>" * / : &lt; &gt; ? \ |</c> or the control characters.</param>
    /// <param name="length">The size of the file in bytes.</param>
    /// <returns>A <see cref="ProjectedFileSystemEntry"/> representing a file.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is not a valid Windows file name.</exception>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="length"/> is negative.</exception>
    public static ProjectedFileSystemEntry File(string name, long length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        return new ProjectedFileSystemEntry(name, isDirectory: false, length);
    }

    /// <summary>Creates a directory entry.</summary>
    /// <param name="name">The name of the directory, without its parent directory. It has 1 to 255 characters, and none of <c>" * / : &lt; &gt; ? \ |</c> or the control characters.</param>
    /// <returns>A <see cref="ProjectedFileSystemEntry"/> representing a directory.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="name"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="name"/> is not a valid Windows file name.</exception>
    public static ProjectedFileSystemEntry Directory(string name)
    {
        return new ProjectedFileSystemEntry(name, isDirectory: true, length: 0);
    }

    /// <summary>Gets a value indicating whether this entry represents a directory.</summary>
    public bool IsDirectory { get; }

    /// <summary>Gets the name of the file or directory.</summary>
    public string Name { get; }

    /// <summary>Gets the size of the file in bytes. Always 0 for directories.</summary>
    public long Length { get; }
}
