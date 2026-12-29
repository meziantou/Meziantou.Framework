using System.Text;

namespace Meziantou.Framework.TemporaryContainers.Internals;

internal sealed class ContainerCli
{
    /// <summary>The maximum number of characters of a line of the output, which stays in memory until it ends: a program can write without ever ending a line.</summary>
    private const int MaximumLineLength = DockerStreamTextBuffer.DefaultMaximumLineLength;

    private readonly string _executable;

    public ContainerCli(ContainerRuntime runtime, string executable)
    {
        Runtime = runtime;
        _executable = executable;
    }

    public ContainerRuntime Runtime { get; }

    /// <param name="args">The arguments of the command.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <param name="allowNonZero">Whether a non-zero exit code is returned rather than thrown.</param>
    /// <param name="input">The standard input of the command.</param>
    /// <param name="onOutput">A callback that receives every line of the standard output and the standard error as it is written, on top of the buffering.</param>
    /// <param name="environmentVariables">The variables added to the environment of the command.</param>
    public async Task<CliResult> RunBufferedAsync(IReadOnlyList<string> args, CancellationToken cancellationToken, bool allowNonZero = false, InputSource? input = null, Action<string>? onOutput = null, IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        // The validation is not delegated to ProcessWrapper: it throws before the output is read, which leaves the
        // caller with an exit code and no indication of what the runtime actually complained about.
        var wrapper = ProcessWrapper.Create(_executable)
            .WithArguments(args)
            .WithValidation(ProcessValidationMode.None);

        if (environmentVariables is not null)
            wrapper = wrapper.WithEnvironmentVariables(environmentVariables);

        if (input is not null)
            wrapper = wrapper.WithInputStream(input);

        // Without a callback, the output can be a document that must stay whole
        if (onOutput is not null)
            wrapper = wrapper.WithMaxLineLength(MaximumLineLength).AddOutputStream(OutputTarget.ToTextDelegate(onOutput)).AddErrorStream(OutputTarget.ToTextDelegate(onOutput));

        var result = await wrapper.ExecuteBufferedAsync(cancellationToken).ConfigureAwait(false);

        var standardOutput = string.Join('\n', result.Output.StandardOutput.Select(o => o.Text));
        var standardError = string.Join('\n', result.Output.StandardError.Select(o => o.Text));
        var exitCode = result.ExitCode.Value;

        if (!allowNonZero && exitCode != 0)
            throw CreateFailure(args, exitCode, standardOutput, standardError);

        return new CliResult(exitCode, standardOutput, standardError);
    }

    public async Task RunToStreamAsync(IReadOnlyList<string> args, Stream standardOutput, CancellationToken cancellationToken)
    {
        // The target synchronizes its own writes and flushes the decoder when the process completes, and the process
        // wrapper awaits the output pumps before returning, so the text is complete once the call below returns.
        var standardError = new StringBuilder();
        var result = await ProcessWrapper.Create(_executable)
            .WithArguments(args)
            .WithValidation(ProcessValidationMode.None)
            .WithOutputStream(OutputTarget.ToStream(standardOutput))
            .WithErrorStream(OutputTarget.ToStringBuilder(standardError))
            .ExecuteAsync(cancellationToken)
            .ConfigureAwait(false);

        var exitCode = result.ExitCode.Value;
        if (exitCode != 0)
            throw CreateFailure(args, exitCode, standardOutput: "", standardError.ToString());
    }

    /// <summary>Runs a command whose outputs are copied byte for byte to the streams that are set, and captured as text otherwise. A non-zero exit code is not an error.</summary>
    public async Task<CliResult> RunToStreamsAsync(IReadOnlyList<string> args, Stream? standardOutput, Stream? standardError, InputSource? input, CancellationToken cancellationToken, IReadOnlyDictionary<string, string?>? environmentVariables = null)
    {
        var standardOutputText = new StringBuilder();
        var standardErrorText = new StringBuilder();
        var wrapper = ProcessWrapper.Create(_executable)
            .WithArguments(args)
            .WithValidation(ProcessValidationMode.None)
            .WithOutputStream(standardOutput is null ? OutputTarget.ToStringBuilder(standardOutputText) : OutputTarget.ToStream(standardOutput))
            .WithErrorStream(standardError is null ? OutputTarget.ToStringBuilder(standardErrorText) : OutputTarget.ToStream(standardError));

        if (environmentVariables is not null)
            wrapper = wrapper.WithEnvironmentVariables(environmentVariables);

        if (input is not null)
            wrapper = wrapper.WithInputStream(input);

        var result = await wrapper.ExecuteAsync(cancellationToken).ConfigureAwait(false);
        return new CliResult(result.ExitCode.Value, standardOutputText.ToString(), standardErrorText.ToString());
    }

    /// <summary>Runs a command and gives each line of its outputs as it is written. A line that is too long is given in several parts.</summary>
    public ProcessInstance ExecuteStreaming(IReadOnlyList<string> args, Action<string> onStandardOutput, Action<string> onStandardError, CancellationToken cancellationToken)
    {
        return ProcessWrapper.Create(_executable)
            .WithArguments(args)
            .WithValidation(ProcessValidationMode.None)
            .WithMaxLineLength(MaximumLineLength)
            .WithOutputStream(OutputTarget.ToTextDelegate(onStandardOutput))
            .WithErrorStream(OutputTarget.ToTextDelegate(onStandardError))
            .ExecuteAsync(cancellationToken);
    }

    /// <summary>Builds the exception that reports a command that failed.</summary>
    public ContainerRuntimeException CreateFailure(IReadOnlyList<string> args, CliResult result)
        => CreateFailure(args, result.ExitCode, result.StandardOutput, result.StandardError);

    private ContainerRuntimeException CreateFailure(IReadOnlyList<string> args, int exitCode, string standardOutput, string standardError)
    {
        var command = FormatCommand(_executable, args);

        var message = new StringBuilder();
        message.Append(CultureInfo.InvariantCulture, $"The '{Runtime}' container runtime command failed with exit code {exitCode}.");
        message.Append("\nCommand: ").Append(command);

        if (!string.IsNullOrWhiteSpace(standardError))
            message.Append("\nStandard error:\n").Append(standardError.TrimEnd());

        // The runtimes do not consistently use the standard error, so the standard output is the only clue left when it is empty.
        if (!string.IsNullOrWhiteSpace(standardOutput))
            message.Append("\nStandard output:\n").Append(standardOutput.TrimEnd());

        return new ContainerRuntimeException(message.ToString(), Runtime, command, exitCode, standardOutput, standardError);
    }

    internal static string FormatCommand(string executable, IReadOnlyList<string> args)
    {
        var result = new StringBuilder();
        result.Append(CommandLineBuilder.WindowsQuotedArgument(executable));

        var redactNextValue = false;
        foreach (var arg in args)
        {
            result.Append(' ').Append(CommandLineBuilder.WindowsQuotedArgument(redactNextValue ? Redact(arg) : arg));

            // Environment variables, volume driver options (a CIFS password, for instance) and build arguments (a
            // token to a package feed) are where the caller passes secrets to the runtime.
            redactNextValue = arg is "--env" or "-e" or "--opt" or "-o" or "--build-arg";
        }

        return result.ToString();

        static string Redact(string value)
        {
            var separator = value.IndexOf('=', StringComparison.Ordinal);
            return separator < 0 ? "***" : string.Concat(value.AsSpan(0, separator + 1), "***");
        }
    }
}
