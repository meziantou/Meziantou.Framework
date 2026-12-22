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

The reader supports the methods and the filters of 7-Zip: LZMA, LZMA2, PPMd, BZip2, Deflate, Deflate64, BCJ, BCJ2, Delta, Swap2, Swap4, the branch filters of the other processors, and AES-256.

[OpenAsync](cref:Meziantou.Framework.Compression.ArchiveEntry.OpenAsync), the asynchronous methods of the stream it returns, and [ExtractToDirectoryAsync](cref:Meziantou.Framework.Compression.Archive.ExtractToDirectoryAsync) read the archive asynchronously only. The headers are read synchronously when the archive is opened.

### Names and links

[FullName](cref:Meziantou.Framework.Compression.ArchiveEntry.FullName) is the name as the archive stores it, with `/` separators. A `\` is a character of the name: 7-Zip writes it only for a file of Linux or macOS whose name contains one. The name is empty when the archive stores no name, such as an archive that `7z a -si` creates from the standard input.

[LinkTarget](cref:Meziantou.Framework.Compression.ArchiveEntry.LinkTarget) is the target of the symbolic links archived on Linux and macOS, and of the symbolic links and the junctions that `7z a -snl` archives on Windows. The separators of a Windows target are replaced with `/`.

### Self-extracting archives

[SevenZipArchive](cref:Meziantou.Framework.Compression.SevenZipArchive) and [ArchiveFile](cref:Meziantou.Framework.Compression.ArchiveFile) also open a self-extracting archive: an executable followed by the archive. As in 7-Zip, the archive must start in the first 8 MiB of the file. Such a file can only be read, because writing it would lose the executable.

### Extract on several threads

The solid blocks of an archive are independent. Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.ArchiveExtractionOptions.MaxDegreeOfParallelism) to extract several of them at the same time with `ExtractToDirectory`. The threads share the archive stream, so only the decompression runs in parallel, and [MaxMemoryUsage](cref:Meziantou.Framework.Compression.ArchiveReaderOptions.MaxMemoryUsage) limits the memory of all the threads together.

The entries are extracted one after the other when:

- the archive has a single solid block, which is common for a small archive;
- two entries have the same path, ignoring the case, or a path contains `.`, `..` or an empty name: the last entry must be the one that stays;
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

[SevenZipCompressionOptions](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions) sets how the entries are compressed:

- [Method](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Method): LZMA2 (the default), LZMA, PPMd (often the best for text), BZip2, Deflate, or Copy to store the files.
- [Level](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Level): 0 to 9, as the `-mx` option of 7-Zip; 0 stores the files. LZMA and LZMA2 use the parameters of 7-Zip: a dictionary of 256 KiB at level 1, 4 MiB at level 3, 32 MiB at level 5, 128 MiB at level 7 and 256 MiB at levels 8 and 9. Compressing uses about 10 times the size of the dictionary from level 5, or of the data when it is smaller, so lower the level or the dictionary size when the memory is limited. PPMd also uses the parameters of 7-Zip. BZip2 makes 2 passes from level 7 and 7 passes at level 9, which compresses a bit better but takes much longer. Deflate has four settings: use a level from 1 to 4 for speed, or levels 5, 7 or 9 for smaller archives. Above level 5, the files are only slightly smaller and take longer to compress. These three levels use about 16 MB of memory. [DictionarySize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.DictionarySize) replaces the size the level chooses.
- [Solid](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Solid): compress the files together, which compresses better but makes reading one file slower. [SolidBlockSize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.SolidBlockSize) and [SolidFileCount](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.SolidFileCount) limit the blocks.
- [Filter](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.Filter): the default, [SevenZipFilter.Auto](cref:Meziantou.Framework.Compression.SevenZipFilter.Auto), applies the x86 BCJ filter to the executables (`.exe`, `.dll`, ...), by their extension. Choose the filter of another processor, or [None](cref:Meziantou.Framework.Compression.SevenZipFilter.None).

## Compress on several threads

By default, an archive is compressed on the calling thread. Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.MaxDegreeOfParallelism) to compress with LZMA2 on several threads, as the `-mmt` option of 7-Zip. The other methods still use one thread:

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

- The result does not depend on the number of threads or on the machine: the compressed data is the same for all the values other than 1. It is a bit larger than with 1 thread, because a block cannot refer to the previous ones.
- [ParallelBlockSize](cref:Meziantou.Framework.Compression.SevenZipCompressionOptions.ParallelBlockSize) sets the size of the blocks. The default is the one of 7-Zip, 4 times the dictionary: 1 MiB at level 1, 128 MiB at level 5, and 256 MiB from level 6. Content smaller than a block uses at most 2 threads, from level 5, so set smaller blocks to compress a few tens of megabytes faster. The smaller the blocks, the larger the archive.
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

In [SevenZipArchiveMode.Update](cref:Meziantou.Framework.Compression.SevenZipArchiveMode.Update), add entries with [CreateEntry](cref:Meziantou.Framework.Compression.SevenZipArchive.CreateEntry), remove them with [Delete](cref:Meziantou.Framework.Compression.SevenZipArchiveEntry.Delete), and change their times and attributes. The archive is rewritten when it is disposed: the solid blocks whose entries are all kept are copied as they are, and the entries of the other blocks are compressed again. The new entries are compressed to a temporary file until the archive is disposed, and the archive is rewritten through another temporary file, so the content is never kept in memory.
