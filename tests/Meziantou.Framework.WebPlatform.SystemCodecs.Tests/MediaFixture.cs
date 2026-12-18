using System.Text.Json;
using Meziantou.Framework.WebPlatform.WebCodecs;

namespace Meziantou.Framework.WebPlatform.SystemCodecs.Tests;

/// <summary>
/// The packets of a media fixture, demuxed by FFmpeg (<c>tests/Meziantou.Framework.WebPlatform.Tests/MediaContainers/Fixtures/generate.py</c>).
/// The video has 10 frames of 64x64 pixels at 25 frames per second: the top-left quadrant is gray (16 + 20 * frame index),
/// the other ones are red, green and blue. The audio is a sine of 1 kHz, amplitude 1/8 (the default of the sine source of
/// FFmpeg), on two channels, for 0.5 second.
/// </summary>
internal sealed class MediaFixture
{
    public required string Codec { get; init; }
    public byte[]? Description { get; init; }
    public uint CodedWidth { get; init; }
    public uint CodedHeight { get; init; }
    public uint SampleRate { get; init; }
    public uint NumberOfChannels { get; init; }
    public required IReadOnlyList<MediaFixturePacket> Packets { get; init; }

    public static MediaFixture Load(string name)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json");
        using var document = JsonDocument.Parse(File.ReadAllBytes(path));
        var root = document.RootElement;
        return new MediaFixture
        {
            Codec = root.GetProperty("codec").GetString()!,
            Description = root.GetProperty("description").ValueKind == JsonValueKind.String ? Convert.FromBase64String(root.GetProperty("description").GetString()!) : null,
            CodedWidth = root.TryGetProperty("codedWidth", out var width) ? width.GetUInt32() : 0,
            CodedHeight = root.TryGetProperty("codedHeight", out var height) ? height.GetUInt32() : 0,
            SampleRate = root.TryGetProperty("sampleRate", out var sampleRate) ? sampleRate.GetUInt32() : 0,
            NumberOfChannels = root.TryGetProperty("numberOfChannels", out var channels) ? channels.GetUInt32() : 0,
            Packets = [.. root.GetProperty("packets").EnumerateArray().Select(packet => new MediaFixturePacket(
                packet.GetProperty("timestamp").GetInt64(),
                packet.GetProperty("duration").GetInt64(),
                packet.GetProperty("key").GetBoolean(),
                Convert.FromBase64String(packet.GetProperty("data").GetString()!)))],
        };
    }

    public VideoDecoderConfig CreateVideoConfig(HardwareAcceleration hardwareAcceleration = HardwareAcceleration.NoPreference) => new()
    {
        Codec = Codec,
        Description = Description,
        CodedWidth = CodedWidth,
        CodedHeight = CodedHeight,
        HardwareAcceleration = hardwareAcceleration,
    };

    public AudioDecoderConfig CreateAudioConfig() => new()
    {
        Codec = Codec,
        Description = Description,
        SampleRate = SampleRate,
        NumberOfChannels = NumberOfChannels,
    };

    public IEnumerable<EncodedVideoChunk> VideoChunks() => Packets.Select(packet => new EncodedVideoChunk(new EncodedVideoChunkInit
    {
        Type = packet.IsKey ? EncodedVideoChunkType.Key : EncodedVideoChunkType.Delta,
        Timestamp = packet.Timestamp,
        Duration = packet.Duration > 0 ? (ulong)packet.Duration : null,
        Data = packet.Data,
    }));

    public IEnumerable<EncodedAudioChunk> AudioChunks() => Packets.Select(packet => new EncodedAudioChunk(new EncodedAudioChunkInit
    {
        Type = packet.IsKey ? EncodedAudioChunkType.Key : EncodedAudioChunkType.Delta,
        Timestamp = packet.Timestamp,
        Duration = packet.Duration > 0 ? (ulong)packet.Duration : null,
        Data = packet.Data,
    }));
}

internal sealed record MediaFixturePacket(long Timestamp, long Duration, bool IsKey, byte[] Data);
