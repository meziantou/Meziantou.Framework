using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// A certificate revocation list (RFC 5280, 5.1), as read from a document: the issuer, the times, the revoked
/// certificates, the certificates it is about, and what its signature covers.
/// </summary>
internal sealed class CertificateRevocationListData
{
    private const string BasicConstraintsOid = "2.5.29.19";
    private const string CrlNumberOid = "2.5.29.20";
    private const string ReasonCodeOid = "2.5.29.21";
    private const string InvalidityDateOid = "2.5.29.24";
    private const string DeltaCrlIndicatorOid = "2.5.29.27";
    private const string IssuingDistributionPointOid = "2.5.29.28";
    private const string CertificateIssuerOid = "2.5.29.29";
    private const string CrlDistributionPointsOid = "2.5.29.31";
    private const string AuthorityKeyIdentifierOid = "2.5.29.35";
    private const string ExpiredCertificatesOnCrlOid = "2.5.29.60";

    // CRLReason removeFromCRL (RFC 5280, 5.3.1): the entry of a delta list takes a certificate out of the base list
    private const int RemoveFromCrlReason = 8;

    private static readonly Asn1Tag ContextTag0 = new(TagClass.ContextSpecific, 0, isConstructed: true);
    private static readonly Asn1Tag ContextTag1 = new(TagClass.ContextSpecific, 1);
    private static readonly Asn1Tag ContextTag2 = new(TagClass.ContextSpecific, 2);
    private static readonly Asn1Tag DirectoryNameTag = new(TagClass.ContextSpecific, 4, isConstructed: true);

    // The names of the distribution point of the list, as encoded GeneralName values; null when the list has none
    private List<byte[]>? _distributionPointNames;
    private bool _onlyContainsUserCertificates;
    private bool _onlyContainsAuthorityCertificates;
    private byte[]? _digest;

    private CertificateRevocationListData()
    {
    }

    public byte[] Issuer { get; private set; } = [];

    public DateTimeOffset ThisUpdate { get; private set; }

    public DateTimeOffset? NextUpdate { get; private set; }

    /// <summary>Gets the revoked certificates of the issuer of the list.</summary>
    public List<(byte[] SerialNumber, DateTimeOffset RevocationDate)> RevokedCertificates { get; } = [];

    /// <summary>
    /// Gets a value indicating whether the absence of a certificate of the scope of the list means that it is not revoked:
    /// <see langword="false"/> for a delta list, an indirect list, a list of some revocation reasons only, and a list with a
    /// critical extension that is not known (RFC 5280, 5.2).
    /// </summary>
    public bool IsComplete { get; private set; } = true;

    /// <summary>Gets the date since which the certificates that expired are kept in the list (<c>expiredCertsOnCRL</c>, ITU-T X.509); <see langword="null"/> when they can be removed from it.</summary>
    public DateTimeOffset? ExpiredCertificatesSince { get; private set; }

    public ReadOnlyMemory<byte> SignedData { get; private set; }

    public string SignatureAlgorithm { get; private set; } = "";

    public ReadOnlyMemory<byte>? SignatureParameters { get; private set; }

    public byte[] Signature { get; private set; } = [];

    /// <summary>
    /// The status of a certificate of the issuer at a time: revoked at or before it; good when the list is about the
    /// certificate, and revokes it later or covers the time (it was issued after it, or its next update is after it)
    /// without the certificate; unknown otherwise. An entry of the list counts whatever the certificates the list is about.
    /// </summary>
    /// <param name="certificate">The certificate.</param>
    /// <param name="time">The time of the status.</param>
    /// <param name="now">The current time.</param>
    public PdfRevocationStatus GetStatus(X509Certificate2 certificate, DateTimeOffset time, DateTimeOffset now)
    {
        var status = GetStatus(certificate.SerialNumberBytes.Span, time);
        return status == PdfRevocationStatus.Good && (RevocationReader.IsInFuture(ThisUpdate, now) || !IsAbout(certificate) || CanHaveRemoved(certificate)) ? PdfRevocationStatus.Unknown : status;
    }

    /// <summary>
    /// Whether the list says that a certificate of its issuer is not revoked when it does not have it (RFC 5280, 6.3.3 (b)):
    /// it is complete, it is about the certificates of this kind, and its distribution point is one of the certificate.
    /// </summary>
    public bool IsAbout(X509Certificate2 certificate)
    {
        if (!IsComplete)
            return false;

        if ((_onlyContainsUserCertificates || _onlyContainsAuthorityCertificates) && IsAuthority(certificate) != _onlyContainsAuthorityCertificates)
            return false;

        return _distributionPointNames is null || GetDistributionPointNames(certificate).Exists(name => _distributionPointNames.Exists(item => item.AsSpan().SequenceEqual(name)));
    }

    /// <summary>Whether a revoked certificate can be missing in the list because it expired before the list was issued (RFC 5280, 3.3).</summary>
    private bool CanHaveRemoved(X509Certificate2 certificate)
    {
        var notAfter = certificate.NotAfter.ToUniversalTime();
        return ThisUpdate.UtcDateTime > notAfter && (ExpiredCertificatesSince is not { } since || since.UtcDateTime > notAfter);
    }

