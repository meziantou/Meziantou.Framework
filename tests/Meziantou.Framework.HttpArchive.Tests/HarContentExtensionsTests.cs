namespace Meziantou.Framework.HttpArchive.Tests;

public sealed class HarContentExtensionsTests
{
    [Fact]
    public void Documentation_TryGetRawData()
    {
        #region HarContent_TryGetRawData
        var text = new HarContent { MimeType = "text/plain", Text = "hello" };
        Assert.True(text.TryGetRawData(out var textBytes));
        Assert.Equal("hello"u8.ToArray(), textBytes);

        var binary = new HarContent { MimeType = "image/png", Encoding = "base64", Text = "iVBORw==" };
        Assert.True(binary.TryGetRawData(out var binaryBytes));
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], binaryBytes);

        // No text, invalid base64 or an unknown encoding: no bytes
        var notCaptured = new HarContent { MimeType = "image/png", Size = 1024 };
        Assert.False(notCaptured.TryGetRawData(out _));
        var unknownEncoding = new HarContent { Encoding = "quoted-printable", Text = "=41" };
        Assert.False(unknownEncoding.TryGetRawData(out _));
        #endregion
    }

    [Fact]
    public void TryGetRawData_PlainText()
    {
        var content = new HarContent { MimeType = "text/plain", Text = "hello" };

        Assert.True(content.TryGetRawData(out var rawData));
        Assert.Equal("hello"u8.ToArray(), rawData);
    }

    [Fact]
    public void TryGetRawData_Base64()
    {
        var binaryData = new byte[] { 0x89, 0x50, 0x4E, 0x47 };
        var content = new HarContent { MimeType = "image/png", Text = Convert.ToBase64String(binaryData), Encoding = "base64" };

        Assert.True(content.TryGetRawData(out var rawData));
        Assert.Equal(binaryData, rawData);
    }

    [Fact]
    public void TryGetRawData_InvalidBase64()
    {
        var content = new HarContent { MimeType = "image/png", Text = "not!valid!base64", Encoding = "base64" };

        Assert.False(content.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Fact]
    public void TryGetRawData_UnknownEncoding()
    {
        var content = new HarContent { MimeType = "text/plain", Text = "48656c6c6f", Encoding = "hex" };

        Assert.False(content.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Fact]
    public void TryGetRawData_NoText()
    {
        var content = new HarContent { MimeType = "" };

        Assert.False(content.TryGetRawData(out var rawData));
        Assert.Null(rawData);
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData(" ", 0)]
    [InlineData("AA==", 1)]
    [InlineData("AAA=", 2)]
    [InlineData("AAAA", 3)]
    [InlineData("AAAAAA==", 4)]
    [InlineData("AAAA\r\nAAA=", 5)]
    [InlineData(" A A = = ", 1)]
    [InlineData("AAA=\n", 2)]
    public void TryGetRawData_Base64Length(string text, int expectedLength)
    {
        var content = new HarContent { Text = text, Encoding = "base64" };

        Assert.True(content.TryGetRawData(out var rawData));
        Assert.HasCount(expectedLength, rawData);
    }

    [Theory]
    [InlineData("=")]
    [InlineData("====")]
    [InlineData("A")]
    [InlineData("AA=")]
    [InlineData("A===")]
    public void TryGetRawData_InvalidBase64Padding(string text)
    {
        var content = new HarContent { Text = text, Encoding = "base64" };

        Assert.False(content.TryGetRawData(out _));
    }

    [Theory]
    [InlineData(299_998)]
    [InlineData(299_999)]
    [InlineData(300_000)]
    public void TryGetRawData_Base64WithoutWhiteSpaceIsAllocatedOnce(int length)
    {
        var content = new HarContent { Text = Convert.ToBase64String(new byte[length]), Encoding = "base64" };
        Assert.True(content.TryGetRawData(out _));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var result = content.TryGetRawData(out var rawData);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(result);
        Assert.HasCount(length, rawData!);
        Assert.True(allocated < length + 1024, $"{allocated} bytes were allocated");
    }

    [Fact]
    public void TryGetRawData_TextIsUtf8WhateverTheCharset()
    {
        var content = new HarContent { MimeType = "text/plain; charset=iso-8859-1", Text = "é" };
        var postData = new HarPostData { MimeType = "text/plain; charset=iso-8859-1", Text = "é" };

        Assert.True(content.TryGetRawData(out var contentBytes));
        Assert.True(postData.TryGetRawData(out var postDataBytes));
        Assert.Equal("é"u8.ToArray(), contentBytes);
        Assert.Equal("é"u8.ToArray(), postDataBytes);
    }
}
