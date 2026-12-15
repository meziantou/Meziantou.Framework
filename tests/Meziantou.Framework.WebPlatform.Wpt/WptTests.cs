using Meziantou.Framework.WebPlatform.Wpt.Runner;

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>Runs the web-platform-tests of the DOM and compares the results with the expectations.</summary>
public sealed class WptTests
{
    public static TheoryData<string> DomTests => GetTests("dom");

    public static TheoryData<string> ShadowDomTests => GetTests("shadow-dom");

    public static TheoryData<string> CssSelectorsTests => GetTests("css/selectors");

    public static TheoryData<string> DomParsingTests => GetTests("domparsing");

    public static TheoryData<string> DomXPathTests => GetTests("domxpath");

    public static TheoryData<string> XmlTests => GetTests("xml");

    public static TheoryData<string> HtmlDomTests => GetTests("html/dom");

    public static TheoryData<string> SvgTypesTests => GetTests("svg/types");

    public static TheoryData<string> SvgPathTests => GetTests("svg/path");

    public static TheoryData<string> HtmlFormsTests => GetTests("html/semantics/forms");

    public static TheoryData<string> CssCssomTests => GetTests("css/cssom");

    public static TheoryData<string> CssSyntaxTests => GetTests("css/css-syntax");

    public static TheoryData<string> SanitizerApiTests => GetTests("sanitizer-api");

    public static TheoryData<string> TrustedTypesTests => GetTests("trusted-types");

    public static TheoryData<string> CssGeometryTests => GetTests("css/geometry");

    public static TheoryData<string> CssCascadeTests => GetTests("css/css-cascade", "css/css-cascade/parsing");

    public static TheoryData<string> CssContainerQueriesTests => GetTests("css/css-conditional/container-queries");

    public static TheoryData<string> HtmlInfrastructureTests => GetTests("html/infrastructure");

    public static TheoryData<string> HtmlPopoversTests => GetTests("html/semantics/popovers");

    public static TheoryData<string> HtmlCommandTests => GetTests("html/semantics/the-button-element/command-and-commandfor");

    public static TheoryData<string> CustomElementsTests => GetTests("custom-elements");

    public static TheoryData<string> SelectionTests => GetTests("selection");

    public static TheoryData<string> EditingTests => GetTests("editing");

    public static TheoryData<string> HtmlGroupingContentTests => GetTests("html/semantics/grouping-content");

    public static TheoryData<string> HtmlSemanticsSelectorsTests => GetTests("html/semantics/selectors");

    public static TheoryData<string> HtmlTextLevelSemanticsTests => GetTests("html/semantics/text-level-semantics");

    public static TheoryData<string> HtmlTabularDataTests => GetTests("html/semantics/tabular-data");

    public static TheoryData<string> HtmlEditsTests => GetTests("html/semantics/edits");

    public static TheoryData<string> HtmlSectionsTests => GetTests("html/semantics/sections");

    public static TheoryData<string> HtmlInteractiveElementsTests => GetTests("html/semantics/interactive-elements");

    public static TheoryData<string> HtmlMenuTests => GetTests("html/semantics/menu");

    public static TheoryData<string> HtmlDisabledElementsTests => GetTests("html/semantics/disabled-elements");

    public static TheoryData<string> HtmlLinksTests => GetTests("html/semantics/links");

    public static TheoryData<string> HtmlDocumentMetadataTests => GetTests("html/semantics/document-metadata");

    public static TheoryData<string> HtmlEmbeddedContentTests => GetTests("html/semantics/embedded-content");

    public static TheoryData<string> MathMLTests => GetTests("mathml");

    public static TheoryData<string> AcidTests => GetTests("acid");

    public static TheoryData<string> HtmlPermissionElementTests => GetTests("html/semantics/permission-element");

    public static TheoryData<string> HtmlInterestForTests => GetTests("html/semantics/interestfor");

    public static TheoryData<string> HtmlScriptingTests => GetTests("html/semantics/scripting-1");

    // The files at the root of html/semantics (interfaces.html, rellist-feature-detection.html): its subdirectories are
    // run by their own groups, or not run
    public static TheoryData<string> HtmlSemanticsTests => GetTests("html/semantics", GetSubdirectories("html/semantics"));

    public static TheoryData<string> HtmlTimersTests => GetTests("html/webappapis/timers");

    public static TheoryData<string> HtmlSyntaxTests => GetTests("html/syntax");

    public static TheoryData<string> EncodingTests => GetTests("encoding");

    public static TheoryData<string> EncodingDetectionTests => GetTests("encoding-detection");

    public static TheoryData<string> UrlTests => GetTests("url");

    public static TheoryData<string> UrlPatternTests => GetTests("urlpattern");

    public static TheoryData<string> HtmlDynamicMarkupInsertionTests => GetTests("html/webappapis/dynamic-markup-insertion");

    public static TheoryData<string> WebIdlTests => GetTests("webidl");

    public static TheoryData<string> FileApiTests => GetTests("FileAPI");

    public static TheoryData<string> BroadcastChannelTests => GetTests("webmessaging/broadcastchannel");

    public static TheoryData<string> MessageChannelTests => GetTests("webmessaging/message-channels");

    // The window postMessage() and MessagePort tests of webmessaging (the subdirectories of BroadcastChannel and MessageChannel have their own group)
    public static TheoryData<string> WebMessagingTests => GetTests("webmessaging", WebMessagingExcludedDirectories);

    public static TheoryData<string> WorkersTests => GetTests("workers");

    public static TheoryData<string> SecureContextsTests => GetTests("secure-contexts");

    public static TheoryData<string> HtmlWebAppApisTests => GetTests("html/webappapis", "html/webappapis/timers", "html/webappapis/dynamic-markup-insertion");

    public static TheoryData<string> UiEventsTests => GetTests("uievents");

    public static TheoryData<string> PointerEventsTests => GetTests("pointerevents");

    public static TheoryData<string> TouchEventsTests => GetTests("touch-events");

    public static TheoryData<string> HtmlUserActivationTests => GetTests("html/user-activation");

    public static TheoryData<string> CloseWatcherTests => GetTests("close-watcher");

    public static TheoryData<string> ScrollToTextFragmentTests => GetTests("scroll-to-text-fragment");

    public static TheoryData<string> CorsTests => GetTests("cors");

    public static TheoryData<string> FullscreenTests => GetTests("fullscreen");

    public static TheoryData<string> PointerLockTests => GetTests("pointerlock");

    public static TheoryData<string> SchedulerTests => GetTests("scheduler");

    public static TheoryData<string> RequestIdleCallbackTests => GetTests("requestidlecallback");

    public static TheoryData<string> PermissionsTests => GetTests("permissions");

    public static TheoryData<string> MimeSniffTests => GetTests("mimesniff");

    public static TheoryData<string> JsTests => GetTests("js");

    public static TheoryData<string> JsSelfProfilingTests => GetTests("js-self-profiling");

    public static TheoryData<string> WebLocksTests => GetTests("web-locks");

    public static TheoryData<string> StorageTests => GetTests("storage");

    public static TheoryData<string> FileSystemTests => GetTests("fs");

    public static TheoryData<string> FocusTests => GetTests("focus");

    public static TheoryData<string> InertTests => GetTests("inert");

    public static TheoryData<string> InputEventsTests => GetTests("input-events");

    public static TheoryData<string> DensitySizeCorrectionTests => GetTests("density-size-correction");

    public static TheoryData<string> PageVisibilityTests => GetTests("page-visibility");

    public static TheoryData<string> HrTimeTests => GetTests("hr-time");

    public static TheoryData<string> HtmlHistoryTests => GetTests("html/browsers/history");

    public static TheoryData<string> HtmlWindowsTests => GetTests("html/browsers/windows");

    public static TheoryData<string> HtmlOriginTests => GetTests("html/browsers/origin");

    public static TheoryData<string> HtmlBrowsingTheWebTests => GetTests("html/browsers/browsing-the-web");

    public static TheoryData<string> HtmlTheWindowObjectTests => GetTests("html/browsers/the-window-object");

    public static TheoryData<string> HtmlTheWindowProxyExoticObjectTests => GetTests("html/browsers/the-windowproxy-exotic-object");

    public static TheoryData<string> HtmlSandboxingTests => GetTests("html/browsers/sandboxing");

    public static TheoryData<string> HtmlCrossOriginOpenerPolicyTests => GetTests("html/cross-origin-opener-policy");

    public static TheoryData<string> HtmlCrossOriginEmbedderPolicyTests => GetTests("html/cross-origin-embedder-policy");

    public static TheoryData<string> HtmlDocumentIsolationPolicyTests => GetTests("html/document-isolation-policy");

    public static TheoryData<string> HtmlAnonymousIframeTests => GetTests("html/anonymous-iframe");

    public static TheoryData<string> HtmlLinkTypesTests => GetTests("html/links");

    public static TheoryData<string> CssNestingTests => GetTests("css/css-nesting");

    public static TheoryData<string> CssConditionalTests => GetTests("css/css-conditional", "css/css-conditional/container-queries", "css/css-conditional/parsing");

    public static TheoryData<string> CssVariablesTests => GetTests("css/css-variables");

    public static TheoryData<string> CssPropertiesValuesApiTests => GetTests("css/css-properties-values-api");

    public static TheoryData<string> CssFontLoadingTests => GetTests("css/css-font-loading");

    public static TheoryData<string> HtmlInteractionTests => GetTests("html/interaction");

    public static TheoryData<string> StreamsTests => GetTests("streams");

    public static TheoryData<string> AccessibilityTests => GetTests("accessibility");

    public static TheoryData<string> AccNameTests => GetTests("accname");

    public static TheoryData<string> HtmlAamTests => GetTests("html-aam");

    public static TheoryData<string> SvgAamTests => GetTests("svg-aam");

    public static TheoryData<string> WaiAriaTests => GetTests("wai-aria");

    public static TheoryData<string> HtmlEditingTests => GetTests("html/editing");

    public static TheoryData<string> BeaconTests => GetTests("beacon");

    public static TheoryData<string> ClipboardApisTests => GetTests("clipboard-apis");

    public static TheoryData<string> GeolocationTests => GetTests("geolocation");

    public static TheoryData<string> NotificationsTests => GetTests("notifications");

    public static TheoryData<string> VibrationTests => GetTests("vibration");

    public static TheoryData<string> WebShareTests => GetTests("web-share");

    public static TheoryData<string> WebMcpTests => GetTests("webmcp");

    public static TheoryData<string> EntriesApiTests => GetTests("entries-api");

    public static TheoryData<string> BadgingTests => GetTests("badging");

    public static TheoryData<string> BatteryStatusTests => GetTests("battery-status");

    public static TheoryData<string> ScreenWakeLockTests => GetTests("screen-wake-lock");

    public static TheoryData<string> KeyboardLockTests => GetTests("keyboard-lock");

    public static TheoryData<string> GenericSensorTests => GetTests("generic-sensor");

    public static TheoryData<string> AccelerometerTests => GetTests("accelerometer");

    public static TheoryData<string> GyroscopeTests => GetTests("gyroscope");