    /// <summary>The status of a serial number at a time, for a certificate the list is about.</summary>
    internal PdfRevocationStatus GetStatus(ReadOnlySpan<byte> serialNumber, DateTimeOffset time)
    {
        foreach (var (revoked, revocationDate) in RevokedCertificates)
        {
            if (serialNumber.SequenceEqual(revoked))
                return revocationDate <= time ? PdfRevocationStatus.Revoked : PdfRevocationStatus.Good;
        }

        return (NextUpdate ?? ThisUpdate) >= time ? PdfRevocationStatus.Good : PdfRevocationStatus.Unknown;
    }

    /// <summary>Whether the key of a certificate signed the list.</summary>
    public bool IsSignedBy(X509Certificate2 issuer) => X509Signature.Verify(SignatureAlgorithm, SignatureParameters, issuer, SignedData.Span, Signature, ref _digest);

    /// <summary>Reads a revocation list; <see langword="null"/> when the data is not one.</summary>
    public static CertificateRevocationListData? TryRead(ReadOnlyMemory<byte> data)
    {
        try
        {
            // CertificateList ::= SEQUENCE { tbsCertList, signatureAlgorithm, signatureValue BIT STRING }
            var outer = new AsnReader(data, AsnEncodingRules.DER);
            var list = outer.ReadSequence();
            var result = new CertificateRevocationListData { SignedData = list.PeekEncodedValue() };
            var tbs = list.ReadSequence();
            (result.SignatureAlgorithm, result.SignatureParameters) = RevocationReader.ReadAlgorithm(list);
            result.Signature = RevocationReader.ReadSignature(list);
            list.ThrowIfNotEmpty();

            // TBSCertList: version is optional, then signature, issuer, thisUpdate, nextUpdate, revokedCertificates, crlExtensions [0]
            if (tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Integer))
            {
                tbs.ReadInteger();
            }

            tbs.ReadSequence();
            result.Issuer = tbs.ReadEncodedValue().ToArray();
            result.ThisUpdate = RevocationReader.ReadTime(tbs);
            if (tbs.HasData && (tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.UtcTime)) || tbs.PeekTag().HasSameClassAndValue(new Asn1Tag(UniversalTagNumber.GeneralizedTime))))
            {
                result.NextUpdate = RevocationReader.ReadTime(tbs);
            }

            if (tbs.HasData && tbs.PeekTag().HasSameClassAndValue(Asn1Tag.Sequence))
            {
                // In an indirect list, an entry is of the issuer of the previous one unless it has a certificateIssuer (RFC 5280, 5.3.3)
                var isOfIssuer = true;
                var revoked = tbs.ReadSequence();
                while (revoked.HasData)
                {
                    var entry = revoked.ReadSequence();
                    var serialNumber = entry.ReadIntegerBytes().ToArray();
                    var revocationDate = RevocationReader.ReadTime(entry);
                    var isRemoved = false;
                    if (entry.HasData)
                    {
                        result.IsComplete &= RevocationReader.ReadExtensions(entry, (id, value) =>
                        {
                            switch (id)
                            {
                                case ReasonCodeOid:
                                    isRemoved = value.ReadEnumeratedBytes().Span is [RemoveFromCrlReason];
                                    return true;
                                case InvalidityDateOid:
                                    return true;
                                case CertificateIssuerOid:
                                    isOfIssuer = HasDirectoryName(value.ReadSequence(), result.Issuer);
                                    return true;
                                default:
                                    return false;
                            }
                        });
                    }

                    if (isOfIssuer && !isRemoved)
                    {
                        result.RevokedCertificates.Add((serialNumber, revocationDate));
                    }
                }
            }

            if (tbs.HasData)
            {
                var areKnown = tbs.PeekTag().HasSameClassAndValue(ContextTag0) && RevocationReader.ReadExtensions(tbs.ReadSequence(ContextTag0), result.ReadExtension);
                result.IsComplete &= areKnown;
            }

            return result;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    private bool ReadExtension(string id, AsnReader value)
    {
        switch (id)
        {
            case CrlNumberOid or AuthorityKeyIdentifierOid:
                return true;

            case DeltaCrlIndicatorOid:
                IsComplete = false;
                return true;

            case ExpiredCertificatesOnCrlOid:
                ExpiredCertificatesSince = value.ReadGeneralizedTime();
                return true;

            case IssuingDistributionPointOid:
                ReadIssuingDistributionPoint(value.ReadSequence());
                return true;

            default:
                return false;
        }
    }

    /// <summary>
    /// IssuingDistributionPoint ::= SEQUENCE { distributionPoint [0] OPTIONAL, onlyContainsUserCerts [1], onlyContainsCACerts [2],
    /// onlySomeReasons [3] OPTIONAL, indirectCRL [4], onlyContainsAttributeCerts [5] } (RFC 5280, 5.2.5)
    /// </summary>
    private void ReadIssuingDistributionPoint(AsnReader reader)
    {
        if (reader.HasData && reader.PeekTag().HasSameClassAndValue(ContextTag0))
        {
            _distributionPointNames = [];
            AddDistributionPointNames(_distributionPointNames, reader.ReadSequence(ContextTag0), Issuer);
        }

        _onlyContainsUserCertificates = ReadFlag(ContextTag1);
        _onlyContainsAuthorityCertificates = ReadFlag(ContextTag2);
        if (reader.HasData && reader.PeekTag().HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 3)))
        {
            reader.ReadEncodedValue();
            IsComplete = false;
        }

        var isIndirect = ReadFlag(new Asn1Tag(TagClass.ContextSpecific, 4));
        var onlyContainsAttributeCertificates = ReadFlag(new Asn1Tag(TagClass.ContextSpecific, 5));
        IsComplete &= !isIndirect && !onlyContainsAttributeCertificates;
        reader.ThrowIfNotEmpty();

        bool ReadFlag(Asn1Tag tag) => reader.HasData && reader.PeekTag().HasSameClassAndValue(tag) && reader.ReadBoolean(tag);
    }

    /// <summary>
    /// The names of DistributionPointName ::= CHOICE { fullName [0] GeneralNames, nameRelativeToCRLIssuer [1] RelativeDistinguishedName },
    /// where a relative name is added to the one of the issuer.
    /// </summary>
    private static void AddDistributionPointNames(List<byte[]> names, AsnReader reader, byte[] issuer)
    {
        if (reader.PeekTag().HasSameClassAndValue(ContextTag0))
        {
            AddNames(names, reader.ReadSequence(ContextTag0));
            return;
        }

        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence(DirectoryNameTag))
        using (writer.PushSequence())
        {
            for (var parts = new AsnReader(issuer, AsnEncodingRules.DER).ReadSequence(); parts.HasData;)
            {
                writer.WriteEncodedValue(parts.ReadEncodedValue().Span);
            }

            using (writer.PushSetOf())
            {
                for (var attributes = reader.ReadSetOf(ContextTag1); attributes.HasData;)
                {
                    writer.WriteEncodedValue(attributes.ReadEncodedValue().Span);
                }
            }
        }

        names.Add(writer.Encode());
    }

    private static void AddNames(List<byte[]> names, AsnReader reader)
    {
        while (reader.HasData)
        {
            names.Add(reader.ReadEncodedValue().ToArray());
        }
    }

    /// <summary>The names of the distribution points of a certificate (RFC 5280, 4.2.1.13), or the name of its issuer when it has none (6.3.3).</summary>
    private static List<byte[]> GetDistributionPointNames(X509Certificate2 certificate)
    {
        var result = new List<byte[]>();
        try
        {
            if (X509CertificateReader.GetExtensions(certificate)[CrlDistributionPointsOid] is { } extension)
            {
                // DistributionPoint ::= SEQUENCE { distributionPoint [0] OPTIONAL, reasons [1] OPTIONAL, cRLIssuer [2] GeneralNames OPTIONAL }
                var points = new AsnReader(extension.RawData, AsnEncodingRules.BER).ReadSequence();
                while (points.HasData)
                {
                    var point = points.ReadSequence();
                    if (point.HasData && point.PeekTag().HasSameClassAndValue(ContextTag0))
                    {
                        AddDistributionPointNames(result, point.ReadSequence(ContextTag0), certificate.IssuerName.RawData);
                        continue;
                    }

                    if (point.HasData && point.PeekTag().HasSameClassAndValue(ContextTag1))
                    {
                        point.ReadEncodedValue();
                    }

                    if (point.HasData)
                    {
                        AddNames(result, point.ReadSequence(ContextTag2));
                    }
                }
            }
            else
            {
                var writer = new AsnWriter(AsnEncodingRules.DER);
                using (writer.PushSequence(DirectoryNameTag))
                {
                    writer.WriteEncodedValue(certificate.IssuerName.RawData);
                }

                result.Add(writer.Encode());
            }
        }
        catch (Exception ex) when (ex is AsnContentException or CryptographicException)
        {
            // The points that cannot be read have no name
        }

        return result;
    }

    private static bool HasDirectoryName(AsnReader names, byte[] name)
    {
        var result = false;
        while (names.HasData)
        {
            if (names.PeekTag().HasSameClassAndValue(DirectoryNameTag))
            {
                result |= names.ReadSequence(DirectoryNameTag).ReadEncodedValue().Span.SequenceEqual(name);
            }
            else
            {
                names.ReadEncodedValue();
            }
        }

        return result;
    }

    /// <summary>Whether a certificate is one of an authority (RFC 5280, 4.2.1.9).</summary>
    private static bool IsAuthority(X509Certificate2 certificate)
    {
        try
        {
            return X509CertificateReader.GetExtensions(certificate)[BasicConstraintsOid] is { } extension && new X509BasicConstraintsExtension(extension, extension.Critical).CertificateAuthority;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
