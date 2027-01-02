using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.Zpaq;

namespace Meziantou.Framework.Compression;

/// <summary>Opens, creates, updates and extracts the ZPAQ archives of the file system.</summary>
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

    /// <summary>Opens a ZPAQ archive in the specified mode.</summary>
    /// <param name="archiveFileName">The path of the archive. In <see cref="ZpaqArchiveMode.Read"/> mode, it can be the pattern of a multi-part archive, as in <see cref="OpenRead"/>.</param>
    /// <param name="mode">
    /// <see cref="ZpaqArchiveMode.Create"/> writes a temporary file, which replaces an existing file when the archive is disposed.
    /// <see cref="ZpaqArchiveMode.Update"/> writes the new version at the end of the file, or creates the file.
    /// </param>
    /// <param name="readerOptions">The options to read the archive, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="compressionOptions">The options to write the archive, or <see langword="null"/> for the defaults.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive, an index or a multi-part archive, or the options change its encryption.</exception>
    public static ZpaqArchive Open(string archiveFileName, ZpaqArchiveMode mode, ArchiveReaderOptions? readerOptions = null, ZpaqCompressionOptions? compressionOptions = null)
    {
        return OpenAsync(async: false, archiveFileName, mode, readerOptions, compressionOptions, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Opens a ZPAQ archive in the specified mode, as <see cref="Open"/> does, and reads its index asynchronously.</summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="mode">The mode, as in <see cref="Open"/>.</param>
    /// <param name="readerOptions">The options to read the archive, such as the password, or <see langword="null"/> for the defaults.</param>
    /// <param name="compressionOptions">The options to write the archive, or <see langword="null"/> for the defaults.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive, which owns the files it opens.</returns>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive, an index or a multi-part archive, or the options change its encryption.</exception>
    public static Task<ZpaqArchive> OpenAsync(string archiveFileName, ZpaqArchiveMode mode, ArchiveReaderOptions? readerOptions = null, ZpaqCompressionOptions? compressionOptions = null, CancellationToken cancellationToken = default)
    {
        return OpenAsync(async: true, archiveFileName, mode, readerOptions, compressionOptions, cancellationToken).AsTask();
    }

    private static async ValueTask<ZpaqArchive> OpenAsync(bool async, string archiveFileName, ZpaqArchiveMode mode, ArchiveReaderOptions? readerOptions, ZpaqCompressionOptions? compressionOptions, CancellationToken cancellationToken)
    {
        if (mode is ZpaqArchiveMode.Read)
            return await OpenReadAsync(async, archiveFileName, readerOptions, zpaqOptions: null, cancellationToken).ConfigureAwait(false);

        ArgumentNullException.ThrowIfNull(archiveFileName);
        if (mode is not (ZpaqArchiveMode.Create or ZpaqArchiveMode.Update))
            throw new ArgumentOutOfRangeException(nameof(mode));

        cancellationToken.ThrowIfCancellationRequested();
        if (Path.GetFileName(archiveFileName).Contains('?', StringComparison.Ordinal) && !File.Exists(archiveFileName))
            throw new NotSupportedException("A multi-part ZPAQ archive cannot be created or updated.");

        FileStream? stream = null;
        var target = mode is ZpaqArchiveMode.Create ? ArchiveFileTarget.OpenCreate(archiveFileName, async, out stream) : ArchiveFileTarget.OpenUpdate(archiveFileName, async);
        try
        {
            return await ZpaqArchive.CreateAsync(async, stream ?? target.File!, mode, leaveOpen: false, readerOptions, compressionOptions, target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (stream is not null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            target.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an archive from the files and the directories of a directory. The format does not store links: the content of a
    /// link to a file is the one of its target, and the links to directories are ignored.
    /// </summary>
    /// <param name="sourceDirectoryName">The directory to archive.</param>
    /// <param name="destinationArchiveFileName">The path of the archive. An existing file is replaced once the archive is complete.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to start the names of the entries with the name of the directory.</param>
    public static void CreateFromDirectory(string sourceDirectoryName, string destinationArchiveFileName, ZpaqCompressionOptions? options = null, bool includeBaseDirectory = false)
    {
        WriteDirectoryAsync(async: false, sourceDirectoryName, destinationArchiveFileName, ZpaqArchiveMode.Create, options, includeBaseDirectory, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Creates an archive from the files and the directories of a directory, as <see cref="CreateFromDirectory"/> does.</summary>
    /// <param name="sourceDirectoryName">The directory to archive.</param>
    /// <param name="destinationArchiveFileName">The path of the archive. An existing file is replaced once the archive is complete.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to start the names of the entries with the name of the directory.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is created.</returns>
    public static Task CreateFromDirectoryAsync(string sourceDirectoryName, string destinationArchiveFileName, ZpaqCompressionOptions? options = null, bool includeBaseDirectory = false, CancellationToken cancellationToken = default)
    {
        return WriteDirectoryAsync(async: true, sourceDirectoryName, destinationArchiveFileName, ZpaqArchiveMode.Create, options, includeBaseDirectory, cancellationToken).AsTask();
    }

    /// <summary>
    /// Adds a version to an archive, so that its entries are the files and the directories of a directory. The files whose date
    /// and length are the ones of their entry are not read. The entries of the files that do not exist anymore are deleted from
    /// the version; the previous versions still have them. No version is added when nothing changed.
    /// </summary>
    /// <param name="sourceDirectoryName">The directory to archive. Its links are archived as <see cref="CreateFromDirectory"/> does.</param>
    /// <param name="archiveFileName">The path of the archive, which is created when it does not exist.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults. The password must be the one of the archive.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to start the names of the entries with the name of the directory. The other entries of the archive are then kept.</param>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive or an index, or the options change its encryption.</exception>
    public static void UpdateFromDirectory(string sourceDirectoryName, string archiveFileName, ZpaqCompressionOptions? options = null, bool includeBaseDirectory = false)
    {
        WriteDirectoryAsync(async: false, sourceDirectoryName, archiveFileName, ZpaqArchiveMode.Update, options, includeBaseDirectory, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Adds a version to an archive, so that its entries are the files and the directories of a directory, as <see cref="UpdateFromDirectory"/> does.</summary>
    /// <param name="sourceDirectoryName">The directory to archive. Its links are archived as <see cref="CreateFromDirectory"/> does.</param>
    /// <param name="archiveFileName">The path of the archive, which is created when it does not exist.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults. The password must be the one of the archive.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to start the names of the entries with the name of the directory. The other entries of the archive are then kept.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is updated.</returns>
    /// <exception cref="InvalidDataException">The file is not a ZPAQ archive, or the archive is corrupted.</exception>
    /// <exception cref="ArchivePasswordException">The archive is encrypted and the password is missing or wrong.</exception>
    /// <exception cref="NotSupportedException">The archive cannot be updated: it is a streaming archive or an index, or the options change its encryption.</exception>
    public static Task UpdateFromDirectoryAsync(string sourceDirectoryName, string archiveFileName, ZpaqCompressionOptions? options = null, bool includeBaseDirectory = false, CancellationToken cancellationToken = default)
    {
        return WriteDirectoryAsync(async: true, sourceDirectoryName, archiveFileName, ZpaqArchiveMode.Update, options, includeBaseDirectory, cancellationToken).AsTask();
    }

    private static async ValueTask WriteDirectoryAsync(bool async, string sourceDirectoryName, string archiveFileName, ZpaqArchiveMode mode, ZpaqCompressionOptions? options, bool includeBaseDirectory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourceDirectoryName);
        ArgumentNullException.ThrowIfNull(archiveFileName);
        var files = SevenZipFile.EnumerateDirectory(sourceDirectoryName, includeBaseDirectory);
        var archive = await OpenAsync(async, archiveFileName, mode, readerOptions: null, options, cancellationToken).ConfigureAwait(false);
        try
        {
            archive.FileTarget?.RemoveFrom(files);
            if (mode is ZpaqArchiveMode.Update)
            {
                DeleteMissingEntries(archive, files, includeBaseDirectory ? files[0].EntryName + "/" : "");
            }

            foreach (var (info, entryName) in SortForCompression(files))
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (info is DirectoryInfo)
                {
                    (archive.GetEntry(entryName + "/") ?? archive.CreateEntry(entryName + "/")).SetMetadata(info);
                }
                else if (archive.GetEntry(entryName) is { } entry && IsUnchanged(entry, (FileInfo)ZpaqArchive.ResolveLink(info)))
                {
                    entry.SetMetadata(ZpaqArchive.ResolveLink(info));
                }
                else
                {
                    await archive.CreateEntryFromFileAsync(async, info.FullName, entryName, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch
        {
            archive.Abort();
            await DisposeAsync(archive, async).ConfigureAwait(false);
            throw;
        }

        await DisposeAsync(archive, async).ConfigureAwait(false);
    }

    private static async ValueTask DisposeAsync(ZpaqArchive archive, bool async)
    {
        if (async)
        {
            await archive.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            archive.Dispose();
        }
    }

    private static void DeleteMissingEntries(ZpaqArchive archive, List<(FileSystemInfo Info, string EntryName)> files, string prefix)
    {
        var names = files.Where(file => !IsDirectoryLink(file.Info)).Select(file => file.Info is DirectoryInfo ? file.EntryName + "/" : file.EntryName).ToHashSet(StringComparer.Ordinal);
        foreach (var entry in archive.Entries.Where(entry => entry.FullName.StartsWith(prefix, StringComparison.Ordinal) && !names.Contains(entry.FullName)).ToList())
        {
            entry.Delete();
        }
    }

    private static bool IsUnchanged(ZpaqArchiveEntry entry, FileInfo file)
    {
        return entry.Length == file.Length && entry.Item.Date == ZpaqArchiveWriter.ToDate(new DateTimeOffset(file.LastWriteTimeUtc));
    }

    private static bool IsDirectoryLink(FileSystemInfo info) => info is DirectoryInfo && info.LinkTarget is not null;

    /// <summary>Sorts the files as zpaq does: the ones of the same type are in the same blocks, and the largest ones come first.</summary>
    private static IEnumerable<(FileSystemInfo Info, string EntryName)> SortForCompression(List<(FileSystemInfo Info, string EntryName)> files)
    {
        return files
            .Where(file => !IsDirectoryLink(file.Info))
            .OrderBy(file => file.Info is DirectoryInfo ? "" : Path.GetExtension(file.EntryName), StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(file => file.Info is FileInfo { LinkTarget: null } info ? info.Length : 0);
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
