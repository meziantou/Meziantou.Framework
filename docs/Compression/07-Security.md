---
title: Untrusted archives
description: What the library does to extract an archive safely, and the limits to set when the archives come from untrusted sources.
---

## Paths outside of the destination directory

`ExtractToDirectory` throws an `IOException`, before writing the entry, when an entry would be written outside of the destination directory:

- its path is rooted, or goes up with `..` (the "zip slip" attack);
- it is a symbolic link whose target is absolute or outside of the directory;
- it is a symbolic link whose target goes up with `..` after a link, a file, or a path that does not exist yet: on disk, `..` goes up from the target of the link, so a link `b` to `.` followed by a link `c` to `b/..` would point to the parent of the directory;
- it is a hard link to a file outside of the directory;
- it would be written through a link, such as a link the archive created before it to a directory.

A link that already exists where a file is extracted is replaced by the file, so that the file is not written to the target of the link. The time and the permissions of a directory of the archive are not set through an existing link either.

On Windows, the characters that a file name cannot contain (`< > : " | ? *` and the control characters) are replaced with `_`. The entry `file.txt:stream` is then extracted to `file.txt_stream`, and not to an alternate data stream of `file.txt`.

A path of more than 32,767 characters, which no operating system supports, throws a `PathTooLongException`, which is an `IOException`. The limit of the system is often lower, and throws the same exception.

## Nested directories

An entry creates the directories of its path, so an archive of a few kilobytes can ask for thousands of nested directories. Windows creates them, but many applications cannot open or delete such a tree: `Directory.Delete(path, recursive: true)` calls itself for each level, and a tree of 16,000 levels overflows its stack, which ends the process.

The extraction accepts at most 1,000 nested directories for an entry. An entry that has more throws an `InvalidDataException`, before any of its directories is created. This applies to all the formats, and to the methods that have no options, such as [WriteEntryToDirectory](cref:Meziantou.Framework.Compression.ArchiveReader.WriteEntryToDirectory). Set [MaxDirectoryDepth](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxDirectoryDepth) to change the limit:

- the levels are counted from the destination directory, once the `.` and `..` segments are resolved: `a/b/file.txt` and `./a/c/../b/file.txt` have 2 levels;
- the directory of a directory entry is counted: `a/b/` has 2 levels;
- `0` accepts only the entries at the root of the destination directory.

The operating system can refuse a path below this limit, with a `PathTooLongException`: a path has at most about 1,000 bytes on macOS, and 4,000 bytes on Linux.

[MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxEntryCount) counts the entries, and not the directories that the path of an entry creates.

## Links

- The symbolic links whose target is inside the directory are created. On Windows, the kind of a link, to a file or to a directory, is the one of its target, even when the target comes after the link in the archive.
- The hard links are created as hard links to the file that was extracted for their target, so they do not use more space on the disk. The content is copied instead when the file system does not support hard links, and when the target is a file that existed before the extraction, so that changing the extracted file does not change yours. With [ArchiveReader.WriteEntryToDirectory](cref:Meziantou.Framework.Compression.ArchiveReader.WriteEntryToDirectory), which extracts one entry at a time, the hard links are always copies.
- The file copies of RAR are always copies.

## Mark of the Web

On Windows, a downloaded file has a [Mark of the Web](../Win32/10-MarkOfTheWeb.md), which makes Windows warn the user before opening the file, and Office block its macros. The library does not copy the mark of an archive to the files it extracts: they look like files created on the computer, even when the archive was downloaded.

When users open the extracted files, mark them yourself with the `Meziantou.Framework.Win32.MarkOfTheWeb` package: read the zone of the archive with [GetFileZoneIdentifier](cref:Meziantou.Framework.Win32.MarkOfTheWeb.GetFileZoneIdentifier), then call [SetFileZone](cref:Meziantou.Framework.Win32.MarkOfTheWeb.SetFileZone) on each extracted file, before you make the files available. An archive that your application downloads has no mark, unless your application adds it: use [UrlZone.Internet](cref:Meziantou.Framework.Win32.UrlZone.Internet) for its files.

