using System.Text.Json;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.DevTools.Network;

/// <summary>
/// The URLs blocked by a session (<c>Network.setBlockedURLs</c>): the <c>urlPatterns</c> (URL patterns, the first one that
/// matches decides), or the <c>urls</c> (texts that the URL contains in this order, separated by <c>*</c>).
/// </summary>
internal sealed class UrlBlockList
{
    private readonly List<string[]> _urls = [];
    private readonly List<(UrlPattern Pattern, bool Block)> _patterns = [];

    public UrlBlockList(JsonElement parameters)
    {
        foreach (var url in parameters.GetArray("urls"))
        {
            if (url.GetStringValue() is not { } text)
                throw ProtocolException.InvalidParameters("urls: a URL is not a string");

            _urls.Add(text.Split('*', StringSplitOptions.RemoveEmptyEntries));
        }

        foreach (var item in parameters.GetArray("urlPatterns"))
        {
            var text = item.GetRequiredString("urlPattern");
            UrlPattern pattern;
            try
            {
                pattern = new UrlPattern(text);
            }
            catch (Exception ex) when (ex is TypeErrorException or ArgumentException)
            {
                throw new ProtocolException("Invalid URL pattern: " + text, ProtocolException.InvalidParams);
            }

            _patterns.Add((pattern, item.GetBoolean("block", defaultValue: true)));
        }
    }

    public bool IsMatch(string url)
    {
        foreach (var (pattern, block) in _patterns)
        {
            if (pattern.Test(url))
                return block;
        }

        foreach (var parts in _urls)
        {
            if (ContainsInOrder(url, parts))
                return true;
        }

        return false;
    }

    private static bool ContainsInOrder(string url, string[] parts)
    {
        var position = 0;
        foreach (var part in parts)
        {
            var index = url.IndexOf(part, position, StringComparison.Ordinal);
            if (index < 0)
                return false;

            position = index + part.Length;
        }

        return true;
    }
}
