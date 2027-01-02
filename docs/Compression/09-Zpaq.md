---
title: ZPAQ archives
description: Read, create and update the ZPAQ archives of the zpaq backup tool, and read the previous versions of their files.
---

ZPAQ is the format of the incremental backups of the [zpaq](https://mattmahoney.net/dc/zpaq.html) tool. An update of an archive adds a version and keeps the previous ones, and the content that the archive already has is not stored again.

## Read an archive

[ZpaqFile.OpenRead](cref:Meziantou.Framework.Compression.ZpaqFile.OpenRead) opens an archive file, and [ZpaqArchive](cref:Meziantou.Framework.Compression.ZpaqArchive) opens a seekable stream. [Entries](cref:Meziantou.Framework.Compression.ZpaqArchive.Entries) has the files and the directories of the latest version:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZpaqArchiveTests.cs;region=ZpaqArchive_Versions;format=md-fenced-code-block;dedent=true -->
```csharp
// The entries are the ones of the latest version
using (var archive = ZpaqFile.OpenRead(archivePath))
{
    Assert.HasCount(3, archive.Versions);
    Assert.Null(archive.GetEntry("b.txt"));
}

// Read the archive as it was at its first version
using (var archive = ZpaqFile.OpenRead(archivePath, zpaqOptions: new ZpaqReaderOptions { Version = 1 }))
{
    using var reader = new StreamReader(archive.GetEntry("b.txt")!.Open());
    Assert.Equal("deleted later", reader.ReadToEnd());
}
```
<!-- endref -->

[ZpaqReaderOptions](cref:Meziantou.Framework.Compression.ZpaqReaderOptions) chooses another version, from its number or from a date. [Versions](cref:Meziantou.Framework.Compression.ZpaqArchive.Versions) lists all of them, and [Version](cref:Meziantou.Framework.Compression.ZpaqArchive.Version) is the one that is read.

- Every compression level of zpaq is supported, and the archives that use their own compression method: an archive contains the programs that decompress it. The levels 4 and 5 are slow to read, as they are to write.
- The entries are sorted by the position of their content. Reading them in this order decodes each block once.
- [ExtractToDirectory](cref:Meziantou.Framework.Compression.ZpaqFile.ExtractToDirectory) extracts a version to a directory. Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxDegreeOfParallelism) to decode the next blocks on other threads while the files are written. The blocks that do not fit in half of [MaxMemoryUsage](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxMemoryUsage), such as two blocks of the level 5 with the default value, are decoded one after the other.
- When an update was interrupted, its version is ignored: the archive is read as it was before. zpaq does the same.
- The archives without versions, which zpaq calls streaming archives, are also read. Their files have no date. The length of an entry is -1 when the archive does not store it.
- An index, which zpaq creates with `-index`, lists the files without their content. [IsIndex](cref:Meziantou.Framework.Compression.ZpaqArchive.IsIndex) tells whether an archive is one. Opening one of its files throws an `InvalidDataException`.

## Create and update an archive

[ZpaqFile.Open](cref:Meziantou.Framework.Compression.ZpaqFile.Open) creates an archive, or adds a version to an existing one:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZpaqArchiveWritingTests.cs;region=ZpaqArchive_Update;format=md-fenced-code-block;dedent=true -->
```csharp
// The first version
using (var archive = ZpaqFile.Open(archivePath, ZpaqArchiveMode.Create))
{
    using var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open());
    writer.Write("first");
}

// The second version: the first one stays readable
using (var archive = ZpaqFile.Open(archivePath, ZpaqArchiveMode.Update))
{
    using var writer = new StreamWriter(archive.CreateEntry("notes.txt").Open());
    writer.Write("second");
}

using (var archive = ZpaqFile.OpenRead(archivePath))
{
    Assert.HasCount(2, archive.Versions);
    using var reader = new StreamReader(archive.GetEntry("notes.txt")!.Open());
    Assert.Equal("second", reader.ReadToEnd());
}
```
<!-- endref -->

