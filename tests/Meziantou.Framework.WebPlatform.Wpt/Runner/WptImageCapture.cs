using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Media;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The platform image capture of the Image Capture tests (mediacapture-image/), driven by the runner's replacement of the
/// mock of Chromium (Runner/mock-imagecapture.js). The state of the mock (the capabilities and the current values of the
/// camera, in the format of the Mojo interface of Chromium: the modes are the numbers of its enumerations) is held here, as
/// JSON: the camera of <see cref="WptMediaCaptureBackend"/> takes its properties from it, the settings that the library
/// applies to the camera are recorded as the options of the mock, and the photos of the tracks are the ones of the mock.
/// </summary>
internal sealed class WptImageCapture : ImageCaptureProvider
{
    /// <summary>The values of MeteringMode of Chromium (none, manual, single-shot, continuous).</summary>
    private static readonly string[] MeteringModes = ["none", "manual", "single-shot", "continuous"];

    /// <summary>The values of FillLightMode of Chromium.</summary>
    private static readonly FillLightMode[] FillLightModes = [FillLightMode.Off, FillLightMode.Auto, FillLightMode.Flash];

    /// <summary>The ranges of the camera, in the state of the mock.</summary>
    private static readonly string[] Ranges = ["exposureCompensation", "exposureTime", "colorTemperature", "iso", "brightness", "contrast", "saturation", "sharpness", "focusDistance", "pan", "tilt", "zoom"];

    private JsonObject? _state;
    private JsonObject? _options;

    /// <summary>Whether a mock is installed (between initialize() and reset() of ImageCaptureTest).</summary>
    public bool IsActive => _state is not null;

    /// <summary>Installs the mock with its initial state (JSON), or removes it (null).</summary>
    public void Reset(string? state)
    {
        _state = state is null ? null : JsonNode.Parse(state)?.AsObject();
        _options = null;
    }

    /// <summary>The state of the mock, as JSON.</summary>
    public string GetState() => _state?.ToJsonString() ?? "null";

    /// <summary>Sets a member of the state of the mock (the tests change the capabilities of the camera before they use it).</summary>
    public void SetStateMember(string name, string? value)
    {
        if (_state is not null)
        {
            _state[name] = value is null ? null : JsonNode.Parse(value);
        }
    }

    /// <summary>The options of the last call to setPhotoOptions() of the Mojo interface, as JSON, or null.</summary>
    public string? GetOptions() => _options?.ToJsonString();

