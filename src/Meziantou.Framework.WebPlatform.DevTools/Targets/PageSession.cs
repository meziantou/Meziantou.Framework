using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Network;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;
using Meziantou.Framework.WebPlatform.DevTools.Runtime;
using Meziantou.Framework.WebPlatform.Infra;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

/// <summary>
/// A session attached to a page target: the domains it enabled, the objects it was given, its scripts and bindings, and the
/// interception of the requests. Its commands run on the thread of the browser context of the page, except the ones that
/// answer a script that blocks this thread (a dialog, a request of a synchronous <c>XMLHttpRequest</c>).
/// </summary>
#pragma warning disable CA1001 // The interception is disposed when the session is detached or disables the domain (it holds no resource: it continues the paused requests)
internal sealed partial class PageSession(CdpConnection connection, string id, PageTarget target) : CdpSession(connection, id)
{
    private volatile FetchInterception? _fetch;
    private volatile bool _isDetaching;
    private int _pendingPageDisables;
    private int _nextScriptId;

    public PageTarget Target { get; } = target;

    public bool PageEnabled { get; private set; }

    public bool RuntimeEnabled { get; private set; }

    public bool NetworkEnabled { get; private set; }

    public bool LifecycleEventsEnabled { get; private set; }

    public bool InterceptFileChooser { get; private set; }

    public bool IsOffline { get; private set; }

    /// <summary>Gets the URLs that the session blocks (<c>Network.setBlockedURLs</c>), or null.</summary>
    public UrlBlockList? BlockedUrls { get; private set; }

    public List<KeyValuePair<string, string>> ExtraHeaders { get; private set; } = [];

    public RemoteObjectRegistry Objects { get; } = new();

    public Dictionary<string, InitScript> InitScripts { get; } = new(StringComparer.Ordinal);

    public HashSet<string> Bindings { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the interception of the requests of the session (the <c>Fetch</c> domain), or null when it is disabled.</summary>
    public FetchInterception? Fetch => _fetch;

    /// <summary>
    /// Gets whether the client can answer the dialogs of the page: it receives their events, and it is not about to stop
    /// receiving them. Used on any thread.
    /// </summary>
    public bool CanAnswerDialogs => PageEnabled && !_isDetaching && !IsDetached && Volatile.Read(ref _pendingPageDisables) == 0;

    /// <summary>
    /// The session is about to be detached (on any thread): the scripts that block the thread of the context until the client of
    /// the session answers (a dialog, a paused synchronous request) continue, so that the thread can detach the session.
    /// </summary>
    public void BeginDetach()
    {
        _isDetaching = true;
        _fetch?.Dispose();
        Target.ReleaseUnansweredDialog();
    }

    public override Task<JsonObject?> InvokeAsync(string method, JsonElement parameters)
    {
        // A script that waits for the client blocks the thread of the context (a dialog, a synchronous request paused by the
        // interception): the commands that answer it, and all the ones of the Fetch domain, whose order matters, run on the
        // thread of the connection
        switch (method)
        {
            case "Page.handleJavaScriptDialog":
                Target.HandleDialog(parameters.GetBoolean("accept", defaultValue: false), parameters.GetString("promptText"));
                return Task.FromResult<JsonObject?>(null);

            case var _ when method.StartsWith("Fetch.", StringComparison.Ordinal):
                InvokeFetch(method, parameters);
                return Task.FromResult<JsonObject?>(null);
        }

        return Target.Context.Engine.InvokeAsync(() => InvokeOnEngineThreadAsync(method, parameters));
    }

    public override Task DispatchAsync(CdpMessage message)
    {
        if (message.Method is "Page.handleJavaScriptDialog" || message.Method.StartsWith("Fetch.", StringComparison.Ordinal))
            return base.DispatchAsync(message);

        // The commands after which the client does not answer the scripts anymore release the thread of the context, that they need
        var isPageDisable = message.Method is "Page.disable";
        if (isPageDisable)
        {
            Interlocked.Increment(ref _pendingPageDisables);
            Target.ReleaseUnansweredDialog();
        }
        else if (message.Method is "Page.close" && Target.IsDialogOpen)
        {
            Target.BeginClose();
        }
        else if (message.Method is "Target.detachFromTarget" && (message.Parameters.GetString("sessionId") ?? Id) == Id)
        {
            BeginDetach();
        }

        // The response is sent from the thread of the context, before the events of the next operations of the thread (e.g.
        // the response of Page.getFrameTree is sent before the lifecycle events of the page that runs next)
        return Target.Context.Engine.InvokeAsync(async () =>
        {
            // The work of the command on the thread of the context (its scripts, its layouts...) is part of its activity
            using var activityScope = WebPlatformTelemetry.EnterActivity(message.Telemetry.Activity);
            JsonObject? result;
            try
            {
                result = await InvokeOnEngineThreadAsync(message.Method, message.Parameters).ConfigureAwait(true);
            }
#pragma warning disable CA1031 // The errors of the commands are reported to the client
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Connection.Fail(message, ex);
                return;
            }
            finally
            {
                if (isPageDisable)
                {
                    Interlocked.Decrement(ref _pendingPageDisables);
                }
            }

            Connection.Complete(message, result);
        });
    }

