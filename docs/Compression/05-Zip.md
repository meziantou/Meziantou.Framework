---
title: Zip archives
description: Read, create and update zip archives with the methods and the encryptions System.IO.Compression does not support, BZip2, LZMA, PPMd, XZ, Zstandard, WinZip AES and ZipCrypto.
---

The library has its own [ZipArchive](cref:Meziantou.Framework.Compression.ZipArchive), [ZipArchiveEntry](cref:Meziantou.Framework.Compression.ZipArchiveEntry) and [ZipFile](cref:Meziantou.Framework.Compression.ZipFile), with the API of `System.IO.Compression`: it reads and writes the archives that 7-Zip, WinZip and the old PKZIP write with other methods, and the encrypted ones, on every version of .NET the library supports. The types have the names of the ones of `System.IO.Compression`: in a file that imports both namespaces, qualify them or use an alias. The modes are the values of `System.IO.Compression.ZipArchiveMode`.

## Read an archive

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveTests.cs;region=ZipArchive_Read;format=md-fenced-code-block;dedent=true -->
```csharp
// A zip archive written by System.IO.Compression.ZipArchive
using var stream = new MemoryStream();
using (var writer = new System.IO.Compression.ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
{
    using var entryStream = writer.CreateEntry("docs/readme.txt").Open();
    entryStream.Write("Hello, world!"u8);
}

stream.Position = 0;
using var archive = new ZipArchive(stream);
Assert.HasCount(1, archive.Entries);

var entry = archive.GetEntry("docs/readme.txt")!;
Assert.Equal(ZipCompressionMethod.Deflate, entry.CompressionMethod);
Assert.Equal(13L, entry.Length);

// The stream checks the length and the CRC-32 of the content
using var reader = new StreamReader(entry.Open());
Assert.Equal("Hello, world!", reader.ReadToEnd());
```
<!-- endref -->

- Methods: Stored, Deflate, Deflate64, BZip2, LZMA, PPMd, XZ, Zstandard, Shrink, Reduce and Implode. The method of an entry is [CompressionMethod](cref:Meziantou.Framework.Compression.ZipArchiveEntry.CompressionMethod).
- Zip64 archives, and the archives that follow an executable (self-extracting archives). The zip64 records are read when the archive has them. The bytes before the end of central directory record can also look like a zip64 locator when the last comment or extra field of the central directory ends with them: the archive is then read from the end record, as long as none of its values needs the zip64 record. When these bytes are complete zip64 records that describe other entries than the end record, the tools do not read the same entries, and opening the archive throws an `InvalidDataException`.
- The stream of an entry throws an [InvalidDataException](cref:System.IO.InvalidDataException) when the content does not have the length or the CRC-32 of the archive. The Deflate and Deflate64 data must also end with the content: data that go on after the length of the entry are an error, whatever the stream they are read from.
- [ZipFile.OpenRead](cref:Meziantou.Framework.Compression.ZipFile.OpenRead) finds the volumes of a split archive: `name.z01`, `name.z02`, ..., `name.zip` (Info-ZIP, WinZip), or `name.zip.001`, `name.zip.002`, ... (7-Zip). The number of volumes is not limited: `name.z99` is followed by `name.z100`, and `name.zip.999` by `name.zip.1000`.
- PKZIP 1.01 and 1.02 wrote some Implode data with another minimum length of the copies, and the archive does not say so. An entry that does not have its length when it is decoded as the specification says, and has it with the rule of these versions, is decoded with their rule. This applies to the entries of up to 16 MiB of compressed data.
- The names are UTF-8 when the archive says so, or decoded with [ArchiveReaderOptions.EntryNameEncoding](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.EntryNameEncoding), by default with code page 437, the encoding of the old zip tools.

## Encrypted archives

[ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password) decrypts the entries encrypted with WinZip AES (128, 192 or 256 bits) or with the traditional PKWARE encryption (ZipCrypto). The method of an entry is [EncryptionMethod](cref:Meziantou.Framework.Compression.ZipArchiveEntry.EncryptionMethod):

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveTests.cs;region=ZipArchive_ReadPassword;format=md-fenced-code-block;dedent=true -->
```csharp
// An archive created by 7-Zip: 7zz a -tzip -mem=AES256 -ppassword aes256.zip ...
var path = Path.Combine(AppContext.BaseDirectory, "TestData", "Zip", "aes256.zip");
using var archive = ZipFile.OpenRead(path, new ArchiveReaderOptions { Password = "password" });

var entry = archive.GetEntry("hello.txt")!;
Assert.True(entry.IsEncrypted);
Assert.Equal(ZipEncryption.Aes256, entry.EncryptionMethod);

using var reader = new StreamReader(entry.Open());
Assert.Equal("Hello, world!\n", reader.ReadToEnd());
```
<!-- endref -->

The password is encoded in UTF-8. The tools that write ZipCrypto entries often use the code page of the system instead: set [ArchiveReaderOptions.ZipCryptoPasswordEncoding](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.ZipCryptoPasswordEncoding) to read a ZipCrypto entry whose password is not ASCII. The password of the AES entries is always encoded in UTF-8.

The PKWARE strong encryption and the encryption of the central directory throw a `NotSupportedException`.

## Invalid and untrusted archives

- An archive whose entries overlap throws an `InvalidDataException` when it is opened, or when the content of an entry is opened if only its local header shows it. Such an archive, where several records of the central directory give the same data, can decompress to much more than its size (a zip bomb). The data before the archive, after it and between its entries are ignored.
- [ArchiveReaderOptions.MaxEntryCount](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxEntryCount) limits the number of entries. It is checked before the entries are created; the forward-only reader throws when it moves past the limit.

See [Untrusted archives](07-Security.md) for the limits of the extraction.

## Write an archive

When the [Mode](cref:Meziantou.Framework.Compression.ZipArchive.Mode) of the archive is `ZipArchiveMode.Create`, [CreateEntry](cref:Meziantou.Framework.Compression.ZipArchive.CreateEntry) adds an entry, and [Open](cref:Meziantou.Framework.Compression.ZipArchiveEntry.Open) returns the stream its content is written to:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipArchive_Create;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
{
    // One entry is written at a time; the stream does not need to be seekable
    var entry = archive.CreateEntry("docs/readme.txt", new ZipEntryOptions { CompressionMethod = ZipCompressionMethod.Lzma });
    using var writer = new StreamWriter(entry.Open());
    writer.Write("Hello from zip");
}

