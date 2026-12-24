---
title: Permissions and devices
description: Answer the permission prompts, and decide what the clipboard, sharing, vibration, geolocation, camera and microphone, encrypted media, notifications, push messages, badging, battery, wake lock, keyboard lock, keyboard layout, media session, screens, screen orientation, virtual keyboard, viewport segments, compute pressure, idle detection, device posture, gamepads, USB devices, Bluetooth devices, serial ports, HID devices, MIDI ports, presentation displays, contacts, NFC, Web Authentication, network information, device memory, CPU performance, Global Privacy Control, sensor and protocol handler APIs do in your pages.
---

Some web APIs depend on the device or on the user: a browser asks the user for a permission, shows a share sheet, reads the GPS, or displays a notification. A browsing context has no user nor device, so these APIs call the callbacks of [BrowsingContextOptions](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions). Each callback has a default that works without a host, so the pages run as in a browser whose user declines everything. Set a callback to simulate the device in a test, or to connect the API to your application.

| Option | API | Without the option |
| --- | --- | --- |
| [Permissions](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Permissions), [RequestPermission](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.RequestPermission) | `navigator.permissions.query()` and the permission prompts | Every permission is `prompt`, and the prompts are denied |
| [Clipboard](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Clipboard), [ClipboardPermission](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ClipboardPermission) | `navigator.clipboard`, copy, cut and paste | An in-memory clipboard, and every page may use it |
| [Share](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Share) | `navigator.share()` | There is no share target: the promise is rejected with an `AbortError` |
| [Vibrate](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Vibrate) | `navigator.vibrate()` | Nothing vibrates |
| [Geolocation](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Geolocation) | `navigator.geolocation` | The position is unavailable |
| [MediaCapture](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaCapture) | `navigator.mediaDevices.getUserMedia()`, `enumerateDevices()`, `getDisplayMedia()`, `selectAudioOutput()`, `setSinkId()` | There is no camera, microphone, speaker nor screen: `getUserMedia()` fails with a `NotFoundError` |
| [ImageCapture](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ImageCapture) | `ImageCapture.takePhoto()`, `getPhotoCapabilities()`, `getPhotoSettings()` | The photos are the frames of the tracks, at their size, without flash nor red-eye reduction |
| [MediaKeysStorage](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaKeysStorage) | The `persistent-license` sessions of `navigator.requestMediaKeySystemAccess()` (Clear Key) | The sessions are stored in memory, for the browsing contexts of the group |
| [ShowNotification](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ShowNotification), [CloseNotification](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.CloseNotification) | `new Notification()`, `registration.showNotification()` | The notifications are displayed nowhere |
| [Push](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Push) | `registration.pushManager` (Push API) | There is no push service: `subscribe()` is rejected with an `AbortError` |
| [Badging](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Badging) | `navigator.setAppBadge()`, `navigator.clearAppBadge()` | The badge is shown nowhere |
| [BatteryStatus](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.BatteryStatus) | `navigator.getBattery()` | A fully charged battery that is plugged in |
| [WakeLock](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.WakeLock) | `navigator.wakeLock.request()` | Nothing is kept on, but the page gets its locks once the permission is granted |
| [KeyboardLock](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.KeyboardLock) | `navigator.keyboard.lock()`, `navigator.keyboard.unlock()` | No key is captured |
| [NetworkInformation](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.NetworkInformation) | `navigator.connection` | An unknown connection as fast as a 4G network |
| [ClientHints](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ClientHints) | `navigator.deviceMemory`, `navigator.connection.saveData` and the `Save-Data` header | 8 GiB of memory, and no data saving |
| [GlobalPrivacyControl](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.GlobalPrivacyControl) | `navigator.globalPrivacyControl` and the `Sec-GPC` header | The user expresses no preference |
| [ScreenOrientation](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ScreenOrientation) | `screen.orientation` | A desktop screen, which cannot be locked |
| [VirtualKeyboard](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.VirtualKeyboard) | `navigator.virtualKeyboard`, the `keyboard-inset-*` environment variables | There is no on-screen keyboard |
| [ViewportSegments](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ViewportSegments) | `window.viewport.segments`, the `*-viewport-segments` media features | The viewport has a single segment |
| [ComputePressure](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ComputePressure) | `PressureObserver` | The `cpu` source is supported, but reports no state |
| [IdleDetection](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.IdleDetection) | `IdleDetector` | The user is active and the screen is unlocked |
| [DevicePosture](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.DevicePosture) | `navigator.devicePosture`, the `device-posture` media feature | The posture is `continuous` |
| [Gamepads](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Gamepads) | `navigator.getGamepads()`, the `gamepadconnected` and `gamepaddisconnected` events | No gamepad is connected |
| [Usb](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Usb) | `navigator.usb` (WebUSB), in the pages and the workers | No USB device is connected |
| [Bluetooth](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Bluetooth) | `navigator.bluetooth` (Web Bluetooth) | There is no Bluetooth adapter |
| [Screens](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Screens) | `window.screen`, `window.getScreenDetails()` and the fullscreen requests on a screen (Window Management) | The device has one screen, the size of the viewport |
| [Serial](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Serial) | `navigator.serial` (Web Serial), in the pages and the dedicated workers | There is no serial port |
| [Hid](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Hid) | `navigator.hid` (WebHID), in the pages and the workers | No HID device is connected |
| [Midi](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Midi) | `navigator.requestMIDIAccess()` (Web MIDI) | There is no MIDI port |
| [Presentation](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Presentation) | `navigator.presentation` and `PresentationRequest` (Presentation API) | There is no presentation display |
| [Speech](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Speech) | `speechSynthesis` and `SpeechRecognition` (Web Speech API) | There is no voice: the utterances are silent and end at once, and the recognition fails with a `service-not-allowed` error |
| [Contacts](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Contacts) | `navigator.contacts` (Contact Picker) | No contact property is supported |
| [Nfc](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Nfc) | `NDEFReader` (Web NFC) | There is no NFC adapter: `scan()`, `write()` and `makeReadOnly()` fail with a `NotSupportedError` |
| [WebAuthentication](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.WebAuthentication) | `navigator.credentials.create()`, `navigator.credentials.get()` and `PublicKeyCredential` (passkeys and security keys) | There is no authenticator: the ceremonies fail with a `NotAllowedError` |
| [KeyboardMap](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.KeyboardMap) | `navigator.keyboard.getLayoutMap()` | A US QWERTY keyboard |
| [MediaSession](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaSession) | `navigator.mediaSession` | The media session is shown nowhere |
| [Sensors](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Sensors) | `Accelerometer`, `Gyroscope`, `AmbientLightSensor` and the other sensors, the `deviceorientation` and `devicemotion` events | The device has no sensor: the sensors fail to start, and the events report null values |
| [ProtocolHandlers](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ProtocolHandlers) | `navigator.registerProtocolHandler()`, `navigator.unregisterProtocolHandler()` | The handlers are not registered |

To remove an API completely, so that the pages see it as unsupported, disable it with [Features](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Features): for instance `new WebPlatformFeatures { GeolocationEnabled = false }` removes `navigator.geolocation`. See [WebPlatformFeatures](cref:Meziantou.Framework.WebPlatform.Dom.WebPlatformFeatures) for the list of features.

## Permissions

A [PermissionStore](cref:Meziantou.Framework.WebPlatform.Dom.PermissionStore) holds the permissions the user gave to the origins: `navigator.permissions.query()` reads it, and so do the APIs that need a permission (`geolocation`, `notifications`, `screen-wake-lock`). Grant or deny a permission in advance with [SetState](cref:Meziantou.Framework.WebPlatform.Dom.PermissionStore.SetState), for every origin or for one top-level origin.

When a page asks for a permission whose state is `prompt`, [RequestPermission](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.RequestPermission) plays the role of the permission prompt: it gets the name of the permission and returns [PermissionState.Granted](cref:Meziantou.Framework.WebPlatform.Dom.PermissionState.Granted) or [PermissionState.Denied](cref:Meziantou.Framework.WebPlatform.Dom.PermissionState.Denied). The answer is stored in the permission store, so the user is asked once per origin. Without the callback, the request is denied and nothing is stored, as when the user dismisses the prompt.

The insecure contexts (`http:` pages) and the frames that their permissions policy does not allow get `denied`, whatever the store says.

## Share

`navigator.share()` calls [Share](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Share) with the data the page shares, once the library has checked it: the page needs a user activation (a click), and the URL is resolved against the URL of the document. Return true when the data is shared, and false when the user cancels:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Share;format=md-fenced-code-block;dedent=true -->
```csharp
var shared = new List<string>();
var options = new BrowsingContextOptions
{
    // Plays the role of the share sheet of the operating system: true when the data is shared, false when the
    // user cancels (the promise of navigator.share() is rejected with an AbortError)
    Share = (callbackContext, request) =>
    {
        shared.Add($"{request.Title}|{request.Text}|{request.Url}|{request.Files.Count}");
        return ValueTask.FromResult(true);
    },
};
```
<!-- endref -->

The callback can be asynchronous: the promise of the page settles when the returned task completes.

## Vibration

`navigator.vibrate()` calls [Vibrate](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Vibrate) with the pattern of the page: the durations alternate between the vibrations and the pauses. An empty pattern stops the vibration, which also happens when the page becomes hidden. A page that the user has never activated cannot vibrate:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Vibrate;format=md-fenced-code-block;dedent=true -->
```csharp
var patterns = new List<string>();
var options = new BrowsingContextOptions
{
    // The durations alternate between the vibrations and the pauses; an empty pattern cancels the vibration
    Vibrate = (callbackContext, pattern) => patterns.Add(string.Join(',', pattern.Select(duration => duration.TotalMilliseconds))),
};
```
<!-- endref -->

## Geolocation

`navigator.geolocation` reads the position of a [GeolocationProvider](cref:Meziantou.Framework.WebPlatform.Dom.GeolocationProvider). Set its [Position](cref:Meziantou.Framework.WebPlatform.Dom.GeolocationProvider.Position) to simulate a location, and grant the `geolocation` permission:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Geolocation;format=md-fenced-code-block;dedent=true -->
```csharp
var geolocation = new GeolocationProvider
{
    // The position of the device; null when it is unavailable
    Position = new GeolocationReading(latitude: 48.8584, longitude: 2.2945, accuracy: 10) { Altitude = 35 },
};

var permissions = new PermissionStore();
permissions.SetState("geolocation", PermissionState.Granted);

var options = new BrowsingContextOptions
{
    Geolocation = geolocation,
    Permissions = permissions,
};
```
<!-- endref -->

Changing `Position` updates the pages that watch the position (`watchPosition()`); set it to null to make the position unavailable. To read the position from another source, such as the operating system, derive from `GeolocationProvider`, override [GetPositionAsync](cref:Meziantou.Framework.WebPlatform.Dom.GeolocationProvider.GetPositionAsync), and call [OnPositionChanged](cref:Meziantou.Framework.WebPlatform.Dom.GeolocationProvider.OnPositionChanged) when the device moves. The library handles the `timeout` and `maximumAge` options of the pages: the cancellation token passed to `GetPositionAsync` is canceled when the timeout elapses. Once it elapsed, the page gets a `TIMEOUT` error, even when the provider fails because of the canceled token, or before it started. Other failures of the provider are reported as `POSITION_UNAVAILABLE`.

## Camera, microphone and screen capture

`navigator.mediaDevices` (Media Capture and Streams) captures the devices of a [MediaCaptureBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureBackend). The backend lists the devices and produces their media; the library implements the rest: the `camera` and `microphone` permissions and permissions policies, the identifiers of the devices (different for each origin), the constraints (`getUserMedia({ video: { width: 320 } })`, `applyConstraints()`), the tracks and the streams. Plug a backend and answer the permission prompt:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MediaCapture;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new BrowsingContextOptions
{
    MediaCapture = new SolidColorCamera(),

    // Plays the role of the permission prompt: the user allows the camera
    RequestPermission = (callbackContext, name) => name == "camera" ? PermissionState.Granted : PermissionState.Denied,
};
```
<!-- endref -->

A backend describes each device with a [MediaCaptureDevice](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureDevice): its kind, its label, its capabilities (the values of its constrainable properties, such as `facingMode` or `echoCancellation`), its default settings, and for a camera or a screen, its native video modes. The library selects the settings that satisfy the constraints of the page best (the SelectSettings algorithm), offering the smaller sizes and frame rates that can be cropped and scaled down from a native mode, then calls [StartCapture](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureBackend.StartCapture). The [MediaCaptureSource](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureSource) it returns produces the frames ([GetVideoFrame](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureSource.GetVideoFrame)) and the audio samples ([ReadAudio](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureSource.ReadAudio)) when a sink needs them: a `video` element whose `srcObject` is the stream, `ImageCapture.grabFrame()`, a Web Audio graph. A frame of another size is scaled to the size of the settings.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MediaCaptureBackend;format=md-fenced-code-block;dedent=true -->
```csharp
// A camera whose frames are filled with a color, for the tests of a page that uses getUserMedia()
private sealed class SolidColorCamera : MediaCaptureBackend
{
    private static readonly MediaCaptureDevice Camera = new()
    {
        Id = "camera-1",
        Kind = MediaDeviceKind.VideoInput,
        Label = "Test camera",
        Capabilities = new MediaTrackCapabilities { FacingMode = ["user"] },
        DefaultSettings = new MediaTrackSettings { Width = 640, Height = 480, FacingMode = "user" },

        // The native modes; smaller sizes and frame rates are cropped and scaled down from them
        VideoModes = [new MediaCaptureVideoMode(640, 480, 30), new MediaCaptureVideoMode(1280, 720, 30)],
    };

    public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [Camera];

    public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => new Source(request);

    private sealed class Source(MediaCaptureRequest request) : MediaCaptureSource(request)
    {
        public override MediaVideoFrame? GetVideoFrame(TimeSpan timestamp)
        {
            var width = (int)Settings.Width!.Value;
            var height = (int)Settings.Height!.Value;
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 1] = 128; // green
                pixels[i + 3] = 255;
            }

