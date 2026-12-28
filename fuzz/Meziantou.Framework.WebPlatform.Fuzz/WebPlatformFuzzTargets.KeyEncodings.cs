using System.Buffers.Binary;
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Cryptography;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The keys, the ciphertexts and the signatures that a page gives to Web Cryptography: the CFRG curves
// (https://wicg.github.io/webcrypto-secure-curves/), ML-KEM, ML-DSA, the hybrid KEMs and AES-OCB
// (https://wicg.github.io/webcrypto-modern-algos/)
public static partial class WebPlatformFuzzTargets
{
    private static readonly string[] KeyAlgorithms = ["Ed25519", "X25519", "Ed448", "X448", "ML-KEM-512", "ML-KEM-768", "ML-KEM-1024", "ML-DSA-44", "ML-DSA-65", "ML-DSA-87"];

    private static readonly string[] HybridKemNames = ["MLKEM768-P256", "MLKEM768-X25519", "MLKEM1024-P384"];

    /// <summary>The tokens of the key target: the DER tags with the usual lengths, and the object identifiers of the algorithms (binary).</summary>
    private static byte[][] KeyEncodingTokens =>
    [
        [0x30, 0x05], [0x30, 0x07], [0x30, 0x0B], [0x30, 0x2A], [0x30, 0x2E], [0x30, 0x82], [0x03, 0x21, 0x00], [0x03, 0x82], [0x04, 0x20], [0x04, 0x22, 0x04, 0x20], [0x04, 0x39], [0x05, 0x00],
        [0x02, 0x01, 0x00], [0x02, 0x01, 0x01], [0x80, 0x20], [0x80, 0x40], [0x81, 0x21, 0x00], [0xA0, 0x00], [0xA1, 0x00],
        [0x06, 0x03, 0x2B, 0x65, 0x6E], [0x06, 0x03, 0x2B, 0x65, 0x6F], [0x06, 0x03, 0x2B, 0x65, 0x70], [0x06, 0x03, 0x2B, 0x65, 0x71],
        [0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x04, 0x01], [0x06, 0x09, 0x60, 0x86, 0x48, 0x01, 0x65, 0x03, 0x04, 0x03, 0x11],
        Edwards25519Point.BasePoint.Encode(), Edwards448Point.BasePoint.Encode(), [0xED, 0xFF, 0xFF, 0xFF], [0xFF, 0xFF, 0xFF, 0x7F],
    ];

    /// <summary>
    /// Imports a public key (<c>spki</c>) or a private key (<c>pkcs8</c>) of a CFRG curve, ML-KEM or ML-DSA, and checks the
    /// properties of the result: the import fails only with a <c>DataError</c> or a <c>NotSupportedError</c>, an accepted
    /// encoding is encoded again to the same bytes (DER has one encoding), except the optional members that the import
    /// ignores, and the operations accept the imported key, or fail with an <c>OperationError</c>.
    /// </summary>
    [FuzzTarget("webplatform-key-encodings", MaxLength = 6 * 1024)]
    [FuzzSeedSource(nameof(GetKeyEncodingsSeeds))]
    [FuzzDictionary(nameof(KeyEncodingTokens))]
    public static void KeyEncodingsTarget(byte options, ReadOnlySpan<byte> data)
    {
        var algorithm = KeyAlgorithms[(options >> 1) % KeyAlgorithms.Length];
        var isPrivateKey = (options & 1) != 0;
        var isPostQuantum = PostQuantumKeys.IsSupported(algorithm);
        var encoded = data.ToArray();
        byte[] key;
        try
        {
            key = (isPrivateKey, isPostQuantum) switch
            {
                (true, true) => PostQuantumKeys.ParsePrivateKeyInfo(algorithm, encoded),
                (true, false) => OkpKeys.ParsePrivateKeyInfo(algorithm, encoded),
                (false, true) => PostQuantumKeys.ParseSubjectPublicKeyInfo(algorithm, encoded),
                (false, false) => OkpKeys.ParseSubjectPublicKeyInfo(algorithm, encoded),
            };
        }
        catch (WebCryptoException exception) when (exception.Name is "DataError" or "NotSupportedError")
        {
            return;
        }

        if (isPrivateKey)
        {
            CheckPrivateKey(algorithm, isPostQuantum, key, encoded);
        }
        else
        {
            FuzzAssert.True(EncodePublicKey(algorithm, isPostQuantum, key).AsSpan().SequenceEqual(encoded), $"The encoding of an {algorithm} public key changed");
            UsePublicKey(algorithm, isPostQuantum, key);
        }
    }

