---
title: RAR archives
description: Read RAR5 and RAR 2.9/4.x archives, with their volumes, their encryption and their links.
---

## Read an archive

[RarArchive](cref:Meziantou.Framework.Compression.RarArchive) opens a RAR archive from a seekable stream:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/RarArchiveTests.cs;region=RarArchive_Read;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = File.OpenRead(path);
using var archive = new RarArchive(stream);
Assert.Equal(RarFormatVersion.Rar5, archive.FormatVersion);
Assert.True(archive.IsSolid);
foreach (var entry in archive.Entries)
{
    using var content = entry.Open();
    using var buffer = new MemoryStream();
    content.CopyTo(buffer);
    Assert.Equal(entry.Length, buffer.Length);
}
```
<!-- endref -->

[RarFile.ExtractToDirectory](cref:Meziantou.Framework.Compression.RarFile.ExtractToDirectory) extracts an archive file:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/RarFileTests.cs;region=RarFile_ExtractToDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
RarFile.ExtractToDirectory(archivePath, destination, overwriteFiles: true);
Assert.True(File.Exists(Path.Combine(destination, "sub/dir1/file1.txt")));
```
<!-- endref -->

- A self-extracting archive (an executable followed by the archive) is read as an archive.
- Entries are files, directories, symbolic links ([LinkTarget](cref:Meziantou.Framework.Compression.ArchiveEntry.LinkTarget)), hard links and file copies ([HardLinkTarget](cref:Meziantou.Framework.Compression.ArchiveEntry.HardLinkTarget)). The old versions of a file that RAR keeps with `-ver` are named `name;1`, `name;2`, ...
- The entries of a solid archive are compressed together: read them in the order of the archive, as `ExtractToDirectory` does. When an entry is corrupted, the next entries of the same solid stream cannot be read either.
- The target of a symbolic link of RAR 4 is the content of its entry, limited to 64 KiB.

## Forward-only and asynchronous reading

[ArchiveReader.Create](cref:Meziantou.Framework.Compression.ArchiveReader.Create) reads the entries one after the other from a stream that does not need to be seekable. [ArchiveReader.MoveToNextEntryAsync](cref:Meziantou.Framework.Compression.ArchiveReader.MoveToNextEntryAsync) and the asynchronous methods of the content streams read the stream asynchronously. When `MoveToNextEntryAsync` is canceled, the position in the archive is unknown, and the reader cannot be used anymore.

The constructor of `RarArchive` reads all the headers synchronously. [RarArchive.CreateAsync](cref:Meziantou.Framework.Compression.RarArchive.CreateAsync) and [RarFile.OpenReadAsync](cref:Meziantou.Framework.Compression.RarFile.OpenReadAsync) read them asynchronously, and the `OpenAsync` method of the entries reads the content asynchronously:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/RarArchiveTests.cs;region=RarArchive_CreateAsync;format=md-fenced-code-block;dedent=true -->
```csharp
// The stream may refuse synchronous reads
await using var archive = await RarArchive.CreateAsync(stream, cancellationToken: cancellationToken);
foreach (var entry in archive.Entries)
{
    await using var content = await entry.OpenAsync(cancellationToken);
    using var buffer = new MemoryStream();
    await content.CopyToAsync(buffer, cancellationToken);
    Assert.Equal(entry.Length, buffer.Length);
}
```
<!-- endref -->

## Multi-volume archives

[RarFile.OpenRead](cref:Meziantou.Framework.Compression.RarFile.OpenRead) finds the other volumes next to the first one:

| First volume | Next volumes |
| --- | --- |
| `name.part1.rar` | `name.part2.rar`, `name.part3.rar`, ... |
| `name.part1.exe` (self-extracting archive) | `name.part2.rar`, `name.part3.rar`, ... |
| `vol01.rar` | `vol02.rar`, `vol03.rar`, ... |
| `name.rar` | `name.r00`, `name.r01`, ... |

