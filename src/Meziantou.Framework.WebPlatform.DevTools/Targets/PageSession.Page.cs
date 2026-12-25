using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.Dom;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

// The Page domain
internal sealed partial class PageSession
{
    private async Task<JsonObject?> InvokePageAsync(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "Page.enable":
                PageEnabled = true;
                return null;

            case "Page.disable":
                PageEnabled = false;
                return null;

            case "Page.getFrameTree":
                return new JsonObject { ["frameTree"] = GetFrameTree(Target.MainFrame) };

            case "Page.getResourceTree":
                return new JsonObject { ["frameTree"] = GetResourceTree(Target.MainFrame) };

            case "Page.setLifecycleEventsEnabled":
                LifecycleEventsEnabled = parameters.GetBoolean("enabled", defaultValue: false);
                if (LifecycleEventsEnabled)
                {
                    Target.SendLifecycleEvents(this);
                }

                return null;

            case "Page.addScriptToEvaluateOnNewDocument":
                return AddScriptToEvaluateOnNewDocument(parameters);

            case "Page.removeScriptToEvaluateOnNewDocument":
                InitScripts.Remove(parameters.GetRequiredString("identifier"));
                return null;

            case "Page.createIsolatedWorld":
                if (!Target.IsLive)
                    throw new ProtocolException("Cannot create an isolated world before the page runs");

                var worldFrame = Target.GetFrame(parameters.GetRequiredString("frameId"));
                if (worldFrame.Document is null)
                    throw new ProtocolException("Frame has no document");

                var world = Target.CreateIsolatedWorld(worldFrame, parameters.GetString("worldName") ?? "");
                return new JsonObject { ["executionContextId"] = world.Id };

            case "Page.navigate":
                return await NavigateAsync(parameters).ConfigureAwait(true);

            case "Page.reload":
                Target.EnsureLive();
                Target.MainFrame.SetClientNavigation(Target.BrowsingContext!.ReloadNavigable(userInvolvement: UserNavigationInvolvement.BrowserUI));
                return null;

            case "Page.stopLoading":
                Target.StopLoading();
                return null;

            case "Page.getNavigationHistory":
                Target.EnsureLive();
                return NavigationHistory.Get(Target.BrowsingContext!);

            case "Page.navigateToHistoryEntry":
                Target.EnsureLive();
                NavigationHistory.NavigateTo(Target.BrowsingContext!, parameters.GetRequiredInt32("entryId"));
                return null;

            case "Page.resetNavigationHistory":
                return null;

            case "Page.close":
                // A page that shows a dialog is closed without its beforeunload handlers, that would show another one
                _ = Target.CloseAsync(runBeforeUnload: !Target.IsClosing);
                return null;

            case "Page.getLayoutMetrics":
                Target.EnsureLive();
                return Screenshots.GetLayoutMetrics(Target);

            case "Page.captureScreenshot":
                Target.EnsureLive();
                return new JsonObject { ["data"] = Convert.ToBase64String(Screenshots.Capture(Target, parameters)) };

            case "Page.printToPDF":
                Target.EnsureLive();
                var pdf = Screenshots.PrintToPdf(Target, parameters);
                if (parameters.GetString("transferMode") == "ReturnAsStream")
                    return new JsonObject { ["data"] = "", ["stream"] = Target.Browser.Streams.Add(pdf) };

                return new JsonObject { ["data"] = Convert.ToBase64String(pdf) };

            case "Page.setInterceptFileChooserDialog":
                InterceptFileChooser = parameters.GetBoolean("enabled", defaultValue: false);
                return null;

            case "Page.setBypassCSP":
            case "Page.setFontFamilies":
            case "Page.setFontSizes":
            case "Page.bringToFront":
            case "Page.setDownloadBehavior":
            case "Page.setAdBlockingEnabled":
            case "Page.setWebLifecycleState":
            case "Page.setPrerenderingAllowed":
            case "Page.startScreencast":
            case "Page.stopScreencast":
            case "Page.screencastFrameAck":
            case "Page.setRPHRegistrationMode":
            case "Page.setSPCTransactionMode":
            case "Page.clearCompilationCache":
            case "Page.crash":
                return null;

            case "Page.setDocumentContent":
                Target.EnsureLive();
                var frame = Target.GetFrame(parameters.GetRequiredString("frameId"));
                var context = frame.MainWorld ?? throw new ProtocolException("Frame has no document");
                context.Call("(html) => { document.open(); document.write(html); document.close(); }", parameters.GetString("html") ?? "");
                return null;

            case "Page.getFrameOwner":
                throw ProtocolException.NotFound(method);

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    private static JsonObject GetFrameTree(FrameState frame)
    {
        var result = new JsonObject { ["frame"] = frame.ToPayload() };
        var children = frame.Target.GetFrames().Where(f => ReferenceEquals(f.ParentFrame, frame)).ToArray();
        if (children.Length > 0)
        {
            result["childFrames"] = new JsonArray([.. children.Select(child => (JsonNode)GetFrameTree(child))]);
        }

        return result;
    }

    private static JsonObject GetResourceTree(FrameState frame)
    {
        var result = new JsonObject { ["frame"] = frame.ToPayload(), ["resources"] = new JsonArray() };
        var children = frame.Target.GetFrames().Where(f => ReferenceEquals(f.ParentFrame, frame)).ToArray();
        if (children.Length > 0)
        {
            result["childFrames"] = new JsonArray([.. children.Select(child => (JsonNode)GetResourceTree(child))]);
        }

        return result;
    }

    private JsonObject AddScriptToEvaluateOnNewDocument(JsonElement parameters)
    {
        var source = parameters.GetString("source") ?? "";
        var worldName = parameters.GetString("worldName");
        var identifier = AddInitScript(source, worldName);

        // The isolated world of the script is created in the current documents, and the script runs in them when asked
        var runImmediately = parameters.GetBoolean("runImmediately", defaultValue: false);
        foreach (var frame in Target.GetFrames())
        {
            if (frame.Document is null)
                continue;

            var context = worldName is { Length: > 0 } ? Target.CreateIsolatedWorld(frame, worldName) : frame.MainWorld;
            if (runImmediately && context is not null)
            {
                PageTarget.RunScript(context, source);
            }
        }

        return new JsonObject { ["identifier"] = identifier };
    }

    private async Task<JsonObject> NavigateAsync(JsonElement parameters)
    {
        Target.EnsureLive();
        var frame = Target.GetFrame(parameters.GetString("frameId"));
        var url = parameters.GetRequiredString("url");
        var browsingContext = frame.BrowsingContext ?? throw new ProtocolException("No frame for given id found");
        var previousNavigationId = browsingContext.OngoingNavigationId;
        var previousNavigateEvent = GetOngoingNavigateEvent(browsingContext);
        var sameDocumentNavigationCount = frame.SameDocumentNavigationCount;
        int navigationId;
        try
        {
            navigationId = browsingContext.NavigateFromBrowserUI(url);
        }
        catch (ArgumentException ex)
        {
            throw new ProtocolException("Cannot navigate to invalid URL", ex);
        }

        frame.SetClientNavigation(navigationId, parameters.GetString("referrer") is { Length: > 0 } referrer ? referrer : null);
        var result = new JsonObject { ["frameId"] = frame.FrameId };
        if (url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase))
            return result;

        if (navigationId != 0)
        {
            var navigation = await WaitForDocumentAsync(frame, browsingContext, navigationId).ConfigureAwait(true);
            result["loaderId"] = navigation.LoaderId;
            if (navigation.ErrorText is not null)
            {
                result["errorText"] = navigation.ErrorText;
            }

            return result;
        }

        // No document is loaded: the URL is a fragment of the document, whose navigation is synchronous, or the navigation was
        // canceled. The updates of the history during a navigation that loads a document (e.g. history.replaceState() in a
        // beforeunload event handler) do not end it.
        if (frame.SameDocumentNavigationCount == sameDocumentNavigationCount && !await WaitForPrecommitHandlersAsync(frame, browsingContext, previousNavigateEvent).ConfigureAwait(true))
        {
            result["loaderId"] = CdpConnection.CreateId();
            result["errorText"] = "net::ERR_ABORTED";
            return result;
        }

        // The navigation of the client to a fragment of the document replaces the ongoing one, unlike the ones of the scripts. A
        // navigation that started since (e.g. in a popstate event handler) continues.
        if (previousNavigationId != 0 && browsingContext.OngoingNavigationId == previousNavigationId)
        {
            browsingContext.StopOngoingNavigation();
        }

        return result;
    }

