---
title: 7z archives
description: Read, create and update 7z archives, choose the compression method, the solid blocks and the filters, and protect them with a password.
---

## Read an archive

[SevenZipArchive](cref:Meziantou.Framework.Compression.SevenZipArchive) opens a 7z archive from a seekable stream:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_Read;format=md-fenced-code-block;dedent=true -->
```csharp
var path = Path.Combine(AppContext.BaseDirectory, "TestData", "SevenZip", "lzma2.7z");
using (var archive = new SevenZipArchive(File.OpenRead(path)))
{
    var entry = archive.GetEntry("hello.txt");
    Assert.NotNull(entry);
    using var reader = new StreamReader(entry.Open());
    Assert.StartsWith("Hello, 7z!", reader.ReadToEnd(), StringComparison.Ordinal);
}
```
<!-- endref -->

The entries of a solid block are compressed together. Reading them in the order of the archive decodes the block once; opening an entry before the last one read decodes the block again from its start. [SevenZipFile.ExtractToDirectory](cref:Meziantou.Framework.Compression.SevenZipFile.ExtractToDirectory) reads them in order:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipFileTests.cs;region=SevenZipFile_ExtractToDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
SevenZipFile.ExtractToDirectory(archivePath, destinationDirectory, overwriteFiles: true);

Assert.True(File.Exists(Path.Combine(destinationDirectory, "hello.txt")));
```
<!-- endref -->

[SevenZipFile.OpenRead](cref:Meziantou.Framework.Compression.SevenZipFile.OpenRead) opens the volumes of a multi-volume archive when the path ends with `.001`.

The reader supports the methods and the filters of 7-Zip: LZMA, LZMA2, PPMd, BZip2, Deflate, Deflate64, BCJ, BCJ2, Delta, Swap2, Swap4, the branch filters of the other processors, and AES-256. It also reads the Zstandard method of the forks of 7-Zip, such as 7-Zip ZS and NanaZip.

[OpenAsync](cref:Meziantou.Framework.Compression.ArchiveEntry.OpenAsync), the asynchronous methods of the stream it returns, and [ExtractToDirectoryAsync](cref:Meziantou.Framework.Compression.Archive.ExtractToDirectoryAsync) read the archive asynchronously only. The constructor of `SevenZipArchive` reads the headers synchronously: open the archive with [CreateAsync](cref:Meziantou.Framework.Compression.SevenZipArchive.CreateAsync), [SevenZipFile.OpenReadAsync](cref:Meziantou.Framework.Compression.SevenZipFile.OpenReadAsync) or [SevenZipFile.OpenAsync](cref:Meziantou.Framework.Compression.SevenZipFile.OpenAsync) to read them asynchronously too:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_CreateAsync;format=md-fenced-code-block;dedent=true -->
```csharp
// The stream may refuse synchronous reads and writes
await using (var archive = await SevenZipArchive.CreateAsync(stream, SevenZipArchiveMode.Create, leaveOpen: true, cancellationToken: cancellationToken))
{
    await using var content = archive.CreateEntry("hello.txt").Open();
    await content.WriteAsync("Hello from 7z"u8.ToArray(), cancellationToken);
}