    private static byte[] EncodePublicKey(string algorithm, bool isPostQuantum, byte[] key) => isPostQuantum ? PostQuantumKeys.EncodeSubjectPublicKeyInfo(algorithm, key) : OkpKeys.EncodeSubjectPublicKeyInfo(algorithm, key);

    private static void CheckPrivateKey(string algorithm, bool isPostQuantum, byte[] key, byte[] encoded)
    {
        var encodedAgain = isPostQuantum ? PostQuantumKeys.EncodePrivateKeyInfo(algorithm, key) : OkpKeys.EncodePrivateKeyInfo(algorithm, key);
        var parsedAgain = isPostQuantum ? PostQuantumKeys.ParsePrivateKeyInfo(algorithm, encodedAgain) : OkpKeys.ParsePrivateKeyInfo(algorithm, encodedAgain);
        FuzzAssert.True(parsedAgain.AsSpan().SequenceEqual(key), $"The {algorithm} private key changed");

        // Without the optional members (the attributes, the public key and the expanded key), the length is the one of the
        // new encoding, and only the version can differ: the integer that follows the header of the sequence
        if (encoded.Length == encodedAgain.Length)
        {
            var version = encodedAgain.AsSpan().IndexOf([(byte)0x02, (byte)0x01, (byte)0x00]) + 2;
            encodedAgain[version] = encoded[version];
            FuzzAssert.True(encodedAgain.AsSpan().SequenceEqual(encoded), $"The encoding of an {algorithm} private key changed");
        }
        else
        {
            FuzzAssert.True(encoded.Length > encodedAgain.Length, $"The encoding of an {algorithm} private key is shorter than its smallest encoding");
        }

        var publicKey = isPostQuantum ? PostQuantumKeys.GetPublicKey(algorithm, key) : OkpKeys.GetPublicKey(algorithm, key);
        var encodedPublicKey = EncodePublicKey(algorithm, isPostQuantum, publicKey);
        var parsedPublicKey = isPostQuantum ? PostQuantumKeys.ParseSubjectPublicKeyInfo(algorithm, encodedPublicKey) : OkpKeys.ParseSubjectPublicKeyInfo(algorithm, encodedPublicKey);
        FuzzAssert.True(parsedPublicKey.AsSpan().SequenceEqual(publicKey), $"The {algorithm} public key changed");
    }

