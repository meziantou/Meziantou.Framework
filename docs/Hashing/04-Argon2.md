---
title: Argon2
description: Hash passwords and derive keys with Argon2id, choose the memory, the passes and the parallelism, and upgrade existing hashes.
---

Argon2 (RFC 9106) hashes a password, or derives a key from it. Its cost is set by an amount of memory as well as a number of passes, which makes guessing passwords on dedicated hardware expensive. RFC 9106 recommends the Argon2id variant.

## Hash and verify a password

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Argon2Tests.cs;region=Argon2_HashPassword;format=md-fenced-code-block;dedent=true -->
```csharp
// Argon2id with 64 MiB of memory, 3 passes and 4 lanes: "$argon2id$v=19$m=65536,t=3,p=4$<salt>$<tag>"
var hash = Argon2.HashPassword("my password");

// The parameters come from the hash: reject the hashes that need more than 256 MiB of memory or 10 passes
var ok = Argon2.Verify("my password", hash, maxMemorySizeInKiB: 256 * 1024, maxPasses: 10);
Assert.True(ok);
```
<!-- endref -->

- [HashPassword](cref:Meziantou.Framework.Hashing.Argon2.HashPassword) generates a random salt of 16 bytes for each call, and returns a string that contains the variant, the version, the parameters, the salt and the tag (the hash). It is the format of the reference implementation, that most libraries read. Store it as it is.
- The default parameters are the second option RFC 9106 recommends: Argon2id with 64 MiB of memory, 3 passes and 4 lanes.
- [Verify](cref:Meziantou.Framework.Hashing.Argon2.Verify) reads the parameters from the hash. You must give the highest memory size and number of passes to accept, because a party that can write the stored hashes could otherwise exhaust the memory or the CPU of the server. A hash above them, or that is not valid, returns `false` without being computed.
- Give the `secret` parameter to use a pepper: a secret value kept outside the database. The hash does not contain it, so [Verify](cref:Meziantou.Framework.Hashing.Argon2.Verify) needs the same value.
- The password is hashed as UTF-8. [HashPassword](cref:Meziantou.Framework.Hashing.Argon2.HashPassword) throws an `ArgumentException` for a password with an unpaired surrogate, which cannot be encoded, and [Verify](cref:Meziantou.Framework.Hashing.Argon2.Verify) returns `false`.

## Upgrade the stored hashes

[NeedsRehash](cref:Meziantou.Framework.Hashing.Argon2.NeedsRehash) tells whether a hash should be replaced to use new parameters, the default ones unless you pass others. Call it when the user signs in, the only moment the application knows the password:

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Argon2Tests.cs;region=Argon2_NeedsRehash;format=md-fenced-code-block;dedent=true -->
```csharp
var password = "my password";

// The hash stored for the user, created with weaker parameters than the default ones
var hash = Argon2.HashPassword(password, memorySizeInKiB: 19 * 1024, passes: 2, parallelism: 1);

if (Argon2.Verify(password, hash, maxMemorySizeInKiB: 256 * 1024, maxPasses: 10) && Argon2.NeedsRehash(hash))
{
    // The password is correct: this is the only moment the application knows it, so replace the hash now
    hash = Argon2.HashPassword(password);
}

var info = Argon2.ParseHash(hash);
Assert.Equal(64 * 1024, info.MemorySizeInKiB);
Assert.Equal(3, info.Passes);
```
<!-- endref -->

The cost of a hash is its memory size multiplied by its number of passes. A hash whose cost is lower than the desired one is replaced, and a hash whose cost is higher is kept, because the new hash would be easier to attack. When the costs are the same, a hash that uses less memory, another variant or the old version of Argon2 is replaced.

[ParseHash](cref:Meziantou.Framework.Hashing.Argon2.ParseHash) returns the variant, the version and the parameters of a hash ([Argon2HashInfo](cref:Meziantou.Framework.Hashing.Argon2HashInfo)), and throws a `FormatException` when the value is not an Argon2 hash. [TryParseHash](cref:Meziantou.Framework.Hashing.Argon2.TryParseHash) returns `false` instead. A hash whose salt or tag has more than 1024 bytes is not valid, so that a crafted hash cannot make the application allocate a lot of memory.

