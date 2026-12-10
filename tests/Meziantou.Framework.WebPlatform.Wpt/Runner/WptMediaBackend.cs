using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The media backend of the tests (<see cref="Dom.BrowsingContextOptions.MediaBackend"/>): the <see cref="MetadataMediaBackend"/>
/// of the library (the media files are recognized by the signature of their container, their duration, their dimensions and
/// their tracks are read, and they are played with the virtual clock of the test), whose players also give the decoded audio
/// of the files (<see cref="WptMediaAudioDecoder"/>: WAV, FLAC, and the Vorbis and Opus audio of the WebM files) and opaque
/// black frames of the size of the video. The frames of the videos of the test suite whose frames are all white
/// (<c>/media/white.webm</c>, <c>/media/white.mp4</c>: the videos of the reftests of the rendering of the cues, whose
/// references have no video) are opaque white.
/// </summary>
internal sealed class WptMediaBackend : MediaBackend
{
    public static WptMediaBackend Instance { get; } = new();

    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => MetadataMediaBackend.Instance.CanPlayType(mimeType, codecs);

    public override MediaSegmentParser? CreateSegmentParser(string mimeType, IReadOnlyList<string> codecs) => MetadataMediaBackend.Instance.CreateSegmentParser(mimeType, codecs);

    public override MediaResourceMatch Match(MediaResource resource) => MetadataMediaBackend.Instance.Match(resource);

    public override MediaPlayer? CreatePlayer(MediaResource resource)
    {
        if (MetadataMediaBackend.ReadMetadata(resource) is not { } info)
            return null;

        return new WptMediaPlayer(resource.TimeProvider, info, resource.Content, resource.IsComplete, IsWhiteVideo(resource.Url));
    }

    /// <summary>Whether the resource is one of the videos of the test suite whose frames are all white.</summary>
    private static bool IsWhiteVideo(string url)
    {
        var end = url.AsSpan().IndexOfAny('?', '#');
        var path = end < 0 ? url.AsSpan() : url.AsSpan(0, end);
        return path.EndsWith("/media/white.webm", StringComparison.Ordinal) || path.EndsWith("/media/white.mp4", StringComparison.Ordinal);
    }

    /// <summary>The player of a media file of the test suite: the metadata player of the library, with the decoded audio and black (or white) frames.</summary>
    private sealed class WptMediaPlayer(TimeProvider timeProvider, MediaContainerInfo info, ReadOnlyMemory<byte> content, bool isComplete, bool isWhite) : MetadataMediaPlayer(timeProvider, info, isComplete)
    {
        private readonly HashSet<string> _disabledAudioTracks = new(StringComparer.Ordinal);
        private ReadOnlyMemory<byte> _content = content;
        private bool _isComplete = isComplete;
        private bool _isAudioDecoded;
        private WptDecodedAudio? _audio;
        private MediaVideoFrame? _frame;

        public override bool ProvidesVideoFrames => true;

        public override void OnDataReceived(ReadOnlyMemory<byte> content, bool isComplete)
        {
            base.OnDataReceived(content, isComplete);
            _content = content;
            _isComplete = isComplete;
        }

        /// <summary>The audio of the file, decoded once the whole file is received and the audio is first needed.</summary>
        private WptDecodedAudio? Audio
        {
            get
            {
                if (!_isAudioDecoded && _isComplete)
                {
                    _isAudioDecoded = true;
                    _audio = AudioTracks.Count > 0 ? WptMediaAudioDecoder.Decode(_content) : null;
                    _content = default;
                }

                return _audio;
            }
        }

        public override int AudioSampleRate => Audio?.SampleRate ?? 0;

        public override int AudioChannelCount => Audio?.Channels ?? 0;

        public override void SetAudioTrackEnabled(MediaTrackInfo track, bool enabled)
        {
            if (enabled)
            {
                _disabledAudioTracks.Remove(track.Id);
            }
            else
            {
                _disabledAudioTracks.Add(track.Id);
            }
        }

        /// <summary>The audio of the first audio track of the file (silence when the track is disabled).</summary>
        public override void ReadAudio(long position, Span<float> destination)
        {
            destination.Clear();
            if (Audio is not { } audio || AudioTracks.Count == 0 || _disabledAudioTracks.Contains(AudioTracks[0].Id))
                return;

            var channels = audio.Channels;
            var start = position * channels;
            var end = start + destination.Length;
            var first = Math.Max(start, 0);
            var last = Math.Min(end, audio.Samples.LongLength);
            if (first < last)
            {
                audio.Samples.AsSpan((int)first, (int)(last - first)).CopyTo(destination[(int)(first - start)..]);
            }
        }

        /// <summary>The video is not decoded: the frames are opaque black (opaque white for the white videos of the test suite).</summary>
        public override MediaVideoFrame? GetVideoFrame()
        {
            var (width, height) = GetVideoSize();
            if (width <= 0 || height <= 0 || (long)width * height > 16 * 1024 * 1024)
                return null;

            if (_frame is null || _frame.Width != width || _frame.Height != height)
            {
                var pixels = new byte[width * height * 4];
                if (isWhite)
                {
                    pixels.AsSpan().Fill(0xFF);
                }
                else
                {
                    for (var i = 3; i < pixels.Length; i += 4)
                    {
                        pixels[i] = 0xFF;
                    }
                }

                _frame = new MediaVideoFrame(width, height, pixels);
            }

            return _frame;
        }
    }
}
