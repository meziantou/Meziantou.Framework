---
title: Getting started
description: Install the package, open an archive whatever its format, and read an archive from a stream that is not seekable.
---

## Install the package

Add the `Meziantou.Framework.Compression` package to a project:

<InstallNuGetPackage Id="Meziantou.Framework.Compression" />

The examples of this documentation omit the `using` directives: they need `using Meziantou.Framework.Compression;`.

## Open an archive

[ArchiveFile.Open](cref:Meziantou.Framework.Compression.ArchiveFile.Open) detects the format of an archive from its content, so that the extension of the file does not matter. It returns an [Archive](cref:Meziantou.Framework.Compression.Archive): its [Entries](cref:Meziantou.Framework.Compression.Archive.Entries) are known when the archive is opened, and can be read in any order. [ArchiveFile.ExtractToDirectory](cref:Meziantou.Framework.Compression.ArchiveFile.ExtractToDirectory) extracts all of them:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs;region=ArchiveFile_Open;format=md-fenced-code-block;dedent=true -->
```csharp
// The format is detected from the content: zip, 7z, RAR, or tar compressed with gzip, bzip2, XZ, ...
using (var archive = ArchiveFile.Open(path))
{
    foreach (var entry in archive.Entries)
    {
        if (entry.IsDirectory)
            continue;

        using var stream = entry.Open();
        using var reader = new StreamReader(stream);
        var text = reader.ReadToEnd();
        Assert.NotNull(text);
    }

    var hello = archive.GetEntry("hello.txt");
    Assert.Equal(16, hello?.Length);
}

ArchiveFile.ExtractToDirectory(path, destination);
```
<!-- endref -->

- The other volumes of a multi-volume archive are found next to the first one. A split zip archive (`name.z01`, `name.z02`, `name.zip`) can be opened from its `.zip` file, too. Open a stream with [ArchiveReaderOptions.VolumeResolver](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.VolumeResolver) to give them yourself.
- A compressed tar archive is decompressed to a temporary file, which is deleted when the archive is disposed. [ArchiveReaderOptions.MaxTemporaryFileSize](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxTemporaryFileSize) limits its size.
- [ArchiveFile.DetectFormat](cref:Meziantou.Framework.Compression.ArchiveFile.DetectFormat) tells the format of a file without opening it, as an [ArchiveFormatInfo](cref:Meziantou.Framework.Compression.ArchiveFormatInfo): the [ArchiveFormat](cref:Meziantou.Framework.Compression.ArchiveFormat) and the [CompressionFormat](cref:Meziantou.Framework.Compression.CompressionFormat) around it. To find out whether a compressed file contains a tar archive, it decompresses the start of the file: give it the [ArchiveReaderOptions](cref:Meziantou.Framework.Compression.ArchiveReaderOptions) to limit the memory of the decoder. A tar archive without entries contains only zeros, so data that start with a block of 512 zeros, with only zeros after it, are a tar archive.

Every entry is an [ArchiveEntry](cref:Meziantou.Framework.Compression.ArchiveEntry), with its name, its length, its times, its attributes and the target of a link. The stream that [Open](cref:Meziantou.Framework.Compression.ArchiveEntry.Open) returns checks the CRC or the hash of the content, and throws an `InvalidDataException` at its end when they do not match.

## Read an archive from a stream that is not seekable

[ArchiveReader.Create](cref:Meziantou.Framework.Compression.ArchiveReader.Create) reads the entries one after the other, from a stream that does not need to be seekable, such as the response of an HTTP request. It supports zip, RAR, tar and the compressed tar archives; a 7z or a ZPAQ archive needs to be seekable, so it throws a `NotSupportedException`:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs;region=ArchiveReader_ForwardOnly;format=md-fenced-code-block;dedent=true -->
```csharp
// The stream does not need to be seekable: a network response, a pipe, ...
using var input = File.OpenRead(path);
using var archiveReader = ArchiveReader.Create(input);
Assert.Equal(ArchiveFormat.Tar, archiveReader.Format);
Assert.Equal(CompressionFormat.GZip, archiveReader.CompressionFormat);
while (archiveReader.MoveToNextEntry())
{
    var entry = archiveReader.Entry!;
    if (entry.FullName.EndsWith(".txt", StringComparison.Ordinal))
    {
        // The content can be read until the reader moves to the next entry
        using var content = archiveReader.OpenEntryStream();
        using var copy = new MemoryStream();
        content.CopyTo(copy);
        Assert.Equal(entry.Length, copy.Length);
    }
}
```
<!-- endref -->

The content of an entry can be read until the reader moves to the next entry, and the content that is not read is skipped. In a zip archive read forward only, the length and the CRC of an entry written with a data descriptor are known only once its content is read: until then, [Length](cref:Meziantou.Framework.Compression.ArchiveEntry.Length) is -1.

