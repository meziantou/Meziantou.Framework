---
title: Cryptographic hashes
description: Compute SHA-3, SHAKE and cSHAKE, authenticate messages with KMAC or BLAKE2b, use TurboSHAKE and KangarooTwelve, and hash streams.
---

The cryptographic hash functions of the package have the same shape:

- Static `HashData` methods hash data in one call. Each one has an overload that returns a new array, and one that writes into a `Span<byte>` you provide.
- `HashData` and `HashDataAsync` overloads hash the content of a `Stream`.
- Each type can be instantiated, to append the data in several calls. Instances are not thread-safe.

## SHA-3

[Sha3.HashData](cref:Meziantou.Framework.Hashing.Sha3.HashData) computes SHA3-224, SHA3-256, SHA3-384 or SHA3-512, selected by the size of the digest in bits:

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=Sha3_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var digest = Sha3.HashData(256, "abc"u8);
Assert.Equal("3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532", Convert.ToHexStringLower(digest));
```
<!-- endref -->

Another size throws an `ArgumentOutOfRangeException`. The overload that writes into a span requires a span of exactly the size of the digest.

## Hash a stream, or data in several parts

Use a stream to hash a large file: the data is never loaded in memory as a whole, and can be larger than 2 GiB. The stream is read from its current position to its end, and is not closed.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=HashData_Stream;format=md-fenced-code-block;dedent=true -->
```csharp
using var stream = new MemoryStream([1, 2, 3, 4, 5]);

// The stream is read from its current position to its end, and never loaded in memory as a whole
stream.Position = 2;
var digest = Sha3.HashData(256, stream);
Assert.Equal(Sha3.HashData(256, [3, 4, 5]), digest);

// The same digest, with the data appended in several parts
var sha3 = new Sha3(256);
sha3.AppendData([3]);
sha3.AppendData([4, 5]);
Assert.Equal(digest, sha3.GetHashAndReset());
```
<!-- endref -->

With an instance, `AppendData` adds data, and `GetHashAndReset` returns the result and restarts the computation, so the instance can hash other data. The extendable-output functions ([Shake](cref:Meziantou.Framework.Hashing.Shake), [KmacXof](cref:Meziantou.Framework.Hashing.KmacXof), [TurboShake](cref:Meziantou.Framework.Hashing.TurboShake) and [KangarooTwelve](cref:Meziantou.Framework.Hashing.KangarooTwelve)) also have a `Read` method, described below.

## SHAKE: an output of any length

SHAKE128 and SHAKE256 are extendable-output functions: you choose the length of the output, and a shorter output is a prefix of a longer one. The first parameter is the security strength in bits, 128 or 256.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=Shake_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// SHAKE256 of "abc", 32 bytes of output
var output = Shake.HashData(256, "abc"u8, outputLength: 32);

// The same output, with the data appended and the output read in several parts
var shake = new Shake(256);
shake.AppendData("a"u8);
shake.AppendData("bc"u8);
var first = new byte[16];
var second = new byte[16];
shake.Read(first);
shake.Read(second);
Assert.Equal(output, first.Concat(second).ToArray());
```
<!-- endref -->

With an instance, [AppendData](cref:Meziantou.Framework.Hashing.Shake.AppendData) adds data and [Read](cref:Meziantou.Framework.Hashing.Shake.Read) (or [ReadByte](cref:Meziantou.Framework.Hashing.Shake.ReadByte)) reads the next bytes of the output. The first read ends the input: [AppendData](cref:Meziantou.Framework.Hashing.Shake.AppendData) then throws an `InvalidOperationException` until you call [Reset](cref:Meziantou.Framework.Hashing.Shake.Reset), which discards the input and the output.

## cSHAKE: separate the uses of a function

Pass a customization string to compute cSHAKE: two parts of an application that hash the same data with different customization strings get unrelated outputs.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=Shake_Customization;format=md-fenced-code-block;dedent=true -->
```csharp
// cSHAKE: the customization string separates the outputs of two uses of the same function
var signing = Shake.HashData(256, "abc"u8, outputLength: 32, customization: "Email Signature"u8);
var plain = Shake.HashData(256, "abc"u8, outputLength: 32);
Assert.NotEqual(plain, signing);

// A shorter output is a prefix of a longer one
var longer = Shake.HashData(256, "abc"u8, outputLength: 64, customization: "Email Signature"u8);
Assert.Equal(signing, longer.AsSpan(0, 32).ToArray());
```
<!-- endref -->

The `functionName` parameter is reserved for the functions defined by NIST, and is usually left empty. cSHAKE with an empty function name and an empty customization string is SHAKE.

## KMAC: authenticate a message

KMAC128 and KMAC256 compute a message authentication code from a key: only the holders of the key can compute the code of a message, so a valid code proves that the message was not changed.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=Kmac_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var key = RandomNumberGenerator.GetBytes(32);
var message = "the message to authenticate"u8;

// KMAC256 with a code of 32 bytes and a customization string
var code = Kmac.HashData(256, key, message, outputLength: 32, customization: "My Application"u8);

// To verify a message, compute the code again and compare in constant time
var expected = Kmac.HashData(256, key, message, outputLength: 32, customization: "My Application"u8);
Assert.True(CryptographicOperations.FixedTimeEquals(code, expected));

