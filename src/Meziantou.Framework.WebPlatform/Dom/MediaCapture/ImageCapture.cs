using Meziantou.Framework.WebPlatform.Dom.FileApi;

namespace Meziantou.Framework.WebPlatform.Dom;

/// <summary>How a camera reduces the red eyes of the photos (https://w3c.github.io/mediacapture-image/#redeyereduction-section).</summary>
/// <seealso href="https://w3c.github.io/mediacapture-image/#dom-redeyereduction"/>
[IdlInterface("RedEyeReduction", "https://w3c.github.io/mediacapture-image/#dom-redeyereduction")]
public enum RedEyeReduction
{
    /// <summary>The camera never reduces the red eyes.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-redeyereduction-never"/>
    [IdlMember("never", "https://w3c.github.io/mediacapture-image/#dom-redeyereduction-never")]
    Never,

    /// <summary>The camera always reduces the red eyes.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-redeyereduction-always"/>
    [IdlMember("always", "https://w3c.github.io/mediacapture-image/#dom-redeyereduction-always")]
    Always,

    /// <summary>The application chooses whether the camera reduces the red eyes.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-redeyereduction-controllable"/>
    [IdlMember("controllable", "https://w3c.github.io/mediacapture-image/#dom-redeyereduction-controllable")]
    Controllable,
}

/// <summary>The mode of the flash of a camera (https://w3c.github.io/mediacapture-image/#filllightmode-section).</summary>
/// <seealso href="https://w3c.github.io/mediacapture-image/#dom-filllightmode"/>
[IdlInterface("FillLightMode", "https://w3c.github.io/mediacapture-image/#dom-filllightmode")]
public enum FillLightMode
{
    /// <summary>The camera decides.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-filllightmode-auto"/>
    [IdlMember("auto", "https://w3c.github.io/mediacapture-image/#dom-filllightmode-auto")]
    Auto,

    /// <summary>The flash is off.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-filllightmode-off"/>
    [IdlMember("off", "https://w3c.github.io/mediacapture-image/#dom-filllightmode-off")]
    Off,

    /// <summary>The flash is used.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-filllightmode-flash"/>
    [IdlMember("flash", "https://w3c.github.io/mediacapture-image/#dom-filllightmode-flash")]
    Flash,
}

/// <summary>The capabilities of the photos of a camera (https://w3c.github.io/mediacapture-image/#photocapabilities-section).</summary>
/// <seealso href="https://w3c.github.io/mediacapture-image/#dictdef-photocapabilities"/>
[IdlInterface("PhotoCapabilities", "https://w3c.github.io/mediacapture-image/#dictdef-photocapabilities")]
public sealed class PhotoCapabilities
{
    /// <summary>Gets how the camera reduces the red eyes, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photocapabilities-redeyereduction"/>
    [IdlMember("redEyeReduction", "https://w3c.github.io/mediacapture-image/#dom-photocapabilities-redeyereduction")]
    public RedEyeReduction? RedEyeReduction { get; init; }

    /// <summary>Gets the range of the heights of the photos, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photocapabilities-imageheight"/>
    [IdlMember("imageHeight", "https://w3c.github.io/mediacapture-image/#dom-photocapabilities-imageheight")]
    public MediaSettingsRange? ImageHeight { get; init; }

    /// <summary>Gets the range of the widths of the photos, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photocapabilities-imagewidth"/>
    [IdlMember("imageWidth", "https://w3c.github.io/mediacapture-image/#dom-photocapabilities-imagewidth")]
    public MediaSettingsRange? ImageWidth { get; init; }

    /// <summary>Gets the modes of the flash, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photocapabilities-filllightmode"/>
    [IdlMember("fillLightMode", "https://w3c.github.io/mediacapture-image/#dom-photocapabilities-filllightmode")]
    public IReadOnlyList<FillLightMode>? FillLightMode { get; init; }
}

/// <summary>The settings of a photo (https://w3c.github.io/mediacapture-image/#photosettings-section).</summary>
/// <seealso href="https://w3c.github.io/mediacapture-image/#dictdef-photosettings"/>
[IdlInterface("PhotoSettings", "https://w3c.github.io/mediacapture-image/#dictdef-photosettings")]
public sealed class PhotoSettings
{
    /// <summary>Gets the mode of the flash, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photosettings-filllightmode"/>
    [IdlMember("fillLightMode", "https://w3c.github.io/mediacapture-image/#dom-photosettings-filllightmode")]
    public FillLightMode? FillLightMode { get; init; }

