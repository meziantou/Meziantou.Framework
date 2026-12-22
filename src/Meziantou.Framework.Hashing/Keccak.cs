namespace Meziantou.Framework.Hashing;

/// <summary>
/// The hash functions and extendable-output functions built on Keccak: SHA-3 and SHAKE (FIPS 202), cSHAKE and KMAC
/// (NIST SP 800-185), TurboSHAKE and KangarooTwelve (RFC 9861). The base class library cannot be used: its SHA-3 types are
/// not supported on every platform (e.g. macOS), and it does not implement TurboSHAKE and KangarooTwelve. The public types
/// (<see cref="Hashing.Sha3"/>, <see cref="Shake"/>, <see cref="Hashing.Kmac"/>, <see cref="KmacXof"/>,
/// <see cref="Hashing.TurboShake"/> and <see cref="Hashing.KangarooTwelve"/>) validate the arguments and call these methods.
/// </summary>
internal static class Keccak
{
    /// <summary>SHA3-224, SHA3-256, SHA3-384 or SHA3-512 (FIPS 202 §6.1), written to <paramref name="destination"/>.</summary>
    public static void Sha3(int hashSizeInBits, ReadOnlySpan<byte> source, Span<byte> destination)
    {
        var length = GetSha3Length(hashSizeInBits);
        if (destination.Length != length)
            throw new ArgumentException("The length of the destination must be the size of the digest.", nameof(destination));

        var sponge = CreateSha3(hashSizeInBits);
        sponge.Absorb(source);
        sponge.Squeeze(destination);
        sponge.Clear();
    }

    /// <summary>Creates the sponge of SHA-3: SHA3-d(M) = KECCAK[2d](M || 01, d), whose rate is 1600 - 2d bits (FIPS 202 §6.1).</summary>
    internal static KeccakSponge CreateSha3(int hashSizeInBits) => new(200 - (2 * GetSha3Length(hashSizeInBits)), 0x06);

    /// <summary>
    /// cSHAKE128 or cSHAKE256 (NIST SP 800-185 §3.3): when the function name N and the customization string S are both
    /// empty, cSHAKE is SHAKE128 or SHAKE256 (FIPS 202 §6.2). The output fills <paramref name="destination"/>.
    /// </summary>
    public static void CShake(int securityStrength, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> functionName, ReadOnlySpan<byte> customization)
    {
        var sponge = CreateCShake(securityStrength, functionName, customization);
        sponge.Absorb(source);
        sponge.Squeeze(destination);
        sponge.Clear();
    }

    /// <summary>
    /// KMAC128 or KMAC256 (NIST SP 800-185 §4.3): cSHAKE(bytepad(encode_string(K), rate) || X || right_encode(L), L,
    /// "KMAC", S). The length L is the length of <paramref name="destination"/>.
    /// </summary>
    public static void Kmac(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization)
    {
        var sponge = CreateKmac(securityStrength, key, customization);
        sponge.Absorb(source);
        AbsorbRightEncode(ref sponge, (ulong)destination.Length * 8);
        sponge.Squeeze(destination);
        sponge.Clear();
    }

    /// <summary>KMACXOF128 or KMACXOF256 (NIST SP 800-185 §4.3.1): KMAC with right_encode(0) instead of the length of the output.</summary>
    public static void KmacXof(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization)
    {
        var sponge = CreateKmac(securityStrength, key, customization);
        sponge.Absorb(source);
        AbsorbRightEncode(ref sponge, 0);
        sponge.Squeeze(destination);
        sponge.Clear();
    }

    /// <summary>Creates the sponge of KMAC after the absorption of the key: the next data to absorb is the message, then right_encode(L).</summary>
    internal static KeccakSponge CreateKmac(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> customization)
    {
        var sponge = CreateCShake(securityStrength, "KMAC"u8, customization);
        AbsorbLeftEncode(ref sponge, (ulong)GetRate(securityStrength));
        AbsorbEncodeString(ref sponge, key);
        sponge.AbsorbZeroPadding();
        return sponge;
    }

    /// <summary>
    /// TurboSHAKE128 or TurboSHAKE256 (RFC 9861 §2.2): the sponge over Keccak-p[1600, 12]. The output fills
    /// <paramref name="destination"/>.
    /// </summary>
    public static void TurboShake(int securityStrength, ReadOnlySpan<byte> source, Span<byte> destination, byte domainSeparation)
    {
        var sponge = CreateTurboShake(securityStrength, domainSeparation);
        sponge.Absorb(source);
        sponge.Squeeze(destination);
        sponge.Clear();
    }

    /// <summary>Creates the sponge of TurboSHAKE.</summary>
    internal static KeccakSponge CreateTurboShake(int securityStrength, byte domainSeparation)
    {
        var rate = GetRate(securityStrength);
        if (domainSeparation is 0 or > 0x7F)
            throw new ArgumentOutOfRangeException(nameof(domainSeparation), domainSeparation, "The domain separation byte must be in the range 0x01 to 0x7F.");

        return new KeccakSponge(rate, domainSeparation, rounds: 12);
    }

