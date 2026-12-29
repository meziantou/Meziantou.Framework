using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.Pdf.Objects;
using Meziantou.Framework.Pdf.Text;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Finds and checks the signatures of a document (ISO 32000-2, 12.8): for each signature field, the bytes the signature
/// covers are hashed and compared with the digest that was signed, the CMS signature is checked with the certificate of
/// the signer, the RFC 3161 time stamps are checked, and the changes made after the signature are compared with what its
/// certification and its field lock allow.
/// </summary>
/// <remarks>
/// The information of a signature is read from the revision it signs: a change of the signature dictionary appended
/// after it does not change what is reported, and is reported in <see cref="PdfSignatureInfo.Modifications"/>.
/// </remarks>
public static class PdfSignatureVerifier
{
    // Each signature can cover another revision, which is read and compared with the document: the cost is the number of
    // signatures times the size of the file
    private const int MaxRevisions = 500;
    private const string InvalidGapMessage = "The bytes the /ByteRange leaves out are not the /Contents of the signature";

    /// <summary>Checks the signatures of a file.</summary>
    /// <param name="file">The file.</param>
    /// <param name="options">The options to read the file with, such as the password of an encrypted file.</param>
    /// <returns>The signatures, in the order of the fields of the interactive form.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and the password of the options does not open it.</exception>
    public static IReadOnlyList<PdfSignatureInfo> Verify(byte[] file, PdfReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return VerifyCore(file, options, verificationOptions: null, CancellationToken.None);
    }

    /// <summary>
    /// Checks the signatures of a file, and whether their signers are trusted: the chain of the certificate of each signer
    /// is built to the trust anchors of the options, and the revocation of its certificates is checked with the OCSP
    /// responses and the revocation lists the document embeds.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="options">The options to read the file with, such as the password of an encrypted file.</param>
    /// <param name="verificationOptions">The trust anchors and the revocation checks.</param>
    /// <returns>The signatures, in the order of the fields of the interactive form, with <see cref="PdfSignatureInfo.IsTrusted"/>, <see cref="PdfSignatureInfo.ChainStatus"/> and <see cref="PdfSignatureInfo.RevocationStatus"/>.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and the password of the options does not open it.</exception>
    public static IReadOnlyList<PdfSignatureInfo> Verify(byte[] file, PdfReadOptions? options, PdfSignatureVerificationOptions verificationOptions)
        => Verify(file, options, verificationOptions, CancellationToken.None);

    /// <summary>
    /// Checks the signatures of a file, and whether their signers are trusted, as
    /// <see cref="Verify(byte[], PdfReadOptions?, PdfSignatureVerificationOptions)"/> does, with a cancellation token.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="options">The options to read the file with, such as the password of an encrypted file.</param>
    /// <param name="verificationOptions">The trust anchors and the revocation checks.</param>
    /// <param name="cancellationToken">
    /// The token to monitor for cancellation requests. It is checked between the signatures, while the revocation data of the
    /// document is searched, and between the online checks:
    /// an online check of the system cannot be interrupted, and ends within <see cref="PdfSignatureVerificationOptions.OnlineTimeout"/>.
    /// </param>
    /// <returns>The signatures, in the order of the fields of the interactive form, with <see cref="PdfSignatureInfo.IsTrusted"/>, <see cref="PdfSignatureInfo.ChainStatus"/> and <see cref="PdfSignatureInfo.RevocationStatus"/>.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and the password of the options does not open it.</exception>
    /// <exception cref="OperationCanceledException">The token is canceled.</exception>
    public static IReadOnlyList<PdfSignatureInfo> Verify(byte[] file, PdfReadOptions? options, PdfSignatureVerificationOptions verificationOptions, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(verificationOptions);
        return VerifyCore(file, options, verificationOptions, cancellationToken);
    }

    private static List<PdfSignatureInfo> VerifyCore(byte[] file, PdfReadOptions? options, PdfSignatureVerificationOptions? verificationOptions, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var context = new VerificationContext(file, options, PdfDocument.Open(file, options));
        var result = new List<PdfSignatureInfo>();
        foreach (var field in PdfSignatureFields.GetFields(context.Document))
        {
            if (field.Type == "Sig" && field.Field.GetResolved(PdfSignatureFields.ValueName) is PdfDictionary signature)
            {
                cancellationToken.ThrowIfCancellationRequested();
                result.Add(Check(context, field, signature));
            }
        }

        SetLevels(context, result);
        if (verificationOptions is not null)
        {
            using var evaluator = new SignatureTrustEvaluator(verificationOptions, CreateValidationData(context.StoreData));
            foreach (var info in result)
            {
                cancellationToken.ThrowIfCancellationRequested();
                evaluator.Evaluate(info, cancellationToken);
            }
        }

        return result;
    }