            return new MediaVideoFrame(width, height, pixels);
        }
    }
}
```
<!-- endref -->

- The first device of each kind is the default device. Until a page captured a device of a kind, `enumerateDevices()` lists at most one device of the kind, without its identifier and its label.
- Override [SelectDisplaySurface](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureBackend.SelectDisplaySurface) to support `getDisplayMedia()`: it plays the role of the picker of the browser, and returns the device of the screen, the window or the tab to capture (and its audio), or null when the user cancels. The page needs a user activation. A screen capture is not a camera nor a microphone: `getUserMedia()` still asks for the `camera` and `microphone` permissions, and `enumerateDevices()` does not list their identifiers and labels.
- Call [NotifyDevicesChanged](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureBackend.NotifyDevicesChanged) when a device is plugged in or removed: the pages that can see the change get a `devicechange` event. A source calls `SetMuted` while it cannot produce media, and `End` when its device is removed: its tracks fire `mute`, `unmute` and `ended`. A source that is already muted or ended when `StartCapture` returns gives muted or ended tracks.
- The clones of a track share its device, and each one gets the media at its own settings. When the tracks have different sizes or frame rates, the device runs in the smallest native mode that covers all of them (the source gets the new settings in `OnSettingsChanged`). `applyConstraints()` on a track only selects settings that a native mode can give together with the other live tracks of the device: constraints that only another mode satisfies reject the call with an `OverconstrainedError`, and neither the track nor the device change.
- The capture stops when the last track of a device stops, or when the document is unloaded: the source is disposed.
- Changing the `camera` or `microphone` permission of an origin to `Denied` or `Prompt` with [SetState](cref:Meziantou.Framework.WebPlatform.Dom.PermissionStore.SetState) revokes it: in a task, the live tracks of the cameras or the microphones that the documents of the origin captured end and fire `ended`, and the device stops. The tracks of a screen capture do not end.
- The library does not track the cursor over a captured surface: the `capturedmousechange` event of `CaptureController` (Captured Mouse Events) is never fired.
- The `capture` attribute of a file input (`<input type=file accept="image/*" capture=user>`) only asks for a camera: the files of the input come from [ShowFilePicker](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ShowFilePicker), which can read [Capture](cref:Meziantou.Framework.WebPlatform.Dom.HtmlInputElement.Capture) to take a photo.

The streams also come from the page itself: `canvas.captureStream()` captures a canvas when it changes, at most `frameRate` times per second when the page gives a frame rate (only on `requestFrame()` for a rate of 0). Once the canvas is not origin-clean (a cross-origin image was drawn on it), its tracks are muted and get no frame, until `reset()` or a new size clears the bitmap: the tracks are unmuted and capture the canvas again. `video.captureStream()` captures the frames of a media element, and `AudioContext.createMediaStreamDestination()` captures a Web Audio graph, with the channel count of the node. `createMediaStreamSource()` and `createMediaStreamTrackSource()` play the audio of a track in a Web Audio graph. The media elements play a stream assigned to `srcObject` as a live timeline that cannot be seeked, once a [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend) enables their processing model (see [Audio and video](12-AudioAndVideo.md)). `MediaRecorder` records the streams with the codecs of a codec backend (see [Audio and video codecs](10-AudioAndVideoCodecs.md#record-a-stream)). `createMediaElementSource()` and the audio tracks of `captureStream()` play the audio of a media element: the audio of the stream it plays, or the decoded audio of its resource when the media backend gives it (`MetadataMediaBackend` decodes nothing, so they are silent; see [Audio and video](12-AudioAndVideo.md)).

### Photos and camera controls

`ImageCapture` (Image Capture) grabs the frames of a video track and takes photos. Without a provider, a photo is the current frame of the track, encoded as PNG at the size of the track. A camera with a photo mode (photos larger than its frames, a flash, red-eye reduction) is an [ImageCaptureProvider](cref:Meziantou.Framework.WebPlatform.Dom.ImageCaptureProvider), set in [ImageCapture](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ImageCapture):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ImageCapture;format=md-fenced-code-block;dedent=true -->
```csharp
var camera = new PhotoCamera();
var options = new BrowsingContextOptions
{
    MediaCapture = new SolidColorCamera(),
    ImageCapture = new ImageCaptureOptions { Provider = camera },
    Permissions = GrantedPermissions("camera"),
};
```
<!-- endref -->

The provider returns the photo capabilities of the source of a track, or null when it cannot take photos (the `ImageCapture` then uses the frames of the track), its current photo settings, and the photos:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ImageCaptureProvider;format=md-fenced-code-block;dedent=true -->
```csharp
// The photo mode of a camera: photos larger than its frames, with a flash
private sealed class PhotoCamera : ImageCaptureProvider
{
    public PhotoSettings? LastSettings { get; private set; }

    public override PhotoCapabilities? GetPhotoCapabilities(MediaStreamTrack track) => new()
    {
        RedEyeReduction = RedEyeReduction.Controllable,
        ImageWidth = new MediaSettingsRange { Min = 640, Max = 4000, Step = 1 },
        ImageHeight = new MediaSettingsRange { Min = 480, Max = 3000, Step = 1 },
        FillLightMode = [FillLightMode.Auto, FillLightMode.Flash],
    };

    public override PhotoSettings GetPhotoSettings(MediaStreamTrack track) => new() { ImageWidth = 4000, ImageHeight = 3000, RedEyeReduction = false, FillLightMode = FillLightMode.Auto };

    public override Task<ImageCapturePhoto> TakePhotoAsync(MediaStreamTrack track, PhotoSettings photoSettings)
    {
        LastSettings = photoSettings;
        return Task.FromResult(new ImageCapturePhoto(new byte[] { 0xFF, 0xD8, 0xFF }, "image/jpeg"));
    }
}
```
<!-- endref -->

- As in the browsers, `takePhoto()` is rejected with a `NotSupportedError` when its settings are outside the photo capabilities that `getPhotoCapabilities()` returned to the page (a size out of range, a flash mode that is not listed, a red-eye reduction that cannot be chosen). A photo task that fails rejects the promise with an `UnknownError`.
- The other controls of a camera are constrainable properties of its tracks: `whiteBalanceMode`, `exposureMode`, `focusMode`, `pointsOfInterest`, `exposureCompensation`, `exposureTime`, `colorTemperature`, `iso`, `brightness`, `contrast`, `saturation`, `sharpness`, `focusDistance`, `pan`, `tilt`, `zoom` and `torch`. Declare them in the capabilities and the default settings of the [MediaCaptureDevice](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureDevice): `applyConstraints()` selects their values, and the source gets them in `OnSettingsChanged`. As in the browsers, a value between two steps of a range is accepted.
- The `pan`, `tilt` and `zoom` of a camera are only exposed to the tracks created while the page has the permission to control them (the descriptor `{ name: "camera", panTiltZoom: true }`): grant [CameraPanTiltZoom](cref:Meziantou.Framework.WebPlatform.Dom.PermissionStore.CameraPanTiltZoom) in the [PermissionStore](cref:Meziantou.Framework.WebPlatform.Dom.PermissionStore). The other tracks do not have them in their capabilities and their settings, and a required constraint on them is rejected with an `OverconstrainedError`.

### Audio output devices

A page plays its audio on another device with `audio.setSinkId(deviceId)` (and `AudioContext.setSinkId()`). It can use the speakers of a microphone it captured (the `audiooutput` devices of the same group, which `enumerateDevices()` lists once the microphone was captured), or a device the user chose with `navigator.mediaDevices.selectAudioOutput()`. List the speakers of the machine with the devices of the backend, and override [SelectAudioOutput](cref:Meziantou.Framework.WebPlatform.Media.MediaCaptureBackend.SelectAudioOutput) to play the role of the prompt of the browser:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_AudioOutputBackend;format=md-fenced-code-block;dedent=true -->
```csharp
// The speakers and the headphones of the machine: the user picks the headphones in the prompt of selectAudioOutput()
private sealed class Speakers : MediaCaptureBackend
{
    public override IReadOnlyList<MediaCaptureDevice> GetDevices() =>
    [
        new MediaCaptureDevice { Id = "speakers", Kind = MediaDeviceKind.AudioOutput, Label = "Speakers" },
        new MediaCaptureDevice { Id = "headphones", Kind = MediaDeviceKind.AudioOutput, Label = "Headphones" },
    ];

    public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => throw new NotSupportedException();

    public override MediaCaptureDevice? SelectAudioOutput(AudioOutputRequest request)
        => request.Devices.FirstOrDefault(device => device.Label == "Headphones");
}
```
<!-- endref -->

`selectAudioOutput()` needs a user activation, and is rejected with a `NotAllowedError` when the user cancels (the default of `SelectAudioOutput`), when the `speaker-selection` permission is denied, or in a frame that the `speaker-selection` permissions policy does not allow. The chosen device is then listed by `enumerateDevices()`, and `setSinkId()` accepts it. The library does not play the audio of the media elements, so the device only changes `sinkId`.

### Processing the frames of a track

The pages process the media of the tracks with the insertable streams (MediaStreamTrack Insertable Media Processing using Streams). They need no callback of the host:

- `new MediaStreamTrackProcessor({ track })` reads a track as a `ReadableStream` of `VideoFrame` objects (or of `AudioData` objects for an audio track). The frames that arrive while no read is pending are kept in a buffer of `maxBufferSize` frames (1 by default, 64 at most): a new frame closes and discards the oldest one, which `discardedFrames` counts. The stream is closed when the track ends.
- `new VideoTrackGenerator()` creates a video track from the frames written to its `writable` stream: each frame is delivered to the sinks of the track and of its clones, then closed. A frame written while `muted` is true is discarded. Stopping the track and all its clones closes the stream, and closing or aborting the stream ends the tracks.
- The tracks of a camera, a canvas or a media element are read at the frame rate of the track (30 frames per second when it has none, 60 at most) on the clock of the event loop, and the audio by blocks of 10 ms. The frames of a `VideoTrackGenerator` are read as they are written.
- A track can be transferred to a dedicated worker, or from a dedicated worker to its window: `worker.postMessage(track, [track])` ends the track, and the worker gets a track of the same source. The source keeps running on the thread where it was created, and the received track gets its frames (the last frame replaces a frame that the receiver did not handle yet) and its state; the source stops when the received track stops or when the worker is terminated. A `MediaStreamTrackHandle` transfers a reference to a track that stays live. The tracks and the handles cannot leave their agent cluster: a cross-site frame, a shared worker or a service worker gets a `messageerror` event.
- `MediaStreamTrackProcessor` and `VideoTrackGenerator` are exposed in the windows too, and the legacy API of Chromium is available: `new MediaStreamTrackGenerator({ kind })` is a track (audio or video) with a `writable` stream, and `new MediaStreamTrackProcessor(track)` takes the track itself.

`video.requestVideoFrameCallback()` runs a callback when the element presents a new frame: in the next rendering update, before the animation frame callbacks and with the same time. A frame is new when the element shows a frame of another media resource, or the frame at another position of the media timeline; the metadata gives the size of the frame, its position (`mediaTime`) and the number of frames presented by the element. The frames are the ones the [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend) gives, or the frames of the `srcObject` stream. The frames of a camera or a screen have a `captureTime`, and the ones of a track received from a peer connection a `receiveTime` and an `rtpTimestamp` (90 kHz, with the same origin as `receiver.getSynchronizationSources()`).

## Notifications

Once the `notifications` permission is granted, [ShowNotification](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.ShowNotification) displays the notifications the page creates. Keep the [Notification](cref:Meziantou.Framework.WebPlatform.Dom.Notification) to report what the user does: [Click](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Click) when the user activates it, and [Dismiss](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Dismiss) when the user closes it. [CloseNotification](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.CloseNotification) removes a notification that the page closed, or that a new notification with the same tag replaced:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Notifications;format=md-fenced-code-block;dedent=true -->
```csharp
var notifications = new List<Notification>();
var permissions = new PermissionStore();
permissions.SetState("notifications", PermissionState.Granted);
var options = new BrowsingContextOptions
{
    Permissions = permissions,

    // Display the notification; call notification.Click() or notification.Dismiss() when the user interacts with it
    ShowNotification = (callbackContext, notification) => notifications.Add(notification),
    CloseNotification = (callbackContext, notification) => notifications.Remove(notification),
};
```
<!-- endref -->

Without `ShowNotification`, the notifications are displayed nowhere, but the page sees them as shown. The frames that are not same origin with the page cannot show notifications, as in the browsers.

### Persistent notifications

A service worker registration shows persistent notifications with `registration.showNotification()`, from a page or from the service worker, and lists them with `registration.getNotifications()`. They belong to the registration, not to the page: they stay when the page is reloaded or closed, and they are closed when the registration is unregistered. `ShowNotification` and `CloseNotification` display and remove them as the other notifications; [IsPersistent](cref:Meziantou.Framework.WebPlatform.Dom.Notification.IsPersistent) tells them apart. Only a persistent notification has [Actions](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Actions), the buttons of the notification (at most two, `Notification.maxActions`).

What the user does goes to the active service worker of the registration, which is started if needed: [Click()](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Click) fires the `notificationclick` event, [Click(action)](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Click(System.String)) fires it with the name of the action button, and [Dismiss](cref:Meziantou.Framework.WebPlatform.Dom.Notification.Dismiss) fires the `notificationclose` event:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/ServiceWorkerTests.cs;region=WebPlatform_PersistentNotifications;format=md-fenced-code-block;dedent=true -->
```csharp
var permissions = new PermissionStore();
permissions.SetState("notifications", PermissionState.Granted);
var shown = new List<Notification>();
var options = new BrowsingContextOptions
{
    Permissions = permissions,

    // A persistent notification (registration.showNotification()) has actions: clicking the notification or one
    // of its actions fires the notificationclick event in the service worker, dismissing it the notificationclose event
    ShowNotification = (callbackContext, notification) =>
    {
        lock (shown)
        {
            shown.Add(notification);
        }
    },
};
```
<!-- endref -->

The callbacks of a persistent notification run on the thread of the page or of the service worker that shows or closes it: synchronize the list of the notifications that you display. As in the browsers, closing a notification from a script (`notification.close()`) fires no `notificationclose` event, and a service worker registered by a third-party frame cannot show notifications. The library does not fetch the icon, the image and the badge of the notifications: fetch them if you display them.

## Push messages

A page subscribes to push messages with `registration.pushManager.subscribe()`, and its service worker receives them with the `push` event. The library contacts no push service: your application is the service. [PushOptions.Subscribe](cref:Meziantou.Framework.WebPlatform.Dom.PushOptions.Subscribe) creates a subscription and returns its endpoint, the URL that the page gives to its server, and [Deliver](cref:Meziantou.Framework.WebPlatform.Dom.PushSubscriptionRequest.Deliver) sends a message to the service worker, which is started if needed:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/ServiceWorkerTests.cs;region=WebPlatform_Push;format=md-fenced-code-block;dedent=true -->
```csharp
var permissions = new PermissionStore();
permissions.SetState("notifications", PermissionState.Granted);
var subscriptions = new List<PushSubscriptionRequest>();
var options = new BrowsingContextOptions
{
    Permissions = permissions,
    Push = new PushOptions
    {
        // registration.pushManager.subscribe(): returns the URL where the application server sends the messages
        Subscribe = (callbackContext, subscription) =>
        {
            lock (subscriptions)
            {
                subscriptions.Add(subscription);
                return Task.FromResult("https://push.example.com/" + subscriptions.Count);
            }
        },

        // subscription.unsubscribe(), or the service worker registration is unregistered
        Unsubscribe = subscription =>
        {
            lock (subscriptions)
            {
                subscriptions.Remove(subscription);
            }
        },
    },
};

