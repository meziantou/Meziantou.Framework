using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsClient.Response.Records;

/// <summary>
/// The octets of a text field, and the text they are decoded to as UTF-8, on demand. DNS gives no encoding to these
/// fields (RFC 1035 section 3.3), so the text loses the sequences that are not valid.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct DnsCharacterString
{
    private ReadOnlyMemory<byte> _bytes;
    private string? _text;

    public ReadOnlyMemory<byte> Bytes
    {
        readonly get => _bytes;
        set
        {
            _bytes = value;
            _text = null;
        }
    }

    public string Text
    {
        get => _text ??= Encoding.UTF8.GetString(_bytes.Span);
        set
        {
            _bytes = Encoding.UTF8.GetBytes(value);
            _text = value;
        }
    }
}
