using System.Runtime.InteropServices;

namespace Meziantou.Framework.FileConversionTool;

/// <summary>
/// Handles Ctrl+C and the termination signal. The first signal cancels the conversion, which has a few seconds to stop: some steps,
/// such as the layout of a document, cannot be interrupted. After this delay, or at the second signal, the temporary files are
/// deleted and the process ends.
/// </summary>
internal sealed class TerminationHandler : IDisposable
{
    private static readonly TimeSpan GracePeriod = TimeSpan.FromSeconds(3);

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly List<PosixSignalRegistration> _registrations = [];
    private readonly Timer _timer;
    private int _signalCount;
    private int _exiting;

    public TerminationHandler()
    {
        _timer = new Timer(_ => Exit(), state: null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal));
        _registrations.Add(PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal));
    }

    /// <summary>Gets the token that is canceled at the first signal.</summary>
    public CancellationToken Token => _cancellationTokenSource.Token;

    public void Dispose()
    {
        foreach (var registration in _registrations)
        {
            registration.Dispose();
        }

        _timer.Dispose();
        _cancellationTokenSource.Dispose();
    }

    private void OnSignal(PosixSignalContext context)
    {
        // The process does not end by itself: the temporary files are deleted first
        context.Cancel = true;
        if (Interlocked.Increment(ref _signalCount) > 1)
        {
            Exit();
            return;
        }

        _timer.Change(GracePeriod, Timeout.InfiniteTimeSpan);
        _cancellationTokenSource.Cancel();
    }

    private void Exit()
    {
        if (Interlocked.Exchange(ref _exiting, 1) is not 0)
            return;

        TemporaryFiles.DeleteAllAndClose();
        Console.Error.WriteLine(Program.CanceledMessage);
        Environment.Exit(Program.CanceledExitCode);
    }
}
