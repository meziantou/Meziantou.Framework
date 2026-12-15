using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The application server key of the Push API (pushManager.subscribe({ applicationServerKey }))
public static partial class WebPlatformFuzzTargets
{
    /// <summary>
    /// Validates the input as the bytes of an application server key, and as its base64url string: the two forms agree, an invalid
    /// key is rejected with the documented exceptions, and a key is valid when the P-256 implementation of the platform imports it.
    /// </summary>
    [FuzzTarget("webplatform-push-key")]
    [FuzzSeedSource(nameof(GetPushKeySeeds))]
    [FuzzDictionary(nameof(WebAuthnTokens))]
    public static void PushApplicationServerKey(ReadOnlySpan<byte> data)
    {
        var bytes = data.ToArray();
        var key = GetKey(bytes, out var error);
        FuzzAssert.True(key is null ? error == "InvalidAccessError" : key.AsSpan().SequenceEqual(data), $"The key {FuzzAssert.Format(Convert.ToHexString(data))} gives {error ?? "other bytes"}");
        FuzzAssert.Equal(IsImported(bytes), key is not null, $"The validity of the key {FuzzAssert.Format(Convert.ToHexString(data))}");

        // The string of the bytes
        var encoded = WebAuthenticationEncoding.Base64UrlEncode(data);
        var decodedKey = GetKey(encoded, out var encodedError);
        FuzzAssert.True(encodedError == error && (decodedKey is null || decodedKey.AsSpan().SequenceEqual(data)), $"The string {FuzzAssert.Format(encoded)} gives {encodedError ?? "a key"}, its bytes {error ?? "a key"}");

        // The input as a string
        var text = FuzzText.Decode(data);
        var textKey = GetKey(text, out var textError);
        FuzzAssert.True(textKey is not null || textError is "InvalidAccessError" or "InvalidCharacterError", $"The string {FuzzAssert.Format(text)} gives {textError}");
        if (textError != "InvalidCharacterError")
        {
            FuzzAssert.True(text.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_') && text.Length % 4 != 1, $"The invalid base64url string {FuzzAssert.Format(text)} is decoded");
        }
    }

    private static byte[]? GetKey(object value, out string? error)
    {
        error = null;
        try
        {
            return PushManager.GetApplicationServerKey(value);
        }
        catch (DomException ex)
        {
            error = ex.Name;
            return null;
        }
    }

    private static bool IsImported(byte[] key)
    {
        if (key.Length != 65 || key[0] != 4)
            return false;

        try
        {
            using var ecdh = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = key[1..33], Y = key[33..] } });
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPushKeySeeds()
    {
        // The base point of the curve (SEC 2), then the same point with another y, and the invalid keys of the unit tests
        var basePoint = Convert.FromHexString("046B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C2964FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5");
        yield return ("push-key-base-point", basePoint);
        yield return ("push-key-not-on-the-curve", [.. basePoint[..^1], 0xF4]);
        yield return ("push-key-coordinate-out-of-range", [4, .. Enumerable.Repeat((byte)0xFF, 64)]);
        yield return ("push-key-zeros", [4, .. new byte[64]]);
        yield return FuzzSeed.FromText("push-key-text", WebAuthenticationEncoding.Base64UrlEncode(basePoint));
        yield return FuzzSeed.FromText("push-key-padding", "a=b");
        yield return FuzzSeed.FromText("push-key-short", "BAAA");
        yield return FuzzSeed.FromText("push-key-space", "BA AA");
        yield return FuzzSeed.FromText("push-key-empty", "");
    }
}
