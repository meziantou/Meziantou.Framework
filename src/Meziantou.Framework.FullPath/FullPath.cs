using System.Buffers;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text.Json.Serialization;
using Windows.Win32;

namespace Meziantou.Framework;

/// <summary>Represents an absolute file or directory path with convenient path manipulation methods.</summary>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.FullPath.Tests/FullPathTests.cs" ref:region="FullPath_Example" ref:dedent="true">
/// // Create FullPath
/// FullPath rootPath = FullPath.FromPath("demo");
/// FullPath filePath = rootPath / "temp" / "file.txt";
///
/// // Compare paths (case-insensitive on Windows, macOS, iOS and tvOS, case-sensitive elsewhere)
/// Assert.False(filePath == rootPath);
/// Assert.True(filePath.Parent.Parent == rootPath);
///
/// // Get relative path (temp\file.txt on Windows, temp/file.txt elsewhere)
/// string relativePath = filePath.MakePathRelativeTo(rootPath);
/// Assert.Equal(Path.Combine("temp", "file.txt"), relativePath);
/// </code>
/// </example>
[JsonConverter(typeof(FullPathJsonConverter))]
[TypeConverter(typeof(FullPathTypeConverter))]
public readonly partial struct FullPath : IEquatable<FullPath>, IComparable<FullPath>, IComparable, IParsable<FullPath>
{
    internal readonly string? _value;

    private FullPath(string path)
    {
        // The checks are already performed in the static methods
        // No need to check if the path is null or absolute here
        Debug.Assert(path is not null);
        Debug.Assert(Path.IsPathFullyQualified(path));
        Debug.Assert(Path.GetFullPath(path) == path || (OperatingSystem.IsWindows() && RequiresExtendedPrefix(path)));
        _value = path;
    }

    /// <summary>Gets an empty FullPath.</summary>
    public static FullPath Empty => default;

    /// <summary>Gets a value indicating whether this path is empty.</summary>
    [MemberNotNullWhen(returnValue: false, nameof(_value))]
    public bool IsEmpty => _value is null;

    /// <summary>Gets the string representation of the path, or an empty string if the path is empty.</summary>
    /// <remarks>
    /// <para>If the path contains a reserved device name (CON, PRN, AUX, NUL, COM0-COM9, COM¹-COM³, LPT0-LPT9, LPT¹-LPT³),
    /// or a name that Windows would shorten because it ends with a dot or a space, the extended path format (<c>\\?\</c>)
    /// is returned to bypass Win32 namespace restrictions.</para>
    /// <para>Use <see cref="RawValue"/> if you need the unmodified path without this protection.</para>
    /// </remarks>
    public string Value
    {
        get
        {
            if (_value is null)
                return "";

            if (OperatingSystem.IsWindows() && RequiresExtendedPrefix(_value))
                return PathInternal.EnsureExtendedPrefix(_value);

            return _value;
        }
    }

    /// <summary>Gets the string representation of the path without any conversion, or an empty string if the path is empty.</summary>
    /// <remarks>
    /// <para>Unlike <see cref="Value"/>, this property returns the path exactly as stored internally, without applying
    /// any protection for the Windows reserved device names and for the names that end with a dot or a space.</para>
    /// <para>Use this property when you need the raw path to show it, or for operations that handle these names themselves.
    /// On Windows, the raw path of a file whose name ends with a dot or a space names another file.</para>
    /// </remarks>
    public string RawValue => _value ?? "";

    /// <summary>
    /// The text to combine with other segments before calling <see cref="FromPath"/>. It keeps the names that end with a
    /// dot or a space, which <see cref="FromPath"/> only keeps in an extended path.
    /// </summary>
    private string CombinableValue
    {
        get
        {
            if (_value is null)
                return "";

            if (OperatingSystem.IsWindows() && PathInternal.IsChangedByWindowsNormalization(_value))
                return PathInternal.EnsureExtendedPrefix(_value);

            return _value;
        }
    }

    /// <summary>Indicates whether the Win32 file APIs would open something else than the file that the path names.</summary>
    private static bool RequiresExtendedPrefix(string path)
    {
        return ContainsReservedDeviceName(path) || PathInternal.IsChangedByWindowsNormalization(path);
    }

    private static bool ContainsReservedDeviceName(string path)
    {
        var span = path.AsSpan();
        var index = 0;

        while (index < span.Length)
        {
            var separatorIndex = span[index..].IndexOfAny('\\', '/');
            var componentEnd = separatorIndex >= 0 ? index + separatorIndex : span.Length;
            var component = span[index..componentEnd];

            if (IsReservedDeviceName(component))
                return true;

            if (separatorIndex < 0)
                break;

            index = componentEnd + 1;
        }

        return false;
    }

    private static bool IsReservedDeviceName(ReadOnlySpan<char> component)
    {
        if (component.IsEmpty)
            return false;

        // "NUL:" and "NUL .txt" name the device too
        var endIndex = component.IndexOfAny('.', ':');
        var nameOnly = (endIndex >= 0 ? component[..endIndex] : component).TrimEnd(' ');

        if (nameOnly.Length < 3 || nameOnly.Length > 4)
            return false;

        if (nameOnly.Length == 3)
        {
            return nameOnly.Equals("CON", StringComparison.OrdinalIgnoreCase) ||
                   nameOnly.Equals("PRN", StringComparison.OrdinalIgnoreCase) ||
                   nameOnly.Equals("AUX", StringComparison.OrdinalIgnoreCase) ||
                   nameOnly.Equals("NUL", StringComparison.OrdinalIgnoreCase);
        }

        if (nameOnly.Length == 4)
        {
            if (!nameOnly[..3].Equals("COM", StringComparison.OrdinalIgnoreCase) &&
                !nameOnly[..3].Equals("LPT", StringComparison.OrdinalIgnoreCase))
                return false;

            // Windows documents COM1-COM9 and LPT1-LPT9, but COM0 and LPT0 are accepted here as well.
            // Adding the extended prefix to a path that turns out not to be a device name is harmless,
            // whereas omitting it for an actual device name is not.
            var lastChar = nameOnly[3];
            return lastChar is >= '0' and <= '9' or '\u00B9' or '\u00B2' or '\u00B3';
        }

        return false;
    }

    /// <summary>Implicitly converts a <see cref="FullPath"/> to a <see cref="string"/>.</summary>
    public static implicit operator string(FullPath fullPath) => fullPath.ToString();

    public static bool operator ==(FullPath path1, FullPath path2) => path1.Equals(path2);
    public static bool operator !=(FullPath path1, FullPath path2) => !(path1 == path2);
    public static bool operator <(FullPath path1, FullPath path2) => path1.CompareTo(path2) < 0;
    public static bool operator >(FullPath path1, FullPath path2) => path1.CompareTo(path2) > 0;
    public static bool operator <=(FullPath path1, FullPath path2) => path1.CompareTo(path2) <= 0;
    public static bool operator >=(FullPath path1, FullPath path2) => path1.CompareTo(path2) >= 0;

    /// <summary>Combines a root path with a relative path using the / operator.</summary>
    public static FullPath operator /(FullPath rootPath, string relativePath) => Combine(rootPath, relativePath);

    /// <summary>Combines a root path with a path using the + operator, ensuring that string concatenation occurs before FullPath concatenation.</summary>
    public static FullPath operator +(FullPath rootPath, string suffix) => FromPath(rootPath.CombinableValue + suffix);

    /// <summary>Gets the parent directory of this path, or <see cref="Empty"/> if there is no parent.</summary>
    public FullPath Parent
    {
        get
        {
            var result = Path.GetDirectoryName(_value);
            if (result is null)
                return Empty;

            return new FullPath(result);
        }
    }

    /// <summary>Gets the file or directory name and extension.</summary>
    public string Name => Path.GetFileName(_value) ?? "";

    /// <summary>Gets the file or directory name without the extension.</summary>
    public string NameWithoutExtension => Path.GetFileNameWithoutExtension(_value) ?? "";

    /// <summary>Gets the file extension including the leading dot.</summary>
    public string Extension => Path.GetExtension(_value) ?? "";

    /// <summary>Compares this path to another using the default comparer for the current operating system.</summary>
    public int CompareTo(FullPath other) => FullPathComparer.Default.Compare(this, other);

    /// <summary>Compares this path to another with optional case-insensitive comparison.</summary>
    public int CompareTo(FullPath other, bool ignoreCase) => FullPathComparer.GetComparer(ignoreCase).Compare(this, other);

    int IComparable.CompareTo(object? obj)
    {
        if (obj is null)
            return 1;

        if (obj is FullPath other)
            return CompareTo(other);

        throw new ArgumentException($"Object must be of type {nameof(FullPath)}", nameof(obj));
    }

    public override bool Equals([NotNullWhen(true)] object? obj) => obj is FullPath path && Equals(path);
    public bool Equals(FullPath other) => FullPathComparer.Default.Equals(this, other);

    /// <summary>Determines whether this path equals another path with optional case-insensitive comparison.</summary>
    public bool Equals(FullPath other, bool ignoreCase) => FullPathComparer.GetComparer(ignoreCase).Equals(this, other);

    public override int GetHashCode() => FullPathComparer.Default.GetHashCode(this);

    /// <summary>Returns a hash code for this path with optional case-insensitive comparison.</summary>
    public int GetHashCode(bool ignoreCase) => FullPathComparer.GetComparer(ignoreCase).GetHashCode(this);

    public override string ToString() => Value;

    /// <summary>Creates a relative path from this path to the specified root path.</summary>
    /// <param name="rootPath">The root path to make this path relative to.</param>
    /// <returns>A relative path string, or <c>"."</c> when both paths are equal.</returns>
    public string MakePathRelativeTo(FullPath rootPath)
    {
        if (IsEmpty)
            throw new InvalidOperationException("The path is empty");

        if (rootPath.IsEmpty)
            return _value;

        if (OperatingSystem.IsWindows() && (RequiresExtendedPrefix(_value) || RequiresExtendedPrefix(rootPath._value)))
        {
            // Path.GetRelativePath normalizes both paths, unless they are extended paths
            var path = PathInternal.EnsureExtendedPrefix(_value);
            var relativePath = Path.GetRelativePath(PathInternal.EnsureExtendedPrefix(rootPath._value), path);

            // The path is returned unchanged when it is on another drive
            return relativePath == path ? _value : relativePath;
        }

        return Path.GetRelativePath(rootPath._value, _value);
    }

    /// <summary>Determines whether this path is a child of the specified root path.</summary>
    /// <param name="rootPath">The root path to check against.</param>
    /// <returns><see langword="true"/> if this path is a child of the root path; otherwise, <see langword="false"/>.</returns>
    /// <remarks>The comparison uses the same case sensitivity as <see cref="FullPathComparer.Default"/>.</remarks>
    public bool IsChildOf(FullPath rootPath)
    {
        if (IsEmpty)
            throw new InvalidOperationException("Path is empty");
        if (rootPath.IsEmpty)
            throw new ArgumentException("Root path is empty", nameof(rootPath));

        var root = rootPath._value;
        if (_value.Length <= root.Length)
            return false;

        var comparison = FullPathComparer.Default.IsCaseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        if (!_value.StartsWith(root, comparison))
            return false;

        // Root directories such as "/" or "C:\" keep their trailing separator, so the child does not have an extra one
        // rootpath: /
        // current:  /a    => true
        if (root[^1] == Path.DirectorySeparatorChar)
            return true;

        // rootpath: /a/b
        // current:  /a/b/c => true
        // current:  /a/b/  => false
        // current:  /a/bc  => false
        return _value[root.Length] == Path.DirectorySeparatorChar && _value.Length > root.Length + 1;
    }

    /// <summary>Creates the parent directory of this path if it doesn't exist.</summary>
    public void CreateParentDirectory()
    {
        // Parent.Value, and not the parent of Value: the name of the folder can need an extended path
        var parent = Parent;
        if (!parent.IsEmpty)
        {
            Directory.CreateDirectory(parent.Value);
        }
    }

    // Old names to prevent breaking changes, but hidden from IntelliSense to encourage using the new names (WithXyz)
    [EditorBrowsable(EditorBrowsableState.Never)]
    public FullPath ChangeExtension(string? extension) => WithExtension(extension);

    /// <summary>Returns a new path with the specified file extension.</summary>
    /// <param name="extension">The new extension (with or without the leading dot), or <see langword="null"/> to remove the extension.</param>
    /// <remarks>
    /// The path is returned unchanged when the new name would be <c>.</c> or <c>..</c>, which name a folder and not a file. On Windows, this
    /// applies to every name made of dots and spaces. A name that starts with its only dot, such as <c>.gitignore</c>, is an extension without
    /// a name: removing it returns the parent folder.
    /// </remarks>
    public FullPath WithExtension(string? extension)
    {
        if (IsEmpty)
            return Empty;

        var path = CombinableValue;
        return WithFileName(Path.ChangeExtension(path, extension), GetFileNameStart(path));
    }

    private static int GetFileNameStart(string path) => path.Length - Path.GetFileName(path.AsSpan()).Length;

    private FullPath WithFileName(string path, int fileNameStart)
    {
        // The name "..." without its last extension is "..", which FromPath would resolve to an ancestor folder
        var fileName = path.AsSpan(fileNameStart);
        if (fileName is "." or "..")
            return this;

        // Windows removes the dots and the spaces at the end of a name, so nothing remains of "...". Only an extended path can name it.
        if (OperatingSystem.IsWindows() && !fileName.IsEmpty && fileName.TrimEnd(". ").IsEmpty && !PathInternal.IsExtended(path))
            return this;

        return FromPath(path);
    }

    /// <summary>Returns a new path with the specified file extension, optionally replacing all trailing extensions.</summary>
    /// <param name="extension">The new extension (with or without the leading dot), or <see langword="null"/> to remove the extension. An empty string sets an empty extension, which leaves a trailing dot.</param>
    /// <param name="replaceAllTrailingExtensions"><see langword="true"/> to replace all trailing extensions; <see langword="false"/> to replace only the last extension.</param>
    /// <returns>A new <see cref="FullPath"/> instance with the specified extension changes.</returns>
    public FullPath WithExtension(string? extension, bool replaceAllTrailingExtensions)
    {
        return replaceAllTrailingExtensions ? WithExtension(extension, int.MaxValue) : WithExtension(extension);
    }

    /// <summary>Returns a new path with the specified file extension, replacing a specific number of trailing extensions.</summary>
    /// <param name="extension">The new extension (with or without the leading dot), or <see langword="null"/> to remove the extension. An empty string sets an empty extension, which leaves a trailing dot.</param>
    /// <param name="extensionCount">The number of trailing extensions to replace. Must be greater than 0.</param>
    /// <returns>A new <see cref="FullPath"/> instance with the specified extension changes.</returns>
    /// <remarks>Every removal follows <see cref="Path.ChangeExtension(string, string)"/>, so a trailing dot is an empty extension that costs one removal, and <paramref name="extensionCount"/> only changes how many of them are removed.</remarks>
    public FullPath WithExtension(string? extension, int extensionCount)
    {
        if (extensionCount <= 0)
            throw new ArgumentOutOfRangeException(nameof(extensionCount), extensionCount, "Value must be greater than 0.");

        if (extensionCount is 1)
            return WithExtension(extension);

        if (IsEmpty)
            return Empty;

        var value = CombinableValue;
        var path = value.AsSpan();

        // Only the file name holds extensions, so the search must never reach into the directory
        var fileNameStart = GetFileNameStart(value);
        var end = path.Length;
        for (var i = 0; i < extensionCount; i++)
        {
            // The dot is located directly rather than through Path.GetExtension, which reports an empty extension for a
            // trailing dot and would stop the removal there
            var dotIndex = path[fileNameStart..end].LastIndexOf('.');
            if (dotIndex < 0)
                break;

            end = fileNameStart + dotIndex;
        }

        // A single allocation for the result, instead of one intermediate path per removed extension
        var withoutExtensions = path[..end];
        if (extension is null)
            return WithFileName(withoutExtensions.ToString(), fileNameStart);

        // Like Path.ChangeExtension, an empty extension still gets the separating dot
        var newPath = extension.StartsWith('.', StringComparison.Ordinal)
            ? string.Concat(withoutExtensions, extension)
            : string.Concat(withoutExtensions, ".", extension);
        return WithFileName(newPath, fileNameStart);
    }

    /// <summary>Returns a new path with the specified name, keeping the same parent directory.</summary>
    /// <param name="name">The new name for the path.</param>
    /// <returns>A new <see cref="FullPath"/> instance with the specified name.</returns>
    /// <remarks>If the current path is empty, the returned path will also be empty.</remarks>
    public FullPath WithName(string name)
    {
        if (IsEmpty)
            return Empty;

        return Combine(ParentOrRoot, name);
    }

    /// <summary>Returns a new path with the specified name, keeping the same parent directory but without changing the extension.</summary>
    /// <param name="nameWithoutExtension">The new name for the path, without the extension.</param>
    /// <returns>A new <see cref="FullPath"/> instance with the specified name.</returns>
    /// <remarks>If the current path is empty, the returned path will also be empty.</remarks>
    public FullPath WithNameWithoutExtension(string nameWithoutExtension)
    {
        if (IsEmpty)
            return Empty;

        return Combine(ParentOrRoot, nameWithoutExtension + Path.GetExtension(_value));
    }

    // A root (such as "/" or @"C:\") has no parent, and is its own parent when its name changes
    private FullPath ParentOrRoot => Parent is { IsEmpty: false } parent ? parent : this;

    /// <summary>Gets the path of the system's temporary folder.</summary>
    public static FullPath GetTempPath() => FromPath(Path.GetTempPath());

    [EditorBrowsable(EditorBrowsableState.Never)]
    public static FullPath GetTempFileName() => CreateTempFile();

    /// <summary>Creates a uniquely named, zero-byte temporary file and returns its full path.</summary>
    public static FullPath CreateTempFile() => CreateTempFile(prefix: null);

    /// <summary>Creates a uniquely named, zero-byte temporary file and returns its full path.</summary>
    /// <param name="prefix">A prefix to prepend to the generated file name.</param>
    /// <param name="suffix">A suffix to append to the generated file name. Defaults to <c>.tmp</c>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="prefix"/> or <paramref name="suffix"/> contains a character that is not valid in a file name, such as a directory separator.</exception>
    /// <exception cref="IOException">Thrown when a unique file could not be created after 10 attempts.</exception>
    public static FullPath CreateTempFile(string? prefix, string? suffix = ".tmp") => CreateTempFile(folder: null, prefix: prefix, suffix: suffix);

    /// <summary>Creates a uniquely named, zero-byte temporary file and returns its full path.</summary>
    /// <param name="folder">The destination folder. If <see langword="null"/> or empty, the system temporary folder is used.</param>
    /// <param name="prefix">A prefix to prepend to the generated file name.</param>
    /// <param name="suffix">A suffix to append to the generated file name. Defaults to <c>.tmp</c>.</param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="prefix"/> or <paramref name="suffix"/> contains a character that is not valid in a file name, such as a directory separator.</exception>
    /// <exception cref="IOException">Thrown when a unique file could not be created after 10 attempts.</exception>
    public static FullPath CreateTempFile(FullPath? folder, string? prefix, string? suffix = ".tmp")
    {
        var destinationFolder = folder.GetValueOrDefault();
        if (destinationFolder.IsEmpty)
        {
            destinationFolder = GetTempPath();
        }

        prefix ??= string.Empty;
        suffix ??= string.Empty;

        // Validate before touching the file system, so a rejected affix cannot leave a directory behind
        ThrowIfNotAFileNameFragment(prefix, nameof(prefix));
        ThrowIfNotAFileNameFragment(suffix, nameof(suffix));

        Directory.CreateDirectory(destinationFolder.Value);

        var options = new FileStreamOptions
        {
            Mode = FileMode.CreateNew,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None,
        };

        if (!OperatingSystem.IsWindows())
        {
            // FileStream would otherwise create the file with 0666 & ~umask, which leaves it readable by every local
            // user when the temporary folder is shared (Path.GetTempPath is /tmp on most Linux systems).
            // Path.GetTempFileName uses mkstemp and creates with 0600, so match that.
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        IOException? lastException = null;
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var filePath = destinationFolder / (prefix + Guid.NewGuid().ToString("N") + suffix);

            try
            {
                using var stream = File.Open(filePath.Value, options);
                return filePath;
            }
            catch (IOException ex)
            {
                lastException = ex;
            }
        }

        throw new IOException("Could not create a unique temporary file after 10 attempts.", lastException);
    }

    private static readonly SearchValues<char> InvalidFileNameChars = SearchValues.Create(Path.GetInvalidFileNameChars());

    private static void ThrowIfNotAFileNameFragment(string value, string paramName)
    {
        // The affix is concatenated with the random component and the result is interpreted as a path. A directory
        // separator, or any other character a file name cannot hold, would move the file out of the destination folder
        // ("../name") or cancel the random component that makes the name unique ("/../name").
        if (value.AsSpan().ContainsAny(InvalidFileNameChars))
            throw new ArgumentException("The value contains characters that are not valid in a file name.", paramName);
    }

    /// <summary>Gets the path to the system special folder identified by the specified enumeration.</summary>
    /// <param name="folder">The special folder to retrieve the path for.</param>
    public static FullPath GetFolderPath(Environment.SpecialFolder folder) => FromPath(Environment.GetFolderPath(folder));

    /// <summary>Gets the path to the system special folder identified by the specified enumeration.</summary>
    /// <param name="folder">The special folder to retrieve the path for.</param>
    /// <param name="option">Specifies whether the folder must be verified or created.</param>
    public static FullPath GetFolderPath(Environment.SpecialFolder folder, Environment.SpecialFolderOption option) => FromPath(Environment.GetFolderPath(folder, option));

    /// <summary>Gets the path to a Windows known folder.</summary>
    /// <param name="knownFolder">The known folder to retrieve the path for.</param>
    [SupportedOSPlatform("windows6.0.6000")]
    public static FullPath GetKnownFolderPath(KnownFolder knownFolder)
    {
        var result = PInvoke.SHGetKnownFolderPath(knownFolder.FolderId, Windows.Win32.UI.Shell.KNOWN_FOLDER_FLAG.KF_FLAG_DEFAULT, hToken: null, out var path);
        using (path)
        {
            if (result.Failed)
                throw new Win32Exception(result.Value, $"Failed to get shell folder path for {knownFolder}");

            using var lease = path.Lease();
            var expandedValue = Environment.ExpandEnvironmentVariables(lease.Value.ToString());
            return FromPath(expandedValue);
        }
    }

    /// <summary>Gets the current working directory.</summary>
    public static FullPath CurrentDirectory() => FromPath(Environment.CurrentDirectory);

    /// <summary>Creates a <see cref="FullPath"/> from a string path by converting it to an absolute path.</summary>
    /// <param name="path">The path to convert. Can be relative or absolute. An empty string returns <see cref="Empty"/>.</param>
    /// <remarks>
    /// On Windows, an ordinary path is normalized like the file APIs do, which removes the dots and the spaces at the end of a name.
    /// An extended path (<c>\\?\</c>) keeps them, and <see cref="Value"/> then returns an extended path.
    /// </remarks>
    public static FullPath FromPath(string path)
    {
        // A path that resolves to nothing already returns Empty below; an empty input is the same case, and
        // Path.GetFullPath would throw before reaching it. Environment.GetFolderPath returns "" for a folder
        // that is not defined on the platform, which makes this a routine input rather than a caller error.
        //
        // Empty rather than CurrentDirectory: "" means "no path", not "the current directory". Resolving it against
        // the current directory would turn an undefined special folder into a real, writable location. "." is the
        // spelling for the current directory, and Path.GetFullPath("") throws rather than treating the two alike.
        ArgumentNullException.ThrowIfNull(path);
        if (path.Length is 0)
            return Empty;

        // '\' is a regular file name character on Unix, so a path such as @"\\?\a" is a relative file name there, not a device path
        var fullPath = OperatingSystem.IsWindows() ? PathInternal.GetFullPath(path) : Path.GetFullPath(path);
        var fullPathWithoutTrailingDirectorySeparator = Path.TrimEndingDirectorySeparator(fullPath);
        if (string.IsNullOrEmpty(fullPathWithoutTrailingDirectorySeparator))
            return Empty;

        return new FullPath(fullPathWithoutTrailingDirectorySeparator);
    }

    static FullPath IParsable<FullPath>.Parse(string s, IFormatProvider? provider) => FromPath(s);

    static bool IParsable<FullPath>.TryParse([NotNullWhen(true)] string? s, IFormatProvider? provider, out FullPath result)
    {
        if (s is not null)
        {
            try
            {
                result = FromPath(s);
                return true;
            }
            catch (Exception ex) when (IsInvalidPathException(ex))
            {
            }
        }

        result = default;
        return false;
    }

    /// <summary>Indicates whether the exception is one of those that <see cref="Path.GetFullPath(string)"/> throws for an invalid path.</summary>
    internal static bool IsInvalidPathException(Exception exception) => exception is ArgumentException or PathTooLongException or NotSupportedException;

    /// <summary>Combines two path strings into a full path.</summary>
    public static FullPath Combine(string rootPath, string relativePath) => FromPath(Path.Combine(rootPath, relativePath));

    /// <summary>Combines three path strings into a full path.</summary>
    public static FullPath Combine(string rootPath, string path1, string path2) => FromPath(Path.Combine(rootPath, path1, path2));

    /// <summary>Combines four path strings into a full path.</summary>
    public static FullPath Combine(string rootPath, string path1, string path2, string path3) => FromPath(Path.Combine(rootPath, path1, path2, path3));

    /// <summary>Combines an array of path strings into a full path.</summary>
    public static FullPath Combine(params string[] paths) => FromPath(Path.Combine(paths));

    /// <summary>Combines a span of path strings into a full path.</summary>
    public static FullPath Combine(params ReadOnlySpan<string> paths) => FromPath(Path.Combine(paths));

    /// <summary>Combines a <see cref="FullPath"/> with a relative path.</summary>
    public static FullPath Combine(FullPath rootPath, string relativePath)
    {
        if (rootPath.IsEmpty)
            return FromPath(relativePath);

        return FromPath(Path.Combine(rootPath.CombinableValue, relativePath));
    }

    /// <summary>Combines a <see cref="FullPath"/> with two relative paths.</summary>
    public static FullPath Combine(FullPath rootPath, string path1, string path2)
    {
        if (rootPath.IsEmpty)
            return FromPath(Path.Combine(path1, path2));

        return FromPath(Path.Combine(rootPath.CombinableValue, path1, path2));
    }

    /// <summary>Combines a <see cref="FullPath"/> with multiple relative paths.</summary>
    public static FullPath Combine(FullPath rootPath, params string[] paths) => Combine(rootPath, (ReadOnlySpan<string>)paths);

    /// <summary>Combines a <see cref="FullPath"/> with a span of relative paths.</summary>
    public static FullPath Combine(FullPath rootPath, params ReadOnlySpan<string> paths)
    {
        if (rootPath.IsEmpty)
            return FromPath(Path.Combine(paths));

        // A collection expression containing a spread has no compile-time length, so Roslyn cannot use an inline array
        // and falls back to a heap string[] - the very allocation the span signature exists to avoid. Dispatching the
        // common lengths to the fixed-arity Path.Combine overloads keeps them array-free.
        return paths.Length switch
        {
            0 => rootPath,
            1 => FromPath(Path.Combine(rootPath.CombinableValue, paths[0])),
            2 => FromPath(Path.Combine(rootPath.CombinableValue, paths[0], paths[1])),
            3 => FromPath(Path.Combine(rootPath.CombinableValue, paths[0], paths[1], paths[2])),
            _ => FromPath(Path.Combine([rootPath.CombinableValue, .. paths])),
        };
    }

    /// <summary>Combines a <see cref="FullPath"/> with three relative paths.</summary>
    public static FullPath Combine(FullPath rootPath, string path1, string path2, string path3)
    {
        if (rootPath.IsEmpty)
            return FromPath(Path.Combine(path1, path2, path3));

        return FromPath(Path.Combine(rootPath.CombinableValue, path1, path2, path3));
    }

    /// <summary>Creates a <see cref="FullPath"/> from a <see cref="FileSystemInfo"/> object.</summary>
    /// <remarks>On Windows, the exact name of the file is kept, even when it ends with a dot or a space.</remarks>
    public static FullPath FromFileSystemInfo(FileSystemInfo? fsi)
    {
        if (fsi is null)
            return Empty;

        return FromExactPath(fsi.FullName);
    }

    /// <summary>Creates a <see cref="FullPath"/> from an absolute path that names an existing file, so its segments must not be shortened on Windows.</summary>
    private static FullPath FromExactPath(string path)
    {
        return FromPath(OperatingSystem.IsWindows() ? PathInternal.EnsureExtendedPrefix(path) : path);
    }

    // Matches the number of levels the operating systems themselves are willing to follow (MAXSYMLINKS on Linux)
    private const int MaxSymbolicLinkDepth = 40;

    private static IOException CreateTooManyLevelsOfSymbolicLinksException()
    {
        return new IOException($"Too many levels of symbolic links (more than {MaxSymbolicLinkDepth.ToString(CultureInfo.InvariantCulture)})");
    }

    /// <summary>Determines whether this path represents a symbolic link.</summary>
    public bool IsSymbolicLink()
    {
        if (IsEmpty)
            return false;

        // Value, not _value: a real file named "NUL.txt" is only reachable through the extended path
        return Symlink.IsSymbolicLink(Value);
    }

    /// <summary>Attempts to resolve this path to its canonical final existing path.</summary>
    /// <param name="result">The canonical final path if successful; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if canonical resolution succeeds; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>The canonical path resolves symbolic links and reparse points to the final target.</para>
    /// <para>This method returns <see langword="false"/> when the path does not exist or cannot be resolved.</para>
    /// </remarks>
    public bool TryGetCanonicalPath([NotNullWhen(true)] out FullPath? result)
    {
        // Value, not _value: a real file named "NUL.txt" is only reachable through the extended path
        if (!IsEmpty && CanonicalPath.TryGetCanonicalPath(Value, out var path))
        {
            result = FromPath(path);
            return true;
        }

        result = null;
        return false;
    }

    /// <summary>Finds the first ancestor path or self that matches the specified predicate.</summary>
    /// <param name="predicate">A function to test each path.</param>
    /// <param name="result">The first matching path, or default if not found.</param>
    /// <returns><see langword="true"/> if a matching path is found; otherwise, <see langword="false"/>.</returns>
    public bool TryFindFirstAncestorOrSelf(Func<FullPath, bool> predicate, out FullPath result)
    {
        var current = this;
        while (!current.IsEmpty)
        {
            if (predicate(current))
            {
                result = current;
                return true;
            }

            current = current.Parent;
        }

        result = default;
        return false;
    }

    /// <summary>Finds the first ancestor path or self that contains a Git repository.</summary>
    /// <param name="result">The first matching path, or default if not found.</param>
    /// <returns><see langword="true"/> if a Git repository is found; otherwise, <see langword="false"/>.</returns>
    public bool TryFindGitRepositoryRoot(out FullPath result)
    {
        var start = this;
        if (!start.IsEmpty && File.Exists(start.Value))
        {
            start = start.Parent;
        }

        return start.TryFindFirstAncestorOrSelf(path =>
        {
            var gitPath = path / ".git";
            return Directory.Exists(gitPath) || File.Exists(gitPath);
        }, out result);
    }

    /// <summary>Finds the first ancestor path or self that contains a Git repository.</summary>
    /// <returns>The first matching path.</returns>
    /// <exception cref="InvalidOperationException">The Git repository cannot be found.</exception>
    public FullPath FindRequiredGitRepositoryRoot()
    {
        if (TryFindGitRepositoryRoot(out var result))
            return result;

        throw new InvalidOperationException("Git repository not found.");
    }

    /// <summary>Finds the first ancestor path (excluding self) that matches the specified predicate.</summary>
    /// <param name="predicate">A function to test each ancestor path.</param>
    /// <param name="result">The first matching ancestor path, or default if not found.</param>
    /// <returns><see langword="true"/> if a matching ancestor is found; otherwise, <see langword="false"/>.</returns>
    public bool TryFindFirstAncestor(Func<FullPath, bool> predicate, out FullPath result)
    {
        return Parent.TryFindFirstAncestorOrSelf(predicate, out result);
    }

    /// <summary>Attempts to get the immediate target of a symbolic link.</summary>
    /// <param name="result">The target path if this is a symbolic link; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if this is a symbolic link; otherwise, <see langword="false"/>.</returns>
    public bool TryGetSymbolicLinkTarget([NotNullWhen(true)] out FullPath? result)
    {
        return TryGetSymbolicLinkTarget(SymbolicLinkResolutionMode.Immediate, out result);
    }

    /// <summary>Attempts to get the target of a symbolic link using the specified resolution mode.</summary>
    /// <param name="resolutionMode">The mode to use when resolving symbolic links.</param>
    /// <param name="result">The target path if this is a symbolic link; otherwise, <see langword="null"/>.</param>
    /// <returns><see langword="true"/> if this is a symbolic link; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="IOException">A symbolic link chain is too deep to resolve, which usually means the links form a cycle.</exception>
    public bool TryGetSymbolicLinkTarget(SymbolicLinkResolutionMode resolutionMode, [NotNullWhen(true)] out FullPath? result)
    {
        if (!IsEmpty)
        {
            switch (resolutionMode)
            {
                case SymbolicLinkResolutionMode.Immediate:
                    // Value, not _value: a link named "NUL.txt" is only reachable through the extended path
                    if (Symlink.TryGetSymLinkTarget(Value, out var path))
                    {
                        result = FromPath(path);
                        return true;
                    }

                    break;

                case SymbolicLinkResolutionMode.FinalTarget:
                    var target = this;
                    var depth = 0;
                    while (Symlink.TryGetSymLinkTarget(target.Value, out path))
                    {
                        if (++depth > MaxSymbolicLinkDepth)
                            throw CreateTooManyLevelsOfSymbolicLinksException();

                        target = FromPath(path);
                    }

                    if (depth > 0)
                    {
                        result = target;
                        return true;
                    }

                    break;

                case SymbolicLinkResolutionMode.AllSymbolicLinks:
                    string? resultPath = null;
                    var current = this;
                    var hasSymLink = false;

                    // Counts every link resolved by this walk, not just consecutive ones. Resetting it per component
                    // would let two links that reference each other through a directory alternate forever, because
                    // each resolution is separated by a component that is not itself a link.
                    var resolvedLinkCount = 0;
                    while (!current.IsEmpty)
                    {
                        if (Symlink.TryGetSymLinkTarget(current.Value, out path))
                        {
                            if (++resolvedLinkCount > MaxSymbolicLinkDepth)
                                throw CreateTooManyLevelsOfSymbolicLinksException();

                            current = FromPath(path);
                            hasSymLink = true;
                        }
                        else
                        {
                            var name = current.Name is "" ? current._value : current.Name;
                            if (resultPath is null)
                            {
                                resultPath = name;
                            }
                            else
                            {
                                resultPath = Path.Combine(name, resultPath);
                            }

                            current = current.Parent;
                        }
                    }

                    if (hasSymLink)
                    {
                        result = FromExactPath(resultPath!);
                        return true;
                    }

                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(resolutionMode));
            }
        }

        result = null;
        return false;
    }

    /// <summary>Opens the system file manager and selects this file or directory.</summary>
    [SupportedOSPlatform("windows5.1.2600")]
    [SupportedOSPlatform("macos")]
    public void OpenInExplorer()
    {
        if (IsEmpty)
            throw new InvalidOperationException("Path is empty");

        if (OperatingSystem.IsWindowsVersionAtLeast(5, 1, 2600))
        {
            unsafe
            {
                var itemList = PInvoke.ILCreateFromPath(Value);
                if (itemList is not null)
                {
                    try
                    {
                        PInvoke.SHOpenFolderAndSelectItems(itemList, 0u, apidl: null, 0u).ThrowOnFailure();
                    }
                    finally
                    {
                        PInvoke.ILFree(itemList);
                    }
                }
            }
        }
        else if (OperatingSystem.IsMacOS())
        {
            var processStartInfo = new ProcessStartInfo("/usr/bin/open");
            processStartInfo.ArgumentList.Add("-R");
            processStartInfo.ArgumentList.Add(Value);
            using var process = Process.Start(processStartInfo);
        }
        else
        {
            throw new PlatformNotSupportedException("Opening the system file manager is only supported on Windows 5.1.2600 and later, and macOS.");
        }
    }

    /// <summary>Converts this path to Windows extended-length path format (<c>\\?\</c>).</summary>
    /// <returns>The path in extended-length format, or an empty string if the path is empty.</returns>
    /// <remarks>
    /// <para>The extended-length path format bypasses most path parsing and validation, allowing paths longer than 260 characters.</para>
    /// <para>UNC paths are converted to <c>\\?\UNC\server\share</c> format.</para>
    /// <para>If the path already uses a device path syntax (<c>\\?\</c>, <c>\\.\</c>, or <c>\??\</c>), it is returned as-is.</para>
    /// </remarks>
    /// <exception cref="PlatformNotSupportedException">The current operating system is not Windows.</exception>
    [SupportedOSPlatform("windows")]
    public string ToWindowsExtendedPath()
    {
        // EnsureExtendedPrefix treats any '/'-rooted path as partially qualified and returns it unchanged, so without
        // this check the method would silently hand back something that is not an extended path.
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("Extended-length paths are only supported on Windows.");

        if (IsEmpty)
            return "";

        return PathInternal.EnsureExtendedPrefix(_value);
    }
}
