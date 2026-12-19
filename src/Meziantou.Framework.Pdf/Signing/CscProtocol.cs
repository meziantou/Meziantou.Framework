using System.Text.Json;
using System.Text.Json.Serialization;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>The requests and the responses of the Cloud Signature Consortium API v2 that <see cref="PdfCscSigner"/> uses, and their JSON serialization.</summary>
internal static partial class CscProtocol
{
    /// <summary>Reads the response of <c>credentials/info</c> (CSC API v2, 11.5).</summary>
    /// <exception cref="InvalidDataException">The response is not valid JSON, or has no certificate.</exception>
    public static CscCredentialInfoResponse ReadCredentialInfo(ReadOnlySpan<byte> json)
    {
        var response = Deserialize(json, CscJsonContext.Default.CscCredentialInfoResponse);
        if (response.Certificate?.Certificates is not { Count: > 0 } certificates || certificates.Exists(string.IsNullOrEmpty))
            throw new InvalidDataException("The response of credentials/info has no certificate");

        // JSON null elements are not checked by the serializer
        if (response.Authorization?.Objects?.Contains(null!) == true || response.Key?.Algorithms?.Contains(null!) == true)
            throw new InvalidDataException("The response of credentials/info has a null element");

        return response;
    }

    /// <summary>Reads the response of <c>credentials/authorize</c> (CSC API v2, 11.6).</summary>
    /// <exception cref="InvalidDataException">The response is not valid JSON, or has no signature activation data.</exception>
    public static string ReadAuthorize(ReadOnlySpan<byte> json)
    {
        var response = Deserialize(json, CscJsonContext.Default.CscAuthorizeResponse);
        if (string.IsNullOrEmpty(response.SignatureActivationData))
            throw new InvalidDataException("The response of credentials/authorize has no signature activation data");

        return response.SignatureActivationData;
    }

    /// <summary>Reads the response of <c>signatures/signHash</c> (CSC API v2, 11.9): the signature value of the hash.</summary>
    /// <exception cref="InvalidDataException">The response is not valid JSON, or does not have one signature value in base64.</exception>
    public static byte[] ReadSignHash(ReadOnlySpan<byte> json)
    {
        var response = Deserialize(json, CscJsonContext.Default.CscSignHashResponse);
        if (response.Signatures is not [{ Length: > 0 } signature])
            throw new InvalidDataException("The response of signatures/signHash does not have one signature value");

        var value = DecodeBase64(signature, "signature value");
        if (value.Length == 0)
            throw new InvalidDataException("The signature value of the signing service is empty");

        return value;
    }