await using (var archive = await SevenZipArchive.CreateAsync(stream, leaveOpen: true, cancellationToken: cancellationToken))
{
    using var reader = new StreamReader(await archive.GetEntry("hello.txt")!.OpenAsync(cancellationToken));
    Assert.Equal("Hello from 7z", await reader.ReadToEndAsync(cancellationToken));
}
```
<!-- endref -->

### Names and links

[FullName](cref:Meziantou.Framework.Compression.ArchiveEntry.FullName) is the name as the archive stores it, with `/` separators. A `\` is a character of the name: 7-Zip writes it only for a file of Linux or macOS whose name contains one. The name is empty when the archive stores no name, such as an archive that `7z a -si` creates from the standard input.

[LinkTarget](cref:Meziantou.Framework.Compression.ArchiveEntry.LinkTarget) is the target of the symbolic links archived on Linux and macOS, and of the symbolic links and the junctions that `7z a -snl` archives on Windows. The separators of a Windows target are replaced with `/`.

### Self-extracting archives

[SevenZipArchive](cref:Meziantou.Framework.Compression.SevenZipArchive) and [ArchiveFile](cref:Meziantou.Framework.Compression.ArchiveFile) also open a self-extracting archive: an executable followed by the archive. As in 7-Zip, the archive must start in the first 8 MiB of the file. Such a file can only be read, because writing it would lose the executable.

### Extract on several threads

The solid blocks of an archive are independent. Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxDegreeOfParallelism) to extract several of them at the same time with `ExtractToDirectory`. The threads share the archive stream, so only the decompression runs in parallel, and [MaxMemoryUsage](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxMemoryUsage) limits the memory of all the threads together.

The entries are extracted one after the other when:

- the archive has a single solid block, which is common for a small archive;
- the solid blocks use Zstandard: the headers of the archive do not give the memory that such a block needs, so it is extracted while no other one is;
- two entries have the same path, ignoring the case (on macOS and iOS, also the way the characters are composed: `é`, or `e` and an accent), or a path contains `.`, `..` or an empty name: the last entry must be the one that stays;
- [EntryPathSelector](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.EntryPathSelector) is set;
- the method is `ExtractToDirectoryAsync`;
- the platform has no threads (the browser and WASI).

## Create an archive

In [SevenZipArchiveMode.Create](cref:Meziantou.Framework.Compression.SevenZipArchiveMode.Create), each entry is compressed as it is written, and the headers are written when the archive is disposed. The stream must be seekable, and one entry can be written at a time:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_Create;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true))
{
    // Each entry is compressed as it is written, into the current solid folder
    var entry = archive.CreateEntry("docs/readme.txt");
    using var writer = new StreamWriter(entry.Open());
    writer.Write("Hello from 7z");
}

stream.Position = 0;
using (var archive = new SevenZipArchive(stream))
{
    Assert.Equal("docs/readme.txt", archive.Entries[0].FullName);
}
```
<!-- endref -->

[SevenZipFile.CreateFromDirectory](cref:Meziantou.Framework.Compression.SevenZipFile.CreateFromDirectory) compresses a directory, with its empty directories, its symbolic links and the times and attributes of the files:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipFileTests.cs;region=SevenZipFile_CreateFromDirectory;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new SevenZipCompressionOptions
{
    Method = SevenZipCompressionMethod.Lzma2,
    Level = 9,
};

SevenZipFile.CreateFromDirectory(sourceDirectory, archivePath, options);

using var archive = SevenZipFile.OpenRead(archivePath);
Assert.Equal("file.txt", archive.Entries[0].FullName);
```
<!-- endref -->

The directories come first in the archive. The files of solid blocks are then sorted by filter, extension and name, so that similar files are compressed together. When the archive to create is in the directory, it is not added to itself.

[SevenZipCompressionOptions](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions) sets how the entries are compressed:

- [Method](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Method): LZMA2 (the default), LZMA, PPMd (often the best for text), BZip2, Deflate, Deflate64 (Deflate with a larger window, which compresses a bit better), [Zstandard](#zstandard), or Copy to store the files.
- [Level](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Level): 0 to 9, as the `-mx` option of 7-Zip; 0 stores the files. LZMA and LZMA2 use the parameters of 7-Zip: a dictionary of 256 KiB at level 1, 4 MiB at level 3, 32 MiB at level 5, 128 MiB at level 7 and 256 MiB at levels 8 and 9. Compressing uses about 10 times the size of the dictionary from level 5, or of the data when it is smaller, so lower the level or the dictionary size when the memory is limited. PPMd also uses the parameters of 7-Zip. BZip2 makes 2 passes from level 7 and 7 passes at level 9, which compresses a bit better but takes much longer. Deflate and Deflate64 have four settings: use a level from 1 to 4 for speed, or levels 5, 7 or 9 for smaller archives. Above level 5, the files are only slightly smaller and take longer to compress. These three levels use about 16 MB of memory. [DictionarySize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.DictionarySize) replaces the size the level chooses.
- [Solid](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Solid): compress the files together, which compresses better but makes reading one file slower. [SolidBlockSize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.SolidBlockSize) and [SolidFileCount](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.SolidFileCount) limit the blocks.
- [Filter](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Filter): the default, [SevenZipFilter.Auto](cref:Meziantou.Framework.Compression.SevenZipFilter.Auto), applies an x86 filter to the executables (`.exe`, `.dll`, ...), by their extension: `Bcj2` at levels 8 and 9, and `X86` (BCJ) at the other levels. [SevenZipFilter.Bcj2](cref:Meziantou.Framework.Compression.SevenZipFilter.Bcj2) usually compresses large x86 executables better than [SevenZipFilter.X86](cref:Meziantou.Framework.Compression.SevenZipFilter.X86), but it is slower to decompress, and the addresses it extracts from the code stay in memory, compressed, until the solid block is complete. Choose the filter of another processor, or [None](cref:Meziantou.Framework.Compression.SevenZipFilter.None).
- [Filters](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Filters): up to 3 filters, applied in order to all the entries, instead of `Filter`. [SevenZipFilter.Delta](cref:Meziantou.Framework.Compression.SevenZipFilter.Delta) suits tables of numbers, uncompressed images and audio: it stores the difference between each byte and the one [DeltaDistance](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.DeltaDistance) bytes before it. For example, set the distance to 4 for 16-bit stereo samples. `Bcj2` can only be the last filter.

The Swap2 and Swap4 filters are read-only: the library reads the archives that use them, but does not write them.

### Zstandard

Zstandard compresses much faster than LZMA2, and is fast to extract, but the archives are usually larger:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_Zstandard;format=md-fenced-code-block;dedent=true -->
```csharp
// Needs .NET 11 or later. The official 7-Zip cannot extract this archive.
var options = new SevenZipCompressionOptions { Method = SevenZipCompressionMethod.Zstandard };