    // The public key of a peer: any bytes of the length of the algorithm
    private static void UsePublicKey(string algorithm, bool isPostQuantum, byte[] publicKey)
    {
        byte[] message = [1, 2, 3];
        try
        {
            switch (algorithm)
            {
                case "X25519" or "X448":
                    var privateKey = SHA512.HashData(message).AsSpan(0, OkpKeys.GetKeyLength(algorithm)).ToArray();
                    FuzzAssert.Equal(privateKey.Length, OkpKeys.DeriveSharedSecret(algorithm, privateKey, publicKey).Length, "The length of the shared secret is not the one of the keys");
                    break;

                case "Ed25519":
                    _ = OkpKeys.Verify(algorithm, publicKey, message, [.. publicKey, .. new byte[Ed25519.SignatureSize - publicKey.Length]], context: []);
                    if (Edwards25519Point.TryDecode(publicKey, out var point25519))
                    {
                        FuzzAssert.True(point25519.Encode().AsSpan().SequenceEqual(publicKey), "The encoding of a point of edwards25519 changed");
                    }

                    break;

                case "Ed448":
                    _ = OkpKeys.Verify(algorithm, publicKey, message, [.. publicKey, .. new byte[Ed448.SignatureSize - publicKey.Length]], context: []);
                    if (Edwards448Point.TryDecode(publicKey, out var point448))
                    {
                        FuzzAssert.True(point448.Encode().AsSpan().SequenceEqual(publicKey), "The encoding of a point of edwards448 changed");
                    }

                    break;

                case var _ when isPostQuantum && algorithm.StartsWith("ML-KEM-", StringComparison.Ordinal):
                    var (sharedKey, _) = PostQuantumKeys.Encapsulate(algorithm, publicKey);
                    FuzzAssert.Equal(MlKem.SharedKeyLength, sharedKey.Length, "The length of the shared key is not the one of ML-KEM");
                    break;

                default:
                    var signature = new byte[MlDsa.GetSignatureLength(int.Parse(algorithm.AsSpan("ML-DSA-".Length), CultureInfo.InvariantCulture))];
                    FuzzAssert.False(PostQuantumKeys.Verify(algorithm, publicKey, message, signature, context: []), "A signature of zeros is valid");
                    break;
            }
        }
        catch (WebCryptoException exception) when (exception.Name is "OperationError")
        {
        }
    }

    /// <summary>
    /// Imports an RSA key: an RSAPublicKey, an RSAPrivateKey, or a valid key whose component given by the options is the rest
    /// of the input. The import fails only with a <c>DataError</c>, the components of an accepted key are consistent, and its
    /// encoding gives the same key.
    /// </summary>
    [FuzzTarget("webplatform-rsa-keys", MaxLength = 6 * 1024)]
    [FuzzSeedSource(nameof(GetRsaKeysSeeds))]
    [FuzzDictionary(nameof(KeyEncodingTokens))]
    public static void RsaKeysTarget(byte options, ReadOnlySpan<byte> data)
    {
        RsaKey key;
        try
        {
            var component = options % 10;
            if (component == 0)
            {
                key = RsaKey.ParseRsaPublicKey(data.ToArray());
            }
            else if (component == 1)
            {
                key = RsaKey.ParseRsaPrivateKey(data.ToArray());
            }
            else
            {
                var components = GetRsaKeyComponents();
                components[component - 2] = data.ToArray();
                key = RsaKey.Create(components[0], components[1], components[2], components[3], components[4], components[5], components[6], components[7]);
            }
        }
        catch (WebCryptoException exception) when (exception.Name is "DataError")
        {
            return;
        }

        FuzzAssert.True(key.Length <= 16384, "The modulus is too long");
        var encoded = key.IsPrivate ? key.EncodeRsaPrivateKey() : key.EncodeRsaPublicKey();
        var decoded = key.IsPrivate ? RsaKey.ParseRsaPrivateKey(encoded) : RsaKey.ParseRsaPublicKey(encoded);
        FuzzAssert.True(key.N == decoded.N && key.E == decoded.E && key.D == decoded.D && key.P == decoded.P && key.Q == decoded.Q, "The encoding of an RSA key gives another key");
        if (key.IsPrivate)
        {
            FuzzAssert.True(key.P!.Value * key.Q!.Value == key.N, "The modulus is not the product of the primes");
            FuzzAssert.True(key.P.Value < key.N && key.Q.Value < key.N && key.D!.Value < key.N, "A component is longer than the modulus");
        }
    }

    private static readonly Lazy<RsaKey> PssKey = new(() =>
    {
        var components = GetRsaKeyComponents();
        return RsaKey.Create(components[0], components[1], components[2], components[3], components[4], components[5], components[6], components[7]);
    });

