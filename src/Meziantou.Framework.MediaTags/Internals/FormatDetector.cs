namespace Meziantou.Framework.MediaTags.Internals;

internal static class FormatDetector
{
    // Minimum bytes needed for format detection (need enough for OGG page header + Opus/Vorbis identification)
    internal const int MinHeaderSize = 64;

    /// <summary>The GUID of the ASF header object (75B22630-668E-11CF-A6D9-00AA0062CE6C), as stored.</summary>
    private static ReadOnlySpan<byte> AsfHeaderGuid => [0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11, 0xA6, 0xD9, 0x00, 0xAA, 0x00, 0x62, 0xCE, 0x6C];

    /// <summary>The major brands of the image files, which have the structure of an MP4 file but no movie, unless they are animated.</summary>
    private static readonly string[] ImageBrands = ["avif", "avis", "heic", "heix", "heim", "heis", "hevc", "hevx", "mif1", "msf1", "miaf", "jpeg", "jpgs", "crx "];

    /// <summary>
    /// Gets whether the first bytes of the file are the ones of a container or a codec that is not supported, so its extension must not be used.
    /// </summary>
    /// <param name="header">The first bytes of the file, which <see cref="DetectFromHeader"/> does not recognize.</param>
    public static bool IsUnsupportedFormat(ReadOnlySpan<byte> header)
    {
        // Ogg with another codec
        if (header.StartsWith("OggS"u8))
            return true;

        // AAC in ADTS frames: a 12-bit sync word, a version, a layer that is always 0, then a 4-bit sample rate index
        if (header.Length >= 7 && header[0] == 0xFF && (header[1] & 0xF6) == 0xF0 && (header[2] & 0x3C) >> 2 < 13)
            return true;

        // Matroska and WebM
        if (header.StartsWith((ReadOnlySpan<byte>)[0x1A, 0x45, 0xDF, 0xA3]))
            return true;

        // RIFF and IFF files of another type. A RIFF file of type RMP3 is a wrapper around an MP3 stream.
        if (header.Length < 12)
            return false;

        return (header.StartsWith("RIFF"u8) && !header[8..].StartsWith("RMP3"u8)) || header.StartsWith("FORM"u8);
    }

    /// <summary>Gets whether a file with the structure of an MP4 file declares that it is an image.</summary>
    public static bool HasImageBrand(ReadOnlySpan<byte> header)
        => header.Length >= 12 && header[4..].StartsWith("ftyp"u8) && ImageBrands.Contains(Encoding.Latin1.GetString(header.Slice(8, 4)), StringComparer.Ordinal);

