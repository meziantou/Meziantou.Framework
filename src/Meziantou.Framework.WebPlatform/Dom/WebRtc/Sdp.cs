using System.Globalization;
using System.Text;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>A line of a session description (https://www.rfc-editor.org/rfc/rfc8866#section-5): <c>&lt;type&gt;=&lt;value&gt;</c>.</summary>
internal sealed record SdpLine(char Type, string Value)
{
    /// <summary>The name of an attribute line (<c>a=name:value</c>), or null for another line.</summary>
    public string? AttributeName => Type == 'a' ? (Value.IndexOf(':', StringComparison.Ordinal) is var index and >= 0 ? Value[..index] : Value) : null;

    /// <summary>The value of an attribute line (<c>a=name:value</c>), or null when the attribute has no value.</summary>
    public string? AttributeValue => Type == 'a' && Value.IndexOf(':', StringComparison.Ordinal) is var index and >= 0 ? Value[(index + 1)..] : null;

    public static SdpLine Attribute(string name, string? value = null) => new('a', value is null ? name : name + ":" + value);

    public override string ToString() => Type + "=" + Value;
}

/// <summary>
/// A media description of a session description (https://www.rfc-editor.org/rfc/rfc8866#section-5.14): the <c>m=</c> line
/// and the lines that follow it.
/// </summary>
internal sealed class SdpMediaSection
{
    public SdpMediaSection(string media, int port, string protocol, IEnumerable<string> formats)
    {
        Media = media;
        Port = port;
        Protocol = protocol;
        Formats = [.. formats];
    }

    /// <summary>The media type (<c>audio</c>, <c>video</c>, <c>application</c>...).</summary>
    public string Media { get; set; }

    /// <summary>The port (0 for a rejected media description).</summary>
    public int Port { get; set; }

    /// <summary>The number of ports of the <c>&lt;port&gt;/&lt;number of ports&gt;</c> syntax, if any.</summary>
    public int? PortCount { get; set; }

    /// <summary>The transport protocol (e.g. <c>UDP/TLS/RTP/SAVPF</c>).</summary>
    public string Protocol { get; set; }

    /// <summary>The media formats (the RTP payload types, or e.g. <c>webrtc-datachannel</c>).</summary>
    public List<string> Formats { get; }

    /// <summary>The lines that follow the <c>m=</c> line (<c>c=</c>, <c>b=</c>, <c>a=</c>...).</summary>
    public List<SdpLine> Lines { get; } = [];

    /// <summary>The 1-based number of the <c>m=</c> line in the parsed description, or 0.</summary>
    public int LineNumber { get; init; }

    public string? GetAttribute(string name)
    {
        foreach (var line in Lines)
        {
            if (line.AttributeName == name)
                return line.AttributeValue ?? "";
        }

        return null;
    }

    public bool HasAttribute(string name) => GetAttribute(name) is not null;

    public IEnumerable<string> GetAttributes(string name)
    {
        foreach (var line in Lines)
        {
            if (line.AttributeName == name)
                yield return line.AttributeValue ?? "";
        }
    }

    public void AddAttribute(string name, string? value = null) => Lines.Add(SdpLine.Attribute(name, value));

    public void RemoveAttributes(string name) => Lines.RemoveAll(line => line.AttributeName == name);

    public string FormatMediaLine()
    {
        var builder = new StringBuilder();
        builder.Append(Media).Append(' ').Append(Port.ToString(CultureInfo.InvariantCulture));
        if (PortCount is { } count)
        {
            builder.Append('/').Append(count.ToString(CultureInfo.InvariantCulture));
        }

        builder.Append(' ').Append(Protocol);
        foreach (var format in Formats)
        {
            builder.Append(' ').Append(format);
        }

        return builder.ToString();
    }
}

/// <summary>
/// A session description of the Session Description Protocol (https://www.rfc-editor.org/rfc/rfc8866), as WebRTC uses it
/// (https://www.rfc-editor.org/rfc/rfc8829): the session-level lines, then the media descriptions. The parser checks the
/// syntax of the lines (<c>&lt;type&gt;=&lt;value&gt;</c>, the version, the origin and the media lines) and keeps the other
/// lines as they are; the serialization uses CRLF line endings.
/// </summary>
internal sealed class SdpDescription
{
    /// <summary>The session-level lines, from the <c>v=</c> line to the first <c>m=</c> line.</summary>
    public List<SdpLine> SessionLines { get; } = [];

    /// <summary>The media descriptions.</summary>
    public List<SdpMediaSection> Media { get; } = [];

    /// <summary>
    /// Indicates whether a value is a non-empty sequence of ASCII digits. The number parsers of .NET accept trailing NUL
    /// characters even with <see cref="NumberStyles.None"/> ("9\0" parses to 9), so the numbers of the SDP lines are checked
    /// with this method before being parsed.
    /// </summary>
    internal static bool IsDecimal(string value) => value.Length > 0 && value.All(char.IsAsciiDigit);

    public string? GetSessionAttribute(string name)
    {
        foreach (var line in SessionLines)
        {
            if (line.AttributeName == name)
                return line.AttributeValue ?? "";
        }

        return null;
    }

    public IEnumerable<string> GetSessionAttributes(string name)
    {
        foreach (var line in SessionLines)
        {
            if (line.AttributeName == name)
                yield return line.AttributeValue ?? "";
        }
    }

    /// <summary>
    /// Parses a session description. Returns null and the 1-based number of the first invalid line (0 when a required line is
    /// missing) when the text is not a valid session description.
    /// </summary>
    public static SdpDescription? Parse(string text, out int errorLine)
    {
        ArgumentNullException.ThrowIfNull(text);
        errorLine = 0;
        var description = new SdpDescription();
        SdpMediaSection? current = null;
        var lineNumber = 0;
        var hasOrigin = false;
        var position = 0;
        while (position < text.Length)
        {
            var end = text.IndexOf("\n", position, StringComparison.Ordinal);
            var line = end < 0 ? text[position..] : text[position..end];
            position = end < 0 ? text.Length : end + 1;
            if (line.Length > 0 && line[^1] == '\r')
            {
                line = line[..^1];
            }

            lineNumber++;

            // A trailing empty line (the text ends with CRLF) is not a line
            if (line.Length == 0)
            {
                if (position >= text.Length)
                    break;

                errorLine = lineNumber;
                return null;
            }

            if (line.Length < 2 || line[1] != '=' || line[0] is < 'a' or > 'z')
            {
                errorLine = lineNumber;
                return null;
            }

            var type = line[0];
            var value = line[2..];
            if (lineNumber == 1)
            {
                if (type != 'v' || value != "0")
                {
                    errorLine = lineNumber;
                    return null;
                }

                description.SessionLines.Add(new SdpLine(type, value));
                continue;
            }

            switch (type)
            {
                case 'v':
                    errorLine = lineNumber;
                    return null;

                case 'o' when current is null:
                    // o=<username> <sess-id> <sess-version> <nettype> <addrtype> <unicast-address>
                    if (hasOrigin || value.Split(' ').Length != 6 || value.Split(' ').Any(part => part.Length == 0))
                    {
                        errorLine = lineNumber;
                        return null;
                    }

                    hasOrigin = true;
                    break;

                case 'm':
                    if (ParseMediaLine(value, lineNumber) is not { } media)
                    {
                        errorLine = lineNumber;
                        return null;
                    }

                    current = media;
                    description.Media.Add(media);
                    continue;

                case 'c':
                    // c=<nettype> <addrtype> <connection-address>
                    if (value.Split(' ').Length != 3)
                    {
                        errorLine = lineNumber;
                        return null;
                    }

                    break;

                case 'a':
                    if (value.Length == 0 || value[0] == ':')
                    {
                        errorLine = lineNumber;
                        return null;
                    }

                    break;
            }

            if (current is null)
            {
                description.SessionLines.Add(new SdpLine(type, value));
            }
            else
            {
                current.Lines.Add(new SdpLine(type, value));
            }
        }

        if (lineNumber == 0 || !hasOrigin)
        {
            errorLine = lineNumber == 0 ? 1 : 0;
            return null;
        }

        return description;
    }

    // m=<media> <port>[/<number of ports>] <proto> 1*(<fmt>)
    private static SdpMediaSection? ParseMediaLine(string value, int lineNumber)
    {
        var parts = value.Split(' ');
        if (parts.Length < 4 || parts.Any(part => part.Length == 0))
            return null;

        var portParts = parts[1].Split('/');
        if (portParts.Length > 2 || !TryParsePort(portParts[0], out var port))
            return null;

        int? portCount = null;
        if (portParts.Length == 2)
        {
            if (!IsDecimal(portParts[1]) || !int.TryParse(portParts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < 1)
                return null;

            portCount = count;
        }

        return new SdpMediaSection(parts[0], port, parts[2], parts.Skip(3)) { PortCount = portCount, LineNumber = lineNumber };
    }

    private static bool TryParsePort(string value, out int port)
    {
        port = 0;
        if (value.Length is 0 or > 5)
            return false;

        foreach (var c in value)
        {
            if (!char.IsAsciiDigit(c))
                return false;
        }

        port = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
        return port <= 65535;
    }

    /// <summary>Serializes the description, with CRLF line endings.</summary>
    public override string ToString()
    {
        var builder = new StringBuilder();
        foreach (var line in SessionLines)
        {
            builder.Append(line.Type).Append('=').Append(line.Value).Append("\r\n");
        }

        foreach (var media in Media)
        {
            builder.Append("m=").Append(media.FormatMediaLine()).Append("\r\n");
            foreach (var line in media.Lines)
            {
                builder.Append(line.Type).Append('=').Append(line.Value).Append("\r\n");
            }
        }

        return builder.ToString();
    }
}
