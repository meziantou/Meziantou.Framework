// Generates the media fixtures of the tests: small clips of every codec, and for each one the packets that FFmpeg demuxes
// from it (JSON). The demuxer tests compare their packets with the JSON; the decoder tests decode the packets of the JSON.
//
// Usage, from the root of the repository (FFmpeg and FFprobe are downloaded by Meziantou.Prebuilt):
//     dotnet run --project tools/Meziantou.Framework.WebPlatform.MediaFixtures [output folder]
// The default output folder is tests/Meziantou.Framework.WebPlatform.Tests/MediaContainers/Fixtures.
//
// The video has 10 frames of 64x64 pixels at 25 frames per second: the top-left quadrant is gray, 16 + 20 * frame index,
// the other ones are red (top right), green (bottom left) and blue (bottom right). The audio is a sine of 1 kHz, amplitude
// 1/8 (the default of the sine source of FFmpeg), on both channels.
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Meziantou.Prebuilt;

const int Width = 64;
const int Height = 64;
const int Frames = 10;

// The muxers write no random identifier (serial numbers of Ogg, UIDs of Matroska) nor date: running the tool again gives the
// same bytes
string[] bitExactFlags = ["-fflags", "+bitexact"];

// The colors of the segments of h264-colors.mp4, one per second (RGB): the end-to-end test of the video element seeks in
// each segment and checks the color of its screenshot
byte[][] segmentColors = [[0, 255, 0], [0, 0, 255], [255, 0, 0], [255, 255, 255]];

var outputFolder = Path.GetFullPath(args.Length > 0 ? args[0] : Path.Combine(GetSourceFolder(), "..", "..", "tests", "Meziantou.Framework.WebPlatform.Tests", "MediaContainers", "Fixtures"));
Directory.CreateDirectory(outputFolder);

var ffmpeg = (await PrebuiltTools.Ffmpeg.GetOrDownloadAsync()).ToString();
var ffprobe = (await PrebuiltTools.Ffprobe.GetOrDownloadAsync()).ToString();
Console.WriteLine($"FFmpeg {PrebuiltTools.Ffmpeg.Version}: {outputFolder}");

