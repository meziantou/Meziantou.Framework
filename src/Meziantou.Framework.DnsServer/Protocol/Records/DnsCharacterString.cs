using System.Runtime.InteropServices;

namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>
/// The value of a character string of a record: a sequence of octets that applications mostly use as a text. It is set
/// either as a text or as octets, and each view is computed from the one that was set, so the octets that are not valid
/// UTF-8 are kept.
/// </summary>
[StructLayout(LayoutKind.Auto)]
internal struct DnsCharacterString
{
    private readonly bool _isText;
    private readonly ReadOnlyMemory<byte> _bytes;

    // The value itself when it was set as a text, or a cache of the decoded octets. Records can be encoded and read
    // concurrently: a reference is written atomically, and every thread would write an equal string.
    private string? _text;

    public DnsCharacterString(string text)
    {
        _isText = true;
        _text = text;
    }

    public DnsCharacterString(ReadOnlyMemory<byte> bytes)
    {
        _bytes = bytes;
    }

    public string Text => _text ??= Encoding.UTF8.GetString(_bytes.Span);

    public readonly ReadOnlyMemory<byte> Bytes => _isText ? Encoding.UTF8.GetBytes(_text!) : _bytes;

    /// <summary>Gets the text when the value was set as a text, or <see langword="null"/> when it was set as octets: the encoder then writes <see cref="Bytes"/> as is.</summary>
    public readonly string? TextValue => _isText ? _text : null;
}
