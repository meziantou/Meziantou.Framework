using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using Meziantou.Framework.WebPlatform.Cryptography;

namespace Meziantou.Framework.WebPlatform.Tests.Cryptography;

// The RSA and NIST curve keys of the Web Cryptography API, checked against the base class library
public sealed class AsymmetricKeyTests
{
    private static readonly byte[] Message = "The quick brown fox jumps over the lazy dog"u8.ToArray();

    [Fact]
    public void Rsa_Pkcs1SignatureMatchesBaseClassLibrary()
    {
        using var rsa = RSA.Create(2048);
        var key = ImportRsa(rsa);

        // RSASSA-PKCS1-v1_5 is deterministic
        Assert.Equal(rsa.SignData(Message, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1), key.SignPkcs1("SHA-256", Message));
        var signature = key.SignPkcs1("SHA-384", Message);
        Assert.True(rsa.VerifyData(Message, signature, HashAlgorithmName.SHA384, RSASignaturePadding.Pkcs1));
        Assert.True(key.ToPublicKey().VerifyPkcs1("SHA-384", Message, signature));
        signature[10] ^= 1;
        Assert.False(key.ToPublicKey().VerifyPkcs1("SHA-384", Message, signature));
    }

    [Fact]
    public void Rsa_PssSignature()
    {
        using var rsa = RSA.Create(2048);
        var key = ImportRsa(rsa);

        // The base class library uses a salt of the length of the hash
        Assert.True(key.ToPublicKey().VerifyPss("SHA-256", Message, rsa.SignData(Message, HashAlgorithmName.SHA256, RSASignaturePadding.Pss), saltLength: 32));
        Assert.True(rsa.VerifyData(Message, key.SignPss("SHA-512", Message, 64), HashAlgorithmName.SHA512, RSASignaturePadding.Pss));

        // Other salt lengths
        foreach (var saltLength in (int[])[0, 20, 100])
        {
            var signature = key.SignPss("SHA-256", Message, saltLength);
            Assert.True(key.ToPublicKey().VerifyPss("SHA-256", Message, signature, saltLength));
            Assert.False(key.ToPublicKey().VerifyPss("SHA-256", Message, signature, saltLength + 1));
        }

        Assert.Throws<WebCryptoException>(() => key.SignPss("SHA-512", Message, 256));
    }

    [Theory]
    [InlineData("SHA-1")]
    [InlineData("SHA-512")]
    public void Rsa_PssSignature_SaltLengthsLongerThanTheKey(string hash)
    {
        using var rsa = RSA.Create(2048);
        var key = ImportRsa(rsa);
        var maxSaltLength = 256 - (hash == "SHA-1" ? 20 : 64) - 2;
        var signature = key.SignPss(hash, Message, maxSaltLength);
        Assert.True(key.VerifyPss(hash, Message, signature, maxSaltLength));

        // The sum of the lengths of the hash and of the longest salts exceeds an Int32
        foreach (var saltLength in (int[])[maxSaltLength + 1, 100_000, int.MaxValue - 66, int.MaxValue - 65, int.MaxValue - 21, int.MaxValue])
        {
            Assert.Equal("OperationError", Assert.Throws<WebCryptoException>(() => key.SignPss(hash, Message, saltLength)).Name);
            Assert.False(key.VerifyPss(hash, Message, signature, saltLength));
        }
    }

    [Fact]
    public void Rsa_Oaep()
    {
        using var rsa = RSA.Create(2048);
        var key = ImportRsa(rsa);
        Assert.Equal(Message, key.DecryptOaep("SHA-256", [], rsa.Encrypt(Message, RSAEncryptionPadding.OaepSHA256)));
        Assert.Equal(Message, rsa.Decrypt(key.ToPublicKey().EncryptOaep("SHA-1", [], Message), RSAEncryptionPadding.OaepSHA1));

        // A label (not supported by the base class library)
        var ciphertext = key.ToPublicKey().EncryptOaep("SHA-384", [1, 2, 3], Message);
        Assert.Equal(Message, key.DecryptOaep("SHA-384", [1, 2, 3], ciphertext));
        Assert.Throws<WebCryptoException>(() => key.DecryptOaep("SHA-384", [1, 2], ciphertext));

        // The longest message is k - 2 * hLen - 2 bytes
        Assert.Throws<WebCryptoException>(() => key.ToPublicKey().EncryptOaep("SHA-256", [], new byte[256 - 64 - 1]));
    }