// The length is part of the input: a shorter code is not a prefix of a longer one
var shorter = Kmac.HashData(256, key, message, outputLength: 16, customization: "My Application"u8);
Assert.NotEqual(code.AsSpan(0, 16).ToArray(), shorter);
```
<!-- endref -->

Compare codes with `CryptographicOperations.FixedTimeEquals`, which takes the same time whatever the position of the first difference. The length of the code is part of the input of KMAC: unlike SHAKE, a shorter code is not a prefix of a longer one. An empty code would match any message, so its length must be at least 1.

Dispose the instances of [Kmac](cref:Meziantou.Framework.Hashing.Kmac) to clear the key from the memory.

### KMACXOF: an output of any length

KMACXOF128 and KMACXOF256 ([KmacXof](cref:Meziantou.Framework.Hashing.KmacXof)) are the extendable-output versions of KMAC: a shorter output is a prefix of a longer one, and the length does not have to be known before the output is read. Use them to derive keys or random-looking data from a key. They do not give the same output as KMAC.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=KmacXof_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var key = RandomNumberGenerator.GetBytes(32);

// KMACXOF256: read as many bytes as needed. The length does not have to be known in advance.
using var kmac = new KmacXof(256, key, customization: "Key derivation"u8);
kmac.AppendData("context"u8);
var encryptionKey = new byte[32];
var authenticationKey = new byte[32];
kmac.Read(encryptionKey);
kmac.Read(authenticationKey);

// A shorter output is a prefix of a longer one
var output = KmacXof.HashData(256, key, "context"u8, outputLength: 64, customization: "Key derivation"u8);
Assert.Equal(output, encryptionKey.Concat(authenticationKey).ToArray());
```
<!-- endref -->

## TurboSHAKE and KangarooTwelve

TurboSHAKE128 and TurboSHAKE256 (RFC 9861) are SHAKE with 12 rounds of the permutation instead of 24, which makes them faster. KT128 and KT256 (KangarooTwelve) build a tree hash over TurboSHAKE: the data is split in chunks of 8 KiB, whose hashes are combined. Several chunks are hashed at the same time with the vector instructions of the processor, which makes KangarooTwelve the fastest cryptographic hash function of the package on large data. Both are extendable-output functions.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=TurboShake_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// TurboSHAKE128, 32 bytes of output
var turboShake = TurboShake.HashData(128, "abc"u8, outputLength: 32);
Assert.HasCount(32, turboShake);

// A domain separation byte (0x01 to 0x7F) gives another, independent function
var otherDomain = TurboShake.HashData(128, "abc"u8, outputLength: 32, domainSeparation: 0x0B);
Assert.NotEqual(turboShake, otherDomain);

// KT128 (KangarooTwelve), with an optional customization string
var kt128 = KangarooTwelve.HashData(128, "abc"u8, outputLength: 32, customization: "My Application"u8);
Assert.HasCount(32, kt128);
```
<!-- endref -->

The domain separation byte of TurboSHAKE ranges from `0x01` to `0x7F`, and defaults to [TurboShake.DefaultDomainSeparation](cref:Meziantou.Framework.Hashing.TurboShake.DefaultDomainSeparation) (`0x1F`). KangarooTwelve takes a customization string instead.

## BLAKE2b

[Blake2b](cref:Meziantou.Framework.Hashing.Blake2b) computes BLAKE2b (RFC 7693), with a digest of 1 to 64 bytes ([Blake2b.MaxHashSize](cref:Meziantou.Framework.Hashing.Blake2b.MaxHashSize), the default):

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Blake2bTests.cs;region=Blake2b_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// A digest of 32 bytes (BLAKE2b-256); the default size is 64 bytes (BLAKE2b-512)
var digest = Blake2b.HashData("abc"u8, hashSize: 32);

// The same digest, with the data appended in several parts
using var blake2b = new Blake2b(hashSize: 32);
blake2b.AppendData("a"u8);
blake2b.AppendData("bc"u8);
Assert.Equal(digest, blake2b.GetHashAndReset());
```
<!-- endref -->

[GetHashAndReset](cref:Meziantou.Framework.Hashing.Blake2b.GetHashAndReset) returns the digest of the appended data and restarts the computation, so the instance can hash other data.

### Key, salt and personalization

With a key of up to 64 bytes ([Blake2b.MaxKeySize](cref:Meziantou.Framework.Hashing.Blake2b.MaxKeySize)), BLAKE2b is a message authentication code, like KMAC:

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Blake2bTests.cs;region=Blake2b_Keyed;format=md-fenced-code-block;dedent=true -->
```csharp
var key = RandomNumberGenerator.GetBytes(32);
var message = "the message to authenticate"u8;

// A code of 32 bytes. The personalization string separates the uses of the same key (at most 16 bytes).
var code = Blake2b.HashData(message, hashSize: 32, key, personalization: "My Application"u8);

// To verify a message, compute the code again and compare in constant time
var expected = Blake2b.HashData(message, hashSize: 32, key, personalization: "My Application"u8);
Assert.True(CryptographicOperations.FixedTimeEquals(code, expected));
```
<!-- endref -->

- `salt` and `personalization` have up to 16 bytes each. A shorter value is padded with zeros, so two values that only differ by zeros at their end are the same.
- The size of the digest is part of the input: a shorter code is not a prefix of a longer one.
- The constructor takes the same parameters, and [GetHashAndReset](cref:Meziantou.Framework.Hashing.Blake2b.GetHashAndReset) keeps them for the next message. Dispose the instance to clear the key from the memory.

BLAKE2b is not a password hash: the salt does not make it slow to compute. Use [Argon2](04-Argon2.md) or [BCrypt](03-Bcrypt.md) for passwords.
