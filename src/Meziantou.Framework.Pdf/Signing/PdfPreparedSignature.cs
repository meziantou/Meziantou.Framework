using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A signature whose file is ready and whose signature value is not computed yet: the first step of a signature in two
/// steps (<see cref="PdfSigner.PrepareSignature"/>, then <see cref="PdfSigner.CompleteSignatureAsync"/>), for a key that
/// signs later or elsewhere, such as a remote signing service that asks the signer for an approval.
/// </summary>
/// <remarks>
/// <see cref="Export"/> gives the state of the signature, which <see cref="Import"/> reads back, possibly in another
/// process: the file with the space reserved for the signature, the certificates, the algorithms and the time stamp
/// authorities. The client of the time stamp requests is not part of the state.
/// </remarks>
public sealed class PdfPreparedSignature
{
    private const int StateVersion = 1;

    private readonly List<byte[]> _certificates;

    internal PdfPreparedSignature(byte[] file, int contentsStart, int reservedSize, X509Certificate2 certificate, List<byte[]> certificates, HashAlgorithmName hashAlgorithm, PdfSignatureAlgorithm signatureAlgorithm, List<Uri> timestampAuthorities, bool continueWithoutTimestamp, HttpClient? httpClient)
    {
        File = file;
        _certificates = certificates;
        ContentsStart = contentsStart;
        ReservedSize = reservedSize;
        TimestampAuthorities = timestampAuthorities;
        ContinueWithoutTimestamp = continueWithoutTimestamp;
        HttpClient = httpClient;

        // The digest of the file but the hexadecimal string of /Contents (ISO 32000-2, 12.8.1), and the signed attributes that carry it
        var contentsEnd = contentsStart + (2 * reservedSize) + 2;
        var digest = CmsSignature.Hash(hashAlgorithm, file.AsSpan(0, contentsStart), file.AsSpan(contentsEnd));
        SignedAttributes = CmsSignature.EncodeSignedAttributes(digest, certificate);
        Request = new PdfSignatureRequest(certificate, SignedAttributes, hashAlgorithm, signatureAlgorithm);
    }

    /// <summary>Gets the data to sign, its digest and the algorithms of the signature value.</summary>
    public PdfSignatureRequest Request { get; }

    /// <summary>Gets the time stamp authorities, in the order they are asked when the signature is completed.</summary>
    public IReadOnlyList<Uri> TimestampAuthorities { get; }

    /// <summary>Gets a value indicating whether the signature is completed without time stamp when no time stamp authority gives one.</summary>
    public bool ContinueWithoutTimestamp { get; }

    internal int ContentsStart { get; }

    internal int ReservedSize { get; }

    internal byte[] SignedAttributes { get; }

    internal HttpClient? HttpClient { get; }

    internal IEnumerable<byte[]> Certificates => _certificates;

    /// <summary>Gets the file with the space reserved for the signature. Only the owner of the prepared signature can write to it.</summary>
    internal byte[] File { get; }

    /// <summary>A copy of the file, for each completion: a prepared signature can be completed again.</summary>
    internal byte[] CopyFile() => (byte[])File.Clone();

    /// <summary>Gets the state of the signature, to complete it later or in another process with <see cref="Import"/>.</summary>
    /// <returns>The state: a DER encoded structure that holds the file.</returns>
    public byte[] Export()
    {
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            writer.WriteInteger(StateVersion);
            writer.WriteOctetString(File);
            writer.WriteInteger(ContentsStart);
            writer.WriteInteger(ReservedSize);
            writer.WriteObjectIdentifier(CmsSignature.GetOid(Request.HashAlgorithm).Value!);
            writer.WriteEnumeratedValue(Request.SignatureAlgorithm);
            using (writer.PushSequence())
            {
                writer.WriteEncodedValue(Request.Certificate.RawData);
                foreach (var certificate in _certificates)
                {
                    writer.WriteEncodedValue(certificate);
                }
            }

            using (writer.PushSequence())
            {
                foreach (var authority in TimestampAuthorities)
                {
                    writer.WriteCharacterString(UniversalTagNumber.UTF8String, authority.OriginalString);
                }
            }

            writer.WriteBoolean(ContinueWithoutTimestamp);
        }

