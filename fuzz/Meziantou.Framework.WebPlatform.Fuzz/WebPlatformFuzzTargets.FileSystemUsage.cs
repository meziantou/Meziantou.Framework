using System.Globalization;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

public static partial class WebPlatformFuzzTargets
{
    private const string FileSystemUsageOrigin = "https://example.com";

    private static string[] FileSystemUsageTokens => ["f ", "d ", "w ", "s ", "r ", "m ", "/", "\n", "a", "a/b", " 100"];

    /// <summary>
    /// Runs one operation per line on the in-memory file system: <c>f path</c> creates a file, <c>d path</c> a directory,
    /// <c>r path</c> removes an entry, <c>m path path</c> moves one, <c>w path</c> replaces the content of a file by its path and
    /// <c>s path size</c> sets the size of a file. After each one, the usage is the sum of the names and of the contents of
    /// the entries, and of a constant for each entry.
    /// </summary>
    [FuzzTarget("webplatform-file-system-usage")]
    [FuzzSeedSource(nameof(GetFileSystemUsageSeeds))]
    [FuzzDictionary(nameof(FileSystemUsageTokens))]
    public static void FileSystemUsage(string input)
    {
        var backend = new InMemoryFileSystemBackend();
        foreach (var line in input.Split('\n').Take(64))
        {
            var parts = line.Split(' ', 3);
            if (parts.Length < 2)
                continue;

            var path = parts[1].Split('/');
            var isFile = backend.GetEntryKind(FileSystemUsageOrigin, path) == FileSystemHandleKind.File;
            switch (parts[0])
            {
                case "f":
                    backend.CreateEntry(FileSystemUsageOrigin, path, FileSystemHandleKind.File, modificationTime: 0);
                    break;
                case "d":
                    backend.CreateEntry(FileSystemUsageOrigin, path, FileSystemHandleKind.Directory, modificationTime: 0);
                    break;
                case "r":
                    backend.RemoveEntry(FileSystemUsageOrigin, path);
                    break;
                case "m" when parts.Length == 3:
                    if (!backend.MoveFile(FileSystemUsageOrigin, path, parts[2].Split('/')))
                    {
                        backend.MoveDirectory(FileSystemUsageOrigin, path, parts[2].Split('/'));
                    }

                    break;
                case "w" when isFile:
                    backend.ReplaceFileContent(FileSystemUsageOrigin, path, Encoding.UTF8.GetBytes(parts[1]), modificationTime: 0);
                    break;
                case "s" when isFile && parts.Length == 3 && byte.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var size):
                    backend.SetFileSize(FileSystemUsageOrigin, path, size, modificationTime: 0);
                    break;
            }

            FuzzAssert.Equal(GetExpectedUsage([]), backend.GetUsage(FileSystemUsageOrigin), $"The usage is not the one of the entries after {FuzzAssert.Format(line)}");
        }

        long GetExpectedUsage(string[] directory)
        {
            const int EntryOverhead = 64;
            long usage = 0;
            foreach (var entry in backend.GetEntries(FileSystemUsageOrigin, directory) ?? [])
            {
                string[] path = [.. directory, entry.Name];
                usage += EntryOverhead + (entry.Name.Length * sizeof(char));
                usage += entry.Kind == FileSystemHandleKind.Directory ? GetExpectedUsage(path) : backend.GetFileInfo(FileSystemUsageOrigin, path)!.Value.Size;
            }

            return usage;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetFileSystemUsageSeeds()
    {
        string[] values =
        [
            "f a\nw a\ns a 100\ns a 2\nr a",
            "d dir\nf dir/file\nw dir/file\nm dir renamed-directory\nr renamed-directory",
            "f short\nf a-longer-name\nw short\nw a-longer-name\nm short a-longer-name\nm a-longer-name a-longer-name",
            "d a\nd a/b\nf a/b/c\nm a a/b\nm a/b/c d\nm a/b d\nr a",
            "d a\nf b\nm b a\nm a b\nr b\nr a",
        ];
        for (var i = 0; i < values.Length; i++)
        {
            yield return ("file-system-usage-" + i.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(values[i]));
        }
    }
}
