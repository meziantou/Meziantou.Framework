using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography.Xml;
using System.Xml;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>
/// Checks the XAdES enveloped signature of a trusted list (ETSI TS 119 612, 5.7; ETSI EN 319 132-1): one signature, a
/// child of the root element, that signs the whole document and its signed properties, made with a certificate the
/// caller trusts and that its signing certificate property identifies.
/// </summary>
internal static class TrustedListSignature
{
    public const string XmlDsigNamespace = "http://www.w3.org/2000/09/xmldsig#";
    public const string XadesNamespace = "http://uri.etsi.org/01903/v1.3.2#";
    public const string SignedPropertiesType = "http://uri.etsi.org/01903#SignedProperties";
    public const string TrimmingMessage = "The XML signatures of the trusted lists are checked with SignedXml, which creates the algorithms of the signatures from their names";

    /// <summary>The most levels of nested elements of a list: the lists have about 20.</summary>
    private const int MaxDepth = 256;

    /// <summary>The most attributes and namespace declarations of an element and of the elements around it: the lists have about 20.</summary>
    private const int MaxAttributesInScope = 1000;

    /// <summary>
    /// The most characters of the namespaces that the canonicalization writes again: the exclusive canonicalization declares a
    /// namespace on each element that uses it when its parent does not, however long its name is. The namespaces of the lists
    /// have about 50 characters: this is more than 600,000 elements that declare one again.
    /// </summary>
    internal const long MaxRepeatedNamespaceCharacters = 32 * 1024 * 1024;

    /// <summary>Loads a trusted list as a DOM document, without document type definitions nor external resources.</summary>
    /// <exception cref="InvalidDataException">The document is not well-formed XML, or its elements are nested too deeply, or have too many attributes or namespaces.</exception>
    public static XmlDocument Load(byte[] data, long maxCharacters = TrustedListReader.MaxListSize)
    {
        var document = new XmlDocument { PreserveWhitespace = true, XmlResolver = null };
        try
        {
            CheckShape(data, maxCharacters);
            using var reader = CreateReader(data, maxCharacters);
            document.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException)
        {
            throw new InvalidDataException("The trusted list is not well-formed XML: " + ex.Message, ex);
        }

        return document;
    }

