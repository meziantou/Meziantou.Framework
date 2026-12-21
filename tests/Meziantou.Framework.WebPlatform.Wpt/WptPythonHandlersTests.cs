using System.Text;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Urls;
using Meziantou.Framework.WebPlatform.Wpt.Runner;

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>The emulated Python handlers of the runner.</summary>
public sealed class WptPythonHandlersTests
{
    /// <summary>
    /// The page sends messages to the queue of a worker (common/dispatcher/dispatcher.js) while the worker polls it: each one
    /// sends its requests from its own thread.
    /// </summary>
    [Fact]
    public async Task Dispatcher_MessagesSentWhileTheQueueIsPolled_AreReceived()
    {
        const int MessageCount = 5000;
        var stash = new WptStash();
        var url = "https://web-platform.test:8443/common/dispatcher/dispatcher.py?uuid=" + Guid.NewGuid();
        var sending = Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < MessageCount; i++)
                {
                    Assert.Equal("done", Send(stash, "POST", url, i.ToString(CultureInfo.InvariantCulture)));
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default);

        var messages = new List<string>();
        while (true)
        {
            // Read before the request: an empty queue is the end once all the messages are sent
            var isSent = sending.IsCompleted;
            var message = Send(stash, "GET", url);
            if (message != "not ready")
            {
                messages.Add(message);
            }
            else if (isSent)
            {
                break;
            }
        }

        await sending;
        Assert.Equal(Enumerable.Range(0, MessageCount).Select(i => i.ToString(CultureInfo.InvariantCulture)), messages);
    }

    /// <summary>The handlers that count their requests in the stash take the count, then put it back.</summary>
    [Fact]
    public async Task Counter_ConcurrentRequests_AreAllCounted()
    {
        const int ThreadCount = 4;
        const int RequestCount = 5000;
        var stash = new WptStash();
        var url = "https://web-platform.test:8443/speculation-rules/resources/counter.py?uuid=" + Guid.NewGuid();
        await Task.WhenAll(Enumerable.Range(0, ThreadCount).Select(_ => Task.Factory.StartNew(
            () =>
            {
                for (var i = 0; i < RequestCount; i++)
                {
                    Send(stash, "GET", url);
                }
            },
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default)));

        Assert.Equal((ThreadCount * RequestCount).ToString(CultureInfo.InvariantCulture), Send(stash, "GET", url + "&check"));
    }

    /// <summary>The script of the worker waits for the request that releases it.</summary>
    [Fact]
    public void ControllableWorkerScript_WaitsForItsRelease()
    {
        const string Url = "https://web-platform.test:8443/workers/support/dedicated-worker-in-shared-worker/controllable-script.py";
        var stash = new WptStash();
        Assert.Equal("pending", Send(stash, "GET", Url + "?action=poll_requested&reqKey=request"));

        var script = Url + "?reqKey=request&relKey=release&tag=my-tag";
        Assert.Equal(TimeSpan.FromMilliseconds(25), Handle(stash, "GET", script).RetryAfter);
        Assert.Equal("requested", Send(stash, "GET", Url + "?action=poll_requested&reqKey=request"));

        Assert.Equal("released", Send(stash, "GET", Url + "?action=release&relKey=release"));
        var response = Handle(stash, "GET", script);
        Assert.Null(response.RetryAfter);
        Assert.Contains("\"my-tag\"", Encoding.UTF8.GetString(response.Body), StringComparison.Ordinal);
    }

    private static string Send(WptStash stash, string method, string url, string? body = null) => Encoding.UTF8.GetString(Handle(stash, method, url, body).Body);

    private static WptHandlerResponse Handle(WptStash stash, string method, string url, string? body = null)
    {
        var request = new DocumentRequest(url) { Method = method, Body = body is null ? null : Encoding.UTF8.GetBytes(body) };
        var response = WptPythonHandlers.Handle(new WptHandlerRequest(new Url(url), request, []), stash);
        Assert.NotNull(response);
        return response;
    }
}
