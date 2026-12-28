using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using Meziantou.Framework.Pdf.Signing;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// The signature algorithms that ETSI TS 119 612 (B.1.2) allows and that <see cref="SignedXml"/> has no description of:
/// ECDSA (RFC 9231, 2.3.6) and RSASSA-PSS without parameters (RFC 9231, 2.3.10), with SHA-2.
/// </summary>
internal sealed record TrustedListSignatureAlgorithm(HashAlgorithmName HashAlgorithm, bool IsEcdsa)
{
    public static TrustedListSignatureAlgorithm? Get(string? uri) => uri switch
    {
        "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha256" => new(HashAlgorithmName.SHA256, IsEcdsa: true),
        "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha384" => new(HashAlgorithmName.SHA384, IsEcdsa: true),
        "http://www.w3.org/2001/04/xmldsig-more#ecdsa-sha512" => new(HashAlgorithmName.SHA512, IsEcdsa: true),
        "http://www.w3.org/2007/05/xmldsig-more#sha256-rsa-MGF1" => new(HashAlgorithmName.SHA256, IsEcdsa: false),
        "http://www.w3.org/2007/05/xmldsig-more#sha384-rsa-MGF1" => new(HashAlgorithmName.SHA384, IsEcdsa: false),
        "http://www.w3.org/2007/05/xmldsig-more#sha512-rsa-MGF1" => new(HashAlgorithmName.SHA512, IsEcdsa: false),
        _ => null,
    };

    /// <summary>Whether <see cref="SignedXml"/> checks an algorithm itself: the RSA PKCS #1 v1.5 and DSA algorithms.</summary>
    public static bool IsSupportedBySignedXml(string? uri) => uri is SignedXml.XmlDsigRSASHA1Url or SignedXml.XmlDsigRSASHA256Url or SignedXml.XmlDsigRSASHA384Url or SignedXml.XmlDsigRSASHA512Url or SignedXml.XmlDsigDSAUrl;

    /// <summary>Checks the signature and the references of a list with the key of a certificate.</summary>
    /// <exception cref="CryptographicException">The signature is malformed.</exception>
    public bool Verify(SignedXml signedXml, X509Certificate2 certificate)
    {
        // The length of the value is a parameter of HMAC only
        if (signedXml.SignedInfo?.SignatureLength is not null || signedXml.SignatureValue is not { Length: > 0 } signature)
            return false;

        using AsymmetricAlgorithm? key = IsEcdsa ? X509Signature.OpenECDsaPublicKey(certificate) : X509Signature.OpenRSAPublicKey(certificate);
        if (key is null)
            return false;

        using var verifier = new SignatureVerifier(this, key, signature);
        return signedXml.CheckSignature(verifier) && verifier.IsVerified;
    }

    private bool VerifyHash(AsymmetricAlgorithm key, byte[] hash, byte[] signature) => key switch
    {
        // The value is the concatenation of r and s (IEEE P1363)
        ECDsa ecdsa => ecdsa.VerifyHash(hash, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation),
        RSA rsa => rsa.VerifyHash(hash, signature, HashAlgorithm, RSASignaturePadding.Pss),
        _ => false,
    };

    /// <summary>
    /// Checks a public key signature as <see cref="SignedXml"/> checks a keyed hash: it receives the canonical signed
    /// information, and its hash is the value of the signature when this value is valid. <see cref="SignedXml"/> compares
    /// them, then checks the digests of the references. The other way to add an algorithm to <see cref="SignedXml"/>,
    /// <see cref="CryptoConfig"/>, would change the algorithms of the whole process.
    /// </summary>
    private sealed class SignatureVerifier : KeyedHashAlgorithm
    {
        private readonly TrustedListSignatureAlgorithm _algorithm;
        private readonly AsymmetricAlgorithm _key;
        private readonly byte[] _signature;
        private readonly IncrementalHash _hash;

        public SignatureVerifier(TrustedListSignatureAlgorithm algorithm, AsymmetricAlgorithm key, byte[] signature)
        {
            _algorithm = algorithm;
            _key = key;
            _signature = signature;
            _hash = IncrementalHash.CreateHash(algorithm.HashAlgorithm);
            HashSizeValue = signature.Length * 8;
        }

        public bool IsVerified { get; private set; }

        public override void Initialize() => _hash.GetHashAndReset();

        protected override void HashCore(byte[] array, int ibStart, int cbSize) => _hash.AppendData(array, ibStart, cbSize);

        protected override byte[] HashFinal()
        {
            IsVerified = _algorithm.VerifyHash(_key, _hash.GetHashAndReset(), _signature);

            // Every byte is different when the signature is not valid
            return IsVerified ? [.. _signature] : [.. _signature.Select(item => (byte)~item)];
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hash.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