stream.Position = 0;
using (var archive = new ZipArchive(stream))
{
    var entry = archive.GetEntry("docs/readme.txt")!;
    Assert.Equal(ZipCompressionMethod.Lzma, entry.CompressionMethod);
    using var reader = new StreamReader(entry.Open());
    Assert.Equal("Hello from zip", reader.ReadToEnd());
}
```
<!-- endref -->

- One entry is written at a time: creating an entry while the content of another one is open throws an `InvalidOperationException`. An entry that is never opened is an empty file, and a name that ends with `/` is a directory.
- The stream does not need to be seekable: the content of an entry is followed by a data descriptor that gives its sizes, as Info-ZIP does when it writes to a pipe. On a seekable stream, the local header of each entry is rewritten with its sizes once its content is written, which more tools read.
- The central directory is written when the archive is disposed.
- When a write to the stream fails, the exception of the stream is thrown, and the archive cannot be completed: the next operations throw an `IOException`, and disposing the archive does not write the central directory, so that the incomplete file is not read as a valid archive.
- When the file given to [CreateEntryFromFile](cref:Meziantou.Framework.Compression.ZipArchive.CreateEntryFromFile) cannot be read to its end, its entry is removed and the archive can still be completed if the stream is seekable. On a stream that is not seekable, the bytes that are written cannot be removed, so this is a failed write.
- [ZipCompressionOptions](cref:Meziantou.Framework.Compression.ZipCompressionOptions) sets the defaults of the entries, and [ZipEntryOptions](cref:Meziantou.Framework.Compression.ZipEntryOptions) overrides them for one entry:
  - [CompressionMethod](cref:Meziantou.Framework.Compression.ZipCompressionOptions.CompressionMethod): Deflate (the default), Stored, BZip2, LZMA, PPMd, XZ or Zstandard (on .NET 11 only, whose `System.IO.Compression` has a Zstandard encoder). Deflate64 and the old methods cannot be written. An empty file is always stored, as 7-Zip and `System.IO.Compression` write it.
  - [CompressionLevel](cref:Meziantou.Framework.Compression.ZipCompressionOptions.CompressionLevel): the level does not change the method; LZMA, XZ and PPMd use the presets of 7-Zip and xz for the level. With Deflate, see [the smallest archives](#the-smallest-deflate-archives).
  - [Zip64](cref:Meziantou.Framework.Compression.ZipCompressionOptions.Zip64): with [Zip64Mode.Auto](cref:Meziantou.Framework.Compression.Zip64Mode.Auto), the zip64 fields are written only when a size, an offset or the number of entries needs them. The zip64 records are also written at the end of an archive whose last comment or extra field ends with bytes that look like a zip64 locator, so that all the tools read the entries of the archive. [Zip64Mode.Always](cref:Meziantou.Framework.Compression.Zip64Mode.Always) writes the zip64 fields for every entry, which the forward-only readers of other tools need for an entry of more than 4 GiB written to a stream that is not seekable.
- The names and the comments of the entries are ASCII, or UTF-8 with the flag that says so. The zip format has no such flag for the [Comment](cref:Meziantou.Framework.Compression.ZipArchive.Comment) of the archive: it is written in code page 437 when it has all the characters, or in UTF-8 otherwise, and it is read as UTF-8 when its bytes are valid UTF-8, or with code page 437 otherwise. An update that does not change the comment keeps its bytes. The time of an entry is written as an MS-DOS time in the local time zone, as `System.IO.Compression` writes it, and as a UTC time in the extended timestamp extra field. [ZipEntryOptions.UnixFileMode](cref:Meziantou.Framework.Compression.ZipEntryOptions.UnixFileMode) marks the entry as created on Unix, with its permissions; otherwise the entry has MS-DOS attributes.
- [CreateSymbolicLinkEntry](cref:Meziantou.Framework.Compression.ZipArchive.CreateSymbolicLinkEntry) writes a symbolic link as Info-ZIP does: a Unix mode of a link, and the target as the content.
- [ZipFile.CreateFromDirectory](cref:Meziantou.Framework.Compression.ZipFile.CreateFromDirectory) writes the files and the directories of a directory, with their times and their permissions (on Windows, their attributes), and stores the symbolic links as links:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipFile_CreateFromDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ZipCompressionOptions
{
    CompressionMethod = ZipCompressionMethod.Xz,
    CompressionLevel = CompressionLevel.SmallestSize,
};

ZipFile.CreateFromDirectory(sourceDirectory, archivePath, options);

using var archive = ZipFile.OpenRead(archivePath);
Assert.Equal("file.txt", archive.Entries[0].FullName);
```
<!-- endref -->

### Files and failures

[ZipFile.Open](cref:Meziantou.Framework.Compression.ZipFile.Open) and [ZipFile.CreateFromDirectory](cref:Meziantou.Framework.Compression.ZipFile.CreateFromDirectory) write a new archive to a temporary file in the same directory, which replaces the destination when the archive is complete. The permissions of the replaced file are kept, but not its owner. When the directory is not writable, the destination is written directly.

