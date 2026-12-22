namespace Meziantou.Framework.Hashing;

/// <summary>
/// Provides helper methods to hash and verify passwords using BCrypt.
/// </summary>
/// <remarks>
/// <para>
/// BCrypt hashes are encoded as modular crypt strings such as <c>$2b$12$...</c> where the revision is
/// one of <c>2</c>, <c>2a</c>, <c>2b</c>, <c>2x</c>, or <c>2y</c>, and the work factor (cost) is in the range
/// <c>4</c> to <c>31</c>.
/// </para>
/// <para>
/// Per the BCrypt specification, input is processed as UTF-8 and only the first 72 bytes are used. Use
/// <see cref="IsPasswordTruncated(string)"/> to find the passwords whose end is ignored.
/// </para>
/// </remarks>
public static partial class Bcrypt
{
    /// <summary>Minimum BCrypt work factor (cost).</summary>
    public const int MinWorkFactor = 4;

    /// <summary>Maximum BCrypt work factor (cost).</summary>
    public const int MaxWorkFactor = 31;

    /// <summary>Default BCrypt work factor.</summary>
    public const int DefaultWorkFactor = 11;

    /// <summary>Maximum number of UTF-8 bytes used by BCrypt for a password.</summary>
    public const int MaxPasswordLengthInBytes = 72;

    /// <summary>Generates a BCrypt salt for the specified work factor and revision.</summary>
    /// <param name="workFactor">The BCrypt work factor. Must be between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>.</param>
    /// <param name="version">The BCrypt revision to generate.</param>
    /// <returns>A BCrypt salt string.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is <see cref="BcryptVersion.Revision2"/> or <see cref="BcryptVersion.Revision2X"/>, neither of which can be generated.</exception>
    public static string GenerateSalt(int workFactor = DefaultWorkFactor, BcryptVersion version = BcryptVersion.Revision2B)
    {
        var minorRevision = ToMinorRevision(version);
        return BcryptImplementation.GenerateSalt(workFactor, minorRevision);
    }

    /// <summary>Hashes a password using BCrypt and a generated salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="workFactor">The BCrypt work factor. Must be between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>.</param>
    /// <param name="version">The BCrypt revision to generate.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    public static string HashPassword(string password, int workFactor = DefaultWorkFactor, BcryptVersion version = BcryptVersion.Revision2B)
    {
        ArgumentNullException.ThrowIfNull(password);
        return HashPassword(password.AsSpan(), workFactor, version);
    }

    /// <summary>Hashes a password using BCrypt and a generated salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="workFactor">The BCrypt work factor. Must be between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>.</param>
    /// <param name="version">The BCrypt revision to generate.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    public static string HashPassword(ReadOnlySpan<char> password, int workFactor = DefaultWorkFactor, BcryptVersion version = BcryptVersion.Revision2B)
    {
        return HashPassword(password, workFactor, version, CancellationToken.None);
    }

