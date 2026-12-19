namespace Meziantou.Framework.Pdf.Signing;

/// <summary>
/// How <see cref="PdfCscSigner"/> authenticates to a remote signing service of the Cloud Signature Consortium API v2,
/// and authorizes the use of the key of a credential: the OAuth 2.0 access token of the service, and the factors of the
/// user (a PIN, a one-time password) or the signature activation data the application gets another way.
/// </summary>
/// <remarks>
/// The library does not run the OAuth 2.0 flows of the service: the application gets the access token and gives it with
/// <see cref="AccessToken"/> or <see cref="AccessTokenProvider"/>.
/// </remarks>
public sealed class PdfCscAuthorization
{
    /// <summary>Gets the OAuth 2.0 access token sent in the <c>Authorization</c> header of each request; <see langword="null"/> when <see cref="AccessTokenProvider"/> gives it, or the client sets the header itself.</summary>
    public string? AccessToken { get; init; }

    /// <summary>Gets a function that gives the access token before each request, such as one that refreshes it; it takes precedence over <see cref="AccessToken"/>.</summary>
    public Func<CancellationToken, ValueTask<string>>? AccessTokenProvider { get; init; }

    /// <summary>
    /// Gets a function that gives the values of the authorization factors of a credential whose authorization mode is
    /// explicit (CSC API v2, 8.3.1): the identifiers of <see cref="PdfCscAuthorizationRequest.Objects"/>, such as <c>PIN</c> and <c>OTP</c>, and their values.
    /// </summary>
    public Func<PdfCscAuthorizationRequest, CancellationToken, ValueTask<IReadOnlyDictionary<string, string>>>? AuthorizationDataProvider { get; init; }

    /// <summary>
    /// Gets a function that gives the signature activation data (SAD) of a hash, when the application gets it from the
    /// service another way (an OAuth 2.0 authorization of the credential, a push notification): <c>credentials/authorize</c>
    /// is not called. It takes precedence over <see cref="AuthorizationDataProvider"/>.
    /// </summary>
    public Func<PdfCscAuthorizationRequest, CancellationToken, ValueTask<string>>? SignatureActivationDataProvider { get; init; }
}
