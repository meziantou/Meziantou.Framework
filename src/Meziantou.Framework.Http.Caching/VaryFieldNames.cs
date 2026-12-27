using System.Buffers;
using System.Net.Http.Headers;

namespace Meziantou.Framework.Http.Caching;

/// <summary>The field names of a <c>Vary</c> header (RFC 9110 Section 12.5.5).</summary>
/// <remarks>
/// <see cref="HttpResponseHeaders.Vary"/> is empty when a single member of the header is invalid, as if the response did not vary.
/// The raw values tell the two cases apart: a response whose list cannot be read never matches a request.
/// </remarks>
internal readonly struct VaryFieldNames
{
    private static readonly SearchValues<char> FieldNameCharacters = SearchValues.Create("!#$%&'+-.^_`|~0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz");

    private VaryFieldNames(IReadOnlyList<string> names, bool matchesNone)
    {
        Names = names;
        MatchesNone = matchesNone;
    }

    /// <summary>Gets the field names, or an empty list when the header is missing or <see cref="MatchesNone"/> is <see langword="true"/>.</summary>
    public IReadOnlyList<string> Names { get; }

    /// <summary>Gets a value indicating whether the response cannot answer another request: the header contains <c>*</c>, or cannot be read.</summary>
    public bool MatchesNone { get; }

    public static VaryFieldNames Parse(HttpHeaders headers)
    {
        if (!headers.NonValidated.TryGetValues("Vary", out var values))
            return new VaryFieldNames([], matchesNone: false);

        List<string> names = [];
        foreach (var value in values)
        {
            foreach (var range in value.AsSpan().Split(','))
            {
                var name = value.AsSpan(range).Trim(" \t");

                // RFC 9110 Section 5.6.1.2: a recipient ignores the empty elements of a list
                if (name.IsEmpty)
                    continue;

                if (name.ContainsAnyExcept(FieldNameCharacters))
                    return new VaryFieldNames([], matchesNone: true);

                names.Add(name.ToString());
            }
        }

        return new VaryFieldNames(names, matchesNone: false);
    }
}
