namespace Meziantou.Framework.Win32.ProjectedFileSystem;

/// <summary>Test VFS whose names have lowercase and uppercase letters: ReadMe.txt and SubDir\Nested\Inner.txt.</summary>
internal sealed class CasingVirtualFileSystem(string rootFolder) : ProjectedFileSystemBase(rootFolder)
{
    protected override ValueTask<IEnumerable<ProjectedFileSystemEntry>> GetEntriesAsync(string path)
    {
        IEnumerable<ProjectedFileSystemEntry> entries = [];
        if (AreFileNamesEqual(path, ""))
        {
            entries = [ProjectedFileSystemEntry.File("ReadMe.txt", 7), ProjectedFileSystemEntry.Directory("SubDir")];
        }
        else if (AreFileNamesEqual(path, "SubDir"))
        {
            entries = [ProjectedFileSystemEntry.Directory("Nested")];
        }
        else if (AreFileNamesEqual(path, @"SubDir\Nested"))
        {
            entries = [ProjectedFileSystemEntry.File("Inner.txt", 7)];
        }

        return ValueTask.FromResult(entries);
    }

    protected override ValueTask<Stream?> OpenReadAsync(string path) => ValueTask.FromResult<Stream?>(new MemoryStream("content"u8.ToArray()));
}