    public static TheoryData<string> MagnetometerTests => GetTests("magnetometer");

    public static TheoryData<string> AmbientLightTests => GetTests("ambient-light");

    public static TheoryData<string> OrientationSensorTests => GetTests("orientation-sensor");

    public static TheoryData<string> ProximityTests => GetTests("proximity");

    public static TheoryData<string> GeolocationSensorTests => GetTests("geolocation-sensor");

    public static TheoryData<string> OrientationEventTests => GetTests("orientation-event");

    public static TheoryData<string> NetInfoTests => GetTests("netinfo");

    public static TheoryData<string> DeviceMemoryTests => GetTests("device-memory");

    public static TheoryData<string> WebAuthnTests => GetTests("webauthn");

    public static TheoryData<string> CredentialManagementTests => GetTests("credential-management");

    public static TheoryData<string> PaymentRequestTests => GetTests("payment-request");

    public static TheoryData<string> PaymentMethodBasicCardTests => GetTests("payment-method-basic-card");

    public static TheoryData<string> PaymentMethodIdTests => GetTests("payment-method-id");

    public static TheoryData<string> PaymentMethodManifestTests => GetTests("payment-method-manifest");

    public static TheoryData<string> MerchantValidationTests => GetTests("merchant-validation");

    public static TheoryData<string> SecurePaymentConfirmationTests => GetTests("secure-payment-confirmation");

    public static TheoryData<string> FedCmTests => GetTests("fedcm");

    public static TheoryData<string> DigitalCredentialsTests => GetTests("digital-credentials");

    public static TheoryData<string> WebBasedPaymentHandlerTests => GetTests("web-based-payment-handler");

    public static TheoryData<string> SaveDataTests => GetTests("savedata");

    public static TheoryData<string> GpcTests => GetTests("gpc");

    public static TheoryData<string> ClearSiteDataTests => GetTests("clear-site-data");

    public static TheoryData<string> SubresourceIntegrityTests => GetTests("subresource-integrity");

    public static TheoryData<string> KeyboardMapTests => GetTests("keyboard-map");

    public static TheoryData<string> MediaSessionTests => GetTests("mediasession");

    public static TheoryData<string> PageLifecycleTests => GetTests("page-lifecycle");

    public static TheoryData<string> DocumentPolicyTests => GetTests("document-policy");

    public static TheoryData<string> ComputePressureTests => GetTests("compute-pressure");

    public static TheoryData<string> IdleDetectionTests => GetTests("idle-detection");

    public static TheoryData<string> DevicePostureTests => GetTests("device-posture");

    public static TheoryData<string> ScreenOrientationTests => GetTests("screen-orientation");

    public static TheoryData<string> VirtualKeyboardTests => GetTests("virtual-keyboard");

    public static TheoryData<string> ViewportSegmentsTests => GetTests("viewport-segments");

    public static TheoryData<string> ClientHintsTests => GetTests("client-hints");

    public static TheoryData<string> UAClientHintsTests => GetTests("ua-client-hints");

    public static TheoryData<string> CookiesTests => GetTests("cookies");

    public static TheoryData<string> CookieStoreTests => GetTests("cookiestore");

    public static TheoryData<string> StorageAccessApiTests => GetTests("storage-access-api");

    public static TheoryData<string> WebSocketsTests => GetTests("websockets");

    public static TheoryData<string> EventSourceTests => GetTests("eventsource");

    public static TheoryData<string> PreloadTests => GetTests("preload");

    public static TheoryData<string> PermissionsPolicyTests => GetTests("permissions-policy");

    public static TheoryData<string> ResizeObserverTests => GetTests("resize-observer");

    public static TheoryData<string> IntersectionObserverTests => GetTests("intersection-observer");

    public static TheoryData<string> PictureInPictureTests => GetTests("picture-in-picture");

    public static TheoryData<string> DocumentPictureInPictureTests => GetTests("document-picture-in-picture");

    public static TheoryData<string> LoadingTests => GetTests("loading");

    public static TheoryData<string> LayoutInstabilityTests => GetTests("layout-instability");

    public static TheoryData<string> ApngTests => GetTests("apng");

    public static TheoryData<string> JpegXlTests => GetTests("jpegxl");

    public static TheoryData<string> PngTests => GetTests("png");

    public static TheoryData<string> ImageBitmapRenderingContextTests => GetTests("imagebitmap-renderingcontext");

    public static TheoryData<string> HtmlCanvasTests => GetTests("html/canvas");

    public static TheoryData<string> PaintTimingTests => GetTests("paint-timing");

    public static TheoryData<string> LargestContentfulPaintTests => GetTests("largest-contentful-paint");

    public static TheoryData<string> ElementTimingTests => GetTests("element-timing");

    public static TheoryData<string> ContainerTimingTests => GetTests("container-timing");

    public static TheoryData<string> SoftNavigationHeuristicsTests => GetTests("soft-navigation-heuristics");

    public static TheoryData<string> ScrollPerformanceTimingTests => GetTests("scroll-performance-timing");

    public static TheoryData<string> ContentDprTests => GetTests("content-dpr");

    public static TheoryData<string> DelegatedInkTests => GetTests("delegated-ink");

    public static TheoryData<string> MediaCaptureFromElementTests => GetTests("mediacapture-fromelement");

    public static TheoryData<string> MediaCaptureStreamsTests => GetTests("mediacapture-streams");

    public static TheoryData<string> MediaCaptureImageTests => GetTests("mediacapture-image");

    public static TheoryData<string> MediaCaptureInsertableStreamsTests => GetTests("mediacapture-insertable-streams");

    public static TheoryData<string> MediaCaptureExtensionsTests => GetTests("mediacapture-extensions");

    public static TheoryData<string> MediaCaptureHandleTests => GetTests("mediacapture-handle");

    public static TheoryData<string> MediaCaptureRegionTests => GetTests("mediacapture-region");

    public static TheoryData<string> MediaCaptureRecordTests => GetTests("mediacapture-record");

    public static TheoryData<string> VideoRvfcTests => GetTests("video-rvfc");

    public static TheoryData<string> MediaCapabilitiesTests => GetTests("media-capabilities");

    public static TheoryData<string> ScreenCaptureTests => GetTests("screen-capture");

    public static TheoryData<string> MstContentHintTests => GetTests("mst-content-hint");

    public static TheoryData<string> ShapeDetectionTests => GetTests("shape-detection");

    public static TheoryData<string> WebGLTests => GetTests("webgl");

    // The WebGPU conformance test suite (gpuweb/cts), served at /webgpu/ (WptPaths.WebGpuCts): a test per variant of cts.https.html (the tests of a spec file of the suite)
    public static TheoryData<string> WebGpuTests => GetTests("webgpu");

    public static TheoryData<string> EventTimingTests => GetTests("event-timing");

    public static TheoryData<string> ForcedColorsModeTests => GetTests("forced-colors-mode");

    public static TheoryData<string> ResourceTimingTests => GetTests("resource-timing");

    public static TheoryData<string> PerformanceTimelineTests => GetTests("performance-timeline");

    public static TheoryData<string> UserTimingTests => GetTests("user-timing");

    public static TheoryData<string> LongTaskTimingTests => GetTests("longtask-timing");

    public static TheoryData<string> LongAnimationFrameTests => GetTests("long-animation-frame");

    public static TheoryData<string> IsInputPendingTests => GetTests("is-input-pending");

    public static TheoryData<string> ServerTimingTests => GetTests("server-timing");

    public static TheoryData<string> TimingEntryTypesRegistryTests => GetTests("timing-entrytypes-registry");

    public static TheoryData<string> NavigationTimingTests => GetTests("navigation-timing");

    public static TheoryData<string> ImportMapsTests => GetTests("import-maps");

    public static TheoryData<string> VisualViewportTests => GetTests("visual-viewport");

    public static TheoryData<string> ViewportTests => GetTests("viewport");

    public static TheoryData<string> ScrollAnimationsTests => GetTests("scroll-animations");

    public static TheoryData<string> WebStorageTests => GetTests("webstorage");
    public static TheoryData<string> IndexedDBTests => GetTests("IndexedDB");
    public static TheoryData<string> CacheStorageTests => GetTests("service-workers/cache-storage");
    public static TheoryData<string> ServiceWorkerTests => GetTests("service-workers", "service-workers/cache-storage");
    public static TheoryData<string> CompressionTests => GetTests("compression");

    public static TheoryData<string> WebCryptoApiTests => GetTests("WebCryptoAPI");

    public static TheoryData<string> WasmTests => GetTests("wasm");

    public static TheoryData<string> WebVttTests => GetTests("webvtt");

    public static TheoryData<string> MediaSourceTests => GetTests("media-source");

    public static TheoryData<string> MediaPlaybackQualityTests => GetTests("media-playback-quality");

    public static TheoryData<string> EncryptedMediaTests => GetTests("encrypted-media");

    public static TheoryData<string> ConsoleTests => GetTests("console");

    public static TheoryData<string> CompatTests => GetTests("compat");

    public static TheoryData<string> QuirksTests => GetTests("quirks");

    public static TheoryData<string> HtmlXhtmlSyntaxTests => GetTests("html/the-xhtml-syntax");

    public static TheoryData<string> HtmlMetaTests => GetTests("html/meta");

    public static TheoryData<string> HtmlObsoleteTests => GetTests("html/obsolete");

    public static TheoryData<string> HtmlOfflineTests => GetTests("html/browsers/offline");

    public static TheoryData<string> HtmlRenderingTests => GetTests("html/rendering");

    public static TheoryData<string> CssCssomViewTests => GetTests("css/cssom-view", "css/cssom-view/parsing");

    public static TheoryData<string> XhrTests => GetTests("xhr");

    public static TheoryData<string> FetchApiTests => GetTests("fetch/api");

    public static TheoryData<string> FetchDataUrlsTests => GetTests("fetch/data-urls");

    public static TheoryData<string> FetchTests => GetTests("fetch", "fetch/api", "fetch/data-urls");

    public static TheoryData<string> NavigationApiTests => GetTests("navigation-api");

    public static TheoryData<string> ReferrerPolicyTests => GetTests("referrer-policy");

    public static TheoryData<string> MixedContentTests => GetTests("mixed-content");

    public static TheoryData<string> XFrameOptionsTests => GetTests("x-frame-options");

    public static TheoryData<string> ReportingTests => GetTests("reporting");

    public static TheoryData<string> DeprecationReportingTests => GetTests("deprecation-reporting");

    public static TheoryData<string> NetworkErrorLoggingTests => GetTests("network-error-logging");

    public static TheoryData<string> MeasureMemoryTests => GetTests("measure-memory");

    public static TheoryData<string> InterventionReportingTests => GetTests("intervention-reporting");

    public static TheoryData<string> ContentSecurityPolicyBaseUriTests => GetTests("content-security-policy/base-uri");

    public static TheoryData<string> ContentSecurityPolicyBlobTests => GetTests("content-security-policy/blob");

    public static TheoryData<string> ContentSecurityPolicyChildSrcTests => GetTests("content-security-policy/child-src");

