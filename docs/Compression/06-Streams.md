---
title: Compressed streams
description: Compress and decompress XZ, LZMA, lzip and bzip2 data, and decompress Unix compress data, like GZipStream.
---

[XzStream](cref:Meziantou.Framework.Compression.XzStream), [LzmaStream](cref:Meziantou.Framework.Compression.LzmaStream), [LZipStream](cref:Meziantou.Framework.Compression.LZipStream) and [BZip2Stream](cref:Meziantou.Framework.Compression.BZip2Stream) work like `GZipStream`: create them with `CompressionMode.Decompress` to read, or with a `CompressionLevel` or their options to write, and dispose them to finish the compressed data.

## XZ

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/XzStreamTests.cs;region=XzStream_RoundTrip;format=md-fenced-code-block;dedent=true -->
```csharp
var data = "Hello, XZ! Hello, XZ! Hello, XZ!"u8.ToArray();

using var compressed = new MemoryStream();
using (var xz = new XzStream(compressed, new XzCompressionOptions { Preset = 9, Check = XzCheck.Sha256 }, leaveOpen: true))
{
    xz.Write(data);
}

compressed.Position = 0;
using var decompress = new XzStream(compressed, CompressionMode.Decompress);
using var result = new MemoryStream();
decompress.CopyTo(result);
Assert.Equal(data, result.ToArray());
```
<!-- endref -->

[XzCompressionOptions](cref:Meziantou.Framework.Compression.XzCompressionOptions) sets the preset (0 to 9, as `xz -0` to `xz -9`), the dictionary size, the integrity check ([XzCheck](cref:Meziantou.Framework.Compression.XzCheck): CRC-64 by default) and the size of the blocks. Decompressing reads the files of several streams (`cat a.xz b.xz`), checks the integrity checks, and applies the filters of the file (x86, ARM, ARM64, RISC-V, Delta, ...).

Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.XzCompressionOptions.MaxDegreeOfParallelism) to compress blocks on several threads, as `xz --threads`:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/XzStreamTests.cs;region=XzStream_Parallel;format=md-fenced-code-block;dedent=true -->
```csharp
var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, XZ!\n", 300_000)));
var options = new XzCompressionOptions
{
    MaxDegreeOfParallelism = -1, // One thread per processor
    BlockSize = 1024 * 1024, // Each block of 1 MiB can be compressed on its own thread
};

using var compressed = new MemoryStream();
using (var xz = new XzStream(compressed, options, leaveOpen: true))
{
    xz.Write(data);
}
```
<!-- endref -->

The blocks are compressed independently, so the output is a bit larger, and it is the same for all the values other than 1. Without a [BlockSize](cref:Meziantou.Framework.Compression.XzCompressionOptions.BlockSize), the blocks are 3 times the size of the dictionary (24 MiB for the preset 6): use smaller blocks to compress small data on more threads. Data that fits in one block uses at most 4 threads, from the preset 4. The blocks are kept in memory until they are compressed, and [Flush](cref:Meziantou.Framework.Compression.XzStream.Flush) ends the current block, so avoid calling it often. From the preset 4, a block uses 2 threads: prefer an even number. The number of blocks compressed at the same time is reduced to use at most about half of the memory available to the process. The header of each block has its size, so the blocks can also be decompressed in parallel.

[Filters](cref:Meziantou.Framework.Compression.XzCompressionOptions.Filters) transforms the data before the compression, as the filters of `xz`: a branch filter for the executables of an architecture (`XzFilter.X86`, `XzFilter.Arm64`, ...), or a delta filter for tables of numbers, audio samples and uncompressed images. Up to 3 filters can follow each other. They only help the data they are made for:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/XzStreamTests.cs;region=XzStream_Filters;format=md-fenced-code-block;dedent=true -->
```csharp
// 16-bit samples: a value is close to the previous one, 2 bytes before
var samples = new byte[20_000];
for (var i = 0; i < samples.Length; i += 2)
{
    BitConverter.TryWriteBytes(samples.AsSpan(i), (short)(10_000 * Math.Sin(i / 1000.0)));
}

var options = new XzCompressionOptions { Filters = [XzFilter.Delta(2)] };
using var compressed = new MemoryStream();
using (var xz = new XzStream(compressed, options, leaveOpen: true))
{
    xz.Write(samples);
}
```
<!-- endref -->

[Flush](cref:Meziantou.Framework.Compression.XzStream.Flush) writes the data so far in a form that can be decompressed, such as the messages of a connection. Each flush makes the output larger. With a branch filter, it ends the current block.

### Decompression options

[XzDecompressionOptions](cref:Meziantou.Framework.Compression.XzDecompressionOptions) changes how the data is decompressed:

- [MaxMemoryUsage](cref:Meziantou.Framework.Compression.XzDecompressionOptions.MaxMemoryUsage) limits the memory of the dictionaries, whose size comes from the data (2 GiB by default): see [Untrusted archives](07-Security.md).
- [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.XzDecompressionOptions.MaxDegreeOfParallelism) decompresses the blocks on several threads. Only the blocks whose header has their sizes can be decompressed in parallel: the ones written with [XzCompressionOptions.MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.XzCompressionOptions.MaxDegreeOfParallelism) or by `xz --threads`. The blocks being decompressed are kept in memory, and `MaxMemoryUsage` applies to their total. A read may wait for the next blocks before it returns the first one, so keep the default, 1, to read a connection that sends the data little by little.
- [EnableSeeking](cref:Meziantou.Framework.Compression.XzDecompressionOptions.EnableSeeking) makes the stream seekable when the base stream is: see below.
- [ThrowOnUnsupportedCheck](cref:Meziantou.Framework.Compression.XzDecompressionOptions.ThrowOnUnsupportedCheck) rejects the data whose integrity check has an unknown type. By default, such data is decompressed without being verified, and nothing reports it (`xz` prints a warning).

### Random access

The index at the end of the XZ data gives the position of the blocks. With `EnableSeeking`, the stream supports `Length`, `Position` and `Seek`, and a read decompresses the block that contains the position, from the start of the block:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/LzmaDecompressionTests.cs;region=XzStream_Seek;format=md-fenced-code-block;dedent=true -->
```csharp
var data = new byte[5_000_000];
Random.Shared.NextBytes(data);

using var compressed = new MemoryStream();
using (var xz = new XzStream(compressed, new XzCompressionOptions { Preset = 1, BlockSize = 1024 * 1024 }, leaveOpen: true))
{
    xz.Write(data);
}

compressed.Position = 0;
using var decompress = new XzStream(compressed, new XzDecompressionOptions { EnableSeeking = true });
Assert.Equal(data.Length, decompress.Length);

// Only the block of 1 MiB that contains the position is decompressed
decompress.Position = 4_000_000;
Assert.Equal(data[4_000_000], decompress.ReadByte());
```
<!-- endref -->

Write blocks that are small enough with [BlockSize](cref:Meziantou.Framework.Compression.XzCompressionOptions.BlockSize): data of a single block, which is the default, is decompressed from the start each time the position moves backward. The integrity check of a block is verified only when the block is read to its end. `MaxDegreeOfParallelism` is ignored when the stream is seekable.

## bzip2

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/BZip2StreamTests.cs;region=BZip2Stream_RoundTrip;format=md-fenced-code-block;dedent=true -->
```csharp
var data = "Hello, bzip2! Hello, bzip2!"u8.ToArray();

using var compressed = new MemoryStream();
using (var bzip2 = new BZip2Stream(compressed, new BZip2CompressionOptions { BlockSize = 9 }, leaveOpen: true))
{
    bzip2.Write(data);
}

compressed.Position = 0;
using var decompress = new BZip2Stream(compressed, CompressionMode.Decompress);
using var result = new MemoryStream();
decompress.CopyTo(result);
Assert.Equal(data, result.ToArray());
```
<!-- endref -->

The block size of [BZip2CompressionOptions](cref:Meziantou.Framework.Compression.BZip2CompressionOptions) is 1 to 9, as `bzip2 -1` to `bzip2 -9`. Decompressing reads the files of several streams, such as the files of `pbzip2`.

Set [MaxDegreeOfParallelism](cref:Meziantou.Framework.Compression.BZip2CompressionOptions.MaxDegreeOfParallelism) to compress the blocks on several threads:

<!-- ref:../../tests/Meziantou.Framework.Compression.Tests/BZip2StreamTests.cs;region=BZip2Stream_Parallel;format=md-fenced-code-block;dedent=true -->
```csharp
var data = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("Hello, bzip2!\n", 300_000)));
var options = new BZip2CompressionOptions
{
    MaxDegreeOfParallelism = -1, // One thread per processor
};

using var compressed = new MemoryStream();
using (var bzip2 = new BZip2Stream(compressed, options, leaveOpen: true))
{
    bzip2.Write(data);
}
```
<!-- endref -->

The output is the same for all the values, because the blocks of bzip2 are always independent. At most 2 blocks per thread are in memory, and each thread uses up to 23 MiB for the blocks of 900 kB. The number of threads is reduced to use at most about half of the memory available to the process. [Flush](cref:Meziantou.Framework.Compression.BZip2Stream.Flush) writes the full blocks only, so it does not change the output either.