After the last entry of a compressed tar archive, the reader reads the compressed data to their end, to verify their checksum: a tar archive has no checksum for the content of its files. When the archive comes from a connection that stays open after it, the last move to the next entry waits for the end of the connection.

### Read the stream asynchronously

[ArchiveReader.CreateAsync](cref:Meziantou.Framework.Compression.ArchiveReader.CreateAsync) reads the start of the stream asynchronously, and [MoveToNextEntryAsync](cref:Meziantou.Framework.Compression.ArchiveReader.MoveToNextEntryAsync), [ArchiveEntry.OpenAsync](cref:Meziantou.Framework.Compression.ArchiveEntry.OpenAsync) and the asynchronous reads of the content read the rest. Use them for the streams that refuse synchronous reads, such as the body of an ASP.NET Core request:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs;region=ArchiveReader_Async;format=md-fenced-code-block;dedent=true -->
```csharp
// The stream may refuse synchronous reads, as the body of an ASP.NET Core request does
await using var reader = await ArchiveReader.CreateAsync(stream, cancellationToken: cancellationToken);
while (await reader.MoveToNextEntryAsync(cancellationToken))
{
    var entry = reader.Entry!;
    if (entry.IsDirectory)
        continue;

    await using var content = await entry.OpenAsync(cancellationToken);
    using var copy = new MemoryStream();
    await content.CopyToAsync(copy, cancellationToken);
    names.Add(entry.FullName);
}
```
<!-- endref -->

To open an archive for random access, from a seekable stream or a file, use [ArchiveFile.OpenAsync](cref:Meziantou.Framework.Compression.ArchiveFile.OpenAsync). It reads the index of the archive asynchronously:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/ArchiveFileTests.cs;region=ArchiveFile_OpenAsync;format=md-fenced-code-block;dedent=true -->
```csharp
// The stream is seekable, but it may refuse synchronous reads
await using var archive = await ArchiveFile.OpenAsync(stream, cancellationToken: cancellationToken);
foreach (var entry in archive.Entries.Where(entry => !entry.IsDirectory))
{
    await using var content = await entry.OpenAsync(cancellationToken);
    using var copy = new MemoryStream();
    await content.CopyToAsync(copy, cancellationToken);
    names.Add(entry.FullName);
}
```
<!-- endref -->

The archive types have their own methods: [SevenZipArchive.CreateAsync](cref:Meziantou.Framework.Compression.SevenZipArchive.CreateAsync), [RarArchive.CreateAsync](cref:Meziantou.Framework.Compression.RarArchive.CreateAsync), [ZipArchive.CreateAsync](cref:Meziantou.Framework.Compression.ZipArchive.CreateAsync) and [ZpaqArchive.CreateAsync](cref:Meziantou.Framework.Compression.ZpaqArchive.CreateAsync).

## Errors

- `InvalidDataException`: the data are not an archive of a supported format, or they are corrupted.
- [ArchivePasswordException](cref:Meziantou.Framework.Compression.ArchivePasswordException): the archive is encrypted, and [ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password) is missing or wrong.
- `NotSupportedException`: the archive uses a method that the library does not support (RAR 1.5, the PKWARE strong encryption of zip, ...).

## Truncated files

A download or a copy that was interrupted leaves a file without its end. The library throws an `InvalidDataException` when it finds that data are missing: when the archive is opened, when the reader moves to the next entry, or when the content of an entry is read. This includes the zip and 7z archives opened with [ArchiveFile.Open](cref:Meziantou.Framework.Compression.ArchiveFile.Open), and the tar archives compressed with gzip, bzip2, XZ, LZMA, lzip or Zstandard, wherever the file is cut.

Some formats have nothing that marks their end, or their tools accept files without it. The library reads these files as the tools do, so it cannot report every cut:

- tar, not compressed: the blocks of zeros at the end of the archive are optional, as for `tar`. An archive cut exactly between two entries is read without an error, and the next entries are missing. A cut inside an entry throws an `InvalidDataException`.
- .tar.Z: the Unix compress format has no end marker, no length and no checksum, so the archive is read as the tar archive that the remaining data contain: see [Compressed streams](06-Streams.md#unix-compress).
- RAR: the record at the end of the archive is optional, so a cut between two entries is not reported: see [RAR archives](04-Rar.md#truncated-archives).
- Compressed files made of several parts that follow each other (`cat a.gz b.gz`): a cut exactly between two parts leaves a valid compressed file. The error, if any, comes from the tar archive inside.
- zip, read forward only with [ArchiveReader](cref:Meziantou.Framework.Compression.ArchiveReader): the reader stops at the central directory, which follows the last entry, so data missing from the central directory are not reported. All the entries are read.

When a file must be complete, do not rely on the format: compare its length or its hash with the ones its source gives, such as the `Content-Length` header or a published SHA-256.
