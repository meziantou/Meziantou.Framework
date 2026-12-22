using System.Security.Cryptography;

namespace Meziantou.Framework.Hashing;

public static partial class Argon2
{
    /// <summary>The default memory size of <c>HashPassword</c>, in kibibytes: 64 MiB, the second recommended option of RFC 9106 (section 4).</summary>
    public const int DefaultMemorySizeInKiB = 64 * 1024;

    /// <summary>The default number of passes of <c>HashPassword</c>.</summary>
    public const int DefaultPasses = 3;

    /// <summary>The default degree of parallelism of <c>HashPassword</c>.</summary>
    public const int DefaultParallelism = 4;

    private const int PasswordSaltLength = 16;
    private const int PasswordTagLength = 32;

    // The length that the reference implementation requires
    private const int MinPasswordSaltLength = 8;

    // 1 KiB in unpadded base64: the salt and the tag come from the hash, so their length must not choose how much memory is
    // allocated. The usual values have 16 to 64 bytes.
    private const int MaxEncodedFieldLength = 1366;

    // Unlike Encoding.UTF8, it does not replace the characters that cannot be encoded: different passwords would match
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Hashes a password with a random salt.</summary>
    /// <param name="password">The password. Its UTF-8 encoding is hashed.</param>
    /// <param name="memorySizeInKiB">The memory size, in kibibytes: at least 8 times <paramref name="parallelism"/>.</param>
    /// <param name="passes">The number of passes over the memory: at least 1.</param>
    /// <param name="parallelism">The degree of parallelism, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="type">The variant: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="secret">A secret value (a pepper), which is not stored in the hash: <c>Verify</c> needs the same value.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1. It does not change the hash.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <returns>A hash such as <c>$argon2id$v=19$m=65536,t=3,p=4$&lt;salt&gt;$&lt;tag&gt;</c>, with a random salt of 16 bytes and a tag of 32 bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains an unpaired surrogate, so it has no UTF-8 encoding.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of its range.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(string password, int memorySizeInKiB = DefaultMemorySizeInKiB, int passes = DefaultPasses, int parallelism = DefaultParallelism, Argon2Type type = Argon2Type.Argon2id, ReadOnlySpan<byte> secret = default, int maxDegreeOfParallelism = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        return HashPassword(password.AsSpan(), memorySizeInKiB, passes, parallelism, type, secret, maxDegreeOfParallelism, cancellationToken);
    }

    /// <summary>Hashes a password with a random salt.</summary>
    /// <param name="password">The password. Its UTF-8 encoding is hashed.</param>
    /// <param name="memorySizeInKiB">The memory size, in kibibytes: at least 8 times <paramref name="parallelism"/>.</param>
    /// <param name="passes">The number of passes over the memory: at least 1.</param>
    /// <param name="parallelism">The degree of parallelism, the number of lanes: 1 to <see cref="MaxParallelism"/>.</param>
    /// <param name="type">The variant: <see cref="Argon2Type.Argon2id"/> unless you have a reason to use another one.</param>
    /// <param name="secret">A secret value (a pepper), which is not stored in the hash: <c>Verify</c> needs the same value.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1. It does not change the hash.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <returns>A hash such as <c>$argon2id$v=19$m=65536,t=3,p=4$&lt;salt&gt;$&lt;tag&gt;</c>, with a random salt of 16 bytes and a tag of 32 bytes.</returns>
    /// <exception cref="ArgumentException"><paramref name="password"/> contains an unpaired surrogate, so it has no UTF-8 encoding.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of its range.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static string HashPassword(ReadOnlySpan<char> password, int memorySizeInKiB = DefaultMemorySizeInKiB, int passes = DefaultPasses, int parallelism = DefaultParallelism, Argon2Type type = Argon2Type.Argon2id, ReadOnlySpan<byte> secret = default, int maxDegreeOfParallelism = 1, CancellationToken cancellationToken = default)
    {
        ValidateParameters(type, Argon2Version.Version13, parallelism, memorySizeInKiB, passes, maxDegreeOfParallelism);

        Span<byte> salt = stackalloc byte[PasswordSaltLength];
        RandomNumberGenerator.Fill(salt);
        Span<byte> tag = stackalloc byte[PasswordTagLength];
        if (!TryComputePasswordTag(new Argon2HashInfo(type, Argon2Version.Version13, memorySizeInKiB, passes, parallelism), password, salt, tag, maxDegreeOfParallelism, secret, cancellationToken))
            throw new ArgumentException("The password contains an unpaired surrogate and cannot be encoded in UTF-8.", nameof(password));

        var name = type switch
        {
            Argon2Type.Argon2d => "argon2d",
            Argon2Type.Argon2i => "argon2i",
            _ => "argon2id",
        };
        return string.Create(CultureInfo.InvariantCulture, $"${name}$v={(int)Argon2Version.Version13}$m={memorySizeInKiB},t={passes},p={parallelism}${ToUnpaddedBase64(salt)}${ToUnpaddedBase64(tag)}");
    }

    /// <summary>Determines whether a password matches a hash.</summary>
    /// <param name="password">The password.</param>
    /// <param name="hash">The hash, created by <c>HashPassword</c> or by another implementation of Argon2.</param>
    /// <param name="maxMemorySizeInKiB">The maximum memory size to accept, in kibibytes: at least 8. The parameters come from the hash, so a hash that an attacker controls would otherwise choose how much memory is allocated.</param>
    /// <param name="maxPasses">The maximum number of passes to accept: at least 1.</param>
    /// <param name="secret">The secret value given to <c>HashPassword</c>.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <returns><see langword="true"/> if the password matches; <see langword="false"/> if it does not, if the hash is not valid, or if its parameters are higher than the maximums.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMemorySizeInKiB"/>, <paramref name="maxPasses"/> or <paramref name="maxDegreeOfParallelism"/> is too small.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static bool Verify(string password, string hash, int maxMemorySizeInKiB, int maxPasses, ReadOnlySpan<byte> secret = default, int maxDegreeOfParallelism = 1, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        ArgumentNullException.ThrowIfNull(hash);
        return Verify(password.AsSpan(), hash.AsSpan(), maxMemorySizeInKiB, maxPasses, secret, maxDegreeOfParallelism, cancellationToken);
    }

    /// <summary>Determines whether a password matches a hash.</summary>
    /// <param name="password">The password.</param>
    /// <param name="hash">The hash, created by <c>HashPassword</c> or by another implementation of Argon2.</param>
    /// <param name="maxMemorySizeInKiB">The maximum memory size to accept, in kibibytes: at least 8. The parameters come from the hash, so a hash that an attacker controls would otherwise choose how much memory is allocated.</param>
    /// <param name="maxPasses">The maximum number of passes to accept: at least 1.</param>
    /// <param name="secret">The secret value given to <c>HashPassword</c>.</param>
    /// <param name="maxDegreeOfParallelism">The maximum number of threads that compute the lanes: at least 1.</param>
    /// <param name="cancellationToken">A token to stop the computation.</param>
    /// <returns><see langword="true"/> if the password matches; <see langword="false"/> if it does not, if the hash is not valid, or if its parameters are higher than the maximums.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maxMemorySizeInKiB"/>, <paramref name="maxPasses"/> or <paramref name="maxDegreeOfParallelism"/> is too small.</exception>
    /// <exception cref="OutOfMemoryException">The memory cannot be allocated.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> is canceled.</exception>
    public static bool Verify(ReadOnlySpan<char> password, ReadOnlySpan<char> hash, int maxMemorySizeInKiB, int maxPasses, ReadOnlySpan<byte> secret = default, int maxDegreeOfParallelism = 1, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMemorySizeInKiB, 8);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPasses, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxDegreeOfParallelism, 1);

        if (!TryParseHash(hash, out var info, out var salt, out var expectedTag))
            return false;

        if (info.MemorySizeInKiB > maxMemorySizeInKiB || info.Passes > maxPasses)
            return false;

        var tag = new byte[expectedTag.Length];
        try
        {
            return TryComputePasswordTag(info, password, salt, tag, maxDegreeOfParallelism, secret, cancellationToken)
                && CryptographicOperations.FixedTimeEquals(tag, expectedTag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(tag);
        }
    }

    /// <summary>Reads the parameters of a hash.</summary>
    /// <param name="hash">The hash.</param>
    /// <returns>The parameters of the hash.</returns>
    /// <exception cref="FormatException">The hash is not a valid Argon2 hash, or its salt or its tag has more than 1024 bytes.</exception>
    public static Argon2HashInfo ParseHash(string hash)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return ParseHash(hash.AsSpan());
    }

    /// <summary>Reads the parameters of a hash.</summary>
    /// <param name="hash">The hash.</param>
    /// <returns>The parameters of the hash.</returns>
    /// <exception cref="FormatException">The hash is not a valid Argon2 hash, or its salt or its tag has more than 1024 bytes.</exception>
    public static Argon2HashInfo ParseHash(ReadOnlySpan<char> hash)
    {
        if (TryParseHash(hash, out var result))
            return result;

        throw new FormatException("The Argon2 hash is invalid.");
    }

    /// <summary>Tries to read the parameters of a hash.</summary>
    /// <param name="hash">The hash.</param>
    /// <param name="result">When this method returns <see langword="true"/>, the parameters of the hash.</param>
    /// <returns><see langword="true"/> if the hash is valid; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseHash(string? hash, out Argon2HashInfo result) => TryParseHash(hash.AsSpan(), out result);

    /// <summary>Tries to read the parameters of a hash.</summary>
    /// <param name="hash">The hash.</param>
    /// <param name="result">When this method returns <see langword="true"/>, the parameters of the hash.</param>
    /// <returns><see langword="true"/> if the hash is valid; otherwise, <see langword="false"/>.</returns>
    public static bool TryParseHash(ReadOnlySpan<char> hash, out Argon2HashInfo result) => TryParseHash(hash, out result, out _, out _);

    /// <summary>Determines whether an existing hash should be replaced to use new parameters.</summary>
    /// <param name="hash">The existing hash.</param>
    /// <param name="memorySizeInKiB">The desired memory size, in kibibytes.</param>
    /// <param name="passes">The desired number of passes.</param>
    /// <param name="parallelism">The desired degree of parallelism.</param>
    /// <param name="type">The desired variant.</param>
    /// <returns><see langword="true"/> if the hash should be replaced; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="FormatException">The hash is not a valid Argon2 hash.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of its range.</exception>
    /// <remarks>
    /// The cost of a hash is its memory size multiplied by its number of passes. A hash whose cost is higher than the desired
    /// one is never replaced, because the new hash would be easier to attack, and a hash whose cost is lower is always replaced.
    /// When the costs are the same, the hash is replaced if it uses less memory, another variant or an old version of Argon2.
    /// The degree of parallelism alone is not a reason to replace a hash.
    /// </remarks>
    public static bool NeedsRehash(string hash, int memorySizeInKiB = DefaultMemorySizeInKiB, int passes = DefaultPasses, int parallelism = DefaultParallelism, Argon2Type type = Argon2Type.Argon2id)
    {
        ArgumentNullException.ThrowIfNull(hash);
        return NeedsRehash(hash.AsSpan(), memorySizeInKiB, passes, parallelism, type);
    }

    /// <summary>Determines whether an existing hash should be replaced to use new parameters.</summary>
    /// <param name="hash">The existing hash.</param>
    /// <param name="memorySizeInKiB">The desired memory size, in kibibytes.</param>
    /// <param name="passes">The desired number of passes.</param>
    /// <param name="parallelism">The desired degree of parallelism.</param>
    /// <param name="type">The desired variant.</param>
    /// <returns><see langword="true"/> if the hash should be replaced; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="FormatException">The hash is not a valid Argon2 hash.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A parameter is out of its range.</exception>
    /// <remarks>
    /// The cost of a hash is its memory size multiplied by its number of passes. A hash whose cost is higher than the desired
    /// one is never replaced, because the new hash would be easier to attack, and a hash whose cost is lower is always replaced.
    /// When the costs are the same, the hash is replaced if it uses less memory, another variant or an old version of Argon2.
    /// The degree of parallelism alone is not a reason to replace a hash.
    /// </remarks>
    public static bool NeedsRehash(ReadOnlySpan<char> hash, int memorySizeInKiB = DefaultMemorySizeInKiB, int passes = DefaultPasses, int parallelism = DefaultParallelism, Argon2Type type = Argon2Type.Argon2id)
    {
        ValidateParameters(type, Argon2Version.Version13, parallelism, memorySizeInKiB, passes, maxDegreeOfParallelism: 1);

        var info = ParseHash(hash);
        var currentCost = (long)info.MemorySizeInKiB * info.Passes;
        var desiredCost = (long)memorySizeInKiB * passes;
        if (currentCost != desiredCost)
            return currentCost < desiredCost;

        return info.MemorySizeInKiB < memorySizeInKiB || info.Type != type || info.Version is not Argon2Version.Version13;
    }

    /// <returns><see langword="false"/> when the password cannot be encoded in UTF-8.</returns>
    private static bool TryComputePasswordTag(Argon2HashInfo parameters, ReadOnlySpan<char> password, ReadOnlySpan<byte> salt, Span<byte> tag, int maxDegreeOfParallelism, ReadOnlySpan<byte> secret, CancellationToken cancellationToken)
    {
        byte[] encodedPassword;
        try
        {
            encodedPassword = StrictUtf8.GetBytes(password);
        }
        catch (EncoderFallbackException)
        {
            return false;
        }

        try
        {
            ComputeTag(parameters.Type, encodedPassword, salt, parameters.Parallelism, parameters.MemorySizeInKiB, parameters.Passes, tag, maxDegreeOfParallelism, secret, associatedData: default, parameters.Version, cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encodedPassword);
        }

        return true;
    }

    // $argon2<d|i|id>[$v=<version>]$m=<memory>,t=<passes>,p=<parallelism>$<salt>$<tag>, the format of the reference
    // implementation. Like it, a hash without a version is a hash of the version 0x10.
    private static bool TryParseHash(ReadOnlySpan<char> hash, out Argon2HashInfo info, out byte[] salt, out byte[] tag)
    {
        info = default;
        salt = [];
        tag = [];

        Argon2Type type;
        if (TryReadPrefix(ref hash, "$argon2id$"))
        {
            type = Argon2Type.Argon2id;
        }
        else if (TryReadPrefix(ref hash, "$argon2i$"))
        {
            type = Argon2Type.Argon2i;
        }
        else if (TryReadPrefix(ref hash, "$argon2d$"))
        {
            type = Argon2Type.Argon2d;
        }
        else
        {
            return false;
        }

        var version = Argon2Version.Version10;
        if (TryReadPrefix(ref hash, "v="))
        {
            if (!TryReadNumber(ref hash, '$', out var versionNumber))
                return false;

            version = (Argon2Version)versionNumber;
            if (version is not (Argon2Version.Version10 or Argon2Version.Version13))
                return false;
        }

        if (!TryReadPrefix(ref hash, "m=") || !TryReadNumber(ref hash, ',', out var memorySizeInKiB) ||
            !TryReadPrefix(ref hash, "t=") || !TryReadNumber(ref hash, ',', out var passes) ||
            !TryReadPrefix(ref hash, "p=") || !TryReadNumber(ref hash, '$', out var parallelism))
        {
            return false;
        }

        if (passes < 1 || parallelism is < 1 or > MaxParallelism || memorySizeInKiB < 8L * parallelism)
            return false;

        var separator = hash.IndexOf('$');
        if (separator < 0 ||
            !TryDecodeUnpaddedBase64(hash[..separator], out salt) || salt.Length < MinPasswordSaltLength ||
            !TryDecodeUnpaddedBase64(hash[(separator + 1)..], out tag) || tag.Length < MinOutputLength)
        {
            return false;
        }

        info = new Argon2HashInfo(type, version, memorySizeInKiB, passes, parallelism);
        return true;
    }

    private static bool TryReadPrefix(ref ReadOnlySpan<char> value, string prefix)
    {
        if (!value.StartsWith(prefix, StringComparison.Ordinal))
            return false;

        value = value[prefix.Length..];
        return true;
    }

    /// <summary>Reads a decimal number without sign, spaces or leading zeros, and the separator that follows it.</summary>
    private static bool TryReadNumber(ref ReadOnlySpan<char> value, char separator, out int result)
    {
        result = 0;
        var length = value.IndexOf(separator);
        if (length <= 0 || (length > 1 && value[0] is '0'))
            return false;

        // int.TryParse ignores the NUL characters that follow the digits
        if (value[..length].ContainsAnyExceptInRange('0', '9') || !int.TryParse(value[..length], NumberStyles.None, CultureInfo.InvariantCulture, out result))
            return false;

        value = value[(length + 1)..];
        return true;
    }

    private static string ToUnpaddedBase64(ReadOnlySpan<byte> value) => Convert.ToBase64String(value).TrimEnd('=');

    private static bool TryDecodeUnpaddedBase64(ReadOnlySpan<char> value, out byte[] result)
    {
        result = [];
        if (value.Length > MaxEncodedFieldLength || value.Length % 4 is 1)
            return false;

        var padded = new char[(value.Length + 3) / 4 * 4];
        value.CopyTo(padded);
        padded.AsSpan(value.Length).Fill('=');

        var buffer = new byte[padded.Length / 4 * 3];
        if (!Convert.TryFromBase64Chars(padded, buffer, out var bytesWritten))
            return false;

        // Convert ignores white spaces, explicit padding and the bits after the last byte: only accept the canonical encoding
        result = buffer[..bytesWritten];
        return value.SequenceEqual(ToUnpaddedBase64(result));
    }
}
