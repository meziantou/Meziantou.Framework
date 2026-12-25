using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Meziantou.Framework.WebPlatform.DevTools.Network;
using Meziantou.Framework.WebPlatform.DevTools.Protocol;

namespace Meziantou.Framework.WebPlatform.DevTools.Targets;

// The Network and Fetch domains (the requests are reported and intercepted by the ContextLoader of the browser context)
internal sealed partial class PageSession
{
    private JsonObject? InvokeNetwork(string method, JsonElement parameters)
    {
        var context = Target.Context;
        switch (method)
        {
            case "Network.enable":
                NetworkEnabled = true;
                return null;

            case "Network.disable":
                NetworkEnabled = false;
                BlockedUrls = null;
                context.Loader.TrimBodies(Target);
                return null;

            case "Network.setExtraHTTPHeaders":
                ExtraHeaders = parameters.GetHeaderObject("headers");
                return null;

            case "Network.emulateNetworkConditions":
            case "Network.emulateNetworkConditionsByRule":
                IsOffline = parameters.GetBoolean("offline", defaultValue: false);
                Target.ApplyNetworkSettings();
                return null;

            case "Network.setUserAgentOverride":
                SetUserAgentOverride(parameters);
                return null;

            case "Network.getResponseBody":
                var body = context.Loader.GetResponseBody(Target, parameters.GetRequiredString("requestId")) ?? throw new ProtocolException("No resource with given identifier found");
                if (body.Content is { } content)
                    return new JsonObject { ["body"] = content, ["base64Encoded"] = false };

                return IsText(body.Bytes.Span)
                    ? new JsonObject { ["body"] = Encoding.UTF8.GetString(body.Bytes.Span), ["base64Encoded"] = false }
                    : new JsonObject { ["body"] = Convert.ToBase64String(body.Bytes.Span), ["base64Encoded"] = true };

            case "Network.getRequestPostData":
                var postData = context.Loader.GetRequestPostData(Target, parameters.GetRequiredString("requestId")) ?? throw new ProtocolException("No post data available for the request");
                return new JsonObject { ["postData"] = Encoding.UTF8.GetString(postData.Span) };

            case "Network.getCookies":
                var urls = parameters.GetArray("urls").Select(url => url.GetStringValue() ?? "").ToList();
                if (urls.Count == 0)
                {
                    urls = [.. Target.GetFrames().Select(frame => frame.Url)];
                }

                return new JsonObject { ["cookies"] = context.GetCookies(urls) };

            case "Network.getAllCookies":
                return new JsonObject { ["cookies"] = context.GetCookies(urls: null) };

            case "Network.setCookie":
                return new JsonObject { ["success"] = context.SetCookie(parameters) };

            case "Network.setCookies":
                context.SetCookies(parameters.TryGet("cookies", out var cookies) ? cookies : default);
                return null;

            case "Network.deleteCookies":
                context.DeleteCookies(parameters);
                return null;

            case "Network.clearBrowserCookies":
                context.Cookies.Clear();
                return null;

            case "Network.loadNetworkResource":
                throw new ProtocolException("Loading network resources is not supported");

            case "Network.setBlockedURLs":
                BlockedUrls = new UrlBlockList(parameters);
                return null;

            case "Network.setCacheDisabled":
            case "Network.setBypassServiceWorker":
            case "Network.clearBrowserCache":
            case "Network.setAcceptedEncodings":
            case "Network.clearAcceptedEncodingsOverride":
            case "Network.setAttachDebugStack":
            case "Network.enableReportingApi":
            case "Network.setCookieControls":
                return null;

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    /// <summary>Runs a command of the <c>Fetch</c> domain, on the thread of the connection.</summary>
    private void InvokeFetch(string method, JsonElement parameters)
    {
        if (IsDetached || _isDetaching)
            throw new ProtocolException("Session with given id not found.");

        switch (method)
        {
            case "Fetch.enable":
                // The requests paused by the previous patterns continue
                var previous = _fetch;
                _fetch = new FetchInterception(parameters);
                previous?.Dispose();
                break;

            case "Fetch.disable":
                previous = _fetch;
                _fetch = null;
                previous?.Dispose();
                break;

            case "Fetch.continueRequest":
            case "Fetch.fulfillRequest":
            case "Fetch.failRequest":
            case "Fetch.continueWithAuth":
            case "Fetch.continueResponse":
                (_fetch ?? throw new ProtocolException("Fetch domain is not enabled")).Resolve(method, parameters);
                break;

            default:
                throw ProtocolException.NotFound(method);
        }
    }

    private static bool IsText(ReadOnlySpan<byte> body)
    {
        try
        {
            _ = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetCharCount(body);
            return !body.Contains((byte)0);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}
