using System.Globalization;
using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression;

/// <summary>Opens and extracts the RAR archives of the file system, finding the volumes of a multi-volume archive next to the first one.</summary>
public static class RarFile
{
    /// <summary>
    /// Opens a RAR archive. When <see cref="ArchiveReaderOptions.VolumeResolver"/> is <see langword="null"/>, the volumes
    /// of a multi-volume archive are found next to it: <c>name.part2.rar</c>, <c>name.part3.rar</c>, ... after
    /// <c>name.part1.rar</c> or <c>name.part1.exe</c> (a self-extracting archive), <c>vol02.rar</c>, <c>vol03.rar</c>, ...
    /// after <c>vol01.rar</c>, or <c>name.r00</c>, <c>name.r01</c>, ... after <c>name.rar</c> with the old naming scheme.
    /// </summary>
    /// <param name="path">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="InvalidDataException">The file is not a RAR archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    public static RarArchive OpenRead(string path, ArchiveReaderOptions? options = null)
    {
        return OpenReadAsync(async: false, path, options, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Opens a RAR archive, as <see cref="OpenRead"/> does, and reads its headers asynchronously.</summary>
    /// <param name="path">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="InvalidDataException">The file is not a RAR archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The headers are encrypted and the password is missing or wrong.</exception>
    public static Task<RarArchive> OpenReadAsync(string path, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        return OpenReadAsync(async: true, path, options, cancellationToken).AsTask();
    }

    private static ValueTask<RarArchive> OpenReadAsync(bool async, string path, ArchiveReaderOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(path);
        cancellationToken.ThrowIfCancellationRequested();
        var fullPath = Path.GetFullPath(path);
        var stream = OpenFile(fullPath, async);
        return RarArchive.CreateAsync(async, stream, options, leaveOpen: false, (index, newVolumeNaming) => OpenVolume(fullPath, index, newVolumeNaming, async), cancellationToken);
    }

    private static FileStream OpenFile(string path, bool async) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: async);

    /// <summary>
    /// Extracts the entries of a RAR archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/RarFileTests.cs" ref:region="RarFile_ExtractToDirectory" ref:dedent="true">
    /// RarFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);
    /// Assert.True(File.Exists(Path.Combine(destination, "sub/dir1/file1.txt")));
    /// </code>
    /// </example>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        using var archive = OpenRead(sourceArchiveFileName, options);
        archive.ExtractToDirectory(destinationDirectoryName, overwriteFiles);
    }

    /// <summary>
    /// Extracts the entries of a RAR archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        using var archive = OpenRead(sourceArchiveFileName, options);
        archive.ExtractToDirectory(destinationDirectoryName, extractionOptions);
    }

    /// <summary>
    /// Extracts the entries of a RAR archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        var archive = await OpenReadAsync(sourceArchiveFileName, options, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, overwriteFiles, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Extracts the entries of a RAR archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted
    /// path, or a symbolic link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, the first volume of a multi-volume archive.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when every entry is extracted.</returns>
    /// <exception cref="InvalidDataException">The archive is corrupted, or it exceeds a limit of the options.</exception>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        var archive = await OpenReadAsync(sourceArchiveFileName, options, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, extractionOptions, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Gets the path of the volume <paramref name="index"/> (0 for the first one) of the archive whose first volume is <paramref name="path"/>.</summary>
    /// <param name="path">The path of the first volume.</param>
    /// <param name="index">The index of the volume.</param>
    /// <param name="newVolumeNaming"><see langword="true"/> for the names of RAR 3.0 and later, which number the volumes in the file name; <see langword="false"/> for the ones of the older versions, which number them in the extension.</param>
    /// <returns>The path, or <see langword="null"/> when the name of the first volume has no number.</returns>
    internal static string? GetVolumePath(string path, int index, bool newVolumeNaming)
    {
        if (index is 0)
            return path;

        var directory = Path.GetDirectoryName(path) ?? "";
        var fileName = Path.GetFileName(path);
        var extension = Path.GetExtension(fileName);
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var isUpper = char.IsAsciiLetterUpper(extension.Length > 1 ? extension[1] : 'r');
        if (newVolumeNaming)
        {
            if (!TryGetVolumeNumber(stem, out var start, out var length))
                return null;

            // Only the first volume of a self-extracting archive is an executable
            if (extension is "." or "" || extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) || extension.Equals(".sfx", StringComparison.OrdinalIgnoreCase))
            {
                extension = isUpper ? ".RAR" : ".rar";
            }

            // The number of the first volume is not always 1, and its width is kept
            var number = long.Parse(stem.AsSpan(start, length), NumberStyles.None, CultureInfo.InvariantCulture) + index;
            return Path.Join(directory, stem[..start] + number.ToString(CultureInfo.InvariantCulture).PadLeft(length, '0') + stem[(start + length)..] + extension);
        }

        // name.rar, name.r00, name.r01, ..., name.r99, name.s00, ...
        var volume = index - 1;
        var letter = (char)((isUpper ? 'R' : 'r') + (volume / 100));
        return Path.Join(directory, stem + "." + letter + (volume % 100).ToString("00", CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Finds the number of a volume in the name of a file, without its extension: the last number, as in <c>name.part1</c>
    /// and <c>vol01</c>, or the first one of the last part of the name that has several, as in <c>name.part1of3</c>.
    /// </summary>
    private static bool TryGetVolumeNumber(string stem, out int start, out int length)
    {
        // The rules are the ones of unrar
        (start, length) = FindLastNumber(stem, stem.Length);
        if (length is 0)
            return false;

        var lastDot = stem.AsSpan(0, start).LastIndexOf('.');
        if (lastDot >= 0)
        {
            var (previousStart, previousLength) = FindLastNumber(stem, start);
            if (previousLength > 0 && previousStart > lastDot)
            {
                (start, length) = (previousStart, previousLength);
            }
        }

        return length <= 18;

        static (int Start, int Length) FindLastNumber(string value, int end)
        {
            while (end > 0 && !char.IsAsciiDigit(value[end - 1]))
            {
                end--;
            }

            var start = end;
            while (start > 0 && char.IsAsciiDigit(value[start - 1]))
            {
                start--;
            }

            return (start, end - start);
        }
    }

    private static FileStream? OpenVolume(string path, int index, bool newVolumeNaming, bool async)
    {
        // The archive tells how RAR named its volumes, but they may have been renamed
        return OpenIfExists(GetVolumePath(path, index, newVolumeNaming)) ?? OpenIfExists(GetVolumePath(path, index, !newVolumeNaming));

        FileStream? OpenIfExists(string? path) => File.Exists(path) ? OpenFile(path, async) : null;
    }
}