    /// <summary>
    /// KT128 or KT256 (RFC 9861 §3), the KangarooTwelve tree hash over TurboSHAKE128 or TurboSHAKE256. The output fills
    /// <paramref name="destination"/>.
    /// </summary>
    public static void KangarooTwelve(int securityStrength, ReadOnlySpan<byte> source, Span<byte> destination, ReadOnlySpan<byte> customization)
    {
        var tree = new KangarooTwelveTree(securityStrength);
        tree.Absorb(source);
        tree.Finish(customization);
        tree.Squeeze(destination);
        tree.Clear();
    }

    /// <summary>Allocates the array of an output of <paramref name="outputLength"/> bytes.</summary>
    public static byte[] AllocateOutput(int outputLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(outputLength);
        return new byte[outputLength];
    }

    /// <summary>
    /// Allocates the array of a message authentication code of <paramref name="outputLength"/> bytes. An empty code is
    /// rejected: it is the same for every key and every message, so comparing it accepts any message.
    /// </summary>
    public static byte[] AllocateCode(int outputLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(outputLength);
        return new byte[outputLength];
    }

    /// <summary>Rejects an empty destination for a message authentication code (see <see cref="AllocateCode"/>).</summary>
    public static void ValidateCodeDestination(ReadOnlySpan<byte> destination)
    {
        if (destination.IsEmpty)
            throw new ArgumentOutOfRangeException(nameof(destination), destination.Length, "The length of a message authentication code must be at least 1 byte.");
    }

    /// <summary>
    /// Creates the sponge of cSHAKE128 or cSHAKE256 after the absorption of bytepad(encode_string(N) || encode_string(S),
    /// rate) (NIST SP 800-185 §3.3), or the sponge of SHAKE when N and S are empty.
    /// </summary>
    internal static KeccakSponge CreateCShake(int securityStrength, ReadOnlySpan<byte> functionName, ReadOnlySpan<byte> customization)
    {
        var rate = GetRate(securityStrength);
        if (functionName.IsEmpty && customization.IsEmpty)
            return new KeccakSponge(rate, 0x1F);

        var sponge = new KeccakSponge(rate, 0x04);
        AbsorbLeftEncode(ref sponge, (ulong)rate);
        AbsorbEncodeString(ref sponge, functionName);
        AbsorbEncodeString(ref sponge, customization);
        sponge.AbsorbZeroPadding();
        return sponge;
    }

    /// <summary>left_encode(x) (NIST SP 800-185 §2.3.1): the number n of bytes of x, then x in n big-endian bytes.</summary>
    private static void AbsorbLeftEncode(ref KeccakSponge sponge, ulong value)
    {
        Span<byte> buffer = stackalloc byte[9];
        var length = EncodeBigEndian(value, buffer[1..]);
        buffer[0] = (byte)length;
        sponge.Absorb(buffer[..(length + 1)]);
    }

    /// <summary>right_encode(x) (NIST SP 800-185 §2.3.1): x in n big-endian bytes, then the number n of bytes of x.</summary>
    internal static void AbsorbRightEncode(ref KeccakSponge sponge, ulong value)
    {
        Span<byte> buffer = stackalloc byte[9];
        var length = EncodeBigEndian(value, buffer);
        buffer[length] = (byte)length;
        sponge.Absorb(buffer[..(length + 1)]);
    }

    /// <summary>encode_string(S) (NIST SP 800-185 §2.3.2): left_encode(len(S)) || S, the length being in bits.</summary>
    private static void AbsorbEncodeString(ref KeccakSponge sponge, ReadOnlySpan<byte> value)
    {
        AbsorbLeftEncode(ref sponge, (ulong)value.Length * 8);
        sponge.Absorb(value);
    }

    /// <summary>Writes the minimal big-endian representation of a value (at least one byte), and returns its length.</summary>
    private static int EncodeBigEndian(ulong value, Span<byte> destination)
    {
        var length = 1;
        while (length < 8 && (value >> (length * 8)) != 0)
        {
            length++;
        }

        for (var i = 0; i < length; i++)
        {
            destination[i] = (byte)(value >> ((length - 1 - i) * 8));
        }

        return length;
    }

    /// <summary>
    /// length_encode(x) (RFC 9861 §3.3): x in the minimal number n of big-endian bytes (none when x is 0), then n. Returns
    /// the length of the encoding.
    /// </summary>
    internal static int LengthEncode(ulong value, Span<byte> destination)
    {
        if (value == 0)
        {
            destination[0] = 0;
            return 1;
        }

        var length = EncodeBigEndian(value, destination);
        destination[length] = (byte)length;
        return length + 1;
    }

    /// <summary>Gets the rate of the functions of a security strength (128 or 256 bits), in bytes.</summary>
    public static int GetRate(int securityStrength)
    {
        return securityStrength switch
        {
            128 => KeccakSponge.Rate128,
            256 => KeccakSponge.Rate256,
            _ => throw new ArgumentOutOfRangeException(nameof(securityStrength), securityStrength, "The security strength must be 128 or 256 bits."),
        };
    }

    /// <summary>Gets the size of a SHA-3 digest (224, 256, 384 or 512 bits), in bytes.</summary>
    public static int GetSha3Length(int hashSizeInBits)
    {
        return hashSizeInBits switch
        {
            224 or 256 or 384 or 512 => hashSizeInBits / 8,
            _ => throw new ArgumentOutOfRangeException(nameof(hashSizeInBits), hashSizeInBits, "The size of a SHA-3 digest must be 224, 256, 384 or 512 bits."),
        };
    }
}
