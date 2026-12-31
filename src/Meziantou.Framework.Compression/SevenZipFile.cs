using System.Globalization;
using Meziantou.Framework.Compression.Internals.IO;
using Meziantou.Framework.Compression.Internals.SevenZip;

namespace Meziantou.Framework.Compression;

/// <summary>Opens, creates and extracts 7z archives from paths, as <see cref="System.IO.Compression.ZipFile"/>.</summary>
public static class SevenZipFile
{
    /// <summary>
    /// Opens an archive to read it. A path that ends with <c>.001</c> opens a multi-volume archive: the volumes <c>.002</c>,
    /// <c>.003</c>, ... are found next to it, unless <see cref="ArchiveReaderOptions.VolumeResolver"/> is set.
    /// </summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <returns>The archive.</returns>
    public static SevenZipArchive OpenRead(string archiveFileName, ArchiveReaderOptions? options = null)
    {
        return Open(archiveFileName, SevenZipArchiveMode.Read, options, compressionOptions: null);
    }

    /// <summary>Opens an archive to read it, as <see cref="OpenRead"/> does, and reads its headers asynchronously.</summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive.</returns>
    public static Task<SevenZipArchive> OpenReadAsync(string archiveFileName, ArchiveReaderOptions? options = null, CancellationToken cancellationToken = default)
    {
        return OpenAsync(archiveFileName, SevenZipArchiveMode.Read, options, compressionOptions: null, cancellationToken);
    }

    /// <summary>Opens an archive in a mode. A path that ends with <c>.001</c> opens a multi-volume archive in <see cref="SevenZipArchiveMode.Read"/> mode.</summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="mode">
    /// The mode: <see cref="SevenZipArchiveMode.Read"/> opens an existing file, <see cref="SevenZipArchiveMode.Create"/> creates or
    /// replaces it, and <see cref="SevenZipArchiveMode.Update"/> opens it, or creates it when it does not exist.
    /// </param>
    /// <param name="readerOptions">The options to read the archive, such as its password.</param>
    /// <param name="compressionOptions">The options to write the archive.</param>
    /// <returns>The archive.</returns>
    /// <remarks>
    /// The archive is written to a temporary file in the same directory, which replaces the file when the archive is disposed:
    /// the file is unchanged when the archive cannot be written, or when it is aborted (<see cref="SevenZipArchive.Abort"/>).
    /// The permissions of the replaced file are kept. An update that only adds entries to a large archive, or changes their
    /// times and attributes, appends to the file instead; the previous archive stays valid until the last write. When the
    /// directory is not writable, the file is written directly.
    /// </remarks>
    /// <exception cref="ArgumentException">The compression options are not valid. The file is unchanged.</exception>
    /// <exception cref="NotSupportedException">The archive uses a feature that is not supported, or this version of .NET, or this platform, cannot write the compression method. The file is unchanged.</exception>
    public static SevenZipArchive Open(string archiveFileName, SevenZipArchiveMode mode, ArchiveReaderOptions? readerOptions = null, SevenZipCompressionOptions? compressionOptions = null)
    {
        return OpenAsync(async: false, archiveFileName, mode, readerOptions, compressionOptions, CancellationToken.None).GetCompletedResult();
    }

    /// <summary>Opens an archive in a mode, as <see cref="Open"/> does, and reads its headers asynchronously.</summary>
    /// <param name="archiveFileName">The path of the archive.</param>
    /// <param name="mode">The mode of the archive.</param>
    /// <param name="readerOptions">The options to read the archive, such as its password.</param>
    /// <param name="compressionOptions">The options to write the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The archive. Dispose it with <see cref="Archive.DisposeAsync"/> to write it asynchronously.</returns>
    /// <exception cref="ArgumentException">The compression options are not valid. The file is unchanged.</exception>
    /// <exception cref="NotSupportedException">The archive uses a feature that is not supported, or this version of .NET, or this platform, cannot write the compression method. The file is unchanged.</exception>
    public static Task<SevenZipArchive> OpenAsync(string archiveFileName, SevenZipArchiveMode mode, ArchiveReaderOptions? readerOptions = null, SevenZipCompressionOptions? compressionOptions = null, CancellationToken cancellationToken = default)
    {
        return OpenAsync(async: true, archiveFileName, mode, readerOptions, compressionOptions, cancellationToken).AsTask();
    }