    public static TheoryData<string> ContentSecurityPolicyConnectSrcTests => GetTests("content-security-policy/connect-src");

    public static TheoryData<string> ContentSecurityPolicyDefaultSrcTests => GetTests("content-security-policy/default-src");

    public static TheoryData<string> ContentSecurityPolicyEmbeddedEnforcementTests => GetTests("content-security-policy/embedded-enforcement");

    public static TheoryData<string> ContentSecurityPolicyFontSrcTests => GetTests("content-security-policy/font-src");

    public static TheoryData<string> ContentSecurityPolicyFormActionTests => GetTests("content-security-policy/form-action");

    public static TheoryData<string> ContentSecurityPolicyFrameAncestorsTests => GetTests("content-security-policy/frame-ancestors");

    public static TheoryData<string> ContentSecurityPolicyFrameSrcTests => GetTests("content-security-policy/frame-src");

    public static TheoryData<string> ContentSecurityPolicyGenTests => GetTests("content-security-policy/gen");

    public static TheoryData<string> ContentSecurityPolicyGenericTests => GetTests("content-security-policy/generic");

    public static TheoryData<string> ContentSecurityPolicyImgSrcTests => GetTests("content-security-policy/img-src");

    public static TheoryData<string> ContentSecurityPolicyInheritanceTests => GetTests("content-security-policy/inheritance");

    public static TheoryData<string> ContentSecurityPolicyInsideWorkerTests => GetTests("content-security-policy/inside-worker");

    public static TheoryData<string> ContentSecurityPolicyMediaSrcTests => GetTests("content-security-policy/media-src");

    public static TheoryData<string> ContentSecurityPolicyMetaTests => GetTests("content-security-policy/meta");

    public static TheoryData<string> ContentSecurityPolicyNavigationTests => GetTests("content-security-policy/navigation");

    public static TheoryData<string> ContentSecurityPolicyNonceHidingTests => GetTests("content-security-policy/nonce-hiding");

    public static TheoryData<string> ContentSecurityPolicyObjectSrcTests => GetTests("content-security-policy/object-src");

    public static TheoryData<string> ContentSecurityPolicyParsingTests => GetTests("content-security-policy/parsing");

    public static TheoryData<string> ContentSecurityPolicyPluginTypesTests => GetTests("content-security-policy/plugin-types");

    public static TheoryData<string> ContentSecurityPolicyReportHashTests => GetTests("content-security-policy/report-hash");

    public static TheoryData<string> ContentSecurityPolicyReportingTests => GetTests("content-security-policy/reporting");

    public static TheoryData<string> ContentSecurityPolicyReportingApiTests => GetTests("content-security-policy/reporting-api");

    public static TheoryData<string> ContentSecurityPolicyResourceHintsTests => GetTests("content-security-policy/resource-hints");

    public static TheoryData<string> ContentSecurityPolicySandboxTests => GetTests("content-security-policy/sandbox");

    public static TheoryData<string> ContentSecurityPolicyScriptSrcTests => GetTests("content-security-policy/script-src");

    public static TheoryData<string> ContentSecurityPolicyScriptSrcAttrElemTests => GetTests("content-security-policy/script-src-attr-elem");

    public static TheoryData<string> ContentSecurityPolicySecuritypolicyviolationTests => GetTests("content-security-policy/securitypolicyviolation");

    public static TheoryData<string> ContentSecurityPolicyStrictDynamicUrlTests => GetTests("content-security-policy/strict-dynamic-url");

    public static TheoryData<string> ContentSecurityPolicyStyleSrcTests => GetTests("content-security-policy/style-src");

    public static TheoryData<string> ContentSecurityPolicyStyleSrcAttrElemTests => GetTests("content-security-policy/style-src-attr-elem");

    public static TheoryData<string> ContentSecurityPolicySvgTests => GetTests("content-security-policy/svg");

    public static TheoryData<string> ContentSecurityPolicyUnsafeEvalTests => GetTests("content-security-policy/unsafe-eval");

    public static TheoryData<string> ContentSecurityPolicyUnsafeHashesTests => GetTests("content-security-policy/unsafe-hashes");

    public static TheoryData<string> ContentSecurityPolicyUrlHashesTests => GetTests("content-security-policy/url-hashes");

    public static TheoryData<string> ContentSecurityPolicyWasmUnsafeEvalTests => GetTests("content-security-policy/wasm-unsafe-eval");

    public static TheoryData<string> ContentSecurityPolicyWebrtcTests => GetTests("content-security-policy/webrtc");

    public static TheoryData<string> ContentSecurityPolicyWorkerSrcTests => GetTests("content-security-policy/worker-src");

    public static TheoryData<string> ContentSecurityPolicyXsltTests => GetTests("content-security-policy/xslt");

    public static TheoryData<string> UpgradeInsecureRequestsTests => GetTests("upgrade-insecure-requests");

    public static TheoryData<string> HttpsUpgradesTests => GetTests("https-upgrades");

    public static TheoryData<string> HstsTests => GetTests("hsts");

    public static TheoryData<string> CssColorTests => GetTests("css/css-color", "css/css-color/parsing");

    public static TheoryData<string> CssHighlightApiTests => GetTests("css/css-highlight-api");

    public static TheoryData<string> CssPseudoHighlightCascadeTests => GetTests("css/css-pseudo/highlight-cascade");

    public static TheoryData<string> CssMixinsTests => GetTests("css/css-mixins");

    public static TheoryData<string> CssShadowTests => GetTests("css/css-shadow");

    public static TheoryData<string> CssMediaQueriesTests => GetTests("css/mediaqueries");

    public static TheoryData<string> CssEnvTests => GetTests("css/css-env");

    public static TheoryData<string> CssViewportTests => GetTests("css/css-viewport");

    public static TheoryData<string> CssDeviceAdaptTests => GetTests("css/css-device-adapt");

    public static TheoryData<string> CssTypedOmTests => GetTests("css/css-typed-om");

    public static TheoryData<string> CssParserApiTests => GetTests("css/css-parser-api");

    public static TheoryData<string> CssValuesTests => GetTests("css/css-values");

    public static TheoryData<string> CssEasingTests => GetTests("css/css-easing");

    // The tests of the CSS directories outside of their parsing directory (CssParsing)
    public static TheoryData<string> CssUiTests => GetTests("css/css-ui", "css/css-ui/parsing");

    public static TheoryData<string> CssPseudoTests => GetTests("css/css-pseudo", "css/css-pseudo/parsing", "css/css-pseudo/highlight-cascade");

    public static TheoryData<string> CssFontsTests => GetTests("css/css-fonts", "css/css-fonts/parsing");

    public static TheoryData<string> CssBackgroundsTests => GetTests("css/css-backgrounds", "css/css-backgrounds/parsing");

    public static TheoryData<string> CssLogicalTests => GetTests("css/css-logical", "css/css-logical/parsing");

    public static TheoryData<string> CssDisplayTests => GetTests("css/css-display", "css/css-display/parsing");

    public static TheoryData<string> CssListsTests => GetTests("css/css-lists", "css/css-lists/parsing");

    public static TheoryData<string> CssTextDecorTests => GetTests("css/css-text-decor", "css/css-text-decor/parsing");

    public static TheoryData<string> CssCounterStylesTests => GetTests("css/css-counter-styles");

    public static TheoryData<string> CssBordersTests => GetTests("css/css-borders");

    public static TheoryData<string> CssColorHdrTests => GetTests("css/css-color-hdr");

    public static TheoryData<string> CssScrollbarsTests => GetTests("css/css-scrollbars");

    public static TheoryData<string> CssScrollSnapTests => GetTests("css/css-scroll-snap", "css/css-scroll-snap/parsing");

    public static TheoryData<string> CssScrollAnchoringTests => GetTests("css/css-scroll-anchoring", "css/css-scroll-anchoring/parsing");

    public static TheoryData<string> CssAnchorPositionTests => GetTests("css/css-anchor-position", "css/css-anchor-position/parsing");

    public static TheoryData<string> CssWritingModesTests => GetTests("css/css-writing-modes", "css/css-writing-modes/parsing");

    public static TheoryData<string> CssTextTests => GetTests("css/css-text", "css/css-text/parsing");

    public static TheoryData<string> CssPageTests => GetTests("css/css-page", "css/css-page/parsing");

    public static TheoryData<string> CssBreakTests => GetTests("css/css-break", "css/css-break/parsing");

    public static TheoryData<string> CssRubyTests => GetTests("css/css-ruby", "css/css-ruby/parsing");

    public static TheoryData<string> CssCompositingTests => GetTests("css/compositing", "css/compositing/parsing");

    public static TheoryData<string> CssFillStrokeTests => GetTests("css/fill-stroke");

    public static TheoryData<string> CssFetchingTests => GetTests("css/fetching");

    // The tests of #56 (animations and transitions): the directories of the CSS animations and transitions, of Web Animations, and
    // the animation tests of the other directories (only these files are fetched, tests/Meziantou.Framework.WebPlatform.SpecData/sources.json)
    public static TheoryData<string> CssAnimationsTests => GetTests("css/css-animations", "css/css-animations/parsing");

    public static TheoryData<string> CssTransitionsTests => GetTests("css/css-transitions", "css/css-transitions/parsing");

    public static TheoryData<string> CssViewTransitionsTests => GetTests("css/css-view-transitions", "css/css-view-transitions/parsing");

    public static TheoryData<string> WebAnimationsTests => GetTests("web-animations");

    public static TheoryData<string> CssCss2Tests => GetTests("css/CSS2");

    public static TheoryData<string> CssAlignTests => GetTests("css/css-align", "css/css-align/parsing");

    public static TheoryData<string> CssBoxTests => GetTests("css/css-box", "css/css-box/parsing");

    public static TheoryData<string> CssColorAdjustTests => GetTests("css/css-color-adjust", "css/css-color-adjust/parsing");

    public static TheoryData<string> CssContainTests => GetTests("css/css-contain", "css/css-contain/parsing");

    public static TheoryData<string> CssContentTests => GetTests("css/css-content", "css/css-content/parsing");

    public static TheoryData<string> CssFlexboxTests => GetTests("css/css-flexbox", "css/css-flexbox/parsing");

    public static TheoryData<string> CssGapsTests => GetTests("css/css-gaps", "css/css-gaps/parsing");

    public static TheoryData<string> CssGridTests => GetTests("css/css-grid", "css/css-grid/parsing");

    public static TheoryData<string> CssPaintApiTests => GetTests("css/css-paint-api", "css/css-paint-api/parsing");

    public static TheoryData<string> WorkletsTests => GetTests("worklets");

    public static TheoryData<string> WebAudioTests => GetTests("webaudio");

    public static TheoryData<string> WebCodecsTests => GetTests("webcodecs");

    public static TheoryData<string> CssLayoutApiTests => GetTests("css/css-layout-api");

    public static TheoryData<string> AnimationWorkletTests => GetTests("animation-worklet");

    public static TheoryData<string> SpeculationRulesTests => GetTests("speculation-rules");

