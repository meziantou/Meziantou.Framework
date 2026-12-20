using System.Diagnostics;

namespace Meziantou.Framework;

/// <summary>The state of a started process, which a <see cref="ProcessInstance"/> owns and releases once the process exits.</summary>
internal sealed class ProcessExecution
{
    public required IProcessHandle Process { get; init; }

    public required ProcessInputPump? InputPump { get; init; }

    public required ProcessOutputPump OutputPump { get; init; }

    public required CancellationTokenRegistration CancellationRegistration { get; init; }

    public required IDisposable? ProcessLimiter { get; init; }

    /// <summary>Gets the validation mode, read once when the execution starts.</summary>
    public required ProcessValidationMode ValidationMode { get; init; }

    public required Activity? Activity { get; init; }

    public required string ProcessFileName { get; init; }

    public required IReadOnlyList<string> Arguments { get; init; }

    public required ProcessLogVerbosity LogVerbosity { get; init; }

    public required CancellationToken CancellationToken { get; init; }
}