    /// <summary>The camera of the tests, with the properties of the state of the mock.</summary>
    public MediaCaptureDevice CreateCamera(MediaCaptureDevice camera)
    {
        var state = _state!;
        var capabilities = camera.Capabilities;
        var defaults = camera.DefaultSettings;
        return new MediaCaptureDevice
        {
            Id = camera.Id,
            Kind = camera.Kind,
            Label = camera.Label,
            GroupId = camera.GroupId,
            VideoModes = camera.VideoModes,
            Capabilities = new MediaTrackCapabilities
            {
                FacingMode = capabilities.FacingMode,
                ResizeMode = capabilities.ResizeMode,
                BackgroundBlur = capabilities.BackgroundBlur,
                BackgroundSegmentationMask = capabilities.BackgroundSegmentationMask,
                EyeGazeCorrection = capabilities.EyeGazeCorrection,
                FaceFraming = capabilities.FaceFraming,
                WhiteBalanceMode = GetModes(state, "supportedWhiteBalanceModes"),
                ExposureMode = GetModes(state, "supportedExposureModes"),
                FocusMode = GetModes(state, "supportedFocusModes"),
                ExposureCompensation = GetRange(state, "exposureCompensation"),
                ExposureTime = GetRange(state, "exposureTime"),
                ColorTemperature = GetRange(state, "colorTemperature"),
                Iso = GetRange(state, "iso"),
                Brightness = GetRange(state, "brightness"),
                Contrast = GetRange(state, "contrast"),
                Saturation = GetRange(state, "saturation"),
                Sharpness = GetRange(state, "sharpness"),
                FocusDistance = GetRange(state, "focusDistance"),
                Pan = GetRange(state, "pan"),
                Tilt = GetRange(state, "tilt"),
                Zoom = GetRange(state, "zoom"),
                Torch = GetBoolean(state, "supportsTorch") ? [false, true] : [false],
            },
            DefaultSettings = new MediaTrackSettings
            {
                Width = defaults.Width,
                Height = defaults.Height,
                FrameRate = defaults.FrameRate,
                FacingMode = defaults.FacingMode,
                ResizeMode = defaults.ResizeMode,
                BackgroundBlur = defaults.BackgroundBlur,
                BackgroundSegmentationMask = defaults.BackgroundSegmentationMask,
                EyeGazeCorrection = defaults.EyeGazeCorrection,
                FaceFraming = defaults.FaceFraming,
                WhiteBalanceMode = GetMode(state, "currentWhiteBalanceMode"),
                ExposureMode = GetMode(state, "currentExposureMode"),
                FocusMode = GetMode(state, "currentFocusMode"),
                PointsOfInterest = state["pointsOfInterest"] is JsonArray points ? [.. points.OfType<JsonObject>().Select(point => new Point2D { X = GetNumber(point, "x") ?? 0, Y = GetNumber(point, "y") ?? 0 })] : null,
                ExposureCompensation = GetCurrent(state, "exposureCompensation"),
                ExposureTime = GetCurrent(state, "exposureTime"),
                ColorTemperature = GetCurrent(state, "colorTemperature"),
                Iso = GetCurrent(state, "iso"),
                Brightness = GetCurrent(state, "brightness"),
                Contrast = GetCurrent(state, "contrast"),
                Saturation = GetCurrent(state, "saturation"),
                Sharpness = GetCurrent(state, "sharpness"),
                FocusDistance = GetCurrent(state, "focusDistance"),
                Pan = GetCurrent(state, "pan"),
                Tilt = GetCurrent(state, "tilt"),
                Zoom = GetCurrent(state, "zoom"),
                Torch = GetBoolean(state, "torch"),
            },
        };
    }

    /// <summary>The library applied settings to the camera: they are the options of setPhotoOptions(), which update the state of the mock.</summary>
    public void OnCameraSettingsChanged(MediaTrackSettings settings)
    {
        if (_state is not { } state)
            return;

        var options = new JsonObject();
        void SetMode(string name, string current, string? value)
        {
            if (value is not null && Array.IndexOf(MeteringModes, value) is var index and >= 0)
            {
                options["has" + char.ToUpperInvariant(name[0]) + name[1..]] = true;
                options[name] = index;
                state[current] = (double)index;
            }
        }

        SetMode("whiteBalanceMode", "currentWhiteBalanceMode", settings.WhiteBalanceMode);
        SetMode("exposureMode", "currentExposureMode", settings.ExposureMode);
        SetMode("focusMode", "currentFocusMode", settings.FocusMode);

        var points = new JsonArray([.. (settings.PointsOfInterest ?? []).Select(point => (JsonNode)new JsonObject { ["x"] = point.X, ["y"] = point.Y })]);
        options["pointsOfInterest"] = points;
        if (points.Count > 0)
        {
            state["pointsOfInterest"] = points.DeepClone();
        }

        var values = MediaTrackSettingsValues(settings);
        foreach (var name in Ranges)
        {
            if (values.GetValueOrDefault(name) is { } value)
            {
                options["has" + char.ToUpperInvariant(name[0]) + name[1..]] = true;
                options[name] = value;
                if (state[name] is JsonObject range)
                {
                    range["current"] = value;
                }
            }
        }

        if (settings.Torch is { } torch)
        {
            options["hasTorch"] = true;
            options["torch"] = torch;
            state["torch"] = torch;
        }

        _options = options;
    }

