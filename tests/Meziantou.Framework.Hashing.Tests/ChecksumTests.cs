using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace Meziantou.Framework.Hashing.Tests;

// CRC-32 (ISO 3309), CRC-32C (RFC 3720) and Adler-32 (RFC 1950)
public sealed class ChecksumTests
{
    [Theory]
    [InlineData("", 0x00000000u)]
    [InlineData("123456789", 0xCBF43926u)]
    [InlineData("IEND", 0xAE426082u)]
    public void Crc32_PublishedVectors(string text, uint expected)
    {
        Assert.Equal(expected, Crc32.Compute(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void Crc32_Usage()
    {
        #region Crc32_Usage
        var crc = Crc32.Compute("123456789"u8);
        Assert.Equal(0xCBF43926u, crc);

        // The CRC of data received in several parts
        var running = Crc32.Compute("1234"u8);
        running = Crc32.Append(running, "56789"u8);
        Assert.Equal(crc, running);
        #endregion
    }

    [Fact]
    public void Crc32_AppendToEmptyData()
    {
        Assert.Equal(Crc32.Compute("123456789"u8), Crc32.Append(0, "123456789"u8));
        Assert.Equal(Crc32.Compute("123456789"u8), Crc32.Append(Crc32.Compute("123456789"u8), []));
    }

    // The value of "123456789" in the catalogue of parametrised CRC algorithms (CRC-32/ISCSI)
    [Theory]
    [InlineData("", 0x00000000u)]
    [InlineData("123456789", 0xE3069283u)]
    public void Crc32C_PublishedVectors(string text, uint expected)
    {
        Assert.Equal(expected, Crc32C.Compute(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void Crc32C_IscsiVectors()
    {
        // https://www.rfc-editor.org/rfc/rfc3720#appendix-B.4
        Assert.Equal(0x8A9136AAu, Crc32C.Compute(new byte[32]));
        Assert.Equal(0x62A8AB43u, Crc32C.Compute(Enumerable.Repeat((byte)0xFF, 32).ToArray()));
        Assert.Equal(0x46DD794Eu, Crc32C.Compute(Enumerable.Range(0, 32).Select(i => (byte)i).ToArray()));
        Assert.Equal(0x113FDB5Cu, Crc32C.Compute(Enumerable.Range(0, 32).Select(i => (byte)(31 - i)).ToArray()));
    }

    [Fact]
    public void Crc32C_Usage()
    {
        #region Crc32C_Usage
        var crc = Crc32C.Compute("123456789"u8);
        Assert.Equal(0xE3069283u, crc);

        // The CRC of data received in several parts
        var running = Crc32C.Compute("1234"u8);
        running = Crc32C.Append(running, "56789"u8);
        Assert.Equal(crc, running);
        #endregion
    }

    [Fact]
    public void Crc32C_AppendToEmptyData()
    {
        Assert.Equal(Crc32C.Compute("123456789"u8), Crc32C.Append(0, "123456789"u8));
        Assert.Equal(Crc32C.Compute("123456789"u8), Crc32C.Append(Crc32C.Compute("123456789"u8), []));
    }

    [Theory]
    [InlineData("", 0x00000001u)]
    [InlineData("Wikipedia", 0x11E60398u)]
    public void Adler32_PublishedVectors(string text, uint expected)
    {
        Assert.Equal(expected, Adler32.Compute(Encoding.ASCII.GetBytes(text)));
    }

    [Fact]
    public void Adler32_Usage()
    {
        #region Adler32_Usage
        var checksum = Adler32.Compute("Wikipedia"u8);
        Assert.Equal(0x11E60398u, checksum);

        // The checksum of data received in several parts
        var running = Adler32.Compute("Wiki"u8);
        running = Adler32.Append(running, "pedia"u8);
        Assert.Equal(checksum, running);
        #endregion
    }

    [Fact]
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    public void Append_MatchesComputeOverTheWholeInput()
    {
        var random = new Random(31);
        var data = new byte[20_000];
        random.NextBytes(data);
        int[] splits = [0, 1, 7, 64, 5552, 10_000, 19_999, 20_000];
        foreach (var split in splits)
        {
            Assert.Equal(Crc32.Compute(data), Crc32.Append(Crc32.Compute(data.AsSpan(0, split)), data.AsSpan(split)));
            Assert.Equal(Crc32C.Compute(data), Crc32C.Append(Crc32C.Compute(data.AsSpan(0, split)), data.AsSpan(split)));
            Assert.Equal(Adler32.Compute(data), Adler32.Append(Adler32.Compute(data.AsSpan(0, split)), data.AsSpan(split)));
        }
    }

    [Fact]
    public void Crc32_Update_MatchesTheByteAtATimeReference()
    {
        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.Update);
    }

    [Fact]
    public void Crc32_UpdateTables_MatchesTheByteAtATimeReference()
    {
        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdateTables);
    }

    [Fact]
    public void Crc32_UpdateCrcInstructions_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Crc32Polynomial.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdateCrcInstructions);
    }

    [Fact]
    public void Crc32_UpdatePolynomialMultiply_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(System.Runtime.Intrinsics.Arm.Crc32.Arm64.IsSupported && System.Runtime.Intrinsics.Arm.Aes.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdatePolynomialMultiply);
    }

    [Fact]
    public void Crc32_UpdateCarrylessMultiply_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdateCarrylessMultiply);
    }

    [Fact]
    public void Crc32_UpdateCarrylessMultiply256_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.V256.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdateCarrylessMultiply256);
    }

    [Fact]
    public void Crc32_UpdateCarrylessMultiply512_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.V512.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32Polynomial>.UpdateScalar, Crc32Core<Crc32Polynomial>.UpdateCarrylessMultiply512);
    }

    [Fact]
    public void Crc32C_Update_MatchesTheByteAtATimeReference()
    {
        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.Update);
    }

    [Fact]
    public void Crc32C_UpdateTables_MatchesTheByteAtATimeReference()
    {
        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdateTables);
    }

    [Fact]
    public void Crc32C_UpdateCrcInstructions_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Crc32CPolynomial.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdateCrcInstructions);
    }

    [Fact]
    public void Crc32C_UpdatePolynomialMultiply_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(System.Runtime.Intrinsics.Arm.Crc32.Arm64.IsSupported && System.Runtime.Intrinsics.Arm.Aes.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdatePolynomialMultiply);
    }

    [Fact]
    public void Crc32C_UpdateCarrylessMultiply_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdateCarrylessMultiply);
    }

    [Fact]
    public void Crc32C_UpdateCarrylessMultiply256_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.V256.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdateCarrylessMultiply256);
    }

    [Fact]
    public void Crc32C_UpdateCarrylessMultiply512_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Pclmulqdq.V512.IsSupported, "The instructions are not supported on this processor");

        AssertCrcPathMatchesTheReference(Crc32Core<Crc32CPolynomial>.UpdateScalar, Crc32Core<Crc32CPolynomial>.UpdateCarrylessMultiply512);
    }

    [Fact]
    public void Adler32_Update_MatchesTheByteAtATimeReference()
    {
        AssertAdler32PathMatchesTheReference(Adler32.Update);
    }

    [Fact]
    public void Adler32_UpdateVector128_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Vector128.IsHardwareAccelerated, "The instructions are not supported on this processor");

        AssertAdler32PathMatchesTheReference(Adler32.UpdateVector128);
    }

    [Fact]
    public void Adler32_UpdateAdvSimd_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(System.Runtime.Intrinsics.Arm.AdvSimd.IsSupported, "The instructions are not supported on this processor");

        AssertAdler32PathMatchesTheReference(Adler32.UpdateAdvSimd);
    }

    [Fact]
    public void Adler32_UpdateSsse3_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Ssse3.IsSupported, "The instructions are not supported on this processor");

        AssertAdler32PathMatchesTheReference(Adler32.UpdateSsse3);
    }

    [Fact]
    public void Adler32_UpdateAvx2_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Avx2.IsSupported, "The instructions are not supported on this processor");

        AssertAdler32PathMatchesTheReference(Adler32.UpdateAvx2);
    }

    [Fact]
    public void Adler32_UpdateAvx512_MatchesTheByteAtATimeReference()
    {
        global::Xunit.Assert.SkipUnless(Avx512BW.IsSupported, "The instructions are not supported on this processor");

        AssertAdler32PathMatchesTheReference(Adler32.UpdateAvx512);
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void AssertCrcPathMatchesTheReference(ChecksumUpdate reference, ChecksumUpdate update)
    {
        // Every length up to 1100 covers every tail of the 16-byte to 256-byte steps; an odd start makes the loads unaligned
        var random = new Random(34);
        var data = new byte[70_000];
        random.NextBytes(data);
        for (var length = 0; length <= 1100; length++)
        {
            Assert.Equal(reference(0xFFFFFFFF, data.AsSpan(1, length)), update(0xFFFFFFFF, data.AsSpan(1, length)));
            Assert.Equal(reference(0x12345678, data.AsSpan(0, length)), update(0x12345678, data.AsSpan(0, length)));
        }

        foreach (var length in (int[])[5535, 5536, 5537, 5552, 11_073, 70_000])
        {
            foreach (var initial in (uint[])[0, 1, 0xFFF0FFF0, 0xFFFFFFFF])
            {
                Assert.Equal(reference(initial, data.AsSpan(0, length)), update(initial, data.AsSpan(0, length)));
            }
        }

        Array.Fill(data, (byte)0xFF);
        Assert.Equal(reference(0xFFFFFFFF, data), update(0xFFFFFFFF, data));
    }

    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Deterministic seeded test inputs.")]
    private static void AssertAdler32PathMatchesTheReference(ChecksumUpdate update)
    {
        // Every length up to 3000 covers every tail of the 16-byte and 32-byte steps; an odd start makes the loads unaligned.
        // The extreme bytes (all 0xFF) maximize every partial sum.
        var random = new Random(33);
        var data = new byte[70_000];
        random.NextBytes(data);
        var ones = new byte[200_000];
        Array.Fill(ones, (byte)0xFF);
        for (var length = 0; length <= 3000; length++)
        {
            Assert.Equal(Adler32.UpdateScalar(1, data.AsSpan(1, length)), update(1, data.AsSpan(1, length)));
            Assert.Equal(Adler32.UpdateScalar(0x12345678 % 65521, data.AsSpan(0, length)), update(0x12345678 % 65521, data.AsSpan(0, length)));
            Assert.Equal(Adler32.UpdateScalar(0xFFF0FFF0, ones.AsSpan(0, length)), update(0xFFF0FFF0, ones.AsSpan(0, length)));
        }

        foreach (var length in (int[])[5535, 5536, 5537, 5552, 11_073, 70_000])
        {
            foreach (var initial in (uint[])[1, 0xFFF0FFF0, 0x12345678 % 65521, 0x000E000E])
            {
                Assert.Equal(Adler32.UpdateScalar(initial, data.AsSpan(0, length)), update(initial, data.AsSpan(0, length)));
            }
        }

        Assert.Equal(Adler32.UpdateScalar(0xFFF0FFF0, ones), update(0xFFF0FFF0, ones));
    }

    private delegate uint ChecksumUpdate(uint value, ReadOnlySpan<byte> data);
}
