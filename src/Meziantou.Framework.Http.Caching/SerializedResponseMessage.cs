using System.Net;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.Http.Caching;

/// <summary>A stored response. It is written as JSON, except <see cref="Body"/>.</summary>
internal sealed class SerializedResponseMessage
{
    public HttpStatusCode HttpStatusCode { get; set; }
    public string? ReasonPhrase { get; set; }

    /// <summary>Gets or sets the HTTP version, or <see langword="null"/> when the payload was written by a version that did not store it.</summary>
    public string? HttpVersion { get; set; }

    /// <summary>
    /// Gets or sets the key of the request that the server answered, or <see langword="null"/> when it is the one of the entry. It is
    /// another one when an inner handler sends its own message, to follow a redirection or to map the URL to the one of a server.
    /// </summary>
    public string? AnsweredKey { get; set; }

    public IEnumerable<KeyValuePair<string, string[]>>? Headers { get; set; }
    public IEnumerable<KeyValuePair<string, string[]>>? ContentHeaders { get; set; }
    public IEnumerable<KeyValuePair<string, string[]>>? TrailingHeaders { get; set; }

    /// <summary>Gets or sets the body in the payloads that are entirely JSON, which earlier versions wrote.</summary>
    public byte[]? Content { get; set; }

    [JsonIgnore]
    public ReadOnlyMemory<byte> Body { get; set; }
}
