using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting;
using Microsoft.Extensions.Time.Testing;

namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// Runs a testharness.js test: the test page is parsed with the HTML parser, scripts are executed by the engine (see
/// <see cref="WptEngine"/>) when the library
/// prepares them (when the parser reaches their end tag, or when a script inserts them), and the event loop runs (with
/// virtual time for timers) until testharness.js reports the results.
/// </summary>
#pragma warning disable CA1001 // The engine is disposed at the end of Run
internal sealed partial class WptTestRunner
#pragma warning restore CA1001
{
    private const string ReportScript = """
        (function () {
          setup({ output: false });
          add_completion_callback(function (tests, harness_status) {
            __wpt_report(JSON.stringify({
              status: harness_status.status,
              message: harness_status.message,
              tests: tests.map(function (t) { return { name: t.name, status: t.status, message: t.message }; })
            }));
          });
        })();
        """;

    /// <summary>
    /// The longest a test may run, in wall-clock time: 60 seconds times <see cref="TimeoutMultiplier"/>. No test is expected
    /// to reach it; it ends a test that never finishes.
    /// </summary>
    internal static readonly TimeSpan MaxDuration = TimeSpan.FromSeconds(60 * TimeoutMultiplier);

    /// <summary>
    /// Gets the factor of <see cref="MaxDuration"/>, as the --timeout-multiplier option of wptrunner: WPT_TIMEOUT_MULTIPLIER,
    /// or 3 on a CI agent (CI=true). The heaviest tests (IndexedDB cloning of large values, the WebAssembly SIMD core tests,
    /// 65 KB WebSocket messages) take 5 to 8 times longer on the macOS agents than on the Linux ones, and exceeded 60
    /// seconds in both of their runs there, while they take a few seconds on a developer machine.
    /// </summary>
    private static double TimeoutMultiplier
        => Environment.GetEnvironmentVariable("WPT_TIMEOUT_MULTIPLIER") is { Length: > 0 } value
            ? double.Parse(value, CultureInfo.InvariantCulture)
            : Environment.GetEnvironmentVariable("CI") is "true" ? 3 : 1;

    /// <summary>The WebAssembly runtime of the tests: the compiled modules are shared by the tests.</summary>
    private static readonly Wasm.WasmWebAssemblyRuntime WebAssemblyRuntime = new();

    static WptTestRunner()
    {
        // The event loop waits for the workers and the operations with Thread.Sleep(1) and SpinWait, whose sleeps last one
        // period of the system timer: 15.6 ms by default on Windows, 1 ms on Linux and macOS. The virtual clock advances a
        // little each time the loop reads it while it waits, so on Windows it advanced ~15 times slower than on the other
        // platforms: e.g. a response that a handler delays by 1 s while a service worker job waits for it took longer
        // than the maximum duration of a test. A period of 1 ms makes the waits as long as on the other platforms.
        if (OperatingSystem.IsWindows())
        {
            _ = TimeBeginPeriod(1);
        }
    }

#if NET11_0_OR_GREATER
    /// <summary>https://learn.microsoft.com/windows/win32/api/timeapi/nf-timeapi-timebeginperiod</summary>
    [LibraryImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [SupportedOSPlatform("windows")]
    private static safe partial uint TimeBeginPeriod(uint period);
#else
    /// <summary>https://learn.microsoft.com/windows/win32/api/timeapi/nf-timeapi-timebeginperiod</summary>
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [SupportedOSPlatform("windows")]
    [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The generated code of LibraryImport is unsafe code, which the memory-safety rules of the project reject; the function has no marshalling")]
    private static safe extern uint TimeBeginPeriod(uint period);
#endif

    /// <summary>The WebUSB Testing API of the runner (Runner/webusb-test.js), defined in the realms of the WebUSB tests.</summary>
    private static readonly Lazy<string> WebUsbTestScript = new(() => WptFiles.ReadAllText(Path.Combine(WptPaths.Root, "tests", "Meziantou.Framework.WebPlatform.Wpt", "Runner", "webusb-test.js")));

    /// <summary>
    /// The mocks of Chromium (/resources/chromium/*.js, on MojoJS) that the runner replaces with its own modules (Runner/*.js), by
    /// the directory of the tests that use them: the helpers of these tests import the mock when MojoInterfaceInterceptor
    /// exists (isChromiumBased of /resources/test-only-api.js), which the runner defines in their windows.
    /// </summary>
    private static readonly (string Directory, string Mock)[] ChromiumMocks =
    [
        ("battery-status/", "mock-battery-monitor.js"),
        ("idle-detection/", "mock-idle-detection.js"),
        ("mediacapture-image/", "mock-imagecapture.js"),
        ("web-nfc/", "nfc-mock.js"),
    ];

    /// <summary>The testdriver vendor implementation of the runner (Runner/testdriver-vendor.js).</summary>
    private static readonly Lazy<string> TestDriverVendorScript = new(() => WptFiles.ReadAllText(Path.Combine(WptPaths.Root, "tests", "Meziantou.Framework.WebPlatform.Wpt", "Runner", "testdriver-vendor.js")));

    // testdriver.js followed by the implementation of the test driver (see LoadScript): it is loaded by most tests, and the
    // concatenation of the two files is a string of the large object heap
    private static readonly Lazy<string> TestDriverScript = new(() => WptFiles.ReadAllText(WptPaths.GetFile("/resources/testdriver.js")) + "\n" + TestDriverVendorScript.Value);

    private readonly WptTest _test;
    private readonly List<string> _log = [];

    /// <summary>Adds a line to the log of the test (the workers log from their own threads).</summary>
    internal void Log(string line)
    {
        lock (_log)
        {
            _log.Add(line);
        }
    }

    /// <summary>A copy of the log of the test.</summary>
    private List<string> LogSnapshot
    {
        get
        {
            lock (_log)
            {
                return [.. _log];
            }
        }
    }

    // The functions that give the console messages of a window to the WebDriver BiDi log listeners of its realm (testdriver-vendor.js)
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<GlobalScope, Action<ConsoleMessage>> _consoleListeners = [];

    /// <summary>The position of the device of the tests that do not override it.</summary>
    private static readonly GeolocationReading DefaultGeolocationPosition = new(latitude: 0, longitude: 0, accuracy: 1);

    /// <summary>The states of the permissions set by test_driver.set_permission(), by name.</summary>
    private readonly Dictionary<string, string> _permissions = new(StringComparer.Ordinal);

    /// <summary>The windows created by test_driver.create_window() (New Window of WebDriver), by window handle.</summary>
    private readonly Dictionary<string, BrowsingContext> _windowHandles = new(StringComparer.Ordinal);

    // The ids of the accessibility nodes of test_driver.get_accessibility_properties_for_accessibility_node
    private readonly Dictionary<Node, string> _accessibilityIds = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, Node> _accessibilityNodes = new(StringComparer.Ordinal);

    /// <summary>The permission store of the browsing contexts, whose states are set by test_driver.set_permission().</summary>
    private readonly PermissionStore _permissionStore = new();

    /// <summary>The sensors of the device, created by test_driver.create_virtual_sensor() (https://w3c.github.io/sensors/#virtual-sensors).</summary>
    private readonly DeviceSensorProvider _sensors = new();

    /// <summary>The position of the device, overridden by test_driver.bidi.emulation.set_geolocation_override().</summary>
    private readonly GeolocationProvider _geolocation = new() { Position = DefaultGeolocationPosition };

    /// <summary>The screen, whose orientation can be locked, and overridden by test_driver.bidi.emulation.set_screen_orientation_override().</summary>
    private readonly ScreenOrientationProvider _screenOrientation = new();

    /// <summary>The protocol handlers registered by the pages of the test.</summary>
    private readonly ProtocolHandlerOptions _protocolHandlers = new();

    /// <summary>The preference of Global Privacy Control, set by test_driver.set_global_privacy_control().</summary>
    private volatile bool _globalPrivacyControl;

    /// <summary>The pressure sources of the device, whose samples are set by test_driver.update_virtual_pressure_source().</summary>
    private readonly PressureSourceProvider _pressureSources = new();

    /// <summary>The virtual pressure sources created by test_driver.create_virtual_pressure_source().</summary>
    private readonly HashSet<PressureSource> _virtualPressureSources = [];

    /// <summary>The posture of the device, overridden by test_driver.set_device_posture().</summary>
    private readonly DevicePostureProvider _devicePosture = new();

    /// <summary>The fake USB devices of the WebUSB Testing API (navigator.usb.test).</summary>
    private readonly WptUsbProvider _usb = new();

    /// <summary>The battery status of the Battery Status tests, set by mockBatteryMonitor.setBatteryStatus() (Runner/mock-battery-monitor.js).</summary>
    private readonly BatteryStatusProvider _battery = new();

    /// <summary>The idle state of the Idle Detection tests, set by the handlers of expect(addMonitor) (Runner/mock-idle-detection.js).</summary>
    private readonly IdleStateProvider _idle = new();

    /// <summary>The NFC adapter of the Web NFC tests, driven by the MockNFC class of Runner/nfc-mock.js.</summary>
    private readonly WptNfcProvider _nfc = new();

    /// <summary>The platform image capture of the Image Capture tests, driven by ImageCaptureTest (Runner/mock-imagecapture.js).</summary>
    private readonly WptImageCapture _imageCapture = new();

    /// <summary>The overrides of the viewport set by the WebDriver BiDi commands of the test driver.</summary>
    private readonly WptViewportOverrides _viewportOverrides = new();

    /// <summary>The contacts of the Contact Picker tests, set by WebContactsTest.setSelectedContacts().</summary>
    private readonly WptContactsProvider _contacts = new();

    /// <summary>The simulated Bluetooth adapter of the bluetooth module of WebDriver BiDi (test_driver.bidi.bluetooth).</summary>
    private readonly WptBluetoothProvider _bluetooth = new();

    /// <summary>The virtual authenticators of test_driver.add_virtual_authenticator() (https://w3c.github.io/webauthn/#sctn-automation-virtual-authenticators).</summary>
    private readonly VirtualAuthenticatorEnvironment _authenticators = new();

    /// <summary>The prompts of the user agent (payment sheet, account choosers...), driven by the commands of the test driver.</summary>
    private readonly WptUserAgentUI _userAgentUI = new();

    /// <summary>The display features of the screen, set by test_driver.set_display_features().</summary>
    private readonly DisplayFeaturesProvider _displayFeatures = new();
    private readonly WptStash _stash = new();

    /// <summary>The WebSocket server of wptserve (its connections are in-memory pipes).</summary>
    private readonly WptWebSocketServer _webSocketServer;

    /// <summary>The WebTransport server of wptserve (its sessions are in memory).</summary>
    private readonly WptWebTransportServer _webTransportServer;

    /// <summary>Gets the stash of the WPT server.</summary>
    internal WptStash Stash => _stash;
    // Each read of the clock advances it by 100 µs (the resolution of performance.now()): time passes while a script runs
    // (e.g. performance.now() is positive and increases, a loop waiting for the clock ends)
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)) { AutoAdvanceAmount = TimeSpan.FromTicks(1000) };

    /// <summary>The cookie store of the browser (its expiry times are measured by the virtual clock).</summary>
    private readonly CookieJar _cookieJar;

    /// <summary>Gets the virtual clock of the test.</summary>
    internal TimeProvider Clock => _clock;

    /// <summary>Gets the current time of the virtual clock (<c>time.time()</c> in a handler).</summary>
    internal DateTimeOffset Now => _clock.GetUtcNow();

    /// <summary>Queues a callback after a delay measured by the virtual clock (on the event loop of the test page). Can be called from any thread.</summary>
    internal void QueueTimer(TimeSpan delay, Action callback) => _eventLoop.QueueTimer(delay, callback);

    /// <summary>Queues a task on the event loop of the test page. Can be called from any thread.</summary>
    internal void QueueTask(Action callback) => _eventLoop.QueueTask(callback);
    private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
    private WptEngine _engine = null!;
    private DomEventLoop _eventLoop = null!;

    // The thread that runs the event loop of the windows and advances the virtual clock
    private int _eventLoopThreadId;
    private Document? _document;
    private WptResult? _result;

    private WptTestRunner(WptTest test, Rendering.RenderingBackend renderingBackend, bool reftest)
    {
        _test = test;
        _renderingBackend = renderingBackend;
        _reftestWait = reftest ? new ReftestWait(this) : null;
        // Origin-bound cookies are an option of the jar (the browsers do not enable them by default): the tests of the
        // feature enable it, the other tests share the cookies of a host between its schemes and ports (e.g. the cookies
        // of the WebSocket tests, whose server listens on another port)
        _cookieJar = new CookieJar(_clock)
        {
            OriginBound = test.Id.StartsWith("cookies/origin-bound-cookies/", StringComparison.Ordinal),
            BlockThirdPartyCookies = BlocksThirdPartyCookies(test.Id),
        };
        _webSocketServer = new WptWebSocketServer(this);
        _webTransportServer = new WptWebTransportServer(QueueTask, _stash, Log);
    }

    /// <summary>Gets the cookie store of the browser (the cookies of the test driver).</summary>
    internal CookieJar CookieJar => _cookieJar;

    /// <summary>
    /// The tests that expect the user agent to block the unpartitioned third-party cookies by default, as the browsers that
    /// block them (Safari, and Chromium in the configurations that test it, where these tests run): the tentative tests of
    /// third-party cookie blocking, the <c>Sec-Fetch-Storage-Access</c> header of the Fetch Metadata tests (<c>none</c> for
    /// the cross-site requests), and the Storage Access API tests that expect a request without user activation, or whose
    /// permission is denied, to be rejected. The other tests run with the default of the library (<see cref="CookieJar.BlockThirdPartyCookies"/> is
    /// false): the <c>SameSite</c> tests of <c>cookies/</c> expect the <c>SameSite=None</c> cookies to be sent and stored
    /// in the cross-site contexts.
    /// </summary>
    private static readonly string[] ThirdPartyCookieBlockingTests =
    [
        "cookies/third-party-cookies/",
        "fetch/metadata/",
        "storage-access-api/requestStorageAccess-cross-site-iframe.",
        "storage-access-api/requestStorageAccess-nested-cross-site-iframe.",
        "storage-access-api/storage-access-beyond-cookies.",
    ];

    private static bool BlocksThirdPartyCookies(string testId)
    {
        foreach (var prefix in ThirdPartyCookieBlockingTests)
        {
            if (testId.StartsWith(prefix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    // The testharness.js tests have the rendering backend of the reftests: the images are decoded (decode(), createImageBitmap())
    public static WptResult Run(WptTest test) => new WptTestRunner(test, WptReftestRunner.Backend, reftest: false).Run();

    private WptResult Run()
    {
        // The test page becomes the current global object of the thread (OnDocumentActivated). It is restored at the end of the
        // test: the thread runs the next tests, whose objects would capture the page (e.g. as the relevant global object of
        // their event targets), so each test would keep the previous ones alive.
        var previousGlobalDocument = Document.CurrentGlobalDocumentOrNull;
        BrowsingContext? browsingContext = null;
        try
        {
            // An infinite recursion of a page of a reftest (e.g. an onload attribute calling a global onload() function, which is the
            // handler itself) aborts the page instead of overflowing the stack of the thread
            _engine = WptEngine.Create(this, _reftestWait is null ? null : ReftestRecursionLimit);

            // As in Chromium, the permissions of the sensors are granted by default (test_driver.set_permission() changes them)
            foreach (var name in (ReadOnlySpan<string>)["accelerometer", "gyroscope", "magnetometer", "ambient-light-sensor"])
            {
                _permissionStore.SetState(name, PermissionState.Granted);
            }

            // The midi permission is granted by default: the tests that do not set it expect the access (the report-only mode of
            // the permissions policy, the prerendering restrictions), as Chromium gives it without asking for the messages
            // that are not system exclusive messages
            _permissionStore.SetState("midi", PermissionState.Granted);

            // The test page is loaded in a top-level browsing context. The documents of its iframes and the scripts are the files of the test suite.
            browsingContext = new BrowsingContext(new BrowsingContextOptions
            {
                DocumentLoader = new WptDocumentLoader(this),

                // The cookies of the responses of the WPT server, sent with the next requests (see GetRequestHeaders)
                CookieJar = _cookieJar,

                // Network Error Logging is enabled, as in Chromium: the network-error reports are sent to report.py
                NetworkErrorLogging = new NetworkErrorLoggingCache(),

                // The history of the visited links of the test, which starts empty: the page of the test is visited (as in the
                // browsers, where the tests link to their own URL to get a visited link), the other URLs are not
                VisitedLinks = new InMemoryVisitedLinkStore(),
                ScriptEngine = _engine.ScriptEngine,

                // The WebAssembly modules run on Meziantou.Framework.WasmEngine (V8 has its own WebAssembly namespace)
                WebAssemblyRuntime = WebAssemblyRuntime,
                TimeProvider = _clock,
                SpeculativeParsing = true,
                // The WPT server is reached directly: the tests only check the Sec-Purpose header of the anonymized prefetches
                SpeculativeLoading = new SpeculativeLoadingOptions { AnonymousClientIpSupported = true },
                UnhandledScriptError = (context, error) => Log("Uncaught " + GetErrorDescription(context.Global, error)),

                // The messages of the console namespace: added to the log, and given to the listeners of test_driver.bidi.log.entry_added
                ConsoleMessage = OnConsoleMessage,

                // The permissions set by test_driver.set_permission(): the access is allowed unless it is denied
                Permissions = _permissionStore,
                ClipboardPermission = (_, access) => !_permissions.TryGetValue(access == ClipboardAccess.Read ? "clipboard-read" : "clipboard-write", out var state) || state != "denied",

                // As in Chromium, the screen wake lock is granted without asking the user, and the prompts of the capture
                // devices are accepted (--use-fake-ui-for-media-stream); the other prompts are dismissed
                RequestPermission = (_, name) => name is "screen-wake-lock" or "camera" or "microphone" ? PermissionState.Granted : PermissionState.Prompt,

                // The device knows its position (overridden by test_driver.bidi.emulation.set_geolocation_override)
                Geolocation = _geolocation,

                // The virtual sensors of test_driver.create_virtual_sensor()
                Sensors = new DeviceSensorsOptions { Provider = _sensors },

                // The preference of the user, set by test_driver.set_global_privacy_control() (disabled at the start of a test)
                GlobalPrivacyControl = new GlobalPrivacyControlOptions { IsEnabled = _ => _globalPrivacyControl },

                // The virtual pressure sources and the posture override of the test driver
                ComputePressure = new ComputePressureOptions { Provider = _pressureSources },
                DevicePosture = new DevicePostureOptions { Provider = _devicePosture },

                // The fake devices of the WebUSB Testing API (navigator.usb.test of Runner/webusb-test.js)
                Usb = new UsbOptions { Provider = _usb },

                // The simulated Bluetooth adapter of test_driver.bidi.bluetooth
                Bluetooth = new BluetoothOptions { Provider = _bluetooth },

                // Two screens side by side for the tests of the Window Management API (the other tests have one screen, the
                // size of the viewport)
                Screens = _test.RelativePath.StartsWith("window-management/", StringComparison.Ordinal) ? new ScreenOptions { Provider = CreateWindowManagementScreens() } : null,

                // A MIDI output that loops back to a MIDI input for the Web MIDI tests, and the contacts of the WebContactsTest
                // class for the Contact Picker tests
                Midi = _test.RelativePath.StartsWith("webmidi/", StringComparison.Ordinal) ? new WebMidiOptions { Provider = WptMidi.CreateProvider() } : null,
                Contacts = _test.RelativePath.StartsWith("contacts/", StringComparison.Ordinal) ? new ContactsOptions { Provider = _contacts } : null,

                // The battery status set by the battery monitor of the Battery Status tests (Runner/mock-battery-monitor.js)
                BatteryStatus = _test.RelativePath.StartsWith("battery-status/", StringComparison.Ordinal) ? new BatteryStatusOptions { Provider = _battery } : null,

                // The idle state set by the idle monitor of the Idle Detection tests (Runner/mock-idle-detection.js)
                IdleDetection = _test.RelativePath.StartsWith("idle-detection/", StringComparison.Ordinal) ? new IdleDetectionOptions { Provider = _idle } : null,

                // The NFC adapter driven by the NFC mock of the Web NFC tests (Runner/nfc-mock.js)
                Nfc = _test.RelativePath.StartsWith("web-nfc/", StringComparison.Ordinal) ? new WebNfcOptions { Provider = _nfc } : null,

                // The virtual authenticators of test_driver.add_virtual_authenticator()
                WebAuthentication = new WebAuthenticationOptions { Authenticators = _authenticators },

                // The prompts of the user agent, answered by the commands of the test driver (test_driver.set_spc_transaction_mode(),
                // test_driver.select_fedcm_account(), test_driver.set_virtual_wallet_behavior()...)
                UserAgentUI = _userAgentUI,

                // A screen whose orientation can be locked (as the test environment of Chromium), and whose display features
                // are set by test_driver.set_display_features()
                ScreenOrientation = new ScreenOrientationOptions { Provider = _screenOrientation },

                // The artwork of the media sessions is fetched only for a host that shows it
                MediaSession = new MediaSessionOptions { ArtworkFetched = (_, _, _, _) => { } },

                // The handlers of navigator.registerProtocolHandler(), registered when the test sets the automation mode of the
                // document with test_driver.set_rph_registration_mode()
                ProtocolHandlers = _protocolHandlers,
                ViewportSegments = new ViewportSegmentsOptions { Provider = _displayFeatures },

                // The pages of the reftests are rasterized; the images of all the tests are decoded by the backend
                RenderingBackend = _renderingBackend,

                // The fonts of the CSS test suite, and fallback fonts for the scripts that the bundled fonts do not cover
                InstalledFonts = WptFonts.Installed,

                // The media files are not decoded: their metadata is read and they are played with the virtual clock
                MediaBackend = WptMediaBackend.Instance,

                // The fake capture devices: a camera, a microphone and the display surfaces of getDisplayMedia()
                MediaCapture = new WptMediaCaptureBackend(_test.RelativePath.StartsWith("mediacapture-image/", StringComparison.Ordinal) ? _imageCapture : null),

                // The platform image capture of the Image Capture tests (Runner/mock-imagecapture.js)
                ImageCapture = _test.RelativePath.StartsWith("mediacapture-image/", StringComparison.Ordinal) ? new ImageCaptureOptions { Provider = _imageCapture } : null,
                MediaCodecs = new WptMediaCodecBackend(),

                // The values of the client hints: a desktop user agent on Linux, with the memory and the network of a
                // recent machine (the library sends no device memory nor network hint by default)
                ClientHints = TestClientHints,

                // The pages of the forced-colors-mode directory are loaded in forced colors mode
                Viewport = GetViewport(_test),

                // The top-level navigations of the tests of HTTPS upgrades are upgraded (see GetHttpsUpgrades)
                HttpsUpgrades = GetHttpsUpgrades(_test),

                // The downloads are saved nowhere, but their whole body is read, as a browser does
                DownloadStarted = (context, download) => _ = ReadDownloadAsync(download.Resource),
            });
            var eventLoop = browsingContext.EventLoop;
            _eventLoop = eventLoop;
            _eventLoopThreadId = Environment.CurrentManagedThreadId;
            _browsingContext = browsingContext;

            if (_test.Kind == WptTestKind.Xml)
            {
                try
                {
                    var content = File.ReadAllText(_test.FilePath);
                    var url = new Url(_test.Url);
                    var document = XmlDocumentParser.ParseDocument(WptServer.HasSubstitutions(url) ? WptServer.Substitute(content, url) : content, new XmlParserOptions
                    {
                        Url = _test.Url,
                        ContentType = GetXmlContentType(_test.RelativePath),
                        BrowsingContext = browsingContext,
                    });

                    // The XML pages are not the response of a navigation: the language of their .headers file is the default
                    // language of the elements (css/CSS2/selectors/lang-selector-005.xht)
                    if (GetHeaders(_test.FilePath, url).FindLast(header => header.Key.Equals("Content-Language", StringComparison.OrdinalIgnoreCase)) is { Value: { Length: > 0 } contentLanguage })
                    {
                        document.ProtocolLanguage = contentLanguage.Split(',')[0].Trim();
                    }
                }
                catch (System.Xml.XmlException ex)
                {
                    // A page that is not well-formed is displayed as by a browser: the response of a navigation, whose document
                    // shows the parsing error (the scripts before the error run)
                    Log("The test page is not well-formed XML: " + ex.Message);
                    var bytes = File.ReadAllBytes(_test.FilePath);
                    browsingContext.Navigate(_test.Url, _ => new DocumentResource(bytes) { Headers = [new("Content-Type", GetXmlContentType(_test.RelativePath))] });
                }
            }
            else
            {
                // The test page is the response of a navigation, with the headers of its .headers file. It is decoded like a
                // browser does: BOM, the charset of the .headers file, <meta charset>, then windows-1252.
                // The request headers of the substitutions are the ones of a navigation from the address bar.
                var testUrl = new Url(_test.Url);
                var testRequestHeaders = GetRequestHeaders(testUrl, new DocumentRequest(_test.Url) { Mode = RequestMode.Navigate, UserActivation = true });
                browsingContext.Navigate(_test.Url, _ =>
                {
                    // The generated page of a .any.js or .window.js test has the headers of the .headers files of the test
                    // file, as wptserve serves its wrappers (e.g. Cross-Origin-Opener-Policy for a cross-origin isolated test)
                    if (_test.Kind != WptTestKind.Html)
                        return new DocumentResource(GetTestHtml()) { Headers = [new("Content-Type", "text/html"), .. GetHeaders(_test.FilePath, testUrl)] };

                    // The cookies of the response of the test page (a navigation from the address bar, which is same-site)
                    var resource = CreateResource(new DocumentResource(WptServer.HasSubstitutions(testUrl) ? WptServer.Substitute(File.ReadAllBytes(_test.FilePath), testUrl, testRequestHeaders) : File.ReadAllBytes(_test.FilePath)), _test.FilePath, testUrl);
                    foreach (var header in resource.Headers.Where(header => header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)))
                    {
                        _cookieJar.SetCookie(_test.Url, header.Value);
                    }

                    return resource;
                });
            }

            // The parser queued the DOMContentLoaded and load events (https://html.spec.whatwg.org/multipage/parsing.html#the-end)
            eventLoop.PerformMicrotaskCheckpoint();
            RunEventLoop(eventLoop);

            // A page of a reftest is rendered once it is ready for the screenshot. The tasks that are already queued run first
            // (e.g. the response of an image fetched by the last update of the rendering), without advancing the clock
            if (_reftestWait is not null)
            {
                if (_reftestWait.Pending is null)
                {
                    for (var i = 0; i < 1000 && eventLoop.RunTask(); i++)
                    {
                    }
                }

                return TakeReftestScreenshot(browsingContext);
            }

            return _result ?? new WptResult("TIMEOUT", "The test did not complete", [], LogSnapshot);
        }
        catch (Exception ex) when (ex is TimeoutException || _engine.IsTimeout(ex))
        {
            return new WptResult("TIMEOUT", ex.Message, _result?.Subtests ?? [], LogSnapshot);
        }
        finally
        {
            browsingContext?.Dispose();
            _engine?.Dispose();
            Document.CurrentGlobalDocumentOrNull = previousGlobalDocument;
        }
    }

    /// <summary>
    /// Returns the viewport and the preferences of the user of a page: the pages of the <c>forced-colors-mode</c> directory (the
    /// tests and their references) are loaded in forced colors mode, with the system colors of the light color scheme as the
    /// forced colors palette. That is the configuration of the virtual test suite of Chromium that runs the directory
    /// (<c>--force-high-contrast</c>, which keeps the default system colors in the tests): the tests expect its colors (e.g. a
    /// yellow <c>Mark</c>). The pages of the <c>css/css-device-adapt</c> directory are loaded in a mobile viewport: the
    /// viewport meta element only applies on a mobile device, as in the browsers (the desktop browsers ignore it). The other
    /// pages have the default viewport. As in the browsers, the scrolls of the user are animated (the tests of the scroll
    /// events and of the snapping interrupt them and wait for their end).
    /// </summary>
    private static ViewportOptions GetViewport(WptTest test)
    {
        if (test.RelativePath.StartsWith("forced-colors-mode/", StringComparison.Ordinal))
            return ForcedColorsViewport;

        if (test.RelativePath.StartsWith("css/css-device-adapt/", StringComparison.Ordinal))
            return MobileViewport;

        return DefaultViewport;
    }

    private static readonly ViewportOptions DefaultViewport = new() { SmoothUserScrolling = true };

    /// <summary>The screens of the Window Management tests: a primary internal screen with a taskbar, and an external screen on its right.</summary>
    private static ScreenProvider CreateWindowManagementScreens()
    {
        var provider = new ScreenProvider();
        provider.AddScreen(new DeviceScreen(0, 0, 1920, 1080) { AvailHeight = 1040, IsPrimary = true, IsInternal = true, Label = "Built-in display" });
        provider.AddScreen(new DeviceScreen(1920, 0, 1280, 1024) { DevicePixelRatio = 2, Label = "External display" });
        return provider;
    }

    /// <summary>
    /// The HTTPS upgrades of the tests of the https-upgrades directory (https://github.com/whatwg/fetch/pull/1655), as
    /// Chromium runs them: the WPT server serves HTTPS on the https ports only, so the tests navigate to the http: URL of an
    /// https port, which loads only when it is upgraded with its port (and fails on an http port, which tests the fallback).
    /// The host of the WPT server (web-platform.test) is not unique (.test is a reserved top-level domain). The other tests
    /// keep the default (no upgrade): they check the http: navigations of the mixed content and the referrer policies.
    /// </summary>
    private static HttpsUpgradeOptions? GetHttpsUpgrades(WptTest test)
        => test.RelativePath.StartsWith("https-upgrades/", StringComparison.Ordinal) ? HttpsUpgradesForTests : null;

    private static readonly HttpsUpgradeOptions HttpsUpgradesForTests = new() { UpgradeNonDefaultPorts = true, UpgradeNonUniqueHosts = true };

    private static readonly ViewportOptions ForcedColorsViewport = DefaultViewport with { ForcedColors = true };

    private static readonly ViewportOptions MobileViewport = DefaultViewport with { IsMobile = true };

    private static string GetXmlContentType(string path) => Path.GetExtension(path) switch
    {
        ".svg" => "image/svg+xml",
        ".xml" => "application/xml",
        _ => "application/xhtml+xml",
    };

    /// <summary>
    /// Called when a document becomes the active document of a browsing context, before it is parsed. The test page is the
    /// active document of the browsing context of the test (not the auxiliary browsing contexts opened by the test): when
    /// it navigates, the new document reports the results.
    /// </summary>
    internal void OnDocumentActivated(Document document)
    {
        _activatedDocuments++;
        if (ReferenceEquals(document.BrowsingContext, _browsingContext) && !document.IsInitialAboutBlank)
        {
            _document = document;
            Document.CurrentGlobalDocument = document;
        }
    }

    /// <summary>The browsing context of the test page.</summary>
    private BrowsingContext? _browsingContext;

    /// <summary>
    /// The maximum number of documents a test can activate: a navigation loop (e.g. a load event handler that navigates the
    /// frame again, while the virtual clock does not advance) is stopped before it exhausts the memory.
    /// </summary>
    private const int MaxActivatedDocuments = 2000;

    private int _activatedDocuments;

    /// <summary>
    /// Loads the documents of the navigations (e.g. the src of an iframe) and the scripts from the files of the test suite,
    /// synchronously, and the responses of the Python handlers (see <see cref="WptPythonHandlers"/>). The content type of a
    /// document is defined by its extension or its .headers file. The documents are loaded as bytes, so the library
    /// determines their encoding (BOM, charset of the .headers file, &lt;meta charset&gt;, XML declaration, encoding of the
    /// parent document), as are the style sheets. The response of a script, a style sheet, an image or a font is delayed by
    /// the pipe=trickle() query parameter (using the virtual clock).
    /// </summary>
    private sealed class WptDocumentLoader(WptTestRunner runner) : DocumentLoader
    {
        public override ValueTask<DocumentResource?> LoadAsync(DocumentRequest request, CancellationToken cancellationToken) => SetAddressSpace(request, LoadCoreAsync(request, cancellationToken));

        /// <summary>Sets the address space of a response, for the tests of Local Network Access (see <see cref="WptServer.GetAddressSpace"/>).</summary>
        private static ValueTask<DocumentResource?> SetAddressSpace(DocumentRequest request, ValueTask<DocumentResource?> response)
        {
            return response.IsCompletedSuccessfully ? ValueTask.FromResult(Set(response.Result)) : AwaitAsync();

            async ValueTask<DocumentResource?> AwaitAsync() => Set(await response.ConfigureAwait(false));

            DocumentResource? Set(DocumentResource? resource)
            {
                resource?.AddressSpace = WptServer.GetAddressSpace(new Url(request.Url));
                return resource;
            }
        }

        private ValueTask<DocumentResource?> LoadCoreAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<DocumentResource?>(cancellationToken);

            // The subdomain that does not resolve: the request fails with a DNS error (the type of the network-error reports)
            if (WptServer.IsUnresolvedHost(new Url(request.Url)))
                return ValueTask.FromException<DocumentResource?>(new HttpRequestException(HttpRequestError.NameResolutionError, "The host name does not resolve"));

            // The requests of fetch() and XMLHttpRequest, and the requests of FedCM to the identity providers
            if (request.Destination is RequestDestination.Empty or RequestDestination.WebIdentity)
                return runner.LoadFetchResource(request, cancellationToken);

            return Load(request.Url, request);
        }

        /// <summary>
        /// The WebSocket connections are opened by the emulated WebSocket server of wptserve (see <see cref="WptWebSocketServer"/>).
        /// The opening handshake sent to a port of the HTTP server is answered as an HTTP request (e.g. the dispatcher records
        /// its headers), so the connection fails.
        /// </summary>
        public override ValueTask<DocumentResource?> ConnectWebSocketAsync(DocumentRequest request, CancellationToken cancellationToken)
        {
            var url = new Url(request.Url);
            if (!WptServer.IsWebSocketHost(url) && WptServer.IsHost(url))
                return SetAddressSpace(request, runner.LoadFetchResource(request, cancellationToken));

            return SetAddressSpace(request, runner._webSocketServer.ConnectAsync(request, cancellationToken));
        }

        /// <summary>The WebTransport sessions are established by the emulated WebTransport server of wptserve (see <see cref="WptWebTransportServer"/>).</summary>
        public override ValueTask<WebTransportConnection?> ConnectWebTransportAsync(WebTransportConnectionRequest request, CancellationToken cancellationToken) => runner._webTransportServer.ConnectAsync(request, cancellationToken);

        /// <summary>Loads the resource of <paramref name="url"/>: the URL of the request, or the location of a redirect.</summary>
        private ValueTask<DocumentResource?> Load(string url, DocumentRequest request, int redirectCount = 0)
        {
            // The library performs the CORS checks with the headers of the response (the .headers files and the pipe=header() parameter)
            var parsed = new Url(url);

            if (WptServer.IsHost(parsed) && WptPythonHandlers.IsHandler(parsed))
                return LoadHandler(parsed, request, redirectCount);

            if (WptServer.IsHost(parsed) && GetDirectory(parsed) is var (path, directory))
                return LoadDirectory(parsed, path, directory, request, redirectCount);

            // The images and the fonts are bytes. A missing file is a 404 response of wptserve
            if (request.Destination is RequestDestination.Image or RequestDestination.Font)
                return TrickleBody(parsed, runner.GetResponse(url, GetRequestHeaders(parsed, request)) is var (body, headers, responseUrl) ? new DocumentResource(body) { Headers = headers, StatusCode = WptPipes.GetStatus(WptPipes.Get(responseUrl)) ?? 200 } : GetNotFoundResource(parsed));

            // The media resources and the text tracks are bytes, with the status of the status pipe (a media element fails for an HTTP error)
            if (request.Destination is RequestDestination.Audio or RequestDestination.Video or RequestDestination.Track)
                return Trickle(parsed, () => runner.GetResponse(url) is var (body, headers, _) ? new DocumentResource(body) { Headers = headers, StatusCode = WptPipes.GetStatus(WptPipes.Get(parsed)) ?? 200 } : GetNotFoundResource(parsed));

            if (request.Destination is not (RequestDestination.Script or RequestDestination.PaintWorklet or RequestDestination.Json or RequestDestination.Text or RequestDestination.Style or RequestDestination.Worker or RequestDestination.SharedWorker or RequestDestination.ServiceWorker))
                return ValueTask.FromResult(runner.Trickle(parsed, request, runner.LoadDocument(url, request)));

            // The cookies of the response of a script are stored too (e.g. the Set-Cookie header of the .headers file of the script of a worker)
            var resource = runner.LoadScript(url, request.Destination);
            if (resource is not null)
            {
                StoreCookies(parsed, request, resource.Headers);
            }

            return TrickleBody(parsed, resource);
        }

        /// <summary>
        /// The response of a file whose body is sent as the <c>trickle()</c> pipe sends it (see <see cref="WptTestRunner.TrickleBody"/>):
        /// a resource created from its decoded content (an ASCII script) is sent at once after the delays.
        /// </summary>
        private ValueTask<DocumentResource?> TrickleBody(Url url, DocumentResource? resource)
        {
            var trickled = runner.TrickleBody(url, resource);
            return trickled is { Content: not null } ? Trickle(url, () => trickled) : ValueTask.FromResult(trickled);
        }

        /// <summary>
        /// The response of a media file, delayed by the trickle pipe of the WPT server (https://web-platform-tests.org/writing-tests/server-pipes.html#trickle)
        /// with the virtual clock: the media elements get the whole response after the delays.
        /// </summary>
        private ValueTask<DocumentResource?> Trickle(Url url, Func<DocumentResource?> load)
        {
            if (WptPipes.GetTrickleDelay(WptPipes.Get(url)) is not { } delay)
                return ValueTask.FromResult(load());

            var completion = new TaskCompletionSource<DocumentResource?>();
            runner._eventLoop.QueueTimer(delay, () => completion.SetResult(load()));
            return new ValueTask<DocumentResource?>(completion.Task);
        }

        /// <summary>
        /// The response of a Python handler, after its delay. The redirects are followed when the request follows them
        /// (<see cref="DocumentRequest.FollowRedirects"/>; the library follows the redirects of its requests), up to 20
        /// redirects (https://fetch.spec.whatwg.org/#http-redirect-fetch): more redirects are a network error.
        /// </summary>
        private async ValueTask<DocumentResource?> LoadHandler(Url url, DocumentRequest request, int redirectCount)
        {
            var (resource, delay, retryAfter, handlerResponse) = runner.RunHandler(url, request, isFetch: false);
            if (retryAfter is { } retry)
            {
                (resource, delay, handlerResponse) = await runner.RunPollingHandlerAsync(url, request, isFetch: false, retry).ConfigureAwait(false);
            }

            await runner.WaitForHeadersAsync(request, handlerResponse, delay).ConfigureAwait(false);

            if (request.FollowRedirects && resource is { StatusCode: 301 or 302 or 303 or 307 or 308 } && resource.Headers.FirstOrDefault(header => header.Key.Equals("Location", StringComparison.OrdinalIgnoreCase)).Value is { } location)
            {
                if (redirectCount >= 20)
                    return null;

                var locationUrl = new Url(location, url.Href).Href;
                return await FollowRedirect(locationUrl, CreateRedirectRequest(request, locationUrl, resource.Headers), redirectCount + 1).ConfigureAwait(false);
            }

            return resource;
        }

        /// <summary>A request for a directory of the test suite: the redirect to the path with a trailing slash is followed.</summary>
        private ValueTask<DocumentResource?> LoadDirectory(Url url, string path, string directory, DocumentRequest request, int redirectCount)
        {
            var resource = GetDirectoryResource(url, path, directory);
            if (resource.StatusCode != 301 || !request.FollowRedirects)
                return ValueTask.FromResult<DocumentResource?>(resource);

            var location = resource.Headers.First(header => header.Key == "Location").Value;
            return FollowRedirect(location, CreateRedirectRequest(request, location, resource.Headers), redirectCount + 1);
        }

        /// <summary>
        /// The request of the location of a redirect (https://fetch.spec.whatwg.org/#http-redirect-fetch): the referrer policy
        /// is the one of the <c>Referrer-Policy</c> header of the redirect (step 16), and the referrer is determined again for
        /// the new URL (https://fetch.spec.whatwg.org/#main-fetch, step 9).
        /// </summary>
        private static DocumentRequest CreateRedirectRequest(DocumentRequest request, string location, IReadOnlyList<KeyValuePair<string, string>> redirectHeaders)
        {
            var referrerPolicy = ReferrerPolicies.ParseHeader(redirectHeaders) is { Length: > 0 } policy ? policy : request.ReferrerPolicy;
            var referrer = request.Referrer is { } previousReferrer && Urls.UrlParser.Parse(previousReferrer, baseUrl: null) is { } referrerUrl && Urls.UrlParser.Parse(location, baseUrl: null) is { } currentUrl
                ? ReferrerPolicies.DetermineReferrer(referrerUrl, currentUrl, referrerPolicy)
                : null;
            var redirectRequest = new DocumentRequest(location)
            {
                CookieJar = request.CookieJar,
                SiteForCookies = request.SiteForCookies,
                TopLevelOrigin = request.TopLevelOrigin,
                RedirectUrls = [.. request.RedirectUrls, request.Url],
                Destination = request.Destination,
                Initiator = request.Initiator,
                Origin = request.Origin,
                Referrer = referrer,
                ReferrerPolicy = referrerPolicy,
                Mode = request.Mode,
                IsSpeculative = request.IsSpeculative,
                Method = request.Method,
                Body = request.Body,
                BodyContentType = request.BodyContentType,
                Headers = request.Headers,
                IncludeCredentials = request.IncludeCredentials,
                FollowRedirects = request.FollowRedirects,
                IsSynchronous = request.IsSynchronous,
                UserActivation = request.UserActivation,
            };
            return redirectRequest;
        }

        private async ValueTask<DocumentResource?> FollowRedirect(string location, DocumentRequest request, int redirectCount)
        {
            var resource = await Load(location, request, redirectCount).ConfigureAwait(false);
            if (resource is null)
                return null;

            // The location is the URL of the response, or the first redirect of the redirects of the location
            string[] redirectUrls = resource.Url is null ? [] : [location, .. resource.RedirectUrls];
            var url = resource.Url ?? location;
            return resource.Content is { } text
                ? new DocumentResource(text) { Headers = resource.Headers, StatusCode = resource.StatusCode, Url = url, RedirectUrls = redirectUrls }
                : new DocumentResource(resource.ContentBytes!.Value) { Headers = resource.Headers, StatusCode = resource.StatusCode, Url = url, RedirectUrls = redirectUrls };
        }
    }

    /// <summary>
    /// The document of a navigation whose URL has a <c>trickle()</c> pipe: the headers are received at once, and the parts of
    /// the body as wptserve sends them (see <see cref="WptPipes.GetTrickleChunks"/>), so the document is parsed as they arrive.
    /// </summary>
    private DocumentResource? Trickle(Url url, DocumentRequest request, DocumentResource? resource)
        => request.Destination is RequestDestination.Document or RequestDestination.Iframe or RequestDestination.Frame ? TrickleBody(url, resource) : resource;

    /// <summary>
    /// The response of a file whose URL has a <c>trickle()</c> pipe: the headers are received at once, and the parts of the
    /// body as wptserve sends them (see <see cref="WptPipes.GetTrickleChunks"/>), after their delays.
    /// </summary>
    private DocumentResource? TrickleBody(Url url, DocumentResource? resource)
    {
        // The body is copied only for a trickle() pipe: most responses have none, and a copy of each body (e.g. testharness.js)
        // was a large part of the allocations of the runs
        if (resource is not { ContentBytes: { } content, RemainingContentBytes: null } || WptPipes.Get(url) is not { } pipes || !WptPipes.HasTrickle(pipes)
            || WptPipes.GetTrickleChunks(content.ToArray(), pipes) is not var (first, chunks))
        {
            return resource;
        }

        var response = new WptHandlerResponse();
        response.Chunks.AddRange(chunks);
        return new DocumentResource(first) { Headers = resource.Headers, StatusCode = resource.StatusCode, StatusText = resource.StatusText, Url = resource.Url, RedirectUrls = resource.RedirectUrls, RemainingContentBytes = GetChunksAsync(response, repeatAfter: null) };
    }

    /// <summary>
    /// Waits for the headers of the response of a handler: its interim responses are reported after their delays (see
    /// <see cref="WptHandlerResponse.InterimResponses"/>), then the headers wait for <see cref="WptHandlerResponse.HeadersCondition"/>
    /// and <paramref name="delay"/>. A synchronous request of a window blocks the thread that advances the clock: it does not wait.
    /// </summary>
    private async Task WaitForHeadersAsync(DocumentRequest request, WptHandlerResponse? response, TimeSpan delay)
    {
        var wait = !IsSynchronousWindowRequest(request);
        if (response is not null)
        {
            foreach (var (interimDelay, status, headers) in response.InterimResponses)
            {
                if (wait && interimDelay > TimeSpan.Zero)
                {
                    await DelayAsync(interimDelay).ConfigureAwait(false);
                }

                request.ReportInterimResponse(status, headers);
            }

            // A handler that waits for another request (a loop that polls the stash) gives up after a minute
            if (wait && response.HeadersCondition is { } condition)
            {
                var interval = TimeSpan.FromMilliseconds(100);
                for (var elapsed = TimeSpan.Zero; !condition() && elapsed < TimeSpan.FromMinutes(1); elapsed += interval)
                {
                    await DelayAsync(interval).ConfigureAwait(false);
                }
            }
        }

        if (wait && delay > TimeSpan.Zero)
        {
            await DelayAsync(delay).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The chunks of a streamed response, each one after its delay measured by the virtual clock. With
    /// <paramref name="repeatAfter"/>, the chunks are sent again after that delay, until the request is canceled.
    /// </summary>
    private async IAsyncEnumerable<ReadOnlyMemory<byte>> GetChunksAsync(WptHandlerResponse response, TimeSpan? repeatAfter, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        // A handler that waits for another request (WptHandlerResponse.ChunksCondition): when it gives up, the connection is
        // closed before the end of the body
        if (response.ChunksCondition is { } condition)
        {
            var interval = TimeSpan.FromMilliseconds(100);
            for (var elapsed = TimeSpan.Zero; !condition(); elapsed += interval)
            {
                if (elapsed >= response.ChunksTimeout)
                    throw new IOException("The connection was closed before the end of the body");

                await DelayAsync(interval).ConfigureAwait(false);
            }
        }

        var chunks = response.Chunks;
        try
        {
            while (true)
            {
                foreach (var (delay, data) in chunks)
                {
                    if (delay > TimeSpan.Zero)
                    {
                        await DelayAsync(delay).ConfigureAwait(false);
                    }

                    yield return data;
                }

                // A body that fails after its chunks (e.g. an invalid chunked encoding)
                if (response.ChunksError)
                    throw new IOException("The chunked encoding of the body is invalid");

                response.Completed?.Invoke();

                if (repeatAfter is not { } repeatDelay || cancellationToken.IsCancellationRequested || response.ChunksStopCondition?.Invoke() == true)
                    yield break;

                await DelayAsync(repeatDelay).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested)
                    yield break;
            }
        }
        finally
        {
            // The connection is closed: the end of the body, or the client stopped reading it (e.g. an aborted fetch)
            response.Closed?.Invoke();
        }
    }

    /// <summary>Reads the rest of the body of a download (<see cref="DocumentResource.RemainingContentBytes"/>), whose content is discarded.</summary>
    private static async Task ReadDownloadAsync(DocumentResource resource)
    {
        if (resource.RemainingContentBytes is not { } remainingBytes)
            return;

        try
        {
            await foreach (var _ in remainingBytes.ConfigureAwait(false))
            {
            }
        }
        catch (IOException)
        {
            // The connection was closed before the end of the body: the download failed
        }
    }

    /// <summary>Returns a task that completes after <paramref name="delay"/>, measured by the virtual clock.</summary>
    private Task DelayAsync(TimeSpan delay)
    {
        var completion = new TaskCompletionSource();
        _eventLoop.QueueTimer(delay, completion.SetResult);
        return completion.Task;
    }

    /// <summary>The unescaped path of <paramref name="url"/> and the directory of the test suite it designates, or null when it is not a directory.</summary>
    private static (string Path, string Directory)? GetDirectory(Url url)
    {
        var path = Uri.UnescapeDataString(url.Pathname);
        var directory = WptPaths.GetFile(path);
        return Directory.Exists(directory) ? (path, directory) : null;
    }

    private DocumentResource? LoadDocument(string url, DocumentRequest? request = null)
    {
        var parsed = new Url(url);
        if (!WptServer.IsHost(parsed))
            return null;

        var path = Uri.UnescapeDataString(parsed.Pathname);
        var file = WptPaths.GetFile(path);
        if (!File.Exists(file) && GetGeneratedWindowPage(path, parsed) is { } generatedPage)
            return generatedPage;

        if (!File.Exists(file))
        {
            Log("Document not found: " + path);

            // wptserve responds with a 404 error, whose document has the origin of its URL (it is not a network error)
            if (request?.Mode == RequestMode.Navigate)
                return new DocumentResource("""{"error": {"code": 404, "message": ""}}""") { Headers = [new("Content-Type", "application/json")], StatusCode = 404 };

            return GetNotFoundResource(parsed);
        }

        if (path.EndsWith(".asis", StringComparison.Ordinal))
            return LoadAsIs(file);

        var content = File.ReadAllBytes(file);
        if (WptServer.HasSubstitutions(parsed))
        {
            // The substitutions are ASCII: the bytes of the other characters are preserved whatever the encoding of the document
            content = WptServer.Substitute(content, parsed, request is null ? null : GetRequestHeaders(parsed, request));
        }

        var resource = CreateResource(new DocumentResource(content), file, parsed);
        if (request is not null)
        {
            StoreCookies(parsed, request, resource.Headers);
        }

        return resource;
    }

    /// <summary>
    /// The response of wptserve to the request of a file that does not exist (a <c>404</c> response, not a network error), or
    /// null when the URL is not served by the WPT server.
    /// </summary>
    private static DocumentResource? GetNotFoundResource(Url url)
    {
        if (!WptServer.IsHost(url))
            return null;

        var body = "404 Not Found"u8.ToArray();
        return new DocumentResource(body) { StatusCode = 404, Headers = [new("Content-Type", "text/plain"), new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))] };
    }

    /// <summary>The URL list of a request (https://fetch.spec.whatwg.org/#concept-request-url-list): the URLs of its redirects, then its URL.</summary>
    private static List<Urls.UrlRecord> GetUrlList(DocumentRequest request) => [.. request.RedirectUrls.Select(url => new Url(url).Record), new Url(request.Url).Record];

    /// <summary>The values of the client hints of the browsing contexts of the tests (see <see cref="BrowsingContextOptions.ClientHints"/>).</summary>
    private static readonly ClientHintsOptions TestClientHints = new()
    {
        Platform = "Linux",
        Architecture = "x86",
        Bitness = "64",
        DeviceMemory = 8,
        RoundTripTime = TimeSpan.FromMilliseconds(50),
        Downlink = 10,
        EffectiveConnectionType = "4g",
    };

    /// <summary>The User-Agent header sent with the requests.</summary>
    private const string UserAgent = Navigator.DefaultUserAgent;

    /// <summary>
    /// The headers of a request as the WPT server receives them. The requests of the fetch algorithm (whose redirects are
    /// followed by the library) have its headers (<see cref="DocumentRequest.Headers"/>); the headers of the other requests are
    /// the ones a browser sends (in the order of Chromium): the <c>Accept</c> header of the destination, the <c>Origin</c>
    /// header of a cross-origin CORS request (or of a request that is not a GET request), the <c>Referer</c> header
    /// (https://fetch.spec.whatwg.org/#http-network-or-cache-fetch), the <c>Origin</c>, <c>Ping-From</c> and <c>Ping-To</c>
    /// headers of a ping and the <c>Content-Type</c> of the body. The network
    /// layer adds <c>Host</c>, <c>Connection</c>, <c>User-Agent</c>, <c>Accept-Encoding</c>, <c>Accept-Language</c> and the cookies.
    /// </summary>
    internal static List<KeyValuePair<string, string>> GetRequestHeaders(Url url, DocumentRequest request)
    {
        var headers = new List<KeyValuePair<string, string>>();
        void AddHeader(string name, string value)
        {
            if (!headers.Exists(header => header.Key.Equals(name, StringComparison.OrdinalIgnoreCase)))
            {
                headers.Add(new(name, value));
            }
        }

        if (request.Destination == RequestDestination.Empty || !request.FollowRedirects)
        {
            headers.AddRange(request.Headers);
            AddHeader("Host", url.Host);
            AddHeader("Connection", "keep-alive");
            AddHeader("User-Agent", UserAgent);
            AddHeader("Accept-Language", "en-US,en");

            // The content codings of the compression dictionaries (Accept-Encoding: dcb, dcz) are added to the ones of the
            // network layer
            var acceptEncodingIndex = headers.FindIndex(header => header.Key.Equals("Accept-Encoding", StringComparison.OrdinalIgnoreCase));
            if (acceptEncodingIndex >= 0 && headers[acceptEncodingIndex].Value is var acceptEncoding && acceptEncoding.Contains("dcb", StringComparison.Ordinal))
            {
                headers[acceptEncodingIndex] = new(headers[acceptEncodingIndex].Key, "gzip, deflate, " + acceptEncoding);
            }

            AddHeader("Accept-Encoding", "gzip, deflate");
        }
        else
        {
            headers.Add(new("Host", url.Host));
            headers.Add(new("Connection", "keep-alive"));
            headers.Add(new("User-Agent", UserAgent));
            headers.Add(new("Accept", request.Destination switch
            {
                RequestDestination.Document or RequestDestination.Iframe or RequestDestination.Frame or RequestDestination.Embed or RequestDestination.Object => "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
                RequestDestination.Image => "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8",
                RequestDestination.Style => "text/css,*/*;q=0.1",
                RequestDestination.Json => "application/json,*/*;q=0.5",
                RequestDestination.Text => "text/plain,*/*;q=0.5",
                _ => "*/*",
            }));

            // The Origin header of a ping, else the one a browser sends
            if (request.Destination == RequestDestination.Ping && HeaderList.Get(request.Headers, "Origin") is { } originHeader)
            {
                headers.Add(new("Origin", originHeader));
            }
            else if (request.Origin is { } origin && ((request.Mode == RequestMode.Cors && url.Origin != origin) || request.Method != "GET"))
            {
                headers.Add(new("Origin", origin));
            }

            // https://fetch.spec.whatwg.org/#http-network-or-cache-fetch, step 8.13
            FetchMetadata.AppendHeaders(headers, request, GetUrlList(request));
            if (request.Referrer is { } referrer)
            {
                headers.Add(new("Referer", referrer));
            }

            // The Ping-From and Ping-To headers of a ping
            if (request.Destination == RequestDestination.Ping)
            {
                headers.AddRange(request.Headers.Where(header => !header.Key.Equals("Origin", StringComparison.OrdinalIgnoreCase)));
            }

            // The headers of the compression dictionaries (https://www.rfc-editor.org/rfc/rfc9842#section-2.2)
            var hasDictionary = HeaderList.Get(request.Headers, "Available-Dictionary") is not null;
            headers.Add(new("Accept-Encoding", hasDictionary ? "gzip, deflate, dcb, dcz" : "gzip, deflate"));
            headers.Add(new("Accept-Language", "en-US,en"));
            if (hasDictionary)
            {
                headers.AddRange(request.Headers.Where(header => header.Key.Equals("Available-Dictionary", StringComparison.OrdinalIgnoreCase) || header.Key.Equals("Dictionary-ID", StringComparison.OrdinalIgnoreCase)));
            }

            if (request.Body is { } body)
            {
                if (request.BodyContentType is { } contentType)
                {
                    headers.Add(new("Content-Type", contentType));
                }

                headers.Add(new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }
        }

        if (request.GetCookieHeader(url.Href) is { Length: > 0 } cookies)
        {
            AddHeader("Cookie", cookies);
        }

        return headers;
    }

    /// <summary>Stores the cookies of the <c>Set-Cookie</c> headers of a response in the cookies of the browsing context.</summary>
    private static void StoreCookies(Url url, DocumentRequest request, IReadOnlyList<KeyValuePair<string, string>> headers)
    {
        request.StoreCookies(headers.Where(header => header.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)).Select(header => header.Value), url.Href);
    }

    /// <summary>
    /// Runs the Python handler of a request (<see cref="WptPythonHandlers"/>) and returns its response, with the pipes of the
    /// URL applied, and its delay (measured by the virtual clock). The cookies of the response are stored. A handler that
    /// is not emulated is a <c>404</c> response for <c>fetch()</c> and <c>XMLHttpRequest</c> (so that the tests that only
    /// check the response of another request continue), and a network error for the other requests. A handler that throws
    /// returns a <c>500</c> response, as wptserve does.
    /// </summary>
    /// <param name="url">The URL of the request.</param>
    /// <param name="request">The request.</param>
    /// <param name="isFetch">Whether the request is a request of <c>fetch()</c> or <c>XMLHttpRequest</c>: the response has a status message and a <c>Content-Length</c>.</param>
    /// <param name="pollingElapsed">The time elapsed since the request was received, when a handler that polls the stash runs again.</param>
    private (DocumentResource? Resource, TimeSpan Delay, TimeSpan? RetryAfter, WptHandlerResponse? Response) RunHandler(Url url, DocumentRequest request, bool isFetch, TimeSpan pollingElapsed = default, CancellationToken cancellationToken = default)
    {
        var path = Uri.UnescapeDataString(url.Pathname);
        WptHandlerResponse? response;
        try
        {
            response = WptPythonHandlers.Handle(new WptHandlerRequest(url, request, GetRequestHeaders(url, request)) { PollingElapsed = pollingElapsed, Now = Now }, _stash);
            if (response?.RetryAfter is { } retryAfter)
                return (null, TimeSpan.Zero, retryAfter, null);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Log("Handler error: " + path + ": " + ex);
            response = new WptHandlerResponse { Status = 500 };
            response.Set("Content-Type", "text/plain");
        }

        if (response is null)
        {
            // A handler that does not exist is a 404 response of wptserve, as a missing file
            var handlerExists = File.Exists(WptPaths.GetFile(path));
            Log((handlerExists ? "Handler not emulated: " : "Handler not found: ") + path);
            if (!isFetch && handlerExists)
                return (null, TimeSpan.Zero, null, null);

            var notFound = "404 Not Found"u8.ToArray();
            return (new DocumentResource(notFound) { StatusCode = 404, StatusText = "Not Found", Headers = [new("Content-Type", "text/plain"), new("Content-Length", "13")] }, TimeSpan.Zero, null, null);
        }

        // The network layer parses the raw messages and decodes the content codings
        var isRawMessage = response.RawMessage is not null;
        WptHttpMessage.Read(response);

        // https://web-platform-tests.org/writing-tests/server-pipes.html: the pipes apply to the responses of the handlers too
        var pipes = WptPipes.Get(url);
        // wptserve writes the headers as they are: a line break in a value ends the header (the browsers ignore the next line,
        // which is not a header), except an obsolete line folding
        var headers = response.Headers.Select(header => new KeyValuePair<string, string>(header.Key, WptHttpMessage.GetFieldValueOnWire(header.Value))).ToList();
        WptPipes.ApplyHeaders(headers, pipes);
        var status = WptPipes.GetStatus(pipes) ?? response.Status;
        var body = WptPipes.HasSubstitutions(pipes) ? WptServer.Substitute(response.Body, url) : response.Body;
        WptPipes.ApplyGzip(headers, pipes, body);
        if (!isRawMessage)
        {
            AddRequiredHeaders(headers);
        }

        StoreCookies(url, request, headers);

        // A response that never completes is aborted by the test
        if (response.Pending)
            return (null, TimeSpan.FromHours(1), null, null);

        // The document of a navigation is parsed as the parts of a trickle() pipe arrive; the other responses are delayed
        var isNavigation = request.Destination is RequestDestination.Document or RequestDestination.Iframe or RequestDestination.Frame;
        var delay = response.Delay;
        if (isNavigation && response.Chunks.Count == 0 && WptPipes.GetTrickleChunks(body, pipes) is var (firstPart, trickleChunks))
        {
            body = firstPart;
            response.Chunks.AddRange(trickleChunks);
        }
        else
        {
            delay += WptPipes.GetTrickleDelay(pipes) ?? TimeSpan.Zero;
        }
        if (response.NetworkError)
            return (null, delay, null, response);

        // The document of a navigation is parsed as its chunks arrive, a media resource is processed as they arrive, the
        // content of a template with a src attribute is parsed as it arrives, and an event stream is interpreted as its chunks
        // arrive (the library waits for the end of the body for the requests that are not the ones of an EventSource); the
        // other responses are complete after the delays of their chunks. A handler that runs code once its whole body was
        // sent (WptHandlerResponse.Completed) streams the body of the navigations of the object and embed elements too, so
        // that a client that stops reading it (e.g. a blocked download) is seen.
        var isContainerNavigation = request.Destination is RequestDestination.Object or RequestDestination.Embed && response.Completed is not null;
        if (response.Chunks.Count > 0 && (isNavigation || isContainerNavigation || request.Destination is RequestDestination.Audio or RequestDestination.Video || request.Initiator is HtmlTemplateElement))
            return (new DocumentResource(body) { Headers = headers, StatusCode = status, RemainingContentBytes = GetChunksAsync(response, repeatAfter: null, CancellationToken.None) }, delay, null, response);

        if (response.Chunks.Count > 0 && !request.IsSynchronous && HeaderList.ExtractMimeType(headers)?.Essence == "text/event-stream")
            return (new DocumentResource(body) { Headers = headers, StatusCode = status, StatusText = GetStatusText(url, status, response.StatusText), RemainingContentBytes = GetChunksAsync(response, response.ChunksRepeatAfter, CancellationToken.None) }, delay, null, response);

        // The body of fetch() is read as its chunks arrive. The connection is closed once, at the end of the body or when the
        // request is canceled (e.g. an aborted fetch whose body is not read)
        if (response.Chunks.Count > 0 && isFetch && request.StreamsResponseBody)
        {
            if (response.Closed is { } closed)
            {
                var closedOnce = 0;
                void Close()
                {
                    if (Interlocked.Exchange(ref closedOnce, 1) == 0)
                    {
                        closed();
                    }
                }

                response.Closed = Close;
                cancellationToken.Register(Close);
            }

            return (new DocumentResource(body)
            {
                StatusCode = status,
                StatusText = response.StatusText ?? WptReasonPhrase(status),
                Headers = response.Streamed ? headers : AddContentLength(headers, body.Length + response.Chunks.Sum(chunk => chunk.Data.Length)),
                RemainingContentBytes = GetChunksAsync(response, response.ChunksRepeatAfter, CancellationToken.None),
            }, delay, null, response);
        }

        // The other bodies arrive over time too, so that the time of the headers is observable (the library waits for the end
        // of the body; a body that waits for another request, e.g. a parser-blocking script, is complete once the other request
        // was received), except the bodies that are sent again, and the ones of a synchronous request of a window, which blocks
        // the thread that advances the clock
        if (response.Chunks.Count > 0 && response.ChunksRepeatAfter is null && !IsSynchronousWindowRequest(request))
        {
            return (new DocumentResource(body)
            {
                StatusCode = status,
                StatusText = isFetch ? GetStatusText(url, status, response.StatusText) : null,
                Headers = !isFetch || response.Streamed ? headers : AddContentLength(headers, body.Length + response.Chunks.Sum(chunk => chunk.Data.Length)),
                RemainingContentBytes = GetChunksAsync(response, repeatAfter: null, CancellationToken.None),
            }, delay, null, response);
        }

        foreach (var (chunkDelay, chunk) in response.Chunks)
        {
            delay += chunkDelay;
            body = [.. body, .. chunk];
        }

        if (response.ChunksError)
            return (null, delay, null, response);

        response.Completed?.Invoke();

        if (!isFetch)
            return (new DocumentResource(body) { Headers = headers, StatusCode = status }, delay, null, response);

        return (new DocumentResource(body)
        {
            StatusCode = status,
            StatusText = GetStatusText(url, status, response.StatusText),
            Headers = response.Streamed ? headers : AddContentLength(headers, body.Length),
        }, delay, null, response);
    }

    /// <summary>
    /// Loads the response of a request of fetch() or XMLHttpRequest, as the WPT server does: an emulated Python handler
    /// (see <see cref="WptPythonHandlers"/>) or a file of the test suite, with its status, its status message and its
    /// headers. The redirects are not followed (the library follows them). The responses of the handlers and the
    /// <c>pipe=trickle()</c> responses are delayed with the virtual clock, except for the synchronous requests of the windows.
    /// </summary>
    private ValueTask<DocumentResource?> LoadFetchResource(DocumentRequest request, CancellationToken cancellationToken)
    {
        var url = new Url(request.Url);
        if (!WptServer.IsHost(url))
            return ValueTask.FromResult<DocumentResource?>(null);

        var path = Uri.UnescapeDataString(url.Pathname);
        DocumentResource? resource;
        var delay = TimeSpan.Zero;
        if (WptPythonHandlers.IsHandler(url))
        {
            (resource, delay, var retryAfter, var handlerResponse) = RunHandler(url, request, isFetch: true, cancellationToken: cancellationToken);
            if (retryAfter is { } retry)
                return LoadPollingFetchResourceAsync(url, request, retry);

            // A response with interim responses, or whose headers wait for another request
            if (handlerResponse is { InterimResponses.Count: > 0 } or { HeadersCondition: not null })
                return LoadAfterInterimResponsesAsync(request, handlerResponse, resource, delay);
        }
        else
        {
            var file = WptPaths.GetFile(path);
            if (path == "/resources/WebIDLParser.js")
            {
                file = Path.Combine(WptPaths.Wpt, "resources", "webidl2", "lib", "webidl2.js");
            }

            if (Directory.Exists(file))
            {
                resource = GetDirectoryResource(url, path, file);
            }
            else if (File.Exists(file) && file.EndsWith(".asis", StringComparison.Ordinal))
            {
                // https://web-platform-tests.org/writing-tests/server-features.html#asis-files: a raw HTTP response
                resource = ParseRawResponse(File.ReadAllBytes(file));
            }
            else if (File.Exists(file))
            {
                var bytes = WptFiles.ReadAllBytes(file);
                if (WptServer.HasSubstitutions(url))
                {
                    bytes = WptServer.Substitute(bytes, url, GetRequestHeaders(url, request));
                }

                // The body of a file served with a content coding is decoded (see CreateResource)
                var fileResource = CreateResource(new DocumentResource(bytes), file, url, GetRequestHeaders(url, request));
                var body = fileResource.ContentBytes ?? bytes;
                var fileHeaders = AddContentLength(fileResource.Headers, body.Length);
                AddRequiredHeaders(fileHeaders);
                resource = new DocumentResource(body) { StatusCode = fileResource.StatusCode, StatusText = GetStatusText(url, fileResource.StatusCode), Headers = fileHeaders };
                StoreCookies(url, request, resource.Headers);

                // The body of a trickle() pipe arrives over time, except for a synchronous request of a window
                if (IsSynchronousWindowRequest(request))
                {
                    delay = WptPipes.GetTrickleDelay(WptPipes.Get(url)) ?? TimeSpan.Zero;
                }
                else
                {
                    resource = TrickleBody(url, resource);
                }
            }
            else if (GetWorkerWrapper(path, url) is { } wrapper)
            {
                // The script generated for a .any.js test run in a worker (e.g. fetched by the test with self.location.href)
                resource = wrapper;
            }
            else if (_test.Kind != WptTestKind.Html && path == new Url(_test.Url).Pathname)
            {
                // The page generated for a .any.js or .window.js test (e.g. fetched by the test with self.location.href)
                var body = Encoding.UTF8.GetBytes(GetTestHtml());
                resource = new DocumentResource(body) { Headers = [new("Content-Type", "text/html; charset=utf-8"), new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))] };
            }
            else if (GetGeneratedWindowPage(path, url) is { } generatedPage)
            {
                // The page that wptserve generates for another .window.js or .any.js file
                resource = generatedPage;
            }
            else
            {
                // wptserve returns a 404 page
                var body = "404 Not Found"u8.ToArray();
                resource = new DocumentResource(body) { StatusCode = 404, StatusText = "Not Found", Headers = [new("Content-Type", "text/plain"), new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))] };
            }
        }

        if (delay <= TimeSpan.Zero)
            return ValueTask.FromResult(resource);

        // A synchronous request of a window blocks the thread that advances the clock: the clock is advanced by the delay at once,
        // as the time the thread is blocked (the timers that become due run after the task). A synchronous request of a worker
        // blocks the thread of the worker only (the clock is advanced while it waits)
        if (IsSynchronousWindowRequest(request))
        {
            _clock.Advance(delay);
            return ValueTask.FromResult(resource);
        }

        // The delay of an asynchronous request of a worker is measured by the timers of the worker, so that it is ordered
        // with the other timers of the worker (e.g. the timeout of an XMLHttpRequest after a long task of the worker)
        var timerLoop = !request.IsSynchronous && DomEventLoop.CurrentWorkerLoop is { } workerLoop ? workerLoop : _eventLoop;
        var completion = new TaskCompletionSource<DocumentResource?>();
        cancellationToken.Register(() => completion.TrySetCanceled(cancellationToken));
        timerLoop.QueueTimer(delay, () => completion.TrySetResult(resource));
        return new ValueTask<DocumentResource?>(completion.Task);
    }

    /// <summary>The response of a handler of a request of fetch() or XMLHttpRequest that polls the stash (see <see cref="RunPollingHandlerAsync"/>).</summary>
    private async ValueTask<DocumentResource?> LoadPollingFetchResourceAsync(Url url, DocumentRequest request, TimeSpan retryAfter)
    {
        var (resource, delay, handlerResponse) = await RunPollingHandlerAsync(url, request, isFetch: true, retryAfter).ConfigureAwait(false);
        await WaitForHeadersAsync(request, handlerResponse, delay).ConfigureAwait(false);
        return resource;
    }

    /// <summary>The response of a handler of a request of fetch() or XMLHttpRequest that has interim responses, or whose headers wait for another request.</summary>
    private async ValueTask<DocumentResource?> LoadAfterInterimResponsesAsync(DocumentRequest request, WptHandlerResponse handlerResponse, DocumentResource? resource, TimeSpan delay)
    {
        await WaitForHeadersAsync(request, handlerResponse, delay).ConfigureAwait(false);
        return resource;
    }

    /// <summary>
    /// Runs a handler that polls the stash (<see cref="WptHandlerResponse.RetryAfter"/>) again after each delay it asks for,
    /// measured by the virtual clock, until it responds. A synchronous request of a window blocks the thread that advances the
    /// clock: the handler runs again at once.
    /// </summary>
    private async ValueTask<(DocumentResource? Resource, TimeSpan Delay, WptHandlerResponse? Response)> RunPollingHandlerAsync(Url url, DocumentRequest request, bool isFetch, TimeSpan retryAfter)
    {
        var elapsed = TimeSpan.Zero;
        while (true)
        {
            if (!IsSynchronousWindowRequest(request))
            {
                await DelayAsync(retryAfter).ConfigureAwait(false);
            }

            elapsed += retryAfter;
            var (resource, delay, next, response) = RunHandler(url, request, isFetch, elapsed);
            if (next is not { } nextRetry)
                return (resource, delay, response);

            retryAfter = nextRetry;
        }
    }

    /// <summary>Whether the request is a synchronous request of a window, which blocks the thread that advances the virtual clock.</summary>
    private bool IsSynchronousWindowRequest(DocumentRequest request) => request.IsSynchronous && Environment.CurrentManagedThreadId == _eventLoopThreadId;

    /// <summary>
    /// The response of wptserve to a request for a directory: a <c>301</c> redirect to the path with a trailing slash, or the
    /// listing of the directory (see <see cref="WptServer.GetDirectoryListing"/>).
    /// </summary>
    private static DocumentResource GetDirectoryResource(Url url, string path, string directory)
    {
        if (!path.EndsWith('/', StringComparison.Ordinal))
        {
            var location = url.Protocol + "//" + url.Host + url.Pathname + "/" + url.Search;
            return new DocumentResource(Array.Empty<byte>()) { StatusCode = 301, StatusText = GetStatusText(url, 301), Headers = [new("Location", location), new("Content-Length", "0")] };
        }

        var body = WptServer.GetDirectoryListing(path, directory);
        return new DocumentResource(body) { StatusText = GetStatusText(url, 200), Headers = [new("Content-Type", "text/html"), new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture))] };
    }

    /// <summary>
    /// Adds the headers that wptserve adds to the responses whose headers it writes (<c>ResponseWriter.end_headers()</c>):
    /// <c>Server</c> and <c>Date</c> (the time of the virtual clock), unless the response has them.
    /// </summary>
    private void AddRequiredHeaders(List<KeyValuePair<string, string>> headers)
    {
        if (!headers.Exists(header => header.Key.Equals("Server", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Add(new("Server", "BaseHTTP/0.6 Python/3.12.3"));
        }

        if (!headers.Exists(header => header.Key.Equals("Date", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Add(new("Date", Now.ToString("r", System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    private static List<KeyValuePair<string, string>> AddContentLength(IReadOnlyList<KeyValuePair<string, string>> headers, int length)
    {
        var result = new List<KeyValuePair<string, string>>(headers);
        if (!result.Exists(header => header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)))
        {
            result.Add(new("Content-Length", length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        return result;
    }

    /// <summary>Parses a raw HTTP/1.1 response (a <c>.asis</c> file): the status line, the headers and the body.</summary>
    private static DocumentResource? ParseRawResponse(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        var headerEnd = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var separatorLength = 4;
        if (headerEnd < 0)
        {
            headerEnd = text.IndexOf("\n\n", StringComparison.Ordinal);
            separatorLength = 2;
        }

        var head = headerEnd < 0 ? text : text[..headerEnd];
        var body = headerEnd < 0 ? [] : bytes.AsSpan(headerEnd + separatorLength).ToArray();
        var lines = head.Split('\n').Select(line => line.TrimEnd('\r')).ToArray();
        var statusLine = lines[0].Split(' ', 3);
        if (statusLine.Length < 2 || !int.TryParse(statusLine[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var status))
            return null;

        var headers = new List<KeyValuePair<string, string>>();
        foreach (var line in lines.Skip(1))
        {
            var index = line.IndexOf(':', StringComparison.Ordinal);
            if (index > 0)
            {
                headers.Add(new(line[..index], line[(index + 1)..]));
            }
        }

        return new DocumentResource(body) { StatusCode = status, StatusText = statusLine.Length > 2 ? statusLine[2] : "", Headers = headers };
    }

    /// <summary>
    /// The status message of a response of wptserve: the one set by the handler, else the reason phrase of the status. The
    /// responses of the HTTP/2 server have none (HTTP/2 has no reason phrase).
    /// </summary>
    private static string GetStatusText(Url url, int status, string? statusText = null) => WptServer.IsHttp2(url) ? "" : statusText ?? WptReasonPhrase(status);

    /// <summary>The reason phrases of wptserve (the responses of Python's http.server).</summary>
    private static string WptReasonPhrase(int status) => status switch
    {
        200 => "OK",
        201 => "Created",
        204 => "No Content",
        206 => "Partial Content",
        301 => "Moved Permanently",
        302 => "Found",
        303 => "See Other",
        304 => "Not Modified",
        307 => "Temporary Redirect",
        308 => "Permanent Redirect",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        500 => "Internal Server Error",
        _ => "",
    };

    /// <summary>
    /// Returns the response of a <c>.asis</c> file, which is the whole HTTP response (status line, headers and body), or null
    /// (a network error) when the file is not an HTTP response (https://web-platform-tests.org/writing-tests/server-features.html#asis-files).
    /// </summary>
    private static DocumentResource? LoadAsIs(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var text = Encoding.Latin1.GetString(bytes);
        var statusLine = Regex.Match(text, @"\AHTTP/1\.[01] (?<status>[0-9]{3})[^\n]*\n", RegexOptions.CultureInvariant | RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        if (!statusLine.Success)
            return null;

        var headers = new List<KeyValuePair<string, string>>();
        var index = statusLine.Length;
        while (index < text.Length)
        {
            var end = text.IndexOf('\n', index, StringComparison.Ordinal);
            var line = text[index..(end < 0 ? text.Length : end)].TrimEnd('\r');
            index = end < 0 ? text.Length : end + 1;
            if (line.Length == 0)
                break;

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                headers.Add(new(line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }
        }

        return new DocumentResource(bytes.AsMemory(index)) { Headers = headers, StatusCode = int.Parse(statusLine.Groups["status"].Value, System.Globalization.CultureInfo.InvariantCulture) };
    }

    /// <summary>Sets the status and the headers of a file of the test suite (see <see cref="GetHeaders"/>).</summary>
    private static DocumentResource CreateResource(DocumentResource resource, string file, Url url, IReadOnlyList<KeyValuePair<string, string>>? requestHeaders = null)
    {
        var headers = GetHeaders(file, url, requestHeaders);
        if (!headers.Exists(header => header.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)))
        {
            headers.Insert(0, new("Content-Type", GetContentType(file)));
        }

        // https://web-platform-tests.org/writing-tests/server-pipes.html#status
        var pipes = WptPipes.Get(url);
        var status = WptPipes.GetStatus(pipes) ?? 200;
        // The text of a resource is encoded only for a gzip() pipe, which sets the Content-Length of the compressed body
        if (pipes.Exists(pipe => pipe.Name == "gzip"))
        {
            WptPipes.ApplyGzip(headers, pipes, resource.Content is { } content ? System.Text.Encoding.UTF8.GetBytes(content) : resource.ContentBytes!.Value.Span);
        }

        // The body ends at the Content-Length of the .headers file (the connection is reused for the next response)
        if (resource.ContentBytes is { } servedBody && !pipes.Exists(pipe => pipe.Name == "gzip") && WptHttpMessage.ExtractLength(headers) is long contentLength and >= 0 && contentLength < servedBody.Length)
        {
            resource = new DocumentResource(servedBody[..(int)contentLength]);
        }

        // A file served with a content coding (e.g. foo.text.gz and its .headers file) is decoded by the network layer of a
        // browser: the Content-Length is the length of the encoded body
        if (resource.ContentBytes is { } encodedBody && !pipes.Exists(pipe => pipe.Name == "gzip") && HeaderList.Get(headers, "Content-Encoding") is { } contentEncoding && WptPipes.Decode(encodedBody.Span, contentEncoding) is { } decodedBody)
        {
            headers.RemoveAll(header => header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase));
            headers.Add(new("Content-Length", encodedBody.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            return new DocumentResource(decodedBody) { Headers = headers, StatusCode = status };
        }

        return resource.Content is { } text
            ? new DocumentResource(text) { Headers = headers, StatusCode = status }
            : new DocumentResource(resource.ContentBytes!.Value) { Headers = headers, StatusCode = status };
    }

    /// <summary>
    /// The .headers files of a file of the test suite, in the order in which wptserve concatenates their headers: the
    /// <c>__dir__.headers</c> files of its directory, then its own .headers files.
    /// </summary>
    private static IEnumerable<string> GetHeadersFiles(string file)
    {
        var directory = Path.GetDirectoryName(file)!;
        return new[] { Path.Combine(directory, "__dir__.headers"), Path.Combine(directory, "__dir__.sub.headers"), file + ".headers", Path.ChangeExtension(file, null) + ".sub.headers", file + ".sub.headers" }.Distinct(StringComparer.Ordinal);
    }

    /// <summary>
    /// Returns the headers of a file of the test suite: the ones of the .headers files (<see cref="GetHeadersFiles"/>) and of
    /// the <c>pipe=header()</c> query parameter (https://web-platform-tests.org/writing-tests/server-features.html#headers).
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="url">The URL of the request.</param>
    /// <param name="requestHeaders">The headers of the request, for the substitutions of the <c>.sub.headers</c> files (e.g. <c>{{header_or_default(Origin, *)}}</c>), or null when they are unknown.</param>
    private static List<KeyValuePair<string, string>> GetHeaders(string file, Url url, IReadOnlyList<KeyValuePair<string, string>>? requestHeaders = null)
    {
        var headers = new List<KeyValuePair<string, string>>();
        foreach (var headersFile in GetHeadersFiles(file))
        {
            if (WptFiles.ReadHeadersFile(headersFile) is not { } lines)
                continue;

            // The .sub.headers files get the substitutions (https://web-platform-tests.org/writing-tests/server-features.html#headers)
            if (headersFile.EndsWith(".sub.headers", StringComparison.Ordinal))
            {
                var variables = new Dictionary<string, string>(StringComparer.Ordinal);
                lines = [.. lines.Select(line => WptServer.Substitute(line, url, requestHeaders, escape: false, variables: variables))];
            }

            foreach (var line in lines)
            {
                var index = line.IndexOf(':', StringComparison.Ordinal);
                if (index > 0)
                {
                    headers.Add(new(line[..index].Trim(), line[(index + 1)..].Trim()));
                }
            }
        }

        // https://web-platform-tests.org/writing-tests/server-pipes.html#header
        WptPipes.ApplyHeaders(headers, WptPipes.Get(url));

        return headers;
    }

    private static string GetContentType(string file)
    {
        string? contentType = null;
        foreach (var headersFile in GetHeadersFiles(file).Where(headersFile => !headersFile.EndsWith(".sub.headers", StringComparison.Ordinal)))
        {
            if (WptFiles.ReadHeadersFile(headersFile) is not { } lines)
                continue;

            foreach (var line in lines)
            {
                var index = line.IndexOf(':', StringComparison.Ordinal);
                if (index > 0 && line[..index].Trim().Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                {
                    contentType = line[(index + 1)..].Trim();
                }
            }
        }

        if (contentType is not null)
            return contentType;

        return Path.GetExtension(file).ToLowerInvariant() switch
        {
            ".html" or ".htm" => "text/html",
            ".xhtml" or ".xht" => "application/xhtml+xml",
            ".xml" => "application/xml",
            ".svg" => "image/svg+xml",
            ".txt" => "text/plain",
            ".js" or ".mjs" => "text/javascript",
            ".css" => "text/css",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            ".ico" => "image/x-icon",
            ".avif" => "image/avif",
            ".jxl" => "image/jxl",
            ".json" => "application/json",
            ".wasm" => "application/wasm",
            ".webm" => "video/webm",
            ".mp4" or ".m4v" => "video/mp4",
            ".m4a" => "audio/mp4",
            ".ogv" => "video/ogg",
            ".oga" or ".opus" => "audio/ogg",
            ".ogg" => "application/ogg",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/x-wav",
            ".flac" => "audio/flac",
            ".vtt" => "text/vtt",
            ".event_stream" => "text/event-stream",
            _ => "application/octet-stream",
        };
    }

    private string GetTestHtml()
    {
        if (_test.Kind == WptTestKind.Html)
            return File.ReadAllText(_test.FilePath);

        if (!_test.IsWorker)
            return GetWindowWrapperHtml(_test.FilePath, _test.RelativePath, _test.Kind == WptTestKind.AnyJs);

        // https://web-platform-tests.org/writing-tests/testharness.html#multi-global-tests
        var meta = WptTestDiscovery.ParseMeta(File.ReadAllText(_test.FilePath));
        var html = new StringBuilder();
        html.Append("<!doctype html>\n<meta charset=utf-8>\n");
        if (meta.Find(m => m.Key == "title") is { Value: { } title })
        {
            html.Append("<title>").Append(System.Net.WebUtility.HtmlEncode(title)).Append("</title>\n");
        }

        if (meta.Exists(m => m.Key == "timeout" && m.Value == "long"))
        {
            html.Append("<meta name=timeout content=long>\n");
        }

        // The tests of a worker are run by the worker, and their results are sent to the page (the wrappers of wptserve,
        // https://github.com/web-platform-tests/wpt/blob/master/tools/serve/serve.py)
        var workerUrl = JavaScriptString("/" + GetWorkerScriptPath() + _test.Variant);
        var worker = _test.Kind switch
        {
            WptTestKind.AnyJsDedicatedWorkerModule => $"new Worker({workerUrl}, {{ type: 'module' }})",
            WptTestKind.AnyJsSharedWorker => $"new SharedWorker({workerUrl})",
            WptTestKind.AnyJsSharedWorkerModule => $"new SharedWorker({workerUrl}, {{ type: 'module' }})",
            _ => $"new Worker({workerUrl})",
        };
        html.Append("<script src=\"/resources/testharness.js\"></script>\n<script src=\"/resources/testharnessreport.js\"></script>\n<div id=log></div>\n");
        if (_test.Kind is WptTestKind.AnyJsServiceWorker or WptTestKind.AnyJsServiceWorkerModule)
        {
            // The service worker is registered for a scope without clients, after the registration of a previous run is removed
            var options = _test.Kind == WptTestKind.AnyJsServiceWorkerModule ? "{ scope, type: 'module' }" : "{ scope }";
            html.Append("<script>\n(async function() {\n  const scope = 'does/not/exist';\n  let reg = await navigator.serviceWorker.getRegistration(scope);\n  if (reg) await reg.unregister();\n");
            html.Append("  reg = await navigator.serviceWorker.register(").Append(workerUrl).Append(", ").Append(options).Append(");\n  fetch_tests_from_worker(reg.installing);\n})();\n</script>\n");
            return html.ToString();
        }

        html.Append("<script>\nfetch_tests_from_worker(").Append(worker).Append(");\n</script>\n");
        return html.ToString();
    }

    /// <summary>
    /// The page that wptserve generates for a <c>.window.js</c> file, or for the window variant of a <c>.any.js</c> file
    /// (https://web-platform-tests.org/writing-tests/testharness.html#multi-global-tests): its <c>META</c> title, timeout and
    /// scripts, then the file.
    /// </summary>
    private static string GetWindowWrapperHtml(string filePath, string relativePath, bool isAnyJs)
    {
        var meta = WptTestDiscovery.ParseMeta(File.ReadAllText(filePath));
        var html = new StringBuilder();
        html.Append("<!doctype html>\n<meta charset=utf-8>\n");
        if (meta.Find(m => m.Key == "title") is { Value: { } title })
        {
            html.Append("<title>").Append(System.Net.WebUtility.HtmlEncode(title)).Append("</title>\n");
        }

        if (meta.Exists(m => m.Key == "timeout" && m.Value == "long"))
        {
            html.Append("<meta name=timeout content=long>\n");
        }

        if (isAnyJs)
        {
            html.Append("<script>self.GLOBAL = { isWindow: function() { return true; }, isWorker: function() { return false; }, isShadowRealm: function() { return false; } };</script>\n");
        }

        html.Append("<script src=\"/resources/testharness.js\"></script>\n<script src=\"/resources/testharnessreport.js\"></script>\n");
        foreach (var script in meta.Where(m => m.Key == "script"))
        {
            html.Append("<script src=\"").Append(script.Value).Append("\"></script>\n");
        }

        html.Append("<div id=log></div>\n<script src=\"/").Append(relativePath).Append("\"></script>\n");
        return html.ToString();
    }

    /// <summary>
    /// The page that wptserve generates for the <c>.window.html</c> or <c>.any.html</c> URL of a <c>.window.js</c> or
    /// <c>.any.js</c> file that exists (a test, or a resource of a test), with the headers of the <c>.headers</c> files of the
    /// file, or null.
    /// </summary>
    private DocumentResource? GetGeneratedWindowPage(string path, Url url)
    {
        if (!path.EndsWith(".window.html", StringComparison.Ordinal) && !path.EndsWith(".any.html", StringComparison.Ordinal))
            return null;

        var relativePath = path.TrimStart('/')[..^".html".Length] + ".js";
        var file = WptPaths.GetFile(relativePath);
        if (!File.Exists(file))
            return null;

        var body = Encoding.UTF8.GetBytes(GetWindowWrapperHtml(file, relativePath, isAnyJs: path.EndsWith(".any.html", StringComparison.Ordinal)));
        return new DocumentResource(body) { Headers = [new("Content-Type", "text/html; charset=utf-8"), new("Content-Length", body.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)), .. GetHeaders(file, url)] };
    }

    /// <summary>The path of the script of the worker of the test: the <c>.worker.js</c> file, or the wrapper of the <c>.any.js</c> file.</summary>
    private string GetWorkerScriptPath() => _test.Kind switch
    {
        WptTestKind.WorkerJs => _test.RelativePath,
        WptTestKind.AnyJsDedicatedWorkerModule or WptTestKind.AnyJsSharedWorkerModule or WptTestKind.AnyJsServiceWorkerModule => _test.RelativePath[..^".any.js".Length] + ".any.worker-module.js",
        _ => _test.RelativePath[..^".any.js".Length] + ".any.worker.js",
    };

    /// <summary>
    /// The wrapper of a <c>.any.js</c> test run in a worker (<c>.any.worker.js</c> or <c>.any.worker-module.js</c>), as
    /// served by wptserve: the harness, the scripts of the META comments and the test, then <c>done()</c>, with the headers
    /// of the .headers files of the test file. Returns null when the path is not the wrapper of a test file.
    /// </summary>
    private static DocumentResource? GetWorkerWrapper(string path, Url url)
    {
        var isModule = path.EndsWith(".any.worker-module.js", StringComparison.Ordinal);
        if (!isModule && !path.EndsWith(".any.worker.js", StringComparison.Ordinal))
            return null;

        var testPath = path[..^(isModule ? ".any.worker-module.js" : ".any.worker.js").Length] + ".any.js";
        var file = WptPaths.GetFile(testPath);
        if (!File.Exists(file))
            return null;

        var meta = WptTestDiscovery.ParseMeta(File.ReadAllText(file));
        var script = new StringBuilder();
        if (meta.Find(m => m.Key == "title") is { Value: { } title })
        {
            script.Append("self.META_TITLE = ").Append(JavaScriptString(title)).Append(";\n");
        }

        script.Append("self.GLOBAL = { isWindow: function() { return false; }, isWorker: function() { return true; }, isShadowRealm: function() { return false; } };\n");
        var import = isModule ? "import " : "importScripts(";
        var end = isModule ? ";\n" : ");\n";
        script.Append(import).Append(JavaScriptString("/resources/testharness.js")).Append(end);
        foreach (var item in meta.Where(m => m.Key == "script"))
        {
            script.Append(import).Append(JavaScriptString(item.Value)).Append(end);
        }

        script.Append(import).Append(JavaScriptString(testPath)).Append(end);
        script.Append("done();\n");
        return new DocumentResource(script.ToString()) { Headers = [new("Content-Type", "text/javascript"), .. GetHeaders(file, url)] };
    }

    private static string JavaScriptString(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    /// <summary>
    /// The cookies of the test driver (https://w3c.github.io/webdriver/#get-all-cookies): the associated cookies of the
    /// active document (the cookies its URL would receive in a same-site request, including the HttpOnly cookies), as the
    /// JSON array of the serialized cookies (https://w3c.github.io/webdriver/#dfn-serialized-cookie), optionally only the
    /// cookies with a name.
    /// </summary>
    private string GetWebDriverCookies(Document document, string? name)
    {
        var context = CookieContexts.ForWebDriver(document);
        var cookies = new List<Dictionary<string, object>>();
        foreach (var cookie in _cookieJar.Retrieve(context, updateAccessTime: false))
        {
            var cookieName = Infra.InfraString.Utf8DecodeWithoutBom(cookie.Name);
            if (name is not null && cookieName != name)
                continue;

            var serialized = new Dictionary<string, object>
            {
                ["name"] = cookieName,
                ["value"] = Infra.InfraString.Utf8DecodeWithoutBom(cookie.Value),
                ["path"] = cookie.Path,
                ["domain"] = cookie.Domain,
                ["secure"] = cookie.SecureOnly,
                ["httpOnly"] = cookie.HttpOnly,
                ["sameSite"] = cookie.SameSite switch { CookieSameSite.None => "None", CookieSameSite.Strict => "Strict", _ => "Lax" },
            };
            if (cookie.ExpiryTime is { } expiry)
            {
                serialized["expiry"] = expiry.ToUnixTimeSeconds();
            }

            cookies.Add(serialized);
        }

        return JsonSerializer.Serialize(cookies);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Global object
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>Defines <c>TestUtils.gc()</c> in a realm (see <see cref="SetupGlobals"/>).</summary>
    private static void DefineTestUtils<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm)
        where TAdapter : struct, IJsAdapter<TValue>
        where TValue : class
    {
        var adapter = realm.Adapter;
        var testUtils = realm.CreateObject();
        adapter.DefineOwnProperty(testUtils, adapter.FromString("gc"), JsPropertyDescriptor<TValue>.Data(adapter.CreateFunction("gc", 0, (_, _) =>
        {
            var collected = new TaskCompletionSource();
            realm.GlobalScope.QueueGlobalTask(() =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                collected.SetResult();
            });
            return realm.ToPromise(collected.Task);
        }), writable: true, enumerable: true, configurable: true));
        adapter.DefineOwnProperty(realm.Global, adapter.FromString("TestUtils"), JsPropertyDescriptor<TValue>.Data(testUtils, writable: true, enumerable: false, configurable: true));
    }

    /// <summary>
    /// Calls <paramref name="completion"/> once the browsing context has a new active document (not <paramref name="previous"/>)
    /// that is completely loaded, checked at each millisecond of the virtual clock, or with an error after <paramref name="timeout"/>.
    /// </summary>
    private void WaitForLoad(BrowsingContext browsingContext, Document previous, Action<string?> completion, TimeSpan timeout)
    {
        if (browsingContext.IsDestroyed)
        {
            completion("no such window");
            return;
        }

        if (!ReferenceEquals(browsingContext.Document, previous) && browsingContext.Document.CompletelyLoaded)
        {
            completion(null);
            return;
        }

        if (timeout <= TimeSpan.Zero)
        {
            completion("timeout: the document was not loaded");
            return;
        }

        var interval = TimeSpan.FromMilliseconds(1);
        _eventLoop.QueueTimer(interval, () => QueueTask(() => WaitForLoad(browsingContext, previous, completion, timeout - interval)));
    }

    /// <summary>Returns the file name of the runner's replacement of a mock of Chromium used by the test, or null.</summary>
    private string? GetChromiumMock()
    {
        foreach (var (directory, mock) in ChromiumMocks)
        {
            if (_test.RelativePath.StartsWith(directory, StringComparison.Ordinal))
                return mock;
        }

        return null;
    }

    /// <summary>Defines MojoInterfaceInterceptor and the functions of the replacements of the mocks of Chromium (ChromiumMocks).</summary>
    private void DefineChromiumMockApi<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm)
        where TAdapter : struct, IJsAdapter<TValue>
        where TValue : class
    {
        var adapter = realm.Adapter;

        void Define(string name, int length, JsHostFunction<TValue> function)
            => adapter.DefineOwnProperty(realm.Global, adapter.FromString(name), JsPropertyDescriptor<TValue>.Data(adapter.CreateFunction(name, length, function), writable: true, enumerable: false, configurable: true));

        realm.EvaluateBuiltIn("Object.defineProperty(self, 'MojoInterfaceInterceptor', { value: class MojoInterfaceInterceptor {}, writable: true, enumerable: false, configurable: true });");

        // Runner/mock-battery-monitor.js: the times are in seconds (infinite when unknown)
        Define("__wpt_battery_set", 4, (_, args) =>
        {
            static TimeSpan? ToTime(double seconds) => double.IsFinite(seconds) ? TimeSpan.FromSeconds(seconds) : null;

            _battery.Status = new BatteryStatus
            {
                Charging = adapter.ToBoolean(args[0]),
                ChargingTime = ToTime(adapter.ToNumber(args[1])),
                DischargingTime = ToTime(adapter.ToNumber(args[2])),
                Level = adapter.ToNumber(args[3]),
            };
            return adapter.Undefined;
        });

        // Runner/mock-idle-detection.js: an idle user is idle whatever the threshold of the detector (the last interaction is
        // as old as possible)
        Define("__wpt_idle_set", 2, (_, args) =>
        {
            _idle.Status = new IdleStatus
            {
                LastInteractionTime = adapter.ToBoolean(args[0]) ? DateTimeOffset.MinValue : null,
                IsScreenLocked = adapter.ToBoolean(args[1]),
            };
            return adapter.Undefined;
        });

        // Runner/mock-imagecapture.js: the state of the mock and the options of setPhotoOptions(), as JSON
        Define("__wpt_imagecapture_reset", 1, (_, args) =>
        {
            _imageCapture.Reset(realm.IsNullOrUndefined(args[0]) ? null : adapter.ToString(args[0]));
            return adapter.Undefined;
        });
        Define("__wpt_imagecapture_state", 0, (_, _) => adapter.FromString(_imageCapture.GetState()));
        Define("__wpt_imagecapture_set", 2, (_, args) =>
        {
            _imageCapture.SetStateMember(adapter.ToString(args[0]), realm.IsNullOrUndefined(args[1]) ? null : adapter.ToString(args[1]));
            return adapter.Undefined;
        });
        Define("__wpt_imagecapture_options", 0, (_, _) => _imageCapture.GetOptions() is { } options ? adapter.FromString(options) : adapter.Null);

        // Runner/nfc-mock.js
        _nfc.DefineTestApi(realm);
    }

    /// <summary>Initializes the global object of a realm with the functions the test runner provides (it runs in the realm).</summary>
    internal void SetupGlobals<TAdapter, TValue>(WebIdlRealm<TAdapter, TValue> realm)
        where TAdapter : struct, IJsAdapter<TValue>
        where TValue : class
    {
        // TestUtils.gc() (https://testutils.spec.whatwg.org/#dom-testutils-gc), which /common/gc.js uses when it exists: a full
        // blocking collection, after which the finalizers ran, so the FinalizationRegistry cleanups of the collected targets
        // are queued. Without it, gc.js only allocates garbage, and whether .NET collects anything depends on the timing. The
        // collection runs in a task, once the script that called gc() has returned: the frames of the running script may
        // still reference the objects it dropped. It is only defined for the tests of the weak references, which depend on
        // it: a full collection of the process that runs the whole suite (gigabytes of heap) is slow, and other tests call
        // gc() many times (e.g. 100 times in media-elements/crashtests/no-blocking-loads-gc-crash.html)
        if (_test.RelativePath.StartsWith("js/builtins/weakrefs/", StringComparison.Ordinal))
        {
            DefineTestUtils(realm);
        }

        // The WebUSB Testing API, in the windows and the workers of the WebUSB tests (the polyfill of Chromium needs MojoJS)
        if (_test.RelativePath.StartsWith("webusb/", StringComparison.Ordinal))
        {
            _usb.DefineTestApi(realm, WebUsbTestScript.Value);
        }

        // The WebContactsTest class of the Contact Picker tests (the mock of Chromium needs MojoJS)
        if (_test.RelativePath.StartsWith("contacts/", StringComparison.Ordinal) && realm.Window is not null)
        {
            _contacts.DefineTestApi(realm);
        }

        // The mocks of Chromium that the runner replaces (ChromiumMocks)
        if (GetChromiumMock() is not null && realm.Window is not null)
        {
            DefineChromiumMockApi(realm);
        }

        // The legacy Web Bluetooth Testing API of Chromium (navigator.bluetooth.test, on MojoJS), which bluetooth_test() of
        // /bluetooth/resources/bluetooth-test.js requires: the permissions policy tests only check, after the test, that the
        // fake responses were consumed (there is none, they do not simulate devices)
        if (_test.RelativePath.StartsWith("permissions-policy/", StringComparison.Ordinal) && _test.RelativePath.Contains("bluetooth", StringComparison.Ordinal))
        {
            realm.EvaluateBuiltIn("if (self.navigator && navigator.bluetooth) Object.defineProperty(navigator.bluetooth, 'test', { value: { allResponsesConsumed: () => Promise.resolve(true) }, writable: true, enumerable: false, configurable: true });");
        }

        // The tests of the workers communicate with the test page by messages (fetch_tests_from_worker)
        if (realm.Window is null)
            return;

        var adapter = realm.Adapter;

        // The functions are not enumerable: the tests that enumerate the properties of a window (e.g. to call each method
        // with another this value) must not see them
        void Define(string name, int length, JsHostFunction<TValue> function)
            => adapter.DefineOwnProperty(realm.Global, adapter.FromString(name), JsPropertyDescriptor<TValue>.Data(adapter.CreateFunction(name, length, function), writable: true, enumerable: false, configurable: true));

        Define("__wpt_report", 1, (_, args) =>
        {
            // Only the test page reports the results (the documents of the iframes may include testharness.js)
            if (ReferenceEquals(realm.Window, _document?.RelevantWindow))
            {
                OnReport(adapter.ToString(args[0]));
            }

            return adapter.Undefined;
        });
        // The bluetooth module of WebDriver BiDi (test_driver.bidi.bluetooth): __wpt_bluetooth and __wpt_bluetooth_dispatcher
        _bluetooth.DefineTestApi(realm, QueueTask);

        Define("__wpt_bidi_log_dispatcher", 1, (_, args) =>
        {
            // The function of testdriver-vendor.js that emits the WebDriver BiDi log.entryAdded events of the realm
            var dispatch = args[0];
            _consoleListeners.AddOrUpdate(realm.GlobalScope, message => realm.Run(() =>
            {
                var values = new TValue[message.Arguments.Count];
                for (var i = 0; i < values.Length; i++)
                {
                    values[i] = realm.ToJs(message.Arguments[i]);
                }

                var level = message.Level switch
                {
                    ConsoleMessageLevel.Debug => "debug",
                    ConsoleMessageLevel.Warning => "warn",
                    ConsoleMessageLevel.Error => "error",
                    _ => "info",
                };
                return adapter.Call(dispatch, adapter.Undefined, [adapter.FromString(message.Method), adapter.FromString(level), adapter.FromString(message.Text), adapter.CreateArray(values)]);
            }));
            return adapter.Undefined;
        });
        // The functions of a promise of testdriver-vendor.js, called from a task of the event loop
        Action<string?> CreateCompletion(TValue resolve, TValue reject) => error => realm.Run(() =>
            error is null ? adapter.Call(resolve, adapter.Undefined, []) : adapter.Call(reject, adapter.Undefined, [adapter.FromString(error)]));

        Define("__wpt_click", 5, (_, args) =>
        {
            var element = realm.ToInterface<Element>(args[0], "Element");
            var (x, y) = (adapter.ToNumber(args[1]), adapter.ToNumber(args[2]));
            var sequence = new WptActionSequence(realm.Window);
            sequence.Add(0, () => WptTestDriver.Click(element, x, y));
            sequence.Run(CreateCompletion(args[3], args[4]));
            return adapter.Undefined;
        });

        // The action sequences of the realm that are being built (see testdriver-vendor.js)
        var sequences = new Dictionary<int, WptActionSequence>();
        WptActionSequence GetSequence(TValue id) => sequences[(int)adapter.ToNumber(id)];

        // The origin of an action: an element, "pointer" (a string), or the viewport (null)
        object? GetOrigin(TValue value)
        {
            if (adapter.IsObject(value))
                return new WptElementOrigin(realm.ToInterface<Element>(value, "Element"));

            return adapter.ToString(value) == "pointer" ? "pointer" : null;
        }

        Define("__wpt_actions_create", 1, (_, args) =>
        {
            var id = sequences.Count == 0 ? 1 : sequences.Keys.Max() + 1;
            sequences.Add(id, new WptActionSequence(realm.ToInterface<Window>(args[0], "Window"), releaseActions: true));
            return adapter.FromNumber(id);
        });
        Define("__wpt_actions_pause", 3, (_, args) =>
        {
            GetSequence(args[0]).AddDuration((int)adapter.ToNumber(args[1]), adapter.ToNumber(args[2]));
            return adapter.Undefined;
        });
        Define("__wpt_actions_pointer", 11, (_, args) =>
        {
            // (sequence, tick, source id, pointer type, action type, origin, x, y, button, properties, duration of a move)
            var sequence = GetSequence(args[0]);
            var (sourceId, pointerType, type, origin) = (adapter.ToString(args[2]), adapter.ToString(args[3]), adapter.ToString(args[4]), GetOrigin(args[5]));
            var (x, y, button) = (adapter.ToNumber(args[6]), adapter.ToNumber(args[7]), (int)adapter.ToNumber(args[8]));
            var properties = WptTestDriver.ParsePointerProperties(adapter.ToString(args[9]));
            var duration = args.Length > 10 ? adapter.ToNumber(args[10]) : 0;
            Action<Action<double>>? interpolate = duration > 0 ? step => sequence.AddMove(step, duration) : null;
            sequence.Add((int)adapter.ToNumber(args[1]), () => WptTestDriver.PointerAction(sequence.Context, sourceId, pointerType, type, origin, x, y, button, properties, interpolate));
            return adapter.Undefined;
        });
        Define("__wpt_actions_wheel", 7, (_, args) =>
        {
            var sequence = GetSequence(args[0]);
            var origin = GetOrigin(args[2]);
            var (x, y, deltaX, deltaY) = (adapter.ToNumber(args[3]), adapter.ToNumber(args[4]), adapter.ToNumber(args[5]), adapter.ToNumber(args[6]));
            sequence.Add((int)adapter.ToNumber(args[1]), () => WptTestDriver.WheelAction(sequence.Context, origin, x, y, deltaX, deltaY));
            return adapter.Undefined;
        });
        Define("__wpt_actions_key", 4, (_, args) =>
        {
            // The keys are dispatched to the focused element (the driver retargets the events from the body to the focused element)
            var sequence = GetSequence(args[0]);
            var (type, value) = (adapter.ToString(args[2]), adapter.ToString(args[3]));
            sequence.Add((int)adapter.ToNumber(args[1]), () => WptTestDriver.KeyAction(sequence.Context, type, value));
            return adapter.Undefined;
        });
        Define("__wpt_actions_run", 3, (_, args) =>
        {
            var id = (int)adapter.ToNumber(args[0]);
            var sequence = sequences[id];
            sequences.Remove(id);
            sequence.Run(CreateCompletion(args[1], args[2]));
            return adapter.Undefined;
        });
        Define("__wpt_send_keys", 2, (_, args) =>
        {
            WptTestDriver.SendKeys(realm.ToInterface<Element>(args[0], "Element"), adapter.ToString(args[1]));
            return adapter.Undefined;
        });
        Define("__wpt_set_window_visibility", 2, (_, args) =>
        {
            // The window of the top-level browsing context is minimized or restored (see testdriver-vendor.js)
            if (realm.ToInterface<Window>(args[0], "Window").BrowsingContext is { } browsingContext)
            {
                browsingContext.IsVisible = adapter.ToBoolean(args[1]);
            }

            return adapter.Undefined;
        });
        Define("__wpt_set_window_rect", 6, (_, args) =>
        {
            // Set Window Rect (https://w3c.github.io/webdriver/#set-window-rect): the client window of the top-level browsing
            // context is moved and resized (the values that are null do not change), and the command completes after the
            // rendering update that fires the resize event
            var browsingContext = realm.ToInterface<Window>(args[0], "Window").BrowsingContext?.Top;
            int? GetValue(TValue value) => adapter.IsNull(value) || adapter.IsUndefined(value) ? null : (int)adapter.ToNumber(value);
            var (x, y, width, height) = (GetValue(args[1]), GetValue(args[2]), GetValue(args[3]), GetValue(args[4]));
            var completion = CreateCompletion(args[5], args[5]);
            QueueTask(() =>
            {
                if (browsingContext is not null)
                {
                    browsingContext.IsVisible = true;
                    if (x is not null || y is not null)
                    {
                        browsingContext.MoveClientWindow(x ?? browsingContext.ClientWindowLeft, y ?? browsingContext.ClientWindowTop);
                    }

                    if (width is not null || height is not null)
                    {
                        var window = browsingContext.Document.DefaultView;
                        browsingContext.ResizeClientWindow(width ?? window?.OuterWidth ?? 0, height ?? window?.OuterHeight ?? 0);
                    }
                }

                QueueTask(() => QueueTask(() => completion(null)));
            });

            return adapter.Undefined;
        });
        Define("__wpt_set_viewport_override", 2, (_, args) =>
        {
            // The overrides of the WebDriver BiDi commands (see testdriver-vendor.js), set after the tasks that are already queued:
            // the command completes once the documents ran a rendering update with the new viewport
            using var json = JsonDocument.Parse(adapter.ToString(args[0]));
            _viewportOverrides.Apply(json.RootElement);
            var completion = CreateCompletion(args[1], args[1]);
            QueueTask(() =>
            {
                if (realm.Window.BrowsingContext is { } browsingContext)
                {
                    browsingContext.Top.Viewport = _viewportOverrides.Create(browsingContext.Top.Options.Viewport ?? ViewportOptions.Default);
                }

                QueueTask(() => completion(null));
            });
            return adapter.Undefined;
        });
        Define("__wpt_create_window", 2, (_, args) =>
        {
            // New Window (https://w3c.github.io/webdriver/#new-window): a top-level browsing context without opener, in the
            // event loop of the test, created after the tasks that are already queued
            var completion = CreateCompletion(args[0], args[1]);
            var resolve = args[0];
            QueueTask(() =>
            {
                if (realm.Window.BrowsingContext is not { } browsingContext)
                {
                    completion("no such window");
                    return;
                }

                var handle = Guid.NewGuid().ToString("D");
                _windowHandles[handle] = browsingContext.CreateAuxiliaryBrowsingContext("", opener: null);
                realm.Run(() => adapter.Call(resolve, adapter.Undefined, [adapter.FromString(handle)]));
            });
            return adapter.Undefined;
        });
        Define("__wpt_navigate", 4, (_, args) =>
        {
            // Navigate To and Refresh (https://w3c.github.io/webdriver/#navigation): the context is a window handle or a
            // WindowProxy; a null URL reloads the document. The command completes once the new document is completely loaded.
            var url = realm.IsNullOrUndefined(args[1]) ? null : adapter.ToString(args[1]);
            var completion = CreateCompletion(args[2], args[3]);
            BrowsingContext? target = adapter.IsString(args[0])
                ? _windowHandles.GetValueOrDefault(adapter.ToString(args[0]))
                : realm.ToInterface<Window>(args[0], "Window").BrowsingContext;
            if (target is null || target.IsDestroyed)
            {
                completion("no such window");
                return adapter.Undefined;
            }

            QueueTask(() =>
            {
                var document = target.Document;
                if (url is null)
                {
                    target.Reload();
                }
                else
                {
                    target.Navigate(url);
                }

                WaitForLoad(target, document, completion, TimeSpan.FromSeconds(30));
            });
            return adapter.Undefined;
        });
        Define("__wpt_freeze", 2, (_, args) =>
        {
            // The top-level browsing context is frozen, as by the Chromium driver (Page.setWebLifecycleState)
            var completion = CreateCompletion(args[1], args[1]);
            if (realm.ToInterface<Window>(args[0], "Window").BrowsingContext is { } browsingContext)
            {
                browsingContext.IsFrozen = true;
            }

            completion(null);
            return adapter.Undefined;
        });
        Define("__wpt_set_geolocation_override", 10, (_, args) =>
        {
            // The override is set after the tasks that are already queued, as a WebDriver command
            var hasCoordinates = adapter.ToBoolean(args[0]);
            var isError = adapter.ToBoolean(args[8]);
            double? Optional(TValue value) => adapter.ToNumber(value) is var number && double.IsNaN(number) ? null : number;
            var position = hasCoordinates
                ? new GeolocationReading(adapter.ToNumber(args[1]), adapter.ToNumber(args[2]), adapter.ToNumber(args[3])) { Altitude = Optional(args[4]), AltitudeAccuracy = Optional(args[5]), Heading = Optional(args[6]), Speed = Optional(args[7]) }
                : isError ? null : DefaultGeolocationPosition;
            var completion = CreateCompletion(args[9], args[9]);
            QueueTask(() =>
            {
                _geolocation.Position = position;
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_set_rph_registration_mode", 4, (_, args) =>
        {
            // Set RPH Registration Mode: as a WebDriver command, the mode is set after the tasks that are already queued
            var window = realm.ToInterface<Window>(args[0], "Window");
            ProtocolHandlerAutomationMode? mode = adapter.ToString(args[1]) switch
            {
                "none" => ProtocolHandlerAutomationMode.None,
                "autoAccept" => ProtocolHandlerAutomationMode.AutoAccept,
                "autoReject" => ProtocolHandlerAutomationMode.AutoReject,
                _ => null,
            };
            var completion = CreateCompletion(args[2], args[3]);
            QueueTask(() =>
            {
                if (mode is not { } value)
                {
                    completion("invalid argument: the mode must be none, autoAccept or autoReject");
                    return;
                }

                window.Document.ProtocolHandlerAutomationMode = value;
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_set_screen_orientation_override", 4, (_, args) =>
        {
            // emulation.setScreenOrientationOverride: as a WebDriver command, the override is set after the tasks that are already
            // queued, and the command completes once the documents ran their screen orientation change steps (queued by the provider)
            var hasOverride = adapter.ToBoolean(args[0]);
            var natural = adapter.ToString(args[1]) == "portrait" ? OrientationType.PortraitPrimary : OrientationType.LandscapePrimary;
            OrientationType? type = adapter.ToString(args[2]) switch
            {
                "portrait-primary" => OrientationType.PortraitPrimary,
                "portrait-secondary" => OrientationType.PortraitSecondary,
                "landscape-primary" => OrientationType.LandscapePrimary,
                "landscape-secondary" => OrientationType.LandscapeSecondary,
                _ => null,
            };
            var completion = CreateCompletion(args[3], args[3]);
            QueueTask(() =>
            {
                if (hasOverride && type is { } overrideType)
                {
                    _screenOrientation.SetOrientationOverride(natural, overrideType);
                }
                else
                {
                    _screenOrientation.ClearOrientationOverride();
                }

                // The screen orientation change steps run in a task queued by the provider, which queues the task that updates
                // the attributes of the ScreenOrientation objects: the command completes after it
                QueueTask(() => QueueTask(() => completion(null)));
            });
            return adapter.Undefined;
        });
        Define("__wpt_global_privacy_control", 2, (_, args) =>
        {
            // As a WebDriver command, the value is set after the tasks that are already queued
            bool? value = adapter.IsUndefined(args[0]) ? null : adapter.ToBoolean(args[0]);
            var resolve = args[1];
            QueueTask(() =>
            {
                if (value is { } enabled)
                {
                    _globalPrivacyControl = enabled;
                }

                realm.Run(() => adapter.Call(resolve, adapter.Undefined, [adapter.FromBoolean(_globalPrivacyControl)]));
            });
            return adapter.Undefined;
        });
        // https://w3c.github.io/compute-pressure/#create-virtual-pressure-source: a source that is supported or not, without sample
        Define("__wpt_create_virtual_pressure_source", 4, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var supported = adapter.ToBoolean(args[1]);
            var completion = CreateCompletion(args[2], args[3]);
            QueueTask(() =>
            {
                if (ParsePressureSource(type) is not { } source || !_virtualPressureSources.Add(source))
                {
                    completion("invalid argument");
                    return;
                }

                _pressureSources.SetSupported(source, supported);
                _pressureSources.SetSample(source, sample: null);
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_update_virtual_pressure_source", 5, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var state = adapter.ToString(args[1]);
            var estimate = adapter.ToNumber(args[2]);
            var completion = CreateCompletion(args[3], args[4]);
            QueueTask(() =>
            {
                if (ParsePressureSource(type) is not { } source || ParsePressureState(state) is not { } pressureState)
                {
                    completion("invalid argument");
                    return;
                }

                if (!_virtualPressureSources.Contains(source))
                {
                    completion("unsupported operation");
                    return;
                }

                _pressureSources.SetSample(source, new PressureSample(pressureState) { OwnContributionEstimate = double.IsNaN(estimate) ? null : estimate });
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_remove_virtual_pressure_source", 3, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var completion = CreateCompletion(args[1], args[2]);
            QueueTask(() =>
            {
                if (ParsePressureSource(type) is not { } source)
                {
                    completion("invalid argument");
                    return;
                }

                // The real source of the runner is supported, but reports no sample
                if (_virtualPressureSources.Remove(source))
                {
                    _pressureSources.SetSample(source, sample: null);
                    _pressureSources.SetSupported(source, supported: true);
                }

                completion(null);
            });
            return adapter.Undefined;
        });

        // The virtual authenticators (https://w3c.github.io/webauthn/#sctn-automation): the arguments and the result are JSON;
        // as WebDriver commands, they run after the tasks that are already queued
        Define("__wpt_webauthn", 4, (_, args) =>
        {
            var command = adapter.ToString(args[0]);
            var arguments = adapter.ToString(args[1]);
            var (resolve, reject) = (args[2], args[3]);
            QueueTask(() => realm.Run(() =>
            {
                string? result;
                try
                {
                    result = WptTestDriver.ExecuteWebAuthnCommand(_authenticators, command, arguments);
                }
                catch (WptWebDriverException ex)
                {
                    return adapter.Call(reject, adapter.Undefined, [adapter.FromString(ex.Message)]);
                }

                return adapter.Call(resolve, adapter.Undefined, [result is null ? adapter.Undefined : adapter.FromString(result)]);
            }));
            return adapter.Undefined;
        });

        // The commands of the prompts of the user agent (see WptUserAgentUI): the arguments and the result are JSON; as WebDriver
        // commands, they run after the tasks that are already queued
        Define("__wpt_user_agent_ui", 4, (_, args) =>
        {
            var command = adapter.ToString(args[0]);
            var arguments = adapter.ToString(args[1]);
            var (resolve, reject) = (args[2], args[3]);
            QueueTask(() => realm.Run(() =>
            {
                string? result;
                try
                {
                    result = _userAgentUI.Execute(command, System.Text.Json.Nodes.JsonNode.Parse(arguments)?.AsArray() ?? throw WptWebDriverException.InvalidArgument("the arguments are not an array"));
                }
                catch (WptWebDriverException ex)
                {
                    return adapter.Call(reject, adapter.Undefined, [adapter.FromString(ex.Message)]);
                }

                return adapter.Call(resolve, adapter.Undefined, [result is null ? adapter.Undefined : adapter.FromString(result)]);
            }));
            return adapter.Undefined;
        });

        // https://w3c.github.io/device-posture/#set-device-posture and https://w3c.github.io/device-posture/#clear-device-posture
        Define("__wpt_set_device_posture", 3, (_, args) =>
        {
            DevicePostureType? posture = adapter.IsNull(args[0]) ? DevicePostureType.Continuous : adapter.ToString(args[0]) switch
            {
                "continuous" => DevicePostureType.Continuous,
                "folded" => DevicePostureType.Folded,
                _ => null,
            };
            var completion = CreateCompletion(args[1], args[2]);
            QueueTask(() =>
            {
                if (posture is not { } value)
                {
                    completion("invalid argument");
                    return;
                }

                _devicePosture.Posture = value;
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_set_display_features", 3, (_, args) =>
        {
            // https://drafts.csswg.org/css-viewport/#set-display-features: the features are validated, then set after the tasks
            // that are already queued, as a WebDriver command
            var completion = CreateCompletion(args[1], args[2]);
            var features = ParseDisplayFeatures(adapter.ToString(args[0]), out var error);
            if (features is null)
            {
                completion(error);
                return adapter.Undefined;
            }

            QueueTask(() =>
            {
                _displayFeatures.DisplayFeatures = features;
                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_set_permission", 4, (_, args) =>
        {
            var name = adapter.ToString(args[0]);
            var state = adapter.ToString(args[1]);
            var origin = realm.IsNullOrUndefined(args[2]) ? null : adapter.ToString(args[2]);
            var completion = CreateCompletion(args[3], args[3]);

            // As a WebDriver command, the permission is set after the tasks that are already queued (e.g. the task that
            // resolves a pending navigator.permissions.query()), without waiting for a timer
            QueueTask(() =>
            {
                var permissionState = state switch
                {
                    "granted" => PermissionState.Granted,
                    "denied" => PermissionState.Denied,
                    _ => PermissionState.Prompt,
                };

                // The state of a permission of an origin (permissions.setPermission of WebDriver BiDi), or of every origin
                if (origin is not null)
                {
                    _permissionStore.SetState(name, origin, permissionState);
                }
                else
                {
                    _permissions[name] = state;
                    _permissionStore.SetState(name, permissionState);
                }

                completion(null);
            });
            return adapter.Undefined;
        });
        // The virtual sensors (https://w3c.github.io/sensors/#automation): as WebDriver commands, they run after the tasks that are already queued
        Define("__wpt_create_virtual_sensor", 6, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var connected = adapter.ToBoolean(args[1]);
            double? Optional(TValue value) => adapter.ToNumber(value) is var number && double.IsNaN(number) ? null : number;
            var (minimum, maximum) = (Optional(args[2]), Optional(args[3]));
            var completion = CreateCompletion(args[4], args[5]);
            QueueTask(() =>
            {
                try
                {
                    _sensors.AddSensor(GetVirtualSensorType(type), connected, minimum, maximum);
                    completion(null);
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                {
                    completion("invalid argument: " + ex.Message);
                }
            });
            return adapter.Undefined;
        });
        Define("__wpt_update_virtual_sensor", 4, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var reading = adapter.ToString(args[1]);
            var completion = CreateCompletion(args[2], args[3]);
            QueueTask(() =>
            {
                try
                {
                    var sensorType = GetVirtualSensorType(type);
                    if (_sensors.GetSensor(sensorType) is not { } sensor)
                    {
                        completion($"invalid argument: there is no virtual sensor of type '{type}'");
                        return;
                    }

                    sensor.Update(ParseVirtualSensorReading(sensorType, reading));
                    completion(null);
                }
                catch (Exception ex) when (ex is ArgumentException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    completion("invalid argument: " + ex.Message);
                }
            });
            return adapter.Undefined;
        });
        Define("__wpt_remove_virtual_sensor", 2, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var completion = CreateCompletion(args[1], args[1]);
            QueueTask(() =>
            {
                if (TryGetVirtualSensorType(type, out var sensorType))
                {
                    _sensors.RemoveSensor(sensorType);
                }

                completion(null);
            });
            return adapter.Undefined;
        });
        Define("__wpt_get_virtual_sensor_information", 3, (_, args) =>
        {
            var type = adapter.ToString(args[0]);
            var (resolve, reject) = (args[1], args[2]);
            QueueTask(() => realm.Run(() =>
            {
                if (!TryGetVirtualSensorType(type, out var sensorType) || _sensors.GetSensor(sensorType) is not { } sensor)
                    return adapter.Call(reject, adapter.Undefined, [adapter.FromString($"invalid argument: there is no virtual sensor of type '{type}'")]);

                return adapter.Call(resolve, adapter.Undefined, [adapter.FromNumber(sensor.RequestedSamplingFrequency)]);
            }));
            return adapter.Undefined;
        });
        Define("__wpt_generate_test_report", 1, (_, args) =>
        {
            realm.Window.GenerateAndQueueReport(new TestReportBody(adapter.ToString(args[0])), "test", "default");
            return adapter.Undefined;
        });
        Define("__wpt_delete_all_cookies", 0, (_, _) =>
        {
            _cookieJar.Clear();
            return adapter.Undefined;
        });
        // The Set Storage Access command (https://privacycg.github.io/storage-access/#set-storage-access-command), as the
        // implementation of wptrunner: a rule of the cookie jar of the runner for an embedded origin (or "*") on an embedding
        // origin (or "*"), set after the tasks that are already queued
        Define("__wpt_set_storage_access", 5, (_, args) =>
        {
            var origin = adapter.ToString(args[0]);
            var embeddingOrigin = adapter.ToString(args[1]);
            var blocked = adapter.ToBoolean(args[2]);
            var completion = CreateCompletion(args[3], args[4]);
            QueueTask(() =>
            {
                try
                {
                    _cookieJar.SetThirdPartyCookieAccess(embeddingOrigin == "*" ? null : embeddingOrigin, origin == "*" ? null : origin, blocked);
                    completion(null);
                }
                catch (ArgumentException ex)
                {
                    completion("invalid argument: " + ex.Message);
                }
            });
            return adapter.Undefined;
        });
        Define("__wpt_get_cookies", 1, (_, args) => adapter.FromString(GetWebDriverCookies(realm.Window.Document, args.Length > 0 && !adapter.IsUndefined(args[0]) ? adapter.ToString(args[0]) : null)));
        Define("__wpt_computed_role", 1, (_, args) => adapter.FromString(realm.ToInterface<Element>(args[0], "Element").ComputedRole));
        Define("__wpt_computed_label", 1, (_, args) => adapter.FromString(realm.ToInterface<Element>(args[0], "Element").ComputedName));

        // The element of get_accessibility_properties_for_element, or the id of get_accessibility_properties_for_accessibility_node
        Define("__wpt_accessibility_properties", 2, (_, args) =>
        {
            var target = adapter.IsNull(args[0]) ? _accessibilityNodes.GetValueOrDefault(adapter.ToString(args[1])) : realm.ToInterface<Element>(args[0], "Element");
            return target is null ? adapter.Null : adapter.FromString(GetAccessibilityProperties(target));
        });
    }

    /// <summary>
    /// The properties of the accessibility node of a DOM node (Element.GetAccessibilityProperties and
    /// Element.CaptureAccessibilityTree of the library), as the WebDriver accessibility properties of Chromium: the role, the
    /// label, the states as strings, and the ids of the parent and the children in the accessibility tree of the document.
    /// </summary>
    private string GetAccessibilityProperties(Node target)
    {
        var node = FindAccessibilityNode(target.OwnerDocument?.DocumentElement?.CaptureAccessibilityTree(), target);
        var properties = node?.Properties ?? ((Element)target).GetAccessibilityProperties();
        var result = new System.Text.Json.Nodes.JsonObject
        {
            ["accessibilityId"] = GetAccessibilityId(target),
            ["role"] = properties.Role,
            ["label"] = properties.Name,
        };

        if (properties.Checked is { } isChecked)
        {
            result["checked"] = ToString(isChecked);
        }

        if (properties.Pressed is { } pressed)
        {
            result["pressed"] = ToString(pressed);
        }

        if (properties.Expanded is { } expanded)
        {
            result["expanded"] = expanded ? "true" : "false";
        }

        if (properties.Selected is { } selected)
        {
            result["selected"] = selected ? "true" : "false";
        }

        if (properties.Level is { } level)
        {
            result["level"] = level;
        }

        if (node is not null)
        {
            if (node.Parent is { } parent)
            {
                result["parent"] = GetAccessibilityId(parent.Node);
            }

            var children = new System.Text.Json.Nodes.JsonArray();
            foreach (var child in node.Children)
            {
                children.Add(GetAccessibilityId(child.Node));
            }

            result["children"] = children;
        }

        return result.ToJsonString();

        static string ToString(AccessibilityCheckedState state) => state switch
        {
            AccessibilityCheckedState.True => "true",
            AccessibilityCheckedState.Mixed => "mixed",
            _ => "false",
        };
    }

    private string GetAccessibilityId(Node node)
    {
        if (!_accessibilityIds.TryGetValue(node, out var id))
        {
            id = "acc" + (_accessibilityIds.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            _accessibilityIds[node] = id;
            _accessibilityNodes[id] = node;
        }

        return id;
    }

    private static AccessibilityNode? FindAccessibilityNode(AccessibilityNode? root, Node target)
    {
        var stack = new Stack<AccessibilityNode>();
        if (root is not null)
        {
            stack.Push(root);
        }

        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (ReferenceEquals(node.Node, target))
                return node;

            foreach (var child in node.Children)
            {
                stack.Push(child);
            }
        }

        return null;
    }

    /// <summary>The virtual sensor types (https://w3c.github.io/sensors/#virtual-sensor-type) of the sensors of the device.</summary>
    private static bool TryGetVirtualSensorType(string type, out DeviceSensorType result)
    {
        DeviceSensorType? sensorType = type switch
        {
            "accelerometer" => DeviceSensorType.Accelerometer,
            "linear-acceleration" => DeviceSensorType.LinearAcceleration,
            "gravity" => DeviceSensorType.Gravity,
            "gyroscope" => DeviceSensorType.Gyroscope,
            "magnetometer" => DeviceSensorType.Magnetometer,
            "uncalibrated-magnetometer" => DeviceSensorType.UncalibratedMagnetometer,
            "ambient-light" => DeviceSensorType.AmbientLight,
            "proximity" => DeviceSensorType.Proximity,
            "absolute-orientation" => DeviceSensorType.AbsoluteOrientation,
            "relative-orientation" => DeviceSensorType.RelativeOrientation,
            _ => null,
        };
        result = sensorType.GetValueOrDefault();
        return sensorType is not null;
    }

    private static DeviceSensorType GetVirtualSensorType(string type) => TryGetVirtualSensorType(type, out var result) ? result : throw new ArgumentException($"'{type}' is not a virtual sensor type", nameof(type));

    /// <summary>The reading parsing algorithm of a virtual sensor type (https://w3c.github.io/sensors/#virtual-sensor-metadata-reading-parsing-algorithm).</summary>
    private static DeviceSensorReading ParseVirtualSensorReading(DeviceSensorType type, string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var reading = document.RootElement;
        double Number(string name) => reading.GetProperty(name) is { ValueKind: System.Text.Json.JsonValueKind.Number } value ? value.GetDouble() : throw new ArgumentException($"'{name}' is not a number", nameof(json));
        return type switch
        {
            DeviceSensorType.UncalibratedMagnetometer => DeviceSensorReading.FromUncalibratedMagnetometer(Number("x"), Number("y"), Number("z"), Number("xBias"), Number("yBias"), Number("zBias")),
            DeviceSensorType.AmbientLight => DeviceSensorReading.FromIlluminance(Number("illuminance")),
            DeviceSensorType.Proximity => DeviceSensorReading.FromProximity(Number("distance"), Number("max"), reading.GetProperty("near") is { ValueKind: System.Text.Json.JsonValueKind.True or System.Text.Json.JsonValueKind.False } near ? near.GetBoolean() : throw new ArgumentException("'near' is not a boolean", nameof(json))),
            DeviceSensorType.AbsoluteOrientation or DeviceSensorType.RelativeOrientation => DeviceSensorReading.FromEulerAngles(Number("alpha"), Number("beta"), Number("gamma")),
            _ => DeviceSensorReading.FromXyz(Number("x"), Number("y"), Number("z")),
        };
    }

    /// <summary>The state of a sample of a virtual pressure source (https://w3c.github.io/compute-pressure/#dom-pressurestate), or null when it is not valid.</summary>
    private static PressureState? ParsePressureState(string state) => state switch
    {
        "nominal" => PressureState.Nominal,
        "fair" => PressureState.Fair,
        "serious" => PressureState.Serious,
        "critical" => PressureState.Critical,
        _ => null,
    };

    /// <summary>The source type of a virtual pressure source command (https://w3c.github.io/compute-pressure/#dom-pressuresource), or null when it is not supported.</summary>
    private static PressureSource? ParsePressureSource(string type) => type switch
    {
        "cpu" => PressureSource.Cpu,
        _ => null,
    };

    /// <summary>
    /// Parses the display features of the Set Display Features command (https://drafts.csswg.org/css-viewport/#set-display-features),
    /// or returns null with the error.
    /// </summary>
    private static List<DisplayFeature>? ParseDisplayFeatures(string json, out string? error)
    {
        error = null;
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Array)
        {
            error = "invalid argument: the features must be an array";
            return null;
        }

        var features = new List<DisplayFeature>();
        foreach (var item in document.RootElement.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object
                || !item.TryGetProperty("maskLength", out var maskLength) || maskLength.ValueKind != JsonValueKind.Number || maskLength.GetDouble() < 0
                || !item.TryGetProperty("offset", out var offset) || offset.ValueKind != JsonValueKind.Number || offset.GetDouble() < 0
                || !item.TryGetProperty("orientation", out var orientation) || orientation.GetString() is not ("vertical" or "horizontal"))
            {
                error = "invalid argument: a display feature has an orientation (vertical or horizontal), a mask length and an offset";
                return null;
            }

            var kind = orientation.GetString() == "vertical" ? DisplayFeatureOrientation.Vertical : DisplayFeatureOrientation.Horizontal;
            features.Add(new DisplayFeature(kind, offset.GetDouble(), maskLength.GetDouble()));
        }

        return features;
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Scripts
    // ----------------------------------------------------------------------------------------------------------------

    /// <summary>The script that sets the data store of the cache of the WebGPU conformance test suite: the files of resources/cache.</summary>
    private const string WebGpuCtsDataStoreScript = """
        import { dataCache as runnerDataCache } from '/webgpu/common/framework/data_cache.js';
        runnerDataCache.setStore({
            load: async path => {
                const response = await fetch('/webgpu/resources/cache/' + path);
                if (!response.ok) throw new Error(`${path}: ${response.status}`);
                return new Uint8Array(await response.arrayBuffer());
            },
        });

        """;

    /// <summary>Returns a script of the test suite given its absolute URL, or null when it does not exist.</summary>
    private DocumentResource? LoadScript(string url, RequestDestination destination = RequestDestination.Script)
    {
        var parsed = new Url(url);
        var path = Uri.UnescapeDataString(parsed.Pathname);
        if (!WptServer.IsHost(parsed))
            return null;

        if (path == "/resources/testharnessreport.js")
            return new DocumentResource(ReportScript) { Headers = [new("Content-Type", "text/javascript")] };

        if (path == "/resources/testdriver-vendor.js")
            return new DocumentResource(TestDriverVendorScript.Value) { Headers = [new("Content-Type", "text/javascript")] };

        if (path.StartsWith("/resources/chromium/", StringComparison.Ordinal) && GetChromiumMock() is { } mock && path == "/resources/chromium/" + mock)
            return new DocumentResource(WptFiles.ReadAllText(Path.Combine(WptPaths.Root, "tests", "Meziantou.Framework.WebPlatform.Wpt", "Runner", mock))) { Headers = [new("Content-Type", "text/javascript")] };

        // resources/WebIDLParser.js is a symbolic link to the webidl2 parser in the WPT repository (the symbolic links are not materialized)
        if (path == "/resources/WebIDLParser.js")
        {
            path = "/resources/webidl2/lib/webidl2.js";
        }

        var file = WptPaths.GetFile(path);

        // As wptrunner, which appends its implementation of the test driver to testdriver.js: the documents that only load
        // testdriver.js (e.g. the frames of a test, which use test_driver.set_test_context()) can use the test driver
        if (path == "/resources/testdriver.js" && File.Exists(file))
            return new DocumentResource(TestDriverScript.Value) { Headers = [new("Content-Type", "text/javascript")] };

        // As the runners of the browsers, the runner of the WebGPU conformance test suite gives the cache of the suite the
        // precomputed cases of the shader execution tests (resources/cache): the out-wpt build of the suite sets no data store,
        // and computing the cases in JavaScript takes 10 times as long as the tests
        if (path is "/webgpu/common/runtime/wpt.js" or "/webgpu/common/runtime/helper/test_worker-worker.js" && File.Exists(file))
            return new DocumentResource(WebGpuCtsDataStoreScript + WptFiles.ReadAllText(file)) { Headers = [new("Content-Type", "text/javascript")] };

        if (!File.Exists(file))
        {
            if (GetWorkerWrapper(path, parsed) is { } wrapper)
                return wrapper;

            Log("Script not found: " + path);
            return null;
        }

        if (path.EndsWith(".asis", StringComparison.Ordinal))
            return LoadAsIs(file);

        // The style sheets are bytes: the library determines their encoding (BOM, charset of the Content-Type, @charset, environment encoding).
        // The scripts of the workers, the JSON modules and the text modules are bytes: the library decodes them as UTF-8. The other scripts are
        // bytes unless they are ASCII: the library determines their encoding (BOM, charset of the Content-Type, charset
        // attribute, encoding of the document, UTF-8 for the modules).
        if (destination is RequestDestination.Style or RequestDestination.PaintWorklet or RequestDestination.Worker or RequestDestination.SharedWorker or RequestDestination.ServiceWorker or RequestDestination.Json or RequestDestination.Text || !WptFiles.IsAscii(file))
        {
            var bytes = WptFiles.ReadAllBytes(file);
            if (WptServer.HasSubstitutions(parsed))
            {
                bytes = WptServer.Substitute(bytes, parsed);
            }

            return CreateResource(new DocumentResource(bytes), file, parsed);
        }

        var content = WptFiles.ReadAllText(file);
        if (WptServer.HasSubstitutions(parsed))
        {
            content = WptServer.Substitute(content, parsed);
        }

        return CreateResource(new DocumentResource(content), file, parsed);
    }

    /// <summary>
    /// Returns the body and the headers (the Content-Type, and the headers of the .headers files and of the pipes of a file of
    /// the test suite) of a URL: a file of the test suite, a blob or a data: URL, or null.
    /// </summary>
    private (byte[] Body, List<KeyValuePair<string, string>> Headers, Url Url)? GetResponse(string url, IReadOnlyList<KeyValuePair<string, string>>? requestHeaders = null)
    {
        var parsed = new Url(url, _document?.Url ?? _test.Url);
        if (parsed.Protocol == "blob:")
            return _document is not null && Dom.FileApi.BlobUrlStore.Get(_document).Resolve(parsed.Record) is { } entry ? (entry.Object.Data.ToArray(), [new("Content-Type", entry.Object.Type)], parsed) : null;

        if (parsed.Protocol == "data:")
            return Urls.DataUrl.Process(parsed.Record) is var (mimeType, data) ? (data, [new("Content-Type", mimeType)], parsed) : null;

        if (!WptServer.IsHost(parsed))
            return null;

        var path = Uri.UnescapeDataString(parsed.Pathname);
        var file = WptPaths.GetFile(path);
        if (!File.Exists(file))
            return null;

        var body = WptFiles.ReadAllBytes(file);
        return (body, [.. CreateResource(new DocumentResource(body), file, parsed, requestHeaders).Headers], parsed);
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Event loop
    // ----------------------------------------------------------------------------------------------------------------

    private void RunEventLoop(DomEventLoop eventLoop)
    {
        // The waits for the threads of the workers spin, then yield, then sleep: a worker usually answers quickly
        var workerWait = default(SpinWait);

        // A page of a reftest or of a crash test that includes testharness.js (e.g. a -crash.html file with an empty test) is
        // ready for the screenshot after the steps of wptrunner, whether its tests completed or not
        while ((_result is null || _reftestWait is not null) && _reftestWait?.Update() is not true)
        {
            if (_stopwatch.Elapsed > MaxDuration)
                throw new TimeoutException("The test exceeded the maximum duration");

            _reftestWait?.CheckTimeout();

            if (_activatedDocuments > MaxActivatedDocuments)
                throw new TimeoutException("The test activated too many documents (navigation loop)");

            _engine.ResetConstraints();

            // Read before the next timer is computed: a worker that runs a task afterwards may add a timer or queue a task
            var workerActivity = eventLoop.WorkerActivity;
            var webSocketTimerCount = _webSocketServer.TimerCount;
            var delay = eventLoop.PromoteDueTimers();
            if (eventLoop.RunTask())
            {
                workerWait.Reset();
                continue;
            }

            // The workers run on their own threads: the clock is not advanced while they have tasks to run. The next timer is
            // computed again once they are idle: a worker may have added a timer meanwhile.
            if (eventLoop.HasRunningWorkers)
            {
                workerWait.SpinOnce();
                continue;
            }

            if (eventLoop.HasWorkers)
            {
                delay = eventLoop.PromoteDueTimers();
                if (eventLoop.HasPendingWork)
                    continue;
            }

            // The handlers of the WebSocket and WebTransport servers run on the thread pool: the clock is not advanced while a
            // connection is busy (a handler is about to respond, or the library is processing a message) or a callback of a
            // WebTransport handler is queued or running. The task queue is checked afterwards: a connection that becomes idle
            // has queued its tasks. Nor is it advanced while the user agent does work that the page waits for (e.g. the fetch
            // of a payment method manifest)
            if (_webSocketServer.IsBusy || _webTransportServer.IsBusy || eventLoop.HasPendingUserAgentWork)
            {
                workerWait.SpinOnce();
                continue;
            }

            if (eventLoop.HasPendingWork)
                continue;

            // The timers use a virtual clock: the clock is advanced to the next timer (the loader delays the responses with timers)
            if (delay is { } next)
            {
                // A due timer of a worker is promoted by the thread of the worker: the loop waits for it instead of spinning,
                // as each read of the clock advances it
                if (next <= TimeSpan.Zero && eventLoop.HasWorkers)
                {
                    workerWait.SpinOnce();
                    continue;
                }

                // A worker may have moved a timer to its task queue while the next timer was computed, or run a task since then
                // (e.g. a timer that became due when the clock was read): the next timer is computed again
                if (eventLoop.HasRunningWorkers || eventLoop.WorkerActivity != workerActivity)
                    continue;

                // A handler of the WebSocket server may have queued a timer (time.sleep()) since the next timer was computed
                if (_webSocketServer.TimerCount != webSocketTimerCount)
                    continue;

                workerWait.Reset();
                _clock.Advance(next);
                continue;
            }

            // Asynchronous operations (e.g. document loads) queue a task when they complete
            if (eventLoop.HasPendingOperations)
            {
                Thread.Sleep(1);
                continue;
            }

            break;
        }
    }

    // ----------------------------------------------------------------------------------------------------------------
    // Errors and results
    // ----------------------------------------------------------------------------------------------------------------

    private string GetErrorDescription(GlobalScope? global, ScriptError error) => _engine.DescribeError(global, error.Error) ?? error.Message;

    private void OnConsoleMessage(CallbackContext context, ConsoleMessage message)
    {
        Log(new string(' ', message.GroupDepth * 2) + message.Text);
        if (context.Global is { } global && _consoleListeners.TryGetValue(global, out var listener))
        {
            listener(message);
        }
    }

    private void OnReport(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var subtests = new List<WptSubtestResult>();
        foreach (var test in root.GetProperty("tests").EnumerateArray())
        {
            subtests.Add(new WptSubtestResult(
                test.GetProperty("name").GetString() ?? "",
                WptResult.GetSubtestStatus(test.GetProperty("status").GetInt32()),
                test.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null));
        }

        _result = new WptResult(
            WptResult.GetHarnessStatus(root.GetProperty("status").GetInt32()),
            root.TryGetProperty("message", out var harnessMessage) && harnessMessage.ValueKind == JsonValueKind.String ? harnessMessage.GetString() : null,
            subtests,
            LogSnapshot);
    }
}