## Failed extractions and permissions

The content of an entry is written to a temporary file of the same directory, which gets the name of the entry once the content is verified. When an entry is corrupted, or when the extraction is cancelled, an existing file keeps its content, and neither the temporary file nor a partial file is left. The entries that were extracted before the error stay on the disk.

With `overwriteFiles`, the new file takes the place of the existing one:

- on Unix, a read-only file is replaced, and the other hard links to the existing file keep the previous content; on Windows, replacing a read-only file throws an `UnauthorizedAccessException`;
- the directory must be writable, including for [ExtractToFile](cref:Meziantou.Framework.Compression.ArchiveEntry.ExtractToFile). When the path given to `ExtractToFile` is a link, the target of the link is replaced, and not the link.

On Unix, the permissions of the files and of the directories are restored when the archive stores them, except the setuid, setgid and sticky bits. A file is readable only by its owner until its content is complete, and the permissions of the directories are set at the end of the extraction, so a read-only directory can be extracted. The time and the permissions of the destination directory itself are not changed.

When you extract the entries yourself with [ExtractToFile](cref:Meziantou.Framework.Compression.ArchiveEntry.ExtractToFile), check the path you build from [FullName](cref:Meziantou.Framework.Compression.ArchiveEntry.FullName): it comes from the archive.

## Memory

The size of the dictionary of LZMA, the model of PPMd and the windows of RAR and Zstandard come from the archive, and can be large. [ArchiveReaderOptions.MaxMemoryUsage](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxMemoryUsage) limits what a decoder allocates (2 GiB by default): an archive that needs more throws an `InvalidDataException`. The LZ windows grow with the data they produce, so a small archive that declares a large dictionary allocates little. While a window grows, the limit includes the window it replaces: when the limit is close to the size of the dictionary, the whole window is allocated at once.

The streams that decompress XZ, LZMA and lzip data have the same limit, 2 GiB by default: set `MaxMemoryUsage` of [XzDecompressionOptions](cref:Meziantou.Framework.Compression.XzDecompressionOptions.MaxMemoryUsage), [LzmaDecompressionOptions](cref:Meziantou.Framework.Compression.LzmaDecompressionOptions.MaxMemoryUsage) or [LZipDecompressionOptions](cref:Meziantou.Framework.Compression.LZipDecompressionOptions.MaxMemoryUsage) to a smaller value for untrusted data. With several threads, the limit of XZ applies to the total of the blocks in memory.

In a 7z archive, the limit applies to:

- all the decoders of a solid block together: the block can chain several ones, each with its own dictionary. The buffers whose size does not depend on the archive are not counted below 8 MiB. The size of the window of Zstandard is known only when the content is read, so it is checked at that time and not when the entry is opened;
- all the threads together, when the archive is extracted on several threads;
- the headers, and the objects created for the entries: a few hundred bytes for each entry, while a file of 1 MB can declare millions of entries. The limit applies before the sizes and the checksums of the entries are read. [MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxEntryCount) also limits their number.

Each entry of a 7z archive that is open at the same time as another one has its own decoders, so the limit applies to each of them.

The limit also applies to the data that are decompressed to detect the format of an archive, and to the maps of the sparse files of a tar archive.

A ZPAQ archive contains the programs that decompress it, and the size of their memory. The limit applies to the memory of a block and to the list of the entries. A program that runs for too long throws an `InvalidDataException`, because it could never end. A block of the level 5 of zpaq needs about 850 MB: a lower limit rejects it.

## Size of the content

An entry can decompress to much more than its compressed size. [Length](cref:Meziantou.Framework.Compression.ArchiveEntry.Length) is the size the archive declares, and the content stream stops there and checks it. The size is not always known before the content is read, so set limits with [ArchiveExtractionOptions](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions) to extract an archive from an untrusted source:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs;region=ArchiveExtractionOptions_Limits;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ArchiveExtractionOptions
{
    OverwriteFiles = true,

    // An archive that has more entries, more content, or more nested directories, throws an InvalidDataException
    MaxEntryCount = 10_000,
    MaxTotalSize = 1024 * 1024 * 1024,
    MaxDirectoryDepth = 100,

    // Extracts the text files only
    EntryPathSelector = entry => entry.FullName.EndsWith(".txt", StringComparison.Ordinal) ? entry.FullName : null,
};

