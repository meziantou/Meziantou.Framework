namespace Meziantou.Framework.DependencyScanning.Tool;

/// <summary>Writes the messages of a command to its error writer, and counts the failures to compute the exit code.</summary>
internal sealed class CommandDiagnostics(TextWriter error)
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _reportedFailures = new(StringComparer.Ordinal);

    public int FailureCount { get; private set; }

    /// <summary>Reports something that could not be scanned, checked or updated.</summary>
    public void ReportFailure(string message)
    {
        // The files are scanned concurrently
        lock (_lock)
        {
            FailureCount++;
            error.WriteLine(message);
        }
    }

    /// <summary>Reports a failure that several dependencies share, such as a package source that cannot be used.</summary>
    public void ReportFailureOnce(string message)
    {
        lock (_lock)
        {
            if (_reportedFailures.Add(message))
            {
                ReportFailure(message);
            }
        }
    }

    public void ReportWarning(string message)
    {
        lock (_lock)
        {
            error.WriteLine(message);
        }
    }
}