    [Fact]
    public void Rsa_Oaep_FindsTheSeparatorAndChecksThePadding()
    {
        using var rsa = RSA.Create(1024);
        var key = ImportRsa(rsa);

        // The messages of every length, whose separator is at every position of the padding
        for (var length = 0; length <= 128 - 66; length++)
        {
            var message = RandomNumberGenerator.GetBytes(length);
            Assert.Equal(message, key.DecryptOaep("SHA-256", [], rsa.Encrypt(message, RSAEncryptionPadding.OaepSHA256)));
        }

        // DB = lHash || PS || 0x01 || M, with a byte of PS that is not zero, or without 0x01
        Assert.Equal("OperationError", Assert.Throws<WebCryptoException>(() => key.DecryptOaep("SHA-256", [], EncryptOaepDataBlock(key, [2, 0, 1, 42]))).Name);
        Assert.Equal("OperationError", Assert.Throws<WebCryptoException>(() => key.DecryptOaep("SHA-256", [], EncryptOaepDataBlock(key, [0]))).Name);
        Assert.Equal([42], key.DecryptOaep("SHA-256", [], EncryptOaepDataBlock(key, [1, 42])));
        Assert.Equal([0, 1], key.DecryptOaep("SHA-256", [], EncryptOaepDataBlock(key, [1, 0, 1])));

        // EM = 0x00 || maskedSeed || maskedDB (RFC 8017 section 7.1.1), with MGF1 and SHA-256, where DB = lHash || zeros || end
        static byte[] EncryptOaepDataBlock(RsaKey key, byte[] end)
        {
            var db = new byte[128 - 32 - 1];
            SHA256.HashData([]).CopyTo(db, 0);
            end.CopyTo(db, db.Length - end.Length);

            var seed = RandomNumberGenerator.GetBytes(32);
            Xor(db, Mgf1(seed, db.Length));
            Xor(seed, Mgf1(db, 32));
            byte[] encoded = [0, .. seed, .. db];
            return RsaKey.I2Osp(BigInteger.ModPow(RsaKey.Os2Ip(encoded), key.E, key.N), 128);
        }

        static byte[] Mgf1(byte[] seed, int length)
        {
            var mask = new List<byte>();
            for (var counter = 0; mask.Count < length; counter++)
            {
                mask.AddRange(SHA256.HashData([.. seed, (byte)(counter >> 24), (byte)(counter >> 16), (byte)(counter >> 8), (byte)counter]));
            }

            return [.. mask.Take(length)];
        }

        static void Xor(byte[] target, byte[] mask)
        {
            for (var i = 0; i < target.Length; i++)
            {
                target[i] ^= mask[i];
            }
        }
    }

