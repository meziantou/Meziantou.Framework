using System.Security.Cryptography;
using Meziantou.Framework.DnsClient.Response.Records;
using Meziantou.Framework.WebPlatform.Cryptography;

namespace Meziantou.Framework.DnsClient.Internal;

internal static class DnssecCrypto
{
    /// <summary>RFC 5702 section 2: the RSA keys have at most 4096 bits. The time of a check grows with the size of the key.</summary>
    private const int MaxRsaModulusLength = 512;

    /// <summary>The time of a check also grows with the exponent, which is 65537 in practice.</summary>
    private const int MaxRsaExponentLength = 8;

    public static bool IsSupportedAlgorithm(byte algorithm)
    {
        return algorithm is 8 or 10 or 13 or 14 or 15 or 16;
    }

    public static DnssecSignatureVerificationStatus VerifySignature(DnsDnskeyRecord key, byte[] data, byte[] signature)
    {
        return key.Algorithm switch
        {
            8 => VerifyRsa(key.PublicKey, data, signature, HashAlgorithmName.SHA256),
            10 => VerifyRsa(key.PublicKey, data, signature, HashAlgorithmName.SHA512),
            13 => VerifyEcdsa(key.PublicKey, data, signature, HashAlgorithmName.SHA256, 32, ECCurve.NamedCurves.nistP256),
            14 => VerifyEcdsa(key.PublicKey, data, signature, HashAlgorithmName.SHA384, 48, ECCurve.NamedCurves.nistP384),
            15 => VerifyEd25519(key.PublicKey, data, signature),
            16 => VerifyEd448(key.PublicKey, data, signature),
            _ => DnssecSignatureVerificationStatus.UnsupportedAlgorithm,
        };
    }

    private static DnssecSignatureVerificationStatus VerifyRsa(byte[] publicKey, byte[] data, byte[] signature, HashAlgorithmName hashAlgorithmName)
    {
        if (!TryReadRsaPublicKey(publicKey, out var parameters))
            return DnssecSignatureVerificationStatus.InvalidKey;

        try
        {
            using var rsa = RSA.Create();
            rsa.ImportParameters(parameters);
            return rsa.VerifyData(data, signature, hashAlgorithmName, RSASignaturePadding.Pkcs1)
                ? DnssecSignatureVerificationStatus.Valid
                : DnssecSignatureVerificationStatus.Invalid;
        }
        catch (CryptographicException)
        {
            return DnssecSignatureVerificationStatus.InvalidKey;
        }
    }

    private static DnssecSignatureVerificationStatus VerifyEcdsa(byte[] publicKey, byte[] data, byte[] signature, HashAlgorithmName hashAlgorithmName, int coordinateLength, ECCurve curve)
    {
        if (publicKey.Length != coordinateLength * 2)
            return DnssecSignatureVerificationStatus.InvalidKey;

        try
        {
            var parameters = new ECParameters
            {
                Curve = curve,
                Q = new ECPoint
                {
                    X = publicKey.AsSpan(0, coordinateLength).ToArray(),
                    Y = publicKey.AsSpan(coordinateLength, coordinateLength).ToArray(),
                },
            };

            using var ecdsa = ECDsa.Create(parameters);
            return ecdsa.VerifyData(data, signature, hashAlgorithmName, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
                ? DnssecSignatureVerificationStatus.Valid
                : DnssecSignatureVerificationStatus.Invalid;
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException { InnerException: CryptographicException })
        {
            // Windows reports a point that is not on the curve as a curve that the platform does not support
            return DnssecSignatureVerificationStatus.InvalidKey;
        }
    }

    // RFC 8080 section 3: the public key is the 32-byte encoding of RFC 8032 section 5.1.5, the signature is 64 bytes
    private static DnssecSignatureVerificationStatus VerifyEd25519(byte[] publicKey, byte[] data, byte[] signature)
    {
        if (publicKey.Length != Ed25519.KeySize)
            return DnssecSignatureVerificationStatus.InvalidKey;

        return Ed25519.Verify(publicKey, data, signature)
            ? DnssecSignatureVerificationStatus.Valid
            : DnssecSignatureVerificationStatus.Invalid;
    }

    // RFC 8080 section 3: the public key is the 57-byte encoding of RFC 8032 section 5.2.5, the signature is 114 bytes.
    // DNSSEC uses pure Ed448 with an empty context.
    private static DnssecSignatureVerificationStatus VerifyEd448(byte[] publicKey, byte[] data, byte[] signature)
    {
        if (publicKey.Length != Ed448.KeySize)
            return DnssecSignatureVerificationStatus.InvalidKey;

        return Ed448.Verify(publicKey, data, signature, context: [])
            ? DnssecSignatureVerificationStatus.Valid
            : DnssecSignatureVerificationStatus.Invalid;
    }

    private static bool TryReadRsaPublicKey(byte[] publicKey, out RSAParameters parameters)
    {
        parameters = default;
        if (publicKey.Length < 3)
            return false;

        var offset = 0;
        int exponentLength;
        if (publicKey[offset] is 0)
        {
            if (publicKey.Length < 3)
                return false;

            exponentLength = (publicKey[1] << 8) | publicKey[2];
            offset = 3;
        }
        else
        {
            exponentLength = publicKey[offset];
            offset++;
        }

        if (exponentLength <= 0 || offset + exponentLength >= publicKey.Length)
            return false;

        var exponent = publicKey.AsSpan(offset, exponentLength).TrimStart((byte)0);
        var modulus = publicKey.AsSpan(offset + exponentLength).TrimStart((byte)0);
        if (exponent.Length is 0 or > MaxRsaExponentLength || modulus.Length is 0 or > MaxRsaModulusLength)
            return false;

        parameters = new RSAParameters
        {
            Exponent = exponent.ToArray(),
            Modulus = modulus.ToArray(),
        };

        return true;
    }
}
