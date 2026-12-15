using System.Buffers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Meziantou.Framework.Http.Recording;

/// <summary>Matches requests based on HTTP method, URL with sorted query parameters, and request body.</summary>
public sealed class DefaultHttpRequestMatcher : IHttpRequestMatcher
{
    /// <summary>Gets the default instance, which includes the request body in the fingerprint.</summary>
    public static DefaultHttpRequestMatcher Instance { get; } = new();

    /// <summary>Gets an instance that matches on method and URL only, ignoring the request body.</summary>
    public static DefaultHttpRequestMatcher IgnoringRequestBody { get; } = new(matchRequestBody: false);

    /// <summary>Initializes a new instance of the <see cref="DefaultHttpRequestMatcher"/> class.</summary>
    /// <param name="matchRequestBody">
    /// When <see langword="true"/> (the default), the request body is part of the fingerprint, so two requests to the
    /// same URL that carry different payloads do not match each other. Set it to <see langword="false"/> for endpoints
    /// whose body varies between runs (a nonce or a timestamp) and should not affect matching.
    /// </param>
    public DefaultHttpRequestMatcher(bool matchRequestBody = true)
    {
        MatchRequestBody = matchRequestBody;
    }

    /// <summary>Gets a value indicating whether the request body is part of the fingerprint.</summary>
    public bool MatchRequestBody { get; }

    /// <inheritdoc />
    [SuppressMessage("Design", "CA1055:URI-like return values should not be strings")]
    public string ComputeFingerprint(HttpRecordingEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        // The fingerprint is the URI plus the method, the hash of the body (64 characters) and the separators. RequestUri
        // can be null despite its annotation: the JSON store loads "requestUri": null, and such an entry has a fingerprint.
        var sb = new StringBuilder((entry.RequestUri?.Length ?? 0) + 96);
        sb.Append(entry.Method.ToUpperInvariant());
        sb.Append(' ');

        if (Uri.TryCreate(entry.RequestUri, UriKind.Absolute, out var uri))
        {
            // Scheme + host + path (normalized). Userinfo is deliberately excluded: it is stripped when the request is
            // captured, so including it here would make a hand-written recording that still carries it unmatchable.
            sb.Append(uri.Scheme.ToLowerInvariant());
            sb.Append("://");
            sb.Append(uri.Host.ToLowerInvariant());
            if (!uri.IsDefaultPort)
            {
                sb.Append(':');
                sb.Append(uri.Port);
            }

            sb.Append(uri.AbsolutePath);

            // Sort query parameters for deterministic matching
            var query = uri.Query;
            if (query.Length > 1)
            {
                AppendSortedQueryString(sb, query);
            }
        }
        else
        {
            sb.Append(entry.RequestUri);
        }

        if (MatchRequestBody && entry.RequestBody is { Length: > 0 } body)
        {
            // Hash rather than embed: bodies can be large, and the fingerprint is used as a dictionary key.
            sb.Append(" body:");
            AppendSha256(sb, body);
        }

        return sb.ToString();
    }

    private static void AppendSha256(StringBuilder sb, byte[] data)
    {
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(data, hash);

        Span<char> hex = stackalloc char[SHA256.HashSizeInBytes * 2];
        Convert.TryToHexString(hash, hex, out var charsWritten);
        sb.Append(hex[..charsWritten]);
    }

    /// <summary>Appends the parameters sorted by key then by value.</summary>
    /// <param name="sb">The builder to append to.</param>
    /// <param name="query">The query string, with its leading '?'.</param>
    private static void AppendSortedQueryString(StringBuilder sb, string query)
    {
        var count = query.AsSpan(1).Count('&') + 1;
        var buffer = ArrayPool<QueryParameter>.Shared.Rent(count);
        var parameters = buffer.AsSpan(0, count);

        var start = 1;
        foreach (ref var parameter in parameters)
        {
            var length = query.AsSpan(start).IndexOf('&');
            var end = length < 0 ? query.Length : start + length;
            parameter = new QueryParameter(query, start, end);
            start = end + 1;
        }

        parameters.Sort(static (a, b) =>
        {
            var cmp = a.Key.CompareTo(b.Key, StringComparison.OrdinalIgnoreCase);
            return cmp != 0 ? cmp : a.Value.SequenceCompareTo(b.Value);
        });

        var separator = '?';
        foreach (ref readonly var parameter in parameters)
        {
            sb.Append(separator);
            sb.Append(parameter.Key);
            sb.Append('=');
            sb.Append(parameter.Value);
            separator = '&';
        }

        // The parameters reference the query string
        ArrayPool<QueryParameter>.Shared.Return(buffer, clearArray: true);
    }

    /// <summary>A "key=value" part of a query string. The value is empty when the part has no '='.</summary>
    [StructLayout(LayoutKind.Auto)]
    private readonly struct QueryParameter
    {
        private readonly string _query;
        private readonly int _start;
        private readonly int _keyEnd;
        private readonly int _end;

        public QueryParameter(string query, int start, int end)
        {
            var keyLength = query.AsSpan(start, end - start).IndexOf('=');
            _query = query;
            _start = start;
            _keyEnd = keyLength < 0 ? end : start + keyLength;
            _end = end;
        }

        public ReadOnlySpan<char> Key => _query.AsSpan(_start, _keyEnd - _start);

        public ReadOnlySpan<char> Value => _keyEnd == _end ? [] : _query.AsSpan(_keyEnd + 1, _end - _keyEnd - 1);
    }
}
