using System.Numerics;
using System.Security.Cryptography;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WebPlatform.Cryptography;

namespace Meziantou.Framework.WebPlatform.Fuzz;

// The arithmetic of the curves of Web Cryptography that the library implements
public static partial class WebPlatformFuzzTargets
{
    private const int Edwards25519ScalarSize = Edwards25519Point.EncodedSize;
    private const int Edwards448ScalarSize = Edwards448Point.EncodedSize;

    /// <summary>The tokens of the curves target: the bytes at the limits of the digits of the scalars (binary).</summary>
    private static byte[][] EllipticCurvesTokens =>
    [
        [0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00], [0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF], [0x88, 0x88, 0x88, 0x88], [0x77, 0x77, 0x77, 0x77], [0x7F], [0x80], [0x08], [0x0F, 0xF0],
        Edwards25519Point.BasePoint.Encode(), Edwards448Point.BasePoint.Encode(), [0xED, 0xFF, 0xFF, 0xFF], [0xFF, 0xFF, 0xFF, 0x7F],
    ];

    /// <summary>
    /// Multiplies the base points of edwards25519, edwards448 and the NIST curves by the scalars of the input: the multiplication
    /// that uses a table gives the same point as the other ones. Signs the input, and verifies signatures that it contains: a
    /// signature is valid for its message only.
    /// </summary>
    [FuzzTarget("webplatform-elliptic-curves")]
    [FuzzSeedSource(nameof(GetEllipticCurvesSeeds))]
    [FuzzDictionary(nameof(EllipticCurvesTokens))]
    public static void EllipticCurves(byte options, ReadOnlySpan<byte> data)
    {
        Span<byte> bytes = stackalloc byte[Ed448.SignatureSize];
        bytes.Clear();
        data[..Math.Min(data.Length, bytes.Length)].CopyTo(bytes);
        switch (options % 5)
        {
            case 0:
            {
                var scalar = bytes[..Edwards25519ScalarSize];
                scalar[^1] &= 0x7F;
                var expected = Edwards25519Point.Identity;
                for (var i = (scalar.Length * 8) - 1; i >= 0; i--)
                {
                    expected = Edwards25519Point.Double(expected);
                    expected = ((scalar[i / 8] >> (i % 8)) & 1) == 0 ? expected : Edwards25519Point.Add(expected, Edwards25519Point.BasePoint);
                }

                FuzzAssert.True(Edwards25519Point.AreEqual(expected, Edwards25519Point.MultiplyBase(scalar)), "The multiplication of the base point of edwards25519 is wrong");
                FuzzAssert.True(Edwards25519Point.AreEqual(expected, Edwards25519Point.MultiplyVariableTime(Edwards25519Point.BasePoint, scalar)), "The multiplication of a point of edwards25519 is wrong");
                break;
            }

            case 1:
            {
                var scalar = bytes[..Edwards448ScalarSize];
                scalar[^1] &= 0x7F;
                var expected = Edwards448Point.Identity;
                for (var i = (scalar.Length * 8) - 1; i >= 0; i--)
                {
                    expected = Edwards448Point.Double(expected);
                    expected = ((scalar[i / 8] >> (i % 8)) & 1) == 0 ? expected : Edwards448Point.Add(expected, Edwards448Point.BasePoint);
                }

                FuzzAssert.True(Edwards448Point.AreEqual(expected, Edwards448Point.MultiplyBase(scalar)), "The multiplication of the base point of edwards448 is wrong");
                FuzzAssert.True(Edwards448Point.AreEqual(expected, Edwards448Point.MultiplyVariableTime(Edwards448Point.BasePoint, scalar)), "The multiplication of a point of edwards448 is wrong");
                break;
            }

            case 2:
            {
                // a * G + b * G = (a + b) * G
                var curve = (options / 5 % 3) switch { 0 => EcCurve.P256, 1 => EcCurve.P384, _ => EcCurve.P521 };
                var multiplier = curve.GeneratorMultiplier;
                var a = new BigInteger(bytes[..(bytes.Length / 2)], isUnsigned: true) % curve.N;
                var b = new BigInteger(bytes[(bytes.Length / 2)..], isUnsigned: true) % curve.N;
                var sum = multiplier.Multiply(RsaKey.I2Osp((a + b) % curve.N, curve.OrderLength));
                var actual = multiplier.Multiply(RsaKey.I2Osp(a, curve.OrderLength), multiplier.Multiply(RsaKey.I2Osp(b, curve.OrderLength)));
                FuzzAssert.Equal(sum, actual, $"a * G + b * G is not (a + b) * G for {curve.Name}");
                FuzzAssert.True(sum is not { } point || curve.IsOnCurve(point), $"A multiple of the generator is not on {curve.Name}");
                break;
            }

            case 3:
            {
                var privateKey = SHA512.HashData(data).AsSpan(0, Ed25519.KeySize);
                var publicKey = Ed25519.GetPublicKey(privateKey);
                var signature = Ed25519.Sign(privateKey, publicKey, data);
                FuzzAssert.True(Ed25519.Verify(publicKey, data, signature), "The Ed25519 signature is not valid");
                FuzzAssert.False(Ed25519.Verify(publicKey, [.. data, 0], signature), "The Ed25519 signature is valid for another message");

                // The points and the scalar of the input
                _ = Ed25519.Verify(bytes[..Ed25519.KeySize], data, bytes.Slice(Ed25519.KeySize, Ed25519.SignatureSize));
                if (Edwards25519Point.TryDecode(bytes[..Ed25519.KeySize], out var point))
                {
                    FuzzAssert.True(point.Encode().AsSpan().SequenceEqual(bytes[..Ed25519.KeySize]), "The encoding of a point of edwards25519 changed");
                }

                break;
            }

            default:
            {
                var privateKey = SHA512.HashData(data).AsSpan(0, Ed448.KeySize);
                var publicKey = Ed448.GetPublicKey(privateKey);
                var signature = Ed448.Sign(privateKey, publicKey, data, context: []);
                FuzzAssert.True(Ed448.Verify(publicKey, data, signature, context: []), "The Ed448 signature is not valid");
                FuzzAssert.False(Ed448.Verify(publicKey, [.. data, 0], signature, context: []), "The Ed448 signature is valid for another message");

                _ = Ed448.Verify(publicKey, data, bytes, context: []);
                if (Edwards448Point.TryDecode(bytes[..Ed448.KeySize], out var point))
                {
                    FuzzAssert.True(point.Encode().AsSpan().SequenceEqual(bytes[..Ed448.KeySize]), "The encoding of a point of edwards448 changed");
                }

                break;
            }
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetEllipticCurvesSeeds()
    {
        for (var options = 0; options < 15; options++)
        {
            yield return ($"elliptic-curves-{options}-zeros", [(byte)options, .. new byte[Ed448.SignatureSize]]);
            yield return ($"elliptic-curves-{options}-ones", [(byte)options, .. Enumerable.Repeat((byte)0xFF, Ed448.SignatureSize)]);
            yield return ($"elliptic-curves-{options}-carries", [(byte)options, .. Enumerable.Repeat((byte)0x88, Ed448.SignatureSize)]);
            yield return ($"elliptic-curves-{options}-hash", [(byte)options, .. SHA512.HashData([(byte)options]), .. SHA512.HashData([(byte)options, 1])]);
        }

        yield return ("elliptic-curves-ed25519-base-point", [3, .. Edwards25519Point.BasePoint.Encode(), .. Edwards25519Point.BasePoint.Encode(), 1]);
        yield return ("elliptic-curves-ed448-base-point", [4, .. Edwards448Point.BasePoint.Encode(), 1]);
    }
}