    /// <summary>
    /// The PAdES baseline level of each signature (ETSI EN 319 142-1, 6): B-T with a time stamp of the signature or a
    /// document time stamp after it (5.3), B-LT with the validation data of its chains in the document security store
    /// (5.4), B-LTA when a document time stamp covers that store (5.5).
    /// </summary>
    private static void SetLevels(VerificationContext context, List<PdfSignatureInfo> signatures)
    {
        // The signatures that a document time stamp can bring to B-LTA. The store of a revision is read once for all of them
        var documentTimestamps = signatures.FindAll(item => item.IsDocumentTimestamp && item.IsValid);
        documentTimestamps.Sort((left, right) => right.RevisionLength.CompareTo(left.RevisionLength));
        var lastTimestamp = documentTimestamps is [var last, ..] ? last.RevisionLength : 0;
        var pending = new List<PdfSignatureInfo>();
        ValidationDataCollector? store = null;
        try
        {
            foreach (var info in signatures)
            {
                if (info.IsDocumentTimestamp || !info.IsValid || info.SubFilter != "ETSI.CAdES.detached" || info.Contents is null)
                    continue;

                if (info.IsTimestampValid != true && lastTimestamp <= info.RevisionLength)
                {
                    info.Level = PdfSignatureLevel.BaselineB;
                    continue;
                }

                if (context.StoreData is { } storeData)
                {
                    store ??= CreateCollector(storeData);
                }

                if (store?.HasValidationData(info.Contents) is not true)
                {
                    info.Level = PdfSignatureLevel.BaselineT;
                    continue;
                }

                info.Level = PdfSignatureLevel.BaselineLT;
                if (lastTimestamp > info.RevisionLength)
                {
                    pending.Add(info);
                }
            }
        }
        finally
        {
            store?.Dispose();
        }

        // The last time stamp first: its revision has all the validation data, and usually answers for all the signatures
        long previous = -1;
        foreach (var timestamp in documentTimestamps)
        {
            if (pending.Count == 0)
                break;

            if (timestamp.RevisionLength == previous)
                continue;

            previous = timestamp.RevisionLength;
            if (timestamp.CoversWholeDocument)
            {
                // The store of the document, which has the data of these signatures
                pending.RemoveAll(info => SetArchived(info));
            }
            else if (pending.Exists(info => info.RevisionLength < timestamp.RevisionLength) && context.GetRevision(timestamp.RevisionLength) is { } revision && ReadStoreData(revision) is { } storeData)
            {
                using var collector = CreateCollector(storeData);
                pending.RemoveAll(info => collector.HasValidationData(info.Contents) && SetArchived(info));
            }

            bool SetArchived(PdfSignatureInfo info)
            {
                if (info.RevisionLength >= timestamp.RevisionLength)
                    return false;

                info.Level = PdfSignatureLevel.BaselineLTA;
                return true;
            }
        }
    }

    private static ValidationDataCollector CreateCollector(StoreData store)
    {
        var collector = new ValidationDataCollector();
        foreach (var data in store.Certificates)
        {
            collector.AddCertificate(data);
        }

        foreach (var data in store.CertificateRevocationLists)
        {
            collector.AddCertificateRevocationList(data);
        }

        foreach (var data in store.OcspResponses)
        {
            collector.AddOcspResponse(data);
        }

        return collector;
    }

    /// <summary>Reads the validation data of the document security store of a file (ISO 32000-2, 12.8.4.3).</summary>
    /// <param name="file">The file.</param>
    /// <param name="options">The options to read the file with, such as the password of an encrypted file.</param>
    /// <returns>The certificates, the revocation lists and the OCSP responses of the store, without duplicates; empty when the document has none.</returns>
    /// <exception cref="InvalidPdfContentException">The data is not a PDF document.</exception>
    /// <exception cref="PdfPasswordException">The document is encrypted, and the password of the options does not open it.</exception>
    public static PdfValidationData GetValidationData(byte[] file, PdfReadOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(file);
        return CreateValidationData(ReadStoreData(PdfDocument.Open(file, options)));
    }

    private static PdfValidationData CreateValidationData(StoreData? store)
    {
        var result = new PdfValidationData();
        if (store is null)
            return result;

        foreach (var data in store.Certificates)
        {
            try
            {
                result.Certificates.Add(X509CertificateLoader.LoadCertificate(data));
            }
            catch (CryptographicException)
            {
                // A certificate that cannot be read is not returned
            }
        }

        foreach (var data in store.CertificateRevocationLists)
        {
            result.CertificateRevocationLists.Add(data);
        }

        foreach (var data in store.OcspResponses)
        {
            result.OcspResponses.Add(data);
        }

        return result;
    }

    /// <summary>Decodes the streams of the document security store of a document; <see langword="null"/> when it has none.</summary>
    private static StoreData? ReadStoreData(PdfDocument document)
    {
        if (document.Catalog.GetResolved(PdfSignatureFields.DssName) is not PdfDictionary store)
            return null;

        return new StoreData(ReadStreams(store, "Certs"), ReadStreams(store, "CRLs"), ReadStreams(store, "OCSPs"));
    }

