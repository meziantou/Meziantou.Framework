namespace Meziantou.Framework.Pdf.Signing;

/// <summary>A time stamp authority that did not give a time stamp: it could not be reached, or its response was not valid.</summary>
public sealed class PdfTimestampFailure
{
    internal PdfTimestampFailure(Uri authority, Exception exception)
    {
        Authority = authority;
        Exception = exception;
    }

    /// <summary>Gets the URL of the time stamp authority.</summary>
    public Uri Authority { get; }

    /// <summary>Gets the error: an <see cref="HttpRequestException"/>, a <see cref="System.Security.Cryptography.CryptographicException"/> for an invalid response, or an <see cref="OperationCanceledException"/> for a timeout of the client.</summary>
    public Exception Exception { get; }
}