After a failed write, the destination is not replaced. Call [Abort](cref:Meziantou.Framework.Compression.ZipArchive.Abort) to abandon an archive for another reason, such as a missing source file. Otherwise, disposing it completes it with the entries it has:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipArchive_Abort;format=md-fenced-code-block;dedent=true -->
```csharp
using var archive = ZipFile.Open(archivePath, ZipArchiveMode.Create);
try
{
    archive.CreateEntryFromFile(sourcePath, "file.txt");
}
catch
{
    // Do not replace the previous archive by an incomplete one
    archive.Abort();
    throw;
}
```
<!-- endref -->

`CreateFromDirectory` aborts the archive when a file cannot be read. When the archive to create is in the directory, it is not added to itself. An archive written to a stream has no temporary file: when it is aborted, it is left without its central directory, so it cannot be opened.

### The smallest Deflate archives

Every tool that opens zip archives reads Deflate. To make these archives as small as possible, for example for a file that is created once and downloaded many times, set [CompressionLevel](cref:Meziantou.Framework.Compression.ZipCompressionOptions.CompressionLevel) to `CompressionLevel.SmallestSize`:

- most files are 3% to 13% smaller than with `CompressionLevel.Optimal`, and repetitive text such as JSON logs gains the most;
- compressing takes about 5 to 30 times as long as with `Optimal`, and extracting takes the same time;
- data that is already compressed is stored, with 5 bytes added per 64 KB;
- compressing an entry uses up to about 16 MB of memory, and less for a small one. The memory is reused for the next entries.

When the readers of the archive support them, the LZMA, XZ and Zstandard methods make smaller archives.

## Write an encrypted archive

[ZipCompressionOptions.Password](cref:Meziantou.Framework.Compression.ZipCompressionOptions.Password) encrypts the content of the entries, with WinZip AES-256 by default; [Encryption](cref:Meziantou.Framework.Compression.ZipCompressionOptions.Encryption) selects AES-128, AES-192, or ZipCrypto for the tools that do not read AES:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipArchive_Password;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new ZipCompressionOptions
{
    CompressionMethod = ZipCompressionMethod.BZip2,
    Password = "secret",
    Encryption = ZipEncryption.Aes256,
};

using var stream = new MemoryStream();
using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
{
    using var writer = new StreamWriter(archive.CreateEntry("secret.txt").Open());
    writer.Write("Encrypted with WinZip AES");
}

stream.Position = 0;
using (var archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: false, new ArchiveReaderOptions { Password = "secret" }, compressionOptions: null))
{
    var entry = archive.GetEntry("secret.txt")!;
    Assert.Equal(ZipEncryption.Aes256, entry.EncryptionMethod);
    using var reader = new StreamReader(entry.Open());
    Assert.Equal("Encrypted with WinZip AES", reader.ReadToEnd());
}
```
<!-- endref -->

- The names, the sizes and the times of the entries are not encrypted.
- AES uses a random salt for each entry. The entries of fewer than 20 bytes, and all the entries written to a stream that is not seekable, do not store the CRC of their content (WinZip AE-2), so that it tells nothing about the content: the authentication code of AES checks it.
- ZipCrypto is weak: anybody can decrypt it. A ZipCrypto entry is always followed by a data descriptor, since its encryption header depends on the CRC of the content otherwise.
- The password is encoded in UTF-8, for AES and for ZipCrypto. An empty password throws an `ArgumentException`: use `null` to write entries that are not encrypted.

## Update an archive

When the [Mode](cref:Meziantou.Framework.Compression.ZipArchive.Mode) of the archive is `ZipArchiveMode.Update`, the entries can be added, [deleted](cref:Meziantou.Framework.Compression.ZipArchiveEntry.Delete) and replaced (delete the entry, then create one with its name):

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipArchive_Update;format=md-fenced-code-block;dedent=true -->
```csharp
// The archive is rewritten when it is disposed: the entries that are kept are copied without being decoded
using (var archive = ZipFile.Open(path, ZipArchiveMode.Update))
{
    archive.GetEntry("old.txt")!.Delete();
    using var writer = new StreamWriter(archive.CreateEntry("new.txt").Open());
    writer.Write("new");
}