    /// <summary>
    /// Signs a message with RSA-PSS and a salt of any length: the operation succeeds when the hash and the salt fit in the key,
    /// and the signature is valid for this length only. No length makes the verification fail with an exception.
    /// </summary>
    [FuzzTarget("webplatform-rsa-pss", MaxLength = 64)]
    [FuzzSeedSource(nameof(GetRsaPssSeeds))]
    public static void RsaPssTarget(byte options, int saltLength, ReadOnlySpan<byte> message)
    {
        var (hash, hashLength) = (options % 3) switch
        {
            0 => ("SHA-1", 20),
            1 => ("SHA-256", 32),
            _ => ("SHA-512", 64),
        };

        // The modulus of 1128 bits (141 bytes) gives an encoded message of 141 bytes
        var key = PssKey.Value;
        var encodedLength = (key.Length + 6) / 8;
        var maxSaltLength = encodedLength - hashLength - 2;
        FuzzAssert.False(key.VerifyPss(hash, message, new byte[141], saltLength), "A signature of zeros is valid");
        FuzzAssert.False(key.VerifyPss(hash, message, key.SignPss(hash, message, 0), saltLength is 0 ? 1 : saltLength), "The signature is valid for another salt length");
        try
        {
            var signature = key.SignPss(hash, message, saltLength);
            FuzzAssert.True(saltLength >= 0 && saltLength <= maxSaltLength, "A salt that does not fit in the key is accepted");
            FuzzAssert.True(key.VerifyPss(hash, message, signature, saltLength), "The signature is not valid");
        }
        catch (WebCryptoException exception) when (exception.Name is "OperationError")
        {
            FuzzAssert.False(saltLength >= 0 && saltLength <= maxSaltLength, "A salt that fits in the key is refused");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRsaPssSeeds()
    {
        int[] saltLengths = [0, 20, 75, 76, 119, 120, -1, int.MaxValue, int.MaxValue - 65];
        for (var i = 0; i < saltLengths.Length; i++)
        {
            yield return ("rsa-pss-" + i.ToString(CultureInfo.InvariantCulture), [(byte)(i % 3), .. BitConverter.GetBytes(saltLengths[i]), 1, 2, 3]);
        }
    }

    // The components (n, e, d, p, q, dp, dq, qi) of the key of the primes 2^607 - 1 and 2^521 - 1
    private static byte[][] GetRsaKeyComponents()
    {
        var p = (BigInteger.One << 607) - 1;
        var q = (BigInteger.One << 521) - 1;
        BigInteger e = 65537;
        var d = ModularInverse(e, (p - 1) * (q - 1));
        BigInteger[] components = [p * q, e, d, p, q, d % (p - 1), d % (q - 1), ModularInverse(q, p)];
        return [.. components.Select(component => component.ToByteArray(isUnsigned: true, isBigEndian: true))];

        static BigInteger ModularInverse(BigInteger value, BigInteger modulus)
        {
            var (previous, current) = (BigInteger.Zero, BigInteger.One);
            var (dividend, divisor) = (modulus, value % modulus);
            while (divisor > 1)
            {
                var quotient = BigInteger.DivRem(dividend, divisor, out var remainder);
                (previous, current) = (current, previous - (quotient * current));
                (dividend, divisor) = (divisor, remainder);
            }

            return current.Sign < 0 ? current + modulus : current;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetRsaKeysSeeds()
    {
        var components = GetRsaKeyComponents();
        var key = RsaKey.Create(components[0], components[1], components[2], components[3], components[4], components[5], components[6], components[7]);
        yield return ("rsa-public-key", [0, .. key.EncodeRsaPublicKey()]);
        yield return ("rsa-private-key", [1, .. key.EncodeRsaPrivateKey()]);
        for (var i = 0; i < components.Length; i++)
        {
            yield return ($"rsa-component-{i}", [(byte)(i + 2), .. components[i]]);
            yield return ($"rsa-component-{i}-long", [(byte)(i + 2), .. Enumerable.Repeat((byte)0xFF, 5000)]);
        }
    }

    /// <summary>
    /// Changes the bytes of a valid public key, ciphertext or signature of ML-KEM, ML-DSA or a hybrid KEM, and checks the
    /// decoders: the values that did not change are accepted, a changed signature is not valid (the hints have one encoding), a
    /// changed ciphertext gives another shared key or an error, and an ML-KEM key is valid when its coefficients are lower
    /// than q.
    /// </summary>
    [FuzzTarget("webplatform-post-quantum", MaxLength = 256)]
    [FuzzSeedSource(nameof(GetPostQuantumSeeds))]
    public static void PostQuantumTarget(byte operation, byte parameterSet, byte seed, ReadOnlySpan<byte> changes)
    {
        switch (operation % 5)
        {
            case 0:
            {
                var algorithm = (parameterSet % 3) switch { 0 => 512, 1 => 768, _ => 1024 };
                var (encapsulationKey, decapsulationKey) = MlKem.GenerateKeyFromSeed(algorithm, SHA512.HashData([seed]));
                var changed = Change(encapsulationKey, changes);
                var isValid = MlKem.IsValidEncapsulationKey(algorithm, changed);
                FuzzAssert.Equal(HasValidMlKemCoefficients(changed.AsSpan(0, changed.Length - 32)), isValid, "The check of the ML-KEM key is not the one of its coefficients");
                if (isValid)
                {
                    var (sharedKey, ciphertext) = MlKem.Encapsulate(algorithm, changed, SHA256.HashData([seed]));
                    var isSameKey = MlKem.Decapsulate(algorithm, decapsulationKey, ciphertext).AsSpan().SequenceEqual(sharedKey);
                    FuzzAssert.Equal(changed.AsSpan().SequenceEqual(encapsulationKey), isSameKey, "The shared key does not depend on the ML-KEM key");
                }

                break;
            }

            case 1:
            {
                var algorithm = (parameterSet % 3) switch { 0 => 512, 1 => 768, _ => 1024 };
                var (encapsulationKey, decapsulationKey) = MlKem.GenerateKeyFromSeed(algorithm, SHA512.HashData([seed]));
                var (sharedKey, ciphertext) = MlKem.Encapsulate(algorithm, encapsulationKey, SHA256.HashData([seed]));
                var changed = Change(ciphertext, changes);
                var isSameKey = MlKem.Decapsulate(algorithm, decapsulationKey, changed).AsSpan().SequenceEqual(sharedKey);
                FuzzAssert.Equal(changed.AsSpan().SequenceEqual(ciphertext), isSameKey, "The shared key is not the one of the ML-KEM ciphertext");
                break;
            }

            case 2:
            {
                var algorithm = (parameterSet % 3) switch { 0 => 44, 1 => 65, _ => 87 };
                var privateSeed = SHA256.HashData([seed]);
                var (publicKey, _) = MlDsa.GenerateKeyFromSeed(algorithm, privateSeed);
                byte[] message = [seed];
                var signature = MlDsa.Sign(algorithm, privateSeed, message, context: [], randomness: new byte[32]);

                // The first bit tells whether the changes are the ones of the key or of the signature: the hints are its last bytes
                var changesKey = (parameterSet & 0x80) != 0;
                var changedKey = changesKey ? Change(publicKey, changes) : publicKey;
                var changedSignature = changesKey ? signature : Change(signature, changes, fromEnd: (parameterSet & 0x40) != 0);
                var isSame = changedKey.AsSpan().SequenceEqual(publicKey) && changedSignature.AsSpan().SequenceEqual(signature);
                FuzzAssert.Equal(isSame, MlDsa.Verify(algorithm, changedKey, message, changedSignature, context: []), "The ML-DSA signature is not the one of the key and the message");
                break;
            }

            default:
            {
                var name = HybridKemNames[parameterSet % HybridKemNames.Length];
                var (encapsulationKey, decapsulationKey) = HybridKem.ExpandSeed(name, SHA256.HashData([seed]));
                var randomness = HKDF.Expand(HashAlgorithmName.SHA256, SHA256.HashData([seed]), HybridKem.GetRandomnessLength(name));
                var changesKey = operation % 5 == 3;
                var fromEnd = (parameterSet & 0x40) != 0;
                try
                {
                    var changedKey = changesKey ? Change(encapsulationKey, changes, fromEnd) : encapsulationKey;
                    var (sharedKey, ciphertext) = HybridKem.Encapsulate(name, changedKey, randomness);
                    FuzzAssert.Equal(HybridKem.GetCiphertextLength(name), ciphertext.Length, "The length of the ciphertext is not the one of the hybrid KEM");
                    var changedCiphertext = changesKey ? ciphertext : Change(ciphertext, changes, fromEnd);
                    var isSame = changedKey.AsSpan().SequenceEqual(encapsulationKey) && changedCiphertext.AsSpan().SequenceEqual(ciphertext);
                    var isSameKey = HybridKem.Decapsulate(name, encapsulationKey, decapsulationKey, changedCiphertext).AsSpan().SequenceEqual(sharedKey);
                    FuzzAssert.Equal(isSame, isSameKey, "The shared key is not the one of the key and the ciphertext of the hybrid KEM");
                }
                catch (WebCryptoException exception) when (exception.Name is "OperationError")
                {
                    FuzzAssert.False(changes.IsEmpty, "A valid key or ciphertext of a hybrid KEM is rejected");
                }

                break;
            }
        }
    }

    // Combines the bytes of the input with a value: an offset of two bytes, then the byte to combine
    private static byte[] Change(byte[] value, ReadOnlySpan<byte> changes, bool fromEnd = false)
    {
        var result = value.ToArray();
        for (; changes.Length >= 3; changes = changes[3..])
        {
            var offset = BinaryPrimitives.ReadUInt16LittleEndian(changes) % result.Length;
            result[fromEnd ? result.Length - 1 - offset : offset] ^= changes[2];
        }

        return result;
    }

    // FIPS 203 section 7.2: the 12-bit coefficients are lower than q
    private static bool HasValidMlKemCoefficients(ReadOnlySpan<byte> encoded)
    {
        for (var bit = 0; bit < encoded.Length * 8; bit += 12)
        {
            var coefficient = 0;
            for (var i = 0; i < 12; i++)
            {
                coefficient |= ((encoded[(bit + i) / 8] >> ((bit + i) % 8)) & 1) << i;
            }

            if (coefficient >= 3329)
                return false;
        }

        return true;
    }

    /// <summary>
    /// Encrypts the input with AES-OCB, and checks the round trip, and that a change of a byte of the ciphertext, of the tag,
    /// of the associated data or of the nonce is rejected.
    /// </summary>
    [FuzzTarget("webplatform-aes-ocb")]
    [FuzzSeedSource(nameof(GetAesOcbSeeds))]
    public static void AesOcbTarget(byte options, byte nonceLength, byte associatedDataLength, ushort position, byte change, ReadOnlySpan<byte> data)
    {
        var key = SHA256.HashData([options]).AsSpan(0, 16 + (options % 3 * 8));
        var tagLength = 8 + (options / 3 % 3 * 4);
        var nonce = SHA256.HashData([nonceLength]).AsSpan(0, 1 + (nonceLength % AesOcb.MaxNonceLength)).ToArray();
        var associatedData = data[..Math.Min(associatedDataLength, data.Length)].ToArray();
        var plaintext = data[associatedData.Length..];
        var ciphertext = AesOcb.Encrypt(key, nonce, associatedData, plaintext, tagLength);
        FuzzAssert.Equal(plaintext.Length + tagLength, ciphertext.Length, "The length of the ciphertext is not the one of the plaintext and the tag");
        FuzzAssert.True(AesOcb.Decrypt(key, nonce, associatedData, ciphertext, tagLength) is { } decrypted && decrypted.AsSpan().SequenceEqual(plaintext), "The plaintext changed");
        if (change == 0)
            return;

        var changed = ciphertext.ToArray();
        changed[position % changed.Length] ^= change;
        FuzzAssert.True(AesOcb.Decrypt(key, nonce, associatedData, changed, tagLength) is null, "A changed ciphertext is accepted");

        nonce[position % nonce.Length] ^= change;
        FuzzAssert.True(AesOcb.Decrypt(key, nonce, associatedData, ciphertext, tagLength) is null, "A changed nonce is accepted");
        nonce[position % nonce.Length] ^= change;
        if (associatedData.Length > 0)
        {
            associatedData[position % associatedData.Length] ^= change;
            FuzzAssert.True(AesOcb.Decrypt(key, nonce, associatedData, ciphertext, tagLength) is null, "Changed associated data is accepted");
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetKeyEncodingsSeeds()
    {
        for (var i = 0; i < KeyAlgorithms.Length; i++)
        {
            var algorithm = KeyAlgorithms[i];
            var isPostQuantum = PostQuantumKeys.IsSupported(algorithm);
            var privateKey = SHA512.HashData([(byte)i]).AsSpan(0, isPostQuantum ? PostQuantumKeys.GetSeedLength(algorithm) : OkpKeys.GetKeyLength(algorithm)).ToArray();
            var publicKey = isPostQuantum ? PostQuantumKeys.GetPublicKey(algorithm, privateKey) : OkpKeys.GetPublicKey(algorithm, privateKey);
            var spki = EncodePublicKey(algorithm, isPostQuantum, publicKey);
            var pkcs8 = isPostQuantum ? PostQuantumKeys.EncodePrivateKeyInfo(algorithm, privateKey) : OkpKeys.EncodePrivateKeyInfo(algorithm, privateKey);
            var options = (byte)(i << 1);
            yield return (algorithm + "-spki", [options, .. spki]);
            yield return (algorithm + "-spki-zeros", [options, .. EncodePublicKey(algorithm, isPostQuantum, new byte[publicKey.Length])]);
            yield return (algorithm + "-spki-truncated", [options, .. spki.AsSpan(0, spki.Length - 1)]);
            yield return (algorithm + "-spki-with-another-algorithm", [(byte)((i + 1) % KeyAlgorithms.Length << 1), .. spki]);
            yield return (algorithm + "-pkcs8", [(byte)(options | 1), .. pkcs8]);
            yield return (algorithm + "-pkcs8-trailing-byte", [(byte)(options | 1), .. pkcs8, 0]);
        }

        // Ed25519: the version 1, with the attributes and the public key; and the neutral point, which has a small order
        var ed25519Key = SHA256.HashData([0]);
        byte[] members = [0x02, 0x01, 0x01, 0x30, 0x05, 0x06, 0x03, 0x2B, 0x65, 0x70, 0x04, 0x22, 0x04, 0x20, .. ed25519Key, 0xA0, 0x00, 0x81, 0x21, 0x00, .. Ed25519.GetPublicKey(ed25519Key)];
        yield return ("ed25519-pkcs8-public-key", [1, 0x30, (byte)members.Length, .. members]);
        yield return ("ed25519-spki-small-order", [0, .. OkpKeys.EncodeSubjectPublicKeyInfo("Ed25519", [1, .. new byte[31]])]);

        // The public keys of the unit tests: the vectors of RFC 8032 and RFC 7748, then points of small order or invalid
        (string Algorithm, string PublicKey)[] vectors =
        [
            ("Ed25519", "d75a980182b10ab7d54bfed3c964073a0ee172f3daa62325af021a68f707511a"),
            ("Ed25519", "ecffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f"),
            ("Ed25519", "eeffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f"),
            ("Ed448", "5fd7449b59b461fd2ce787ec616ad46a1da1342485a70e1f8a0ea75d80e96778edf124769b46c7061bd6783df1e50f6cd1fa1abeafe8256180"),
            ("Ed448", "010000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            ("Ed448", "fefffffffffffffffffffffffffffffffffffffffffffffffffffffffeffffffffffffffffffffffffffffffffffffffffffffffffffffff00"),
            ("Ed448", "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000080"),
            ("Ed448", "000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            ("Ed448", "00000000000000000000000000000000000000000000000000000000ffffffffffffffffffffffffffffffffffffffffffffffffffffffff00"),
            ("Ed448", "010000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000001"),
            ("X25519", "e6db6867583030db3594c1a424b15f7c726624ec26b3353b10a903a6d0ab1c4c"),
            ("X25519", "0000000000000000000000000000000000000000000000000000000000000000"),
            ("X25519", "0100000000000000000000000000000000000000000000000000000000000000"),
            ("X25519", "e0eb7a7c3b41b8ae1656e3faf19fc46ada098deb9c32b1fd866205165f49b800"),
            ("X25519", "ecffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f"),
            ("X25519", "edffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f"),
            ("X25519", "eeffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff7f"),
            ("X448", "06fce640fa3487bfda5f6cf2d5263f8aad88334cbd07437f020f08f9814dc031ddbdc38c19c6da2583fa5429db94ada18aa7a7fb4ef8a086"),
            ("X448", "0000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            ("X448", "0100000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000"),
            ("X448", "fefffffffffffffffffffffffffffffffffffffffffffffffffffffffeffffffffffffffffffffffffffffffffffffffffffffffffffffff"),
            ("X448", "fffffffffffffffffffffffffffffffffffffffffffffffffffffffffeffffffffffffffffffffffffffffffffffffffffffffffffffffff"),
            ("X448", "00000000000000000000000000000000000000000000000000000000ffffffffffffffffffffffffffffffffffffffffffffffffffffffff"),
        ];
        for (var i = 0; i < vectors.Length; i++)
        {
            var (algorithm, publicKey) = vectors[i];
            yield return (string.Create(CultureInfo.InvariantCulture, $"{algorithm}-vector-{i}"), [(byte)(Array.IndexOf(KeyAlgorithms, algorithm) << 1), .. OkpKeys.EncodeSubjectPublicKeyInfo(algorithm, Convert.FromHexString(publicKey))]);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPostQuantumSeeds()
    {
        for (byte operation = 0; operation < 5; operation++)
        {
            for (byte parameterSet = 0; parameterSet < 3; parameterSet++)
            {
                var name = operation.ToString(CultureInfo.InvariantCulture) + "-" + parameterSet.ToString(CultureInfo.InvariantCulture);
                yield return (name, [operation, parameterSet, 0]);
                yield return (name + "-first-byte", [operation, parameterSet, 1, 0, 0, 1]);
                yield return (name + "-coefficient", [operation, parameterSet, 2, 3, 0, 0xFF, 4, 0, 0x0F]);
                yield return (name + "-last-bytes", [operation, (byte)(0x40 | parameterSet), 3, 0, 0, 1, 1, 0, 1, 2, 0, 0x80]);
                yield return (name + "-other-value", [operation, (byte)(0x80 | parameterSet), 4, 40, 0, 2]);
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetAesOcbSeeds()
    {
        // The lengths of the sample results of RFC 7253 (appendix A), and the ones around the batches of the implementation
        foreach (var (associatedDataLength, plaintextLength) in new[] { (0, 0), (8, 8), (8, 0), (0, 8), (16, 16), (16, 0), (0, 16), (24, 24), (32, 32), (40, 40), (40, 0), (0, 40), (17, 1023), (0, 1024), (255, 1025) })
        {
            for (byte options = 0; options < 9; options += 4)
            {
                var data = Enumerable.Range(0, associatedDataLength + plaintextLength).Select(i => (byte)i).ToArray();
                yield return (string.Create(CultureInfo.InvariantCulture, $"{associatedDataLength}-{plaintextLength}-{options}"), [options, (byte)(11 + options), (byte)associatedDataLength, (byte)plaintextLength, 0, 1, .. data]);
            }
        }
    }
}
