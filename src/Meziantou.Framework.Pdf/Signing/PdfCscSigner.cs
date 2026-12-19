using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Serialization.Metadata;

namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// Signs with a credential of a remote signing service of the Cloud Signature Consortium API v2 (CSC): a qualified trust
/// service provider holds the key, and signs the hashes the library sends with <c>signatures/signHash</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CreateAsync"/> reads the certificate chain and the authorization mode of the credential with
/// <c>credentials/info</c>. Then each signature asks for the signature activation data (SAD) of its hash: from
/// <see cref="PdfCscAuthorization.SignatureActivationDataProvider"/> when it is set, else with <c>credentials/authorize</c>,
/// with the PIN and the one-time password of <see cref="PdfCscAuthorization.AuthorizationDataProvider"/> for a credential
/// whose authorization mode is explicit. A credential authorized with OAuth 2.0 (<c>oauth2code</c>) signs without SAD:
/// its access token authorizes it.
/// </para>
/// <para>
/// As for any <see cref="PdfExternalSigner"/>, the library checks the signature value with the public key of the
/// certificate before it embeds it.
/// </para>
/// </remarks>
public sealed class PdfCscSigner : PdfExternalSigner
{
    private const int MaxResponseSize = 1024 * 1024;

    private readonly HttpClient _httpClient;
    private readonly Uri _serviceUri;
    private readonly PdfCscAuthorization _authorization;
    private readonly IReadOnlyList<string> _keyAlgorithms;

    private PdfCscSigner(HttpClient httpClient, Uri serviceUri, string credentialId, PdfCscAuthorization authorization, X509Certificate2 certificate, X509Certificate2Collection chain, IReadOnlyList<string> keyAlgorithms, string? authorizationMode, string? expression, IReadOnlyList<PdfCscAuthorizationObject> authorizationObjects)
    {
        _httpClient = httpClient;
        _serviceUri = serviceUri;
        _authorization = authorization;
        _keyAlgorithms = keyAlgorithms;
        CredentialId = credentialId;
        Certificate = certificate;
        Chain = chain;
        AuthorizationMode = authorizationMode;
        AuthorizationExpression = expression;
        AuthorizationObjects = authorizationObjects;
    }

    /// <summary>Gets the identifier of the credential.</summary>
    public string CredentialId { get; }

    /// <summary>Gets the certificate of the credential, without private key: give it to <see cref="PdfSignatureOptions(X509Certificate2, PdfExternalSigner)"/>.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>Gets the other certificates of the chain of the credential, which the service returned: add them to <see cref="PdfSignatureOptions.Certificates"/>.</summary>
    public X509Certificate2Collection Chain { get; }

    /// <summary>Gets the authorization mode of the credential: <c>implicit</c>, <c>explicit</c> or <c>oauth2code</c>, or <see langword="null"/> when the service does not tell.</summary>
    public string? AuthorizationMode { get; }

    /// <summary>Gets the expression that combines the authorization factors of the credential, such as <c>PIN AND OTP</c>, or <see langword="null"/>.</summary>
    public string? AuthorizationExpression { get; }

    /// <summary>Gets the authorization factors of a credential whose authorization mode is explicit.</summary>
    public IReadOnlyList<PdfCscAuthorizationObject> AuthorizationObjects { get; }

