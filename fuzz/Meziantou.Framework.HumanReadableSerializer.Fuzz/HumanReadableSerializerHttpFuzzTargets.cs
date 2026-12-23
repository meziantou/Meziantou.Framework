using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.HumanReadable;
using Meziantou.Framework.HumanReadable.Converters;

namespace Meziantou.Framework.HumanReadableSerializerFuzz;

/// <summary>Serializes the HTTP headers whose value is rewritten: the nonces of a Content-Security-Policy, and the boundary of a multipart content.</summary>
public static class HumanReadableSerializerHttpFuzzTargets
{
    private const string Redacted = "[redacted]";

    private static readonly HumanReadableSerializerOptions KeepNonceOptions = CreateOptions(redactNonce: false);
    private static readonly HumanReadableSerializerOptions RedactNonceOptions = CreateOptions(redactNonce: true);

    private static readonly string[] ContentSecurityPolicyTokens = ["'nonce-", "'NONCE-", "'", "script-src ", "style-src", " 'self'", ";", "abc", "a+b/c=", "d_e-f", "'nonce-abc'", " "];
    private static readonly string[] MediaTypeTokens = ["multipart/mixed", "multipart/form-data", "; boundary=", "; BOUNDARY=", "\"", "\\", "abc", "; charset=utf-8", "; a=b", ";", "=", " "];

    // The policies of the unit tests
    private static readonly string[] ContentSecurityPolicyExamples =
    [
        "default-src 'self';style-src 'self' 'nonce-QOlYr5k1Ls3VoNjVQLK5DWFc';script-src 'nonce-QOlYr5k1Ls3VoNjVQLK5DWFc';",
        "script-src 'nonce-a+b/c=' 'nonce-d_e-f' 'self';style-src 'nonce-xyz;img-src 'self'",
        "script-src 'NONCE-abc' 'Nonce-def'", "nonce-a nonce-a nonce-a", "'nonce-'", "'nonce-'nonce-a'", "",
    ];

    private static readonly string[] MediaTypeExamples =
    [
        "multipart/mixed; boundary=\"23f7d466-b54f-4db9-9a4b-8d26ea978125\"", "multipart/form-data; charset=utf-8; boundary=abc; a=b", "multipart/mixed; BOUNDARY=abc", "multipart/mixed; boundary=a; boundary=b",
        "multipart/mixed", "multipart/mixed; a=\"boundary=b\"", "invalid", "",
    ];

    private static HumanReadableSerializerOptions CreateOptions(bool redactNonce)
    {
        var options = new HumanReadableSerializerOptions().AddHttpConverters(new HumanReadableHttpOptions
        {
            ResponseMessageOptions = new HumanReadableHttpResponseMessageOptions { RedactContentSecurityPolicyNonce = redactNonce },
        });
        options.MakeReadOnly();
        return options;
    }

    /// <summary>The input is the value of a Content-Security-Policy header. Only the value of the nonces changes.</summary>
    [FuzzTarget("human-readable-serializer-csp-nonce")]
    [FuzzSeedSource(nameof(GetContentSecurityPolicySeeds))]
    [FuzzDictionary(nameof(ContentSecurityPolicyTokens))]
    internal static void RedactContentSecurityPolicyNonce(string policy)
    {
        if (!IsHeaderValue(policy))
            return;

        FuzzAssert.Equal(Serialize(RedactNonces(policy), KeepNonceOptions), Serialize(policy, RedactNonceOptions), "The nonces are not the only values that are redacted");

        static string Serialize(string policy, HumanReadableSerializerOptions options)
        {
            using var response = new HttpResponseMessage();
            FuzzAssert.True(response.Headers.TryAddWithoutValidation("Content-Security-Policy", policy), "The header is not added");
            return HumanReadableSerializer.Serialize(response, options);
        }

        // 'nonce-value', where the value only has base64 or base64url characters
        static string RedactNonces(string policy)
        {
            const string Prefix = "'nonce-";
            var sb = new StringBuilder();
            var position = 0;
            while (policy.IndexOf(Prefix, position, StringComparison.OrdinalIgnoreCase) is >= 0 and var index)
            {
                var start = index + Prefix.Length;
                var end = start;
                while (end < policy.Length && (char.IsAsciiLetterOrDigit(policy[end]) || policy[end] is '+' or '/' or '=' or '_' or '-'))
                {
                    end++;
                }

                sb.Append(policy, position, start - position);
                if (end < policy.Length && policy[end] is '\'')
                {
                    sb.Append(Redacted);
                }
                else
                {
                    sb.Append(policy, start, end - start);
                }

                position = end;
            }

            return sb.Append(policy, position, policy.Length - position).ToString();
        }
    }

    /// <summary>The input is the value of the Content-Type header of a multipart content. Only the boundary is removed.</summary>
    [FuzzTarget("human-readable-serializer-multipart-boundary")]
    [FuzzSeedSource(nameof(GetMediaTypeSeeds))]
    [FuzzDictionary(nameof(MediaTypeTokens))]
    internal static void RemoveMultipartBoundary(string mediaType)
    {
        if (!IsHeaderValue(mediaType))
            return;

        using var content = new MultipartContent();
        content.Headers.Remove("Content-Type");
        FuzzAssert.True(content.Headers.TryAddWithoutValidation("Content-Type", mediaType), "The header is not added");
        var output = HumanReadableSerializer.Serialize(content);

        var expected = mediaType;
        if (MediaTypeHeaderValue.TryParse(mediaType, out var parsedMediaType) && parsedMediaType.Parameters.Any(IsBoundary))
        {
            var parameters = parsedMediaType.Parameters.Where(parameter => !IsBoundary(parameter)).Select(parameter => "; " + parameter);
            expected = parsedMediaType.MediaType + string.Concat(parameters);
        }

        var expectedObject = new
        {
            Headers = new Dictionary<string, string>(StringComparer.Ordinal) { ["Content-Type"] = expected },
            Value = Array.Empty<int>(),
        };
        FuzzAssert.Equal(HumanReadableSerializer.Serialize(expectedObject), output, "The boundary is not the only parameter that is removed");

        static bool IsBoundary(NameValueHeaderValue parameter) => string.Equals(parameter.Name, "boundary", StringComparison.OrdinalIgnoreCase);
    }

    // HttpHeaders does not accept these characters
    private static bool IsHeaderValue(string value) => value.AsSpan().IndexOfAny('\r', '\n', '\0') < 0;

    private static IEnumerable<(string Name, byte[] Data)> GetContentSecurityPolicySeeds() => GetSeeds(ContentSecurityPolicyExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetMediaTypeSeeds() => GetSeeds(MediaTypeExamples);

    private static IEnumerable<(string Name, byte[] Data)> GetSeeds(string[] examples)
    {
        for (var i = 0; i < examples.Length; i++)
        {
            yield return FuzzSeed.FromText("example-" + i.ToString(CultureInfo.InvariantCulture), [], examples[i]);
        }
    }
}