    /// <summary>Creates a reader of a trusted list, without document type definitions nor external resources.</summary>
    public static XmlReader CreateReader(byte[] data, long maxCharacters = TrustedListReader.MaxListSize) => XmlReader.Create(new MemoryStream(data, writable: false), new XmlReaderSettings
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
        MaxCharactersFromEntities = 0,
        MaxCharactersInDocument = maxCharacters,
        CloseInput = true,
    });

    /// <summary>
    /// Checks the elements of a list before its document is created: the time to create it and to check its signature is
    /// proportional to its size only when each element has few elements around it and few namespaces.
    /// </summary>
    /// <exception cref="XmlException">The document is not well-formed, or its elements are nested too deeply, or have too many attributes or namespaces.</exception>
    /// <returns>The number of characters of the namespaces that the canonicalization can write again.</returns>
    public static long CheckShape(byte[] data, long maxCharacters = TrustedListReader.MaxListSize)
    {
        using var reader = CreateReader(data, maxCharacters);

        // The attributes of the elements around the current one, and of itself, at the index of its depth
        var attributes = new int[MaxDepth];

        // The namespaces that these elements and their attributes use, by prefix
        var namespaces = new Dictionary<string, string>?[MaxDepth];
        var repeatedCharacters = 0L;
        while (reader.Read())
        {
            if (reader.NodeType is not XmlNodeType.Element)
                continue;

            var depth = reader.Depth;
            if (depth >= MaxDepth)
                throw new XmlException(string.Create(CultureInfo.InvariantCulture, $"The elements are nested more than {MaxDepth} levels deep"));

            attributes[depth] = (depth > 0 ? attributes[depth - 1] : 0) + reader.AttributeCount;
            if (attributes[depth] > MaxAttributesInScope)
                throw new XmlException(string.Create(CultureInfo.InvariantCulture, $"An element and the elements around it have more than {MaxAttributesInScope} attributes"));

            var used = namespaces[depth] ??= new Dictionary<string, string>(StringComparer.Ordinal);
            var parent = depth > 0 ? namespaces[depth - 1] : null;
            used.Clear();
            AddNamespace();
            while (reader.MoveToNextAttribute())
            {
                // An attribute without a prefix has no namespace, and the declarations are not attributes that use one
                if (reader.Prefix is not ("" or "xml" or "xmlns"))
                {
                    AddNamespace();
                }
            }

            reader.MoveToElement();
            if (repeatedCharacters > MaxRepeatedNamespaceCharacters)
                throw new XmlException(string.Create(CultureInfo.InvariantCulture, $"The namespaces that the elements use have more than {MaxRepeatedNamespaceCharacters} characters in total"));

            void AddNamespace()
            {
                var (prefix, name) = (reader.Prefix, reader.NamespaceURI);
                if (used.TryAdd(prefix, name) && !(parent is not null && parent.TryGetValue(prefix, out var parentName) && parentName == name))
                {
                    repeatedCharacters += prefix.Length + name.Length;
                }
            }
        }

        return repeatedCharacters;
    }

    /// <summary>Checks the signature of a trusted list, and returns the certificate that made it.</summary>
    /// <param name="document">The list.</param>
    /// <param name="certificates">The certificates the list can be signed with.</param>
    /// <param name="certificateDigests">The SHA-256 digests of the certificates the list can be signed with, in hexadecimal.</param>
    /// <exception cref="CryptographicException">The signature is missing, is not valid, uses an algorithm that is not supported, or is not made with a trusted certificate.</exception>
    [RequiresUnreferencedCode(TrustedListSignature.TrimmingMessage)]
    [RequiresDynamicCode(TrustedListSignature.TrimmingMessage)]
    public static X509Certificate2 Verify(XmlDocument document, IEnumerable<X509Certificate2> certificates, IEnumerable<string> certificateDigests)
    {
        var root = document.DocumentElement ?? throw new CryptographicException("The trusted list has no root element");
        var signatures = document.GetElementsByTagName("Signature", XmlDsigNamespace);
        if (signatures.Count != 1)
            throw new CryptographicException($"The trusted list has {signatures.Count} signatures: it must have one");

        var signatureElement = (XmlElement)signatures[0]!;
        if (!ReferenceEquals(signatureElement.ParentNode, root))
            throw new CryptographicException("The signature of the trusted list is not a child of its root element");

        var signedXml = new SignedXml(document);
        try
        {
            signedXml.LoadXml(signatureElement);
        }
        catch (Exception ex) when (IsInvalidSignatureException(ex))
        {
            throw new CryptographicException("The signature of the trusted list is not valid: " + ex.Message, ex);
        }

        var algorithmUri = signedXml.SignatureMethod;
        var algorithm = TrustedListSignatureAlgorithm.Get(algorithmUri);
        if (algorithm is null && !TrustedListSignatureAlgorithm.IsSupportedBySignedXml(algorithmUri))
            throw new CryptographicException($"The algorithm '{algorithmUri}' of the signature of the trusted list is not supported");

        var signedProperties = CheckReferences(document, root, signatureElement, signedXml);

        // The key information can hold several certificates (a chain): the signer is a pinned one that verifies the signature
        var candidates = GetCertificates(signedXml);
        if (candidates.Count == 0)
            throw new CryptographicException("The signature of the trusted list has no certificate");

        var digests = GetDigests(certificates, certificateDigests);
        var pinned = candidates.FindAll(candidate => digests.Contains(GetDigest(candidate)));
        if (pinned.Count == 0)
            throw new CryptographicException($"The trusted list is signed by '{candidates[0].Subject}', which is not one of the trusted certificates");

        Exception? error = null;
        foreach (var certificate in pinned)
        {
            try
            {
                if (!(algorithm?.Verify(signedXml, certificate) ?? signedXml.CheckSignature(certificate, verifySignatureOnly: true)))
                {
                    error ??= new CryptographicException("The signature of the trusted list is not valid: the list was changed after it was signed");
                    continue;
                }
            }
            catch (Exception ex) when (IsInvalidSignatureException(ex))
            {
                error ??= new CryptographicException("The signature of the trusted list is not valid: " + ex.Message, ex);
                continue;
            }

            if (!IdentifiesCertificate(signedProperties, certificate))
            {
                error = new CryptographicException("The signing certificate property of the signature of the trusted list does not identify the certificate that signed it");
                continue;
            }

            return certificate;
        }

        throw error!;
    }

    // SignedXml reports some malformed signatures (base64 values, empty identifiers, unknown algorithms) with these exceptions
    private static bool IsInvalidSignatureException(Exception exception) => exception is CryptographicException or FormatException or ArgumentException or XmlException or InvalidCastException or NotSupportedException;

    /// <summary>
    /// The references of the signature: the whole document with the enveloped signature transform, and the signed
    /// properties of the signature, each one once, and nothing else.
    /// </summary>
    /// <returns>The signed properties.</returns>
    private static XmlElement CheckReferences(XmlDocument document, XmlElement root, XmlElement signatureElement, SignedXml signedXml)
    {
        var references = signedXml.SignedInfo?.References.OfType<Reference>().ToList() ?? [];
        if (references.Count != 2)
            throw new CryptographicException($"The signature of the trusted list has {references.Count} references: it must sign the list and its signed properties");

        XmlElement? signedProperties = null;
        var signsDocument = false;
        foreach (var reference in references)
        {
            var uri = reference.Uri ?? "";
            if (string.Equals(reference.Type, SignedPropertiesType, StringComparison.Ordinal))
            {
                if (signedProperties is not null || !uri.StartsWith("#", StringComparison.Ordinal))
                    throw new CryptographicException("The signature of the trusted list has an unexpected reference to its signed properties");

                var target = FindUniqueElementById(document, uri[1..]);
                if (target is null || target.LocalName != "SignedProperties" || target.NamespaceURI != XadesNamespace || !IsDescendant(target, signatureElement))
                    throw new CryptographicException("The signed properties of the signature of the trusted list are not in the signature");

                CheckTransforms(reference, allowEnveloped: false);
                signedProperties = target;
                continue;
            }

            // The whole document: an empty URI, or the identifier of the root element
            var isDocument = uri.Length == 0 || (uri.StartsWith("#", StringComparison.Ordinal) && ReferenceEquals(FindUniqueElementById(document, uri[1..]), root));
            if (!isDocument || signsDocument)
                throw new CryptographicException($"The signature of the trusted list has an unexpected reference '{uri}'");

            if (!CheckTransforms(reference, allowEnveloped: true))
                throw new CryptographicException("The reference of the signature of the trusted list to the list has no enveloped signature transform");

            signsDocument = true;
        }

        if (!signsDocument || signedProperties is null)
            throw new CryptographicException("The signature of the trusted list does not sign the list and its signed properties");

        return signedProperties;
    }

    /// <summary>Checks that the transforms of a reference are canonicalizations, or the enveloped signature transform; returns whether it has the latter.</summary>
    private static bool CheckTransforms(Reference reference, bool allowEnveloped)
    {
        var hasEnveloped = false;
        for (var i = 0; i < reference.TransformChain.Count; i++)
        {
            var transform = reference.TransformChain[i];
            switch (transform)
            {
                case XmlDsigEnvelopedSignatureTransform when allowEnveloped:
                    hasEnveloped = true;
                    break;
                case XmlDsigC14NTransform or XmlDsigExcC14NTransform:
                    break;
                default:
                    throw new CryptographicException($"The signature of the trusted list uses the transform '{transform.Algorithm}'");
            }
        }

        return hasEnveloped;
    }

    /// <summary>The element a reference points to, when exactly one element has its identifier (<c>Id</c>, <c>ID</c> or <c>id</c>): a duplicate of a referenced identifier is a signature wrapping attack.</summary>
    private static XmlElement? FindUniqueElementById(XmlDocument document, string id)
    {
        if (id.Length == 0)
            return null;

        XmlElement? result = null;
        foreach (var node in document.SelectNodes("//*[@Id or @ID or @id]")!.OfType<XmlElement>())
        {
            if (node.GetAttribute("Id") == id || node.GetAttribute("ID") == id || node.GetAttribute("id") == id)
            {
                if (result is not null)
                    throw new CryptographicException($"Several elements of the trusted list have the identifier '{id}'");

                result = node;
            }
        }

        return result;
    }

    private static bool IsDescendant(XmlNode node, XmlNode ancestor)
    {
        for (var current = node.ParentNode; current is not null; current = current.ParentNode)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    private static List<X509Certificate2> GetCertificates(SignedXml signedXml)
    {
        var result = new List<X509Certificate2>();
        if (signedXml.KeyInfo is null)
            return result;

        // A certificate that is repeated is checked once: each check canonicalizes the whole list
        var digests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var clause in signedXml.KeyInfo.OfType<KeyInfoX509Data>())
        {
            result.AddRange((clause.Certificates?.OfType<X509Certificate2>() ?? []).Where(certificate => digests.Add(GetDigest(certificate))));
        }

        return result;
    }

    /// <summary>Gets the SHA-256 digest of a certificate, in uppercase hexadecimal.</summary>
    internal static string GetDigest(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));

    /// <summary>Gets the SHA-256 digests of the trusted certificates, in uppercase hexadecimal.</summary>
    private static HashSet<string> GetDigests(IEnumerable<X509Certificate2> certificates, IEnumerable<string> certificateDigests)
    {
        var result = new HashSet<string>(certificates.Select(GetDigest), StringComparer.OrdinalIgnoreCase);
        result.UnionWith(certificateDigests.Select(digest => digest.Replace(":", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal)));
        return result;
    }

    /// <summary>
    /// Whether the signing certificate property of the signed properties (<c>SigningCertificateV2</c>, or
    /// <c>SigningCertificate</c>) has the digest of a certificate (ETSI EN 319 132-1, 5.2.2).
    /// </summary>
    private static bool IdentifiesCertificate(XmlElement signedProperties, X509Certificate2 certificate)
    {
        var namespaces = new XmlNamespaceManager(signedProperties.OwnerDocument.NameTable);
        namespaces.AddNamespace("xades", XadesNamespace);
        namespaces.AddNamespace("ds", XmlDsigNamespace);
        var digests = signedProperties.SelectNodes("xades:SignedSignatureProperties/xades:SigningCertificateV2/xades:Cert/xades:CertDigest | xades:SignedSignatureProperties/xades:SigningCertificate/xades:Cert/xades:CertDigest", namespaces)!;
        foreach (var node in digests.OfType<XmlElement>())
        {
            var method = (node.SelectSingleNode("ds:DigestMethod", namespaces) as XmlElement)?.GetAttribute("Algorithm");
            var value = node.SelectSingleNode("ds:DigestValue", namespaces)?.InnerText.Trim();
            HashAlgorithmName? hashAlgorithm = method switch
            {
                "http://www.w3.org/2000/09/xmldsig#sha1" => HashAlgorithmName.SHA1,
                "http://www.w3.org/2001/04/xmlenc#sha256" => HashAlgorithmName.SHA256,
                "http://www.w3.org/2001/04/xmldsig-more#sha384" => HashAlgorithmName.SHA384,
                "http://www.w3.org/2001/04/xmlenc#sha512" => HashAlgorithmName.SHA512,
                _ => null,
            };
            if (hashAlgorithm is not { } hash || value is null)
                continue;

            try
            {
                if (Convert.FromBase64String(value).AsSpan().SequenceEqual(CryptographicOperations.HashData(hash, certificate.RawData)))
                    return true;
            }
            catch (FormatException)
            {
            }
        }

        return false;
    }
}
