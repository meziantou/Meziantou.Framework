namespace Meziantou.Framework.Diagrams.Rendering;

/// <summary>Checks the addresses of the links of a diagram, which can come from the users of an application.</summary>
internal static class SafeLink
{
    /// <summary>Returns an address when it is relative or when its scheme is http, https or mailto, or else <see langword="null"/>: a javascript address runs a script when the SVG is inline in a page.</summary>
    public static string? Get(string? url)
    {
        if (url is null)
            return null;

        // The browsers ignore the control characters in an address, and the spaces around it
        var address = string.Concat(url.Where(c => !char.IsControl(c) && !char.IsWhiteSpace(c)));
        var colon = address.IndexOf(':', StringComparison.Ordinal);
        var delimiter = address.IndexOfAny(['/', '?', '#']);
        if (colon < 0 || (delimiter >= 0 && delimiter < colon))
            return url;

        return address[..colon].ToLowerInvariant() is "http" or "https" or "mailto" ? url : null;
    }
}
