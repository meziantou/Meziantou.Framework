namespace Meziantou.Framework.WebPlatform.Wpt.Runner;

/// <summary>
/// The handlers of the <c>device-bound-session-credentials</c> tests that do not need a session (the library does not support
/// the registration of the sessions), and the key-value store of the <c>fenced-frame</c> tests.
/// </summary>
internal static partial class WptPythonHandlers
{
    private static readonly Dictionary<string, Handler> DeviceBoundSessionHandlers = new(StringComparer.Ordinal)
    {
        ["/device-bound-session-credentials/setup_sharded_server_state.py"] = (request, response, _) =>
        {
            response.Add("Set-Cookie", $"test_id={Guid.NewGuid()};Domain={request.Url.Hostname}");
            TextResponse(response, "");
        },
        ["/device-bound-session-credentials/login.py"] = (_, response, _) =>
        {
            response.Set("Secure-Session-Registration", "(RS256);path=\"/device-bound-session-credentials/start_session.py\";challenge=\"login_challenge_value\"");
            TextResponse(response, "");
        },
        ["/device-bound-session-credentials/end_session_via_clear_site_data.py"] = (request, response, _) =>
        {
            response.Set("Clear-Site-Data", request.Body is [] ? "\"cookies\"" : System.Text.Encoding.UTF8.GetString(request.Body));
            TextResponse(response, "");
        },

        // Stores a value (value=), or returns and removes it
        ["/fenced-frame/resources/key-value-store.py"] = (request, response, stash) =>
        {
            var key = request.Get("key") ?? "";
            if (request.Get("value") is { } value)
            {
                stash.Put(key, value, request.Path);
                TextResponse(response, "");
                return;
            }

            TextResponse(response, stash.TakeValue(key, request.Path) as string ?? "<Not set>");
        },
    };
}
