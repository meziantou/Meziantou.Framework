using System.Collections;

namespace Meziantou.Framework.DnsServer.Protocol.Records;

/// <summary>Represents a DNS TXT record (RFC 1035).</summary>
public sealed class DnsTxtRecordData : DnsResourceRecordData
{
    // Exactly one of them is set: the other view is computed from it
    private IReadOnlyList<string>? _text = [];
    private IReadOnlyList<ReadOnlyMemory<byte>>? _textBytes;

    /// <summary>
    /// Gets or sets the text strings, encoded in UTF-8. This is another view of <see cref="TextBytes"/>: setting one
    /// replaces the other. In a decoded record, the octets that are not valid UTF-8 are replaced with U+FFFD: use
    /// <see cref="TextBytes"/> to get them.
    /// </summary>
    public IReadOnlyList<string> Text
    {
        get => _text ?? new ListView<ReadOnlyMemory<byte>, string>(_textBytes!, static bytes => Encoding.UTF8.GetString(bytes.Span));
        set
        {
            _text = value;
            _textBytes = null;
        }
    }

    /// <summary>
    /// Gets or sets the octets of the strings, at most 255 for each of them. This is another view of <see cref="Text"/>:
    /// setting one replaces the other.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>> TextBytes
    {
        get => _textBytes ?? new ListView<string, ReadOnlyMemory<byte>>(_text!, static text => Encoding.UTF8.GetBytes(text));
        set
        {
            _textBytes = value;
            _text = null;
        }
    }

    /// <summary>Gets the strings when they were set as texts, or <see langword="null"/> when they were set as octets.</summary>
    internal IReadOnlyList<string>? TextValue => _text;

    /// <summary>Converts the items when they are read, so that the view always matches the list, which its owner can modify.</summary>
    private sealed class ListView<TSource, TResult>(IReadOnlyList<TSource> source, Func<TSource, TResult> convert) : IReadOnlyList<TResult>
    {
        public TResult this[int index] => convert(source[index]);

        public int Count => source.Count;

        public IEnumerator<TResult> GetEnumerator() => source.Select(convert).GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
