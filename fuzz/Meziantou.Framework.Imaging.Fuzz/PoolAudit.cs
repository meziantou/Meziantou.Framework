using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.Imaging.Internals;

namespace Meziantou.Framework.Imaging.Fuzz;

/// <summary>
/// Audits the lifetime of the pooled buffers while it is installed: every allocation scope created on the current flow
/// (<see cref="AllocationTracking"/>) uses a private <see cref="SlabPool"/> that records each rental, never reuses a returned
/// buffer, fills it with <see cref="Poison"/> and keeps it in quarantine. <see cref="AssertClean"/> then fails on a buffer that
/// was returned twice or never rented, a buffer written after its return (use after return), a buffer still rented, or a scope
/// that still holds live bytes once the caller disposed what it owns (leak, after a success as after a failure).
/// </summary>
internal sealed class PoolAudit : IDisposable
{
    /// <summary>The byte written into returned buffers.</summary>
    public const byte Poison = 0xDB;

    // Older buffers are checked and dropped beyond it, so that a large input does not keep every buffer alive
    private const long MaxQuarantinedBytes = 8L * 1024 * 1024;

    private readonly Lock _lock = new();
    private readonly HashSet<byte[]> _outstanding = new(ReferenceEqualityComparer.Instance);
    private readonly Queue<byte[]> _quarantine = new();
    private readonly List<string> _violations = [];
    private static readonly AsyncLocal<PoolAudit?> CurrentAudit = new();

    private readonly AllocationTracking _tracking;
    private readonly PoolAudit? _previous;
    private long _quarantinedBytes;

    public PoolAudit()
    {
        var pool = new SlabPool
        {
            RentObserver = OnRent,
            ReturnInterceptor = OnReturn,
        };
        _tracking = new AllocationTracking(pool);
        _previous = CurrentAudit.Value;
        CurrentAudit.Value = this;
    }

    /// <summary>Gets the audit installed on the current flow, if any.</summary>
    public static PoolAudit? Current => CurrentAudit.Value;

    /// <summary>Runs an operation under a new audit, and checks it once the operation returned or threw.</summary>
    public static void Run(string operation, Action action)
    {
        using var audit = new PoolAudit();
        try
        {
            action();
        }
        finally
        {
            audit.AssertClean(operation);
        }
    }

    /// <summary>Fails when a violation was recorded, when a returned buffer was written, or when a buffer or a scope is still live.</summary>
    /// <param name="operation">What ran under the audit: the context of the failure.</param>
    /// <param name="exception">The exception the operation threw, if any: part of the message.</param>
    public void AssertClean(string operation, Exception? exception = null)
    {
        string? problems;
        lock (_lock)
        {
            foreach (var buffer in _quarantine)
            {
                CheckPoison(buffer, _violations);
            }

            if (_outstanding.Count != 0)
            {
                _violations.Add($"{_outstanding.Count} pooled buffer(s) still rented after everything was disposed ({_outstanding.Sum(buffer => (long)buffer.Length)} bytes)");
            }

            if (_tracking.LiveBytes != 0)
            {
                _violations.Add($"allocation scopes still hold {_tracking.LiveBytes} live bytes: {_tracking.DescribeLiveScopes()}");
            }

            problems = _violations.Count == 0 ? null : string.Join("; ", _violations);
            _violations.Clear();
        }

        FuzzAssert.True(problems is null, $"The pooled buffers of {operation} ({(exception is null ? "succeeded" : $"threw {exception.GetType().Name}: {exception.Message}")}): {problems}");
    }

    public void Dispose()
    {
        CurrentAudit.Value = _previous;
        _tracking.Dispose();
    }

    private static void CheckPoison(byte[] buffer, List<string> problems)
    {
        var index = buffer.AsSpan().IndexOfAnyExcept(Poison);
        if (index >= 0)
        {
            problems.Add($"a buffer of {buffer.Length} bytes was written after it was returned to the pool (offset {index}, value 0x{buffer[index]:X2})");
        }
    }

    private void OnRent(byte[] buffer)
    {
        lock (_lock)
        {
            if (!_outstanding.Add(buffer))
            {
                _violations.Add($"a buffer of {buffer.Length} bytes was handed out while already rented");
            }
        }
    }

    private bool OnReturn(byte[] buffer)
    {
        lock (_lock)
        {
            if (!_outstanding.Remove(buffer))
            {
                _violations.Add($"a buffer of {buffer.Length} bytes was returned twice or was not rented from this pool");
                return true;
            }

            buffer.AsSpan().Fill(Poison);
            _quarantine.Enqueue(buffer);
            _quarantinedBytes += buffer.Length;
            while (_quarantinedBytes > MaxQuarantinedBytes && _quarantine.Count > 1)
            {
                var oldest = _quarantine.Dequeue();
                CheckPoison(oldest, _violations);
                _quarantinedBytes -= oldest.Length;
            }
        }

        // Never retained: a later rental can never alias a buffer the library might still use
        return true;
    }
}
