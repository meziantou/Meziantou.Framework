using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Meziantou.Framework.WebPlatform.Cryptography;

/// <summary>
/// The RSA key generations of the operating system started by a page, by its frames, its popups and its workers (see
/// <see cref="Dom.DomEventLoop.RsaKeyGenerator"/>). Such a generation cannot be stopped, and takes a long time for the longest
/// keys: the number of concurrent ones is limited, as a page can start other ones after its script was stopped. An abandoned
/// generation counts until its end. The limit is per page, so that a page does not delay the other pages of the process.
/// </summary>
#pragma warning disable CA1001 // The SemaphoreSlim has no wait handle, and an abandoned generation releases it after the page is closed: it needs no disposal
internal sealed class NativeRsaKeyGenerator
#pragma warning restore CA1001
{
    internal const int MaxConcurrentGenerations = 4;

    private readonly SemaphoreSlim _slots = new(MaxConcurrentGenerations);

    /// <summary>Gets or sets the function that generates a key pair from the length of its modulus, or null for the base class library (replaced by the tests).</summary>
    internal Func<int, RSAParameters>? GenerateKey { get; set; }

    /// <summary>Generates a key pair with the public exponent 65537. The token only stops the wait for the other generations.</summary>
    [UnsupportedOSPlatform("browser")]
    public RSAParameters Generate(int modulusLength, CancellationToken cancellationToken)
    {
        _slots.Wait(cancellationToken);
        try
        {
            return GenerateKey is { } generateKey ? generateKey(modulusLength) : GenerateWithBaseClassLibrary(modulusLength);
        }
        finally
        {
            _slots.Release();
        }
    }

    [UnsupportedOSPlatform("browser")]
    private static RSAParameters GenerateWithBaseClassLibrary(int modulusLength)
    {
        using var rsa = RSA.Create();
        rsa.KeySize = modulusLength;
        return rsa.ExportParameters(includePrivateParameters: true);
    }
}