    /// <summary>Reads an error response (CSC API v2, 10.1): its <c>error</c> and <c>error_description</c>, or <see langword="null"/> when it is not one.</summary>
    public static string? ReadError(ReadOnlySpan<byte> json)
    {
        try
        {
            var error = JsonSerializer.Deserialize(json, CscJsonContext.Default.CscErrorResponse);
            if (error?.Error is null)
                return null;

            return error.Description is null ? error.Error : error.Error + ": " + error.Description;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static byte[] DecodeBase64(string value, string description)
    {
        try
        {
            return Convert.FromBase64String(value);
        }
        catch (FormatException ex)
        {
            throw new InvalidDataException($"The {description} of the signing service is not valid base64", ex);
        }
    }

    private static T Deserialize<T>(ReadOnlySpan<byte> json, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        where T : class
    {
        try
        {
            return JsonSerializer.Deserialize(json, typeInfo) ?? throw new InvalidDataException("The response of the signing service is empty");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("The response of the signing service is not valid JSON: " + ex.Message, ex);
        }
    }

    internal sealed class CscCredentialInfoRequest
    {
        [JsonPropertyName("credentialID")]
        public required string CredentialId { get; init; }

        [JsonPropertyName("certificates")]
        public string Certificates { get; init; } = "chain";

        [JsonPropertyName("certInfo")]
        public bool CertificateInfo { get; init; }

        [JsonPropertyName("authInfo")]
        public bool AuthorizationInfo { get; init; } = true;
    }

    internal sealed class CscCredentialInfoResponse
    {
        [JsonPropertyName("key")]
        public CscKeyInfo? Key { get; init; }

        [JsonPropertyName("cert")]
        public CscCertificateInfo? Certificate { get; init; }

        [JsonPropertyName("auth")]
        public CscAuthorizationInfo? Authorization { get; init; }

        /// <summary>The authorization mode of the version 1 of the API.</summary>
        [JsonPropertyName("authMode")]
        public string? AuthorizationMode { get; init; }

        [JsonPropertyName("multisign")]
        public int? MultipleSignatures { get; init; }
    }

    internal sealed class CscKeyInfo
    {
        [JsonPropertyName("status")]
        public string? Status { get; init; }

        [JsonPropertyName("algo")]
        public List<string>? Algorithms { get; init; }

        [JsonPropertyName("len")]
        public int? Length { get; init; }
    }

    internal sealed class CscCertificateInfo
    {
        [JsonPropertyName("status")]
        public string? Status { get; init; }

        [JsonPropertyName("certificates")]
        public List<string>? Certificates { get; init; }
    }

    internal sealed class CscAuthorizationInfo
    {
        [JsonPropertyName("mode")]
        public string? Mode { get; init; }

        [JsonPropertyName("expression")]
        public string? Expression { get; init; }

        [JsonPropertyName("objects")]
        public List<CscAuthorizationObjectInfo>? Objects { get; init; }
    }

    internal sealed class CscAuthorizationObjectInfo
    {
        [JsonPropertyName("type")]
        public string? Type { get; init; }

        [JsonPropertyName("id")]
        public string? Id { get; init; }

        [JsonPropertyName("format")]
        public string? Format { get; init; }

        [JsonPropertyName("label")]
        public string? Label { get; init; }

        [JsonPropertyName("description")]
        public string? Description { get; init; }
    }

    internal sealed class CscAuthorizeRequest
    {
        [JsonPropertyName("credentialID")]
        public required string CredentialId { get; init; }

        [JsonPropertyName("numSignatures")]
        public int SignatureCount { get; init; } = 1;

        [JsonPropertyName("hashes")]
        public required List<string> Hashes { get; init; }

        [JsonPropertyName("hashAlgorithmOID")]
        public required string HashAlgorithm { get; init; }

        [JsonPropertyName("authData")]
        public List<CscAuthorizationData>? AuthorizationData { get; init; }
    }

    internal sealed class CscAuthorizationData
    {
        [JsonPropertyName("id")]
        public required string Id { get; init; }

        [JsonPropertyName("value")]
        public required string Value { get; init; }
    }

    internal sealed class CscAuthorizeResponse
    {
        [JsonPropertyName("SAD")]
        public string? SignatureActivationData { get; init; }
    }

    internal sealed class CscSignHashRequest
    {
        [JsonPropertyName("credentialID")]
        public required string CredentialId { get; init; }

        [JsonPropertyName("SAD")]
        public string? SignatureActivationData { get; init; }

        [JsonPropertyName("hashes")]
        public required List<string> Hashes { get; init; }

        [JsonPropertyName("hashAlgorithmOID")]
        public required string HashAlgorithm { get; init; }

        [JsonPropertyName("signAlgo")]
        public required string SignatureAlgorithm { get; init; }

        [JsonPropertyName("signAlgoParams")]
        public string? SignatureAlgorithmParameters { get; init; }
    }

    internal sealed class CscSignHashResponse
    {
        [JsonPropertyName("signatures")]
        public List<string>? Signatures { get; init; }
    }

    internal sealed class CscErrorResponse
    {
        [JsonPropertyName("error")]
        public string? Error { get; init; }

        [JsonPropertyName("error_description")]
        public string? Description { get; init; }
    }

    [JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true)]
    [JsonSerializable(typeof(CscCredentialInfoRequest))]
    [JsonSerializable(typeof(CscCredentialInfoResponse))]
    [JsonSerializable(typeof(CscAuthorizeRequest))]
    [JsonSerializable(typeof(CscAuthorizeResponse))]
    [JsonSerializable(typeof(CscSignHashRequest))]
    [JsonSerializable(typeof(CscSignHashResponse))]
    [JsonSerializable(typeof(CscErrorResponse))]
    internal sealed partial class CscJsonContext : JsonSerializerContext;
}
