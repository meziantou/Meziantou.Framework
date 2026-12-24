using System.Buffers;
using System.Net.Http.Headers;

namespace Meziantou.AspNetCore.ServiceDefaults;

internal static class UserAgent
{
    // https://www.rfc-editor.org/rfc/rfc9110.html#name-tokens
    private static readonly SearchValues<char> TokenCharacters = SearchValues.Create("!#$%&'*+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    /// <summary>Creates the product of the <c>User-Agent</c> header, or <see langword="null"/> when the name has no character that the header accepts.</summary>
    public static ProductInfoHeaderValue? Create(string applicationName, string? version)
    {
        var name = CreateToken(applicationName);
        return name.Length is 0 ? null : new ProductInfoHeaderValue(name, version);
    }

    /// <summary>Replaces each sequence of characters that a token does not accept with a <c>-</c>, and removes them at the start and at the end.</summary>
    internal static string CreateToken(string value)
    {
        if (!value.ContainsAnyExcept(TokenCharacters))
            return value;

        var result = new StringBuilder(value.Length);
        var addSeparator = false;
        foreach (var c in value)
        {
            if (!TokenCharacters.Contains(c))
            {
                addSeparator = result.Length > 0;
                continue;
            }

            if (addSeparator)
            {
                result.Append('-');
                addSeparator = false;
            }

            result.Append(c);
        }

        return result.ToString();
    }
}
