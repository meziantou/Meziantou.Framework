namespace Meziantou.Framework.MediaTags.Tests;

public sealed class MediaFileDetectionTests
{
    private static string GetTestFilePath(string fileName) => Path.Combine("TestFiles", fileName);

    [Fact]
    public void DetectFormat_Mp3()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.mp3"));
        Assert.Equal(MediaFormat.Mp3, format);
    }

    [Fact]
    public void DetectFormat_Ogg()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.ogg"));
        Assert.Equal(MediaFormat.OggVorbis, format);
    }

    [Fact]
    public void DetectFormat_Opus()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.opus"));
        Assert.Equal(MediaFormat.OggOpus, format);
    }

    [Fact]
    public void DetectFormat_Flac()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.flac"));
        Assert.Equal(MediaFormat.Flac, format);
    }

    [Fact]
    public void DetectFormat_M4a()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.m4a"));
        Assert.Equal(MediaFormat.Mp4, format);
    }

    [Fact]
    public void DetectFormat_Wav()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.wav"));
        Assert.Equal(MediaFormat.Wav, format);
    }

    [Fact]
    public void DetectFormat_Aiff()
    {
        var format = MediaFile.DetectFormat(GetTestFilePath("basic.aiff"));
        Assert.Equal(MediaFormat.Aiff, format);
    }

    [Fact]
    public void DetectFormat_FromStream_Mp3()
    {
        using var stream = File.OpenRead(GetTestFilePath("basic.mp3"));
        var format = MediaFile.DetectFormat(stream);
        Assert.Equal(MediaFormat.Mp3, format);
        Assert.Equal(0, stream.Position); // Position should be restored
    }

    [Fact]
    public void DetectFormat_UnknownFile_ReturnsNull()
    {
        using var stream = new MemoryStream([0x00, 0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08, 0x09, 0x0A, 0x0B]);
        var format = MediaFile.DetectFormat(stream);
        Assert.Null(format);
    }

    [Fact]
    public void DetectFormat_FlacWithLeadingId3AndFooter_DetectsFlac()
    {
        var tempFile = Path.GetTempFileName() + ".flac";
        try
        {
            using (var output = File.Create(tempFile))
            {
                output.Write("ID3"u8);
                output.Write([0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
                output.Write([(byte)'3', (byte)'D', (byte)'I', 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00]);
                using var input = File.OpenRead(GetTestFilePath("basic.flac"));
                input.CopyTo(output);
            }

            var format = MediaFile.DetectFormat(tempFile);
            Assert.Equal(MediaFormat.Flac, format);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void DetectFormat_Id3v2DeclaringAMissingFooter_DetectsTheFormatRightAfterTheTag()
    {
        // The header declares a footer that is not there: the FLAC stream starts right after the tag, and "MAC ", 10 bytes
        // further, is in the content of a metadata block
        byte[] file =
        [
            .. "ID3"u8, 0x04, 0x00, 0x10, 0x00, 0x00, 0x00, 0x00,
            .. "fLaC"u8, 0x82, 0x00, 0x00, 0x06, 0x00, 0x20, .. "MAC "u8,
            0x66, 0xAA,
        ];

        Assert.Equal(MediaFormat.Flac, MediaFile.DetectFormat(new MemoryStream(file)));

        using var output = new MemoryStream();
        var result = MediaFile.WriteTags(new MemoryStream(file), output, new MediaTagInfo { Title = "Title" }, MediaFormat.Flac);
        Assert.True(result.IsSuccess, result.ErrorMessage);
        output.Position = 0;
        Assert.Equal(MediaFormat.Flac, MediaFile.DetectFormat(output));
    }

    /// <summary>Checks that a content is not supported, from a stream and from a file with each extension.</summary>
    private static void CheckUnsupported(byte[] content, params string[] extensions)
    {
        Assert.Null(MediaFile.DetectFormat(new MemoryStream(content)));
        Assert.Equal(MediaTagError.UnsupportedFormat, MediaFile.ReadTags(new MemoryStream(content)).Error);

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            foreach (var extension in extensions)
            {
                var path = Path.Combine(directory.FullName, "file" + extension);
                File.WriteAllBytes(path, content);
                Assert.Null(MediaFile.DetectFormat(path));
                Assert.Equal(MediaTagError.UnsupportedFormat, MediaFile.ReadTags(path).Error);
                Assert.Equal(MediaTagError.UnsupportedFormat, MediaFile.WriteTags(path, new MediaTagInfo { Title = "Title" }).Error);
                Assert.Equal(MediaTagError.UnsupportedFormat, MediaFile.RemoveTags(path).Error);
                Assert.Equal(content, File.ReadAllBytes(path));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("Exact Audio Copy V1.6 from 23. October 2020")]
    [InlineData("\u4EE3\u7801 \u97F3\u4E50 playlist")]
    public void DetectFormat_Utf16Text_IsNotRecognized(string text)
        => CheckUnsupported([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(string.Concat(Enumerable.Repeat(text, 100)))], ".log", ".cue", ".m3u");

    [Theory]
    [InlineData(0xF1)]
    [InlineData(0xF9)]
    public void DetectFormat_AdtsAac_IsNotRecognized(byte secondByte)
        => CheckUnsupported([0xFF, secondByte, 0x50, 0x80, 0x02, 0x1F, 0xFC, .. new byte[100]], ".aac", ".mp3");

    [Theory]
    [InlineData("\u007FFLAC\u0001\u0000")]
    [InlineData("Speex   1.2")]
    [InlineData("\u0080theora\u0003")]
    public void DetectFormat_OggWithAnotherCodec_IsNotRecognized(string packet)
    {
        var ogg = File.ReadAllBytes(GetTestFilePath("basic.ogg"));
        Encoding.Latin1.GetBytes(packet).CopyTo(ogg, 27 + ogg[26]);

        CheckUnsupported(ogg, ".ogg", ".oga", ".opus");
    }

    [Theory]
    [InlineData("RIFF\0\0\0\0AVI LIST")]
    [InlineData("FORM\0\0\0\u00108SVXVHDR")]
    [InlineData("\u001A\u0045\u00DF\u00A3\u009F\u0042\u0086\u0081")]
    public void DetectFormat_OtherContainer_IsNotRecognized(string content)
        => CheckUnsupported(Encoding.Latin1.GetBytes(content), ".wav", ".aiff", ".mp3");

    [Theory]
    [InlineData("avif")]
    [InlineData("heic")]
    [InlineData("mif1")]
    public void DetectFormat_Image_IsNotRecognizedWithoutAMovie(string brand)
    {
        byte[] type = [0, 0, 0, 16, .. "ftyp"u8, .. Encoding.Latin1.GetBytes(brand), 0, 0, 0, 0];
        CheckUnsupported([.. type, 0, 0, 0, 12, .. "meta"u8, 0, 0, 0, 0], ".avif", ".mp4");

        byte[] animated = [.. type, 0, 0, 0, 12, .. "meta"u8, 0, 0, 0, 0, 0, 0, 0, 8, .. "moov"u8];
        Assert.Equal(MediaFormat.Mp4, MediaFile.DetectFormat(new MemoryStream(animated)));
    }

    [Theory]
    [InlineData(0xFF, 0xFB, 0x90)] // MPEG-1 Layer III
    [InlineData(0xFF, 0xFA, 0x90)] // MPEG-1 Layer III with a CRC
    [InlineData(0xFF, 0xF3, 0x90)] // MPEG-2 Layer III
    [InlineData(0xFF, 0xE3, 0x90)] // MPEG-2.5 Layer III
    [InlineData(0xFF, 0xFD, 0x90)] // MPEG-1 Layer II
    [InlineData(0xFF, 0xFF, 0x90)] // MPEG-1 Layer I
    [InlineData(0xFF, 0xFB, 0x00)] // Free format
    public void DetectFormat_MpegAudioFrame(byte first, byte second, byte third)
        => Assert.Equal(MediaFormat.Mp3, MediaFile.DetectFormat(new MemoryStream([first, second, third, 0, .. new byte[60]])));

    [Theory]
    [InlineData(0xFF, 0xEB, 0x90)] // Reserved version
    [InlineData(0xFF, 0xF8, 0x90)] // Reserved layer
    [InlineData(0xFF, 0xFB, 0xF0)] // Reserved bit rate
    [InlineData(0xFF, 0xFB, 0x9C)] // Reserved sample rate
    [InlineData(0xFF, 0xFF, 0xFF)] // Padding
    public void DetectFormat_ReservedMpegAudioFrame_IsNotRecognized(byte first, byte second, byte third)
        => Assert.Null(MediaFile.DetectFormat(new MemoryStream([first, second, third, 0, .. new byte[60]])));

    [Fact]
    public void DetectFormat_LayerIFrameWithACrc_NeedsASecondFrame()
    {
        // 256 kbit/s at 44.1 kHz: a frame of 276 bytes, whose first two bytes are a UTF-16 byte order mark
        byte[] frame = [0xFF, 0xFE, 0x80, 0x00, .. new byte[272]];
        Assert.Equal(MediaFormat.Mp3, MediaFile.DetectFormat(new MemoryStream([.. frame, .. frame])));
        Assert.Null(MediaFile.DetectFormat(new MemoryStream(frame)));
    }

    [Fact]
    public void ReadTags_Mp3WithJunkBeforeTheFirstFrame_UsesTheExtension()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "file.mp3");
            File.WriteAllBytes(path, [.. new byte[100], .. File.ReadAllBytes(GetTestFilePath("basic.mp3"))]);

            Assert.Equal(MediaFormat.Mp3, MediaFile.DetectFormat(path));
            Assert.True(MediaFile.ReadTags(path).IsSuccess);
            Assert.True(MediaFile.WriteTags(path, new MediaTagInfo { Title = "New title" }).IsSuccess);
            Assert.Equal("New title", MediaFile.ReadTags(path).Value.Title);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }
}
