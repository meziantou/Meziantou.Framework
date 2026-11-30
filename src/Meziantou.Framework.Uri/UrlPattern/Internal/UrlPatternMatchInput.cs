using System.Runtime.InteropServices;

namespace Meziantou.Framework.UrlPatternInternal;

/// <summary>The canonical component values a URL pattern is matched against, with the input they come from.</summary>
/// <remarks>The values do not depend on the pattern, so they are computed once to match an input against several patterns.</remarks>
[StructLayout(LayoutKind.Auto)]
internal readonly struct UrlPatternMatchInput
{
    private readonly object _source;

    private UrlPatternMatchInput(object source, string protocol, string username, string password, string hostname, string port, string pathname, string search, string hash)
    {
        _source = source;
        Protocol = protocol;
        Username = username;
        Password = password;
        Hostname = hostname;
        Port = port;
        Pathname = pathname;
        Search = search;
        Hash = hash;
    }

    public string Protocol { get; }

    public string Username { get; }

    public string Password { get; }

    public string Hostname { get; }

    public string Port { get; }

    public string Pathname { get; }

    public string Search { get; }

    public string Hash { get; }

    /// <inheritdoc cref="TryCreate(string, string?, out UrlPatternMatchInput)" />
    public static bool TryCreate(string url, out UrlPatternMatchInput result) => TryCreate(url, baseUrl: null, out result);

    /// <summary>Parses a URL string. Returns <see langword="false"/> when it is not a valid URL, which no pattern matches.</summary>
    public static bool TryCreate(string url, string? baseUrl, out UrlPatternMatchInput result)
    {
        UrlRecord? baseRecord = null;
        if ((string.IsNullOrEmpty(baseUrl) || UrlRecord.TryParse(baseUrl, baseUrl: null, out baseRecord)) &&
            UrlRecord.TryParse(url, baseRecord, out var record))
        {
            result = FromRecord(url, record);
            return true;
        }

        result = default;
        return false;
    }

    /// <summary>Parses a <see cref="Uri"/> again, with the URL parser of the URL Standard.</summary>
    /// <remarks>
    /// The text the <see cref="Uri"/> was created from is parsed, because its other forms follow RFC 3986
    /// (for example, "/%41" becomes "/A"). A <see cref="Uri"/> created from a file path is the exception: that
    /// text is not a URL, so its absolute form is parsed when the text does not give the same scheme.
    /// </remarks>
    public static bool TryCreate(Uri url, out UrlPatternMatchInput result)
    {
        if (url.IsAbsoluteUri)
        {
            if ((UrlRecord.TryParse(url.OriginalString, baseUrl: null, out var record) && string.Equals(record.Scheme, url.Scheme, StringComparison.OrdinalIgnoreCase)) ||
                UrlRecord.TryParse(url.AbsoluteUri, baseUrl: null, out record))
            {
                result = FromRecord(url, record);
                return true;
            }
        }

        result = default;
        return false;
    }

    /// <summary>Canonicalizes an init. Returns <see langword="false"/> when a component is not valid, which no pattern matches.</summary>
    public static bool TryCreate(UrlPatternInit init, out UrlPatternMatchInput result)
    {
        UrlPatternInit processed;
        try
        {
            processed = UrlPattern.ProcessUrlPatternInit(init, isPattern: false);
        }
        catch (UrlPatternException)
        {
            // A component that cannot be canonicalized cannot match anything
            result = default;
            return false;
        }

        result = new UrlPatternMatchInput(
            init,
            processed.Protocol ?? "",
            processed.Username ?? "",
            processed.Password ?? "",
            processed.Hostname ?? "",
            processed.Port ?? "",
            processed.Pathname ?? "",
            processed.Search ?? "",
            processed.Hash ?? "");
        return true;
    }

    /// <summary>Gets the input to report in the result: as it was supplied, not as it was canonicalized for matching.</summary>
    public UrlPatternInput ToUrlPatternInput()
    {
        return _source switch
        {
            UrlPatternInit init => new UrlPatternInput(init),
            Uri uri => new UrlPatternInput(uri.ToString()),
            _ => new UrlPatternInput((string)_source),
        };
    }

    private static UrlPatternMatchInput FromRecord(object source, UrlRecord record)
    {
        var (protocol, username, password, hostname, port, pathname, search, hash) = UrlPattern.GetUrlComponents(record);

        return new UrlPatternMatchInput(source, protocol, username, password, hostname, port, pathname, search, hash);
    }
}
