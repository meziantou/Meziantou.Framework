---
title: Buffers and lifetime
description: Read the contents without a copy with GetBuffer and TryGetBuffer, how long the arrays stay valid, and the size limits.
---

## Get the underlying array

`TryGetBuffer` and `GetBuffer` return the contents of the stream as a single array, owned by the stream:

<!-- ref:../../tests/Meziantou.Framework.PooledMemoryStream.Tests/PooledMemoryStreamTests.cs;region=PooledMemoryStream_GetBuffer;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new PooledMemoryStream();
stream.Write("Hello"u8);

// The contents as one array, without a copy when they fit in one pooled block
Assert.True(stream.TryGetBuffer(out var buffer));
Assert.Equal("Hello"u8.ToArray(), buffer.ToArray()); // the segment is limited to Length

// GetBuffer returns the whole array: only the first Length bytes are the contents
byte[] array = stream.GetBuffer();
Assert.Equal("Hello"u8.ToArray(), array.AsSpan(0, (int)stream.Length).ToArray());
```
<!-- endref -->

- When the contents fit in one block, the methods return that block without a copy. Otherwise they consolidate the blocks into one new pooled array, which becomes the storage of the stream.
- `TryGetBuffer` always returns `true`, with an `ArraySegment<byte>` limited to `Length`.
- [GetBuffer](cref:Meziantou.Framework.PooledMemoryStream.GetBuffer) returns the whole array, which is usually larger than the contents: only the first `Length` bytes are meaningful. The stream zeroes the rest, so it never shows data of another stream. The bytes you write past `Length` yourself, through the array, can still be there after the next call.
- The array can be the source of a write to the same stream, even when the source and the destination overlap: the stream receives the bytes the source held before the write.

## How long the array stays valid

The array is owned by the stream:

- **Until the stream is disposed.** The stream never returns the array to the pool before it is disposed, so no other stream can rent it while you hold it. **Do not use it after the stream is disposed**: it may then belong to another stream.
- **While the stream keeps it as storage.** As with a `MemoryStream`, the array reflects the writes that follow, and shrinking the stream with `SetLength` or `Capacity` keeps it, so later writes overwrite it. A later [GetBuffer](cref:Meziantou.Framework.PooledMemoryStream.GetBuffer) or [TryGetBuffer](cref:Meziantou.Framework.PooledMemoryStream.TryGetBuffer) call that has to consolidate several blocks replaces it: the old array no longer reflects the contents. It stays valid for as long as you hold it, because it never goes back to the pool: the garbage collector reclaims it once you drop it.

The same rule applies to the spans and memory returned by the [`IBufferWriter<byte>` members](03-BufferWriter.md). To keep the data after the stream is disposed, copy it with `ToArray`.

The array of `GetBuffer` also stays the storage while a `CopyToAsync` call is pending. The destination never reads the array you hold: `CopyToAsync` gives it a pooled copy of the data, one part at a time, and a `GetBuffer` or `TryGetBuffer` call made during the copy returns a new array when the destination is reading the current one. Shrinking the stream and writing to it therefore updates your array, and does not change the bytes that the destination is reading.

## Cost on a growing stream

A program can append data to a stream and look at the contents after each chunk, for instance to parse a message as it arrives. As long as the data fits in the array of the previous call, the next call returns the same array without a copy. When it does not fit, the call copies the contents to an array at least twice as large. The total number of bytes copied and allocated is therefore proportional to the final length of the stream, as with a `MemoryStream`, and the array can be up to about twice as large as the contents.

The stream does not keep the arrays it replaces. If you keep them, they stay in memory.

When you only need the contents once, call [GetBuffer](cref:Meziantou.Framework.PooledMemoryStream.GetBuffer) after the last write: the stream then copies them at most once.

## Size limits

The storage is a chain of blocks, so a stream is not limited by `Array.MaxLength`: it can hold as much data as memory allows. The members that must produce a single array, `ToArray`, `GetBuffer` and `TryGetBuffer`, are still limited by it, and throw an `InvalidOperationException` on a longer stream. `Capacity` is an `int`, inherited from `MemoryStream`: for a larger stream, it returns `int.MaxValue`.

## Threads

A [PooledMemoryStream](cref:Meziantou.Framework.PooledMemoryStream) is not thread-safe, like a `MemoryStream`: use an instance from one thread at a time. The pool the streams share is thread-safe, so streams used by different threads need no synchronization.