    private static async ValueTask<SevenZipArchive> OpenAsync(bool async, string archiveFileName, SevenZipArchiveMode mode, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archiveFileName);
        cancellationToken.ThrowIfCancellationRequested();
        if (mode is SevenZipArchiveMode.Create)
            return await CreateAsync(async, archiveFileName, readerOptions, compressionOptions, cancellationToken).ConfigureAwait(false);

        if (mode is SevenZipArchiveMode.Update)
            return await OpenUpdateAsync(async, archiveFileName, readerOptions, compressionOptions, cancellationToken).ConfigureAwait(false);

        if (mode is not SevenZipArchiveMode.Read)
            throw new ArgumentOutOfRangeException(nameof(mode));

        if (readerOptions?.VolumeResolver is null && archiveFileName.EndsWith(".001", StringComparison.OrdinalIgnoreCase))
        {
            var prefix = archiveFileName[..^4];
            var options = readerOptions?.Clone() ?? new ArchiveReaderOptions();
            options.VolumeResolver = index =>
            {
                var path = prefix + "." + (index + 1).ToString("D3", CultureInfo.InvariantCulture);
                return File.Exists(path) ? OpenFile(path) : null;
            };
            readerOptions = options;
        }

        return await SevenZipArchive.CreateAsync(async, OpenFile(archiveFileName), SevenZipArchiveMode.Read, leaveOpen: false, readerOptions, compressionOptions: null, fileTarget: null, cancellationToken).ConfigureAwait(false);

        FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: async);
    }

    private static async ValueTask<SevenZipArchive> CreateAsync(bool async, string archiveFileName, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions, CancellationToken cancellationToken)
    {
        // Nothing is written with invalid options
        _ = new SevenZipWriterSettings(compressionOptions ?? new SevenZipCompressionOptions());

        var target = ArchiveFileTarget.OpenCreate(archiveFileName, async, out var stream);
        try
        {
            return await SevenZipArchive.CreateAsync(async, stream, SevenZipArchiveMode.Create, leaveOpen: false, readerOptions, compressionOptions, target, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    private static async ValueTask<SevenZipArchive> OpenUpdateAsync(bool async, string archiveFileName, ArchiveReaderOptions? readerOptions, SevenZipCompressionOptions? compressionOptions, CancellationToken cancellationToken)
    {
        _ = new SevenZipWriterSettings(compressionOptions ?? new SevenZipCompressionOptions());
        var target = ArchiveFileTarget.OpenUpdate(archiveFileName, async);
        var file = target.File!;
        try
        {
            if (file.Length > 0)
                return await SevenZipArchive.CreateAsync(async, file, SevenZipArchiveMode.Update, leaveOpen: false, readerOptions, compressionOptions, target, cancellationToken).ConfigureAwait(false);

            // A new archive: update an empty one, which is written even when no entry is added
            var stream = new MemoryStream();
            new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true).Dispose();
            var archive = await SevenZipArchive.CreateAsync(async, stream, SevenZipArchiveMode.Update, leaveOpen: false, readerOptions, compressionOptions, target, cancellationToken).ConfigureAwait(false);
            archive.MarkModified();
            return archive;
        }
        catch
        {
            target.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Creates an archive from the files and the directories of a directory. The symbolic links are stored as links, as the
    /// <c>-snl</c> switch of 7-Zip.
    /// </summary>
    /// <remarks>
    /// The directories come first, then the files, sorted by filter, extension and name when they are compressed together: a
    /// solid block compresses similar files better. An existing archive is replaced once the new one is complete, and it is
    /// not added to the archive when it is in the source directory.
    /// </remarks>
    /// <param name="sourceDirectoryName">The directory to archive.</param>
    /// <param name="destinationArchiveFileName">The path of the archive to create.</param>
    /// <param name="options">The options to write the archive.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to include the name of the directory at the root of the archive.</param>
    /// <example>
    /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Compression.Tests/SevenZipFileTests.cs" ref:region="SevenZipFile_CreateFromDirectory" ref:dedent="true">
    /// var options = new SevenZipCompressionOptions
    /// {
    ///     Method = SevenZipCompressionMethod.Lzma2,
    ///     Level = 9,
    /// };
    ///
    /// SevenZipFile.CreateFromDirectory(sourceDirectory, archivePath, options);
    ///
    /// using var archive = SevenZipFile.OpenRead(archivePath);
    /// Assert.Equal("file.txt", archive.Entries[0].FullName);
    /// </code>
    /// </example>
    public static void CreateFromDirectory(string sourceDirectoryName, string destinationArchiveFileName, SevenZipCompressionOptions? options = null, bool includeBaseDirectory = false)
    {
        ArgumentNullException.ThrowIfNull(sourceDirectoryName);
        ArgumentNullException.ThrowIfNull(destinationArchiveFileName);
        GetCompletedResult(CreateFromDirectoryCoreAsync(sourceDirectoryName, destinationArchiveFileName, options, includeBaseDirectory, async: false, CancellationToken.None));
    }

    /// <summary>
    /// Creates an archive from the files and the directories of a directory. The symbolic links are stored as links, as the
    /// <c>-snl</c> switch of 7-Zip.
    /// </summary>
    /// <remarks>
    /// The directories come first, then the files, sorted by filter, extension and name when they are compressed together: a
    /// solid block compresses similar files better. An existing archive is replaced once the new one is complete, and it is
    /// not added to the archive when it is in the source directory.
    /// </remarks>
    /// <param name="sourceDirectoryName">The directory to archive.</param>
    /// <param name="destinationArchiveFileName">The path of the archive to create.</param>
    /// <param name="options">The options to write the archive.</param>
    /// <param name="includeBaseDirectory"><see langword="true"/> to include the name of the directory at the root of the archive.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is written.</returns>
    public static Task CreateFromDirectoryAsync(string sourceDirectoryName, string destinationArchiveFileName, SevenZipCompressionOptions? options = null, bool includeBaseDirectory = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sourceDirectoryName);
        ArgumentNullException.ThrowIfNull(destinationArchiveFileName);
        return CreateFromDirectoryCoreAsync(sourceDirectoryName, destinationArchiveFileName, options, includeBaseDirectory, async: true, cancellationToken);
    }

    private static async Task<bool> CreateFromDirectoryCoreAsync(string sourceDirectoryName, string destinationArchiveFileName, SevenZipCompressionOptions? options, bool includeBaseDirectory, bool async, CancellationToken cancellationToken)
    {
        var entries = EnumerateDirectory(sourceDirectoryName, includeBaseDirectory);
        var archive = await CreateAsync(async, destinationArchiveFileName, readerOptions: null, options, cancellationToken).ConfigureAwait(false);
        try
        {
            archive.FileTarget?.RemoveFrom(entries);
            SortForCompression(entries, archive.WriterSettings!);
            archive.SetTotalLength(entries.Sum(entry => entry.Info is FileInfo { LinkTarget: null } file ? file.Length : 0));
            foreach (var (info, entryName) in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (IsDirectory(info))
                {
                    var entry = archive.CreateEntry(entryName + "/");
                    archive.SetMetadataFromFile(entry, info);
                }
                else if (async)
                {
                    await archive.CreateEntryFromFileAsync(info.FullName, entryName, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    archive.CreateEntryFromFile(info.FullName, entryName);
                }
            }
        }
        catch
        {
            archive.Abort();
            archive.Dispose();
            throw;
        }

        if (async)
        {
            await archive.DisposeAsync().ConfigureAwait(false);
        }
        else
        {
            archive.Dispose();
        }

        return true;
    }

    private static bool IsDirectory(FileSystemInfo info) => info is DirectoryInfo && info.LinkTarget is null;

    /// <summary>
    /// Sorts the files of solid blocks by filter, because a block has the same filters for all its files, then by extension
    /// and by name, as the <c>-mqs</c> switch of 7-Zip: the similar files are next to each other. The directories come first.
    /// </summary>
    private static void SortForCompression(List<(FileSystemInfo Info, string EntryName)> entries, SevenZipWriterSettings settings)
    {
        if (!settings.Options.Solid || settings.GetMethod() is SevenZipCompressionMethod.Copy)
            return;

        var sorted = entries
            .OrderBy(entry => IsDirectory(entry.Info) ? -1 : settings.ResolveFilters(entry.EntryName).Length)
            .ThenBy(entry => IsDirectory(entry.Info) ? "" : Path.GetExtension(entry.EntryName), StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => IsDirectory(entry.Info) ? "" : entry.Info.Name, StringComparer.Ordinal)
            .ToList();
        entries.Clear();
        entries.AddRange(sorted);
    }

    /// <summary>Gets the result of a method called with <c>async: false</c>, which completes synchronously.</summary>
    private static void GetCompletedResult(Task task)
    {
        System.Diagnostics.Debug.Assert(task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    /// <summary>
    /// Extracts an archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted path, or a symbolic
    /// link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive (the first volume, <c>.001</c>, of a multi-volume archive).</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    public static void ExtractToDirectory(string sourceArchiveFileName, string destinationDirectoryName, bool overwriteFiles = false, ArchiveReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sourceArchiveFileName);
        ArgumentNullException.ThrowIfNull(destinationDirectoryName);
        using var archive = OpenRead(sourceArchiveFileName, options);
        archive.ExtractToDirectory(destinationDirectoryName, overwriteFiles);
    }

    /// <summary>
    /// Extracts an archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted path, or a symbolic
    /// link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive (the first volume, <c>.001</c>, of a multi-volume archive).</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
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
    /// Extracts an archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted path, or a symbolic
    /// link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive (the first volume, <c>.001</c>, of a multi-volume archive).</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="overwriteFiles"><see langword="true"/> to replace the existing files; <see langword="false"/> to throw an <see cref="IOException"/> when a file exists.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is extracted.</returns>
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
    /// Extracts an archive to a directory. An entry whose path leaves the directory (<c>..</c>, a rooted path, or a symbolic
    /// link that points outside of it) is rejected with an <see cref="IOException"/>.
    /// </summary>
    /// <param name="sourceArchiveFileName">The path of the archive (the first volume, <c>.001</c>, of a multi-volume archive).</param>
    /// <param name="destinationDirectoryName">The directory to extract to. It is created when it does not exist.</param>
    /// <param name="extractionOptions">The options to extract the entries, such as the limits for an archive that is not trusted.</param>
    /// <param name="options">The options to read the archive, such as its password.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes when the archive is extracted.</returns>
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

    /// <summary>Lists the directories and the files under a directory, sorted, with their names in the archive. The links to directories are not followed.</summary>
    internal static List<(FileSystemInfo Info, string EntryName)> EnumerateDirectory(string sourceDirectoryName, bool includeBaseDirectory)
    {
        var root = new DirectoryInfo(Path.GetFullPath(sourceDirectoryName));
        if (!root.Exists)
            throw new DirectoryNotFoundException($"The directory '{sourceDirectoryName}' does not exist.");

        var result = new List<(FileSystemInfo, string)>();
        var prefix = includeBaseDirectory ? root.Name : null;
        if (prefix is not null)
        {
            result.Add((root, prefix));
        }

        Visit(root, prefix);
        return result;

        void Visit(DirectoryInfo directory, string? path)
        {
            var children = directory.EnumerateFileSystemInfos().OrderBy(info => info.Name, StringComparer.Ordinal).ToList();
            foreach (var child in children)
            {
                var name = path is null ? child.Name : path + "/" + child.Name;
                result.Add((child, name));
                if (child is DirectoryInfo childDirectory && childDirectory.LinkTarget is null)
                {
                    Visit(childDirectory, name);
                }
            }
        }
    }
}
