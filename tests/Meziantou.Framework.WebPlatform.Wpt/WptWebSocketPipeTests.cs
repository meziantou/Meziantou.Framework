using Meziantou.Framework.WebPlatform.Wpt.Runner;

namespace Meziantou.Framework.WebPlatform.Wpt;

/// <summary>The pipes of the emulated WebSocket server of the runner.</summary>
public sealed class WptWebSocketPipeTests
{
    private static readonly byte[] CloseFrame = [0x88, 0x00];

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CloseFrame_NotSent_DoesNotWait()
    {
        var pipe = new WptWebSocketPipe();
        await pipe.WriteAsync(new byte[] { 1, 2, 3 }, CancellationToken);
        Assert.True(pipe.WaitForCloseFrameReadAsync().IsCompleted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CloseFrame_WaitsUntilTheFrameIsProcessed(bool readsMore)
    {
        var pipe = new WptWebSocketPipe();
        await pipe.WriteAsync(new byte[] { 1, 2, 3 }, CancellationToken);
        await WriteCloseFrameAsync(pipe);
        var waiting = pipe.WaitForCloseFrameReadAsync();
        Assert.False(waiting.IsCompleted);

        // The bytes before the frame, with the first byte of the frame
        Assert.Equal(4, await pipe.ReadAsync(new byte[4], CancellationToken));
        Assert.False(waiting.IsCompleted);

        // The frame is read, but its task is not queued yet
        Assert.Equal(1, await pipe.ReadAsync(new byte[4], CancellationToken));
        Assert.False(waiting.IsCompleted);

        if (readsMore)
        {
            var reading = pipe.ReadAsync(new byte[4], CancellationToken);
            Assert.False(reading.IsCompleted);
        }
        else
        {
            pipe.OnCloseFrameProcessed();
        }

        await waiting.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken);
        Assert.True(pipe.WaitForCloseFrameReadAsync().IsCompleted);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("complete")]
    [InlineData("detach")]
    public async Task CloseFrame_DoesNotWaitForAReaderThatDoesNotRead(string state)
    {
        var pipe = new WptWebSocketPipe();
        await WriteCloseFrameAsync(pipe);
        var waiting = pipe.WaitForCloseFrameReadAsync();
        Assert.False(waiting.IsCompleted);
        switch (state)
        {
            case "pause":
                pipe.IsReaderPaused = true;
                break;
            case "complete":
                pipe.Complete();
                break;
            default:
                pipe.Detach();
                break;
        }

        await waiting.WaitAsync(TimeSpan.FromSeconds(30), CancellationToken);
        Assert.True(pipe.WaitForCloseFrameReadAsync().IsCompleted);
    }

    private static async Task WriteCloseFrameAsync(WptWebSocketPipe pipe)
    {
        await pipe.WriteAsync(CloseFrame, CancellationToken);
        pipe.MarkCloseFrameWritten();
    }
}