    private static Dictionary<string, double?> MediaTrackSettingsValues(MediaTrackSettings settings) => new(StringComparer.Ordinal)
    {
        ["exposureCompensation"] = settings.ExposureCompensation,
        ["exposureTime"] = settings.ExposureTime,
        ["colorTemperature"] = settings.ColorTemperature,
        ["iso"] = settings.Iso,
        ["brightness"] = settings.Brightness,
        ["contrast"] = settings.Contrast,
        ["saturation"] = settings.Saturation,
        ["sharpness"] = settings.Sharpness,
        ["focusDistance"] = settings.FocusDistance,
        ["pan"] = settings.Pan,
        ["tilt"] = settings.Tilt,
        ["zoom"] = settings.Zoom,
    };

    // The tracks of a MediaStreamTrackGenerator have no source in the browser process of Chromium: they have no photo capabilities
    public override PhotoCapabilities? GetPhotoCapabilities(MediaStreamTrack track)
    {
        if (_state is not { } state || track is MediaStreamTrackGenerator)
            return null;

        return new PhotoCapabilities
        {
            RedEyeReduction = GetNumber(state, "redEyeReduction") switch
            {
                0 => RedEyeReduction.Never,
                1 => RedEyeReduction.Always,
                _ => RedEyeReduction.Controllable,
            },
            ImageHeight = GetRange(state, "height"),
            ImageWidth = GetRange(state, "width"),
            FillLightMode = state["fillLightMode"] is JsonArray modes ? [.. modes.Select(mode => FillLightModes[Math.Clamp((int)(mode?.GetValue<double>() ?? 0), 0, FillLightModes.Length - 1)])] : [],
        };
    }

    public override PhotoSettings GetPhotoSettings(MediaStreamTrack track)
    {
        var state = _state!;
        return new PhotoSettings
        {
            ImageWidth = GetCurrent(state, "width"),
            ImageHeight = GetCurrent(state, "height"),
            RedEyeReduction = GetNumber(state, "redEyeReduction") is 1,
        };
    }

    // As Chromium, setPhotoOptions() then takePhoto() of the mock: a blob of 2 bytes of type image/cat
    public override Task<ImageCapturePhoto> TakePhotoAsync(MediaStreamTrack track, PhotoSettings photoSettings)
    {
        var options = new JsonObject { ["pointsOfInterest"] = new JsonArray() };
        if (photoSettings.ImageWidth is { } width)
        {
            options["hasWidth"] = true;
            options["width"] = width;
        }

        if (photoSettings.ImageHeight is { } height)
        {
            options["hasHeight"] = true;
            options["height"] = height;
        }

        if (photoSettings.RedEyeReduction is { } redEyeReduction)
        {
            options["hasRedEyeReduction"] = true;
            options["redEyeReduction"] = redEyeReduction;
        }

        if (photoSettings.FillLightMode is { } fillLightMode)
        {
            options["hasFillLightMode"] = true;
            options["fillLightMode"] = Array.IndexOf(FillLightModes, fillLightMode);
        }

        _options = options;
        return Task.FromResult(new ImageCapturePhoto(new byte[2], "image/cat"));
    }

    private static IReadOnlyList<string>? GetModes(JsonObject state, string name)
        => state[name] is JsonArray modes ? [.. modes.Select(mode => MeteringModes[Math.Clamp((int)(mode?.GetValue<double>() ?? 0), 0, MeteringModes.Length - 1)])] : null;

    private static string? GetMode(JsonObject state, string name) => GetNumber(state, name) is { } mode ? MeteringModes[Math.Clamp((int)mode, 0, MeteringModes.Length - 1)] : null;

    // A range without bounds ({} when the permission of the pan, the tilt and the zoom is denied in the mock of Chromium) is not supported
    private static MediaSettingsRange? GetRange(JsonObject state, string name)
        => state[name] is JsonObject range && GetNumber(range, "min") is { } min && GetNumber(range, "max") is { } max ? new MediaSettingsRange { Min = min, Max = max, Step = GetNumber(range, "step") } : null;

    private static double? GetCurrent(JsonObject state, string name) => state[name] is JsonObject range ? GetNumber(range, "current") : null;

    private static double? GetNumber(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<double>(out var number) ? number : null;

    private static bool GetBoolean(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<bool>(out var boolean) && boolean;
}
