using System.Buffers.Text;
using System.Text.Json;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>
/// Validates the data of the digital credential requests (https://w3c-fedid.github.io/digital-credentials/#dfn-validate-the-requests):
/// the data is a JSON object, and the response mode of the OpenID4VP requests is <c>dc_api.jwt</c>. The signatures are not verified.
/// </summary>
internal static class DigitalCredentialRequestValidation
{
    private static readonly JsonDocumentOptions Options = new() { MaxDepth = 256 };

    public static bool IsValid(string protocol, string json)
    {
        if (TryParse(System.Text.Encoding.UTF8.GetBytes(json)) is not { } document)
            return false;

        using (document)
        {
            var data = document.RootElement;
            return data.ValueKind == JsonValueKind.Object && protocol switch
            {
                "openid4vp-v1-unsigned" => HasEncryptedResponseMode(data),
                "openid4vp-v1-signed" => GetString(data, "request")?.Split('.') is [_, var payload, _] && IsValidPayload(payload),
                "openid4vp-v1-multisigned" => GetString(data, "payload") is { } payload && IsValidPayload(payload),
                _ => true,
            };
        }
    }

    /// <summary>The payload of a JWS is the base64url encoding of a JSON object.</summary>
    private static bool IsValidPayload(string payload)
    {
        if (!Base64Url.IsValid(payload) || TryParse(Base64Url.DecodeFromChars(payload)) is not { } document)
            return false;

        using (document)
        {
            return document.RootElement.ValueKind == JsonValueKind.Object && HasEncryptedResponseMode(document.RootElement);
        }
    }

    private static bool HasEncryptedResponseMode(JsonElement request) => GetString(request, "response_mode") == "dc_api.jwt";

    private static string? GetString(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.String)
            return null;

        try
        {
            return value.GetString();
        }
        catch (InvalidOperationException)
        {
            // A string with a lone surrogate or invalid UTF-8 bytes
            return null;
        }
    }

    private static JsonDocument? TryParse(ReadOnlyMemory<byte> json)
    {
        try
        {
            return JsonDocument.Parse(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
