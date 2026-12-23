using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

/// <summary>
/// The commands of the domains that are not implemented, that the server accepts without effect: the automation libraries send
/// them when they set up a page. They enable events that are never sent, or configure tools that do not exist (the overlay of
/// the elements, the debugger, the profilers...). They are listed in the documentation of the server; any other command of
/// these domains is an error.
/// </summary>
internal static class IgnoredCommands
{
    private static readonly FrozenSet<string> Commands = FrozenSet.Create(StringComparer.Ordinal,
        "Accessibility.disable", "Accessibility.enable",
        "Animation.disable", "Animation.enable", "Animation.releaseAnimations", "Animation.setPaused", "Animation.setPlaybackRate",
        "Audits.disable", "Audits.enable",
        "Autofill.disable", "Autofill.enable", "Autofill.setAddresses",
        "BackgroundService.startObserving", "BackgroundService.stopObserving",
        "CSS.disable", "CSS.enable", "CSS.forcePseudoState", "CSS.setLocalFontsEnabled", "CSS.startRuleUsageTracking", "CSS.trackComputedStyleUpdates",
        "Cast.disable", "Cast.enable",
        "DOMDebugger.removeDOMBreakpoint", "DOMDebugger.removeEventListenerBreakpoint", "DOMDebugger.removeInstrumentationBreakpoint", "DOMDebugger.removeXHRBreakpoint",
        "DOMSnapshot.disable", "DOMSnapshot.enable",
        "DOMStorage.disable", "DOMStorage.enable",
        "Database.disable", "Database.enable",
        "Debugger.disable", "Debugger.removeBreakpoint", "Debugger.resume", "Debugger.setAsyncCallStackDepth", "Debugger.setBlackboxExecutionContexts", "Debugger.setBlackboxPatterns", "Debugger.setBlackboxedRanges", "Debugger.setBreakpointsActive", "Debugger.setPauseOnExceptions", "Debugger.setSkipAllPauses",
        "DeviceAccess.disable", "DeviceAccess.enable",
        "EventBreakpoints.disable",
        "FedCm.disable", "FedCm.enable", "FedCm.resetCooldown",
        "HeadlessExperimental.disable", "HeadlessExperimental.enable",
        "HeapProfiler.collectGarbage", "HeapProfiler.disable", "HeapProfiler.enable",
        "IndexedDB.disable", "IndexedDB.enable",
        "Inspector.disable", "Inspector.enable",
        "LayerTree.disable", "LayerTree.enable",
        "Log.clear", "Log.disable", "Log.enable", "Log.startViolationsReport", "Log.stopViolationsReport",
        "Media.disable", "Media.enable",
        "Memory.forciblyPurgeJavaScriptMemory", "Memory.prepareForLeakDetection", "Memory.setPressureNotificationsSuppressed", "Memory.simulatePressureNotification",
        "Overlay.disable", "Overlay.enable", "Overlay.hideHighlight", "Overlay.highlightFrame", "Overlay.highlightNode", "Overlay.highlightQuad", "Overlay.highlightRect", "Overlay.highlightSourceOrder", "Overlay.setInspectMode", "Overlay.setPausedInDebuggerMessage", "Overlay.setShowAdHighlights", "Overlay.setShowContainerQueryOverlays", "Overlay.setShowDebugBorders", "Overlay.setShowFPSCounter", "Overlay.setShowFlexOverlays", "Overlay.setShowGridOverlays", "Overlay.setShowHinge", "Overlay.setShowHitTestBorders", "Overlay.setShowIsolatedElements", "Overlay.setShowLayoutShiftRegions", "Overlay.setShowPaintRects", "Overlay.setShowScrollBottleneckRects", "Overlay.setShowScrollSnapOverlays", "Overlay.setShowViewportSizeOnResize", "Overlay.setShowWebVitals", "Overlay.setShowWindowControlsOverlay",
        "Preload.disable", "Preload.enable",
        "Profiler.disable", "Profiler.enable", "Profiler.setSamplingInterval",
        "Security.disable", "Security.enable", "Security.setIgnoreCertificateErrors", "Security.setOverrideCertificateErrors",
        "ServiceWorker.disable", "ServiceWorker.enable", "ServiceWorker.setForceUpdateOnPageLoad",
        "WebAuthn.disable", "WebAuthn.enable");

    /// <summary>Gets the names of the commands that have no effect and return no result.</summary>
    public static IReadOnlyCollection<string> Names => Commands;

    /// <summary>Returns the result of a command of a domain that is not implemented (an empty result), or throws when the command is not accepted.</summary>
    public static JsonObject? Invoke(string method) => method switch
    {
        "Debugger.enable" => new JsonObject { ["debuggerId"] = "0" },
        "Debugger.getScriptSource" => new JsonObject { ["scriptSource"] = "" },
        "Profiler.takePreciseCoverage" => new JsonObject { ["result"] = new JsonArray(), ["timestamp"] = PageTarget.Timestamp },
        "Profiler.stopPreciseCoverage" => null,
        "Profiler.startPreciseCoverage" => new JsonObject { ["timestamp"] = PageTarget.Timestamp },
        "CSS.stopRuleUsageTracking" => new JsonObject { ["ruleUsage"] = new JsonArray() },
        "CSS.getStyleSheetText" => new JsonObject { ["text"] = "" },
        "Accessibility.getFullAXTree" => new JsonObject { ["nodes"] = new JsonArray() },
        _ => Commands.Contains(method) ? null : throw ProtocolException.NotFound(method),
    };
}
