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
    private const int Md5CryptRounds = 1000;

    // The lengths of the salts are in bytes: the crypt functions of the C libraries read the bytes of the file
    private const int Md5CryptSaltMaxLength = 8;
    private const int ShaCryptSaltMaxLength = 16;
    private const int ShaCryptDefaultRounds = 5000;
    private const int ShaCryptMinRounds = 1000;
    // The format allows up to 999_999_999 rounds. Computing that many takes hours, so a hash asking for
    // more rounds than we are willing to compute is rejected instead of being verified.
    private const int ShaCryptMaxRounds = 10_000_000;
    private const int Sha256CryptChecksumLength = 43;
    private const int Sha512CryptChecksumLength = 86;
    private const string Sha1Prefix = "{SHA}";

    // The crypt algorithms hash the password once per byte of its UTF-8 encoding, and hash it again in each round, so the
    // cost of a verification grows quadratically with the length of a value the client chooses. The htpasswd tool of Apache
    // does not accept a longer password either.
    private const int MaxPasswordLengthInBytes = 255;

    // The longest message a round of a crypt function hashes: the password twice, the salt and the digest of the previous round
    private const int MaxRoundMessageLength = (2 * MaxPasswordLengthInBytes) + ShaCryptSaltMaxLength + 64;

    // The longest hash the crypt functions compute: "$5$rounds=10000000$" (19 characters), a salt of 16 characters,
    // '$' and the 86 characters of a SHA-512 checksum
    private const int MaxCryptHashLength = 128;

    private static readonly string[] BcryptPrefixes = ["$2a$", "$2b$", "$2y$"];
    private readonly Dictionary<string, string> _entries;
    private readonly Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> _entriesLookup;
    private readonly bool _allowPlaintextPasswords;
    private readonly int _maxBcryptWorkFactor;
    private readonly string? _unknownUserPasswordHash;

    private HtpasswdFile(Dictionary<string, string> entries, bool allowPlaintextPasswords, int maxBcryptWorkFactor)
    {
        _entries = entries;
        _entriesLookup = entries.GetAlternateLookup<ReadOnlySpan<char>>();
        _allowPlaintextPasswords = allowPlaintextPasswords;
        _maxBcryptWorkFactor = maxBcryptWorkFactor;
        _unknownUserPasswordHash = GetUnknownUserPasswordHash(entries, maxBcryptWorkFactor);
    }

    /// <summary>Gets a value indicating whether entries whose format is not recognized are compared as plaintext passwords.</summary>
    public bool AllowPlaintextPasswords => _allowPlaintextPasswords;

    /// <summary>Gets the highest work factor of the bcrypt hashes that are verified. An entry with a higher work factor never matches a password.</summary>
    public int MaxBcryptWorkFactor => _maxBcryptWorkFactor;

    /// <summary>Gets the list of usernames in the file.</summary>
    public ICollection<string> Usernames => _entries.Keys;

    /// <summary>Gets the number of entries in the file.</summary>
    public int Count => _entries.Count;

    /// <summary>Gets the hash the password of an unknown user is verified against, or <see langword="null"/> when there is none.</summary>
    internal string? UnknownUserPasswordHash => _unknownUserPasswordHash;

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

    /// <summary>Parses the content of an htpasswd file.</summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <param name="options">The options that define how the entries are verified.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(string content, HtpasswdFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(content);
        return Parse(content.AsSpan(), options);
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
        => Parse(content, allowPlaintextPasswords, HtpasswdFileOptions.DefaultMaxBcryptWorkFactor);

    /// <summary>
    /// Parses the content of an htpasswd file.
    /// </summary>
    /// <param name="content">The text content of the htpasswd file.</param>
    /// <param name="options">The options that define how the entries are verified.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static HtpasswdFile Parse(ReadOnlySpan<char> content, HtpasswdFileOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return Parse(content, options.AllowPlaintextPasswords, options.MaxBcryptWorkFactor);
    }

    private static HtpasswdFile Parse(ReadOnlySpan<char> content, bool allowPlaintextPasswords, int maxBcryptWorkFactor)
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

            // Apache httpd and nginx stop reading the password at the next ':', so the rest of the line is a comment. No
            // supported hash contains this character.
            var passwordHash = line[(separatorIndex + 1)..];
            var commentSeparatorIndex = passwordHash.IndexOf(':');
            if (commentSeparatorIndex >= 0)
            {
                passwordHash = passwordHash[..commentSeparatorIndex];
            }

            if (passwordHash.IsEmpty)
                continue;

            entries.TryAdd(username.ToString(), passwordHash.ToString());
        }

        return new HtpasswdFile(entries, allowPlaintextPasswords, maxBcryptWorkFactor);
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
    /// Loads and parses an htpasswd file from disk.
    /// </summary>
    /// <param name="file">The path of the htpasswd file.</param>
    /// <param name="options">The options that define how the entries are verified.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static async Task<HtpasswdFile> LoadAsync(string file, HtpasswdFileOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(options);

        await using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: 4096, useAsync: true);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
        return await LoadAsync(reader, options, cancellationToken).ConfigureAwait(false);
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
    /// Loads and parses an htpasswd file from a <see cref="TextReader"/>.
    /// </summary>
    /// <param name="file">The reader containing the htpasswd content.</param>
    /// <param name="options">The options that define how the entries are verified.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <returns>A parsed <see cref="HtpasswdFile"/> instance.</returns>
    public static async Task<HtpasswdFile> LoadAsync(TextReader file, HtpasswdFileOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(options);

        var content = await file.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        return Parse(content, options);
    }

    /// <summary>
    /// Verifies a username and password against the current htpasswd entries.
    /// </summary>
    /// <param name="username">The username to verify.</param>
    /// <param name="password">The plaintext password to verify. A password whose UTF-8 encoding is longer than 255 bytes is always rejected.</param>
    /// <returns><see langword="true"/> if the credentials are valid; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// The password of an unknown user is verified against the hash of an entry of the file, and the result is ignored, so
    /// that rejecting an unknown user takes about as long as rejecting a wrong password.
    /// </remarks>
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
    /// <param name="password">The plaintext password to verify. A password whose UTF-8 encoding is longer than 255 bytes is always rejected.</param>
    /// <returns><see langword="true"/> if the credentials are valid; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// The password of an unknown user is verified against the hash of an entry of the file, and the result is ignored, so
    /// that rejecting an unknown user takes about as long as rejecting a wrong password.
    /// </remarks>
    public bool VerifyCredentials(ReadOnlySpan<char> username, ReadOnlySpan<char> password)
    {
        // UTF-8 encodes each character in one byte at least, so a password with more characters is too long whatever they are
        if (password.Length > MaxPasswordLengthInBytes || Encoding.UTF8.GetByteCount(password) > MaxPasswordLengthInBytes)
            return false;

        if (!_entriesLookup.TryGetValue(username, out var expectedPasswordHash))
        {
            // Rejecting the user without hashing the password would be much faster than rejecting a wrong password, so the
            // response time would tell which usernames exist
            if (_unknownUserPasswordHash is not null)
            {
                _ = VerifyPassword(password, _unknownUserPasswordHash);
            }

            return false;
        }

        return VerifyPassword(password, expectedPasswordHash);
    }

    private bool VerifyPassword(ReadOnlySpan<char> password, ReadOnlySpan<char> expectedPasswordHash)
    {
        if (IsBcryptHash(expectedPasswordHash))
            return Bcrypt.Verify(password, expectedPasswordHash, _maxBcryptWorkFactor);

        if (expectedPasswordHash.StartsWith(Sha1Prefix, StringComparison.Ordinal))
            return VerifySha1(password, expectedPasswordHash[Sha1Prefix.Length..]);

        if (expectedPasswordHash.StartsWith(Apr1Prefix, StringComparison.Ordinal))
            return VerifyMd5Crypt(password, expectedPasswordHash, Apr1Prefix);

        if (expectedPasswordHash.StartsWith(Md5CryptPrefix, StringComparison.Ordinal))
            return VerifyMd5Crypt(password, expectedPasswordHash, Md5CryptPrefix);

        if (expectedPasswordHash.StartsWith(Sha256CryptPrefix, StringComparison.Ordinal))
            return VerifyShaCrypt(password, expectedPasswordHash, useSha512: false);

        if (expectedPasswordHash.StartsWith(Sha512CryptPrefix, StringComparison.Ordinal))
            return VerifyShaCrypt(password, expectedPasswordHash, useSha512: true);

        if (!_allowPlaintextPasswords)
            return false;

        return FixedTimeEquals(password, expectedPasswordHash);
    }

    /// <summary>Gets the hash the password of an unknown user is verified against.</summary>
    /// <remarks>
    /// It is the hash of an entry of the most common kind and cost in the file, so that rejecting an unknown user costs as
    /// much as rejecting a wrong password of most users. It is <see langword="null"/> when most entries are verified without
    /// hashing the password (plaintext, an unrecognized format, a malformed hash or a work factor above the limit): rejecting
    /// an unknown user then costs about as little.
    /// </remarks>
    private static string? GetUnknownUserPasswordHash(Dictionary<string, string> entries, int maxBcryptWorkFactor)
    {
        var counts = new Dictionary<(HashKind Kind, int Cost), int>();
        string? result = null;
        var highestCount = 0;
        foreach (var hash in entries.Values)
        {
            var cost = GetVerificationCost(hash, maxBcryptWorkFactor);
            counts.TryGetValue(cost, out var count);
            count++;
            counts[cost] = count;
            if (count > highestCount)
            {
                highestCount = count;
                result = cost.Kind is HashKind.None ? null : hash;
            }
        }

        return result;
    }

    /// <summary>Gets the kind of a hash and the parameter its verification time depends on: the work factor or the rounds.</summary>
    private static (HashKind Kind, int Cost) GetVerificationCost(ReadOnlySpan<char> hash, int maxBcryptWorkFactor)
    {
        if (IsBcryptHash(hash))
            return Bcrypt.TryParseHash(hash, out var info) && info.WorkFactor <= maxBcryptWorkFactor ? (HashKind.Bcrypt, info.WorkFactor) : default;

        if (hash.StartsWith(Sha1Prefix, StringComparison.Ordinal))
            return (HashKind.Sha1, 0);

        if (hash.StartsWith(Apr1Prefix, StringComparison.Ordinal))
            return TryParseMd5CryptHash(hash, Apr1Prefix, out _, out _) ? (HashKind.Md5Crypt, 0) : default;

        if (hash.StartsWith(Md5CryptPrefix, StringComparison.Ordinal))
            return TryParseMd5CryptHash(hash, Md5CryptPrefix, out _, out _) ? (HashKind.Md5Crypt, 0) : default;

        if (hash.StartsWith(Sha256CryptPrefix, StringComparison.Ordinal))
            return TryParseShaCryptHash(hash, Sha256CryptPrefix, Sha256CryptChecksumLength, out var rounds, out _, out _, out _) ? (HashKind.Sha256Crypt, rounds) : default;

        if (hash.StartsWith(Sha512CryptPrefix, StringComparison.Ordinal))
            return TryParseShaCryptHash(hash, Sha512CryptPrefix, Sha512CryptChecksumLength, out var rounds, out _, out _, out _) ? (HashKind.Sha512Crypt, rounds) : default;

        return default;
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
        var expectedChecksumLength = useSha512 ? Sha512CryptChecksumLength : Sha256CryptChecksumLength;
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

        // The algorithm accepts any character but '$' in the salt, and "openssl passwd -salt" writes them
        if (!IsSaltShortEnough(salt, Md5CryptSaltMaxLength) || checksum.IsEmpty)
            return false;

        return IsHash64String(checksum);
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

        // The specification accepts any character but '$' in the salt, and "openssl passwd -salt" writes them
        if (!IsSaltShortEnough(salt, ShaCryptSaltMaxLength) || checksum.Length != expectedChecksumLength)
            return false;

        return IsHash64String(checksum);
    }

    // UTF-8 encodes each character in one byte at least: a long salt is rejected without reading it
    private static bool IsSaltShortEnough(ReadOnlySpan<char> salt, int maxLengthInBytes)
        => salt.Length <= maxLengthInBytes && Encoding.UTF8.GetByteCount(salt) <= maxLengthInBytes;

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
        // VerifyCredentials rejects a longer password
        Span<byte> passwordBytes = stackalloc byte[MaxPasswordLengthInBytes];
        passwordBytes = passwordBytes[..Encoding.UTF8.GetBytes(password, passwordBytes)];

        Span<byte> saltBytes = stackalloc byte[Md5CryptSaltMaxLength];
        saltBytes = saltBytes[..Encoding.UTF8.GetBytes(salt, saltBytes)];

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

        _ = hasher.GetHashAndReset(final);

        Span<byte> message = stackalloc byte[MaxRoundMessageLength];
        for (var i = 0; i < Md5CryptRounds; i++)
        {
            var messageLength = WriteRoundMessage(message, i, password, salt, final);
            hasher.AppendData(message[..messageLength]);
            _ = hasher.GetHashAndReset(final);
        }
    }

    /// <summary>Writes the message that a round of MD5-crypt or SHA-crypt hashes, and returns its length.</summary>
    /// <remarks>
    /// Every call to the hash goes to the native library of the platform, which costs more than copying the few bytes of the
    /// parts: appending the message once is up to 1.6 times as fast as appending each part. The one-shot methods, such as
    /// SHA512.HashData, are slower: they create a native hash for each round.
    /// </remarks>
    private static int WriteRoundMessage(Span<byte> destination, int round, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, ReadOnlySpan<byte> digest)
    {
        var isOdd = (round & 1) != 0;
        var position = 0;
        Append(destination, ref position, isOdd ? password : digest);
        if (round % 3 != 0)
        {
            Append(destination, ref position, salt);
        }

        if (round % 7 != 0)
        {
            Append(destination, ref position, password);
        }

        Append(destination, ref position, isOdd ? digest : password);
        return position;

        static void Append(Span<byte> destination, ref int position, ReadOnlySpan<byte> value)
        {
            value.CopyTo(destination[position..]);
            position += value.Length;
        }
    }

    /// <summary>Writes the SHA-crypt hash of <paramref name="password"/> to <paramref name="destination"/> and returns its length.</summary>
    private static int CreateShaCryptHash(ReadOnlySpan<char> password, ReadOnlySpan<char> salt, int rounds, bool roundsCustom, bool useSha512, Span<char> destination)
    {
        // VerifyCredentials rejects a longer password
        Span<byte> passwordBytes = stackalloc byte[MaxPasswordLengthInBytes];
        passwordBytes = passwordBytes[..Encoding.UTF8.GetBytes(password, passwordBytes)];

        Span<byte> saltBytes = stackalloc byte[ShaCryptSaltMaxLength];
        saltBytes = saltBytes[..Encoding.UTF8.GetBytes(salt, saltBytes)];

        Span<byte> sequenceP = stackalloc byte[MaxPasswordLengthInBytes];
        Span<byte> sequenceS = stackalloc byte[ShaCryptSaltMaxLength];
        Span<byte> digest = stackalloc byte[64];
        digest = digest[..(useSha512 ? 64 : 32)];
        ComputeShaCryptDigest(passwordBytes, saltBytes, rounds, useSha512, sequenceP[..passwordBytes.Length], sequenceS[..saltBytes.Length], digest);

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

        Span<byte> message = stackalloc byte[MaxRoundMessageLength];
        for (var i = 0; i < rounds; i++)
        {
            var messageLength = WriteRoundMessage(message, i, sequenceP, sequenceS, current);
            hasher.AppendData(message[..messageLength]);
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
        // VerifyCredentials rejects a longer password
        Span<byte> passwordBytes = stackalloc byte[MaxPasswordLengthInBytes];
        passwordBytes = passwordBytes[..Encoding.UTF8.GetBytes(password, passwordBytes)];

        Span<byte> hashBytes = stackalloc byte[20];
#pragma warning disable CA5350 // SHA1 is required to support the htpasswd {SHA} format
        _ = SHA1.HashData(passwordBytes, hashBytes);
#pragma warning restore CA5350

        Span<char> base64 = stackalloc char[28];
        _ = Convert.TryToBase64Chars(hashBytes, base64, out var charsWritten);

        return FixedTimeEquals(expectedHash, base64[..charsWritten]);
    }

    /// <summary>The kinds of hashes whose verification costs differ.</summary>
    private enum HashKind
    {
        /// <summary>Verified without hashing the password: plaintext, an unrecognized format or a malformed hash.</summary>
        None,
        Sha1,
        Md5Crypt,
        Sha256Crypt,
        Sha512Crypt,
        Bcrypt,
    }
}