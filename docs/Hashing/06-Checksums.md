---
title: Checksums
description: Compute the CRC-32 of zlib, gzip, ZIP and PNG, the CRC-32C of iSCSI, and the Adler-32 of zlib, in one call or in several parts.
---

Checksums detect accidental changes, such as a corrupted file or a truncated download. They are fast, but they do not protect against deliberate changes: anyone can compute the checksum of modified data. Use a [cryptographic hash](05-CryptographicHashes.md) for that.

## CRC-32

[Crc32](cref:Meziantou.Framework.Hashing.Crc32) computes the CRC-32 of ISO 3309 (CRC-32/ISO-HDLC): the CRC of zlib, gzip, ZIP, PNG and Ethernet.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/ChecksumTests.cs;region=Crc32_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var crc = Crc32.Compute("123456789"u8);
Assert.Equal(0xCBF43926u, crc);

// The CRC of data received in several parts
var running = Crc32.Compute("1234"u8);
running = Crc32.Append(running, "56789"u8);
Assert.Equal(crc, running);
```
<!-- endref -->

- `Compute(data)` returns the CRC-32 of the data, 0 for empty data.
- `Append(crc, data)` returns the CRC-32 of the data that `crc` covers followed by `data`: `Append(Compute(a), b)` is `Compute(a + b)`. Start from 0 when there is no preceding data. Use it for data that arrives in several parts, such as the buffers read from a stream.

## CRC-32C

[Crc32C](cref:Meziantou.Framework.Hashing.Crc32C) computes the CRC-32C (Castagnoli, CRC-32/ISCSI): the CRC of iSCSI, SCTP, ext4, Btrfs and the framing format of Snappy. It uses another polynomial than CRC-32, so the two functions give different values for the same data: use the one that the format or the protocol requires.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/ChecksumTests.cs;region=Crc32C_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var crc = Crc32C.Compute("123456789"u8);
Assert.Equal(0xE3069283u, crc);

// The CRC of data received in several parts
var running = Crc32C.Compute("1234"u8);
running = Crc32C.Append(running, "56789"u8);
Assert.Equal(crc, running);
```
<!-- endref -->

[Compute](cref:Meziantou.Framework.Hashing.Crc32C.Compute) and [Append](cref:Meziantou.Framework.Hashing.Crc32C.Append) work like the ones of [Crc32](cref:Meziantou.Framework.Hashing.Crc32). Some formats store a transformed value: for instance, the framing format of Snappy rotates the CRC-32C and adds a constant to it ("masked" checksum), which the application has to do.

## Adler-32

[Adler32](cref:Meziantou.Framework.Hashing.Adler32) computes the Adler-32 checksum of RFC 1950: the checksum of zlib streams.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/ChecksumTests.cs;region=Adler32_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var checksum = Adler32.Compute("Wikipedia"u8);
Assert.Equal(0x11E60398u, checksum);

// The checksum of data received in several parts
var running = Adler32.Compute("Wiki"u8);
running = Adler32.Append(running, "pedia"u8);
Assert.Equal(checksum, running);
```
<!-- endref -->

[Compute](cref:Meziantou.Framework.Hashing.Adler32.Compute) and [Append](cref:Meziantou.Framework.Hashing.Adler32.Append) work like the ones of [Crc32](cref:Meziantou.Framework.Hashing.Crc32), except that the checksum of empty data is 1: start from 1 when there is no preceding data.

## Performance

The checksums use the instructions of the processor when they are available: the carry-less multiplication of Arm64 (PMULL) and x64 (PCLMULQDQ, VPCLMULQDQ) processors for [Crc32](cref:Meziantou.Framework.Hashing.Crc32) and [Crc32C](cref:Meziantou.Framework.Hashing.Crc32C), their CRC instructions (Arm64 for both, SSE4.2 on x64 for [Crc32C](cref:Meziantou.Framework.Hashing.Crc32C)), and the vector instructions (AdvSimd, AVX-512, AVX2, SSSE3) for [Adler32](cref:Meziantou.Framework.Hashing.Adler32). Every path computes the same value. Pass large buffers rather than a few bytes at a time to benefit from them.

On x64 processors with 256-bit or 512-bit vectors (VPCLMULQDQ, AVX-512), [Crc32](cref:Meziantou.Framework.Hashing.Crc32) and [Crc32C](cref:Meziantou.Framework.Hashing.Crc32C) process 128 or 256 bytes per step, and [Adler32](cref:Meziantou.Framework.Hashing.Adler32) processes 64 bytes per step. On Arm64 processors, the CRCs process 128 bytes per step from 256 bytes. The CRC instructions are used alone for short inputs, where they are faster.