    /// <summary>Waits for the document of a navigation of the client: the navigation ends with a document, or with an error.</summary>
    private async Task<NavigationResult> WaitForDocumentAsync(FrameState frame, BrowsingContext browsingContext, int navigationId)
    {
        var waiter = frame.AddNavigationWaiter(navigationId);
        var completion = waiter.Completion.Task;
        try
        {
            // A navigation that no document ended is not the ongoing one anymore when e.g. the user canceled it (the beforeunload
            // event), or another navigation replaced it before its request
            while (!completion.IsCompleted && browsingContext.OngoingNavigationId == navigationId)
            {
                await WaitForPageAsync(frame, completion).ConfigureAwait(true);
            }

            if (!completion.IsCompleted)
            {
                frame.Abort(waiter);
                Target.OnNavigationEndedWithoutDocument(frame);
            }

            return await completion.ConfigureAwait(true);
        }
        finally
        {
            frame.RemoveNavigationWaiter(waiter);
        }
    }

    /// <summary>
    /// Waits for the handlers that delay the commit of a navigation to a fragment (the <c>precommitHandler</c> of
    /// <c>NavigateEvent.intercept()</c>). Returns whether the navigation is committed.
    /// </summary>
    private async Task<bool> WaitForPrecommitHandlersAsync(FrameState frame, BrowsingContext browsingContext, NavigateEvent? previousNavigateEvent)
    {
        var navigateEvent = GetOngoingNavigateEvent(browsingContext);
        if (navigateEvent is null || ReferenceEquals(navigateEvent, previousNavigateEvent))
            return false;

        while (navigateEvent.InterceptionState == NavigateEventInterceptionState.Intercepted && ReferenceEquals(navigateEvent, GetOngoingNavigateEvent(browsingContext)))
        {
            await WaitForPageAsync(frame, Task.Delay(TimeSpan.FromMilliseconds(10))).ConfigureAwait(true);
        }

        return navigateEvent.InterceptionState is not (NavigateEventInterceptionState.None or NavigateEventInterceptionState.Intercepted);
    }

    private static NavigateEvent? GetOngoingNavigateEvent(BrowsingContext browsingContext) => browsingContext.Document.RelevantWindow?.NavigationIfCreated?.OngoingNavigateEvent;

    /// <summary>Waits for a task, or for a short time. It throws when the page or the connection closes.</summary>
    private async Task WaitForPageAsync(FrameState frame, Task task)
    {
        await Task.WhenAny(task, Task.Delay(TimeSpan.FromMilliseconds(50), Connection.Closed)).ConfigureAwait(true);
        if (!task.IsCompleted && (Connection.IsClosed || Target.IsClosed || frame.IsDetached))
            throw new ProtocolException("Target closed");
    }
}