## Derive a key

[DeriveBytes](cref:Meziantou.Framework.Hashing.Argon2.DeriveBytes) returns the tag alone, as a new array of `outputLength` bytes, for instance to encrypt data with a password. An overload writes it into a `Span<byte>` instead: the length of the span is the length of the tag.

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

Store the salt, the variant and the parameters with the encrypted data, so that the key can be derived again. The salt is not checked: an empty one is accepted.

## Parameters

| Parameter | Meaning | Allowed values |
| --- | --- | --- |
| `type` | The variant: [Argon2Type.Argon2id](cref:Meziantou.Framework.Hashing.Argon2Type.Argon2id), [Argon2i](cref:Meziantou.Framework.Hashing.Argon2Type.Argon2i) or [Argon2d](cref:Meziantou.Framework.Hashing.Argon2Type.Argon2d) | Use [Argon2id](cref:Meziantou.Framework.Hashing.Argon2Type.Argon2id) unless you have a reason not to |
| `password` | The password, as bytes | Any length |
| `salt` | Random data, different for each password | 16 random bytes are recommended |
| `parallelism` | The number of lanes | 1 to [Argon2.MaxParallelism](cref:Meziantou.Framework.Hashing.Argon2.MaxParallelism) |
| `memorySizeInKiB` | The memory to use, in kibibytes | At least 8 times `parallelism`, up to the memory available to the process |
| `passes` | The number of passes over the memory | At least 1 |
| `outputLength` | The length of the tag, in bytes | At least [Argon2.MinOutputLength](cref:Meziantou.Framework.Hashing.Argon2.MinOutputLength) (4) |
| `secret` | A secret value (a pepper), kept outside the database | Usually empty |
| `associatedData` | Data bound to the tag | Usually empty |
| `version` | [Argon2Version.Version13](cref:Meziantou.Framework.Hashing.Argon2Version.Version13) (RFC 9106, the default) or [Version10](cref:Meziantou.Framework.Hashing.Argon2Version.Version10) | Keep the default |

A parameter outside its range throws an `ArgumentOutOfRangeException`.

RFC 9106 (section 4) gives recommended settings, such as 2 GiB of memory with 1 pass, or 64 MiB of memory with 3 passes, both with 4 lanes. Choose the memory size from what your servers can afford for each concurrent sign-in.

## Memory

- Each call allocates the whole memory outside of the managed heap, and releases it when it returns: the memory used by the process depends on the number of calls in progress, not on the garbage collector. Limit the number of concurrent calls, for instance with a `SemaphoreSlim`, when many users can sign in at the same time.
- The memory size is an `int`, so the maximum is 2 TiB; RFC 9106 allows up to 4 TiB. A memory size larger than the memory available to the process (the physical memory, or the limit of the container) throws an `OutOfMemoryException` instead of being attempted, and so does an allocation that fails.

## Threads and cancellation

By default, the lanes are computed one after the other, on the calling thread: `parallelism` changes the result, not the number of threads used. Pass `maxDegreeOfParallelism` to compute them on several threads:

<!-- ref:../../tests/Meziantou.Framework.Hashing.Tests/Argon2Tests.cs;region=Argon2_Threads;format=md-fenced-code-block;dedent=true -->
```csharp
var salt = RandomNumberGenerator.GetBytes(16);

// Stop the computation if it is not complete after a minute
using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(1));

// Compute the 4 lanes on 4 threads. The number of threads does not change the key, unlike the parallelism.
var key = Argon2.DeriveBytes(Argon2Type.Argon2id, "my password"u8, salt, parallelism: 4, memorySizeInKiB: 64 * 1024, passes: 3, outputLength: 32, maxDegreeOfParallelism: 4, cancellationToken: cancellation.Token);
```
<!-- endref -->

- The number of threads does not change the result, so a hash computed with 4 threads can be verified with one. More threads than lanes are useless, and the browser always uses one thread.
- Several threads make each call faster, not the server: when many users sign in at the same time, the processors are already busy, and one thread per call is as good. They are useful for a desktop application that derives a key, or to afford more memory or passes in the same time.
- Pass a `CancellationToken` to stop the computation, for instance when the client of a web application disconnects. The method throws an `OperationCanceledException`.