    [Fact]
    public void Rsa_GenerateWithAnyPublicExponent()
    {
        var key = RsaKey.Generate(512, 3, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken);
        Assert.Equal(512, key.Length);
        Assert.Equal(3, key.E);
        var signature = key.SignPkcs1("SHA-256", Message);
        Assert.True(key.ToPublicKey().VerifyPkcs1("SHA-256", Message, signature));

        Assert.Throws<WebCryptoException>(() => RsaKey.Generate(1024, 65536, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken));
        Assert.Throws<WebCryptoException>(() => RsaKey.Generate(1024, 1, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Rsa_GenerateWithAnyPublicExponent_IsCanceled()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromMilliseconds(50));
        var generation = Task.Run(() => RsaKey.Generate(16384, 3, new NativeRsaKeyGenerator(), cancellation.Token), TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => generation.WaitAsync(TimeSpan.FromMinutes(2), TestContext.Current.CancellationToken));
    }

    // The public keys of the 50 private keys derived from "<curve> <index>", computed with OpenSSL (Node.js, createECDH)
    [Theory]
    [InlineData("P-256", "2875e60d765fbe3195b2882dea95ccbf4da556be2f72c4421bb45d5d3ea8530b")]
    [InlineData("P-384", "ece0e41877e5ecbf9482eda5bf0e5e7c6bd6e57e41400d814d61ec62ce77bf5d")]
    [InlineData("P-521", "ce2f58f08d5af338ca518aa3ccab2b431921a41ff61954a868e4563442a6b5a3")]
    public void Ec_PublicPointsMatchOpenSsl(string name, string expectedHash)
    {
        var curve = EcCurve.FromName(name)!;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var i = 0; i < 50; i++)
        {
            var source = SHA512.HashData(System.Text.Encoding.UTF8.GetBytes($"{name} {i}"));
            var d = new byte[curve.OrderLength];
            var length = Math.Min(source.Length, d.Length - 1);
            source.AsSpan(0, length).CopyTo(d.AsSpan(d.Length - length));
            var key = EcKey.CreatePrivate(curve, d, x: null, y: null);
            hash.AppendData(key.EncodePublicPoint());

            // Without the blinding
            var (x, y) = curve.MultiplyGenerator(d);
            Assert.Equal(key.X, RsaKey.I2Osp(x, curve.FieldLength));
            Assert.Equal(key.Y, RsaKey.I2Osp(y, curve.FieldLength));
        }

        Assert.Equal(expectedHash, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    [Theory]
    [InlineData("P-256")]
    [InlineData("P-384")]
    [InlineData("P-521")]
    public void Ec_GeneratorMultiplication_ExceptionalCases(string name)
    {
        var curve = EcCurve.FromName(name)!;
        var multiplier = new EcGeneratorMultiplier(curve.P, curve.B, curve.G);
        (BigInteger X, BigInteger Y)? Multiply(BigInteger scalar, (BigInteger X, BigInteger Y)? addend = null) => multiplier.Multiply(RsaKey.I2Osp(scalar, curve.OrderLength), addend);

        var g = curve.G;
        var minusG = (g.X, curve.P - g.Y);
        Assert.Equal(g, Multiply(1));
        Assert.Equal(minusG, Multiply(curve.N - 1));
        Assert.Null(Multiply(0));
        Assert.Null(Multiply(curve.N));

        // An addition whose operands are equal, opposite, or the point at infinity
        var two = Multiply(2)!.Value;
        Assert.True(curve.IsOnCurve(two));
        Assert.Equal(two, Multiply(1, g));
        Assert.Null(Multiply(1, minusG));
        Assert.Equal(g, Multiply(0, g));
        Assert.Equal(g, Multiply(2, minusG));
        Assert.Equal(Multiply(16), Multiply(15, g));
        Assert.Equal(Multiply(17), Multiply(16, g));
        Assert.Throws<CryptographicException>(() => curve.MultiplyGenerator(new byte[curve.OrderLength]));
    }

    [Fact]
    public void Rsa_GenerateChecksTheModulusLengthFirst()
    {
        // 2^modulusLength is not computed for an unsupported length
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal("OperationError", Assert.Throws<WebCryptoException>(() => RsaKey.Generate(int.MaxValue, 65537, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken)).Name);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1024 * 1024);
    }

    [Fact]
    public void Rsa_KeysLongerThanTheBrowserLimitsAreNotSupported()
    {
        // A modulus of 16392 bits, and a public exponent of 65 bits
        var longModulus = (BigInteger.One << 16391) + 1;
        Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => RsaKey.Create(longModulus, 65537, d: null, p: null, q: null, dp: null, dq: null, qi: null)).Name);

