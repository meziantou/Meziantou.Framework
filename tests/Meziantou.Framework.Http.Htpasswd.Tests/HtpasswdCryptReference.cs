using System.Security.Cryptography;

namespace Meziantou.Framework.Http;

/// <summary>
/// A straightforward implementation of the MD5-crypt (<c>$1$</c>, <c>$apr1$</c>) and SHA-crypt (<c>$5$</c>, <c>$6$</c>)
/// hashes, written for clarity rather than speed: the oracle the unit tests and the fuzz targets compare
/// <see cref="HtpasswdFile"/> with. It is the implementation <see cref="HtpasswdFile"/> used before its rounds were
/// computed in stack buffers.
/// </summary>
internal static class HtpasswdCryptReference
{
    private const string Hash64Characters = "./0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz";

    /// <summary>Computes the hash of <paramref name="password"/>, where <paramref name="prefix"/> is <c>$1$</c> or <c>$apr1$</c>.</summary>
    public static string Md5Crypt(string password, string salt, string prefix)
    {
#pragma warning disable CA5351 // MD5 is the hash of the htpasswd $apr1$ and $1$ formats
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var saltBytes = Encoding.ASCII.GetBytes(salt);
        var prefixBytes = Encoding.ASCII.GetBytes(prefix);

        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.MD5);

        hasher.AppendData(passwordBytes);
        hasher.AppendData(saltBytes);
        hasher.AppendData(passwordBytes);
        var final = hasher.GetHashAndReset();

        hasher.AppendData(passwordBytes);
        hasher.AppendData(prefixBytes);
        hasher.AppendData(saltBytes);

        for (var remaining = passwordBytes.Length; remaining > 0; remaining -= final.Length)
        {
            hasher.AppendData(final.AsSpan(0, Math.Min(final.Length, remaining)));
        }

        for (var i = passwordBytes.Length; i > 0; i >>= 1)
        {
            if ((i & 1) != 0)
            {
                hasher.AppendData([0]);
            }
            else if (passwordBytes.Length > 0)
            {
                hasher.AppendData(passwordBytes.AsSpan(0, 1));
            }
        }

        final = hasher.GetHashAndReset();

        for (var i = 0; i < 1000; i++)
        {
            hasher.AppendData((i & 1) != 0 ? passwordBytes : final);

            if (i % 3 != 0)
            {
                hasher.AppendData(saltBytes);
            }

            if (i % 7 != 0)
            {
                hasher.AppendData(passwordBytes);
            }

            hasher.AppendData((i & 1) != 0 ? final : passwordBytes);
            final = hasher.GetHashAndReset();
        }

        var output = new StringBuilder();
        output.Append(prefix).Append(salt).Append('$');
        AppendHash64(output, final[0], final[6], final[12], 4);
        AppendHash64(output, final[1], final[7], final[13], 4);
        AppendHash64(output, final[2], final[8], final[14], 4);
        AppendHash64(output, final[3], final[9], final[15], 4);
        AppendHash64(output, final[4], final[10], final[5], 4);
        AppendHash64(output, 0, 0, final[11], 2);
        return output.ToString();
#pragma warning restore CA5351
    }

    /// <summary>Computes the SHA-256-crypt (<c>$5$</c>) or SHA-512-crypt (<c>$6$</c>) hash of <paramref name="password"/>.</summary>
    public static string ShaCrypt(string password, string salt, int rounds, bool roundsCustom, bool useSha512)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password);
        var saltBytes = Encoding.ASCII.GetBytes(salt);
        var digestLength = useSha512 ? 64 : 32;

        using var hasher = IncrementalHash.CreateHash(useSha512 ? HashAlgorithmName.SHA512 : HashAlgorithmName.SHA256);

        hasher.AppendData(passwordBytes);
        hasher.AppendData(saltBytes);
        hasher.AppendData(passwordBytes);
        var digest = hasher.GetHashAndReset();

        hasher.AppendData(passwordBytes);
        hasher.AppendData(saltBytes);
        for (var remaining = passwordBytes.Length; remaining > 0; remaining -= digestLength)
        {
            hasher.AppendData(digest.AsSpan(0, Math.Min(digestLength, remaining)));
        }

        for (var length = passwordBytes.Length; length > 0; length >>= 1)
        {
            hasher.AppendData((length & 1) != 0 ? digest : passwordBytes);
        }

        digest = hasher.GetHashAndReset();

        for (var i = 0; i < passwordBytes.Length; i++)
        {
            hasher.AppendData(passwordBytes);
        }

        var sequenceP = Repeat(hasher.GetHashAndReset(), passwordBytes.Length);

        for (var i = 0; i < 16 + digest[0]; i++)
        {
            hasher.AppendData(saltBytes);
        }

        var sequenceS = Repeat(hasher.GetHashAndReset(), saltBytes.Length);

        for (var i = 0; i < rounds; i++)
        {
            hasher.AppendData((i & 1) != 0 ? sequenceP : digest);

            if (i % 3 != 0)
            {
                hasher.AppendData(sequenceS);
            }

            if (i % 7 != 0)
            {
                hasher.AppendData(sequenceP);
            }

            hasher.AppendData((i & 1) != 0 ? digest : sequenceP);
            digest = hasher.GetHashAndReset();
        }

        var output = new StringBuilder();
        output.Append(useSha512 ? "$6$" : "$5$");
        if (roundsCustom)
        {
            output.Append("rounds=").Append(rounds.ToString(CultureInfo.InvariantCulture)).Append('$');
        }

        output.Append(salt).Append('$');
        if (useSha512)
        {
            int[][] groups =
            [
                [0, 21, 42], [22, 43, 1], [44, 2, 23], [3, 24, 45], [25, 46, 4], [47, 5, 26], [6, 27, 48],
                [28, 49, 7], [50, 8, 29], [9, 30, 51], [31, 52, 10], [53, 11, 32], [12, 33, 54], [34, 55, 13],
                [56, 14, 35], [15, 36, 57], [37, 58, 16], [59, 17, 38], [18, 39, 60], [40, 61, 19], [62, 20, 41],
            ];
            foreach (var group in groups)
            {
                AppendHash64(output, digest[group[0]], digest[group[1]], digest[group[2]], 4);
            }

            AppendHash64(output, 0, 0, digest[63], 2);
        }
        else
        {
            int[][] groups =
            [
                [0, 10, 20], [21, 1, 11], [12, 22, 2], [3, 13, 23], [24, 4, 14],
                [15, 25, 5], [6, 16, 26], [27, 7, 17], [18, 28, 8], [9, 19, 29],
            ];
            foreach (var group in groups)
            {
                AppendHash64(output, digest[group[0]], digest[group[1]], digest[group[2]], 4);
            }

            AppendHash64(output, 0, digest[31], digest[30], 3);
        }

        return output.ToString();
    }

    private static byte[] Repeat(byte[] source, int length)
    {
        var result = new byte[length];
        for (var i = 0; i < length; i++)
        {
            result[i] = source[i % source.Length];
        }

        return result;
    }

    private static void AppendHash64(StringBuilder output, int byte2, int byte1, int byte0, int count)
    {
        var value = (byte2 << 16) | (byte1 << 8) | byte0;
        for (var i = 0; i < count; i++)
        {
            output.Append(Hash64Characters[value & 0x3f]);
            value >>= 6;
        }
    }
}
