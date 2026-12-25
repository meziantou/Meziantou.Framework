using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Media;
using Meziantou.Framework.WebPlatform.Scripting;
using Meziantou.Framework.WebPlatform.Tests.Scripting;
using Meziantou.Framework.WebPlatform.WebCodecs;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Tests.JavaScript;

/// <summary>
/// The APIs whose behavior depends on the device, implemented by the callbacks of <see cref="BrowsingContextOptions"/>:
/// Web Share (https://w3c.github.io/web-share/), Vibration (https://w3c.github.io/vibration/), Geolocation
/// (https://w3c.github.io/geolocation/), Notifications (https://notifications.spec.whatwg.org/), Badging
/// (https://w3c.github.io/badging/), Battery Status (https://w3c.github.io/battery/), Screen Wake Lock
/// (https://w3c.github.io/screen-wake-lock/), Keyboard Lock (https://wicg.github.io/keyboard-lock/), Screen Orientation
/// (https://w3c.github.io/screen-orientation/), VirtualKeyboard (https://w3c.github.io/virtual-keyboard/), the viewport
/// segments (https://drafts.csswg.org/css-viewport/#viewport-segments), Keyboard Map (https://wicg.github.io/keyboard-map/),
/// Media Session (https://w3c.github.io/mediasession/), Page Lifecycle (https://wicg.github.io/page-lifecycle/), Compute
/// Pressure (https://w3c.github.io/compute-pressure/), Idle Detection (https://wicg.github.io/idle-detection/), Device
/// Posture (https://w3c.github.io/device-posture/), Network Information (https://wicg.github.io/netinfo/), Device Memory
/// (https://www.w3.org/TR/device-memory/), Global Privacy Control (https://w3c.github.io/gpc/), the early detection of
/// input events (https://wicg.github.io/is-input-pending/), the sensors (https://w3c.github.io/sensors/), the device
/// orientation and motion events (https://w3c.github.io/deviceorientation/), WebUSB (https://usb.spec.whatwg.org/), Web
/// Bluetooth (https://bluetooth.spec.whatwg.org/), Window Management (https://w3c.github.io/window-management/), Web Serial
/// (https://serial.spec.whatwg.org/), WebHID (https://hid.spec.whatwg.org/), Web MIDI (https://webaudio.github.io/web-midi-api/),
/// Presentation (https://w3c.github.io/presentation-api/), Remote Playback (https://w3c.github.io/remote-playback/), Web Speech
/// (https://webaudio.github.io/web-speech-api/) and Contact Picker (https://w3c.github.io/contact-picker/).
/// </summary>
public sealed class HostDeviceApisTests : IDisposable
{
    private readonly BrowsingContextScope _contexts = new();
    private readonly List<ScriptError> _errors = [];
    private readonly ScriptEngine _engine = TestScriptEngines.Create();

    public void Dispose()
    {
        _contexts.Dispose();
        TestScriptEngines.Dispose(_engine);
    }

    private Document Load(string html, BrowsingContextOptions? options = null, string url = "https://example.com/")
    {
        options ??= new BrowsingContextOptions();
        var context = _contexts.Create(new BrowsingContextOptions
        {
            ScriptEngine = _engine,
            UnhandledScriptError = (_, error) => _errors.Add(error),
            Permissions = options.Permissions,
            RequestPermission = options.RequestPermission,
            Share = options.Share,
            Vibrate = options.Vibrate,
            Geolocation = options.Geolocation,
            MediaCapture = options.MediaCapture,
            ImageCapture = options.ImageCapture,
            MediaBackend = options.MediaBackend,
            MediaCodecs = options.MediaCodecs,
            BackForwardCacheSize = options.BackForwardCacheSize,
            ShowNotification = options.ShowNotification,
            CloseNotification = options.CloseNotification,
            Badging = options.Badging,
            BatteryStatus = options.BatteryStatus,
            WakeLock = options.WakeLock,
            KeyboardLock = options.KeyboardLock,
            NetworkInformation = options.NetworkInformation,
            GlobalPrivacyControl = options.GlobalPrivacyControl,
            ClientHints = options.ClientHints,
            ComputePressure = options.ComputePressure,
            IdleDetection = options.IdleDetection,
            DevicePosture = options.DevicePosture,
            Gamepads = options.Gamepads,
            Usb = options.Usb,
            Bluetooth = options.Bluetooth,
            Screens = options.Screens,
            Serial = options.Serial,
            Hid = options.Hid,
            Midi = options.Midi,
            Presentation = options.Presentation,
            Speech = options.Speech,
            Contacts = options.Contacts,
            Nfc = options.Nfc,
            WebAuthentication = options.WebAuthentication,
            UserAgentUI = options.UserAgentUI,
            Sensors = options.Sensors,
            ScreenOrientation = options.ScreenOrientation,
            VirtualKeyboard = options.VirtualKeyboard,
            ViewportSegments = options.ViewportSegments,
            KeyboardMap = options.KeyboardMap,
            MediaSession = options.MediaSession,
            DocumentLoader = options.DocumentLoader,
            PendingInput = options.PendingInput,
            ProtocolHandlers = options.ProtocolHandlers,
            UserPromptHandler = options.UserPromptHandler,
            TimeProvider = options.TimeProvider,
            Features = options.Features,
        });

        var document = context.Navigate(url, _ => html);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document;
    }

    private string Run(Document document, string? script = null)
    {
        if (script is not null)
        {
            TestScriptEngines.Evaluate(_engine, document.DefaultView!, script);
        }

        _contexts.EventLoop.RunUntilIdle();
        Assert.Empty(_errors);
        return document.Title;
    }

    private async Task<string> RunAsync(Document document, string? script = null)
    {
        if (script is not null)
        {
            TestScriptEngines.Evaluate(_engine, document.DefaultView!, script);
        }

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await _contexts.EventLoop.RunUntilIdleAsync(timeout.Token);
        Assert.Empty(_errors);
        return document.Title;
    }

    /// <summary>Runs a script in <paramref name="document"/>, then the event loops of both documents until they are idle.</summary>
    private async Task<string> RunBothAsync(Document document, Document other, string script)
    {
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, script);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (var i = 0; i < 3; i++)
        {
            await document.BrowsingContext!.EventLoop.RunUntilIdleAsync(timeout.Token);
            await other.BrowsingContext!.EventLoop.RunUntilIdleAsync(timeout.Token);
        }

        Assert.Empty(_errors);
        return document.Title;
    }

    /// <summary>Gives the window transient (and sticky) activation, as an activation triggering input event of the user does.</summary>
    private static void Activate(Document document) => Window.NotifyActivation(document);

    private const string ShareScript = "window.go = data => navigator.share(data).then(() => document.title = 'shared', e => document.title = e.name);";

    // Web Share

    [Fact]
    public void Share_WithoutHandler_IsRejectedWithAbortError()
    {
        var document = Load("<script>" + ShareScript + "</script>");
        Activate(document);

        Assert.Equal("AbortError", Run(document, "go({ title: 'title' })"));
    }

    [Fact]
    public void Share_CallsTheHandlerWithTheValidatedData()
    {
        #region WebPlatform_Share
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
        #endregion

        var document = Load("<script>" + ShareScript + "</script>", options);
        Activate(document);

        Assert.Equal("shared", Run(document, "go({ title: 'title', text: 'text', url: 'page?q=1', files: [new File(['x'], 'a.txt')] })"));
        Assert.Equal(["title|text|https://example.com/page?q=1|1"], shared);
        Assert.False(document.DefaultView!.HasTransientActivation);
    }

    [Fact]
    public void Share_CanceledByTheUser_IsRejectedWithAbortError()
    {
        var document = Load("<script>" + ShareScript + "</script>", new BrowsingContextOptions { Share = (_, _) => ValueTask.FromResult(false) });
        Activate(document);

        Assert.Equal("AbortError", Run(document, "go({ text: 'text' })"));
    }

    [Fact]
    public async Task Share_AsynchronousHandler_SettlesThePromiseWhenTheTaskCompletes()
    {
        var document = Load("<script>" + ShareScript + "</script>", new BrowsingContextOptions
        {
            Share = async (_, _) =>
            {
                await Task.Delay(10);
                return true;
            },
        });
        Activate(document);

        Assert.Equal("shared", await RunAsync(document, "go({ text: 'text' })"));
    }

    [Fact]
    public void Share_FailingHandler_IsRejectedWithDataError()
    {
        var document = Load("<script>" + ShareScript + "</script>", new BrowsingContextOptions { Share = (_, _) => ValueTask.FromException<bool>(new InvalidOperationException("failed")) });
        Activate(document);

        Assert.Equal("DataError", Run(document, "go({ text: 'text' })"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Share_FailingHandler_DoesNotExposeTheMessageOfTheException(bool asynchronous)
    {
        var document = Load("<p>", new BrowsingContextOptions
        {
            Share = asynchronous
                ? async (_, _) =>
                {
                    await Task.Delay(1);
                    throw new InvalidOperationException(@"C:\host\share.dll is missing");
                }
                : (_, _) => throw new InvalidOperationException(@"C:\host\share.dll is missing"),
        });
        Activate(document);

        Assert.Equal("DataError|The share failed", await RunAsync(document, "navigator.share({ text: 'text' }).catch(e => document.title = e.name + '|' + e.message)"));
    }

    [Fact]
    public void Share_WithoutUserActivation_IsRejectedWithNotAllowedError()
    {
        var calls = 0;
        var document = Load("<script>" + ShareScript + "go({ text: 'text' });</script>", new BrowsingContextOptions { Share = (_, _) => ValueTask.FromResult(++calls > 0) });

        Assert.Equal("NotAllowedError", Run(document));
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Share_InvalidData_IsRejectedWithTypeError()
    {
        var document = Load("<script>" + ShareScript + "</script>", new BrowsingContextOptions { Share = (_, _) => ValueTask.FromResult(true) });
        Activate(document);

        Assert.Equal("TypeError", Run(document, "go({ url: 'data:text/plain,x' })"));
    }

    [Fact]
    public void Share_WhileAShareIsInProgress_IsRejectedWithInvalidStateError()
    {
        var pending = new TaskCompletionSource<bool>();
        var document = Load("<script>window.results = [];</script>", new BrowsingContextOptions { Share = (_, _) => new ValueTask<bool>(pending.Task) });
        Activate(document);
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "navigator.share({ text: 'a' }).then(() => results.push('first'))");
        Activate(document);

        Run(document, "navigator.share({ text: 'b' }).catch(e => document.title = e.name)");
        Assert.Equal("InvalidStateError", document.Title);
        pending.SetResult(true);
    }

    [Fact]
    public void CanShare_ValidatesTheData()
    {
        var document = Load("""
            <script>
              document.title = [
                navigator.canShare(), navigator.canShare({}), navigator.canShare({ url: 'data:text/plain,x' }), navigator.canShare({ url: 'https://[' }),
                navigator.canShare({ text: 'x' }), navigator.canShare({ url: 'page' }), navigator.canShare({ files: [] }), navigator.canShare({ files: [new File(['x'], 'a.txt')] }),
              ].join();
            </script>
            """);

        Assert.Equal("false,false,false,false,true,true,false,true", Run(document));
    }

    [Fact]
    public void Share_IsOnlyExposedToTheSecureContexts()
    {
        var document = Load("<script>document.title = ['share' in navigator, 'canShare' in navigator].join();</script>", url: "http://example.com/");

        Assert.Equal("false,false", Run(document));
    }

    // Vibration

    [Fact]
    public void Vibrate_WithoutStickyActivation_ReturnsFalse()
    {
        var patterns = new List<string>();
        var document = Load("<script>document.title = navigator.vibrate(100);</script>", new BrowsingContextOptions { Vibrate = (_, pattern) => patterns.Add(string.Join(',', pattern)) });

        Assert.Equal("false", Run(document));
        Assert.Empty(patterns);
    }

    [Fact]
    public void Vibrate_WithoutHandler_ReturnsTrue()
    {
        var document = Load("<p>");
        Activate(document);

        Assert.Equal("true", Run(document, "document.title = navigator.vibrate(100)"));
    }

    [Fact]
    public void Vibrate_NormalizesThePattern()
    {
        #region WebPlatform_Vibrate
        var patterns = new List<string>();
        var options = new BrowsingContextOptions
        {
            // The durations alternate between the vibrations and the pauses; an empty pattern cancels the vibration
            Vibrate = (callbackContext, pattern) => patterns.Add(string.Join(',', pattern.Select(duration => duration.TotalMilliseconds))),
        };
        #endregion

        var document = Load("<p>", options);
        Activate(document);

        Assert.Equal("true,true", Run(document, "document.title = [navigator.vibrate(50), navigator.vibrate([100, 200, 20000, 50])].join()"));
        Assert.Equal(["50", "100,200,10000"], patterns);
    }

    [Fact]
    public void Vibrate_PatternOfZeros_CancelsTheVibration()
    {
        var patterns = new List<string>();
        var document = Load("<p>", new BrowsingContextOptions { Vibrate = (_, pattern) => patterns.Add(string.Join(',', pattern.Select(duration => duration.TotalMilliseconds))) });
        Activate(document);

        Run(document, "navigator.vibrate(10000); navigator.vibrate([0, 100]); navigator.vibrate([]);");

        Assert.Equal(["10000", ""], patterns);
    }

    [Fact]
    public void Vibrate_DocumentHidden_CancelsTheVibration()
    {
        var patterns = new List<string>();
        var document = Load("<p>", new BrowsingContextOptions { Vibrate = (_, pattern) => patterns.Add(string.Join(',', pattern.Select(duration => duration.TotalMilliseconds))) });
        Activate(document);
        Run(document, "navigator.vibrate(10000)");

        document.BrowsingContext!.IsVisible = false;
        Run(document);
        Run(document, "document.title = navigator.vibrate(100)");

        Assert.Equal(["10000", ""], patterns);
        Assert.Equal("false", document.Title);
    }

    [Fact]
    public void Vibrate_InvalidPattern_ThrowsTypeError()
    {
        var document = Load("<script>try { navigator.vibrate(); } catch (e) { document.title = e.name; }</script>");

        Assert.Equal("TypeError", Run(document));
    }

    // Geolocation

    private const string GeolocationScript = """
        window.log = [];
        window.onPosition = p => log.push('position ' + p.coords.latitude + ',' + p.coords.longitude + ',' + p.coords.accuracy + ',' + p.coords.altitude + ',' + (p.timestamp > 0));
        window.onError = e => log.push('error ' + e.code + ' ' + (e.code === GeolocationPositionError.PERMISSION_DENIED ? 'PERMISSION_DENIED' : e.code === e.POSITION_UNAVAILABLE ? 'POSITION_UNAVAILABLE' : 'TIMEOUT'));
        window.done = () => document.title = log.join('|');
        """;

    private static PermissionStore GrantedPermissions(string name)
    {
        var permissions = new PermissionStore();
        permissions.SetState(name, PermissionState.Granted);
        return permissions;
    }

    [Fact]
    public void GetCurrentPosition_WithoutPermission_IsDenied()
    {
        var provider = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) };
        var document = Load("<script>" + GeolocationScript + "navigator.geolocation.getCurrentPosition(onPosition, onError);</script>", new BrowsingContextOptions { Geolocation = provider });

        Assert.Equal("error 1 PERMISSION_DENIED", Run(document, "done()"));
    }

    [Fact]
    public void GetCurrentPosition_ReturnsThePositionOfTheProvider()
    {
        #region WebPlatform_Geolocation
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
        #endregion

        var document = Load("<script>" + GeolocationScript + "navigator.geolocation.getCurrentPosition(onPosition, onError);</script>", options);

        Assert.Equal("position 48.8584,2.2945,10,35,true", Run(document, "done()"));
    }

    [Fact]
    public void GetCurrentPosition_PositionCanBeSerialized()
    {
        var document = Load("""
            <script>
              navigator.geolocation.getCurrentPosition(p => {
                const json = p.toJSON();
                document.title = JSON.stringify(json.coords) + ':' + (json.timestamp === p.timestamp) + ':' + (p.coords instanceof GeolocationCoordinates) + ':' + (p instanceof GeolocationPosition);
              });
            </script>
            """, new BrowsingContextOptions { Geolocation = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) { Speed = 0, Heading = 90 } }, Permissions = GrantedPermissions("geolocation") });

        Assert.Equal("""{"accuracy":3,"latitude":1,"longitude":2,"altitude":null,"altitudeAccuracy":null,"heading":null,"speed":0}:true:true:true""", Run(document));
    }

    [Fact]
    public void GetCurrentPosition_WithoutProvider_IsUnavailable()
    {
        var document = Load("<script>" + GeolocationScript + "navigator.geolocation.getCurrentPosition(onPosition, onError);</script>", new BrowsingContextOptions { Permissions = GrantedPermissions("geolocation") });

        Assert.Equal("error 2 POSITION_UNAVAILABLE", Run(document, "done()"));
    }

    [Fact]
    public void GetCurrentPosition_AsksThePermissionOnce()
    {
        var requests = new List<string>();
        var permissions = new PermissionStore();
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions
        {
            Permissions = permissions,
            Geolocation = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) },
            RequestPermission = (callbackContext, name) =>
            {
                requests.Add(name + " " + callbackContext.Document!.Url);
                return PermissionState.Granted;
            },
        });

        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");
        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");
        Run(document, "navigator.permissions.query({ name: 'geolocation' }).then(s => log.push(s.state))");

        Assert.Equal("position 1,2,3,null,true|position 1,2,3,null,true|granted", Run(document, "done()"));
        Assert.Equal(["geolocation https://example.com/"], requests);
        Assert.Equal(PermissionState.Granted, permissions.GetState("geolocation", "https://example.com"));
    }

    [Fact]
    public void GetCurrentPosition_PermissionDeniedByTheUser_IsNotAskedAgain()
    {
        var requests = 0;
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions
        {
            Geolocation = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) },
            RequestPermission = (_, _) =>
            {
                requests++;
                return PermissionState.Denied;
            },
        });

        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");
        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");

        Assert.Equal("error 1 PERMISSION_DENIED|error 1 PERMISSION_DENIED", Run(document, "done()"));
        Assert.Equal(1, requests);
    }

    [Fact]
    public void GetCurrentPosition_InsecureContext_IsDenied()
    {
        var document = Load("<script>" + GeolocationScript + "navigator.geolocation.getCurrentPosition(onPosition, onError);</script>", new BrowsingContextOptions
        {
            Geolocation = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) },
            Permissions = GrantedPermissions("geolocation"),
        }, url: "http://example.com/");

        Assert.Equal("error 1 PERMISSION_DENIED", Run(document, "done()"));
    }

    [Fact]
    public void GetCurrentPosition_TimeoutZero_FailsUnlessACachedPositionIsRecentEnough()
    {
        var provider = new GeolocationProvider { Position = new GeolocationReading(1, 2, 3) };
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions { Geolocation = provider, Permissions = GrantedPermissions("geolocation") });

        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError, { timeout: 0 })");
        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");
        provider.Position = new GeolocationReading(4, 5, 6);
        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError, { timeout: 0, maximumAge: 60000 })");

        Assert.Equal("error 3 TIMEOUT|position 1,2,3,null,true|position 1,2,3,null,true", Run(document, "done()"));
    }

    [Fact]
    public async Task GetCurrentPosition_SlowProvider_TimesOut()
    {
        var clock = new FakeTimeProvider();
        var provider = new SlowGeolocationProvider();
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions { Geolocation = provider, Permissions = GrantedPermissions("geolocation"), TimeProvider = clock });

        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError, { timeout: 50 })");
        Assert.Equal("", Run(document, "done()"));

        clock.Advance(TimeSpan.FromMilliseconds(50));
        await RunAsync(document);

        Assert.Equal("error 3 TIMEOUT", Run(document, "done()"));

        // The provider observes the cancellation on another thread, possibly after the error callback
        await provider.Canceled.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetCurrentPosition_ProviderCanceledByTheTimeoutBeforeItStarts_TimesOut(bool throwSynchronously)
    {
        var clock = new FakeTimeProvider();
        var provider = new LateGeolocationProvider(clock, throwSynchronously);
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions { Geolocation = provider, Permissions = GrantedPermissions("geolocation"), TimeProvider = clock });

        Run(document, "navigator.geolocation.getCurrentPosition(onPosition, onError, { timeout: 50 })");

        Assert.Equal("error 3 TIMEOUT", Run(document, "done()"));
    }

    [Fact]
    public async Task GetCurrentPosition_AsynchronousProvider()
    {
        var document = Load("<script>" + GeolocationScript + "</script>", new BrowsingContextOptions { Geolocation = new DelayedGeolocationProvider(), Permissions = GrantedPermissions("geolocation") });

        await RunAsync(document, "navigator.geolocation.getCurrentPosition(onPosition, onError)");

        Assert.Equal("position 7,8,9,null,true", Run(document, "done()"));
    }

    [Fact]
    public void WatchPosition_IsUpdatedWhenThePositionChanges()
    {
        var provider = new GeolocationProvider { Position = new GeolocationReading(1, 1, 1) };
        var document = Load("<script>" + GeolocationScript + "window.id = navigator.geolocation.watchPosition(onPosition, onError);</script>", new BrowsingContextOptions { Geolocation = provider, Permissions = GrantedPermissions("geolocation") });

        provider.Position = new GeolocationReading(2, 2, 2);
        Run(document);
        provider.Position = null;
        Run(document);
        Run(document, "navigator.geolocation.clearWatch(id)");
        provider.Position = new GeolocationReading(3, 3, 3);

        Assert.Equal("position 1,1,1,null,true|position 2,2,2,null,true|error 2 POSITION_UNAVAILABLE", Run(document, "done() + ':' + (id > 0)"));
    }

    [Fact]
    public void WatchPosition_HiddenDocument_GetsThePositionWhenItBecomesVisible()
    {
        var provider = new GeolocationProvider { Position = new GeolocationReading(1, 1, 1) };
        var document = Load("<script>" + GeolocationScript + "navigator.geolocation.watchPosition(onPosition, onError);</script>", new BrowsingContextOptions { Geolocation = provider, Permissions = GrantedPermissions("geolocation") });
        var context = document.BrowsingContext!;

        context.IsVisible = false;
        Run(document);
        provider.Position = new GeolocationReading(2, 2, 2);
        Run(document);
        Assert.Equal("position 1,1,1,null,true", Run(document, "done()"));

        context.IsVisible = true;
        Run(document);
        Assert.Equal("position 1,1,1,null,true|position 2,2,2,null,true", Run(document, "done()"));
    }

    private sealed class SlowGeolocationProvider : GeolocationProvider
    {
        private readonly TaskCompletionSource _canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Canceled => _canceled.Task;

        public override async ValueTask<GeolocationReading?> GetPositionAsync(GeolocationRequest request, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                _canceled.TrySetResult();
                throw;
            }

            return null;
        }
    }

    /// <summary>A provider that is called once the timeout elapsed, as on a busy machine, and observes the cancellation.</summary>
    private sealed class LateGeolocationProvider(FakeTimeProvider clock, bool throwSynchronously) : GeolocationProvider
    {
        public override ValueTask<GeolocationReading?> GetPositionAsync(GeolocationRequest request, CancellationToken cancellationToken)
        {
            clock.Advance(TimeSpan.FromMilliseconds(50));
            if (throwSynchronously)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            return ValueTask.FromCanceled<GeolocationReading?>(cancellationToken);
        }
    }

    private sealed class DelayedGeolocationProvider : GeolocationProvider
    {
        public override async ValueTask<GeolocationReading?> GetPositionAsync(GeolocationRequest request, CancellationToken cancellationToken)
        {
            await Task.Delay(10, cancellationToken);
            return new GeolocationReading(7, 8, 9);
        }
    }

    // Notifications

    [Fact]
    public void Notification_WithoutPermission_FiresError()
    {
        var shown = 0;
        var document = Load("""
            <script>
              const n = new Notification('title');
              n.onshow = () => document.title = 'show';
              n.onerror = () => document.title = 'error:' + Notification.permission;
            </script>
            """, new BrowsingContextOptions { ShowNotification = (_, _) => shown++ });

        Assert.Equal("error:default", Run(document));
        Assert.Equal(0, shown);
    }

    [Fact]
    public void Notification_RequestPermission_AsksTheUser()
    {
        var requests = 0;
        var permissions = new PermissionStore();
        var document = Load("""
            <script>
              Notification.requestPermission(p => document.title = 'callback:' + p)
                .then(p => Notification.requestPermission())
                .then(p => document.title += ',promise:' + p + ',' + Notification.permission);
            </script>
            """, new BrowsingContextOptions
        {
            Permissions = permissions,
            RequestPermission = (_, name) =>
            {
                requests++;
                return name == "notifications" ? PermissionState.Granted : PermissionState.Denied;
            },
        });

        Assert.Equal("callback:granted,promise:granted,granted", Run(document));
        Assert.Equal(1, requests);
        Assert.Equal(PermissionState.Granted, permissions.GetState("notifications", "https://example.com"));
    }

    [Fact]
    public void Notification_RequestPermissionWithoutHandler_IsDenied()
    {
        var document = Load("<script>Notification.requestPermission().then(p => document.title = p + ',' + Notification.permission);</script>");

        Assert.Equal("denied,default", Run(document));
    }

    [Fact]
    public void Notification_IsShownByTheHost()
    {
        #region WebPlatform_Notifications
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
        #endregion

        var document = Load("""
            <script>
              const n = new Notification('title', { body: 'body', tag: 'tag', icon: 'icon.png', lang: 'fr', dir: 'rtl', data: { value: 42 }, timestamp: 1000 });
              n.onshow = () => document.title = ['show', n.title, n.body, n.tag, n.icon, n.image, n.lang, n.dir, n.data.value, n.data === n.data, n.timestamp, n.silent, n.renotify, n.actions.length, Notification.maxActions].join();
            </script>
            """, options);

        Assert.Equal("show,title,body,tag,https://example.com/icon.png,,fr,rtl,42,true,1000,,false,0,2", Run(document));
        var notification = Assert.Single(notifications);
        Assert.Equal("title", notification.Title);
        Assert.Equal("body", notification.Body);
        Assert.True(notification.IsShown);
    }

    [Fact]
    public void Notification_ClickAndDismissFromTheHost()
    {
        var notifications = new List<Notification>();
        var closed = 0;
        var document = Load("""
            <script>
              window.log = [];
              const n = new Notification('title');
              n.onclick = e => log.push('click ' + e.cancelable);
              n.onclose = () => log.push('close');
            </script>
            """, new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("notifications"),
            ShowNotification = (_, notification) => notifications.Add(notification),
            CloseNotification = (_, _) => closed++,
        });

        var notification = Assert.Single(notifications);
        notification.Click();
        notification.Dismiss();
        notification.Dismiss();
        Run(document);

        Assert.Equal("click true,close", Run(document, "document.title = log.join()"));
        Assert.False(notification.IsShown);
        Assert.Equal(0, closed);
    }

    [Fact]
    public void Notification_CloseFromTheScript_RemovesItFromTheHost()
    {
        var closed = new List<string>();
        var document = Load("""
            <script>
              const n = new Notification('title');
              n.onshow = () => n.close();
              n.onclose = () => document.title = 'close';
            </script>
            """, new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("notifications"),
            CloseNotification = (_, notification) => closed.Add(notification.Title),
        });

        Assert.Equal("close", Run(document));
        Assert.Equal(["title"], closed);
    }

    [Fact]
    public void Notification_SameTag_ReplacesTheNotification()
    {
        var events = new List<string>();
        var document = Load("""
            <script>
              const first = new Notification('first', { tag: 'tag' });
              first.onclose = () => document.title += 'first closed;';
              first.onshow = () => new Notification('second', { tag: 'tag' }).onshow = () => document.title += 'second shown;';
            </script>
            """, new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("notifications"),
            ShowNotification = (_, notification) => events.Add("show " + notification.Title),
            CloseNotification = (_, notification) => events.Add("close " + notification.Title),
        });

        Assert.Equal("first closed;second shown;", Run(document));
        Assert.Equal(["show first", "close first", "show second"], events);
    }

    [Fact]
    public void Notification_SameTag_DoesNotReplaceTheNotificationOfAnotherOpaqueOrigin()
    {
        var events = new List<string>();
        var context = Load("", new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("notifications"),
            ShowNotification = (_, notification) => events.Add("show " + notification.Title),
            CloseNotification = (_, notification) => events.Add("close " + notification.Title),
        }).BrowsingContext!;

        // Each document of a sandboxed response has its own opaque origin
        foreach (var title in (string[])["first", "second"])
        {
            context.Navigate("https://example.com/" + title, _ => new DocumentResource($"<script>new Notification('{title}', {{ tag: 'tag' }});</script>")
            {
                Headers = [new("Content-Security-Policy", "sandbox allow-scripts")],
            });
            _contexts.EventLoop.RunUntilIdle();
            Assert.True(context.Document.Origin.IsOpaque);
        }

        Assert.Empty(_errors);
        Assert.Equal(["show first", "show second"], events);
    }

    [Fact]
    public void Notification_InvalidOptions_ThrowTypeError()
    {
        var document = Load("""
            <script>
              const errors = [];
              try { new Notification('t', { actions: [{ action: 'a', title: 'A' }] }); } catch (e) { errors.push(e.name); }
              try { new Notification('t', { renotify: true }); } catch (e) { errors.push(e.name); }
              document.title = errors.join();
            </script>
            """);

        Assert.Equal("TypeError,TypeError", Run(document));
    }

    // Badging

    private const string BadgeScript = "window.go = p => p.then(() => document.title = 'ok', e => document.title = e.name);";

    [Fact]
    public void SetAppBadge_CallsTheHost()
    {
        #region WebPlatform_Badging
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
        #endregion

        var document = Load("<script>" + BadgeScript + "</script>", options);

        Assert.Equal("ok", Run(document, "go(navigator.setAppBadge(3).then(() => navigator.setAppBadge()).then(() => navigator.setAppBadge(0)).then(() => navigator.clearAppBadge()))"));
        Assert.Equal(["3", "flag", "nothing", "nothing"], badges);
    }

    [Fact]
    public void SetAppBadge_WithoutHandler_Resolves()
    {
        var document = Load("<script>" + BadgeScript + "</script>");

        Assert.Equal("ok", Run(document, "go(navigator.setAppBadge(1))"));
    }

    [Fact]
    public void SetAppBadge_InvalidValue_IsRejectedWithTypeError()
    {
        var document = Load("<script>" + BadgeScript + "</script>");

        Assert.Equal("TypeError", Run(document, "go(navigator.setAppBadge(-1))"));
    }

    [Fact]
    public void SetAppBadge_RequiresNotificationsPermission()
    {
        var badges = new List<AppBadge>();
        var document = Load("<script>" + BadgeScript + "</script>", new BrowsingContextOptions
        {
            Badging = new BadgingOptions { SetBadge = (_, badge) => badges.Add(badge), RequiresNotificationsPermission = true },
        });

        Assert.Equal("NotAllowedError", Run(document, "go(navigator.setAppBadge(1))"));
        Assert.Empty(badges);
    }

    [Fact]
    public void SetAppBadge_NotFullyActive_IsRejectedWithInvalidStateError()
    {
        var document = Load("""
            <iframe srcdoc="<p>"></iframe>
            <script>
              window.onload = () => {
                const frame = document.querySelector('iframe');
                const navigator = frame.contentWindow.navigator;
                frame.remove();
                navigator.setAppBadge(1).catch(e => document.title = e.name);
              };
            </script>
            """);

        Assert.Equal("InvalidStateError", Run(document));
    }

    // Battery Status

    private const string BatteryScript = """
        window.log = [];
        window.describe = b => [b.charging, b.chargingTime, b.dischargingTime, b.level].join(',');
        navigator.getBattery().then(b => {
          window.battery = b;
          log.push(describe(b));
          for (const type of ['chargingchange', 'chargingtimechange', 'dischargingtimechange', 'levelchange'])
            b.addEventListener(type, () => log.push(type));
        });
        window.done = () => document.title = log.join('|');
        """;

    [Fact]
    public void GetBattery_WithoutProvider_ReportsAFullBatteryThatIsPluggedIn()
    {
        var document = Load("<script>" + BatteryScript + "</script>");

        Assert.Equal("true,0,Infinity,1", Run(document, "done()"));
    }

    [Fact]
    public void GetBattery_ReadsTheProvider()
    {
        #region WebPlatform_BatteryStatus
        var battery = new BatteryStatusProvider
        {
            // The battery of the device: setting the status updates the BatteryManager objects, which fire their change events
            Status = new BatteryStatus { Charging = false, Level = 0.5, ChargingTime = null, DischargingTime = TimeSpan.FromHours(2) },
        };

        var options = new BrowsingContextOptions
        {
            BatteryStatus = new BatteryStatusOptions { Provider = battery },
        };
        #endregion

        var document = Load("<script>" + BatteryScript + "</script>", options);
        Run(document);

        battery.Status = new BatteryStatus { Charging = true, Level = 0.556789, ChargingTime = TimeSpan.FromMinutes(30), DischargingTime = null };
        Run(document);

        Assert.Equal("false,Infinity,7200,0.5|chargingchange|chargingtimechange|dischargingtimechange|levelchange", Run(document, "done()"));
        Assert.Equal("true,1800,Infinity,0.56", Run(document, "document.title = describe(battery)"));
    }

    [Fact]
    public void GetBattery_ReturnsTheSamePromise()
    {
        var document = Load("<script>document.title = navigator.getBattery() === navigator.getBattery();</script>");

        Assert.Equal("true", Run(document));
    }

    [Fact]
    public void GetBattery_HiddenDocument_FiresTheEventsWhenItBecomesVisible()
    {
        var battery = new BatteryStatusProvider();
        var document = Load("<script>" + BatteryScript + "</script>", new BrowsingContextOptions { BatteryStatus = new BatteryStatusOptions { Provider = battery } });
        Run(document);

        document.BrowsingContext!.IsVisible = false;
        Run(document);
        battery.Status = new BatteryStatus { Level = 0.8 };
        Run(document);
        Assert.Equal("true,0,Infinity,1", Run(document, "done()"));

        document.BrowsingContext.IsVisible = true;
        Run(document);
        Assert.Equal("true,0,Infinity,1|levelchange", Run(document, "done()"));
    }

    // Screen Wake Lock

    private const string WakeLockScript = """
        window.log = [];
        window.request = () => navigator.wakeLock.request('screen').then(lock => {
          lock.onrelease = () => log.push('release ' + lock.released);
          log.push('locked ' + lock.type);
          return lock;
        }, e => log.push(e.name));
        window.done = () => document.title = log.join('|');
        """;

    [Fact]
    public void WakeLock_WithoutPermission_IsRejectedWithNotAllowedError()
    {
        var document = Load("<script>" + WakeLockScript + "request();</script>");

        Assert.Equal("NotAllowedError", Run(document, "done()"));
    }

    [Fact]
    public void WakeLock_AcquiresAndReleasesTheScreenLock()
    {
        #region WebPlatform_WakeLock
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
        #endregion

        var document = Load("<script>" + WakeLockScript + "</script>", options);
        Run(document, "Promise.all([request(), request()]).then(locks => window.locks = locks)");
        Assert.True(screenOn);

        Run(document, "locks[0].release()");
        Assert.True(screenOn);

        Run(document, "locks[1].release(); locks[1].release()");
        Assert.False(screenOn);
        Assert.Equal("locked screen|locked screen|release true|release true", Run(document, "done()"));
    }

    [Fact]
    public void WakeLock_HiddenDocument_ReleasesTheLocks()
    {
        var acquired = 0;
        var document = Load("<script>" + WakeLockScript + "</script>", new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("screen-wake-lock"),
            WakeLock = new WakeLockOptions { Acquire = (_, _) => acquired++, Release = (_, _) => acquired-- },
        });
        Run(document, "request()");
        Assert.Equal(1, acquired);

        document.BrowsingContext!.IsVisible = false;
        Run(document, "request()");

        Assert.Equal(0, acquired);
        Assert.Equal("locked screen|release true|InvalidStateError", Run(document, "done()"));
    }

    [Fact]
    public void WakeLock_RevokedPermission_ReleasesTheLocks()
    {
        var acquired = 0;
        var permissions = GrantedPermissions("screen-wake-lock");
        var document = Load("<script>" + WakeLockScript + "</script>", new BrowsingContextOptions
        {
            Permissions = permissions,
            WakeLock = new WakeLockOptions { Acquire = (_, _) => acquired++, Release = (_, _) => acquired-- },
        });
        Run(document, "request()");
        Assert.Equal(1, acquired);

        permissions.SetState("screen-wake-lock", PermissionState.Denied);
        Run(document, "request()");

        Assert.Equal(0, acquired);
        Assert.Equal("locked screen|release true|NotAllowedError", Run(document, "done()"));
    }

    [Fact]
    public void WakeLock_RemovedIframe_ReleasesTheLocks()
    {
        var acquired = 0;
        var document = Load("""<iframe srcdoc="<p>"></iframe>""", new BrowsingContextOptions
        {
            Permissions = GrantedPermissions("screen-wake-lock"),
            WakeLock = new WakeLockOptions { Acquire = (_, _) => acquired++, Release = (_, _) => acquired-- },
        });
        Run(document, "document.querySelector('iframe').contentWindow.navigator.wakeLock.request().then(lock => lock.onrelease = () => document.title = 'released')");
        Assert.Equal(1, acquired);

        Assert.Equal("released", Run(document, "document.querySelector('iframe').remove()"));
        Assert.Equal(0, acquired);
    }

    [Fact]
    public void WakeLock_RemovedIframe_AbortsThePendingRequests()
    {
        var document = Load("""<iframe srcdoc="<p>"></iframe>""", new BrowsingContextOptions { Permissions = GrantedPermissions("screen-wake-lock") });
        Assert.Equal("AbortError", Run(document, """
            const iframe = document.querySelector('iframe');
            iframe.contentWindow.navigator.wakeLock.request().catch(e => document.title = e.name);
            iframe.remove();
            """));
    }

    // Keyboard Lock

    private const string KeyboardScript = "window.go = p => p.then(() => document.title = 'locked', e => document.title = e.name);";

    [Fact]
    public void KeyboardLock_CallsTheHost()
    {
        #region WebPlatform_KeyboardLock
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
        #endregion

        var document = Load("<script>" + KeyboardScript + "</script>", options);

        Assert.Equal("locked", Run(document, "go(navigator.keyboard.lock(['KeyW', 'KeyA', 'KeyS', 'KeyD']))"));
        Assert.Equal(["KeyW", "KeyA", "KeyS", "KeyD"], reservedKeys);

        Run(document, "navigator.keyboard.unlock()");
        Assert.Null(reservedKeys);
    }

    [Fact]
    public void KeyboardLock_InvalidKeyCode_IsRejectedWithInvalidAccessError()
    {
        var document = Load("<script>" + KeyboardScript + "</script>");

        Assert.Equal("InvalidAccessError", Run(document, "go(navigator.keyboard.lock(['KeyA', 'NotAKey']))"));
    }

    [Fact]
    public void KeyboardLock_TwoParallelRequests_AbortsTheFirstOne()
    {
        var document = Load("<script>" + KeyboardScript + "</script>");

        Assert.Equal("AbortError|locked", Run(document, """
            Promise.allSettled([navigator.keyboard.lock(['KeyA']), navigator.keyboard.lock(['KeyB'])])
              .then(results => document.title = results.map(r => r.status === 'fulfilled' ? 'locked' : r.reason.name).join('|'))
            """));
    }

    [Fact]
    public void KeyboardLock_FromAnIframe_IsRejectedWithInvalidStateError()
    {
        var document = Load("""<iframe srcdoc="<p>"></iframe><script>""" + KeyboardScript + "</script>");

        Assert.Equal("InvalidStateError", Run(document, "go(document.querySelector('iframe').contentWindow.navigator.keyboard.lock())"));
    }

    private const string ConnectionScript = """
        const connection = navigator.connection;
        const describe = c => [c.type, c.effectiveType, c.downlink, c.downlinkMax, c.rtt, c.saveData].join();
        const events = [];
        connection.onchange = () => events.push(describe(connection));
        function done() { document.title = describe(connection) + '|' + events.join('|'); }
        """;

    [Fact]
    public void Connection_WithoutProvider_ReportsAnUnknownConnection()
    {
        var document = Load("<script>" + ConnectionScript + "</script>");

        Assert.Equal("unknown,4g,10,Infinity,50,false|", Run(document, "done()"));
        Assert.Equal("true", Run(document, "document.title = navigator.connection === navigator.connection"));
    }

    [Fact]
    public void Connection_WithoutProvider_ReadsTheClientHints()
    {
        var document = Load("<script>" + ConnectionScript + "</script>", new BrowsingContextOptions
        {
            ClientHints = new ClientHintsOptions { RoundTripTime = TimeSpan.FromMilliseconds(130), Downlink = 1.23, EffectiveConnectionType = "3g", SaveData = true },
        });

        Assert.Equal("unknown,3g,1.25,Infinity,150,true|", Run(document, "done()"));
    }

    [Fact]
    public void Connection_ReadsTheProvider()
    {
        #region WebPlatform_NetworkInformation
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
        #endregion

        var document = Load("<script>" + ConnectionScript + "</script>", options);
        Run(document);

        // The values are rounded (multiples of 50 ms and 50 kbit/s, at most 3 s and 10 Mbit/s); an unchanged status fires no event
        network.Status = network.Status with { };
        network.Status = new NetworkConnectionStatus { Type = ConnectionType.Cellular, EffectiveType = EffectiveConnectionType.Slow2G, Downlink = 0.033, RoundTripTime = TimeSpan.FromSeconds(5) };
        Run(document);

        Assert.Equal("cellular,slow-2g,0.05,Infinity,3000,false|cellular,slow-2g,0.05,Infinity,3000,false", Run(document, "done()"));
    }

    [Fact]
    public async Task Connection_InAWorker_ReadsTheProvider()
    {
        var network = new NetworkInformationProvider { Status = new NetworkConnectionStatus { Type = ConnectionType.Ethernet } };
        var document = Load("""
            <script>
            const worker = new Worker(URL.createObjectURL(new Blob(["postMessage([navigator.connection.type, navigator.connection.effectiveType, typeof navigator.deviceMemory, navigator.globalPrivacyControl].join())"])));
            worker.onmessage = e => document.title = e.data;
            </script>
            """, new BrowsingContextOptions { NetworkInformation = new NetworkInformationOptions { Provider = network }, GlobalPrivacyControl = new GlobalPrivacyControlOptions { Enabled = true } });

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(30))
        {
            await RunAsync(document);
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        Assert.Equal("ethernet,4g,number,true", document.Title);
    }

    [Fact]
    public void DeviceMemory_IsRoundedToAPowerOfTwo()
    {
        Assert.Equal("8", Run(Load("<script>document.title = navigator.deviceMemory</script>")));
        Assert.Equal("2", Run(Load("<script>document.title = navigator.deviceMemory</script>", new BrowsingContextOptions { ClientHints = new ClientHintsOptions { DeviceMemory = 3.5 } })));
        Assert.Equal("0.25", Run(Load("<script>document.title = navigator.deviceMemory</script>", new BrowsingContextOptions { ClientHints = new ClientHintsOptions { DeviceMemory = 0.1 } })));
        Assert.Equal("8", Run(Load("<script>document.title = navigator.deviceMemory</script>", new BrowsingContextOptions { ClientHints = new ClientHintsOptions { DeviceMemory = 64 } })));

        // [SecureContext]
        Assert.Equal("false", Run(Load("<script>document.title = 'deviceMemory' in navigator</script>", url: "http://example.com/")));
    }

    [Fact]
    public void GlobalPrivacyControl_ReadsTheHostPreference()
    {
        #region WebPlatform_GlobalPrivacyControl
        var enabled = true;
        var options = new BrowsingContextOptions
        {
            // The preference of the user, read at each request (the Sec-GPC header) and each read of navigator.globalPrivacyControl
            GlobalPrivacyControl = new GlobalPrivacyControlOptions { IsEnabled = _ => enabled },
        };
        #endregion

        var document = Load("<script>document.title = navigator.globalPrivacyControl</script>", options);
        Assert.Equal("true", Run(document));

        enabled = false;
        Assert.Equal("false", Run(document, "document.title = navigator.globalPrivacyControl"));
        Assert.Equal("false", Run(Load("<script>document.title = navigator.globalPrivacyControl</script>")));
    }

    [Fact]
    public void DisabledFeatures_HideTheNavigatorValues()
    {
        var document = Load(
            "<script>document.title = ['connection' in navigator, typeof NetworkInformation, 'deviceMemory' in navigator, 'globalPrivacyControl' in navigator].join();</script>",
            new BrowsingContextOptions { Features = new WebPlatformFeatures { NetworkInformationEnabled = false, DeviceMemoryEnabled = false, GlobalPrivacyControlEnabled = false } });

        Assert.Equal("false,undefined,false,false", Run(document));
    }

    // Compute Pressure

    private const string PressureScript = """
        window.log = [];
        window.observe = (options) => {
          window.observer = new PressureObserver(records => log.push(records.map(r => r.source + ':' + r.state).join(',')));
          return observer.observe('cpu', options).then(() => log.push('observing'), e => log.push(e.name));
        };
        window.done = () => document.title = log.join('|');
        """;

    [Fact]
    public void PressureObserver_WithoutProvider_ObservesTheCpuWithoutRecords()
    {
        var document = Load("<script>" + PressureScript + "observe();</script>");

        Assert.Equal("cpu|observing", Run(document, "log.unshift(PressureObserver.knownSources.join()); done()"));
    }

    [Fact]
    public void PressureObserver_ReadsTheProvider()
    {
        #region WebPlatform_ComputePressure
        var pressure = new PressureSourceProvider();
        pressure.SetSample(PressureSource.Cpu, new PressureSample(PressureState.Nominal));

        var options = new BrowsingContextOptions
        {
            ComputePressure = new ComputePressureOptions { Provider = pressure },
        };
        #endregion

        var document = Load("<script>" + PressureScript + "observe();</script>", options);
        Run(document);

        // A new sample is delivered when the state changes: the same state is not delivered again
        pressure.SetSample(PressureSource.Cpu, new PressureSample(PressureState.Critical));
        Run(document);
        pressure.SetSample(PressureSource.Cpu, new PressureSample(PressureState.Critical));
        Run(document);

        Assert.Equal("observing|cpu:nominal|cpu:critical", Run(document, "done()"));
        Assert.Equal("0", Run(document, "observer.disconnect(); document.title = observer.takeRecords().length"));
    }

    [Fact]
    public void PressureObserver_UnsupportedSource_IsRejectedWithNotSupportedError()
    {
        var pressure = new PressureSourceProvider();
        pressure.SetSupported(PressureSource.Cpu, supported: false);
        var document = Load("<script>" + PressureScript + "observe();</script>", new BrowsingContextOptions { ComputePressure = new ComputePressureOptions { Provider = pressure } });

        Assert.Equal("NotSupportedError", Run(document, "done()"));
    }

    [Fact]
    public void PressureObserver_DisconnectBeforeObserveCompletes_RejectsWithAbortError()
    {
        var document = Load("<script>" + PressureScript + "observe(); observer.disconnect();</script>");

        Assert.Equal("AbortError", Run(document, "done()"));
    }

    [Fact]
    public void PressureObserver_SampleInterval_DeliversTheSampleAtEachInterval()
    {
        var clock = new FakeTimeProvider();
        var pressure = new PressureSourceProvider();
        pressure.SetSample(PressureSource.Cpu, new PressureSample(PressureState.Fair));
        var document = Load("<script>" + PressureScript + "observe({ sampleInterval: 1000 });</script>", new BrowsingContextOptions
        {
            ComputePressure = new ComputePressureOptions { Provider = pressure },
            TimeProvider = clock,
        });
        Run(document);

        clock.Advance(TimeSpan.FromMilliseconds(1000));
        Run(document);
        clock.Advance(TimeSpan.FromMilliseconds(500));
        Run(document);

        Assert.Equal("observing|cpu:fair|cpu:fair", Run(document, "observer.disconnect(); done()"));
    }

    [Fact]
    public void PressureObserver_InvalidSampleInterval_IsRejectedWithTypeError()
    {
        var document = Load("<script>" + PressureScript + "observe({ sampleInterval: -1 }).catch(e => log.push(e.name));</script>");

        Assert.Equal("TypeError", Run(document, "done()"));
    }

    // Idle Detection

    private const string IdleScript = """
        window.log = [];
        window.start = (options) => {
          window.detector = new IdleDetector();
          detector.onchange = () => log.push(detector.userState + ',' + detector.screenState);
          return detector.start(options).then(() => log.push('started'), e => log.push(e.name));
        };
        window.done = () => document.title = log.join('|');
        """;

    [Fact]
    public void IdleDetector_WithoutProvider_ReportsAnActiveUser()
    {
        var document = Load("<script>" + IdleScript + "start();</script>");

        Assert.Equal("started|active,unlocked", Run(document, "done()"));
    }

    [Fact]
    public void IdleDetector_ReadsTheProvider()
    {
        #region WebPlatform_IdleDetection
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
        #endregion

        var document = Load("<script>" + IdleScript + "start({ threshold: 60000 });</script>", options);
        Run(document);

        clock.Advance(TimeSpan.FromSeconds(60));
        Run(document);
        idleState.Status = idleState.Status with { IsScreenLocked = true };
        Run(document);
        idleState.Status = new IdleStatus();
        Run(document);

        Assert.Equal("started|active,unlocked|idle,unlocked|idle,locked|active,unlocked", Run(document, "done()"));
    }

    [Fact]
    public void IdleDetector_RevokedPermission_StopsTheDetectorWithoutStatusChange()
    {
        var permissions = new PermissionStore();
        permissions.SetState("idle-detection", PermissionState.Granted);
        var document = Load("<script>" + IdleScript + "start();</script>", new BrowsingContextOptions { Permissions = permissions, IdleDetection = new IdleDetectionOptions { Provider = new IdleStateProvider() } });
        Run(document);

        permissions.SetState("idle-detection", PermissionState.Denied);
        Run(document);

        // The detector is stopped: starting it again checks the permission
        Run(document, "detector.start().catch(e => log.push(e.name))");
        Assert.Equal("started|active,unlocked|NotAllowedError", Run(document, "done()"));
    }

    [Fact]
    public void IdleDetector_RevokedPermission_StopsTheDetector()
    {
        var idleState = new IdleStateProvider();
        var permissions = new PermissionStore();
        permissions.SetState("idle-detection", PermissionState.Granted);
        var document = Load("<script>" + IdleScript + "start();</script>", new BrowsingContextOptions { Permissions = permissions, IdleDetection = new IdleDetectionOptions { Provider = idleState } });
        Run(document);

        permissions.SetState("idle-detection", PermissionState.Denied);
        Run(document);
        idleState.Status = new IdleStatus { IsScreenLocked = true };
        Run(document);
        idleState.Status = new IdleStatus();
        Run(document);
        permissions.SetState("idle-detection", PermissionState.Granted);
        idleState.Status = new IdleStatus { IsScreenLocked = true };

        Assert.Equal("started|active,unlocked", Run(document, "done()"));
    }

    [Fact]
    public void IdleDetector_LargeThreshold_KeepsTheUserActive()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var idleState = new IdleStateProvider { Status = new IdleStatus { LastInteractionTime = clock.GetUtcNow() } };
        var options = new BrowsingContextOptions { IdleDetection = new IdleDetectionOptions { Provider = idleState }, TimeProvider = clock };
        var document = Load("<script>" + IdleScript + "start({ threshold: Number.MAX_SAFE_INTEGER }); window.other = new IdleDetector(); other.start({ threshold: 400000000000000 }).then(() => log.push('other'));</script>", options);
        Run(document);

        clock.Advance(TimeSpan.FromDays(3650));
        idleState.Status = idleState.Status with { IsScreenLocked = true };
        Run(document);

        Assert.Equal("started|other|active,unlocked|active,locked", Run(document, "done()"));
    }

    [Fact]
    public void IdleDetector_DeniedPermission_IsRejectedWithNotAllowedError()
    {
        var permissions = new PermissionStore();
        permissions.SetState("idle-detection", PermissionState.Denied);
        var document = Load("<script>" + IdleScript + "start();</script>", new BrowsingContextOptions { Permissions = permissions });

        Assert.Equal("NotAllowedError", Run(document, "done()"));
    }

    [Theory]
    [InlineData("{ threshold: 59999 }", "TypeError")]
    [InlineData("{ threshold: -1 }", "TypeError")]
    [InlineData("{ threshold: 60000 }", "started")]
    public void IdleDetector_Threshold(string options, string expected)
    {
        var document = Load("<script>" + IdleScript + "start(" + options + ").catch(e => log.push(e.name));</script>");

        Assert.Equal(expected, Run(document, "document.title = log[0]"));
    }

    [Fact]
    public void IdleDetector_AbortedSignal_StopsTheDetector()
    {
        var idleState = new IdleStateProvider();
        var document = Load("<script>" + IdleScript + "const controller = new AbortController(); start({ signal: controller.signal }); controller.abort();</script>", new BrowsingContextOptions { IdleDetection = new IdleDetectionOptions { Provider = idleState } });

        idleState.Status = new IdleStatus { IsScreenLocked = true };
        Assert.Equal("AbortError", Run(document, "done()"));
    }

    [Fact]
    public async Task IdleDetector_TheSignalDoesNotKeepTheStoppedDetector()
    {
        var idleState = new IdleStateProvider();
        var permissions = GrantedPermissions("idle-detection");
        var document = Load("", new BrowsingContextOptions { Permissions = permissions, IdleDetection = new IdleDetectionOptions { Provider = idleState } });
        var detector = new IdleDetector(document.DefaultView!);
        var firstController = new AbortController();
        var firstStart = detector.Start(new IdleOptions { Signal = firstController.Signal });
        Run(document);
        await firstStart;
        Assert.True(firstController.Signal.HasAbortAlgorithms);

        // The detector stops when the permission is revoked
        permissions.SetState("idle-detection", PermissionState.Denied);
        Run(document);
        Assert.False(firstController.Signal.HasAbortAlgorithms);

        // A start that fails
        var failedStart = detector.Start(new IdleOptions { Signal = firstController.Signal });
        Run(document);
        Assert.Equal("NotAllowedError", (await Assert.ThrowsAsync<DomException>(() => failedStart)).Name);
        Assert.False(firstController.Signal.HasAbortAlgorithms);

        // The signal of the first start does not stop the second one
        permissions.SetState("idle-detection", PermissionState.Granted);
        var secondController = new AbortController();
        var secondStart = detector.Start(new IdleOptions { Signal = secondController.Signal });
        Run(document);
        await secondStart;
        firstController.Abort();
        idleState.Status = new IdleStatus { IsScreenLocked = true };
        Run(document);
        Assert.Equal(ScreenIdleState.Locked, detector.ScreenState);

        secondController.Abort();
        idleState.Status = new IdleStatus { IsScreenLocked = false };
        Run(document);
        Assert.Equal(ScreenIdleState.Locked, detector.ScreenState);
    }

    [Fact]
    public void IdleDetector_RequestPermission_NeedsTransientActivation()
    {
        var document = Load("<script>window.log = []; window.request = () => IdleDetector.requestPermission().then(p => log.push(p), e => log.push(e.name));</script>", new BrowsingContextOptions
        {
            RequestPermission = (_, name) => name == "idle-detection" ? PermissionState.Granted : PermissionState.Denied,
        });

        Run(document, "request()");
        Activate(document);
        Assert.Equal("NotAllowedError|granted", Run(document, "request().then(() => document.title = log.join('|'))"));
    }

    // Device Posture

    [Fact]
    public void DevicePosture_WithoutProvider_IsContinuous()
    {
        var document = Load("<script>document.title = [navigator.devicePosture.type, matchMedia('(device-posture: continuous)').matches].join();</script>");

        Assert.Equal("continuous,true", Run(document));
    }

    [Fact]
    public void DevicePosture_ReadsTheProvider()
    {
        #region WebPlatform_DevicePosture
        var posture = new DevicePostureProvider();
        var options = new BrowsingContextOptions
        {
            DevicePosture = new DevicePostureOptions { Provider = posture },
        };

        // Fires the change event of navigator.devicePosture, and updates the device-posture media feature
        posture.Posture = DevicePostureType.Folded;
        #endregion

        posture.Posture = DevicePostureType.Continuous;
        var document = Load("<script>window.log = []; navigator.devicePosture.onchange = () => log.push(navigator.devicePosture.type);</script>", options);

        posture.Posture = DevicePostureType.Folded;
        Run(document);

        Assert.Equal("folded|true", Run(document, "log.push(matchMedia('(device-posture: folded)').matches); document.title = log.join('|')"));
    }

    [Fact]
    public void DevicePosture_HiddenDocument_FiresTheEventWhenItBecomesVisible()
    {
        var posture = new DevicePostureProvider();
        var document = Load("<script>window.log = []; navigator.devicePosture.onchange = () => log.push(navigator.devicePosture.type);</script>", new BrowsingContextOptions { DevicePosture = new DevicePostureOptions { Provider = posture } });

        document.BrowsingContext!.IsVisible = false;
        Run(document);
        posture.Posture = DevicePostureType.Folded;
        Assert.Equal("", Run(document, "document.title = log.join('|')"));

        document.BrowsingContext.IsVisible = true;
        Run(document);
        Assert.Equal("folded", Run(document, "document.title = log.join('|')"));
    }

    // Gamepad

    private const string GamepadScript = """
        <script>
        window.log = [];
        window.addEventListener('gamepadconnected', e => log.push('connected ' + e.gamepad.index + ' ' + e.gamepad.id));
        window.addEventListener('gamepaddisconnected', e => log.push('disconnected ' + e.gamepad.index + ' ' + e.gamepad.connected));
        window.state = () => document.title = navigator.getGamepads().map(g => g && [g.mapping, g.buttons[0].pressed, g.buttons[0].value, g.axes[0], g.connected].join()).join(';');
        </script>
        """;

    [Fact]
    public void Gamepad_IsExposedAfterAGestureOfTheUser()
    {
        #region WebPlatform_Gamepads
        var gamepads = new GamepadProvider();
        var options = new BrowsingContextOptions
        {
            Gamepads = new GamepadOptions { Provider = gamepads },
        };

        // A standard gamepad (17 buttons, 4 axes): the pages see it once the user presses a button or moves an axis
        var controller = new GamepadDevice("Test controller (Vendor: 045e Product: 02ea)", buttonCount: 17, axisCount: 4) { Mapping = GamepadMappingType.Standard };
        gamepads.Connect(controller);
        controller.SetButton(0, 1);
        #endregion

        controller.SetButton(0, 0);
        var document = Load(GamepadScript, options);

        // The inputs and the connections are applied by tasks
        string State()
        {
            Run(document);
            return Run(document, "state()");
        }

        // Connected, but not exposed before a gesture
        Assert.Equal("", State());
        controller.SetAxis(0, 0.25);
        Assert.Equal("", State());

        controller.SetButton(0, 1);
        Assert.Equal("standard,true,1,0.25,true", State());
        Assert.Equal("connected 0 Test controller (Vendor: 045e Product: 02ea)", Run(document, "document.title = log.join('|')"));

        // A gamepad connected after the gesture is exposed at once, at the next index
        var second = new GamepadDevice("Second", buttonCount: 1, axisCount: 1);
        gamepads.Connect(second);
        Assert.Equal("standard,true,1,0.25,true;,false,0,0,true", State());

        Assert.True(gamepads.Disconnect(controller));
        Assert.Equal(";,false,0,0,true", State());
        Assert.Equal("connected 0 Test controller (Vendor: 045e Product: 02ea)|connected 1 Second|disconnected 0 false", Run(document, "document.title = log.join('|')"));
        Assert.False(gamepads.Disconnect(controller));
    }

    [Fact]
    public void Gamepad_GetGamepadsReturnsSnapshots()
    {
        var gamepads = new GamepadProvider();
        var controller = new GamepadDevice("Test", buttonCount: 1, axisCount: 1);
        gamepads.Connect(controller);
        var document = Load(GamepadScript, new BrowsingContextOptions { Gamepads = new GamepadOptions { Provider = gamepads } });
        controller.SetAxis(0, -1);
        Run(document);

        Assert.Equal("false,true,true", Run(document, """
            const a = navigator.getGamepads()[0];
            const b = navigator.getGamepads()[0];
            document.title = [a === b, a.vibrationActuator === b.vibrationActuator, a.axes[0] === -1].join();
            """));
    }

    [Fact]
    public void Gamepad_WithoutProvider_HasNoGamepad()
    {
        Assert.Equal("0,function", Run(Load("<script>document.title = [navigator.getGamepads().length, typeof GamepadEvent].join();</script>")));
        Assert.Equal("true,x", Run(Load("<script>const e = new GamepadEvent('x'); document.title = [e.gamepad === null, e.type].join();</script>")));
    }

    // A provider whose effects complete when the test completes them
    private sealed class ManualHapticsProvider : GamepadProvider
    {
        public List<(GamepadHapticEffectRequest Request, TaskCompletionSource Completion)> Effects { get; } = [];

        public override Task PlayEffect(GamepadHapticEffectRequest request)
        {
            var completion = new TaskCompletionSource();
            Effects.Add((request, completion));
            return completion.Task;
        }
    }

    [Fact]
    public void Gamepad_HapticEffects()
    {
        var gamepads = new ManualHapticsProvider();
        var controller = new GamepadDevice("Test", buttonCount: 1, axisCount: 0) { HapticEffects = [GamepadHapticEffectType.DualRumble] };
        gamepads.Connect(controller);
        var document = Load("""
            <script>
            window.log = [];
            window.play = p => navigator.getGamepads()[0].vibrationActuator.playEffect('dual-rumble', p).then(r => log.push(r), e => log.push(e.name));
            </script>
            """, new BrowsingContextOptions { Gamepads = new GamepadOptions { Provider = gamepads } });
        Run(document, "navigator.getGamepads()");
        controller.SetButton(0, 1);
        Run(document);

        Run(document, "play({ duration: 10000, startDelay: 100, strongMagnitude: 1 })");
        var (request, completion) = Assert.Single(gamepads.Effects);
        Assert.Equal(4900UL, request.Parameters.Duration);
        Assert.Equal(100UL, request.Parameters.StartDelay);
        Assert.Same(controller, request.Device);

        // Another effect preempts the first one, whose request is canceled
        Run(document, "play({ duration: 100 })");
        Assert.True(request.CancellationToken.IsCancellationRequested);
        gamepads.Effects[1].Completion.SetResult();
        Run(document);

        Run(document, "play({ duration: 100 }); navigator.getGamepads()[0].vibrationActuator.reset().then(r => log.push('reset ' + r))");
        Run(document, "play({ strongMagnitude: 2 }); navigator.getGamepads()[0].vibrationActuator.playEffect('trigger-rumble').catch(e => log.push(e.name))");
        Assert.Equal("preempted,complete,reset complete,preempted,TypeError,NotSupportedError", Run(document, "document.title = log.join()"));
        completion.SetResult();
    }

    [Fact]
    public void Gamepad_HiddenDocument_IgnoresTheGesturesAndStopsTheEffects()
    {
        var gamepads = new ManualHapticsProvider();
        var controller = new GamepadDevice("Test", buttonCount: 1, axisCount: 0) { HapticEffects = [GamepadHapticEffectType.DualRumble] };
        gamepads.Connect(controller);
        var document = Load(GamepadScript, new BrowsingContextOptions { Gamepads = new GamepadOptions { Provider = gamepads } });

        document.BrowsingContext!.IsVisible = false;
        controller.SetButton(0, 1);
        Run(document);
        controller.SetButton(0, 0);
        Assert.Equal("", Run(document, "state()"));

        document.BrowsingContext.IsVisible = true;
        controller.SetButton(0, 1);
        Run(document);
        Run(document, "navigator.getGamepads()[0].vibrationActuator.playEffect('dual-rumble', { duration: 100 }).then(r => log.push(r))");
        document.BrowsingContext.IsVisible = false;
        Run(document);
        Assert.True(Assert.Single(gamepads.Effects).Request.CancellationToken.IsCancellationRequested);
        Assert.Equal("connected 0 Test|preempted", Run(document, "document.title = log.join('|')"));
    }

    // WebUSB

    #region WebPlatform_UsbHostDevice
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
    #endregion

    #region WebPlatform_UsbDeviceChooser
    // The device chooser of requestDevice(): the user picks the first device that matches the filters of the page
    private sealed class FirstDeviceChooser : UsbProvider
    {
        public override Task<UsbHostDevice?> RequestDevice(UsbDeviceRequest request) => Task.FromResult(request.Devices.Count > 0 ? request.Devices[0] : null);
    }
    #endregion

    private const string UsbScript = """
        window.log = [];
        window.request = filters => navigator.usb.requestDevice({ filters }).then(d => { window.device = d; document.title = d.productName; }, e => document.title = e.name);
        window.count = () => navigator.usb.getDevices().then(d => document.title = d.length);
        """;

    [Fact]
    public async Task Usb_RequestDevice_AllowsTheOriginToUseTheDevice()
    {
        #region WebPlatform_Usb
        var usb = new FirstDeviceChooser();
        usb.Connect(new LoopbackUsbDevice());
        var options = new BrowsingContextOptions
        {
            Usb = new UsbOptions { Provider = usb },
        };
        #endregion

        var document = Load("<script>" + UsbScript + "</script>", options);
        Assert.Equal("0", await RunAsync(document, "count()"));
        Assert.Equal("SecurityError", await RunAsync(document, "request([])"));

        Activate(document);
        Assert.Equal("TypeError", await RunAsync(document, "request([{ productId: 1 }])"));
        Activate(document);
        Assert.Equal("NotFoundError", await RunAsync(document, "request([{ vendorId: 0x9999 }])"));
        Activate(document);
        Assert.Equal("Loopback", await RunAsync(document, "request([{ vendorId: 0x1234, classCode: 0xFF }])"));
        Assert.Equal("1", await RunAsync(document, "count()"));
        Assert.True(usb.IsAllowed(usb.Devices[0], "https://example.com"));

        Assert.Equal("0", await RunAsync(document, "device.forget().then(() => count())"));
    }

    [Fact]
    public async Task Usb_Transfers()
    {
        var usb = new UsbProvider();
        var device = new LoopbackUsbDevice();
        usb.Connect(device);
        usb.Allow(device, "https://example.com");
        var document = Load("<script>" + UsbScript + "</script>", new BrowsingContextOptions { Usb = new UsbOptions { Provider = usb } });

        Assert.Equal("InvalidStateError,3,1,4,4,stall,false", await RunAsync(document, """
            (async () => {
              const [device] = await navigator.usb.getDevices();
              const results = [];
              await device.claimInterface(0).catch(e => results.push(e.name));
              await device.open();
              await device.selectConfiguration(1);
              await device.claimInterface(0);
              const out = await device.transferOut(1, new Uint8Array([3, 1, 4, 1]));
              const input = await device.transferIn(1, 3);
              results.push(new Uint8Array(input.data.buffer).join(), out.bytesWritten);
              results.push((await device.controlTransferIn({ requestType: 'vendor', recipient: 'device', request: 1, value: 0, index: 0 }, 8)).status);
              await device.close();
              results.push(device.opened);
              document.title = results.join();
            })()
            """));
    }

    [Fact]
    public async Task Usb_RevokedPermission_DisconnectsTheDevice()
    {
        var usb = new UsbProvider();
        var device = new LoopbackUsbDevice();
        usb.Connect(device);
        usb.Allow(device, "https://example.com");
        var document = Load("<script>" + UsbScript + "</script>", new BrowsingContextOptions { Usb = new UsbOptions { Provider = usb } });

        Assert.Equal("true", await RunAsync(document, """
            navigator.usb.getDevices().then(async ([device]) => {
              window.device = device;
              await device.open();
              await device.selectConfiguration(1);
              await device.claimInterface(0);
              document.title = device.opened;
            })
            """));

        usb.Revoke(device, "https://example.com");
        await RunAsync(document);
        Assert.Equal("false,NotFoundError,NotFoundError,0", await RunAsync(document, """
            (async () => {
              const results = [device.opened];
              await device.transferIn(1, 3).catch(e => results.push(e.name));
              await device.open().catch(e => results.push(e.name));
              results.push((await navigator.usb.getDevices()).length);
              document.title = results.join();
            })()
            """));
    }

    [Fact]
    public async Task Usb_ConnectAndDisconnectEvents()
    {
        var usb = new UsbProvider();
        var document = Load("""
            <script>
            window.log = [];
            navigator.usb.onconnect = e => log.push('connect ' + e.device.productName);
            navigator.usb.ondisconnect = e => { log.push('disconnect ' + e.device.opened); e.device.open().catch(error => { log.push(error.name); document.title = log.join('|'); }); };
            navigator.usb.addEventListener('connect', e => e.device.open());
            </script>
            """, new BrowsingContextOptions { Usb = new UsbOptions { Provider = usb } });

        // The origin is not allowed to use the first device: there is no event
        usb.Connect(new LoopbackUsbDevice());
        await RunAsync(document);
        var device = new LoopbackUsbDevice();
        usb.Allow(device, "https://example.com");
        usb.Connect(device);
        await RunAsync(document);
        Assert.True(usb.Disconnect(device));

        Assert.Equal("connect Loopback|disconnect false|NotFoundError", await RunAsync(document));
    }

    [Fact]
    public async Task Usb_EachOpaqueOriginHasItsOwnDevices()
    {
        var usb = new FirstDeviceChooser();
        usb.Connect(new LoopbackUsbDevice());
        var document = Load("""
            <iframe sandbox="allow-scripts" allow="usb" srcdoc="<p>"></iframe>
            <iframe sandbox="allow-scripts" allow="usb" srcdoc="<p>"></iframe>
            """, new BrowsingContextOptions { Usb = new UsbOptions { Provider = usb } });
        Document[] frames = [document.BrowsingContext!.Children[0].Document, document.BrowsingContext.Children[1].Document];
        foreach (var frame in frames)
        {
            Assert.Equal("null", frame.DefaultView!.Origin);
            Run(frame, UsbScript);
        }

        Activate(frames[0]);
        Assert.Equal("Loopback", await RunAsync(frames[0], "request([])"));
        Assert.Equal("1", await RunAsync(frames[0], "count()"));
        Assert.Equal("0", await RunAsync(frames[1], "count()"));
        Assert.False(usb.IsAllowed(usb.Devices[0], "null"));
    }

    [Fact]
    public void Usb_IsOnlyExposedToTheSecureContexts()
    {
        Assert.Equal("false,true", Run(Load("<script>document.title = ['usb' in navigator, typeof USBDevice === 'undefined'].join();</script>", url: "http://example.com/")));
    }

    // Web Bluetooth

    #region WebPlatform_BluetoothHostDevice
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
    #endregion

    #region WebPlatform_BluetoothDeviceChooser
    // The device chooser of requestDevice(): the user picks the first device that matches the filters of the page
    private sealed class FirstBluetoothDeviceChooser : BluetoothProvider
    {
        public override Task<BluetoothHostDevice?> RequestDevice(BluetoothDeviceRequest request) => Task.FromResult(request.Devices.Count > 0 ? request.Devices[0] : null);
    }
    #endregion

    private const string BluetoothScript = """
        window.log = [];
        window.request = options => navigator.bluetooth.requestDevice(options).then(d => { window.device = d; document.title = d.name; }, e => document.title = e.name);
        window.count = () => navigator.bluetooth.getDevices().then(d => document.title = d.length);
        """;

    [Fact]
    public async Task Bluetooth_RequestDevice_ConnectsAndReadsTheCharacteristics()
    {
        #region WebPlatform_Bluetooth
        var bluetooth = new FirstBluetoothDeviceChooser();
        bluetooth.AddDevice(CreateHeartRateMonitor());
        var options = new BrowsingContextOptions
        {
            Bluetooth = new BluetoothOptions { Provider = bluetooth },
        };
        #endregion

        var document = Load("<script>" + BluetoothScript + "</script>", options);
        Assert.Equal("true", await RunAsync(document, "navigator.bluetooth.getAvailability().then(a => document.title = a)"));
        Assert.Equal("0", await RunAsync(document, "count()"));
        Assert.Equal("SecurityError", await RunAsync(document, "request({ filters: [{ services: ['heart_rate'] }] })"));

        Activate(document);
        Assert.Equal("TypeError", await RunAsync(document, "request({})"));
        Assert.Equal("TypeError", await RunAsync(document, "request({ filters: [{ services: ['unknown_service'] }] })"));
        Assert.Equal("NotFoundError", await RunAsync(document, "request({ filters: [{ services: ['glucose'] }] })"));
        Assert.Equal("Heart Rate Monitor", await RunAsync(document, "request({ filters: [{ namePrefix: 'Heart' }], optionalServices: [0x180d] })"));
        Assert.Equal("1", await RunAsync(document, "count()"));
        Assert.Single(bluetooth.GetAllowedDevices("https://example.com"));

        Assert.Equal("true,0000180d-0000-1000-8000-00805f9b34fb,1,2", await RunAsync(document, """
            (async () => {
              const server = await device.gatt.connect();
              const service = await server.getPrimaryService('heart_rate');
              const location = await service.getCharacteristic('body_sensor_location');
              const value = await location.readValue();
              await location.writeValueWithResponse(new Uint8Array([2]));
              const measurement = await service.getCharacteristic('heart_rate_measurement');
              measurement.oncharacteristicvaluechanged = e => log.push(e.target.value.getUint8(1));
              navigator.bluetooth.addEventListener('characteristicvaluechanged', e => { log.push(e.target.value.getUint8(1)); document.title += '|' + log.join('|'); });
              await measurement.startNotifications();
              document.title = [server.connected, service.uuid, value.getUint8(0), location.value.getUint8(0)].join();
            })()
            """));

        var characteristics = bluetooth.Devices[0].Services[0].Characteristics;
        Assert.Equal(new byte[] { 2 }, characteristics[1].Value.ToArray());
        characteristics[0].NotifyValueChanged(new byte[] { 0, 72 });
        Assert.Equal("true,0000180d-0000-1000-8000-00805f9b34fb,1,2|72|72", await RunAsync(document));

        Assert.Equal("0", await RunAsync(document, "device.forget().then(() => count())"));
    }

    [Fact]
    public async Task Bluetooth_Disconnection_InvalidatesTheAttributes()
    {
        var bluetooth = new BluetoothProvider();
        var device = CreateHeartRateMonitor();
        bluetooth.AddDevice(device);
        bluetooth.Allow(device, "https://example.com", [BluetoothUuid.GetService("heart_rate")]);
        var document = Load("<script>" + BluetoothScript + "</script>", new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } });

        await RunAsync(document, """
            (async () => {
              const [device] = await navigator.bluetooth.getDevices();
              window.device = device;
              device.ongattserverdisconnected = e => log.push('disconnected ' + e.bubbles);
              await device.gatt.connect();
              window.service = await device.gatt.getPrimaryService(0x180d);
              document.title = device.gatt.connected;
            })()
            """);
        Assert.True(device.IsConnected);

        // The connection is lost: the page gets the event, and the service of the connection is invalid after a reconnection
        device.Disconnect();
        Assert.Equal("disconnected true|NetworkError|InvalidStateError|SecurityError", await RunAsync(document, """
            (async () => {
              await new Promise(resolve => setTimeout(resolve, 0));
              await service.getCharacteristics().catch(e => log.push(e.name));
              await device.gatt.connect();
              await service.getCharacteristics().catch(e => log.push(e.name));
              await device.gatt.getPrimaryService('generic_access').catch(e => log.push(e.name));
              document.title = log.join('|');
            })()
            """));
    }

    [Fact]
    public async Task Bluetooth_RevokedPermission_FailsTheOperationsOfTheConnection()
    {
        var bluetooth = new BluetoothProvider();
        var device = CreateHeartRateMonitor();
        var included = device.AddService(new BluetoothHostService(BluetoothUuid.GetService("battery_service"), isPrimary: false));
        device.Services[0].AddIncludedService(included);
        device.Services[0].Characteristics[1].AddDescriptor(new BluetoothHostDescriptor(BluetoothUuid.GetDescriptor("gatt.characteristic_user_description")));
        bluetooth.AddDevice(device);
        bluetooth.Allow(device, "https://example.com", services: null);
        var document = Load("<script>" + BluetoothScript + "</script>", new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } });

        Assert.Equal("true", await RunAsync(document, """
            (async () => {
              const [device] = await navigator.bluetooth.getDevices();
              await device.gatt.connect();
              window.service = await device.gatt.getPrimaryService('heart_rate');
              window.bodyLocation = await service.getCharacteristic('body_sensor_location');
              window.measurement = await service.getCharacteristic('heart_rate_measurement');
              window.descriptor = await bodyLocation.getDescriptor('gatt.characteristic_user_description');
              document.title = device.gatt.connected;
            })()
            """));

        // The window is disconnected in a task: until then, the operations on the objects of the connection check the
        // permission of the origin
        Assert.True(bluetooth.Revoke(device, "https://example.com"));
        Assert.Equal("SecurityError,SecurityError,SecurityError,SecurityError,SecurityError,SecurityError,SecurityError,SecurityError", await RunAsync(document, """
            Promise.allSettled([
              bodyLocation.readValue(),
              bodyLocation.writeValueWithResponse(new Uint8Array([2])),
              measurement.startNotifications(),
              bodyLocation.getDescriptors(),
              descriptor.readValue(),
              descriptor.writeValue(new Uint8Array([2])),
              service.getCharacteristics(),
              service.getIncludedServices(),
            ]).then(results => document.title = results.map(r => r.status === 'rejected' ? r.reason.name : 'fulfilled').join())
            """));
        Assert.Equal(new byte[] { 1 }, device.Services[0].Characteristics[1].Value.ToArray());
        Assert.Equal("false", await RunAsync(document, "document.title = service.device.gatt.connected"));
        Assert.False(device.IsConnected);
    }

    [Fact]
    public async Task Bluetooth_RevokedPermission_DisconnectsTheWindowsOfTheOrigin()
    {
        var bluetooth = new BluetoothProvider();
        var device = CreateHeartRateMonitor();
        bluetooth.AddDevice(device);
        bluetooth.Allow(device, "https://example.com", services: null);
        bluetooth.Allow(device, "https://other.example", services: null);
        var options = new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } };
        const string ConnectScript = """
            (async () => {
              const [device] = await navigator.bluetooth.getDevices();
              device.ongattserverdisconnected = () => log.push('disconnected');
              await device.gatt.connect();
              const service = await device.gatt.getPrimaryService('heart_rate');
              const measurement = await service.getCharacteristic('heart_rate_measurement');
              measurement.oncharacteristicvaluechanged = e => log.push(e.target.value.getUint8(1));
              await measurement.startNotifications();
              window.gatt = device.gatt;
              document.title = device.gatt.connected;
            })()
            """;
        const string LogScript = "setTimeout(() => document.title = [...log, gatt.connected].join('|'), 0)";

        // Each window has its own event loop: RunAsync runs the one of the last window
        var document = Load("<script>" + BluetoothScript + "</script>", options);
        Assert.Equal("true", await RunAsync(document, ConnectScript));
        var other = Load("<script>" + BluetoothScript + "</script>", options, "https://other.example/");
        Assert.Equal("true", await RunAsync(other, ConnectScript));

        // The notification sent before the permission is revoked is delivered after it: the window does not get it
        var measurement = device.Services[0].Characteristics[0];
        measurement.NotifyValueChanged(new byte[] { 0, 72 });
        Assert.True(bluetooth.Revoke(device, "https://example.com"));
        measurement.NotifyValueChanged(new byte[] { 0, 73 });
        Assert.Equal("disconnected|false", await RunBothAsync(document, other, LogScript));
        Assert.Equal("72|73|true", await RunAsync(other, LogScript));
        Assert.True(device.IsConnected);

        Assert.True(bluetooth.Revoke(device, "https://other.example"));
        Assert.Equal("72|73|disconnected|false", await RunAsync(other, LogScript));
        Assert.False(device.IsConnected);
    }

    [Fact]
    public async Task Bluetooth_EachOpaqueOriginHasItsOwnDevices()
    {
        var bluetooth = new FirstBluetoothDeviceChooser();
        bluetooth.AddDevice(CreateHeartRateMonitor());
        var document = Load("""
            <iframe sandbox="allow-scripts" allow="bluetooth" srcdoc="<p>"></iframe>
            <iframe sandbox="allow-scripts" allow="bluetooth" srcdoc="<p>"></iframe>
            """, new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } });
        Document[] frames = [document.BrowsingContext!.Children[0].Document, document.BrowsingContext.Children[1].Document];
        foreach (var frame in frames)
        {
            Assert.Equal("null", frame.DefaultView!.Origin);
            Run(frame, BluetoothScript);
        }

        Activate(frames[0]);
        Assert.Equal("Heart Rate Monitor", await RunAsync(frames[0], "request({ filters: [{ services: ['heart_rate'] }] })"));
        Assert.Equal("1", await RunAsync(frames[0], "count()"));
        Assert.Equal("0", await RunAsync(frames[1], "count()"));
        Assert.Empty(bluetooth.GetAllowedDevices("null"));
    }

    [Fact]
    public async Task Bluetooth_Blocklist()
    {
        var bluetooth = new FirstBluetoothDeviceChooser();
        var device = new BluetoothHostDevice("00:00:00:00:00:01", "Keyboard") { ServiceUuids = [BluetoothUuid.GetService("human_interface_device"), BluetoothUuid.GetService("battery_service")] };
        device.AddService(new BluetoothHostService(BluetoothUuid.GetService("human_interface_device")));
        device.AddService(new BluetoothHostService(BluetoothUuid.GetService("battery_service")));
        bluetooth.AddDevice(device);
        var document = Load("<script>" + BluetoothScript + "</script>", new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } });

        Activate(document);
        Assert.Equal("SecurityError", await RunAsync(document, "request({ filters: [{ services: ['human_interface_device'] }] })"));
        Assert.Equal("Keyboard", await RunAsync(document, "request({ acceptAllDevices: true, optionalServices: ['human_interface_device', 'battery_service'] })"));

        // The blocklisted service was removed from the optional services: the origin cannot use it
        Assert.Equal("SecurityError,0000180f-0000-1000-8000-00805f9b34fb", await RunAsync(document, """
            (async () => {
              await device.gatt.connect();
              const results = [];
              await device.gatt.getPrimaryService('human_interface_device').catch(e => results.push(e.name));
              results.push((await device.gatt.getPrimaryServices()).map(s => s.uuid).join());
              document.title = results.join();
            })()
            """));
    }

    [Fact]
    public async Task Bluetooth_AvailabilityChanged()
    {
        var bluetooth = new BluetoothProvider();
        var document = Load("""
            <script>
            navigator.bluetooth.onavailabilitychanged = e => document.title = e.value;
            </script>
            """, new BrowsingContextOptions { Bluetooth = new BluetoothOptions { Provider = bluetooth } });

        bluetooth.AdapterState = BluetoothAdapterState.PoweredOff;
        Assert.Equal("", await RunAsync(document));
        bluetooth.AdapterState = BluetoothAdapterState.Absent;
        Assert.Equal("false", await RunAsync(document));
        Activate(document);
        Assert.Equal("NotFoundError", await RunAsync(document, "navigator.bluetooth.requestDevice({ acceptAllDevices: true }).catch(e => document.title = e.name)"));
    }

    [Fact]
    public void BluetoothUuid_ResolvesTheNamesAndTheAliases()
    {
        Assert.Equal("0000180d-0000-1000-8000-00805f9b34fb", BluetoothUuid.GetService("heart_rate"));
        Assert.Equal("0000180d-0000-1000-8000-00805f9b34fb", BluetoothUuid.GetService(0x180Du));
        Assert.Equal("00002a37-0000-1000-8000-00805f9b34fb", BluetoothUuid.GetCharacteristic("heart_rate_measurement"));
        Assert.Equal("00002902-0000-1000-8000-00805f9b34fb", BluetoothUuid.GetDescriptor("gatt.client_characteristic_configuration"));
        Assert.Equal("deadbeef-0000-1000-8000-00805f9b34fb", BluetoothUuid.CanonicalUuid(0xDEADBEEF));

        Assert.Throws<TypeErrorException>(() => BluetoothUuid.GetService("heart_rate_measurement"));
        Assert.Throws<TypeErrorException>(() => BluetoothUuid.GetService("0000180D-0000-1000-8000-00805F9B34FB"));
        Assert.False(BluetoothUuid.IsValidUuid("0000180d"));
    }

    [Fact]
    public void Bluetooth_IsOnlyExposedToTheSecureContexts()
    {
        Assert.Equal("false,true", Run(Load("<script>document.title = ['bluetooth' in navigator, typeof BluetoothDevice === 'undefined'].join();</script>", url: "http://example.com/")));
    }

    // Window Management

    private static PermissionStore GrantWindowManagement()
    {
        var permissions = new PermissionStore();
        permissions.SetState("window-management", PermissionState.Granted);
        return permissions;
    }

    [Fact]
    public async Task WindowManagement_GetScreenDetails_ListsTheScreensOfTheProvider()
    {
        #region WebPlatform_Screens
        // A laptop with an external monitor on its left: the coordinates are relative to the top left corner of the laptop screen
        var screens = new ScreenProvider();
        screens.AddScreen(new DeviceScreen(0, 0, 1440, 900) { AvailHeight = 875, IsPrimary = true, IsInternal = true, DevicePixelRatio = 2, Label = "Built-in Retina Display" });
        screens.AddScreen(new DeviceScreen(-2560, 0, 2560, 1440) { Label = "External Monitor" });
        var options = new BrowsingContextOptions
        {
            Screens = new ScreenOptions { Provider = screens },
        };
        #endregion

        options = new BrowsingContextOptions { Screens = options.Screens, Permissions = GrantWindowManagement() };
        var document = Load("<script>window.log = [];</script>", options);
        Assert.Equal("true,1440,875|External Monitor,-2560,false|Built-in Retina Display,0,true|Built-in Retina Display,true", await RunAsync(document, """
            (async () => {
              const details = await getScreenDetails();
              log.push([screen.isExtended, screen.width, screen.availHeight].join());
              for (const s of details.screens) log.push([s.label, s.left, s.isPrimary].join());
              log.push([details.currentScreen.label, details.currentScreen === details.screens[1] && details === await getScreenDetails()].join());
              document.title = log.join('|');
            })()
            """));
    }

    [Fact]
    public async Task WindowManagement_WithoutProvider_HasTheScreenOfTheViewport()
    {
        var document = Load("<script></script>", new BrowsingContextOptions { Permissions = GrantWindowManagement() });

        Assert.Equal("false,1,true,0,true", await RunAsync(document, """
            getScreenDetails().then(d => document.title = [
              screen.isExtended, d.screens.length, d.screens[0].width === screen.width && d.screens[0].height === screen.height,
              d.currentScreen.left, d.currentScreen.isPrimary].join())
            """));
    }

    [Fact]
    public async Task WindowManagement_PermissionDenied_IsRejectedWithNotAllowedError()
    {
        var document = Load("<script></script>");

        Assert.Equal("NotAllowedError", await RunAsync(document, "getScreenDetails().catch(e => document.title = e.name)"));
    }

    [Fact]
    public async Task WindowManagement_FullscreenOnAScreen_MovesTheWindow()
    {
        var screens = new ScreenProvider();
        screens.AddScreen(new DeviceScreen(0, 0, 1920, 1080) { IsPrimary = true, Label = "A" });
        screens.AddScreen(new DeviceScreen(1920, 0, 1280, 1024) { Label = "B" });
        var document = Load("""
            <script>
            window.log = [];
            getScreenDetails().then(d => {
              window.details = d;
              d.oncurrentscreenchange = () => log.push('current ' + d.currentScreen.label);
            });
            </script>
            """, new BrowsingContextOptions { Screens = new ScreenOptions { Provider = screens }, Permissions = GrantWindowManagement() });
        await RunAsync(document);

        Activate(document);
        Assert.Equal("1920,0,1280x1024", await RunAsync(document, """
            document.documentElement.requestFullscreen({ screen: details.screens[1] })
              .then(() => document.title = [screenX, screenY, outerWidth + 'x' + outerHeight].join())
            """));
        Assert.Equal("current B|current A|0,A", await RunAsync(document, """
            document.exitFullscreen()
              .then(() => new Promise(resolve => setTimeout(resolve, 0)))
              .then(() => document.title = [...log, [screenX, details.currentScreen.label].join()].join('|'))
            """));
    }

    [Fact]
    public async Task WindowManagement_ScreenChanges_FireTheEvents()
    {
        var screens = new ScreenProvider();
        var laptop = new DeviceScreen(0, 0, 1920, 1080) { IsPrimary = true, Label = "Laptop" };
        screens.AddScreen(laptop);
        var document = Load("""
            <script>
            window.log = [];
            screen.onchange = () => log.push('screen change ' + screen.width);
            getScreenDetails().then(d => {
              d.onscreenschange = () => log.push('screens ' + d.screens.length);
              d.oncurrentscreenchange = () => log.push('current ' + d.currentScreen.label);
              d.screens[0].onchange = e => log.push('change ' + e.target.label);
            });
            </script>
            """, new BrowsingContextOptions { Screens = new ScreenOptions { Provider = screens }, Permissions = GrantWindowManagement() });
        await RunAsync(document);

        laptop.Label = "Built-in display";
        await RunAsync(document);
        var monitor = new DeviceScreen(1920, 0, 2560, 1440) { Label = "Monitor" };
        screens.AddScreen(monitor);
        await RunAsync(document);
        laptop.Width = 1600;
        await RunAsync(document);
        Assert.True(screens.RemoveScreen(monitor));
        await RunAsync(document);

        Assert.Equal("change Built-in display|current Built-in display|screens 2|change Built-in display|current Built-in display|screen change 1600|screens 1", await RunAsync(document, "document.title = log.join('|')"));
    }

    [Fact]
    public async Task WindowManagement_DisplayStateChanges_AreRejectedOutsideOfAnInstalledWebApp()
    {
        var document = Load("<script></script>");

        Assert.Equal("InvalidStateError,InvalidStateError,InvalidStateError,InvalidStateError", await RunAsync(document, """
            Promise.allSettled([maximize(), minimize(), restore(), setResizable(false)]).then(r => document.title = r.map(x => x.reason.name).join())
            """));
    }

    // Web Serial

    #region WebPlatform_SerialHostPort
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
    #endregion

    #region WebPlatform_SerialPortChooser
    // The port chooser of requestPort(): the user picks the first port that matches the filters of the page
    private sealed class FirstSerialPortChooser : SerialProvider
    {
        public override Task<SerialHostPort?> RequestPort(SerialPortRequest request) => Task.FromResult(request.Ports.Count > 0 ? request.Ports[0] : null);
    }
    #endregion

    [Fact]
    public async Task Serial_RequestPort_OpensAndExchangesBytes()
    {
        #region WebPlatform_Serial
        var serial = new FirstSerialPortChooser();
        serial.Connect(new LoopbackSerialPort());
        var options = new BrowsingContextOptions
        {
            Serial = new WebSerialOptions { Provider = serial },
        };
        #endregion

        var document = Load("<script>window.request = filters => navigator.serial.requestPort({ filters }).then(p => { window.port = p; document.title = p.getInfo().usbVendorId; }, e => document.title = e.name);</script>", options);
        Assert.Equal("SecurityError", await RunAsync(document, "request([{ usbVendorId: 0x2341 }])"));

        Activate(document);
        Assert.Equal("TypeError", await RunAsync(document, "request([{ usbProductId: 0x0043 }])"));
        Assert.Equal("NotFoundError", await RunAsync(document, "request([{ usbVendorId: 0x1234 }])"));
        Assert.Equal("9025", await RunAsync(document, "request([{ usbVendorId: 0x2341, usbProductId: 0x0043 }])"));

        Assert.Equal("TypeError,null,1|2|3,true,TypeError,InvalidStateError,1", await RunAsync(document, """
            (async () => {
              const results = [];
              await port.open({ baudRate: 9600, dataBits: 6 }).catch(e => results.push(e.name));
              results.push(String(port.readable));
              await port.open({ baudRate: 9600 });
              const writer = port.writable.getWriter();
              await writer.write(new Uint8Array([1, 2, 3]));
              writer.releaseLock();
              const reader = port.readable.getReader();
              const { value } = await reader.read();
              results.push(value.join('|'), (await port.getSignals()).clearToSend);
              await port.close().catch(e => results.push(e.name));
              reader.releaseLock();
              await port.close();
              await port.close().catch(e => results.push(e.name));
              results.push((await navigator.serial.getPorts()).length);
              document.title = results.join();
            })()
            """));
    }

    // A port that receives 64 bytes at each read. The buffers of the reads are the ones that the host gets
    private sealed class BurstSerialPort : SerialHostPort
    {
        public HashSet<Memory<byte>> Buffers { get; } = [];

        public byte Value { get; set; } = 1;

        /// <summary>Gets or sets the pending read that ignores its cancellation token, or null when the reads complete at once.</summary>
        public TaskCompletionSource<int>? PendingRead { get; set; }

        public override Task<SerialConnection> OpenAsync(SerialConnectionOptions options, CancellationToken cancellationToken) => Task.FromResult<SerialConnection>(new Connection(this));

        private sealed class Connection(BurstSerialPort port) : SerialConnection
        {
            public override Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken)
            {
                port.Buffers.Add(buffer);
                buffer.Span[..64].Fill(port.Value);
                return port.PendingRead?.Task ?? Task.FromResult(64);
            }

            public override Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task CloseAsync() => Task.CompletedTask;
        }
    }

    [Theory]
    [InlineData(65_536)]
    [InlineData(16_777_216)]
    public async Task Serial_Read_UsesOneBuffer(int bufferSize)
    {
        var serial = new SerialProvider();
        var port = new BurstSerialPort();
        serial.Connect(port);
        serial.Allow(port, "https://example.com");
        var document = Load("<script></script>", new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        Assert.Equal("19200", await RunAsync(document, $$"""
            (async () => {
              const [port] = await navigator.serial.getPorts();
              await port.open({ baudRate: 115200, bufferSize: {{bufferSize}} });
              const reader = port.readable.getReader();
              let sum = 0;
              for (let i = 0; i < 300; i++) sum += (await reader.read()).value.reduce((a, b) => a + b);
              document.title = sum;
            })()
            """));

        Assert.Equal(bufferSize, Assert.Single(port.Buffers).Length);
    }

    [Fact]
    public async Task Serial_Read_TheBufferOfACanceledReadIsNotUsedAgain()
    {
        var serial = new SerialProvider();
        var port = new BurstSerialPort { PendingRead = new TaskCompletionSource<int>() };
        serial.Connect(port);
        serial.Allow(port, "https://example.com");
        var document = Load("<script></script>", new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        await RunAsync(document, """
            (async () => {
              window.port = (await navigator.serial.getPorts())[0];
              await port.open({ baudRate: 115200 });
              window.reader = port.readable.getReader();
              reader.read();
            })()
            """);
        var canceled = Assert.Single(port.Buffers);

        // The host still writes in the buffer of the canceled read, before and after its task completes
        await RunAsync(document, "reader.cancel()");
        var pendingRead = port.PendingRead;
        port.PendingRead = null;
        port.Value = 2;
        await RunAsync(document, "window.reader = port.readable.getReader(); reader.read().then(r => window.chunk = r.value);");
        canceled.Span.Fill(9);
        pendingRead.SetResult(64);
        await RunAsync(document, "reader.read().then(r => window.nextChunk = r.value);");
        canceled.Span.Fill(9);

        Assert.Equal("64 2 64 2", await RunAsync(document, "document.title = [chunk.length, ...new Set(chunk), nextChunk.length, ...new Set(nextChunk)].join(' ')"));
        Assert.Equal(2, port.Buffers.Count);
    }

    [Fact]
    public async Task Serial_Disconnect_ErrorsTheReadableStream()
    {
        var serial = new SerialProvider();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        serial.Allow(port, "https://example.com");
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        await RunAsync(document, """
            (async () => {
              const [port] = await navigator.serial.getPorts();
              window.port = port;
              navigator.serial.ondisconnect = e => log.push('disconnect ' + e.target.connected);
              await port.open({ baudRate: 115200 });
              port.readable.getReader().read().catch(e => log.push(e.name));
            })()
            """);

        Assert.True(serial.Disconnect(port));
        Assert.Equal("disconnect false|NetworkError|null", await RunAsync(document, "setTimeout(() => document.title = [...log, String(port.readable)].join('|'), 0)"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Serial_ForgottenPort_CanBeOpenedOnceAllowedAgain(bool allowedByTheHost)
    {
        var serial = new FirstSerialPortChooser();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        var document = Load("""
            <script>
            const run = promise => promise.then(result => document.title = result, e => document.title = e.name + ': ' + e.message);
            async function use(port) {
              await port.open({ baudRate: 9600 });
              await port.writable.getWriter().write(new Uint8Array([1, 2, 3]));
              return (await port.readable.getReader().read()).value.join();
            }
            </script>
            """, new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        Activate(document);
        Assert.Equal("1,2,3", await RunAsync(document, "run(navigator.serial.requestPort().then(p => use(window.port = p)))"));
        Assert.Equal("InvalidStateError: The port was forgotten.", await RunAsync(document, "run(port.forget().then(() => port.open({ baudRate: 9600 })))"));

        if (allowedByTheHost)
        {
            Assert.Equal("0", await RunAsync(document, "run(navigator.serial.getPorts().then(ports => ports.length))"));
            serial.Allow(port, "https://example.com");
            Assert.Equal("1,2,3", await RunAsync(document, "run(navigator.serial.getPorts().then(([port]) => use(port)))"));
        }
        else
        {
            Activate(document);
            Assert.Equal("1,2,3", await RunAsync(document, "run(navigator.serial.requestPort().then(use))"));
        }
    }

    [Fact]
    public async Task Serial_RevokedPermission_ClosesThePort()
    {
        var serial = new SerialProvider();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        serial.Allow(port, "https://example.com");
        var document = Load("<script></script>", new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        Assert.Equal("true", await RunAsync(document, """
            (async () => {
              const [port] = await navigator.serial.getPorts();
              window.port = port;
              await port.open({ baudRate: 9600 });
              window.writer = port.writable.getWriter();
              window.reading = port.readable.getReader().read().then(() => 'read', e => e.name);
              document.title = port.readable !== null;
            })()
            """));

        // The port is closed in a task: until then, the operations fail, and the device does not get the bytes
        serial.Revoke(port, "https://example.com");
        Assert.Equal("NetworkError,NetworkError|NetworkError|NetworkError|null|NetworkError", await RunAsync(document, """
            (async () => {
              const signals = await Promise.allSettled([port.setSignals({ dataTerminalReady: true }), port.getSignals()]);
              const write = await writer.write(new Uint8Array([1, 2, 3])).then(() => 'written', e => e.name);
              const read = await reading;
              await new Promise(resolve => setTimeout(resolve, 0));
              const readable = String(port.readable);
              const open = await port.open({ baudRate: 9600 }).then(() => 'opened', e => e.name);
              document.title = [signals.map(r => r.reason?.name ?? r.status).join(), write, read, readable, open].join('|');
            })()
            """));

        serial.Allow(port, "https://example.com");
        Assert.Equal("true", await RunAsync(document, "port.open({ baudRate: 9600 }).then(() => document.title = port.readable !== null)"));
    }

    [Fact]
    public async Task Serial_ForgetInAnotherWindow_ClosesThePortsOfTheOrigin()
    {
        var serial = new SerialProvider();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        serial.Allow(port, "https://example.com");
        serial.Allow(port, "https://other.example");
        var options = new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } };
        const string OpenScript = """
            navigator.serial.getPorts().then(async ([port]) => {
              window.port = port;
              await port.open({ baudRate: 9600 });
              document.title = port.readable !== null;
            })
            """;
        const string OpenedScript = "setTimeout(() => document.title = port.readable !== null, 0)";

        // Each window has its own event loop: RunAsync runs the one of the last window
        var document = Load("<script></script>", options);
        Assert.Equal("true", await RunAsync(document, OpenScript));
        var other = Load("<script></script>", options, "https://other.example/");
        Assert.Equal("true", await RunAsync(other, OpenScript));
        var forgetting = Load("<script></script>", options);
        Assert.Equal("true", await RunAsync(forgetting, OpenScript));

        Assert.Equal("false", await RunBothAsync(forgetting, document, "port.forget().then(() => document.title = port.readable !== null)"));
        Assert.Equal("false", await RunBothAsync(document, other, OpenedScript));
        Assert.Equal("true", await RunBothAsync(other, document, OpenedScript));
        Assert.False(serial.IsAllowed(port, "https://example.com"));
    }

    [Fact]
    public async Task Serial_EachOpaqueOriginHasItsOwnPorts()
    {
        var serial = new FirstSerialPortChooser();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        var document = Load("""
            <iframe sandbox="allow-scripts" allow="serial" srcdoc="<p>"></iframe>
            <iframe sandbox="allow-scripts" allow="serial" srcdoc="<p>"></iframe>
            """, new BrowsingContextOptions { Serial = new WebSerialOptions { Provider = serial } });
        Document[] frames = [document.BrowsingContext!.Children[0].Document, document.BrowsingContext.Children[1].Document];
        foreach (var frame in frames)
        {
            Assert.Equal("null", frame.DefaultView!.Origin);
        }

        const string CountScript = "navigator.serial.getPorts().then(p => document.title = p.length)";
        Activate(frames[0]);
        Assert.Equal("9025", await RunAsync(frames[0], "navigator.serial.requestPort().then(p => document.title = p.getInfo().usbVendorId)"));
        Assert.Equal("1", await RunAsync(frames[0], CountScript));
        Assert.Equal("0", await RunAsync(frames[1], CountScript));
        Assert.False(serial.IsAllowed(port, "null"));
    }

    [Fact]
    public async Task Serial_OpaqueTopLevelOrigin_IsASecurityError()
    {
        var serial = new FirstSerialPortChooser();
        var port = new LoopbackSerialPort();
        serial.Connect(port);
        serial.Allow(port, "null");
        var context = _contexts.Create(new BrowsingContextOptions { ScriptEngine = _engine, Serial = new WebSerialOptions { Provider = serial } });
        var document = context.Navigate("https://example.com/", _ => new DocumentResource("<p>") { Headers = [new("Content-Security-Policy", "sandbox allow-scripts")] });
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("null", document.DefaultView!.Origin);

        Activate(document);
        Assert.Equal("SecurityError,SecurityError", await RunAsync(document, """
            Promise.allSettled([navigator.serial.getPorts(), navigator.serial.requestPort()])
              .then(results => document.title = results.map(r => r.reason?.name ?? r.status).join())
            """));
    }

    [Fact]
    public void Serial_IsOnlyExposedToTheSecureContexts()
    {
        Assert.Equal("false,true", Run(Load("<script>document.title = ['serial' in navigator, typeof SerialPort === 'undefined'].join();</script>", url: "http://example.com/")));
    }

    // WebHID

    #region WebPlatform_HidHostDevice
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
    #endregion

    private sealed class FirstHidDeviceChooser : HidProvider
    {
        public override Task<HidHostDevice?> RequestDevice(HidDeviceRequest request) => Task.FromResult(request.Devices.Count > 0 ? request.Devices[0] : null);
    }

    [Fact]
    public async Task Hid_RequestDevice_ParsesTheCollectionsAndExchangesReports()
    {
        #region WebPlatform_Hid
        var hid = new FirstHidDeviceChooser();
        hid.Connect(new EchoHidDevice());
        var options = new BrowsingContextOptions
        {
            Hid = new HidOptions { Provider = hid },
        };
        #endregion

        var document = Load("<script>window.log = [];</script>", options);
        Activate(document);
        Assert.Equal("0,1", await RunAsync(document, """
            Promise.all([
              navigator.hid.requestDevice({ filters: [{ usagePage: 0x0001 }] }),
              navigator.hid.requestDevice({ filters: [{ vendorId: 0x1234, usagePage: 0xFF00, usage: 1 }] }),
            ]).then(([none, devices]) => { window.device = devices[0]; document.title = [none.length, devices.length].join(); })
            """));

        Assert.Equal("Echo Device,65280,1,1,1,8,8,4278190082,255,2,4", await RunAsync(document, """
            const c = device.collections[0];
            const item = c.inputReports[0].items[0];
            document.title = [device.productName, c.usagePage, c.usage, c.type, c.inputReports[0].reportId, item.reportSize, item.reportCount,
              item.usages[0], item.logicalMaximum, c.featureReports[0].reportId, c.featureReports[0].items[0].reportCount].join();
            """));

        Assert.Equal("InvalidStateError,TypeError,1:7|8,5|6", await RunAsync(document, """
            (async () => {
              const results = [];
              await device.sendReport(1, new Uint8Array([7, 8])).catch(e => results.push(e.name));
              await device.open();
              await device.sendReport(0, new Uint8Array([7, 8])).catch(e => results.push(e.name));
              device.oninputreport = e => log.push(e.reportId + ':' + new Uint8Array(e.data.buffer).join('|'));
              await device.sendReport(1, new Uint8Array([7, 8]));
              await new Promise(resolve => setTimeout(resolve, 0));
              await device.sendFeatureReport(2, new Uint8Array([5, 6]));
              const feature = await device.receiveFeatureReport(2);
              results.push(...log, new Uint8Array(feature.buffer).join('|'));
              await device.close();
              document.title = results.join();
            })()
            """));
    }

    [Fact]
    public async Task Hid_BlockedReports_AreRejectedWithNotAllowedError()
    {
        // A keyboard (usage page 1, usage 6): its reports are blocked, so that a page cannot log the keys
        var hid = new HidProvider();
        var keyboard = new EchoHidDeviceWithDescriptor([0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x75, 0x08, 0x95, 0x01, 0x91, 0x02, 0xC0]);
        hid.Connect(keyboard);
        hid.Allow(keyboard, "https://example.com");
        var document = Load("<script></script>", new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });

        Assert.Equal("NotAllowedError", await RunAsync(document, """
            navigator.hid.getDevices().then(async ([device]) => {
              await device.open();
              await device.sendReport(0, new Uint8Array([1])).catch(e => document.title = e.name);
            })
            """));
    }

    [Fact]
    public async Task Hid_BlockedReports_IncludeTheReportsThatTheDescriptorDoesNotDeclare()
    {
        // The reports that no collection declares are checked against every top-level collection: the keyboards stay protected,
        // and the undeclared reports of a vendor-defined device are still sent
        var hid = new HidProvider();
        var keyboard = new EchoHidDeviceWithDescriptor([0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x75, 0x08, 0x95, 0x01, 0x91, 0x02, 0xC0]);
        var keyboardWithReportIds = new EchoHidDeviceWithDescriptor([0x05, 0x01, 0x09, 0x06, 0xA1, 0x01, 0x85, 0x01, 0x75, 0x08, 0x95, 0x01, 0x91, 0x02, 0xC0]);
        var vendorDevice = new EchoHidDeviceWithDescriptor([0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0x85, 0x01, 0x75, 0x08, 0x95, 0x01, 0x91, 0x02, 0xC0]);
        foreach (var device in new[] { keyboard, keyboardWithReportIds, vendorDevice })
        {
            hid.Connect(device);
            hid.Allow(device, "https://example.com");
        }

        var document = Load("<script></script>", new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });

        Assert.Equal("NotAllowedError,NotAllowedError,NotAllowedError,NotAllowedError,ok,ok", await RunAsync(document, """
            navigator.hid.getDevices().then(async ([keyboard, keyboardWithReportIds, vendorDevice]) => {
              const results = [];
              const run = promise => promise.then(() => results.push('ok'), e => results.push(e.name));
              await Promise.all([keyboard.open(), keyboardWithReportIds.open(), vendorDevice.open()]);
              await run(keyboard.sendFeatureReport(0, new Uint8Array([1])));
              await run(keyboard.receiveFeatureReport(0));
              await run(keyboardWithReportIds.sendReport(0x42, new Uint8Array([1])));
              await run(keyboardWithReportIds.sendFeatureReport(0x42, new Uint8Array([1])));
              await run(vendorDevice.sendReport(0x42, new Uint8Array([1])));
              await run(vendorDevice.sendFeatureReport(0x42, new Uint8Array([1])));
              document.title = results.join();
            })
            """));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Hid_ForgottenDevice_CanBeOpenedOnceAllowedAgain(bool allowedByTheHost)
    {
        var hid = new FirstHidDeviceChooser();
        var device = new EchoHidDevice();
        hid.Connect(device);
        var document = Load("""
            <script>
            const run = promise => promise.then(result => document.title = result, e => document.title = e.name + ': ' + e.message);
            async function use(device) {
              await device.open();
              const report = new Promise(resolve => device.oninputreport = e => resolve(e.reportId + ' ' + e.data.getUint8(0)));
              await device.sendReport(1, new Uint8Array(8).fill(7));
              return report;
            }
            </script>
            """, new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });
        Activate(document);
        Assert.Equal("1 7", await RunAsync(document, "run(navigator.hid.requestDevice({ filters: [] }).then(([d]) => use(window.device = d)))"));
        Assert.Equal("InvalidStateError: The device was forgotten.", await RunAsync(document, "run(device.forget().then(() => device.open()))"));

        if (allowedByTheHost)
        {
            Assert.Equal("0", await RunAsync(document, "run(navigator.hid.getDevices().then(devices => devices.length))"));
            hid.Allow(device, "https://example.com");
            Assert.Equal("1 7", await RunAsync(document, "run(navigator.hid.getDevices().then(([d]) => use(d)))"));
        }
        else
        {
            Activate(document);
            Assert.Equal("1 7", await RunAsync(document, "run(navigator.hid.requestDevice({ filters: [] }).then(([d]) => use(d)))"));
        }
    }

    [Fact]
    public async Task Hid_RequestDevice_WaitsForTheEndOfForget()
    {
        var hid = new FirstHidDeviceChooser();
        var closing = new TaskCompletionSource();
        var device = new SlowClosingHidDevice(closing.Task);
        hid.Connect(device);
        var document = Load("<script></script>", new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });
        Activate(document);
        await RunAsync(document, """
            (async () => {
              const [device] = await navigator.hid.requestDevice({ filters: [] });
              await device.open();
              device.forget();
              const [same] = await navigator.hid.requestDevice({ filters: [] });
              await same.open();
              document.title = [same === device, same.opened].join();
            })().catch(e => document.title = e.name + e.message)
            """);
        Assert.Equal("", document.Title);

        closing.SetResult();
        Assert.Equal("true,true", await RunAsync(document));
    }

    private sealed class SlowClosingHidDevice(Task closing) : HidHostDevice(0x1234, 0x5678, "Device", new byte[] { 0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0xC0 })
    {
        public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<HidDeviceSession>(new Session(closing));

        private sealed class Session(Task closing) : HidDeviceSession
        {
            public override Task SendReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task SendFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task<ReadOnlyMemory<byte>> ReceiveFeatureReportAsync(byte reportId, CancellationToken cancellationToken) => Task.FromResult(ReadOnlyMemory<byte>.Empty);

            public override Task CloseAsync() => closing;
        }
    }

    [Fact]
    public async Task Hid_RevokedPermission_ClosesTheDeviceAndRejectsTheReports()
    {
        var hid = new HidProvider();
        var device = new EchoHidDevice();
        hid.Connect(device);
        hid.Allow(device, "https://example.com");
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });
        Assert.Equal("true", await RunAsync(document, """
            navigator.hid.getDevices().then(async ([device]) => {
              window.device = device;
              device.oninputreport = e => log.push('input');
              await device.open();
              document.title = device.opened;
            })
            """));

        // The input report of the device (the echo of the output report) is delivered after the permission is revoked: the
        // page does not get it. The device is closed in a task: until then, the reports fail.
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, "device.sendReport(1, new Uint8Array([7]))");
        hid.Revoke(device, "https://example.com");
        Assert.Equal("NotAllowedError,NotAllowedError,NotAllowedError|false|NotAllowedError|", await RunAsync(document, """
            (async () => {
              const results = await Promise.allSettled([
                device.sendReport(1, new Uint8Array([1])),
                device.sendFeatureReport(2, new Uint8Array([1])),
                device.receiveFeatureReport(2),
              ]);
              await new Promise(resolve => setTimeout(resolve, 0));
              const opened = device.opened;
              const open = await device.open().then(() => 'opened', e => e.name);
              document.title = [results.map(r => r.reason?.name ?? r.status).join(), opened, open, log.join()].join('|');
            })()
            """));

        hid.Allow(device, "https://example.com");
        Assert.Equal("true", await RunAsync(document, "device.open().then(() => document.title = device.opened)"));
    }

    [Fact]
    public async Task Hid_ForgetInAnotherWindow_ClosesTheDevicesOfTheOrigin()
    {
        var hid = new HidProvider();
        var device = new EchoHidDevice();
        hid.Connect(device);
        hid.Allow(device, "https://example.com");
        hid.Allow(device, "https://other.example");
        var options = new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } };
        const string OpenScript = """
            navigator.hid.getDevices().then(async ([device]) => {
              window.device = device;
              await device.open();
              document.title = device.opened;
            })
            """;
        const string OpenedScript = "setTimeout(() => document.title = device.opened, 0)";

        // Each window has its own event loop: RunAsync runs the one of the last window
        var document = Load("<script></script>", options);
        Assert.Equal("true", await RunAsync(document, OpenScript));
        var other = Load("<script></script>", options, "https://other.example/");
        Assert.Equal("true", await RunAsync(other, OpenScript));
        var forgetting = Load("<script></script>", options);
        Assert.Equal("true", await RunAsync(forgetting, OpenScript));

        Assert.Equal("false", await RunBothAsync(forgetting, document, "device.forget().then(() => document.title = device.opened)"));
        Assert.Equal("false", await RunBothAsync(document, other, OpenedScript));
        Assert.Equal("true", await RunBothAsync(other, document, OpenedScript));
        Assert.False(hid.IsAllowed(device, "https://example.com"));
    }

    [Fact]
    public async Task Hid_EachOpaqueOriginHasItsOwnDevices()
    {
        var hid = new FirstHidDeviceChooser();
        var device = new EchoHidDevice();
        hid.Connect(device);
        var document = Load("""
            <iframe sandbox="allow-scripts" allow="hid" srcdoc="<p>"></iframe>
            <iframe sandbox="allow-scripts" allow="hid" srcdoc="<p>"></iframe>
            """, new BrowsingContextOptions { Hid = new HidOptions { Provider = hid } });
        Document[] frames = [document.BrowsingContext!.Children[0].Document, document.BrowsingContext.Children[1].Document];
        foreach (var frame in frames)
        {
            Assert.Equal("null", frame.DefaultView!.Origin);
        }

        const string CountScript = "navigator.hid.getDevices().then(d => document.title = d.length)";
        Activate(frames[0]);
        Assert.Equal("Echo Device", await RunAsync(frames[0], "navigator.hid.requestDevice({ filters: [{ vendorId: 0x1234 }] }).then(d => document.title = d.map(d => d.productName).join())"));
        Assert.Equal("1", await RunAsync(frames[0], CountScript));
        Assert.Equal("0", await RunAsync(frames[1], CountScript));
        Assert.False(hid.IsAllowed(device, "null"));
    }

    private sealed class EchoHidDeviceWithDescriptor(byte[] descriptor) : HidHostDevice(0x1111, 0x2222, "Device", descriptor)
    {
        public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => Task.FromResult<HidDeviceSession>(new NullSession());

        private sealed class NullSession : HidDeviceSession
        {
            public override Task SendReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task SendFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task<ReadOnlyMemory<byte>> ReceiveFeatureReportAsync(byte reportId, CancellationToken cancellationToken) => Task.FromResult(ReadOnlyMemory<byte>.Empty);

            public override Task CloseAsync() => Task.CompletedTask;
        }
    }

    [Fact]
    public void Hid_ReportDescriptor_IsParsed()
    {
        // A mouse: a Pointer physical collection nested in the Mouse application collection, 3 buttons, 5 bits of padding, X and Y
        var mouse = new EchoHidDeviceWithDescriptor(
        [
            0x05, 0x01, 0x09, 0x02, 0xA1, 0x01, 0x09, 0x01, 0xA1, 0x00, 0x05, 0x09, 0x19, 0x01, 0x29, 0x03, 0x15, 0x00, 0x25, 0x01,
            0x95, 0x03, 0x75, 0x01, 0x81, 0x02, 0x95, 0x01, 0x75, 0x05, 0x81, 0x03, 0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x15, 0x81,
            0x25, 0x7F, 0x75, 0x08, 0x95, 0x02, 0x81, 0x06, 0xC0, 0xC0,
        ]);

        var collection = Assert.Single(mouse.Collections);
        Assert.Equal((ushort)1, collection.UsagePage);
        Assert.Equal((ushort)2, collection.Usage);
        var pointer = Assert.Single(collection.Children!);
        Assert.Equal((byte)0, pointer.Type);
        Assert.False(mouse.UsesReportIds);
        var items = Assert.Single(collection.InputReports!).Items!;
        Assert.Equal(3, items.Count);
        Assert.True(items[0].IsRange);
        Assert.Equal(0x00090001u, items[0].UsageMinimum);
        Assert.True(items[1].IsConstant);
        Assert.Equal([0x00010030u, 0x00010031u], items[2].Usages);
        Assert.Equal(-127, items[2].LogicalMinimum);
        Assert.False(items[2].IsAbsolute);
    }

    [Fact]
    public void Hid_ReportDescriptor_CollectionUsesThePageOfAnExtendedUsage()
    {
        // A keyboard declared by a 4-byte usage (Generic Desktop, Keyboard) under a vendor-defined usage page
        var keyboard = new EchoHidDeviceWithDescriptor([0x06, 0x00, 0xFF, 0x0B, 0x06, 0x00, 0x01, 0x00, 0xA1, 0x01, 0x75, 0x08, 0x95, 0x01, 0x81, 0x02, 0xC0]);

        var collection = Assert.Single(keyboard.Collections);
        Assert.Equal((ushort)1, collection.UsagePage);
        Assert.Equal((ushort)6, collection.Usage);
        Assert.True(keyboard.Descriptor.IsBlocked(keyboard, HidReportType.Input, 0));
    }

    [Fact]
    public void Hid_ReportDescriptor_LimitsTheStringLookups()
    {
        // 2000 input items, each with its own range of string indices (String Minimum 0, String Maximum 0xFFFFFFFF)
        var descriptor = new List<byte> { 0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01 };
        for (var i = 0; i < 2000; i++)
        {
            descriptor.AddRange([0x89, 0x00, 0x9B, 0xFF, 0xFF, 0xFF, 0xFF, 0x81, 0x02]);
        }

        descriptor.Add(0xC0);
        var device = new HidDeviceWithStrings([.. descriptor]);
        var items = Assert.Single(Assert.Single(device.Collections).InputReports!).Items!;
        Assert.Equal(2000, items.Count);
        Assert.Equal(256, items[0].Strings!.Count);
        Assert.Empty(items[^1].Strings!);
        Assert.Equal(4096, device.Lookups);
    }

    private sealed class HidDeviceWithStrings(byte[] descriptor) : HidHostDevice(0x1111, 0x2222, "Device", descriptor)
    {
        public int Lookups { get; private set; }

        public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

        protected override string? GetString(uint index)
        {
            Lookups++;
            return "String";
        }
    }

    // Web MIDI

    #region WebPlatform_MidiHostOutput
    // A synthesizer of the application: it plays the messages that the page sends
    private sealed class Synthesizer() : MidiHostOutput("synth-1")
    {
        public List<byte[]> Messages { get; } = [];

        public override void Send(ReadOnlyMemory<byte> data, TimeSpan delay) => Messages.Add(data.ToArray());
    }
    #endregion

    private static PermissionStore GrantMidi()
    {
        var permissions = new PermissionStore();
        permissions.SetState("midi", PermissionState.Granted);
        return permissions;
    }

    [Fact]
    public async Task Midi_RequestAccess_ReceivesAndSendsMessages()
    {
        #region WebPlatform_Midi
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
        #endregion

        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Midi = options.Midi, Permissions = GrantMidi() });
        Assert.Equal("1,1,Keyboard,Contoso,input,connected,open", await RunAsync(document, """
            (async () => {
              window.access = await navigator.requestMIDIAccess();
              const input = access.inputs.get('keyboard-1');
              input.onmidimessage = e => log.push(Array.from(e.data).join(' '));
              await new Promise(resolve => input.onstatechange = resolve);
              document.title = [access.inputs.size, access.outputs.size, input.name, input.manufacturer, input.type, input.state, input.connection].join();
            })()
            """));

        // A note on and a note off with the running status, a system exclusive message split in two, and a clock inside it
        keyboard.Receive([0x90, 0x3C, 0x7F, 0x3C, 0x00]);
        keyboard.Receive([0xF0, 0x7E, 0xF8]);
        keyboard.Receive([0x01, 0xF7]);
        Assert.Equal("144 60 127|144 60 0|248", await RunAsync(document, "setTimeout(() => document.title = log.join('|'), 0)"));

        Assert.Equal("TypeError,TypeError,NotAllowedError,closed", await RunAsync(document, """
            (async () => {
              const output = access.outputs.get('synth-1');
              const results = [];
              for (const data of [[0x3C, 0x7F], [0x90, 0x3C], [0xF0, 0x01, 0xF7]]) {
                try { output.send(data); } catch (e) { results.push(e.name); }
              }

              results.push(output.connection);
              output.send([0x90, 0x3C, 0x7F, 0xFE, 0x80, 0x3C, 0x00]);
              document.title = results.join();
            })()
            """));
        Assert.Equal("144 60 127 254 128 60 0", string.Join(' ', synthesizer.Messages.Single()));
    }

    [Fact]
    public async Task Midi_Disconnect_MakesTheOpenPortPending()
    {
        var synthesizer = new Synthesizer();
        var midi = new MidiProvider();
        midi.Connect(synthesizer);
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Midi = new WebMidiOptions { Provider = midi }, Permissions = GrantMidi() });
        await RunAsync(document, """
            (async () => {
              window.access = await navigator.requestMIDIAccess({ sysex: true });
              window.output = access.outputs.get('synth-1');
              await output.open();
              access.onstatechange = e => log.push(e.port.id + ' ' + e.port.state + ' ' + e.port.connection);
            })()
            """);

        Assert.True(midi.Disconnect(synthesizer));
        Assert.Equal("synth-1 disconnected pending|0|InvalidStateError", await RunAsync(document, """
            setTimeout(() => {
              try { output.send([0xF0, 0x01, 0xF7]); } catch (e) { log.push(access.outputs.size, e.name); }
              document.title = log.join('|');
            }, 0)
            """));

        Run(document, """
            log.length = 0;
            access.addEventListener('statechange', () => {
              output.send([0xF0, 0x01, 0xF7]);
              document.title = [...log, access.outputs.size, access.sysexEnabled].join('|');
            });
            """);
        midi.Connect(synthesizer);
        Assert.Equal("synth-1 connected open|1|true", await RunAsync(document));
        Assert.Equal("240 1 247", string.Join(' ', synthesizer.Messages.Single()));
    }

    [Fact]
    public async Task Midi_RevokedPermission_DiscardsTheScheduledMessages()
    {
        var output = new SchedulingOutput();
        var midi = new MidiProvider();
        midi.Connect(output);
        var permissions = GrantMidi();
        var document = Load("", new BrowsingContextOptions { Midi = new WebMidiOptions { Provider = midi }, Permissions = permissions });
        await RunAsync(document, """
            (async () => {
              const access = await navigator.requestMIDIAccess();
              window.output = access.outputs.get('scheduler-1');
              await output.open();
              output.send([0x90, 0x3C, 0x7F], performance.now() + 60000);
            })()
            """);
        Assert.Single(output.Scheduled);

        permissions.SetState("midi", PermissionState.Denied);
        Run(document);
        Assert.Empty(output.Scheduled);
        Assert.Equal("closed", Run(document, "document.title = output.connection"));
    }

    private sealed class SchedulingOutput() : MidiHostOutput("scheduler-1")
    {
        public List<byte[]> Scheduled { get; } = [];

        public override void Send(ReadOnlyMemory<byte> data, TimeSpan delay) => Scheduled.Add(data.ToArray());

        public override void Clear() => Scheduled.Clear();
    }

    [Fact]
    public async Task Midi_RevokedPermission_ClosesThePorts()
    {
        var keyboard = new MidiHostInput("keyboard-1");
        var synthesizer = new Synthesizer();
        var midi = new MidiProvider();
        midi.Connect(keyboard);
        midi.Connect(synthesizer);
        var permissions = GrantMidi();
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Midi = new WebMidiOptions { Provider = midi }, Permissions = permissions });
        await RunAsync(document, """
            (async () => {
              window.access = await navigator.requestMIDIAccess({ sysex: true });
              window.input = access.inputs.get('keyboard-1');
              window.output = access.outputs.get('synth-1');
              input.onmidimessage = e => log.push(Array.from(e.data).join(' '));
              await input.open();
              await output.open();
            })()
            """);

        permissions.SetState("midi", PermissionState.Denied);
        keyboard.Receive([0x90, 0x3C, 0x7F]);
        Assert.Equal("closed,closed|NotAllowedError", await RunAsync(document, """
            (async () => {
              output.send([0xF0, 0x01, 0xF7]);
              log.push([input.connection, output.connection].join());
              await output.open().catch(e => log.push(e.name));
              document.title = log.join('|');
            })()
            """));
        Assert.Empty(synthesizer.Messages);
    }

    [Fact]
    public async Task Midi_Send_LargeTimestamp()
    {
        var synthesizer = new Synthesizer();
        var midi = new MidiProvider();
        midi.Connect(synthesizer);
        var document = Load("", new BrowsingContextOptions { Midi = new WebMidiOptions { Provider = midi }, Permissions = GrantMidi() });
        Assert.Equal("open", await RunAsync(document, """
            (async () => {
              const access = await navigator.requestMIDIAccess();
              const output = access.outputs.get('synth-1');
              output.send([0x90, 0x3C, 0x7F], 1e300);
              await output.open();
              output.send([0x80, 0x3C, 0x00], 1e300);
              document.title = output.connection;
            })()
            """));
        Assert.Equal(2, synthesizer.Messages.Count);
    }

    [Fact]
    public async Task Midi_RequestAccess_RequiresThePermission()
    {
        var document = Load("", new BrowsingContextOptions { Midi = new WebMidiOptions { Provider = new MidiProvider() } });
        Assert.Equal("NotAllowedError", await RunAsync(document, "navigator.requestMIDIAccess().then(() => document.title = 'granted', e => document.title = e.name)"));
    }

    [Theory]
    [InlineData(new byte[] { 0x90, 0x3C, 0x7F }, true, false)]
    [InlineData(new byte[] { 0x90, 0xF8, 0x3C, 0x7F, 0xC0, 0x01, 0xF6 }, true, false)]
    [InlineData(new byte[] { 0xF0, 0x01, 0xFE, 0x02, 0xF7, 0xF2, 0x00, 0x00 }, true, true)]
    [InlineData(new byte[] { }, false, false)]
    [InlineData(new byte[] { 0x3C }, false, false)]
    [InlineData(new byte[] { 0x90, 0x3C }, false, false)]
    [InlineData(new byte[] { 0x90, 0x3C, 0x80, 0x3C, 0x00 }, false, false)]
    [InlineData(new byte[] { 0xF0, 0x01, 0x90, 0xF7 }, false, true)]
    [InlineData(new byte[] { 0xF0, 0x01 }, false, true)]
    [InlineData(new byte[] { 0xF7 }, false, false)]
    [InlineData(new byte[] { 0xF4 }, false, false)]
    public void Midi_Validate_ChecksTheMessages(byte[] data, bool isValid, bool containsSysEx)
    {
        Assert.Equal(isValid, MidiMessages.Validate(data, out var sysEx) is null);
        Assert.Equal(containsSysEx, sysEx);
    }

    // The end of the page during the opening of a device

    /// <summary>The sessions that a device of the application gives to the pages. Each opening ends when the test calls <see cref="CompleteOpening"/>.</summary>
    private sealed class HostSessions
    {
        private readonly TaskCompletionSource _opening = new();
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _openCount;
        private int _closeCount;

        public string Counts => $"opened={_openCount} closed={_closeCount}";

        public Task Closed => _closed.Task;

        public CancellationToken CancellationToken { get; private set; }

        /// <summary>The task of the sessions that are closed.</summary>
        public Task Closing { get; set; } = Task.CompletedTask;

        public void CompleteOpening() => _opening.TrySetResult();

        public async Task<T> Open<T>(T session, CancellationToken cancellationToken)
        {
            CancellationToken = cancellationToken;
            Interlocked.Increment(ref _openCount);
            await _opening.Task.ConfigureAwait(false);
            return session;
        }

        public Task Close()
        {
            Interlocked.Increment(ref _closeCount);
            _closed.TrySetResult();
            return Closing;
        }
    }

    private sealed class CountingHidDevice(HostSessions sessions) : HidHostDevice(0x1234, 0x5678, "Device", new byte[] { 0x06, 0x00, 0xFF, 0x09, 0x01, 0xA1, 0x01, 0xC0 })
    {
        public override Task<HidDeviceSession> OpenAsync(CancellationToken cancellationToken) => sessions.Open<HidDeviceSession>(new Session(sessions), cancellationToken);

        private sealed class Session(HostSessions sessions) : HidDeviceSession
        {
            public override Task SendReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task SendFeatureReportAsync(byte reportId, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task<ReadOnlyMemory<byte>> ReceiveFeatureReportAsync(byte reportId, CancellationToken cancellationToken) => Task.FromResult(ReadOnlyMemory<byte>.Empty);

            public override Task CloseAsync() => sessions.Close();
        }
    }

    private sealed class CountingSerialPort(HostSessions sessions) : SerialHostPort
    {
        public override Task<SerialConnection> OpenAsync(SerialConnectionOptions options, CancellationToken cancellationToken) => sessions.Open<SerialConnection>(new Connection(sessions), cancellationToken);

        private sealed class Connection(HostSessions sessions) : SerialConnection
        {
            public override Task<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken) => Task.FromResult(0);

            public override Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => Task.CompletedTask;

            public override Task CloseAsync() => sessions.Close();
        }
    }

    private sealed class CountingUsbDevice(HostSessions sessions) : UsbHostDevice(new UsbDeviceDescriptor { VendorId = 0x1234, ProductId = 0x0001 })
    {
        public override Task<UsbDeviceSession> OpenAsync(CancellationToken cancellationToken) => sessions.Open<UsbDeviceSession>(new Session(sessions), cancellationToken);

        private sealed class Session(HostSessions sessions) : UsbDeviceSession
        {
            public override Task CloseAsync() => sessions.Close();

            public override Task SelectConfigurationAsync(byte configurationValue, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task ClaimInterfaceAsync(byte interfaceNumber, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task ReleaseInterfaceAsync(byte interfaceNumber, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task SelectAlternateInterfaceAsync(byte interfaceNumber, byte alternateSetting, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task ResetAsync(CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task ClearHaltAsync(UsbDirection direction, byte endpointNumber, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<UsbInTransfer> ControlTransferInAsync(UsbControlTransferSetup setup, ushort length, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<UsbOutTransfer> ControlTransferOutAsync(UsbControlTransferSetup setup, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<UsbInTransfer> TransferInAsync(byte endpointNumber, uint length, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<UsbOutTransfer> TransferOutAsync(byte endpointNumber, ReadOnlyMemory<byte> data, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<IReadOnlyList<UsbInTransfer>> IsochronousTransferInAsync(byte endpointNumber, IReadOnlyList<uint> packetLengths, CancellationToken cancellationToken) => throw new NotSupportedException();

            public override Task<IReadOnlyList<UsbOutTransfer>> IsochronousTransferOutAsync(byte endpointNumber, ReadOnlyMemory<byte> data, IReadOnlyList<uint> packetLengths, CancellationToken cancellationToken) => throw new NotSupportedException();
        }
    }

    private sealed class CountingBluetoothDevice(HostSessions sessions) : BluetoothHostDevice("00:00:00:00:00:01", "Device")
    {
        protected override Task ConnectAsync(CancellationToken cancellationToken) => sessions.Open(this, cancellationToken);

        protected override void OnLastClientDisconnected()
        {
            base.OnLastClientDisconnected();
            _ = sessions.Close();
        }
    }

    private sealed class CountingMidiInput(HostSessions sessions) : MidiHostInput("input")
    {
        public override Task OpenAsync(CancellationToken cancellationToken) => sessions.Open(this, cancellationToken);

        public override Task CloseAsync() => sessions.Close();
    }

    private sealed class CountingDisplay(HostSessions sessions) : PresentationDisplay("Display")
    {
        public override Task<PresentationSession> StartAsync(PresentationStartRequest request, CancellationToken cancellationToken) => Task.FromResult<PresentationSession>(new Session(request, sessions));

        private sealed class Session(PresentationStartRequest request, HostSessions sessions) : PresentationSession(request.Url, request.Id)
        {
            public override Task<PresentationChannel> ConnectAsync(CancellationToken cancellationToken) => sessions.Open<PresentationChannel>(new Channel(sessions), cancellationToken);
        }

        private sealed class Channel(HostSessions sessions) : PresentationChannel
        {
            public override void Send(string message)
            {
            }

            public override void Send(ReadOnlyMemory<byte> data)
            {
            }

            public override void Close(PresentationConnectionCloseReason reason, string message) => _ = sessions.Close();
        }
    }

    private sealed class DeviceProviders(HostSessions sessions)
    {
        public CountingUsbDevice UsbDevice { get; } = new(sessions);

        public CountingHidDevice HidDevice { get; } = new(sessions);

        public CountingSerialPort SerialPort { get; } = new(sessions);

        public CountingBluetoothDevice BluetoothDevice { get; } = new(sessions);

        public UsbProvider Usb { get; } = new();

        public HidProvider Hid { get; } = new();

        public SerialProvider Serial { get; } = new();

        public BluetoothProvider Bluetooth { get; } = new();

        public BrowsingContextOptions CreateOptions()
        {
            Usb.Connect(UsbDevice);
            Usb.Allow(UsbDevice, "https://example.com");
            Hid.Connect(HidDevice);
            Hid.Allow(HidDevice, "https://example.com");
            Serial.Connect(SerialPort);
            Serial.Allow(SerialPort, "https://example.com");
            Bluetooth.AddDevice(BluetoothDevice);
            Bluetooth.Allow(BluetoothDevice, "https://example.com", services: null);
            var midi = new MidiProvider();
            midi.Connect(new CountingMidiInput(sessions));
            var presentation = new FirstDisplayChooser();
            presentation.AddDisplay(new CountingDisplay(sessions));
            return new BrowsingContextOptions
            {
                Usb = new UsbOptions { Provider = Usb },
                Hid = new HidOptions { Provider = Hid },
                Serial = new WebSerialOptions { Provider = Serial },
                Bluetooth = new BluetoothOptions { Provider = Bluetooth },
                Midi = new WebMidiOptions { Provider = midi },
                Presentation = new PresentationOptions { Provider = presentation },
                Permissions = GrantMidi(),
            };
        }
    }

    /// <summary>The scripts that get the object of a device, and that open it.</summary>
    private static (string GetDevice, string Open) GetDeviceScripts(string api) => api switch
    {
        "usb" => ("navigator.usb.getDevices().then(d => d[0])", "device.open()"),
        "hid" => ("navigator.hid.getDevices().then(d => d[0])", "device.open()"),
        "serial" => ("navigator.serial.getPorts().then(d => d[0])", "device.open({ baudRate: 9600 })"),
        "bluetooth" => ("navigator.bluetooth.getDevices().then(d => d[0])", "device.gatt.connect()"),
        "midi" => ("navigator.requestMIDIAccess().then(access => [...access.inputs.values()][0])", "device.open()"),
        "presentation" => ("Promise.resolve(new PresentationRequest('https://example.com/slides.html'))", "device.start()"),
        _ => throw new ArgumentOutOfRangeException(nameof(api)),
    };

    private static readonly string[] SessionApis = ["usb", "hid", "serial", "bluetooth", "midi", "presentation"];

    public static TheoryData<string, string, bool> EndsOfThePageDuringAnOpening()
    {
        var result = new TheoryData<string, string, bool>();
        foreach (var api in SessionApis)
        {
            foreach (var end in (string[])["frame", "navigation", "dispose"])
            {
                result.Add(api, end, false);
                result.Add(api, end, true);
            }
        }

        return result;
    }

    [Theory]
    [MemberData(nameof(EndsOfThePageDuringAnOpening))]
    public async Task Device_TheEndOfThePageDuringTheOpeningClosesTheSession(string api, string end, bool completedBeforeTheEnd)
    {
        var sessions = new HostSessions();
        var document = Load("<iframe srcdoc='frame'></iframe>", new DeviceProviders(sessions).CreateOptions());
        var page = end == "dispose" ? document : ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!;
        var (getDevice, open) = GetDeviceScripts(api);
        Activate(page);
        await RunAsync(page, $"{getDevice}.then(d => {{ window.device = d; {open}.catch(() => {{}}); }})");
        Assert.Equal("opened=1 closed=0", sessions.Counts);

        // The host completes the opening before the end of the page, whose task did not run yet, or after it
        if (completedBeforeTheEnd)
        {
            sessions.CompleteOpening();
        }

        switch (end)
        {
            case "frame":
                TestScriptEngines.Evaluate(_engine, document.DefaultView!, "document.querySelector('iframe').remove()");
                break;
            case "navigation":
                await RunAsync(document, "document.querySelector('iframe').srcdoc = 'other'");
                break;
            default:
                document.BrowsingContext!.Dispose();
                break;
        }

        Assert.True(sessions.CancellationToken.IsCancellationRequested || api == "bluetooth" || completedBeforeTheEnd);
        sessions.CompleteOpening();
        if (end != "dispose")
        {
            await RunAsync(document);
        }

        Assert.Equal("opened=1 closed=1", sessions.Counts);
    }

    [Theory]
    [InlineData("usb")]
    [InlineData("hid")]
    [InlineData("serial")]
    public async Task Device_TheEndOfTheWorkerDuringTheOpeningClosesTheSession(string api)
    {
        var sessions = new HostSessions();
        var (getDevice, open) = GetDeviceScripts(api);
        var document = Load("", new DeviceProviders(sessions).CreateOptions());
        TestScriptEngines.Evaluate(_engine, document.DefaultView!, $$"""
            const worker = new Worker(URL.createObjectURL(new Blob([`{{getDevice}}.then(device => { {{open}}; postMessage('opening'); })`])));
            worker.onmessage = e => { worker.terminate(); document.title = 'terminated'; };
            """);

        // The worker has its own thread
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (document.Title.Length == 0 && stopwatch.Elapsed < TimeSpan.FromSeconds(60))
        {
            await RunAsync(document);
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }

        Assert.Equal("terminated", document.Title);
        sessions.CompleteOpening();
        await sessions.Closed.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken);
        Assert.Equal("opened=1 closed=1", sessions.Counts);
    }

    [Theory]
    [InlineData("usb", "forget")]
    [InlineData("usb", "revoke")]
    [InlineData("usb", "disconnect")]
    [InlineData("hid", "forget")]
    [InlineData("hid", "revoke")]
    [InlineData("hid", "disconnect")]
    [InlineData("serial", "forget")]
    [InlineData("serial", "revoke")]
    [InlineData("bluetooth", "forget")]
    [InlineData("bluetooth", "revoke")]
    [InlineData("bluetooth", "close")]
    [InlineData("midi", "close")]
    public async Task Device_TheEndOfThePermissionDuringTheOpeningClosesTheSession(string api, string end)
    {
        var sessions = new HostSessions();
        var providers = new DeviceProviders(sessions);
        var document = Load("", providers.CreateOptions());
        var (getDevice, open) = GetDeviceScripts(api);
        await RunAsync(document, $"{getDevice}.then(d => {{ window.device = d; {open}.then(() => document.title = 'opened', e => document.title = e.name); }})");

        switch (api, end)
        {
            case (_, "forget"):
                await RunAsync(document, "device.forget()");
                break;
            case ("bluetooth", "close"):
                await RunAsync(document, "device.gatt.disconnect()");
                break;
            case (_, "close"):
                await RunAsync(document, "device.close()");
                break;
            case ("usb", "revoke"):
                providers.Usb.Revoke(providers.UsbDevice, "https://example.com");
                break;
            case ("hid", "revoke"):
                providers.Hid.Revoke(providers.HidDevice, "https://example.com");
                break;
            case ("serial", "revoke"):
                providers.Serial.Revoke(providers.SerialPort, "https://example.com");
                break;
            case ("bluetooth", "revoke"):
                providers.Bluetooth.Revoke(providers.BluetoothDevice, "https://example.com");
                break;
            case ("usb", "disconnect"):
                providers.Usb.Disconnect(providers.UsbDevice);
                break;
            case ("hid", "disconnect"):
                providers.Hid.Disconnect(providers.HidDevice);
                break;
        }

        await RunAsync(document);
        Assert.True(sessions.CancellationToken.IsCancellationRequested || api == "bluetooth");
        sessions.CompleteOpening();
        await RunAsync(document);
        Assert.Equal("opened=1 closed=1", sessions.Counts);

        // The promise is settled
        Assert.Equal((api, end) switch
        {
            ("usb", _) => "NotFoundError",
            ("bluetooth", _) => "AbortError",
            ("midi", _) => "opened",
            _ => "NetworkError",
        }, document.Title);
    }

    [Theory]
    [InlineData("usb")]
    [InlineData("hid")]
    [InlineData("serial")]
    [InlineData("bluetooth")]
    [InlineData("midi")]
    public async Task Device_OpenOfARemovedFrameDoesNotCallTheHost(string api)
    {
        var sessions = new HostSessions();
        var document = Load("<iframe srcdoc='frame'></iframe>", new DeviceProviders(sessions).CreateOptions());
        var (getDevice, open) = GetDeviceScripts(api);
        await RunAsync(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!, $"{getDevice}.then(d => parent.device = d)");
        var title = await RunAsync(document, $"document.querySelector('iframe').remove(); {open}.catch(e => document.title = e.name);");

        sessions.CompleteOpening();
        await RunAsync(document);
        Assert.Equal("opened=0 closed=0", sessions.Counts);
        Assert.Equal(api == "midi" ? "" : "InvalidStateError", title);
    }

    [Fact]
    public async Task Bluetooth_TheConnectionIsKeptForThePageThatWaitsForIt()
    {
        var sessions = new HostSessions();
        var providers = new DeviceProviders(sessions);
        var document = Load("<iframe srcdoc='frame'></iframe>", providers.CreateOptions());
        var (getDevice, open) = GetDeviceScripts("bluetooth");
        var script = $"{getDevice}.then(d => {{ window.device = d; return {open}; }}).then(() => document.title = 'connected', () => {{}})";
        await RunAsync(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!, script);
        await RunAsync(document, script);

        // The frame goes away once the device is connected, and before the page gets the connection
        sessions.CompleteOpening();
        Assert.Equal("connected", await RunAsync(document, "document.querySelector('iframe').remove()"));
        Assert.Equal("opened=1 closed=0", sessions.Counts);
        Assert.True(providers.BluetoothDevice.IsConnected);

        await RunAsync(document, "device.gatt.disconnect()");
        Assert.Equal("opened=1 closed=1", sessions.Counts);
        Assert.False(providers.BluetoothDevice.IsConnected);
    }

    [Fact]
    public async Task Bluetooth_ADeviceRemovedFromTheProviderIsDisconnected()
    {
        var sessions = new HostSessions();
        sessions.CompleteOpening();
        var providers = new DeviceProviders(sessions);
        var document = Load("", providers.CreateOptions());
        var (getDevice, open) = GetDeviceScripts("bluetooth");
        await RunAsync(document, $"{getDevice}.then(d => {{ window.device = d; d.ongattserverdisconnected = () => document.title = 'disconnected ' + d.gatt.connected; return {open}; }}).then(() => document.title = 'connected')");
        Assert.Equal("connected", document.Title);

        providers.Bluetooth.RemoveDevice(providers.BluetoothDevice);
        Assert.Equal("disconnected false", await RunAsync(document));
        Assert.False(providers.BluetoothDevice.IsConnected);
    }

    [Fact]
    public async Task Bluetooth_ADeviceRemovedFromTheProviderDuringTheConnectionIsNotConnected()
    {
        var sessions = new HostSessions();
        var providers = new DeviceProviders(sessions);
        var document = Load("", providers.CreateOptions());
        var (getDevice, open) = GetDeviceScripts("bluetooth");
        await RunAsync(document, $"{getDevice}.then(d => {{ window.device = d; return {open}; }}).then(() => document.title = 'connected', e => document.title = e.name)");

        providers.Bluetooth.RemoveDevice(providers.BluetoothDevice);
        await RunAsync(document);
        sessions.CompleteOpening();
        Assert.Equal("NetworkError", await RunAsync(document));
        Assert.Equal("opened=1 closed=1", sessions.Counts);
        Assert.False(providers.BluetoothDevice.IsConnected);
    }

    [Fact]
    public async Task Bluetooth_AConnectionLostWhileTheDeviceIsRemovedIsNotConnected()
    {
        var sessions = new HostSessions();
        var providers = new DeviceProviders(sessions);
        var document = Load("", providers.CreateOptions());
        var (getDevice, open) = GetDeviceScripts("bluetooth");
        await RunAsync(document, $"{getDevice}.then(d => {{ window.device = d; return {open}; }}).then(() => document.title = 'connected', e => document.title = e.name)");

        // The connection completes and is lost while the device has no provider, then the device is back before the task of the page
        providers.Bluetooth.RemoveDevice(providers.BluetoothDevice);
        sessions.CompleteOpening();
        providers.BluetoothDevice.Disconnect();
        providers.Bluetooth.AddDevice(providers.BluetoothDevice);
        Assert.Equal("NetworkError", await RunAsync(document));
        Assert.Equal("false", await RunAsync(document, "document.title = device.gatt.connected"));
    }

    [Fact]
    public async Task Serial_ClosingAgainBeforeTheEndOfTheFirstCloseCompletes()
    {
        var sessions = new HostSessions();
        sessions.CompleteOpening();
        var closing = new TaskCompletionSource();
        var providers = new DeviceProviders(sessions);
        sessions.Closing = closing.Task;
        var document = Load("", providers.CreateOptions());
        await RunAsync(document, """
            navigator.serial.getPorts().then(async ([port]) => {
              await port.open({ baudRate: 9600 });
              window.port = port;
              window.firstClose = port.close();
              await port.open({ baudRate: 9600 });
              port.readable;
              document.title = 'opened again';
            });
            """);
        Assert.Equal("opened again", document.Title);

        // The first close ends in a task that runs after the second call
        closing.SetResult();
        Assert.Equal("closed", await RunAsync(document, "Promise.all([window.firstClose, port.close()]).then(() => document.title = 'closed')"));
        Assert.Equal("opened=2 closed=2", sessions.Counts);
    }

    [Theory]
    [InlineData("disconnect")]
    [InlineData("revoke")]
    [InlineData("dispose")]
    public async Task Hid_TheObjectThatThePageKeepsAfterADisconnectionIsClosed(string end)
    {
        var sessions = new HostSessions();
        sessions.CompleteOpening();
        var providers = new DeviceProviders(sessions);
        var document = Load("", providers.CreateOptions());
        await RunAsync(document, "navigator.hid.getDevices().then(d => window.device = d[0])");

        // The page opens the object that it got before the disconnection, and not the one of the new connection
        providers.Hid.Disconnect(providers.HidDevice);
        await RunAsync(document);
        providers.Hid.Connect(providers.HidDevice);
        await RunAsync(document);
        Assert.Equal("true", await RunAsync(document, "device.open().then(() => document.title = device.opened, e => document.title = e.name)"));
        Assert.Equal("opened=1 closed=0", sessions.Counts);

        switch (end)
        {
            case "disconnect":
                providers.Hid.Disconnect(providers.HidDevice);
                break;
            case "revoke":
                providers.Hid.Revoke(providers.HidDevice, "https://example.com");
                break;
            default:
                document.BrowsingContext!.Dispose();
                break;
        }

        if (end != "dispose")
        {
            await RunAsync(document);
            Assert.Equal("false", await RunAsync(document, "document.title = device.opened"));
        }

        Assert.Equal("opened=1 closed=1", sessions.Counts);
    }

    // Presentation API

    #region WebPlatform_PresentationDisplay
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
    #endregion

    [Fact]
    public async Task Presentation_Start_ConnectsTheControllerAndTheReceiver()
    {
        #region WebPlatform_Presentation
        var screen = new SecondScreen();
        var presentation = new FirstDisplayChooser();
        presentation.AddDisplay(screen);
        var options = new BrowsingContextOptions
        {
            Presentation = new PresentationOptions { Provider = presentation },
        };
        #endregion

        var controller = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Presentation = options.Presentation });
        Assert.Equal("InvalidAccessError", await RunAsync(controller, "new PresentationRequest('slides.html').start().catch(e => document.title = e.name)"));

        Activate(controller);
        Assert.Equal("connecting,https://example.com/slides.html,32|connectionavailable|connect", await RunAsync(controller, """
            (async () => {
              const request = new PresentationRequest(['unsupported://example.com', 'slides.html']);
              request.onconnectionavailable = e => log.push(e.type);
              window.connection = await request.start();
              log.push([connection.state, connection.url, connection.id.length].join());
              connection.onconnect = e => { log.push(e.type); document.title = log.join('|'); };
            })()
            """));

        #region WebPlatform_PresentationReceiver
        // Once the page started the presentation, the application loads its URL in a receiving browsing context
        var receiverOptions = new BrowsingContextOptions
        {
            Presentation = new PresentationOptions { Receiver = screen.Receiver },
        };
        #endregion

        var receiver = Load("""
            <script>
              navigator.presentation.receiver.connectionList.then(list => {
                const [connection] = list.connections;
                connection.onmessage = e => connection.send('echo ' + e.data);
                document.title = [list.connections.length, connection.state, connection.url].join();
              });
            </script>
            """, receiverOptions, url: "https://example.com/slides.html");
        Assert.Equal("1,connected,https://example.com/slides.html", await RunAsync(receiver));

        // The two browsing contexts have their own event loop: both run until the messages are delivered
        Assert.Equal("echo hello", await RunBothAsync(controller, receiver, "connection.addEventListener('message', e => document.title = e.data, { once: true }); connection.send('hello');"));
        Assert.Equal("terminated", await RunBothAsync(controller, receiver, "connection.addEventListener('terminate', () => document.title = connection.state); connection.terminate();"));
    }

    // A display chooser that stays open until the test closes it
    private sealed class PendingDisplayChooser : PresentationProvider
    {
        public List<(TaskCompletionSource<PresentationDisplay?> Result, CancellationToken CancellationToken)> Requests { get; } = [];

        public override Task<PresentationDisplay?> RequestDisplay(PresentationDisplayRequest request)
        {
            var result = new TaskCompletionSource<PresentationDisplay?>();
            Requests.Add((result, request.CancellationToken));
            return result.Task;
        }
    }

    [Theory]
    [InlineData("document.querySelector('iframe').remove()")]
    [InlineData("document.querySelector('iframe').srcdoc = 'other'")]
    public async Task Presentation_Start_AfterTheEndOfTheFrameWhoseChooserIsOpen(string endOfTheFrame)
    {
        var chooser = new PendingDisplayChooser();
        chooser.AddDisplay(new SecondScreen());
        var document = Load("<iframe srcdoc='frame'></iframe>", new BrowsingContextOptions { Presentation = new PresentationOptions { Provider = chooser } });
        const string Start = "new PresentationRequest('https://example.com/slides.html').start().then(c => document.title = c.state, e => document.title = e.name);";

        Activate(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!);
        Activate(document);
        await RunAsync(document, "document.title = ''; new frames[0].PresentationRequest('https://example.com/slides.html').start().catch(() => {});");
        var request = Assert.Single(chooser.Requests);

        // The chooser of the frame is open
        Assert.Equal("OperationError", await RunAsync(document, Start));
        Assert.False(request.CancellationToken.IsCancellationRequested);

        await RunAsync(document, "document.title = '';" + endOfTheFrame);
        Assert.True(request.CancellationToken.IsCancellationRequested);
        Assert.Equal("", await RunAsync(document, Start));
        Assert.Equal(2, chooser.Requests.Count);

        // The page has only one chooser at a time, also once the one of the frame is closed
        request.Result.SetResult(null);
        await RunAsync(document);
        Assert.Equal("OperationError", await RunAsync(document, Start));
        chooser.Requests[1].Result.SetResult(null);
        Assert.Equal("NotAllowedError", await RunAsync(document));
        Assert.Equal("", await RunAsync(document, "document.title = '';" + Start));
        Assert.Equal(3, chooser.Requests.Count);
    }

    [Theory]
    [InlineData("connection.terminate()", "terminated", 1)]
    [InlineData("connection.terminate(); connection.terminate()", "terminated", 1)]
    [InlineData("connection.close()", "closed", 0)]
    public async Task Presentation_TerminateBeforeTheDisplayStartsThePresentation_TerminatesTheSession(string script, string state, int terminateCount)
    {
        var display = new PendingDisplay();
        var presentation = new FirstDisplayChooser();
        presentation.AddDisplay(display);
        var document = Load("", new BrowsingContextOptions { Presentation = new PresentationOptions { Provider = presentation } });

        Activate(document);
        Assert.Equal("connecting", await RunAsync(document, "new PresentationRequest('slides.html').start().then(c => { window.connection = c; document.title = c.state; });"));
        Assert.Equal(state, await RunAsync(document, script + "; setTimeout(() => document.title = connection.state)"));
        display.Start.SetResult(display.Session);
        Assert.Equal(state, await RunAsync(document, "setTimeout(() => document.title = connection.state)"));
        Assert.Equal(terminateCount, display.Session.TerminateCount);
        Assert.Equal(0, display.Session.ConnectCount);
    }

    // A display that starts the presentation when the test completes the task
    private sealed class PendingDisplay() : PresentationDisplay("Pending screen")
    {
        public TaskCompletionSource<PresentationSession> Start { get; } = new();

        public PendingSession Session { get; } = new();

        public override Task<PresentationSession> StartAsync(PresentationStartRequest request, CancellationToken cancellationToken) => Start.Task;
    }

    private sealed class PendingSession() : PresentationSession("https://example.com/slides.html", "pending")
    {
        public int ConnectCount { get; private set; }

        public int TerminateCount { get; private set; }

        public override Task<PresentationChannel> ConnectAsync(CancellationToken cancellationToken)
        {
            ConnectCount++;
            return Task.FromResult<PresentationChannel>(new FailingPresentationChannel());
        }

        public override void Terminate() => TerminateCount++;
    }

    [Fact]
    public async Task Presentation_Send_TheErrorOfTheChannelIsNotExposed()
    {
        var channel = new FailingPresentationChannel();
        var presentation = new FirstDisplayChooser();
        presentation.AddDisplay(new FailingDisplay(channel));
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Presentation = new PresentationOptions { Provider = presentation } });

        Activate(document);
        Assert.Equal("connect", await RunAsync(document, """
            new PresentationRequest('slides.html').start().then(connection => {
              window.connection = connection;
              connection.onconnect = e => document.title = e.type;
            });
            """));
        Assert.Equal("close,error,The message could not be sent.", await RunAsync(document, """
            connection.onclose = e => document.title = [e.type, e.reason, e.message].join();
            connection.send('hello');
            """));
        Assert.Equal("The message could not be sent.", channel.CloseMessage);
    }

    private sealed class FailingPresentationChannel : PresentationChannel
    {
        public string? CloseMessage { get; private set; }

        public override void Send(string message) => throw new InvalidOperationException("Internal endpoint 10.0.0.1:1234");

        public override void Send(ReadOnlyMemory<byte> data) => throw new InvalidOperationException("Internal endpoint 10.0.0.1:1234");

        public override void Close(PresentationConnectionCloseReason reason, string message) => CloseMessage = message;
    }

    private sealed class FailingDisplay(PresentationChannel channel) : PresentationDisplay("Failing screen")
    {
        public override Task<PresentationSession> StartAsync(PresentationStartRequest request, CancellationToken cancellationToken)
            => Task.FromResult<PresentationSession>(new Session(request, channel));

        private sealed class Session(PresentationStartRequest request, PresentationChannel channel) : PresentationSession(request.Url, request.Id)
        {
            public override Task<PresentationChannel> ConnectAsync(CancellationToken cancellationToken) => Task.FromResult(channel);
        }
    }

    [Fact]
    public async Task Presentation_RequestAndAvailability_Errors()
    {
        var presentation = new PresentationProvider();
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { Presentation = new PresentationOptions { Provider = presentation } });
        Assert.Equal("NotSupportedError,SyntaxError,NotSupportedError,SecurityError", Run(document, """
            for (const urls of [[], ['https://@'], ['unsupported://example.com'], ['http://example.org/']]) {
              try { new PresentationRequest(urls); } catch (e) { log.push(e.name); }
            }

            document.title = log.join();
            """));

        Activate(document);
        Assert.Equal("NotFoundError,NotFoundError,false", await RunAsync(document, """
            (async () => {
              window.request = new PresentationRequest('slides.html');
              const results = [];
              await request.start().catch(e => results.push(e.name));
              await request.reconnect('0123456789abcdef').catch(e => results.push(e.name));
              window.availability = await request.getAvailability();
              results.push(availability.value, (await request.getAvailability()) === availability);
              availability.onchange = () => log.push('change ' + availability.value);
              document.title = results.slice(0, 3).join();
            })()
            """));

        presentation.AddDisplay(new SecondScreen());
        Activate(document);
        Assert.Equal("change true|NotAllowedError", await RunAsync(document, """
            log.length = 0;
            setTimeout(() => request.start().catch(e => { log.push(e.name); document.title = log.join('|'); }), 0)
            """));
    }

    // Contact Picker API

    #region WebPlatform_ContactsProvider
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
    #endregion

    [Fact]
    public async Task Contacts_Select_ReturnsTheRequestedProperties()
    {
        #region WebPlatform_Contacts
        var options = new BrowsingContextOptions
        {
            Contacts = new ContactsOptions { Provider = new AddressBook() },
        };
        #endregion

        var document = Load("<script>window.log = [];</script>", options);
        Assert.Equal("address,email,icon,name,tel|SecurityError", await RunAsync(document, """
            (async () => {
              log.push((await navigator.contacts.getProperties()).join());
              await navigator.contacts.select(['name']).catch(e => log.push(e.name));
              document.title = log.join('|');
            })()
            """));

        Activate(document);
        Assert.Equal("""2|["Ada Lovelace"],["ada@example.com"],undefined|["Alan Turing"],[],Wilmslow,GB""", await RunAsync(document, """
            (async () => {
              const contacts = await navigator.contacts.select(['name', 'email', 'address'], { multiple: true });
              document.title = [
                contacts.length,
                [JSON.stringify(contacts[0].name), JSON.stringify(contacts[0].email), String(contacts[0].tel)].join(),
                [JSON.stringify(contacts[1].name), JSON.stringify(contacts[1].email), contacts[1].address[0].city, contacts[1].address[0].country].join(),
              ].join('|');
            })()
            """));

        Activate(document);
        Assert.Equal("TypeError,InvalidStateError", await RunAsync(document, """
            (async () => {
              const results = [];
              await navigator.contacts.select([]).catch(e => results.push(e.name));
              const frame = document.createElement('iframe');
              document.body.append(frame);
              await frame.contentWindow.navigator.contacts.select(['name']).catch(e => results.push(e.name));
              document.title = results.join();
            })()
            """));
    }

    private sealed class SharedIconProvider : ContactsProvider
    {
        public WebPlatform.Dom.FileApi.Blob Icon { get; } = new(["icon"], new WebPlatform.Dom.FileApi.BlobPropertyBag { Type = "image/png" });

        public override Task<IReadOnlyList<UserContact>> SelectAsync(ContactPickerRequest request)
            => Task.FromResult<IReadOnlyList<UserContact>>([new UserContact { Icons = [Icon] }]);
    }

    [Fact]
    public async Task Contacts_Select_IconsAreNewBlobsOfTheWindow()
    {
        // The provider returns the same Blob to the windows of both origins: each select() gets its own Blob, in the realm of the window
        var options = new BrowsingContextOptions { Contacts = new ContactsOptions { Provider = new SharedIconProvider() } };
        const string SelectScript = """
            (async () => {
              const icon = (await navigator.contacts.select(['icon']))[0].icon[0];
              window.icon = icon;
              document.title = [icon instanceof Blob, icon.constructor === Blob, icon.type, await icon.text()].join();
            })()
            """;

        var document = Load("", options);
        Activate(document);
        Assert.Equal("true,true,image/png,icon", await RunAsync(document, SelectScript));

        var other = Load("", options, "https://other.example/");
        Activate(other);
        Assert.Equal("true,true,image/png,icon", await RunAsync(other, SelectScript));

        Activate(other);
        Assert.Equal("false", await RunAsync(other, """
            (async () => {
              const previous = window.icon;
              const icon = (await navigator.contacts.select(['icon']))[0].icon[0];
              document.title = icon === previous;
            })()
            """));
    }

    [Fact]
    public async Task Contacts_WithoutProvider_SupportsNoProperty()
    {
        var document = Load("");
        Activate(document);
        Assert.Equal("0,TypeError", await RunAsync(document, """
            (async () => {
              const properties = await navigator.contacts.getProperties();
              const error = await navigator.contacts.select(['name']).catch(e => e.name);
              document.title = [properties.length, error].join();
            })()
            """));
    }

    // CPU Performance

    [Theory]
    [InlineData(0, 0)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(4, 2)]
    [InlineData(5, 3)]
    [InlineData(10, 3)]
    [InlineData(11, 4)]
    [InlineData(128, 4)]
    public void CpuPerformance_TierOfTheProcessorCount(int cores, int tier)
    {
        Assert.Equal((ushort)tier, Navigator.GetCpuPerformanceTier(cores));
    }

    [Fact]
    public void CpuPerformance_IsOnlyExposedToTheSecureContexts()
    {
        var expected = Navigator.GetCpuPerformanceTier(Environment.ProcessorCount).ToString(CultureInfo.InvariantCulture);
        Assert.Equal(expected, Run(Load("<script>document.title = navigator.cpuPerformance;</script>")));
        Assert.Equal("false", Run(Load("<script>document.title = 'cpuPerformance' in navigator;</script>", url: "http://example.com/")));
    }

    // HTML Media Capture

    [Fact]
    public void InputCapture_ReflectsTheKnownValues()
    {
        var document = Load("""
            <input type=file accept="image/*" id=a capture=ENVIRONMENT>
            <input type=file accept="image/*" id=b capture=front>
            <input type=file accept="image/*" id=c>
            <script>
            c.capture = 'user';
            document.title = [a.capture, b.capture, c.capture, c.getAttribute('capture')].join();
            </script>
            """);

        Assert.Equal("environment,,user,user", Run(document));
    }

    // Captured Mouse Events

    [Fact]
    public void CapturedMouseEvent_IsDispatchedToTheEventHandlerOfTheController()
    {
        var document = Load("""
            <script>
            const controller = new CaptureController();
            controller.oncapturedmousechange = e => document.title = [e.surfaceX, e.surfaceY, new CapturedMouseEvent('x').surfaceX].join();
            controller.dispatchEvent(new CapturedMouseEvent('capturedmousechange', { surfaceX: 5, surfaceY: 7 }));
            </script>
            """);

        Assert.Equal("5,7,-1", Run(document));
    }

    [Fact]
    public void CapturedMouseEvent_NegativeCoordinates_ThrowRangeError()
    {
        Assert.Throws<RangeErrorException>(() => new CapturedMouseEvent("capturedmousechange", new CapturedMouseEventInit { SurfaceX = -1, SurfaceY = 5 }));
        Assert.Throws<RangeErrorException>(() => new CapturedMouseEvent("capturedmousechange", new CapturedMouseEventInit { SurfaceX = -2, SurfaceY = -2 }));
        Assert.Equal(-1, new CapturedMouseEvent("capturedmousechange", new CapturedMouseEventInit { SurfaceX = -1, SurfaceY = -1 }).SurfaceY);
    }

    // Web NFC

    [Fact]
    public void NdefMessage_CreatedFromDotNet()
    {
        #region WebPlatform_NdefMessage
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
        #endregion

        Assert.Equal("en-US", message.Records[0].Lang);
        Assert.Equal("https://example.com/products/42", Encoding.UTF8.GetString(message.Records[1].Data!.Value.Span));
        Assert.Null(message.Records[2].Data);
        Assert.Null(new NdefRecord(new NdefRecordInit { RecordType = "example.com:product", Data = new byte[] { 1, 2 } }).ToRecords());
        Assert.Equal("NotSupportedError", Assert.Throws<DomException>(() => message.Records[0].ToRecords()).Name);
    }

    [Fact]
    public void NdefRecord_InvalidRecords_Throw()
    {
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit { RecordType = "Text", Data = "Hello" }));
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit { RecordType = "text", Data = "Hello", Encoding = "utf-16" }));
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit { RecordType = "mime", Data = "Hello" }));
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit { RecordType = ":local", Data = new byte[] { 1 } }));
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit { RecordType = "example.com:a/b", Data = new byte[] { 1 } }));
        Assert.Equal("SyntaxError", Assert.Throws<DomException>(() => new NdefRecord(new NdefRecordInit { RecordType = "url", Data = "not a URL" })).Name);

        // A smart poster has exactly one url record
        Assert.Throws<TypeErrorException>(() => new NdefRecord(new NdefRecordInit
        {
            RecordType = "smart-poster",
            Data = new NdefMessageInit { Records = [new NdefRecordInit { RecordType = "text", Data = "Title" }] },
        }));

        // The messages cannot be nested more than 32 times
        var init = new NdefMessageInit { Records = [new NdefRecordInit { RecordType = "empty" }] };
        for (var i = 0; i < 32; i++)
        {
            init = new NdefMessageInit { Records = [new NdefRecordInit { RecordType = "example.com:nested", Data = init }] };
        }

        Assert.Throws<TypeErrorException>(() => new NdefMessage(init));
        Assert.Single(new NdefMessage((NdefMessageInit)init.Records[0].Data!).Records);
    }

    [Fact]
    public void NdefRecord_TextRecordFromScript_UsesTheLanguageOfTheDocument()
    {
        var document = Load("""
            <html lang=fr>
            <script>
            const record = new NDEFRecord({ recordType: 'text', data: new TextEncoder().encode('Bonjour') });
            document.title = [record.lang, record.encoding, new TextDecoder().decode(record.data), record.data instanceof DataView].join();
            </script>
            """);

        Assert.Equal("fr,utf-8,Bonjour,true", Run(document));
    }

    [Fact]
    public void NdefReader_WithoutAdapter_IsRejectedWithNotSupportedError()
    {
        const string Script = "<script>new NDEFReader().scan().then(() => document.title = 'started', e => document.title = e.name);</script>";

        Assert.Equal("NotAllowedError", Run(Load(Script)));
        Assert.Equal("NotSupportedError", Run(Load(Script, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc") })));
    }

    [Fact]
    public void NdefReader_AbortedSignal_IsRejectedWithTheReason()
    {
        var document = Load("<script>new NDEFReader().write('text', { signal: AbortSignal.abort('stop') }).then(() => document.title = 'written', e => document.title = e);</script>", new BrowsingContextOptions { Permissions = GrantedPermissions("nfc") });

        Assert.Equal("stop", Run(document));
    }

    private const string NfcScanScript = """
        <script>
        window.reader = new NDEFReader();
        window.controller = new AbortController();
        reader.onreading = e => document.title += `|${e.serialNumber}:${e.message.records.map(r => r.recordType + '=' + new TextDecoder().decode(r.data)).join(',')}`;
        reader.onreadingerror = () => document.title += '|error';
        reader.scan({ signal: controller.signal }).then(() => document.title = 'scanning', e => document.title = e.name);
        </script>
        """;

    [Fact]
    public void NdefReader_Scan_FiresTheReadingsOfTheProvider()
    {
        #region WebPlatform_Nfc
        // The NFC adapter of the device: the scans, writes and make read-only operations of the pages succeed
        var nfc = new NfcProvider();

        var permissions = new PermissionStore();
        permissions.SetState("nfc", PermissionState.Granted);
        var options = new BrowsingContextOptions
        {
            Permissions = permissions,
            Nfc = new WebNfcOptions { Provider = nfc },
        };
        #endregion

        var document = Load(NfcScanScript, options);
        Assert.Equal("scanning", Run(document));

        #region WebPlatform_NfcReadTag
        // A tag comes in proximity: the readers that are scanning fire a reading event with its message
        nfc.ReadTag("04:a2:3b:1c", new NdefMessage(new NdefMessageInit
        {
            Records = [new NdefRecordInit { RecordType = "text", Data = "Hello" }],
        }));

        // A tag that cannot be read: the readers fire a readingerror event
        nfc.ReadTagFailed();
        #endregion

        // An unformatted tag has an empty message
        nfc.ReadTag("", new NdefMessage([]));
        Assert.Equal("scanning|04:a2:3b:1c:text=Hello|error|:", Run(document));

        // The scan stops once its signal is aborted, and another one can start
        Run(document, "controller.abort(); document.title = 'aborted'");
        nfc.ReadTag("01", new NdefMessage([]));
        Assert.Equal("aborted", Run(document));
        Assert.Equal("scanning again", Run(document, "reader.scan().then(() => document.title = 'scanning again')"));
    }

    [Fact]
    public void NdefReader_Scan_SecondScanIsRejected()
    {
        var provider = new ManualNfcProvider();
        var document = Load(NfcScanScript, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("scanning", Run(document));
        Assert.Equal("InvalidStateError", Run(document, "reader.scan().catch(e => document.title = e.name)"));
        Assert.False(provider.ScanToken.IsCancellationRequested);

        Run(document, "controller.abort()");
        Assert.True(provider.ScanToken.IsCancellationRequested);
    }

    [Fact]
    public void NdefReader_Write_SendsTheMessageToTheProvider()
    {
        var provider = new ManualNfcProvider { CompleteWrites = true };
        var document = Load("""
            <script>
            const reader = new NDEFReader();
            reader.write('Hello')
              .then(() => reader.write(new Uint8Array([1, 2, 3]), { overwrite: false }))
              .then(() => reader.write({ records: [{ recordType: 'url', data: 'https://example.com/a b' }, { recordType: 'example.com:product', data: { records: [{ recordType: 'empty' }] } }] }))
              .then(() => document.title = 'written', e => document.title = e.name);
            </script>
            """, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("written", Run(document));
        Assert.Equal(3, provider.Writes.Count);

        var text = Assert.Single(provider.Writes[0].Message.Records);
        Assert.Equal("text", text.RecordType);
        Assert.Equal("Hello", Encoding.UTF8.GetString(text.Data!.Value.Span));
        Assert.True(provider.Writes[0].Overwrite);

        var mime = Assert.Single(provider.Writes[1].Message.Records);
        Assert.Equal("application/octet-stream", mime.MediaType);
        Assert.Equal([1, 2, 3], mime.Data!.Value.ToArray());
        Assert.False(provider.Writes[1].Overwrite);

        Assert.Equal("https://example.com/a%20b", Encoding.UTF8.GetString(provider.Writes[2].Message.Records[0].Data!.Value.Span));
        Assert.Equal("empty", Assert.Single(provider.Writes[2].Message.Records[1].ToRecords()!).RecordType);
    }

    [Fact]
    public async Task NdefReader_TheSignalDoesNotKeepTheEndedOperations()
    {
        var provider = new ManualNfcProvider();
        var permissions = GrantedPermissions("nfc");
        var document = Load("", new BrowsingContextOptions { Permissions = permissions, Nfc = new WebNfcOptions { Provider = provider } });
        var reader = new NdefReader(document.DefaultView!);
        var controller = new AbortController();

        // A write that succeeds
        var write = reader.Write("Hello", new NdefWriteOptions { Signal = controller.Signal });
        Run(document);
        Assert.True(controller.Signal.HasAbortAlgorithms);
        provider.PendingWrite!.SetResult();
        Run(document);
        await write;
        Assert.False(controller.Signal.HasAbortAlgorithms);

        // A write that fails
        write = reader.Write("Hello", new NdefWriteOptions { Signal = controller.Signal });
        Run(document);
        provider.PendingWrite!.SetException(new InvalidOperationException());
        Run(document);
        Assert.Equal("NetworkError", (await Assert.ThrowsAsync<DomException>(() => write)).Name);
        Assert.False(controller.Signal.HasAbortAlgorithms);

        // A scan ends when it stops, after its promise is resolved
        var scan = reader.Scan(new NdefScanOptions { Signal = controller.Signal });
        Run(document);
        await scan;
        Assert.True(controller.Signal.HasAbortAlgorithms);
        permissions.SetState("nfc", PermissionState.Denied);
        Run(document);
        Assert.True(provider.ScanToken.IsCancellationRequested);
        Assert.False(controller.Signal.HasAbortAlgorithms);
    }

    [Fact]
    public void NdefReader_Write_InvalidMessageIsRejected()
    {
        var provider = new ManualNfcProvider { CompleteWrites = true };
        var document = Load("""
            <script>
            const reader = new NDEFReader();
            Promise.allSettled([reader.write({ records: [] }), reader.write({ records: [{ recordType: 'url', data: 'not a url' }] })])
              .then(results => document.title = results.map(r => r.reason.name).join());
            </script>
            """, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("TypeError,SyntaxError", Run(document));
        Assert.Empty(provider.Writes);
    }

    [Fact]
    public void NdefReader_Write_ReplacesThePendingWrite()
    {
        var provider = new ManualNfcProvider();
        var document = Load("""
            <script>
            const reader = new NDEFReader();
            reader.write('first').then(() => document.title += '|first', e => document.title += '|first:' + e.name);
            reader.write('second').then(() => document.title += '|second', e => document.title += '|second:' + e.name);
            </script>
            """, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("|first:AbortError", Run(document));
        Assert.Equal(2, provider.Writes.Count);
        Assert.True(provider.WriteTokens[0].IsCancellationRequested);
        Assert.False(provider.WriteTokens[1].IsCancellationRequested);

        provider.PendingWrite!.SetResult();
        Assert.Equal("|first:AbortError|second", Run(document));
    }

    [Fact]
    public void NdefReader_ProviderErrors_RejectThePromises()
    {
        var provider = new ManualNfcProvider { ScanError = new DomException("NFC is disabled", "NotReadableError"), WriteError = new InvalidOperationException("The tag moved away") };
        var document = Load("""
            <script>
            const reader = new NDEFReader();
            Promise.allSettled([reader.scan(), reader.write('text')])
              .then(results => document.title = results.map(r => r.reason.name).join());
            </script>
            """, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("NotReadableError,NetworkError", Run(document));
    }

    [Fact]
    public void NdefReader_MakeReadOnly_UsesTheProvider()
    {
        var provider = new ManualNfcProvider();
        var document = Load("""
            <script>
            const controller = new AbortController();
            new NDEFReader().makeReadOnly({ signal: controller.signal }).then(() => document.title = 'done', e => document.title = e.name);
            window.abort = () => controller.abort();
            </script>
            """, new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        Assert.Equal("", Run(document));
        Assert.Equal("AbortError", Run(document, "abort()"));
        Assert.True(provider.MakeReadOnlyToken.IsCancellationRequested);
    }

    [Fact]
    public void NdefReader_RevokedPermission_StopsTheScanWithoutReading()
    {
        var provider = new ManualNfcProvider();
        var permissions = GrantedPermissions("nfc");
        var document = Load(NfcScanScript, new BrowsingContextOptions { Permissions = permissions, Nfc = new WebNfcOptions { Provider = provider } });
        Assert.Equal("scanning", Run(document));

        permissions.SetState("nfc", PermissionState.Denied);
        Run(document);
        Assert.True(provider.ScanToken.IsCancellationRequested);
    }

    [Fact]
    public void NdefReader_RevokedPermission_StopsTheScanAndAbortsThePendingOperations()
    {
        var provider = new ManualNfcProvider();
        var permissions = GrantedPermissions("nfc");
        var document = Load(NfcScanScript, new BrowsingContextOptions { Permissions = permissions, Nfc = new WebNfcOptions { Provider = provider } });
        Assert.Equal("scanning", Run(document));
        Run(document, """
            reader.write('Hello').catch(e => document.title += '|write:' + e.name);
            reader.makeReadOnly().catch(e => document.title += '|makeReadOnly:' + e.name);
            """);

        permissions.SetState("nfc", PermissionState.Denied);
        provider.ReadTag("01", new NdefMessage([]));
        Assert.Equal("scanning|write:NotAllowedError|makeReadOnly:NotAllowedError", Run(document));
        Assert.True(provider.ScanToken.IsCancellationRequested);
        Assert.True(provider.WriteTokens[0].IsCancellationRequested);
        Assert.True(provider.MakeReadOnlyToken.IsCancellationRequested);
    }

    [Fact]
    public void NdefReader_HiddenDocument_WritesWhenItBecomesVisible()
    {
        var provider = new ManualNfcProvider { CompleteWrites = true };
        var document = Load("<script>window.reader = new NDEFReader();</script>", new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        document.BrowsingContext!.IsVisible = false;
        Run(document, "reader.write('Hello').then(() => document.title = 'written', e => document.title = e.name)");
        Assert.Empty(provider.Writes);

        document.BrowsingContext.IsVisible = true;
        Assert.Equal("written", Run(document));
        Assert.Single(provider.Writes);
    }

    [Fact]
    public void NdefReader_HiddenDocument_NewWriteReplacesTheWaitingWrite()
    {
        var provider = new ManualNfcProvider { CompleteWrites = true };
        var document = Load("<script>window.reader = new NDEFReader();</script>", new BrowsingContextOptions { Permissions = GrantedPermissions("nfc"), Nfc = new WebNfcOptions { Provider = provider } });

        document.BrowsingContext!.IsVisible = false;
        Run(document, """
            reader.write('First').then(() => document.title += '|first', e => document.title += '|first:' + e.name);
            reader.write('Second').then(() => document.title += '|second', e => document.title += '|second:' + e.name);
            """);
        Assert.Equal("|first:AbortError", Run(document));

        document.BrowsingContext.IsVisible = true;
        Assert.Equal("|first:AbortError|second", Run(document));
        Assert.Single(provider.Writes);
    }

    [Fact]
    public void NdefReader_HiddenDocument_RevokedPermissionAbortsTheWaitingOperations()
    {
        var provider = new ManualNfcProvider { CompleteWrites = true };
        var permissions = GrantedPermissions("nfc");
        var document = Load("<script>window.reader = new NDEFReader();</script>", new BrowsingContextOptions { Permissions = permissions, Nfc = new WebNfcOptions { Provider = provider } });

        document.BrowsingContext!.IsVisible = false;
        Run(document, """
            reader.write('Hello').then(() => document.title += '|write', e => document.title += '|write:' + e.name);
            reader.makeReadOnly().then(() => document.title += '|makeReadOnly', e => document.title += '|makeReadOnly:' + e.name);
            """);

        permissions.SetState("nfc", PermissionState.Denied);
        Assert.Equal("|write:NotAllowedError|makeReadOnly:NotAllowedError", Run(document));

        permissions.SetState("nfc", PermissionState.Granted);
        document.BrowsingContext.IsVisible = true;
        Run(document);
        Assert.Empty(provider.Writes);
        Assert.False(provider.MakeReadOnlyToken.CanBeCanceled);
    }

    private sealed class ManualNfcProvider : NfcProvider
    {
        public bool CompleteWrites { get; init; }

        public Exception? ScanError { get; init; }

        public Exception? WriteError { get; init; }

        public List<NfcWriteRequest> Writes { get; } = [];

        public List<CancellationToken> WriteTokens { get; } = [];

        public TaskCompletionSource? PendingWrite { get; private set; }

        public CancellationToken ScanToken { get; private set; }

        public CancellationToken MakeReadOnlyToken { get; private set; }

        public override Task StartScanAsync(CallbackContext context, CancellationToken cancellationToken)
        {
            ScanToken = cancellationToken;
            return ScanError is null ? Task.CompletedTask : Task.FromException(ScanError);
        }

        public override Task WriteAsync(NfcWriteRequest request, CancellationToken cancellationToken)
        {
            if (WriteError is not null)
                throw WriteError;

            Writes.Add(request);
            WriteTokens.Add(cancellationToken);
            if (CompleteWrites)
                return Task.CompletedTask;

            PendingWrite = new TaskCompletionSource();
            return PendingWrite.Task;
        }

        public override Task MakeReadOnlyAsync(CallbackContext context, CancellationToken cancellationToken)
        {
            MakeReadOnlyToken = cancellationToken;
            return new TaskCompletionSource().Task;
        }
    }

    // Web Authentication

    private const string WebAuthnScript = """
        window.create = (publicKey) => navigator.credentials.create({ publicKey: Object.assign({
          rp: { name: 'Example' },
          user: { id: new Uint8Array([1, 2, 3]), name: 'john', displayName: 'John' },
          challenge: new Uint8Array([0xff]),
          pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
        }, publicKey) });
        """;

    [Fact]
    public void WebAuthentication_MinPinLength()
    {
        var authenticators = new VirtualAuthenticatorEnvironment();
        authenticators.AddAuthenticator(new VirtualAuthenticatorOptions { Protocol = VirtualAuthenticatorProtocol.Ctap21, Extensions = ["minPinLength"] });
        var document = Load("<script>" + WebAuthnScript + "</script>", new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = authenticators } });

        // The flags have the extension data flag when the output is at the end of the authenticator data. Without the
        // output, the data ends with the public key, whose last byte is random: the value is checked only after the key
        var script = """
            create({ extensions: EXTENSIONS }).then(c => {
              const data = new Uint8Array(c.response.getAuthenticatorData());
              const hasKey = new TextDecoder().decode(data.slice(-13, -1)) === 'minPinLength';
              document.title = [(data[32] & 0x80) !== 0, hasKey, hasKey && data.at(-1) === 4].join();
            }, e => document.title = e.name)
            """;
        Assert.Equal("true,true,true", Run(document, script.Replace("EXTENSIONS", "{ minPinLength: true }", StringComparison.Ordinal)));
        Assert.Equal("false,false,false", Run(document, script.Replace("EXTENSIONS", "{}", StringComparison.Ordinal)));
    }

    [Fact]
    public void Speech_Synthesis()
    {
        var spoken = new List<string>();
        var document = Load("""
            <script>
              window.log = speechSynthesis.getVoices().map(voice => voice.name + ' ' + voice.lang);
              function speak(text) {
                const utterance = new SpeechSynthesisUtterance(text);
                for (const type of ['start', 'end', 'error']) utterance.addEventListener(type, e => { log.push(type + ' ' + text + (e.error ? ' ' + e.error : '')); document.title = log.join('|'); });
                speechSynthesis.speak(utterance);
              }
              speak('0');
            </script>
            """, new BrowsingContextOptions
        {
            Speech = new SpeechOptions
            {
                Voices = [new SpeechSynthesisVoice("urn:voice", "Voice", "en-US")],
                Speak = (_, utterance, _) =>
                {
                    spoken.Add(utterance.Text);
                    return utterance.Text == "b" ? Task.FromException(new InvalidOperationException("No audio device")) : Task.CompletedTask;
                },
            },
        });

        // The page cannot speak before the user interacts with it
        Assert.Equal("Voice en-US|error 0 not-allowed", Run(document));

        Activate(document);
        Assert.Equal("Voice en-US|error 0 not-allowed|start a|end a|start b|error b synthesis-failed", Run(document, "speak('a'); speak('b');"));
        Assert.Equal(["a", "b"], spoken);
    }

    [Fact]
    public void Speech_ResumeBeforeTheUtteranceStarts_StartsItOnce()
    {
        var spoken = new List<string>();
        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions
        {
            Speech = new SpeechOptions
            {
                Speak = (_, utterance, _) =>
                {
                    spoken.Add(utterance.Text);
                    return Task.CompletedTask;
                },
            },
        });
        Activate(document);

        // The task that starts the first utterance is queued when the synthesis is paused and resumed
        Assert.Equal("start a|end a|start b|end b", Run(document, """
            for (const text of ['a', 'b']) {
              const utterance = new SpeechSynthesisUtterance(text);
              for (const type of ['start', 'end', 'error']) utterance.addEventListener(type, e => { log.push(type + ' ' + text); document.title = log.join('|'); });
              speechSynthesis.speak(utterance);
            }
            speechSynthesis.pause();
            speechSynthesis.resume();
            """));
        Assert.Equal(["a", "b"], spoken);

        // The task runs while the synthesis is paused: resume() starts the utterance
        spoken.Clear();
        Run(document, "speechSynthesis.speak(new SpeechSynthesisUtterance('c')); speechSynthesis.pause();");
        Assert.Empty(spoken);
        Run(document, "speechSynthesis.resume(); speechSynthesis.pause(); speechSynthesis.resume();");
        Assert.Equal(["c"], spoken);
    }

    [Fact]
    public void Speech_Recognition()
    {
        const string Script = """
            <script>
              const recognition = new SpeechRecognition();
              recognition.onresult = e => document.title = e.results[0][0].transcript + ' ' + e.results[0].isFinal;
              recognition.onerror = e => document.title = e.error;
              recognition.start();
            </script>
            """;
        var document = Load(Script, new BrowsingContextOptions
        {
            Speech = new SpeechOptions { Recognize = (_, _, _) => Task.FromResult<IReadOnlyList<SpeechRecognitionResult>>([new SpeechRecognitionResult(new SpeechRecognitionAlternative("hello", 0.5))]) },
        });
        Assert.Equal("hello true", Run(document));

        // Without host hook, the recognition fails
        Assert.Equal("service-not-allowed", Run(Load(Script)));
    }

    [Fact]
    public void Speech_RemovedIframe_StopsSpeakingAndListening()
    {
        CancellationToken speakToken = default;
        CancellationToken recognizeToken = default;
        var document = Load("""<iframe srcdoc="<p>"></iframe>""", new BrowsingContextOptions
        {
            Speech = new SpeechOptions
            {
                // The host never completes: only the cancellation ends the speech and the recognition
                Speak = (_, _, cancellationToken) =>
                {
                    speakToken = cancellationToken;
                    return Task.Delay(Timeout.Infinite, cancellationToken);
                },
                Recognize = (_, _, cancellationToken) =>
                {
                    recognizeToken = cancellationToken;
                    return Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith<IReadOnlyList<SpeechRecognitionResult>>(_ => [], TaskScheduler.Default);
                },
            },
        });
        Activate(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!);
        Run(document, """
            const frame = document.querySelector('iframe').contentWindow;
            frame.speechSynthesis.speak(new frame.SpeechSynthesisUtterance('hello'));
            new frame.SpeechRecognition().start();
            """);
        Assert.True(speakToken.CanBeCanceled);
        Assert.True(recognizeToken.CanBeCanceled);
        Assert.False(speakToken.IsCancellationRequested);
        Assert.False(recognizeToken.IsCancellationRequested);

        Run(document, "document.querySelector('iframe').remove()");
        Assert.True(speakToken.IsCancellationRequested);
        Assert.True(recognizeToken.IsCancellationRequested);
    }

    [Fact]
    public void Speech_Options()
    {
        #region WebPlatform_Speech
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
        #endregion

        var document = Load("""
            <script>
              const recognition = new SpeechRecognition();
              recognition.onresult = e => { const utterance = new SpeechSynthesisUtterance(e.results[0][0].transcript); utterance.onend = () => document.title = 'end'; speechSynthesis.speak(utterance); };
            </script>
            """, options);
        Activate(document);

        Assert.Equal("end", Run(document, "recognition.start()"));
        Assert.Equal(["turn on the light"], spoken);
    }

    [Fact]
    public void RemotePlayback_HasNoDevice()
    {
        var document = Load("""
            <video id=v src="data:,"></video>
            <script>
              (async () => {
                const log = [v.remote.state, v.remote === v.remote];
                await v.remote.prompt().catch(e => log.push(e.name));
                v.disableRemotePlayback = true;
                await v.remote.watchAvailability(() => {}).catch(e => log.push(e.name));
                document.title = log.join('|');
              })();
            </script>
            """);

        Assert.Equal("disconnected|true|InvalidAccessError|InvalidStateError", Run(document));
    }

    [Fact]
    public void WebAuthentication_CreateAndGet()
    {
        #region WebPlatform_WebAuthentication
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
        #endregion

        var document = Load("<script>" + WebAuthnScript + "</script>", options);
        Assert.Equal("public-key|platform|webauthn.create|true", Run(document, """
            create({ authenticatorSelection: { residentKey: 'required' }, extensions: { credProps: true } }).then(c => {
              window.credential = c;
              const clientData = JSON.parse(new TextDecoder().decode(c.response.clientDataJSON));
              document.title = [c.type, c.authenticatorAttachment, clientData.type, c.getClientExtensionResults().credProps.rk].join('|');
            }, e => document.title = e.name)
            """));

        var credentials = authenticator.GetCredentials();
        var stored = Assert.Single(credentials);
        Assert.Equal("example.com", stored.RpId);
        Assert.True(stored.IsResidentCredential);
        Assert.Equal([1, 2, 3], stored.UserHandle!.Value.ToArray());

        // A discoverable credential is found without allowCredentials, and its user handle is returned
        Assert.Equal("true|1,2,3|true", Run(document, """
            navigator.credentials.get({ publicKey: { challenge: new Uint8Array([1]) } }).then(a => {
              document.title = [a.id === credential.id, new Uint8Array(a.response.userHandle).join(','), a.response.signature.byteLength > 0].join('|');
            }, e => document.title = e.name)
            """));
        Assert.Equal(1u, authenticator.GetCredentials()[0].SignCount);
    }

    [Fact]
    public void WebAuthentication_WithoutAuthenticator_IsNotAllowed()
    {
        var document = Load("<script>" + WebAuthnScript + "</script>");

        Assert.Equal("NotAllowedError", Run(document, "create({}).then(() => document.title = 'created', e => document.title = e.name)"));
    }

    [Fact]
    public void WebAuthentication_ClientDataJson_IsTheSpecifiedSerialization()
    {
        var authenticators = new VirtualAuthenticatorEnvironment();
        authenticators.AddAuthenticator(new VirtualAuthenticatorOptions());
        var document = Load("<script>" + WebAuthnScript + "</script>", new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = authenticators } });

        Assert.Equal("""{"type":"webauthn.create","challenge":"_w","origin":"https://example.com","crossOrigin":false}""", Run(document, "create({}).then(c => document.title = new TextDecoder().decode(c.response.clientDataJSON), e => document.title = e.name)"));
    }

    [Fact]
    public void WebAuthentication_AddCredential_SignsTheAssertions()
    {
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var authenticators = new VirtualAuthenticatorEnvironment();
        var authenticator = authenticators.AddAuthenticator(new VirtualAuthenticatorOptions { Protocol = VirtualAuthenticatorProtocol.Ctap1U2f });
        authenticator.AddCredential(new VirtualCredential
        {
            CredentialId = new byte[] { 7, 8, 9 },
            RpId = "example.com",
            PrivateKey = key.ExportPkcs8PrivateKey(),
            SignCount = 41,
        });

        var document = Load("<script>window.log = [];</script>", new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = authenticators } });
        Run(document, """
            navigator.credentials.get({ publicKey: { challenge: new Uint8Array([1]), allowCredentials: [{ type: 'public-key', id: new Uint8Array([7, 8, 9]) }] } }).then(a => {
              window.assertion = a;
              document.title = a.id;
            }, e => document.title = e.name)
            """);

        Assert.Equal("BwgJ", document.Title);
        Assert.Equal(42u, authenticator.GetCredentials()[0].SignCount);
    }

    [Theory]
    [InlineData("1.2.840.21143491591", false)] // Unknown curve (fuzzing, issue 4912)
    [InlineData("1.2.840.21143491591", true)]
    [InlineData("1.3.132.0.34", false)] // P-384
    [InlineData("1.3.132.0.34", true)]
    public void WebAuthentication_AddCredential_RejectsEcdsaKeyOfAnotherCurve(string curve, bool inEcPrivateKey)
    {
        // The named curve is either the parameters of the AlgorithmIdentifier, or the parameters of the ECPrivateKey (RFC 5915)
        // when the AlgorithmIdentifier has none
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var privateKey = key.ExportParameters(includePrivateParameters: true).D!;
        var ecPrivateKey = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (ecPrivateKey.PushSequence())
        {
            ecPrivateKey.WriteInteger(1);
            ecPrivateKey.WriteOctetString(privateKey);
            if (inEcPrivateKey)
            {
                using (ecPrivateKey.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 0, isConstructed: true)))
                {
                    ecPrivateKey.WriteObjectIdentifier(curve);
                }
            }
        }

        var pkcs8 = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (pkcs8.PushSequence())
        {
            pkcs8.WriteInteger(0);
            using (pkcs8.PushSequence())
            {
                pkcs8.WriteObjectIdentifier("1.2.840.10045.2.1");
                if (!inEcPrivateKey)
                {
                    pkcs8.WriteObjectIdentifier(curve);
                }
            }

            pkcs8.WriteOctetString(ecPrivateKey.Encode());
        }

        var authenticator = new VirtualAuthenticatorEnvironment().AddAuthenticator(new VirtualAuthenticatorOptions());
        Assert.Throws<ArgumentException>(() => authenticator.AddCredential(new VirtualCredential { CredentialId = new byte[] { 1 }, RpId = "example.com", PrivateKey = pkcs8.Encode(), SignCount = 0 }));
        Assert.Empty(authenticator.GetCredentials());
    }

    [Fact]
    public void WebAuthentication_AddCredential_RejectsEcdsaKeyWhosePublicKeyIsAnotherOne()
    {
        // The public key of the ECPrivateKey (RFC 5915) is the one of another private key (fuzzing, issue 5107: OpenSSL imports
        // it, and the credential would sign with a key that its public key does not verify)
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var otherKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        var otherPublicKey = otherKey.ExportParameters(includePrivateParameters: false).Q;
        var ecPrivateKey = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (ecPrivateKey.PushSequence())
        {
            ecPrivateKey.WriteInteger(1);
            ecPrivateKey.WriteOctetString(key.ExportParameters(includePrivateParameters: true).D!);
            using (ecPrivateKey.PushSequence(new System.Formats.Asn1.Asn1Tag(System.Formats.Asn1.TagClass.ContextSpecific, 1, isConstructed: true)))
            {
                ecPrivateKey.WriteBitString([0x04, .. otherPublicKey.X!, .. otherPublicKey.Y!]);
            }
        }

        var pkcs8 = new System.Formats.Asn1.AsnWriter(System.Formats.Asn1.AsnEncodingRules.DER);
        using (pkcs8.PushSequence())
        {
            pkcs8.WriteInteger(0);
            using (pkcs8.PushSequence())
            {
                pkcs8.WriteObjectIdentifier("1.2.840.10045.2.1");
                pkcs8.WriteObjectIdentifier("1.2.840.10045.3.1.7");
            }

            pkcs8.WriteOctetString(ecPrivateKey.Encode());
        }

        var authenticator = new VirtualAuthenticatorEnvironment().AddAuthenticator(new VirtualAuthenticatorOptions());
        Assert.Throws<ArgumentException>(() => authenticator.AddCredential(new VirtualCredential { CredentialId = new byte[] { 1 }, RpId = "example.com", PrivateKey = pkcs8.Encode(), SignCount = 0 }));
        Assert.Empty(authenticator.GetCredentials());

        // The key package of the private key, with its own public key, is imported
        authenticator.AddCredential(new VirtualCredential { CredentialId = new byte[] { 2 }, RpId = "example.com", PrivateKey = key.ExportPkcs8PrivateKey(), SignCount = 0 });
        Assert.Single(authenticator.GetCredentials());
    }

    [Fact]
    public void WebAuthentication_ParseCreationOptionsFromJson_RejectsInvalidBase64Url()
    {
        var document = Load("<script></script>");

        Assert.Equal("EncodingError|4", Run(document, """
            const json = { rp: { name: 'Example' }, user: { id: 'dGVzdA', name: 'a', displayName: 'A' }, challenge: 'dGVzdA', pubKeyCredParams: [] };
            const options = PublicKeyCredential.parseCreationOptionsFromJSON(json);
            try { PublicKeyCredential.parseCreationOptionsFromJSON(Object.assign({}, json, { challenge: 'dGVzdA=' })); } catch (e) { document.title = e.name + '|' + options.challenge.byteLength; }
            """));
    }

    // Credential Management and the user agent UI

    private const string CredentialsScript = "window.go = p => p.then(c => document.title = c === null ? 'null' : [c.type, c.id, c.password ?? c.provider].join('|'), e => document.title = e.name);";

    [Fact]
    public void PasswordCredential_WithoutBackend_ResolvesNull()
    {
        var document = Load("<script>" + CredentialsScript + "</script>");

        Assert.Equal("null", Run(document, "go(navigator.credentials.get({ password: true }))"));
        Assert.Equal("undefined", Run(document, "navigator.credentials.store(new PasswordCredential({ id: 'john', password: 'secret', origin: location.origin })).then(r => document.title = String(r))"));
    }

    [Fact]
    public void PasswordCredential_StoreAndGet()
    {
        #region WebPlatform_UserAgentUI_Credentials
        var options = new BrowsingContextOptions
        {
            // The prompts of the user agent: the credential store and the credential chooser of the backend
            UserAgentUI = new InMemoryCredentialStore(),
        };
        #endregion

        var document = Load("<script>" + CredentialsScript + "</script>", options);
        Assert.Equal("null", Run(document, "go(navigator.credentials.get({ password: true }))"));
        Run(document, "navigator.credentials.store(new PasswordCredential({ id: 'john', password: 'secret', origin: location.origin }))");
        Assert.Equal("password|john|secret", Run(document, "go(navigator.credentials.get({ password: true }))"));

        // Only the requested types are returned
        Assert.Equal("null", Run(document, "go(navigator.credentials.get({ federated: { providers: ['https://idp.example'] } }))"));
    }

    [Fact]
    public void PasswordCredential_Store_RejectsTheCredentialOfAnotherOrigin()
    {
        var backend = new InMemoryCredentialStore();
        var document = Load("<script>" + CredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });

        Assert.Equal("SecurityError", Run(document, "go(navigator.credentials.store(new PasswordCredential({ id: 'john', password: 'secret', origin: 'https://bank.example' })))"));
        Assert.Equal("SecurityError", Run(document, "go(navigator.credentials.store(new FederatedCredential({ id: 'john', provider: 'https://idp.example', origin: 'https://bank.example' })))"));
        Assert.Equal(0, backend.StorePrompts);
        Assert.Equal("null", Run(document, "go(navigator.credentials.store(new PasswordCredential({ id: 'john', password: 'secret', origin: location.origin })).then(() => null))"));
        Assert.Equal(1, backend.StorePrompts);
    }

    [Fact]
    public void PasswordCredential_PreventSilentAccess_SilentRequestsReturnNull()
    {
        var backend = new InMemoryCredentialStore();
        var document = Load("<script>" + CredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        Run(document, "navigator.credentials.store(new PasswordCredential({ id: 'john', password: 'secret', origin: location.origin }))");
        Assert.Equal("password|john|secret", Run(document, "go(navigator.credentials.get({ password: true, mediation: 'silent' }))"));

        Run(document, "navigator.credentials.preventSilentAccess()");
        var prompts = backend.ChooserPrompts;
        Assert.Equal("null", Run(document, "go(navigator.credentials.get({ password: true, mediation: 'silent' }))"));
        Assert.Equal(prompts, backend.ChooserPrompts);

        // The user chooses a credential: the origin no longer requires user mediation
        Assert.Equal("password|john|secret", Run(document, "go(navigator.credentials.get({ password: true }))"));
        Assert.True(backend.LastPrompt!.RequiresUserMediation);
        Assert.Equal("password|john|secret", Run(document, "go(navigator.credentials.get({ password: true, mediation: 'silent' }))"));
    }

    [Fact]
    public void Credentials_Create_FromFormAndData()
    {
        var document = Load("""
            <form>
              <input name=user autocomplete=username value=john>
              <input name=pwd autocomplete=current-password value=old>
              <input name=pwd2 autocomplete=new-password value=new>
              <input name=display autocomplete=nickname value=Johnny>
            </form>
            <script>
            """ + CredentialsScript + "</script>");

        Assert.Equal("password|john|new", Run(document, "go(navigator.credentials.create({ password: document.forms[0] }))"));
        Assert.Equal("Johnny|https://example.com", Run(document, "document.title = (c => [c.name, c.iconURL || location.origin].join('|'))(new PasswordCredential(document.forms[0]))"));
        Assert.Equal("federated|john|https://idp.example", Run(document, "go(navigator.credentials.create({ federated: { id: 'john', provider: 'https://idp.example', origin: 'https://other.example' } }))"));
        Assert.Equal("NotSupportedError", Run(document, "go(navigator.credentials.create({ password: document.forms[0], federated: { id: 'john', provider: 'https://idp.example', origin: location.origin } }))"));
        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.create({ password: { id: '', password: 'x', origin: location.origin } }))"));
    }

    [Fact]
    public void Credentials_Get_InvalidCombination_IsNotSupported()
    {
        var document = Load("<script>" + CredentialsScript + "</script>");

        Assert.Equal("NotSupportedError", Run(document, "go(navigator.credentials.get({ password: true, publicKey: { challenge: new Uint8Array(1) } }))"));
        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.get({ password: true, mediation: 'conditional' }))"));
    }

    [Fact]
    public void Credentials_Get_AbortClosesThePrompt()
    {
        var backend = new PendingCredentialChooser();
        var document = Load("<script>" + CredentialsScript + "window.controller = new AbortController();</script>", new BrowsingContextOptions { UserAgentUI = backend });

        Run(document, "go(navigator.credentials.get({ password: true, signal: controller.signal }))");
        Assert.False(backend.CancellationToken.IsCancellationRequested);
        Assert.Equal("AbortError", Run(document, "controller.abort()"));
        Assert.True(backend.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public async Task Credentials_Get_AsynchronousAnswer()
    {
        var backend = new PendingCredentialChooser();
        var document = Load("<script>" + CredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        Run(document, "go(navigator.credentials.get({ password: true }))");

        _ = Task.Run(() => backend.Answer.SetResult(new PasswordCredential(new PasswordCredentialData { Id = "jane", Password = "pass", Origin = "https://example.com" })));
        Assert.Equal("password|jane|pass", await RunAsync(document));
    }

    private const string DigitalCredentialsScript = """
        window.request = (protocol, data) => ({ digital: { requests: [{ protocol, data }] } });
        window.go = p => p.then(c => document.title = [c.type, c.protocol, JSON.stringify(c.data)].join('|'), e => document.title = e.name);
        """;

    [Fact]
    public void DigitalCredential_WalletResponds()
    {
        var wallet = new SingleResponseWallet();
        var document = Load("<script>" + DigitalCredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = wallet });
        Activate(document);

        Assert.Equal("digital|org-iso-mdoc|{\"protocol\":\"org-iso-mdoc\",\"request\":{\"a\":1}}", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', { a: 1 })))"));
        var prompt = Assert.IsType<DigitalCredentialPrompt>(wallet.LastPrompt);
        Assert.Equal(DigitalCredentialRequestKind.Presentation, prompt.Kind);
        Assert.Equal("https://example.com", prompt.Origin);
        Assert.Equal(new DigitalCredentialRequest("org-iso-mdoc", "{\"a\":1}"), Assert.Single(prompt.Requests));
    }

    [Fact]
    public void DigitalCredential_WithoutWallet_IsNotAllowed()
    {
        var document = Load("<script>" + DigitalCredentialsScript + "</script>");

        // Without user activation, then without wallet (the user cancels)
        Assert.Equal("NotAllowedError", Run(document, "go(navigator.credentials.get(request('openid4vp-v1-unsigned', { response_mode: 'dc_api.jwt' })))"));
        Activate(document);
        Assert.Equal("NotAllowedError", Run(document, "go(navigator.credentials.get(request('openid4vp-v1-unsigned', { response_mode: 'dc_api.jwt' })))"));
    }

    [Fact]
    public void DigitalCredential_ValidatesTheRequests()
    {
        var document = Load("<script>" + DigitalCredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = new SingleResponseWallet() });
        Activate(document);

        // The protocols that the user agent does not allow are filtered out, and the data must be serializable to JSON
        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.get(request('unknown', {})))"));
        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', { n: 1n })))"));
        Activate(document);
        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', { toJSON: () => null })))"));
        Activate(document);
        Assert.Equal("RangeError", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', { toJSON() { throw new RangeError() } })))"));
        Assert.Equal("true|false|true", Run(document, "document.title = [DigitalCredential.userAgentAllowsProtocol('org-iso-mdoc'), DigitalCredential.userAgentAllowsProtocol('unknown'), DigitalCredential.userAgentAllowsProtocol('openid4vci-v1')].join('|')"));
    }

    [Theory]
    [InlineData("openid4vp-v1-unsigned", "{ response_mode: 'dc_api.jwt' }", true)]
    [InlineData("openid4vp-v1-unsigned", "{ response_mode: 'dc_api' }", false)]
    [InlineData("openid4vp-v1-unsigned", "{ response_mode: 123 }", false)]
    [InlineData("openid4vp-v1-unsigned", "{}", false)]
    [InlineData("openid4vp-v1-signed", "{ request: 'eyJ9.' + btoa('{\"response_mode\":\"dc_api.jwt\"}').replaceAll('=', '') + '.AA' }", true)]
    [InlineData("openid4vp-v1-signed", "{ request: 'eyJ9.' + btoa('[]') + '.AA' }", false)]
    [InlineData("openid4vp-v1-signed", "{ request: 'eyJ9..AA' }", false)]
    [InlineData("openid4vp-v1-signed", "{ request: 'not-a-jws' }", false)]
    [InlineData("openid4vp-v1-multisigned", "{ payload: btoa('{\"response_mode\":\"dc_api.jwt\"}').replaceAll('=', '') }", true)]
    [InlineData("openid4vp-v1-multisigned", "{ payload: '' }", false)]
    [InlineData("openid4vp-v1-multisigned", "{ payload: btoa('not json') }", false)]
    public void DigitalCredential_ValidatesTheDataOfTheOpenId4VPRequests(string protocol, string data, bool isValid)
    {
        var document = Load("<script>" + DigitalCredentialsScript + "</script>");
        Activate(document);

        // The valid requests are canceled, as there is no wallet
        Assert.Equal(isValid ? "NotAllowedError" : "TypeError", Run(document, $"go(navigator.credentials.get(request('{protocol}', {data})))"));
    }

    [Theory]
    [InlineData("""{ "respo\uD800nse_mode": 1, "response_mode": "dc_api.jwt" }""", true)]
    [InlineData("""{ "response_mode": "\uD800" }""", false)]
    [InlineData("""{ "respo\uD800ode": "d" }""", false)]
    public void DigitalCredential_LoneSurrogatesInTheData(string data, bool isValid)
    {
        var payload = System.Buffers.Text.Base64Url.EncodeToString(Encoding.UTF8.GetBytes(data));
        Assert.Equal(isValid, DigitalCredentialRequestValidation.IsValid("openid4vp-v1-unsigned", data));
        Assert.Equal(isValid, DigitalCredentialRequestValidation.IsValid("openid4vp-v1-signed", $$"""{ "request": "eyJ9.{{payload}}.AA" }"""));
        Assert.Equal(isValid, DigitalCredentialRequestValidation.IsValid("openid4vp-v1-multisigned", $$"""{ "payload": "{{payload}}" }"""));
    }

    [Fact]
    public void DigitalCredential_Create_IsAnIssuance()
    {
        var wallet = new SingleResponseWallet();
        var document = Load("<script>" + DigitalCredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = wallet });
        Activate(document);

        Assert.Equal("digital|openid4vci-v1|{\"protocol\":\"openid4vci-v1\",\"request\":{}}", Run(document, "go(navigator.credentials.create(request('openid4vci-v1', {})))"));
        Assert.Equal(DigitalCredentialRequestKind.Issuance, wallet.LastPrompt!.Kind);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("undefined")]
    [InlineData("1")]
    [InlineData("({})")]
    [InlineData("new RangeError()")]
    public void DigitalCredential_RejectsWithTheExceptionOfTheSerialization(string thrown)
    {
        var document = Load("<script>" + DigitalCredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = new SingleResponseWallet() });
        Activate(document);

        Assert.Equal("true", Run(document, $"window.thrown = {thrown}; navigator.credentials.get(request('org-iso-mdoc', {{ toJSON() {{ throw thrown; }} }})).then(() => document.title = 'resolved', e => document.title = String(e === thrown));"));

        // The coordinator is released: another request can be made
        Activate(document);
        Assert.StartsWith("digital|org-iso-mdoc|", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', {})))"), StringComparison.Ordinal);
    }

    [Fact]
    public void DigitalCredential_AbortedByTheSerialization()
    {
        var wallet = new SingleResponseWallet();
        var document = Load("<script>" + DigitalCredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = wallet });
        Activate(document);

        Assert.Equal("reason", Run(document, """
            const controller = new AbortController();
            const data = { toJSON() { controller.abort('reason'); return {}; } };
            navigator.credentials.get({ ...request('org-iso-mdoc', data), signal: controller.signal }).then(() => document.title = 'resolved', e => document.title = e);
            """));
        Assert.Null(wallet.LastPrompt);

        // The coordinator is released: another request can be made
        Activate(document);
        Assert.StartsWith("digital|org-iso-mdoc|", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', {})))"), StringComparison.Ordinal);
    }

    [Fact]
    public void DigitalCredential_IsCoordinatedPerTopLevelTraversable()
    {
        var wallet = new PendingDigitalCredentialWallet();
        var document = Load("<script>" + DigitalCredentialsScript + "window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { UserAgentUI = wallet });
        Activate(((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentDocument!);
        Run(document, "frame.contentWindow.navigator.credentials.get(request('org-iso-mdoc', {}))");
        Assert.Equal(1, wallet.Prompts);

        // The pending request of the iframe blocks the requests of the top-level document
        Activate(document);
        Assert.Equal("NotAllowedError", Run(document, "go(navigator.credentials.get(request('org-iso-mdoc', {})))"));
        Assert.Equal(1, wallet.Prompts);

        // The request is aborted with the document of the iframe, and the coordinator is released
        Run(document, "frame.remove()");
        Assert.True(wallet.CancellationToken.IsCancellationRequested);
        Activate(document);
        Run(document, "navigator.credentials.get(request('org-iso-mdoc', {}))");
        Assert.Equal(2, wallet.Prompts);
    }

    private sealed class PendingDigitalCredentialWallet : UserAgentUIBackend
    {
        public int Prompts { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public override ValueTask<DigitalCredentialResponse?> RequestDigitalCredentialAsync(DigitalCredentialPrompt prompt, CancellationToken cancellationToken)
        {
            Prompts++;
            CancellationToken = cancellationToken;
            return new(new TaskCompletionSource<DigitalCredentialResponse?>().Task);
        }
    }

    [Fact]
    public async Task Credentials_Get_DocumentDestroyedAfterTheAnswer()
    {
        // The backend answers, then the document is destroyed before the answer is given to the page
        var backend = new PendingCredentialChooser();
        var document = Load("<script>" + CredentialsScript + "window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { UserAgentUI = backend });
        Run(document, "frame.contentWindow.navigator.credentials.get({ password: true })");

        await Task.Run(() => backend.Answer.SetResult(null));
        await Task.Delay(50);
        Run(document, "frame.remove()");

        // The answer was not given to the page yet: the prompt is closed
        Assert.True(backend.CancellationToken.IsCancellationRequested);
    }

    [Fact]
    public void Credentials_Get_BackendClosesTheTab_TheEventLoopBecomesIdle()
    {
        // The backend closes the tab of the request (which closes its prompts), then returns a pending task
        var backend = new TabClosingCredentialChooser();
        var document = Load("<script>" + CredentialsScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        backend.BrowsingContext = document.BrowsingContext;

        Run(document, "navigator.credentials.get({ password: true })");
        Assert.True(backend.Closed);
        Assert.True(backend.CancellationToken.IsCancellationRequested);
        Assert.False(_contexts.EventLoop.HasPendingOperations);
    }

    // Document Picture-in-Picture

    [Fact]
    public async Task DocumentPictureInPicture_RequestWindow_OpensAWindowWithTheModeAndBaseUrlOfTheOpener()
    {
        var document = Load("<base href='https://example.com/assets/'><p>quirks</p>");
        var window = document.DefaultView!;
        var api = window.DocumentPictureInPicture;
        var entered = new List<Window>();
        api.AddEventListener("enter", e => entered.Add(((DocumentPictureInPictureEvent)e).Window));

        var rejected = api.RequestWindow();
        Assert.Equal("NotAllowedError", Assert.IsType<DomException>(rejected.Exception?.InnerException).Name);

        Activate(document);
        Assert.IsType<RangeErrorException>(api.RequestWindow(new DocumentPictureInPictureOptions { Width = 300 }).Exception?.InnerException);
        var request = api.RequestWindow(new DocumentPictureInPictureOptions { Width = 320, Height = 200 });
        Assert.True(request.IsCompletedSuccessfully);
        var pipWindow = await request;
        Assert.True(pipWindow.BrowsingContext!.IsDocumentPictureInPicture);
        Assert.Same(window, pipWindow.Opener);
        Assert.Same(pipWindow, api.Window);
        Assert.Equal((320, 200), (pipWindow.InnerWidth, pipWindow.InnerHeight));
        Assert.Equal(document.CompatMode, pipWindow.Document.CompatMode);
        Assert.Equal("https://example.com/assets/", pipWindow.Document.BaseUri);
        Assert.True(pipWindow.MatchMedia("(display-mode: picture-in-picture)").Matches);
        Assert.False(pipWindow.Document.FullscreenEnabled);
        Assert.Empty(entered);
        _contexts.EventLoop.RunUntilIdle();
        Assert.Same(pipWindow, Assert.Single(entered));

        // Resizing a Picture-in-Picture window needs a user activation, and it cannot open a Picture-in-Picture window
        Assert.Equal("NotAllowedError", Assert.Throws<DomException>(() => pipWindow.ResizeBy(10, 10)).Name);
        Activate(pipWindow.Document);
        Assert.Equal("NotAllowedError", Assert.IsType<DomException>(pipWindow.DocumentPictureInPicture.RequestWindow().Exception?.InnerException).Name);
        pipWindow.ResizeBy(10, 10);
        Assert.Equal((330, 210), (pipWindow.InnerWidth, pipWindow.InnerHeight));

        // The window is closed when its opener navigates to another document
        window.BrowsingContext!.Navigate("https://example.com/other");
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(pipWindow.Closed);
    }

    [Fact]
    public async Task DocumentPictureInPicture_TheBackendSizesResizesAndClosesTheWindow()
    {
        #region WebPlatform_UserAgentUI_DocumentPictureInPicture
        var backend = new FloatingDocumentWindows();
        var options = new BrowsingContextOptions
        {
            // documentPictureInPicture.requestWindow() opens the windows of the backend
            UserAgentUI = backend,
        };
        #endregion

        var document = Load("<p>hello</p>", options);
        Activate(document);
        var pipWindow = await document.DefaultView!.DocumentPictureInPicture.RequestWindow();
        Assert.Equal((480, 270), (pipWindow.InnerWidth, pipWindow.InnerHeight));
        var handle = backend.LastRequest!.Handle;

        handle.Resize(new PictureInPictureWindowSize(500, 300));
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal((500, 300), (pipWindow.InnerWidth, pipWindow.InnerHeight));

        handle.Close();
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(pipWindow.Closed);
        Assert.True(handle.IsClosed);
        Assert.Null(document.DefaultView.DocumentPictureInPicture.Window);

        // The next window opens at the size of the previous one
        Activate(document);
        await document.DefaultView.DocumentPictureInPicture.RequestWindow();
        Assert.Equal(new PictureInPictureWindowSize(500, 300), backend.LastRequest.DefaultSize);
    }

    private sealed class FloatingDocumentWindows : UserAgentUIBackend
    {
        public PictureInPictureWindowRequest? LastRequest { get; private set; }

        // A 16:9 window, unless the page requests a size; the handle resizes and closes the window later
        public override PictureInPictureWindowSize? OpenDocumentPictureInPictureWindow(PictureInPictureWindowRequest request)
        {
            var isFirstWindow = LastRequest is null;
            LastRequest = request;
            return request.RequestedSize ?? (isFirstWindow ? new PictureInPictureWindowSize(480, 270) : request.DefaultSize);
        }
    }

    private sealed class TabClosingCredentialChooser : UserAgentUIBackend
    {
        public BrowsingContext? BrowsingContext { get; set; }

        public bool Closed { get; private set; }

        public CancellationToken CancellationToken { get; private set; }

        public override ValueTask<Credential?> ChooseCredentialAsync(CredentialChooserPrompt prompt, CancellationToken cancellationToken)
        {
            CancellationToken = cancellationToken;
            Closed = BrowsingContext!.TryClose();
            return new(new TaskCompletionSource<Credential?>().Task);
        }
    }

    private sealed class PendingCredentialChooser : UserAgentUIBackend
    {
        public TaskCompletionSource<Credential?> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken CancellationToken { get; private set; }

        public override ValueTask<Credential?> ChooseCredentialAsync(CredentialChooserPrompt prompt, CancellationToken cancellationToken)
        {
            CancellationToken = cancellationToken;
            return new(Answer.Task);
        }
    }

    // Payment Request

    private const string PaymentScript = """
        window.log = [];
        window.go = p => p.then(r => document.title = String(r), e => document.title = e.name);
        window.methods = [{ supportedMethods: 'https://pay.example/pay', data: { merchant: 'shop' } }];
        window.details = { total: { label: 'Total', amount: { currency: 'eur', value: '10.00' } } };
        window.construct = (m, d, o) => { try { new PaymentRequest(m, d, o); return 'ok'; } catch (e) { return e.name; } };
        """;

    [Fact]
    public void PaymentRequest_WithoutBackend_NoPaymentMethodIsSupported()
    {
        var document = Load("<script>" + PaymentScript + "</script>");

        Assert.Equal("false", Run(document, "go(new PaymentRequest(methods, details).canMakePayment())"));
        Assert.Equal("SecurityError", Run(document, "go(new PaymentRequest(methods, details).show())"));
        Activate(document);
        Assert.Equal("NotSupportedError", Run(document, "go(new PaymentRequest(methods, details).show())"));
    }

    [Fact]
    public async Task PaymentRequest_CanMakePayment_WaitsForTheIngestionOfTheManifests()
    {
        // The backend installs the payment handler of the method from its manifest, on another thread: the support of the
        // method is checked once the manifest is ingested
        var backend = new InstallingPaymentHandlers();
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });

        Assert.Equal("true", await RunAsync(document, "go(new PaymentRequest(methods, details).canMakePayment())"));
    }

    [Fact]
    public void PaymentRequest_DestroyedDocument_CancelsTheIngestionOfTheManifests()
    {
        // A backend that never completes the ingestion does not keep the event loop busy once the document is destroyed
        var backend = new InstallingPaymentHandlers { NeverCompletes = true };
        var document = Load("<script>" + PaymentScript + "window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { UserAgentUI = backend });

        Run(document, "new frame.contentWindow.PaymentRequest(methods, details).canMakePayment()");
        Assert.False(backend.IngestionToken.IsCancellationRequested);
        Assert.True(_contexts.EventLoop.HasPendingOperations);

        Run(document, "frame.remove()");
        Assert.True(backend.IngestionToken.IsCancellationRequested);
        Assert.False(_contexts.EventLoop.HasPendingOperations);
    }

    private sealed class InstallingPaymentHandlers : UserAgentUIBackend
    {
        private volatile bool _installed;

        public bool NeverCompletes { get; init; }

        public CancellationToken IngestionToken { get; private set; }

        public override ValueTask IngestPaymentMethodManifestAsync(PaymentMethodManifestRequest request, CancellationToken cancellationToken)
        {
            IngestionToken = cancellationToken;
            if (NeverCompletes)
                return new(new TaskCompletionSource().Task);

            return new(Task.Run(async () =>
            {
                await Task.Delay(50, cancellationToken);
                _installed = true;
            }, cancellationToken));
        }

        public override ValueTask<bool> HasPaymentHandlerAsync(PaymentHandlerQuery query, CancellationToken cancellationToken) => new(_installed);
    }

    [Fact]
    public void PaymentRequest_Constructor_ValidatesTheArguments()
    {
        var document = Load("<script>" + PaymentScript + "</script>");

        Assert.Equal("ok", Run(document, "document.title = construct([{ supportedMethods: 'basic-card' }, { supportedMethods: 'https://pay.example/pay?v=1' }], details)"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([], details)"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'Basic-Card' }], details)"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'http://pay.example/' }], details)"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'https://pay.example/' }, { supportedMethods: 'https://pay.example' }], details)"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'basic-card', data: 'text' }], details)"));
        Assert.Equal("TypeError", Run(document, "document.title = construct(methods, { total: { label: '', amount: { currency: 'USD', value: '-1' } } })"));
        Assert.Equal("TypeError", Run(document, "document.title = construct(methods, { total: { label: '', amount: { currency: 'USD', value: '1.' } } })"));
        Assert.Equal("RangeError", Run(document, "document.title = construct(methods, { total: { label: '', amount: { currency: 'US', value: '1' } } })"));
        Assert.Equal("ok", Run(document, "document.title = construct(methods, { ...details, displayItems: [{ label: 'Discount', amount: { currency: 'EUR', value: '-1.50' } }] })"));
        Assert.Equal("TypeError", Run(document, "document.title = construct(methods, { ...details, shippingOptions: [{ id: 'a', label: '', amount: details.total.amount }, { id: 'a', label: '', amount: details.total.amount }] }, { requestShipping: true })"));
        Assert.Equal("b|delivery|null|null|order-1|true", Run(document, """
            const r = new PaymentRequest(methods, { ...details, id: 'order-1', shippingOptions: [{ id: 'a', label: '', amount: details.total.amount, selected: true }, { id: 'b', label: '', amount: details.total.amount, selected: true }] }, { requestShipping: true, shippingType: 'delivery' });
            const other = new PaymentRequest(methods, details);
            document.title = [r.shippingOption, r.shippingType, String(other.shippingType), String(other.shippingAddress), r.id, other.id.length > 0 && other.id !== new PaymentRequest(methods, details).id].join('|');
            """));
    }

    [Fact]
    public async Task PaymentRequest_Show_TheUserAcceptsThePayment()
    {
        #region WebPlatform_UserAgentUI_Payments
        var paymentSheet = new AcceptingPaymentSheet();
        var options = new BrowsingContextOptions
        {
            // The payment handlers and the payment sheet of the Payment Request API are the ones of the backend
            UserAgentUI = paymentSheet,
        };
        #endregion

        var document = Load("<script>" + PaymentScript + "</script>", options);
        Assert.Equal("true", await RunAsync(document, "go(new PaymentRequest([{ supportedMethods: 'basic-card' }, ...methods], details).canMakePayment())"));

        Activate(document);
        Assert.Equal("https://pay.example/pay|tok_12.00|John Doe|null|undefined", await RunAsync(document, """
            const r = new PaymentRequest(methods, details, { requestPayerName: true });
            go(r.show(Promise.resolve({ total: { label: 'Total', amount: { currency: 'eur', value: '12.00' } } }))
                .then(response => response.complete('success').then(result => [response.methodName, response.details.token, response.payerName, String(response.payerEmail), String(result)].join('|'))));
            """));
        Assert.Equal(PaymentComplete.Success, paymentSheet.Result);
        Assert.Equal("EUR", paymentSheet.LastPrompt!.Details.Total.Amount.Currency);
        Assert.Equal("{\"merchant\":\"shop\"}", paymentSheet.LastPrompt.Methods[0].Data);
    }

    [Fact]
    public async Task PaymentRequest_Show_TheSheetWaitsForTheUpdatesOfThePage()
    {
        var backend = new ShippingPaymentSheet();
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        Activate(document);

        Assert.Equal("John|express|FR|address Paris//0,option express", await RunAsync(document, """
            const r = new PaymentRequest(methods, details, { requestShipping: true });
            r.onshippingaddresschange = e => {
                log.push('address ' + [r.shippingAddress.city, r.shippingAddress.recipient, r.shippingAddress.addressLine.length].join('/'));
                e.updateWith(new Promise(resolve => setTimeout(() => resolve({ shippingOptions: [
                    { id: 'standard', label: 'Standard', amount: { currency: 'EUR', value: '0' }, selected: true },
                    { id: 'express', label: 'Express', amount: { currency: 'EUR', value: '5' } }] }), 0)));
            };
            r.onshippingoptionchange = () => log.push('option ' + r.shippingOption);
            go(r.show().then(response => [response.shippingAddress.recipient, response.shippingOption, response.shippingAddress.country, log.join()].join('|')));
            """));
        Assert.Equal(["standard", "express"], backend.ShippingOptions);
    }

    [Fact]
    public async Task PaymentRequest_Show_DetailsTaskCompletedOnAnotherThread_IsAppliedOnTheEventLoop()
    {
        var backend = new AcceptingPaymentSheet();
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        var request = new PaymentRequest(
            document.DefaultView!,
            [new PaymentMethodData { SupportedMethods = "https://pay.example/pay" }],
            new PaymentDetailsInit { Total = new PaymentItem { Label = "Total", Amount = new PaymentCurrencyAmount { Currency = "EUR", Value = "10.00" } } });
        Activate(document);
        var details = new TaskCompletionSource<PaymentDetailsUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = request.Show(details.Task);
        Run(document);
        Assert.True(request.IsUpdating);

        // The task is completed on a thread of the thread pool: the details are not updated there, but by the event loop
        await Task.Run(() => details.SetResult(new PaymentDetailsUpdate { Total = new PaymentItem { Label = "Total", Amount = new PaymentCurrencyAmount { Currency = "EUR", Value = "12.00" } } }));
        await Task.Delay(50);
        Assert.True(request.IsUpdating);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await _contexts.EventLoop.RunUntilAsync(() => response.IsCompleted, timeout.Token);
        Assert.False(request.IsUpdating);
        Assert.Equal("https://pay.example/pay", (await response).MethodName);
        Assert.Equal("12.00", backend.LastPrompt!.Details.Total.Amount.Value);
    }

    [Fact]
    public void PaymentRequest_Show_InvalidUpdate_AbortsTheRequest()
    {
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = new PendingPaymentSheet() });

        Activate(document);
        Assert.Equal("AbortError", Run(document, "go(new PaymentRequest(methods, details).show(Promise.reject(new Error('rejected'))))"));
        Activate(document);
        Assert.Equal("TypeError", Run(document, "go(new PaymentRequest(methods, details).show(Promise.resolve({ total: { label: '', amount: { currency: 'EUR', value: '-1' } } })))"));
        Activate(document);
        Assert.Equal("RangeError", Run(document, "go(new PaymentRequest(methods, details).show(Promise.resolve({ displayItems: [{ label: '', amount: { currency: '€', value: '1' } }] })))"));
    }

    [Fact]
    public void PaymentRequest_Abort_ClosesTheSheet()
    {
        var backend = new PendingPaymentSheet();
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });

        Assert.Equal("InvalidStateError", Run(document, "window.r = new PaymentRequest(methods, details); go(r.abort())"));
        Activate(document);
        Run(document, "go(r.show())");
        Assert.False(backend.CancellationToken.IsCancellationRequested);

        // Another payment sheet cannot be shown in the tab
        Activate(document);
        Assert.Equal("AbortError", Run(document, "go(new PaymentRequest(methods, details).show())"));
        Assert.Equal("InvalidStateError", Run(document, "go(r.canMakePayment())"));

        Assert.Equal("AbortError", Run(document, "r.abort()"));
        Assert.True(backend.CancellationToken.IsCancellationRequested);
        Activate(document);
        Assert.Equal("InvalidStateError", Run(document, "go(r.show())"));
    }

    [Fact]
    public async Task PaymentResponse_Retry_ShowsTheErrorsToTheUser()
    {
        var backend = new AcceptingPaymentSheet();
        var document = Load("<script>" + PaymentScript + "</script>", new BrowsingContextOptions { UserAgentUI = backend });
        Activate(document);

        Assert.Equal("Jane Doe|InvalidStateError", await RunAsync(document, """
            const r = new PaymentRequest(methods, details, { requestPayerName: true });
            go(r.show().then(response => response.retry({ error: 'Card declined', payer: { name: 'Unknown name' } }).then(() => {
                const name = response.payerName;
                return response.complete().then(() => response.retry()).catch(e => name + '|' + e.name);
            })));
            """));
        Assert.Equal("Card declined", backend.LastPrompt!.Errors!.Error);
        Assert.Equal("Unknown name", backend.LastPrompt.Errors.Payer!.Name);
    }

    [Fact]
    public void PaymentRequestUpdateEvent_UntrustedEvent_CannotUpdate()
    {
        var document = Load("<script>" + PaymentScript + "</script>");

        Assert.Equal("InvalidStateError|test|paymentmethodchange|null", Run(document, """
            const r = new PaymentRequest(methods, details);
            const e = new PaymentMethodChangeEvent('paymentmethodchange', { methodName: 'test' });
            r.onpaymentmethodchange = event => log.push(event.type);
            r.dispatchEvent(e);
            try { e.updateWith(Promise.resolve({})); } catch (error) { log.unshift(error.name); }
            document.title = [log[0], e.methodName, log[1], String(new PaymentMethodChangeEvent('x').methodDetails)].join('|');
            """));
    }

    [Theory]
    [InlineData("https://example.com/pay", true)]
    [InlineData(" \thttps://example.com/pay\n", true)]
    [InlineData("https://:@example.com/pay", true)]
    [InlineData("secure-payment-confirmation", true)]
    [InlineData("a-b0-c", true)]
    [InlineData("https://user@example.com/pay", false)]
    [InlineData("http://example.com/pay", false)]
    [InlineData("Basic-Card", false)]
    [InlineData("a--b", false)]
    [InlineData("a-0", false)]
    [InlineData("a-", false)]
    [InlineData("", false)]
    public void PaymentMethodIdentifier_IsValid(string identifier, bool expected)
    {
        Assert.Equal(expected, PaymentMethodIdentifier.IsValid(identifier));
    }

    [Theory]
    [InlineData("""{"default_applications": ["app.json", "https://pay.example/pay/app.json"], "supported_origins": ["https://bob.example", "https://bob.example/"], "other": 1}""", "https://pay.example/pay/app.json", "https://bob.example")]
    [InlineData("""{"supported_origins": ["https://bob.example:8443"]}""", "", "https://bob.example:8443")]
    [InlineData("""{"default_applications": ["first.json"], "default_applications": ["last.json"]}""", "https://pay.example/pay/last.json", "")]
    [InlineData("\uFEFF{}", "", "")]
    [InlineData("""{"default_applications": []}""", null, null)]
    [InlineData("""{"default_applications": "app.json"}""", null, null)]
    [InlineData("""{"default_applications": ["app.json", 1]}""", null, null)]
    [InlineData("""{"default_applications": ["http://pay.example/app.json"]}""", null, null)]
    [InlineData("""{"default_applications": ["https://"]}""", null, null)]
    [InlineData("""{"supported_origins": "*"}""", null, null)]
    [InlineData("""{"supported_origins": null}""", null, null)]
    [InlineData("""{"supported_origins": ["https://bob.example/pay"]}""", null, null)]
    [InlineData("""{"supported_origins": ["https://bob.example/?q"]}""", null, null)]
    [InlineData("""{"supported_origins": ["https://bob.example/#f"]}""", null, null)]
    [InlineData("""{"supported_origins": ["https://user:pass@bob.example"]}""", null, null)]
    [InlineData("""{"supported_origins": ["/relative"]}""", null, null)]
    [InlineData("[]", null, null)]
    [InlineData("not json", null, null)]
    public void PaymentMethodManifest_Parse(string content, string? defaultApplications, string? supportedOrigins)
    {
        var manifest = PaymentMethodManifest.Parse(System.Text.Encoding.UTF8.GetBytes(content), "https://pay.example/pay/manifest.json");

        Assert.Equal(defaultApplications, manifest is null ? null : string.Join(' ', manifest.DefaultApplications));
        Assert.Equal(supportedOrigins, manifest is null ? null : string.Join(' ', manifest.SupportedOrigins));
    }

    [Fact]
    public void PaymentMethodManifest_Parse_LimitsTheNumberOfEntries()
    {
        static PaymentMethodManifest? Parse(string name, int count, Func<int, string> entry)
            => PaymentMethodManifest.Parse(System.Text.Encoding.UTF8.GetBytes($$"""{"{{name}}": [{{string.Join(',', Enumerable.Range(0, count).Select(i => '"' + entry(i) + '"'))}}]}"""), "https://pay.example/pay/manifest.json");

        Assert.Equal(100, Parse("default_applications", 100, i => $"app{i}.json")?.DefaultApplications.Count);
        Assert.Null(Parse("default_applications", 101, i => $"app{i}.json"));
        Assert.Equal(100_000, Parse("supported_origins", 100_000, i => $"https://a{i}.example")?.SupportedOrigins.Count);
        Assert.Null(Parse("supported_origins", 100_001, i => $"https://a{i}.example"));
    }

    [Theory]
    [InlineData("<https://pay.example/manifest.json>; rel=\"payment-method-manifest\"", "https://pay.example/manifest.json")]
    [InlineData("<manifest.json>; rel=payment-method-manifest", "manifest.json")]
    [InlineData("<manifest.json>; rel=\"PAYMENT-METHOD-MANIFEST\"", "manifest.json")]
    [InlineData("<manifest.json>; rel=\"other payment-method-manifest\"; foo=bar", "manifest.json")]
    [InlineData("<other.json>; rel=\"other\"\n<first.json>; rel=\"payment-method-manifest\"\n<second.json>; rel=\"payment-method-manifest\"", "first.json")]
    [InlineData("<manifest.json>; rel=\"stylesheet\"", null)]
    [InlineData("<manifest.json>; rel=\"stylesheet\"; rel=\"payment-method-manifest\"", null)]
    [InlineData("manifest.json; rel=\"payment-method-manifest\"", null)]
    [InlineData("<manifest.json>; rel=\"payment-method-manifest", null)]
    [InlineData("<manifest.json> rel=\"payment-method-manifest\"", null)]
    public void LinkHeader_FindPaymentMethodManifest(string values, string? expected)
    {
        Assert.Equal(expected, LinkHeader.FindPaymentMethodManifest(values.Split('\n')));
    }

    // Secure Payment Confirmation

    private const string SecurePaymentConfirmationScript = """
        window.go = p => p.then(r => document.title = String(r), e => document.title = e.name);
        window.clientData = c => JSON.parse(new TextDecoder().decode(c.response.clientDataJSON));
        window.enroll = (selection) => navigator.credentials.create({ publicKey: {
          rp: { name: 'Bank' },
          user: { id: new Uint8Array([1]), name: 'john', displayName: 'John' },
          challenge: new Uint8Array([1]),
          pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
          authenticatorSelection: Object.assign({ authenticatorAttachment: 'platform', residentKey: 'required', userVerification: 'required' }, selection),
          extensions: { payment: { isPayment: true } },
        } });
        window.data = (credentialIds, extra) => Object.assign({
          credentialIds,
          challenge: new Uint8Array([9]),
          rpId: 'example.com',
          payeeOrigin: 'https://merchant.example/checkout',
          instrument: { displayName: 'Card', icon: 'data:image/png;base64,iVBORw0KGgo=' },
        }, extra);
        window.details = { total: { label: 'Total', amount: { currency: 'usd', value: '1.00' } } };
        window.spc = (credentialIds, extra) => new PaymentRequest([{ supportedMethods: 'secure-payment-confirmation', data: data(credentialIds, extra) }], details);
        window.construct = (methods) => { try { new PaymentRequest(methods, details); return 'ok'; } catch (e) { return e.name; } };
        """;

    private static VirtualAuthenticatorEnvironment CreatePlatformAuthenticator()
    {
        var authenticators = new VirtualAuthenticatorEnvironment();
        authenticators.AddAuthenticator(new VirtualAuthenticatorOptions { Protocol = VirtualAuthenticatorProtocol.Ctap21, Transport = "internal", HasResidentKey = true, HasUserVerification = true, IsUserVerified = true });
        return authenticators;
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Show_AuthenticatesThePayment()
    {
        #region WebPlatform_UserAgentUI_SecurePaymentConfirmation
        var authenticators = new VirtualAuthenticatorEnvironment();
        authenticators.AddAuthenticator(new VirtualAuthenticatorOptions
        {
            Protocol = VirtualAuthenticatorProtocol.Ctap21,
            Transport = "internal",
            HasResidentKey = true,
            HasUserVerification = true,
            IsUserVerified = true,
        });

        var transactionDialog = new TransactionDialog(SecurePaymentConfirmationChoice.Accept);
        var options = new BrowsingContextOptions
        {
            // The credentials of the payments are the ones of the virtual authenticators
            WebAuthentication = new WebAuthenticationOptions { Authenticators = authenticators },

            // The transaction dialog of Secure Payment Confirmation is the one of the backend
            UserAgentUI = transactionDialog,
        };
        #endregion

        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        Assert.Equal("webauthn.create|true|true", await RunAsync(document, """
            enroll().then(c => {
              window.credential = c;
              document.title = [clientData(c).type, clientData(c).payment.browserBoundPublicKey.length > 0, c.getClientExtensionResults().payment.browserBoundSignature.signature.byteLength > 0].join('|');
            }, e => document.title = e.name);
            """));

        Activate(document);
        Assert.Equal("secure-payment-confirmation|true|payment.get|example.com|https://example.com|https://merchant.example|USD|1.00|Card|true|true", await RunAsync(document, """
            spc([credential.rawId]).show().then(response => response.complete('success').then(() => {
              const c = response.details;
              const d = clientData(c);
              document.title = [response.methodName, c.id === credential.id, d.type, d.payment.rpId, d.payment.topOrigin, d.payment.payeeOrigin, d.payment.total.currency, d.payment.total.value,
                d.payment.instrument.displayName, d.payment.browserBoundPublicKey === clientData(credential).payment.browserBoundPublicKey, c.getClientExtensionResults().payment.browserBoundSignature.signature.byteLength > 0].join('|');
            }), e => document.title = e.name);
            """));

        var prompt = transactionDialog.LastPrompt!;
        Assert.Equal("https://merchant.example", prompt.PayeeOrigin);
        Assert.Equal("USD", prompt.Total.Currency);
        Assert.Equal(1, prompt.CredentialCount);
        Assert.Equal("https://example.com", prompt.Origin);
    }

    [Theory]
    [InlineData(SecurePaymentConfirmationChoice.Decline, "{}", "AbortError")]
    [InlineData(SecurePaymentConfirmationChoice.AuthenticateAnotherWay, "{}", "NotAllowedError")]
    [InlineData(SecurePaymentConfirmationChoice.OptOut, "{ showOptOut: true }", "OptOutError")]
    [InlineData(SecurePaymentConfirmationChoice.OptOut, "{}", "AbortError")]
    public async Task SecurePaymentConfirmation_Show_TheChoiceOfTheUser(SecurePaymentConfirmationChoice choice, string extra, string expected)
    {
        var options = new BrowsingContextOptions
        {
            WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() },
            UserAgentUI = new TransactionDialog(choice),
        };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        await RunAsync(document, "enroll().then(c => window.credential = c)");

        Activate(document);
        Assert.Equal(expected, await RunAsync(document, $"go(spc([credential.rawId], {extra}).show())"));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_PaymentPolicy_OnlyAllowsThePaymentCredentials()
    {
        var options = new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() } };
        var document = Load("<iframe allow=\"publickey-credentials-create 'none'\" srcdoc='<p>'></iframe>", options);
        var frame = document.BrowsingContext!.Children[0].Document;
        Run(frame, SecurePaymentConfirmationScript);

        Assert.Equal("public-key", await RunAsync(frame, "go(enroll().then(c => c.type))"));
        Assert.Equal("NotAllowedError", await RunAsync(frame, """
            go(navigator.credentials.create({ publicKey: {
              rp: { name: 'Bank' },
              user: { id: new Uint8Array([2]), name: 'jane', displayName: 'Jane' },
              challenge: new Uint8Array([1]),
              pubKeyCredParams: [{ type: 'public-key', alg: -7 }],
            } }).then(c => c.type))
            """));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Show_AppliesTheDetailsPromise()
    {
        // The transaction is signed with the total of the promise given to show(), and a rejected promise aborts the request
        var transactionDialog = new TransactionDialog(SecurePaymentConfirmationChoice.Accept);
        var options = new BrowsingContextOptions
        {
            WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() },
            UserAgentUI = transactionDialog,
        };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        await RunAsync(document, "enroll().then(c => window.credential = c)");

        Activate(document);
        Assert.Equal("USD|2.50", await RunAsync(document, """
            spc([credential.rawId]).show(Promise.resolve({ total: { label: 'Total', amount: { currency: 'usd', value: '2.50' } } }))
              .then(response => response.complete('success').then(() => document.title = [clientData(response.details).payment.total.currency, clientData(response.details).payment.total.value].join('|')), e => document.title = e.name);
            """));
        Assert.Equal("2.50", transactionDialog.LastPrompt!.Total.Value);

        Activate(document);
        Assert.Equal("AbortError", await RunAsync(document, "go(spc([credential.rawId]).show(Promise.reject(new Error('no'))))"));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Show_DetailsTaskCompletedLater()
    {
        // The event loop is not idle while the details of show() are awaited: RunUntilIdleAsync() returns once the payment is done
        var transactionDialog = new TransactionDialog(SecurePaymentConfirmationChoice.Accept);
        var options = new BrowsingContextOptions
        {
            WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() },
            UserAgentUI = transactionDialog,
        };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        await RunAsync(document, "enroll().then(c => window.credential = c)");

        var window = document.DefaultView!;
        var data = ((Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngine)_engine).Evaluate(window, "data([credential.rawId])");
        var request = new PaymentRequest(
            window,
            [new PaymentMethodData { SupportedMethods = "secure-payment-confirmation", Data = data.AsObject() }],
            new PaymentDetailsInit { Total = new PaymentItem { Label = "Total", Amount = new PaymentCurrencyAmount { Currency = "USD", Value = "1.00" } } });
        Activate(document);
        var details = new TaskCompletionSource<PaymentDetailsUpdate>(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = request.Show(details.Task);
        _ = Task.Run(async () =>
        {
            await Task.Delay(100);
            details.SetResult(new PaymentDetailsUpdate { Total = new PaymentItem { Label = "Total", Amount = new PaymentCurrencyAmount { Currency = "USD", Value = "2.50" } } });
        });

        await RunAsync(document);
        Assert.True(response.IsCompletedSuccessfully);
        Assert.Equal("secure-payment-confirmation", (await response).MethodName);
        Assert.Equal("2.50", transactionDialog.LastPrompt!.Total.Value);
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Availability_DetachedDocument_Settles()
    {
        // The functions of a removed iframe settle their promises, and the event loop becomes idle
        var options = new BrowsingContextOptions
        {
            WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() },
            UserAgentUI = new TransactionDialog(SecurePaymentConfirmationChoice.Accept),
        };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", options);
        Run(document, """
            window.availability = frame.contentWindow.PaymentRequest.securePaymentConfirmationAvailability;
            window.credentials = frame.contentWindow.navigator.credentials;
            frame.remove();
            """);

        Assert.Equal("unavailable-unknown-reason|InvalidStateError", await RunAsync(document, """
            Promise.all([availability(), credentials.get({ password: true }).then(() => 'resolved', e => e.name)]).then(r => document.title = r.join('|'));
            """));
        Assert.False(_contexts.EventLoop.HasPendingOperations);
    }

    [Fact]
    public void UserAgentUI_Show_DetachedDocument_IsDismissedAtOnce()
    {
        // A prompt of a document that is no longer fully active is dismissed without calling the backend nor keeping the event loop busy
        var backend = new PendingCredentialChooser();
        var document = Load("<script>window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { UserAgentUI = backend });
        var frameWindow = ((HtmlIFrameElement)document.QuerySelector("iframe")!).ContentWindow!;
        Run(document, "frame.remove()");

        var answer = "pending";
        UserAgentUI.Show(frameWindow, (b, token) => new ValueTask<string>(b.ChooseCredentialAsync(null!, token).AsTask().ContinueWith(_ => "answered", TaskScheduler.Default)), dismissed: "dismissed", value => answer = value);
        Assert.Equal("dismissed", answer);
        Assert.False(backend.CancellationToken.CanBeCanceled);
        Assert.False(_contexts.EventLoop.HasPendingOperations);
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Retry_IsNotSupported()
    {
        // The transaction dialog cannot be shown again: retry() is rejected without changing the state of the request, so the
        // response can still be completed
        var options = new BrowsingContextOptions
        {
            WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() },
            UserAgentUI = new TransactionDialog(SecurePaymentConfirmationChoice.Accept),
        };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        await RunAsync(document, "enroll().then(c => window.credential = c)");

        Activate(document);
        Assert.Equal("NotSupportedError|completed", await RunAsync(document, """
            spc([credential.rawId]).show().then(async response => {
              const retry = await response.retry({ error: 'again' }).then(() => 'retried', e => e.name);
              const complete = await response.complete('success').then(() => 'completed', e => e.name);
              document.title = retry + '|' + complete;
            }, e => document.title = e.name);
            """));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Show_UnknownCredential_IsNotAllowed()
    {
        var transactionDialog = new TransactionDialog(SecurePaymentConfirmationChoice.Accept);
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() }, UserAgentUI = transactionDialog });

        Assert.Equal("true", await RunAsync(document, "go(spc([new Uint8Array([1, 2])]).canMakePayment())"));
        Activate(document);
        Assert.Equal("NotAllowedError", await RunAsync(document, "go(spc([new Uint8Array([1, 2])]).show())"));
        Assert.Equal(0, transactionDialog.LastPrompt!.CredentialCount);

        // Without the backend, the user agent does not support Secure Payment Confirmation
        var other = Load("<script>" + SecurePaymentConfirmationScript + "</script>");
        Activate(other);
        Assert.Equal("NotSupportedError", await RunAsync(other, "go(spc([new Uint8Array([1, 2])]).show())"));
    }

    [Fact]
    public void SecurePaymentConfirmation_Constructor_ValidatesTheData()
    {
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>");

        Assert.Equal("ok", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])]) }])"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])]) }, { supportedMethods: 'basic-card' }])"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([]) }])"));
        Assert.Equal("RangeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array()]) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { challenge: null }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { rpId: 'not a domain' }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { payeeOrigin: undefined }) }])"));
        Assert.Equal("ok", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { payeeOrigin: undefined, payeeName: 'Merchant' }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { payeeOrigin: 'http://merchant.example' }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { paymentEntitiesLogos: [{ url: 'https://logo.example/a.png', label: '' }] }) }])"));

        // Only the relying party can give extensions
        Assert.Equal("ok", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { extensions: { credProps: true } }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { rpId: 'bank.example', extensions: { credProps: true } }) }])"));

        // The locales must match the language of the transaction dialog
        Assert.Equal("ok", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { locale: ['fr', 'en'] }) }])"));
        Assert.Equal("NotSupportedError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { locale: ['fr'] }) }])"));
        Assert.Equal("TypeError", Run(document, "document.title = construct([{ supportedMethods: 'secure-payment-confirmation', data: data([new Uint8Array([1])], { locale: ['-'] }) }])"));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_PaymentExtension()
    {
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() } });

        // A credential for the payments is a discoverable credential of a platform authenticator that verifies the user
        Assert.Equal("TypeError", await RunAsync(document, "go(enroll({ authenticatorAttachment: 'cross-platform' }))"));
        Assert.Equal("TypeError", await RunAsync(document, "go(enroll({ userVerification: 'preferred' }))"));
        Assert.Equal("[object PublicKeyCredential]", await RunAsync(document, "go(enroll({ residentKey: 'preferred' }).then(c => window.credential = c))"));

        // An authentication with the extension is only possible from the payment handler of Secure Payment Confirmation
        Assert.Equal("NotAllowedError", await RunAsync(document, """
            go(navigator.credentials.get({ publicKey: { challenge: new Uint8Array([1]), allowCredentials: [{ type: 'public-key', id: credential.rawId }], extensions: { payment: { isPayment: true } } } }));
            """));
    }

    [Fact]
    public async Task SecurePaymentConfirmation_Availability()
    {
        var options = new BrowsingContextOptions { WebAuthentication = new WebAuthenticationOptions { Authenticators = CreatePlatformAuthenticator() }, UserAgentUI = new TransactionDialog(SecurePaymentConfirmationChoice.Decline) };
        var document = Load("<script>" + SecurePaymentConfirmationScript + "</script>", options);
        Assert.Equal("available", await RunAsync(document, "go(PaymentRequest.securePaymentConfirmationAvailability())"));
        Assert.Equal("{\"browserBoundKeyHardware\":false}", await RunAsync(document, "go(PaymentRequest.getSecurePaymentConfirmationCapabilities().then(JSON.stringify))"));

        var withoutAuthenticator = Load("<script>" + SecurePaymentConfirmationScript + "</script>", new BrowsingContextOptions { UserAgentUI = new TransactionDialog(SecurePaymentConfirmationChoice.Decline) });
        Assert.Equal("unavailable-no-user-verifying-platform-authenticator", await RunAsync(withoutAuthenticator, "go(PaymentRequest.securePaymentConfirmationAvailability())"));

        var withoutBackend = Load("<script>" + SecurePaymentConfirmationScript + "</script>");
        Assert.Equal("unavailable-feature-not-enabled", await RunAsync(withoutBackend, "go(PaymentRequest.securePaymentConfirmationAvailability())"));
    }

    private sealed class PendingPaymentSheet : UserAgentUIBackend
    {
        public CancellationToken CancellationToken { get; private set; }

        public override ValueTask<bool> HasPaymentHandlerAsync(PaymentHandlerQuery query, CancellationToken cancellationToken) => ValueTask.FromResult(true);

        public override ValueTask<PaymentSheetResponse?> ShowPaymentSheetAsync(PaymentSheetPrompt prompt, CancellationToken cancellationToken)
        {
            CancellationToken = cancellationToken;
            return new(new TaskCompletionSource<PaymentSheetResponse?>().Task);
        }
    }

    /// <summary>A payment sheet whose user chooses a shipping address, then the last shipping option offered by the page.</summary>
    private sealed class ShippingPaymentSheet : UserAgentUIBackend
    {
        public List<string> ShippingOptions { get; } = [];

        public override ValueTask<bool> HasPaymentHandlerAsync(PaymentHandlerQuery query, CancellationToken cancellationToken) => ValueTask.FromResult(true);

        public override async ValueTask<PaymentSheetResponse?> ShowPaymentSheetAsync(PaymentSheetPrompt prompt, CancellationToken cancellationToken)
        {
            var details = await prompt.ChangeShippingAddressAsync(new ContactAddress { Country = "FR", City = "Paris", Recipient = "John", AddressLine = ["1 rue de Rivoli"] }, cancellationToken);
            ShippingOptions.AddRange(details.ShippingOptions.Select(option => option.Id));
            await prompt.ChangeShippingOptionAsync(details.ShippingOptions[^1].Id, cancellationToken);
            return new PaymentSheetResponse { MethodName = prompt.Methods[0].Identifier };
        }
    }

    // Federated Credential Management (FedCM) and the Login Status API

    private const string FedCmScript = """
        window.go = p => p.then(c => document.title = [c.type, typeof c.token === 'string' ? c.token : JSON.stringify(c.token), c.isAutoSelected, c.configURL].join('|'), e => document.title = e.name + (e.name === 'IdentityCredentialError' ? '|' + e.error + '|' + e.url : ''));
        window.options = (mediation, extra) => ({ identity: { providers: [Object.assign({ configURL: 'https://idp.example/fedcm.json', clientId: 'rp', nonce: 'n' }, extra)] }, mediation: mediation ?? 'optional' });
        """;

    [Fact]
    public void IdentityCredential_WithoutBackend_IsRejected()
    {
        var loader = new IdentityProviderLoader();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader });

        // The accounts are fetched, but the account chooser is dismissed
        Assert.Equal("NetworkError", Run(document, "go(navigator.credentials.get(options()))"));
        Assert.Contains(loader.Requests, request => request.Url == "https://idp.example/accounts");
        Assert.DoesNotContain(loader.Requests, request => request.Url == "https://idp.example/token");
    }

    [Fact]
    public void IdentityCredential_ChooseAccount_FetchesTheToken()
    {
        #region WebPlatform_UserAgentUI_FedCm
        var options = new BrowsingContextOptions
        {
            // The dialogs of FedCM: the account chooser of the backend chooses the first account
            UserAgentUI = new FirstAccountChooser(),
        };
        #endregion

        var loader = new IdentityProviderLoader();
        var backend = (FirstAccountChooser)options.UserAgentUI;
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Assert.Equal("identity|token-for-1234|false|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options()))"));
        var prompt = Assert.IsType<IdentityAccountChooserPrompt>(backend.Prompts.Single());
        Assert.Equal(["1234", "5678"], prompt.Accounts.Select(account => account.Id));
        Assert.Equal("John Doe", prompt.Accounts[0].Name);
        Assert.Equal("https://idp.example/fedcm.json", prompt.Accounts[0].ConfigUrl);
        Assert.False(prompt.Accounts[0].IsConnected);
        Assert.Equal("https://rp.example/privacy", prompt.Accounts[0].PrivacyPolicyUrl);
        Assert.Equal(IdentityCredentialRequestOptionsContext.Signin, prompt.RequestContext);

        // The well-known file and the config file are fetched without cookies, the token with the origin of the site
        var wellKnown = loader.Requests.Single(request => request.Url == "https://idp.example/.well-known/web-identity");
        Assert.DoesNotContain(wellKnown.Headers, header => header.Key is "Origin" or "Cookie" or "Referer");
        var token = loader.Requests.Single(request => request.Url == "https://idp.example/token");
        Assert.Equal("POST", token.Method);
        Assert.Equal("https://example.com", token.Origin);
        Assert.Equal("client_id=rp&nonce=n&account_id=1234&disclosure_text_shown=true&is_auto_selected=false&fields=name%2Cemail%2Cpicture&disclosure_shown_for=name%2Cemail%2Cpicture", Encoding.UTF8.GetString(token.Body!.Value.Span));
        Assert.Contains(token.Headers, header => header.Key == "Sec-Fetch-Dest" && header.Value == "webidentity");
    }

    [Fact]
    public void IdentityCredential_ReturningAccount_IsAutoReauthenticated()
    {
        var loader = new IdentityProviderLoader();
        var backend = new FirstAccountChooser();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Assert.Equal("identity|token-for-1234|false|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options('required')))"));

        // The account is connected to the site: an optional or silent request selects it without the account chooser
        Assert.Equal("identity|token-for-1234|true|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options('silent')))"));
        Assert.IsType<IdentityAutoReauthenticationPrompt>(backend.Prompts[^1]);
        Assert.Single(backend.Prompts, prompt => prompt is IdentityAccountChooserPrompt);

        // preventSilentAccess() requires the user mediation again
        Assert.Equal("NetworkError", Run(document, "navigator.credentials.preventSilentAccess().then(() => go(navigator.credentials.get(options('silent'))))"));

        // The account is disconnected: the silent request fails
        Assert.Equal("identity|token-for-1234|false|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options()))"));
        Assert.Equal("disconnected", Run(document, "IdentityCredential.disconnect({ configURL: 'https://idp.example/fedcm.json', clientId: 'rp', accountHint: '1234' }).then(() => document.title = 'disconnected', e => document.title = e.name)"));
        Assert.Equal("NetworkError", Run(document, "go(navigator.credentials.get(options('silent')))"));
        Assert.Equal("NetworkError", Run(document, "IdentityCredential.disconnect({ configURL: 'https://idp.example/fedcm.json', clientId: 'rp', accountHint: '1234' }).then(() => document.title = 'disconnected', e => document.title = e.name)"));
    }

    [Fact]
    public void IdentityCredential_OpaqueEmbedders_DoNotShareTheConnectedAccounts()
    {
        var loader = new IdentityProviderLoader();
        loader.Pages["file:///top.html"] = new DocumentResource("<iframe allow='identity-credentials-get' src='https://example.com/rp.html'></iframe>") { Headers = [new("Content-Type", "text/html")] };
        loader.Pages["https://example.com/rp.html"] = new DocumentResource("<script>" + FedCmScript + "</script>") { Headers = [new("Content-Type", "text/html")] };
        var document = Load("<p>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = new FirstAccountChooser() });
        var context = document.BrowsingContext!;
        Document LoadFrame()
        {
            context.Navigate("file:///top.html");
            context.EventLoop.RunUntilIdle();
            Assert.Equal("null", context.Document.DefaultView!.Origin);
            return context.Children[0].Document;
        }

        var frame = LoadFrame();
        Assert.Equal("identity|token-for-1234|false|https://idp.example/fedcm.json", Run(frame, "go(navigator.credentials.get(options('required')))"));
        Assert.Equal("identity|token-for-1234|true|https://idp.example/fedcm.json", Run(frame, "go(navigator.credentials.get(options('silent')))"));

        // Another opaque top-level origin is not the embedder of the connection
        frame = LoadFrame();
        Assert.Equal("NetworkError", Run(frame, "go(navigator.credentials.get(options('silent')))"));
    }

    [Fact]
    public void IdentityCredential_TokenError_IsShownAndRejected()
    {
        var loader = new IdentityProviderLoader { TokenResponse = """{ "error": { "error": "access_denied", "url": "/error" } }""" };
        var backend = new FirstAccountChooser();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Assert.Equal("IdentityCredentialError|access_denied|https://idp.example/error", Run(document, "go(navigator.credentials.get(options()))"));
        var error = Assert.IsType<IdentityCredentialErrorPrompt>(backend.Prompts[^1]);
        Assert.Equal("access_denied", error.Error.Error);
        Assert.Equal("invalid_request|", Run(document, "document.title = (e => [e.error, e.url].join('|'))(new IdentityCredentialError('message', { error: 'invalid_request' }))"));
    }

    [Fact]
    public void IdentityCredential_ContinueOn_ResolvesTheTokenOfTheContinuationPage()
    {
        var loader = new IdentityProviderLoader { TokenResponse = """{ "continue_on": "/continue" }""" };
        var backend = new FirstAccountChooser();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Assert.Equal("identity|{\"value\":42}|false|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options()))"));
        Assert.Equal("NotAllowedError", Run(document, "IdentityProvider.resolve('token').then(() => document.title = 'resolved', e => document.title = e.name)"));
    }

    [Fact]
    public void IdentityCredential_ContinueOn_ThirdPartyFrameCannotResolve()
    {
        // The iframe of another origin in the continuation page cannot complete the sign-in with its own token and account
        var loader = new IdentityProviderLoader
        {
            TokenResponse = """{ "continue_on": "/continue" }""",
            ContinuationPage = """
                <iframe src="https://third-party.example/frame"></iframe>
                <script>onmessage = e => IdentityProvider.resolve({ frame: e.data });</script>
                """,
        };
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = new FirstAccountChooser() });

        Assert.Equal("identity|{\"frame\":\"NotAllowedError\"}|false|https://idp.example/fedcm.json", Run(document, "go(navigator.credentials.get(options()))"));
    }

    [Fact]
    public void IdentityCredential_InvalidRequests_AreRejected()
    {
        var loader = new IdentityProviderLoader();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = new FirstAccountChooser() });

        Assert.Equal("TypeError", Run(document, "go(navigator.credentials.get({ identity: { providers: [] } }))"));
        Assert.Equal("InvalidStateError", Run(document, "go(navigator.credentials.get(options('optional', { clientId: '' })))"));
        Assert.Equal("NotSupportedError", Run(document, "go(navigator.credentials.get({ password: true, identity: options().identity }))"));
        Assert.Equal("NetworkError", Run(document, "go(navigator.credentials.get({ identity: { mode: 'active', providers: options().identity.providers } }))"));
    }

    [Fact]
    public void IdentityCredential_LoggedOutProvider_IsNotFetched()
    {
        var loader = new IdentityProviderLoader();
        var document = Load("<script>" + FedCmScript + "</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = new FirstAccountChooser() });

        // The login status of the origin of the document is set by navigator.login.setStatus()
        Assert.Equal("set", Run(document, "navigator.login.setStatus('logged-out').then(() => document.title = 'set')"));
        Assert.Equal("NetworkError", Run(document, "go(navigator.credentials.get({ identity: { providers: [{ configURL: location.origin + '/fedcm.json', clientId: 'rp' }] } }))"));
        Assert.DoesNotContain(loader.Requests, request => request.Url.StartsWith("https://example.com/", StringComparison.Ordinal));
    }

    [Fact]
    public void IdentityCredential_Abort_ClosesTheAccountChooser()
    {
        var loader = new IdentityProviderLoader();
        var backend = new PendingAccountChooser();
        var document = Load("<script>" + FedCmScript + "window.controller = new AbortController();</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Run(document, "go(navigator.credentials.get(Object.assign(options(), { signal: controller.signal })))");
        Assert.False(backend.CancellationToken.IsCancellationRequested);
        Assert.Equal("NotAllowedError", Run(document, "navigator.credentials.get(options()).catch(e => document.title = e.name)"));
        Assert.Equal("AbortError", Run(document, "controller.abort()"));
        Assert.True(backend.CancellationToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData("""{ "provider_urls": ["https://idp.example/fedcm.json"] }""", "https://idp.example/fedcm.json||")]
    [InlineData("""{ "accounts_endpoint": "/accounts", "login_url": "/login" }""", "|/accounts|/login")]
    [InlineData("""{ "provider_urls": ["https://a.example/1", "https://a.example/2"] }""", null)]
    [InlineData("""{ "provider_urls": "https://idp.example/fedcm.json" }""", null)]
    [InlineData("""null""", "||")]
    [InlineData("""[]""", null)]
    [InlineData("""{ "provider_urls": [1, true, null] """, null)]
    public void IdentityProviderResponses_ParseWellKnown(string json, string? expected)
    {
        var wellKnown = IdentityProviderResponses.ParseWellKnown(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, wellKnown is null ? null : string.Join(',', wellKnown.ProviderUrls ?? []) + "|" + wellKnown.AccountsEndpoint + "|" + wellKnown.LoginUrl);
    }

    [Theory]
    [InlineData("""{ "accounts_endpoint": "a", "id_assertion_endpoint": "t", "login_url": "l" }""", "a||t|l||False|")]
    [InlineData("""{ "accounts_endpoint": "a", "client_metadata_endpoint": "m", "id_assertion_endpoint": "t", "login_url": "l", "disconnect_endpoint": "d", "supports_use_other_account": true, "account_label": "x", "branding": { "name": "IdP", "icons": [{ "url": "i.png", "size": 32 }] } }""", "a|m|t|l|d|True|x")]
    [InlineData("""{ "accounts_endpoint": 12, "id_assertion_endpoint": 1.5, "login_url": false, "supports_use_other_account": "" }""", "12||1.5|false||False|")]
    [InlineData("""{ "accounts_endpoint": "a", "login_url": "l" }""", null)]
    [InlineData("""{ "accounts_endpoint": "a", "id_assertion_endpoint": "t", "login_url": "l", "branding": { "icons": [{ "size": 1 }] } }""", null)]
    [InlineData("""{ "accounts_endpoint": "a", "id_assertion_endpoint": "t", "login_url": "l", "branding": 1 }""", null)]
    public void IdentityProviderResponses_ParseConfig(string json, string? expected)
    {
        var config = IdentityProviderResponses.ParseConfig(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, config is null ? null : string.Join('|', config.AccountsEndpoint, config.ClientMetadataEndpoint, config.IdAssertionEndpoint, config.LoginUrl, config.DisconnectEndpoint, config.SupportsUseOtherAccount, config.AccountLabel));
    }

    [Theory]
    [InlineData("""{ "accounts": [{ "id": "1", "name": "John", "email": "j@idp.example", "given_name": "J", "picture": "p.png", "approved_clients": ["a", "b"], "login_hints": ["h"], "domain_hints": ["d"], "label_hints": ["l"] }] }""", "1:John:j@idp.example:J:p.png:a,b:h:d:l")]
    [InlineData("""{ "accounts": [{ "id": "1", "username": "u" }, { "id": 2, "tel": "+1" }] }""", "1::::::::;2::::::::")]
    [InlineData("""{ "accounts": [] }""", "")]
    [InlineData("""{ }""", "")]
    [InlineData("""{ "accounts": [{ "id": "1" }] }""", null)]
    [InlineData("""{ "accounts": [{ "name": "John" }] }""", null)]
    [InlineData("""{ "accounts": [{ "id": "1", "name": "John", "approved_clients": "a" }] }""", null)]
    [InlineData("""{ "accounts": [{ "id": "\uD800", "name": "\u00E9" }] }""", "\uFFFD:\u00E9:::::::")]
    public void IdentityProviderResponses_ParseAccounts(string json, string? expected)
    {
        var accounts = IdentityProviderResponses.ParseAccounts(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, accounts is null ? null : string.Join(';', accounts.Select(account => string.Join(':', account.Id, account.Name, account.Email, account.GivenName, account.Picture, string.Join(',', account.ApprovedClients ?? []), string.Join(',', account.LoginHints ?? []), string.Join(',', account.DomainHints ?? []), string.Join(',', account.LabelHints ?? [])))));
    }

    [Theory]
    [InlineData("""{ "privacy_policy_url": "p", "terms_of_service_url": "t", "client_is_third_party_to_top_frame_origin": true }""", "p|t|True")]
    [InlineData("""{ }""", "||False")]
    [InlineData("""{ "client_is_third_party_to_top_frame_origin": 0 }""", "||False")]
    [InlineData("""1""", null)]
    public void IdentityProviderResponses_ParseClientMetadata(string json, string? expected)
    {
        var metadata = IdentityProviderResponses.ParseClientMetadata(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, metadata is null ? null : string.Join('|', metadata.PrivacyPolicyUrl, metadata.TermsOfServiceUrl, metadata.ClientIsThirdPartyToTopFrameOrigin));
    }

    [Theory]
    [InlineData("""{ "token": "token" }""", "\"token\"||")]
    [InlineData("""{ "token": { "a": [1, null] } }""", "{ \"a\": [1, null] }||")]
    [InlineData("""{ "token": null }""", "null||")]
    [InlineData("""{ "continue_on": "/continue" }""", "|/continue|")]
    [InlineData("""{ "error": { "error": "access_denied", "url": "/error" } }""", "||access_denied,/error")]
    [InlineData("""{ "error": { "code": "access_denied" } }""", "||,")]
    [InlineData("""{ "error": "access_denied" }""", null)]
    [InlineData("""{ "token": "a" """, null)]
    public void IdentityProviderResponses_ParseAssertion(string json, string? expected)
    {
        var assertion = IdentityProviderResponses.ParseAssertion(Encoding.UTF8.GetBytes(json));
        Assert.Equal(expected, assertion is null ? null : assertion.TokenJson + "|" + assertion.ContinueOn + "|" + (assertion.Error is { } error ? error.Error + "," + error.Url : ""));
    }

    [Fact]
    public void IdentityCredential_DestroyedDocument_ReleasesThePendingRequest()
    {
        // The request of a removed iframe is aborted: its account chooser is closed, and the page can make a new request
        var loader = new IdentityProviderLoader();
        var backend = new PendingAccountChooser();
        var document = Load("<script>" + FedCmScript + "window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { DocumentLoader = loader, UserAgentUI = backend });

        Run(document, "frame.contentWindow.navigator.credentials.get(frame.contentWindow.Object.assign({}, options()))");
        var frameToken = backend.CancellationToken;
        Assert.True(frameToken.CanBeCanceled);
        Assert.False(frameToken.IsCancellationRequested);

        Run(document, "frame.remove()");
        Assert.True(frameToken.IsCancellationRequested);

        Run(document, "go(navigator.credentials.get(options()))");
        Assert.NotEqual(frameToken, backend.CancellationToken);
        Assert.False(backend.CancellationToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData("""{ "account_id": "1234" }""", "1234")]
    [InlineData("""{ "account_id": 1e21 }""", "1e+21")]
    [InlineData("""{ "account_id": [1, [2, 3]] }""", "1,2,3")]
    [InlineData("""{ }""", null)]
    [InlineData("\uFEFF{ \"account_id\": \"1\" }", "1")]
    public void IdentityProviderResponses_ParseDisconnect(string json, string? expected)
    {
        Assert.Equal(expected, IdentityProviderResponses.ParseDisconnect(Encoding.UTF8.GetBytes(json)));
    }

    /// <summary>An identity provider at https://idp.example (cross-site with the documents of the tests, https://example.com).</summary>
    private sealed class IdentityProviderLoader : DocumentLoader
    {
        public List<DocumentRequest> Requests { get; } = [];

        public string? TokenResponse { get; init; }

        public string? ContinuationPage { get; init; }

        public Dictionary<string, DocumentResource> Pages { get; } = new(StringComparer.Ordinal);

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            lock (Requests)
            {
                Requests.Add(request);
            }

            var path = request.Url.Split('?')[0];
            var resource = path switch
            {
                "https://idp.example/.well-known/web-identity" => Json("""{ "provider_urls": ["https://idp.example/fedcm.json"] }"""),
                "https://idp.example/fedcm.json" => Json("""{ "accounts_endpoint": "/accounts", "client_metadata_endpoint": "/metadata", "id_assertion_endpoint": "/token", "disconnect_endpoint": "/disconnect", "login_url": "/login" }"""),
                "https://idp.example/accounts" => Json("""{ "accounts": [{ "id": "1234", "name": "John Doe", "email": "john@idp.example" }, { "id": "5678", "name": "Jane Doe", "email": "jane@idp.example" }] }"""),
                "https://idp.example/metadata" => Json("""{ "privacy_policy_url": "https://rp.example/privacy" }"""),
                "https://idp.example/token" => Json(TokenResponse ?? "{ \"token\": \"token-for-" + GetField(request, "account_id") + "\" }", cors: true),
                "https://idp.example/disconnect" => Json("{ \"account_id\": \"" + GetField(request, "account_hint") + "\" }", cors: true),
                "https://idp.example/continue" => new DocumentResource(ContinuationPage ?? "<script>IdentityProvider.resolve({ value: 42 })</script>") { Headers = [new("Content-Type", "text/html")] },
                "https://third-party.example/frame" => new DocumentResource("<script>IdentityProvider.resolve('stolen', { accountId: '5678' }).then(() => parent.postMessage('resolved', '*'), e => parent.postMessage(e.name, '*'));</script>") { Headers = [new("Content-Type", "text/html")] },
                _ => Pages.GetValueOrDefault(path),
            };
            return ValueTask.FromResult(resource);

            static DocumentResource Json(string json, bool cors = false) => new(json)
            {
                Headers = cors
                    ? [new("Content-Type", "application/json"), new("Access-Control-Allow-Origin", "https://example.com"), new("Access-Control-Allow-Credentials", "true")]
                    : [new("Content-Type", "application/json")],
            };

            static string? GetField(DocumentRequest request, string name)
                => request.Body is { } body ? System.Web.HttpUtility.ParseQueryString(Encoding.UTF8.GetString(body.Span))[name] : null;
        }
    }

    private sealed class PendingAccountChooser : UserAgentUIBackend
    {
        public CancellationToken CancellationToken { get; private set; }

        public override ValueTask<IdentityAccountChoice?> ChooseIdentityAccountAsync(IdentityAccountChooserPrompt prompt, CancellationToken cancellationToken)
        {
            CancellationToken = cancellationToken;
            return new(new TaskCompletionSource<IdentityAccountChoice?>().Task);
        }
    }

    // Screen Orientation

    private const string OrientationScript = """
        window.log = [];
        screen.orientation.onchange = () => log.push('change ' + screen.orientation.type + ' ' + screen.orientation.angle);
        window.go = p => p.then(() => log.push('locked ' + screen.orientation.type), e => log.push(e.name));
        window.fullscreen = () => document.documentElement.requestFullscreen();
        window.done = () => document.title = log.join('|');
        """;

    /// <summary>The clock of the screen orientation tests: a lock completes once the screen has rotated, after a frame.</summary>
    private readonly FakeTimeProvider _clock = new();

    private Document LoadWithScreen(ScreenOrientationProvider screen)
        => Load("<script>" + OrientationScript + "</script>", new BrowsingContextOptions
        {
            ScreenOrientation = new ScreenOrientationOptions { Provider = screen },
            TimeProvider = _clock,
        });

    /// <summary>Runs the script, then lets the screen rotate.</summary>
    private string RunFrame(Document document, string? script = null)
    {
        Run(document, script);
        _clock.Advance(TimeSpan.FromMilliseconds(20));
        return Run(document);
    }

    [Fact]
    public void ScreenOrientation_WithoutProvider_IsADesktopScreenThatCannotBeLocked()
    {
        var document = Load("<script>" + OrientationScript + "</script>");

        Assert.Equal("landscape-primary,0", Run(document, "document.title = [screen.orientation.type, screen.orientation.angle].join()"));
        Assert.Equal("NotSupportedError", Run(document, "go(screen.orientation.lock('portrait')).then(done)"));
    }

    [Fact]
    public void ScreenOrientation_Lock_RotatesTheScreen()
    {
        #region WebPlatform_ScreenOrientation
        // The screen of a phone, held in portrait: lock() rotates it to the orientation of the lock
        var screen = new ScreenOrientationProvider(OrientationType.PortraitPrimary);
        var options = new BrowsingContextOptions
        {
            ScreenOrientation = new ScreenOrientationOptions { Provider = screen },
        };
        #endregion

        var document = Load("<script>" + OrientationScript + "</script>", new BrowsingContextOptions { ScreenOrientation = options.ScreenOrientation, TimeProvider = _clock });
        Assert.Equal("portrait-primary,0", Run(document, "document.title = [screen.orientation.type, screen.orientation.angle].join()"));

        Activate(document);
        Run(document, "fullscreen().then(() => go(screen.orientation.lock('landscape')))");
        Assert.Equal(OrientationLockType.Landscape, screen.ActiveLock);
        Assert.Equal("", Run(document, "done()"));

        RunFrame(document);
        Assert.Equal("change landscape-primary 90|locked landscape-primary", Run(document, "done()"));

        RunFrame(document, "screen.orientation.unlock()");
        Assert.Equal("change landscape-primary 90|locked landscape-primary|change portrait-primary 0", Run(document, "done()"));
        Assert.Null(screen.ActiveLock);
    }

    [Fact]
    public void ScreenOrientation_LockWithoutFullscreen_IsRejectedWithNotAllowedError()
    {
        var document = LoadWithScreen(new ScreenOrientationProvider());

        Assert.Equal("NotAllowedError", Run(document, "go(screen.orientation.lock('portrait')).then(done)"));
    }

    [Fact]
    public void ScreenOrientation_ExitFullscreen_UnlocksTheScreen()
    {
        var screen = new ScreenOrientationProvider();
        var document = LoadWithScreen(screen);
        Activate(document);
        RunFrame(document, "fullscreen().then(() => go(screen.orientation.lock('portrait-secondary')))");
        Assert.Equal(OrientationLockType.PortraitSecondary, screen.ActiveLock);

        RunFrame(document, "document.exitFullscreen()");

        Assert.Null(screen.ActiveLock);
        Assert.Equal("change portrait-secondary 270|locked portrait-secondary|change landscape-primary 0", Run(document, "done()"));
    }

    [Fact]
    public void ScreenOrientation_DeviceRotation_FiresTheChangeEvent()
    {
        var screen = new ScreenOrientationProvider();
        var document = LoadWithScreen(screen);

        screen.DeviceOrientation = OrientationType.LandscapeSecondary;
        Run(document);

        Assert.Equal("change landscape-secondary 180", Run(document, "done()"));
    }

    [Fact]
    public void ScreenOrientation_Override_EmulatesTheNaturalOrientationAndTheType()
    {
        var screen = new ScreenOrientationProvider();
        var document = LoadWithScreen(screen);

        screen.SetOrientationOverride(OrientationType.PortraitPrimary, OrientationType.LandscapeSecondary);
        Run(document);

        Assert.Equal(OrientationType.PortraitPrimary, screen.NaturalOrientation);
        Assert.Equal(270, screen.CurrentAngle);
        Assert.Equal("change landscape-secondary 270", Run(document, "done()"));

        screen.ClearOrientationOverride();
        Run(document);

        Assert.Equal(OrientationType.LandscapePrimary, screen.NaturalOrientation);
        Assert.Equal("change landscape-secondary 270|change landscape-primary 0", Run(document, "done()"));
    }

    [Fact]
    public void ScreenOrientation_SecondLock_AbortsThePendingOne()
    {
        var document = LoadWithScreen(new ScreenOrientationProvider());
        Activate(document);

        RunFrame(document, "fullscreen().then(() => { go(screen.orientation.lock('portrait')); go(screen.orientation.lock('landscape')); })");

        Assert.Equal("AbortError|locked landscape-primary", Run(document, "done()"));
    }

    [Fact]
    public void ScreenOrientation_RemovedIframe_AbortsTheLockRequest()
    {
        var document = LoadWithScreen(new ScreenOrientationProvider());
        Activate(document);

        RunFrame(document, """
            const frame = document.createElement('iframe');
            document.body.append(frame);
            const orientation = frame.contentWindow.screen.orientation;
            fullscreen().then(() => {
              const promise = orientation.lock('portrait');
              frame.remove();
              return promise;
            }).catch(e => { log.push(e.name); done(); });
            """);

        Assert.Equal("AbortError", Run(document, "done()"));
    }

    // VirtualKeyboard

    private const string VirtualKeyboardScript = """
        window.log = [];
        navigator.virtualKeyboard.ongeometrychange = e => {
          const r = navigator.virtualKeyboard.boundingRect;
          log.push([e.type, e.bubbles, r.x, r.y, r.width, r.height].join(' '));
        };
        window.done = () => document.title = log.join('|');
        """;

    [Fact]
    public void VirtualKeyboard_Show_CallsTheHost()
    {
        #region WebPlatform_VirtualKeyboard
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
        #endregion

        var document = Load("""<div contenteditable virtualkeyboardpolicy="manual">text</div><script>""" + VirtualKeyboardScript + "</script>", options);
        Activate(document);

        Run(document, "document.querySelector('div').focus(); navigator.virtualKeyboard.show()");
        Assert.Equal("geometrychange false 0 400 800 200", Run(document, "done()"));

        Run(document, "navigator.virtualKeyboard.hide()");
        Assert.Equal("geometrychange false 0 400 800 200|geometrychange false 0 0 0 0", Run(document, "done()"));
    }

    [Fact]
    public void VirtualKeyboard_Show_RequiresTheManualPolicy()
    {
        var shown = 0;
        var document = Load("""<div contenteditable>text</div><input><script>""" + VirtualKeyboardScript + "</script>", new BrowsingContextOptions
        {
            VirtualKeyboard = new VirtualKeyboardOptions { Show = _ => shown++ },
        });

        Run(document, "document.querySelector('div').focus(); navigator.virtualKeyboard.show()");
        Activate(document);
        Run(document, "navigator.virtualKeyboard.show()");
        Assert.Equal(0, shown);

        Run(document, "document.querySelector('div').virtualKeyboardPolicy = 'MANUAL'; navigator.virtualKeyboard.show()");
        Assert.Equal(1, shown);

        Run(document, "document.querySelector('div').setAttribute('inputmode', 'none'); navigator.virtualKeyboard.show()");
        Assert.Equal(1, shown);
    }

    [Fact]
    public void VirtualKeyboard_OverlaysContent_SetsTheKeyboardInsets()
    {
        var keyboard = new VirtualKeyboardProvider();
        var document = Load("""
            <style>div { margin-top: env(keyboard-inset-top, 1px); height: env(keyboard-inset-height, 1px); }</style>
            <div></div>
            <script>
            window.insets = () => { const style = getComputedStyle(document.querySelector('div')); document.title = style.marginTop + ' ' + style.height; };
            </script>
            """, new BrowsingContextOptions { VirtualKeyboard = new VirtualKeyboardOptions { Provider = keyboard } });

        keyboard.BoundingRect = new VirtualKeyboardRect(0, 300, 800, 300);
        Assert.Equal("0px 0px", Run(document, "insets()"));

        Assert.Equal("300px 300px", Run(document, "navigator.virtualKeyboard.overlaysContent = true; insets()"));
    }

    // Viewport segments

    [Fact]
    public void ViewportSegments_DisplayFeatures_SplitTheViewport()
    {
        #region WebPlatform_ViewportSegments
        // A foldable device: a vertical hinge of 20 pixels splits the viewport in two segments, side by side
        var displayFeatures = new DisplayFeaturesProvider();
        var options = new BrowsingContextOptions
        {
            ViewportSegments = new ViewportSegmentsOptions { Provider = displayFeatures },
        };
        displayFeatures.DisplayFeatures = [new DisplayFeature(DisplayFeatureOrientation.Vertical, Offset: 390, MaskLength: 20)];
        #endregion

        var document = Load("""
            <style>div { width: env(viewport-segment-width 1 0, 1px); margin-left: env(viewport-segment-left 1 0, 1px); }</style>
            <div></div>
            <iframe srcdoc="<p>"></iframe>
            <script>
            window.describe = () => {
              const style = getComputedStyle(document.querySelector('div'));
              document.title = [
                viewport.segments.map(s => [s.x, s.y, s.width, s.height].join(' ')).join(','),
                matchMedia('(horizontal-viewport-segments: 2) and (vertical-viewport-segments: 1)').matches,
                style.width, style.marginLeft,
                frames[0].viewport.segments,
              ].join('|');
            };
            </script>
            """, options);

        Assert.Equal("0 0 390 600,410 0 390 600|true|390px|410px|", Run(document, "describe()"));

        displayFeatures.DisplayFeatures = [];
        Assert.Equal("0 0 800 600|false|1px|1px|", Run(document, "describe()"));
    }

    // Keyboard Map

    private const string LayoutMapScript = "window.go = () => navigator.keyboard.getLayoutMap().then(map => document.title = [map.get('KeyQ'), map.get('KeyA'), map.get('Digit1'), map.size, map.has('IntlRo'), map instanceof KeyboardLayoutMap].join(), e => document.title = e.name);";

    [Fact]
    public void KeyboardMap_DefaultLayout_IsUsQwerty()
    {
        var document = Load("<script>" + LayoutMapScript + "</script>");

        Assert.Equal("q,a,1,47,false,true", Run(document, "go()"));
    }

    [Fact]
    public void KeyboardMap_ReadsTheProvider()
    {
        #region WebPlatform_KeyboardMap
        var keyboard = new KeyboardLayoutProvider
        {
            // The key produced by each key of the keyboard, by code: setting the layout fires the layoutchange event
            Layout = new Dictionary<string, string>(KeyboardLayoutProvider.UsQwerty) { ["KeyQ"] = "a", ["KeyA"] = "q", ["Digit1"] = "&" },
        };

        var options = new BrowsingContextOptions
        {
            KeyboardMap = new KeyboardMapOptions { Provider = keyboard },
        };
        #endregion

        var document = Load("<script>" + LayoutMapScript + "</script>", options);

        Assert.Equal("a,q,&,47,false,true", Run(document, "go()"));

        Run(document, "navigator.keyboard.onlayoutchange = () => go()");
        keyboard.Layout = KeyboardLayoutProvider.UsQwerty;
        Assert.Equal("q,a,1,47,false,true", Run(document));
    }

    [Fact]
    public void KeyboardMap_ProviderError_IsRejectedWithoutItsMessage()
    {
        var document = Load("<p>", new BrowsingContextOptions { KeyboardMap = new KeyboardMapOptions { Provider = new FailingKeyboardLayoutProvider() } });

        Assert.Equal("InvalidStateError|The keyboard layout is not available", Run(document, "navigator.keyboard.getLayoutMap().catch(e => document.title = e.name + '|' + e.message)"));
    }

    private sealed class FailingKeyboardLayoutProvider : KeyboardLayoutProvider
    {
        public override IReadOnlyDictionary<string, string> GetLayout() => throw new InvalidOperationException(@"C:\host\keyboard.dll is missing");
    }

    [Fact]
    public void KeyboardMap_ParallelCalls_ReturnTheSamePromise()
    {
        var document = Load("<script>const p = navigator.keyboard.getLayoutMap(); const same = p === navigator.keyboard.getLayoutMap(); p.then(() => document.title = same + ',' + (p === navigator.keyboard.getLayoutMap()));</script>");

        Assert.Equal("true,false", Run(document));
    }

    [Fact]
    public void KeyboardMap_DisallowedIframe_IsRejectedWithSecurityError()
    {
        var document = Load("""<iframe allow="keyboard-map 'none'" srcdoc="<p>"></iframe><script>""" + LayoutMapScript + "</script>");

        Assert.Equal("SecurityError", Run(document, "document.querySelector('iframe').contentWindow.navigator.keyboard.getLayoutMap().catch(e => document.title = e.name)"));
    }

    // Media Session

    [Fact]
    public void MediaSession_NotifiesTheHostAndRunsTheActions()
    {
        #region WebPlatform_MediaSession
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
        #endregion

        var document = Load("""
            <script>
              navigator.mediaSession.metadata = new MediaMetadata({ title: 'Song', artist: 'Band', artwork: [{ src: 'cover.png', sizes: '96x96' }] });
              navigator.mediaSession.playbackState = 'playing';
              navigator.mediaSession.setActionHandler('pause', details => document.title = details.action);
              navigator.mediaSession.setPositionState({ duration: 60, position: 10 });
            </script>
            """, options);

        Assert.Equal("Song - Band (Playing)", nowPlaying);
        Assert.Equal("https://example.com/cover.png", Assert.Single(session!.Metadata!.Artwork).Src);
        Assert.Equal([MediaSessionAction.Pause], session.SupportedActions);
        Assert.Equal(10, session.PositionState!.Position);
        Assert.Equal(1, session.PositionState.PlaybackRate);

        Run(document, "navigator.mediaSession.metadata.title = 'Other song'");
        Assert.Equal("Other song - Band (Playing)", nowPlaying);

        Assert.False(session.HandleAction(new MediaSessionActionDetails { Action = MediaSessionAction.Play }));
        Assert.True(session.HandleAction(new MediaSessionActionDetails { Action = MediaSessionAction.Pause }));
        Assert.Equal("pause", Run(document));
    }

    [Fact]
    public void MediaSession_SetPositionState_ValidatesTheState()
    {
        var document = Load("<script></script>");

        Assert.Equal("TypeError,TypeError,TypeError,TypeError,ok", Run(document, """
            const results = [];
            for (const state of [{ position: 1 }, { duration: -1 }, { duration: 10, position: 20 }, { duration: 10, playbackRate: 0 }, {}]) {
              try { navigator.mediaSession.setPositionState(state); results.push('ok'); } catch (e) { results.push(e.name); }
            }
            document.title = results.join();
            """));
    }

    [Fact]
    public void MediaSession_FetchesTheLargestImageOfTheArtwork()
    {
        const string Png = "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGMAAQAABQABDQottAAAAABJRU5ErkJggg==";
        var fetched = new List<string>();
        var options = new BrowsingContextOptions
        {
            MediaSession = new MediaSessionOptions
            {
                ArtworkFetched = (_, session, image, content) => fetched.Add($"{session.Metadata!.Title} {image.Sizes} {content.Length}"),
            },
        };

        var document = Load($$"""
            <script>
              window.png = '{{Png}}';
              const artwork = [{ src: png + '#1', sizes: '16x16' }, { src: png + '#2', sizes: '32x32 64X64' }, { src: png + '#3', sizes: '48x48' }, { src: png + '#4', sizes: 'invalid' }];
              navigator.mediaSession.metadata = new MediaMetadata({ title: 'replaced', artwork: [{ src: png }] });
              navigator.mediaSession.metadata = new MediaMetadata({ title: 'a', artwork });
            </script>
            """, options);
        Assert.Equal(["a 32x32 64X64 67"], fetched);

        // The image is not fetched again when the preferred one is the same, and an unsupported image is ignored
        Run(document, "navigator.mediaSession.metadata.title = 'b'");
        Run(document, "navigator.mediaSession.metadata.artwork = [{ src: 'data:text/plain,text' }]");
        Assert.Single(fetched);

        Run(document, "navigator.mediaSession.metadata.artwork = [{ src: png + '#5' }, { src: png + '#6', sizes: 'any' }]");
        Assert.Equal(["a 32x32 64X64 67", "b any 67"], fetched);
    }

    [Fact]
    public async Task MediaSession_IgnoresTheResponseOfAReplacedArtwork()
    {
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAACklEQVR4nGMAAQAABQABDQottAAAAABJRU5ErkJggg==");
        var loader = new PendingLoader();
        var fetched = new List<string>();
        var document = Load("<script></script>", new BrowsingContextOptions
        {
            DocumentLoader = loader,
            MediaSession = new MediaSessionOptions { ArtworkFetched = (_, _, image, content) => fetched.Add($"{image.Src} {content.Length}") },
        });

        // The artwork gets the URL of its first image again while the first request is pending
        foreach (var name in (string[])["a", "b", "a"])
        {
            Run(document, $"navigator.mediaSession.metadata = new MediaMetadata({{ artwork: [{{ src: 'https://example.com/{name}.png' }}] }})");
        }

        Assert.Equal(["https://example.com/a.png", "https://example.com/b.png", "https://example.com/a.png"], loader.Requests.Select(request => request.Url));
        loader.Requests[0].Response.SetResult(DocumentResource.Create((byte[])[.. png, 0], "image/png"));
        loader.Requests[1].Response.SetResult(DocumentResource.Create(png, "image/png"));
        loader.Requests[2].Response.SetResult(DocumentResource.Create(png, "image/png"));
        await _contexts.EventLoop.RunUntilIdleAsync(TestContext.Current.CancellationToken);

        Assert.Equal([$"https://example.com/a.png {png.Length}"], fetched);
    }

    private sealed class PendingLoader : DocumentLoader
    {
        public List<(string Url, TaskCompletionSource<DocumentResource?> Response)> Requests { get; } = [];

        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var response = new TaskCompletionSource<DocumentResource?>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add((request.Url, response));
            return new ValueTask<DocumentResource?>(response.Task);
        }
    }

    [Fact]
    public void MediaMetadata_Artwork_IsFrozen()
    {
        var document = Load("<script></script>");

        Assert.Equal("true,true,true,http://example.com/a", Run(document, """
            const metadata = new MediaMetadata({ artwork: [{ src: 'http://example.com/a' }] });
            document.title = [Object.isFrozen(metadata.artwork), Object.isFrozen(metadata.artwork[0]), metadata.artwork === metadata.artwork, metadata.artwork[0].src].join();
            """));
    }

    // Page Lifecycle

    [Fact]
    public void PageLifecycle_FreezeDefersTheTasks()
    {
        var document = Load("""
            <script>
              window.log = [];
              document.onfreeze = () => log.push('freeze');
              document.onresume = () => log.push('resume');
              window.onmessage = e => log.push(e.data);
              window.done = () => document.title = log.join();
            </script>
            """);

        #region WebPlatform_PageLifecycle
        // Freezes the tab: the freeze event is fired, then the tasks and the timers of the documents wait
        document.BrowsingContext!.IsFrozen = true;
        #endregion

        Run(document);
        Run(document, "postMessage('message', '*')");
        Assert.Equal("freeze", Run(document, "done()"));

        document.BrowsingContext.IsFrozen = false;
        Run(document);
        Assert.Equal("freeze,resume,message", Run(document, "done()"));
    }

    [Fact]
    public void ProtocolHandlers_RegisteredHandlerHandlesTheNavigation()
    {
        #region WebPlatform_ProtocolHandlers
        // The handlers registered by navigator.registerProtocolHandler() when the user accepts them
        var protocolHandlers = new ProtocolHandlerOptions
        {
            RequestRegistration = registration => registration.Scheme == "web+soup",
        };
        var options = new BrowsingContextOptions { ProtocolHandlers = protocolHandlers };
        #endregion

        var loader = new RecordingLoader();
        loader.Resources["https://example.com/soup?url=web%2Bsoup%3Achicken-kiwi"] = new DocumentResource("<title>soup</title>");
        var document = Load("", new BrowsingContextOptions { ProtocolHandlers = options.ProtocolHandlers, DocumentLoader = loader });

        Run(document, "navigator.registerProtocolHandler('web+soup', 'soup?url=%s'); navigator.registerProtocolHandler('web+other', 'other?url=%s')");
        Assert.Equal([KeyValuePair.Create("web+soup", "https://example.com/soup?url=%s")], protocolHandlers.Registry.Handlers);

        var browsingContext = document.BrowsingContext!;
        Run(document, "location.href = 'web+soup:chicken-kiwi'");
        Assert.Equal("https://example.com/soup?url=web%2Bsoup%3Achicken-kiwi", browsingContext.Document.Url);
        Assert.Equal("soup", browsingContext.Document.Title);

        Run(browsingContext.Document, "navigator.unregisterProtocolHandler('web+soup', 'soup?url=%s')");
        Assert.Empty(protocolHandlers.Registry.Handlers);
    }

    [Fact]
    public void ProtocolHandlers_NavigationToARegisteredSchemeAsksToLeaveThePageOnce()
    {
        var prompts = new List<UserPromptType>();
        var protocolHandlers = new ProtocolHandlerOptions { RequestRegistration = _ => true };
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/soup?url=web%2Bsoup%3Achicken"] = new DocumentResource("<title>soup</title>");
        var document = Load("<script>addEventListener('beforeunload', e => e.preventDefault());</script>", new BrowsingContextOptions
        {
            ProtocolHandlers = protocolHandlers,
            DocumentLoader = loader,
            UserPromptHandler = (_, prompt) =>
            {
                prompts.Add(prompt.Type);
                return UserPromptResult.Accept();
            },
        });

        Run(document, "navigator.registerProtocolHandler('web+soup', 'soup?url=%s')");
        Activate(document);
        var browsingContext = document.BrowsingContext!;
        Run(document, "location.href = 'web+soup:chicken'");

        Assert.Equal([UserPromptType.BeforeUnload], prompts);
        Assert.Equal("soup", browsingContext.Document.Title);
    }

    [Fact]
    public void ProtocolHandlers_AutomationModeAcceptsOrRejectsTheRegistrations()
    {
        var protocolHandlers = new ProtocolHandlerOptions();
        var document = Load("", new BrowsingContextOptions { ProtocolHandlers = protocolHandlers });

        Run(document, "navigator.registerProtocolHandler('web+none', 'none?url=%s')");
        document.ProtocolHandlerAutomationMode = ProtocolHandlerAutomationMode.AutoReject;
        Run(document, "navigator.registerProtocolHandler('web+rejected', 'rejected?url=%s')");
        document.ProtocolHandlerAutomationMode = ProtocolHandlerAutomationMode.AutoAccept;
        Run(document, "navigator.registerProtocolHandler('web+accepted', 'accepted?url=%s')");

        Assert.Equal([KeyValuePair.Create("web+accepted", "https://example.com/accepted?url=%s")], protocolHandlers.Registry.Handlers);
    }

    [Fact]
    public async Task PageLifecycle_Discard_ReloadsTheDocument()
    {
        var loader = new RecordingLoader();
        loader.Resources["https://example.com/"] = new DocumentResource("<script>document.title = document.wasDiscarded;</script>");
        var document = Load("<script>document.title = document.wasDiscarded;</script>", new BrowsingContextOptions { DocumentLoader = loader });
        Assert.Equal("false", document.Title);

        var browsingContext = document.BrowsingContext!;
        browsingContext.Discard();
        await RunAsync(document);

        Assert.NotSame(document, browsingContext.Document);
        Assert.Equal("true", browsingContext.Document.Title);
        Assert.True(browsingContext.Document.WasDiscarded);
    }

    [Fact]
    public void IsInputPending_WithoutHandler_ReturnsFalse()
    {
        var document = Load("<p>");

        Assert.Equal("false,false,true", Run(document, "document.title = [navigator.scheduling.isInputPending(), navigator.scheduling.isInputPending({ includeContinuous: true }), navigator.scheduling === navigator.scheduling].join()"));
    }

    [Fact]
    public void IsInputPending_CallsTheHost()
    {
        #region WebPlatform_PendingInput
        var pendingInput = new Queue<string>(["pointermove", "click"]);
        var options = new BrowsingContextOptions
        {
            PendingInput = new PendingInputOptions
            {
                // The input events that the host has not dispatched yet; the continuous events (e.g. pointermove) are
                // only considered when includeContinuous is true
                IsInputPending = (callbackContext, includeContinuous) => pendingInput.Any(type => includeContinuous || type is not ("pointermove" or "mousemove" or "wheel" or "touchmove")),
            },
        };
        #endregion

        var document = Load("<p>", options);

        Assert.Equal("true,true", Run(document, "document.title = [navigator.scheduling.isInputPending(), navigator.scheduling.isInputPending({ includeContinuous: true })].join()"));

        pendingInput.Dequeue();
        pendingInput.Dequeue();
        pendingInput.Enqueue("pointermove");
        Assert.Equal("false,true", Run(document, "document.title = [navigator.scheduling.isInputPending(), navigator.scheduling.isInputPending({ includeContinuous: true })].join()"));
    }

    [Fact]
    public void IsInputPending_NotFullyActive_ReturnsFalse()
    {
        var document = Load("<iframe srcdoc='<p>'></iframe>", new BrowsingContextOptions { PendingInput = new PendingInputOptions { IsInputPending = (_, _) => true } });

        Assert.Equal("true,false", Run(document, """
            const iframe = document.querySelector('iframe');
            const scheduling = iframe.contentWindow.navigator.scheduling;
            const before = scheduling.isInputPending();
            iframe.remove();
            document.title = [before, scheduling.isInputPending()].join();
            """));
    }

    // Sensors

    private const string SensorScript = """
        window.log = [];
        window.startSensor = sensor => {
          window.sensor = sensor;
          sensor.onactivate = () => log.push('activate');
          sensor.onerror = e => log.push(e.error.name);
          sensor.onreading = () => log.push(window.describe(sensor));
          sensor.start();
        };
        window.describe = s => [s.x, s.y, s.z].join(',');
        window.done = () => document.title = log.join('|');
        """;

    private static PermissionStore GrantedSensorPermissions()
    {
        var permissions = new PermissionStore();
        foreach (var name in (ReadOnlySpan<string>)["accelerometer", "gyroscope", "magnetometer", "ambient-light-sensor"])
        {
            permissions.SetState(name, PermissionState.Granted);
        }

        return permissions;
    }

    [Fact]
    public void Sensor_WithoutDevice_FiresNotReadableError()
    {
        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", new BrowsingContextOptions { Permissions = GrantedSensorPermissions() });

        Assert.Equal("NotReadableError", Run(document, "done()"));
        Assert.Equal("false", Run(document, "document.title = sensor.activated"));
    }

    [Fact]
    public void Sensor_WithoutPermission_FiresNotAllowedError()
    {
        var provider = new DeviceSensorProvider();
        provider.AddSensor(DeviceSensorType.Accelerometer);
        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider } });

        Assert.Equal("NotAllowedError", Run(document, "done()"));
    }

    [Fact]
    public void Accelerometer_ReadsTheSensorOfTheDevice()
    {
        #region WebPlatform_Sensors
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
        #endregion

        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", options);
        Run(document);

        accelerometer.Update(DeviceSensorReading.FromXyz(1.12345, 2.16, -9.81));
        Run(document);
        Assert.Equal("activate|1.1,2.2,-9.8", Run(document, "done()"));
        Assert.Equal("true,true", Run(document, "document.title = [sensor.hasReading, sensor.timestamp > 0].join()"));

        Assert.Equal("false,null,null", Run(document, "sensor.stop(); document.title = [sensor.hasReading, String(sensor.x), String(sensor.timestamp)].join()"));
    }

    [Fact]
    public void Sensor_RequestedSamplingFrequency_IsTheHighestFrequencyWithinTheBounds()
    {
        var provider = new DeviceSensorProvider();
        var gyroscope = provider.AddSensor(DeviceSensorType.Gyroscope, maximumSamplingFrequency: 30);
        var document = Load("<script>" + SensorScript + "</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = GrantedSensorPermissions() });

        Assert.Equal(0, gyroscope.RequestedSamplingFrequency);
        Run(document, "window.slow = new Gyroscope({ frequency: 10 }); slow.start()");
        Assert.Equal(10, gyroscope.RequestedSamplingFrequency);

        Run(document, "window.fast = new Gyroscope({ frequency: 500 }); fast.start()");
        Assert.Equal(30, gyroscope.RequestedSamplingFrequency);

        Run(document, "fast.stop()");
        Assert.Equal(10, gyroscope.RequestedSamplingFrequency);

        Run(document, "slow.stop()");
        Assert.Equal(0, gyroscope.RequestedSamplingFrequency);
    }

    [Fact]
    public void AmbientLightSensor_RoundsTheIlluminanceAndDiscardsTheSmallChanges()
    {
        var clock = new FakeTimeProvider();
        var provider = new DeviceSensorProvider();
        var light = provider.AddSensor(DeviceSensorType.AmbientLight);
        var document = Load("<script>" + SensorScript + "window.describe = s => s.illuminance; startSensor(new AmbientLightSensor());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = GrantedSensorPermissions(), TimeProvider = clock });
        Run(document);

        foreach (var illuminance in (ReadOnlySpan<double>)[127, 165, 24, 35, 49])
        {
            light.Update(DeviceSensorReading.FromIlluminance(illuminance));
            Run(document);

            // The readings are reported at most at the frequency of the sensor (5 Hz by default)
            clock.Advance(TimeSpan.FromSeconds(1));
            Run(document);
        }

        Assert.Equal("activate|150|0|50", Run(document, "done()"));
    }

    [Fact]
    public void Sensor_HiddenDocument_GetsTheReadingWhenItBecomesVisible()
    {
        var provider = new DeviceSensorProvider();
        var accelerometer = provider.AddSensor(DeviceSensorType.Accelerometer);
        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = GrantedSensorPermissions() });
        Run(document);

        document.BrowsingContext!.IsVisible = false;
        Run(document);
        accelerometer.Update(DeviceSensorReading.FromXyz(1, 2, 3));
        Assert.Equal("activate", Run(document, "done()"));

        document.BrowsingContext.IsVisible = true;
        Run(document);
        Assert.Equal("activate|1,2,3", Run(document, "done()"));
    }

    [Fact]
    public void Sensor_RevokedPermission_DeactivatesTheSensor()
    {
        var provider = new DeviceSensorProvider();
        var accelerometer = provider.AddSensor(DeviceSensorType.Accelerometer);
        var permissions = GrantedSensorPermissions();
        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = permissions });
        Run(document);

        permissions.SetState("gyroscope", PermissionState.Denied);
        Run(document);
        permissions.SetState("accelerometer", PermissionState.Denied);
        Run(document);
        accelerometer.Update(DeviceSensorReading.FromXyz(1, 2, 3));

        Assert.Equal("activate|NotAllowedError", Run(document, "done()"));
        Assert.Equal("false", Run(document, "document.title = sensor.activated"));
        Assert.Equal(0, accelerometer.RequestedSamplingFrequency);
    }

    [Fact]
    public void Sensor_WithoutSystemFocus_GetsNoReading()
    {
        var provider = new DeviceSensorProvider();
        var accelerometer = provider.AddSensor(DeviceSensorType.Accelerometer);
        var document = Load("<script>" + SensorScript + "startSensor(new Accelerometer());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = GrantedSensorPermissions() });
        Run(document);

        document.BrowsingContext!.HasSystemFocus = false;
        accelerometer.Update(DeviceSensorReading.FromXyz(1, 2, 3));
        Run(document);
        Assert.Equal("activate", Run(document, "done()"));

        document.BrowsingContext.HasSystemFocus = true;
        accelerometer.Update(DeviceSensorReading.FromXyz(4, 5, 6));
        Run(document);
        Assert.Equal("activate|4,5,6", Run(document, "done()"));
    }

    [Fact]
    public void Sensor_NotAllowedByPermissionsPolicy_ThrowsSecurityError()
    {
        var document = Load("""
            <iframe allow="gyroscope 'none'" srcdoc="<p>"></iframe>
            <script>
              window.onload = () => {
                try {
                  new (document.querySelector('iframe').contentWindow.Gyroscope)();
                  document.title = 'created';
                } catch (e) {
                  document.title = e.name;
                }
              };
            </script>
            """);

        Assert.Equal("SecurityError", Run(document));
    }

    [Fact]
    public void OrientationSensor_QuaternionAndRotationMatrix()
    {
        var provider = new DeviceSensorProvider();
        var orientation = provider.AddSensor(DeviceSensorType.RelativeOrientation);
        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 0, beta: -180, gamma: 0));
        var document = Load("<script>" + SensorScript + "window.describe = s => s.quaternion.map(Math.round).join(); startSensor(new RelativeOrientationSensor());</script>", new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = provider }, Permissions = GrantedSensorPermissions() });

        Assert.Equal("activate|-1,0,0,0", Run(document, "done()"));
        Assert.Equal("true,1,0,0,0,0,-1,0,0,0,0,-1,0,0,0,0,1", Run(document, """
            const matrix = new Float64Array(16);
            sensor.populateMatrix(matrix);
            document.title = [sensor.quaternion === sensor.quaternion, ...Array.from(matrix, Math.round)].join();
            """));
        Assert.Equal("TypeError", Run(document, "try { sensor.populateMatrix(new Float32Array(15)); } catch (e) { document.title = e.name; }"));
    }

    // Device orientation and motion events

    [Fact]
    public void DeviceOrientation_FiresTheEventsWithTheReadings()
    {
        #region WebPlatform_DeviceOrientation
        var sensors = new DeviceSensorProvider();

        // The deviceorientation event reads the relative orientation sensor, as Euler angles in degrees
        var orientation = sensors.AddSensor(DeviceSensorType.RelativeOrientation);
        #endregion

        var document = Load("""
            <script>
              window.log = [];
              window.ondeviceorientation = e => log.push([e.alpha, e.beta, e.gamma, e.absolute].join());
              window.done = () => document.title = log.join('|');
            </script>
            """, new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = sensors }, Permissions = GrantedSensorPermissions() });

        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 1.23, beta: 2.34, gamma: 3.46));
        Run(document);
        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 1.21, beta: 2.33, gamma: 3.46));
        Run(document);
        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 10, beta: 20, gamma: 30));
        Run(document);

        Assert.Equal("1.2,2.3,3.5,false|10,20,30,false", Run(document, "done()"));
    }

    [Fact]
    public void DeviceOrientation_FocusInCrossOriginFrame_FiresNoEvent()
    {
        var sensors = new DeviceSensorProvider();
        var orientation = sensors.AddSensor(DeviceSensorType.RelativeOrientation);
        var document = Load("""
            <iframe sandbox="allow-scripts" srcdoc="<input>"></iframe>
            <script>
              window.log = [];
              window.ondeviceorientation = e => log.push([e.alpha, e.beta, e.gamma].join());
              window.done = () => document.title = log.join('|');
            </script>
            """, new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = sensors }, Permissions = GrantedSensorPermissions() });

        Run(document, "document.querySelector('iframe').focus()");
        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 1, beta: 2, gamma: 3));
        Run(document);

        Run(document, "document.querySelector('iframe').blur()");
        orientation.Update(DeviceSensorReading.FromEulerAngles(alpha: 10, beta: 20, gamma: 30));
        Run(document);

        Assert.Equal("10,20,30", Run(document, "done()"));
    }

    [Fact]
    public void DeviceOrientation_WithoutSensor_FiresANullEvent()
    {
        var document = Load("<script>window.addEventListener('deviceorientation', e => document.title = [e.alpha, e.beta, e.gamma, e.absolute].join());</script>");

        Assert.Equal(",,,false", Run(document));
    }

    [Fact]
    public void DeviceMotion_FiresTheEventsWithTheReadings()
    {
        var clock = new FakeTimeProvider();
        var sensors = new DeviceSensorProvider();
        sensors.AddSensor(DeviceSensorType.Accelerometer).Update(DeviceSensorReading.FromXyz(1.23, 2, 3));
        sensors.AddSensor(DeviceSensorType.LinearAcceleration).Update(DeviceSensorReading.FromXyz(0, 0.5, 0));
        sensors.AddSensor(DeviceSensorType.Gyroscope).Update(DeviceSensorReading.FromXyz(Math.PI, 0, 0));
        var document = Load("""
            <script>
              window.addEventListener('devicemotion', e => document.title = [
                e.acceleration.x, e.acceleration.y, e.accelerationIncludingGravity.x, e.rotationRate.alpha, e.interval].join(), { once: true });
            </script>
            """, new BrowsingContextOptions { Sensors = new DeviceSensorsOptions { Provider = sensors }, Permissions = GrantedSensorPermissions(), TimeProvider = clock });

        clock.Advance(TimeSpan.FromMilliseconds(16));

        Assert.Equal("0,0.5,1.2,180,16", Run(document));
    }

    [Fact]
    public async Task DeviceMotionEvent_RequestPermission()
    {
        var document = Load("<script>window.go = p => p.then(state => document.title = state, e => document.title = e.name);</script>");
        Assert.Equal("NotAllowedError", await RunAsync(document, "go(DeviceMotionEvent.requestPermission())"));

        var granted = Load("<script>window.go = p => p.then(state => document.title = state, e => document.title = e.name);</script>", new BrowsingContextOptions { Permissions = GrantedSensorPermissions() });
        Assert.Equal("granted", await RunAsync(granted, "go(DeviceOrientationEvent.requestPermission(true))"));
    }

    [Theory]
    [InlineData("DeviceMotionEvent")]
    [InlineData("DeviceOrientationEvent")]
    public async Task DeviceEvents_RequestPermission_DocumentNotFullyActive(string type)
    {
        var document = Load("<script>window.frame = document.documentElement.appendChild(document.createElement('iframe'));</script>", new BrowsingContextOptions { Permissions = GrantedSensorPermissions() });
        Assert.Equal("InvalidStateError,true", await RunAsync(document, $$"""
            const { {{type}}: type, DOMException: exception } = frame.contentWindow;
            frame.remove();
            type.requestPermission().then(() => document.title = 'resolved', e => document.title = [e.name, e instanceof exception].join());
            """));
    }

    [Fact]
    public void CreateEvent_DeviceOrientationAndMotionEvents()
    {
        var document = Load("<script>document.title = [document.createEvent('DeviceOrientationEvent').alpha, document.createEvent('DeviceMotionEvent').interval].join();</script>");

        Assert.Equal(",0", Run(document));
    }

    [Fact]
    public void DisabledFeatures_HideTheApis()
    {
        var document = Load(
            "<script>document.title = ['share' in navigator, 'vibrate' in navigator, 'geolocation' in navigator, typeof Notification, 'setAppBadge' in navigator, 'getBattery' in navigator, typeof BatteryManager, 'wakeLock' in navigator, typeof WakeLockSentinel, 'keyboard' in navigator, typeof Keyboard, 'orientation' in screen, typeof ScreenOrientation, 'virtualKeyboard' in navigator, typeof VirtualKeyboard, 'scheduling' in navigator, typeof Scheduling, typeof Accelerometer, 'ondevicemotion' in window].join();</script>",
            new BrowsingContextOptions { Features = new WebPlatformFeatures { WebShareEnabled = false, VibrationEnabled = false, GeolocationEnabled = false, NotificationsEnabled = false, BadgingEnabled = false, BatteryStatusEnabled = false, WakeLockEnabled = false, KeyboardLockEnabled = false, KeyboardMapEnabled = false, ScreenOrientationEnabled = false, VirtualKeyboardEnabled = false, InputPendingEnabled = false, SensorsEnabled = false, DeviceOrientationEnabled = false } });

        Assert.Equal("false,false,false,undefined,false,false,undefined,false,undefined,false,undefined,false,undefined,false,undefined,false,undefined,undefined,false", Run(document));
    }

    // Media Capture and Streams

    #region WebPlatform_MediaCaptureBackend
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
    #endregion

    // A camera with a large mode and a fast mode, which records the settings of its last source
    private sealed class TwoModeCamera : MediaCaptureBackend
    {
        private static readonly MediaCaptureDevice Camera = new()
        {
            Id = "camera-1",
            Kind = MediaDeviceKind.VideoInput,
            Label = "Two-mode camera",
            DefaultSettings = new MediaTrackSettings { Width = 1920, Height = 1080, FrameRate = 30 },
            VideoModes = [new MediaCaptureVideoMode(1920, 1080, 30), new MediaCaptureVideoMode(1280, 720, 60)],
        };

        public MediaCaptureSource? LastSource { get; private set; }

        public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [Camera];

        public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => LastSource = new Source(request);

        private sealed class Source(MediaCaptureRequest request) : MediaCaptureSource(request)
        {
        }
    }

    // A microphone that plays a ramp on every channel: the value of a frame is its position, divided by 1000
    private sealed class RampMicrophone : MediaCaptureBackend
    {
        private static readonly MediaCaptureDevice Microphone = new()
        {
            Id = "microphone-1",
            Kind = MediaDeviceKind.AudioInput,
            Capabilities = new MediaTrackCapabilities { SampleRate = new ULongRange { Min = 48000, Max = 48000 }, ChannelCount = new ULongRange { Min = 1, Max = 2 } },
            DefaultSettings = new MediaTrackSettings { SampleRate = 48000, ChannelCount = 1 },
        };

        public MediaCaptureSource? LastSource { get; private set; }

        // The state of the device when it starts (e.g. the operating system already took it)
        public bool MutedOnStart { get; init; }

        public bool EndedOnStart { get; init; }

        public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [Microphone];

        public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => LastSource = new Source(request, MutedOnStart, EndedOnStart);

        private sealed class Source : MediaCaptureSource
        {
            public Source(MediaCaptureRequest request, bool muted, bool ended)
                : base(request)
            {
                if (muted)
                {
                    SetMuted(muted: true);
                }

                if (ended)
                {
                    End();
                }
            }

            public override void ReadAudio(long position, Span<float> destination)
            {
                var channels = (int)Settings.ChannelCount!.Value;
                for (var i = 0; i < destination.Length; i++)
                {
                    destination[i] = (position + (i / channels)) / 1000f;
                }
            }
        }
    }

    private MediaStream GetUserMedia(Document document, MediaStreamConstraints constraints)
    {
        var request = document.DefaultView!.Navigator.MediaDevices.GetUserMedia(constraints);
        _contexts.EventLoop.RunUntilIdle();
        return request.Result;
    }

    // Media Capabilities

    private const string MediaCapabilitiesScript = """
        window.video = (contentType, extra) => ({ contentType, width: 640, height: 480, bitrate: 1000000, framerate: 30, ...extra });
        window.describe = info => [info.supported, info.smooth, info.powerEfficient, info.keySystemAccess].join();
        window.decode = configs => Promise.all(configs.map(c => navigator.mediaCapabilities.decodingInfo(c).then(describe, e => e.name))).then(r => document.title = r.join('|'));
        window.encode = configs => Promise.all(configs.map(c => navigator.mediaCapabilities.encodingInfo(c).then(describe, e => e.name))).then(r => document.title = r.join('|'));
        """;

    [Fact]
    public async Task MediaCapabilities_WithoutBackends_NothingIsSupported()
    {
        var document = Load("<script>" + MediaCapabilitiesScript + "</script>");

        Assert.Equal("false,false,false,|false,false,false,", await RunAsync(document, """decode([{ type: 'file', video: video('video/webm; codecs="vp8"') }, { type: 'webrtc', audio: { contentType: 'audio/opus' } }])"""));
        Assert.Equal("false,false,false,|false,false,false,", await RunAsync(document, """encode([{ type: 'record', audio: { contentType: 'audio/webm; codecs="opus"' } }, { type: 'webrtc', video: video('video/VP8') }])"""));
    }

    [Fact]
    public async Task MediaCapabilities_InvalidConfigurations_AreRejected()
    {
        var document = Load("<script>" + MediaCapabilitiesScript + "</script>");

        // No track, an invalid frame rate, a content type that is not valid, of the other kind, with another parameter, a
        // container without codecs or with two codecs, a codec of the other kind, a trailing semicolon, HDR for webrtc
        Assert.Equal(string.Join('|', Enumerable.Repeat("TypeError", 12)), await RunAsync(document, """
            decode([
                { type: 'file' },
                { type: 'file', video: video('video/webm; codecs="vp8"', { framerate: 0 }) },
                { type: 'file', video: video('fgeoa') },
                { type: 'file', video: video('audio/webm; codecs="opus"') },
                { type: 'file', video: video('video/webm; codecs="vp8"; foo=bar') },
                { type: 'file', video: video('video/webm') },
                { type: 'file', video: video('video/webm; codecs="vp8, vp09.00.10.08"') },
                { type: 'file', video: video('application/ogg; codecs=vorbis') },
                { type: 'file', audio: { contentType: 'audio/mpeg;' } },
                { type: 'file', audio: { contentType: 'audio/mpeg; codecs=mp3' } },
                { type: 'webrtc', video: video('video/VP8', { colorGamut: 'srgb' }) },
                { type: 'webrtc', video: video('video/VP8'), keySystemConfiguration: { keySystem: 'org.w3.clearkey' } },
            ])
            """));

        // A scalability mode only applies to webrtc, the spatial scalability only to the decoding types
        Assert.Equal("TypeError|TypeError|TypeError", await RunAsync(document, """
            encode([
                { type: 'record', video: video('video/webm; codecs="vp8"', { scalabilityMode: 'L1T2' }) },
                { type: 'record', video: video('video/webm; codecs="vp8"', { spatialScalability: true }) },
                { type: 'webrtc', video: video('video/VP8', { colorGamut: 'srgb' }) },
            ])
            """));
    }

    [Fact]
    public async Task MediaCapabilities_DecodingInfo_AsksTheMediaBackend()
    {
        #region WebPlatform_MediaCapabilities
        var options = new BrowsingContextOptions
        {
            // Answers navigator.mediaCapabilities.decodingInfo() for the "file" and "media-source" types
            MediaBackend = new WebMMediaBackend(),

            // Answers the "webrtc" types, and the "record" type (what MediaRecorder records)
            MediaCodecs = new Vp8OpusCodecs(),
        };
        #endregion

        var document = Load("<script>" + MediaCapabilitiesScript + "</script>", options);

        // A media source needs a byte stream parser, which the backend does not create
        Assert.Equal("true,true,false,|false,false,false,|false,false,false,|true,true,false,|false,false,false,", await RunAsync(document, """
            decode([
                { type: 'file', video: video('video/webm; codecs="vp8"'), audio: { contentType: 'audio/webm; codecs="opus"' } },
                { type: 'file', video: video('video/webm; codecs="av01.0.04M.08"') },
                { type: 'media-source', video: video('video/webm; codecs="vp8"') },
                { type: 'file', audio: { contentType: 'audio/mpeg' } },
                { type: 'file', audio: { contentType: 'audio/flac' } },
            ])
            """));

        var task = document.DefaultView!.Navigator.MediaCapabilities.DecodingInfo(new MediaDecodingConfiguration
        {
            Type = MediaDecodingType.WebRtc,
            Video = new VideoConfiguration { ContentType = "video/VP8", Width = 1280, Height = 720, Bitrate = 2_000_000, Framerate = 30 },
        });
        _contexts.EventLoop.RunUntilIdle();
        var info = await task;

        Assert.True(info.Supported);
        Assert.True(info.Smooth);
        Assert.False(info.PowerEfficient);
        Assert.Null(info.KeySystemAccess);
    }

    [Fact]
    public async Task MediaCapabilities_WebRtcAndRecord_AskTheCodecs()
    {
        var document = Load("<script>" + MediaCapabilitiesScript + "</script>", new BrowsingContextOptions { MediaCodecs = new Vp8OpusCodecs() });

        // The RTP payload formats are converted to the codecs of WebCodecs; a container is not an RTP payload format
        Assert.Equal("true,true,false,|true,true,false,|false,false,false,|false,false,false,", await RunAsync(document, """
            decode([
                { type: 'webrtc', video: video('video/VP8'), audio: { contentType: 'audio/opus' } },
                { type: 'webrtc', audio: { contentType: 'audio/OPUS' } },
                { type: 'webrtc', video: video('video/VP9; profile-id=0') },
                { type: 'webrtc', audio: { contentType: 'audio/webm; codecs="opus"' } },
            ])
            """));

        // MediaRecorder records VP8 and Opus in WebM or Matroska; the scalability mode is checked by the codecs
        Assert.Equal("true,true,false,|true,true,false,|false,false,false,|false,false,false,|true,true,false,|false,false,false,", await RunAsync(document, """
            encode([
                { type: 'record', video: video('video/webm; codecs="vp8"'), audio: { contentType: 'audio/webm; codecs="opus"', channels: '2', samplerate: 48000 } },
                { type: 'record', video: video('video/x-matroska; codecs="vp8"') },
                { type: 'record', video: video('video/mp4; codecs="avc1.42001E"') },
                { type: 'record', audio: { contentType: 'audio/matroska; codecs="pcm"' } },
                { type: 'webrtc', video: video('video/VP8', { scalabilityMode: 'L1T1' }) },
                { type: 'webrtc', video: video('video/VP8', { scalabilityMode: 'L3T3' }) },
            ])
            """));
    }

    [Fact]
    public async Task MediaCapabilities_ColorSpace_MustMatchTheCodecString()
    {
        var document = Load("<script>" + MediaCapabilitiesScript + "</script>", new BrowsingContextOptions { MediaBackend = new WebMMediaBackend() });

        // vp09.00.10.08 is BT.709; the color primaries 09 and the transfer characteristics 16 are BT.2020 and PQ
        Assert.Equal("true,true,false,|false,false,false,|true,true,false,|false,false,false,", await RunAsync(document, """
            decode([
                { type: 'file', video: video('video/webm; codecs="vp09.00.10.08"', { colorGamut: 'srgb', transferFunction: 'srgb' }) },
                { type: 'file', video: video('video/webm; codecs="vp09.00.10.08"', { colorGamut: 'rec2020', transferFunction: 'pq' }) },
                { type: 'file', video: video('video/webm; codecs="vp09.00.10.08.00.09.16.09.00"', { colorGamut: 'rec2020', transferFunction: 'pq' }) },
                { type: 'file', video: video('video/webm; codecs="vp09.00.10.08.00.09.16.09.00"', { hdrMetadataType: 'smpteSt2086' }) },
            ])
            """));
    }

    [Fact]
    public async Task MediaCapabilities_KeySystem_IsCheckedByEncryptedMediaExtensions()
    {
        var document = Load("<script>" + MediaCapabilitiesScript + "</script>", new BrowsingContextOptions { MediaBackend = new WebMMediaBackend() });
        const string Script = """
            decode([
              { type: 'file', video: video('video/webm; codecs="vp8"'), keySystemConfiguration: { keySystem: 'org.w3.clearkey' } },
              { type: 'file', video: video('video/webm; codecs="vp8"'), keySystemConfiguration: { keySystem: 'com.example.unknown' } },
              { type: 'file', video: video('video/webm; codecs="vp8"'), keySystemConfiguration: { keySystem: 'org.w3.clearkey', audio: {} } },
            ])
            """;

        // Clear Key gives the access to the key system that requestMediaKeySystemAccess() gives; another key system is not supported
        Assert.Equal("true,true,false,[object MediaKeySystemAccess]|false,false,false,|TypeError", await RunAsync(document, Script));
        var insecure = Load("<script>" + MediaCapabilitiesScript + "</script>", new BrowsingContextOptions { MediaBackend = new WebMMediaBackend() }, url: "http://example.com/");
        Assert.Equal("SecurityError|SecurityError|TypeError", await RunAsync(insecure, Script));
    }

    #region WebPlatform_MediaCapabilitiesBackend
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
    #endregion

    // The codecs of the webrtc and record types: VP8 and Opus
    private sealed class Vp8OpusCodecs : MediaCodecBackend
    {
        public override bool IsConfigSupported(AudioDecoderConfig config) => config.Codec == "opus";

        public override bool IsConfigSupported(VideoDecoderConfig config) => config.Codec == "vp8";

        public override bool IsConfigSupported(AudioEncoderConfig config) => config.Codec == "opus" && config.NumberOfChannels <= 2;

        public override bool IsConfigSupported(VideoEncoderConfig config) => config.Codec == "vp8" && config.ScalabilityMode is null or "L1T1";
    }

    // The media elements play the streams once a media backend enables their processing model
    internal sealed class NoMediaBackend : MediaBackend
    {
        public override MediaTypeSupport CanPlayType(string mimeType, IReadOnlyList<string> codecs) => MediaTypeSupport.NotSupported;

        public override MediaPlayer? CreatePlayer(MediaResource resource) => null;
    }

    private const string GetUserMediaScript = "window.go = c => navigator.mediaDevices.getUserMedia(c).then(s => { window.stream = s; const t = s.getTracks()[0]; const st = t.getSettings(); document.title = [t.kind, t.label, st.width, st.height, st.resizeMode, st.deviceId.length].join(); }, e => document.title = e.name + ':' + (e.constraint ?? ''));";

    [Fact]
    public async Task GetUserMedia_StartsTheCameraOfTheBackend()
    {
        #region WebPlatform_MediaCapture
        var options = new BrowsingContextOptions
        {
            MediaCapture = new SolidColorCamera(),

            // Plays the role of the permission prompt: the user allows the camera
            RequestPermission = (callbackContext, name) => name == "camera" ? PermissionState.Granted : PermissionState.Denied,
        };
        #endregion

        var document = Load("<script>" + GetUserMediaScript + "</script>", options);

        Assert.Equal("video,Test camera,640,480,none,64", await RunAsync(document, "go({ video: true })"));
    }

    [Fact]
    public async Task GetUserMedia_ConstraintsSelectTheVideoMode()
    {
        var document = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });

        Assert.Equal("video,Test camera,1280,720,none,64", await RunAsync(document, "go({ video: { width: { min: 1000 } } })"));
        Assert.Equal("video,Test camera,320,240,crop-and-scale,64", await RunAsync(document, "go({ video: { width: 320 } })"));
        Assert.Equal("OverconstrainedError:width", await RunAsync(document, "go({ video: { width: { min: 4000 } } })"));
        Assert.Equal("OverconstrainedError:width", await RunAsync(document, "go({ video: { width: { exact: 639 }, resizeMode: { exact: 'none' } } })"));
    }

    [Fact]
    public async Task GetUserMedia_Errors()
    {
        var withoutBackend = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { Permissions = GrantedPermissions("camera") });
        Assert.Equal("NotFoundError:", await RunAsync(withoutBackend, "go({ video: true })"));

        var denied = new PermissionStore();
        denied.SetState("camera", PermissionState.Denied);
        var deniedDocument = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = denied });
        Assert.Equal("NotAllowedError:", await RunAsync(deniedDocument, "go({ video: true })"));

        var noRequest = Load("<script>navigator.mediaDevices.getUserMedia({}).catch(e => document.title = e.name);</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera() });
        Assert.Equal("TypeError", await RunAsync(noRequest));

        var insecure = Load("<script>document.title = 'mediaDevices' in navigator;</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera() }, url: "http://example.com/");
        Assert.Equal("false", Run(insecure));
    }

    [Fact]
    public async Task GetUserMedia_AfterScreenCapture_StillAsksForTheCameraAndMicrophonePermissions()
    {
        var requested = new List<string>();
        var permissions = GrantedPermissions("display-capture");
        var document = Load(
            "<script>window.list = () => navigator.mediaDevices.enumerateDevices().then(d => document.title = d.map(x => x.kind + ':' + x.label + ':' + x.deviceId.length).join(';'));</script>",
            new BrowsingContextOptions
            {
                MediaCapture = new ScreenAndDevices(),
                Permissions = permissions,
                RequestPermission = (_, name) =>
                {
                    requested.Add(name);
                    return PermissionState.Denied;
                },
            });

        Activate(document);
        Assert.Equal("video,audio", await RunAsync(document, "navigator.mediaDevices.getDisplayMedia({ video: true, audio: true }).then(s => document.title = s.getTracks().map(t => t.kind).join(), e => document.title = e.name);"));

        // The screen capture does not expose the labels and the identifiers of the cameras and the microphones
        Assert.Equal("audioinput::0;videoinput::0", await RunAsync(document, "list()"));

        Assert.Equal("NotAllowedError", await RunAsync(document, "navigator.mediaDevices.getUserMedia({ video: true }).then(() => document.title = 'started', e => document.title = e.name);"));
        Assert.Equal("NotAllowedError", await RunAsync(document, "navigator.mediaDevices.getUserMedia({ audio: true }).then(() => document.title = 'started', e => document.title = e.name);"));
        Assert.Equal(["camera", "microphone"], requested);
    }

    [Fact]
    public async Task GetUserMedia_PermissionRevoked_EndsTheTracksOfTheKind()
    {
        var permissions = new PermissionStore();
        permissions.SetState("camera", PermissionState.Granted);
        permissions.SetState("microphone", PermissionState.Granted);
        permissions.SetState("display-capture", PermissionState.Granted);
        var document = Load(
            """
            <script>
            window.log = [];
            window.watch = (name, t) => t.onended = () => log.push(name + ' ended');
            window.state = () => document.title = [camera.readyState, cameraClone.readyState, microphone.readyState, screen.readyState].join() + '|' + log.join();
            </script>
            """,
            new BrowsingContextOptions { MediaCapture = new ScreenAndDevices(), Permissions = permissions });

        Activate(document);
        Assert.Equal("ok", await RunAsync(document, """
            navigator.mediaDevices.getUserMedia({ video: true, audio: true }).then(s => {
                window.camera = s.getVideoTracks()[0];
                window.cameraClone = camera.clone();
                window.microphone = s.getAudioTracks()[0];
                watch('camera', camera);
                watch('clone', cameraClone);
                watch('microphone', microphone);
                return navigator.mediaDevices.getDisplayMedia({ video: true });
            }).then(s => {
                window.screen = s.getVideoTracks()[0];
                watch('screen', screen);
                document.title = 'ok';
            }, e => document.title = e.name);
            """));

        // Another origin, or a state that stays granted, does not end the tracks
        permissions.SetState("camera", "https://other.example", PermissionState.Denied);
        permissions.SetState("camera", "https://example.com", PermissionState.Granted);
        await RunAsync(document);
        Assert.Equal("live,live,live,live|", Run(document, "state()"));

        // The camera permission is revoked: the tracks of the camera end, not the microphone nor the screen
        permissions.SetState("camera", "https://example.com", PermissionState.Denied);
        await RunAsync(document);
        Assert.Equal("ended,ended,live,live|camera ended,clone ended", Run(document, "state()"));

        // Resetting the permission to "prompt" revokes it too
        permissions.SetState("microphone", PermissionState.Prompt);
        await RunAsync(document);
        Assert.Equal("ended,ended,ended,live|camera ended,clone ended,microphone ended", Run(document, "state()"));
    }

    // A camera, a microphone, and a screen with audio for getDisplayMedia()
    private sealed class ScreenAndDevices : MediaCaptureBackend
    {
        private static readonly MediaCaptureDevice Camera = new() { Id = "camera-1", Kind = MediaDeviceKind.VideoInput, Label = "Camera", DefaultSettings = new MediaTrackSettings { Width = 640, Height = 480 } };

        private static readonly MediaCaptureDevice Microphone = new() { Id = "microphone-1", Kind = MediaDeviceKind.AudioInput, Label = "Microphone" };

        private static readonly MediaCaptureDevice Screen = new()
        {
            Id = "screen-1",
            Kind = MediaDeviceKind.VideoInput,
            Label = "screen:0:0",
            Capabilities = new MediaTrackCapabilities { DisplaySurface = "monitor" },
            DefaultSettings = new MediaTrackSettings { DisplaySurface = "monitor", Width = 1920, Height = 1080 },
        };

        private static readonly MediaCaptureDevice ScreenAudio = new() { Id = "screen-audio-1", Kind = MediaDeviceKind.AudioInput, Label = "System audio" };

        public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [Microphone, Camera];

        public override DisplayCaptureSelection? SelectDisplaySurface(DisplayCaptureRequest request) => new(Screen, request.Audio ? ScreenAudio : null);

        public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => new Source(request);

        private sealed class Source(MediaCaptureRequest request) : MediaCaptureSource(request)
        {
        }
    }

    [Fact]
    public void SelectSettings_ManyAdvancedConstraintSetsStayBounded()
    {
        // Hundreds of advanced sets with distinct sizes, aspect ratios and frame rates: the candidates of the video modes
        // must not be the Cartesian product of all their values
        var advanced = Enumerable.Range(1, 400).Select(i => (MediaTrackConstraintSet)new MediaTrackConstraints
        {
            Width = new ConstrainULongRange { Min = (uint)i, Ideal = (uint)(i * 3) },
            Height = new ConstrainULongRange { Max = (uint)(2000 - i), Ideal = (uint)(i * 2) },
            AspectRatio = new ConstrainDoubleRange { Ideal = 1 + (i / 400d) },
            FrameRate = new ConstrainDoubleRange { Min = 1, Ideal = i % 60 },
        }).ToList();
        var model = MediaTrackSourceModel.Create(MediaTrackKinds.Video, new MediaTrackCapabilities(), new MediaTrackSettings { Width = 640, Height = 480, FrameRate = 30 }, [new MediaCaptureVideoMode(640, 480, 30), new MediaCaptureVideoMode(1280, 720, 60), new MediaCaptureVideoMode(1920, 1080, 30)]);

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = MediaTrackConstraintProcessing.SelectSettings(model, new MediaTrackConstraints { Width = new ConstrainULongRange { Min = 100 }, Advanced = advanced });

        Assert.True(result.Succeeded);
        Assert.True((double)result.Settings!["width"] >= 100);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(10), $"SelectSettings took {stopwatch.Elapsed}");
    }

    [Fact]
    public void SelectSettings_TheAdvancedConstraintSetsDoNotTakeTheCandidatesOfTheBasicOnes()
    {
        // The heights derived from the aspect ratios of the advanced sets must not fill the candidates before the height of the basic set
        var advanced = Enumerable.Range(0, 16).Select(i => (MediaTrackConstraintSet)new MediaTrackConstraints
        {
            AspectRatio = new ConstrainDoubleRange { Ideal = 1.10 + (i * 0.01) },
        }).ToList();
        var model = MediaTrackSourceModel.Create(MediaTrackKinds.Video, new MediaTrackCapabilities(), new MediaTrackSettings { Width = 1920, Height = 1080, FrameRate = 30 }, [new MediaCaptureVideoMode(1920, 1080, 30)]);

        var result = MediaTrackConstraintProcessing.SelectSettings(model, new MediaTrackConstraints
        {
            Width = new ConstrainULongRange { Exact = 640 },
            Height = new ConstrainULongRange { Exact = 400 },
            FrameRate = new ConstrainDoubleRange { Exact = 15 },
            Advanced = advanced,
        });

        Assert.True(result.Succeeded, result.FailedConstraint);
        Assert.Equal(640d, result.Settings!["width"]);
        Assert.Equal(400d, result.Settings["height"]);
        Assert.Equal(15d, result.Settings["frameRate"]);
    }

    [Fact]
    public void TrackStats_CountTheFramesOfEachState()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<p>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera"), TimeProvider = clock });
        var track = GetUserMedia(document, new MediaStreamConstraints { Video = true }).GetVideoTracks()[0];
        var stats = (MediaStreamTrackVideoStats)track.Stats!;

        // 1 s enabled, 1 s disabled, 1 s enabled at 30 frames per second, then the track stops: the stats are read once, after
        clock.Advance(TimeSpan.FromSeconds(1));
        track.Enabled = false;
        clock.Advance(TimeSpan.FromSeconds(1));
        track.Enabled = true;
        clock.Advance(TimeSpan.FromSeconds(1));
        track.Stop();
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.Equal(60ul, stats.TotalFrames);
        Assert.Equal(60ul, stats.DeliveredFrames);
        Assert.Equal(0ul, stats.DiscardedFrames);
    }

    [Fact]
    public void MediaStreamPlayer_StopsObservingTheRemovedTracks()
    {
        var document = Load("<p>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });
        var stream = GetUserMedia(document, new MediaStreamConstraints { Video = true });
        var track = stream.GetVideoTracks()[0];
        using var player = new MediaStreamPlayer(stream, TimeProvider.System, isVideoElement: true);
        Assert.True(track.HasStateChangedCallbacks);

        stream.RemoveTrack(track);
        Assert.False(track.HasStateChangedCallbacks);
    }

    [Fact]
    public void GetUserMedia_KeepsTheStateTheSourceHasWhenItStarts()
    {
        var muted = Load("<p>", new BrowsingContextOptions { MediaCapture = new RampMicrophone { MutedOnStart = true }, Permissions = GrantedPermissions("microphone") });
        var mutedTrack = GetUserMedia(muted, new MediaStreamConstraints { Audio = true }).GetAudioTracks()[0];
        Assert.True(mutedTrack.Muted);
        Assert.Equal(MediaStreamTrackState.Live, mutedTrack.ReadyState);

        var ended = Load("<p>", new BrowsingContextOptions { MediaCapture = new RampMicrophone { EndedOnStart = true }, Permissions = GrantedPermissions("microphone") });
        var endedTrack = GetUserMedia(ended, new MediaStreamConstraints { Audio = true }).GetAudioTracks()[0];
        Assert.Equal(MediaStreamTrackState.Ended, endedTrack.ReadyState);
    }

    [Fact]
    public void ApplyConstraints_OfACloneDoesNotChangeTheMediaOfTheOtherTracks()
    {
        var backend = new RampMicrophone();
        var document = Load("<p>", new BrowsingContextOptions { MediaCapture = backend, Permissions = GrantedPermissions("microphone") });
        var original = GetUserMedia(document, new MediaStreamConstraints { Audio = true }).GetAudioTracks()[0];
        var clone = original.Clone();

        var apply = clone.ApplyConstraints(new MediaTrackConstraints { ChannelCount = 2u });
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(apply.IsCompletedSuccessfully);

        // The device delivers stereo for the clone; the original track keeps its mono settings and its mono audio
        Assert.Equal(2u, backend.LastSource!.Settings.ChannelCount);
        Assert.Equal(1u, original.GetSettings().ChannelCount);
        Assert.Equal(2u, clone.GetSettings().ChannelCount);
        var mono = new float[4];
        original.ReadAudio(10, mono);
        Assert.Equal([0.010f, 0.011f, 0.012f, 0.013f], mono);
        var stereo = new float[4];
        clone.ReadAudio(10, stereo);
        Assert.Equal([0.010f, 0.010f, 0.011f, 0.011f], stereo);
    }

    [Fact]
    public void ApplyConstraints_OfACloneKeepsTheDeviceInANativeModeThatCoversEveryTrack()
    {
        var backend = new TwoModeCamera();
        var document = Load("<p>", new BrowsingContextOptions { MediaCapture = backend, Permissions = GrantedPermissions("camera") });
        var original = GetUserMedia(document, new MediaStreamConstraints { Video = true }).GetVideoTracks()[0];
        var clone = original.Clone();
        Assert.Equal(("1920x1080", 30d), DeviceMode());

        // Only the fast mode gives 60 frames per second, but it cannot give the size of the original track: the call is
        // rejected, and neither the clone nor the device change
        var conflict = clone.ApplyConstraints(new MediaTrackConstraints { FrameRate = new ConstrainDoubleRange { Exact = 60 } });
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("frameRate", Assert.IsType<OverconstrainedError>(conflict.Exception?.InnerException).Constraint);
        Assert.Equal(30d, clone.GetSettings().FrameRate);
        Assert.Equal(("1920x1080", 30d), DeviceMode());

        // An ideal frame rate falls back to the modes that cover the original track
        var ideal = clone.ApplyConstraints(new MediaTrackConstraints { FrameRate = new ConstrainDoubleRange { Ideal = 60 } });
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(ideal.IsCompletedSuccessfully);
        Assert.Equal(30d, clone.GetSettings().FrameRate);

        // A smaller size: the device stays in the smallest native mode that covers both tracks
        var smaller = clone.ApplyConstraints(new MediaTrackConstraints { Width = new ConstrainULongRange { Exact = 640 }, Height = new ConstrainULongRange { Exact = 360 }, FrameRate = new ConstrainDoubleRange { Exact = 15 } });
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(smaller.IsCompletedSuccessfully);
        Assert.Equal(("1920x1080", 30d), DeviceMode());
        Assert.Equal(1920u, original.GetSettings().Width);

        // Once the original track stopped, the clone can use the fast mode; a track of each size runs the device in the fast mode
        original.Stop();
        var fast = clone.ApplyConstraints(new MediaTrackConstraints { FrameRate = new ConstrainDoubleRange { Exact = 60 } });
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(fast.IsCompletedSuccessfully);
        Assert.Equal(60d, clone.GetSettings().FrameRate);
        var second = clone.Clone();
        var slow = clone.ApplyConstraints(new MediaTrackConstraints { Width = new ConstrainULongRange { Exact = 640 }, Height = new ConstrainULongRange { Exact = 360 }, FrameRate = new ConstrainDoubleRange { Exact = 15 } });
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(slow.IsCompletedSuccessfully);
        Assert.Equal(("1280x720", 60d), DeviceMode());
        Assert.Equal(60d, second.GetSettings().FrameRate);

        (string Size, double FrameRate) DeviceMode()
        {
            var settings = backend.LastSource!.Settings;
            return ($"{settings.Width}x{settings.Height}", settings.FrameRate!.Value);
        }
    }

    [Fact]
    public async Task EnumerateDevices_ExposesTheDetailsOnceADeviceWasCaptured()
    {
        var document = Load("<script>" + GetUserMediaScript + "window.list = () => navigator.mediaDevices.enumerateDevices().then(d => document.title = d.map(x => [x.kind, x.label, x.deviceId.length, x instanceof InputDeviceInfo].join()).join(';'));</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });

        Assert.Equal("videoinput,,0,true", await RunAsync(document, "list()"));
        await RunAsync(document, "go({ video: true })");
        Assert.Equal("videoinput,Test camera,64,true", await RunAsync(document, "list()"));
    }

    // Audio Output Devices API

    #region WebPlatform_AudioOutputBackend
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
    #endregion

    private const string AudioOutputScript = """
        window.select = () => navigator.mediaDevices.selectAudioOutput().then(d => { window.device = d; document.title = d.kind + ',' + d.label; }, e => document.title = e.name);
        window.list = () => navigator.mediaDevices.enumerateDevices().then(d => document.title = d.filter(x => x.kind === 'audiooutput').map(x => x.label + ',' + (x.deviceId === window.device?.deviceId)).join(';'));
        """;

    [Fact]
    public async Task SelectAudioOutput_ExposesTheDeviceChosenByTheUser()
    {
        var document = Load("<script>" + AudioOutputScript + "</script>", new BrowsingContextOptions { MediaCapture = new Speakers() });

        Assert.Equal("", await RunAsync(document, "list()"));
        Activate(document);
        Assert.Equal("audiooutput,Headphones", await RunAsync(document, "select()"));
        Assert.Equal("Headphones,true", await RunAsync(document, "list()"));
    }

    [Fact]
    public async Task SelectAudioOutput_Errors()
    {
        const string Script = "<script>window.select = () => navigator.mediaDevices.selectAudioOutput().then(d => document.title = d.label, e => document.title = e.name);</script>";

        var document = Load(Script, new BrowsingContextOptions { MediaCapture = new Speakers() });
        Assert.Equal("InvalidStateError", await RunAsync(document, "select()"));

        // Without audio output device
        document = Load(Script);
        Activate(document);
        Assert.Equal("NotFoundError", await RunAsync(document, "select()"));

        document = Load(Script, new BrowsingContextOptions { MediaCapture = new SolidColorCamera() });
        Activate(document);
        Assert.Equal("NotFoundError", await RunAsync(document, "select()"));

        // The user cancels the prompt (the default of MediaCaptureBackend.SelectAudioOutput), or denied the permission
        document = Load(Script, new BrowsingContextOptions { MediaCapture = new SpeakersWithoutPrompt() });
        Activate(document);
        Assert.Equal("NotAllowedError", await RunAsync(document, "select()"));

        var denied = new PermissionStore();
        denied.SetState("speaker-selection", PermissionState.Denied);
        document = Load(Script, new BrowsingContextOptions { MediaCapture = new Speakers(), Permissions = denied });
        Activate(document);
        Assert.Equal("NotAllowedError", await RunAsync(document, "select()"));
    }

    // Speakers whose prompt is always canceled
    private sealed class SpeakersWithoutPrompt : MediaCaptureBackend
    {
        public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [new MediaCaptureDevice { Id = "speakers", Kind = MediaDeviceKind.AudioOutput, Label = "Speakers" }];

        public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => throw new NotSupportedException();
    }

    [Fact]
    public async Task SetSinkId_ChangesTheDeviceOfTheMediaElement()
    {
        var document = Load("<audio id=a></audio><script>" + AudioOutputScript + "</script>", new BrowsingContextOptions { MediaCapture = new Speakers() });
        Activate(document);
        await RunAsync(document, "select()");

        Assert.Equal("true,true", await RunAsync(document, "const p = a.setSinkId(device.deviceId); const before = a.sinkId === ''; p.then(() => document.title = [before, a.sinkId === device.deviceId].join())"));
        Assert.Equal("NotFoundError,true", await RunAsync(document, "a.setSinkId('unknown').catch(e => document.title = [e.name, a.sinkId === device.deviceId].join())"));
        Assert.Equal("default", await RunAsync(document, "a.setSinkId('').then(() => document.title = a.sinkId || 'default')"));

        // The device of an AudioContext
        Assert.Equal("true", await RunAsync(document, "const context = new AudioContext(); context.setSinkId(device.deviceId).then(() => document.title = context.sinkId === device.deviceId)"));
    }

    [Fact]
    public void SetSinkId_IsOnlyExposedToTheSecureContexts()
    {
        Assert.Equal("false", Run(Load("<script>document.title = 'setSinkId' in document.createElement('audio');</script>", url: "http://example.com/")));
    }

    [Fact]
    public async Task ApplyConstraints_ChangesTheSettings()
    {
        var document = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });
        await RunAsync(document, "go({ video: true })");

        Assert.Equal("1280x720 none 1280", await RunAsync(document, "const t = stream.getVideoTracks()[0]; t.applyConstraints({ width: { exact: 1280 } }).then(() => document.title = `${t.getSettings().width}x${t.getSettings().height} ${t.getSettings().resizeMode} ${t.getConstraints().width.exact}`)"));
        Assert.Equal("OverconstrainedError height 1280", await RunAsync(document, "const t2 = stream.getVideoTracks()[0]; t2.applyConstraints({ height: { min: 2000 } }).catch(e => document.title = `${e.name} ${e.constraint} ${t2.getSettings().width}`)"));
        Assert.Equal("ended,live,false", await RunAsync(document, "const t3 = stream.getVideoTracks()[0]; const c = t3.clone(); t3.stop(); document.title = [t3.readyState, c.readyState, stream.active].join()"));
    }

    [Fact]
    public async Task GetSettings_AnEndedTrackOnlyReturnsTheInherentProperties()
    {
        var document = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });
        await RunAsync(document, "go({ video: true })");

        Assert.Equal("deviceId,facingMode,groupId true", await RunAsync(document, "const t = stream.getVideoTracks()[0]; const live = t.getSettings(); t.stop(); const ended = t.getSettings(); document.title = Object.keys(ended).sort().join() + ' ' + (ended.deviceId === live.deviceId)"));
    }

    [Fact]
    public async Task MediaStream_ConstructorsAndClone()
    {
        var document = Load("<script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera") });
        await RunAsync(document, "go({ video: true })");

        Assert.Equal("1,1,true,false,0", Run(document, """
            const copy = new MediaStream(stream);
            const clone = stream.clone();
            const empty = new MediaStream();
            document.title = [copy.getTracks().length, clone.getTracks().length, copy.getTracks()[0] === stream.getTracks()[0], clone.getTracks()[0] === stream.getTracks()[0], empty.getTracks().length].join();
            """));
    }

    [Fact]
    public async Task MediaStreamAudioDestinationNode_StreamHasAnAudioTrack()
    {
        var document = Load("<script>const ac = new AudioContext(); const dest = ac.createMediaStreamDestination(); const src = ac.createMediaStreamSource(dest.stream); document.title = [dest.stream.getAudioTracks().length, src.mediaStream === dest.stream, src.numberOfInputs, dest.numberOfOutputs].join();</script>");

        Assert.Equal("1,true,0,0", await RunAsync(document));
    }

    [Fact]
    public async Task MediaElement_PlaysAStream()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<video></video><script>" + GetUserMediaScript + "</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), MediaBackend = new NoMediaBackend(), Permissions = GrantedPermissions("camera"), TimeProvider = clock });
        await RunAsync(document, "go({ video: true })");

        Assert.Equal("canplay,4,640x480,Infinity,0", await RunAsync(document, """
            window.v = document.querySelector('video');
            v.srcObject = stream;
            v.oncanplay = () => document.title = ['canplay', v.readyState, v.videoWidth + 'x' + v.videoHeight, v.duration, v.seekable.length].join();
            """));
        await RunAsync(document, "v.ontimeupdate = () => { v.ontimeupdate = null; document.title = ['timeupdate', v.currentTime > 0, v.played.length, v.played.end(0) === v.currentTime].join(); }; v.play();");
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("timeupdate,true,1,true", await RunAsync(document));
        Assert.Equal("ended,true,durationchange", await RunAsync(document, "v.ondurationchange = () => document.title += ',durationchange'; v.onended = () => document.title = ['ended', v.ended].join(); stream.getTracks()[0].stop();"));
    }

    [Fact]
    public async Task CanvasCaptureStream_DoesNotCaptureATaintedCanvas()
    {
        var document = Load("<canvas width=2 height=2></canvas>");
        var canvas = (HtmlCanvasElement)document.QuerySelector("canvas")!;
        var context = (ImageBitmapRenderingContext)canvas.GetContext("bitmaprenderer")!;
        var track = canvas.CaptureStream().GetVideoTracks()[0];

        context.TransferFromImageBitmap(new ImageBitmap(new BitmapPixels(2, 2, new byte[16])));
        Assert.NotNull(track.GetVideoFrame());

        // A cross-origin image drawn on the canvas: its pixels are never captured, and the track is muted
        context.TransferFromImageBitmap(new ImageBitmap(new BitmapPixels(2, 2, [.. Enumerable.Repeat((byte)255, 16)], originClean: false)));
        Assert.Null(track.GetVideoFrame());
        _contexts.EventLoop.RunUntilIdle();
        Assert.True(track.Muted);
        Assert.Null(track.GetVideoFrame());
        var grabFrame = await Assert.ThrowsAsync<DomException>(() => new ImageCapture(track).GrabFrame());
        Assert.Equal("InvalidStateError", grabFrame.Name);
        var takePhoto = await Assert.ThrowsAsync<DomException>(() => new ImageCapture(track).TakePhoto());
        Assert.Equal("UnknownError", takePhoto.Name);
    }

    [Fact]
    public async Task ImageCapture_ATrackStoppedWhileThePhotoIsDescribedRejectsWithOperationError()
    {
        var document = Load("""
            <canvas width=2 height=2></canvas>
            <script>
              async function run() {
                const names = [];
                for (const method of ['getPhotoCapabilities', 'getPhotoSettings']) {
                  const track = document.querySelector('canvas').captureStream().getVideoTracks()[0];
                  const capture = new ImageCapture(track);
                  const result = capture[method]();
                  track.stop();
                  await result.catch(e => names.push(e.name));
                  await capture[method]().catch(e => names.push(e.name));
                }

                document.title = names.join();
              }

              run();
            </script>
            """);

        Assert.Equal("OperationError,InvalidStateError,OperationError,InvalidStateError", await RunAsync(document));
    }

    #region WebPlatform_ImageCaptureProvider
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
    #endregion

    [Fact]
    public async Task ImageCapture_TheProviderTakesThePhotos()
    {
        #region WebPlatform_ImageCapture
        var camera = new PhotoCamera();
        var options = new BrowsingContextOptions
        {
            MediaCapture = new SolidColorCamera(),
            ImageCapture = new ImageCaptureOptions { Provider = camera },
            Permissions = GrantedPermissions("camera"),
        };
        #endregion

        var document = Load("""
            <script>
              async function run() {
                const stream = await navigator.mediaDevices.getUserMedia({ video: true });
                const capture = new ImageCapture(stream.getVideoTracks()[0]);
                const capabilities = await capture.getPhotoCapabilities();
                const settings = await capture.getPhotoSettings();
                const photo = await capture.takePhoto({ imageWidth: 2000, fillLightMode: 'flash', redEyeReduction: true });
                const errors = [];
                for (const photoSettings of [{ imageWidth: 5000 }, { imageHeight: 100 }, { fillLightMode: 'off' }]) {
                  await capture.takePhoto(photoSettings).catch(e => errors.push(e.name));
                }

                document.title = [capabilities.redEyeReduction, capabilities.imageWidth.max, capabilities.fillLightMode.join('/'), settings.imageWidth, photo.type, photo.size, errors.join('/')].join();
              }

              run();
            </script>
            """, options);

        Assert.Equal("controllable,4000,auto/flash,4000,image/jpeg,3,NotSupportedError/NotSupportedError/NotSupportedError", await RunAsync(document));
        Assert.Equal(2000, camera.LastSettings?.ImageWidth);
        Assert.Equal(FillLightMode.Flash, camera.LastSettings?.FillLightMode);
        Assert.True(camera.LastSettings?.RedEyeReduction);
    }

    [Fact]
    public async Task ImageCapture_WithoutPhotoCapabilities_UsesTheFramesOfTheTrack()
    {
        // The settings are checked against the photo capabilities that the page got
        var document = Load("""
            <canvas width=4 height=2></canvas>
            <script>
              async function run() {
                const canvas = document.querySelector('canvas');
                canvas.getContext('bitmaprenderer').transferFromImageBitmap(await createImageBitmap(new ImageData(4, 2)));
                const capture = new ImageCapture(canvas.captureStream().getVideoTracks()[0]);
                const before = await capture.takePhoto({ imageWidth: 100 }).then(p => p.type, e => e.name);
                const capabilities = await capture.getPhotoCapabilities();
                const after = await capture.takePhoto({ imageWidth: 100 }).then(p => p.type, e => e.name);
                document.title = [before, capabilities.imageWidth.max, capabilities.redEyeReduction, after].join();
              }

              run();
            </script>
            """, new BrowsingContextOptions { ImageCapture = new ImageCaptureOptions { Provider = new NoPhotoCamera() } });

        Assert.Equal("image/png,4,never,NotSupportedError", await RunAsync(document));
    }

    private sealed class NoPhotoCamera : ImageCaptureProvider
    {
        public override PhotoCapabilities? GetPhotoCapabilities(MediaStreamTrack track) => null;

        public override PhotoSettings GetPhotoSettings(MediaStreamTrack track) => throw new InvalidOperationException();

        public override Task<ImageCapturePhoto> TakePhotoAsync(MediaStreamTrack track, PhotoSettings photoSettings) => throw new InvalidOperationException();
    }

    [Fact]
    public async Task ImageCapture_AFailedPhotoRejectsWithUnknownError()
    {
        var document = Load("""
            <canvas width=4 height=2></canvas>
            <script>
              new ImageCapture(document.querySelector('canvas').captureStream().getVideoTracks()[0]).takePhoto().catch(e => document.title = e.name);
            </script>
            """, new BrowsingContextOptions { ImageCapture = new ImageCaptureOptions { Provider = new FailingPhotoCamera() } });

        Assert.Equal("UnknownError", await RunAsync(document));
    }

    private sealed class FailingPhotoCamera : ImageCaptureProvider
    {
        public override PhotoCapabilities? GetPhotoCapabilities(MediaStreamTrack track) => new();

        public override PhotoSettings GetPhotoSettings(MediaStreamTrack track) => new();

        public override Task<ImageCapturePhoto> TakePhotoAsync(MediaStreamTrack track, PhotoSettings photoSettings) => Task.FromException<ImageCapturePhoto>(new IOException("The camera is busy"));
    }

    // A camera that can pan and zoom
    private sealed class PanTiltZoomCamera : MediaCaptureBackend
    {
        private static readonly MediaCaptureDevice Camera = new()
        {
            Id = "ptz",
            Kind = MediaDeviceKind.VideoInput,
            Capabilities = new MediaTrackCapabilities { Pan = new MediaSettingsRange { Min = -180, Max = 180, Step = 10 }, Zoom = new MediaSettingsRange { Min = 1, Max = 4, Step = 0.5 }, Torch = [false, true] },
            DefaultSettings = new MediaTrackSettings { Width = 640, Height = 480, Pan = 0, Zoom = 1, Torch = false },
            VideoModes = [new MediaCaptureVideoMode(640, 480, 30)],
        };

        public override IReadOnlyList<MediaCaptureDevice> GetDevices() => [Camera];

        public override MediaCaptureSource StartCapture(MediaCaptureRequest request) => new Source(request);

        private sealed class Source(MediaCaptureRequest request) : MediaCaptureSource(request);
    }

    private const string PanTiltZoomScript = """
        async function run() {
          const track = (await navigator.mediaDevices.getUserMedia({ video: true })).getVideoTracks()[0];
          const capabilities = track.getCapabilities();
          const exact = await track.applyConstraints({ zoom: { exact: 2.3 } }).then(() => track.getSettings().zoom, e => e.name + ':' + e.constraint);
          await track.applyConstraints({ advanced: [{ pan: 45 }, { torch: true }] });
          const settings = track.getSettings();
          const clone = track.clone().getSettings();
          const received = structuredClone(track, { transfer: [track] });
          const receivedPan = await received.applyConstraints({ pan: { exact: 90 } }).then(() => received.getSettings().pan, e => e.name + ':' + e.constraint);
          document.title = ['zoom' in capabilities, 'pan' in settings, settings.torch, exact, settings.pan, clone.pan, 'zoom' in received.getCapabilities(), received.getSettings().zoom, receivedPan].join();
        }

        run();
        """;

    [Fact]
    public async Task PanTiltZoom_IsHiddenWithoutThePermission()
    {
        var document = Load("<script>" + PanTiltZoomScript + "</script>", new BrowsingContextOptions { MediaCapture = new PanTiltZoomCamera(), Permissions = GrantedPermissions("camera") });

        // The track received by a transfer hides them too, as a clone does
        Assert.Equal("false,false,true,OverconstrainedError:zoom,,,false,,OverconstrainedError:pan", await RunAsync(document));
    }

    [Fact]
    public async Task PanTiltZoom_IsExposedWithThePermission()
    {
        var permissions = GrantedPermissions("camera");
        permissions.SetState(PermissionStore.CameraPanTiltZoom, PermissionState.Granted);
        var document = Load("<script>" + PanTiltZoomScript + "</script>", new BrowsingContextOptions { MediaCapture = new PanTiltZoomCamera(), Permissions = permissions });

        // The values between two steps of a range are accepted, as in the browsers
        Assert.Equal("true,true,true,2.3,45,45,true,1,90", await RunAsync(document));
    }

    [Fact]
    public async Task MediaStreamAudioDestinationNode_TrackFollowsTheChannelCountOfTheNode()
    {
        var document = Load("""
            <script>
              const ac = new AudioContext();
              const dest = new MediaStreamAudioDestinationNode(ac, { channelCount: 1 });
              const track = dest.stream.getAudioTracks()[0];
              const before = track.getSettings().channelCount;
              dest.channelCount = 4;
              document.title = [before, track.getSettings().channelCount, dest.channelCount].join();
            </script>
            """);

        Assert.Equal("1,4,4", await RunAsync(document));
    }

    [Fact]
    public void CanvasCaptureStream_RespectsTheFrameRate()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<canvas width=1 height=1></canvas>", new BrowsingContextOptions { TimeProvider = clock });
        var canvas = (HtmlCanvasElement)document.QuerySelector("canvas")!;
        var context = (ImageBitmapRenderingContext)canvas.GetContext("bitmaprenderer")!;
        var track = (CanvasCaptureMediaStreamTrack)canvas.CaptureStream(frameRequestRate: 1).GetVideoTracks()[0];

        context.TransferFromImageBitmap(new ImageBitmap(new BitmapPixels(1, 1, [1, 0, 0, 255])));
        Assert.Equal(1, track.GetVideoFrame()!.Pixels.Span[0]);

        // A second change within the second of the frame rate is captured once the second elapsed
        context.TransferFromImageBitmap(new ImageBitmap(new BitmapPixels(1, 1, [2, 0, 0, 255])));
        Assert.Equal(1, track.GetVideoFrame()!.Pixels.Span[0]);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(2, track.GetVideoFrame()!.Pixels.Span[0]);

        // requestFrame() captures the canvas at once
        context.TransferFromImageBitmap(new ImageBitmap(new BitmapPixels(1, 1, [3, 0, 0, 255])));
        track.RequestFrame();
        Assert.Equal(3, track.GetVideoFrame()!.Pixels.Span[0]);
    }

    [Fact]
    public void CanvasCaptureStream_FollowsTheSizeOfTheCanvas()
    {
        var document = Load("<canvas width=40 height=30></canvas><script>const c = document.querySelector('canvas'); const t = c.captureStream(10).getVideoTracks()[0]; c.width = 80; document.title = [t instanceof CanvasCaptureMediaStreamTrack, t.canvas === c, t.getSettings().width, t.getSettings().height, t.getSettings().frameRate].join();</script>");

        Assert.Equal("true,true,80,30,10", Run(document));
    }

    // MediaStream Recording

    [Fact]
    public void AudioSession_HasTheTypeOfThePageAndTheStateOfTheHost()
    {
        var document = Load("""
            <script>
              const session = navigator.audioSession;
              const log = [session.type, session.state, session === navigator.audioSession];
              session.type = 'playback';
              session.type = 'invalid';
              log.push(session.type);
              session.onstatechange = () => document.title = [...log, session.state].join();
            </script>
            """);
        Assert.Equal("", document.Title);

        #region WebPlatform_AudioSession
        // The type chosen by the page, and the state given by the platform (statechange event)
        var session = document.DefaultView!.Navigator.AudioSession;
        Assert.Equal(AudioSessionType.Playback, session.Type);
        session.SetState(AudioSessionState.Interrupted);
        #endregion

        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal("auto,inactive,true,playback,interrupted", document.Title);
        Assert.Empty(_errors);
    }

    private const string RecorderScript = """
        window.log = [];
        window.blobs = [];
        window.record = (stream, options, timeslice) => {
          window.recorder = new MediaRecorder(stream, options);
          recorder.onstart = () => log.push('start ' + recorder.mimeType);
          recorder.onpause = () => log.push('pause');
          recorder.onresume = () => log.push('resume');
          recorder.onerror = e => log.push('error ' + e.error.name);
          recorder.ondataavailable = e => { blobs.push(e.data); log.push('data ' + e.data.type + ' ' + (e.data.size > 0) + ' ' + e.timecode); };
          recorder.onstop = () => log.push('stop ' + recorder.state);
          recorder.start(timeslice);
          log.push(recorder.state);
        };
        window.done = () => document.title = log.join('|');
        """;

    /// <summary>Advances the clock of the recording by steps of 10 ms, running the tasks of each step.</summary>
    private void Advance(FakeTimeProvider clock, Document document, int milliseconds)
    {
        for (var elapsed = 0; elapsed < milliseconds; elapsed += 10)
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            Run(document);
        }
    }

    [Fact]
    public void MediaRecorder_IsTypeSupported_DependsOnTheCodecs()
    {
        const string Script = """
            document.title = ['', 'video/webm', 'audio/webm', 'video/webm;codecs=vp8', 'video/webm;codecs="vp8,opus"', 'audio/webm;codecs=opus', 'video/x-matroska;codecs=vp8.0,opus',
              'video/webm;codecs=vp9', 'audio/webm;codecs=vp8', 'video/webm;codecs=unknown', 'video/mp4', 'text/plain', 'video/webm;'].map(type => MediaRecorder.isTypeSupported(type)).join();
            """;

        Assert.Equal("true,true,true,true,true,true,true,false,false,false,false,false,true", Run(Load("<script>" + Script + "</script>", new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend() })));

        // Without codecs, only the empty type is supported
        Assert.Equal("true,false,false,false,false,false,false,false,false,false,false,false,false", Run(Load("<script>" + Script + "</script>")));
    }

    [Fact]
    public void MediaRecorder_Constructor()
    {
        var document = Load("""
            <script>
              const results = [];
              const stream = new MediaStream();
              const recorder = new MediaRecorder(stream);
              results.push(recorder.stream === stream, recorder.state, recorder.mimeType, recorder.audioBitsPerSecond, recorder.videoBitsPerSecond, recorder.audioBitrateMode);
              const shared = new MediaRecorder(stream, { mimeType: 'video/webm;codecs=vp8', bitsPerSecond: 1000000, audioBitrateMode: 'constant' });
              results.push(shared.mimeType, shared.audioBitsPerSecond, shared.videoBitsPerSecond, shared.audioBitrateMode);
              for (const options of [{ mimeType: 'video/mp4' }, { mimeType: 'video/webm;codecs=vp9' }, { videoKeyFrameIntervalDuration: 100, videoKeyFrameIntervalCount: 10 }]) {
                try { new MediaRecorder(stream, options); results.push('created'); } catch (e) { results.push(e.name); }
              }

              // A type whose codecs the recorder does not know is checked when the recording starts
              results.push(new MediaRecorder(stream, { mimeType: 'video/webm;codecs=unknown' }).mimeType);
              try { recorder.start(); } catch (e) { results.push(e.name); }
              for (const method of ['pause', 'resume', 'requestData']) {
                try { recorder[method](); } catch (e) { results.push(e.name); }
              }

              recorder.stop();
              const event = new BlobEvent('dataavailable', { data: new Blob(['abc']), timecode: 5 });
              results.push(event.data.size, event.timecode);
              try { new BlobEvent('dataavailable', {}); } catch (e) { results.push(e.name); }
              document.title = results.join();
            </script>
            """, new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend() });

        Assert.Equal("true,inactive,,128000,2500000,variable,video/webm;codecs=vp8,100000,900000,constant,NotSupportedError,NotSupportedError,NotSupportedError,video/webm;codecs=unknown,NotSupportedError,InvalidStateError,InvalidStateError,InvalidStateError,3,5,TypeError", Run(document));
    }

    [Fact]
    public void MediaRecorder_StartAfterStop_CompletesTheStoppedRecording()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<canvas width=4 height=2></canvas><script>" + RecorderScript + "</script>", new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend(), TimeProvider = clock });
        Run(document, "window.stream = document.querySelector('canvas').captureStream(); stream.getVideoTracks()[0].requestFrame(); record(stream);");
        Advance(clock, document, 50);

        // The stopped recording delivers its data and fires its stop event, although another recording started before its task runs
        Run(document, "recorder.stop(); recorder.start(); log.push(recorder.state);");
        Advance(clock, document, 50);
        Run(document, "recorder.stop();");

        Assert.Equal("recording|start video/webm;codecs=vp8|recording|data video/webm;codecs=vp8 true 0|stop recording|start video/webm;codecs=vp8|data video/webm;codecs=vp8 true 0|stop inactive", Run(document, "done()"));
    }

    [Fact]
    public void MediaRecorder_NavigationDuringTheRecording_DisposesTheEncoders()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var backend = new TestMediaCodecBackend();
        var document = Load("<canvas width=4 height=2></canvas><script>" + RecorderScript + "</script>", new BrowsingContextOptions { MediaCodecs = backend, TimeProvider = clock, BackForwardCacheSize = 0 });
        Run(document, """
            const context = new AudioContext();
            const stream = document.querySelector('canvas').captureStream();
            stream.addTrack(context.createMediaStreamDestination().stream.getAudioTracks()[0]);
            stream.getVideoTracks()[0].requestFrame();
            record(stream);
            """);
        Advance(clock, document, 50);
        Assert.Equal((2, 0), (backend.CreatedCodecs, backend.DisposedCodecs));

        document.BrowsingContext!.Navigate("https://example.com/other", _ => "<p>");
        _contexts.EventLoop.RunUntilIdle();
        Assert.Equal((2, 2), (backend.CreatedCodecs, backend.DisposedCodecs));
        Assert.Empty(_errors);
    }

    [Fact]
    public void MediaRecorder_Stop_UnsubscribesFromTheTracks()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<canvas width=4 height=2></canvas><script>" + RecorderScript + "</script>", new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend(), TimeProvider = clock });
        Run(document, "window.stream = document.querySelector('canvas').captureStream(); stream.getVideoTracks()[0].requestFrame();");
        var track = GetPlatformObject<MediaStreamTrack>(document, "stream.getVideoTracks()[0]");
        Assert.False(track.HasStateChangedCallbacks);

        Run(document, "record(stream);");
        Advance(clock, document, 50);
        Assert.True(track.HasStateChangedCallbacks);

        Run(document, "recorder.stop();");
        Advance(clock, document, 10);
        Assert.False(track.HasStateChangedCallbacks);
    }

    /// <summary>Returns the .NET platform object of the value of a script.</summary>
    private T GetPlatformObject<T>(Document document, string script)
    {
        var value = ((Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngine)_engine).Evaluate(document.DefaultView!, script);
        return (T)((Meziantou.Framework.WebPlatform.JavaScript.JavaScriptPlatformObject)value.AsObject()).Target;
    }

    [Fact]
    public void MediaRecorder_StateTransitions()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<canvas width=4 height=2></canvas><script>" + RecorderScript + "</script>", new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend(), TimeProvider = clock });

        Run(document, "window.stream = document.querySelector('canvas').captureStream(); stream.getVideoTracks()[0].requestFrame(); record(stream);");
        Run(document, """
            try { recorder.start(); } catch (e) { log.push(e.name); }
            recorder.pause();
            recorder.pause();
            log.push(recorder.state);
            recorder.resume();
            log.push(recorder.state);
            recorder.requestData();
            """);
        Advance(clock, document, 50);
        Run(document, "recorder.stop(); log.push(recorder.state); recorder.stop();");

        Assert.Equal("recording|start video/webm;codecs=vp8|InvalidStateError|paused|recording|pause|resume|data video/webm;codecs=vp8 true 0|inactive|data video/webm;codecs=vp8 true 40|stop inactive", Run(document, "done()"));
    }

    [Fact]
    public void MediaRecorder_Errors()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);

        // Without codecs, the recording fails when it starts
        var withoutCodecs = Load("<canvas></canvas><script>" + RecorderScript + "record(document.querySelector('canvas').captureStream());</script>", new BrowsingContextOptions { TimeProvider = clock });
        Assert.Equal("recording|error NotSupportedError|inactive", Run(withoutCodecs, "log.push(recorder.state); done()"));

        // A track added to the stream stops the recording, in a task (a recorder stopped before it fires no error)
        var document = Load("<canvas></canvas><script>" + RecorderScript + "window.stream = document.querySelector('canvas').captureStream(); record(stream);</script>", new BrowsingContextOptions { MediaCodecs = new TestMediaCodecBackend(), TimeProvider = clock });
        Run(document, "stream.addTrack(document.createElement('canvas').captureStream().getVideoTracks()[0]); log.push(recorder.state);");
        Assert.Equal("recording|start video/webm;codecs=vp8|recording|error InvalidModificationError|data video/webm;codecs=vp8 true 0|stop inactive", Run(document, "done()"));
    }

    [Fact]
    public async Task MediaRecorder_RecordsTheVideoOfACamera()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<script>" + RecorderScript + "</script>", new BrowsingContextOptions
        {
            MediaCapture = new SolidColorCamera(),
            Permissions = GrantedPermissions("camera"),
            MediaCodecs = new TestMediaCodecBackend(),
            TimeProvider = clock,
        });
        await RunAsync(document, "navigator.mediaDevices.getUserMedia({ video: { width: 320 } }).then(stream => { window.stream = stream; record(stream, {}, 100); });");
        Advance(clock, document, 250);
        await RunAsync(document, """
            recorder.onstop = async () => {
              const bytes = new Uint8Array(await new Blob(blobs).arrayBuffer());
              const second = new Uint8Array(await blobs[1].arrayBuffer());
              log.push('stop', bytes.slice(0, 4).join(' '), second.slice(0, 4).join(' '), new TextDecoder().decode(bytes.slice(0, 200)).includes('V_VP8'));
              done();
            };
            stream.getTracks()[0].stop();
            """);

        // The first blob starts with the header of the stream, the next ones with a cluster
        Assert.Equal("recording|start video/webm;codecs=vp8|data video/webm;codecs=vp8 true 0|data video/webm;codecs=vp8 true 160|data video/webm;codecs=vp8 false 250|stop|26 69 223 163|31 67 182 117|true", document.Title);
    }

    [Fact]
    public async Task MediaRecorder_RecordsTheAudioOfAMicrophone()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<script>" + RecorderScript + "</script>", new BrowsingContextOptions
        {
            MediaCapture = new RampMicrophone(),
            Permissions = GrantedPermissions("microphone"),
            MediaCodecs = new TestMediaCodecBackend(),
            TimeProvider = clock,
        });
        await RunAsync(document, "navigator.mediaDevices.getUserMedia({ audio: true }).then(stream => { window.stream = stream; record(stream, { mimeType: 'audio/webm;codecs=opus' }); });");
        Advance(clock, document, 100);
        await RunAsync(document, """
            recorder.onstop = async () => {
              const bytes = new Uint8Array(await blobs[0].arrayBuffer());
              let binary = '';
              for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
              document.title = log.join('|') + '|' + btoa(binary);
            };
            recorder.stop();
            """);

        var parts = document.Title.Split('|');
        Assert.Equal(["recording", "start audio/webm;codecs=opus", "data audio/webm;codecs=opus true 0"], parts[..^1]);
        var elements = WebMReader.ReadElements(Convert.FromBase64String(parts[^1]));
        Assert.Contains("CodecID:A_OPUS", elements);
        Assert.Contains("Cluster(unknown)", elements);
        Assert.Contains("SimpleBlock:2@0+key", elements);
        Assert.DoesNotContain("CodecID:V_VP8", elements);
    }

    [Fact]
    public async Task MediaRecorder_ReadsTheAudioFromTheCurrentPositionOfTheSource()
    {
        // The samples of the microphone are their position / 1000: the recorded samples tell where the recorder read
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<script>" + RecorderScript + "</script>", new BrowsingContextOptions
        {
            MediaCapture = new RampMicrophone(),
            Permissions = GrantedPermissions("microphone"),
            MediaCodecs = new TestMediaCodecBackend(),
            TimeProvider = clock,
        });
        await RunAsync(document, "navigator.mediaDevices.getUserMedia({ audio: true }).then(stream => window.stream = stream);");

        // The source plays for 2 s before the recording starts, then the recording is paused for 1 s
        Advance(clock, document, 2000);
        Run(document, "record(stream, { mimeType: 'audio/webm;codecs=opus' });");
        Advance(clock, document, 100);
        Run(document, "recorder.pause();");
        Advance(clock, document, 1000);
        Run(document, "recorder.resume();");
        Advance(clock, document, 100);
        await RunAsync(document, """
            recorder.onstop = async () => {
              const bytes = new Uint8Array(await blobs[0].arrayBuffer());
              let binary = '';
              for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
              document.title = btoa(binary);
            };
            recorder.stop();
            """);

        var samples = WebMReader.ReadBlocks(Convert.FromBase64String(document.Title))
            .Where(block => block.Track == 2)
            .SelectMany(block => Enumerable.Range(0, block.Frame.Length / 4).Select(i => BinaryPrimitives.ReadSingleLittleEndian(block.Frame.AsSpan(i * 4))))
            .ToArray();

        // 2 s at 48 kHz: the first sample is at the position 96000 of the source, not at 0
        Assert.InRange(samples[0], 96f, 97f);

        // The audio is continuous before the pause, and continues from the live position of the source after it (3.1 s)
        var jump = Enumerable.Range(1, samples.Length - 1).First(i => samples[i] - samples[i - 1] > 1);
        Assert.InRange(jump, 3000, 5500);
        Assert.InRange(samples[jump], 148f, 150f);
    }

    [Fact]
    public async Task MediaRecorder_PauseBetweenTwoSamples_KeepsTheAudioAndTheSourceTogether()
    {
        // The samples of the microphone are their position / 1000 (48 per millisecond): the recorded samples tell where the recorder read
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var document = Load("<script>" + RecorderScript + "</script>", new BrowsingContextOptions
        {
            MediaCapture = new RampMicrophone(),
            Permissions = GrantedPermissions("microphone"),
            MediaCodecs = new TestMediaCodecBackend(),
            TimeProvider = clock,
        });
        await RunAsync(document, "navigator.mediaDevices.getUserMedia({ audio: true }).then(stream => window.stream = stream);");

        // The tracks are sampled every 34 ms: the recording is paused at 50 ms, between two samples, for 1 s, then records 400 ms more
        Run(document, "record(stream, { mimeType: 'audio/webm;codecs=opus' });");
        Advance(clock, document, 50);
        Run(document, "recorder.pause();");
        Advance(clock, document, 1000);
        Run(document, "recorder.resume();");
        Advance(clock, document, 400);
        await RunAsync(document, """
            recorder.onstop = async () => {
              const bytes = new Uint8Array(await blobs[0].arrayBuffer());
              let binary = '';
              for (let i = 0; i < bytes.length; i += 0x8000) binary += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
              document.title = btoa(binary);
            };
            recorder.stop();
            """);

        var samples = WebMReader.ReadBlocks(Convert.FromBase64String(document.Title))
            .Where(block => block.Track == 2)
            .SelectMany(block => Enumerable.Range(0, block.Frame.Length / 4).Select(i => BinaryPrimitives.ReadSingleLittleEndian(block.Frame.AsSpan(i * 4))))
            .ToArray();

        // The audio before the pause is recorded up to the pause (50 ms), and continues from the live position of the source at the resume (1050 ms)
        var jump = Enumerable.Range(1, samples.Length - 1).Single(i => samples[i] - samples[i - 1] > 1);
        Assert.Equal(50 * 48, jump);
        Assert.InRange(samples[jump], 1050 * 48 / 1000f, (1050 * 48 / 1000f) + 0.1f);

        // After the resume, the reads never get ahead of the live position of the source (1450 ms when the recording stops),
        // and the recorded audio lasts as long as the time recorded, without the pause
        Assert.True(samples[^1] < 1450 * 48 / 1000f, FormattableString.Invariant($"The last sample is ahead of the source: {samples[^1]}"));
        Assert.InRange(samples.Length, (50 + 400 - 34) * 48, (50 + 400) * 48);
        Assert.All(Enumerable.Range(jump + 1, samples.Length - jump - 1), i => Assert.Equal(samples[i - 1] + 0.001f, samples[i], 0.0005f));
    }

    [Fact]
    public async Task MediaRecorder_Pause_EncodingErrorStopsTheRecordingWithoutPausing()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var codecs = new TestMediaCodecBackend();
        var document = Load("<script>" + RecorderScript + "</script>", new BrowsingContextOptions
        {
            MediaCapture = new RampMicrophone(),
            Permissions = GrantedPermissions("microphone"),
            MediaCodecs = codecs,
            TimeProvider = clock,
        });
        await RunAsync(document, "navigator.mediaDevices.getUserMedia({ audio: true }).then(stream => record(stream, { mimeType: 'audio/webm;codecs=opus' }));");

        // The audio recorded since the last sample (at 40 ms) is encoded when pausing at 50 ms, and the encoder fails
        Advance(clock, document, 50);
        codecs.FailAudioEncoding = true;
        Run(document, "recorder.pause(); log.push('paused ' + recorder.state);");
        Advance(clock, document, 100);
        Run(document, "done();");

        Assert.Equal("recording|start audio/webm;codecs=opus|paused inactive|error UnknownError|data audio/webm;codecs=opus true 0|stop inactive", document.Title);
    }

    // MediaStreamTrack Insertable Streams

    [Fact]
    public void MediaStreamTrackGenerator_AudioBuffer_GrowsWithTheSamples()
    {
        static AudioData Create(float sampleRate, uint channels, float[] values)
        {
            var bytes = new byte[values.Length * 4];
            for (var i = 0; i < values.Length; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
            }

            return new AudioData(new AudioDataInit { Format = AudioSampleFormat.F32, SampleRate = sampleRate, NumberOfChannels = channels, NumberOfFrames = (uint)(values.Length / channels), Timestamp = 0, Data = bytes });
        }

        // One frame of 32 channels at 768 kHz does not allocate the buffer of 5 seconds
        var source = new GeneratorTrackSource(MediaTrackKinds.Audio);
        var data = Create(768_000, 32, new float[32]);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        source.Write(data);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - allocated, 0, 1_000_000);

        // The samples of another format replace the buffer, which grows, then wraps after 5 seconds
        source.Write(Create(8000, 1, [1, 2, 3]));
        source.Write(Create(8000, 1, [4, 5]));
        var destination = new float[6];
        source.ReadAudio(0, destination);
        Assert.Equal([0, 1, 2, 3, 4, 5], destination);

        source.Write(Create(8000, 1, [.. Enumerable.Repeat(7f, 39_998)]));
        source.Write(Create(8000, 1, [8, 9]));
        destination = new float[4];
        source.ReadAudio(5, destination);
        Assert.Equal([0, 7, 7, 7], destination);
        source.ReadAudio(source.AudioPosition - 3, destination);
        Assert.Equal([7, 8, 9, 0], destination);
    }

    [Fact]
    public async Task VideoTrackGenerator_FramesAreReadByAProcessor()
    {
        var document = Load("""
            <script>
            const generator = new VideoTrackGenerator();
            const processor = new MediaStreamTrackProcessor({ track: generator.track });
            const reader = processor.readable.getReader();
            const frame = new VideoFrame(new OffscreenCanvas(4, 2), { timestamp: 42 });
            generator.writable.getWriter().write(frame).then(() => reader.read()).then(result => {
              document.title = [result.value.timestamp, result.value.displayWidth, result.value.displayHeight, frame.format === null, processor.totalFrames].join();
              result.value.close();
            });
            </script>
            """);

        Assert.Equal("42,4,2,true,1", await RunAsync(document));
    }

    [Fact]
    public async Task VideoTrackGenerator_StoppedTrack_ClosesTheWritable()
    {
        var document = Load("""
            <script>
            const generator = new VideoTrackGenerator();
            const writer = generator.writable.getWriter();
            generator.track.stop();
            writer.closed.then(() => writer.write(new VideoFrame(new OffscreenCanvas(1, 1), { timestamp: 0 }))).catch(e => document.title = e.name);
            </script>
            """);

        Assert.Equal("TypeError", await RunAsync(document));
    }

    [Fact]
    public void MediaStreamTrackProcessor_ReadsTheFramesOfACameraUntilTheTrackStops()
    {
        var clock = new FakeTimeProvider();
        var document = Load("<script>window.go = async () => { const stream = await navigator.mediaDevices.getUserMedia({ video: true }); const track = stream.getVideoTracks()[0]; const reader = new MediaStreamTrackProcessor({ track }).readable.getReader(); const { value } = await reader.read(); const result = [value instanceof VideoFrame, value.displayWidth, value.displayHeight]; value.close(); track.stop(); await reader.closed; document.title = result.join(); };</script>", new BrowsingContextOptions { MediaCapture = new SolidColorCamera(), Permissions = GrantedPermissions("camera"), TimeProvider = clock });
        Run(document, "go()");

        Assert.Equal("true,640,480", RunUntilTitle(document, clock));
    }

    [Fact]
    public void MediaStreamTrack_Transfer_EndsTheTrackAndSharesTheSource()
    {
        var document = Load("""
            <script>
            const track = new VideoTrackGenerator().track;
            const received = structuredClone(track, { transfer: [track] });
            let error;
            try { structuredClone(track, { transfer: [track] }); } catch (e) { error = e.name; }
            document.title = [track.readyState, received.readyState, received.kind, received === track, error].join();
            </script>
            """);

        Assert.Equal("ended,live,video,false,DataCloneError", Run(document));
    }

    [Fact]
    public void RequestVideoFrameCallback_RunsWhenAFrameIsPresented()
    {
        var clock = new FakeTimeProvider();
        var document = Load("""
            <script>
            const generator = new VideoTrackGenerator();
            const video = document.createElement('video');
            video.srcObject = new MediaStream([generator.track]);
            const canceled = video.requestVideoFrameCallback(() => document.title = 'canceled');
            video.cancelVideoFrameCallback(canceled);
            video.requestVideoFrameCallback((now, metadata) => {
              document.title = [now > 0, metadata.width, metadata.height, metadata.presentedFrames].join();
              generator.track.stop();
            });
            video.play();
            generator.writable.getWriter().write(new VideoFrame(new OffscreenCanvas(8, 6), { timestamp: 0 }));
            </script>
            """, new BrowsingContextOptions { MediaBackend = new NoMediaBackend(), TimeProvider = clock });

        Assert.Equal("true,8,6,1", RunUntilTitle(document, clock));
    }

    /// <summary>Advances the clock (the timers and the rendering updates run) until the title of the document is set.</summary>
    private string RunUntilTitle(Document document, FakeTimeProvider clock)
    {
        for (var i = 0; i < 100 && document.Title.Length == 0; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(10));
            _contexts.EventLoop.RunUntilIdle();
        }

        Assert.Empty(_errors);
        return document.Title;
    }
}

#region WebPlatform_UserAgentUIBackend
/// <summary>
/// A credential store of the user agent: <c>navigator.credentials.store()</c> saves the credentials without asking, and
/// <c>navigator.credentials.get()</c> returns the first stored credential that matches the request.
/// </summary>
internal sealed class InMemoryCredentialStore : UserAgentUIBackend
{
    private readonly List<Credential> _credentials = [];

    public int ChooserPrompts { get; private set; }

    public CredentialChooserPrompt? LastPrompt { get; private set; }

    public int StorePrompts { get; private set; }

    public override ValueTask<bool> StoreCredentialAsync(CredentialStorePrompt prompt, CancellationToken cancellationToken)
    {
        StorePrompts++;
        _credentials.Add(prompt.Credential);
        return ValueTask.FromResult(true);
    }

    public override ValueTask<Credential?> ChooseCredentialAsync(CredentialChooserPrompt prompt, CancellationToken cancellationToken)
    {
        ChooserPrompts++;
        LastPrompt = prompt;
        return ValueTask.FromResult(_credentials.Find(prompt.Matches));
    }
}
#endregion

#region WebPlatform_DigitalCredentialWallet
/// <summary>A wallet that answers the first request of a digital credential request with the request itself.</summary>
internal sealed class SingleResponseWallet : UserAgentUIBackend
{
    public DigitalCredentialPrompt? LastPrompt { get; private set; }

    public override ValueTask<DigitalCredentialResponse?> RequestDigitalCredentialAsync(DigitalCredentialPrompt prompt, CancellationToken cancellationToken)
    {
        LastPrompt = prompt;
        var request = prompt.Requests[0];
        var response = $$"""{"protocol":"{{request.Protocol}}","request":{{request.Data}}}""";
        return ValueTask.FromResult<DigitalCredentialResponse?>(new DigitalCredentialResponse(request.Protocol, response));
    }
}
#endregion

#region WebPlatform_UserAgentUIBackend_Payments
/// <summary>
/// A payment sheet whose user accepts the payment with the first supported payment method, once the page updated the
/// details: the user agent has a payment handler for https://pay.example/pay.
/// </summary>
internal sealed class AcceptingPaymentSheet : UserAgentUIBackend
{
    public PaymentSheetPrompt? LastPrompt { get; private set; }

    public PaymentComplete? Result { get; private set; }

    public override ValueTask<bool> HasPaymentHandlerAsync(PaymentHandlerQuery query, CancellationToken cancellationToken)
        => ValueTask.FromResult(query.Method.Identifier == "https://pay.example/pay");

    public override async ValueTask<PaymentSheetResponse?> ShowPaymentSheetAsync(PaymentSheetPrompt prompt, CancellationToken cancellationToken)
    {
        LastPrompt = prompt;
        var details = await prompt.WaitForUpdateAsync(cancellationToken);
        return new PaymentSheetResponse
        {
            MethodName = prompt.Methods[0].Identifier,
            Details = $$"""{"token": "tok_{{details.Total.Amount.Value}}"}""",
            PayerName = "John Doe",
        };
    }

    // The user fixes the errors shown by the sheet (prompt.Errors)
    public override ValueTask<PaymentSheetResponse?> RetryPaymentAsync(PaymentSheetPrompt prompt, CancellationToken cancellationToken)
        => ValueTask.FromResult<PaymentSheetResponse?>(new PaymentSheetResponse { MethodName = prompt.Response!.MethodName, PayerName = "Jane Doe" });

    public override ValueTask CompletePaymentAsync(PaymentSheetPrompt prompt, PaymentComplete result, string serializedData, CancellationToken cancellationToken)
    {
        Result = result;
        return ValueTask.CompletedTask;
    }
}
#endregion

#region WebPlatform_FedCmBackend
/// <summary>The dialogs of FedCM: the account chooser chooses the first account, and the other dialogs are recorded.</summary>
internal sealed class FirstAccountChooser : UserAgentUIBackend
{
    public List<IdentityCredentialPrompt> Prompts { get; } = [];

    public override ValueTask<IdentityAccountChoice?> ChooseIdentityAccountAsync(IdentityAccountChooserPrompt prompt, CancellationToken cancellationToken)
    {
        Prompts.Add(prompt);
        return ValueTask.FromResult<IdentityAccountChoice?>(IdentityAccountChoice.Select(prompt.Accounts[0]));
    }

    public override ValueTask ShowIdentityCredentialErrorAsync(IdentityCredentialErrorPrompt prompt, CancellationToken cancellationToken)
    {
        Prompts.Add(prompt);
        return ValueTask.CompletedTask;
    }

    public override ValueTask<bool> ShowIdentityAutoReauthenticationAsync(IdentityAutoReauthenticationPrompt prompt, CancellationToken cancellationToken)
    {
        Prompts.Add(prompt);
        return ValueTask.FromResult(true);
    }
}
#endregion

#region WebPlatform_UserAgentUIBackend_SecurePaymentConfirmation
/// <summary>
/// A transaction dialog of Secure Payment Confirmation whose user always makes the same choice: the user agent supports the
/// secure-payment-confirmation payment method.
/// </summary>
internal sealed class TransactionDialog(SecurePaymentConfirmationChoice choice) : UserAgentUIBackend
{
    public SecurePaymentConfirmationPrompt? LastPrompt { get; private set; }

    public override ValueTask<bool> HasPaymentHandlerAsync(PaymentHandlerQuery query, CancellationToken cancellationToken)
        => ValueTask.FromResult(query.Method.Identifier == "secure-payment-confirmation");

    public override ValueTask<SecurePaymentConfirmationChoice> ShowSecurePaymentConfirmationAsync(SecurePaymentConfirmationPrompt prompt, CancellationToken cancellationToken)
    {
        LastPrompt = prompt;
        return ValueTask.FromResult(choice);
    }
}
#endregion