    /// <summary>Decodes the streams of an array of the store. A value that the array has many times is read once.</summary>
    private static List<byte[]> ReadStreams(PdfDictionary store, string key)
    {
        var result = new List<byte[]>();
        if (store.GetResolved(PdfName.Create(key)) is not PdfArray array)
            return result;

        var values = new HashSet<byte[]>(ByteArrayComparer.Instance);
        foreach (var (stream, _) in PdfSignatureFields.GetDistinctStreams(array))
        {
            byte[] data;
            try
            {
                data = stream.GetDecodedData();
            }
            catch (PdfException)
            {
                continue;
            }

            if (values.Add(data))
            {
                result.Add(data);
            }
        }

        return result;
    }

    private static PdfSignatureInfo Check(VerificationContext context, PdfFieldEntry field, PdfDictionary signature)
    {
        var file = context.File;
        var info = new PdfSignatureInfo { FieldName = field.Name };
        SetMetadata(info, signature);
        try
        {
            info.ByteRanges = ReadByteRanges(signature, file);

            // The ranges cover the revision from its first byte; the whole file when the last one ends at its end
            info.RevisionLength = info.ByteRanges[1].Offset + info.ByteRanges[1].Length;
            info.CoversWholeDocument = info.RevisionLength == file.Length;

            // Nothing tells whether the modifications are permitted before they are compared
            info.AreModificationsPermitted = info.CoversWholeDocument;

            // The signature is checked first, with the bytes of the file only: opening the revision it covers and comparing
            // it with the document cost much more, and are for the signatures that are valid
            var contents = ReadContentsGap(file, info.ByteRanges) ?? throw new InvalidPdfContentException(InvalidGapMessage);
            if (info.CoversWholeDocument)
            {
                CheckContentsEntry(signature, contents);
                CheckContents(info, file, contents);
                return info;
            }

            var result = CheckContentsOfRevision(info, signature, file, contents);
            if (result is not { IsDocumentIntact: true, IsSignatureValid: true })
                return result;

            // The signature dictionary as it was signed: a later revision can change the one of the current document
            var revision = context.GetRevision(info.RevisionLength);
            if (revision is null && context.HasTooManyRevisions)
                throw new InvalidPdfContentException(string.Create(CultureInfo.InvariantCulture, $"The signatures of the document cover more than {MaxRevisions} revisions: this one is not checked"));

            var signed = FindSignedDictionary(revision, field) ?? throw new InvalidPdfContentException("The signature dictionary is not in the revision the signature covers");
            if (!ReadByteRanges(signed, file).SequenceEqual(info.ByteRanges))
                throw new InvalidPdfContentException("The /ByteRange of the signature dictionary was changed after the document was signed");

            CheckContentsEntry(signed, contents);
            if (GetSubFilter(signed) == result.SubFilter)
            {
                info = result;
                SetMetadata(info, signed);
            }
            else
            {
                SetMetadata(info, signed);
                CheckContents(info, file, contents);
            }

            (info.Modifications, info.AreModificationsPermitted) = context.GetModifications(revision!, info.CertificationLevel, info.FieldLock);
        }
        catch (Exception ex) when (IsInvalidSignature(ex))
        {
            info.Error = ex.Message;
        }

        return info;
    }

    private static bool IsInvalidSignature(Exception exception) => exception is CryptographicException or InvalidPdfContentException or AsnContentException or ArgumentException;

    private static string? GetSubFilter(PdfDictionary signature) => signature.GetName(PdfSignatureFields.SubFilterName)?.Value;

    /// <summary>Sets what a signature dictionary says about its signature.</summary>
    private static void SetMetadata(PdfSignatureInfo info, PdfDictionary signature)
    {
        info.SubFilter = GetSubFilter(signature);
        info.SignerName = signature.GetText(PdfName.Create("Name"));
        info.Reason = signature.GetText(PdfName.Create("Reason"));
        info.Location = signature.GetText(PdfName.Create("Location"));
        info.ContactInfo = signature.GetText(PdfName.Create("ContactInfo"));
        info.SigningTime = PdfDate.TryParse(signature.GetText(PdfName.Create("M")), out var time) ? time : null;
        info.CertificationLevel = PdfSignatureFields.GetCertificationLevel(signature);
        info.FieldLock = PdfSignatureFields.GetFieldLock(signature);
    }