using var stream = new MemoryStream();
using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
{
    using var writer = new StreamWriter(archive.CreateEntry("hello.txt").Open());
    writer.Write("Hello from 7z");
}

stream.Position = 0;
using (var archive = new SevenZipArchive(stream))
{
    using var reader = new StreamReader(archive.Entries[0].Open());
    Assert.Equal("Hello from 7z", reader.ReadToEnd());
}
```
<!-- endref -->

> [!WARNING]
> The official 7-Zip cannot extract these archives, because Zstandard is a method of its forks. Use it only when a program that supports it reads the archive, such as this library, 7-Zip ZS or NanaZip. Keep LZMA2 for the archives you send to other people.

- Writing Zstandard needs .NET 11 or later, whose `System.IO.Compression` has an encoder. With an older version, creating the archive throws a `NotSupportedException`, and on the browser a `PlatformNotSupportedException`. Reading works everywhere.
- The levels 1 to 9 use the levels 1, 2, 3, 5, 7, 9, 12, 16 and 19 of zstd.
- [DictionarySize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.DictionarySize) sets the window, rounded up to a power of 2, up to 1 GiB. The default is 512 KiB at level 1, 2 MiB at level 5 and 8 MiB at level 9. A larger window compresses better the data that repeat far apart, but extracting the archive needs as much memory.
- The archive is compressed on one thread, and its solid blocks are [extracted one after the other](#extract-on-several-threads).

### Files and failures

[SevenZipFile.Open](cref:Meziantou.Framework.Compression.SevenZipFile.Open) and [SevenZipFile.CreateFromDirectory](cref:Meziantou.Framework.Compression.SevenZipFile.CreateFromDirectory) write a new archive to a temporary file in the same directory, which replaces the destination when the archive is complete. The permissions of the replaced file are kept, but not its owner. When the directory is not writable, the destination is written directly.

After a failed write, the archive cannot be completed: creating other entries throws an `IOException`, disposing the archive throws the original exception, and the destination is not replaced. Call [Abort](cref:Meziantou.Framework.Compression.SevenZipArchive.Abort) to abandon an archive for another reason, such as a missing source file. Otherwise, disposing it completes it with the entries it has:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipFileTests.cs;region=SevenZipArchive_Abort;format=md-fenced-code-block;dedent=true -->
```csharp
using var archive = SevenZipFile.Open(archivePath, SevenZipArchiveMode.Create);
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

An archive written to a stream has no temporary file. The stream is truncated after the archive, and an archive that is aborted or not completed is left without its headers, so it cannot be opened.

### Asynchronous writing

Use [CreateEntryFromFileAsync](cref:Meziantou.Framework.Compression.SevenZipArchive.CreateEntryFromFileAsync), the `WriteAsync` method of the streams of the entries, and `DisposeAsync` to write an archive without synchronous writes to the output. Dispose both the stream of the entry and the archive with `await using`. When a write is canceled, the archive cannot be completed.

### Reproducible archives

The same files give the same archive when their times are the same. Set [FixedLastWriteTime](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.FixedLastWriteTime) to use one time for all the new entries, or set [StoreLastWriteTime](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.StoreLastWriteTime) to `false` to store none. An encrypted archive is always different, because its keys use random values.

The creation and last access times of the files are not stored by default. Set [StoreCreationTime](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.StoreCreationTime) or [StoreLastAccessTime](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.StoreLastAccessTime) to store them.

## Compress on several threads

