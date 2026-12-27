using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Dom.FileApi;
using Meziantou.Framework.WebPlatform.Media;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.Html;

/// <summary>
/// The media elements (https://html.spec.whatwg.org/multipage/media.html) with a fake media backend
/// (<see cref="BrowsingContextOptions.MediaBackend"/>): the resources are text files that describe a media resource
/// (<c>MEDIA duration=5 width=320 height=240 audio=1 video=1</c>), played with a fake clock.
/// </summary>
public sealed class MediaElementTests : IDisposable
{
    private static readonly string[] MediaEvents =
    [
        "loadstart", "progress", "suspend", "abort", "error", "emptied", "stalled", "loadedmetadata", "loadeddata", "canplay",
        "canplaythrough", "playing", "waiting", "seeking", "seeked", "ended", "durationchange", "timeupdate", "play", "pause",
        "ratechange", "resize", "volumechange",
    ];

    private readonly BrowsingContextScope _contexts = new();
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly List<string> _requests = [];
    private readonly List<string> _events = [];
    private readonly Dictionary<string, TimeSpan> _delays = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
    private Channel<byte[]>? _stream;
    private byte[] _streamStart = "MED"u8.ToArray();

    public void Dispose() => _contexts.Dispose();

    private Document Load(string html, MediaBackend? backend = null, bool noBackend = false, MediaAutoplayPolicy autoplayPolicy = MediaAutoplayPolicy.Allowed, Action<Document>? setup = null, UserAgentUIBackend? userAgentUI = null)
    {
        var context = _contexts.Create(new BrowsingContextOptions
        {
            UserAgentUI = userAgentUI,
            DocumentLoader = new MediaLoader(this),
            MediaBackend = noBackend ? null : backend ?? new FakeMediaBackend(),
            MediaAutoplayPolicy = autoplayPolicy,
            TimeProvider = _clock,
        });

        var document = context.Navigate("https://example.com/", _ => html);
        foreach (var element in document.QuerySelectorAll("audio, video"))
        {
            Watch((HtmlMediaElement)element);
        }

        setup?.Invoke(document);
        _contexts.EventLoop.RunUntilIdle();
        return document;
    }

    /// <summary>Records the media events fired at the element.</summary>
    private void Watch(HtmlMediaElement element)
    {
        foreach (var type in MediaEvents)
        {
            element.AddEventListener(type, _ => _events.Add(type));
        }
    }

    /// <summary>Runs the tasks and the timers of the event loop for a duration of the fake clock.</summary>
    private void Advance(double seconds)
    {
        var eventLoop = _contexts.EventLoop;
        var remaining = TimeSpan.FromSeconds(seconds);
        while (remaining > TimeSpan.Zero)
        {
            // The tasks may queue timers: the next timer is computed once the loop is idle
            eventLoop.RunUntilIdle();
            var next = eventLoop.PromoteDueTimers();
            if (next is null || next.Value > remaining)
                break;

            if (next.Value > TimeSpan.Zero)
            {
                _clock.Advance(next.Value);
                remaining -= next.Value;
            }
        }

        if (remaining > TimeSpan.Zero)
        {
            _clock.Advance(remaining);
        }

        eventLoop.PromoteDueTimers();
        eventLoop.RunUntilIdle();
    }

    private string[] TakeEvents(params string[] ignored)
    {
        var events = _events.Where(type => !ignored.Contains(type, StringComparer.Ordinal)).ToArray();
        _events.Clear();
        return events;
    }

    private static T Media<T>(Document document) where T : HtmlMediaElement => (T)document.QuerySelector("audio, video")!;

    /// <summary>Serves the media resources described by the query of the URL (<c>movie?duration=5&amp;width=320</c>); the other URLs are text files or errors.</summary>
    private sealed class MediaLoader(MediaElementTests test) : DocumentLoader
    {
        public override async ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            test._requests.Add(request.Destination + " " + request.Url);
            var url = new Uri(request.Url);
            if (test._delays.TryGetValue(url.AbsolutePath, out var delay))
            {
                var completion = new TaskCompletionSource();
                request.Initiator!.OwnerDocument!.DefaultView!.SetTimeout(() => completion.SetResult(), (int)delay.TotalMilliseconds);
                await completion.Task.ConfigureAwait(false);
            }

            // A response that arrives over time: the first bytes do not contain the metadata, the next ones do, and the last
            // ones are sent when the test completes the stream
            if (url.AbsolutePath.StartsWith("/stream", StringComparison.Ordinal))
            {
                test._stream = Channel.CreateUnbounded<byte[]>();
                return new DocumentResource(test._streamStart) { RemainingContentBytes = ReadStreamAsync(test._stream.Reader, cancellationToken) };
            }

            // The media files of the tests of the metadata backend
            if (test._files.TryGetValue(url.AbsolutePath, out var file))
                return new DocumentResource(file) { Headers = [new("Content-Type", "application/octet-stream")] };

            // A server that answers the first range request with the metadata, and redirects the next ones to the entire
            // resource on another origin (/redirected-ranges?other) or on the same origin (/redirected-ranges?same)
            if (url.AbsolutePath == "/redirected-ranges")
            {
                var body = Encoding.UTF8.GetBytes("MEDIA duration=6 width=12 height=8\n0123456789");
                var range = request.Headers.First(header => header.Key == "Range").Value;
                if (range == "bytes=0-")
                {
                    return new DocumentResource(body.AsMemory(0, 40))
                    {
                        StatusCode = 206,
                        Headers = [new("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes 0-39/{body.Length}"))],
                    };
                }

                var location = url.Query == "?other" ? "https://other.example/entire" : "https://example.com/entire";
                return new DocumentResource("") { StatusCode = 302, Headers = [new("Location", location)] };
            }

            if (url.AbsolutePath == "/entire")
                return new DocumentResource(Encoding.UTF8.GetBytes("MEDIA duration=6 width=12 height=8\n0123456789")) { Headers = [new("Content-Type", "application/octet-stream")] };

