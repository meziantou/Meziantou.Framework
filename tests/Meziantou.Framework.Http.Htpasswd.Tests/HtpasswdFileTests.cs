using System.Diagnostics;
using System.Security.Cryptography;
using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Http.Tests;

public sealed class HtpasswdFileTests
{
    [Fact]
    public void ReadmeExample_VerifyCredentials()
    {
        #region HtpasswdFile_VerifyCredentials
        var htpasswd = HtpasswdFile.Parse("""
                alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
                bob:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=
                """);

        var isAliceValid = htpasswd.VerifyCredentials("alice", "password");
        var isBobValid = htpasswd.VerifyCredentials("bob", "password");
        Assert.True(isAliceValid);
        Assert.True(isBobValid);
        #endregion
    }

    [Fact]
    public void ReadmeExample_PlaintextPasswords()
    {
        #region HtpasswdFile_PlaintextPasswords
        var htpasswd = HtpasswdFile.Parse("alice:password", allowPlaintextPasswords: true);
        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        #endregion
    }

    [Fact]
    public void Documentation_FileFormat()
    {
        #region HtpasswdFile_FileFormat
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
        #endregion
    }

    [Fact]
    public async Task Documentation_LoadFile()
    {
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, "alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG", XunitCancellationToken);
            var cancellationToken = XunitCancellationToken;

            #region HtpasswdFile_LoadAsync
            var htpasswd = await HtpasswdFile.LoadAsync(path, cancellationToken);
            Assert.True(htpasswd.VerifyCredentials("alice", "password"));
            #endregion
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Parse_String_ShouldPopulateEntries()
    {
        const string Content = """
            # Comment
            alice:password
            bob:secret
            invalid
            """;

        var htpasswd = HtpasswdFile.Parse(Content);

        Assert.Equal(2, htpasswd.Count);
        Assert.Equal(["alice", "bob"], htpasswd.Usernames.OrderBy(value => value, StringComparer.Ordinal));
    }

    [Fact]
    public void Parse_ShouldNotTrimThePasswordField()
    {
        var htpasswd = HtpasswdFile.Parse("alice: {SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=");

        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Fact]
    public void Parse_ShouldNotTrimTheUsername()
    {
        var htpasswd = HtpasswdFile.Parse("  bob :{SHA}N/omUzCtg+qoee+x4ttjgIls9jk=");

        Assert.Equal(["bob "], htpasswd.Usernames);
        Assert.True(htpasswd.VerifyCredentials("bob ", "pwd"));
        Assert.False(htpasswd.VerifyCredentials("bob", "pwd"));
    }

    [Fact]
    public void Parse_DuplicateUsername_ShouldKeepTheFirstEntry()
    {
        var htpasswd = HtpasswdFile.Parse("""
            alice:{SHA}4JlqN8E9RMOwYHSTnUP6N1m9MsE=
            bob:{SHA}5en6G6MezRroT3XKqkdPOmY/BfQ=
            alice:{SHA}NS94KaI4SwAcwSsMJhPHVkVKH2o=
            """);

        Assert.Equal(2, htpasswd.Count);
        Assert.True(htpasswd.VerifyCredentials("alice", "first"));
        Assert.False(htpasswd.VerifyCredentials("alice", "second"));
        Assert.True(htpasswd.VerifyCredentials("bob", "secret"));
    }

    [Theory]
    [InlineData("alice:")]
    [InlineData("alice:   ")]
    [InlineData("alice:\t")]
    public void Parse_ShouldSkipEntryWithEmptyPasswordHash(string content)
    {
        var htpasswd = HtpasswdFile.Parse(content);

        Assert.Equal(0, htpasswd.Count);
        Assert.False(htpasswd.VerifyCredentials("alice", ""));
    }

    [Fact]
    public void Parse_ShouldSkipEntryWithEmptyPasswordHash_AndKeepValidEntries()
    {
        var htpasswd = HtpasswdFile.Parse("alice:\nbob:{SHA}5en6G6MezRroT3XKqkdPOmY/BfQ=");

        Assert.Equal(["bob"], htpasswd.Usernames);
        Assert.False(htpasswd.VerifyCredentials("alice", ""));
        Assert.True(htpasswd.VerifyCredentials("bob", "secret"));
    }

