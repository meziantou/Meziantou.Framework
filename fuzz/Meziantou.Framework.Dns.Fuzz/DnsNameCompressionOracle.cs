using System.Runtime.InteropServices;
using Meziantou.Framework.DnsServer.Protocol;
using Meziantou.Framework.DnsServer.Protocol.Wire;

namespace Meziantou.Framework.DnsFuzz;

/// <summary>
/// The domain name encoding of the server's <see cref="DnsWireWriter"/> before its name table was pooled: a dictionary of
/// the suffixes written so far, compared with <see cref="StringComparer.OrdinalIgnoreCase"/>. The writer must produce the
/// same bytes and throw the same exceptions.
/// </summary>
internal sealed class DnsNameCompressionOracle
{
    private const int MaxLabelLength = 63;
    private const int MaxPointerOffset = 0x3FFF;

    private readonly List<byte> _buffer = [];
    private readonly Dictionary<string, int> _nameOffsets = new(StringComparer.OrdinalIgnoreCase);

    public int Position => _buffer.Count;

    /// <summary>The suffixes written so far, and their offsets.</summary>
    public IReadOnlyDictionary<string, int> NameOffsets => _nameOffsets;

    /// <summary>Returns the suffixes of <paramref name="name"/> that <see cref="WriteDomainName"/> looks up, from the longest.</summary>
    /// <remarks>The suffixes are slices of the name: a copy of each one would be quadratic in the length of the name.</remarks>
    public static IEnumerable<ReadOnlyMemory<char>> GetSuffixes(string name)
    {
        var remaining = name.EndsWith('.', StringComparison.Ordinal) ? name.AsMemory(0, name.Length - 1) : name.AsMemory();
        while (remaining.Length > 0)
        {
            yield return remaining;
            var separatorIndex = remaining.Span.IndexOf('.');
            remaining = separatorIndex < 0 ? default : remaining[(separatorIndex + 1)..];
        }
    }

    public ReadOnlySpan<byte> WrittenSpan => CollectionsMarshal.AsSpan(_buffer);

    public void WriteBytes(ReadOnlySpan<byte> data) => _buffer.AddRange(data);

    public void WriteDomainName(string name, bool compress)
    {
        var span = name.AsSpan();
        if (span.Length > 0 && span[^1] == '.')
        {
            span = span[..^1];
        }

        if (span.IsEmpty)
        {
            _buffer.Add(0);
            return;
        }

        var encodedLength = 1;
        var remaining = span;
        while (!remaining.IsEmpty)
        {
            if (compress)
            {
                var key = remaining.ToString();
                if (_nameOffsets.TryGetValue(key, out var matchOffset))
                {
                    EnsureDomainNameLength(name, encodedLength + 2);
                    _buffer.Add((byte)(0xC0 | (matchOffset >> 8)));
                    _buffer.Add((byte)matchOffset);
                    return;
                }

                if (_buffer.Count <= MaxPointerOffset)
                {
                    _nameOffsets[key] = _buffer.Count;
                }
            }

            var separatorIndex = remaining.IndexOf('.');
            ReadOnlySpan<char> label;
            if (separatorIndex < 0)
            {
                label = remaining;
                remaining = [];
            }
            else
            {
                label = remaining[..separatorIndex];
                remaining = remaining[(separatorIndex + 1)..];
            }

            if (label.IsEmpty || label.Length > MaxLabelLength)
                throw new DnsProtocolException($"Invalid domain name label length: {label.Length}. Labels must be between 1 and {MaxLabelLength} bytes.");

            if (!Ascii.IsValid(label))
                throw new DnsProtocolException($"Domain name '{name}' contains non-ASCII characters. Convert internationalized names to their punycode (IDNA) form before encoding them.");

            encodedLength += label.Length + 1;
            EnsureDomainNameLength(name, encodedLength);

            _buffer.Add((byte)label.Length);
            foreach (var c in label)
            {
                _buffer.Add((byte)c);
            }
        }

        _buffer.Add(0);
    }

    private static void EnsureDomainNameLength(string name, int encodedLength)
    {
        if (encodedLength > DnsWireReader.MaxDomainNameLength)
            throw new DnsProtocolException($"Domain name '{name}' exceeds the maximum encoded length of {DnsWireReader.MaxDomainNameLength} bytes.");
    }
}
