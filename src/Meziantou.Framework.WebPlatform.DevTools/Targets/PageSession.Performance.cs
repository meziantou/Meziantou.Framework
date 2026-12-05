using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

// The Performance domain (https://chromedevtools.github.io/devtools-protocol/tot/Performance/): the metrics of the page
internal sealed partial class PageSession
{
    /// <summary>The event loop whose metrics the session enabled (<c>Performance.enable</c>), or null when they are not enabled.</summary>
    private DomEventLoop? _performanceEventLoop;

    private bool _performanceEnabled;

    private JsonObject? InvokePerformance(string method)
    {
        switch (method)
        {
            case "Performance.enable":
                if (!_performanceEnabled)
                {
                    _performanceEnabled = true;
                    _performanceEventLoop = Target.BrowsingContext?.EventLoop;
                    _performanceEventLoop?.EnableMetrics();
                }

                return null;

            case "Performance.disable":
                DisablePerformance();
                return null;

            case "Performance.setTimeDomain":
                return null;

            case "Performance.getMetrics":
                return new JsonObject { ["metrics"] = GetMetrics() };

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    private void DisablePerformance()
    {
        _performanceEnabled = false;
        _performanceEventLoop?.DisableMetrics();
        _performanceEventLoop = null;
    }

    /// <summary>
    /// Returns the metrics of the page, with the names of Chromium: the counts of the frames, the documents and the nodes, and
    /// the time spent in the tasks, the scripts and the layouts since <c>Performance.enable</c> (in seconds). Like Chromium, it
    /// returns no metrics while the domain is not enabled.
    /// </summary>
    private JsonArray GetMetrics()
    {
        var metrics = new JsonArray();
        if (!_performanceEnabled)
            return metrics;

        var frames = 0;
        var documents = 0;
        var nodes = 0L;
        foreach (var frame in Target.GetFrames())
        {
            frames++;
            if (frame.Document is { } document)
            {
                documents++;
                nodes += document.ShadowIncludingInclusiveDescendants().LongCount();
            }
        }

        var eventLoopMetrics = _performanceEventLoop?.Metrics;
        Add("Timestamp", PageTarget.Timestamp);
        Add("Documents", documents);
        Add("Frames", frames);
        Add("Nodes", nodes);
        Add("LayoutCount", eventLoopMetrics?.LayoutCount ?? 0);
        Add("LayoutDuration", eventLoopMetrics?.LayoutDuration.TotalSeconds ?? 0);
        Add("ScriptDuration", eventLoopMetrics?.ScriptDuration.TotalSeconds ?? 0);
        Add("TaskDuration", eventLoopMetrics?.TaskDuration.TotalSeconds ?? 0);
        return metrics;

        void Add(string name, double value) => metrics.Add((JsonNode)new JsonObject { ["name"] = name, ["value"] = value });
    }
}
