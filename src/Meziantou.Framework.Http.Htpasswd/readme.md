# Meziantou.Framework.Http.Htpasswd

This package parses Apache htpasswd files and verifies credentials.

`VerifyCredentials` rejects any password whose UTF-8 encoding is longer than 255 bytes, the limit of the Apache
`htpasswd` tool, because the cost of the crypt algorithms grows quadratically with the length of the supplied password.
It verifies the password of an unknown user against the hash of an entry of the most common kind in the file, and
ignores the result, so that the response time does not tell which usernames exist.

Supported password formats:

- bcrypt (`$2a$`, `$2b$`, `$2y$`)
- Apache MD5 (`$apr1$`)
- MD5 crypt (`$1$`)
- SHA-256 crypt (`$5$`)
- SHA-512 crypt (`$6$`)
- SHA-1 (`{SHA}`)
- plaintext (opt-in, see [Plaintext passwords](#plaintext-passwords))

An entry is `<user>:<hash>`, optionally followed by `:` and a comment, which is ignored.

`{SHA}` and plaintext entries are unsalted, so they are only there to read existing files. Use bcrypt for
new ones.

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

## Limit the cost of a verification

The file chooses the work factor of its hashes. A bcrypt hash whose work factor is above `MaxBcryptWorkFactor` never
matches a password. The default limit is 17, the highest value the Apache `htpasswd` tool accepts, and each increment
doubles the time of a verification:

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

A SHA-256 or SHA-512 crypt hash whose `rounds=` value is below 1,000 or above 10,000,000 never matches either.

## Plaintext passwords

An entry whose format is not recognized is rejected. Pass `allowPlaintextPasswords: true` to compare it against the
supplied password as plaintext instead:

<!-- ref:../../tests/Meziantou.Framework.Http.Htpasswd.Tests/HtpasswdFileTests.cs;region=HtpasswdFile_PlaintextPasswords;format=md-fenced-code-block;dedent=true -->
```csharp
var htpasswd = HtpasswdFile.Parse("alice:password", allowPlaintextPasswords: true);
Assert.True(htpasswd.VerifyCredentials("alice", "password"));
```
<!-- endref -->

Enabling this also makes hashes the library does not implement, such as traditional DES crypt (`htpasswd -d`), match
when the stored hash itself is supplied as the password. Leave it disabled unless the file really does contain
plaintext passwords.
