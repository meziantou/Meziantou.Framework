using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Meziantou.Framework.Hashing;

namespace Meziantou.Framework.Http;

/// <summary>Represents an htpasswd file and provides methods to parse and verify credentials.</summary>
public sealed class HtpasswdFile
{
    private const string Apr1Prefix = "$apr1$";
    private const string Md5CryptPrefix = "$1$";
    private const string Sha256CryptPrefix = "$5$";
    private const string Sha512CryptPrefix = "$6$";
    private const string ShaCryptRoundsPrefix = "rounds=";
    private const int Md5CryptSaltMaxLength = 8;
    private const int ShaCryptSaltMaxLength = 16;
    private const int ShaCryptDefaultRounds = 5000;
    private const int ShaCryptMinRounds = 1000;
    // The format allows up to 999_999_999 rounds. Computing that many takes hours, so a hash asking for
    // more rounds than we are willing to compute is rejected instead of being verified.
    private const int ShaCryptMaxRounds = 10_000_000;
    private const string Sha1Prefix = "{SHA}";
    private const int MaxPasswordLength = 1024;

    // A password whose UTF-8 encoding fits in this many bytes is encoded on the stack rather than in a pooled array
    private const int MaxStackallocPasswordBytes = 256;

    // The longest hash the crypt functions compute: "$5$rounds=10000000$" (19 characters), a salt of 16 characters,
    // '$' and the 86 characters of a SHA-512 checksum
    private const int MaxCryptHashLength = 128;

    private static readonly string[] BcryptPrefixes = ["$2a$", "$2b$", "$2y$"];
    private readonly Dictionary<string, string> _entries;
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _entriesLookup;
    private readonly bool _allowPlaintextPasswords;

    private HtpasswdFile(Dictionary<string, string> entries, bool allowPlaintextPasswords)
    {
        _entries = entries;
        _entriesLookup = entries.GetAlternateLookup<ReadOnlySpan<char>>();
        _allowPlaintextPasswords = allowPlaintextPasswords;
    }

    /// <summary>Gets a value indicating whether entries whose format is not recognized are compared as plaintext passwords.</summary>
    public bool AllowPlaintextPasswords => _allowPlaintextPasswords;

    /// <summary>Gets the list of usernames in the file.</summary>
    public ICollection<string> Usernames => _entries.Keys;

    /// <summary>Gets the number of entries in the file.</summary>
    public int Count => _entries.Count;

    /// <summary>Parses the content of an htpasswd file. Entries whose format is not recognized are rejected.</summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(string content) => Parse(content, allowPlaintextPasswords: false);