    /// <summary>Reads a credential of a remote signing service (<c>credentials/info</c>): its certificate chain, its key algorithms and its authorization mode.</summary>
    /// <param name="httpClient">The client the requests are sent with.</param>
    /// <param name="serviceUri">The base URI of the API of the service, such as <c>https://signing.example.com/csc/v2/</c>.</param>
    /// <param name="credentialId">The identifier of the credential, as <c>credentials/list</c> gives it.</param>
    /// <param name="authorization">The access token and the authorization of the credential.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>The signer.</returns>
    /// <exception cref="HttpRequestException">The service could not be reached, or answered with an error.</exception>
    /// <exception cref="InvalidDataException">The response of the service is not valid.</exception>
    /// <exception cref="InvalidOperationException">The key of the credential is disabled.</exception>
    public static async Task<PdfCscSigner> CreateAsync(HttpClient httpClient, Uri serviceUri, string credentialId, PdfCscAuthorization authorization, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(serviceUri);
        ArgumentException.ThrowIfNullOrEmpty(credentialId);
        ArgumentNullException.ThrowIfNull(authorization);
        if (!serviceUri.IsAbsoluteUri)
            throw new ArgumentException("The URI of the service is not absolute", nameof(serviceUri));

        // The operations are relative to the base URI: it ends with a slash
        if (!serviceUri.AbsolutePath.EndsWith("/", StringComparison.Ordinal))
        {
            serviceUri = new Uri(serviceUri.AbsoluteUri + "/");
        }

        var request = new CscProtocol.CscCredentialInfoRequest { CredentialId = credentialId };
        var json = await SendAsync(httpClient, serviceUri, "credentials/info", authorization, request, CscProtocol.CscJsonContext.Default.CscCredentialInfoRequest, cancellationToken).ConfigureAwait(false);
        var info = CscProtocol.ReadCredentialInfo(json);
        if (string.Equals(info.Key?.Status, "disabled", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"The key of the credential '{credentialId}' is disabled");

        var objects = new List<PdfCscAuthorizationObject>();
        foreach (var item in info.Authorization?.Objects ?? [])
        {
            if (!string.IsNullOrEmpty(item.Id))
            {
                objects.Add(new PdfCscAuthorizationObject(item.Id, item.Type, item.Format, item.Label, item.Description));
            }
        }

        // The certificates loaded before an error are disposed
        var certificates = new List<X509Certificate2>();
        try
        {
            foreach (var item in info.Certificate!.Certificates!)
            {
                try
                {
                    certificates.Add(X509CertificateLoader.LoadCertificate(CscProtocol.DecodeBase64(item, "certificate")));
                }
                catch (CryptographicException ex)
                {
                    throw new InvalidDataException("A certificate of the credential is not valid", ex);
                }
            }
        }
        catch
        {
            foreach (var certificate in certificates)
            {
                certificate.Dispose();
            }

            throw;
        }

        return new PdfCscSigner(
            httpClient,
            serviceUri,
            credentialId,
            authorization,
            certificates[0],
            [.. certificates.Skip(1)],
            info.Key?.Algorithms ?? [],
            info.Authorization?.Mode ?? info.AuthorizationMode,
            info.Authorization?.Expression,
            objects);
    }

    /// <inheritdoc/>
    /// <exception cref="HttpRequestException">The service could not be reached, or answered with an error.</exception>
    /// <exception cref="InvalidDataException">The response of the service is not valid.</exception>
    /// <exception cref="InvalidOperationException">The credential needs the authorization factors of the user, and <see cref="PdfCscAuthorization.AuthorizationDataProvider"/> is not set.</exception>
    public override async ValueTask<byte[]> SignAsync(PdfSignatureRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var hashOid = CmsSignature.GetOidValue(request.HashAlgorithm);
        var hash = Convert.ToBase64String(request.Hash.Span);
        var sad = await GetSignatureActivationDataAsync(request, hash, hashOid, cancellationToken).ConfigureAwait(false);
        var (algorithm, parameters) = GetSignatureAlgorithm(request.SignatureAlgorithm, request.HashAlgorithm, _keyAlgorithms);
        var signHash = new CscProtocol.CscSignHashRequest
        {
            CredentialId = CredentialId,
            SignatureActivationData = sad,
            Hashes = [hash],
            HashAlgorithm = hashOid,
            SignatureAlgorithm = algorithm,
            SignatureAlgorithmParameters = parameters is null ? null : Convert.ToBase64String(parameters),
        };
        var json = await SendAsync(_httpClient, _serviceUri, "signatures/signHash", _authorization, signHash, CscProtocol.CscJsonContext.Default.CscSignHashRequest, cancellationToken).ConfigureAwait(false);
        return CscProtocol.ReadSignHash(json);
    }

    /// <summary>
    /// The object identifier of the signature algorithm (<c>signAlgo</c>) and its parameters: the algorithm with its
    /// digest (<c>sha256WithRSAEncryption</c>, <c>ecdsa-with-SHA256</c>, RSASSA-PSS) unless the credential lists the
    /// algorithm of its key only (<c>rsaEncryption</c>, <c>id-ecPublicKey</c>), which <c>hashAlgorithmOID</c> completes.
    /// </summary>
    internal static (string Algorithm, byte[]? Parameters) GetSignatureAlgorithm(PdfSignatureAlgorithm algorithm, HashAlgorithmName hashAlgorithm, IReadOnlyList<string> keyAlgorithms)
    {
        const string RsaEncryption = "1.2.840.113549.1.1.1";
        const string EcPublicKey = "1.2.840.10045.2.1";
        const string RsaPss = "1.2.840.113549.1.1.10";

        // RSASSA-PSS: MGF1 with the same digest, and a salt of the length of the digest (RFC 4055, 3.1)
        if (algorithm == PdfSignatureAlgorithm.RsaPss)
            return (RsaPss, CmsSignature.EncodePssParameters(hashAlgorithm));

        var (specific, generic) = algorithm switch
        {
            PdfSignatureAlgorithm.Ecdsa => (hashAlgorithm.Name switch
            {
                "SHA384" => "1.2.840.10045.4.3.3",
                "SHA512" => "1.2.840.10045.4.3.4",
                _ => "1.2.840.10045.4.3.2",
            }, EcPublicKey),
            _ => (hashAlgorithm.Name switch
            {
                "SHA384" => "1.2.840.113549.1.1.12",
                "SHA512" => "1.2.840.113549.1.1.13",
                _ => "1.2.840.113549.1.1.11",
            }, RsaEncryption),
        };

        var useGeneric = !keyAlgorithms.Contains(specific, StringComparer.Ordinal) && keyAlgorithms.Contains(generic, StringComparer.Ordinal);
        return (useGeneric ? generic : specific, null);
    }

    private async ValueTask<string?> GetSignatureActivationDataAsync(PdfSignatureRequest request, string hash, string hashOid, CancellationToken cancellationToken)
    {
        var authorizationRequest = new PdfCscAuthorizationRequest(CredentialId, request.Hash, request.HashAlgorithm, AuthorizationMode, AuthorizationExpression, AuthorizationObjects);
        if (_authorization.SignatureActivationDataProvider is { } provider)
            return await provider(authorizationRequest, cancellationToken).ConfigureAwait(false);

        // A credential authorized with OAuth 2.0: the access token of the credential authorizes the signature
        if (string.Equals(AuthorizationMode, "oauth2code", StringComparison.OrdinalIgnoreCase))
            return null;

        List<CscProtocol.CscAuthorizationData>? data = null;
        if (string.Equals(AuthorizationMode, "explicit", StringComparison.OrdinalIgnoreCase))
        {
            if (_authorization.AuthorizationDataProvider is not { } dataProvider)
                throw new InvalidOperationException($"The credential '{CredentialId}' needs the authorization factors of the user: set {nameof(PdfCscAuthorization.AuthorizationDataProvider)}");

            var values = await dataProvider(authorizationRequest, cancellationToken).ConfigureAwait(false);
            data = [.. values.Select(item => new CscProtocol.CscAuthorizationData { Id = item.Key, Value = item.Value })];
        }

        var authorize = new CscProtocol.CscAuthorizeRequest
        {
            CredentialId = CredentialId,
            Hashes = [hash],
            HashAlgorithm = hashOid,
            AuthorizationData = data,
        };
        var json = await SendAsync(_httpClient, _serviceUri, "credentials/authorize", _authorization, authorize, CscProtocol.CscJsonContext.Default.CscAuthorizeRequest, cancellationToken).ConfigureAwait(false);
        return CscProtocol.ReadAuthorize(json);
    }

    private static async Task<byte[]> SendAsync<T>(HttpClient httpClient, Uri serviceUri, string operation, PdfCscAuthorization authorization, T body, JsonTypeInfo<T> typeInfo, CancellationToken cancellationToken)
    {
        using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(serviceUri, operation))
        {
            Content = JsonContent.Create(body, typeInfo),
        };
        var token = authorization.AccessTokenProvider is { } provider ? await provider(cancellationToken).ConfigureAwait(false) : authorization.AccessToken;
        if (token is not null)
        {
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using var response = await httpClient.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        var content = await ReadContentAsync(response, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var error = CscProtocol.ReadError(content);
            throw new HttpRequestException($"The signing service answered {operation} with the status {(int)response.StatusCode}" + (error is null ? "" : ": " + error), inner: null, response.StatusCode);
        }

        return content;
    }

    private static async Task<byte[]> ReadContentAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.Content.Headers.ContentLength > MaxResponseSize)
            throw new InvalidDataException("The response of the signing service is too large");

        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
            {
                if (buffer.Length + read > MaxResponseSize)
                    throw new InvalidDataException("The response of the signing service is too large");

                buffer.Write(chunk, 0, read);
            }

            return buffer.ToArray();
        }
    }
}
