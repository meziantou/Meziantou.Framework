using System.Globalization;
using System.Text;

namespace Meziantou.Framework.Email.Storage;

/// <summary>A message of an mbox file, with the <c>From </c> line that starts it.</summary>
public sealed class MboxMessage
{
    internal MboxMessage(string fromLine, long offset, ReadOnlyMemory<byte> content, MimeReadOptions options)
    {
        FromLine = fromLine;
        Offset = offset;
        Content = content;
        _options = options;
        (Sender, Date) = MboxFromLine.Parse(fromLine);
    }

    private readonly MimeReadOptions _options;
    private MimeMessage? _message;

    /// <summary>Gets the <c>From </c> line that starts the message, without its line break.</summary>
    public string FromLine { get; }

    /// <summary>Gets the address of the envelope sender, the first word of the <c>From </c> line.</summary>
    public string? Sender { get; }

    /// <summary>Gets the date of the <c>From </c> line, when it has one in the format of <c>asctime</c> (<c>Mon Jan  5 09:00:00 2026</c>), in UTC.</summary>
    public DateTimeOffset? Date { get; }

    /// <summary>Gets the position of the <c>From </c> line in the file.</summary>
    public long Offset { get; }

    /// <summary>Gets the bytes of the message, unescaped, without the <c>From </c> line.</summary>
    public ReadOnlyMemory<byte> Content { get; }

    /// <summary>Gets the message, read when it is first accessed.</summary>
    /// <exception cref="EmailResourceLimitException">The message exceeds a limit of <see cref="MboxReadOptions.MessageOptions"/>.</exception>
    public MimeMessage Message => _message ??= MimeMessage.Load(Content, _options);

    /// <summary>
    /// Gets the flags Thunderbird keeps in the headers of the message (<c>X-Mozilla-Status</c> and <c>X-Mozilla-Status2</c>), or
    /// <see langword="null"/> when the message does not have them. Thunderbird does not remove a deleted message from the file
    /// until the folder is compacted: the message has the flag <see cref="ThunderbirdMessageFlags.Expunged"/>.
    /// </summary>
    public ThunderbirdMessageFlags? ThunderbirdFlags => GetThunderbirdFlags(Content.Span);

    private static ThunderbirdMessageFlags? GetThunderbirdFlags(ReadOnlySpan<byte> content)
    {
        // The header has the 16 low bits of the flags, and the second one the 16 high bits, both in hexadecimal
        uint? low = null;
        uint? high = null;
        while (!content.IsEmpty)
        {
            var end = content.IndexOf((byte)'\n');
            var line = (end < 0 ? content : content[..end]).TrimEnd((byte)'\r');
            content = end < 0 ? [] : content[(end + 1)..];
            if (line.IsEmpty)
            {
                break;
            }

            if (TryGetHeaderValue(line, "X-Mozilla-Status"u8, out var value))
            {
                low ??= ParseFlags(value);
            }
            else if (TryGetHeaderValue(line, "X-Mozilla-Status2"u8, out value))
            {
                high ??= ParseFlags(value);
            }
        }

        if (low is null && high is null)
        {
            return null;
        }

        return (ThunderbirdMessageFlags)(((low ?? 0) & 0xFFFF) | ((high ?? 0) & 0xFFFF0000));
    }

    private static uint? ParseFlags(ReadOnlySpan<byte> value) => uint.TryParse(value, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var flags) ? flags : null;

    /// <summary>Gets the value of a header line that has a name, without decoding it.</summary>
    internal static bool TryGetHeaderValue(ReadOnlySpan<byte> line, ReadOnlySpan<byte> name, out ReadOnlySpan<byte> value)
    {
        if (line.Length > name.Length && line[name.Length] == ':' && Ascii.EqualsIgnoreCase(line[..name.Length], name))
        {
            value = line[(name.Length + 1)..].Trim(" \t"u8);
            return true;
        }

        value = default;
        return false;
    }

    /// <summary>Returns the <c>From </c> line.</summary>
    /// <returns>The <c>From </c> line.</returns>
    public override string ToString() => FromLine;
}
