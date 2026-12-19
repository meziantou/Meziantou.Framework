using System.Security.Cryptography;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// The authorization of the use of the key of a credential for one hash, which <see cref="PdfCscSigner"/> asks the
/// application for: the credential, the hash to sign, and the authorization factors the service expects.
/// </summary>
public sealed class PdfCscAuthorizationRequest
{
    internal PdfCscAuthorizationRequest(string credentialId, ReadOnlyMemory<byte> hash, HashAlgorithmName hashAlgorithm, string? mode, string? expression, IReadOnlyList<PdfCscAuthorizationObject> objects)
    {
        CredentialId = credentialId;
        Hash = hash;
        HashAlgorithm = hashAlgorithm;
        Mode = mode;
        Expression = expression;
        Objects = objects;
    }

    /// <summary>Gets the identifier of the credential.</summary>
    public string CredentialId { get; }

    /// <summary>Gets the hash to sign.</summary>
    public ReadOnlyMemory<byte> Hash { get; }

    /// <summary>Gets the algorithm of <see cref="Hash"/>.</summary>
    public HashAlgorithmName HashAlgorithm { get; }

    /// <summary>Gets the authorization mode of the credential: <c>implicit</c>, <c>explicit</c> or <c>oauth2code</c>, or <see langword="null"/> when the service does not tell.</summary>
    public string? Mode { get; }

    /// <summary>Gets the expression that combines the authorization factors, such as <c>PIN AND OTP</c>, or <see langword="null"/>.</summary>
    public string? Expression { get; }

    /// <summary>Gets the authorization factors the service expects, such as a PIN and a one-time password.</summary>
    public IReadOnlyList<PdfCscAuthorizationObject> Objects { get; }
}