    /// <summary>Parses the content of an htpasswd file.</summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <param name="allowPlaintextPasswords">
    /// <see langword="true"/> to compare an entry whose format is not recognized against the password as plaintext;
    /// <see langword="false"/> to reject it. Enabling this also accepts hashes the library does not implement, such as
    /// traditional DES crypt, as plaintext passwords.
    /// </param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(string content, bool allowPlaintextPasswords)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Parse(content.AsSpan(), allowPlaintextPasswords);
    }

    /// <summary>
    /// Parses the content of an htpasswd file.
    /// </summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(ReadOnlySpan<char> content) => Parse(content, allowPlaintextPasswords: false);

    /// <summary>
    /// Parses the content of an htpasswd file.
    /// </summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <param name="allowPlaintextPasswords">
    /// <see langword="true"/> to compare an entry whose format is not recognized against the password as plaintext;
    /// <see langword="false"/> to reject it.
    /// </param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(ReadOnlySpan<char> content, bool allowPlaintextPasswords)
    {
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);

        while (!content.IsEmpty)
        {
            var endOfLineIndex = content.IndexOfAny('\r', '\n');

            ReadOnlySpan<char> line;
            if (endOfLineIndex < 0)
            {
                line = content;
                content = [];
            }
            else
            {
                line = content[..endOfLineIndex];

                var charactersToConsume = 1;
                if (content[endOfLineIndex] == '\r' && endOfLineIndex + 1 < content.Length && content[endOfLineIndex + 1] == '\n')
                {
                    charactersToConsume++;
                }

                content = content[(endOfLineIndex + charactersToConsume)..];
            }

            line = line.Trim();
            if (line.IsEmpty || line[0] == '#')
                continue;

            var separatorIndex = line.IndexOf(':');
            if (separatorIndex <= 0)
                continue;

            var username = line[..separatorIndex];
            if (username.IsEmpty)
                continue;

            var passwordHash = line[(separatorIndex + 1)..];
            if (passwordHash.IsEmpty)
                continue;

            entries.TryAdd(username.ToString(), passwordHash.ToString());
        }

        return new HtpasswdFile(entries, allowPlaintextPasswords);
    }

    /// <summary>
    /// Loads and parses an htpasswd file from disk. Entries whose format is not recognized are rejected.
    /// </summary>
    /// <param name="file">The path of the htpasswd file.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static Task<HtpasswdFile> LoadAsync(string file) => LoadAsync(file, allowPlaintextPasswords: false, CancellationToken.None);

    /// <summary>
    /// Loads and parses an htpasswd file from disk. Entries whose format is not recognized are rejected.
    /// </summary>
    /// <param name="file">The path of the htpasswd file.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static Task<HtpasswdFile> LoadAsync(string file, CancellationToken cancellationToken) => LoadAsync(file, allowPlaintextPasswords: false, cancellationToken);

    /// <summary>
    /// Loads and parses an htpasswd file from disk.
    /// </summary>
    /// <param name="file">The path of the htpasswd file.</param>
    /// <param name="allowPlaintextPasswords">
    /// <see langword="true"/> to compare an entry whose format is not recognized against the password as plaintext;
    /// <see langword="false"/> to reject it. Enabling this also accepts hashes the library does not implement, such as
    /// traditional DES crypt, as plaintext passwords.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static async Task<HtpasswdFile> LoadAsync(string file, bool allowPlaintextPasswords, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);

        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await LoadAsync(reader, allowPlaintextPasswords, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Loads and parses an htpasswd file from a <see cref="TextReader"/>. Entries whose format is not recognized are rejected.
    /// </summary>
    /// <param name="file">The reader containing the htpasswd content.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static Task<HtpasswdFile> LoadAsync(TextReader file) => LoadAsync(file, allowPlaintextPasswords: false, CancellationToken.None);

    /// <summary>
    /// Loads and parses an htpasswd file from a <see cref="TextReader"/>. Entries whose format is not recognized are rejected.
    /// </summary>
    /// <param name="file">The reader containing the htpasswd content.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static Task<HtpasswdFile> LoadAsync(TextReader file, CancellationToken cancellationToken) => LoadAsync(file, allowPlaintextPasswords: false, cancellationToken);

    /// <summary>
    /// Loads and parses an htpasswd file from a <see cref="TextReader"/>.
    /// </summary>
    /// <param name="file">The reader containing the htpasswd content.</param>
    /// <param name="allowPlaintextPasswords">
    /// <see langword="true"/> to compare an entry whose format is not recognized against the password as plaintext;
    /// <see langword="false"/> to reject it.
    /// </param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static async Task<HtpasswdFile> LoadAsync(TextReader file, bool allowPlaintextPasswords, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);

        var content = await file.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return Parse(content, allowPlaintextPasswords);
    }

    /// <summary>
    /// Verifies a username and password against the current htpasswd entries.
    /// </summary>
    /// <param name="username">The username to verify.</param>
    /// <param name="password">The plaintext password to verify. A password longer than 1024 characters is always rejected.</param>
    /// <returns><see langword="true"/> if the credentials are valid; otherwise, <see langword="false"/>.</returns>
    public bool VerifyCredentials(string username, string password)
    {
        ArgumentNullException.ThrowIfNull(username);
        ArgumentNullException.ThrowIfNull(password);

        return VerifyCredentials(username.AsSpan(), password.AsSpan());
    }

    /// <summary>
    /// Verifies a username and password against the current htpasswd entries.
    /// </summary>
    /// <param name="username">The username to verify.</param>
    /// <param name="password">The plaintext password to verify. A password longer than 1024 characters is always rejected.</param>
    /// <returns><see langword="true"/> if the credentials are valid; otherwise, <see langword="false"/>.</returns>
    public bool VerifyCredentials(ReadOnlySpan<char> username, ReadOnlySpan<char> password)
    {
        // The crypt algorithms hash the password once per password byte, so their cost grows quadratically
        // with the length of an attacker-supplied value. Apache caps the password at 255 characters.
        if (password.Length > MaxPasswordLength)
            return false;

        if (!_entriesLookup.TryGetValue(username, out var expectedPasswordHash))
            return false;

        var expectedPasswordHashSpan = expectedPasswordHash.AsSpan();
        if (IsBcryptHash(expectedPasswordHashSpan))
            return Bcrypt.Verify(password, expectedPasswordHashSpan);

        if (expectedPasswordHashSpan.StartsWith(Sha1Prefix, StringComparison.Ordinal))
            return VerifySha1(password, expectedPasswordHashSpan[Sha1Prefix.Length..]);

        if (expectedPasswordHashSpan.StartsWith(Apr1Prefix, StringComparison.Ordinal))
            return VerifyMd5Crypt(password, expectedPasswordHashSpan, Apr1Prefix);

        if (expectedPasswordHashSpan.StartsWith(Md5CryptPrefix, StringComparison.Ordinal))
            return VerifyMd5Crypt(password, expectedPasswordHashSpan, Md5CryptPrefix);

        if (expectedPasswordHashSpan.StartsWith(Sha256CryptPrefix, StringComparison.Ordinal))
            return VerifyShaCrypt(password, expectedPasswordHashSpan, useSha512: false);

        if (expectedPasswordHashSpan.StartsWith(Sha512CryptPrefix, StringComparison.Ordinal))
            return VerifyShaCrypt(password, expectedPasswordHashSpan, useSha512: true);

        if (!_allowPlaintextPasswords)
            return false;

        return FixedTimeEquals(password, expectedPasswordHashSpan);
    }

    private static bool IsBcryptHash(ReadOnlySpan<char> hash)
    {
        foreach (var prefix in BcryptPrefixes)
        {
            if (hash.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    /// <summary>Compares two values in an amount of time that does not depend on where they start to differ.</summary>
    /// <remarks>
    /// The spans are reinterpreted as bytes rather than encoded, so no buffer is needed on the verification path.
    /// As with <see cref="CryptographicOperations.FixedTimeEquals(System.ReadOnlySpan{byte}, System.ReadOnlySpan{byte})"/>,
    /// a length difference is still observable.
    /// </remarks>
    private static bool FixedTimeEquals(ReadOnlySpan<char> left, ReadOnlySpan<char> right)
        => CryptographicOperations.FixedTimeEquals(unsafe(MemoryMarshal.AsBytes(left)), unsafe(MemoryMarshal.AsBytes(right)));

    private static bool VerifyMd5Crypt(ReadOnlySpan<char> password, ReadOnlySpan<char> expectedHash, string prefix)
    {
        if (!TryParseMd5CryptHash(expectedHash, prefix, out var salt, out _))
            return false;

        Span<char> computedHash = stackalloc char[MaxCryptHashLength];
        var computedHashLength = CreateMd5CryptHash(password, salt, prefix, computedHash);
        return FixedTimeEquals(expectedHash, computedHash[..computedHashLength]);
    }

    private static bool VerifyShaCrypt(ReadOnlySpan<char> password, ReadOnlySpan<char> expectedHash, bool useSha512)
    {
        var expectedChecksumLength = useSha512 ? 86 : 43;
        var prefix = useSha512 ? Sha512CryptPrefix : Sha256CryptPrefix;

        if (!TryParseShaCryptHash(expectedHash, prefix, expectedChecksumLength, out var rounds, out var roundsCustom, out var salt, out _))
            return false;

        Span<char> computedHash = stackalloc char[MaxCryptHashLength];
        var computedHashLength = CreateShaCryptHash(password, salt, rounds, roundsCustom, useSha512, computedHash);
        return FixedTimeEquals(expectedHash, computedHash[..computedHashLength]);
    }

    private static bool TryParseMd5CryptHash(ReadOnlySpan<char> hash, string prefix, out ReadOnlySpan<char> salt, out ReadOnlySpan<char> checksum)
    {
        salt = default;
        checksum = default;

        if (!hash.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var remaining = hash[prefix.Length..];
        var separatorIndex = remaining.IndexOf('$');
        if (separatorIndex < 0)
            return false;

        salt = remaining[..separatorIndex];
        checksum = remaining[(separatorIndex + 1)..];

        if (salt.Length > Md5CryptSaltMaxLength || checksum.IsEmpty || checksum.Contains('$'))
            return false;

        return IsHash64String(salt) && IsHash64String(checksum);
    }

    private static bool TryParseShaCryptHash(ReadOnlySpan<char> hash, string prefix, int expectedChecksumLength, out int rounds, out bool roundsCustom, out ReadOnlySpan<char> salt, out ReadOnlySpan<char> checksum)
    {
        rounds = ShaCryptDefaultRounds;
        roundsCustom = false;
        salt = default;
        checksum = default;

        if (!hash.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        var remaining = hash[prefix.Length..];
        if (remaining.StartsWith(ShaCryptRoundsPrefix, StringComparison.Ordinal))
        {
            remaining = remaining[ShaCryptRoundsPrefix.Length..];

            var roundsSeparatorIndex = remaining.IndexOf('$');
            if (roundsSeparatorIndex <= 0)
                return false;

            var roundsText = remaining[..roundsSeparatorIndex];
            if (!int.TryParse(roundsText, NumberStyles.None, CultureInfo.InvariantCulture, out rounds))
                return false;

            if (rounds is < ShaCryptMinRounds or > ShaCryptMaxRounds)
                return false;

            roundsCustom = true;
            remaining = remaining[(roundsSeparatorIndex + 1)..];
        }

        var saltSeparatorIndex = remaining.IndexOf('$');
        if (saltSeparatorIndex < 0)
            return false;

        salt = remaining[..saltSeparatorIndex];
        checksum = remaining[(saltSeparatorIndex + 1)..];

        if (salt.Length > ShaCryptSaltMaxLength || checksum.Length != expectedChecksumLength || checksum.Contains('$'))
            return false;

        return IsHash64String(salt) && IsHash64String(checksum);
    }

    private static bool IsHash64String(ReadOnlySpan<char> value)
    {
        const string Hash64Characters = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        foreach (var c in value)
        {
            if (Hash64Characters.IndexOf(c, StringComparison.Ordinal) < 0)
                return false;
        }

        return true;
    }

    /// <summary>Writes the MD5-crypt hash of <paramref name="password"/> to <paramref name="destination"/> and returns its length.</summary>
    private static int CreateMd5CryptHash(ReadOnlySpan<char> password, ReadOnlySpan<char> salt, string prefix, Span<char> destination)
    {
        var byteCount = Encoding.UTF8.GetByteCount(password);
        byte[]? rentedBytes = null;

        var passwordBytes = byteCount <= MaxStackallocPasswordBytes
            ? stackalloc byte[byteCount]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);

        try
        {
            _ = Encoding.UTF8.GetBytes(password, passwordBytes);

            Span<byte> saltBytes = stackalloc byte[Md5CryptSaltMaxLength];
            saltBytes = saltBytes[..Encoding.ASCII.GetBytes(salt, saltBytes)];

            Span<byte> prefixBytes = stackalloc byte[Apr1Prefix.Length];
            prefixBytes = prefixBytes[..Encoding.ASCII.GetBytes(prefix, prefixBytes)];

            Span<byte> final = stackalloc byte[16];
            ComputeMd5CryptDigest(passwordBytes, saltBytes, prefixBytes, final);

            var position = 0;
            Append(destination, ref position, prefix);
            Append(destination, ref position, salt);
            destination[position++] = '$';
            AppendHash64From24Bit(destination, ref position, final[0], final[6], final[12], 4);
            AppendHash64From24Bit(destination, ref position, final[1], final[7], final[13], 4);
            AppendHash64From24Bit(destination, ref position, final[2], final[8], final[14], 4);
            AppendHash64From24Bit(destination, ref position, final[3], final[9], final[15], 4);
            AppendHash64From24Bit(destination, ref position, final[4], final[10], final[5], 4);
            AppendHash64From24Bit(destination, ref position, 0, 0, final[11], 2);
            return position;
        }
        finally
        {
            if (rentedBytes is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
        }
    }

    private static void ComputeMd5CryptDigest(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> prefix, Span<byte> final)
    {
#pragma warning disable CA5351 // MD5 is required to support the htpasswd $apr1$ and $1$ formats
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
#pragma warning restore CA5351

        hasher.AppendData(password);
        hasher.AppendData(salt);
        hasher.AppendData(password);
        _ = hasher.GetHashAndReset(final);

        hasher.AppendData(password);
        hasher.AppendData(prefix);
        hasher.AppendData(salt);

        for (var remaining = password.Length; remaining > 0; remaining -= final.Length)
        {
            hasher.AppendData(final[..Math.Min(final.Length, remaining)]);
        }

        ReadOnlySpan<byte> zeroByte = [0];
        for (var i = password.Length; i > 0; i >>= 1)
        {
            if ((i & 1) != 0)
            {
                hasher.AppendData(zeroByte);
            }
            else if (password.Length > 0)
            {
                hasher.AppendData(password[..1]);
            }
        }

        // Each round hashes the digest of the previous one: AppendData copies the data into the hash state, so the
        // next digest can be written over the buffer it reads from
        _ = hasher.GetHashAndReset(final);

        for (var i = 0; i < 1000; i++)
        {
            if ((i & 1) != 0)
            {
                hasher.AppendData(password);
            }
            else
            {
                hasher.AppendData(final);
            }

            if (i % 3 != 0)
            {
                hasher.AppendData(salt);
            }

            if (i % 7 != 0)
            {
                hasher.AppendData(password);
            }

            if ((i & 1) != 0)
            {
                hasher.AppendData(final);
            }
            else
            {
                hasher.AppendData(password);
            }

            _ = hasher.GetHashAndReset(final);
        }
    }

    /// <summary>Writes the SHA-crypt hash of <paramref name="password"/> to <paramref name="destination"/> and returns its length.</summary>
    private static int CreateShaCryptHash(ReadOnlySpan<char> password, ReadOnlySpan<char> salt, int rounds, bool roundsCustom, bool useSha512, Span<char> destination)
    {
        // One buffer holds the encoded password and the P sequence, which has the same length
        var byteCount = Encoding.UTF8.GetByteCount(password);
        byte[]? rentedBytes = null;

        var buffer = byteCount <= MaxStackallocPasswordBytes
            ? stackalloc byte[byteCount * 2]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(byteCount * 2)).AsSpan(0, byteCount * 2);

        try
        {
            var passwordBytes = buffer[..byteCount];
            _ = Encoding.UTF8.GetBytes(password, passwordBytes);

            Span<byte> saltBytes = stackalloc byte[ShaCryptSaltMaxLength];
            saltBytes = saltBytes[..Encoding.ASCII.GetBytes(salt, saltBytes)];

            Span<byte> sequenceS = stackalloc byte[ShaCryptSaltMaxLength];
            Span<byte> digest = stackalloc byte[64];
            digest = digest[..(useSha512 ? 64 : 32)];
            ComputeShaCryptDigest(passwordBytes, saltBytes, rounds, useSha512, buffer[byteCount..], sequenceS[..saltBytes.Length], digest);

            var position = 0;
            Append(destination, ref position, useSha512 ? Sha512CryptPrefix : Sha256CryptPrefix);
            if (roundsCustom)
            {
                Append(destination, ref position, ShaCryptRoundsPrefix);
                _ = rounds.TryFormat(destination[position..], out var roundsLength, provider: CultureInfo.InvariantCulture);
                position += roundsLength;
                destination[position++] = '$';
            }

            Append(destination, ref position, salt);
            destination[position++] = '$';
            if (useSha512)
            {
                AppendSha512Digest(destination, ref position, digest);
            }
            else
            {
                AppendSha256Digest(destination, ref position, digest);
            }

            return position;
        }
        finally
        {
            if (rentedBytes is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
        }
    }

    /// <summary>Computes the SHA-crypt digest in <paramref name="current"/>, whose length is the length of the hash.</summary>
    /// <param name="sequenceP">A buffer of the length of <paramref name="password"/>, for the P sequence.</param>
    /// <param name="sequenceS">A buffer of the length of <paramref name="salt"/>, for the S sequence.</param>
    private static void ComputeShaCryptDigest(ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int rounds, bool useSha512, Span<byte> sequenceP, Span<byte> sequenceS, Span<byte> current)
    {
        var hashAlgorithm = useSha512 ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA256;
        var digestLength = current.Length;

        using var hasher = IncrementalHash.CreateHash(hashAlgorithm);

        hasher.AppendData(password);
        hasher.AppendData(salt);
        hasher.AppendData(password);
        _ = hasher.GetHashAndReset(current);

        hasher.AppendData(password);
        hasher.AppendData(salt);
        for (var remaining = password.Length; remaining > 0; remaining -= digestLength)
        {
            hasher.AppendData(current[..Math.Min(digestLength, remaining)]);
        }

        for (var length = password.Length; length > 0; length >>= 1)
        {
            if ((length & 1) != 0)
            {
                hasher.AppendData(current);
            }
            else
            {
                hasher.AppendData(password);
            }
        }

        // AppendData copies the data into the hash state, so a digest can be written over the buffer it was computed from
        _ = hasher.GetHashAndReset(current);

        Span<byte> digest = stackalloc byte[64];
        digest = digest[..digestLength];

        for (var i = 0; i < password.Length; i++)
        {
            hasher.AppendData(password);
        }

        _ = hasher.GetHashAndReset(digest);
        FillRepeated(digest, sequenceP);

        for (var i = 0; i < 16 + current[0]; i++)
        {
            hasher.AppendData(salt);
        }

        _ = hasher.GetHashAndReset(digest);
        FillRepeated(digest, sequenceS);

        for (var i = 0; i < rounds; i++)
        {
            if ((i & 1) != 0)
            {
                hasher.AppendData(sequenceP);
            }
            else
            {
                hasher.AppendData(current);
            }

            if (i % 3 != 0)
            {
                hasher.AppendData(sequenceS);
            }

            if (i % 7 != 0)
            {
                hasher.AppendData(sequenceP);
            }

            if ((i & 1) != 0)
            {
                hasher.AppendData(current);
            }
            else
            {
                hasher.AppendData(sequenceP);
            }

            _ = hasher.GetHashAndReset(current);
        }
    }

    /// <summary>Fills <paramref name="destination"/> with copies of <paramref name="source"/>, the last one truncated.</summary>
    private static void FillRepeated(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        for (var offset = 0; offset < destination.Length; offset += source.Length)
        {
            source[..Math.Min(source.Length, destination.Length - offset)].CopyTo(destination[offset..]);
        }
    }

    private static void AppendSha256Digest(Span<char> destination, ref int position, ReadOnlySpan<byte> digest)
    {
        AppendHash64From24Bit(destination, ref position, digest[0], digest[10], digest[20], 4);
        AppendHash64From24Bit(destination, ref position, digest[21], digest[1], digest[11], 4);
        AppendHash64From24Bit(destination, ref position, digest[12], digest[22], digest[2], 4);
        AppendHash64From24Bit(destination, ref position, digest[3], digest[13], digest[23], 4);
        AppendHash64From24Bit(destination, ref position, digest[24], digest[4], digest[14], 4);
        AppendHash64From24Bit(destination, ref position, digest[15], digest[25], digest[5], 4);
        AppendHash64From24Bit(destination, ref position, digest[6], digest[16], digest[26], 4);
        AppendHash64From24Bit(destination, ref position, digest[27], digest[7], digest[17], 4);
        AppendHash64From24Bit(destination, ref position, digest[18], digest[28], digest[8], 4);
        AppendHash64From24Bit(destination, ref position, digest[9], digest[19], digest[29], 4);
        AppendHash64From24Bit(destination, ref position, 0, digest[31], digest[30], 3);
    }

    private static void AppendSha512Digest(Span<char> destination, ref int position, ReadOnlySpan<byte> digest)
    {
        AppendHash64From24Bit(destination, ref position, digest[0], digest[21], digest[42], 4);
        AppendHash64From24Bit(destination, ref position, digest[22], digest[43], digest[1], 4);
        AppendHash64From24Bit(destination, ref position, digest[44], digest[2], digest[23], 4);
        AppendHash64From24Bit(destination, ref position, digest[3], digest[24], digest[45], 4);
        AppendHash64From24Bit(destination, ref position, digest[25], digest[46], digest[4], 4);
        AppendHash64From24Bit(destination, ref position, digest[47], digest[5], digest[26], 4);
        AppendHash64From24Bit(destination, ref position, digest[6], digest[27], digest[48], 4);
        AppendHash64From24Bit(destination, ref position, digest[28], digest[49], digest[7], 4);
        AppendHash64From24Bit(destination, ref position, digest[50], digest[8], digest[29], 4);
        AppendHash64From24Bit(destination, ref position, digest[9], digest[30], digest[51], 4);
        AppendHash64From24Bit(destination, ref position, digest[31], digest[52], digest[10], 4);
        AppendHash64From24Bit(destination, ref position, digest[53], digest[11], digest[32], 4);
        AppendHash64From24Bit(destination, ref position, digest[12], digest[33], digest[54], 4);
        AppendHash64From24Bit(destination, ref position, digest[34], digest[55], digest[13], 4);
        AppendHash64From24Bit(destination, ref position, digest[56], digest[14], digest[35], 4);
        AppendHash64From24Bit(destination, ref position, digest[15], digest[36], digest[57], 4);
        AppendHash64From24Bit(destination, ref position, digest[37], digest[58], digest[16], 4);
        AppendHash64From24Bit(destination, ref position, digest[59], digest[17], digest[38], 4);
        AppendHash64From24Bit(destination, ref position, digest[18], digest[39], digest[60], 4);
        AppendHash64From24Bit(destination, ref position, digest[40], digest[61], digest[19], 4);
        AppendHash64From24Bit(destination, ref position, digest[62], digest[20], digest[41], 4);
        AppendHash64From24Bit(destination, ref position, 0, 0, digest[63], 2);
    }

    private static void Append(Span<char> destination, ref int position, ReadOnlySpan<char> value)
    {
        value.CopyTo(destination[position..]);
        position += value.Length;
    }

    private static void AppendHash64From24Bit(Span<char> destination, ref int position, int byte2, int byte1, int byte0, int count)
    {
        const string Hash64Characters = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";
        var value = (uint)((byte2 << 16) | (byte1 << 8) | byte0);
        for (var i = 0; i < count; i++)
        {
            destination[position++] = Hash64Characters[(int)(value & 0x3f)];
            value >>= 6;
        }
    }

    private static bool VerifySha1(ReadOnlySpan<char> password, ReadOnlySpan<char> expectedHash)
    {
        var byteCount = Encoding.UTF8.GetByteCount(password);
        byte[]? rentedBytes = null;

        var passwordBytes = byteCount <= 256
            ? stackalloc byte[byteCount]
            : (rentedBytes = ArrayPool<byte>.Shared.Rent(byteCount)).AsSpan(0, byteCount);

        try
        {
            _ = Encoding.UTF8.GetBytes(password, passwordBytes);

            Span<byte> hashBytes = stackalloc byte[20];
#pragma warning disable CA5350 // SHA1 is required to support the htpasswd {SHA} format
            _ = SHA1.HashData(passwordBytes, hashBytes);
#pragma warning restore CA5350

            Span<char> base64 = stackalloc char[28];
            _ = Convert.TryToBase64Chars(hashBytes, base64, out var charsWritten);

            return FixedTimeEquals(expectedHash, base64[..charsWritten]);
        }
        finally
        {
            if (rentedBytes is not null)
            {
                ArrayPool<byte>.Shared.Return(rentedBytes, clearArray: true);
            }
        }
    }
}