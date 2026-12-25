---
title: Htpasswd files
description: Parse an Apache htpasswd file and verify a user name and a password against it, with bcrypt, MD5, SHA crypt and SHA-1 hashes.
---

An htpasswd file stores user names and password hashes, one `<user>:<hash>` entry per line. It is the format of Apache HTTP basic authentication. [HtpasswdFile](cref:Meziantou.Framework.Http.HtpasswdFile), in the `Meziantou.Framework.Http.Htpasswd` package, reads it and verifies credentials.

<InstallNuGetPackage Id="Meziantou.Framework.Http.Htpasswd" />

## Verify credentials

Parse the content of the file, then call [VerifyCredentials](cref:Meziantou.Framework.Http.HtpasswdFile.VerifyCredentials) with the user name and the password to check:

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_VerifyCredentials;format=md-fenced-code-block;dedent=true -->
```csharp
var htpasswd = HtpasswdFile.Parse("""
        alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
        bob:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=
        """);

var isAliceValid = htpasswd.VerifyCredentials("alice", "password");
var isBobValid = htpasswd.VerifyCredentials("bob", "password");
Assert.True(isAliceValid);
Assert.True(isBobValid);
```
<!-- endref -->

[VerifyCredentials](cref:Meziantou.Framework.Http.HtpasswdFile.VerifyCredentials) returns `false` for an unknown user, a wrong password, and a password whose UTF-8 encoding is longer than 255 bytes, the limit of the Apache `htpasswd` tool: the cost of the crypt algorithms grows quadratically with the length of the password, so a long one supplied by a client could tie up the server.

Rejecting an unknown user takes about as long as rejecting a wrong password, so the response time does not tell which user names exist. The password is verified against the hash of an entry, whose result is ignored: an entry of the most common kind of hash in the file, with the same work factor or rounds, so that most users take as long. When most entries are not hashed (plaintext, an unrecognized format or a malformed hash), an unknown user is rejected without hashing the password either.

## Load a file

[LoadAsync](cref:Meziantou.Framework.Http.HtpasswdFile.LoadAsync) reads a file, which is decoded as UTF-8 unless it starts with a byte order mark:

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_LoadAsync;format=md-fenced-code-block;dedent=true -->
```csharp
var htpasswd = await HtpasswdFile.LoadAsync(path, cancellationToken);
Assert.True(htpasswd.VerifyCredentials("alice", "password"));
```
<!-- endref -->

Another overload reads a `TextReader`, and [Parse](cref:Meziantou.Framework.Http.HtpasswdFile.Parse) also accepts a `ReadOnlySpan<char>`. The file is read once: reload it to see later changes.

## How the file is read

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_FileFormat;format=md-fenced-code-block;dedent=true -->
```csharp
var htpasswd = HtpasswdFile.Parse("""
    # One entry per line: <username>:<hash>
    alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=

    a line without a separator
    alice:{SHA}5en6G6MezRroT3XKqkdPOmY/BfQ=
    """);

// Comments, blank lines and malformed lines are skipped, and the first entry of a user wins
Assert.Equal(1, htpasswd.Count);
Assert.Equal(["alice"], htpasswd.Usernames);
Assert.True(htpasswd.VerifyCredentials("alice", "password"));

// User names are case-sensitive, and an unknown user is rejected like a wrong password
Assert.False(htpasswd.VerifyCredentials("Alice", "password"));
Assert.False(htpasswd.VerifyCredentials("bob", "password"));
```
<!-- endref -->

- Lines end with `\n`, `\r\n` or `\r`. Each line is trimmed, and empty lines and lines that start with `#` are skipped.
- The user name is what comes before the first `:`, and the hash what comes after it, up to the end of the line or the next `:`. What follows a second `:` is a comment (`alice:<hash>:Alice Smith`). A line without a user name or without a hash is skipped.
- When a user has several entries, the first one is used.
- User names are case-sensitive. [Usernames](cref:Meziantou.Framework.Http.HtpasswdFile.Usernames) lists them, and [Count](cref:Meziantou.Framework.Http.HtpasswdFile.Count) gives the number of entries.

## Supported hash formats

The format of each entry is detected from the prefix of its hash:

| Prefix | Format |
| --- | --- |
| `$2a$`, `$2b$`, `$2y$` | bcrypt |
| `$apr1$` | Apache MD5 |
| `$1$` | MD5 crypt |
| `$5$` | SHA-256 crypt |
| `$6$` | SHA-512 crypt |
| `{SHA}` | SHA-1 |

An entry of another format never matches a password. `{SHA}` hashes are not salted: support them to read existing files, and use bcrypt for new entries.

The salt of the crypt formats can contain any character except `$`. An entry whose salt is longer than 8 bytes (MD5) or 16 bytes (SHA-256 and SHA-512) never matches a password: Apache and the C library only use the first bytes of a longer salt, and write the shortened salt in the hash.

The hashes are compared in constant time.

## Limit the cost of a verification

The file chooses how much work a verification takes, so some hashes never match a password, to keep a file from making a verification take hours:

- a SHA-256 or SHA-512 crypt hash whose `rounds=` value is below 1,000 or above 10,000,000;
- a bcrypt hash whose work factor is above [MaxBcryptWorkFactor](cref:Meziantou.Framework.Http.HtpasswdFileOptions.MaxBcryptWorkFactor), 17 by default, the highest value the Apache `htpasswd` tool accepts.

Each increment of the work factor doubles the time of a verification. Set the limit to what your server can afford:

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_MaxBcryptWorkFactor;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new HtpasswdFileOptions { MaxBcryptWorkFactor = 12 };
var htpasswd = HtpasswdFile.Parse("""
    alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
    bob:$2y$13$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
    """, options);

Assert.True(htpasswd.VerifyCredentials("alice", "password"));

// The work factor of this hash, 13, is above the limit: no password matches it
Assert.False(htpasswd.VerifyCredentials("bob", "password"));
```
<!-- endref -->

The limit can go up to 31, the highest work factor of bcrypt. [LoadAsync](cref:Meziantou.Framework.Http.HtpasswdFile.LoadAsync) accepts the same [HtpasswdFileOptions](cref:Meziantou.Framework.Http.HtpasswdFileOptions).

## Plaintext passwords

An entry whose hash has no recognized prefix is rejected by default. Pass `allowPlaintextPasswords: true` to compare it with the supplied password as plaintext instead:

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_PlaintextPasswords;format=md-fenced-code-block;dedent=true -->
```csharp
var htpasswd = HtpasswdFile.Parse("alice:password", allowPlaintextPasswords: true);
Assert.True(htpasswd.VerifyCredentials("alice", "password"));
```
<!-- endref -->

This also applies to the hash formats the library does not implement, such as the traditional DES crypt (`htpasswd -d`): the stored hash itself would then be accepted as the password. Leave the option off unless the file really holds plaintext passwords. A plaintext password cannot contain a `:`, which starts the comment of the entry. [HtpasswdFileOptions](cref:Meziantou.Framework.Http.HtpasswdFileOptions) has the same option. [AllowPlaintextPasswords](cref:Meziantou.Framework.Http.HtpasswdFile.AllowPlaintextPasswords) tells whether a parsed file has it on.
