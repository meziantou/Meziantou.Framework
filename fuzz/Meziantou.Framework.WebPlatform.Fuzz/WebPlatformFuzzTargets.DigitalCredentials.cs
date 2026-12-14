using System.Buffers.Text;
using System.Text;
using System.Text.Json;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The validation of the data of the digital credential requests
public static partial class WebPlatformFuzzTargets
{
    /// <summary>The tokens of the digital-credential-request target: the JSON punctuation and literals, and the members of the requests.</summary>
    private static string[] DigitalCredentialRequestTokens =>
    [
        "{", "}", "[", "]", ":", ",", "\"", "\\u", "\\uD800", "true", "false", "null", ".", "\uFEFF",
        "\"response_mode\"", "\"dc_api.jwt\"", "\"dc_api\"", "\"request\"", "\"payload\"", "\"eyJyZXNwb25zZV9tb2RlIjoiZGNfYXBpLmp3dCJ9\"",
    ];

    /// <summary>
    /// Validates the input as the data of the requests of every protocol: the validation never throws, the data of a valid
    /// request is a JSON object, and the data of an unsigned request is valid when it is valid as the payload of a signed and of
    /// a multisigned request.
    /// </summary>
    [FuzzTarget("webplatform-digital-credential-request")]
    [FuzzSeedSource(nameof(GetDigitalCredentialRequestSeeds))]
    [FuzzDictionary(nameof(DigitalCredentialRequestTokens))]
    public static void DigitalCredentialRequestData(string data)
    {
        var isObject = DigitalCredentialRequestValidation.IsValid("org-iso-mdoc", data);
        FuzzAssert.Equal(isObject, DigitalCredentialRequestValidation.IsValid("openid4vci-v1", data), "The protocols that only need a JSON object agree");
        foreach (var protocol in (string[])["openid4vp-v1-unsigned", "openid4vp-v1-signed", "openid4vp-v1-multisigned"])
        {
            FuzzAssert.True(isObject || !DigitalCredentialRequestValidation.IsValid(protocol, data), "The data of a valid request is a JSON object");
        }

        var unsigned = DigitalCredentialRequestValidation.IsValid("openid4vp-v1-unsigned", data);
        var payload = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(data));
        FuzzAssert.Equal(unsigned, DigitalCredentialRequestValidation.IsValid("openid4vp-v1-signed", JsonSerializer.Serialize(new { request = "header." + payload + ".signature" })), "The payload of a signed request");
        FuzzAssert.Equal(unsigned, DigitalCredentialRequestValidation.IsValid("openid4vp-v1-multisigned", JsonSerializer.Serialize(new { payload })), "The payload of a multisigned request");
    }

    private static IEnumerable<(string Name, byte[] Data)> GetDigitalCredentialRequestSeeds()
    {
        // The requests of the unit tests (HostDeviceApisTests.DigitalCredential_*)
        string[] requests =
        [
            "{}",
            "null",
            "[\"dc_api.jwt\"]",
            """{ "response_mode": "dc_api.jwt" }""",
            """{ "response_mode": "dc_api" }""",
            """{ "response_mode": 123 }""",
            """{ "response_mode": "\uD800" }""",
            """{ "request": "eyJ9.eyJyZXNwb25zZV9tb2RlIjoiZGNfYXBpLmp3dCJ9.AA" }""",
            """{ "request": "not-a-jws" }""",
            """{ "payload": "eyJyZXNwb25zZV9tb2RlIjoiZGNfYXBpLmp3dCJ9" }""",
            """{ "payload": "" }""",
        ];

        return requests.Select((request, index) => ("request-" + index, Encoding.UTF8.GetBytes(request)));
    }
}
