using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Media.Containers;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The media backend of the tests (<see cref="Dom.BrowsingContextOptions.MediaBackend"/>): the <see cref="MetadataMediaBackend"/>
/// of the library (the media files are recognized by the signature of their container, their duration, their dimensions and
/// their tracks are read, and they are played with the virtual clock of the test), whose players also give opaque black
/// frames of the size of the video. The frames of the videos of the test suite whose frames are all white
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

        return new WptMediaPlayer(resource.TimeProvider, info, resource.IsComplete, IsWhiteVideo(resource.Url));
    }

    /// <summary>Whether the resource is one of the videos of the test suite whose frames are all white.</summary>
    private static bool IsWhiteVideo(string url)
    {
        var end = url.AsSpan().IndexOfAny('?', '#');
        var path = end < 0 ? url.AsSpan() : url.AsSpan(0, end);
        return path.EndsWith("/media/white.webm", StringComparison.Ordinal) || path.EndsWith("/media/white.mp4", StringComparison.Ordinal);
    }

    /// <summary>The player of a media file of the test suite: the metadata player of the library, with black (or white) frames.</summary>
    private sealed class WptMediaPlayer(TimeProvider timeProvider, MediaContainerInfo info, bool isComplete, bool isWhite) : MetadataMediaPlayer(timeProvider, info, isComplete)
    {
        private MediaVideoFrame? _frame;

        public override bool ProvidesVideoFrames => true;

        /// <summary>Nothing is decoded: the frames are opaque black (opaque white for the white videos of the test suite).</summary>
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