As `bzip2`, decompressing ignores the data after the last stream, such as padding. It throws an `InvalidDataException` when these data are another stream that is truncated or whose header is damaged, whereas `bzip2` ignores the streams after a damaged header with a warning.

## LZMA and lzip

[LzmaStream](cref:Meziantou.Framework.Compression.LzmaStream) reads and writes the `.lzma` files of the LZMA SDK and of `xz --format=lzma`, and [LZipStream](cref:Meziantou.Framework.Compression.LZipStream) the `.lz` files of lzip. Their options are [LzmaCompressionOptions](cref:Meziantou.Framework.Compression.LzmaCompressionOptions) and [LZipCompressionOptions](cref:Meziantou.Framework.Compression.LZipCompressionOptions) to compress, and [LzmaDecompressionOptions](cref:Meziantou.Framework.Compression.LzmaDecompressionOptions) and [LZipDecompressionOptions](cref:Meziantou.Framework.Compression.LZipDecompressionOptions), which limit the memory, to decompress. These formats cannot be decompressed up to a flush: the data can be read to its end once the stream is disposed.

Data after the end of a `.lzma` file is ignored. Set [ThrowOnTrailingData](cref:Meziantou.Framework.Compression.LzmaDecompressionOptions.ThrowOnTrailingData) to reject it, as `xz` does. Data after the last member of a `.lz` file is ignored, as `lzip` does.

`xz` only decompresses the `.lzma` files whose `LiteralContextBits + LiteralPositionBits` is at most 4. The LZMA SDK and 7-Zip accept the other values.

## Unix compress

[UnixCompressStream](cref:Meziantou.Framework.Compression.UnixCompressStream) decompresses the `.Z` files of the `compress` command. It cannot compress.

The files of `compress -b 9` depend on the version of `compress`: when the table is full, the codes grow to 10 bits, as `gzip` and 7-Zip expect, or stay at 9 bits from ncompress 5.1. The files of ncompress 5.1 and later throw an `InvalidDataException`, as with `gzip` and 7-Zip: nothing tells them from the files of ncompress 4.2.4 to 5.0, which are damaged with this option. The other widths (10 to 16, the default) are the same in all the versions.

The `.Z` format has no end marker, no length and no checksum, so `UnixCompressStream` cannot tell that data are truncated: it returns the content up to the cut, then the end of the stream, as `uncompress` does. The same applies to a `.tar.Z` archive. Compare the length or the hash of the file with the ones its source gives when it must be complete.

## Truncated data

[XzStream](cref:Meziantou.Framework.Compression.XzStream), [LzmaStream](cref:Meziantou.Framework.Compression.LzmaStream), [LZipStream](cref:Meziantou.Framework.Compression.LZipStream) and [BZip2Stream](cref:Meziantou.Framework.Compression.BZip2Stream) throw an `InvalidDataException` when the data end before the end of a compressed stream. The content that precedes the cut can be returned first, so do not use it before the end of the stream is reached. Only a cut exactly between two streams that follow each other (`cat a.xz b.xz`) is not reported, because the file is still valid. See [Truncated files](02-GettingStarted.md#truncated-files) for the archives.

By default, the `DeflateStream`, `ZLibStream`, `GZipStream` and `BrotliStream` of .NET return a normal end of stream for truncated data. When your application uses them directly, call `AppContext.SetSwitch("System.IO.Compression.UseStrictValidation", true)` at its start, before it uses one of them, so that they throw an `InvalidDataException`. The switch applies to the whole application, and some servers never end the compressed data they send, so check the HTTP responses that your application decompresses. The library neither sets this switch nor needs it: it reports the truncated archives, `.tar.gz` included, in both cases.

## Asynchronous reads

`ReadAsync` of all these streams never reads the base stream synchronously, so they can decompress the body of an HTTP request. A read waits for the base stream only when no data can be decompressed from what was already received. After an `IOException` or a cancellation of a read of the base stream, the next read continues where the previous one stopped; after an `InvalidDataException`, the next reads throw the same exception.

## Asynchronous and interrupted writes

The constructors of `XzStream`, `LzmaStream`, `LZipStream` and `BZip2Stream` do not write to the base stream. `WriteAsync`, `FlushAsync` and `DisposeAsync` only write to it asynchronously, so it can be a stream that refuses synchronous calls, such as the body of an ASP.NET Core response. The compression itself runs on the calling thread, and on other ones when `MaxDegreeOfParallelism` is not 1. A large write is compressed and written by parts.

When a write to the base stream fails, or is canceled after it started, the compressed data misses a part. The next writes throw an `IOException`, and disposing the stream does not write the end of the data, so that the result is not mistaken for a complete file.