    /// <summary>
    /// Checks a signature that does not cover the whole document as the format of the signature dictionary of the current
    /// document, then as the format its content has: a later revision can have changed the dictionary.
    /// </summary>
    private static PdfSignatureInfo CheckContentsOfRevision(PdfSignatureInfo info, PdfDictionary signature, byte[] file, byte[] contents)
    {
        var result = Check(info.SubFilter);
        if (result is { IsDocumentIntact: true, IsSignatureValid: true } || !CmsSignature.TryReadEncapsulatedContent(contents, out var contentType, out var hasContent))
            return result;

        var subFilter = contentType == CmsSignature.TimestampTokenInfoOid ? "ETSI.RFC3161" : hasContent ? "adbe.pkcs7.sha1" : "adbe.pkcs7.detached";
        if (GetFormat(subFilter) == GetFormat(info.SubFilter))
            return result;

        var other = Check(subFilter);
        return other is { IsDocumentIntact: true, IsSignatureValid: true } ? other : result;

        PdfSignatureInfo Check(string? subFilter)
        {
            var candidate = new PdfSignatureInfo
            {
                FieldName = info.FieldName,
                ByteRanges = info.ByteRanges,
                RevisionLength = info.RevisionLength,
                CoversWholeDocument = info.CoversWholeDocument,
                AreModificationsPermitted = info.AreModificationsPermitted,
            };
            SetMetadata(candidate, signature);
            candidate.SubFilter = subFilter;
            try
            {
                CheckContents(candidate, file, contents);
            }
            catch (Exception ex) when (IsInvalidSignature(ex))
            {
                candidate.Error = ex.Message;
            }

            return candidate;
        }
    }

    private static SignatureFormat GetFormat(string? subFilter) => subFilter switch
    {
        null or "adbe.pkcs7.detached" or "ETSI.CAdES.detached" => SignatureFormat.Detached,
        "adbe.pkcs7.sha1" => SignatureFormat.Sha1,
        "ETSI.RFC3161" => SignatureFormat.DocumentTimestamp,
        _ => SignatureFormat.Unknown,
    };

    /// <summary>Checks the bytes of a signature with the bytes of the file its ranges cover.</summary>
    private static void CheckContents(PdfSignatureInfo info, byte[] file, byte[] contents)
    {
        var encoded = TrimPadding(contents);
        info.Contents = encoded;
        var ranges = info.ByteRanges;
        var signedBytes = new SignedBytes(file, (int)ranges[0].Length, (int)ranges[1].Offset, (int)ranges[1].Length);
        switch (GetFormat(info.SubFilter))
        {
            case SignatureFormat.Detached:
                CheckCms(info, encoded, signedBytes, detached: true);
                break;
            case SignatureFormat.Sha1:
                CheckCms(info, encoded, signedBytes, detached: false);
                break;
            case SignatureFormat.DocumentTimestamp:
                CheckDocumentTimestamp(info, encoded, signedBytes);
                break;
            default:
                info.Error = $"The signature format '{info.SubFilter}' is not supported";
                break;
        }
    }

    /// <summary>Checks that the bytes the ranges leave out are the <c>/Contents</c> of the signature dictionary.</summary>
    private static void CheckContentsEntry(PdfDictionary signature, ReadOnlySpan<byte> gap)
    {
        if (!signature.TryGetResolved<PdfString>(PdfNames.Contents, out var contents))
            throw new InvalidPdfContentException("The signature has no /Contents");

        if (!gap.SequenceEqual(contents.Span))
            throw new InvalidPdfContentException(InvalidGapMessage);
    }

    /// <summary>The signature dictionary of the field in the revision the signature covers.</summary>
    private static PdfDictionary? FindSignedDictionary(PdfDocument? revision, PdfFieldEntry field)
    {
        if (revision is null)
            return null;

        if (field.Field[PdfSignatureFields.ValueName] is PdfReference value)
            return Resolve(revision, value) as PdfDictionary;

        // A direct signature dictionary is part of its field
        if (field.Reference is { } reference && Resolve(revision, reference) is PdfDictionary signedField)
            return signedField.GetResolved(PdfSignatureFields.ValueName) as PdfDictionary;

        return null;
    }

    private static PdfObject? Resolve(PdfDocument document, PdfReference reference)
    {
        if (document.Objects.GetEntry(reference.ObjectNumber) is not { } entry || entry.Reference.Generation != reference.Generation)
            return null;

        return document.Objects.Resolve(entry.Reference);
    }

    /// <summary>
    /// Reads the byte ranges (12.8.1): two ranges, from the start of the file to the <c>/Contents</c> of the signature
    /// and from its end, so that the signature covers every byte of its revision but itself.
    /// </summary>
    private static List<(long Offset, long Length)> ReadByteRanges(PdfDictionary signature, byte[] file)
    {
        if (signature.GetResolved(PdfSignatureFields.ByteRangeName) is not PdfArray { Count: 4 } array)
            throw new InvalidPdfContentException("The /ByteRange of the signature does not have two ranges");

        var values = new long[4];
        for (var i = 0; i < 4; i++)
        {
            if (!array.TryGetResolved<PdfInteger>(i, out var value))
                throw new InvalidPdfContentException("The /ByteRange of the signature has a value that is not an integer");

            values[i] = value.Value;
        }

        // Each value is checked alone, so that no sum overflows
        var (offset1, length1, offset2, length2) = (values[0], values[1], values[2], values[3]);
        if (offset1 != 0 || length1 <= 0 || length1 > file.Length || offset2 < length1 || offset2 > file.Length || length2 <= 0 || length2 > file.Length - offset2)
            throw new InvalidPdfContentException("The /ByteRange of the signature is outside the file, not in order, or does not start at the start of the file");

        return [(offset1, length1), (offset2, length2)];
    }