        using var rsa = RSA.Create(1024);
        var n = RsaKey.Os2Ip(rsa.ExportParameters(includePrivateParameters: false).Modulus!);
        Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => RsaKey.Create(n, (BigInteger.One << 64) + 1, d: null, p: null, q: null, dp: null, dq: null, qi: null)).Name);
        Assert.Equal(1024, RsaKey.Create(n, ulong.MaxValue, d: null, p: null, q: null, dp: null, dq: null, qi: null).Length);

        // The generation rejects the public exponents that Create rejects, and the generated keys can be created again
        Assert.Equal("OperationError", Assert.Throws<WebCryptoException>(() => RsaKey.Generate(512, (BigInteger.One << 64) + 1, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken)).Name);
        var generated = RsaKey.Generate(512, ulong.MaxValue, new NativeRsaKeyGenerator(), TestContext.Current.CancellationToken);
        Assert.Equal(512, RsaKey.Create(generated.N, generated.E, generated.D, generated.P, generated.Q, generated.DP, generated.DQ, generated.QI).Length);
    }

    [Fact]
    public void Rsa_PrimesThatAreNotShorterThanTheModulusAreNotMultiplied()
    {
        using var rsa = RSA.Create(1024);
        var key = ImportRsa(rsa);

        // Numbers of 512 KB: their product has 1 MB
        var large = (BigInteger.One << (512 * 1024 * 8)) + 1;
        (BigInteger P, BigInteger Q)[] primes = [(large, large), (large, key.Q!.Value), (key.P!.Value, large), (key.N, key.Q!.Value), (key.P!.Value, key.N)];
        foreach (var (p, q) in primes)
        {
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var exception = Assert.Throws<WebCryptoException>(() => RsaKey.Create(key.N, key.E, key.D, p, q, key.DP, key.DQ, key.QI));
            Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 256 * 1024);
            Assert.Equal("DataError", exception.Name);

            // The same key in the RSAPrivateKey structure of PKCS #8, and with the bytes of a JSON Web Key
            var writer = new AsnWriter(AsnEncodingRules.DER);
            using (writer.PushSequence())
            {
                writer.WriteInteger(0);
                foreach (var value in new[] { key.N, key.E, key.D!.Value, p, q, key.DP!.Value, key.DQ!.Value, key.QI!.Value })
                {
                    writer.WriteInteger(value);
                }
            }

            Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => RsaKey.ParseRsaPrivateKey(writer.Encode())).Name);
            Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => RsaKey.Create(
                RsaKey.ToMinimalBytes(key.N), RsaKey.ToMinimalBytes(key.E), RsaKey.ToMinimalBytes(key.D!.Value), RsaKey.ToMinimalBytes(p), RsaKey.ToMinimalBytes(q),
                RsaKey.ToMinimalBytes(key.DP!.Value), RsaKey.ToMinimalBytes(key.DQ!.Value), RsaKey.ToMinimalBytes(key.QI!.Value))).Name);
        }
    }

    [Fact]
    public void Rsa_KeyStructures()
    {
        using var rsa = RSA.Create(1024);
        var key = ImportRsa(rsa);
        Assert.Equal(rsa.ExportRSAPrivateKey(), key.EncodeRsaPrivateKey());
        Assert.Equal(rsa.ExportRSAPublicKey(), key.EncodeRsaPublicKey());
        Assert.Equal(key.N, RsaKey.ParseRsaPrivateKey(rsa.ExportRSAPrivateKey()).N);
        Assert.Equal(key.E, RsaKey.ParseRsaPublicKey(rsa.ExportRSAPublicKey()).E);

        // Inconsistent components and trailing data are DataErrors
        var parameters = rsa.ExportParameters(includePrivateParameters: true);
        parameters.DP![0] ^= 1;
        var exception = Assert.Throws<WebCryptoException>(() => RsaKey.Create(parameters.Modulus!, parameters.Exponent!, parameters.D, parameters.P, parameters.Q, parameters.DP, parameters.DQ, parameters.InverseQ));
        Assert.Equal("DataError", exception.Name);
        Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => RsaKey.ParseRsaPublicKey([.. rsa.ExportRSAPublicKey(), 0])).Name);
    }

    [Theory]
    [InlineData("P-256")]
    [InlineData("P-384")]
    [InlineData("P-521")]
    public void Ec_PublicKeyDerivationMatchesBaseClassLibrary(string curveName)
    {
        var curve = EcCurve.FromName(curveName)!;
        var key = EcKey.Generate(curve);
        var derived = EcKey.CreatePrivate(curve, key.D!, x: null, y: null);
        Assert.Equal(key.X, derived.X);
        Assert.Equal(key.Y, derived.Y);

        // The extreme scalars 1 and n - 1 (the derivation blinds the scalar): G and -G
        var one = EcKey.CreatePrivate(curve, RsaKey.I2Osp(BigInteger.One, curve.OrderLength), x: null, y: null);
        Assert.Equal(curve.G.X, new BigInteger(one.X, isUnsigned: true, isBigEndian: true));
        var minusOne = EcKey.CreatePrivate(curve, RsaKey.I2Osp(curve.N - 1, curve.OrderLength), x: null, y: null);
        Assert.Equal(curve.P - curve.G.Y, new BigInteger(minusOne.Y, isUnsigned: true, isBigEndian: true));

        // The compressed form decodes to the same point
        var compressed = new byte[1 + curve.FieldLength];
        compressed[0] = (byte)(2 + (key.Y[^1] & 1));
        key.X.CopyTo(compressed, 1);
        var decompressed = EcKey.DecodePublicPoint(curve, compressed);
        Assert.Equal(key.Y, decompressed.Y);

        // A point that is not on the curve
        var invalid = key.EncodePublicPoint();
        invalid[^1] ^= 1;
        Assert.Equal("DataError", Assert.Throws<WebCryptoException>(() => EcKey.DecodePublicPoint(curve, invalid)).Name);
    }

    [Theory]
    [InlineData("P-256")]
    [InlineData("P-384")]
    [InlineData("P-521")]
    public void Ec_BlindedGeneratorMultiplication(string curveName)
    {
        var curve = EcCurve.FromName(curveName)!;

        // The blinding scalar is random: several keys exercise several blinded scalars
        for (var i = 0; i < 4; i++)
        {
            var key = EcKey.Generate(curve);
            var point = curve.MultiplyGeneratorBlinded(key.D!);
            Assert.Equal(new BigInteger(key.X, isUnsigned: true, isBigEndian: true), point.X);
            Assert.Equal(new BigInteger(key.Y, isUnsigned: true, isBigEndian: true), point.Y);
        }

        // The extreme scalars 1 and n - 1: G and -G
        Assert.Equal(curve.G, curve.MultiplyGeneratorBlinded(RsaKey.I2Osp(BigInteger.One, curve.OrderLength)));
        Assert.Equal((curve.G.X, curve.P - curve.G.Y), curve.MultiplyGeneratorBlinded(RsaKey.I2Osp(curve.N - 1, curve.OrderLength)));
    }

    [Fact]
    public void Ec_SignatureAndKeyAgreement()
    {
        var key = EcKey.Generate(EcCurve.P256);
        var signature = key.Sign("SHA-256", Message);
        Assert.Equal(64, signature.Length);
        Assert.True(key.ToPublicKey().Verify("SHA-256", Message, signature));
        Assert.False(key.ToPublicKey().Verify("SHA-256", Message, signature.AsSpan(1).ToArray()));

        var other = EcKey.Generate(EcCurve.P256);
        Assert.Equal(key.DeriveSharedSecret(other.ToPublicKey()), other.DeriveSharedSecret(key.ToPublicKey()));
    }

    [Fact]
    public void Ec_KeyStructuresRoundTrip()
    {
        var key = EcKey.Generate(EcCurve.P384);
        var spki = KeyEncodings.ParseSubjectPublicKeyInfo(key.ToPublicKey().EncodeSubjectPublicKeyInfo());
        Assert.Equal(key.X, EcKey.ParseSubjectPublicKeyInfo(spki)!.X);

        var pkcs8 = key.EncodePrivateKeyInfo();
        Assert.Equal(key.D, EcKey.ParsePrivateKeyInfo(KeyEncodings.ParsePrivateKeyInfo(pkcs8))!.D);

        // The base class library reads the structure
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportPkcs8PrivateKey(pkcs8, out var bytesRead);
        Assert.Equal(pkcs8.Length, bytesRead);
        Assert.Equal(key.X, ecdsa.ExportParameters(includePrivateParameters: false).Q.X);
    }

    private static RsaKey ImportRsa(RSA rsa)
    {
        var p = rsa.ExportParameters(includePrivateParameters: true);
        var key = RsaKey.Create(p.Modulus!, p.Exponent!, p.D, p.P, p.Q, p.DP, p.DQ, p.InverseQ);
        Assert.Equal(new BigInteger(p.Modulus, isUnsigned: true, isBigEndian: true), key.N);
        return key;
    }
}