The archive tells which of the two schemes, a number in the name or in the extension, its volumes follow. For other names, or when the archive is not a file, set [ArchiveReaderOptions.VolumeResolver](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.VolumeResolver).

Open an archive from its first volume. An incomplete archive can be opened to read the entries that are in its volumes:

- [IsFirstVolume](cref:Meziantou.Framework.Compression.RarArchive.IsFirstVolume) is `false` when the archive is opened from another volume. The entries that start in the previous volumes are not in `Entries`.
- [IsNextVolumeMissing](cref:Meziantou.Framework.Compression.RarArchive.IsNextVolumeMissing) is `true` when the archive continues in a volume that is not found.

In both cases, `ExtractToDirectory` throws an `InvalidDataException` before it writes a file. The forward-only reader throws an `InvalidDataException` when it reaches a missing volume. The volumes of RAR 2.x do not store whether another volume follows, unless an entry is split between them.

## Truncated archives

The record that marks the end of a RAR archive is optional: the library, like other tools, accepts an archive without it. An archive cut between two entries, or in the additional data that can follow an entry (comments, NTFS streams, ...), is therefore read without an error, and the next entries are missing. A cut inside a header throws an `InvalidDataException`.

A cut inside the content of an entry throws an `InvalidDataException` when the forward-only reader moves past the entry, or when the content is read. Opening the archive with [RarArchive](cref:Meziantou.Framework.Compression.RarArchive) does not check that the content is there: `Entries` ends with the entry that is cut, and reading its content throws.

When an archive must be complete, compare its length or its hash with the ones its source gives.

## Encrypted archives

Give the password with [ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password):

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/RarArchiveTests.cs;region=RarArchive_Password;format=md-fenced-code-block;dedent=true -->
```csharp
using var archive = RarFile.OpenRead(path, new ArchiveReaderOptions { Password = "password" });
foreach (var entry in archive.Entries)
{
    Assert.True(entry.IsEncrypted);
    using var reader = new StreamReader(entry.Open());
    var content = reader.ReadToEnd();
    Assert.HasCount((int)entry.Length, content);
}
```
<!-- endref -->

A wrong password throws an [ArchivePasswordException](cref:Meziantou.Framework.Compression.ArchivePasswordException):

- when the archive is opened, if its headers are encrypted;
- when an entry is opened, for a RAR5 archive that stores a password check, as RAR does;
- while the content of an entry is read, or at its end from its CRC, for a RAR 4 archive, which cannot check the password. A corrupted entry cannot be told from a wrong password, so it throws the same exception. The entries of a solid archive that follow the first encrypted one depend on it, so they throw this exception too.

Once the password is known to be right, a corrupted header throws an `InvalidDataException`.

## Limits

- [ArchiveReaderOptions.MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxEntryCount) limits the number of entries, and [MaxKeyDerivationIterations](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxKeyDerivationIterations) limits the time spent to derive the keys of an encrypted archive: see [Untrusted archives](07-Security.md).
- Creating RAR archives is not supported: the RAR compression format is proprietary.
- The archives of RAR 1.5 and the encryption of RAR 2.0 throw a `NotSupportedException`, as the RAR 2.9 archives whose filters are not one of the standard filters of WinRAR.
- The dictionary of a RAR5 entry can have up to 4 GiB, and more with the RAR 7 compression. Decoding an entry needs a window of the size of its dictionary, or of its content when it is smaller. When that is more than [ArchiveReaderOptions.MaxMemoryUsage](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxMemoryUsage) (2 GiB by default), opening the entry throws an `InvalidDataException`: increase the limit to read it.
- The data that ask for much more work than their size are rejected: more than 8 filters on the same block (RAR5 archives never have several ones), more than 8,192 filters that wait for their data, or more than 100 PPMd models in a row that decode nothing.
- The NTFS streams, the access lists and the recovery records are ignored.