    /// <summary>
    /// The bytes of the hexadecimal string between the ranges, which must be the <c>/Contents</c> of the signature;
    /// <see langword="null"/> when there is something else: a gap that left out other bytes would let them change without
    /// the signature.
    /// </summary>
    private static byte[]? ReadContentsGap(byte[] file, IReadOnlyList<(long Offset, long Length)> ranges)
    {
        // The gap is the string with its delimiters, or only its digits between the delimiters some writers sign
        var start = (int)ranges[0].Length;
        var end = (int)ranges[1].Offset;
        ReadOnlySpan<byte> digits;
        if (end - start >= 2 && file[start] == '<' && file[end - 1] == '>')
        {
            digits = file.AsSpan(start + 1, end - start - 2);
        }
        else if (start > 0 && end < file.Length && file[start - 1] == '<' && file[end] == '>')
        {
            digits = file.AsSpan(start, end - start);
        }
        else
        {
            return null;
        }

        var decoded = new byte[(digits.Length + 1) / 2];
        var count = 0;
        var high = -1;
        foreach (var b in digits)
        {
            if (b is (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'\f' or 0)
                continue;

            var digit = b switch
            {
                >= (byte)'0' and <= (byte)'9' => b - '0',
                >= (byte)'a' and <= (byte)'f' => b - 'a' + 10,
                >= (byte)'A' and <= (byte)'F' => b - 'A' + 10,
                _ => -1,
            };
            if (digit < 0)
                return null;

            if (high < 0)
            {
                high = digit;
            }
            else
            {
                decoded[count++] = (byte)((high << 4) | digit);
                high = -1;
            }
        }

        if (high >= 0)
        {
            decoded[count++] = (byte)(high << 4);
        }

        return decoded[..count];
    }

    /// <summary>The signature of <c>/Contents</c> without the zeros of the space reserved after it.</summary>
    private static byte[] TrimPadding(byte[] contents)
    {
        AsnDecoder.ReadEncodedValue(contents, AsnEncodingRules.BER, out _, out _, out var length);
        return contents[..length];
    }

    private static void CheckCms(PdfSignatureInfo info, byte[] encoded, SignedBytes data, bool detached)
    {
        // A detached signature does not embed what it signs (ISO 32000-2, 12.8.3.3): without signed attributes, it would sign
        // the embedded content followed by the bytes of the file, so that the end of a longer content would look signed
        if (detached && CmsSignature.TryReadEncapsulatedContent(encoded, out _, out var hasContent) && hasContent)
            throw new InvalidPdfContentException("The signature has an encapsulated content, although its format is detached");

        // The content is given to SignedCms only when it must check it itself: decoding does not need it
        var cms = detached ? new SignedCms(new ContentInfo([]), detached: true) : new SignedCms();
        cms.Decode(encoded);

        // A PDF signature has one signer (ISO 32000-2, 12.8.3.3.1; ETSI EN 319 142-1, 6.3): another signer would not be checked
        if (cms.SignerInfos.Count != 1)
            throw new InvalidPdfContentException($"The signature has {cms.SignerInfos.Count} signers: a PDF signature has one");

        var signer = cms.SignerInfos[0];
        info.Certificate = signer.Certificate;
        info.Certificates.AddRange(cms.Certificates);
        AddWeakAlgorithms(info, signer.DigestAlgorithm.Value, signer.SignatureAlgorithm.Value, signer.Certificate);
        if (!detached)
        {
            info.AddWeakAlgorithm("SHA-1 digest of the signed bytes (adbe.pkcs7.sha1)");
        }

        ReadRevocationInfoArchival(info, signer);

        if (!detached)
        {
            // adbe.pkcs7.sha1: the SHA-1 digest of the signed bytes is the encapsulated content, which the signature covers
            var digest = CmsSignature.Hash(HashAlgorithmName.SHA1, data.First, data.Second);
            info.IsDocumentIntact = cms.ContentInfo.Content.AsSpan().SequenceEqual(digest) || EncapsulatedOctets(cms.ContentInfo.Content).SequenceEqual(digest);
            info.IsSignatureValid = CheckSignature(signer);
        }
        else if (signer.SignedAttributes.Count == 0)
        {
            // Without signed attributes, the signature is computed on the bytes themselves (RFC 5652, 5.4): SignedCms checks it
            var content = data.ToArray();
            var withContent = new SignedCms(new ContentInfo(content), detached: true);
            withContent.Decode(encoded);
            info.IsSignatureValid = CheckSignature(withContent.SignerInfos[0]);
            info.IsDocumentIntact = info.IsSignatureValid;
        }
        else
        {
            // The signed attributes have one message digest, of the signed bytes (RFC 5652, 11.2)
            var messageDigests = signer.SignedAttributes.OfType<CryptographicAttributeObject>()
                .Where(attribute => attribute.Oid.Value == CmsSignature.MessageDigestOid)
                .SelectMany(attribute => attribute.Values.Cast<AsnEncodedData>())
                .Select(value => AsnDecoder.ReadOctetString(value.RawData, AsnEncodingRules.BER, out _))
                .ToList();
            var algorithm = X509Signature.GetHashAlgorithm(signer.DigestAlgorithm.Value) ?? throw new CryptographicException($"The digest algorithm '{signer.DigestAlgorithm.Value}' is not supported");
            info.IsDocumentIntact = messageDigests.Count == 1 && CmsSignature.Hash(algorithm, data.First, data.Second).AsSpan().SequenceEqual(messageDigests[0]);

            // The signature of the attributes is checked without the content when the algorithm is known, by SignedCms otherwise
            var signerData = CmsSignature.ReadSigners(encoded);
            bool? isValid = signerData.Count == 1 && signer.Certificate is not null ? CmsSignature.VerifySignedAttributes(signerData[0], signer.Certificate) : null;
            if (isValid is null)
            {
                var withContent = new SignedCms(new ContentInfo(data.ToArray()), detached: true);
                withContent.Decode(encoded);
                isValid = CheckSignature(withContent.SignerInfos[0]);
            }

            info.IsSignatureValid = isValid.Value;
        }

        // The ESS signing certificate binds the signature to the certificate of the signer; PAdES requires it
        info.IsSigningCertificateValid = CmsSignature.CheckSigningCertificate(signer, signer.Certificate) ?? (info.SubFilter == "ETSI.CAdES.detached" ? false : null);

        // The time stamps of the signature value (PAdES B-T): each of them is checked, an invalid one is not hidden by a
        // valid one, and the time is the earliest of the valid ones
        var timestamps = new List<(DateTimeOffset Time, bool IsValid)>();
        var allDecoded = true;
        foreach (var attribute in signer.UnsignedAttributes)
        {
            if (attribute.Oid.Value != CmsSignature.SignatureTimeStampTokenOid)
                continue;

            foreach (var value in attribute.Values)
            {
                if (Rfc3161TimestampToken.TryDecode(value.RawData, out var token, out _))
                {
#pragma warning disable CA2000 // Like the certificate of the signer, the certificate of the authority belongs to the information of the signature
                    var isValid = token.VerifySignatureForSignerInfo(signer, out var timestampCertificate);
#pragma warning restore CA2000
                    timestamps.Add((token.TokenInfo.Timestamp, isValid));
                    AddTimestampWeakAlgorithms(info, token, timestampCertificate);
                    if (isValid && timestampCertificate is not null && (info.TimestampCertificate is null || token.TokenInfo.Timestamp < info.TimestampTime))
                    {
                        // The authority of the earliest valid time stamp, whose time is the time of the signature
                        info.TimestampCertificate = timestampCertificate;
                        info.TimestampTime = token.TokenInfo.Timestamp;
                        info.TimestampCertificates.Clear();
                        info.TimestampCertificates.AddRange(token.AsSignedCms().Certificates);
                    }
                }
                else
                {
                    allDecoded = false;
                }
            }
        }

        if (timestamps.Count > 0 || !allDecoded)
        {
            info.IsTimestampValid = allDecoded && timestamps.TrueForAll(timestamp => timestamp.IsValid);
            var candidates = timestamps.Exists(timestamp => timestamp.IsValid) ? timestamps.FindAll(timestamp => timestamp.IsValid) : timestamps;
            info.TimestampTime = candidates.Count > 0 ? candidates.Min(timestamp => timestamp.Time) : null;
        }
    }

    private static bool CheckSignature(SignerInfo signer)
    {
        try
        {
            signer.CheckSignature(verifySignatureOnly: true);
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            // .NET reports some malformed public keys as an invalid argument on macOS
            return false;
        }
    }

    private static void CheckDocumentTimestamp(PdfSignatureInfo info, byte[] encoded, SignedBytes data)
    {
        if (!Rfc3161TimestampToken.TryDecode(encoded, out var token, out _))
            throw new InvalidPdfContentException("The document time stamp is not an RFC 3161 time stamp token");

        var cms = token.AsSignedCms();
        info.Certificates.AddRange(cms.Certificates);
        info.TimestampTime = token.TokenInfo.Timestamp;
        var algorithmId = token.TokenInfo.HashAlgorithmId;
        var algorithm = X509Signature.GetHashAlgorithm(algorithmId.Value) ?? throw new CryptographicException($"The digest algorithm '{algorithmId.Value}' is not supported");
        var hash = CmsSignature.Hash(algorithm, data.First, data.Second);
        info.IsDocumentIntact = hash.AsSpan().SequenceEqual(token.TokenInfo.GetMessageHash().Span);
        info.IsSignatureValid = token.VerifySignatureForHash(hash, algorithmId, out var signer);
        info.Certificate = signer ?? (cms.SignerInfos.Count > 0 ? cms.SignerInfos[0].Certificate : null);
        info.IsTimestampValid = info.IsSignatureValid;
        AddTimestampWeakAlgorithms(info, token, info.Certificate);
    }

    private const string Md5Oid = "1.2.840.113549.2.5";
    private const string Sha1Oid = "1.3.14.3.2.26";
    private const string RevocationInfoArchivalOid = "1.2.840.113583.1.1.8";

    /// <summary>The weak digest and signature algorithms of a signer, and the weak key of its certificate.</summary>
    private static void AddWeakAlgorithms(PdfSignatureInfo info, string? digestAlgorithm, string? signatureAlgorithm, X509Certificate2? certificate)
    {
        switch (digestAlgorithm)
        {
            case Md5Oid:
                info.AddWeakAlgorithm("MD5 digest");
                break;
            case Sha1Oid:
                info.AddWeakAlgorithm("SHA-1 digest");
                break;
        }

        switch (signatureAlgorithm)
        {
            // md2WithRSAEncryption, md5WithRSAEncryption
            case "1.2.840.113549.1.1.2" or "1.2.840.113549.1.1.4":
                info.AddWeakAlgorithm("MD5 signature algorithm");
                break;

            // sha1WithRSAEncryption, ecdsa-with-SHA1, dsa-with-sha1
            case "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" or "1.2.840.10040.4.3":
                info.AddWeakAlgorithm("SHA-1 signature algorithm");
                break;
        }

        AddWeakKey(info, certificate);
    }

    private static void AddTimestampWeakAlgorithms(PdfSignatureInfo info, Rfc3161TimestampToken token, X509Certificate2? certificate)
    {
        switch (token.TokenInfo.HashAlgorithmId.Value)
        {
            case Md5Oid:
                info.AddWeakAlgorithm("MD5 digest of a time stamp");
                break;
            case Sha1Oid:
                info.AddWeakAlgorithm("SHA-1 digest of a time stamp");
                break;
        }

        // The signature of the token has algorithms of its own
        if (token.AsSignedCms().SignerInfos is [var signer, ..])
        {
            switch (GetWeakDigest(signer.DigestAlgorithm.Value, signer.SignatureAlgorithm.Value))
            {
                case "MD5":
                    info.AddWeakAlgorithm("MD5 signature of a time stamp");
                    break;
                case "SHA-1":
                    info.AddWeakAlgorithm("SHA-1 signature of a time stamp");
                    break;
            }
        }

        AddWeakKey(info, certificate);
    }

    /// <summary>Gets the weak digest a signer uses, for the content or for the signature.</summary>
    private static string? GetWeakDigest(string? digestAlgorithm, string? signatureAlgorithm)
    {
        return (digestAlgorithm, signatureAlgorithm) switch
        {
            (Md5Oid, _) or (_, "1.2.840.113549.1.1.2" or "1.2.840.113549.1.1.4") => "MD5",
            (Sha1Oid, _) or (_, "1.2.840.113549.1.1.5" or "1.2.840.10045.4.1" or "1.2.840.10040.4.3") => "SHA-1",
            _ => null,
        };
    }

    /// <summary>The RSA keys of fewer than 2048 bits, and the elliptic curve keys of fewer than 256 bits.</summary>
    private static void AddWeakKey(PdfSignatureInfo info, X509Certificate2? certificate)
    {
        if (certificate is null)
            return;

        try
        {
            using (var rsa = X509Signature.OpenRSAPublicKey(certificate))
            {
                if (rsa is not null && rsa.KeySize < 2048)
                {
                    info.AddWeakAlgorithm(string.Create(CultureInfo.InvariantCulture, $"RSA key of {rsa.KeySize} bits"));
                }
            }

            using (var ecdsa = X509Signature.OpenECDsaPublicKey(certificate))
            {
                if (ecdsa is not null && ecdsa.KeySize < 256)
                {
                    info.AddWeakAlgorithm(string.Create(CultureInfo.InvariantCulture, $"Elliptic curve key of {ecdsa.KeySize} bits"));
                }
            }
        }
        catch (CryptographicException)
        {
            // A key that cannot be read is not reported
        }
    }

    /// <summary>
    /// The revocation lists and the OCSP responses of the <c>adbe-revocationInfoArchival</c> signed attribute: a SEQUENCE of
    /// <c>crl [0] EXPLICIT SEQUENCE OF CertificateList</c>, <c>ocsp [1] EXPLICIT SEQUENCE OF OCSPResponse</c> and
    /// <c>otherRevInfo [2]</c>, all optional.
    /// </summary>
    private static void ReadRevocationInfoArchival(PdfSignatureInfo info, SignerInfo signer)
    {
        foreach (var attribute in signer.SignedAttributes)
        {
            if (attribute.Oid.Value != RevocationInfoArchivalOid)
                continue;

            foreach (var value in attribute.Values)
            {
                try
                {
                    var archival = new AsnReader(value.RawData, AsnEncodingRules.BER).ReadSequence();
                    while (archival.HasData)
                    {
                        var tag = archival.PeekTag();
                        var target = tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 0)) ? info.EmbeddedCertificateRevocationLists
                            : tag.HasSameClassAndValue(new Asn1Tag(TagClass.ContextSpecific, 1)) ? info.EmbeddedOcspResponses
                            : null;
                        if (target is null)
                        {
                            archival.ReadEncodedValue();
                            continue;
                        }

                        var items = archival.ReadSequence(tag).ReadSequence();
                        while (items.HasData)
                        {
                            target.Add(items.ReadEncodedValue().ToArray());
                        }
                    }
                }
                catch (AsnContentException)
                {
                    // An attribute that cannot be read has no revocation data
                }
            }
        }
    }

    /// <summary>The content of an OCTET STRING, for the encapsulated content of <c>adbe.pkcs7.sha1</c> that some writers wrap again.</summary>
    private static ReadOnlySpan<byte> EncapsulatedOctets(byte[] content)
    {
        try
        {
            return AsnDecoder.ReadOctetString(content, AsnEncodingRules.BER, out _);
        }
        catch (AsnContentException)
        {
            return [];
        }
    }

    /// <summary>The bytes a signature covers: the two ranges of the file, read in place.</summary>
    private readonly struct SignedBytes(byte[] file, int firstLength, int secondOffset, int secondLength)
    {
        public ReadOnlySpan<byte> First => file.AsSpan(0, firstLength);

        public ReadOnlySpan<byte> Second => file.AsSpan(secondOffset, secondLength);

        /// <summary>The bytes in one array, for the checks <see cref="SignedCms"/> makes on the content itself.</summary>
        public byte[] ToArray()
        {
            var result = new byte[firstLength + secondLength];
            First.CopyTo(result);
            Second.CopyTo(result.AsSpan(firstLength));
            return result;
        }
    }

    private enum SignatureFormat
    {
        Unknown,
        Detached,
        Sha1,
        DocumentTimestamp,
    }

    /// <summary>The decoded streams of a document security store.</summary>
    private sealed record StoreData(List<byte[]> Certificates, List<byte[]> CertificateRevocationLists, List<byte[]> OcspResponses);

    /// <summary>
    /// The file, and the revisions the signatures cover. Only the last revision is kept: a document can have many of them,
    /// each one as large as the file.
    /// </summary>
    private sealed class VerificationContext(byte[] file, PdfReadOptions? options, PdfDocument document)
    {
        private readonly Lazy<StoreData?> _storeData = new(() => ReadStoreData(document));
        private int _revisionCount;
        private long _revisionLength;
        private PdfDocument? _revision;
        private PdfModificationAnalyzer? _analyzer;
        private PdfModificationAnalyzer.CurrentDocument? _currentDocument;

        public byte[] File { get; } = file;

        public PdfDocument Document { get; } = document;

        public bool HasTooManyRevisions => _revisionCount >= MaxRevisions;

        /// <summary>Gets the validation data of the document, decoded once; <see langword="null"/> when it has no store.</summary>
        public StoreData? StoreData => _storeData.Value;

        /// <summary>Opens a revision; <see langword="null"/> when it is not a document, or when the signatures cover too many revisions.</summary>
        public PdfDocument? GetRevision(long length)
        {
            if (_revisionLength == length)
                return _revision;

            if (_revisionCount >= MaxRevisions)
                return null;

            _revisionCount++;
            _analyzer = null;
            _revisionLength = length;
            try
            {
                _revision = PdfDocument.Open(File.AsMemory(0, (int)length), options);
            }
            catch (PdfException)
            {
                _revision = null;
            }

            return _revision;
        }

        /// <summary>The modifications made after the revision that <see cref="GetRevision"/> gave.</summary>
        public (IReadOnlyList<PdfModification> Modifications, bool ArePermitted) GetModifications(PdfDocument revision, PdfCertificationLevel? level, PdfFieldLock? fieldLock)
        {
            _currentDocument ??= new PdfModificationAnalyzer.CurrentDocument(Document);
            _analyzer ??= new PdfModificationAnalyzer(revision, _currentDocument);
            return _analyzer.GetModifications(level, fieldLock);
        }
    }
}