    private async Task<JsonObject?> InvokeOnEngineThreadAsync(string method, JsonElement parameters)
    {
        if (IsDetached)
            throw new ProtocolException("Session with given id not found.");

        var dot = method.IndexOf('.', StringComparison.Ordinal);
        var domain = dot < 0 ? method : method[..dot];
        return domain switch
        {
            "Page" => await InvokePageAsync(method, parameters).ConfigureAwait(true),
            "Runtime" => await InvokeRuntimeAsync(method, parameters).ConfigureAwait(true),
            "DOM" => InvokeDom(method, parameters),
            "Input" => await InvokeInputAsync(method, parameters).ConfigureAwait(true),
            "Network" => InvokeNetwork(method, parameters),
            "Emulation" => InvokeEmulation(method, parameters),
            "IO" => Target.Context.Browser.Streams.Invoke(method, parameters),
            "Target" => InvokeTarget(method, parameters),
            "Performance" => InvokePerformance(method),
            "Storage" => InvokeStorage(method, parameters),
            _ => IgnoredCommands.Invoke(method),
        };
    }

    /// <summary>The cookies of the browser context (the browser session has the same commands).</summary>
    private JsonObject? InvokeStorage(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "Storage.getCookies":
                return new JsonObject { ["cookies"] = Target.Context.GetCookies(urls: null) };

            case "Storage.setCookies":
                Target.Context.SetCookies(parameters.TryGet("cookies", out var cookies) ? cookies : default);
                return null;

            case "Storage.clearCookies":
                Target.Context.Cookies.Clear();
                return null;

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    private JsonObject? InvokeTarget(string method, JsonElement parameters)
    {
        switch (method)
        {
            case "Target.setAutoAttach":
            case "Target.setDiscoverTargets":
            case "Target.activateTarget":
                // The frames and the workers of the page are not targets: there is nothing to attach
                return null;

            case "Target.getTargetInfo":
                return new JsonObject { ["targetInfo"] = Target.GetTargetInfo() };

            case "Target.detachFromTarget":
                if (parameters.GetString("sessionId") is { } sessionId && sessionId != Id)
                    throw new ProtocolException("No session with given id");

                Target.Browser.Detach(this);
                return null;

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    public string AddInitScript(string source, string? worldName)
    {
        var identifier = (++_nextScriptId).ToString(CultureInfo.InvariantCulture);
        InitScripts.Add(identifier, new InitScript(source, worldName));
        return identifier;
    }

    /// <summary>The session was detached: its interception releases the paused requests.</summary>
    public void OnDetached()
    {
        Objects.Clear();
        _fetch?.Dispose();
        _fetch = null;
        DisablePerformance();
        MarkDetached();
    }
}

/// <summary>A script evaluated in each new document (<c>Page.addScriptToEvaluateOnNewDocument</c>), in the main world or in an isolated world.</summary>
internal sealed record InitScript(string Source, string? WorldName);
