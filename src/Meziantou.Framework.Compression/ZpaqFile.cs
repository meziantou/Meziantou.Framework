using Meziantou.Framework.Compression.Internals.IO;

namespace Meziantou.Framework.Compression;

/// <summary>Opens and extracts the ZPAQ archives of the file system.</summary>
public static class ZpaqFile
{
    /// <summary>
    /// Opens a ZPAQ archive. The <c>?</c> characters of the path are the digits of the numbers of the parts of a multi-part
    /// archive, as in the zpaq tool: <c>backup???.zpaq</c> opens <c>backup001.zpaq</c>, <c>backup002.zpaq</c>, ... as one
    /// archive, unless <see cref="ArchiveReaderOptions.VolumeResolver"/> is set.
    /// </summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="options">The options, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="zpaqOptions">The version to read, or <see langword="null"/> for the latest one.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="ArgumentException">The archive does not have the requested version.</exception>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    public static ZpaqArchive OpenRead(string archiveFileName, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null)
    {
        return OpenReadAsync(async: false, archiveFileName, options, zpaqOptions, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Opens a ZPAQ archive, as <see cref="OpenRead"/> does, and reads its index asynchronously.</summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="options">The options, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="zpaqOptions">The version to read, or <see langword="null"/> for the latest one.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="ArgumentException">The archive does not have the requested version.</exception>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    public static Task<ZpaqArchive> OpenReadAsync(string archiveFileName, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null, CancellationToken cancellationToken = default)
    {
        return OpenReadAsync(async: true, archiveFileName, options, zpaqOptions, cancellationToken).AsTask();
    }

    private static async ValueTask<ZpaqArchive> OpenReadAsync(bool async, string archiveFileName, ArchiveReaderOptions? options, ZpaqReaderOptions? zpaqOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archiveFileName);
        cancellationToken.ThrowIfCancellationRequested();
        var path = Path.GetFullPath(archiveFileName);
        if (Path.GetFileName(path).Contains('?', StringComparison.Ordinal) && !File.Exists(path))
        {
            var pattern = path;
            options = options?.Clone() ?? new ArchiveReaderOptions();
            options.VolumeResolver ??= index => OpenPart(pattern, index + 1, async);
            path = GetPartPath(pattern, 1) ?? pattern;
        }

        var extension = Path.GetExtension(path);
        var defaultEntryName = string.Equals(extension, ".zpaq", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(path) : Path.GetFileName(path);
        return await ZpaqArchive.CreateAsync(async, OpenFile(path, async), options, zpaqOptions, leaveOpen: false, defaultEntryName, cancellationToken).ConfigureAwait(false);
    }

    private static FileStream? OpenPart(string pattern, int number, bool async)
    {
        return GetPartPath(pattern, number) is { } path && File.Exists(path) ? OpenFile(path, async) : null;
    }

    /// <summary>Replaces the <c>?</c> of the file name by the digits of a number.</summary>
    /// <returns><see langword="null"/> when the number has too many digits.</returns>
    private static string? GetPartPath(string pattern, int number)
    {
        var characters = pattern.ToCharArray();
        for (var i = characters.Length - 1; i > pattern.AsSpan().LastIndexOf(Path.DirectorySeparatorChar); i--)
        {
            if (characters[i] is '?')
            {
                characters[i] = (char)('0' + (number % 10));
                number /= 10;
            }
        }

        return number is 0 ? new string(characters) : null;
    }

    private static FileStream OpenFile(string path, bool async) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 1, useAsync: async);

    /// <summary>
    /// Extracts the entries of an archive to a directory. An entry whose path leaves the directory (<c>..</c> or a rooted path)
    /// is rejected with an <see cref="IOException"/>. Use <see cref="ArchiveExtractionOptions.EntryPathSelector"/> for an archive
    /// that stores absolute paths.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, as in <see cref="OpenRead"/>.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="zpaqOptions">The version to extract, or <see langword="null"/> for the latest one.</param>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        using var archive = OpenRead(sourceArchiveFileName, options, zpaqOptions);
        archive.ExtractToDirectory(destinationDirectoryName, overwriteFiles);
    }

    /// <summary>
    /// Extracts the entries of an archive to a directory. An entry whose path leaves the directory (<c>..</c> or a rooted path)
    /// is rejected with an <see cref="IOException"/>. Use <see cref="ArchiveExtractionOptions.EntryPathSelector"/> for an archive
    /// that stores absolute paths.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, as in <see cref="OpenRead"/>.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="zpaqOptions">The version to extract, or <see langword="null"/> for the latest one.</param>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        using var archive = OpenRead(sourceArchiveFileName, options, zpaqOptions);
        archive.ExtractToDirectory(destinationDirectoryName, extractionOptions);
    }

    /// <summary>
    /// Extracts the entries of an archive to a directory. An entry whose path leaves the directory (<c>..</c> or a rooted path)
    /// is rejected with an <see cref="IOException"/>. Use <see cref="ArchiveExtractionOptions.EntryPathSelector"/> for an archive
    /// that stores absolute paths.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, as in <see cref="OpenRead"/>.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="zpaqOptions">The version to extract, or <see langword="null"/> for the latest one.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is extracted.</returns>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        var archive = await OpenReadAsync(sourceArchiveFileName, options, zpaqOptions, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, overwriteFiles, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Extracts the entries of an archive to a directory. An entry whose path leaves the directory (<c>..</c> or a rooted path)
    /// is rejected with an <see cref="IOException"/>. Use <see cref="ArchiveExtractionOptions.EntryPathSelector"/> for an archive
    /// that stores absolute paths.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive, as in <see cref="OpenRead"/>.</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="zpaqOptions">The version to extract, or <see langword="null"/> for the latest one.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is extracted.</returns>
    public static async Task ExtractToDirectoryAsync(string sourceArchiveFileName, string destinationDirectoryName, ArchiveExtractionOptions extractionOptions, ArchiveReaderOptions? options = null, ZpaqReaderOptions? zpaqOptions = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        ArgumentNullException.ThrowIfNull(extractionOptions);
        var archive = await OpenReadAsync(sourceArchiveFileName, options, zpaqOptions, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            await archive.ExtractToDirectoryAsync(destinationDirectoryName, extractionOptions, cancellationToken).ConfigureAwait(false);
        }
    }
}