By default, an archive is compressed on the calling thread. Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.MaxDegreeOfParallelism) to compress with LZMA2 or BZip2 on several threads, as the `-mmt` option of 7-Zip. The other methods still use one thread:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_Parallel;format=md-fenced-code-block;dedent=true -->
```csharp
var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, 7z!\n", 100_000)));
var options = new SevenZipCompressionOptions
{
    MaxDegreeOfParallelism = -1, // One thread per processor
    ParallelBlockSize = 16 * 1024 * 1024, // Smaller blocks than the default ones, to use more threads
};

using var stream = new MemoryStream();
using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, options))
{
    using var entryStream = archive.CreateEntry("data.txt").Open();
    entryStream.Write(data);
}
```
<!-- endref -->

The content of a folder (a solid block) is split into blocks that are compressed independently:

- The blocks of BZip2 are always independent, so its result is the same with 1 thread. The other points are about LZMA2.
- The result does not depend on the number of threads or on the machine: the compressed data is the same for all the values other than 1. It is a bit larger than with 1 thread, because a block cannot refer to the previous ones.
- [ParallelBlockSize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.ParallelBlockSize) sets the size of the blocks. The default is the one of 7-Zip, 4 times the dictionary: 1 MiB at level 1, 128 MiB at level 5, and 256 MiB from level 6. Content smaller than a block uses at most 4 threads, from level 5, so set smaller blocks to compress a few tens of megabytes faster. The smaller the blocks, the larger the archive.
- Each thread needs the memory of a block and of its own dictionary (see [Level](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Level) above). The number of blocks compressed at the same time is reduced to use at most about half of the memory available to the process. Lower the dictionary size, or the size of the blocks, to use less memory and more threads.
- The browser and WASI have no threads: the blocks are compressed on the calling thread, and the result is the same.

## Protect an archive with a password

[Password](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Password) encrypts the content with AES-256, and [EncryptHeaders](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.EncryptHeaders) also encrypts the names of the entries. Read the archive with [ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password):

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/SevenZipArchiveTests.cs;region=SevenZipArchive_Password;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream();
var compressionOptions = new SevenZipCompressionOptions
{
    Password = "secret",
    EncryptHeaders = true, // Also encrypt the names of the entries
};

using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Create, leaveOpen: true, readerOptions: null, compressionOptions))
{
    using var writer = new StreamWriter(archive.CreateEntry("secret.txt").Open());
    writer.Write("Top secret");
}

stream.Position = 0;
var readerOptions = new ArchiveReaderOptions { Password = "secret" };
using (var archive = new SevenZipArchive(stream, SevenZipArchiveMode.Read, leaveOpen: true, readerOptions, compressionOptions: null))
{
    using var reader = new StreamReader(archive.Entries[0].Open());
    Assert.Equal("Top secret", reader.ReadToEnd());
}
```
<!-- endref -->

## Update an archive

In [SevenZipArchiveMode.Update](cref:Meziantou.Framework.Compression.SevenZipArchiveMode.Update), add entries with [CreateEntry](cref:Meziantou.Framework.Compression.SevenZipArchive.CreateEntry), remove them with [Delete](cref:Meziantou.Framework.Compression.SevenZipArchiveEntry.Delete), and change their times and attributes. The new entries are compressed to a temporary file until the archive is disposed, so their content is not kept in memory.

The archive is written when it is disposed, in one of two ways:

- When an update of a large archive only adds entries, or changes times and attributes, it is appended to the archive: the existing content is not copied. The previous archive stays valid until the last write, of 32 bytes. The previous headers stay in the file as a few unused bytes, until an update rewrites the archive.
- Otherwise, the archive is rewritten through a temporary file. The solid blocks whose entries are all kept are copied as they are, and the entries of the other blocks are compressed again. An archive opened from a path is replaced once the new one is complete.

An archive opened from a stream is rewritten in place, after the temporary file is complete. When this last copy fails, the stream has a part of the new archive only: the temporary file is kept, and the message of the `IOException` gives its path.

The update keeps the encryption of the archive. Open it with its password in [ArchiveReaderOptions.Password](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.Password), and set [SevenZipCompressionOptions.Password](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Password) to change it:

| `SevenZipCompressionOptions.Password` | Result |
|---|---|
| `null` | The new entries use the password of the archive, and encrypted headers stay encrypted. |
| Another password | The encrypted entries are encrypted again with the new password. |
| `""` | The encryption is removed. |

The encryption changes even when no entry does. When the archive has no content yet, so nothing encrypted, the new entries also use the password it is opened with.

When only the content is encrypted, an archive can be opened without its password. The entries added to it are then encrypted only when `SevenZipCompressionOptions.Password` is set.

The update keeps the anti-items of the archive (the deletions that 7-Zip records in a differential backup). An archive that has data the library cannot keep, such as comments, cannot be opened in this mode: the constructor throws a `NotSupportedException`.
