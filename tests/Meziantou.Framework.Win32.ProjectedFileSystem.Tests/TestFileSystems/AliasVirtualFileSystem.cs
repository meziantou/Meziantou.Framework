namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>Test VFS that finds an entry by a name that is not the one of the entry.</summary>
internal sealed class AliasVirtualFileSystem(string rootFolder) : ProjectedFileSystemBase(rootFolder)
{
    private static readonly ProjectedFileSystemEntry Entry = ProjectedFileSystemEntry.File("file.txt", 7);

    protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path) => ValueTask.FromResult<IEnumerable<ProjectedFileSystemEntry>>([Entry]);

    protected override ValueTask<ProjectedFileSystemEntry?> GetEntryAsync(string path)
        => ValueTask.FromResult(AreFileNamesEqual(path, "alias.txt") ? Entry : null);

    protected override ValueTask<Stream?> OpenReadAsync(string path) => ValueTask.FromResult<Stream?>(new MemoryStream("content"u8.ToArray()));
}
