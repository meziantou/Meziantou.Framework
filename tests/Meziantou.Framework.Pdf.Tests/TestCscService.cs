using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace Meziantou.Framework.Pdf.Tests;

/// <summary>
/// A remote signing service of the Cloud Signature Consortium API v2 that answers the requests of an <see cref="HttpClient"/>
/// in memory: <c>credentials/info</c>, <c>credentials/authorize</c> and <c>signatures/signHash</c>, for one credential.
/// </summary>
internal sealed class TestCscService : HttpMessageHandler
{
    public const string CredentialId = "credential-1";
    public const string AccessToken = "access-token";
    public const string Pin = "123456";
    public const string Otp = "424242";
    private const string SignatureActivationData = "sad-1";

    private readonly X509Certificate2 _certificate;
    private readonly X509Certificate2 _issuer;

    public TestCscService(string key = "rsa", string authorizationMode = "explicit")
    {
        AuthorizationMode = authorizationMode;
        var now = DateTimeOffset.UtcNow;
        using var issuerKey = RSA.Create(2048);
        var issuerRequest = new CertificateRequest("CN=Test signing service CA", issuerKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuerRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, 0, critical: true));
        _issuer = issuerRequest.CreateSelfSigned(now.AddDays(-2), now.AddYears(2));

        if (key == "ecdsa")
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var request = new CertificateRequest("CN=Remote signer", ecdsa, HashAlgorithmName.SHA256);
            using var certificate = request.Create(_issuer.SubjectName, X509SignatureGenerator.CreateForRSA(issuerKey, RSASignaturePadding.Pkcs1), now.AddDays(-1), now.AddYears(1), [1, 2]);
            _certificate = certificate.CopyWithPrivateKey(ecdsa);
            KeyAlgorithms = ["1.2.840.10045.2.1"];
        }
        else
        {
            using var rsa = RSA.Create(2048);
            var request = new CertificateRequest("CN=Remote signer", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var certificate = request.Create(_issuer, now.AddDays(-1), now.AddYears(1), [1, 2]);
            _certificate = certificate.CopyWithPrivateKey(rsa);
            KeyAlgorithms = ["1.2.840.113549.1.1.1", "1.2.840.113549.1.1.10"];
        }
    }

    public string AuthorizationMode { get; }

    /// <summary>Gets or sets the algorithms of the key that <c>credentials/info</c> returns.</summary>
    public IList<string> KeyAlgorithms { get; set; }

    /// <summary>Gets or sets a value indicating whether <c>signatures/signHash</c> returns the signature value of another hash.</summary>
    public bool SignsAnotherHash { get; set; }

    /// <summary>Gets or sets a function that changes the response of <c>credentials/info</c>.</summary>
    public Action<JsonObject>? CredentialInfoTransform { get; set; }

    /// <summary>Gets or sets the operation that answers with an error.</summary>
    public string? FailingOperation { get; set; }

    /// <summary>Gets the operations called, in order.</summary>
    public List<string> Operations { get; } = [];

    /// <summary>Gets the bodies of the requests, by operation.</summary>
    public Dictionary<string, JsonObject> Requests { get; } = new(StringComparer.Ordinal);

    public X509Certificate2 Certificate => _certificate;

    public X509Certificate2 Issuer => _issuer;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var operation = request.RequestUri!.AbsolutePath["/csc/v2/".Length..];
        Operations.Add(operation);
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: AccessToken })
            return Error(HttpStatusCode.Unauthorized, "invalid_token", "The access token is not valid");

        if (operation == FailingOperation)
            return Error(HttpStatusCode.BadRequest, "invalid_request", "The service failed");

        var body = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!.AsObject();
        Requests[operation] = body;
        if ((string?)body["credentialID"] != CredentialId)
            return Error(HttpStatusCode.BadRequest, "invalid_request", "Invalid parameter credentialID");

        switch (operation)
        {
            case "credentials/info":
                var info = new JsonObject
                {
                    ["key"] = new JsonObject { ["status"] = "enabled", ["algo"] = new JsonArray([.. KeyAlgorithms.Select(item => (JsonNode)item)]), ["len"] = 2048 },
                    ["cert"] = new JsonObject
                    {
                        ["status"] = "valid",
                        ["certificates"] = new JsonArray(Convert.ToBase64String(_certificate.RawData), Convert.ToBase64String(_issuer.RawData)),
                    },
                    ["auth"] = new JsonObject
                    {
                        ["mode"] = AuthorizationMode,
                        ["expression"] = "PIN AND OTP",
                        ["objects"] = new JsonArray(
                            new JsonObject { ["type"] = "Password", ["id"] = "PIN", ["format"] = "N", ["label"] = "PIN" },
                            new JsonObject { ["type"] = "Password", ["id"] = "OTP", ["format"] = "N", ["label"] = "One-time password" }),
                    },
                    ["multisign"] = 1,
                };
                CredentialInfoTransform?.Invoke(info);
                return Json(info);

            case "credentials/authorize":
                if (AuthorizationMode == "explicit")
                {
                    var data = body["authData"]?.AsArray().ToDictionary(item => (string)item!["id"]!, item => (string)item!["value"]!, StringComparer.Ordinal);
                    if (data is null || data.GetValueOrDefault("PIN") != Pin || data.GetValueOrDefault("OTP") != Otp)
                        return Error(HttpStatusCode.BadRequest, "invalid_request", "Invalid PIN or OTP");
                }

                return Json(new JsonObject { ["SAD"] = SignatureActivationData, ["expiresIn"] = 300 });

            case "signatures/signHash":
                if (AuthorizationMode != "oauth2code" && (string?)body["SAD"] != SignatureActivationData)
                    return Error(HttpStatusCode.BadRequest, "invalid_request", "Invalid SAD");

                var hash = Convert.FromBase64String((string)body["hashes"]![0]!);
                if (SignsAnotherHash)
                {
                    hash = (byte[])hash.Clone();
                    hash[0] ^= 0xFF;
                }

                var signature = Sign(hash, (string)body["hashAlgorithmOID"]!, (string)body["signAlgo"]!);
                return Json(new JsonObject { ["signatures"] = new JsonArray(Convert.ToBase64String(signature)) });

            default:
                return Error(HttpStatusCode.NotFound, "invalid_request", "Unknown operation");
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _certificate.Dispose();
            _issuer.Dispose();
        }

        base.Dispose(disposing);
    }

    private byte[] Sign(byte[] hash, string hashAlgorithmOid, string signatureAlgorithm)
    {
        var hashAlgorithm = hashAlgorithmOid switch
        {
            "2.16.840.1.101.3.4.2.2" => HashAlgorithmName.SHA384,
            "2.16.840.1.101.3.4.2.3" => HashAlgorithmName.SHA512,
            _ => HashAlgorithmName.SHA256,
        };
        if (_certificate.GetECDsaPrivateKey() is { } ecdsa)
        {
            using (ecdsa)
            {
                return ecdsa.SignHash(hash, DSASignatureFormat.Rfc3279DerSequence);
            }
        }

        using var rsa = _certificate.GetRSAPrivateKey()!;
        return rsa.SignHash(hash, hashAlgorithm, signatureAlgorithm == "1.2.840.113549.1.1.10" ? RSASignaturePadding.Pss : RSASignaturePadding.Pkcs1);
    }

    private static HttpResponseMessage Json(JsonObject value) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(value.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Error(HttpStatusCode status, string error, string description) => new(status)
    {
        Content = new StringContent(new JsonObject { ["error"] = error, ["error_description"] = description }.ToJsonString(), Encoding.UTF8, "application/json"),
    };
}
