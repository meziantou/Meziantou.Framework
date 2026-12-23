using Meziantou.Framework.Compression;
using Meziantou.Framework.FileConversionTool.Archives;

namespace Meziantou.Framework.FileConversionTool.Outputs;

/// <summary>Converts an archive to another archive format: its entries are copied with their names, their times and their permissions.</summary>
internal static class ArchiveOutputWriter
{
    public static void Write(FullPath outputPath, FullPath inputPath, FileFormat outputFormat, ConversionSettings settings, TextWriter error, CancellationToken cancellationToken)
    {
        using var archive = ArchiveFiles.Open(inputPath, settings);
        ArchiveFiles.WriteAtomically(outputPath, stream =>
        {
            using var writer = ArchiveWriter.Create(stream, outputFormat.ArchiveType, settings, storeByDefault: false);
            Copy(archive, writer, message => error.WriteLine($"{inputPath}: {message}"), cancellationToken);
        }, cancellationToken);
    }

    /// <summary>Copies the entries of an archive, in order, and returns the number of entries written. The links the output format cannot store are reported and skipped.</summary>
    public static int Copy(Archive archive, ArchiveWriter writer, Action<string> warn, CancellationToken cancellationToken)
    {
        var count = 0;
        foreach (var entry in archive.Entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var name = entry.FullName.TrimEnd('/');
            if (name.Length is 0)
                continue;

            if (entry.IsDirectory)
            {
                writer.AddDirectory(name, entry.LastWriteTime, entry.UnixFileMode);
            }
            else if (entry.LinkTarget is { } linkTarget)
            {
                if (!writer.AddSymbolicLink(name, linkTarget, entry.LastWriteTime))
                {
                    warn($"The symbolic link '{name}' is skipped: the output format cannot store links");
                    continue;
                }
            }
            else if (entry.HardLinkTarget is { } hardLinkTarget)
            {
                if (!writer.AddHardLink(name, hardLinkTarget, entry.LastWriteTime))
                {
                    // The content of the file the link points to is copied
                    var target = archive.GetEntry(hardLinkTarget);
                    if (target is null || target.IsDirectory || target.LinkTarget is not null || target.HardLinkTarget is not null)
                    {
                        warn($"The hard link '{name}' is skipped: the output format cannot store links");
                        continue;
                    }

                    AddFile(name, target, entry);
                }
            }
            else
            {
                AddFile(name, entry, entry);
            }

            count++;
        }

        return count;

        void AddFile(string name, ArchiveEntry source, ArchiveEntry entry)
        {
            try
            {
                using var content = source.Open();
                writer.AddFile(name, content, entry.LastWriteTime, entry.UnixFileMode, cancellationToken);
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException && !ex.Message.Contains(name, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"{name}: {ex.Message}", ex);
            }
        }
    }
}