- An update writes at the end of the archive, and never copies it: the time and the disk space that it needs depend on what changed. Closing the archive completes the version. When the update is interrupted or [aborted](cref:Meziantou.Framework.Compression.ZpaqArchive.Abort), the previous versions do not change.
- The content is split into fragments of about 64 KB, and a fragment that the archive already has is not written again. This includes the archives that zpaq created: the fragments are the same.
- A version has one entry for each name: [CreateEntry](cref:Meziantou.Framework.Compression.ZpaqArchive.CreateEntry) replaces the entry of the same name.
- [Delete](cref:Meziantou.Framework.Compression.ZpaqArchiveEntry.Delete) removes an entry from the new version only. The previous versions still have it, and **its content stays in the archive**: to remove it, create another archive.
- The new entries can be read once the archive is closed.
- The streaming archives, the indexes and the multi-part archives cannot be updated.

### Directories

[CreateFromDirectory](cref:Meziantou.Framework.Compression.ZpaqFile.CreateFromDirectory) archives a directory. [UpdateFromDirectory](cref:Meziantou.Framework.Compression.ZpaqFile.UpdateFromDirectory) adds a version that has the current files of the directory: it only reads the files whose date or length changed, and it deletes the entries of the files that do not exist anymore. It adds no version when nothing changed.

The format does not store links: the content of a link to a file is the one of its target, and the links to directories are ignored. The dates have a precision of a second. An entry has either the Windows attributes or the Unix permissions of its file.

### Compression level

[ZpaqCompressionOptions.Level](cref:Meziantou.Framework.Compression.ZpaqCompressionOptions.Level) goes from 0 to 5, as the `-m` switch of zpaq. The default is 1, which fits most backups:

| Level | Compression | Reading |
| --- | --- | --- |
| 0 | None: the content is only deduplicated | Fast |
| 1, 2 | LZ77 | Fast |
| 3 | LZ77 or BWT, with a small context model | Slow |
| 4 | LZ77, BWT or a context model | Very slow |
| 5 | A large context model, which needs about 850 MB of memory for a large block, also to read it | Very slow |

[MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.ZpaqCompressionOptions.MaxDegreeOfParallelism) compresses several blocks at the same time. The archive does not depend on the number of threads. To create the same archive twice, also set [VersionDate](cref:Meziantou.Framework.Compression.ZpaqCompressionOptions.VersionDate).

## Absolute paths

zpaq stores the paths as they are on its command line, so a backup often has absolute paths, such as `/home/user/file.txt` or `C:/Users/file.txt`. `ExtractToDirectory` rejects these paths. Use [EntryPathSelector](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.EntryPathSelector) to make them relative to the destination directory:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZpaqArchiveTests.cs;region=ZpaqArchive_AbsolutePaths;format=md-fenced-code-block;dedent=true -->
```csharp
// The zpaq tool stores the paths as they are on its command line
archive.ExtractToDirectory(directory, new ArchiveExtractionOptions
{
    EntryPathSelector = entry => entry.FullName.TrimStart('/'),
});
```
<!-- endref -->

## Multi-part archives

Each version of an archive can be in its own file. As in zpaq, `?` in the path stands for the digits of the number of the part: `ZpaqFile.OpenRead("backup???.zpaq")` opens `backup001.zpaq`, `backup002.zpaq`, and so on, as one archive. Set [VolumeResolver](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.VolumeResolver) to get the parts from another place.

## Encrypted archives

Set [ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password) to open an encrypted archive. The whole archive is encrypted with AES-256, the names included. A wrong password throws an [ArchivePasswordException](cref:Meziantou.Framework.Compression.ArchivePasswordException).

Set [ZpaqCompressionOptions.Password](cref:Meziantou.Framework.Compression.ZpaqCompressionOptions.Password) to create an encrypted archive. An update needs the password of the archive, and cannot add, change or remove it.

An encrypted archive has no signature, so [ArchiveFile](cref:Meziantou.Framework.Compression.ArchiveFile) cannot detect its format: open it with `ZpaqFile` or `ZpaqArchive`. The encryption is not supported on the browser.
