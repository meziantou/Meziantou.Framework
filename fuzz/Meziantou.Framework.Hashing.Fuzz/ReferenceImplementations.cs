using System.Buffers.Binary;
using System.Numerics;
using System.Text.RegularExpressions;

namespace Meziantou.Framework.Hashing.Fuzz;

/// <summary>
/// Straightforward implementations of the algorithms, written from their specifications, that the targets compare the
/// library with. They favor clarity over speed: no tables, no vectors, one byte or one block at a time.
/// </summary>
internal static partial class ReferenceImplementations
{
    private const string BcryptAlphabet = "./ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    private const int KangarooTwelveChunkSize = 8192;

    private static readonly ulong[] Blake2bInitializationVector =
    [
        0x6a09e667f3bcc908, 0xbb67ae8584caa73b, 0x3c6ef372fe94f82b, 0xa54ff53a5f1d36f1,
        0x510e527fade682d1, 0x9b05688c2b3e6c1f, 0x1f83d9abfb41bd6b, 0x5be0cd19137e2179,
    ];

    private static readonly byte[][] Blake2bSigma =
    [
        [0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15],
        [14, 10, 4, 8, 9, 15, 13, 6, 1, 12, 0, 2, 11, 7, 5, 3],
        [11, 8, 12, 0, 5, 2, 15, 13, 10, 14, 3, 6, 7, 1, 9, 4],
        [7, 9, 3, 1, 13, 12, 11, 14, 2, 6, 5, 10, 4, 0, 15, 8],
        [9, 0, 5, 7, 2, 4, 10, 15, 14, 1, 11, 12, 6, 8, 3, 13],
        [2, 12, 6, 10, 0, 11, 8, 3, 4, 13, 7, 5, 15, 14, 1, 9],
        [12, 5, 1, 15, 14, 13, 4, 10, 0, 7, 6, 3, 9, 2, 8, 11],
        [13, 11, 7, 14, 12, 1, 3, 9, 5, 0, 15, 4, 8, 6, 2, 10],
        [6, 15, 14, 9, 11, 3, 0, 8, 12, 2, 13, 7, 1, 4, 10, 5],
        [10, 2, 8, 4, 7, 6, 1, 5, 15, 11, 9, 14, 3, 12, 13, 0],
    ];

    /// <summary>CRC-32 (ISO-HDLC, the CRC of zlib and PNG): reflected polynomial 0xEDB88320.</summary>
    public static uint Crc32(ReadOnlySpan<byte> data) => ReflectedCrc32(data, 0xEDB88320);

    /// <summary>CRC-32C (Castagnoli, the CRC of iSCSI): reflected polynomial 0x82F63B78.</summary>
    public static uint Crc32C(ReadOnlySpan<byte> data) => ReflectedCrc32(data, 0x82F63B78);