// Fires a push event in the service worker
void SendPushMessage(string json)
{
    lock (subscriptions)
    {
        foreach (var subscription in subscriptions)
        {
            subscription.Deliver(System.Text.Encoding.UTF8.GetBytes(json));
        }
    }
}
```
<!-- endref -->

The page needs the `notifications` permission, and a frame that is not same origin with the page cannot subscribe, as in the browsers. `subscribe()` fails with an `InvalidCharacterError` or an `InvalidAccessError` when the application server key is not a public key of the P-256 curve.

`Deliver` takes the content of the message in clear. The messages that an application server encrypts for the subscription cannot be delivered: the page reads a public key (`getKey('p256dh')`) whose private key is not available.

`Deliver` returns `false` once the subscription is no longer active, because the page called `unsubscribe()` or the service worker registration was unregistered. The subscriptions never expire, so the `pushsubscriptionchange` event is never fired.

## Badging

`navigator.setAppBadge()` and `navigator.clearAppBadge()` call [SetBadge](cref:Meziantou.Framework.WebPlatform.Dom.BadgingOptions.SetBadge) with the badge to show on the icon of the application: a number, a flag (`setAppBadge()` without argument), or nothing (`clearAppBadge()`, or the number 0). The pages and their workers can set it, but not the frames that are not same origin with the page:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Badging;format=md-fenced-code-block;dedent=true -->
```csharp
var badges = new List<string>();
var options = new BrowsingContextOptions
{
    Badging = new BadgingOptions
    {
        // Shows the badge on the icon of the application: a number, a flag (setAppBadge() without argument), or nothing
        SetBadge = (callbackContext, badge) => badges.Add(badge.Kind switch
        {
            AppBadgeKind.Count => badge.Count.ToString(CultureInfo.InvariantCulture),
            AppBadgeKind.Flag => "flag",
            _ => "nothing",
        }),
    },
};
```
<!-- endref -->

Set [RequiresNotificationsPermission](cref:Meziantou.Framework.WebPlatform.Dom.BadgingOptions.RequiresNotificationsPermission) to require the `notifications` permission, as Safari does.

## Battery

`navigator.getBattery()` reads the state of a [BatteryStatusProvider](cref:Meziantou.Framework.WebPlatform.Dom.BatteryStatusProvider). Set its [Status](cref:Meziantou.Framework.WebPlatform.Dom.BatteryStatusProvider.Status) to simulate a battery:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_BatteryStatus;format=md-fenced-code-block;dedent=true -->
```csharp
var battery = new BatteryStatusProvider
{
    // The battery of the device: setting the status updates the BatteryManager objects, which fire their change events
    Status = new BatteryStatus { Charging = false, Level = 0.5, ChargingTime = null, DischargingTime = TimeSpan.FromHours(2) },
};

var options = new BrowsingContextOptions
{
    BatteryStatus = new BatteryStatusOptions { Provider = battery },
};
```
<!-- endref -->

Changing `Status` updates the `BatteryManager` of the pages, which fire their `chargingchange`, `chargingtimechange`, `dischargingtimechange` and `levelchange` events. A hidden page gets the events when it becomes visible. The pages see the level rounded to two decimals, as in the browsers. To read the battery of the operating system, derive from `BatteryStatusProvider`, override [GetStatus](cref:Meziantou.Framework.WebPlatform.Dom.BatteryStatusProvider.GetStatus), and call [OnStatusChanged](cref:Meziantou.Framework.WebPlatform.Dom.BatteryStatusProvider.OnStatusChanged) when it changes. The frames that their permissions policy does not allow (`battery`) get a `NotAllowedError`.

## Screen wake lock

`navigator.wakeLock.request()` keeps the screen on while the page is visible. It fails with an `InvalidStateError` when the page is hidden or not fully active, and with an `AbortError` when the page is unloaded before it gets its lock. Once the `screen-wake-lock` permission is granted, [Acquire](cref:Meziantou.Framework.WebPlatform.Dom.WakeLockOptions.Acquire) is called when the page gets its first lock, and [Release](cref:Meziantou.Framework.WebPlatform.Dom.WakeLockOptions.Release) when its last lock is released:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_WakeLock;format=md-fenced-code-block;dedent=true -->
```csharp
var screenOn = false;
var permissions = new PermissionStore();
permissions.SetState("screen-wake-lock", PermissionState.Granted);

var options = new BrowsingContextOptions
{
    Permissions = permissions,
    WakeLock = new WakeLockOptions
    {
        // Called when a document gets its first lock, and when its last lock is released
        Acquire = (callbackContext, type) => screenOn = true,
        Release = (callbackContext, type) => screenOn = false,
    },
};
```
<!-- endref -->

The locks are released, and their `release` event is fired, when the page releases them, becomes hidden, or is unloaded. A hidden page cannot get a lock. Chromium grants the permission without asking the user: to do the same, grant it in the permission store or answer `granted` in `RequestPermission`.

## Keyboard lock

`navigator.keyboard.lock()` asks to capture the keys that the system or the browser handle, such as `Alt+Tab` or `Escape`, while the page is fullscreen. [Lock](cref:Meziantou.Framework.WebPlatform.Dom.KeyboardLockOptions.Lock) gets the `code` values of the keys (an empty list captures all the keys), and [Unlock](cref:Meziantou.Framework.WebPlatform.Dom.KeyboardLockOptions.Unlock) is called by `navigator.keyboard.unlock()` and when the page is unloaded:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_KeyboardLock;format=md-fenced-code-block;dedent=true -->
```csharp
IReadOnlyList<string>? reservedKeys = null;
var options = new BrowsingContextOptions
{
    KeyboardLock = new KeyboardLockOptions
    {
        // The keys to capture while the document is fullscreen (empty: all the keys)
        Lock = (callbackContext, keyCodes) => reservedKeys = keyCodes,
        Unlock = callbackContext => reservedKeys = null,
    },
};
```
<!-- endref -->

Only the page of a tab can lock the keyboard, not its frames. As in Chromium, a page whose keyboard is locked is not kept in the back/forward cache.

## Network information

`navigator.connection` describes the network of the device: its type (`wifi`, `cellular`...), its effective type (`4g`, `3g`, `2g` or `slow-2g`), its bandwidth (`downlink`, in Mbit/s) and its round-trip time (`rtt`, in ms). Its values come from a [NetworkInformationProvider](cref:Meziantou.Framework.WebPlatform.Dom.NetworkInformationProvider). Set its [Status](cref:Meziantou.Framework.WebPlatform.Dom.NetworkInformationProvider.Status) to simulate a network:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_NetworkInformation;format=md-fenced-code-block;dedent=true -->
```csharp
var network = new NetworkInformationProvider
{
    // The connection of the device: setting the status updates the NetworkInformation objects, which fire their change event
    Status = new NetworkConnectionStatus
    {
        Type = ConnectionType.Wifi,
        EffectiveType = EffectiveConnectionType.Cellular3G,
        Downlink = 1.5,
        DownlinkMax = 54,
        RoundTripTime = TimeSpan.FromMilliseconds(320),
    },
};

var options = new BrowsingContextOptions
{
    NetworkInformation = new NetworkInformationOptions { Provider = network },
};
```
<!-- endref -->

Setting the status fires the `change` event in the pages and the workers that see a different value. As in Chromium, the pages see rounded values: the bandwidth is a multiple of 50 kbit/s and at most 10 Mbit/s, and the round-trip time is a multiple of 50 ms and at most 3 seconds. To read the network of the machine, derive from the provider, override [GetStatus](cref:Meziantou.Framework.WebPlatform.Dom.NetworkInformationProvider.GetStatus), and call [OnStatusChanged](cref:Meziantou.Framework.WebPlatform.Dom.NetworkInformationProvider.OnStatusChanged) when the network changes.

The provider also gives the values of the `RTT`, `Downlink` and `ECT` client hints that [ClientHintsOptions](cref:Meziantou.Framework.WebPlatform.Dom.ClientHintsOptions) does not set. Without provider, the connection has an unknown type, the performance of a 4G network (10 Mbit/s, 50 ms), and the network values of `ClientHintsOptions` when you set them.

`navigator.connection.saveData` is true when the user wants to reduce the data usage: [SaveData](cref:Meziantou.Framework.WebPlatform.Dom.ClientHintsOptions.SaveData) also sends the `Save-Data: on` header with the requests to the secure origins.

## Device memory

`navigator.deviceMemory` is the memory of the device in GiB, in the secure pages and workers. It reports [DeviceMemory](cref:Meziantou.Framework.WebPlatform.Dom.ClientHintsOptions.DeviceMemory), rounded down to a power of two between 0.25 and 8 to make the users harder to fingerprint. The library does not read the memory of the machine: without value, the pages see 8, but the `Sec-CH-Device-Memory` client hint is not sent.

## CPU performance

`navigator.cpuPerformance` is the performance tier of the CPU, in the secure pages: 1 for a single processor, 2 for up to 4 processors, 3 for up to 10, and 4 above. The library computes it from the number of processors of the machine ([Environment.ProcessorCount](https://learn.microsoft.com/dotnet/api/system.environment.processorcount)), like `navigator.hardwareConcurrency`, and does not adjust it for the model of the CPU.

## Global Privacy Control

`navigator.globalPrivacyControl` tells the pages that the user does not want their data sold or shared, and the requests then have the `Sec-GPC: 1` header. Set [Enabled](cref:Meziantou.Framework.WebPlatform.Dom.GlobalPrivacyControlOptions.Enabled) for a fixed preference, or [IsEnabled](cref:Meziantou.Framework.WebPlatform.Dom.GlobalPrivacyControlOptions.IsEnabled) for a setting the user can change, which is read at each request:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_GlobalPrivacyControl;format=md-fenced-code-block;dedent=true -->
```csharp
var enabled = true;
var options = new BrowsingContextOptions
{
    // The preference of the user, read at each request (the Sec-GPC header) and each read of navigator.globalPrivacyControl
    GlobalPrivacyControl = new GlobalPrivacyControlOptions { IsEnabled = _ => enabled },
};
```
<!-- endref -->

## Screens

`window.screen` and `window.getScreenDetails()` (Window Management) use the screens of a [ScreenProvider](cref:Meziantou.Framework.WebPlatform.Dom.ScreenProvider). Each [DeviceScreen](cref:Meziantou.Framework.WebPlatform.Dom.DeviceScreen) has a position in the virtual screen arrangement (the coordinates may be negative), a size, an available area (without the taskbars of the system), a device pixel ratio and a label:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Screens;format=md-fenced-code-block;dedent=true -->
```csharp
// A laptop with an external monitor on its left: the coordinates are relative to the top left corner of the laptop screen
var screens = new ScreenProvider();
screens.AddScreen(new DeviceScreen(0, 0, 1440, 900) { AvailHeight = 875, IsPrimary = true, IsInternal = true, DevicePixelRatio = 2, Label = "Built-in Retina Display" });
screens.AddScreen(new DeviceScreen(-2560, 0, 2560, 1440) { Label = "External Monitor" });
var options = new BrowsingContextOptions
{
    Screens = new ScreenOptions { Provider = screens },
};
```
<!-- endref -->

- The current screen of a window is the screen with the largest intersection with its client window (`screenX`, `screenY`, `outerWidth`, `outerHeight`), or the primary screen: `window.screen` reports its size, and `screen.isExtended` is true when there are several screens. Without provider, the device has one screen, the size of the viewport ([ScreenWidth](cref:Meziantou.Framework.WebPlatform.Dom.ViewportOptions.ScreenWidth)).
- `getScreenDetails()` needs the `window-management` permission ([Permissions](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Permissions) or [RequestPermission](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.RequestPermission)) and the `window-management` permissions policy feature. Its `screens` are sorted by position, and `currentScreen` is one of them.
- Adding, removing and changing the screens fire the `screenschange`, `currentscreenchange` and `change` events, and so does moving the client window to another screen.
- `element.requestFullscreen({ screen })` moves the client window to the screen, and the viewport gets the size of the screen (unless [EnterFullscreen](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.EnterFullscreen) returns another size); a request on another screen while fullscreen moves it again, and exiting fullscreen puts it back.
- The windows are not installed web applications: `maximize()`, `minimize()`, `restore()` and `setResizable()` fail with an `InvalidStateError`, as in Chromium. The `display-state` and `resizable` media features are not supported.

## Screen orientation

`screen.orientation` reads the screen of a [ScreenOrientationProvider](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider). By default, it simulates a screen that rotates to the orientation of each lock:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ScreenOrientation;format=md-fenced-code-block;dedent=true -->
```csharp
// The screen of a phone, held in portrait: lock() rotates it to the orientation of the lock
var screen = new ScreenOrientationProvider(OrientationType.PortraitPrimary);
var options = new BrowsingContextOptions
{
    ScreenOrientation = new ScreenOrientationOptions { Provider = screen },
};
```
<!-- endref -->

As in the browsers, a page can lock the orientation only while it is fullscreen (`NotAllowedError` otherwise), and not from a frame sandboxed without `allow-orientation-lock` or from a hidden page (`SecurityError`). The lock completes after the screen has rotated, after the `change` event of the documents, from the page down to its frames. A lock request aborts the pending request of the other documents of the tab (`AbortError`), and the screen is unlocked when the page exits fullscreen or is unloaded. Set [DeviceOrientation](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider.DeviceOrientation) to simulate the user rotating the device. To lock the screen of the operating system, derive from `ScreenOrientationProvider`, override [TryLock](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider.TryLock), and call [OnOrientationChanged](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider.OnOrientationChanged) when the orientation changes. The size of the viewport does not change with the orientation. [SetOrientationOverride](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider.SetOrientationOverride) emulates a screen with another natural orientation and orientation type (as the `emulation.setScreenOrientationOverride` command of WebDriver BiDi), whatever the orientation of the device and the lock, until [ClearOrientationOverride](cref:Meziantou.Framework.WebPlatform.Dom.ScreenOrientationProvider.ClearOrientationOverride): the angle of the screen and the `referenceFrame: 'screen'` readings of the motion sensors follow it.

## Virtual keyboard

`navigator.virtualKeyboard.show()` and `hide()` call [Show](cref:Meziantou.Framework.WebPlatform.Dom.VirtualKeyboardOptions.Show) and [Hide](cref:Meziantou.Framework.WebPlatform.Dom.VirtualKeyboardOptions.Hide), when the page has a user activation and its focused element has `virtualkeyboardpolicy="manual"`. The host reports the rectangle of its keyboard with the [BoundingRect](cref:Meziantou.Framework.WebPlatform.Dom.VirtualKeyboardProvider.BoundingRect) of a [VirtualKeyboardProvider](cref:Meziantou.Framework.WebPlatform.Dom.VirtualKeyboardProvider):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_VirtualKeyboard;format=md-fenced-code-block;dedent=true -->
```csharp
var keyboard = new VirtualKeyboardProvider();
var options = new BrowsingContextOptions
{
    VirtualKeyboard = new VirtualKeyboardOptions
    {
        // The system shows its keyboard, then reports its rectangle (relative to the viewport)
        Show = callbackContext => keyboard.BoundingRect = new VirtualKeyboardRect(0, 400, 800, 200),
        Hide = callbackContext => keyboard.BoundingRect = default,
        Provider = keyboard,
    },
};
```
<!-- endref -->

Setting `BoundingRect` updates `navigator.virtualKeyboard.boundingRect` of the page, which fires its `geometrychange` event. While the page sets `overlaysContent` to true, the `keyboard-inset-*` environment variables give the rectangle of the keyboard. Only the page of a tab gets the geometry of the keyboard, not its frames. The library does not resize the viewport when the keyboard is shown.

## Viewport segments

The display features of a foldable device, such as its fold or the hinge between two screens, split the viewport in segments. Set the [DisplayFeatures](cref:Meziantou.Framework.WebPlatform.Dom.DisplayFeaturesProvider.DisplayFeatures) of a [DisplayFeaturesProvider](cref:Meziantou.Framework.WebPlatform.Dom.DisplayFeaturesProvider) to simulate them:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ViewportSegments;format=md-fenced-code-block;dedent=true -->
```csharp
// A foldable device: a vertical hinge of 20 pixels splits the viewport in two segments, side by side
var displayFeatures = new DisplayFeaturesProvider();
var options = new BrowsingContextOptions
{
    ViewportSegments = new ViewportSegmentsOptions { Provider = displayFeatures },
};
displayFeatures.DisplayFeatures = [new DisplayFeature(DisplayFeatureOrientation.Vertical, Offset: 390, MaskLength: 20)];
```
<!-- endref -->

The page then sees two segments in `window.viewport.segments`, the `horizontal-viewport-segments` and `vertical-viewport-segments` media features match the number of columns and rows of segments, and the `viewport-segment-*` environment variables give their edges (`env(viewport-segment-width 1 0)` is the width of the second column). As in Chromium, the frames have a single segment, and their `viewport.segments` is null.

## Compute pressure

A `PressureObserver` reads the samples of a [PressureSourceProvider](cref:Meziantou.Framework.WebPlatform.Dom.PressureSourceProvider). Call [SetSample](cref:Meziantou.Framework.WebPlatform.Dom.PressureSourceProvider.SetSample) to report the pressure state of a source:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ComputePressure;format=md-fenced-code-block;dedent=true -->
```csharp
var pressure = new PressureSourceProvider();
pressure.SetSample(PressureSource.Cpu, new PressureSample(PressureState.Nominal));