using (var archive = ZipFile.OpenRead(path))
{
    Assert.Equal("new.txt", Assert.Single(archive.Entries).FullName);
}
```
<!-- endref -->

- The archive is rewritten when it is disposed, if it is modified; otherwise it is not written to. [Abort](cref:Meziantou.Framework.Compression.ZipArchive.Abort) discards the changes.
- An archive opened with [ZipFile.Open](cref:Meziantou.Framework.Compression.ZipFile.Open) is written to a new file of the same directory, which then replaces the archive: when the update fails, the archive is not changed. The new file has the Unix permissions of the archive, but not its owner, and the other hard links to the archive keep the previous content. When the path is a symbolic link, its target is replaced.
- An archive opened from a stream, or in a directory where a file cannot be created, is written to a temporary file, then copied over the stream. The stream is extended first, so that a full disk is detected before the archive is changed. If the copy fails, the temporary file is kept, and the message of the `IOException` gives its path: it is then the only valid archive.
- The entries that are kept are copied as they are, without being decoded: the encrypted entries need no password.
- The new entries are written to a temporary file until the archive is disposed.
- The comment, the attributes and the Unix permissions of an entry can be changed, since they are stored in the central directory only. The time of an existing entry cannot be changed: it is stored in its local header too.

## Read forward only

[ArchiveReader.Create](cref:Meziantou.Framework.Compression.ArchiveReader.Create) reads a zip archive from a stream that is not seekable, from its local headers (see [Getting started](02-GettingStarted.md)). The comments, the attributes and the symbolic links are stored in the central directory, at the end of the archive, so this reader does not see them.

## Asynchronous methods

[ZipArchive.CreateAsync](cref:Meziantou.Framework.Compression.ZipArchive.CreateAsync), [ZipFile.OpenReadAsync](cref:Meziantou.Framework.Compression.ZipFile.OpenReadAsync) and [ZipFile.OpenAsync](cref:Meziantou.Framework.Compression.ZipFile.OpenAsync) open an archive without a synchronous read of its stream. Dispose the archive and the streams of its entries with `await using`:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ZipArchiveWriteTests.cs;region=ZipArchive_CreateAsync;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
await using (var archive = await ZipArchive.CreateAsync(stream, ZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
{
    await using var content = await archive.CreateEntry("readme.txt").OpenAsync(cancellationToken);
    await content.WriteAsync("Hello from zip"u8.ToArray(), cancellationToken);
}

await using (var archive = await ZipArchive.CreateAsync(stream, cancellationToken: cancellationToken))
{
    await using var content = await archive.GetEntry("readme.txt")!.OpenAsync(cancellationToken);
    using var reader = new StreamReader(content);
    Assert.Equal("Hello from zip", await reader.ReadToEndAsync(cancellationToken));
}
```
<!-- endref -->

- The constructors of `ZipArchive`, [Open](cref:Meziantou.Framework.Compression.ZipArchiveEntry.Open), [LinkTarget](cref:Meziantou.Framework.Compression.ZipArchiveEntry.LinkTarget) and [CreateSymbolicLinkEntry](cref:Meziantou.Framework.Compression.ZipArchive.CreateSymbolicLinkEntry) use the stream synchronously. `CreateEntryFromFileAsync` stores a symbolic link asynchronously.
- The compression itself runs on the thread that calls the method, unless [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.ZipCompressionOptions.MaxDegreeOfParallelism) lets BZip2 use several threads. The result is the same for all the values, and the other methods use one thread.
- A cancelled write is a failed write: the archive cannot be completed. A cancelled `CreateEntryFromFileAsync` removes its entry when the stream is seekable.