        return writer.Encode();
    }

    /// <summary>Reads the state of a prepared signature that <see cref="Export"/> gave.</summary>
    /// <param name="state">The state.</param>
    /// <returns>The prepared signature.</returns>
    /// <exception cref="ArgumentException">The data is not the state of a prepared signature.</exception>
    public static PdfPreparedSignature Import(ReadOnlySpan<byte> state)
    {
        try
        {
            var outer = new AsnReader(state.ToArray(), AsnEncodingRules.DER);
            var reader = outer.ReadSequence();
            outer.ThrowIfNotEmpty();
            if (!reader.TryReadInt32(out var version) || version != StateVersion)
                throw InvalidState("its version is not supported");

            var file = reader.ReadOctetString();
            if (!reader.TryReadInt32(out var contentsStart) || !reader.TryReadInt32(out var reservedSize))
                throw InvalidState("the position of the signature is not valid");

            var hashAlgorithm = X509Signature.GetHashAlgorithm(reader.ReadObjectIdentifier());
            if (hashAlgorithm is not { } hash || hash == HashAlgorithmName.SHA1)
                throw InvalidState("the digest algorithm is not supported");

            var signatureAlgorithm = reader.ReadEnumeratedValue<PdfSignatureAlgorithm>();
            if (!Enum.IsDefined(signatureAlgorithm))
                throw InvalidState("the signature algorithm is not supported");

            var certificates = new List<byte[]>();
            var certificateReader = reader.ReadSequence();
            while (certificateReader.HasData)
            {
                certificates.Add(certificateReader.ReadEncodedValue().ToArray());
            }

            var authorities = new List<Uri>();
            var authorityReader = reader.ReadSequence();
            while (authorityReader.HasData)
            {
                if (!Uri.TryCreate(authorityReader.ReadCharacterString(UniversalTagNumber.UTF8String), UriKind.Absolute, out var authority))
                    throw InvalidState("a time stamp authority is not an absolute URL");

                authorities.Add(authority);
            }

            var continueWithoutTimestamp = reader.ReadBoolean();
            reader.ThrowIfNotEmpty();

            // The placeholder of /Contents: the hexadecimal string of the reserved bytes, zeros until the signature is written
            if (reservedSize <= 0 || contentsStart < 0 || reservedSize > (file.Length - 2) / 2 || contentsStart > file.Length - (2 * reservedSize) - 2)
                throw InvalidState("the signature is outside the file");

            var placeholder = file.AsSpan(contentsStart, (2 * reservedSize) + 2);
            if (placeholder[0] != '<' || placeholder[^1] != '>' || placeholder[1..^1].ContainsAnyExcept((byte)'0'))
                throw InvalidState("the file has no placeholder of the signature at its position");

            if (certificates.Count == 0)
                throw InvalidState("it has no certificate");

            var certificate = X509CertificateLoader.LoadCertificate(certificates[0]);
            var padding = signatureAlgorithm switch
            {
                PdfSignatureAlgorithm.RsaPkcs1 => RSASignaturePadding.Pkcs1,
                PdfSignatureAlgorithm.RsaPss => RSASignaturePadding.Pss,
                _ => null,
            };
            if (CmsSignature.GetSignatureAlgorithm(certificate, padding, nameof(state)) != signatureAlgorithm)
                throw InvalidState("the signature algorithm is not that of the key of the certificate");

            return new PdfPreparedSignature(file, contentsStart, reservedSize, certificate, certificates[1..], hash, signatureAlgorithm, authorities, continueWithoutTimestamp, httpClient: null);
        }
        catch (InvalidDataException ex)
        {
            throw new ArgumentException($"The data is not the state of a prepared signature: {ex.Message}", nameof(state), ex);
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            throw new ArgumentException("The data is not the state of a prepared signature", nameof(state), ex);
        }

        static InvalidDataException InvalidState(string reason) => new(reason);
    }
}