var options = new BrowsingContextOptions
{
    ComputePressure = new ComputePressureOptions { Provider = pressure },
};
```
<!-- endref -->

An observer is called when the state changes, or at its `sampleInterval` when it sets one, with the latest sample. It only gets the samples while the tab has the focus and the focused frame is same origin with its page (or the page that owns its worker). [SetSupported](cref:Meziantou.Framework.WebPlatform.Dom.PressureSourceProvider.SetSupported) makes a source unsupported: `observe()` is then rejected with a `NotSupportedError`. To read the pressure of the operating system, derive from `PressureSourceProvider`, override [GetSample](cref:Meziantou.Framework.WebPlatform.Dom.PressureSourceProvider.GetSample), and call [OnSampleChanged](cref:Meziantou.Framework.WebPlatform.Dom.PressureSourceProvider.OnSampleChanged) when it changes. The frames that their permissions policy does not allow (`compute-pressure`) get a `NotAllowedError`. The [rate obfuscation](https://w3c.github.io/compute-pressure/#rate-obfuscation) of the specification, which hides the exact times of the changes from the pages, is not applied: a provider that reads the pressure of the operating system, which the pages can change, should apply it to the samples it reports (or report them at a fixed interval), so that two pages cannot use the changes to exchange data.

## Idle detection

An `IdleDetector` reads the state of an [IdleStateProvider](cref:Meziantou.Framework.WebPlatform.Dom.IdleStateProvider). Its [Status](cref:Meziantou.Framework.WebPlatform.Dom.IdleStateProvider.Status) gives the time of the last interaction of the user, measured by the clock of the browsing context, and whether the screen is locked:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_IdleDetection;format=md-fenced-code-block;dedent=true -->
```csharp
var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
var idleState = new IdleStateProvider
{
    // The user interacted with the device now: they are idle once the threshold of a detector elapsed
    Status = new IdleStatus { LastInteractionTime = clock.GetUtcNow() },
};

var permissions = new PermissionStore();
permissions.SetState("idle-detection", PermissionState.Granted);

var options = new BrowsingContextOptions
{
    Permissions = permissions,
    IdleDetection = new IdleDetectionOptions { Provider = idleState },
    TimeProvider = clock,
};
```
<!-- endref -->

The user becomes idle for a detector once its `threshold` (one minute at least) elapsed since the last interaction. Changing `Status` updates the started detectors, which fire their `change` event. `start()` is rejected with a `NotAllowedError` when the `idle-detection` permission is denied, or when the permissions policy does not allow `idle-detection`. `IdleDetector.requestPermission()` needs a click of the user, and asks with `RequestPermission`.

## Device posture

`navigator.devicePosture` and the `device-posture` media feature read the posture of a [DevicePostureProvider](cref:Meziantou.Framework.WebPlatform.Dom.DevicePostureProvider):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_DevicePosture;format=md-fenced-code-block;dedent=true -->
```csharp
var posture = new DevicePostureProvider();
var options = new BrowsingContextOptions
{
    DevicePosture = new DevicePostureOptions { Provider = posture },
};

// Fires the change event of navigator.devicePosture, and updates the device-posture media feature
posture.Posture = DevicePostureType.Folded;
```
<!-- endref -->

Changing [Posture](cref:Meziantou.Framework.WebPlatform.Dom.DevicePostureProvider.Posture) fires the `change` event of `navigator.devicePosture`, and the `change` event of the media query lists such as `matchMedia('(device-posture: folded)')`. A hidden page gets the event when it becomes visible. All the frames of a tab have the posture of the tab.

## Gamepads

`navigator.getGamepads()` and the `gamepadconnected` and `gamepaddisconnected` events read the gamepads of a [GamepadProvider](cref:Meziantou.Framework.WebPlatform.Dom.GamepadProvider). Connect a [GamepadDevice](cref:Meziantou.Framework.WebPlatform.Dom.GamepadDevice) and update its buttons and axes as the user plays:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Gamepads;format=md-fenced-code-block;dedent=true -->
```csharp
var gamepads = new GamepadProvider();
var options = new BrowsingContextOptions
{
    Gamepads = new GamepadOptions { Provider = gamepads },
};