    public static TheoryData<string> CssImagesTests => GetTests("css/css-images", "css/css-images/parsing");

    public static TheoryData<string> CssImageAnimationTests => GetTests("css/css-image-animation");

    public static TheoryData<string> CssInlineTests => GetTests("css/css-inline", "css/css-inline/parsing");

    public static TheoryData<string> CssLinkParamsTests => GetTests("css/css-link-params", "css/css-link-params/parsing");

    public static TheoryData<string> CssMaskingTests => GetTests("css/css-masking", "css/css-masking/parsing");

    public static TheoryData<string> CssMulticolTests => GetTests("css/css-multicol", "css/css-multicol/parsing");

    public static TheoryData<string> CssOverflowTests => GetTests("css/css-overflow", "css/css-overflow/parsing");

    public static TheoryData<string> CssPositionTests => GetTests("css/css-position", "css/css-position/parsing");

    public static TheoryData<string> CssShapesTests => GetTests("css/css-shapes", "css/css-shapes/parsing");

    public static TheoryData<string> CssSizeAdjustTests => GetTests("css/css-size-adjust", "css/css-size-adjust/parsing");

    public static TheoryData<string> CssSizingTests => GetTests("css/css-sizing", "css/css-sizing/parsing");

    public static TheoryData<string> CssTablesTests => GetTests("css/css-tables", "css/css-tables/parsing");

    public static TheoryData<string> CssTransformsTests => GetTests("css/css-transforms", "css/css-transforms/parsing");

    public static TheoryData<string> CssFilterEffectsTests => GetTests("css/filter-effects", "css/filter-effects/parsing");

    public static TheoryData<string> CssMotionTests => GetTests("css/motion", "css/motion/parsing");

    public static TheoryData<string> CssWillChangeTests => GetTests("css/css-will-change", "css/css-will-change/parsing");

    public static TheoryData<string> CssRhythmTests => GetTests("css/css-rhythm", "css/css-rhythm/parsing");

    public static TheoryData<string> CssFormsTests => GetTests("css/css-forms", "css/css-forms/parsing");

    public static TheoryData<string> CssOverscrollBehaviorTests => GetTests("css/css-overscroll-behavior", "css/css-overscroll-behavior/parsing");

    public static TheoryData<string> CssForcedColorAdjustTests => GetTests("css/css-forced-color-adjust", "css/css-forced-color-adjust/parsing");

    public static TheoryData<string> SvgGeometryTests => GetTests("svg/geometry");

    public static TheoryData<string> SvgPaintingTests => GetTests("svg/painting");

    /// <summary>The other tests of svg (text, shapes, coordinate systems, structure, interactivity...), except the tests of other groups.</summary>
    public static TheoryData<string> SvgTests => GetTests("svg", SvgExcludedDirectories);

    private static readonly string[] SvgExcludedDirectories = ["svg/types", "svg/path", "svg/geometry", "svg/painting"];


    public static TheoryData<string> AiTests => GetTests("ai");

    public static TheoryData<string> AudioOutputTests => GetTests("audio-output");

    public static TheoryData<string> AudioSessionTests => GetTests("audio-session");

    public static TheoryData<string> AutoplayPolicyDetectionTests => GetTests("autoplay-policy-detection");

    public static TheoryData<string> BackgroundFetchTests => GetTests("background-fetch");

    public static TheoryData<string> BackgroundSyncTests => GetTests("background-sync");

    public static TheoryData<string> BluetoothTests => GetTests("bluetooth");

    public static TheoryData<string> CapturedMouseEventsTests => GetTests("captured-mouse-events");

    public static TheoryData<string> ConnectionAllowlistTests => GetTests("connection-allowlist");

    public static TheoryData<string> ContactsTests => GetTests("contacts");

    public static TheoryData<string> ContentIndexTests => GetTests("content-index");

    public static TheoryData<string> ContenteditableTests => GetTests("contenteditable");

    public static TheoryData<string> CoreAamTests => GetTests("core-aam");

    public static TheoryData<string> CpuPerformanceTests => GetTests("cpu-performance");

    public static TheoryData<string> CssExclusionsTests => GetTests("css/css-exclusions");

    public static TheoryData<string> CssNavigationTests => GetTests("css/css-navigation");

    public static TheoryData<string> DeviceBoundSessionCredentialsTests => GetTests("device-bound-session-credentials");

    public static TheoryData<string> DirectSocketsTests => GetTests("direct-sockets");

    public static TheoryData<string> DpubAamTests => GetTests("dpub-aam");

    public static TheoryData<string> EcmaScriptTests => GetTests("ecmascript");

    public static TheoryData<string> EyeDropperTests => GetTests("eyedropper");

    public static TheoryData<string> FencedFrameTests => GetTests("fenced-frame");

    public static TheoryData<string> FileSystemAccessTests => GetTests("file-system-access");

    public static TheoryData<string> FontAccessTests => GetTests("font-access");

    public static TheoryData<string> GamepadTests => GetTests("gamepad");

    public static TheoryData<string> GraphicsAriaTests => GetTests("graphics-aria");

    public static TheoryData<string> HtmlMediaCaptureTests => GetTests("html-media-capture");

    public static TheoryData<string> HtmlCapabilityDelegationTests => GetTests("html/capability-delegation");

    public static TheoryData<string> InfrastructureTests => GetTests("infrastructure");

    public static TheoryData<string> InputDeviceCapabilitiesTests => GetTests("input-device-capabilities");

    public static TheoryData<string> InstalledAppTests => GetTests("installedapp");

    public static TheoryData<string> ManagedTests => GetTests("managed");

    public static TheoryData<string> NavTrackingMitigationsTests => GetTests("nav-tracking-mitigations");

    public static TheoryData<string> OldTestsTests => GetTests("old-tests");

    public static TheoryData<string> PeriodicBackgroundSyncTests => GetTests("periodic-background-sync");

    public static TheoryData<string> PermissionsRequestTests => GetTests("permissions-request");

    public static TheoryData<string> PermissionsRevokeTests => GetTests("permissions-revoke");

    public static TheoryData<string> PresentationApiTests => GetTests("presentation-api");

    public static TheoryData<string> PrivateClickMeasurementTests => GetTests("private-click-measurement");

    public static TheoryData<string> PushApiTests => GetTests("push-api");

    public static TheoryData<string> RemotePlaybackTests => GetTests("remote-playback");

    public static TheoryData<string> ScreenDetailsTests => GetTests("screen-details");

    public static TheoryData<string> SerialTests => GetTests("serial");

    public static TheoryData<string> SignedExchangeTests => GetTests("signed-exchange");

    public static TheoryData<string> SpeechApiTests => GetTests("speech-api");

    public static TheoryData<string> SubAppsTests => GetTests("subapps");

    public static TheoryData<string> TrustTokensTests => GetTests("trust-tokens");

    public static TheoryData<string> WebBundleTests => GetTests("web-bundle");

    public static TheoryData<string> WebInstallTests => GetTests("web-install");

    public static TheoryData<string> WebMonetizationTests => GetTests("web-monetization");

    public static TheoryData<string> WebNfcTests => GetTests("web-nfc");

    public static TheoryData<string> WebOtpTests => GetTests("web-otp");

    public static TheoryData<string> WebDriverTests => GetTests("webdriver");

    public static TheoryData<string> WebHidTests => GetTests("webhid");

    public static TheoryData<string> WebMidiTests => GetTests("webmidi");

    public static TheoryData<string> WebNNTests => GetTests("webnn");

    public static TheoryData<string> WebRtcTests => GetTests("webrtc");

    public static TheoryData<string> WebRtcEncodedTransformTests => GetTests("webrtc-encoded-transform");

    public static TheoryData<string> WebRtcExtensionsTests => GetTests("webrtc-extensions");

    public static TheoryData<string> WebRtcIceTests => GetTests("webrtc-ice");

    public static TheoryData<string> WebRtcIdentityTests => GetTests("webrtc-identity");

    public static TheoryData<string> WebRtcPriorityTests => GetTests("webrtc-priority");

    public static TheoryData<string> WebRtcStatsTests => GetTests("webrtc-stats");

    public static TheoryData<string> WebRtcSvcTests => GetTests("webrtc-svc");

    public static TheoryData<string> WebTransportTests => GetTests("webtransport");

    public static TheoryData<string> WebUsbTests => GetTests("webusb");

    public static TheoryData<string> WebXRTests => GetTests("webxr");

    public static TheoryData<string> WindowManagementTests => GetTests("window-management");

    /// <summary>The parsing and serialization of the values of the CSS properties (css/*/parsing), except the tests of other groups.</summary>
    public static TheoryData<string> CssParsingTests => GetTests(CssParsingDirectory, CssParsingExcludedDirectories);

    private const string CssParsingDirectory = "css/*/parsing";

    private static readonly string[] CssParsingExcludedDirectories = ["css/selectors/parsing"];

    private static readonly string[] WebMessagingExcludedDirectories = ["webmessaging/broadcastchannel", "webmessaging/message-channels"];

    /// <summary>Returns the subdirectories of a directory of the test suite, to run only the files at its root.</summary>
    private static string[] GetSubdirectories(string directory)
    {
        var path = Path.Combine(WptPaths.Wpt, directory);
        return Directory.Exists(path) ? [.. Directory.EnumerateDirectories(path).Select(d => directory + "/" + Path.GetFileName(d)).Order(StringComparer.Ordinal)] : [];
    }

    private static TheoryData<string> GetTests(string directory, params string[] excludedDirectories)
    {
        var data = new TheoryData<string>();
        // WPT_FILTER restricts the tests to the ones whose id contains the value, or one of the values separated by '|' (useful
        // while debugging, or to update the expectations of some tests)
        var filters = Environment.GetEnvironmentVariable("WPT_FILTER") is { Length: > 0 } filterValue ? filterValue.Split('|', StringSplitOptions.RemoveEmptyEntries) : null;
        foreach (var test in Discover(directory, excludedDirectories).Tests)
        {
            if (filters is not null && !Array.Exists(filters, filter => test.Id.Contains(filter, StringComparison.Ordinal)))
                continue;

            data.Add(test.Id);
        }

        return data;
    }

    // The tests of a directory are discovered once, when the test cases are enumerated: reading the files of a large directory
    // for each test is quadratic, and the test cases of all the groups are enumerated whichever tests run
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<DiscoveredDirectory>> DiscoveredTests = new(StringComparer.Ordinal);

    private sealed class DiscoveredDirectory(List<WptTest> tests)
    {
        public List<WptTest> Tests { get; } = tests;

        public Dictionary<string, WptTest> ById { get; } = tests.ToDictionary(t => t.Id, StringComparer.Ordinal);
    }

    private static DiscoveredDirectory Discover(string directory, string[] excludedDirectories)
        => DiscoveredTests.GetOrAdd(directory + "|" + string.Join("|", excludedDirectories), _ => new(() => new DiscoveredDirectory([.. WptTestDiscovery.Discover(directory, excludedDirectories)]))).Value;