EncodeColorSegments();
EncodeVideo("h264.mp4", ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-bf", "2", "-g", "10", "-x264-params", "bframes=2:b-adapt=0:rc-lookahead=4", "-movflags", "+faststart"]);
EncodeVideo("hevc.mp4", ["-c:v", "libx265", "-pix_fmt", "yuv420p", "-tag:v", "hvc1", "-x265-params", "log-level=error:bframes=2:keyint=10", "-movflags", "+faststart"]);
EncodeVideo("vp8.webm", ["-c:v", "libvpx", "-b:v", "500k", "-g", "10"]);
EncodeVideo("vp9.webm", ["-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p", "-b:v", "500k", "-g", "10"]);
EncodeVideo("av1.mp4", ["-c:v", "libaom-av1", "-pix_fmt", "yuv420p", "-cpu-used", "8", "-g", "10", "-b:v", "500k"]);
EncodeAudio("aac.m4a", ["-c:a", "aac", "-b:a", "128k"], sampleRate: 44100);
EncodeAudio("mp3.mp3", ["-c:a", "libmp3lame", "-b:a", "128k", "-id3v2_version", "0", "-write_xing", "1"], sampleRate: 44100);
EncodeAudio("opus.ogg", ["-c:a", "libopus", "-b:a", "96k"], sampleRate: 48000);
EncodeAudio("vorbis.ogg", ["-c:a", "libvorbis", "-q:a", "3"], sampleRate: 44100);
EncodeAudio("flac.flac", ["-c:a", "flac"], sampleRate: 44100);
foreach (var name in new[] { "h264.mp4", "hevc.mp4", "vp8.webm", "vp9.webm", "av1.mp4", "aac.m4a", "mp3.mp3", "opus.ogg", "vorbis.ogg", "flac.flac" })
{
    Probe(name);
}

return 0;

byte[] CreateVideoFrames()
{
    var data = new byte[Frames * Width * Height * 3];
    var offset = 0;
    for (var index = 0; index < Frames; index++)
    {
        var gray = (byte)(16 + (20 * index));
        for (var y = 0; y < Height; y++)
        {
            for (var x = 0; x < Width; x++)
            {
                (byte R, byte G, byte B) color = (y < Height / 2, x < Width / 2) switch
                {
                    (true, true) => (gray, gray, gray),
                    (true, false) => (255, 0, 0),
                    (false, true) => (0, 255, 0),
                    (false, false) => (0, 0, 255),
                };
                data[offset++] = color.R;
                data[offset++] = color.G;
                data[offset++] = color.B;
            }
        }
    }

    return data;
}

void EncodeVideo(string name, string[] arguments)
{
    Run(ffmpeg, ["-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{Width}x{Height}", "-r", "25", "-i", "-", .. arguments, .. bitExactFlags, name], CreateVideoFrames());
}

void EncodeAudio(string name, string[] arguments, int sampleRate)
{
    Run(ffmpeg, ["-y", "-loglevel", "error", "-f", "lavfi", "-i", $"sine=frequency=1000:sample_rate={sampleRate}:duration=0.5",
        "-filter_complex", "[0:a]volume=1.0,pan=stereo|c0=c0|c1=c0[a]", "-map", "[a]", .. arguments, .. bitExactFlags, name]);
}

// A video of 4 seconds, 64x64 pixels at 10 frames per second, with a key frame per second and B-frames
void EncodeColorSegments()
{
    var data = new byte[segmentColors.Length * 10 * Width * Height * 3];
    var offset = 0;
    foreach (var color in segmentColors)
    {
        for (var pixel = 0; pixel < 10 * Width * Height; pixel++)
        {
            color.CopyTo(data, offset);
            offset += 3;
        }
    }

    Run(ffmpeg, ["-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", $"{Width}x{Height}", "-r", "10", "-i", "-",
        "-c:v", "libx264", "-pix_fmt", "yuv420p", "-profile:v", "main", "-bf", "2", "-g", "10", "-movflags", "+faststart", .. bitExactFlags, "h264-colors.mp4"], data);
}

void Probe(string name)
{
    var output = Run(ffprobe, ["-loglevel", "error", "-show_streams", "-show_packets", "-show_data", "-of", "json", name]);
    using var info = JsonDocument.Parse(output);
    var stream = info.RootElement.GetProperty("streams")[0];
    var extradata = stream.TryGetProperty("extradata", out var extradataText) ? HexdumpToBytes(extradataText.GetString()!) : [];
    var codecName = stream.GetProperty("codec_name").GetString()!;
    var timeBase = stream.GetProperty("time_base").GetString()!.Split('/');
    var timeBaseNumerator = long.Parse(timeBase[0], CultureInfo.InvariantCulture);
    var timeBaseDenominator = long.Parse(timeBase[1], CultureInfo.InvariantCulture);
    long Microseconds(JsonElement value) => (long)Math.Round(GetInt64(value) * 1_000_000 * timeBaseNumerator / (double)timeBaseDenominator, MidpointRounding.ToEven);

    using var file = File.Create(Path.Combine(outputFolder, name + ".json"));
    using (var writer = new Utf8JsonWriter(file, new JsonWriterOptions { Indented = true, IndentSize = 1, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
    {
        writer.WriteStartObject();
        writer.WriteString("file", name);
        writer.WriteString("codec", GetCodecString(codecName, extradata));
        if (GetDescription(codecName, extradata) is { } description)
        {
            writer.WriteString("description", description);
        }
        else
        {
            writer.WriteNull("description");
        }

        writer.WriteStartArray("packets");
        foreach (var packet in info.RootElement.GetProperty("packets").EnumerateArray())
        {
            writer.WriteStartObject();
            writer.WriteNumber("timestamp", Microseconds(packet.GetProperty("pts")));
            writer.WriteNumber("duration", packet.TryGetProperty("duration", out var duration) ? Microseconds(duration) : 0);
            writer.WriteBoolean("key", packet.GetProperty("flags").GetString()!.Contains('K', StringComparison.Ordinal));
            writer.WriteString("data", Convert.ToBase64String(HexdumpToBytes(packet.GetProperty("data").GetString()!)));
            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        if (stream.GetProperty("codec_type").GetString() == "video")
        {
            writer.WriteNumber("codedWidth", stream.GetProperty("width").GetInt32());
            writer.WriteNumber("codedHeight", stream.GetProperty("height").GetInt32());
        }
        else
        {
            writer.WriteNumber("sampleRate", GetInt64(stream.GetProperty("sample_rate")));
            writer.WriteNumber("numberOfChannels", stream.GetProperty("channels").GetInt32());
        }

        writer.WriteEndObject();
    }

    file.Write("\n"u8);
}

// FFprobe writes some numbers as strings (sample_rate) and others as numbers (pts, duration)
static long GetInt64(JsonElement value) => value.ValueKind == JsonValueKind.String ? long.Parse(value.GetString()!, CultureInfo.InvariantCulture) : value.GetInt64();

// The hexadecimal dump of -show_data: "00000000: 0000 0001 6742 c01e ...  ....gB..", 16 bytes per line
static byte[] HexdumpToBytes(string text)
{
    var result = new List<byte>();
    foreach (var line in text.Split('\n'))
    {
        var colon = line.IndexOf(':', StringComparison.Ordinal);
        if (colon < 0)
            continue;

        var rest = line[(colon + 1)..];
        var hex = rest[Math.Min(1, rest.Length)..Math.Min(40, rest.Length)].Replace(" ", "", StringComparison.Ordinal);
        result.AddRange(Convert.FromHexString(hex));
    }

    return [.. result];
}

static string GetHevcCodecString(byte[] hvcc)
{
    var profileSpace = hvcc[1] >> 6;
    var tier = (hvcc[1] >> 5) & 1;
    var profileIdc = hvcc[1] & 0x1F;
    var compatibility = (uint)((hvcc[2] << 24) | (hvcc[3] << 16) | (hvcc[4] << 8) | hvcc[5]);
    uint reversedCompatibility = 0;
    for (var bit = 0; bit < 32; bit++)
    {
        reversedCompatibility = (reversedCompatibility << 1) | ((compatibility >> bit) & 1);
    }

    var constraints = hvcc[6..12].ToList();
    while (constraints.Count > 0 && constraints[^1] == 0)
    {
        constraints.RemoveAt(constraints.Count - 1);
    }

    var result = new StringBuilder();
    result.Append(CultureInfo.InvariantCulture, $"hvc1.{(profileSpace == 0 ? "" : ((char)('A' + profileSpace - 1)).ToString())}{profileIdc}.{reversedCompatibility:X}.{(tier != 0 ? 'H' : 'L')}{hvcc[12]}");
    foreach (var constraint in constraints)
    {
        result.Append(CultureInfo.InvariantCulture, $".{constraint:X}");
    }

    return result.ToString();
}

static string GetCodecString(string codecName, byte[] extradata) => codecName switch
{
    "h264" => string.Create(CultureInfo.InvariantCulture, $"avc1.{extradata[1]:x2}{extradata[2]:x2}{extradata[3]:x2}"),
    "hevc" => GetHevcCodecString(extradata),
    "vp8" => "vp8",
    "vp9" => "vp09.00.10.08",
    "av1" => string.Create(CultureInfo.InvariantCulture, $"av01.{extradata[1] >> 5}.{extradata[1] & 0x1F:D2}{((extradata[2] & 0x80) != 0 ? 'H' : 'M')}.08"),
    "aac" => "mp4a.40.2",
    "mp3" or "opus" or "flac" or "vorbis" => codecName,
    _ => throw new InvalidOperationException("Unexpected codec: " + codecName),
};

static string? GetDescription(string codecName, byte[] extradata)
{
    if (extradata.Length == 0 || codecName == "mp3")
        return null;

    // WebCodecs: the "fLaC" marker followed by the metadata blocks; FFmpeg keeps the STREAMINFO block only
    if (codecName == "flac" && !extradata.AsSpan().StartsWith("fLaC"u8))
    {
        extradata = [.. "fLaC"u8, 0x80, 0, 0, (byte)extradata.Length, .. extradata];
    }

    return Convert.ToBase64String(extradata);
}

string Run(string fileName, string[] arguments, byte[]? input = null)
{
    var startInfo = new ProcessStartInfo(fileName)
    {
        WorkingDirectory = outputFolder,
        RedirectStandardInput = input is not null,
        RedirectStandardOutput = true,
        UseShellExecute = false,
    };
    foreach (var argument in arguments)
    {
        startInfo.ArgumentList.Add(argument);
    }

    using var process = Process.Start(startInfo)!;
    var output = process.StandardOutput.ReadToEndAsync();
    if (input is not null)
    {
        process.StandardInput.BaseStream.Write(input);
        process.StandardInput.Close();
    }

    process.WaitForExit();
    if (process.ExitCode != 0)
        throw new InvalidOperationException($"{Path.GetFileName(fileName)} {string.Join(' ', arguments)} exited with code {process.ExitCode}");

    return output.GetAwaiter().GetResult();
}

static string GetSourceFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