            // A server that answers the range requests with 16 bytes of the resource at a time
            if (url.AbsolutePath.StartsWith("/ranged", StringComparison.Ordinal))
            {
                var body = Encoding.UTF8.GetBytes("MEDIA duration=6 width=12 height=8 padding=0123456789");
                var range = request.Headers.First(header => header.Key == "Range").Value;
                test._requests[^1] += " " + range;
                var start = int.Parse(range["bytes=".Length..^1], CultureInfo.InvariantCulture);
                var end = Math.Min(start + 16, body.Length);
                return new DocumentResource(body.AsMemory(start, end - start))
                {
                    StatusCode = 206,
                    Headers = [new("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes {start}-{end - 1}/{body.Length}"))],
                };
            }

            if (url.AbsolutePath.StartsWith("/missing", StringComparison.Ordinal))
                return new DocumentResource("not found") { StatusCode = 404 };

            if (url.AbsolutePath.StartsWith("/error", StringComparison.Ordinal))
                return null;

            var content = url.AbsolutePath.StartsWith("/movie", StringComparison.Ordinal) || url.AbsolutePath.StartsWith("/sound", StringComparison.Ordinal)
                ? "MEDIA " + url.Query.TrimStart('?').Replace('&', ' ')
                : "not a media resource";
            return new DocumentResource(Encoding.UTF8.GetBytes(content)) { Headers = [new("Content-Type", "application/octet-stream")] };
        }
    }

    private static async IAsyncEnumerable<ReadOnlyMemory<byte>> ReadStreamAsync(ChannelReader<byte[]> reader, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return chunk;
        }
    }

    private sealed class FakeMediaBackend : MediaBackend
    {
        public List<FakeMediaPlayer> Players { get; } = [];

        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
        {
            if (mimeType is not ("video/fake" or "audio/fake"))
                return MediaTypeSupport.NotSupported;

            if (codecs.Count == 0)
                return MediaTypeSupport.Maybe;

            return codecs.All(codec => codec is "f1" or "f2") ? MediaTypeSupport.Probably : MediaTypeSupport.NotSupported;
        }

        public override MediaPlayer? CreatePlayer(MediaResource resource)
        {
            // The metadata is the first line of the resource
            var text = Encoding.UTF8.GetString(resource.Content.Span);
            if (!text.StartsWith("MEDIA", StringComparison.Ordinal) || (!resource.IsComplete && !text.Contains('\n', StringComparison.Ordinal)))
                return null;

            text = text.Split('\n')[0];

            var player = new FakeMediaPlayer(resource, text);
            Players.Add(player);
            return player;
        }
    }

    private sealed class FakeMediaPlayer : MediaPlayer
    {
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

        public FakeMediaPlayer(MediaResource resource, string description)
            : base(resource.TimeProvider)
        {
            Resource = resource;
            foreach (var part in description.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1))
            {
                var index = part.IndexOf('=', StringComparison.Ordinal);
                if (index > 0)
                {
                    _values[part[..index]] = part[(index + 1)..];
                }
            }

            State = (MediaReadyState)GetInt("state", (int)MediaReadyState.HaveEnoughData);
        }

        public MediaResource Resource { get; }

        public MediaReadyState State { get; set; }

        public double Volume { get; private set; } = double.NaN;

        public bool IsDisposed { get; private set; }

        public MediaPlayerError FakeError { get; set; }

        private int GetInt(string name, int defaultValue = 0) => _values.TryGetValue(name, out var value) ? int.Parse(value, CultureInfo.InvariantCulture) : defaultValue;

        public override double Duration => _values.TryGetValue("duration", out var value) ? double.Parse(value, CultureInfo.InvariantCulture) : 5;

        public override int VideoWidth => GetInt("width");

        public override int VideoHeight => GetInt("height");

        public override IReadOnlyList<MediaTrackInfo> AudioTracks => [.. Enumerable.Range(1, GetInt("audio")).Select(i => new MediaTrackInfo("a" + i.ToString(CultureInfo.InvariantCulture), i == 1 ? "main" : "", "Audio " + i.ToString(CultureInfo.InvariantCulture), "en"))];

        public override IReadOnlyList<MediaTrackInfo> VideoTracks => [.. Enumerable.Range(1, GetInt("video")).Select(i => new MediaTrackInfo("v" + i.ToString(CultureInfo.InvariantCulture), i == 1 ? "main" : ""))];

        public override MediaReadyState ReadyState => State;

        public override MediaPlayerError Error => FakeError;

        public override string ErrorMessage => FakeError == MediaPlayerError.None ? "" : "fake error";

        public override void SetVolume(double volume) => Volume = volume;

        private MediaVideoFrame? _frame;

        public override MediaVideoFrame? GetVideoFrame() => VideoWidth > 0 ? _frame ??= new MediaVideoFrame(1, 1, new byte[] { 0, 128, 0, 255 }) : null;

        // The audio of "tone=1": 1000 frames per second, mono, whose samples give their position on the media timeline
        public override int AudioSampleRate => GetInt("tone") == 1 ? 1000 : 0;

        public override int AudioChannelCount => GetInt("tone") == 1 ? 1 : 0;

        public override void ReadAudio(long position, Span<float> destination)
        {
            for (var i = 0; i < destination.Length; i++)
            {
                var frame = position + i;
                destination[i] = frame >= 0 && frame < Duration * 1000 ? GetToneSample(frame) : 0;
            }
        }

        public static float GetToneSample(long frame) => (frame + 1) / 10000f;

        public void Notify() => NotifyStateChanged();

        public override void OnDataReceived(ReadOnlyMemory<byte> content, bool isComplete)
        {
            if (isComplete)
            {
                State = MediaReadyState.HaveEnoughData;
            }
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    [Fact]
    public void WithoutBackend_TheElementHasNoMediaResource()
    {
        var document = Load("<video src='/movie?duration=5'></video>", noBackend: true);
        var video = Media<HtmlVideoElement>(document);
        Advance(1);
        Assert.Empty(_requests);
        Assert.Empty(_events);
        Assert.Equal(HtmlMediaElement.NetworkEmpty, video.NetworkState);
        Assert.Equal(HtmlMediaElement.HaveNothing, video.ReadyState);
        Assert.Equal("", video.CanPlayType("video/fake"));
        Assert.True(video.Paused);
        var play = video.Play();
        Assert.Equal("NotSupportedError", Assert.IsType<DomException>(play.Exception!.InnerException).Name);
    }

    [Fact]
    public void Src_LoadsTheResourceAndFiresTheEventsInOrder()
    {
        var document = Load("<video src='/movie?duration=5&width=320&height=240&audio=1&video=1'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal(["loadstart", "durationchange", "resize", "loadedmetadata", "loadeddata", "canplay", "canplaythrough", "progress", "suspend"], TakeEvents());
        Assert.Equal(["Video https://example.com/movie?duration=5&width=320&height=240&audio=1&video=1"], _requests);
        Assert.Equal("https://example.com/movie?duration=5&width=320&height=240&audio=1&video=1", video.CurrentSrc);
        Assert.Equal(HtmlMediaElement.NetworkIdle, video.NetworkState);
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
        Assert.Equal(5, video.Duration);
        Assert.Equal((320u, 240u), (video.VideoWidth, video.VideoHeight));
        Assert.Null(video.Error);
        Assert.True(video.Paused);
        Assert.Equal(1u, video.Buffered.Length);
        Assert.Equal((0, 5), (video.Seekable.Start(0), video.Seekable.End(0)));
        Assert.Equal(0u, video.Played.Length);

        // The tracks of the resource: the first audio track is enabled, the first video track is selected
        Assert.Equal(["a1"], video.AudioTracks.Select(track => track.Id));
        Assert.True(video.AudioTracks[0].Enabled);
        Assert.Equal(("main", "Audio 1", "en"), (video.AudioTracks[0].Kind, video.AudioTracks[0].Label, video.AudioTracks[0].Language));
        Assert.Equal(0, video.VideoTracks.SelectedIndex);
        Assert.Same(video.VideoTracks[0], video.VideoTracks.GetTrackById("v1"));
    }

    [Fact]
    public void Audio_UsesTheAudioDestination()
    {
        var document = Load("<audio src='/sound?duration=2&audio=1'></audio>");
        Advance(0.1);
        Assert.Equal(["Audio https://example.com/sound?duration=2&audio=1"], _requests);

        // An audio element has no dimensions: no resize event
        Assert.DoesNotContain("resize", TakeEvents());
        Assert.Equal(2, Media<HtmlAudioElement>(document).Duration);
    }

    [Theory]
    [InlineData("/missing.fake")]
    [InlineData("/error.fake")]
    [InlineData("/text.txt")]
    [InlineData("")]
    public void Src_FailureSetsTheErrorAndRejectsPlay(string src)
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        video.Src = src;
        var play = video.Play();
        Advance(0.1);

        // The events of play() are queued before the ones of the resource selection algorithm, which starts at the next stable state
        Assert.Equal(["play", "waiting", "loadstart", "error"], TakeEvents());
        Assert.Equal(MediaError.MediaErrSrcNotSupported, video.Error!.Code);
        Assert.Equal(HtmlMediaElement.NetworkNoSource, video.NetworkState);
        Assert.Equal("NotSupportedError", Assert.IsType<DomException>(play.Exception!.InnerException).Name);

        // play() is rejected until the load algorithm clears the error
        Assert.True(video.Play().IsFaulted);
        video.Src = "/movie?duration=1";
        Assert.Null(video.Error);
        Advance(0.1);
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
    }

    [Fact]
    public void SourceElements_AreTriedInOrder()
    {
        var errors = new List<string>();
        var document = Load("""
            <video>
              <source id=a src='/a.fake' type='video/unknown'>
              <source id=b src='/b.fake' media='(min-width: 100000px)'>
              <source id=c src='/text.txt'>
              <source id=d src='/movie?duration=3' type='video/fake; codecs="f1"'>
              <source id=e src='/movie?duration=4'>
            </video>
            """,
            setup: document =>
            {
                foreach (var source in document.QuerySelectorAll("source"))
                {
                    source.AddEventListener("error", _ => errors.Add(((Element)source).Id));
                }
            });
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);

        // The types and the media queries are checked without fetching; the resources of the other candidates are sniffed
        Assert.Equal(["Video https://example.com/text.txt", "Video https://example.com/movie?duration=3"], _requests);
        Assert.Equal(["a", "b", "c"], errors);
        Assert.Equal("https://example.com/movie?duration=3", video.CurrentSrc);
        Assert.Equal(3, video.Duration);
        Assert.Null(video.Error);
        Assert.Equal(1, TakeEvents().Count(type => type == "loadstart"));
    }

    [Fact]
    public void SourceElements_WaitForANewSourceAfterTheLastOne()
    {
        var document = Load("<video><source src='/text.txt'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal(HtmlMediaElement.NetworkNoSource, video.NetworkState);
        Assert.Null(video.Error);
        Assert.Equal(["loadstart"], TakeEvents());

        // A source element inserted after the pointer is the next candidate
        var source = document.CreateElement("source");
        source.SetAttribute("src", "/movie?duration=2");
        video.AppendChild(source);
        Advance(0.1);
        Assert.Equal(2, video.Duration);
        Assert.Equal(HtmlMediaElement.NetworkIdle, video.NetworkState);
        Assert.DoesNotContain("loadstart", TakeEvents());
    }

    [Fact]
    public void InsertingASource_InvokesTheResourceSelection()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        Assert.Equal(HtmlMediaElement.NetworkEmpty, video.NetworkState);
        var source = document.CreateElement("source");
        source.SetAttribute("src", "/movie?duration=2");
        video.AppendChild(source);
        Assert.Equal(HtmlMediaElement.NetworkNoSource, video.NetworkState);
        Advance(0.1);
        Assert.Equal(2, video.Duration);
    }

    [Fact]
    public void CanPlayType_AsksTheBackend()
    {
        var video = Media<HtmlVideoElement>(Load("<video></video>"));
        Assert.Equal("maybe", video.CanPlayType("video/fake"));
        Assert.Equal("probably", video.CanPlayType("VIDEO/Fake; codecs=\"f1, f2\""));
        Assert.Equal("", video.CanPlayType("video/fake; codecs=\"f1, other\""));
        Assert.Equal("", video.CanPlayType("video/other"));
        Assert.Equal("", video.CanPlayType("application/octet-stream"));
        Assert.Equal("", video.CanPlayType("not a type"));
    }

    [Fact]
    public async Task Play_AdvancesThePositionUntilTheEnd()
    {
        var document = Load("<video src='/movie?duration=2&width=4&height=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        TakeEvents();
        var play = video.Play();
        Assert.False(video.Paused);
        Assert.False(play.IsCompleted);
        Advance(1);
        await play;
        Assert.Equal(["play", "playing"], TakeEvents("timeupdate"));
        Assert.InRange(video.CurrentTime, 0.9, 1.1);
        Assert.False(video.Ended);
        Advance(1.5);

        // At the end of the resource, the element is paused and the ended event is fired
        Assert.Equal(["pause", "ended"], TakeEvents("timeupdate"));
        Assert.Equal(2, video.CurrentTime);
        Assert.True(video.Ended);
        Assert.True(video.Paused);
        Assert.Equal((1u, 0d, 2d), (video.Played.Length, video.Played.Start(0), video.Played.End(0)));

        // Playing again restarts from the beginning
        _ = video.Play();
        Advance(0.5);
        Assert.Equal(["seeking", "play", "playing", "seeked"], TakeEvents("timeupdate"));
        Assert.InRange(video.CurrentTime, 0.4, 0.6);
    }

    [Fact]
    public void Pause_RejectsThePendingPlayPromises()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        _delays["/movie"] = TimeSpan.FromSeconds(1);
        video.Src = "/movie?duration=2";
        var play = video.Play();
        video.Pause();
        Advance(0.1);
        Assert.Equal("AbortError", Assert.IsType<DomException>(play.Exception!.InnerException).Name);
        Assert.Equal(["play", "waiting", "timeupdate", "pause", "loadstart"], TakeEvents());
        Assert.True(video.Paused);
    }

    [Fact]
    public void Load_AbortsTheCurrentResource()
    {
        var backend = new FakeMediaBackend();
        var document = Load("<video src='/movie?duration=2'></video>", backend);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        var play = video.Play();
        Advance(0.5);
        TakeEvents();
        video.Src = "/movie?duration=3";

        // The promise of a pending task is settled at once, and the element is reset
        Assert.True(play.IsCompletedSuccessfully);
        Assert.True(video.Paused);
        Assert.Equal(HtmlMediaElement.HaveNothing, video.ReadyState);
        Assert.True(double.IsNaN(video.Duration));
        Assert.True(backend.Players[0].IsDisposed);
        Advance(0.1);
        Assert.Equal(["abort", "emptied", "timeupdate", "loadstart", "durationchange", "resize", "loadedmetadata", "loadeddata", "canplay", "canplaythrough", "progress", "suspend"], TakeEvents());
        Assert.Equal(3, video.Duration);
        Assert.Equal(0, video.CurrentTime);
    }

    [Fact]
    public void CurrentTime_Seeks()
    {
        var document = Load("<video src='/movie?duration=10'></video>");
        var video = Media<HtmlVideoElement>(document);

        // Without media data, the value is the default playback start position, used when the metadata is loaded
        video.CurrentTime = 4;
        Assert.Equal(4, video.CurrentTime);
        Advance(0.1);
        Assert.Equal(4, video.CurrentTime);
        Assert.Contains("seeked", TakeEvents());

        video.CurrentTime = 100;
        Assert.True(video.Seeking);
        Advance(0.1);
        Assert.False(video.Seeking);
        Assert.Equal(["seeking", "timeupdate", "seeked"], TakeEvents());
        Assert.Equal(10, video.CurrentTime);
        Assert.True(video.Ended);

        video.CurrentTime = -5;
        Advance(0.1);
        Assert.Equal(0, video.CurrentTime);
    }

    [Fact]
    public void MediaFragment_SetsTheInitialPosition()
    {
        var document = Load("<video src='/movie?duration=10#t=2.5'></video>");
        Advance(0.1);
        Assert.Equal(2.5, Media<HtmlVideoElement>(document).CurrentTime);
    }

    [Fact]
    public void Loop_SeeksToTheStartAtTheEnd()
    {
        var document = Load("<video loop src='/movie?duration=1'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        _ = video.Play();
        Advance(2.5);
        var events = TakeEvents("timeupdate");
        Assert.DoesNotContain("ended", events);
        Assert.Equal(2, events.Count(type => type == "seeked"));
        Assert.False(video.Paused);
        Assert.False(video.Ended);
        Assert.InRange(video.CurrentTime, 0, 1);
    }

    [Fact]
    public void Autoplay_StartsThePlayback()
    {
        var document = Load("<video autoplay src='/movie?duration=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.False(video.Paused);
        Assert.Equal(["loadstart", "durationchange", "resize", "loadedmetadata", "loadeddata", "canplay", "canplaythrough", "play", "playing", "progress", "suspend"], TakeEvents("timeupdate"));
    }

    [Fact]
    public void Autoplay_MutedVideoIsPausedWhileItIsNotVisible()
    {
        var document = Load("<video autoplay muted loop src='/movie?duration=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.False(video.Paused);

        _ = TakeEvents();
        video.SetAttribute("hidden", "");
        Advance(0.1);
        Assert.True(video.Paused);
        Assert.Contains("pause", TakeEvents());

        video.RemoveAttribute("hidden");
        Advance(0.1);
        Assert.False(video.Paused);
        Assert.Contains("playing", TakeEvents());

        // Once the page controls the playback, the visibility does not change it
        video.Pause();
        _ = video.Play();
        video.SetAttribute("hidden", "");
        Advance(0.1);
        Assert.False(video.Paused);
    }

    [Fact]
    public void Autoplay_MutedVideoHiddenWhenItStartsPlayingIsPaused()
    {
        var document = Load("<video autoplay muted loop src='/movie?duration=2'></video>", setup: document =>
        {
            var element = Media<HtmlVideoElement>(document);
            element.AddEventListener("playing", _ => element.SetAttribute("hidden", ""));
        });
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Advance(0.1);
        Assert.True(video.Paused);
    }

    [Fact]
    public void Autoplay_ReloadedMutedVideoIsPausedWhenItIsScrolledOutOfTheViewport()
    {
        var document = Load("<video autoplay muted loop src='/movie?duration=2'></video><div style='height: 5000px'></div>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.False(video.Paused);

        video.Load();
        Advance(0.1);
        Advance(0.1);
        Assert.False(video.Paused);

        _ = document.DefaultView!.ScrollTo(0, 4000);
        Advance(0.1);
        Assert.True(video.Paused);

        _ = document.DefaultView!.ScrollTo(0, 0);
        Advance(0.1);
        Assert.False(video.Paused);
    }

    [Fact]
    public void Autoplay_AudibleVideoIsNotPausedWhileItIsNotVisible()
    {
        var document = Load("<video autoplay loop src='/movie?duration=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        video.SetAttribute("hidden", "");
        Advance(0.1);
        Assert.False(video.Paused);
    }

    [Fact]
    public void AutoplayPolicy_RequiresAUserGestureUnlessMuted()
    {
        var document = Load("<video autoplay src='/movie?duration=2'></video><audio muted autoplay src='/sound?duration=2'></audio>", autoplayPolicy: MediaAutoplayPolicy.UserActivationRequired);
        var video = (HtmlVideoElement)document.QuerySelector("video")!;
        var audio = (HtmlAudioElement)document.QuerySelector("audio")!;
        Advance(0.1);
        Assert.True(video.Paused);
        Assert.False(audio.Paused);
        Assert.Equal("NotAllowedError", Assert.IsType<DomException>(video.Play().Exception!.InnerException).Name);
    }

    [Fact]
    public void PreloadNone_DefersTheFetchUntilPlay()
    {
        var document = Load("<video preload=none src='/movie?duration=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Empty(_requests);
        Assert.Equal(["loadstart", "suspend"], TakeEvents());
        Assert.Equal(HtmlMediaElement.NetworkIdle, video.NetworkState);
        _ = video.Play();
        Advance(0.1);
        Assert.Single(_requests);
        Assert.False(video.Paused);
        Assert.Contains("playing", TakeEvents());
    }

    [Fact]
    public void Stalled_IsFiredWhenNoDataIsReceived()
    {
        var document = Load("<video></video><style>video:stalled { color: red }</style>");
        var video = Media<HtmlVideoElement>(document);
        _delays["/movie"] = TimeSpan.FromSeconds(10);
        video.Src = "/movie?duration=2";
        _ = video.Play();
        Advance(4);
        Assert.Equal(["play", "waiting", "loadstart", "stalled"], TakeEvents());
        Assert.True(video.Matches(":buffering"));
        Assert.True(video.Matches(":stalled"));
        Assert.True(video.Matches(":playing"));
        Advance(7);
        Assert.False(video.Matches(":buffering"));
        Assert.False(video.Matches(":stalled"));
        Assert.Contains("playing", TakeEvents());
    }

    [Fact]
    public void PseudoClasses_FollowTheState()
    {
        var document = Load("<video src='/movie?duration=10'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.True(video.Matches(":paused"));
        Assert.False(video.Matches(":playing"));
        Assert.False(video.Matches(":muted"));
        _ = video.Play();
        Assert.True(video.Matches(":playing"));
        video.CurrentTime = 5;
        Assert.True(video.Matches(":seeking"));
        Advance(0.1);
        Assert.False(video.Matches(":seeking"));
        video.Muted = true;
        Assert.True(video.Matches(":muted"));
    }

    [Fact]
    public void VolumeAndRate_FireEventsAndAreGivenToThePlayer()
    {
        var backend = new FakeMediaBackend();
        var document = Load("<video src='/movie?duration=10'></video>", backend);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        TakeEvents();
        var player = backend.Players[0];
        Assert.Equal(1, player.Volume);
        video.Volume = 0.5;
        Assert.Equal(0.5, player.Volume);
        video.Muted = true;
        Assert.Equal(0, player.Volume);
        video.PlaybackRate = 2;
        video.DefaultPlaybackRate = 2;
        Advance(0.1);
        Assert.Equal(["volumechange", "volumechange", "ratechange", "ratechange"], TakeEvents());
        Assert.Throws<DomException>(() => video.Volume = 2);

        // The position advances at the playback rate
        _ = video.Play();
        Advance(2);
        Assert.InRange(video.CurrentTime, 3.8, 4.2);
    }

    [Fact]
    public void AudioOutput_PlaysTheAudioOfThePlayerWhileTheElementPlays()
    {
        var document = Load("<audio src='/sound?duration=5&audio=1&tone=1'></audio>");
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        var output = audio.GetAudioOutput()!;
        Assert.Equal(1000, output.AudioSampleRate);
        Assert.Equal(1, output.AudioChannelCount);

        // Silence while the element is paused
        var position = output.AudioPosition;
        var samples = new float[100];
        output.ReadAudio(position, samples);
        Assert.All(samples, sample => Assert.Equal(0, sample));
        position += samples.Length;

        // The audio of the player from the position where the playback starts, whatever the volume of the element
        audio.Volume = 0.5;
        _ = audio.Play();
        Advance(0.5);
        samples = new float[400];
        output.ReadAudio(position, samples);
        Assert.Equal(Enumerable.Range(0, 400).Select(i => FakeMediaPlayer.GetToneSample(i)), samples);
        position += samples.Length;

        // After a pause, the audio played before the pause is followed by silence
        audio.Pause();
        Advance(0.1);
        samples = new float[1000];
        output.ReadAudio(position, samples);
        var played = samples.TakeWhile(sample => sample != 0).ToArray();
        Assert.Equal(Enumerable.Range(400, played.Length).Select(i => FakeMediaPlayer.GetToneSample(i)), played);
        Assert.InRange(played.Length, 50, 150);
        Assert.All(samples.Skip(played.Length), sample => Assert.Equal(0, sample));
    }

    [Fact]
    public void AudioOutput_PauseBetweenTwoReads_IsSilence()
    {
        var document = Load("<audio src='/sound?duration=5&audio=1&tone=1'></audio>");
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        var output = audio.GetAudioOutput()!;
        var position = output.AudioPosition;

        // The element plays 200 ms, is paused 300 ms, then plays again 200 ms before the consumer reads the audio
        _ = audio.Play();
        Advance(0.2);
        audio.Pause();
        Advance(0.3);
        _ = audio.Play();
        Advance(0.2);
        var samples = new float[700];
        output.ReadAudio(position, samples);

        var played = samples.TakeWhile(sample => sample != 0).ToArray();
        Assert.InRange(played.Length, 150, 250);
        var silence = samples.Skip(played.Length).TakeWhile(sample => sample == 0).Count();
        Assert.InRange(silence, 250, 350);

        // The audio continues from the position where the element was paused
        var resumed = samples.Skip(played.Length + silence).ToArray();
        Assert.NotEmpty(resumed);
        Assert.Equal(Enumerable.Range(played.Length, resumed.Length).Select(i => FakeMediaPlayer.GetToneSample(i)), resumed);
    }

    [Fact]
    public void AudioOutput_FastPlaybackRate_ReadsTheAudioInChunks()
    {
        var document = Load("<audio src='/sound?duration=100&audio=1&tone=1'></audio>");
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        var output = audio.GetAudioOutput()!;
        var position = output.AudioPosition;
        audio.PlaybackRate = 16;
        _ = audio.Play();
        Advance(0.01);

        // 1000 frames at 16x span 16000 frames of the media timeline, which are read in several chunks
        var samples = new float[1000];
        output.ReadAudio(position, samples);
        var played = samples.SkipWhile(sample => sample == 0).ToArray();
        Assert.True(played.Length > 900);
        for (var i = 1; i < played.Length; i++)
        {
            Assert.Equal(FakeMediaPlayer.GetToneSample(16) - FakeMediaPlayer.GetToneSample(0), played[i] - played[i - 1], 1e-6f);
        }
    }

    [Theory]
    [InlineData("visible")]
    [InlineData("moved")]
    [InlineData("removed")]
    public void Events_AreDeferredWhileTheElementIsSkippedByContentVisibility(string change)
    {
        var document = Load("<div id=container><video src='/movie?duration=10'></video></div>");
        var video = Media<HtmlVideoElement>(document);
        var container = (HtmlElement)document.GetElementById("container")!;
        Advance(0.1);
        TakeEvents();

        container.Style.SetProperty("content-visibility", "hidden");
        video.Volume = 0.5;
        video.PlaybackRate = 2;
        Assert.Equal((0.5, 2d), (video.Volume, video.PlaybackRate));
        Advance(0.1);
        Assert.Empty(TakeEvents());

        switch (change)
        {
            case "visible":
                container.Style.SetProperty("content-visibility", "visible");
                break;

            case "moved":
                document.Body!.Append(video);
                break;

            default:
                video.Remove();
                break;
        }

        Advance(0.1);
        Assert.Equal(["volumechange", "ratechange"], TakeEvents());
    }

    [Fact]
    public void PlayerNotifications_UpdateTheReadyStateAndTheErrors()
    {
        var backend = new FakeMediaBackend();
        var document = Load("<video src='/movie?duration=10&state=1'></video>", backend);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal(HtmlMediaElement.HaveMetadata, video.ReadyState);
        Assert.Equal(["loadstart", "durationchange", "resize", "loadedmetadata", "progress", "suspend"], TakeEvents());
        var player = backend.Players[0];
        _ = video.Play();
        player.State = MediaReadyState.HaveFutureData;
        player.Notify();
        Advance(0.1);
        Assert.Equal(["play", "waiting", "loadeddata", "canplay", "playing"], TakeEvents("timeupdate"));

        // The player waits for data
        player.State = MediaReadyState.HaveCurrentData;
        player.Notify();
        Advance(0.1);
        Assert.Equal(["waiting"], TakeEvents("timeupdate"));
        var position = video.CurrentTime;
        Advance(1);
        Assert.Equal(position, video.CurrentTime);

        player.FakeError = MediaPlayerError.Decode;
        player.Notify();
        Advance(0.1);
        Assert.Equal(["error"], TakeEvents());
        Assert.Equal((MediaError.MediaErrDecode, "fake error"), (video.Error!.Code, video.Error.Message));
    }

    [Fact]
    public async Task StreamedResponse_IsProcessedAsItsChunksArrive()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        video.Src = "/stream";
        _ = video.Play();
        Advance(0.1);
        Assert.Equal(["play", "waiting", "loadstart"], TakeEvents());
        Assert.Equal(HtmlMediaElement.HaveNothing, video.ReadyState);

        // The metadata arrives: the player only has the metadata until the resource is complete
        await SendAsync("IA duration=4 width=10 height=20 state=1\n");
        Assert.Equal(["durationchange", "resize", "loadedmetadata"], TakeEvents());
        Assert.Equal((HtmlMediaElement.HaveMetadata, HtmlMediaElement.NetworkLoading, 4d), (video.ReadyState, video.NetworkState, video.Duration));
        Assert.True(video.Matches(":buffering"));

        // No data for 3 seconds: the element is stalled
        Advance(3.5);
        Assert.Equal(["stalled"], TakeEvents());
        Assert.True(video.Matches(":stalled"));
        await SendAsync("data");
        Assert.Equal(["progress"], TakeEvents());
        Assert.False(video.Matches(":stalled"));

        // The end of the response
        _stream!.Writer.Complete();
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Advance(0.1);
        Assert.Equal(["loadeddata", "canplay", "playing", "canplaythrough", "progress", "suspend"], TakeEvents("timeupdate"));
        Assert.Equal((HtmlMediaElement.HaveEnoughData, HtmlMediaElement.NetworkIdle), (video.ReadyState, video.NetworkState));

        // The chunk is processed by a task queued from another thread; the event loop is not idle while the response is not complete
        async Task SendAsync(string chunk)
        {
            var count = _events.Count;
            await _stream!.Writer.WriteAsync(Encoding.UTF8.GetBytes(chunk), TestContext.Current.CancellationToken);
            for (var i = 0; i < 1000 && _events.Count == count; i++)
            {
                await Task.Delay(5, TestContext.Current.CancellationToken);
                _contexts.EventLoop.RunUntilIdle();
            }
        }
    }

    [Fact]
    public void PartialResponses_AreCompletedWithRangeRequests()
    {
        var document = Load("<video src='/ranged'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal(["Video https://example.com/ranged bytes=0-", "Video https://example.com/ranged bytes=16-", "Video https://example.com/ranged bytes=32-", "Video https://example.com/ranged bytes=48-"], _requests);
        Assert.Equal((6d, 12u, HtmlMediaElement.HaveEnoughData, HtmlMediaElement.NetworkIdle), (video.Duration, video.VideoWidth, video.ReadyState, video.NetworkState));
        Assert.Null(video.Error);
    }

    [Fact]
    public void PartialResponses_LongerThanTheLimitInterruptTheConnection()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        video.MaxMediaResourceLength = 40;
        video.Src = "/ranged";
        Advance(0.1);
        Assert.Equal(["Video https://example.com/ranged bytes=0-", "Video https://example.com/ranged bytes=16-", "Video https://example.com/ranged bytes=32-"], _requests);
        Assert.NotNull(video.Error);
    }

    [Theory]
    [InlineData("same", true)]
    [InlineData("other", false)]
    public void PartialResponses_RedirectedToAnotherOrigin_AreNotCorsSameOrigin(string target, bool corsSameOrigin)
    {
        var document = Load($"<video src='/redirected-ranges?{target}'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Contains($"Video https://example.com/redirected-ranges?{target}", _requests);
        Assert.Equal((6d, 12u), (video.Duration, video.VideoWidth));

        // The player of the resource receives the bytes of the response of another origin: the canvases are tainted by the video
        Assert.Equal(corsSameOrigin, video.IsMediaDataCorsSameOrigin);
    }
    [Fact]
    public void MediaDocument_ContainsAVideoElementThatUsesTheResponseOfTheNavigation()
    {
        var context = _contexts.Create(new BrowsingContextOptions { DocumentLoader = new MediaLoader(this), MediaBackend = new FakeMediaBackend(), TimeProvider = _clock });
        var document = context.Navigate("https://example.com/movie", _ => new DocumentResource(Encoding.UTF8.GetBytes("MEDIA duration=3 width=8 height=4")) { Headers = [new("Content-Type", "video/fake")] });
        Advance(0.5);
        var video = Assert.IsType<HtmlVideoElement>(Assert.Single(document.Body!.ChildNodes));
        Assert.Equal("video/fake", document.ContentType);
        Assert.Equal("CSS1Compat", document.CompatMode);
        Assert.Equal("https://example.com/movie", video.CurrentSrc);
        Assert.Equal((3d, 8u), (video.Duration, video.VideoWidth));
        Assert.False(video.Paused);

        // The resource is not fetched again
        Assert.Empty(_requests);
    }

    [Fact]
    public void SrcObject_PlaysABlob()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        video.SrcObject = new Blob([Encoding.UTF8.GetBytes("MEDIA duration=7 width=10 height=20")], new BlobPropertyBag { Type = "video/fake" });
        Advance(0.1);
        Assert.Empty(_requests);
        Assert.Equal("", video.CurrentSrc);
        Assert.Equal(7, video.Duration);
        Assert.Equal((10u, 20u), (video.VideoWidth, video.VideoHeight));
    }

    [Fact]
    public void RemovedFromTheDocument_IsPaused()
    {
        var document = Load("<video src='/movie?duration=10'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        _ = video.Play();
        Advance(0.5);
        TakeEvents();
        video.Remove();
        Assert.False(video.Paused);
        Advance(0.1);
        Assert.True(video.Paused);
        Assert.Equal(["timeupdate", "pause"], TakeEvents());
    }

    [Fact]
    public void DetachedDocument_LoadsAndPlays()
    {
        var document = Load("<p>");
        var detached = document.Implementation.CreateHtmlDocument("");
        var video = (HtmlVideoElement)detached.CreateElement("video");
        Watch(video);
        detached.Body!.AppendChild(video);
        video.Src = "https://example.com/movie?duration=10";
        _ = video.Play();
        Advance(1);
        Assert.False(video.Paused);
        Assert.InRange(video.CurrentTime, 0.5, 1.1);
    }

    [Fact]
    public void Video_NaturalSizeIsTheOneOfTheVideo()
    {
        var document = Load("<video></video>");
        var video = Media<HtmlVideoElement>(document);
        var window = document.DefaultView!;
        video.Src = "/movie?duration=10&width=320&height=240";
        Assert.Equal("300px", window.GetComputedStyle(video).GetPropertyValue("width"));
        Advance(0.1);
        Assert.Equal("320px", window.GetComputedStyle(video).GetPropertyValue("width"));
        Assert.Equal("240px", window.GetComputedStyle(video).GetPropertyValue("height"));
        video.RemoveAttribute("src");
        video.Load();
        Assert.Equal("150px", window.GetComputedStyle(video).GetPropertyValue("height"));
    }

    [Fact]
    public void AudioTrack_EnabledFiresChange()
    {
        var document = Load("<video src='/movie?duration=10&audio=2&video=2'></video>");
        var video = Media<HtmlVideoElement>(document);
        var changes = new List<string>();
        video.AudioTracks.AddEventListener("change", _ => changes.Add("audio"));
        video.VideoTracks.AddEventListener("change", _ => changes.Add("video"));
        Advance(0.1);
        Assert.Equal([true, false], video.AudioTracks.Select(track => track.Enabled));
        video.AudioTracks[1].Enabled = true;
        video.VideoTracks[1].Selected = true;
        Advance(0.1);
        Assert.Equal(["audio", "video"], changes);
        Assert.Equal([true, true], video.AudioTracks.Select(track => track.Enabled));
        Assert.Equal(1, video.VideoTracks.SelectedIndex);
    }

    [Fact]
    public async Task PictureInPicture_EnterAndExit()
    {
        var document = Load("<video src='/movie?duration=5&width=320&height=240&video=1'></video>");
        var video = Media<HtmlVideoElement>(document);
        var events = new List<string>();
        video.AddEventListener("enterpictureinpicture", e => events.Add(e.Type + " " + ((PictureInPictureEvent)e).PictureInPictureWindow.Width));
        video.AddEventListener("leavepictureinpicture", e => events.Add(e.Type + " " + ((PictureInPictureEvent)e).PictureInPictureWindow.Width));
        Advance(0.1);
        Assert.True(document.PictureInPictureEnabled);

        // A user activation is required, and consumed
        var rejected = video.RequestPictureInPicture();
        Assert.Equal("NotAllowedError", Assert.IsType<DomException>(rejected.Exception?.InnerException).Name);

        Window.NotifyActivation(document);
        var request = video.RequestPictureInPicture();
        Assert.False(document.DefaultView!.HasTransientActivation);
        Advance(0.1);
        Assert.True(request.IsCompletedSuccessfully);
        var pipWindow = await request;
        Assert.Equal((400, 300), (pipWindow.Width, pipWindow.Height));
        Assert.Same(video, document.PictureInPictureElement);
        Assert.Same(video, document.QuerySelector(":picture-in-picture"));
        Assert.Equal(["enterpictureinpicture 400"], events);

        // A second request of the video resolves with the same window, without a user activation
        var again = video.RequestPictureInPicture();
        Assert.True(again.IsCompletedSuccessfully);
        Assert.Same(pipWindow, await again);

        var exit = document.ExitPictureInPicture();
        Advance(0.1);
        Assert.True(exit.IsCompletedSuccessfully);
        Assert.Equal((0, 0), (pipWindow.Width, pipWindow.Height));
        Assert.Null(document.PictureInPictureElement);
        Assert.Null(document.QuerySelector(":picture-in-picture"));
        Assert.Equal(["enterpictureinpicture 400", "leavepictureinpicture 0"], events);
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(document.ExitPictureInPicture().Exception?.InnerException).Name);
    }

    [Fact]
    public void PictureInPicture_RequiresTheVideoMetadata()
    {
        var document = Load("<video></video><video src='/movie?duration=5&audio=1'></video>");
        var videos = document.QuerySelectorAll("video").Cast<HtmlVideoElement>().ToArray();
        Advance(0.1);
        Window.NotifyActivation(document);
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(videos[0].RequestPictureInPicture().Exception?.InnerException).Name);
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(videos[1].RequestPictureInPicture().Exception?.InnerException).Name);
    }

    [Fact]
    public async Task PictureInPicture_DisableAttributeRejectsThePendingRequestAndLeaves()
    {
        var document = Load("<video src='/movie?duration=5&width=320&height=240&video=1'></video>");
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Window.NotifyActivation(document);
        var pending = video.RequestPictureInPicture();
        video.DisablePictureInPicture = true;
        Assert.Equal("", video.GetAttribute("disablepictureinpicture"));
        Advance(0.1);
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(pending.Exception?.InnerException).Name);
        Assert.Null(document.PictureInPictureElement);

        video.DisablePictureInPicture = false;
        Window.NotifyActivation(document);
        var request = video.RequestPictureInPicture();
        Advance(0.1);
        var left = false;
        video.AddEventListener("leavepictureinpicture", _ => left = true);
        video.DisablePictureInPicture = true;
        Assert.Null(document.PictureInPictureElement);
        Assert.Equal(0, (await request).Width);
        Advance(0.1);
        Assert.True(left);
    }

    [Fact]
    public async Task PictureInPicture_TheBackendOpensResizesAndClosesTheWindow()
    {
        var backend = new FloatingVideoWindows();
        var document = Load("<video src='/movie?duration=5&width=320&height=240&video=1'></video>", userAgentUI: backend);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Window.NotifyActivation(document);
        var request = video.RequestPictureInPicture();
        Advance(0.1);
        Assert.True(request.IsCompletedSuccessfully);
        var pipWindow = await request;
        Assert.Equal((160, 120), (pipWindow.Width, pipWindow.Height));
        Assert.Same(video, backend.LastRequest!.Video);

        var resizes = 0;
        pipWindow.AddEventListener("resize", _ => resizes++);
        backend.LastRequest.Handle.Resize(new PictureInPictureWindowSize(200, 150));
        Advance(0.1);
        Assert.Equal((200, 150, 1), (pipWindow.Width, pipWindow.Height, resizes));

        // The user closes the window
        backend.LastRequest.Handle.Close();
        Advance(0.1);
        Assert.Null(document.PictureInPictureElement);
        Assert.True(backend.LastRequest.Handle.IsClosed);
        Assert.True(backend.LastRequest.Handle.Closed.IsCompleted);
    }

    [Fact]
    public void PictureInPicture_TheBackendCannotOpenTheWindow()
    {
        var document = Load("<video src='/movie?duration=5&width=320&height=240&video=1'></video>", userAgentUI: new NoPictureInPictureWindows());
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Window.NotifyActivation(document);
        var request = video.RequestPictureInPicture();
        Advance(0.1);
        Assert.Equal("InvalidStateError", Assert.IsType<DomException>(request.Exception?.InnerException).Name);
        Assert.Null(document.PictureInPictureElement);
    }

    // The metadata backend of the library: the containers are read, nothing is decoded

    [Theory]
    [InlineData("webm", 2.0, 64u, 48u, 1, 1)]
    [InlineData("mp4", 3.0, 320u, 240u, 1, 1)]
    [InlineData("ogg-vorbis", 1.5, 0u, 0u, 1, 0)]
    [InlineData("ogg-opus", 2.0, 0u, 0u, 1, 0)]
    [InlineData("ogg-chained", 3.5, 0u, 0u, 1, 0)]
    [InlineData("wav", 2.0, 0u, 0u, 1, 0)]
    [InlineData("mp3", 1.0448979591836736, 0u, 0u, 1, 0)]
    [InlineData("flac", 2.5, 0u, 0u, 1, 0)]
    [InlineData("aac", 8.0, 0u, 0u, 1, 0)]
    public void MetadataBackend_ReadsTheMetadataOfTheContainers(string format, double duration, uint width, uint height, int audioTracks, int videoTracks)
    {
        _files["/file"] = TestMediaFiles.Create(format);
        var document = Load("<video src='/file'></video>", MetadataMediaBackend.Instance);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Null(video.Error);
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
        Assert.Equal(duration, video.Duration, 1e-9);
        Assert.Equal((width, height), (video.VideoWidth, video.VideoHeight));
        Assert.Equal((audioTracks, videoTracks), ((int)video.AudioTracks.Length, (int)video.VideoTracks.Length));
        Assert.Equal(1u, video.Buffered.Length);
        Assert.Equal(duration, video.Buffered.End(0), 1e-9);
        Assert.Contains("loadedmetadata", TakeEvents());
    }

    [Fact]
    public void MetadataBackend_CanPlayType()
    {
        var document = Load("<video></video>", MetadataMediaBackend.Instance);
        var video = Media<HtmlVideoElement>(document);
        Assert.Equal("maybe", video.CanPlayType("video/webm"));
        Assert.Equal("probably", video.CanPlayType("video/webm; codecs=\"vp9, opus\""));
        Assert.Equal("probably", video.CanPlayType("video/mp4; codecs=\"avc1.42E01E, mp4a.40.2\""));
        Assert.Equal("", video.CanPlayType("video/mp4; codecs=\"mp4a.40\""));
        Assert.Equal("probably", video.CanPlayType("audio/ogg; codecs=opus"));
        Assert.Equal("probably", video.CanPlayType("audio/mpeg"));
        Assert.Equal("probably", video.CanPlayType("audio/mpeg; codecs=mp3"));
        Assert.Equal("probably", video.CanPlayType("audio/flac"));
        Assert.Equal("", video.CanPlayType("audio/flac; codecs=mp3"));
        Assert.Equal("", video.CanPlayType("audio/aac; codecs=mp3"));
        Assert.Equal("", video.CanPlayType("audio/mp3; codecs=mp3"));
        Assert.Equal("probably", video.CanPlayType("audio/wav; codecs=1"));
        Assert.Equal("", video.CanPlayType("video/webm; codecs=\"unknown\""));
        Assert.Equal("", video.CanPlayType("video/quicktime"));
    }

    [Fact]
    public void MetadataBackend_UnknownFormatIsNotSupported()
    {
        _files["/file"] = Encoding.UTF8.GetBytes("not a media file");
        var document = Load("<audio src='/file'></audio>", MetadataMediaBackend.Instance);
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        Assert.Equal(MediaError.MediaErrSrcNotSupported, audio.Error!.Code);
        Assert.Equal(HtmlMediaElement.HaveNothing, audio.ReadyState);
    }

    /// <summary>A backend that counts the content it is given to open the resources, which it opens when they end with a line feed.</summary>
    private sealed class CountingMediaBackend : MediaBackend
    {
        public long OpenedLength { get; private set; }

        public MediaResource? LastResource { get; private set; }

        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => MediaTypeSupport.Maybe;

        public override MediaPlayer? CreatePlayer(MediaResource resource)
        {
            OpenedLength += resource.Content.Length;
            LastResource = resource;
            return resource.Content.Span.EndsWith("\n"u8) ? new FakeMediaPlayer(resource, "MEDIA duration=4 state=1") : null;
        }
    }

    private const int LongStreamLength = 4 * 1024 * 1024;

    /// <summary>Starts a stream of 4 MB received in chunks of 1 KB, whose metadata is not received.</summary>
    private async Task<HtmlAudioElement> LoadLongStreamAsync(MediaBackend backend)
    {
        var document = Load("<audio></audio>", backend);
        var audio = Media<HtmlAudioElement>(document);
        audio.Src = "/stream";
        Advance(0.1);
        for (var length = _streamStart.Length; length < LongStreamLength; length += 1024)
        {
            await _stream!.Writer.WriteAsync(new byte[1024], TestContext.Current.CancellationToken);
        }

        return audio;
    }

    [Fact]
    public async Task StreamedResponse_TheContentReadToOpenTheResourceIsBounded()
    {
        var backend = new CountingMediaBackend();
        var audio = await LoadLongStreamAsync(backend);
        _stream!.Writer.Complete();
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Advance(0.1);

        // The complete resource is always given to the backend
        Assert.True(backend.LastResource!.IsComplete);
        Assert.InRange(backend.LastResource.Content.Length, LongStreamLength, LongStreamLength + 1024);
        Assert.Equal(MediaError.MediaErrSrcNotSupported, audio.Error!.Code);

        // A file received at once is read once, and one read at each chunk would be read 2048 times
        Assert.InRange(backend.OpenedLength, LongStreamLength, 16L * LongStreamLength);
    }

    [Fact]
    public async Task StreamedResponse_TheMetadataDoesNotWaitForMoreData()
    {
        var backend = new CountingMediaBackend();
        var audio = await LoadLongStreamAsync(backend);

        // The last bytes received describe the metadata, and the server sends nothing more
        foreach (var chunk in new[] { "a", "b", "\n" })
        {
            await _stream!.Writer.WriteAsync(Encoding.UTF8.GetBytes(chunk), TestContext.Current.CancellationToken);
        }

        for (var i = 0; i < 2000 && _stream!.Reader.Count > 0; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            _contexts.EventLoop.RunUntilIdle();
        }

        // The task of the last chunk can be queued from another thread
        for (var i = 0; i < 20 && audio.ReadyState == HtmlMediaElement.HaveNothing; i++)
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            Advance(0.1);
        }

        Assert.Equal((HtmlMediaElement.HaveMetadata, 4d), (audio.ReadyState, audio.Duration));
        Assert.False(backend.LastResource!.IsComplete);
        Assert.Contains("loadedmetadata", TakeEvents());
        _stream!.Writer.Complete();
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task StreamedResponse_InterruptedAfterTheMetadata_IsANetworkError()
    {
        var audio = await LoadLongStreamAsync(new CountingMediaBackend());
        await _stream!.Writer.WriteAsync("\n"u8.ToArray(), TestContext.Current.CancellationToken);
        _stream.Writer.Complete(new IOException("The connection is closed"));
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);
        Advance(0.1);
        Assert.Equal(MediaError.MediaErrNetwork, audio.Error!.Code);
        Assert.Contains("loadedmetadata", TakeEvents());
    }

    [Fact]
    public async Task MetadataBackend_StreamedResourceHasOnlyTheMetadataUntilItIsComplete()
    {
        var file = TestMediaFiles.Create("wav");
        _streamStart = file[..4044];
        var document = Load("<audio src='/stream'></audio>", MetadataMediaBackend.Instance);
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);

        // The duration of the samples received so far
        Assert.Equal((HtmlMediaElement.HaveMetadata, 0.25), (audio.ReadyState, audio.Duration));
        Assert.Equal(0u, audio.Buffered.Length);

        await _stream!.Writer.WriteAsync(file[4044..], TestContext.Current.CancellationToken);
        _stream.Writer.Complete();
        for (var i = 0; i < 1000 && audio.ReadyState != HtmlMediaElement.HaveEnoughData; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            Advance(0.01);
        }

        Assert.Equal((HtmlMediaElement.HaveEnoughData, 2.0), (audio.ReadyState, audio.Duration));
        Assert.Equal(1u, audio.Buffered.Length);
    }

    [Fact]
    public async Task MetadataBackend_StreamedResourceWaitsForAllTheTracks()
    {
        // The first bytes end in the entry of the second track (Opus) of the Tracks element: the metadata is not read yet
        var file = TestMediaFiles.Create("webm");
        var split = file.AsSpan().IndexOf("A_OPUS"u8);
        _streamStart = file[..split];
        var document = Load("<video src='/stream'></video>", MetadataMediaBackend.Instance);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal((HtmlMediaElement.HaveNothing, 0u, 0u), (video.ReadyState, video.AudioTracks.Length, video.VideoTracks.Length));

        await _stream!.Writer.WriteAsync(file[split..], TestContext.Current.CancellationToken);
        _stream.Writer.Complete();
        for (var i = 0; i < 1000 && video.ReadyState != HtmlMediaElement.HaveEnoughData; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            Advance(0.01);
        }

        Assert.Equal((HtmlMediaElement.HaveEnoughData, 1u, 1u), (video.ReadyState, video.AudioTracks.Length, video.VideoTracks.Length));
    }

    [Fact]
    public void MetadataBackend_PlaysToTheEnd()
    {
        _files["/file"] = TestMediaFiles.Create("wav");
        var document = Load("<audio src='/file'></audio>", MetadataMediaBackend.Instance);
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        TakeEvents();

        var play = audio.Play();
        Advance(1);
        Assert.True(play.IsCompletedSuccessfully);
        Assert.InRange(audio.CurrentTime, 0.9, 1.1);
        Assert.False(audio.Ended);

        Advance(1.5);
        Assert.True(audio.Ended);
        Assert.Equal(2, audio.CurrentTime);
        var events = TakeEvents();
        Assert.Contains("timeupdate", events);
        Assert.Contains("ended", events);
    }

    [Fact]
    public void MetadataBackend_TheSizeOfTheVideoChanges()
    {
        _files["/file"] = TestMediaFiles.Create("webm");
        var document = Load("<video src='/file'></video>", MetadataMediaBackend.Instance);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        Assert.Equal((64u, 48u), (video.VideoWidth, video.VideoHeight));
        TakeEvents();

        // The key frame at 1 s is smaller
        video.CurrentTime = 1.5;
        Advance(0.1);
        Assert.Equal((32u, 24u), (video.VideoWidth, video.VideoHeight));
        Assert.Contains("resize", TakeEvents());
    }

    [Fact]
    public void MetadataBackend_TheVideoHasNoFrame()
    {
        _files["/file"] = TestMediaFiles.Create("webm");
        var document = Load("<video src='/file'></video>", MetadataMediaBackend.Instance);
        var video = Media<HtmlVideoElement>(document);
        Advance(0.1);
        _ = video.Play();
        Advance(0.5);
        Assert.Equal(HtmlMediaElement.HaveEnoughData, video.ReadyState);
        Assert.Null(video.GetVideoFrame());
        Assert.Null(video.GetPaintImage());

        // The natural size is the one of the video
        Assert.Equal("64px", document.DefaultView!.GetComputedStyle(video).GetPropertyValue("width"));
    }

    [Fact]
    public async Task MetadataBackend_Example()
    {
        #region WebPlatform_MetadataMediaBackend
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            // Read the duration, the dimensions and the tracks of the media resources, without decoding them
            MediaBackend = MetadataMediaBackend.Instance,
        });

        await context.NavigateAsync("https://example.com/", _ => "<audio></audio>");
        var audio = (HtmlAudioElement)context.Document.QuerySelector("audio")!;

        // A WAVE file of 2 seconds of silence: 8 kHz, 8-bit mono PCM
        byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
        audio.SrcObject = new Blob([wave]);
        await context.EventLoop.RunUntilIdleAsync();

        Assert.Equal(2, audio.Duration);
        Assert.Equal(HtmlMediaElement.HaveEnoughData, audio.ReadyState);
        #endregion
    }

    [Theory]
    [InlineData("webm", -1, true, MediaResourceMatch.Supported)]
    [InlineData("webm", -1, false, MediaResourceMatch.Supported)]
    [InlineData("webm", 3, false, MediaResourceMatch.NeedMoreData)]
    [InlineData("webm", 3, true, MediaResourceMatch.NotSupported)]
    [InlineData("webm", 40, false, MediaResourceMatch.NeedMoreData)]
    [InlineData("webm", 40, true, MediaResourceMatch.NotSupported)]
    [InlineData("text", -1, false, MediaResourceMatch.NotSupported)]
    [InlineData("text", -1, true, MediaResourceMatch.NotSupported)]
    public void MetadataBackend_Match(string format, int length, bool isComplete, MediaResourceMatch expected)
    {
        var file = format is "text" ? Encoding.UTF8.GetBytes("not a media file") : TestMediaFiles.Create(format);
        var content = length < 0 ? file : file[..length];
        var resource = new MediaResource("https://example.com/file", contentType: null, content, isComplete, isVideoElement: true, _clock);
        Assert.Equal(expected, MetadataMediaBackend.Instance.Match(resource));
        Assert.Equal(expected is MediaResourceMatch.Supported, MetadataMediaBackend.Instance.CreatePlayer(resource) is not null);
    }

    [Fact]
    public void CombinedBackend_TheFirstBackendThatPlaysTheResourceCreatesThePlayer()
    {
        var fake = new FakeMediaBackend();
        _files["/file"] = TestMediaFiles.Create("wav");
        var backend = MediaBackend.Combine(fake, MetadataMediaBackend.Instance);

        // The fake backend does not play the WAVE file: the metadata backend does
        var document = Load("<audio src='/file'></audio>", backend);
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        Assert.Equal((HtmlMediaElement.HaveEnoughData, 2.0), (audio.ReadyState, audio.Duration));
        Assert.Empty(fake.Players);

        // The fake backend plays its own resources
        document = Load("<audio src='/movie?duration=7'></audio>", backend);
        audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        Assert.Equal(7, audio.Duration);
        Assert.Single(fake.Players);
    }

    [Fact]
    public async Task CombinedBackend_WaitsForABackendThatNeedsMoreData()
    {
        // The metadata backend reads the first bytes of the WAVE file, but the first backend needs the whole file
        var file = TestMediaFiles.Create("wav");
        _streamStart = file[..4044];
        var document = Load("<audio src='/stream'></audio>", MediaBackend.Combine(new WholeFileMediaBackend(), MetadataMediaBackend.Instance));
        var audio = Media<HtmlAudioElement>(document);
        Advance(0.1);
        Assert.Equal(HtmlMediaElement.HaveNothing, audio.ReadyState);

        await _stream!.Writer.WriteAsync(file[4044..], TestContext.Current.CancellationToken);
        _stream.Writer.Complete();
        for (var i = 0; i < 1000 && audio.ReadyState != HtmlMediaElement.HaveEnoughData; i++)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
            Advance(0.01);
        }

        Assert.Equal((HtmlMediaElement.HaveEnoughData, 9.0), (audio.ReadyState, audio.Duration));
    }

    [Fact]
    public void CombinedBackend_CanPlayTypeIsTheMostConfidentAnswer()
    {
        var document = Load("<video></video>", MediaBackend.Combine(new FakeMediaBackend(), MetadataMediaBackend.Instance));
        var video = Media<HtmlVideoElement>(document);
        Assert.Equal("maybe", video.CanPlayType("video/fake"));
        Assert.Equal("probably", video.CanPlayType("video/fake; codecs=f1"));
        Assert.Equal("maybe", video.CanPlayType("video/webm"));
        Assert.Equal("probably", video.CanPlayType("audio/mpeg"));
        Assert.Equal("", video.CanPlayType("video/quicktime"));
    }

    [Fact]
    public void CombinedBackend_CreatesTheSegmentParserOfTheFirstBackendThatSupportsTheType()
    {
        var backend = MediaBackend.Combine(new FakeMediaBackend(), MetadataMediaBackend.Instance);
        using (var parser = backend.CreateSegmentParser("video/webm", []))
        {
            Assert.NotNull(parser);
        }

        Assert.Null(backend.CreateSegmentParser("video/fake", []));
        Assert.Null(MediaBackend.Combine().CreatePlayer(new MediaResource("", contentType: null, TestMediaFiles.Create("wav"), isComplete: true, isVideoElement: false, _clock)));
        Assert.Throws<ArgumentException>(() => MediaBackend.Combine(MetadataMediaBackend.Instance, null!));
    }

    [Fact]
    public async Task CombinedBackend_Example()
    {
        #region WebPlatform_CombineMediaBackends
        using var context = new BrowsingContext(new BrowsingContextOptions
        {
            // The first backend that plays a media resource creates its player: the backend of the tone files comes first,
            // and the metadata backend plays the other files
            MediaBackend = MediaBackend.Combine(new ToneMediaBackend(), MetadataMediaBackend.Instance),
        });

        await context.NavigateAsync("https://example.com/", _ => "<audio></audio>");
        var audio = (HtmlAudioElement)context.Document.QuerySelector("audio")!;

        // A tone file of 3 seconds, played by the first backend
        byte[] tone = [.. "TONE"u8, 3];
        audio.SrcObject = new Blob([tone]);
        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal(3, audio.Duration);

        // A WAVE file of 2 seconds of silence, played by the metadata backend
        byte[] wave = [.. "RIFF"u8, 0, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0, 1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0, .. "data"u8, 0x80, 0x3E, 0, 0, .. new byte[16000]];
        audio.SrcObject = new Blob([wave]);
        await context.EventLoop.RunUntilIdleAsync();
        Assert.Equal(2, audio.Duration);
        #endregion
    }

    #region WebPlatform_CombineMediaBackends_Backend
    /// <summary>The backend of a format of its own: "TONE", then the duration in seconds. It needs the whole file.</summary>
    private sealed class ToneMediaBackend : MediaBackend
    {
        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs)
            => mimeType is "audio/x-tone" && codecs.Count == 0 ? MediaTypeSupport.Probably : MediaTypeSupport.NotSupported;

        public override MediaResourceMatch Match(MediaResource resource)
        {
            // The next backends are not asked while the format cannot be identified, or while the file is incomplete
            var content = resource.Content.Span;
            if (content.Length < 4)
                return resource.IsComplete ? MediaResourceMatch.NotSupported : MediaResourceMatch.NeedMoreData;

            if (!content.StartsWith("TONE"u8))
                return MediaResourceMatch.NotSupported;

            if (!resource.IsComplete)
                return MediaResourceMatch.NeedMoreData;

            return content.Length == 5 ? MediaResourceMatch.Supported : MediaResourceMatch.NotSupported;
        }

        public override MediaPlayer? CreatePlayer(MediaResource resource)
        {
            if (Match(resource) is not MediaResourceMatch.Supported)
                return null;

            return new TonePlayer(resource.TimeProvider, resource.Content.Span[4]);
        }

        // The player plays with the clock of the event loop
        private sealed class TonePlayer(TimeProvider timeProvider, double duration) : MediaPlayer(timeProvider)
        {
            public override double Duration => duration;
        }
    }
    #endregion

    /// <summary>A backend that plays the WAVE files once they are complete (9 s): it needs more data before.</summary>
    private sealed class WholeFileMediaBackend : MediaBackend
    {
        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => mimeType is "audio/wav" ? MediaTypeSupport.Maybe : MediaTypeSupport.NotSupported;

        public override MediaResourceMatch Match(MediaResource resource)
        {
            if (!resource.Content.Span.StartsWith("RIFF"u8))
                return MediaResourceMatch.NotSupported;

            return resource.IsComplete ? MediaResourceMatch.Supported : MediaResourceMatch.NeedMoreData;
        }

        public override MediaPlayer? CreatePlayer(MediaResource resource) => Match(resource) is MediaResourceMatch.Supported ? new FakeMediaPlayer(resource, "MEDIA duration=9") : null;
    }

    #region WebPlatform_UserAgentUI_PictureInPicture
    private sealed class FloatingVideoWindows : UserAgentUIBackend
    {
        public PictureInPictureWindowRequest? LastRequest { get; private set; }

        public override ValueTask<PictureInPictureWindowSize?> OpenPictureInPictureWindowAsync(PictureInPictureWindowRequest request, CancellationToken cancellationToken)
        {
            // The window shows the video at half its natural size. The handle of the request resizes and closes the window
            // later, e.g. when the user resizes or closes it
            LastRequest = request;
            var video = request.Video!;
            return ValueTask.FromResult<PictureInPictureWindowSize?>(new PictureInPictureWindowSize((int)video.VideoWidth / 2, (int)video.VideoHeight / 2));
        }
    }
    #endregion

    private sealed class NoPictureInPictureWindows : UserAgentUIBackend
    {
        public override ValueTask<PictureInPictureWindowSize?> OpenPictureInPictureWindowAsync(PictureInPictureWindowRequest request, CancellationToken cancellationToken)
            => ValueTask.FromResult<PictureInPictureWindowSize?>(null);
    }

    /// <summary>Creates small media files of each container, with the structures the metadata backend reads (nothing in them can be decoded).</summary>
    internal static class TestMediaFiles
    {
        public static byte[] Create(string format) => format switch
        {
            "webm" => CreateWebM(),
            "webm-sized-clusters" => SetClusterSizes(CreateWebM()),
            "mp4" => CreateMp4(),
            "ogg-vorbis" => CreateOgg([.. "\u0001vorbis"u8, 0, 0, 0, 0, 1, .. LittleEndian(44100, 4), .. new byte[14]], 66150),
            "ogg-opus" => CreateOgg([.. "OpusHead"u8, 1, 1, .. LittleEndian(312, 2), .. LittleEndian(48000, 4), 0, 0, 0], (2 * 48000) + 312),

            // A chained file: the Vorbis stream, then the Opus stream (the links are played one after the other)
            "ogg-chained" => [.. Create("ogg-vorbis"), .. Create("ogg-opus")],
            "wav" => CreateWav(),
            "mp3" => CreateMp3(),
            "flac" => CreateFlac(),
            "aac" => CreateAdts(),
            _ => throw new ArgumentOutOfRangeException(nameof(format)),
        };

        private static byte[] LittleEndian(long value, int length)
        {
            var bytes = new byte[length];
            for (var i = 0; i < length; i++)
            {
                bytes[i] = (byte)(value >> (8 * i));
            }

            return bytes;
        }

        private static byte[] BigEndian(long value, int length)
        {
            var bytes = LittleEndian(value, length);
            Array.Reverse(bytes);
            return bytes;
        }

        // 2 seconds of 16-bit mono PCM at 8 kHz
        private static byte[] CreateWav() => [.. "RIFF"u8, .. LittleEndian(36 + 32000, 4), .. "WAVEfmt "u8, .. LittleEndian(16, 4), 1, 0, 1, 0, .. LittleEndian(8000, 4), .. LittleEndian(16000, 4), 2, 0, 16, 0, .. "data"u8, .. LittleEndian(32000, 4), .. new byte[32000]];

        // 2.5 seconds at 16 kHz: STREAMINFO is the last metadata block, and there is no frame
        private static byte[] CreateFlac()
        {
            var streamInfo = new byte[34];
            BigEndian(4096, 2).CopyTo(streamInfo, 0);
            BigEndian(4096, 2).CopyTo(streamInfo, 2);
            BigEndian((16000L << 44) | (0L << 41) | (15L << 36) | 40000, 8).CopyTo(streamInfo, 10);
            return [.. "fLaC"u8, 0x80, 0, 0, 34, .. streamInfo];
        }

        // 125 ADTS frames of 1024 samples at 16 kHz (AAC-LC, mono): 8 seconds
        private static byte[] CreateAdts()
        {
            const int FrameLength = 16;
            byte[] header = [0xFF, 0xF1, (1 << 6) | (8 << 2), (1 << 6) | (FrameLength >> 11), (FrameLength >> 3) & 0xFF, ((FrameLength & 7) << 5) | 0x1F, 0xFC];
            var data = new List<byte>();
            for (var i = 0; i < 125; i++)
            {
                data.AddRange(header);
                data.AddRange(new byte[FrameLength - header.Length]);
            }

            return [.. data];
        }

        // 40 MPEG-1 layer III frames at 128 kbit/s and 44.1 kHz (417 bytes, 1152 samples each)
        private static byte[] CreateMp3()
        {
            var data = new List<byte>();
            for (var i = 0; i < 40; i++)
            {
                data.AddRange([0xFF, 0xFB, 0x90, 0x00]);
                data.AddRange(new byte[417 - 4]);
            }

            return [.. data];
        }

        // An Ogg stream whose first page has the identification header, and whose last page ends at a granule position
        private static byte[] CreateOgg(byte[] identification, long lastGranulePosition) => [.. CreateOggPage(0x02, 0, 0, identification), .. CreateOggPage(0x04, lastGranulePosition, 1, new byte[20])];

        private static byte[] CreateOggPage(byte headerType, long granulePosition, int sequenceNumber, byte[] body)
            => [.. "OggS"u8, 0, headerType, .. LittleEndian(granulePosition, 8), .. LittleEndian(1234, 4), .. LittleEndian(sequenceNumber, 4), 0, 0, 0, 0, 1, (byte)body.Length, .. body];

        // A VP8 video of 64x48 whose key frame at 1 s is 32x24, and an Opus track: the last block is at 2 s
        private static byte[] CreateWebM()
        {
            var writer = new WebMWriter([new WebMTrack(1, IsVideo: true, "V_VP8", Width: 64, Height: 48), new WebMTrack(2, IsVideo: false, "A_OPUS", SampleRate: 48000, Channels: 1)]);
            writer.WriteFrame(1, 0, isKeyFrame: true, Vp8KeyFrame(64, 48));
            writer.WriteFrame(2, 0, isKeyFrame: true, [0xF8]);
            writer.WriteFrame(1, 1000, isKeyFrame: true, Vp8KeyFrame(32, 24));
            writer.WriteFrame(2, 1000, isKeyFrame: true, [0xF8]);
            writer.WriteFrame(2, 2000, isKeyFrame: true, [0xF8]);
            return writer.TakeBytes();

            // The frame tag (a shown key frame), the start code, and the 14-bit width and height
            static byte[] Vp8KeyFrame(int width, int height) => [0x10, 0, 0, 0x9D, 0x01, 0x2A, .. LittleEndian(width, 2), .. LittleEndian(height, 2), 0, 0, 0, 0];
        }

        // The clusters of WebMWriter have an unknown size (8 bytes, all the bits of the value set): each one ends at the next one
        private static byte[] SetClusterSizes(byte[] webm)
        {
            ReadOnlySpan<byte> clusterHeader = [0x1F, 0x43, 0xB6, 0x75, 0x01, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF];
            var start = webm.AsSpan().IndexOf(clusterHeader);
            while (start >= 0)
            {
                var next = webm.AsSpan(start + clusterHeader.Length).IndexOf(clusterHeader);
                var end = next < 0 ? webm.Length : start + clusterHeader.Length + next;
                BigEndian((1L << 56) + end - start - clusterHeader.Length, 8).CopyTo(webm, start + 4);
                start = next < 0 ? -1 : end;
            }

            return webm;
        }

        // A movie of 3 seconds with an H.264 video track of 320x240 and an AAC audio track
        private static byte[] CreateMp4()
        {
            var movieHeader = new byte[100];
            BigEndian(1000, 4).CopyTo(movieHeader, 12);
            BigEndian(3000, 4).CopyTo(movieHeader, 16);
            return [.. Box("ftyp", [.. "isom"u8, 0, 0, 0, 0, .. "isomiso2mp41"u8]), .. Box("moov", [.. Box("mvhd", movieHeader), .. Track(1, isVideo: true), .. Track(2, isVideo: false)])];

            static byte[] Track(int id, bool isVideo)
            {
                var trackHeader = new byte[84];
                BigEndian(id, 4).CopyTo(trackHeader, 12);
                if (isVideo)
                {
                    BigEndian(320 << 16, 4).CopyTo(trackHeader, 76);
                    BigEndian(240 << 16, 4).CopyTo(trackHeader, 80);
                }

                // The language is "eng": three letters of 5 bits
                var mediaHeader = new byte[24];
                BigEndian(90000, 4).CopyTo(mediaHeader, 12);
                BigEndian(3 * 90000, 4).CopyTo(mediaHeader, 16);
                BigEndian((5 << 10) | (14 << 5) | 7, 2).CopyTo(mediaHeader, 20);

                byte[] handler = [0, 0, 0, 0, 0, 0, 0, 0, .. isVideo ? "vide"u8 : "soun"u8, .. new byte[12], .. isVideo ? "Video\0"u8 : "Audio\0"u8];
                var sampleEntry = new byte[isVideo ? 78 : 28];
                if (isVideo)
                {
                    BigEndian(320, 2).CopyTo(sampleEntry, 24);
                    BigEndian(240, 2).CopyTo(sampleEntry, 26);
                }

                byte[] sampleDescription = [0, 0, 0, 0, 0, 0, 0, 1, .. Box(isVideo ? "avc1" : "mp4a", sampleEntry)];
                return Box("trak", [.. Box("tkhd", trackHeader), .. Box("mdia", [.. Box("mdhd", mediaHeader), .. Box("hdlr", handler), .. Box("minf", Box("stbl", Box("stsd", sampleDescription)))])]);
            }

            static byte[] Box(string type, byte[] payload) => [.. BigEndian(8 + payload.Length, 4), .. Encoding.ASCII.GetBytes(type), .. payload];
        }
    }
}