// A standard gamepad (17 buttons, 4 axes): the pages see it once the user presses a button or moves an axis
var controller = new GamepadDevice("Test controller (Vendor: 045e Product: 02ea)", buttonCount: 17, axisCount: 4) { Mapping = GamepadMappingType.Standard };
gamepads.Connect(controller);
controller.SetButton(0, 1);
```
<!-- endref -->

A device gives its values in the order of the `buttons` and `axes` of the pages: the values of a button are between 0 and 1 (pressed above 0.5, unless you pass `pressed`), and the values of an axis between -1 and 1. Set [Mapping](cref:Meziantou.Framework.WebPlatform.Dom.GamepadDevice.Mapping) to `Standard` when they follow the [standard gamepad](https://w3c.github.io/gamepad/#remapping) layout.

As in the browsers, a page only sees the gamepads once it uses the API (it calls `getGamepads()` or listens to a gamepad event), and `getGamepads()` returns them once the user pressed a button or moved an axis while the page was visible: the page then gets a `gamepadconnected` event for each gamepad. `getGamepads()` returns snapshots, and throws a `SecurityError` in a frame that the `gamepad` permissions policy does not allow.

The `vibrationActuator` of a gamepad plays the effects of [HapticEffects](cref:Meziantou.Framework.WebPlatform.Dom.GamepadDevice.HapticEffects). Override [PlayEffect](cref:Meziantou.Framework.WebPlatform.Dom.GamepadProvider.PlayEffect) to make the device vibrate: its task completes when the effect completes, and its cancellation token is canceled when the page stops it (`reset()`, another effect, or a hidden page). The default implementation only waits for the duration of the effect. The touch surfaces are not supported: `touches` is always empty. A prerendered page sees no gamepad: it gets a `gamepadconnected` event for each gamepad once it is shown.

## USB devices

`navigator.usb` (WebUSB) uses the USB devices of a [UsbProvider](cref:Meziantou.Framework.WebPlatform.Dom.UsbProvider), in the pages and in their workers. Implement each device with a [UsbHostDevice](cref:Meziantou.Framework.WebPlatform.Dom.UsbHostDevice): its descriptors, and the [UsbDeviceSession](cref:Meziantou.Framework.WebPlatform.Dom.UsbDeviceSession) that `device.open()` opens, which performs the operations of the page. The library validates them first (the device is opened and configured, the interface is claimed, the endpoint exists and has the right type, the class of the interface is not protected, the transfer is at most 32 MiB), so a session only talks to the device:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_UsbHostDevice;format=md-fenced-code-block;dedent=true -->
```csharp
// A device of the application: one configuration with a vendor-specific interface, whose bulk OUT endpoint 1 stores
// the data that its bulk IN endpoint 1 returns
private sealed class LoopbackUsbDevice() : UsbHostDevice(new UsbDeviceDescriptor
{
    VendorId = 0x1234,
    ProductId = 0x0001,
    ProductName = "Loopback",
    Configurations =
    [
        new UsbConfigurationDescriptor
        {
            ConfigurationValue = 1,
            Interfaces =
            [
                new UsbInterfaceDescriptor
                {
                    InterfaceNumber = 0,
                    Alternates =
                    [
                        new UsbAlternateInterfaceDescriptor
                        {
                            InterfaceClass = 0xFF,
                            Endpoints =
                            [
                                new UsbEndpointDescriptor { EndpointNumber = 1, Direction = UsbDirection.In, Type = UsbEndpointType.Bulk, PacketSize = 64 },
                                new UsbEndpointDescriptor { EndpointNumber = 1, Direction = UsbDirection.Out, Type = UsbEndpointType.Bulk, PacketSize = 64 },
                            ],
                        },
                    ],
                },
            ],
        },
    ],
})
{
    public override Task<UsbDeviceSession> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<UsbDeviceSession>(new Session());

    // The library validates the operations of the page (the opened device, the configuration, the claimed interfaces...)
    private sealed class Session : UsbDeviceSession
    {
        private byte[] _buffer = [];

        public override Task CloseAsync() => Task.CompletedTask;

        public override Task SelectConfigurationAsync(byte configurationValue, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task ClaimInterfaceAsync(byte interfaceNumber, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task ReleaseInterfaceAsync(byte interfaceNumber, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task SelectAlternateInterfaceAsync(byte interfaceNumber, byte alternateSetting, CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task ResetAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public override Task ClearHaltAsync(UsbDirection direction, byte endpointNumber, CancellationToken cancellationToken) => Task.CompletedTask;

        // The device stalls the control requests
        public override Task<UsbInTransfer> ControlTransferInAsync(UsbControlTransferSetup setup, ushort length, CancellationToken cancellationToken)
            => Task.FromResult(new UsbInTransfer(UsbTransferStatus.Stall, ReadOnlyMemory<byte>.Empty));

        public override Task<UsbOutTransfer> ControlTransferOutAsync(UsbControlTransferSetup setup, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
            => Task.FromResult(new UsbOutTransfer(UsbTransferStatus.Stall, 0));

        public override Task<UsbInTransfer> TransferInAsync(byte endpointNumber, uint length, CancellationToken cancellationToken)
            => Task.FromResult(new UsbInTransfer(UsbTransferStatus.Ok, _buffer.AsMemory(0, (int)Math.Min(length, (uint)_buffer.Length))));

        public override Task<UsbOutTransfer> TransferOutAsync(byte endpointNumber, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            _buffer = data.ToArray();
            return Task.FromResult(new UsbOutTransfer(UsbTransferStatus.Ok, (uint)data.Length));
        }

        public override Task<IReadOnlyList<UsbInTransfer>> IsochronousTransferInAsync(byte endpointNumber, IReadOnlyList<uint> packetLengths, CancellationToken cancellationToken)
            => throw new UsbException("The device has no isochronous endpoint");

        public override Task<IReadOnlyList<UsbOutTransfer>> IsochronousTransferOutAsync(byte endpointNumber, ReadOnlyMemory<byte> data, IReadOnlyList<uint> packetLengths, CancellationToken cancellationToken)
            => throw new UsbException("The device has no isochronous endpoint");
    }
}
```
<!-- endref -->

A page can use a device once its origin is allowed to: call [Allow](cref:Meziantou.Framework.WebPlatform.Dom.UsbProvider.Allow), or let the user choose a device for `navigator.usb.requestDevice()` by overriding [RequestDevice](cref:Meziantou.Framework.WebPlatform.Dom.UsbProvider.RequestDevice), which plays the role of the device chooser of the browser:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_UsbDeviceChooser;format=md-fenced-code-block;dedent=true -->
```csharp
// The device chooser of requestDevice(): the user picks the first device that matches the filters of the page
private sealed class FirstDeviceChooser : UsbProvider
{
    public override Task<UsbHostDevice?> RequestDevice(UsbDeviceRequest request) => Task.FromResult(request.Devices.Count > 0 ? request.Devices[0] : null);
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Usb;format=md-fenced-code-block;dedent=true -->
```csharp
var usb = new FirstDeviceChooser();
usb.Connect(new LoopbackUsbDevice());
var options = new BrowsingContextOptions
{
    Usb = new UsbOptions { Provider = usb },
};
```
<!-- endref -->

- `getDevices()` returns the connected devices that the origin can use (override [IsAllowed](cref:Meziantou.Framework.WebPlatform.Dom.UsbProvider.IsAllowed) to use your own permission storage), and `device.forget()` revokes the permission, as [Revoke](cref:Meziantou.Framework.WebPlatform.Dom.UsbProvider.Revoke) does: as in Chromium, the `USBDevice` objects of the origin are then disconnected from the device (their session ends, and their operations fail with a `NotFoundError`). The devices of the [WebUSB blocklist](https://github.com/WICG/webusb/blob/main/blocklist.txt) (security keys) are never offered.
- An origin is identified by its serialization (`https://example.com`). Every opaque origin (a sandboxed frame, a `data:` URL) serializes to `null`, so each one is identified by its own string that starts with `null#`: an opaque origin does not get the devices allowed to the other opaque origins.
- `requestDevice()` needs a click of the user, and offers the devices that match the filters of the page. Both methods fail with a `SecurityError` when the `usb` permissions policy does not allow the frame, or when the top-level page has an opaque origin.
- `Connect` and `Disconnect` fire the `connect` and `disconnect` events of the pages that can use the device. A disconnection closes the device, and its pending operations fail with a `NotFoundError`. Unloading a page or terminating a worker ends the sessions it opened.
- [OpenAsync](cref:Meziantou.Framework.WebPlatform.Dom.UsbHostDevice.OpenAsync) can take time, for example when the system asks the user. When the page goes away, the permission is revoked or the device is disconnected meanwhile, its cancellation token is canceled, and a session that it still returns is closed. `open()` in a frame that was removed fails with an `InvalidStateError`, without a call to the device.
- A session reports an error by throwing a [UsbException](cref:Meziantou.Framework.WebPlatform.Dom.UsbException): its [Error](cref:Meziantou.Framework.WebPlatform.Dom.UsbException.Error) chooses the `DOMException` of the page (`NetworkError`, `SecurityError`, `TimeoutError`, `AbortError` or `NotFoundError`). A stalled endpoint or a babble is the status of a successful transfer. The cancellation token of an operation is canceled when it is aborted (`reset()`, a new configuration or alternate setting, a disconnection).
- As in Chromium, an operation fails with an `InvalidStateError` while another one changes the state of the device or of its interface, `close()` lets the operations already sent to the device complete, and the standard control requests are not restricted. A prerendered page gets the devices once it is shown. `navigator.permissions.query()` does not support the `usb` permission.

## Bluetooth devices

`navigator.bluetooth` (Web Bluetooth) uses the Bluetooth Low Energy devices of a [BluetoothProvider](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider), which plays the role of the Bluetooth adapter of the machine. Implement each device with a [BluetoothHostDevice](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostDevice): its name and advertised data, and the tree of its GATT server. The services, the characteristics and the descriptors store their value by default: derive from [BluetoothHostCharacteristic](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostCharacteristic) and [BluetoothHostDescriptor](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostDescriptor) to talk to the device, and [BluetoothUuid](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothUuid) converts the names of the GATT assigned numbers to UUIDs:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_BluetoothHostDevice;format=md-fenced-code-block;dedent=true -->
```csharp
// A heart rate monitor of the application: its Heart Rate service has a Heart Rate Measurement characteristic, which
// notifies the measurements, and a Body Sensor Location characteristic, which the page can read and write
private static BluetoothHostDevice CreateHeartRateMonitor()
{
    var device = new BluetoothHostDevice("00:11:22:33:44:55", "Heart Rate Monitor")
    {
        ServiceUuids = [BluetoothUuid.GetService("heart_rate")],
    };
    var service = device.AddService(new BluetoothHostService(BluetoothUuid.GetService("heart_rate")));
    service.AddCharacteristic(new BluetoothHostCharacteristic(BluetoothUuid.GetCharacteristic("heart_rate_measurement"), BluetoothCharacteristicPropertyFlags.Notify));
    service.AddCharacteristic(new BluetoothHostCharacteristic(BluetoothUuid.GetCharacteristic("body_sensor_location"), BluetoothCharacteristicPropertyFlags.Read | BluetoothCharacteristicPropertyFlags.Write)
    {
        Value = new byte[] { 1 },
    });
    return device;
}
```
<!-- endref -->

A page can use a device once its origin is allowed to: call [Allow](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider.Allow) with the services the origin can use, or let the user choose a device for `navigator.bluetooth.requestDevice()` by overriding [RequestDevice](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider.RequestDevice), which plays the role of the device chooser of the browser. The origin can then use the services of the filters and the optional services of the page:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_BluetoothDeviceChooser;format=md-fenced-code-block;dedent=true -->
```csharp
// The device chooser of requestDevice(): the user picks the first device that matches the filters of the page
private sealed class FirstBluetoothDeviceChooser : BluetoothProvider
{
    public override Task<BluetoothHostDevice?> RequestDevice(BluetoothDeviceRequest request) => Task.FromResult(request.Devices.Count > 0 ? request.Devices[0] : null);
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Bluetooth;format=md-fenced-code-block;dedent=true -->
```csharp
var bluetooth = new FirstBluetoothDeviceChooser();
bluetooth.AddDevice(CreateHeartRateMonitor());
var options = new BrowsingContextOptions
{
    Bluetooth = new BluetoothOptions { Provider = bluetooth },
};
```
<!-- endref -->

- `getAvailability()` is true when the provider has an adapter that supports Bluetooth Low Energy, even when it is turned off ([AdapterState](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider.AdapterState)); a change fires the `availabilitychanged` event. Without an adapter, `requestDevice()` fails with a `NotFoundError`, and a turned off adapter finds no device.
- An origin is identified by its serialization (`https://example.com`). Every opaque origin (a sandboxed frame, a `data:` URL) serializes to `null`, so each one is identified by its own string that starts with `null#`: an opaque origin does not get the devices allowed to the other opaque origins.
- `requestDevice()` needs a click of the user (it does not consume it), and offers the devices in range ([AddDevice](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider.AddDevice)) that match the filters of the page. `getDevices()` returns the devices the origin can use, in range or not, and `device.forget()` revokes the permission. Both methods fail with a `SecurityError` when the `bluetooth` permissions policy does not allow the frame, or when the top-level page has an opaque origin. Once the permission is revoked (by `forget()` in any window of the origin, or by [Revoke](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothProvider.Revoke)), the windows of the origin are disconnected from the device in a task, as in Chromium: they get a `gattserverdisconnected` event and no more notifications. Until then, the operations on the services, the characteristics and the descriptors that a page still holds fail with a `SecurityError`.
- The pages share the connection of a device: `device.gatt.connect()` calls `ConnectAsync` when the device is not connected, and the connection is released when no page uses it. Call [Disconnect](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostDevice.Disconnect) when the connection is lost: the pages get a `gattserverdisconnected` event, and their services, characteristics and descriptors are invalid (the pages get them again after reconnecting).
- When no page waits for the connection anymore (the pages went away, or called `disconnect()` or `forget()`), the connection that [ConnectAsync](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostDevice.ConnectAsync) still creates is released once it completes: the pages share it, so its cancellation token is not canceled. `device.gatt.connect()` in a frame that was removed fails with an `InvalidStateError`, without a call to the device.
- [NotifyValueChanged](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothHostCharacteristic.NotifyValueChanged) delivers a notification to the pages that called `startNotifications()`. An operation reports an error by throwing a [BluetoothAttException](cref:Meziantou.Framework.WebPlatform.Dom.BluetoothAttException) (an ATT error code, mapped to the `DOMException` of the specification) or a `DomException`.
- The UUIDs of the [GATT blocklist](https://github.com/WebBluetoothCG/registries/blob/master/gatt_blocklist.txt) (e.g. `human_interface_device`) are never exposed, and a filter of a blocklisted service or manufacturer data fails with a `SecurityError`. As in Chromium, the error messages tell which check failed, and a write without response does not wait.
- Scanning for advertisements is not supported: `watchAdvertisements()` fails with a `NotSupportedError`, and `BluetoothAdvertisingEvent` and `requestLEScan()` do not exist. `navigator.permissions.query()` does not support the `bluetooth` permission, and `referringDevice` is always null. A prerendered page gets the devices once it is shown.

## Serial ports

`navigator.serial` (Web Serial) uses the serial ports of a [SerialProvider](cref:Meziantou.Framework.WebPlatform.Dom.SerialProvider), in the pages and their dedicated workers. Implement each port with a [SerialHostPort](cref:Meziantou.Framework.WebPlatform.Dom.SerialHostPort): its USB or Bluetooth identifiers, and the [SerialConnection](cref:Meziantou.Framework.WebPlatform.Dom.SerialConnection) that `port.open()` opens. The library validates the parameters and runs the `readable` (a readable byte stream) and `writable` streams of the page, so a connection only reads and writes bytes:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_SerialHostPort;format=md-fenced-code-block;dedent=true -->
```csharp
// A port of the application (an Arduino Uno): the device sends back the bytes it receives
private sealed class LoopbackSerialPort() : SerialHostPort(usbVendorId: 0x2341, usbProductId: 0x0043)
{
    public override Task<SerialConnection> OpenAsync(SerialConnectionOptions options, CancellationToken cancellationToken) => Task.FromResult<SerialConnection>(new Connection());

    // The library validates the parameters and runs the streams of the page: the connection only moves the bytes
    private sealed class Connection : SerialConnection
    {
        private readonly Queue<byte> _received = new();
        private TaskCompletionSource? _dataAvailable;

        public override async Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
        {
            while (_received.Count == 0)
            {
                _dataAvailable = new TaskCompletionSource();
                await _dataAvailable.Task.WaitAsync(cancellationToken);
            }

            var count = 0;
            while (count < buffer.Length && _received.TryDequeue(out var value))
            {
                buffer.Span[count++] = value;
            }

            return count;
        }

        public override Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            foreach (var value in data.Span)
            {
                _received.Enqueue(value);
            }

            _dataAvailable?.TrySetResult();
            return Task.CompletedTask;
        }

        public override Task<SerialInputSignals> GetSignalsAsync(CancellationToken cancellationToken)
            => Task.FromResult(new SerialInputSignals { DataCarrierDetect = true, ClearToSend = true, RingIndicator = false, DataSetReady = true });

        public override Task CloseAsync() => Task.CompletedTask;
    }
}
```
<!-- endref -->

A page can use a port once its origin is allowed to: call [Allow](cref:Meziantou.Framework.WebPlatform.Dom.SerialProvider.Allow), or let the user choose a port for `navigator.serial.requestPort()` by overriding [RequestPort](cref:Meziantou.Framework.WebPlatform.Dom.SerialProvider.RequestPort):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_SerialPortChooser;format=md-fenced-code-block;dedent=true -->
```csharp
// The port chooser of requestPort(): the user picks the first port that matches the filters of the page
private sealed class FirstSerialPortChooser : SerialProvider
{
    public override Task<SerialHostPort?> RequestPort(SerialPortRequest request) => Task.FromResult(request.Ports.Count > 0 ? request.Ports[0] : null);
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Serial;format=md-fenced-code-block;dedent=true -->
```csharp
var serial = new FirstSerialPortChooser();
serial.Connect(new LoopbackSerialPort());
var options = new BrowsingContextOptions
{
    Serial = new WebSerialOptions { Provider = serial },
};
```
<!-- endref -->

- An origin is identified by its serialization (`https://example.com`). Every opaque origin (a sandboxed frame, a `data:` URL) serializes to `null`, so each one is identified by its own string that starts with `null#`: an opaque origin does not get the ports allowed to the other opaque origins.
- `requestPort()` needs a click of the user, and offers the available ports that match the filters of the page. The Bluetooth ports are offered when they use the Serial Port Profile or a custom service class of `allowedBluetoothServiceClassIds` (the other standard service classes are blocked). `getPorts()` and `requestPort()` fail with a `SecurityError` when the `serial` permissions policy does not allow the frame, or when the top-level origin is opaque (as in Chromium).
- A read completes when [ReadAsync](cref:Meziantou.Framework.WebPlatform.Dom.SerialConnection.ReadAsync) returns bytes. A [SerialException](cref:Meziantou.Framework.WebPlatform.Dom.SerialException) chooses the error of the stream (`BreakError`, `BufferOverrunError`, `FramingError`, `ParityError`, `UnknownError`): the next `readable` is a new stream, except after a disconnection (`NetworkError`, then null).
- `close()` cancels the readable stream and aborts the writable stream: it fails with a `TypeError` while a stream is locked (the port stays open, as in Chromium). `Connect` and `Disconnect` fire the `connect` and `disconnect` events of the ports, which bubble to `navigator.serial`; a disconnection errors the streams of an open port. Unloading a page or terminating a worker closes its ports.
- When the page goes away or the permission is revoked while [OpenAsync](cref:Meziantou.Framework.WebPlatform.Dom.SerialHostPort.OpenAsync) runs, its cancellation token is canceled, and a connection that it still returns is closed. `open()` in a frame that was removed fails with an `InvalidStateError`, without a call to the port.
- Once the permission is revoked (by `forget()` in any window or worker of the origin, or by [Revoke](cref:Meziantou.Framework.WebPlatform.Dom.SerialProvider.Revoke)), the ports of the origin are closed in a task, as in Chromium: their streams fail with a `NetworkError`. Until then, the reads and the writes fail with a `NetworkError`, and so do `setSignals()` and `getSignals()`. `open()` fails with a `NetworkError` until the origin is allowed to use the port again. After `forget()`, `open()` of the forgotten object fails with an `InvalidStateError`: once the port is allowed again, `requestPort()` and `getPorts()` return a new `SerialPort`.
- A prerendered page gets the ports, and asks the user, once it is shown.

## HID devices

`navigator.hid` (WebHID) uses the HID interfaces of a [HidProvider](cref:Meziantou.Framework.WebPlatform.Dom.HidProvider), in the pages and their workers. Implement each one with a [HidHostDevice](cref:Meziantou.Framework.WebPlatform.Dom.HidHostDevice): its identifiers, its report descriptor, which the library parses into `device.collections`, and the [HidDeviceSession](cref:Meziantou.Framework.WebPlatform.Dom.HidDeviceSession) that `device.open()` opens:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_HidHostDevice;format=md-fenced-code-block;dedent=true -->
```csharp
// A vendor-defined device of the application: it sends back the output reports as input reports, and stores its feature report
private sealed class EchoHidDevice() : HidHostDevice(0x1234, 0x5678, "Echo Device", EchoReportDescriptor)
{
    // Usage page 0xFF00, application collection: the input and output report 1 (8 bytes), the feature report 2 (4 bytes)
    private static readonly byte[] EchoReportDescriptor =
    [
        0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x01, 0x15, 0x00, 0x26, 0xFF, 0x00, 0x75, 0x08, 0x95, 0x08,
        0x09, 0x02, 0x81, 0x02, 0x09, 0x03, 0x91, 0x02, 0x85, 0x02, 0x95, 0x04, 0x09, 0x04, 0xB1, 0x02, 0xC0,
    ];

    public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<HidDeviceSession>(new Session());

    // The library parses the collections and checks the report IDs: the session only exchanges the reports
    private sealed class Session : HidDeviceSession
    {
        private byte[] _feature = [1, 2, 3, 4];

        public override Task SendReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            OnInputReport(reportId, data);
            return Task.CompletedTask;
        }

        public override Task SendFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            _feature = data.ToArray();
            return Task.CompletedTask;
        }

        public override Task<ReadOnlyMemory<byte>> ReceiveFeatureReportAsync(byte reportId, CancellationToken cancellationToken) => Task.FromResult<ReadOnlyMemory<byte>>(_feature);

        public override Task CloseAsync() => Task.CompletedTask;
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Hid;format=md-fenced-code-block;dedent=true -->
```csharp
var hid = new FirstHidDeviceChooser();
hid.Connect(new EchoHidDevice());
var options = new BrowsingContextOptions
{
    Hid = new HidOptions { Provider = hid },
};
```
<!-- endref -->

- An origin is identified by its serialization (`https://example.com`). Every opaque origin (a sandboxed frame, a `data:` URL) serializes to `null`, so each one is identified by its own string that starts with `null#`: an opaque origin does not get the devices allowed to the other opaque origins.
- `requestDevice()` needs a click of the user, and offers the connected devices that match the filters (their identifiers, and the usage of a top-level collection) and none of the exclusion filters. Override [RequestDevice](cref:Meziantou.Framework.WebPlatform.Dom.HidProvider.RequestDevice) to choose one; when the user cancels, the page gets no device. `getDevices()` and `requestDevice()` fail with a `SecurityError` when the `hid` permissions policy does not allow the frame.
- [OnInputReport](cref:Meziantou.Framework.WebPlatform.Dom.HidDeviceSession.OnInputReport) fires the `inputreport` event of the page. The report IDs are checked (0 when the descriptor has no Report ID item), and the reports of the [HID blocklist](https://github.com/whatwg/hid/blob/main/blocklist.txt) (FIDO keys, mice, keyboards, system controls) are blocked: the page gets a `NotAllowedError`, and no input report. A report that no collection of the descriptor declares is checked against every top-level collection of the device.
- `close()` and `forget()` reject the pending reports with an `AbortError`; a disconnection closes the device. As in Chromium, the logical and physical limits of the report items are signed.
- When the page goes away, the permission is revoked or the device is disconnected while [OpenAsync](cref:Meziantou.Framework.WebPlatform.Dom.HidHostDevice.OpenAsync) runs, its cancellation token is canceled, and a session that it still returns is closed. `open()` in a frame that was removed fails with an `InvalidStateError`, without a call to the device.
- Once the permission is revoked (by `forget()` in any window or worker of the origin, or by [Revoke](cref:Meziantou.Framework.WebPlatform.Dom.HidProvider.Revoke)), the devices of the origin are closed in a task, as in Chromium. Until then, the page gets no input report, and the reports fail with a `NotAllowedError`. `open()` fails with a `NotAllowedError` until the origin is allowed to use the device again. After `forget()`, it fails with an `InvalidStateError` until `requestDevice()` or `getDevices()` returns the device again.
- A prerendered page gets the devices, and asks the user, once it is shown.

## MIDI ports

`navigator.requestMIDIAccess()` (Web MIDI) uses the ports of a [MidiProvider](cref:Meziantou.Framework.WebPlatform.Dom.MidiProvider). An input port is a [MidiHostInput](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostInput): give it the bytes of the device with [Receive](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostInput.Receive), and the library splits them into the messages of the `midimessage` events (the running status, the system exclusive messages split over several calls, and the clock messages inside other messages are handled). Implement an output port with a [MidiHostOutput](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostOutput), which gets the messages of `output.send()`:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MidiHostOutput;format=md-fenced-code-block;dedent=true -->
```csharp
// A synthesizer of the application: it plays the messages that the page sends
private sealed class Synthesizer() : MidiHostOutput("synth-1")
{
    public List<byte[]> Messages { get; } = [];

    public override void Send(ReadOnlyMemory<byte> data, TimeSpan delay) => Messages.Add(data.ToArray());
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Midi;format=md-fenced-code-block;dedent=true -->
```csharp
// A keyboard (the application gives it the bytes of the device) and a synthesizer
var keyboard = new MidiHostInput("keyboard-1") { Name = "Keyboard", Manufacturer = "Contoso" };
var synthesizer = new Synthesizer { Name = "Synthesizer" };
var midi = new MidiProvider();
midi.Connect(keyboard);
midi.Connect(synthesizer);
var options = new BrowsingContextOptions
{
    Midi = new WebMidiOptions { Provider = midi },
};
```
<!-- endref -->

- `requestMIDIAccess()` asks for the `midi` permission (see [Permissions](#permissions)), which also covers the system exclusive messages: it fails with a `NotAllowedError` when the permission is denied or the `midi` permissions policy does not allow the frame. Each call returns a new `MIDIAccess`, and a prerendered page gets it once it is shown.
- `send()` checks the messages: a `TypeError` for an incomplete message or the running status, a `NotAllowedError` for a system exclusive message when the page did not ask for `sysex`, an `InvalidStateError` when the port is disconnected. The `timestamp` becomes the delay of [Send](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostOutput.Send), and `clear()` calls [Clear](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostOutput.Clear).
- Opening a port (`open()`, a `midimessage` listener, or `send()`) calls [OpenAsync](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostPort.OpenAsync); when it fails, `open()` fails with a `NotAllowedError`. `Connect` and `Disconnect` fire the `statechange` events of the ports and of `MIDIAccess`: an open port that is disconnected becomes `pending`, and is opened again when it is connected again.
- When the page goes away or closes the port while [OpenAsync](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostPort.OpenAsync) runs, its cancellation token is canceled, and a port that it still opens is closed. `open()` in a frame that was removed fails with an `InvalidStateError`, without a call to the port.
- The ports whose [IsSoftwareSynthesizer](cref:Meziantou.Framework.WebPlatform.Dom.MidiHostPort.IsSoftwareSynthesizer) is set are listed only when the page asks for `software`. Unloading a page closes its ports.

## Presentation displays

`PresentationRequest.start()` (Presentation API) shows a page on a display of a [PresentationProvider](cref:Meziantou.Framework.WebPlatform.Dom.PresentationProvider). Implement each display with a [PresentationDisplay](cref:Meziantou.Framework.WebPlatform.Dom.PresentationDisplay): `StartAsync` starts the presentation, and the [PresentationSession](cref:Meziantou.Framework.WebPlatform.Dom.PresentationSession) it returns connects each controlling page with a [PresentationChannel](cref:Meziantou.Framework.WebPlatform.Dom.PresentationChannel), which carries the messages of `connection.send()`. [CreatePair](cref:Meziantou.Framework.WebPlatform.Dom.PresentationChannel.CreatePair) creates two channels connected in memory, one for each side:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_PresentationDisplay;format=md-fenced-code-block;dedent=true -->
```csharp
// A second screen of the application: a presentation runs in a receiving browsing context that the application creates
// with PresentationOptions.Receiver, and each controller gets a channel connected in memory to it
private sealed class SecondScreen() : PresentationDisplay("Second screen")
{
    public PresentationReceivingContext? Receiver { get; private set; }

    public override Task<PresentationSession> StartAsync(PresentationStartRequest request, CancellationToken cancellationToken)
    {
        Receiver = new PresentationReceivingContext(request.Url, request.Id);
        return Task.FromResult<PresentationSession>(new Session(Receiver));
    }

    private sealed class Session(PresentationReceivingContext receiver) : PresentationSession(receiver.Url, receiver.Id)
    {
        public override Task<PresentationChannel> ConnectAsync(CancellationToken cancellationToken)
        {
            var (controller, receiving) = PresentationChannel.CreatePair();
            receiver.Connect(receiving);
            return Task.FromResult(controller);
        }
    }
}

// The display chooser of start(): the user picks the first display
private sealed class FirstDisplayChooser : PresentationProvider
{
    public override Task<PresentationDisplay?> RequestDisplay(PresentationDisplayRequest request) => Task.FromResult<PresentationDisplay?>(request.Displays[0]);
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Presentation;format=md-fenced-code-block;dedent=true -->
```csharp
var screen = new SecondScreen();
var presentation = new FirstDisplayChooser();
presentation.AddDisplay(screen);
var options = new BrowsingContextOptions
{
    Presentation = new PresentationOptions { Provider = presentation },
};
```
<!-- endref -->

The presented page runs in a receiving browsing context: create it with a [PresentationReceivingContext](cref:Meziantou.Framework.WebPlatform.Dom.PresentationReceivingContext) in [Receiver](cref:Meziantou.Framework.WebPlatform.Dom.PresentationOptions.Receiver), and navigate it to the URL of the presentation. Its page gets the connections of the controllers in `navigator.presentation.receiver.connectionList`:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_PresentationReceiver;format=md-fenced-code-block;dedent=true -->
```csharp
// Once the page started the presentation, the application loads its URL in a receiving browsing context
var receiverOptions = new BrowsingContextOptions
{
    Presentation = new PresentationOptions { Receiver = screen.Receiver },
};
```
<!-- endref -->

- The `PresentationRequest` constructor keeps the `http` and `https` URLs: it fails with a `SecurityError` for a URL that is not secure, or in a frame sandboxed without `allow-presentation`.
- `start()` needs a click of the user (an `InvalidAccessError` without it), and one start at a time in a page (an `OperationError`). The displays that can present a URL ([CanPresent](cref:Meziantou.Framework.WebPlatform.Dom.PresentationDisplay.CanPresent)) are offered to [RequestDisplay](cref:Meziantou.Framework.WebPlatform.Dom.PresentationProvider.RequestDisplay): it fails with a `NotFoundError` when there is none, and a `NotAllowedError` when the user cancels. When the page or the frame that called `start()` goes away, the token of the request ([CancellationToken](cref:Meziantou.Framework.WebPlatform.Dom.PresentationDisplayRequest.CancellationToken)) is canceled, so that you can close the chooser, and the page can start another presentation.
- `reconnect()` finds the presentations started by the pages that share the provider; `getAvailability()` tells whether a display can present the URLs, and fires `change` when [AddDisplay](cref:Meziantou.Framework.WebPlatform.Dom.PresentationProvider.AddDisplay) or `RemoveDisplay` change the answer.
- When the page goes away or closes its connection while [ConnectAsync](cref:Meziantou.Framework.WebPlatform.Dom.PresentationSession.ConnectAsync) runs, the cancellation token is canceled, and a channel that it still returns is closed.
- `terminate()` calls [Terminate](cref:Meziantou.Framework.WebPlatform.Dom.PresentationSession.Terminate) on the controlling side (once `StartAsync` returns the session, when the page calls it before), and [PresentationReceivingContext.Terminate](cref:Meziantou.Framework.WebPlatform.Dom.PresentationReceivingContext.Terminate) on the receiving side; [OnTerminated](cref:Meziantou.Framework.WebPlatform.Dom.PresentationSession.OnTerminated) reports the end of a presentation to its controllers. When a page is unloaded, the other side of its connections gets a `close` event whose reason is `wentaway`.

The `remote` property of the `audio` and `video` elements (Remote Playback API) has no option: no remote device is available, so `watchAvailability()` reports `false` and `prompt()` fails.

## Speech

[SpeechOptions](cref:Meziantou.Framework.WebPlatform.Dom.SpeechOptions) connects the Web Speech API to the speech engines of your application:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Speech;format=md-fenced-code-block;dedent=true -->
```csharp
var spoken = new List<string>();
var options = new BrowsingContextOptions
{
    Speech = new SpeechOptions
    {
        // speechSynthesis.getVoices()
        Voices = [new SpeechSynthesisVoice("urn:my-app:voice", "My voice", "en-US")],

        // speechSynthesis.speak(): the task completes when the text is spoken
        Speak = (context, utterance, cancellationToken) =>
        {
            spoken.Add(utterance.Text);
            return Task.CompletedTask;
        },

        // new SpeechRecognition().start(): the task returns what the user said
        Recognize = (context, recognition, cancellationToken) =>
        {
            var alternative = new SpeechRecognitionAlternative("turn on the light", confidence: 0.9);
            return Task.FromResult<IReadOnlyList<SpeechRecognitionResult>>([new SpeechRecognitionResult(alternative)]);
        },
    },
};
```
<!-- endref -->

- The utterances of a page are spoken one at a time. The cancellation token is canceled when the page calls `cancel()`, or when the document is unloaded. When the task of `Speak` fails, the page gets an `error` event (`synthesis-failed`).
- As in a browser, a page cannot speak before the user interacts with it: the `error` event is `not-allowed`.
- `Recognize` gets the language, the number of alternatives and the audio track of the [SpeechRecognition](cref:Meziantou.Framework.WebPlatform.Dom.SpeechRecognition). Ask the user for the permission to listen in the callback: the library does not.

## Contacts

`navigator.contacts.select()` (Contact Picker) asks a [ContactsProvider](cref:Meziantou.Framework.WebPlatform.Dom.ContactsProvider), which plays the role of the address book and of the contact picker of the user: [SelectAsync](cref:Meziantou.Framework.WebPlatform.Dom.ContactsProvider.SelectAsync) returns the contacts that the user selected, and the page gets the properties it asked for:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ContactsProvider;format=md-fenced-code-block;dedent=true -->
```csharp
// The address book of the user: the user selects all the contacts that the page can get
private sealed class AddressBook : ContactsProvider
{
    public override Task<IReadOnlyList<UserContact>> SelectAsync(ContactPickerRequest request)
    {
        IReadOnlyList<UserContact> contacts =
        [
            new UserContact { Names = ["Ada Lovelace"], Emails = ["ada@example.com"], Numbers = ["+44 20 7946 0000"] },
            new UserContact { Names = ["Alan Turing"], Addresses = [new ContactAddress { City = "Wilmslow", Country = "gb", AddressLine = ["43 Adlington Road"] }] },
        ];
        return Task.FromResult(request.Multiple ? contacts : [contacts[0]]);
    }
}
```
<!-- endref -->

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Contacts;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new BrowsingContextOptions
{
    Contacts = new ContactsOptions { Provider = new AddressBook() },
};
```
<!-- endref -->

- `getProperties()` returns [SupportedProperties](cref:Meziantou.Framework.WebPlatform.Dom.ContactsProvider.SupportedProperties) (all of them by default). Without provider, no property is supported, so `select()` fails with a `TypeError`.
- `select()` works in the top-level page only (an `InvalidStateError` in a frame), needs a click of the user, which it consumes (a `SecurityError` without it), and one picker at a time (an `InvalidStateError`). It returns one contact unless the page asks for `multiple`, and an empty list when the user cancels. When `SelectAsync` fails or returns null, `select()` fails with an `InvalidStateError`.

## NFC

`NDEFReader` reads and writes the NFC tags through the NFC adapter of an [NfcProvider](cref:Meziantou.Framework.WebPlatform.Dom.NfcProvider). The readers need the `nfc` permission:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Nfc;format=md-fenced-code-block;dedent=true -->
```csharp
// The NFC adapter of the device: the scans, writes and make read-only operations of the pages succeed
var nfc = new NfcProvider();

var permissions = new PermissionStore();
permissions.SetState("nfc", PermissionState.Granted);
var options = new BrowsingContextOptions
{
    Permissions = permissions,
    Nfc = new WebNfcOptions { Provider = nfc },
};
```
<!-- endref -->

Once a page calls `scan()`, deliver the tags that come in proximity: the readers that are scanning fire their events, until the signal of the scan is aborted. They ignore the tags while their document is hidden:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_NfcReadTag;format=md-fenced-code-block;dedent=true -->
```csharp
// A tag comes in proximity: the readers that are scanning fire a reading event with its message
nfc.ReadTag("04:a2:3b:1c", new NdefMessage(new NdefMessageInit
{
    Records = [new NdefRecordInit { RecordType = "text", Data = "Hello" }],
}));

// A tag that cannot be read: the readers fire a readingerror event
nfc.ReadTagFailed();
```
<!-- endref -->

By default, `write()` and `makeReadOnly()` succeed, and the message is written nowhere. Override the methods of the provider to use a real adapter, or to simulate a tag:

- [StartScanAsync](cref:Meziantou.Framework.WebPlatform.Dom.NfcProvider.StartScanAsync(Meziantou.Framework.WebPlatform.Dom.CallbackContext,System.Threading.CancellationToken)) starts the scan of a reader. Its token is canceled when the scan stops.
- [WriteAsync](cref:Meziantou.Framework.WebPlatform.Dom.NfcProvider.WriteAsync(Meziantou.Framework.WebPlatform.Dom.NfcWriteRequest,System.Threading.CancellationToken)) receives the validated message of `write()` (a string is a `text` record, bytes are a `mime` record), and whether it may replace the message of the tag (`Overwrite`). Complete the task once the message is written.
- [MakeReadOnlyAsync](cref:Meziantou.Framework.WebPlatform.Dom.NfcProvider.MakeReadOnlyAsync(Meziantou.Framework.WebPlatform.Dom.CallbackContext,System.Threading.CancellationToken)) makes the next tag read-only.

A new `write()` or `makeReadOnly()` of the window aborts the pending one, whose token is canceled, as is the token of an operation whose signal is aborted. To fail an operation, fail the task with a [DomException](cref:Meziantou.Framework.WebPlatform.Dom.DomException) whose name is the error of the page: `NotReadableError` (NFC is disabled), `NotSupportedError` (the tag does not support NDEF), `NotAllowedError` (the tag has a message that may not be replaced), `NetworkError` (the transfer failed). Another exception is a `NotReadableError` for a scan, and a `NetworkError` for the other operations.

Without provider, the device has no NFC adapter: `scan()`, `write()` and `makeReadOnly()` are rejected with a `NotSupportedError` once the `nfc` permission is granted. In all cases, they are rejected with a `NotAllowedError` without the permission, and with an `InvalidStateError` in a frame.

The NDEF messages and records themselves work, in the pages and in .NET: [NdefMessage](cref:Meziantou.Framework.WebPlatform.Dom.NdefMessage) and [NdefRecord](cref:Meziantou.Framework.WebPlatform.Dom.NdefRecord) validate the records as `NDEFReader.write()` does, for instance to check the messages your application writes to its tags:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_NdefMessage;format=md-fenced-code-block;dedent=true -->
```csharp
var message = new NdefMessage(new NdefMessageInit
{
    Records =
    [
        new NdefRecordInit { RecordType = "text", Data = "Hello", Lang = "en-US" },
        new NdefRecordInit { RecordType = "url", Data = "https://example.com/products/42" },

        // An external type record whose payload is another NDEF message
        new NdefRecordInit
        {
            RecordType = "example.com:product",
            Data = new NdefMessageInit
            {
                Records = [new NdefRecordInit { RecordType = "mime", MediaType = "application/json", Data = """{"id":42}"""u8.ToArray() }],
            },
        },
    ],
});

Assert.Equal("Hello", Encoding.UTF8.GetString(message.Records[0].Data!.Value.Span));
Assert.Equal("utf-8", message.Records[0].Encoding);
Assert.Equal("application/json", message.Records[2].ToRecords()![0].MediaType);
```
<!-- endref -->

A `text` record without `lang` has the language of the document (`en` when it has none, and in .NET). A record whose payload is a nested message (`smart-poster`, external and local types) gives its records with `ToRecords()`, and has no `Data`: the library does not serialize the NDEF messages, so `ToRecords()` returns null for a payload given as bytes.

## Web Authentication

`navigator.credentials.create()` and `navigator.credentials.get()` create and use the public key credentials of [Web Authentication](https://w3c.github.io/webauthn/) (passkeys and security keys) with the authenticators of a [VirtualAuthenticatorEnvironment](cref:Meziantou.Framework.WebPlatform.Dom.VirtualAuthenticatorEnvironment): software authenticators, which create real key pairs and sign real assertions, as the virtual authenticators of WebDriver. Add an authenticator with the capabilities of the device you want to simulate:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_WebAuthentication;format=md-fenced-code-block;dedent=true -->
```csharp
var authenticators = new VirtualAuthenticatorEnvironment();
var authenticator = authenticators.AddAuthenticator(new VirtualAuthenticatorOptions
{
    Protocol = VirtualAuthenticatorProtocol.Ctap21,
    Transport = "internal",
    HasResidentKey = true,
    HasUserVerification = true,
    IsUserVerified = true,
});

var options = new BrowsingContextOptions
{
    WebAuthentication = new WebAuthenticationOptions { Authenticators = authenticators },
};
```
<!-- endref -->

The options of [VirtualAuthenticatorOptions](cref:Meziantou.Framework.WebPlatform.Dom.VirtualAuthenticatorOptions) are the authenticator configuration of WebDriver:

- `Transport` is a value of `AuthenticatorTransport`: an `internal` authenticator is a platform authenticator (its credentials have the `platform` attachment, and `PublicKeyCredential.isUserVerifyingPlatformAuthenticatorAvailable()` is true when it can verify the user), the others are roaming authenticators.
- `HasResidentKey` allows the discoverable credentials (passkeys), and `HasUserVerification` the user verification, whose result is `IsUserVerified`. `IsUserConsenting` is the answer of the user to the tests of user presence: when it is false, the ceremonies fail.
- A `Ctap1U2f` authenticator has neither discoverable credentials, user verification nor extensions, and only creates ES256 keys. The others create ES256, EdDSA (Ed25519) and RS256 keys, in the order of preference of the page.
- `Extensions` lists the authenticator extensions: `prf` (the pseudo-random function of the `prf` extension), `largeBlob` (the blobs of the `largeBlob` extension) and `minPinLength` (the authenticator data of a new credential has the minimum length of the PIN, 4). The client also implements the `credProps` extension, and the `payment` extension of [Secure Payment Confirmation](09-UserAgentUI.md#secure-payment-confirmation) (a credential for the payments, whose authentications only the `secure-payment-confirmation` payment method can request).

The credentials of an authenticator can be listed with [GetCredentials](cref:Meziantou.Framework.WebPlatform.Dom.VirtualAuthenticator.GetCredentials), added with [AddCredential](cref:Meziantou.Framework.WebPlatform.Dom.VirtualAuthenticator.AddCredential) (for instance a passkey whose private key is a PKCS #8 package; an ECDSA key whose public key is not the one of its private key is rejected on every platform), and removed with [RemoveCredential](cref:Meziantou.Framework.WebPlatform.Dom.VirtualAuthenticator.RemoveCredential). The environment can be shared by several browsing contexts, and used from any thread.

The client checks the origin and the RP ID, and the permissions policies: `publickey-credentials-create` and `publickey-credentials-get` (allowed in the same-origin frames by default; `payment` also allows to create a credential). A cross-origin frame must have a transient activation to create a credential. A ceremony is performed by a task of the event loop: the first authenticator that can complete it is used, without user interface. When no authenticator can (there is none, none satisfies the options, or none has an eligible credential), the ceremony fails with a `NotAllowedError`, as when a user cancels the dialog of a browser, without waiting for the end of the timeout. A request with the `conditional` mediation waits for the user to select a passkey in an autofill field, which never happens without a user: it is pending until its signal is aborted. The attestation is the `none` attestation, or a packed self attestation when the page asks for an attestation. The `appid`, `appidExclude` and `remoteClientDataJSON` extensions and the related origins are not supported.

## Keyboard layout

`navigator.keyboard.getLayoutMap()` tells the page which character each key of the keyboard produces, for instance to display the shortcuts of a game. It reads the layout of a [KeyboardLayoutProvider](cref:Meziantou.Framework.WebPlatform.Dom.KeyboardLayoutProvider): the key value of each `code` value. Setting its [Layout](cref:Meziantou.Framework.WebPlatform.Dom.KeyboardLayoutProvider.Layout) fires the `layoutchange` event of `navigator.keyboard`:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_KeyboardMap;format=md-fenced-code-block;dedent=true -->
```csharp
var keyboard = new KeyboardLayoutProvider
{
    // The key produced by each key of the keyboard, by code: setting the layout fires the layoutchange event
    Layout = new Dictionary<string, string>(KeyboardLayoutProvider.UsQwerty) { ["KeyQ"] = "a", ["KeyA"] = "q", ["Digit1"] = "&" },
};

var options = new BrowsingContextOptions
{
    KeyboardMap = new KeyboardMapOptions { Provider = keyboard },
};
```
<!-- endref -->

Without provider, the keyboard is a US QWERTY keyboard ([UsQwerty](cref:Meziantou.Framework.WebPlatform.Dom.KeyboardLayoutProvider.UsQwerty)). Only the writing system keys (the letters, the digits and the punctuation) are given to the pages. The frames that their permissions policy does not allow (`keyboard-map`) get a `SecurityError`.

## Encrypted media

Encrypted Media Extensions (`navigator.requestMediaKeySystemAccess()`, `MediaKeys`, `MediaKeySession`, `video.setMediaKeys()`) implement the Clear Key key system (`org.w3.clearkey`): the license request lists the key IDs of the Initialization Data (`keyids`, `cenc` and `webm`), and the license is a JSON Web Key Set that the page gives to `update()`. The commercial key systems (Widevine, PlayReady, FairPlay) are not supported. A configuration is supported when the [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend) of the browsing context plays its MP4 or WebM types; Clear Key supports the `cenc`, `cbcs` and `cbcs-1-9` encryption schemes, the empty robustness, no distinctive identifier, and the `temporary` and `persistent-license` sessions.

The media data comes from the Media Source Extensions: the segment parser of the backend reports the Initialization Data of the initialization segments (each one fires an `encrypted` event at the media element) and how each coded frame is encrypted. The library decrypts the frames with the usable keys of the sessions of the `MediaKeys` of the element (AES-CTR for `cenc`, AES-CBC with its pattern for `cbcs`); the playback stops before a frame whose key no session has, fires `waitingforkey`, and resumes when `update()` provides the key. A frame whose subsamples do not match its data is a decode error. For instance, the parser of an MP4 byte stream reads the `tenc`, `senc` (or `saiz` and `saio`) and `seig` sample group boxes of the fragments:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/MediaSourceTests.cs;region=WebPlatform_EncryptedMediaFrames;format=md-fenced-code-block;dedent=true -->
```csharp
// A frame of a media segment encrypted with the Common Encryption (cenc): AES-CTR on the bytes after the clear header of
// each subsample. The library decrypts it with the keys of the sessions of the MediaKeys of the media element, and the
// playback waits until a session has the key.
byte[] keyId = [0xad, 0x13, 0xf9, 0xea, 0x2b, 0xe6, 0x98, 0xb8, 0x75, 0xf5, 0x04, 0xa8, 0xe3, 0xcc, 0xea, 0x64];
byte[] initializationVector = [0, 0, 0, 0, 0, 0, 0, 1];
byte[] data = new byte[100];
var frame = new MediaCodedFrame(TrackId: 1, PresentationTimestamp: 0, DecodeTimestamp: 0, Duration: 0.04, IsRandomAccessPoint: true)
{
    Encryption = new MediaSampleEncryption(MediaEncryptionScheme.Cenc, keyId, initializationVector, [new MediaSubsample(ClearBytes: 5, ProtectedBytes: 95)]),
    Data = data,
};
```
<!-- endref -->

The `persistent-license` sessions need a configuration whose `persistentState` is `required`. `update()` stores their keys in [MediaKeysStorage](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.MediaKeysStorage), `load()` reads them back in another document, and `remove()` replaces them with a record of license destruction, sent as a `license-release` message until the page gives its acknowledgement to `update()`. The sessions are partitioned by storage key: a document only loads the sessions of its origin, in the same top-level site. A stored session is loaded by one document at a time, until the session is closed or its document is destroyed (a document that holds one is not kept in the back/forward cache). The data contains the keys: a persistent [MediaKeysStorageBackend](cref:Meziantou.Framework.WebPlatform.Dom.MediaKeysStorageBackend) should protect it. The default backend keeps the sessions in memory, up to 64 MiB for each origin ([Quota](cref:Meziantou.Framework.WebPlatform.Dom.InMemoryMediaKeysStorageBackend.Quota)): an `update()` that would exceed it fails with a `QuotaExceededError`.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/Html/MediaSourceTests.cs;region=WebPlatform_EncryptedMediaStorage;format=md-fenced-code-block;dedent=true -->
```csharp
// The persistent-license sessions of Clear Key, shared by the browsing contexts (e.g. a database to keep them between runs)
var storage = new InMemoryMediaKeysStorageBackend();
var options = new BrowsingContextOptions
{
    MediaKeysStorage = storage,
};
```
<!-- endref -->

- `requestMediaKeySystemAccess()` needs a secure context and the `encrypted-media` permissions policy feature (allowed to the same-origin frames by default); a document whose origin is opaque gets a `NotSupportedError`. A prerendering page waits for its activation.
- The Initialization Data and the responses of `update()` are limited to 64 KiB, a key ID to 512 bytes, and the keys to 16 bytes (AES-128). A session has at most 1,024 keys: the keys that several `update()` calls add to a persistent session are stored in a record of up to 1 MiB, which `load()` reads back. The keys never leave the library: the page only sees the key IDs and their statuses.
- The media resources played by URL (without Media Source Extensions) are not decrypted: the backend that plays them has no access to the keys.

## Media session

A page that plays media describes it with `navigator.mediaSession`: the title, the artist, the album and the artwork of the media, whether it plays, its position, and the actions that the media controls of the system can trigger (play, pause, next track...). [SessionChanged](cref:Meziantou.Framework.WebPlatform.Dom.MediaSessionOptions.SessionChanged) gets the [MediaSession](cref:Meziantou.Framework.WebPlatform.Dom.MediaSession) of the page each time it changes:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MediaSession;format=md-fenced-code-block;dedent=true -->
```csharp
string? nowPlaying = null;
MediaSession? session = null;
var options = new BrowsingContextOptions
{
    MediaSession = new MediaSessionOptions
    {
        // Called when the page changes its metadata, its playback state, its position or its action handlers
        SessionChanged = (callbackContext, mediaSession) =>
        {
            session = mediaSession;
            nowPlaying = mediaSession.Metadata is { } metadata ? $"{metadata.Title} - {metadata.Artist} ({mediaSession.PlaybackState})" : null;
        },
    },
};
```
<!-- endref -->

Call [HandleAction](cref:Meziantou.Framework.WebPlatform.Dom.MediaSession.HandleAction) when the user presses a media control: the handler that the page registered with `setActionHandler()` runs from a task, and the method returns false when the page has no handler for the action. The URLs of the artwork are absolute; the library does not fetch the images.

## Audio session

A page tells how its audio mixes with the one of the other applications with `navigator.audioSession.type` (`playback`, `ambient`, `play-and-record`...). Read the type from the [AudioSession](cref:Meziantou.Framework.WebPlatform.Dom.Navigator.AudioSession) of the window, and report the state of the audio session of the platform with [SetState](cref:Meziantou.Framework.WebPlatform.Dom.AudioSession.SetState), which fires the `statechange` event:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_AudioSession;format=md-fenced-code-block;dedent=true -->
```csharp
// The type chosen by the page, and the state given by the platform (statechange event)
var session = document.DefaultView!.Navigator.AudioSession;
Assert.Equal(AudioSessionType.Playback, session.Type);
session.SetState(AudioSessionState.Interrupted);
```
<!-- endref -->

The state is `inactive` until you change it: playing a media element does not activate the session.

## Media capabilities

A page asks `navigator.mediaCapabilities.decodingInfo()` and `encodingInfo()` (in a window or a worker) whether it can play, receive, record or send media with a configuration: a content type, the size and frame rate of the video, the channels of the audio. The library validates the configurations (the promise is rejected with a `TypeError` for a content type that is not valid, a container without a single codec, a codec of the other kind, a member that does not apply to the type...), and the backends of the browsing context answer:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MediaCapabilities;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new BrowsingContextOptions
{
    // Answers navigator.mediaCapabilities.decodingInfo() for the "file" and "media-source" types
    MediaBackend = new WebMMediaBackend(),

    // Answers the "webrtc" types, and the "record" type (what MediaRecorder records)
    MediaCodecs = new Vp8OpusCodecs(),
};
```
<!-- endref -->

- `file` asks [CanPlayType](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend.CanPlayType) of the [MediaBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend): a container with a codec is supported when the answer is [MediaTypeSupport.Probably](cref:Meziantou.Framework.WebPlatform.Media.MediaTypeSupport.Probably), a type of a single codec such as `audio/mpeg` when it is not [MediaTypeSupport.NotSupported](cref:Meziantou.Framework.WebPlatform.Media.MediaTypeSupport.NotSupported). `media-source` also needs a byte stream parser from [CreateSegmentParser](cref:Meziantou.Framework.WebPlatform.Media.MediaBackend.CreateSegmentParser).
- `webrtc` takes the RTP payload formats (`audio/opus`, `audio/PCMU`, `audio/PCMA`, `video/VP8`, `video/VP9`, `video/H264`, `video/AV1`, `video/H265`, with their format parameters such as `profile-id`), converts them to the configurations of the WebCodecs decoders and encoders, and asks the [MediaCodecBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaCodecBackend).
- `record` is what `MediaRecorder` records: VP8 and Opus in WebM or Matroska, when the encoders of the [MediaCodecBackend](cref:Meziantou.Framework.WebPlatform.Media.MediaCodecBackend) support the size, the frame rate and the bitrate.

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_MediaCapabilitiesBackend;format=md-fenced-code-block;dedent=true -->
```csharp
// Plays WebM files with VP8 and Opus, and MP3 files
private sealed class WebMMediaBackend : MediaBackend
{
    public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => mimeType switch
    {
        "video/webm" or "audio/webm" when codecs.Count == 0 => MediaTypeSupport.Maybe,
        "video/webm" or "audio/webm" => codecs.All(codec => codec is "vp8" or "opus" || codec.StartsWith("vp09.", StringComparison.Ordinal)) ? MediaTypeSupport.Probably : MediaTypeSupport.NotSupported,
        "audio/mpeg" => MediaTypeSupport.Probably,
        _ => MediaTypeSupport.NotSupported,
    };

    public override MediaPlayer? CreatePlayer(MediaResource resource) => null;
}
```
<!-- endref -->

Without a backend, nothing is supported. The library has no performance model: a supported configuration is `smooth`, and it is not `powerEfficient`, since the library cannot tell whether a backend uses hardware codecs. A `colorGamut` or a `transferFunction` must match the color space of a VP9 or AV1 codec string (BT.709 when the string does not give it), and a video with HDR metadata (`hdrMetadataType`) is not supported, as the rendering is in sRGB. A configuration with a `keySystemConfiguration` is rejected with a `SecurityError` in a context that is not secure, and with an `InvalidStateError` in a worker; otherwise it is checked by Encrypted Media Extensions (the Clear Key key system, with the media types that the media backend plays): a supported configuration has a `keySystemAccess`, the `MediaKeySystemAccess` that `requestMediaKeySystemAccess()` would give. .NET code calls [DecodingInfo](cref:Meziantou.Framework.WebPlatform.Dom.MediaCapabilities.DecodingInfo) and [EncodingInfo](cref:Meziantou.Framework.WebPlatform.Dom.MediaCapabilities.EncodingInfo) on [Navigator.MediaCapabilities](cref:Meziantou.Framework.WebPlatform.Dom.Navigator.MediaCapabilities).

## Sensors

The sensor objects of the pages (`Accelerometer`, `LinearAccelerationSensor`, `GravitySensor`, `Gyroscope`, `Magnetometer`, `UncalibratedMagnetometer`, `AmbientLightSensor`, `ProximitySensor`, `AbsoluteOrientationSensor` and `RelativeOrientationSensor`) read the sensors of a [DeviceSensorProvider](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorProvider). Add a sensor with [AddSensor](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorProvider.AddSensor), then push its readings with [Update](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensor.Update):

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_Sensors;format=md-fenced-code-block;dedent=true -->
```csharp
var sensors = new DeviceSensorProvider();

// The accelerometer of the device: Update() makes a new reading available to the sensor objects of the documents
var accelerometer = sensors.AddSensor(DeviceSensorType.Accelerometer);

var permissions = new PermissionStore();
permissions.SetState("accelerometer", PermissionState.Granted);
var options = new BrowsingContextOptions
{
    Sensors = new DeviceSensorsOptions { Provider = sensors },
    Permissions = permissions,
};
```
<!-- endref -->

The readings are created with the factory method of the shape of the sensor: [FromXyz](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorReading.FromXyz) for the motion sensors and the magnetometer, [FromIlluminance](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorReading.FromIlluminance), [FromProximity](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorReading.FromProximity), [FromUncalibratedMagnetometer](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorReading.FromUncalibratedMagnetometer) and [FromEulerAngles](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensorReading.FromEulerAngles) for the orientation sensors. A provider can be shared by several browsing contexts, and `Update` can be called from any thread.

`start()` asks for the permissions of the sensor (`accelerometer`, `gyroscope`, `magnetometer` or `ambient-light-sensor`) and fires the `error` event with a `NotAllowedError` when one is denied, or with a `NotReadableError` when the device has no working sensor of the type. Chromium grants these permissions without asking the user: to do the same, grant them in the permission store. The constructors throw a `SecurityError` in the frames that their permissions policy does not allow.

The pages get the readings as in a browser:

- The `reading` event is fired at most at the frequency the page asked for (5 Hz by default), clamped to the bounds of the sensor (1 Hz to 60 Hz by default). [RequestedSamplingFrequency](cref:Meziantou.Framework.WebPlatform.Dom.DeviceSensor.RequestedSamplingFrequency) is the highest frequency the started sensors ask for.
- The values are rounded to limit the fingerprinting: the accelerations to 0.1 m/s², the angular velocities to 0.1 deg/s (as Chromium), and the illuminance to 50 lux, whose changes of less than 25 lux are discarded.
- A hidden page, or a frame that is not same origin with the focused frame, gets no reading: the latest one is delivered when it becomes visible or focused.

## Device orientation and motion

The `deviceorientation`, `deviceorientationabsolute` and `devicemotion` events read the same provider: the relative orientation sensor (or the absolute one when the device has no relative orientation sensor), the absolute orientation sensor, and the linear acceleration sensor, the accelerometer and the gyroscope:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_DeviceOrientation;format=md-fenced-code-block;dedent=true -->
```csharp
var sensors = new DeviceSensorProvider();

// The deviceorientation event reads the relative orientation sensor, as Euler angles in degrees
var orientation = sensors.AddSensor(DeviceSensorType.RelativeOrientation);
```
<!-- endref -->

As in Chromium, the first event is fired when the page adds a listener, then the orientation events are fired when the orientation changes and the motion events every 16 ms while the sensors get new readings. The angles are rounded to 0.1 degree, the accelerations to 0.1 m/s² and the rotation rates to 0.1 deg/s. Without a working sensor, or without the `accelerometer` and `gyroscope` permissions, the first event is fired with null values. A hidden page gets no event. `DeviceOrientationEvent.requestPermission()` and `DeviceMotionEvent.requestPermission()` resolve with the state of the permissions, and need a user activation when a permission would prompt the user.

## Protocol handlers

`navigator.registerProtocolHandler()` asks the user to register a page as the handler of a scheme (e.g. `mailto` or `web+soup`). [RequestRegistration](cref:Meziantou.Framework.WebPlatform.Dom.ProtocolHandlerOptions.RequestRegistration) answers for the user, and the accepted handlers are stored in [Registry](cref:Meziantou.Framework.WebPlatform.Dom.ProtocolHandlerOptions.Registry), which the browsing contexts that share the options share:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/HostDeviceApisTests.cs;region=WebPlatform_ProtocolHandlers;format=md-fenced-code-block;dedent=true -->
```csharp
// The handlers registered by navigator.registerProtocolHandler() when the user accepts them
var protocolHandlers = new ProtocolHandlerOptions
{
    RequestRegistration = registration => registration.Scheme == "web+soup",
};
var options = new BrowsingContextOptions { ProtocolHandlers = protocolHandlers };
```
<!-- endref -->

A navigation to a URL of a registered scheme navigates to the URL of the last registered handler, in which the first `%s` is replaced with the percent-encoded URL (`web+soup:chicken` navigates to `soup?url=web%2Bsoup%3Achicken`), and `navigator.unregisterProtocolHandler()` removes the handler. As the `Set RPH Registration Mode` WebDriver command, [ProtocolHandlerAutomationMode](cref:Meziantou.Framework.WebPlatform.Dom.Document.ProtocolHandlerAutomationMode) makes a document accept or reject its registrations without asking. Without the option, the handlers are not registered, and the URLs whose scheme is not a fetch scheme are handed off to external software: the navigation does nothing.
