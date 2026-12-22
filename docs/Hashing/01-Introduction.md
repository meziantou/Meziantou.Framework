---
title: Introduction
description: Fully managed hash algorithms that work on every platform, from password hashing to checksums.
---

`Meziantou.Framework.Hashing` provides hash algorithms that the base class library does not provide, or does not provide on every platform. Every algorithm is implemented in managed code: it gives the same result on Windows, Linux, macOS and every other platform .NET runs on, without depending on the cryptographic library of the operating system.

For instance, the SHA-3 types of `System.Security.Cryptography` use the cryptographic library of the operating system, which does not support them everywhere (macOS among others). The [Sha3](cref:Meziantou.Framework.Hashing.Sha3) type of this package works everywhere.

## What you can do with it

| Task | Algorithms | Types | Page |
| --- | --- | --- | --- |
| Store passwords | BCrypt | [Bcrypt](cref:Meziantou.Framework.Hashing.Bcrypt) | [BCrypt](03-Bcrypt.md) |
| Store passwords, derive keys from passwords | Argon2d, Argon2i, Argon2id (RFC 9106) | [Argon2](cref:Meziantou.Framework.Hashing.Argon2) | [Argon2](04-Argon2.md) |
| Hash data, authenticate messages | SHA3-224/256/384/512, SHAKE128/256, cSHAKE128/256, KMAC128/256, KMACXOF128/256, TurboSHAKE128/256, KT128/KT256, BLAKE2b | [Sha3](cref:Meziantou.Framework.Hashing.Sha3), [Shake](cref:Meziantou.Framework.Hashing.Shake), [Kmac](cref:Meziantou.Framework.Hashing.Kmac), [KmacXof](cref:Meziantou.Framework.Hashing.KmacXof), [TurboShake](cref:Meziantou.Framework.Hashing.TurboShake), [KangarooTwelve](cref:Meziantou.Framework.Hashing.KangarooTwelve), [Blake2b](cref:Meziantou.Framework.Hashing.Blake2b) | [Cryptographic hashes](05-CryptographicHashes.md) |
| Detect accidental changes | CRC-32 (zlib, gzip, ZIP, PNG), CRC-32C (iSCSI, SCTP, Snappy), Adler-32 (zlib) | [Crc32](cref:Meziantou.Framework.Hashing.Crc32), [Crc32C](cref:Meziantou.Framework.Hashing.Crc32C), [Adler32](cref:Meziantou.Framework.Hashing.Adler32) | [Checksums](06-Checksums.md) |

## Things to know

- The implementations are tested against the test vectors of their specifications, but they have not been audited.
- The package replaces `Meziantou.Framework.Bcrypt`: the BCrypt types keep their names, in the [Meziantou.Framework.Hashing](cref:Meziantou.Framework.Hashing) namespace.
- The checksums, [Argon2](cref:Meziantou.Framework.Hashing.Argon2), [KangarooTwelve](cref:Meziantou.Framework.Hashing.KangarooTwelve) and, on Arm64 processors with the SHA-3 instructions, the other functions based on Keccak use the vector instructions of the processor when they are available. The result is the same without them.
- The keys, the passwords and the intermediate states that depend on them are cleared from the memory after each computation. The copies that the application or the runtime makes, such as the `string` of a password, are not.

## Namespace

Every type is in the [Meziantou.Framework.Hashing](cref:Meziantou.Framework.Hashing) namespace.

## Next steps

- [Getting started](02-GettingStarted.md): install the package and compute your first hashes.
- [BCrypt](03-Bcrypt.md): hash and verify passwords.