ArchiveFile.ExtractToDirectory(path, destination, options);
```
<!-- endref -->

- [MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxEntryCount) limits the number of files, directories and links to extract.
- [MaxTotalSize](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxTotalSize) limits the number of bytes written for all the entries. The bytes are counted while they are written, so the sizes that the archive declares are not trusted. The content copied for a hard link is counted; a hard link that is created is not.
- [MaxDirectoryDepth](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxDirectoryDepth) limits the nested directories of each entry, 1,000 by default: see [Nested directories](#nested-directories).
- [EntryPathSelector](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.EntryPathSelector) filters and renames the entries. The path it returns is checked as the names of the archive are, so it cannot leave the destination directory. A hard link whose target is skipped throws an `IOException`, and the target of a symbolic link is not renamed.

An archive that exceeds a limit throws an `InvalidDataException`. The entries extracted before stay on the disk: extract an untrusted archive to a new directory, and delete the directory when the extraction fails. The number of entries and the size have no limit by default.

The coders of a 7z solid block can be chained, and an inner coder could decode gigabytes of data for an entry of 1 byte. The library rejects a block whose inner coders decode much more than the size of its content.

[ArchiveReaderOptions](cref:Meziantou.Framework.Compression.ArchiveReaderOptions) has limits that apply while an archive is read. An archive that exceeds one of them throws an `InvalidDataException`:

- [MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxEntryCount) limits the number of entries of an archive opened for random access, and the number of entries that an [ArchiveReader](cref:Meziantou.Framework.Compression.ArchiveReader) returns;
- [MaxTemporaryFileSize](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxTemporaryFileSize) limits the temporary file that a compressed tar archive is decompressed to when it is opened for random access.

A sparse file of a tar archive can declare a large length with little data: the holes are read as zeros.

## Passwords

The key derivation of 7z and RAR5 is slow on purpose, and its number of iterations comes from the archive. The library rejects the archives that ask for more than 2<sup>24</sup> iterations, so that a malicious archive cannot make the derivation run for hours.

An archive can also ask for many derivations, one for each salt. [ArchiveReaderOptions.MaxKeyDerivationIterations](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxKeyDerivationIterations) limits the iterations of all the derivations of an archive. The keys of a 7z archive are kept, so each one is counted once, and a solid block that uses several keys is rejected. The default, 2<sup>30</sup>, is about 20 seconds of computation. 7-Zip uses a single key of 2<sup>19</sup> iterations for a whole archive: set a lower limit when a server opens the archives.

A RAR archive can have a salt per entry. The default limit allows 32,768 different salts with the 2<sup>15</sup> iterations that RAR5 uses, which take a few minutes: lower it for the archives from untrusted sources. A derivation of RAR 4, whose number of iterations is fixed, also counts for 2<sup>15</sup> iterations. The entries that share a salt share a derivation.

The number of iterations of a ZPAQ archive is fixed. Its encryption is not authenticated: a password does not prove that nobody changed the archive. The hashes of the content, SHA-1, detect errors, not changes that are made on purpose. An update that follows an interrupted one encrypts other data at the same position with the same key: someone who has a copy of both files can compare these data.

The deduplication of ZPAQ relies on SHA-1 too, as the format requires. Two different contents can be made with the same hash: when an archive contains files from several untrusted users, one of them could make a file of another one restore with the wrong content.

A wrong password throws an [ArchivePasswordException](cref:Meziantou.Framework.Compression.ArchivePasswordException). The 7z format cannot tell a wrong password from corrupted data, so corrupted encrypted content also throws this exception. An archive that exceeds a limit throws an `InvalidDataException`, even with a password.
