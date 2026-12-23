using System.Runtime.InteropServices;

namespace Meziantou.Extensions.Logging;

/// <summary>A formatted message to write to the log file.</summary>
/// <param name="Text">The text of the entry, without the line terminator.</param>
/// <param name="Timestamp">The UTC time at which the message was logged, used to roll the log file.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct LogMessage(string Text, DateTimeOffset Timestamp);
