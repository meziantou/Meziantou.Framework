using System.Net.Http.Headers;

namespace Meziantou.Framework.HumanReadable.Converters;

// The boundary of a multipart content is random by default, and the parts are serialized separately anyway
internal sealed class MultipartBoundaryFormatter : HttpHeaderValueFormatter
{
    public static MultipartBoundaryFormatter Instance { get; } = new();

    public override string FormatHeaderValue(string headerName, string headerValue)
    {
        if (!string.Equals(headerName, "Content-Type", StringComparison.OrdinalIgnoreCase) || !MediaTypeHeaderValue.TryParse(headerValue, out var mediaType))
            return headerValue;

        var boundaries = mediaType.Parameters.Where(parameter => string.Equals(parameter.Name, "boundary", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (boundaries.Length is 0)
            return headerValue;

        foreach (var boundary in boundaries)
        {
            mediaType.Parameters.Remove(boundary);
        }

        return mediaType.ToString();
    }
}