    /// <summary>Gets the height of the photo, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photosettings-imageheight"/>
    [IdlMember("imageHeight", "https://w3c.github.io/mediacapture-image/#dom-photosettings-imageheight")]
    public double? ImageHeight { get; init; }

    /// <summary>Gets the width of the photo, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photosettings-imagewidth"/>
    [IdlMember("imageWidth", "https://w3c.github.io/mediacapture-image/#dom-photosettings-imagewidth")]
    public double? ImageWidth { get; init; }

    /// <summary>Gets whether the red eyes are reduced, or null.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-photosettings-redeyereduction"/>
    [IdlMember("redEyeReduction", "https://w3c.github.io/mediacapture-image/#dom-photosettings-redeyereduction")]
    public bool? RedEyeReduction { get; init; }
}

/// <summary>
/// Takes photos and grabs frames of a video track (https://w3c.github.io/mediacapture-image/#imagecaptureapi). The photos
/// come from the <see cref="ImageCaptureProvider"/> of the browsing context (<see cref="BrowsingContextOptions.ImageCapture"/>)
/// when it has photo capabilities for the track; otherwise, they are the current frame of the track, encoded as PNG at the
/// size of the track.
/// </summary>
/// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture"/>
[IdlInterface("ImageCapture", "https://w3c.github.io/mediacapture-image/#dom-imagecapture")]
public sealed class ImageCapture
{
    /// <summary>The photo capabilities returned by the last call to <see cref="GetPhotoCapabilities"/>, which the settings of the photos must respect.</summary>
    private PhotoCapabilities? _knownCapabilities;

