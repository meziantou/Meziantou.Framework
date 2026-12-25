using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

/// <summary>Describes the container in the message of a failure: its state, what it exited with, and what it printed before.</summary>
internal static class FailureMessage
{
    // Only the end of the logs is reported: it is where the failure is, and an image can write a lot.
    public const int MaxLogLines = 20;

    public static void AddLogLine(Queue<string> lines, LogEntry entry)
    {
        if (lines.Count == MaxLogLines)
            lines.Dequeue();

        lines.Enqueue(entry.Stream is LogStream.Stderr ? "[stderr] " + entry.Message : entry.Message);
    }

    public static void AppendState(StringBuilder message, ContainerInfo info)
    {
        message.Append(CultureInfo.InvariantCulture, $" The container is {info.State}");
        if (info.ExitCode is { } exitCode && info.State is not ContainerState.Running)
            message.Append(CultureInfo.InvariantCulture, $" with exit code {exitCode}");

        if (!string.IsNullOrWhiteSpace(info.Status))
            message.Append(CultureInfo.InvariantCulture, $" ({info.Status})");

        message.Append('.');
    }

    public static void AppendLogs(StringBuilder message, IReadOnlyCollection<string> lines)
    {
        if (lines.Count == 0)
        {
            message.Append(" The container did not write anything to its log streams.");
            return;
        }

        message.Append(CultureInfo.InvariantCulture, $" Last {lines.Count} log line(s):");
        foreach (var line in lines)
            message.Append(CultureInfo.InvariantCulture, $"{Environment.NewLine}  {line}");
    }
}
