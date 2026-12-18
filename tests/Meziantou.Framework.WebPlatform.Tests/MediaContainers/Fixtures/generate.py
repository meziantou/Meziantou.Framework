#!/usr/bin/env python3
"""Generates the media fixtures of the tests: small clips of every codec, and for each one the packets that FFmpeg
demuxes from it (JSON). The demuxer tests compare their packets with the JSON; the decoder tests decode the packets of
the JSON.

Run it in the container that Dockerfile describes (FFmpeg of Debian):
    docker build -t mf-media-tools tests/Meziantou.Framework.WebPlatform.Tests/MediaContainers/Fixtures
    docker run --rm -v "$PWD/tests/Meziantou.Framework.WebPlatform.Tests/MediaContainers/Fixtures:/fixtures" -w /fixtures mf-media-tools python3 generate.py

The video has 10 frames of 64x64 pixels at 25 frames per second: the top-left quadrant is gray, 16 + 20 * frame index,
the other ones are red (top right), green (bottom left) and blue (bottom right). The audio is a sine of 1 kHz, amplitude
1/8 (the default of the sine source of FFmpeg), on both channels.
"""

import base64
import json
import os
import subprocess
import tempfile

WIDTH = 64
HEIGHT = 64
FRAMES = 10


def video_frames():
    data = bytearray()
    for index in range(FRAMES):
        gray = 16 + 20 * index
        for y in range(HEIGHT):
            for x in range(WIDTH):
                if y < HEIGHT // 2:
                    data += bytes((gray, gray, gray)) if x < WIDTH // 2 else bytes((255, 0, 0))
                else:
                    data += bytes((0, 255, 0)) if x < WIDTH // 2 else bytes((0, 0, 255))
    return bytes(data)


def encode_video(name, args):
    raw = video_frames()
    subprocess.run(
        ["ffmpeg", "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{WIDTH}x{HEIGHT}", "-r", "25", "-i", "-", *args, name],
        input=raw, check=True)


def encode_audio(name, args, sample_rate=48000):
    subprocess.run(
        ["ffmpeg", "-y", "-loglevel", "error", "-f", "lavfi", "-i", f"sine=frequency=1000:sample_rate={sample_rate}:duration=0.5",
         "-filter_complex", "[0:a]volume=1.0,pan=stereo|c0=c0|c1=c0[a]", "-map", "[a]", *args, name],
        check=True)


def hexdump_to_bytes(text):
    result = bytearray()
    for line in text.splitlines():
        if ":" not in line:
            continue
        hex_part = line.split(":", 1)[1][1:40].replace(" ", "")
        result += bytes.fromhex(hex_part)
    return bytes(result)


def hevc_codec_string(hvcc):
    profile_space = hvcc[1] >> 6
    tier = (hvcc[1] >> 5) & 1
    profile_idc = hvcc[1] & 0x1F
    compat = int.from_bytes(hvcc[2:6], "big")
    reversed_compat = int(f"{compat:032b}"[::-1], 2)
    constraints = list(hvcc[6:12])
    while constraints and constraints[-1] == 0:
        constraints.pop()
    level = hvcc[12]
    result = f"hvc1.{'' if profile_space == 0 else chr(ord('A') + profile_space - 1)}{profile_idc}.{reversed_compat:X}.{'H' if tier else 'L'}{level}"
    for constraint in constraints:
        result += f".{constraint:X}"
    return result


def codec_string(codec_name, extradata):
    match codec_name:
        case "h264":
            return f"avc1.{extradata[1]:02x}{extradata[2]:02x}{extradata[3]:02x}"
        case "hevc":
            return hevc_codec_string(extradata)
        case "vp8":
            return "vp8"
        case "vp9":
            return "vp09.00.10.08"
        case "av1":
            profile = extradata[1] >> 5
            level = extradata[1] & 0x1F
            tier = "H" if extradata[2] & 0x80 else "M"
            return f"av01.{profile}.{level:02d}{tier}.08"
        case "aac":
            return "mp4a.40.2"
        case "mp3":
            return "mp3"
        case "opus":
            return "opus"
        case "flac":
            return "flac"
        case "vorbis":
            return "vorbis"
    raise ValueError(codec_name)


def description(codec_name, extradata):
    if not extradata:
        return None
    if codec_name == "flac":
        # WebCodecs: the "fLaC" marker followed by the metadata blocks; FFmpeg keeps the STREAMINFO block only
        if extradata[:4] != b"fLaC":
            extradata = b"fLaC" + bytes((0x80, 0, 0, len(extradata))) + extradata
    if codec_name == "mp3":
        return None
    return base64.b64encode(extradata).decode()