    /// <summary>Hashes a password using BCrypt and a generated salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="workFactor">The BCrypt work factor. Must be between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>.</param>
    /// <param name="version">The BCrypt revision to generate.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is <see cref="BcryptVersion.Revision2"/> or <see cref="BcryptVersion.Revision2X"/>, neither of which can be generated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(string password, int workFactor, BcryptVersion version, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        return HashPassword(password.AsSpan(), workFactor, version, cancellationToken);
    }

    /// <summary>Hashes a password using BCrypt and a generated salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="workFactor">The BCrypt work factor. Must be between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>.</param>
    /// <param name="version">The BCrypt revision to generate.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is <see cref="BcryptVersion.Revision2"/> or <see cref="BcryptVersion.Revision2X"/>, neither of which can be generated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(ReadOnlySpan<char> password, int workFactor, BcryptVersion version, CancellationToken cancellationToken)
    {
        return HashPassword(password, GenerateSalt(workFactor, version), cancellationToken);
    }

    /// <summary>Hashes a password using a specific BCrypt salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="salt">The BCrypt salt string.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="FormatException"><paramref name="salt"/> is not a valid BCrypt salt: bad revision, a work factor outside <see cref="MinWorkFactor"/>..<see cref="MaxWorkFactor"/>, or a malformed payload.</exception>
    /// <exception cref="NotSupportedException"><paramref name="salt"/> uses the <c>$2x$</c> revision, which is not supported.</exception>
    public static string HashPassword(string password, string salt)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);

        return HashPassword(password.AsSpan(), salt.AsSpan());
    }

    /// <summary>Hashes a password using a specific BCrypt salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="salt">The BCrypt salt string.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="FormatException"><paramref name="salt"/> is not a valid BCrypt salt: bad revision, a work factor outside <see cref="MinWorkFactor"/>..<see cref="MaxWorkFactor"/>, or a malformed payload.</exception>
    /// <exception cref="NotSupportedException"><paramref name="salt"/> uses the <c>$2x$</c> revision, which is not supported.</exception>
    public static string HashPassword(ReadOnlySpan<char> password, ReadOnlySpan<char> salt)
    {
        return HashPassword(password, salt, CancellationToken.None);
    }

    /// <summary>Hashes a password using a specific BCrypt salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="salt">The BCrypt salt string.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="FormatException"><paramref name="salt"/> is not a valid BCrypt salt: bad revision, a work factor outside <see cref="MinWorkFactor"/>..<see cref="MaxWorkFactor"/>, or a malformed payload.</exception>
    /// <exception cref="NotSupportedException"><paramref name="salt"/> uses the <c>$2x$</c> revision, which is not supported.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(string password, string salt, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(salt);

        return HashPassword(password.AsSpan(), salt.AsSpan(), cancellationToken);
    }

    /// <summary>Hashes a password using a specific BCrypt salt.</summary>
    /// <param name="password">The password to hash.</param>
    /// <param name="salt">The BCrypt salt string.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns>The BCrypt hash string.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains a NUL character, or cannot be encoded as UTF-8 because it contains an unpaired surrogate.</exception>
    /// <exception cref="FormatException"><paramref name="salt"/> is not a valid BCrypt salt: bad revision, a work factor outside <see cref="MinWorkFactor"/>..<see cref="MaxWorkFactor"/>, or a malformed payload.</exception>
    /// <exception cref="NotSupportedException"><paramref name="salt"/> uses the <c>$2x$</c> revision, which is not supported.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(ReadOnlySpan<char> password, ReadOnlySpan<char> salt, CancellationToken cancellationToken)
    {
        return BcryptImplementation.HashPassword(password, salt, cancellationToken);
    }

    /// <summary>Determines whether BCrypt ignores the end of a password, because it is longer than <see cref="MaxPasswordLengthInBytes"/> bytes in UTF-8.</summary>
    /// <param name="password">The password.</param>
    /// <returns><see langword="true"/> if BCrypt ignores a part of the password; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// Every password that starts with the same <see cref="MaxPasswordLengthInBytes"/> bytes verifies against the same hash.
    /// Check the value given to <see cref="HashPassword(string, int, BcryptVersion)"/> when a user chooses a password, in
    /// particular when the application puts something before it, such as a user name or a pepper: once this prefix reaches the
    /// limit, every password is accepted. Do not reject a long password when verifying it: its hash may already exist.
    /// </remarks>
    public static bool IsPasswordTruncated(string password)
    {
        ArgumentNullException.ThrowIfNull(password);
        return IsPasswordTruncated(password.AsSpan());
    }

    /// <summary>Determines whether BCrypt ignores the end of a password, because it is longer than <see cref="MaxPasswordLengthInBytes"/> bytes in UTF-8.</summary>
    /// <param name="password">The password.</param>
    /// <returns><see langword="true"/> if BCrypt ignores a part of the password; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// Every password that starts with the same <see cref="MaxPasswordLengthInBytes"/> bytes verifies against the same hash.
    /// Check the value given to <see cref="HashPassword(ReadOnlySpan{char}, int, BcryptVersion)"/> when a user chooses a
    /// password, in particular when the application puts something before it, such as a user name or a pepper: once this prefix
    /// reaches the limit, every password is accepted. Do not reject a long password when verifying it: its hash may already
    /// exist.
    /// </remarks>
    public static bool IsPasswordTruncated(ReadOnlySpan<char> password)
    {
        // A UTF-16 code unit is at least one byte in UTF-8
        return password.Length > MaxPasswordLengthInBytes || Encoding.UTF8.GetByteCount(password) > MaxPasswordLengthInBytes;
    }

    /// <summary>Verifies that a password matches a BCrypt hash.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <remarks>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</remarks>
    public static bool Verify(string password, string hash)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(hash);

        return Verify(password.AsSpan(), hash.AsSpan());
    }

    /// <summary>Verifies that a password matches a BCrypt hash.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <remarks>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</remarks>
    public static bool Verify(ReadOnlySpan<char> password, ReadOnlySpan<char> hash)
    {
        return Verify(password, hash, MaxWorkFactor);
    }

    /// <summary>Verifies that a password matches a BCrypt hash whose work factor does not exceed a limit.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="maxWorkFactor">The highest work factor to compute, between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>. A hash with a higher work factor is rejected without being computed.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>, including when the work factor of <paramref name="hash"/> exceeds <paramref name="maxWorkFactor"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWorkFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <remarks>
    /// <para>
    /// Each increment of the work factor doubles the time a verification takes, and the work factor is read from the hash:
    /// a hash with a work factor of 31 takes hours to verify. Use this overload when the hash comes from a source you do not
    /// control, such as imported user records.
    /// </para>
    /// <para>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</para>
    /// </remarks>
    public static bool Verify(string password, string hash, int maxWorkFactor)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(hash);

        return Verify(password.AsSpan(), hash.AsSpan(), maxWorkFactor);
    }

    /// <summary>Verifies that a password matches a BCrypt hash whose work factor does not exceed a limit.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="maxWorkFactor">The highest work factor to compute, between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>. A hash with a higher work factor is rejected without being computed.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>, including when the work factor of <paramref name="hash"/> exceeds <paramref name="maxWorkFactor"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWorkFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <remarks>
    /// <para>
    /// Each increment of the work factor doubles the time a verification takes, and the work factor is read from the hash:
    /// a hash with a work factor of 31 takes hours to verify. Use this overload when the hash comes from a source you do not
    /// control, such as imported user records.
    /// </para>
    /// <para>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</para>
    /// </remarks>
    public static bool Verify(ReadOnlySpan<char> password, ReadOnlySpan<char> hash, int maxWorkFactor)
    {
        return Verify(password, hash, maxWorkFactor, CancellationToken.None);
    }

    /// <summary>Verifies that a password matches a BCrypt hash whose work factor does not exceed a limit.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="maxWorkFactor">The highest work factor to compute, between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>. A hash with a higher work factor is rejected without being computed.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>, including when the work factor of <paramref name="hash"/> exceeds <paramref name="maxWorkFactor"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWorkFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    /// <remarks>
    /// <para>
    /// Each increment of the work factor doubles the time a verification takes, and the work factor is read from the hash:
    /// a hash with a work factor of 31 takes hours to verify. Use this overload when the hash comes from a source you do not
    /// control, such as imported user records.
    /// </para>
    /// <para>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</para>
    /// </remarks>
    public static bool Verify(string password, string hash, int maxWorkFactor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(hash);

        return Verify(password.AsSpan(), hash.AsSpan(), maxWorkFactor, cancellationToken);
    }

    /// <summary>Verifies that a password matches a BCrypt hash whose work factor does not exceed a limit.</summary>
    /// <param name="password">The plaintext password.</param>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="maxWorkFactor">The highest work factor to compute, between <see cref="MinWorkFactor"/> and <see cref="MaxWorkFactor"/>. A hash with a higher work factor is rejected without being computed.</param>
    /// <param name="cancellationToken">A token to stop the computation, whose time doubles with each increment of the work factor.</param>
    /// <returns><see langword="true"/> if the password matches; otherwise, <see langword="false"/>, including when the work factor of <paramref name="hash"/> exceeds <paramref name="maxWorkFactor"/>.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxWorkFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="hash"/> uses the <c>$2x$</c> revision, which cannot be verified correctly.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    /// <remarks>
    /// <para>
    /// Each increment of the work factor doubles the time a verification takes, and the work factor is read from the hash:
    /// a hash with a work factor of 31 takes hours to verify. Use this overload when the hash comes from a source you do not
    /// control, such as imported user records.
    /// </para>
    /// <para>A <paramref name="password"/> that cannot be encoded as UTF-8 reports a mismatch rather than throwing.</para>
    /// </remarks>
    public static bool Verify(ReadOnlySpan<char> password, ReadOnlySpan<char> hash, int maxWorkFactor, CancellationToken cancellationToken)
    {
        if (maxWorkFactor is < MinWorkFactor or > MaxWorkFactor)
            throw new ArgumentOutOfRangeException(nameof(maxWorkFactor), maxWorkFactor, $"The work factor must be between {MinWorkFactor} and {MaxWorkFactor} (inclusive)");

        if (!TryParseHash(hash, out var info) || info.WorkFactor > maxWorkFactor)
            return false;

        return BcryptImplementation.Verify(password, hash, cancellationToken);
    }

    /// <summary>Parses a BCrypt hash and returns its revision and work factor.</summary>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <returns>The parsed hash information.</returns>
    /// <exception cref="FormatException">The hash is not a valid BCrypt hash format.</exception>
    public static BcryptHashInfo ParseHash(string hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return ParseHash(hash.AsSpan());
    }

    /// <summary>Parses a BCrypt hash and returns its revision and work factor.</summary>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <returns>The parsed hash information.</returns>
    /// <exception cref="FormatException">The hash is not a valid BCrypt hash format.</exception>
    public static BcryptHashInfo ParseHash(ReadOnlySpan<char> hash)
    {
        if (TryParseHash(hash, out var result))
            return result;

        throw new FormatException("The provided hash is not a valid BCrypt hash format.");
    }

    /// <summary>Attempts to parse a BCrypt hash and extract its revision and work factor.</summary>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="result">When this method returns, contains parsed hash information if parsing succeeded.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseHash(string? hash, out BcryptHashInfo result)
    {
        result = default;
        if (hash is null)
            return false;

        return TryParseHash(hash.AsSpan(), out result);
    }

    /// <summary>Attempts to parse a BCrypt hash and extract its revision and work factor.</summary>
    /// <param name="hash">The BCrypt hash string.</param>
    /// <param name="result">When this method returns, contains parsed hash information if parsing succeeded.</param>
    /// <returns><see langword="true"/> if parsing succeeded; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseHash(ReadOnlySpan<char> hash, out BcryptHashInfo result)
    {
        result = default;
        if (hash.Length < 59 || hash[0] != '$' || hash[1] != '2')
            return false;

        var index = 2;
        BcryptVersion version;
        if (hash[index] == '$')
        {
            version = BcryptVersion.Revision2;
            index++;
        }
        else
        {
            if (hash.Length < 60)
                return false;

            version = hash[index] switch
            {
                'a' => BcryptVersion.Revision2A,
                'b' => BcryptVersion.Revision2B,
                'x' => BcryptVersion.Revision2X,
                'y' => BcryptVersion.Revision2Y,
                _ => default,
            };

            if (version == default || hash[index + 1] != '$')
                return false;

            index += 2;
        }

        if (hash.Length != index + 56)
            return false;

        var tensDigit = hash[index] - '0';
        var unitsDigit = hash[index + 1] - '0';
        if (tensDigit is < 0 or > 9 || unitsDigit is < 0 or > 9)
            return false;

        var workFactor = (tensDigit * 10) + unitsDigit;
        if (workFactor is < MinWorkFactor or > MaxWorkFactor)
            return false;

        if (hash[index + 2] != '$')
            return false;

        var payload = hash[(index + 3)..];
        foreach (var c in payload)
        {
            if (!IsValidBcryptHashChar(c))
                return false;
        }

        // The 22nd salt character and the last digest character each carry fewer than 6 significant bits.
        // Only the canonical spelling survives the decode/encode round trip Verify performs, so reject the
        // others here instead of reporting a hash as valid that Verify could never accept.
        if (!BcryptImplementation.IsCanonicalSaltFinalChar(payload[21]) || !BcryptImplementation.IsCanonicalDigestFinalChar(payload[^1]))
            return false;

        result = new BcryptHashInfo(version, workFactor);
        return true;
    }

    private static bool IsValidBcryptHashChar(char c)
    {
        return c is '.' or '/'
            || (c >= 'A' && c <= 'Z')
            || (c >= 'a' && c <= 'z')
            || (c >= '0' && c <= '9');
    }

    /// <summary>Determines whether an existing hash should be rehashed using new settings.</summary>
    /// <param name="hash">The existing BCrypt hash.</param>
    /// <param name="workFactor">The desired work factor.</param>
    /// <param name="version">The desired BCrypt revision.</param>
    /// <returns><see langword="true"/> if the hash should be replaced; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="FormatException">The hash is not a valid BCrypt hash format.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is <see cref="BcryptVersion.Revision2"/> or <see cref="BcryptVersion.Revision2X"/>, neither of which can be generated.</exception>
    /// <remarks>
    /// A hash whose work factor is higher than <paramref name="workFactor"/> is never replaced, whatever its revision, because
    /// the new hash would be easier to attack. The exception is <c>$2x$</c>, which this library cannot verify. A hash whose
    /// work factor is lower is always replaced. When the work factors are the same, the hash is replaced if its revision is not
    /// <paramref name="version"/>; <c>$2b$</c> and <c>$2y$</c> are the same revision.
    /// </remarks>
    public static bool NeedsRehash(string hash, int workFactor = DefaultWorkFactor, BcryptVersion version = BcryptVersion.Revision2B)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return NeedsRehash(hash.AsSpan(), workFactor, version);
    }

    /// <summary>Determines whether an existing hash should be rehashed using new settings.</summary>
    /// <param name="hash">The existing BCrypt hash.</param>
    /// <param name="workFactor">The desired work factor.</param>
    /// <param name="version">The desired BCrypt revision.</param>
    /// <returns><see langword="true"/> if the hash should be replaced; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="FormatException">The hash is not a valid BCrypt hash format.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="workFactor"/> is outside the supported range.</exception>
    /// <exception cref="NotSupportedException"><paramref name="version"/> is <see cref="BcryptVersion.Revision2"/> or <see cref="BcryptVersion.Revision2X"/>, neither of which can be generated.</exception>
    /// <remarks>
    /// A hash whose work factor is higher than <paramref name="workFactor"/> is never replaced, whatever its revision, because
    /// the new hash would be easier to attack. The exception is <c>$2x$</c>, which this library cannot verify. A hash whose
    /// work factor is lower is always replaced. When the work factors are the same, the hash is replaced if its revision is not
    /// <paramref name="version"/>; <c>$2b$</c> and <c>$2y$</c> are the same revision.
    /// </remarks>
    public static bool NeedsRehash(ReadOnlySpan<char> hash, int workFactor = DefaultWorkFactor, BcryptVersion version = BcryptVersion.Revision2B)
    {
        if (workFactor is < MinWorkFactor or > MaxWorkFactor)
            throw new ArgumentOutOfRangeException(nameof(workFactor), workFactor, $"The work factor must be between {MinWorkFactor} and {MaxWorkFactor} (inclusive)");

        // The new hash is created with this version: reject the ones that GenerateSalt rejects
        _ = ToMinorRevision(version);

        var hashInfo = ParseHash(hash);
        if (hashInfo.Version is BcryptVersion.Revision2X)
            return true;

        if (hashInfo.WorkFactor != workFactor)
            return hashInfo.WorkFactor < workFactor;

        return GetEquivalentVersion(hashInfo.Version) != GetEquivalentVersion(version);
    }

    /// <summary>The revisions <c>$2b$</c> and <c>$2y$</c> are the same algorithm, named by two implementations.</summary>
    private static BcryptVersion GetEquivalentVersion(BcryptVersion version) => version is BcryptVersion.Revision2Y ? BcryptVersion.Revision2B : version;

    internal const string Revision2XNotSupportedMessage =
        "The '$2x$' revision is not supported. It exists to reproduce the crypt_blowfish sign-extension bug, " +
        "which this implementation does not emulate. Treating it as '$2b$' would silently mis-verify any password " +
        "containing a byte with the high bit set. Use ParseHash to detect '$2x$' hashes and re-hash those passwords.";

    private static char ToMinorRevision(BcryptVersion version)
    {
        return version switch
        {
            BcryptVersion.Revision2A => 'a',
            BcryptVersion.Revision2B => 'b',
            BcryptVersion.Revision2X => throw new NotSupportedException(Revision2XNotSupportedMessage),
            BcryptVersion.Revision2Y => 'y',
            BcryptVersion.Revision2 => throw new NotSupportedException("Generating salts for the legacy '$2$' revision is not supported."),
            _ => throw new ArgumentOutOfRangeException(nameof(version), version, "Unsupported BCrypt version"),
        };
    }
}