    /// <summary>Gets whether the file starts with a UTF-16 byte order mark, which is also the start of an MPEG-1 Layer I frame.</summary>
    /// <remarks><see cref="DetectFromHeader"/> does not recognize such a frame. The one that follows it tells it from a text.</remarks>
    public static bool IsAmbiguousFrame(ReadOnlySpan<byte> header) => header.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]);

    /// <summary>
    /// Detects the media format from the first bytes of the file.
    /// </summary>
    public static MediaFormat? DetectFromHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < 4)
            return null;

        // FLAC: "fLaC"
        if (header[0] == 'f' && header[1] == 'L' && header[2] == 'a' && header[3] == 'C')
            return MediaFormat.Flac;

        // OGG: "OggS"
        if (header[0] == 'O' && header[1] == 'g' && header[2] == 'g' && header[3] == 'S')
            return DetectOggSubFormat(header);

        // RIFF/WAV: "RIFF" + size + "WAVE"
        if (header.Length >= 12 && header[0] == 'R' && header[1] == 'I' && header[2] == 'F' && header[3] == 'F'
            && header[8] == 'W' && header[9] == 'A' && header[10] == 'V' && header[11] == 'E')
            return MediaFormat.Wav;

        // AIFF: "FORM" + size + "AIFF" or "AIFC"
        if (header.Length >= 12 && header[0] == 'F' && header[1] == 'O' && header[2] == 'R' && header[3] == 'M'
            && header[8] == 'A' && header[9] == 'I' && header[10] == 'F' && (header[11] == 'F' || header[11] == 'C'))
            return MediaFormat.Aiff;

        // MP4/M4A: check for ftyp box
        if (header.Length >= 8 && header[4] == 'f' && header[5] == 't' && header[6] == 'y' && header[7] == 'p')
            return MediaFormat.Mp4;

        // Monkey's Audio, WavPack and Musepack, which use APE tags
        if (header.StartsWith("MAC "u8))
            return MediaFormat.MonkeysAudio;

        if (header.StartsWith("wvpk"u8))
            return MediaFormat.WavPack;

        if (header.StartsWith("MPCK"u8) || (header.StartsWith("MP+"u8) && (header[3] & 0x0F) == 7))
            return MediaFormat.Musepack;

        // ASF: the GUID of the header object
        if (header.StartsWith(AsfHeaderGuid))
            return MediaFormat.Asf;

        // ID3v2 tag: "ID3" — this is MP3
        if (header[0] == 'I' && header[1] == 'D' && header[2] == '3')
            return MediaFormat.Mp3;

        if (IsFrameHeader(header) && !IsAmbiguousFrame(header))
            return MediaFormat.Mp3;

        return null;
    }

    /// <summary>
    /// Gets whether the data starts with the header of an MPEG audio frame: a sync word of 11 bits, then a version, a layer, a
    /// bit rate and a sample rate that are not reserved. The bit rate can be the free format, which has no known frame length.
    /// </summary>
    private static bool IsFrameHeader(ReadOnlySpan<byte> header)
    {
        return header[0] == 0xFF
            && (header[1] & 0xE0) == 0xE0
            && (header[1] & 0x18) != 0x08
            && (header[1] & 0x06) != 0
            && (header[2] & 0xF0) != 0xF0
            && (header[2] & 0x0C) != 0x0C;
    }

    /// <summary>
    /// Detects the media format from a file extension.
    /// </summary>
    public static MediaFormat? DetectFromExtension(string filePath)
    {
        var extension = Path.GetExtension(filePath);
        return extension.ToLowerInvariant() switch
        {
            ".mp3" => MediaFormat.Mp3,
            ".ogg" or ".oga" => MediaFormat.OggVorbis,
            ".opus" => MediaFormat.OggOpus,
            ".flac" => MediaFormat.Flac,
            ".m4a" or ".mp4" or ".m4b" or ".m4p" or ".m4r" or ".m4v" or ".mov" or ".3gp" or ".3g2" => MediaFormat.Mp4,
            ".wav" or ".wave" => MediaFormat.Wav,
            ".aif" or ".aiff" or ".aifc" => MediaFormat.Aiff,
            ".ape" => MediaFormat.MonkeysAudio,
            ".wv" => MediaFormat.WavPack,
            ".mpc" or ".mp+" or ".mpp" => MediaFormat.Musepack,
            ".wma" or ".wmv" or ".asf" => MediaFormat.Asf,
            _ => null,
        };
    }

    private static MediaFormat? DetectOggSubFormat(ReadOnlySpan<byte> header)
    {
        // Need to look at the first page's payload to determine codec
        // OGG page header is at least 27 bytes + segment table
        if (header.Length < 28)
            return null;

        var numSegments = header[26];
        var headerSize = 27 + numSegments;

        if (header.Length < headerSize + 8)
            return null;

        var payload = header[headerSize..];

        // Opus: "OpusHead"
        if (payload.Length >= 8
            && payload[0] == 'O' && payload[1] == 'p' && payload[2] == 'u' && payload[3] == 's'
            && payload[4] == 'H' && payload[5] == 'e' && payload[6] == 'a' && payload[7] == 'd')
            return MediaFormat.OggOpus;

        // Vorbis identification packet: 0x01 followed by "vorbis"
        if (payload.Length >= 7
            && payload[0] == 0x01
            && payload[1] == 'v' && payload[2] == 'o' && payload[3] == 'r'
            && payload[4] == 'b' && payload[5] == 'i' && payload[6] == 's')
            return MediaFormat.OggVorbis;

        // Some other codec in an OGG container (Ogg FLAC, Speex, Theora). Reporting it as Vorbis would make
        // reading it succeed with no tags at all, which a caller cannot tell from a genuinely untagged file.
        return null;
    }
}
