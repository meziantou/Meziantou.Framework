namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>Test VFS whose root directory has the given entries.</summary>
internal sealed class EntriesVirtualFileSystem(string rootFolder, Func<IEnumerable<ProjectedFileSystemEntry>> getEntries) : ProjectedFileSystemBase(rootFolder)
{
    protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path)
        => ValueTask.FromResult(AreFileNamesEqual(path, "") ? getEntries() : []);

    protected override ValueTask<Stream?> OpenReadAsync(string path) => ValueTask.FromResult<Stream?>(new MemoryStream([0]));
}
