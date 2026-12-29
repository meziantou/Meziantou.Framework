namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The certificates and the revocation evidence that validate one signature: the content of its VRI dictionary (ISO 32000-2, 12.8.4.4).</summary>
internal sealed class ValidationDataSet
{
    private readonly HashSet<byte[]> _certificates = new(ByteArrayComparer.Instance);
    private readonly HashSet<byte[]> _crls = new(ByteArrayComparer.Instance);
    private readonly HashSet<byte[]> _ocsps = new(ByteArrayComparer.Instance);

    public List<byte[]> Certificates { get; } = [];

    public List<byte[]> CertificateRevocationLists { get; } = [];

    public List<byte[]> OcspResponses { get; } = [];

    public void AddCertificate(byte[] data) => Add(Certificates, _certificates, data);

    public void AddCertificateRevocationList(byte[] data) => Add(CertificateRevocationLists, _crls, data);

    public void AddOcspResponse(byte[] data) => Add(OcspResponses, _ocsps, data);

    private static void Add(List<byte[]> list, HashSet<byte[]> values, byte[] data)
    {
        if (values.Add(data))
        {
            list.Add(data);
        }
    }
}
