namespace Meziantou.Framework.Win32;

/// <summary>Represents the zone information stored in a Zone.Identifier alternate data stream.</summary>
/// <remarks>
/// The values are the ones the stream records, not the zone Windows assigns to the file.
/// Use <see cref="MarkOfTheWeb.GetFileZone(string)"/> or <see cref="MarkOfTheWeb.IsUntrusted(string)"/> to make a security decision.
/// </remarks>
public sealed class ZoneIdentifier
{
    private const string SectionName = "ZoneTransfer";

    private ZoneIdentifier(UrlZone zone, string? referrerUrl, string? hostUrl)
    {
        Zone = zone;
        ReferrerUrl = referrerUrl;
        HostUrl = hostUrl;
    }

    /// <summary>Gets the zone recorded by the <c>ZoneId</c> entry, or <see cref="UrlZone.Invalid"/> when there is no usable entry.</summary>
    /// <remarks>The value can be a custom zone, numbered 1000 and above, that has no named <see cref="UrlZone"/> member.</remarks>
    public UrlZone Zone { get; }

    /// <summary>Gets the URL of the page that linked to the file, or <see langword="null"/> when the stream does not record one.</summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings")]
    public string? ReferrerUrl { get; }

    /// <summary>Gets the URL the file was downloaded from, or <see langword="null"/> when the stream does not record one.</summary>
    [SuppressMessage("Design", "CA1056:URI-like properties should not be strings")]
    public string? HostUrl { get; }

    /// <summary>Parses the content of a Zone.Identifier alternate data stream.</summary>
    /// <param name="content">The content of the stream, as returned by <see cref="MarkOfTheWeb.GetFileZoneContent(string)"/>.</param>
    /// <returns>The zone information found in the <c>[ZoneTransfer]</c> section.</returns>
    /// <remarks>
    /// Section and key names are case-insensitive, and whitespace around keys and values is ignored.
    /// An entry that is repeated with different values is ambiguous, so it is reported as absent.
    /// Lines end at a carriage return or a line feed, as Windows reads the stream: other characters that some
    /// editors show as a line break, such as a form feed or <c>U+2028</c>, are part of the line.
    /// </remarks>
    public static ZoneIdentifier Parse(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        var zoneId = default(Entry);
        var referrerUrl = default(Entry);
        var hostUrl = default(Entry);

        var isInSection = false;
        var remaining = content.AsSpan().TrimStart('\uFEFF');
        while (!remaining.IsEmpty)
        {
            // Windows ends a line at '\r' or '\n' only. MemoryExtensions.EnumerateLines also ends one at '\f', U+0085,
            // U+2028 and U+2029, so a URL holding one of them would add entries that Windows does not read.
            // A "\r\n" pair leaves an empty line, which is skipped like any blank line.
            var endOfLine = remaining.IndexOfAny('\r', '\n');
            ReadOnlySpan<char> rawLine;
            if (endOfLine < 0)
            {
                rawLine = remaining;
                remaining = [];
            }
            else
            {
                rawLine = remaining[..endOfLine];
                remaining = remaining[(endOfLine + 1)..];
            }

            var line = rawLine.Trim();
            if (line.IsEmpty || line[0] is ';')
                continue;

            if (line[0] is '[')
            {
                isInSection = line[^1] is ']' && line[1..^1].Trim().Equals(SectionName, StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!isInSection)
                continue;

            var separatorIndex = line.IndexOf('=');
            if (separatorIndex < 0)
                continue;

            var key = line[..separatorIndex].Trim();
            var value = line[(separatorIndex + 1)..].Trim();
            if (key.Equals("ZoneId", StringComparison.OrdinalIgnoreCase))
            {
                zoneId.Add(value);
            }
            else if (key.Equals("ReferrerUrl", StringComparison.OrdinalIgnoreCase))
            {
                referrerUrl.Add(value);
            }
            else if (key.Equals("HostUrl", StringComparison.OrdinalIgnoreCase))
            {
                hostUrl.Add(value);
            }
        }

        var zone = int.TryParse(zoneId.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var zoneValue) ? (UrlZone)zoneValue : UrlZone.Invalid;
        return new ZoneIdentifier(zone, referrerUrl.Value, hostUrl.Value);
    }

    /// <summary>Creates the content of the Zone.Identifier stream that <see cref="MarkOfTheWeb.SetFileZone(string, UrlZone, string?, string?)"/> writes.</summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="zone"/> is not one of <see cref="UrlZone.LocalMachine"/>, <see cref="UrlZone.Intranet"/>, <see cref="UrlZone.Trusted"/>, <see cref="UrlZone.Internet"/>, or <see cref="UrlZone.Untrusted"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="referrerUrl"/> or <paramref name="hostUrl"/> contains a carriage return, a line feed, or a null character.</exception>
    internal static string CreateContent(UrlZone zone, string? referrerUrl, string? hostUrl)
    {
        // Windows ignores a ZoneId it cannot interpret, so writing one would report success while leaving
        // the file effectively unmarked. UrlZone.Invalid is a "could not determine" result, not a zone.
        if (zone is < UrlZone.LocalMachine or > UrlZone.Untrusted)
            throw new ArgumentOutOfRangeException(nameof(zone), zone, "The zone must be a defined URL zone other than UrlZone.Invalid.");

        EnsureSingleLine(referrerUrl, nameof(referrerUrl));
        EnsureSingleLine(hostUrl, nameof(hostUrl));

        var content = new StringBuilder();
        content.Append("[" + SectionName + "]\r\n");
        content.Append("ZoneId=").Append(((int)zone).ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        if (!string.IsNullOrEmpty(referrerUrl))
        {
            content.Append("ReferrerUrl=").Append(referrerUrl).Append("\r\n");
        }

        if (!string.IsNullOrEmpty(hostUrl))
        {
            content.Append("HostUrl=").Append(hostUrl).Append("\r\n");
        }

        return content.ToString();
    }

    // Zone.Identifier is an INI-shaped stream and Windows resolves a repeated key to its last occurrence.
    // A URL containing a line break would let the caller append arbitrary entries, including a second
    // ZoneId that silently overrides the requested zone. The characters rejected here are the ones that end
    // a line for Parse and for Windows: keep them in sync.
    private static void EnsureSingleLine(string? url, string parameterName)
    {
        if (url is not null && url.AsSpan().ContainsAny('\r', '\n', '\0'))
            throw new ArgumentException("The URL cannot contain a carriage return, a line feed, or a null character.", parameterName);
    }

    private struct Entry
    {
        private string? _value;
        private bool _isAmbiguous;

        /// <summary>Gets the value of the entry, or <see langword="null"/> when it is absent, empty, or ambiguous.</summary>
        public readonly string? Value => string.IsNullOrEmpty(_value) ? null : _value;

        public void Add(ReadOnlySpan<char> value)
        {
            if (_isAmbiguous)
                return;

            if (_value is null)
            {
                _value = value.ToString();
            }
            else if (!value.SequenceEqual(_value))
            {
                _value = null;
                _isAmbiguous = true;
            }
        }
    }
}
