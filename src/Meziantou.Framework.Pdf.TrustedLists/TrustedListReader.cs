using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml;
using System.Xml.Linq;

namespace Meziantou.Framework.Pdf.TrustedLists;

/// <summary>Reads the elements of a trusted list (ETSI TS 119 612 v2): its scheme information, its pointers to other lists, and its trust services.</summary>
internal static class TrustedListReader
{
    public const int MaxListSize = 64 * 1024 * 1024;
    private const int MaxCriteriaDepth = 16;

    public static readonly XNamespace Tsl = "http://uri.etsi.org/02231/v2#";
    public static readonly XNamespace AdditionalTypes = "http://uri.etsi.org/02231/v2/additionaltypes#";
    public static readonly XNamespace Qualifications = "http://uri.etsi.org/TrstSvc/SvcInfoExt/eSigDir-1999-93-EC-TrustedList/#";
    public static readonly XNamespace Xades = "http://uri.etsi.org/01903/v1.3.2#";

    /// <summary>Reads a trusted list.</summary>
    /// <exception cref="InvalidDataException">The document is not a trusted list.</exception>
    public static PdfTrustedList Read(byte[] data)
    {
        XDocument xml;
        try
        {
            TrustedListSignature.CheckShape(data);
            using var reader = TrustedListSignature.CreateReader(data);
            xml = XDocument.Load(reader);
        }
        catch (Exception ex) when (ex is XmlException or ArgumentException)
        {
            throw new InvalidDataException("The trusted list is not well-formed XML: " + ex.Message, ex);
        }

        var root = xml.Root;
        if (root is null || root.Name != Tsl + "TrustServiceStatusList")
            throw new InvalidDataException("The document is not a trusted list: its root element is not TrustServiceStatusList");

        var scheme = root.Element(Tsl + "SchemeInformation") ?? throw new InvalidDataException("The trusted list has no scheme information");
        var territory = Text(scheme.Element(Tsl + "SchemeTerritory"));
        var sequenceNumber = int.TryParse(Text(scheme.Element(Tsl + "TSLSequenceNumber")), NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : 0;
        var pointers = new List<PdfTrustedListPointer>();
        foreach (var pointer in scheme.Element(Tsl + "PointersToOtherTSL")?.Elements(Tsl + "OtherTSLPointer") ?? [])
        {
            var location = Text(pointer.Element(Tsl + "TSLLocation"));
            if (location is null || !Uri.TryCreate(location, UriKind.Absolute, out var uri))
                continue;

            var information = pointer.Element(Tsl + "AdditionalInformation")?.Elements(Tsl + "OtherInformation").ToList() ?? [];
            pointers.Add(new PdfTrustedListPointer(
                uri,
                information.Select(item => Text(item.Element(Tsl + "SchemeTerritory"))).FirstOrDefault(item => item is not null),
                information.Select(item => Text(item.Element(AdditionalTypes + "MimeType"))).FirstOrDefault(item => item is not null),
                information.Select(item => Text(item.Element(Tsl + "TSLType"))).FirstOrDefault(item => item is not null),
                ReadCertificates(pointer.Element(Tsl + "ServiceDigitalIdentities")?.Elements(Tsl + "ServiceDigitalIdentity") ?? [])));
        }

        var services = new List<PdfTrustService>();
        foreach (var provider in root.Element(Tsl + "TrustServiceProviderList")?.Elements(Tsl + "TrustServiceProvider") ?? [])
        {
            var providerName = Name(provider.Element(Tsl + "TSPInformation")?.Element(Tsl + "TSPName"));
            foreach (var service in provider.Element(Tsl + "TSPServices")?.Elements(Tsl + "TSPService") ?? [])
            {
                var information = service.Element(Tsl + "ServiceInformation");
                if (information is null || ReadState(information) is not { } current)
                    continue;

                var history = new List<TrustServiceState>();
                foreach (var instance in service.Element(Tsl + "ServiceHistory")?.Elements(Tsl + "ServiceHistoryInstance") ?? [])
                {
                    if (ReadState(instance) is { } state)
                    {
                        history.Add(state);
                    }
                }

                services.Add(new PdfTrustService(providerName, territory, current, history));
            }
        }

        return new PdfTrustedList(
            data,
            territory,
            sequenceNumber,
            Text(scheme.Element(Tsl + "TSLType")),
            Name(scheme.Element(Tsl + "SchemeOperatorName")),
            Date(scheme.Element(Tsl + "ListIssueDateTime")),
            Date(scheme.Element(Tsl + "NextUpdate")?.Element(Tsl + "dateTime")),
            pointers,
            services);
    }

    private static TrustServiceState? ReadState(XElement information)
    {
        var type = Text(information.Element(Tsl + "ServiceTypeIdentifier"));
        var status = Text(information.Element(Tsl + "ServiceStatus"));
        if (type is null || status is null)
            return null;

        var additionalInformation = new List<string>();
        var qualifications = new List<TrustServiceQualification>();
        foreach (var extension in information.Element(Tsl + "ServiceInformationExtensions")?.Elements(Tsl + "Extension") ?? [])
        {
            if (Text(extension.Element(Tsl + "AdditionalServiceInformation")?.Element(Tsl + "URI")) is { } uri)
            {
                additionalInformation.Add(uri);
            }

            foreach (var element in extension.Element(Qualifications + "Qualifications")?.Elements(Qualifications + "QualificationElement") ?? [])
            {
                var qualifiers = element.Element(Qualifications + "Qualifiers")?.Elements(Qualifications + "Qualifier")
                    .Select(item => (string?)item.Attribute("uri"))
                    .OfType<string>()
                    .ToList() ?? [];
                if (qualifiers.Count > 0)
                {
                    qualifications.Add(new TrustServiceQualification(qualifiers, element.Element(Qualifications + "CriteriaList")));
                }
            }
        }

        var certificates = ReadCertificates(information.Elements(Tsl + "ServiceDigitalIdentity"));
        var keyIdentifiers = ReadKeyIdentifiers(information.Elements(Tsl + "ServiceDigitalIdentity"));
        return new TrustServiceState(type, status, Date(information.Element(Tsl + "StatusStartingTime")), Name(information.Element(Tsl + "ServiceName")), additionalInformation, qualifications, certificates, keyIdentifiers);
    }

    private static List<byte[]> ReadKeyIdentifiers(IEnumerable<XElement> identities)
    {
        var result = new List<byte[]>();
        foreach (var value in identities.Elements(Tsl + "DigitalId").Select(item => Text(item.Element(Tsl + "X509SKI"))).OfType<string>())
        {
            try
            {
                result.Add(Convert.FromBase64String(value));
            }
            catch (FormatException)
            {
                // An identifier that cannot be read identifies nothing
            }
        }

        return result;
    }

    private static List<X509Certificate2> ReadCertificates(IEnumerable<XElement> identities)
    {
        var result = new List<X509Certificate2>();
        var digests = new HashSet<string>(StringComparer.Ordinal);
        foreach (var identity in identities)
        {
            foreach (var value in identity.Elements(Tsl + "DigitalId").Select(item => Text(item.Element(Tsl + "X509Certificate"))).OfType<string>())
            {
                try
                {
                    var certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(value));

                    // macOS decodes a certificate when its properties are first read: without this, a malformed one throws in the lookups
                    _ = certificate.SubjectName;
                    if (digests.Add(TrustedListSignature.GetDigest(certificate)))
                    {
                        result.Add(certificate);
                    }
                }
                catch (Exception ex) when (ex is FormatException or CryptographicException)
                {
                    // A certificate that cannot be read identifies nothing
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Whether a list of criteria of a qualification applies to a certificate (ETSI TS 119 612, 5.5.9.2.2): its
    /// <c>assert</c> is <c>all</c>, <c>atLeastOne</c> or <c>none</c> of its key usages, policy sets and nested lists;
    /// <see langword="null"/> when the result depends on a criterion the library does not evaluate.
    /// </summary>
    public static bool? Matches(XElement? criteria, X509Certificate2 certificate, int depth = 0)
    {
        if (criteria is null)
            return true;

        if (depth > MaxCriteriaDepth)
            return null;

        var results = new List<bool?>();
        foreach (var criterion in criteria.Elements())
        {
            if (criterion.Name == Qualifications + "KeyUsage")
            {
                // The criterion needs the extension: a certificate without it does not match, even when the bits are expected to be false
                var bits = criterion.Elements(Qualifications + "KeyUsageBit").Select(bit => (Flag: GetKeyUsage((string?)bit.Attribute("name")), Expected: bit.Value.Trim() is "true" or "1")).ToList();
                results.Add(!CertificateHelpers.TryGetKeyUsages(certificate, out var usages) ? null
                    : usages is not { } flags ? false
                    : bits.Exists(bit => bit.Flag is null) ? null
                    : bits.TrueForAll(bit => flags.HasFlag(bit.Flag!.Value) == bit.Expected));
            }
            else if (criterion.Name == Qualifications + "PolicySet")
            {
                var identifiers = criterion.Elements(Qualifications + "PolicyIdentifier").Select(item => Text(item.Element(Xades + "Identifier"))).ToList();
                results.Add(!CertificateHelpers.TryGetPolicies(certificate, out var policies) ? null
                    : policies is null ? false
                    : identifiers.Contains(null) ? null
                    : identifiers.TrueForAll(identifier => policies.Contains(identifier!.StartsWith("urn:oid:", StringComparison.Ordinal) ? identifier[8..] : identifier)));
            }
            else if (criterion.Name == Qualifications + "CriteriaList")
            {
                results.Add(Matches(criterion, certificate, depth + 1));
            }
            else if (criterion.Name.Namespace != Qualifications || criterion.Name.LocalName != "Description")
            {
                // A criterion the library does not evaluate: its result is unknown
                results.Add(null);
            }
        }

        return ((string?)criteria.Attribute("assert")) switch
        {
            "all" => results.Contains(false) ? false : results.Contains(null) ? null : true,
            "none" => results.Contains(true) ? false : results.Contains(null) ? null : true,
            _ => results.Contains(true) ? true : results.Contains(null) ? null : false,
        };
    }

    private static X509KeyUsageFlags? GetKeyUsage(string? name) => name switch
    {
        "digitalSignature" => X509KeyUsageFlags.DigitalSignature,
        "nonRepudiation" or "contentCommitment" => X509KeyUsageFlags.NonRepudiation,
        "keyEncipherment" => X509KeyUsageFlags.KeyEncipherment,
        "dataEncipherment" => X509KeyUsageFlags.DataEncipherment,
        "keyAgreement" => X509KeyUsageFlags.KeyAgreement,
        "keyCertSign" => X509KeyUsageFlags.KeyCertSign,
        "crlSign" => X509KeyUsageFlags.CrlSign,
        "encipherOnly" => X509KeyUsageFlags.EncipherOnly,
        "decipherOnly" => X509KeyUsageFlags.DecipherOnly,
        _ => null,
    };

    private static string? Text(XElement? element)
    {
        var value = element?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    /// <summary>A multilingual name: the English one, else the first one.</summary>
    private static string? Name(XElement? names)
    {
        var items = names?.Elements(Tsl + "Name").ToList() ?? [];
        var english = items.Find(item => string.Equals((string?)item.Attribute(XNamespace.Xml + "lang"), "en", StringComparison.OrdinalIgnoreCase));
        return Text(english ?? items.FirstOrDefault());
    }

    private static DateTimeOffset? Date(XElement? element)
    {
        if (Text(element) is not { } value)
            return null;

        try
        {
            return XmlConvert.ToDateTimeOffset(value);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
