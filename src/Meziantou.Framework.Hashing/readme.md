# Meziantou.Framework.Hashing

Fully managed hash algorithms that the base class library does not provide, or does not provide on every platform:

| Category | Algorithms | Types |
|---|---|---|
| Password hashing and key derivation | BCrypt, Argon2d, Argon2i, Argon2id (RFC 9106) | `Bcrypt`, `Argon2` |
| Cryptographic hashes | SHA3-224/256/384/512, SHAKE128/256 (FIPS 202), cSHAKE128/256, KMAC128/256, KMACXOF128/256 (NIST SP 800-185), TurboSHAKE128/256, KT128/KT256 (KangarooTwelve, RFC 9861), BLAKE2b (RFC 7693) | `Sha3`, `Shake`, `Kmac`, `KmacXof`, `TurboShake`, `KangarooTwelve`, `Blake2b` |
| Checksums | CRC-32 (zlib, gzip, ZIP, PNG), CRC-32C (iSCSI, SCTP, Snappy), Adler-32 (RFC 1950) | `Crc32`, `Crc32C`, `Adler32` |

The types are in the `Meziantou.Framework.Hashing` namespace. The SHA-3 types of `System.Security.Cryptography` use the
cryptographic library of the operating system, which does not support them on every platform (e.g. macOS): the types of
this package work everywhere.

This package replaces `Meziantou.Framework.Bcrypt`: the BCrypt types have the same names, in the
`Meziantou.Framework.Hashing` namespace.

The implementations are tested against the test vectors of their specifications, but they have not been audited.

## BCrypt

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/BcryptTests.cs;region=Bcrypt_HashPassword;format=md-fenced-code-block;dedent=true -->
```csharp
var hash = Bcrypt.HashPassword("my password");
var ok = Bcrypt.Verify("my password", hash);
Assert.True(ok);
```
<!-- endref -->

You can select the BCrypt revision and cost (work factor):

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/BcryptTests.cs;region=Bcrypt_RevisionAndWorkFactor;format=md-fenced-code-block;dedent=true -->
```csharp
var hash = Bcrypt.HashPassword(
    password: "my password",
    workFactor: 12,
    version: BcryptVersion.Revision2B);

var shouldRehash = Bcrypt.NeedsRehash(hash, workFactor: 13, version: BcryptVersion.Revision2B);
Assert.True(shouldRehash);
```
<!-- endref -->

Supported revisions are:

- `2` (`$2$`) - verified only; salts cannot be generated
- `2a` (`$2a$`)
- `2b` (`$2b$`) - the default
- `2y` (`$2y$`) - identical to `$2b$`

`$2x$` is **not** supported. It exists only to reproduce the crypt_blowfish sign-extension bug, which
this library does not emulate, so hashing or verifying a `$2x$` hash throws `NotSupportedException`
rather than silently mis-verifying passwords that contain non-ASCII characters. `ParseHash` still
reads `$2x$` hashes so you can find them in an existing database and re-hash those passwords.

BCrypt processes passwords as UTF-8 and uses at most 72 bytes: `IsPasswordTruncated` tells whether a password is longer.
`HashPassword` rejects a password that contains a NUL character, where other implementations end the password.

## Argon2

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Argon2Tests.cs;region=Argon2_HashPassword;format=md-fenced-code-block;dedent=true -->
```csharp
// Argon2id with 64 MiB of memory, 3 passes and 4 lanes: "$argon2id$v=19$m=65536,t=3,p=4$<salt>$<tag>"
var hash = Argon2.HashPassword("my password");

// The parameters come from the hash: reject the hashes that need more than 256 MiB of memory or 10 passes
var ok = Argon2.Verify("my password", hash, maxMemorySizeInKiB: 256 * 1024, maxPasses: 10);
Assert.True(ok);
```
<!-- endref -->

`NeedsRehash` tells whether a hash should be replaced to use new parameters, and `ParseHash` reads the parameters of a hash.

`DeriveBytes` returns the tag alone, for instance to use it as a key. The computation can use several threads
(`maxDegreeOfParallelism`) and be canceled.

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Argon2Tests.cs;region=Argon2_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
// A random salt of 16 bytes, stored next to the hash
var salt = RandomNumberGenerator.GetBytes(16);

// RFC 9106 section 4: Argon2id with 64 MiB of memory, 3 passes and 4 lanes
var hash = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32);

// To verify a password, compute the hash with the same parameters and compare in constant time
var other = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32);
Assert.True(CryptographicOperations.FixedTimeEquals(hash, other));
```
<!-- endref -->

## SHA-3 and SHAKE

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/KeccakTests.cs;region=Sha3_Usage;format=md-fenced-code-block;dedent=true -->
```csharp
var digest = Sha3.HashData(256, "abc"u8);
Assert.Equal("3a985da74fe225b2045c172d6bd390bd855f086e3e9d525b46bfe24511431532", Convert.ToHexStringLower(digest));
```
<!-- endref -->

SHAKE is an extendable-output function: the output can have any length. Pass a function name or a customization string
to compute cSHAKE.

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

`Kmac`, `KmacXof`, `TurboShake` and `KangarooTwelve` have the same shape: a `HashData` method that returns an array of the
requested length, and an overload that fills a buffer.

Every cryptographic hash function can also hash a stream, or data in several parts:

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

## BLAKE2b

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

With a key, BLAKE2b is a message authentication code. It also takes a salt and a personalization string:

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

## Checksums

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

The checksums, `Argon2`, `KangarooTwelve` and, on Arm64 processors with the SHA-3 instructions, the other functions based on
Keccak use the vector instructions of the processor when they are available.