    private static void Run(string directory, string id, params string[] excludedDirectories)
    {
        var test = Discover(directory, excludedDirectories).ById[id];
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var result = WptTestRunner.Run(test);

        // A test whose result is not the expected one runs again once, as with the --retry-unexpected option of wptrunner:
        // the tests run in parallel, and on a loaded machine (e.g. the CI agents) a test can exceed its timeout or observe
        // another order of its asynchronous steps. A regression still fails.
        if (!WptExpectations.UpdateMode && WptExpectations.GetDifferences(test, result) is not null)
        {
            stopwatch.Restart();
            result = WptTestRunner.Run(test);
        }

        WptReport.Append(test, result, stopwatch.Elapsed);
        WptExpectations.Check(test, result);
    }

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DomTests))]
    public void Dom(string test) => Run("dom", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ShadowDomTests))]
    public void ShadowDom(string test) => Run("shadow-dom", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssSelectorsTests))]
    public void CssSelectors(string test) => Run("css/selectors", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DomParsingTests))]
    public void DomParsing(string test) => Run("domparsing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DomXPathTests))]
    public void DomXPath(string test) => Run("domxpath", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(XmlTests))]
    public void Xml(string test) => Run("xml", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlDomTests))]
    public void HtmlDom(string test) => Run("html/dom", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgTypesTests))]
    public void SvgTypes(string test) => Run("svg/types", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgPathTests))]
    public void SvgPath(string test) => Run("svg/path", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlFormsTests))]
    public void HtmlForms(string test) => Run("html/semantics/forms", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCssomTests))]
    public void CssCssom(string test) => Run("css/cssom", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssSyntaxTests))]
    public void CssSyntax(string test) => Run("css/css-syntax", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SanitizerApiTests))]
    public void SanitizerApi(string test) => Run("sanitizer-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(TrustedTypesTests))]
    public void TrustedTypes(string test) => Run("trusted-types", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssGeometryTests))]
    public void CssGeometry(string test) => Run("css/geometry", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCascadeTests))]
    public void CssCascade(string test) => Run("css/css-cascade", test, "css/css-cascade/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssContainerQueriesTests))]
    public void CssContainerQueries(string test) => Run("css/css-conditional/container-queries", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlInfrastructureTests))]
    public void HtmlInfrastructure(string test) => Run("html/infrastructure", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlPopoversTests))]
    public void HtmlPopovers(string test) => Run("html/semantics/popovers", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlCommandTests))]
    public void HtmlCommands(string test) => Run("html/semantics/the-button-element/command-and-commandfor", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CustomElementsTests))]
    public void CustomElements(string test) => Run("custom-elements", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SelectionTests))]
    public void Selection(string test) => Run("selection", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EditingTests))]
    public void Editing(string test) => Run("editing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlGroupingContentTests))]
    public void HtmlGroupingContent(string test) => Run("html/semantics/grouping-content", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlSemanticsSelectorsTests))]
    public void HtmlSemanticsSelectors(string test) => Run("html/semantics/selectors", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlTextLevelSemanticsTests))]
    public void HtmlTextLevelSemantics(string test) => Run("html/semantics/text-level-semantics", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlTabularDataTests))]
    public void HtmlTabularData(string test) => Run("html/semantics/tabular-data", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlEditsTests))]
    public void HtmlEdits(string test) => Run("html/semantics/edits", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlSectionsTests))]
    public void HtmlSections(string test) => Run("html/semantics/sections", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlInteractiveElementsTests))]
    public void HtmlInteractiveElements(string test) => Run("html/semantics/interactive-elements", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlMenuTests))]
    public void HtmlMenu(string test) => Run("html/semantics/menu", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlDisabledElementsTests))]
    public void HtmlDisabledElements(string test) => Run("html/semantics/disabled-elements", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlLinksTests))]
    public void HtmlLinks(string test) => Run("html/semantics/links", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlDocumentMetadataTests))]
    public void HtmlDocumentMetadata(string test) => Run("html/semantics/document-metadata", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlEmbeddedContentTests))]
    public void HtmlEmbeddedContent(string test) => Run("html/semantics/embedded-content", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MathMLTests))]
    public void MathML(string test) => Run("mathml", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AcidTests))]
    public void Acid(string test) => Run("acid", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlPermissionElementTests))]
    public void HtmlPermissionElement(string test) => Run("html/semantics/permission-element", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlInterestForTests))]
    public void HtmlInterestFor(string test) => Run("html/semantics/interestfor", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlScriptingTests))]
    public void HtmlScripting(string test) => Run("html/semantics/scripting-1", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlSemanticsTests))]
    public void HtmlSemantics(string test) => Run("html/semantics", test, GetSubdirectories("html/semantics"));

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlTimersTests))]
    public void HtmlTimers(string test) => Run("html/webappapis/timers", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlDynamicMarkupInsertionTests))]
    public void HtmlDynamicMarkupInsertion(string test) => Run("html/webappapis/dynamic-markup-insertion", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlSyntaxTests))]
    public void HtmlSyntax(string test) => Run("html/syntax", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EncodingTests))]
    public void Encoding(string test) => Run("encoding", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EncodingDetectionTests))]
    public void EncodingDetection(string test) => Run("encoding-detection", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UrlTests))]
    public void Url(string test) => Run("url", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UrlPatternTests))]
    public void UrlPattern(string test) => Run("urlpattern", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebIdlTests))]
    public void WebIdl(string test) => Run("webidl", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FileApiTests))]
    public void FileApi(string test) => Run("FileAPI", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BroadcastChannelTests))]
    public void BroadcastChannel(string test) => Run("webmessaging/broadcastchannel", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MessageChannelTests))]
    public void MessageChannel(string test) => Run("webmessaging/message-channels", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebMessagingTests))]
    public void WebMessaging(string test) => Run("webmessaging", test, WebMessagingExcludedDirectories);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WorkersTests))]
    public void Workers(string test) => Run("workers", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SecureContextsTests))]
    public void SecureContexts(string test) => Run("secure-contexts", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlWebAppApisTests))]
    public void HtmlWebAppApis(string test) => Run("html/webappapis", test, "html/webappapis/timers", "html/webappapis/dynamic-markup-insertion");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UiEventsTests))]
    public void UiEvents(string test) => Run("uievents", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PointerEventsTests))]
    public void PointerEvents(string test) => Run("pointerevents", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(TouchEventsTests))]
    public void TouchEvents(string test) => Run("touch-events", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlUserActivationTests))]
    public void HtmlUserActivation(string test) => Run("html/user-activation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CloseWatcherTests))]
    public void CloseWatcher(string test) => Run("close-watcher", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScrollToTextFragmentTests))]
    public void ScrollToTextFragment(string test) => Run("scroll-to-text-fragment", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CorsTests))]
    public void Cors(string test) => Run("cors", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FullscreenTests))]
    public void Fullscreen(string test) => Run("fullscreen", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PointerLockTests))]
    public void PointerLock(string test) => Run("pointerlock", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SchedulerTests))]
    public void Scheduler(string test) => Run("scheduler", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(RequestIdleCallbackTests))]
    public void RequestIdleCallback(string test) => Run("requestidlecallback", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PermissionsTests))]
    public void Permissions(string test) => Run("permissions", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MimeSniffTests))]
    public void MimeSniff(string test) => Run("mimesniff", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(JsTests))]
    public void Js(string test) => Run("js", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(JsSelfProfilingTests))]
    public void JsSelfProfiling(string test) => Run("js-self-profiling", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebLocksTests))]
    public void WebLocks(string test) => Run("web-locks", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(StorageTests))]
    public void Storage(string test) => Run("storage", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FileSystemTests))]
    public void FileSystem(string test) => Run("fs", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FocusTests))]
    public void Focus(string test) => Run("focus", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InertTests))]
    public void Inert(string test) => Run("inert", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InputEventsTests))]
    public void InputEvents(string test) => Run("input-events", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DensitySizeCorrectionTests))]
    public void DensitySizeCorrection(string test) => Run("density-size-correction", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PageVisibilityTests))]
    public void PageVisibility(string test) => Run("page-visibility", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HrTimeTests))]
    public void HrTime(string test) => Run("hr-time", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlHistoryTests))]
    public void HtmlHistory(string test) => Run("html/browsers/history", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlWindowsTests))]
    public void HtmlWindows(string test) => Run("html/browsers/windows", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlOriginTests))]
    public void HtmlOrigin(string test) => Run("html/browsers/origin", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlBrowsingTheWebTests))]
    public void HtmlBrowsingTheWeb(string test) => Run("html/browsers/browsing-the-web", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlTheWindowObjectTests))]
    public void HtmlTheWindowObject(string test) => Run("html/browsers/the-window-object", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlTheWindowProxyExoticObjectTests))]
    public void HtmlTheWindowProxyExoticObject(string test) => Run("html/browsers/the-windowproxy-exotic-object", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlSandboxingTests))]
    public void HtmlSandboxing(string test) => Run("html/browsers/sandboxing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlCrossOriginOpenerPolicyTests))]
    public void HtmlCrossOriginOpenerPolicy(string test) => Run("html/cross-origin-opener-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlCrossOriginEmbedderPolicyTests))]
    public void HtmlCrossOriginEmbedderPolicy(string test) => Run("html/cross-origin-embedder-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlDocumentIsolationPolicyTests))]
    public void HtmlDocumentIsolationPolicy(string test) => Run("html/document-isolation-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlAnonymousIframeTests))]
    public void HtmlAnonymousIframe(string test) => Run("html/anonymous-iframe", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlLinkTypesTests))]
    public void HtmlLinkTypes(string test) => Run("html/links", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssNestingTests))]
    public void CssNesting(string test) => Run("css/css-nesting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssConditionalTests))]
    public void CssConditional(string test) => Run("css/css-conditional", test, "css/css-conditional/container-queries", "css/css-conditional/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssVariablesTests))]
    public void CssVariables(string test) => Run("css/css-variables", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPropertiesValuesApiTests))]
    public void CssPropertiesValuesApi(string test) => Run("css/css-properties-values-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFontLoadingTests))]
    public void CssFontLoading(string test) => Run("css/css-font-loading", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlInteractionTests))]
    public void HtmlInteraction(string test) => Run("html/interaction", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(StreamsTests))]
    public void Streams(string test) => Run("streams", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AccessibilityTests))]
    public void Accessibility(string test) => Run("accessibility", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AccNameTests))]
    public void AccName(string test) => Run("accname", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlAamTests))]
    public void HtmlAam(string test) => Run("html-aam", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgAamTests))]
    public void SvgAam(string test) => Run("svg-aam", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WaiAriaTests))]
    public void WaiAria(string test) => Run("wai-aria", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlEditingTests))]
    public void HtmlEditing(string test) => Run("html/editing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BeaconTests))]
    public void Beacon(string test) => Run("beacon", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ClipboardApisTests))]
    public void ClipboardApis(string test) => Run("clipboard-apis", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GeolocationTests))]
    public void Geolocation(string test) => Run("geolocation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NotificationsTests))]
    public void Notifications(string test) => Run("notifications", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(VibrationTests))]
    public void Vibration(string test) => Run("vibration", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebShareTests))]
    public void WebShare(string test) => Run("web-share", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebMcpTests))]
    public void WebMcp(string test) => Run("webmcp", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EntriesApiTests))]
    public void EntriesApi(string test) => Run("entries-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BadgingTests))]
    public void Badging(string test) => Run("badging", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BatteryStatusTests))]
    public void BatteryStatus(string test) => Run("battery-status", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScreenWakeLockTests))]
    public void ScreenWakeLock(string test) => Run("screen-wake-lock", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(KeyboardLockTests))]
    public void KeyboardLock(string test) => Run("keyboard-lock", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GenericSensorTests))]
    public void GenericSensor(string test) => Run("generic-sensor", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AccelerometerTests))]
    public void Accelerometer(string test) => Run("accelerometer", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GyroscopeTests))]
    public void Gyroscope(string test) => Run("gyroscope", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MagnetometerTests))]
    public void Magnetometer(string test) => Run("magnetometer", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AmbientLightTests))]
    public void AmbientLight(string test) => Run("ambient-light", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(OrientationSensorTests))]
    public void OrientationSensor(string test) => Run("orientation-sensor", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ProximityTests))]
    public void Proximity(string test) => Run("proximity", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GeolocationSensorTests))]
    public void GeolocationSensor(string test) => Run("geolocation-sensor", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(OrientationEventTests))]
    public void OrientationEvent(string test) => Run("orientation-event", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NetInfoTests))]
    public void NetInfo(string test) => Run("netinfo", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DeviceMemoryTests))]
    public void DeviceMemory(string test) => Run("device-memory", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebAuthnTests))]
    public void WebAuthn(string test) => Run("webauthn", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CredentialManagementTests))]
    public void CredentialManagement(string test) => Run("credential-management", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PaymentRequestTests))]
    public void PaymentRequest(string test) => Run("payment-request", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PaymentMethodBasicCardTests))]
    public void PaymentMethodBasicCard(string test) => Run("payment-method-basic-card", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PaymentMethodIdTests))]
    public void PaymentMethodId(string test) => Run("payment-method-id", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PaymentMethodManifestTests))]
    public void PaymentMethodManifest(string test) => Run("payment-method-manifest", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MerchantValidationTests))]
    public void MerchantValidation(string test) => Run("merchant-validation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SecurePaymentConfirmationTests))]
    public void SecurePaymentConfirmation(string test) => Run("secure-payment-confirmation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FedCmTests))]
    public void FedCm(string test) => Run("fedcm", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DigitalCredentialsTests))]
    public void DigitalCredentials(string test) => Run("digital-credentials", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebBasedPaymentHandlerTests))]
    public void WebBasedPaymentHandler(string test) => Run("web-based-payment-handler", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SaveDataTests))]
    public void SaveData(string test) => Run("savedata", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GpcTests))]
    public void Gpc(string test) => Run("gpc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ClearSiteDataTests))]
    public void ClearSiteData(string test) => Run("clear-site-data", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SubresourceIntegrityTests))]
    public void SubresourceIntegrity(string test) => Run("subresource-integrity", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(KeyboardMapTests))]
    public void KeyboardMap(string test) => Run("keyboard-map", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaSessionTests))]
    public void MediaSession(string test) => Run("mediasession", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PageLifecycleTests))]
    public void PageLifecycle(string test) => Run("page-lifecycle", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DocumentPolicyTests))]
    public void DocumentPolicy(string test) => Run("document-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ComputePressureTests))]
    public void ComputePressure(string test) => Run("compute-pressure", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(IdleDetectionTests))]
    public void IdleDetection(string test) => Run("idle-detection", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DevicePostureTests))]
    public void DevicePosture(string test) => Run("device-posture", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScreenOrientationTests))]
    public void ScreenOrientation(string test) => Run("screen-orientation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(VirtualKeyboardTests))]
    public void VirtualKeyboard(string test) => Run("virtual-keyboard", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ViewportSegmentsTests))]
    public void ViewportSegments(string test) => Run("viewport-segments", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ClientHintsTests))]
    public void ClientHints(string test) => Run("client-hints", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UAClientHintsTests))]
    public void UAClientHints(string test) => Run("ua-client-hints", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CookiesTests))]
    public void Cookies(string test) => Run("cookies", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CookieStoreTests))]
    public void CookieStore(string test) => Run("cookiestore", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(StorageAccessApiTests))]
    public void StorageAccessApi(string test) => Run("storage-access-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebSocketsTests))]
    public void WebSockets(string test) => Run("websockets", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EventSourceTests))]
    public void EventSource(string test) => Run("eventsource", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PreloadTests))]
    public void Preload(string test) => Run("preload", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PermissionsPolicyTests))]
    public void PermissionsPolicy(string test) => Run("permissions-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ResizeObserverTests))]
    public void ResizeObserver(string test) => Run("resize-observer", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(IntersectionObserverTests))]
    public void IntersectionObserver(string test) => Run("intersection-observer", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PictureInPictureTests))]
    public void PictureInPicture(string test) => Run("picture-in-picture", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DocumentPictureInPictureTests))]
    public void DocumentPictureInPicture(string test) => Run("document-picture-in-picture", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(LoadingTests))]
    public void Loading(string test) => Run("loading", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(LayoutInstabilityTests))]
    public void LayoutInstability(string test) => Run("layout-instability", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ApngTests))]
    public void Apng(string test) => Run("apng", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(JpegXlTests))]
    public void JpegXl(string test) => Run("jpegxl", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PngTests))]
    public void Png(string test) => Run("png", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ImageBitmapRenderingContextTests))]
    public void ImageBitmapRenderingContext(string test) => Run("imagebitmap-renderingcontext", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlCanvasTests))]
    public void HtmlCanvas(string test) => Run("html/canvas", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PaintTimingTests))]
    public void PaintTiming(string test) => Run("paint-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(LargestContentfulPaintTests))]
    public void LargestContentfulPaint(string test) => Run("largest-contentful-paint", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ElementTimingTests))]
    public void ElementTiming(string test) => Run("element-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContainerTimingTests))]
    public void ContainerTiming(string test) => Run("container-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SoftNavigationHeuristicsTests))]
    public void SoftNavigationHeuristics(string test) => Run("soft-navigation-heuristics", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScrollPerformanceTimingTests))]
    public void ScrollPerformanceTiming(string test) => Run("scroll-performance-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentDprTests))]
    public void ContentDpr(string test) => Run("content-dpr", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DelegatedInkTests))]
    public void DelegatedInk(string test) => Run("delegated-ink", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureFromElementTests))]
    public void MediaCaptureFromElement(string test) => Run("mediacapture-fromelement", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureStreamsTests))]
    public void MediaCaptureStreams(string test) => Run("mediacapture-streams", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureImageTests))]
    public void MediaCaptureImage(string test) => Run("mediacapture-image", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureInsertableStreamsTests))]
    public void MediaCaptureInsertableStreams(string test) => Run("mediacapture-insertable-streams", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureExtensionsTests))]
    public void MediaCaptureExtensions(string test) => Run("mediacapture-extensions", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureHandleTests))]
    public void MediaCaptureHandle(string test) => Run("mediacapture-handle", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureRegionTests))]
    public void MediaCaptureRegion(string test) => Run("mediacapture-region", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCaptureRecordTests))]
    public void MediaCaptureRecord(string test) => Run("mediacapture-record", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(VideoRvfcTests))]
    public void VideoRvfc(string test) => Run("video-rvfc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaCapabilitiesTests))]
    public void MediaCapabilities(string test) => Run("media-capabilities", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScreenCaptureTests))]
    public void ScreenCapture(string test) => Run("screen-capture", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MstContentHintTests))]
    public void MstContentHint(string test) => Run("mst-content-hint", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ShapeDetectionTests))]
    public void ShapeDetection(string test) => Run("shape-detection", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebGLTests))]
    public void WebGL(string test) => Run("webgl", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebGpuTests))]
    public void WebGpu(string test) => Run("webgpu", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EventTimingTests))]
    public void EventTiming(string test) => Run("event-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ForcedColorsModeTests))]
    public void ForcedColorsMode(string test) => Run("forced-colors-mode", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ResourceTimingTests))]
    public void ResourceTiming(string test) => Run("resource-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PerformanceTimelineTests))]
    public void PerformanceTimeline(string test) => Run("performance-timeline", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UserTimingTests))]
    public void UserTiming(string test) => Run("user-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(LongTaskTimingTests))]
    public void LongTaskTiming(string test) => Run("longtask-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(LongAnimationFrameTests))]
    public void LongAnimationFrame(string test) => Run("long-animation-frame", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(IsInputPendingTests))]
    public void IsInputPending(string test) => Run("is-input-pending", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ServerTimingTests))]
    public void ServerTiming(string test) => Run("server-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(TimingEntryTypesRegistryTests))]
    public void TimingEntryTypesRegistry(string test) => Run("timing-entrytypes-registry", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NavigationTimingTests))]
    public void NavigationTiming(string test) => Run("navigation-timing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ImportMapsTests))]
    public void ImportMaps(string test) => Run("import-maps", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(VisualViewportTests))]
    public void VisualViewport(string test) => Run("visual-viewport", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ViewportTests))]
    public void Viewport(string test) => Run("viewport", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScrollAnimationsTests))]
    public void ScrollAnimations(string test) => Run("scroll-animations", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebStorageTests))]
    public void WebStorage(string test) => Run("webstorage", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(IndexedDBTests))]
    public void IndexedDB(string test) => Run("IndexedDB", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CacheStorageTests))]
    public void CacheStorage(string test) => Run("service-workers/cache-storage", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ServiceWorkerTests))]
    public void ServiceWorkers(string test) => Run("service-workers", test, "service-workers/cache-storage");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CompressionTests))]
    public void Compression(string test) => Run("compression", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebCryptoApiTests))]
    public void WebCryptoApi(string test) => Run("WebCryptoAPI", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WasmTests))]
    public void Wasm(string test) => Run("wasm", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebVttTests))]
    public void WebVtt(string test) => Run("webvtt", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaSourceTests))]
    public void MediaSource(string test) => Run("media-source", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MediaPlaybackQualityTests))]
    public void MediaPlaybackQuality(string test) => Run("media-playback-quality", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EncryptedMediaTests))]
    public void EncryptedMedia(string test) => Run("encrypted-media", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ConsoleTests))]
    public void ConsoleApi(string test) => Run("console", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CompatTests))]
    public void Compat(string test) => Run("compat", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(QuirksTests))]
    public void Quirks(string test) => Run("quirks", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlXhtmlSyntaxTests))]
    public void HtmlXhtmlSyntax(string test) => Run("html/the-xhtml-syntax", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlMetaTests))]
    public void HtmlMeta(string test) => Run("html/meta", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlObsoleteTests))]
    public void HtmlObsolete(string test) => Run("html/obsolete", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlOfflineTests))]
    public void HtmlOffline(string test) => Run("html/browsers/offline", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlRenderingTests))]
    public void HtmlRendering(string test) => Run("html/rendering", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCssomViewTests))]
    public void CssCssomView(string test) => Run("css/cssom-view", test, "css/cssom-view/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(XhrTests))]
    public void Xhr(string test) => Run("xhr", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FetchApiTests))]
    public void FetchApi(string test) => Run("fetch/api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FetchDataUrlsTests))]
    public void FetchDataUrls(string test) => Run("fetch/data-urls", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FetchTests))]
    public void Fetch(string test) => Run("fetch", test, "fetch/api", "fetch/data-urls");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NavigationApiTests))]
    public void NavigationApi(string test) => Run("navigation-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ReferrerPolicyTests))]
    public void ReferrerPolicy(string test) => Run("referrer-policy", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MixedContentTests))]
    public void MixedContent(string test) => Run("mixed-content", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(XFrameOptionsTests))]
    public void XFrameOptions(string test) => Run("x-frame-options", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ReportingTests))]
    public void Reporting(string test) => Run("reporting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NetworkErrorLoggingTests))]
    public void NetworkErrorLogging(string test) => Run("network-error-logging", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(MeasureMemoryTests))]
    public void MeasureMemory(string test) => Run("measure-memory", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DeprecationReportingTests))]
    public void DeprecationReporting(string test) => Run("deprecation-reporting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InterventionReportingTests))]
    public void InterventionReporting(string test) => Run("intervention-reporting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyBaseUriTests))]
    public void ContentSecurityPolicyBaseUri(string test) => Run("content-security-policy/base-uri", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyBlobTests))]
    public void ContentSecurityPolicyBlob(string test) => Run("content-security-policy/blob", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyChildSrcTests))]
    public void ContentSecurityPolicyChildSrc(string test) => Run("content-security-policy/child-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyConnectSrcTests))]
    public void ContentSecurityPolicyConnectSrc(string test) => Run("content-security-policy/connect-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyDefaultSrcTests))]
    public void ContentSecurityPolicyDefaultSrc(string test) => Run("content-security-policy/default-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyEmbeddedEnforcementTests))]
    public void ContentSecurityPolicyEmbeddedEnforcement(string test) => Run("content-security-policy/embedded-enforcement", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyFontSrcTests))]
    public void ContentSecurityPolicyFontSrc(string test) => Run("content-security-policy/font-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyFormActionTests))]
    public void ContentSecurityPolicyFormAction(string test) => Run("content-security-policy/form-action", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyFrameAncestorsTests))]
    public void ContentSecurityPolicyFrameAncestors(string test) => Run("content-security-policy/frame-ancestors", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyFrameSrcTests))]
    public void ContentSecurityPolicyFrameSrc(string test) => Run("content-security-policy/frame-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyGenTests))]
    public void ContentSecurityPolicyGen(string test) => Run("content-security-policy/gen", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyGenericTests))]
    public void ContentSecurityPolicyGeneric(string test) => Run("content-security-policy/generic", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyImgSrcTests))]
    public void ContentSecurityPolicyImgSrc(string test) => Run("content-security-policy/img-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyInheritanceTests))]
    public void ContentSecurityPolicyInheritance(string test) => Run("content-security-policy/inheritance", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyInsideWorkerTests))]
    public void ContentSecurityPolicyInsideWorker(string test) => Run("content-security-policy/inside-worker", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyMediaSrcTests))]
    public void ContentSecurityPolicyMediaSrc(string test) => Run("content-security-policy/media-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyMetaTests))]
    public void ContentSecurityPolicyMeta(string test) => Run("content-security-policy/meta", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyNavigationTests))]
    public void ContentSecurityPolicyNavigation(string test) => Run("content-security-policy/navigation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyNonceHidingTests))]
    public void ContentSecurityPolicyNonceHiding(string test) => Run("content-security-policy/nonce-hiding", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyObjectSrcTests))]
    public void ContentSecurityPolicyObjectSrc(string test) => Run("content-security-policy/object-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyParsingTests))]
    public void ContentSecurityPolicyParsing(string test) => Run("content-security-policy/parsing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyPluginTypesTests))]
    public void ContentSecurityPolicyPluginTypes(string test) => Run("content-security-policy/plugin-types", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyReportHashTests))]
    public void ContentSecurityPolicyReportHash(string test) => Run("content-security-policy/report-hash", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyReportingTests))]
    public void ContentSecurityPolicyReporting(string test) => Run("content-security-policy/reporting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyReportingApiTests))]
    public void ContentSecurityPolicyReportingApi(string test) => Run("content-security-policy/reporting-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyResourceHintsTests))]
    public void ContentSecurityPolicyResourceHints(string test) => Run("content-security-policy/resource-hints", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicySandboxTests))]
    public void ContentSecurityPolicySandbox(string test) => Run("content-security-policy/sandbox", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyScriptSrcTests))]
    public void ContentSecurityPolicyScriptSrc(string test) => Run("content-security-policy/script-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyScriptSrcAttrElemTests))]
    public void ContentSecurityPolicyScriptSrcAttrElem(string test) => Run("content-security-policy/script-src-attr-elem", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicySecuritypolicyviolationTests))]
    public void ContentSecurityPolicySecuritypolicyviolation(string test) => Run("content-security-policy/securitypolicyviolation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyStrictDynamicUrlTests))]
    public void ContentSecurityPolicyStrictDynamicUrl(string test) => Run("content-security-policy/strict-dynamic-url", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyStyleSrcTests))]
    public void ContentSecurityPolicyStyleSrc(string test) => Run("content-security-policy/style-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyStyleSrcAttrElemTests))]
    public void ContentSecurityPolicyStyleSrcAttrElem(string test) => Run("content-security-policy/style-src-attr-elem", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicySvgTests))]
    public void ContentSecurityPolicySvg(string test) => Run("content-security-policy/svg", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyUnsafeEvalTests))]
    public void ContentSecurityPolicyUnsafeEval(string test) => Run("content-security-policy/unsafe-eval", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyUnsafeHashesTests))]
    public void ContentSecurityPolicyUnsafeHashes(string test) => Run("content-security-policy/unsafe-hashes", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyUrlHashesTests))]
    public void ContentSecurityPolicyUrlHashes(string test) => Run("content-security-policy/url-hashes", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyWasmUnsafeEvalTests))]
    public void ContentSecurityPolicyWasmUnsafeEval(string test) => Run("content-security-policy/wasm-unsafe-eval", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyWebrtcTests))]
    public void ContentSecurityPolicyWebrtc(string test) => Run("content-security-policy/webrtc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyWorkerSrcTests))]
    public void ContentSecurityPolicyWorkerSrc(string test) => Run("content-security-policy/worker-src", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentSecurityPolicyXsltTests))]
    public void ContentSecurityPolicyXslt(string test) => Run("content-security-policy/xslt", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(UpgradeInsecureRequestsTests))]
    public void UpgradeInsecureRequests(string test) => Run("upgrade-insecure-requests", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HttpsUpgradesTests))]
    public void HttpsUpgrades(string test) => Run("https-upgrades", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HstsTests))]
    public void Hsts(string test) => Run("hsts", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssColorTests))]
    public void CssColor(string test) => Run("css/css-color", test, "css/css-color/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssHighlightApiTests))]
    public void CssHighlightApi(string test) => Run("css/css-highlight-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPseudoHighlightCascadeTests))]
    public void CssPseudoHighlightCascade(string test) => Run("css/css-pseudo/highlight-cascade", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssMixinsTests))]
    public void CssMixins(string test) => Run("css/css-mixins", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssShadowTests))]
    public void CssShadow(string test) => Run("css/css-shadow", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssMediaQueriesTests))]
    public void CssMediaQueries(string test) => Run("css/mediaqueries", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssEnvTests))]
    public void CssEnv(string test) => Run("css/css-env", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssViewportTests))]
    public void CssViewport(string test) => Run("css/css-viewport", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssDeviceAdaptTests))]
    public void CssDeviceAdapt(string test) => Run("css/css-device-adapt", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTypedOmTests))]
    public void CssTypedOm(string test) => Run("css/css-typed-om", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssParserApiTests))]
    public void CssParserApi(string test) => Run("css/css-parser-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssValuesTests))]
    public void CssValues(string test) => Run("css/css-values", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssEasingTests))]
    public void CssEasing(string test) => Run("css/css-easing", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssUiTests))]
    public void CssUi(string test) => Run("css/css-ui", test, "css/css-ui/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPseudoTests))]
    public void CssPseudo(string test) => Run("css/css-pseudo", test, "css/css-pseudo/parsing", "css/css-pseudo/highlight-cascade");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFontsTests))]
    public void CssFonts(string test) => Run("css/css-fonts", test, "css/css-fonts/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssBackgroundsTests))]
    public void CssBackgrounds(string test) => Run("css/css-backgrounds", test, "css/css-backgrounds/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssLogicalTests))]
    public void CssLogical(string test) => Run("css/css-logical", test, "css/css-logical/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssDisplayTests))]
    public void CssDisplay(string test) => Run("css/css-display", test, "css/css-display/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssListsTests))]
    public void CssLists(string test) => Run("css/css-lists", test, "css/css-lists/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTextDecorTests))]
    public void CssTextDecor(string test) => Run("css/css-text-decor", test, "css/css-text-decor/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCounterStylesTests))]
    public void CssCounterStyles(string test) => Run("css/css-counter-styles", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssBordersTests))]
    public void CssBorders(string test) => Run("css/css-borders", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssColorHdrTests))]
    public void CssColorHdr(string test) => Run("css/css-color-hdr", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssScrollbarsTests))]
    public void CssScrollbars(string test) => Run("css/css-scrollbars", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssScrollSnapTests))]
    public void CssScrollSnap(string test) => Run("css/css-scroll-snap", test, "css/css-scroll-snap/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssScrollAnchoringTests))]
    public void CssScrollAnchoring(string test) => Run("css/css-scroll-anchoring", test, "css/css-scroll-anchoring/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssAnchorPositionTests))]
    public void CssAnchorPosition(string test) => Run("css/css-anchor-position", test, "css/css-anchor-position/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssWritingModesTests))]
    public void CssWritingModes(string test) => Run("css/css-writing-modes", test, "css/css-writing-modes/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTextTests))]
    public void CssText(string test) => Run("css/css-text", test, "css/css-text/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPageTests))]
    public void CssPage(string test) => Run("css/css-page", test, "css/css-page/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssBreakTests))]
    public void CssBreak(string test) => Run("css/css-break", test, "css/css-break/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssRubyTests))]
    public void CssRuby(string test) => Run("css/css-ruby", test, "css/css-ruby/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCompositingTests))]
    public void CssCompositing(string test) => Run("css/compositing", test, "css/compositing/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFillStrokeTests))]
    public void CssFillStroke(string test) => Run("css/fill-stroke", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFetchingTests))]
    public void CssFetching(string test) => Run("css/fetching", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssAnimationsTests))]
    public void CssAnimations(string test) => Run("css/css-animations", test, "css/css-animations/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTransitionsTests))]
    public void CssTransitions(string test) => Run("css/css-transitions", test, "css/css-transitions/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssViewTransitionsTests))]
    public void CssViewTransitions(string test) => Run("css/css-view-transitions", test, "css/css-view-transitions/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebAnimationsTests))]
    public void WebAnimations(string test) => Run("web-animations", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssCss2Tests))]
    public void CssCss2(string test) => Run("css/CSS2", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssAlignTests))]
    public void CssAlign(string test) => Run("css/css-align", test, "css/css-align/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssBoxTests))]
    public void CssBox(string test) => Run("css/css-box", test, "css/css-box/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssColorAdjustTests))]
    public void CssColorAdjust(string test) => Run("css/css-color-adjust", test, "css/css-color-adjust/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssContainTests))]
    public void CssContain(string test) => Run("css/css-contain", test, "css/css-contain/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssContentTests))]
    public void CssContent(string test) => Run("css/css-content", test, "css/css-content/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFlexboxTests))]
    public void CssFlexbox(string test) => Run("css/css-flexbox", test, "css/css-flexbox/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssGapsTests))]
    public void CssGaps(string test) => Run("css/css-gaps", test, "css/css-gaps/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssGridTests))]
    public void CssGrid(string test) => Run("css/css-grid", test, "css/css-grid/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPaintApiTests))]
    public void CssPaintApi(string test) => Run("css/css-paint-api", test, "css/css-paint-api/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WorkletsTests))]
    public void Worklets(string test) => Run("worklets", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebAudioTests))]
    public void WebAudio(string test) => Run("webaudio", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebCodecsTests))]
    public void WebCodecs(string test) => Run("webcodecs", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssLayoutApiTests))]
    public void CssLayoutApi(string test) => Run("css/css-layout-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AnimationWorkletTests))]
    public void AnimationWorklet(string test) => Run("animation-worklet", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SpeculationRulesTests))]
    public void SpeculationRules(string test) => Run("speculation-rules", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssImagesTests))]
    public void CssImages(string test) => Run("css/css-images", test, "css/css-images/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssImageAnimationTests))]
    public void CssImageAnimation(string test) => Run("css/css-image-animation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssInlineTests))]
    public void CssInline(string test) => Run("css/css-inline", test, "css/css-inline/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssLinkParamsTests))]
    public void CssLinkParams(string test) => Run("css/css-link-params", test, "css/css-link-params/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssMaskingTests))]
    public void CssMasking(string test) => Run("css/css-masking", test, "css/css-masking/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssMulticolTests))]
    public void CssMulticol(string test) => Run("css/css-multicol", test, "css/css-multicol/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssOverflowTests))]
    public void CssOverflow(string test) => Run("css/css-overflow", test, "css/css-overflow/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssPositionTests))]
    public void CssPosition(string test) => Run("css/css-position", test, "css/css-position/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssShapesTests))]
    public void CssShapes(string test) => Run("css/css-shapes", test, "css/css-shapes/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssSizeAdjustTests))]
    public void CssSizeAdjust(string test) => Run("css/css-size-adjust", test, "css/css-size-adjust/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssSizingTests))]
    public void CssSizing(string test) => Run("css/css-sizing", test, "css/css-sizing/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTablesTests))]
    public void CssTables(string test) => Run("css/css-tables", test, "css/css-tables/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssTransformsTests))]
    public void CssTransforms(string test) => Run("css/css-transforms", test, "css/css-transforms/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFilterEffectsTests))]
    public void CssFilterEffects(string test) => Run("css/filter-effects", test, "css/filter-effects/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssMotionTests))]
    public void CssMotion(string test) => Run("css/motion", test, "css/motion/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssWillChangeTests))]
    public void CssWillChange(string test) => Run("css/css-will-change", test, "css/css-will-change/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssRhythmTests))]
    public void CssRhythm(string test) => Run("css/css-rhythm", test, "css/css-rhythm/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssFormsTests))]
    public void CssForms(string test) => Run("css/css-forms", test, "css/css-forms/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssOverscrollBehaviorTests))]
    public void CssOverscrollBehavior(string test) => Run("css/css-overscroll-behavior", test, "css/css-overscroll-behavior/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssForcedColorAdjustTests))]
    public void CssForcedColorAdjust(string test) => Run("css/css-forced-color-adjust", test, "css/css-forced-color-adjust/parsing");

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgGeometryTests))]
    public void SvgGeometry(string test) => Run("svg/geometry", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgPaintingTests))]
    public void SvgPainting(string test) => Run("svg/painting", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SvgTests))]
    public void Svg(string test) => Run("svg", test, SvgExcludedDirectories);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssParsingTests))]
    public void CssParsing(string test) => Run(CssParsingDirectory, test, CssParsingExcludedDirectories);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AiTests))]
    public void Ai(string test) => Run("ai", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AudioOutputTests))]
    public void AudioOutput(string test) => Run("audio-output", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AudioSessionTests))]
    public void AudioSession(string test) => Run("audio-session", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(AutoplayPolicyDetectionTests))]
    public void AutoplayPolicyDetection(string test) => Run("autoplay-policy-detection", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BackgroundFetchTests))]
    public void BackgroundFetch(string test) => Run("background-fetch", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BackgroundSyncTests))]
    public void BackgroundSync(string test) => Run("background-sync", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(BluetoothTests))]
    public void Bluetooth(string test) => Run("bluetooth", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CapturedMouseEventsTests))]
    public void CapturedMouseEvents(string test) => Run("captured-mouse-events", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ConnectionAllowlistTests))]
    public void ConnectionAllowlist(string test) => Run("connection-allowlist", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContactsTests))]
    public void Contacts(string test) => Run("contacts", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContentIndexTests))]
    public void ContentIndex(string test) => Run("content-index", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ContenteditableTests))]
    public void Contenteditable(string test) => Run("contenteditable", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CoreAamTests))]
    public void CoreAam(string test) => Run("core-aam", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CpuPerformanceTests))]
    public void CpuPerformance(string test) => Run("cpu-performance", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssExclusionsTests))]
    public void CssExclusions(string test) => Run("css/css-exclusions", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(CssNavigationTests))]
    public void CssNavigation(string test) => Run("css/css-navigation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DeviceBoundSessionCredentialsTests))]
    public void DeviceBoundSessionCredentials(string test) => Run("device-bound-session-credentials", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DirectSocketsTests))]
    public void DirectSockets(string test) => Run("direct-sockets", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(DpubAamTests))]
    public void DpubAam(string test) => Run("dpub-aam", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EcmaScriptTests))]
    public void EcmaScript(string test) => Run("ecmascript", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(EyeDropperTests))]
    public void EyeDropper(string test) => Run("eyedropper", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FencedFrameTests))]
    public void FencedFrame(string test) => Run("fenced-frame", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FileSystemAccessTests))]
    public void FileSystemAccess(string test) => Run("file-system-access", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(FontAccessTests))]
    public void FontAccess(string test) => Run("font-access", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GamepadTests))]
    public void Gamepad(string test) => Run("gamepad", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(GraphicsAriaTests))]
    public void GraphicsAria(string test) => Run("graphics-aria", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlMediaCaptureTests))]
    public void HtmlMediaCapture(string test) => Run("html-media-capture", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(HtmlCapabilityDelegationTests))]
    public void HtmlCapabilityDelegation(string test) => Run("html/capability-delegation", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InfrastructureTests))]
    public void Infrastructure(string test) => Run("infrastructure", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InputDeviceCapabilitiesTests))]
    public void InputDeviceCapabilities(string test) => Run("input-device-capabilities", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(InstalledAppTests))]
    public void InstalledApp(string test) => Run("installedapp", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ManagedTests))]
    public void Managed(string test) => Run("managed", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(NavTrackingMitigationsTests))]
    public void NavTrackingMitigations(string test) => Run("nav-tracking-mitigations", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(OldTestsTests))]
    public void OldTests(string test) => Run("old-tests", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PeriodicBackgroundSyncTests))]
    public void PeriodicBackgroundSync(string test) => Run("periodic-background-sync", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PermissionsRequestTests))]
    public void PermissionsRequest(string test) => Run("permissions-request", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PermissionsRevokeTests))]
    public void PermissionsRevoke(string test) => Run("permissions-revoke", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PresentationApiTests))]
    public void PresentationApi(string test) => Run("presentation-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PrivateClickMeasurementTests))]
    public void PrivateClickMeasurement(string test) => Run("private-click-measurement", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(PushApiTests))]
    public void PushApi(string test) => Run("push-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(RemotePlaybackTests))]
    public void RemotePlayback(string test) => Run("remote-playback", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(ScreenDetailsTests))]
    public void ScreenDetails(string test) => Run("screen-details", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SerialTests))]
    public void Serial(string test) => Run("serial", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SignedExchangeTests))]
    public void SignedExchange(string test) => Run("signed-exchange", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SpeechApiTests))]
    public void SpeechApi(string test) => Run("speech-api", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(SubAppsTests))]
    public void SubApps(string test) => Run("subapps", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(TrustTokensTests))]
    public void TrustTokens(string test) => Run("trust-tokens", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebBundleTests))]
    public void WebBundle(string test) => Run("web-bundle", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebInstallTests))]
    public void WebInstall(string test) => Run("web-install", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebMonetizationTests))]
    public void WebMonetization(string test) => Run("web-monetization", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebNfcTests))]
    public void WebNfc(string test) => Run("web-nfc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebOtpTests))]
    public void WebOtp(string test) => Run("web-otp", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebDriverTests))]
    public void WebDriver(string test) => Run("webdriver", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebHidTests))]
    public void WebHid(string test) => Run("webhid", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebMidiTests))]
    public void WebMidi(string test) => Run("webmidi", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebNNTests))]
    public void WebNN(string test) => Run("webnn", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcTests))]
    public void WebRtc(string test) => Run("webrtc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcEncodedTransformTests))]
    public void WebRtcEncodedTransform(string test) => Run("webrtc-encoded-transform", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcExtensionsTests))]
    public void WebRtcExtensions(string test) => Run("webrtc-extensions", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcIceTests))]
    public void WebRtcIce(string test) => Run("webrtc-ice", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcIdentityTests))]
    public void WebRtcIdentity(string test) => Run("webrtc-identity", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcPriorityTests))]
    public void WebRtcPriority(string test) => Run("webrtc-priority", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcStatsTests))]
    public void WebRtcStats(string test) => Run("webrtc-stats", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebRtcSvcTests))]
    public void WebRtcSvc(string test) => Run("webrtc-svc", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebTransportTests))]
    public void WebTransport(string test) => Run("webtransport", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebUsbTests))]
    public void WebUsb(string test) => Run("webusb", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WebXRTests))]
    public void WebXR(string test) => Run("webxr", test);

    [Theory(SkipTestWithoutData = true)]
    [MemberData(nameof(WindowManagementTests))]
    public void WindowManagement(string test) => Run("window-management", test);
}
