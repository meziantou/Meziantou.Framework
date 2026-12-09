using System.Diagnostics.CodeAnalysis;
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

    [Fact]
    public void VerifyCredentials_ShouldAcceptAPasswordAtTheMaximumLength()
    {
        var password = new string('a', 1024);
        var hash = Bcrypt.HashPassword(password, workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.True(htpasswd.VerifyCredentials("alice", password));
    }

    [Fact]
    public void VerifyCredentials_ShouldRejectAPasswordAboveTheMaximumLength()
    {
        var password = new string('a', 1025);
        var hash = Bcrypt.HashPassword(password, workFactor: Bcrypt.MinWorkFactor, version: BcryptVersion.Revision2Y);
        var htpasswd = HtpasswdFile.Parse($"alice:{hash}");

        Assert.False(htpasswd.VerifyCredentials("alice", password));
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
    [InlineData(255)]
    [InlineData(256)]
    [InlineData(257)]
    [InlineData(300)]
    [InlineData(1024)]
    public void VerifyCredentials_ShouldValidateSha1Hash_WhateverThePasswordLength(int length)
    {
        var password = new string('a', length);
#pragma warning disable CA5350 // SHA1 is required to build the htpasswd {SHA} format
        var hash = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
        var htpasswd = HtpasswdFile.Parse($"alice:{{SHA}}{hash}");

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

    [Theory]
    [InlineData("$apr1$salt1234$k3J5yKYW6TlGmTytnkXbQ0", "password")]
    [InlineData("$1$salt1234$HJCsv4hSeVLHo3hVyl4nh0", "password")]
    [InlineData("$5$rounds=5000$toolongsaltstrin$Un/5jzAHMgOGZ5.mWJpuVolil07guHPvOW8mGRcvxa5", "This is just a test")]
    [InlineData("$6$rounds=5000$toolongsaltstrin$lQ8jolhgVRVhY4b5pZKaysCLi0QBxGoNeKQzQ3glMhwllF7oGDZxUhx1yxdYcz/e1JSbq3y6JMxxl8audkUEm0", "This is just a test")]
    public void CryptReference_ShouldComputeTheKnownHashes(string hash, string password)
    {
        var parts = hash.Split('$');
        var actual = parts[1] switch
        {
            "apr1" or "1" => HtpasswdCryptReference.Md5Crypt(password, parts[2], "$" + parts[1] + "$"),
            _ => HtpasswdCryptReference.ShaCrypt(password, parts[3], rounds: 5000, roundsCustom: true, useSha512: parts[1] is "6"),
        };

        Assert.Equal(hash, actual);
    }

    [Theory]
    [InlineData("$apr1$", 1)]
    [InlineData("$1$", 2)]
    [InlineData("$5$", 3)]
    [InlineData("$6$", 4)]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Generating test inputs, and the fixed seed keeps the cases reproducible.")]
    public void VerifyCredentials_ShouldAgreeWithTheReferenceCryptImplementation(string prefix, int seed)
    {
        const string Hash64Characters = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        string[] characterSets =
        [
            "abcdefghijklmnopqrstuvwxyz0123456789 !:$#",
            "éèàçüßøæœ€£¥",
            "日本語中文한국어",
        ];

        // Characters outside the BMP, and unpaired surrogates, which UTF-8 encodes as U+FFFD
        string[] otherCharacters = [char.ConvertFromUtf32(0x1F512), char.ConvertFromUtf32(0x10000), ((char)0xD800).ToString(), ((char)0xDFFF).ToString()];

        var isShaCrypt = prefix is "$5$" or "$6$";
        var random = new Random(seed);
        for (var iteration = 0; iteration < 64; iteration++)
        {
            // Passwords up to 400 characters, so their UTF-8 encoding is often more than 255 bytes
            var passwordLength = iteration % 4 is 0 ? random.Next(200, 401) : random.Next(0, 40);
            var password = new StringBuilder();
            while (password.Length < passwordLength)
            {
                var set = random.Next(characterSets.Length + 1);
                if (set == characterSets.Length)
                {
                    password.Append(otherCharacters[random.Next(otherCharacters.Length)]);
                }
                else
                {
                    password.Append(characterSets[set][random.Next(characterSets[set].Length)]);
                }
            }

            var salt = new string(random.GetItems(Hash64Characters.AsSpan(), random.Next(0, (isShaCrypt ? 16 : 8) + 1)));
            string hash;
            if (isShaCrypt)
            {
                var roundsCustom = random.Next(4) is not 0;
                var rounds = roundsCustom ? random.Next(1000, 3001) : 5000;
                hash = HtpasswdCryptReference.ShaCrypt(password.ToString(), salt, rounds, roundsCustom, useSha512: prefix is "$6$");
            }
            else
            {
                hash = HtpasswdCryptReference.Md5Crypt(password.ToString(), salt, prefix);
            }

            var htpasswd = HtpasswdFile.Parse("alice:" + hash);
            Assert.True(htpasswd.VerifyCredentials("alice", password.ToString()), $"{hash} does not verify its password");
            Assert.True(htpasswd.VerifyCredentials("alice".AsSpan(), password.ToString().AsSpan()), $"{hash} does not verify its password as a span");
            Assert.False(htpasswd.VerifyCredentials("alice", password + "x"), $"{hash} verifies a wrong password");
        }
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
}