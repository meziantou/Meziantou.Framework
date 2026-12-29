using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The digests that identify the issuer of a certificate in the OCSP responses (RFC 6960, 4.1.1), computed once for each
/// algorithm: a response can have many single responses for the same certificate.
/// </summary>
/// <param name="name">The encoded name of the issuer.</param>
/// <param name="key">The public key of the issuer; empty when only its name is compared.</param>
internal sealed class IssuerDigests(byte[] name, byte[] key)
{
    private readonly Dictionary<string, (byte[]? Name, byte[]? Key)> _digests = new(StringComparer.Ordinal);

    public static IssuerDigests Create(X509Certificate2 issuer) => new(issuer.SubjectName.RawData, issuer.PublicKey.EncodedKeyValue.RawData);

    /// <summary>Whether a digest is the one of the name of the issuer.</summary>
    public bool IsName(string algorithm, ReadOnlySpan<byte> digest) => Get(algorithm).Name is { } value && value.AsSpan().SequenceEqual(digest);

    /// <summary>Whether a digest is the one of the public key of the issuer.</summary>
    public bool IsKey(string algorithm, ReadOnlySpan<byte> digest) => Get(algorithm).Key is { } value && value.AsSpan().SequenceEqual(digest);

    private (byte[]? Name, byte[]? Key) Get(string algorithm)
    {
        if (!_digests.TryGetValue(algorithm, out var result))
        {
            result = (RevocationReader.Hash(algorithm, name), RevocationReader.Hash(algorithm, key));
            _digests.Add(algorithm, result);
        }

        return result;
    }
}