def probe(name):
    output = subprocess.run(
        ["ffprobe", "-loglevel", "error", "-show_streams", "-show_packets", "-show_data", "-of", "json", name],
        capture_output=True, check=True).stdout
    info = json.loads(output)
    stream = info["streams"][0]
    extradata = hexdump_to_bytes(stream.get("extradata", ""))
    codec_name = stream["codec_name"]
    time_base_num, time_base_den = (int(value) for value in stream["time_base"].split("/"))

    def microseconds(value):
        return round(int(value) * 1_000_000 * time_base_num / time_base_den)

    fixture = {
        "file": name,
        "codec": codec_string(codec_name, extradata),
        "description": description(codec_name, extradata),
        "packets": [],
    }
    if stream["codec_type"] == "video":
        fixture["codedWidth"] = int(stream["width"])
        fixture["codedHeight"] = int(stream["height"])
    else:
        fixture["sampleRate"] = int(stream["sample_rate"])
        fixture["numberOfChannels"] = int(stream["channels"])

    for packet in info["packets"]:
        fixture["packets"].append({
            "timestamp": microseconds(packet["pts"]),
            "duration": microseconds(packet.get("duration", 0)),
            "key": "K" in packet["flags"],
            "data": base64.b64encode(hexdump_to_bytes(packet["data"])).decode(),
        })

    with open(name + ".json", "w", encoding="utf-8") as file:
        json.dump(fixture, file, indent=1)
        file.write("\n")


# The colors of the segments of h264-colors.mp4, one per second (RGB): the end-to-end test of the video element seeks in
# each segment and checks the color of its screenshot
SEGMENT_COLORS = [(0, 255, 0), (0, 0, 255), (255, 0, 0), (255, 255, 255)]


def encode_color_segments():
    """A video of 4 seconds, 64x64 pixels at 10 frames per second, with a key frame per second and B-frames."""
    data = bytearray()
    for color in SEGMENT_COLORS:
        data += bytes(color) * (WIDTH * HEIGHT) * 10
    subprocess.run(
        ["ffmpeg", "-y", "-loglevel", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{WIDTH}x{HEIGHT}", "-r", "10", "-i", "-",
         "-c:v", "libx264", "-pix_fmt", "yuv420p", "-profile:v", "main", "-bf", "2", "-g", "10", "-movflags", "+faststart", "h264-colors.mp4"],
        input=bytes(data), check=True)


def main():
    encode_color_segments()
    encode_video("h264.mp4", ["-c:v", "libx264", "-pix_fmt", "yuv420p", "-bf", "2", "-g", "10", "-x264-params", "bframes=2:b-adapt=0:rc-lookahead=4", "-movflags", "+faststart"])
    encode_video("hevc.mp4", ["-c:v", "libx265", "-pix_fmt", "yuv420p", "-tag:v", "hvc1", "-x265-params", "log-level=error:bframes=2:keyint=10", "-movflags", "+faststart"])
    encode_video("vp8.webm", ["-c:v", "libvpx", "-b:v", "500k", "-g", "10"])
    encode_video("vp9.webm", ["-c:v", "libvpx-vp9", "-pix_fmt", "yuv420p", "-b:v", "500k", "-g", "10"])
    encode_video("av1.mp4", ["-c:v", "libaom-av1", "-pix_fmt", "yuv420p", "-cpu-used", "8", "-g", "10", "-b:v", "500k"])
    encode_audio("aac.m4a", ["-c:a", "aac", "-b:a", "128k"], sample_rate=44100)
    encode_audio("mp3.mp3", ["-c:a", "libmp3lame", "-b:a", "128k", "-id3v2_version", "0", "-write_xing", "1"], sample_rate=44100)
    encode_audio("opus.ogg", ["-c:a", "libopus", "-b:a", "96k"])
    encode_audio("vorbis.ogg", ["-c:a", "libvorbis", "-q:a", "3"], sample_rate=44100)
    encode_audio("flac.flac", ["-c:a", "flac"], sample_rate=44100)
    for name in ("h264.mp4", "hevc.mp4", "vp8.webm", "vp9.webm", "av1.mp4", "aac.m4a", "mp3.mp3", "opus.ogg", "vorbis.ogg", "flac.flac"):
        probe(name)


if __name__ == "__main__":
    main()