    [Fact]
    public void Parse_Span_ShouldPopulateEntries()
    {
        const string Content = "alice:password";

        var htpasswd = HtpasswdFile.Parse(Content.AsSpan());

        Assert.Equal(1, htpasswd.Count);
        Assert.Equal(["alice"], htpasswd.Usernames);
    }

    [Fact]
    public async Task LoadAsync_String_ShouldLoadFile()
    {
        var filePath = Path.GetTempFileName();

        try
        {
            File.WriteAllText(filePath, "alice:password");

            var htpasswd = await HtpasswdFile.LoadAsync(filePath, allowPlaintextPasswords: true);

            Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public async Task LoadAsync_TextReader_ShouldLoadFile()
    {
        using var reader = new StringReader("alice:password");

        var htpasswd = await HtpasswdFile.LoadAsync(reader, allowPlaintextPasswords: true);

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Fact]
    public async Task LoadAsync_TextReader_ShouldObserveTheCancellationToken()
    {
        using var reader = new StringReader("alice:password");
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtpasswdFile.LoadAsync(reader, cts.Token));
    }

    [Fact]
    public async Task LoadAsync_String_ShouldObserveTheCancellationToken()
    {
        var filePath = Path.GetTempFileName();

        try
        {
            File.WriteAllText(filePath, "alice:password");
            using var cts = new CancellationTokenSource();
            await cts.CancelAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => HtpasswdFile.LoadAsync(filePath, cts.Token));
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateBcryptHash()
    {
        var hash = Bcrypt.HashPassword("password", workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    [Theory]
    [InlineData(BcryptVersion.Revision2A)]
    [InlineData(BcryptVersion.Revision2B)]
    [InlineData(BcryptVersion.Revision2Y)]
    public void VerifyCredentials_ShouldValidateTheDocumentedBcryptRevisions(BcryptVersion version)
    {
        var hash = Bcrypt.HashPassword("password", workFactor: Bcrypt.MinWorkFactor, version: version);
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Theory]
    [InlineData("$2$")]
    [InlineData("$2x$")]
    public void VerifyCredentials_ShouldNotRouteUndocumentedBcryptRevisionsToBcrypt(string prefix)
    {
        var hash = Bcrypt.HashPassword("password", workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{prefix}{hash[4..]}");

        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
    }

    public static TheoryData<string> PasswordsOf255Bytes => new()
    {
        new string('a', 255),
        new string('é', 127) + "a",
        new string('€', 85),
        string.Concat(Enumerable.Repeat("🔒", 63)) + "abc",
    };

    public static TheoryData<string> PasswordsLongerThan255Bytes => new()
    {
        new string('a', 256),
        new string('é', 128),
        new string('€', 86),
        string.Concat(Enumerable.Repeat("🔒", 63)) + "abcd",
        new string('a', 1025),
    };

    [Theory]
    [MemberData(nameof(PasswordsOf255Bytes))]
    public void VerifyCredentials_ShouldAcceptAPasswordOf255Bytes(string password)
    {
        var bcrypt = Bcrypt.HashPassword(password, workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{bcrypt}\nbob:{{SHA}}{ComputeSha1(password)}");

        Assert.True(htpasswd.VerifyCredentials("alice", password));
        Assert.True(htpasswd.VerifyCredentials("bob", password));
        Assert.True(htpasswd.VerifyCredentials("bob".AsSpan(), password.AsSpan()));
    }

    [Theory]
    [MemberData(nameof(PasswordsLongerThan255Bytes))]
    public void VerifyCredentials_ShouldRejectAPasswordLongerThan255Bytes(string password)
    {
        var bcrypt = Bcrypt.HashPassword(password, workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{bcrypt}\nbob:{{SHA}}{ComputeSha1(password)}\ncarol:{password}", allowPlaintextPasswords: true);

        Assert.False(htpasswd.VerifyCredentials("alice", password));
        Assert.False(htpasswd.VerifyCredentials("bob", password));
        Assert.False(htpasswd.VerifyCredentials("bob".AsSpan(), password.AsSpan()));
        Assert.False(htpasswd.VerifyCredentials("carol", password));
    }

    [Fact]
    public void VerifyCredentials_ShouldCountAnUnpairedSurrogateAsTheThreeBytesOfTheReplacementCharacter()
    {
        var password = new string('a', 252) + (char)0xD800;
        var htpasswd = HtpasswdFile.Parse($"alice:{{SHA}}{ComputeSha1(password)}");

        Assert.True(htpasswd.VerifyCredentials("alice", password));
        Assert.False(htpasswd.VerifyCredentials("alice", "a" + password));
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateSha1Hash()
    {
        var htpasswd = HtpasswdFile.Parse("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(100)]
    [InlineData(254)]
    [InlineData(255)]
    public void VerifyCredentials_ShouldValidateSha1Hash_UpToTheMaximumPasswordLength(int length)
    {
        var password = new string('a', length);
        var htpasswd = HtpasswdFile.Parse($"alice:{{SHA}}{ComputeSha1(password)}");

        Assert.True(htpasswd.VerifyCredentials("alice", password));
        Assert.False(htpasswd.VerifyCredentials("alice", password + "b"));
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateApr1Hash()
    {
        var htpasswd = HtpasswdFile.Parse("alice:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateMd5CryptHash()
    {
        var htpasswd = HtpasswdFile.Parse("alice:$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    [Theory]
    [InlineData("alice:$1$salt1234$HJCsv4hSeVLHo3hVyl4nh1")]
    [InlineData("alice:$1$salt1235$HJCsv4hSeVLHo3hVyl4nh0")]
    [InlineData("alice:$1$salt1234$")]
    [InlineData("alice:$1$salt1234")]
    [InlineData("alice:$1$toolongsalt$HJCsv4hSeVLHo3hVyl4nh0")]
    [InlineData("alice:$1$salt1234$HJCsv4hSeVLHo3hVyl4n!0")]
    public void VerifyCredentials_ShouldRejectAMalformedOrWrongMd5CryptHash(string entry)
    {
        var htpasswd = HtpasswdFile.Parse(entry);

        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateSha256CryptHash()
    {
        var htpasswd = HtpasswdFile.Parse("alice:$5$rounds=5000$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5");

        Assert.True(htpasswd.VerifyCredentials("alice", "This is just a test"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    [Theory]
    [InlineData("$5$rounds=999$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5")]
    [InlineData("$5$rounds=10000001$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5")]
    [InlineData("$5$rounds=999999999$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5")]
    public void VerifyCredentials_ShouldRejectShaCryptRoundsOutsideTheSupportedRange(string hash)
    {
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.False(htpasswd.VerifyCredentials("alice", "This is just a test"));
    }

    [Fact]
    public void VerifyCredentials_String_ShouldValidateSha512CryptHash()
    {
        var htpasswd = HtpasswdFile.Parse("alice:$6$rounds=5000$toolongsaltstrin$lQ8jolhgVRVhY4b5pZKaysCLi0QBxGoNeKQzQ3glMhwllF7oGDZxUhx1yxdYcz/e1JSbq3y6JMxxl8audkUEm0");

        Assert.True(htpasswd.VerifyCredentials("alice", "This is just a test"));
        Assert.False(htpasswd.VerifyCredentials("alice", "invalid"));
    }

    // Hashes computed by "openssl passwd" (OpenSSL 4.1) with the scheme, the salt and the rounds of each hash. OpenSSL
    // computes no SHA-crypt hash of an empty password or with an empty salt: the hashes marked as computed by the previous
    // implementation of HtpasswdFile come from the version that allocated an array per round, and the ones marked as
    // computed by the reference implementation from a port of the code of the SHA-crypt specification, which gives the
    // hashes of OpenSSL for the other passwords.
    public static TheoryData<string, string> CryptHashes => new()
    {
        { "$apr1$abcdefgh$L.PT565ESX4Tp2bqNs7Ie.", "" },
        { "$apr1$$qjtLUZpoiD4RwXIYf4qVb0", "password" },
        { "$apr1$./09AZaz$ZdyZcGMHpgUWWLPbfqbKQ1", "mot de passe 🔒 日本語" },
        { "$apr1$longpass$KCGe9vjas5kc42pEODWJa.", new string('é', 127) + "a" }, // 255 bytes
        { "$1$abcdefgh$M55TzYaaccxVGbptZWaxX/", "" },
        { "$1$./09AZaz$2Ryi4F10GRM5pyUUK2Nmk1", "mot de passe 🔒 日本語" },
        { "$1$$BY2Uw9Me1SgdYJBZZKqIA/", new string('a', 255) },
        { "$5$saltstring$5B8vYYiY.CVt1RlTTf8KbXBH3hsxY/GNooZaBBGWEc5", "Hello world!" },
        { "$5$toolongsaltstrin$1rCYqQLcQrKSqJ/EjeZW5zGuSDG32E6lJWH9HJ1dyA9", "mot de passe 🔒 日本語" },
        { "$5$rounds=1000$abc$sP9FmVrTEqPcRDE7OxGDY0efugGF1dtCtqYcUsX9wmD", "" }, // Previous implementation: empty password
        { "$5$rounds=12345$./09AZazxyz$sfpsqUvacXu8Bs27lHgpYWLFsRopIUDBY8CwAQjZ9sB", new string('a', 255) },
        { "$5$$NU1Y6JGRc9zA1UQhwTBsw94I3b3fiKTJnfFUTadZHg4", string.Concat(Enumerable.Repeat("🔒", 63)) + "abc" }, // Reference implementation: empty salt, 255 bytes
        { "$6$abcdefghijklmnop$6.vC8ffobuN7AxcHvesxeeksF2DXFfpYyFt3PFU8pYpEQPhWFSN7hwaUQRfHg/LkfB3jIPEitUcU7ZTqjaQUp1", "" }, // Previous implementation: empty password
        { "$6$rounds=1000$s$jbtx4dcK0e5AMq/AAIkoaVjEzclHg3e.8hSTCrMOo7ApYcDthinXT7L8zYmcFAwRLh6k6cm7OG4HPORJ5C8aR1", "mot de passe 🔒 日本語" },
        { "$6$rounds=7777$$uYdQYwXPeeiU7Y4AlisSuOAm32gwfyD5KwJ5o5KkCKDSrZki2dJzZDAJu1Yrm3GKNnEqj45UHPgqpyniQXIr0.", new string('a', 255) }, // Reference implementation: empty salt
        { "$6$toolongsaltstrin$prk0YgqFlMOADDFobyh.eMJmYZ5cjXQzlZmCLPlnIX1ggzgngkgA21ZWbDc9754/snaVEEf64IvANiLzl1uzS1", new string('é', 127) + "a" }, // 255 bytes
    };

    [Theory]
    [MemberData(nameof(CryptHashes))]
    public void VerifyCredentials_ShouldValidateCryptHashes(string hash, string password)
    {
        var htpasswd = HtpasswdFile.Parse("alice:" + hash);

        Assert.True(htpasswd.VerifyCredentials("alice", password));
        Assert.True(htpasswd.VerifyCredentials("alice".AsSpan(), password.AsSpan()));
        Assert.False(htpasswd.VerifyCredentials("alice", password + "x"));
    }

    // Hashes of passwords longer than 255 bytes, computed by the version of HtpasswdFile that verified passwords of up to
    // 1024 characters: each one matches its password, so only the length of the password rejects it
    public static TheoryData<string, string> CryptHashesOfPasswordsLongerThan255Bytes => new()
    {
        { "$apr1$longpass$LfAU8/oslCOrA.EytM1o4/", new string('é', 300) },
        { "$1$$3pJEpTV9Tjy9t2OEcetUQ.", new string('a', 300) },
        { "$5$rounds=12345$./09AZazxyz$YX4BvF.SxzQaSs4SpB2K0n6Fv71nRgP5XDpYu3PEfU5", new string('a', 300) },
        { "$5$$FFhlXna1M2ME0f9v8oSxa1.bKG0TSudj7d1X663Lvz9", new string('é', 300) },
        { "$6$rounds=7777$$MxNMGA.WNrgAPY.r3EzZAcp606Vkw23EN/KHvE0lA3DUg5HCOnCx8AL4QdITNmQ4AtvRO9Vd6okYVLAEtecYg/", new string('a', 300) },
        { "$6$toolongsaltstrin$yDBJfrIWgkauZZCJ8LSKlfVvuGqvdAXH38jMMOvkwOoWQh0lxN5xy3svUCcQDVZs3WNZPKg0o/is9JKmUCWIK0", new string('é', 300) },
    };

    [Theory]
    [MemberData(nameof(CryptHashesOfPasswordsLongerThan255Bytes))]
    public void VerifyCredentials_ShouldRejectACryptHashOfAPasswordLongerThan255Bytes(string hash, string password)
    {
        var htpasswd = HtpasswdFile.Parse("alice:" + hash);

        Assert.False(htpasswd.VerifyCredentials("alice", password));
        Assert.False(htpasswd.VerifyCredentials("alice".AsSpan(), password.AsSpan()));
    }

    [Theory]
    [InlineData("$apr1$s$K2Ke9QX6y7aI.ftMoRKRx1")]
    [InlineData("$1$s$HRmohnO1yT4O1iv12ng3z.")]
    [InlineData("$5$x$Sl/Up6VYFLr46EUrT75g3zyUzmlY.5EsPHWHKhAece9")]
    [InlineData("$6$x$1b1nw5NUOb0Gj3LtxwwNrkD7ghfnYP7js7x7qj0RGclIwPq7cxqRBVw0t0PN.NBWw1pzcYWei6BZse3yJ/CPE/")]
    public void VerifyCredentials_ShouldHashAnUnpairedSurrogateAsTheReplacementCharacter(string hash)
    {
        // The hash of "pass", U+FFFD and "word", computed by OpenSSL: UTF-8 encodes an unpaired surrogate as U+FFFD
        var htpasswd = HtpasswdFile.Parse("alice:" + hash);

        Assert.True(htpasswd.VerifyCredentials("alice", "pass" + (char)0xFFFD + "word"));
        Assert.True(htpasswd.VerifyCredentials("alice", "pass" + (char)0xD800 + "word"));
        Assert.True(htpasswd.VerifyCredentials("alice", "pass" + (char)0xDFFF + "word"));
        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Theory]
    [InlineData("Xassword")]
    [InlineData("passworX")]
    [InlineData("passwor")]
    [InlineData("passwordX")]
    [InlineData("")]
    public void VerifyCredentials_ShouldRejectAWrongPlaintextPassword_WhereverItDiffers(string candidate)
    {
        var htpasswd = HtpasswdFile.Parse("alice:password", allowPlaintextPasswords: true);

        Assert.False(htpasswd.VerifyCredentials("alice", candidate));
    }

    [Theory]
    [InlineData("$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ1")]
    [InlineData("$apr1$salt1234$X3J5yKYW6TlGmTytnkXbQ0")]
    public void VerifyCredentials_ShouldRejectAnApr1HashThatDiffersInASingleCharacter(string hash)
    {
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("abJnggxhB/yWI")]
    public void VerifyCredentials_ShouldRejectAnUnrecognizedFormatByDefault(string candidate)
    {
        var htpasswd = HtpasswdFile.Parse("alice:abJnggxhB/yWI");

        Assert.False(htpasswd.AllowPlaintextPasswords);
        Assert.False(htpasswd.VerifyCredentials("alice", candidate));
    }

    [Fact]
    public void VerifyCredentials_ShouldStillValidateHashedEntries_WhenPlaintextIsDisabled()
    {
        var htpasswd = HtpasswdFile.Parse("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=");

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
    }

    [Fact]
    public void VerifyCredentials_ShouldCompareAnUnrecognizedFormatAsPlaintext_WhenEnabled()
    {
        var htpasswd = HtpasswdFile.Parse("alice:abJnggxhB/yWI", allowPlaintextPasswords: true);

        Assert.True(htpasswd.AllowPlaintextPasswords);
        Assert.True(htpasswd.VerifyCredentials("alice", "abJnggxhB/yWI"));
    }

    [Fact]
    public void VerifyCredentials_Span_ShouldLookUpAUsernameThatIsNotBackedByItsOwnString()
    {
        var htpasswd = HtpasswdFile.Parse("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=");
        var username = "xxaliceyy".AsSpan(2, 5);

        Assert.True(htpasswd.VerifyCredentials(username, "password"));
        Assert.False(htpasswd.VerifyCredentials(username, "invalid"));
    }

    [Fact]
    public void VerifyCredentials_Span_ShouldNotAllocateWhileLookingUpTheUsername()
    {
        var htpasswd = HtpasswdFile.Parse("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=");
        var username = "xxaliceyy".AsSpan(2, 5);
        for (var i = 0; i < 100; i++)
        {
            _ = htpasswd.VerifyCredentials(username, "invalid");
        }

        var allocatedBefore = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 100; i++)
        {
            _ = htpasswd.VerifyCredentials(username, "invalid");
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - allocatedBefore);
    }

    [Fact]
    public void VerifyCredentials_Span_ShouldValidatePlaintextPassword()
    {
        var htpasswd = HtpasswdFile.Parse("alice:password", allowPlaintextPasswords: true);

        Assert.True(htpasswd.VerifyCredentials("alice".AsSpan(), "password".AsSpan()));
        Assert.False(htpasswd.VerifyCredentials("alice".AsSpan(), "invalid".AsSpan()));
        Assert.False(htpasswd.VerifyCredentials("unknown".AsSpan(), "password".AsSpan()));
    }

    [Fact]
    public void VerifyCredentials_ShouldRejectAnUnknownUser_WhenThePasswordMatchesTheHashItIsVerifiedAgainst()
    {
        var htpasswd = HtpasswdFile.Parse("alice:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0");

        Assert.Equal("$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0", htpasswd.UnknownUserPasswordHash);
        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("bob", "password"));
        Assert.False(htpasswd.VerifyCredentials("bob".AsSpan(), "password".AsSpan()));
    }

    [Fact]
    public void VerifyCredentials_ShouldTakeAboutAsLongToRejectAnUnknownUserAsAWrongPassword()
    {
        // Each verification computes 100,000 rounds of SHA-256, which takes milliseconds, while looking up a username takes
        // less than a microsecond
        var htpasswd = HtpasswdFile.Parse("alice:$5$rounds=100000$saltstring$" + new string('.', 43));

        var wrongPassword = GetShortestDuration(() => htpasswd.VerifyCredentials("alice", "password"));
        var unknownUser = GetShortestDuration(() => htpasswd.VerifyCredentials("bob", "password"));

        Assert.True(unknownUser * 10 > wrongPassword, $"Rejecting an unknown user took {unknownUser}, and rejecting a wrong password {wrongPassword}");

        static TimeSpan GetShortestDuration(Func<bool> verify)
        {
            var shortest = TimeSpan.MaxValue;
            for (var i = 0; i < 3; i++)
            {
                var stopwatch = Stopwatch.StartNew();
                Assert.False(verify());
                if (stopwatch.Elapsed < shortest)
                {
                    shortest = stopwatch.Elapsed;
                }
            }

            return shortest;
        }
    }

    public static TheoryData<string, string?> UnknownUserPasswordHashes => new()
    {
        // The most common kind of hash
        {
            """
            alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
            bob:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0
            carol:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0
            """,
            "$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0"
        },

        // SHA-crypt hashes of different rounds have different costs, while $apr1$ and $1$ hashes have the same
        {
            """
            alice:$5$rounds=1000$abc$sP9FmVrTEqPcRDE7OxGDY0efugGF1dtCtqYcUsX9wmD
            bob:$5$rounds=12345$./09AZazxyz$sfpsqUvacXu8Bs27lHgpYWLFsRopIUDBY8CwAQjZ9sB
            carol:$5$rounds=12345$./09AZazxyz$sfpsqUvacXu8Bs27lHgpYWLFsRopIUDBY8CwAQjZ9sB
            dave:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0
            erin:$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0
            frank:$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0
            """,
            "$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0"
        },

        // SHA-256 crypt and SHA-512 crypt hashes have different costs
        {
            """
            alice:$5$rounds=1000$abc$sP9FmVrTEqPcRDE7OxGDY0efugGF1dtCtqYcUsX9wmD
            bob:$6$rounds=1000$s$jbtx4dcK0e5AMq/AAIkoaVjEzclHg3e.8hSTCrMOo7ApYcDthinXT7L8zYmcFAwRLh6k6cm7OG4HPORJ5C8aR1
            carol:$6$rounds=1000$s$jbtx4dcK0e5AMq/AAIkoaVjEzclHg3e.8hSTCrMOo7ApYcDthinXT7L8zYmcFAwRLh6k6cm7OG4HPORJ5C8aR1
            """,
            "$6$rounds=1000$s$jbtx4dcK0e5AMq/AAIkoaVjEzclHg3e.8hSTCrMOo7ApYcDthinXT7L8zYmcFAwRLh6k6cm7OG4HPORJ5C8aR1"
        },

        // Most entries are verified without hashing the password: plaintext, an unrecognized format, a malformed hash
        {
            """
            alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=
            bob:password
            carol:$5$rounds=999$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5
            """,
            null
        },
        { "alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=", "{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=" },
        { "alice:password", null },
        { "", null },
    };

    [Theory]
    [MemberData(nameof(UnknownUserPasswordHashes))]
    public void UnknownUserPasswordHash_ShouldBeAHashOfTheMostCommonKindAndCost(string content, string? expected)
    {
        var htpasswd = HtpasswdFile.Parse(content, allowPlaintextPasswords: true);

        Assert.Equal(expected, htpasswd.UnknownUserPasswordHash);
    }

    [Fact]
    public void UnknownUserPasswordHash_ShouldBeABcryptHashOfTheMostCommonWorkFactor()
    {
        var hash4 = Bcrypt.HashPassword("password", workFactor: 4, version: BcryptVersion.Revision2Y);
        var hash5 = Bcrypt.HashPassword("password", workFactor: 5, version: BcryptVersion.Revision2B);
        var htpasswd = HtpasswdFile.Parse($"alice:{hash4}\nbob:{hash5}\ncarol:{hash5}");

        Assert.Equal(hash5, htpasswd.UnknownUserPasswordHash);
    }

    [Theory]
    [InlineData("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=:Alice Doe", true)]
    [InlineData("alice:{SHA}W6ph5Mm5Pz8GgiULbPgzG37mj9g=:", true)]
    [InlineData("alice:$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0:comment:other: $", true)]
    [InlineData("alice:password:comment", true)]
    [InlineData("alice:wrong:password", false)]
    public void VerifyCredentials_ShouldIgnoreTheCommentField(string entry, bool expected)
    {
        var htpasswd = HtpasswdFile.Parse(entry, allowPlaintextPasswords: true);

        Assert.Equal(expected, htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "password:comment"));
    }

    [Fact]
    public void Parse_ShouldSkipAnEntryThatOnlyHasAComment()
    {
        var htpasswd = HtpasswdFile.Parse("alice::comment\nalice:password", allowPlaintextPasswords: true);

        Assert.Equal(1, htpasswd.Count);
        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
    }

    // Computed with "openssl passwd -salt"
    [Theory]
    [InlineData("$5$ab-c+d$W/zMsdJ/IPc9HAiaUEHORV6nxH30pzS.rWNKgE1XCE9")]
    [InlineData("$6$ab-c+d$qyCn73VKCVx5mLrhbHxvf5t4udLDnIj6XGIvKTVDokDQ7TwfJB6tONhVsNu5hamd4HDppuW1cHHe9PhjNfq1q0")]
    [InlineData("$1$ab-c+d$KUnII/EdxQjI9IwvqSofQ.")]
    [InlineData("$apr1$ab-c+d$sUlh95J0UU1m9NJMMGU0V0")]
    [InlineData("$6$a b!#%&@~$WnhdIudSsC5nmBha8ql6wl3/1mbZhFabmixNDD3DWri9/NAzR7OSElLAziBWTj0qw.5QhbI0b3xVdq3wuXbT30")]
    [InlineData("$5$sél$VCLJh5wO1fTji5o7DKKxNia4vP0vd2ILQZ1XK85aKQ9")]
    [InlineData("$6$sél$cr8y8zzhSSZAD3m19bp1EPN86JPJf9RHr2js7rB/5sDUC/qzcTjtmf6f2HemcoG8Z0yAEmV5PU1WnBPYionjV1")]
    [InlineData("$1$sél$u5XJLg3XxbvTexIw9aUNe0")]
    [InlineData("$apr1$sél$GUC.KEReIBtee5wjcQyGm0")]
    [InlineData("$6$aéééééééb$0qLWoM6Y0VaUmN8qRoQeepusVFvK9VgMLW5rca4CQlisO34iFaLF5lJENeSLHjSdY5d7vzTCzFk8T7lnqtd8Z1")]
    [InlineData("$5$0123456789abcdé$Qgn6pAacNGE0Ql6qWxDbVzthBBKS1FL7ZCsvfR4cGDB")]
    public void VerifyCredentials_ShouldAcceptAnyCharacterInTheSaltOfACryptHash(string hash)
    {
        var htpasswd = HtpasswdFile.Parse("alice:" + hash);

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("alice", "Password"));
    }

    // The crypt functions only use the first bytes of a longer salt, and write a hash that has the shortened salt
    [Theory]
    [InlineData("$1$salt12345$HJCsv4hSeVLHo3hVyl4nh0")]
    [InlineData("$1$saltsalé$HJCsv4hSeVLHo3hVyl4nh0")]
    [InlineData("$5$0123456789abcdeé$Qgn6pAacNGE0Ql6qWxDbVzthBBKS1FL7ZCsvfR4cGDB")]
    [InlineData("$6$0123456789abcdefg$qyCn73VKCVx5mLrhbHxvf5t4udLDnIj6XGIvKTVDokDQ7TwfJB6tONhVsNu5hamd4HDppuW1cHHe9PhjNfq1q0")]
    public void VerifyCredentials_ShouldRejectACryptHashWhoseSaltIsTooLong(string hash)
    {
        var htpasswd = HtpasswdFile.Parse("alice:" + hash);

        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
        Assert.Null(htpasswd.UnknownUserPasswordHash);
    }

    [Fact]
    public void VerifyCredentials_ShouldRejectABcryptHashAboveTheMaximumWorkFactorWithoutComputingIt()
    {
        // Computing this hash takes hours
        var htpasswd = HtpasswdFile.Parse("""
            alice:$2y$31$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
            bob:$2y$18$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
            """);

        Assert.Equal(17, htpasswd.MaxBcryptWorkFactor);
        Assert.False(htpasswd.VerifyCredentials("alice", "password"));
        Assert.False(htpasswd.VerifyCredentials("bob", "password"));

        // An unknown user must not be verified against these hashes either
        Assert.Null(htpasswd.UnknownUserPasswordHash);
        Assert.False(htpasswd.VerifyCredentials("carol", "password"));
    }

    [Fact]
    public async Task Options_ShouldBeUsedByEveryOverload()
    {
        var hash4 = Bcrypt.HashPassword("password", workFactor: 4, version: BcryptVersion.Revision2Y);
        var hash5 = Bcrypt.HashPassword("password", workFactor: 5, version: BcryptVersion.Revision2Y);
        var content = $"alice:{hash4}\nbob:{hash5}\ncarol:{hash5}\ndave:plaintext";
        var options = new HtpasswdFileOptions { MaxBcryptWorkFactor = 4, AllowPlaintextPasswords = true };
        using var temporaryFile = new StringReader(content);
        var path = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(path, content);
            foreach (var htpasswd in (HtpasswdFile[])[
                HtpasswdFile.Parse(content, options),
                HtpasswdFile.Parse(content.AsSpan(), options),
                await HtpasswdFile.LoadAsync(temporaryFile, options),
                await HtpasswdFile.LoadAsync(path, options)])
            {
                Assert.Equal(4, htpasswd.MaxBcryptWorkFactor);
                Assert.True(htpasswd.AllowPlaintextPasswords);
                Assert.True(htpasswd.VerifyCredentials("alice", "password"));
                Assert.False(htpasswd.VerifyCredentials("bob", "password"));
                Assert.True(htpasswd.VerifyCredentials("dave", "plaintext"));
            }
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Documentation_MaxBcryptWorkFactor()
    {
        #region HtpasswdFile_MaxBcryptWorkFactor
        var options = new HtpasswdFileOptions { MaxBcryptWorkFactor = 12 };
        var htpasswd = HtpasswdFile.Parse("""
            alice:$2y$10$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
            bob:$2y$13$bXuOalpYagnenorrJU65m.z5VzYstr4rBZl2WUHNwhGjItODNoDrG
            """, options);

        Assert.True(htpasswd.VerifyCredentials("alice", "password"));

        // The work factor of this hash, 13, is above the limit: no password matches it
        Assert.False(htpasswd.VerifyCredentials("bob", "password"));
        #endregion
    }

    [Theory]
    [InlineData(3)]
    [InlineData(32)]
    public void Options_ShouldRejectAWorkFactorThatBcryptDoesNotSupport(int workFactor)
    {
        var options = new HtpasswdFileOptions();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.MaxBcryptWorkFactor = workFactor);
        Assert.Equal(17, options.MaxBcryptWorkFactor);
    }

    private static string ComputeSha1(string password)
    {
#pragma warning disable CA5350 // SHA1 is required to build the htpasswd {SHA} format
        return Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
    }
}