    /// <summary>A reflected 32-bit CRC, one bit at a time.</summary>
    private static uint ReflectedCrc32(ReadOnlySpan<byte> data, uint polynomial)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var value in data)
        {
            crc ^= value;
            for (var bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) is not 0 ? (crc >> 1) ^ polynomial : crc >> 1;
            }
        }

        return ~crc;
    }

    /// <summary>Adler-32 (RFC 1950 section 8.2): both sums are reduced modulo 65521 after every byte.</summary>
    public static uint Adler32(ReadOnlySpan<byte> data)
    {
        var a = 1u;
        var b = 0u;
        foreach (var value in data)
        {
            a = (a + value) % 65521;
            b = (b + a) % 65521;
        }

        return (b << 16) | a;
    }

    /// <summary>
    /// BLAKE2b (RFC 7693, and the BLAKE2 specification for the salt and the personalization string), one 128-byte block at a
    /// time: the state is the initialization vector XOR the parameter block, and the padded key is the first block.
    /// </summary>
    public static byte[] Blake2b(ReadOnlySpan<byte> message, int hashSize, ReadOnlySpan<byte> key = default, ReadOnlySpan<byte> salt = default, ReadOnlySpan<byte> personalization = default)
    {
        var parameters = new byte[64];
        parameters[0] = (byte)hashSize;
        parameters[1] = (byte)key.Length;
        parameters[2] = 1; // Fanout
        parameters[3] = 1; // Depth
        salt.CopyTo(parameters.AsSpan(32));
        personalization.CopyTo(parameters.AsSpan(48));
        var state = (ulong[])Blake2bInitializationVector.Clone();
        for (var i = 0; i < 8; i++)
        {
            state[i] ^= BinaryPrimitives.ReadUInt64LittleEndian(parameters.AsSpan(i * 8));
        }

        if (!key.IsEmpty)
        {
            message = (byte[])[.. key, .. new byte[128 - key.Length], .. message];
        }

        var blockCount = Math.Max(1, (message.Length + 127) / 128);
        var block = new byte[128];
        for (var i = 0; i < blockCount; i++)
        {
            var offset = i * 128;
            var length = Math.Min(128, message.Length - offset);
            Array.Clear(block);
            message.Slice(offset, length).CopyTo(block);
            Blake2bCompress(state, block, (ulong)(offset + length), isFinalBlock: i == blockCount - 1);
        }

        var digest = new byte[64];
        for (var i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(digest.AsSpan(i * 8), state[i]);
        }

        return digest[..hashSize];
    }

    /// <summary>
    /// KT128 or KT256 (RFC 9861 section 3.2), assembled from the public <see cref="TurboShake"/>: S = M || C ||
    /// length_encode(|C|) is hashed directly when it fits in a chunk, else as a final node holding the first chunk and the
    /// chaining values of the other chunks.
    /// </summary>
    public static byte[] KangarooTwelve(int securityStrength, ReadOnlySpan<byte> message, ReadOnlySpan<byte> customization, int outputLength)
    {
        byte[] s = [.. message, .. customization, .. LengthEncode((ulong)customization.Length)];
        if (s.Length <= KangarooTwelveChunkSize)
            return TurboShake.HashData(securityStrength, s, outputLength, 0x07);

        var chainingValueLength = securityStrength is 128 ? 32 : 64;
        var finalNode = new List<byte>(KangarooTwelveChunkSize + 8 + (((s.Length / KangarooTwelveChunkSize) + 1) * chainingValueLength) + 11);
        finalNode.AddRange(s.AsSpan(0, KangarooTwelveChunkSize));
        finalNode.AddRange([0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);

        ulong leafCount = 0;
        for (var offset = KangarooTwelveChunkSize; offset < s.Length; offset += KangarooTwelveChunkSize)
        {
            var chunk = s.AsSpan(offset, Math.Min(KangarooTwelveChunkSize, s.Length - offset));
            finalNode.AddRange(TurboShake.HashData(securityStrength, chunk, chainingValueLength, 0x0B));
            leafCount++;
        }

        finalNode.AddRange(LengthEncode(leafCount));
        finalNode.AddRange([0xFF, 0xFF]);
        return TurboShake.HashData(securityStrength, finalNode.ToArray(), outputLength, 0x06);
    }

    /// <summary>
    /// KMAC, or KMACXOF when <paramref name="isXof"/> is set (NIST SP 800-185 section 4), assembled from the public cSHAKE:
    /// cSHAKE(bytepad(encode_string(K), rate) || X || right_encode(L), N = "KMAC", S), where L is the length of the output in
    /// bits, or 0 for KMACXOF.
    /// </summary>
    public static byte[] Kmac(int securityStrength, ReadOnlySpan<byte> key, ReadOnlySpan<byte> message, int outputLength, ReadOnlySpan<byte> customization, bool isXof)
    {
        var rate = securityStrength is 128 ? 168 : 136;
        var input = new List<byte>();
        input.AddRange(LeftEncode((ulong)rate));
        input.AddRange(LeftEncode((ulong)key.Length * 8));
        input.AddRange(key);
        while (input.Count % rate is not 0)
        {
            input.Add(0);
        }

        input.AddRange(message);
        var encodedLength = LeftEncode(isXof ? 0 : (ulong)outputLength * 8);
        input.AddRange([.. encodedLength[1..], encodedLength[0]]);
        return Shake.HashData(securityStrength, input.ToArray(), outputLength, "KMAC"u8, customization);
    }

    // left_encode(x) (NIST SP 800-185 section 2.3.1): the number of bytes of x (at least 1), then x in big-endian
    private static byte[] LeftEncode(ulong value)
    {
        var bytes = new List<byte>(9);
        do
        {
            bytes.Insert(0, (byte)value);
            value >>= 8;
        }
        while (value > 0);

        bytes.Insert(0, (byte)bytes.Count);
        return [.. bytes];
    }

    /// <summary>
    /// Argon2 (RFC 9106 section 3), one block and one 64-bit word at a time, with the BLAKE2b of this class. The version 0x10
    /// overwrites the blocks in the passes after the first one instead of combining them with XOR.
    /// </summary>
    public static byte[] Argon2(Argon2Type type, Argon2Version version, ReadOnlySpan<byte> password, ReadOnlySpan<byte> salt, int parallelism, int memorySizeInKiB, int passes, int outputLength, ReadOnlySpan<byte> secret, ReadOnlySpan<byte> associatedData)
    {
        // Section 3.2, step 1
        var h0 = Blake2b(
            [
                .. LE32(parallelism), .. LE32(outputLength), .. LE32(memorySizeInKiB), .. LE32(passes), .. LE32((int)version), .. LE32((int)type),
                .. LE32(password.Length), .. password,
                .. LE32(salt.Length), .. salt,
                .. LE32(secret.Length), .. secret,
                .. LE32(associatedData.Length), .. associatedData,
            ],
            hashSize: 64);

        // Step 2: B[lane][column], q columns
        var segmentLength = memorySizeInKiB / (4 * parallelism);
        var laneLength = 4 * segmentLength;
        var blocks = new ulong[parallelism][][];
        for (var lane = 0; lane < parallelism; lane++)
        {
            // Steps 3 and 4
            blocks[lane] = new ulong[laneLength][];
            blocks[lane][0] = ToWords(Argon2VariableLengthHash([.. h0, .. LE32(0), .. LE32(lane)], 1024));
            blocks[lane][1] = ToWords(Argon2VariableLengthHash([.. h0, .. LE32(1), .. LE32(lane)], 1024));
        }

        // Steps 5 and 6
        for (var pass = 0; pass < passes; pass++)
        {
            for (var slice = 0; slice < 4; slice++)
            {
                for (var lane = 0; lane < parallelism; lane++)
                {
                    for (var index = 0; index < segmentLength; index++)
                    {
                        var column = (slice * segmentLength) + index;
                        if (pass is 0 && column < 2)
                            continue;

                        var previous = blocks[lane][(column + laneLength - 1) % laneLength];

                        // Section 3.4.1: J_1 || J_2
                        ulong random;
                        if (type is Argon2Type.Argon2i || (type is Argon2Type.Argon2id && pass is 0 && slice < 2))
                        {
                            var input = new ulong[128];
                            input[0] = (ulong)pass;
                            input[1] = (ulong)lane;
                            input[2] = (ulong)slice;
                            input[3] = (ulong)(laneLength * parallelism);
                            input[4] = (ulong)passes;
                            input[5] = (ulong)type;
                            input[6] = (ulong)((index / 128) + 1);
                            random = Argon2Compress(new ulong[128], Argon2Compress(new ulong[128], input))[index % 128];
                        }
                        else
                        {
                            random = previous[0];
                        }

                        // Section 3.4.2: the reference set W is the blocks computed in the 3 other slices (the previous ones in the
                        // first pass), with the ones of the current segment in the same lane, without the previous block
                        var referenceLane = pass is 0 && slice is 0 ? lane : (int)((uint)(random >> 32) % (uint)parallelism);
                        var completeColumns = (pass is 0 ? slice : 3) * segmentLength;
                        var setSize = referenceLane == lane
                            ? completeColumns + index - 1
                            : completeColumns - (index is 0 ? 1 : 0);
                        var j1 = (ulong)(uint)random;
                        var x = (j1 * j1) >> 32;
                        var y = ((ulong)setSize * x) >> 32;
                        var position = setSize - 1 - (int)y;
                        var start = pass is 0 ? 0 : ((slice + 1) % 4) * segmentLength;

                        var block = Argon2Compress(previous, blocks[referenceLane][(start + position) % laneLength]);
                        if (pass > 0 && version is Argon2Version.Version13)
                        {
                            block = Xor(block, blocks[lane][column]);
                        }

                        blocks[lane][column] = block;
                    }
                }
            }
        }

        // Steps 7 and 8
        var final = new ulong[128];
        for (var lane = 0; lane < parallelism; lane++)
        {
            final = Xor(final, blocks[lane][laneLength - 1]);
        }

        var bytes = new byte[1024];
        for (var i = 0; i < 128; i++)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(i * 8), final[i]);
        }

        return Argon2VariableLengthHash(bytes, outputLength);
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.3: the variable-length hash function H'
    private static byte[] Argon2VariableLengthHash(ReadOnlySpan<byte> input, int length)
    {
        byte[] prefixed = [.. LE32(length), .. input];
        if (length <= 64)
            return Blake2b(prefixed, length);

        var result = new List<byte>(length);
        var v = Blake2b(prefixed, 64);
        while (length - result.Count > 64)
        {
            result.AddRange(v.AsSpan(0, 32));
            v = Blake2b(v, Math.Min(64, length - result.Count));
        }

        result.AddRange(v);
        return [.. result];
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.5: the compression function G, a matrix of 8x8 registers of 2 words
    private static ulong[] Argon2Compress(ulong[] x, ulong[] y)
    {
        var r = Xor(x, y);
        var z = (ulong[])r.Clone();
        for (var row = 0; row < 8; row++)
        {
            Argon2Permute(z, Enumerable.Range(0, 16).Select(i => (row * 16) + i).ToArray());
        }

        for (var column = 0; column < 8; column++)
        {
            Argon2Permute(z, Enumerable.Range(0, 16).Select(i => (i / 2 * 16) + (column * 2) + (i % 2)).ToArray());
        }

        return Xor(z, r);
    }

    // https://www.rfc-editor.org/rfc/rfc9106#section-3.6: the permutation P of the 16 words at these positions
    private static void Argon2Permute(ulong[] v, int[] positions)
    {
        for (var i = 0; i < 4; i++)
        {
            Mix(i, 4 + i, 8 + i, 12 + i);
        }

        for (var i = 0; i < 4; i++)
        {
            Mix(i, 4 + ((i + 1) % 4), 8 + ((i + 2) % 4), 12 + ((i + 3) % 4));
        }

        void Mix(int a, int b, int c, int d)
        {
            HalfMix(positions[a], positions[b], positions[c], positions[d], 32, 24);
            HalfMix(positions[a], positions[b], positions[c], positions[d], 16, 63);
        }

        void HalfMix(int a, int b, int c, int d, int rotation1, int rotation2)
        {
            v[a] = v[a] + v[b] + (2 * (v[a] & 0xFFFFFFFF) * (v[b] & 0xFFFFFFFF));
            v[d] = BitOperations.RotateRight(v[d] ^ v[a], rotation1);
            v[c] = v[c] + v[d] + (2 * (v[c] & 0xFFFFFFFF) * (v[d] & 0xFFFFFFFF));
            v[b] = BitOperations.RotateRight(v[b] ^ v[c], rotation2);
        }
    }

    private static ulong[] Xor(ulong[] x, ulong[] y) => x.Zip(y, (a, b) => a ^ b).ToArray();

    private static ulong[] ToWords(byte[] block)
    {
        return Enumerable.Range(0, block.Length / 8).Select(i => BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(i * 8))).ToArray();
    }

    private static byte[] LE32(int value)
    {
        var bytes = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
        return bytes;
    }

    [GeneratedRegex(@"\A\$argon2(?<type>id|i|d)\$(v=(?<version>16|19)\$)?m=(?<memory>[1-9][0-9]{0,9}),t=(?<passes>[1-9][0-9]{0,9}),p=(?<parallelism>[1-9][0-9]{0,9})\$(?<salt>[A-Za-z0-9+/]+)\$(?<tag>[A-Za-z0-9+/]+)\z", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 10_000)]
    private static partial Regex Argon2HashRegex { get; }

    /// <summary>Parses "$argon2id$v=19$m=65536,t=3,p=4$salt$tag" with a regular expression, and decodes the base64 fields one bit at a time.</summary>
    public static bool TryParseArgon2Hash(string hash, out Argon2HashInfo info, out byte[] salt, out byte[] tag)
    {
        info = default;
        salt = [];
        tag = [];
        var match = Argon2HashRegex.Match(hash);
        if (!match.Success)
            return false;

        var type = match.Groups["type"].Value switch
        {
            "d" => Argon2Type.Argon2d,
            "i" => Argon2Type.Argon2i,
            _ => Argon2Type.Argon2id,
        };
        var version = match.Groups["version"].Value is "19" ? Argon2Version.Version13 : Argon2Version.Version10;
        var memory = long.Parse(match.Groups["memory"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        var passes = long.Parse(match.Groups["passes"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        var parallelism = long.Parse(match.Groups["parallelism"].ValueSpan, NumberStyles.None, CultureInfo.InvariantCulture);
        if (memory > int.MaxValue || passes > int.MaxValue || parallelism > 0xFFFFFF || memory < 8 * parallelism)
            return false;

        if (!TryDecodeBase64(match.Groups["salt"].Value, out salt) || salt.Length < 8 || !TryDecodeBase64(match.Groups["tag"].Value, out tag) || tag.Length < 4)
            return false;

        info = new Argon2HashInfo(type, version, (int)memory, (int)passes, (int)parallelism);
        return true;
    }

    private static bool TryDecodeBase64(string value, out byte[] result)
    {
        const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        var bytes = new List<byte>();
        var bits = 0;
        var bitCount = 0;
        foreach (var c in value)
        {
            bits = (bits << 6) | Alphabet.IndexOf(c, StringComparison.Ordinal);
            bitCount += 6;
            if (bitCount >= 8)
            {
                bitCount -= 8;
                bytes.Add((byte)(bits >> bitCount));
                bits &= (1 << bitCount) - 1;
            }
        }

        // 6 bits left are a character that encodes no byte, the bits after the last byte are zero, and the library does not
        // read a salt or a tag of more than 1 KiB
        result = [.. bytes];
        return bitCount is not 6 && bits is 0 && bytes.Count <= 1024;
    }

    /// <summary>The bcrypt variant of base64 (alphabet "./A-Za-z0-9", no padding) of 16 bytes of salt: 22 characters.</summary>
    public static string EncodeBcryptSalt(ReadOnlySpan<byte> salt)
    {
        var builder = new StringBuilder(22);
        for (var i = 0; i < salt.Length; i += 3)
        {
            var b0 = salt[i];
            builder.Append(BcryptAlphabet[b0 >> 2]);
            if (i + 1 >= salt.Length)
            {
                builder.Append(BcryptAlphabet[(b0 & 0x03) << 4]);
                break;
            }

            var b1 = salt[i + 1];
            builder.Append(BcryptAlphabet[((b0 & 0x03) << 4) | (b1 >> 4)]);
            if (i + 2 >= salt.Length)
            {
                builder.Append(BcryptAlphabet[(b1 & 0x0F) << 2]);
                break;
            }

            var b2 = salt[i + 2];
            builder.Append(BcryptAlphabet[((b1 & 0x0F) << 2) | (b2 >> 6)]);
            builder.Append(BcryptAlphabet[b2 & 0x3F]);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Parses "$2$", "$2a$", "$2b$", "$2x$" or "$2y$", a 2-digit cost in the range 4 to 31, '$', then 22 characters of
    /// salt (16 bytes) and 31 characters of digest (23 bytes) in the bcrypt alphabet. The last character of each carries
    /// fewer than 6 bits (2 of the salt, 4 of the digest), and only the spelling whose other bits are zero decodes and
    /// encodes back to itself.
    /// </summary>
    public static bool TryParseBcryptHash(string hash, out BcryptVersion version, out int workFactor)
    {
        version = default;
        workFactor = 0;
        if (!hash.StartsWith("$2", StringComparison.Ordinal))
            return false;

        var index = 2;
        if (hash.Length > index && hash[index] is not '$')
        {
            version = hash[index] switch
            {
                'a' => BcryptVersion.Revision2A,
                'b' => BcryptVersion.Revision2B,
                'x' => BcryptVersion.Revision2X,
                'y' => BcryptVersion.Revision2Y,
                _ => (BcryptVersion)(-1),
            };

            if (version is (BcryptVersion)(-1))
                return false;

            index++;
        }
        else
        {
            version = BcryptVersion.Revision2;
        }

        // '$' NN '$' salt digest
        if (hash.Length != index + 1 + 2 + 1 + 22 + 31 || hash[index] is not '$' || hash[index + 3] is not '$')
            return false;

        if (!char.IsAsciiDigit(hash[index + 1]) || !char.IsAsciiDigit(hash[index + 2]))
            return false;

        workFactor = ((hash[index + 1] - '0') * 10) + (hash[index + 2] - '0');
        if (workFactor is < Bcrypt.MinWorkFactor or > Bcrypt.MaxWorkFactor)
            return false;

        var payload = hash.AsSpan(index + 4);
        foreach (var c in payload)
        {
            if (!BcryptAlphabet.Contains(c, StringComparison.Ordinal))
                return false;
        }

        return BcryptAlphabet.IndexOf(payload[21], StringComparison.Ordinal) % 16 is 0
            && BcryptAlphabet.IndexOf(payload[^1], StringComparison.Ordinal) % 4 is 0;
    }

    /// <summary>length_encode(x) (RFC 9861 section 3.3): x in big-endian without leading zero bytes, then the number of those bytes.</summary>
    private static byte[] LengthEncode(ulong value)
    {
        var bytes = new List<byte>(9);
        while (value > 0)
        {
            bytes.Insert(0, (byte)value);
            value >>= 8;
        }

        bytes.Add((byte)bytes.Count);
        return [.. bytes];
    }

    // https://www.rfc-editor.org/rfc/rfc7693#section-3.2
    private static void Blake2bCompress(ulong[] state, byte[] block, ulong counter, bool isFinalBlock)
    {
        var m = new ulong[16];
        for (var i = 0; i < 16; i++)
        {
            m[i] = BinaryPrimitives.ReadUInt64LittleEndian(block.AsSpan(i * 8));
        }

        var v = new ulong[16];
        state.CopyTo(v, 0);
        Blake2bInitializationVector.CopyTo(v, 8);
        v[12] ^= counter;
        if (isFinalBlock)
        {
            v[14] = ~v[14];
        }

        for (var round = 0; round < 12; round++)
        {
            var s = Blake2bSigma[round % 10];
            Blake2bMix(v, 0, 4, 8, 12, m[s[0]], m[s[1]]);
            Blake2bMix(v, 1, 5, 9, 13, m[s[2]], m[s[3]]);
            Blake2bMix(v, 2, 6, 10, 14, m[s[4]], m[s[5]]);
            Blake2bMix(v, 3, 7, 11, 15, m[s[6]], m[s[7]]);
            Blake2bMix(v, 0, 5, 10, 15, m[s[8]], m[s[9]]);
            Blake2bMix(v, 1, 6, 11, 12, m[s[10]], m[s[11]]);
            Blake2bMix(v, 2, 7, 8, 13, m[s[12]], m[s[13]]);
            Blake2bMix(v, 3, 4, 9, 14, m[s[14]], m[s[15]]);
        }

        for (var i = 0; i < 8; i++)
        {
            state[i] ^= v[i] ^ v[i + 8];
        }
    }

    // https://www.rfc-editor.org/rfc/rfc7693#section-3.1
    private static void Blake2bMix(ulong[] v, int a, int b, int c, int d, ulong x, ulong y)
    {
        v[a] = v[a] + v[b] + x;
        v[d] = BitOperations.RotateRight(v[d] ^ v[a], 32);
        v[c] += v[d];
        v[b] = BitOperations.RotateRight(v[b] ^ v[c], 24);
        v[a] = v[a] + v[b] + y;
        v[d] = BitOperations.RotateRight(v[d] ^ v[a], 16);
        v[c] += v[d];
        v[b] = BitOperations.RotateRight(v[b] ^ v[c], 63);
    }
}