    /// <summary>Creates the image capture of a video track.</summary>
    /// <param name="videoTrack">The video track.</param>
    /// <exception cref="DomException">A <c>NotSupportedError</c>: the track is not a video track.</exception>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-imagecapture"/>
    [IdlMember("constructor", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-imagecapture")]
    public ImageCapture(MediaStreamTrack videoTrack)
    {
        ArgumentNullException.ThrowIfNull(videoTrack);
        if (videoTrack.Kind != "video")
            throw DomException.NotSupported("The track is not a video track");

        Track = videoTrack;
    }

    /// <summary>Gets the video track.</summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-track"/>
    [IdlMember("track", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-track")]
    public MediaStreamTrack Track { get; }

    /// <summary>The global object whose event loop settles the promises.</summary>
    private GlobalScope? Global => GlobalScope.Current ?? Track.RelevantGlobal;

    /// <summary>The provider of the photos of the browsing context, or null.</summary>
    private ImageCaptureProvider? Provider => Global?.Options.ImageCapture?.Provider;

    /// <summary>
    /// Takes a photo (https://w3c.github.io/mediacapture-image/#dom-imagecapture-takephoto): the photo of the
    /// <see cref="ImageCaptureProvider"/> when it has photo capabilities for the track, else the current frame of the track
    /// as a PNG image. The task fails with an <c>InvalidStateError</c> when the track is not live, with a
    /// <c>NotSupportedError</c> when the settings are outside the photo capabilities that <see cref="GetPhotoCapabilities"/>
    /// returned (as in the browsers), and with an <c>UnknownError</c> when the photo cannot be taken (e.g. the track has no
    /// frame, or the provider failed).
    /// </summary>
    /// <param name="photoSettings">The settings of the photo.</param>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-takephoto"/>
    [IdlMember("takePhoto", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-takephoto")]
    public Task<Blob> TakePhoto(PhotoSettings? photoSettings = null)
    {
        if (Track.ReadyState != MediaStreamTrackState.Live)
            return Task.FromException<Blob>(DomException.InvalidState("The track is not live"));

        if (photoSettings is not null && _knownCapabilities is { } capabilities && GetUnsupportedPhotoSetting(capabilities, photoSettings) is { } setting)
            return Task.FromException<Blob>(DomException.NotSupported($"The photo setting '{setting}' is not in the photo capabilities"));

        if (Provider is { } provider && Global is { } global && provider.GetPhotoCapabilities(Track) is not null)
            return TakeProviderPhoto(provider, global, photoSettings ?? new PhotoSettings());

        if (Track.GetVideoFrame() is not { } frame)
            return Task.FromException<Blob>(new DomException("The track has no frame", "UnknownError"));

        var pixels = new BitmapPixels(frame.Width, frame.Height, frame.Pixels.ToArray());
        if (CanvasContexts.Serialize(pixels, "image/png", quality: null, backend: null) is not var (data, mimeType))
            return Task.FromException<Blob>(new DomException("The photo cannot be encoded", "UnknownError"));

        return Task.FromResult(Blob.Create(data, mimeType));
    }

    /// <summary>Takes the photo of the provider: the promise is settled by a task of the event loop.</summary>
    private Task<Blob> TakeProviderPhoto(ImageCaptureProvider provider, GlobalScope global, PhotoSettings photoSettings)
    {
        Task<ImageCapturePhoto> photo;
        try
        {
            photo = provider.TakePhotoAsync(Track, photoSettings);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            photo = Task.FromException<ImageCapturePhoto>(exception);
        }

        var result = new TaskCompletionSource<Blob>();
        _ = photo.ContinueWith(
            task => global.QueueGlobalTask(() =>
            {
                if (task.IsCompletedSuccessfully && task.Result is { } value)
                {
                    result.TrySetResult(Blob.Create(value.Data.ToArray(), value.MimeType));
                }
                else
                {
                    result.TrySetException(new DomException("The photo cannot be taken", "UnknownError"));
                }
            }),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        return result.Task;
    }

    /// <summary>
    /// Returns the capabilities of the photos (https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotocapabilities):
    /// the ones of the <see cref="ImageCaptureProvider"/>, else photos of the size of the track, without flash nor red-eye
    /// reduction.
    /// </summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotocapabilities"/>
    [IdlMember("getPhotoCapabilities", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotocapabilities")]
    public Task<PhotoCapabilities> GetPhotoCapabilities()
    {
        if (Track.ReadyState != MediaStreamTrackState.Live)
            return Task.FromException<PhotoCapabilities>(DomException.InvalidState("The track is not live"));

        return GatherFromTrack(() =>
        {
            var capabilities = Provider?.GetPhotoCapabilities(Track) ?? GetDefaultCapabilities();
            _knownCapabilities = capabilities;
            return capabilities;
        });
    }

    /// <summary>
    /// Returns the settings of the photos (https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotosettings): the
    /// ones of the <see cref="ImageCaptureProvider"/>, else the size of the track.
    /// </summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotosettings"/>
    [IdlMember("getPhotoSettings", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-getphotosettings")]
    public Task<PhotoSettings> GetPhotoSettings()
    {
        if (Track.ReadyState != MediaStreamTrackState.Live)
            return Task.FromException<PhotoSettings>(DomException.InvalidState("The track is not live"));

        return GatherFromTrack(() =>
        {
            if (Provider is { } provider && provider.GetPhotoCapabilities(Track) is not null)
                return provider.GetPhotoSettings(Track);

            var (width, height) = GetSize();
            return new PhotoSettings { ImageWidth = width, ImageHeight = height, RedEyeReduction = false };
        });
    }

    /// <summary>
    /// Gathers data from the track in a task (https://w3c.github.io/mediacapture-image/#imagecapture-methods): the data cannot be
    /// gathered, an <c>OperationError</c>, when the track ends meanwhile.
    /// </summary>
    private Task<T> GatherFromTrack<T>(Func<T> gather)
    {
        if (Global is not { } global)
            return Task.FromResult(gather());

        var completion = new TaskCompletionSource<T>();
        global.QueueGlobalTask(() =>
        {
            if (Track.ReadyState == MediaStreamTrackState.Live)
            {
                completion.TrySetResult(gather());
            }
            else
            {
                completion.TrySetException(new DomException("The track ended", "OperationError"));
            }
        });
        return completion.Task;
    }

    /// <summary>
    /// Grabs the current frame of the track (https://w3c.github.io/mediacapture-image/#dom-imagecapture-grabframe). The task
    /// fails with an <c>InvalidStateError</c> when the track is not live, is disabled or is muted, and with an
    /// <c>UnknownError</c> when the track has no frame.
    /// </summary>
    /// <seealso href="https://w3c.github.io/mediacapture-image/#dom-imagecapture-grabframe"/>
    [IdlMember("grabFrame", "https://w3c.github.io/mediacapture-image/#dom-imagecapture-grabframe")]
    public Task<ImageBitmap> GrabFrame()
    {
        if (Track.ReadyState != MediaStreamTrackState.Live || !Track.Enabled || Track.Muted)
            return Task.FromException<ImageBitmap>(DomException.InvalidState("The track is not live, is disabled or is muted"));

        if (Track.GetVideoFrame() is not { } frame)
            return Task.FromException<ImageBitmap>(new DomException("The track has no frame", "UnknownError"));

        return Task.FromResult(new ImageBitmap(new BitmapPixels(frame.Width, frame.Height, frame.Pixels.ToArray())));
    }

    /// <summary>The photo capabilities of a track without <see cref="ImageCaptureProvider"/>: its frames, at its size.</summary>
    private PhotoCapabilities GetDefaultCapabilities()
    {
        var (width, height) = GetSize();
        return new PhotoCapabilities
        {
            RedEyeReduction = Dom.RedEyeReduction.Never,
            ImageWidth = new MediaSettingsRange { Min = width, Max = width, Step = 1 },
            ImageHeight = new MediaSettingsRange { Min = height, Max = height, Step = 1 },
            FillLightMode = [],
        };
    }

    /// <summary>
    /// The name of a setting that the photo capabilities do not allow, or null: a size outside the range, a flash mode that
    /// is not in the list, or a red-eye reduction that cannot be chosen (the camera never or always reduces the red eyes).
    /// </summary>
    internal static string? GetUnsupportedPhotoSetting(PhotoCapabilities capabilities, PhotoSettings photoSettings)
    {
        if (photoSettings.ImageWidth is { } imageWidth && capabilities.ImageWidth is { } widthRange && !IsInRange(imageWidth, widthRange))
            return "imageWidth";

        if (photoSettings.ImageHeight is { } imageHeight && capabilities.ImageHeight is { } heightRange && !IsInRange(imageHeight, heightRange))
            return "imageHeight";

        if (photoSettings.FillLightMode is { } fillLightMode && capabilities.FillLightMode is { } fillLightModes && !fillLightModes.Contains(fillLightMode))
            return "fillLightMode";

        return (photoSettings.RedEyeReduction, capabilities.RedEyeReduction) switch
        {
            (true, Dom.RedEyeReduction.Never) or (false, Dom.RedEyeReduction.Always) => "redEyeReduction",
            _ => null,
        };

        static bool IsInRange(double value, MediaSettingsRange range) => (range.Min is not { } min || value >= min) && (range.Max is not { } max || value <= max);
    }

    private (double Width, double Height) GetSize()
    {
        var settings = Track.GetSettings();
        return (settings.Width ?? 0, settings.Height ?? 0);
    }
}

/// <summary>The host hooks of the Image Capture API (https://w3c.github.io/mediacapture-image/, <see cref="BrowsingContextOptions.ImageCapture"/>).</summary>
public sealed class ImageCaptureOptions
{
    /// <summary>
    /// Gets or sets the photo capture of the platform (the photo mode of the cameras), used by <c>ImageCapture.takePhoto()</c>,
    /// <c>getPhotoCapabilities()</c> and <c>getPhotoSettings()</c>. A provider can be shared by several browsing contexts.
    /// The default is null: the photos are the frames of the tracks, at their size, without flash nor red-eye reduction.
    /// </summary>
    public ImageCaptureProvider? Provider { get; init; }
}

/// <summary>
/// The photo capture of the platform (https://w3c.github.io/mediacapture-image/#imagecaptureapi): the photo capabilities,
/// the photo settings and the photos of the sources of the video tracks (e.g. the photo mode of a camera, which takes
/// photos larger than its frames, with a flash). The methods are called on the thread of the event loop of the document.
/// </summary>
public abstract class ImageCaptureProvider
{
    /// <summary>
    /// Returns the photo capabilities of the source of a video track, or null when the source cannot take photos: the
    /// <c>ImageCapture</c> then uses the frames of the track.
    /// </summary>
    /// <param name="track">The live video track.</param>
    public abstract PhotoCapabilities? GetPhotoCapabilities(MediaStreamTrack track);

    /// <summary>Returns the current photo settings of the source of a track that has photo capabilities.</summary>
    /// <param name="track">The live video track.</param>
    public abstract PhotoSettings GetPhotoSettings(MediaStreamTrack track);

    /// <summary>
    /// Takes a photo with the source of a track that has photo capabilities. The settings are in the photo capabilities
    /// when the page got them (<c>getPhotoCapabilities()</c>). A failed task rejects the promise with an <c>UnknownError</c>.
    /// </summary>
    /// <param name="track">The live video track.</param>
    /// <param name="photoSettings">The settings of the photo (the members that are null are not set).</param>
    public abstract Task<ImageCapturePhoto> TakePhotoAsync(MediaStreamTrack track, PhotoSettings photoSettings);
}

/// <summary>A photo taken by an <see cref="ImageCaptureProvider"/>: the encoded image, given to the page as a <c>Blob</c>.</summary>
/// <param name="Data">The bytes of the encoded image.</param>
/// <param name="MimeType">The type of the image (e.g. <c>image/jpeg</c>).</param>
public sealed record ImageCapturePhoto(ReadOnlyMemory<byte> Data, string MimeType);
