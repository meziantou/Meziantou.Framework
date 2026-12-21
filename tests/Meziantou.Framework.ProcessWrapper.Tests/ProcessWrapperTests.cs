using System.Diagnostics;
using System.Runtime.Versioning;
using Meziantou.Framework.Diagnostics;
using Meziantou.Framework.Win32;
using Meziantou.Xunit;

namespace Meziantou.Framework.Tests;

public class ProcessWrapperTests
{
    [Fact]
    public async Task ReadmeExample_BasicUsage()
    {
        #region ProcessWrapper_BasicUsage
        // Execute and wait for exit (throws if exit code is non-zero by default)
        var result = await ProcessWrapper.Create("dotnet")
            .WithArguments("--version")
            .ExecuteAsync();

        Assert.True(result.ExitCode.IsSuccess);
        #endregion
    }

    [Fact]
    public async Task ReadmeExample_BufferedExecution()
    {
        #region ProcessWrapper_BufferedExecution
        // Capture all output
        var result = await ProcessWrapper.Create("dotnet")
            .WithArguments("--info")
            .ExecuteBufferedAsync();

        int exitCode = result.ExitCode;
        Assert.Equal(0, exitCode);

        // Access output after awaiting
        Assert.Contains(result.Output.StandardOutput, line => line.Text.StartsWith(".NET SDK", StringComparison.Ordinal));
        #endregion
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ReadmeExample_DefaultProcessFactory()
    {
        #region ProcessWrapper_DefaultProcessFactory
        var previousFactory = ProcessWrapper.DefaultProcessFactory;
        ProcessWrapper.DefaultProcessFactory = new FakeProcessFactory(startInfo =>
        {
            return FakeProcess.Create(
                exitCode: 0,
                outputText: "simulated output",
                errorText: "");
        });

        try
        {
            var result = await ProcessWrapper.Create("my-command")
                .WithArguments("--version")
                .ExecuteBufferedAsync();

            Assert.Equal("simulated output", result.Output.StandardOutput.Single().Text);
        }
        finally
        {
            ProcessWrapper.DefaultProcessFactory = previousFactory;
        }
        #endregion
    }

    [Fact]
    public async Task ReadmeExample_ProcessFactory()
    {
        #region ProcessWrapper_ProcessFactory
        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.Create(0, "instance output", "")))
            .ExecuteBufferedAsync();

        Assert.Equal("instance output", result.Output.StandardOutput.Single().Text);
        #endregion
    }

    // Registers process-wide interceptors, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ReadmeExample_Interceptors()
    {
        #region ProcessWrapper_Interceptors
        using var globalWrapperRegistration = ProcessWrapper.AddInterceptor(new SampleProcessWrapperInterceptor());
        using var globalStartInfoRegistration = ProcessWrapper.AddInterceptor(new SampleProcessStartInfoInterceptor());

        var result = await ProcessWrapper.Create("dotnet")
            .WithArguments("--version")
            .WithInterceptor(new SampleProcessWrapperInterceptor())
            .WithInterceptor(new SampleProcessStartInfoInterceptor())
            .ExecuteBufferedAsync();
        #endregion

        Assert.True(result.ExitCode.IsSuccess);
    }

    [Fact]
    public async Task Documentation_ExitCodes()
    {
        #region ProcessWrapper_ExitCodes
        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(FakeProcess.Create(exitCode: 3)))
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync();

        Assert.False(result.ExitCode.IsSuccess);
        Assert.True(result.ExitCode.IsAnyOf(2, 3));

        // ProcessExitCode converts implicitly to int
        int exitCode = result.ExitCode;
        Assert.Equal(3, exitCode);
        #endregion
    }

    [Fact]
    public async Task Documentation_ExecutionException()
    {
        #region ProcessWrapper_ExecutionException
        var command = ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(FakeProcess.Create(exitCode: 1)));

        var exception = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await command.ExecuteAsync());
        Assert.Equal(1, exception.ExitCode.Value);
        Assert.StartsWith("Process exited with code 1.", exception.Message);
        #endregion
    }

    [Fact]
    public async Task Documentation_AssertArguments()
    {
        #region ProcessWrapper_AssertArguments
        var startInfos = new List<ProcessStartInfo>();
        var factory = new FakeProcessFactory(startInfo =>
        {
            startInfos.Add(startInfo);
            return FakeProcess.Create(exitCode: 0);
        });

        await ProcessWrapper.Create("git")
            .WithArguments("commit", "--message", "Fix \"quoted\" text")
            .WithProcessFactory(factory)
            .ExecuteAsync();

        // Each argument reaches the process as is: no quoting or escaping is needed
        var startInfo = Assert.Single(startInfos);
        Assert.Equal(["commit", "--message", "Fix \"quoted\" text"], startInfo.ArgumentList);
        #endregion
    }

    [Fact]
    public async Task Documentation_PendingFakeProcess()
    {
        #region ProcessWrapper_PendingFakeProcess
        // A pending fake process runs until Complete is called
        var fakeProcess = FakeProcess.CreatePending(exitCode: 0, outputText: "processed", errorText: "");

        var instance = ProcessWrapper.Create("my-command")
            .WithInputStream(InputSource.FromText("input data"))
            .WithProcessFactory(new FakeProcessFactory(fakeProcess))
            .ExecuteBufferedAsync();

        // The code under test can observe the running process here, then the test lets it exit
        fakeProcess.Complete();
        var result = await instance;

        Assert.Equal("processed", result.Output.StandardOutput.Single().Text);
        Assert.Equal("input data", fakeProcess.ReadInputAsText());
        #endregion
    }

    [Fact]
    public async Task Documentation_Telemetry()
    {
        #region ProcessWrapper_Telemetry
        // Collect the activities of the current test only (ScopedActivityListener is in Meziantou.Framework)
        using var listener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.ProcessWrapper"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        await ProcessWrapper.Create("dotnet")
            .WithArguments("--version")
            .ExecuteAsync();

        var activity = Assert.Single(listener.Activities);
        Assert.Equal("process.execute", activity.OperationName);
        Assert.Equal(0, activity.GetTagItem("process.exit.code"));
        Assert.IsType<string>(activity.GetTagItem("process.executable.path"));
        #endregion
    }

    [Fact]
    public void Documentation_ToString()
    {
        #region ProcessWrapper_ToString
        var command = ProcessWrapper.Create("dotnet")
            .WithArguments("build", "My Project.csproj");

        // The command line, with the arguments quoted when needed
        Assert.Equal(@"dotnet build ""My Project.csproj""", command.ToString());
        #endregion
    }

    [Fact]
    public void ProcessExitCode_IsSuccess_TrueForZero()
    {
        var exitCode = new ProcessExitCode(0);

        Assert.True(exitCode.IsSuccess);
    }

    [Fact]
    public void ProcessExitCode_IsSuccess_FalseForNonZero()
    {
        var exitCode = new ProcessExitCode(42);

        Assert.False(exitCode.IsSuccess);
    }

    [Fact]
    public void ProcessExitCode_EqualityMembers()
    {
        var exitCodeA = new ProcessExitCode(42);
        var exitCodeB = new ProcessExitCode(42);
        var exitCodeC = new ProcessExitCode(1);

#pragma warning disable MFAS0033, MFAS0034 // Preserve the Equals overload validation
        Assert.True(exitCodeA.Equals(exitCodeB));
        Assert.True(exitCodeA.Equals((object)exitCodeB));
        Assert.False(exitCodeA.Equals(exitCodeC));
#pragma warning restore MFAS0033, MFAS0034
        Assert.True(exitCodeA == exitCodeB);
        Assert.True(exitCodeA != exitCodeC);
        Assert.Equal(exitCodeA.GetHashCode(), exitCodeB.GetHashCode());
        Assert.Equal("42", exitCodeA.ToString());
    }

    [Fact]
    public void ProcessExitCode_ImplicitlyConvertsToInt()
    {
        var exitCode = new ProcessExitCode(42);

        int numericExitCode = exitCode;
        Assert.Equal(42, numericExitCode);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_CapturesOutput()
    {
        var result = CreateEchoCommand("test")
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Equal(0, processResult.ExitCode);
        Assert.True(processResult.ExitCode.IsSuccess);
        Assert.Single(processResult.Output.StandardOutput);
        Assert.Equal("test", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_SupportsConfigureAwait()
    {
        var processResult = await CreateEchoCommand("test")
            .ExecuteBufferedAsync()
            .ConfigureAwait(false);

        Assert.Equal(0, processResult.ExitCode);
        Assert.Single(processResult.Output.StandardOutput);
        Assert.Equal("test", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_SupportsConfigureAwaitOptions()
    {
        var processResult = await CreateEchoCommand("test")
            .ExecuteBufferedAsync()
            .ConfigureAwait(ConfigureAwaitOptions.None);

        Assert.Equal(0, processResult.ExitCode);
        Assert.Single(processResult.Output.StandardOutput);
        Assert.Equal("test", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_CapturesStdErr()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo error>&2");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo error >&2");
        }

        var result = command
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Single(processResult.Output.StandardError);
        Assert.Equal("error", processResult.Output.StandardError.First().Text.Trim());
    }

    [Fact]
    public async Task ExecuteBufferedAsync_ReturnsProcessId()
    {
        var result = CreateEchoCommand("test")
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.True(processResult.ProcessId > 0);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_ReturnsTiming()
    {
        var result = CreateEchoCommand("test")
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.True(processResult.StartDate <= processResult.ExitDate);
    }

    // Listens to the ProcessWrapper ActivitySource, which reports the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteAsync_EmitsActivity_WithProcessPathAndExitCode()
    {
        using var listener = CreateProcessWrapperActivityListener();

        var processResult = await CreateEchoCommand("test")
            .ExecuteAsync();

        var activity = Assert.Single(listener.Activities);

        Assert.Equal(0, processResult.ExitCode);
        Assert.Equal("process.execute", activity.OperationName);
        Assert.Equal(0, activity.GetTagItem("process.exit.code"));
        var processPath = Assert.IsType<string>(activity.GetTagItem("process.executable.path"));
        Assert.False(string.IsNullOrWhiteSpace(processPath));
    }

    // Listens to the ProcessWrapper ActivitySource, which reports the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteAsync_DoesNotChangeTheAmbientActivityOfTheCaller()
    {
        using var listener = CreateProcessWrapperActivityListener();

        using var ambientSource = new ActivitySource("Meziantou.Framework.ProcessWrapper.Tests.Ambient");
        using var ambientListener = new ScopedActivityListener(new ScopedActivityListenerOptions
        {
            ShouldListenTo = source => source == ambientSource,
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

        using var ambientActivity = ambientSource.StartActivity("ambient");
        Assert.NotNull(ambientActivity);

        await CreateEchoCommand("test").ExecuteAsync();

        // The process activity is emitted, but it must not replace the caller's ambient activity.
        var processActivity = Assert.Single(listener.Activities);
        Assert.Equal("process.execute", processActivity.OperationName);
        Assert.Same(ambientActivity, Activity.Current);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_Action()
    {
        var lines = new List<string>();

        var process = CreateEchoCommand("test")
            .WithOutputStream(OutputTarget.ToTextDelegate(line => { lock (lines) { lines.Add(line); } }))
            .ExecuteAsync();

        await process;

        Assert.Single(lines);
        Assert.Equal("test", lines[0]);
    }

    [Fact]
    public async Task ExecuteAsync_SupportsConfigureAwait()
    {
        var processResult = await CreateEchoCommand("test")
            .ExecuteAsync()
            .ConfigureAwait(false);

        Assert.Equal(0, processResult.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_SupportsConfigureAwaitOptions()
    {
        var processResult = await CreateEchoCommand("test")
            .ExecuteAsync()
            .ConfigureAwait(ConfigureAwaitOptions.None);

        Assert.Equal(0, processResult.ExitCode);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_StringBuilder()
    {
        var sb = new StringBuilder();

        var process = CreateEchoCommand("test")
            .WithOutputStream(sb)
            .ExecuteAsync();

        await process;

        Assert.Contains("test", sb.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_TextWriter()
    {
        using var writer = new StringWriter();

        var process = CreateEchoCommand("test")
            .WithOutputStream(OutputTarget.ToTextWriter(writer))
            .ExecuteAsync();

        await process;

        Assert.Contains("test", writer.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_StringBuilder_PreservesOutputWithoutTrailingNewline()
    {
        var sb = new StringBuilder();

        var process = CreateNoNewlineOutputCommand("test")
            .WithOutputStream(sb)
            .ExecuteAsync();

        await process;

        Assert.Equal("test", sb.ToString());
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WhenMultiByteCharacterIsSplitAcrossReads_DecodesTheWholeCharacter()
    {
        // Each byte of "\u00e9" is delivered by a separate read, so the first read holds nothing but the
        // start of the character. Those bytes must stay buffered in the decoder instead of being dropped.
        var bytes = Encoding.UTF8.GetBytes("\u00e9\n");
        using var outputStream = CreateSingleByteReadStream(bytes);
        using var fakeProcess = FakeProcess.Create(0, outputStream, Stream.Null);

        var processResult = await ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(fakeProcess))
            .ExecuteBufferedAsync();

        Assert.Equal("\u00e9", processResult.Output.StandardOutput.Single().Text);
    }

    [Theory]
    [InlineData("line", "line")]
    [InlineData("line\n", "line")]
    [InlineData("line\r", "line")]
    [InlineData("line\r\n", "line")]
    [InlineData("line\r\r", "line", "")]
    [InlineData("line\n\r", "line", "")]
    [InlineData("\r", "")]
    [InlineData("a\rb", "a", "b")]
    [InlineData("a\r\rb\r", "a", "", "b")]
    [InlineData("")]
    public async Task LineBasedOutputTargets_SplitLines(string output, params string[] expected)
    {
        var lines = new List<string>();
        using var writer = new StringWriter { NewLine = "|" };
        using var outputStream = CreateSingleByteReadStream(Encoding.UTF8.GetBytes(output));
        using var fakeProcess = FakeProcess.Create(0, outputStream, Stream.Null);

        var processResult = await ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(fakeProcess))
            .WithOutputStream(OutputTarget.ToTextDelegate(lines.Add), writer)
            .ExecuteBufferedAsync();

        Assert.Equal(expected, lines);
        Assert.Equal(string.Concat(expected.Select(line => line + "|")), writer.ToString());
        Assert.Equal(expected, processResult.Output.StandardOutput.Select(line => line.Text));
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_StringBuilder_WhenMultiByteCharacterIsSplitAcrossReads_DecodesTheWholeCharacter()
    {
        var bytes = Encoding.UTF8.GetBytes("\u00e9");
        using var outputStream = CreateSingleByteReadStream(bytes);
        using var fakeProcess = FakeProcess.Create(0, outputStream, Stream.Null);
        var stringBuilder = new StringBuilder();

        await ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(fakeProcess))
            .WithOutputStream(stringBuilder)
            .ExecuteAsync();

        Assert.Equal("\u00e9", stringBuilder.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputEncoding_UsesConfiguredEncoding()
    {
        var sb = new StringBuilder();

        var process = CreateSingleByteOutputCommand(0xE9)
            .WithOutputEncoding(Encoding.Latin1)
            .WithOutputStream(sb)
            .ExecuteAsync();

        await process;

        Assert.Equal("é", sb.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_ProcessOutputCollection()
    {
        var output = new ProcessOutputCollection();

        var process = CreateEchoCommand("test")
            .WithOutputStream(output)
            .ExecuteAsync();

        await process;

        var line = Assert.Single(output.StandardOutput);
        Assert.Equal("test", line.Text);
        Assert.Equal(DateTimeKind.Utc, line.TimestampUtc.Kind);
        Assert.NotEqual(default, line.TimestampUtc);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_Stream()
    {
        using var output = new MemoryStream();
        var process = CreateEchoCommand("test")
            .WithOutputStream(output)
            .ExecuteAsync();

        await process;

        var capturedText = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("test", capturedText);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_ToBytesDelegate()
    {
        var byteChunks = new List<byte[]>();
        var process = CreateEchoCommand("test")
            .WithOutputStream(OutputTarget.ToBytesDelegate(chunk =>
            {
                lock (byteChunks)
                {
                    byteChunks.Add(chunk);
                }
            }))
            .ExecuteAsync();

        await process;

        byte[] allBytes;
        lock (byteChunks)
        {
            allBytes = byteChunks.SelectMany(static chunk => chunk).ToArray();
        }

        Assert.NotEmpty(allBytes);
        var capturedText = Encoding.UTF8.GetString(allBytes);
        Assert.Contains("test", capturedText);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_Stream_AndTextHandler()
    {
        using var output = new MemoryStream();
        var lines = new List<string>();

        var process = CreateEchoCommand("test")
            .WithOutputStream(output)
            .AddOutputStream(OutputTarget.ToTextDelegate(line => { lock (lines) { lines.Add(line); } }))
            .ExecuteAsync();

        await process;

        Assert.Single(lines);
        Assert.Equal("test", lines[0]);

        var capturedText = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("test", capturedText);
    }

    [Fact]
    public async Task WithOutputStream_Stream_ReplacesTextHandlers()
    {
        using var output = new MemoryStream();
        var lines = new List<string>();

        var process = CreateEchoCommand("test")
            .AddOutputStream(OutputTarget.ToTextDelegate(line => { lock (lines) { lines.Add(line); } }))
            .WithOutputStream(output)
            .ExecuteAsync();

        await process;

        Assert.Empty(lines);

        var capturedText = Encoding.UTF8.GetString(output.ToArray());
        Assert.Contains("test", capturedText);
    }

    [Fact]
    public async Task ExecuteAsync_AddOutputStream_AccumulatesHandlers()
    {
        var list1 = new List<string>();
        var list2 = new List<string>();

        var process = CreateEchoCommand("test")
            .AddOutputStream(
                OutputTarget.ToTextDelegate(line => { lock (list1) { list1.Add(line); } }),
                OutputTarget.ToTextDelegate(line => { lock (list2) { list2.Add(line); } }))
            .ExecuteAsync();

        await process;

        Assert.Single(list1);
        Assert.Single(list2);
        Assert.Equal("test", list1[0]);
        Assert.Equal("test", list2[0]);
    }

    [Fact]
    public async Task WithOutputStream_ReplacesAllHandlers()
    {
        var list1 = new List<string>();
        var list2 = new List<string>();

        var process = CreateEchoCommand("test")
            .AddOutputStream(OutputTarget.ToTextDelegate(line => { lock (list1) { list1.Add(line); } }))
            .WithOutputStream(OutputTarget.ToTextDelegate(line => { lock (list2) { list2.Add(line); } }))
            .ExecuteAsync();

        await process;

        Assert.Empty(list1);
        Assert.Single(list2);
    }

    [Fact]
    public async Task ExecuteAsync_WithOutputStream_MultipleHandlers_ReplacesWithAllProvidedHandlers()
    {
        var list1 = new List<string>();
        var list2 = new List<string>();
        var list3 = new List<string>();

        var process = CreateEchoCommand("test")
            .AddOutputStream(OutputTarget.ToTextDelegate(line => { lock (list1) { list1.Add(line); } }))
            .WithOutputStream(
                OutputTarget.ToTextDelegate(line => { lock (list2) { list2.Add(line); } }),
                OutputTarget.ToTextDelegate(line => { lock (list3) { list3.Add(line); } }))
            .ExecuteAsync();

        await process;

        Assert.Empty(list1);
        Assert.Single(list2);
        Assert.Single(list3);
    }

    [Fact]
    public async Task WithArguments_ReplacesArguments()
    {
        var result = CreateEchoCommand("first")
            .WithArguments(GetEchoArguments("second"))
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Equal("second", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public void ToString_WithoutArguments_ReturnsCommand()
    {
        var command = ProcessWrapper.Create("dotnet");

        Assert.Equal("dotnet", command.ToString());
    }

    [Fact]
    public void ToString_QuotesFileNameAndArguments()
    {
        var command = ProcessWrapper.Create("my tool")
            .WithArguments("arg", "with spaces", @"C:\path with spaces\", "with\"quote", "");

        Assert.Equal("\"my tool\" arg \"with spaces\" \"C:\\path with spaces\\\\\" \"with\\\"quote\" \"\"", command.ToString());
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ProcessResult_ToString_ReturnsCommandAndExitCode()
    {
        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        var createdProcesses = new List<CreatedProcessInfo>();
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            createdProcesses.Add(new CreatedProcessInfo(startInfo.FileName, startInfo.WorkingDirectory, [.. startInfo.ArgumentList]));
            return fakeProcess;
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var processResult = await CreateEchoCommand("ignored")
                .ExecuteAsync();

            Assert.Single(createdProcesses);
            var expectedCommandLine = ProcessWrapper.Create(createdProcesses[0].FileName).ToString();
            Assert.Equal($"{expectedCommandLine} (ExitCode: {processResult.ExitCode})", processResult.ToString());
            Assert.DoesNotContain("ignored", processResult.ToString());
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ProcessResult_ToString_WithIncludeArguments_IncludesArguments()
    {
        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        var fakeFactory = new FakeProcessFactory(fakeProcess);

        var processResult = await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            return await CreateEchoCommand("argument-marker")
                .WithLogVerbosity(ProcessLogVerbosity.IncludeProcessPath | ProcessLogVerbosity.IncludeArguments)
                .ExecuteAsync();
        });

        Assert.Contains("argument-marker", processResult.ToString());
    }

    [Fact]
    public async Task WithWorkingDirectory_SetsWorkingDirectory()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "cd");
        }
        else
        {
            command = ProcessWrapper.Create("pwd");
        }

        var tempDir = NormalizeWorkingDirectoryPath(Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar));

        var result = command
            .WithWorkingDirectory(tempDir)
            .ExecuteBufferedAsync();

        var processResult = await result;

        var outputDir = NormalizeWorkingDirectoryPath(processResult.Output.StandardOutput.First().Text.TrimEnd(Path.DirectorySeparatorChar));
        Assert.Equal(tempDir, outputDir, ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task WithWorkingDirectory_FindsExecutableInWorkingDirectory()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var temporaryDirectoryPath = temporaryDirectory.FullPath.Value;

        string executableName;
        if (OperatingSystem.IsWindows())
        {
            executableName = "run";
            temporaryDirectory.CreateTextFile(executableName + ".bat", "@echo off\r\necho test-from-working-directory\r\n");
        }
        else
        {
            executableName = "run.sh";
            var scriptPath = temporaryDirectory.CreateTextFile(executableName, "#!/bin/sh\necho test-from-working-directory\n");
            File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var processResult = await ExecuteRetryingOnTextFileBusyAsync(async () => await ProcessWrapper.Create(executableName)
            .WithWorkingDirectory(temporaryDirectoryPath)
            .WithSearchWorkingDirectory()
            .ExecuteBufferedAsync());

        Assert.Equal("test-from-working-directory", processResult.Output.StandardOutput.First().Text.Trim());
    }

    [Fact]
    public async Task WithWorkingDirectory_DoesNotFindExecutableInWorkingDirectoryByDefault()
    {
        // Without the opt-in, an executable sitting in the working directory must not be picked up: it would
        // otherwise shadow the command that PATH resolves for the same bare name.
        using var temporaryDirectory = TemporaryDirectory.Create();
        var temporaryDirectoryPath = temporaryDirectory.FullPath.Value;

        string executableName;
        if (OperatingSystem.IsWindows())
        {
            executableName = $"run{Guid.NewGuid():N}";
            temporaryDirectory.CreateTextFile(executableName + ".bat", "@echo off\r\necho test-from-working-directory\r\n");
        }
        else
        {
            executableName = $"run{Guid.NewGuid():N}.sh";
            var scriptPath = temporaryDirectory.CreateTextFile(executableName, "#!/bin/sh\necho test-from-working-directory\n");
            File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(async () =>
        {
            _ = await ProcessWrapper.Create(executableName)
                .WithWorkingDirectory(temporaryDirectoryPath)
                .ExecuteBufferedAsync();
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithCredentials_PropagatesToProcessStartInfo()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return fakeProcess;
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await CreateEchoCommand("ignored")
                .WithCredentials("test-user", "test-password", "test-domain")
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.Equal("test-user", capturedStartInfo.UserName);
        Assert.Equal("test-domain", capturedStartInfo.Domain);
        Assert.Equal("test-password", capturedStartInfo.PasswordInClearText);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithCredentialsAndNetworkOnly_PropagatesToProcessStartInfo()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return fakeProcess;
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await CreateEchoCommand("ignored")
                .WithCredentials("test-user", "test-password")
                .WithUseCredentialsForNetworkingOnly()
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.True(capturedStartInfo.UseCredentialsForNetworkingOnly);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithSecureStringCredentials_PropagatesToProcessStartInfo()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return fakeProcess;
        });

        using var password = new System.Security.SecureString();
        foreach (var c in "test-password")
        {
            password.AppendChar(c);
        }

        password.MakeReadOnly();

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await CreateEchoCommand("ignored")
                .WithCredentials("test-user", password, "test-domain")
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.Equal("test-user", capturedStartInfo.UserName);
        Assert.Equal("test-domain", capturedStartInfo.Domain);
        Assert.NotNull(capturedStartInfo.Password);
        Assert.Null(capturedStartInfo.PasswordInClearText);
    }

    [Fact]
    public async Task WithEnvironmentVariables_Callback_SetsVariable()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo %TEST_VAR_42%");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo $TEST_VAR_42");
        }

        var result = command
            .WithEnvironmentVariables(env => env.Set("TEST_VAR_42", "hello"))
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Equal("hello", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task WithEnvironmentVariables_Dictionary_SetsVariable()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo %TEST_VAR_43%");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo $TEST_VAR_43");
        }

        var result = command
            .WithEnvironmentVariables(new Dictionary<string, string?>(StringComparer.Ordinal) { ["TEST_VAR_43"] = "world" })
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Equal("world", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task WithEnvironmentVariables_LastValueWins()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo %TEST_VAR_44%");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo $TEST_VAR_44");
        }

        var result = command
            .WithEnvironmentVariables(env => env.Set("TEST_VAR_44", "first"))
            .WithEnvironmentVariables(new Dictionary<string, string?>(StringComparer.Ordinal) { ["TEST_VAR_44"] = "second" })
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Equal("second", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task Validation_FailIfNonZeroExitCode_Throws()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "exit 1");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "exit 1");
        }

        var process = command.ExecuteAsync();

        var ex = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
        Assert.Equal(1, ex.ExitCode);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task Validation_FailIfNonZeroExitCode_DefaultLogVerbosity_IncludesProcessPathWithoutArguments()
    {
        using var fakeProcess = FakeProcess.Create(42, outputText: "", errorText: "");
        var createdProcesses = new List<CreatedProcessInfo>();
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            createdProcesses.Add(new CreatedProcessInfo(startInfo.FileName, startInfo.WorkingDirectory, [.. startInfo.ArgumentList]));
            return fakeProcess;
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var process = CreateEchoCommand("sensitive-argument")
                .ExecuteAsync();

            var ex = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
            Assert.Single(createdProcesses);
            Assert.Contains(createdProcesses[0].FileName, ex.Message);
            Assert.DoesNotContain("sensitive-argument", ex.Message);
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task Validation_FailIfNonZeroExitCode_WithLogVerbosityIncludeArguments_IncludesArguments()
    {
        using var fakeProcess = FakeProcess.Create(42, outputText: "", errorText: "");
        var fakeFactory = new FakeProcessFactory(fakeProcess);

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var process = CreateEchoCommand("sensitive-argument")
                .WithLogVerbosity(ProcessLogVerbosity.IncludeProcessPath | ProcessLogVerbosity.IncludeArguments)
                .ExecuteAsync();

            var ex = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
            Assert.Contains("sensitive-argument", ex.Message);
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task Validation_FailIfNonZeroExitCode_WithDefaultLogVerbosityIncludeArguments_IncludesArguments()
    {
        using var fakeProcess = FakeProcess.Create(42, outputText: "", errorText: "");
        var fakeFactory = new FakeProcessFactory(fakeProcess);

        await RunWithDefaultLogVerbosityAsync(ProcessLogVerbosity.IncludeProcessPath | ProcessLogVerbosity.IncludeArguments, async () =>
        {
            await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
            {
                var process = CreateEchoCommand("global-sensitive-argument")
                    .ExecuteAsync();

                var ex = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
                Assert.Contains("global-sensitive-argument", ex.Message);
            });
        });
    }

    // Listens to the ProcessWrapper ActivitySource, which reports the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task Validation_FailIfNonZeroExitCode_SetsActivityStatusToError()
    {
        using var listener = CreateProcessWrapperActivityListener();

        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "exit 1");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "exit 1");
        }

        var process = command.ExecuteAsync();

        await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);

        var activity = Assert.Single(listener.Activities);
        Assert.Equal(ActivityStatusCode.Error, activity.Status);
        var processPath = Assert.IsType<string>(activity.GetTagItem("process.executable.path"));
        Assert.NotNull(activity.StatusDescription);
        Assert.StartsWith("Process exited with code 1.", activity.StatusDescription);
        Assert.Contains(processPath, activity.StatusDescription);
        Assert.Equal(1, activity.GetTagItem("process.exit.code"));
    }

    [Fact]
    public async Task Validation_None_DoesNotThrow()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "exit 42");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "exit 42");
        }

        var process = command
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync();

        var processResult = await process;
        Assert.Equal(42, processResult.ExitCode);
    }

    [Fact]
    public async Task Validation_FailIfStdError_Throws()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo error>&2");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo error >&2");
        }

        var process = command
            .WithValidation(ProcessValidationMode.FailIfStdError)
            .ExecuteAsync();

        var ex = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
        Assert.StartsWith("Process wrote to standard error.", ex.Message);
    }

    [Fact]
    public async Task ExecuteAsync_WithErrorStream_Stream()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo error>&2");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo error >&2");
        }

        using var error = new MemoryStream();
        var process = command
            .WithErrorStream(error)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync();

        await process;

        var capturedText = Encoding.UTF8.GetString(error.ToArray());
        Assert.Contains("error", capturedText);
    }

    [Fact]
    public async Task ExecuteAsync_WithSharedBinaryOutputTarget_IsThreadSafe()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "(for /L %i in (1,1,200) do @echo out%i & @echo err%i 1>&2)");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "for i in $(seq 1 200); do echo out$i; echo err$i >&2; done");
        }

        using var stream = new MemoryStream();
        var process = command
            .WithValidation(ProcessValidationMode.None)
            .WithOutputStream(OutputTarget.ToStream(stream))
            .WithErrorStream(OutputTarget.ToStream(stream))
            .ExecuteAsync();

        await process;

        var capturedText = Encoding.UTF8.GetString(stream.ToArray());
        Assert.Contains("out1", capturedText);
        Assert.Contains("err1", capturedText);
    }

    [Fact]
    public async Task ExecuteAsync_WithSharedStringBuilderOutputTarget_DoesNotLoseOutput()
    {
        // Both pumps append to the same StringBuilder concurrently. StringBuilder is not thread-safe,
        // so without a shared lock this silently loses output or throws from inside Append.
        const int Iterations = 2000;
        const int ChunkLength = 10;

        var stringBuilder = new StringBuilder();
        await CreateInterleavedChunkCommand(Iterations, new string('o', ChunkLength), new string('e', ChunkLength))
            .WithValidation(ProcessValidationMode.None)
            .WithOutputStream(stringBuilder)
            .WithErrorStream(stringBuilder)
            .ExecuteAsync();

        Assert.Equal(Iterations * ChunkLength * 2, stringBuilder.Length);
    }

    [Fact]
    public async Task ExecuteAsync_WithErrorEncoding_UsesConfiguredEncoding()
    {
        var sb = new StringBuilder();
        var process = CreateSingleByteOutputCommand(0xE9, standardError: true)
            .WithValidation(ProcessValidationMode.None)
            .WithErrorEncoding(Encoding.Latin1)
            .WithErrorStream(sb)
            .ExecuteAsync();

        await process;

        Assert.Equal("é", sb.ToString());
    }

    [Fact]
    public async Task Validation_FailIfStdError_WithBinaryHandler_Throws()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "echo error>&2");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", "echo error >&2");
        }

        using var error = new MemoryStream();
        var process = command
            .WithErrorStream(error)
            .WithValidation(ProcessValidationMode.FailIfStdError)
            .ExecuteAsync();

        await Assert.ThrowsAsync<ProcessExecutionException>(async () => await process);
    }

    [Fact]
    public async Task ExecuteAsync_Cancel()
    {
        using var cts = new CancellationTokenSource();

        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("ping.exe")
                .WithArguments("127.0.0.1", "-n", "100");
        }
        else
        {
            command = ProcessWrapper.Create("ping")
                .WithArguments("127.0.0.1", "-c", "100");
        }

        var process = command
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync(cts.Token);

        // Wait for the process to start
        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var processes = Process.GetProcesses();
            if (processes.Any(p => p.ProcessName.Contains("ping", StringComparison.OrdinalIgnoreCase)))
                break;

            await Task.Delay(100, cts.Token);
            Assert.False(stopwatch.Elapsed > TimeSpan.FromSeconds(10));
        }

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await process);
    }

    [Fact]
    public async Task ProcessDoesNotExist_Throws()
    {
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            var process = ProcessWrapper.Create("NonExistentProcess_12345.exe")
                .ExecuteAsync();
            await process;
        });
    }

    [Fact]
    public async Task WithInputStream_String()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("findstr")
                .WithArguments(".*");
        }
        else
        {
            command = ProcessWrapper.Create("cat");
        }

        var result = command
            .WithInputStream("hello from stdin")
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Contains("hello from stdin", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task WithInputStream_FromBytes()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("findstr")
                .WithArguments(".*");
        }
        else
        {
            command = ProcessWrapper.Create("cat");
        }

        var result = command
            .WithInputStream(InputSource.FromBytes(Encoding.UTF8.GetBytes("hello from bytes")))
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Contains("hello from bytes", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task WithInputStream_FromTextReader()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("findstr")
                .WithArguments(".*");
        }
        else
        {
            command = ProcessWrapper.Create("cat");
        }

        using var reader = new StringReader("hello from text reader");
        var result = command
            .WithInputStream(InputSource.FromTextReader(reader))
            .ExecuteBufferedAsync();

        var processResult = await result;

        Assert.Contains("hello from text reader", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task WithInputStream_FromFile()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("findstr")
                .WithArguments(".*");
        }
        else
        {
            command = ProcessWrapper.Create("cat");
        }

        var filePath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(filePath, "hello from file");
            var result = command
                .WithInputStream(InputSource.FromFile(filePath))
                .ExecuteBufferedAsync();

            var processResult = await result;

            Assert.Contains("hello from file", processResult.Output.StandardOutput.First().Text);
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Theory]
    [InlineData(nameof(InputSource.FromText))]
    [InlineData(nameof(InputSource.FromBytes))]
    [InlineData(nameof(InputSource.FromFile))]
    public async Task WithInputStream_WhenExecutedTwice_SendsTheWholeInputToEachExecution(string sourceType)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var (source, expectedOutput) = CreateReusableInputSource(temporaryDirectory, sourceType);
        var command = CreatePassthroughCommand().WithInputStream(source);

        var result1 = await command.ExecuteBufferedAsync();
        var result2 = await command.ExecuteBufferedAsync();

        Assert.Equal(expectedOutput, GetStandardOutputText(result1));
        Assert.Equal(expectedOutput, GetStandardOutputText(result2));
    }

    [Theory]
    [InlineData(nameof(InputSource.FromText))]
    [InlineData(nameof(InputSource.FromBytes))]
    [InlineData(nameof(InputSource.FromFile))]
    public async Task WithInputStream_WhenExecutedConcurrently_SendsTheWholeInputToEachExecution(string sourceType)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var (source, expectedOutput) = CreateReusableInputSource(temporaryDirectory, sourceType);
        var command = CreatePassthroughCommand().WithInputStream(source);

        var instances = Enumerable.Range(0, 4).Select(_ => command.ExecuteBufferedAsync()).ToArray();
        var results = await Task.WhenAll(instances.Select(async instance => await instance));

        Assert.All(results, result => Assert.Equal(expectedOutput, GetStandardOutputText(result)));
    }

    [Fact]
    public async Task WithInputStream_WhenCommandIsReusedInAPipeline_SendsTheWholeInputToEachExecution()
    {
        // The pipeline executes a clone of the command, which shares the input source of the command
        using var temporaryDirectory = TemporaryDirectory.Create();
        var (source, expectedOutput) = CreateReusableInputSource(temporaryDirectory, nameof(InputSource.FromText));
        var command = CreatePassthroughCommand().WithInputStream(source);
        var pipeline = command | CreatePassthroughCommand();

        var commandResult = await command.ExecuteBufferedAsync();
        var pipelineResult1 = await pipeline.ExecuteBufferedAsync();
        var pipelineResult2 = await pipeline.ExecuteBufferedAsync();

        Assert.Equal(expectedOutput, GetStandardOutputText(commandResult));
        Assert.Equal(expectedOutput, GetStandardOutputText(pipelineResult1));
        Assert.Equal(expectedOutput, GetStandardOutputText(pipelineResult2));
    }

    [Fact]
    public async Task InputSource_ReadAsync_ReadsEverySourceToItsEnd()
    {
        var filePath = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(filePath, "content", XunitCancellationToken);
            using var reader = new StringReader("content");
            await using var stream = new MemoryStream(Encoding.UTF8.GetBytes("content"));

            InputSource[] sources =
            [
                InputSource.FromText("content"),
                InputSource.FromBytes(Encoding.UTF8.GetBytes("content")),
                InputSource.FromTextReader(reader),
                InputSource.FromStream(stream),
                InputSource.FromFile(filePath),
            ];

            foreach (var source in sources)
            {
                var result = new MemoryStream();
                var buffer = new byte[3];
                int read;
                while ((read = await source.ReadAsync(buffer, XunitCancellationToken)) > 0)
                    result.Write(buffer, 0, read);

                Assert.Equal("content", Encoding.UTF8.GetString(result.ToArray()));
            }
        }
        finally
        {
            File.Delete(filePath);
        }
    }

    [Fact]
    public void InputSource_FromTextReader_DoesNotReadTheReaderUntilTheSourceIsRead()
    {
        using var reader = new ChunkedTextReader("first", "second");
        var source = InputSource.FromTextReader(reader);
        Assert.Equal(0, reader.ReadCount);

        var buffer = new byte[100];
        Assert.Equal("first", Encoding.UTF8.GetString(buffer, 0, source.Read(buffer)));
        Assert.Equal(1, reader.ReadCount);

        Assert.Equal(0, source.Read([]));
        Assert.Equal(1, reader.ReadCount);

        Assert.Equal("second", Encoding.UTF8.GetString(buffer, 0, source.Read(buffer)));
        Assert.Equal(0, source.Read(buffer));
        Assert.Equal(0, source.Read(buffer));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(100)]
    public async Task InputSource_FromTextReader_EncodesAsTheWholeText(int bufferSize)
    {
        // The pairs are split across the reads of the reader, and the last high surrogate has no low surrogate
        string[] chunks = ["a\u00e9", "\ud83d", "\ude00b", "\udc00", "\ud83d", "c", new string('\u20ac', 10_000), "\ud83d"];
        var expected = Encoding.UTF8.GetBytes(string.Concat(chunks));

        using var syncReader = new ChunkedTextReader(chunks);
        using var asyncReader = new ChunkedTextReader(chunks);
        var syncSource = InputSource.FromTextReader(syncReader);
        var asyncSource = InputSource.FromTextReader(asyncReader);

        var syncResult = new MemoryStream();
        var asyncResult = new MemoryStream();
        var buffer = new byte[bufferSize];
        int read;
        while ((read = syncSource.Read(buffer)) > 0)
            syncResult.Write(buffer, 0, read);

        while ((read = await asyncSource.ReadAsync(buffer, XunitCancellationToken)) > 0)
            asyncResult.Write(buffer, 0, read);

        Assert.Equal(expected, syncResult.ToArray());
        Assert.Equal(expected, asyncResult.ToArray());
    }

    [Fact]
    public async Task WithInputStream_ReadsTheSourceAsynchronously()
    {
        await using var stream = new RestrictedStream(new MemoryStream(Encoding.UTF8.GetBytes("content")), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSynchronousCalls = false,
            AllowAsynchronousCalls = true,
        });
        using var process = FakeProcess.Create(0);

        await ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(process))
            .WithInputStream(stream)
            .ExecuteAsync();

        Assert.Equal("content", process.ReadInputAsText());
    }

    [Fact]
    public async Task WithInputStream_DoesNotReadTheSourceOnTheThreadOfTheCaller()
    {
        using var started = new ManualResetEventSlim();
        using var reader = new BlockingTextReader(started);
        using var process = FakeProcess.Create(0);

        // Deadlocks when the reader is read by ExecuteAsync itself
        var execution = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(process))
            .WithInputStream(InputSource.FromTextReader(reader))
            .ExecuteAsync();
        started.Set();

        Assert.True((await execution).ExitCode.IsSuccess);
    }

    [Fact]
    public async Task WithInputStream_SendsEachChunkBeforeTheEndOfTheSource()
    {
        var input = new System.IO.Pipelines.Pipe();
        var receivedLine = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var command = OperatingSystem.IsWindows()
            ? ProcessWrapper.Create("powershell.exe").WithArguments("-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", "[Console]::Out.WriteLine([Console]::In.ReadLine())")
            : ProcessWrapper.Create("sh").WithArguments("-c", "read line; echo \"$line\"");

        var execution = command
            .WithInputStream(input.Reader.AsStream())
            .WithOutputStream(OutputTarget.ToTextDelegate(line => receivedLine.TrySetResult(line)))
            .ExecuteAsync();

        await input.Writer.WriteAsync(Encoding.UTF8.GetBytes("hello\n"), XunitCancellationToken);

        // The source is completed only once the process has answered. The budget only turns a deadlock into a failure.
        Assert.Equal("hello", await receivedLine.Task.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken));
        await input.Writer.CompleteAsync();
        await execution;
    }

    [Fact]
    public async Task WithInputStream_ProcessPipe_WhenCanceledBeforeTheInputIsRead_BreaksThePipe()
    {
        using var cts = new CancellationTokenSource();
        var pipe = new ProcessPipe(maxBufferSize: 16);
        var factory = new FakeProcessFactory(_ =>
        {
            // The token is canceled after the initial check of ExecuteAsync, but before the copy of the input starts
            cts.Cancel();
            return FakeProcess.CreatePending(0);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await ProcessWrapper.Create("dummy")
            .WithProcessFactory(factory)
            .WithInputStream(pipe)
            .ExecuteAsync(cts.Token));

        await AssertPipeGetsBrokenAsync(pipe);
    }

    [Fact]
    public async Task WithInputStream_ProcessPipe_WhenCanceledWhileWaitingForTheInput_BreaksThePipe()
    {
        using var cts = new CancellationTokenSource();
        var pipe = new ProcessPipe(maxBufferSize: 16);
        var execution = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(FakeProcess.CreatePending(0)))
            .WithInputStream(pipe)
            .ExecuteAsync(cts.Token);

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await execution);

        await AssertPipeGetsBrokenAsync(pipe);
    }

    [Fact]
    public async Task WithInputStream_WhenCanceled_DoesNotCloseTheInputBeforeTheProcessIsKilled()
    {
        // The process cannot tell a canceled input from a complete one, so it must be dead before its input is closed
        using var cts = new CancellationTokenSource();
        using var source = new PendingReadStream();
        using var handle = new InputTrackingProcessHandle();
        var execution = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new SingleProcessFactory(handle))
            .WithInputStream(source)
            .ExecuteAsync(cts.Token);

        await source.ReadStarted.Task.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await execution);

        await handle.Input.Closed.Task.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);
        Assert.False(handle.WasInputClosedWhenKilled);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WithOutputStream_TargetThrows_ClosesTheOutputAndThrowsTheException()
    {
        // The process writes much more than the buffer of the pipe after the first line
        var instance = ProcessWrapper.Create("sh")
            .WithArguments("-c", "echo first; head -c 2000000 /dev/zero | tr '\\0' 'a'")
            .WithValidation(ProcessValidationMode.None)
            .WithOutputStream(OutputTarget.ToTextDelegate(_ => throw new InvalidOperationException("handler failure")))
            .ExecuteAsync();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => WaitWithTimeoutAsync(instance));
        Assert.Equal("handler failure", exception.Message);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task Pipeline_TargetThrowsWhenNotified_EndsTheInputOfTheNextCommand()
    {
        // The last line has no line terminator, so the delegate gets it when the target is notified
        var pipeline = ProcessWrapper.Create("sh").WithArguments("-c", "printf 'line1\\nunterminated'")
            .WithOutputStream(OutputTarget.ToTextDelegate(line =>
            {
                if (line == "unterminated")
                    throw new InvalidOperationException("notification failure");
            }))
            | CreatePassthroughCommand();

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => pipeline.ExecuteBufferedAsync().WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken));
        Assert.Equal("notification failure", exception.Message);
    }

    [Fact]
    public async Task Pipeline_CommandFailsToStart_TheOtherCommandsComplete()
    {
        using var listener = CreateProcessWrapperActivityListener();
        var pipeline = ProcessWrapper.Create("this-executable-does-not-exist-" + Guid.NewGuid().ToString("N")) | CreatePassthroughCommand();

        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(() => pipeline.ExecuteAsync());

        // The command that started reads the pipe of the command that failed to start: it gets the end of its input, and
        // its activity is stopped once it completes
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        await foreach (var activity in listener.GetActivitiesAsync(timeout.Token))
        {
            Assert.Equal("process.execute", activity.OperationName);
            break;
        }
    }

    [Fact]
    public async Task ProcessPipe_WriterFailsToStart_TheReaderCompletes()
    {
        var pipe = new ProcessPipe();
        // findstr exits with code 1 when its input is empty
        var downstream = CreatePassthroughCommand()
            .WithInputStream(pipe)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync();

        await Assert.ThrowsAsync<System.ComponentModel.Win32Exception>(async () => await ProcessWrapper.Create("this-executable-does-not-exist-" + Guid.NewGuid().ToString("N"))
            .AddOutputStream(pipe)
            .ExecuteAsync());

        var result = await WaitWithTimeoutAsync(downstream);
        Assert.Empty(result.Output);
        Assert.Null(downstream.UnsafeGetProcessHandle());
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task Pipeline_WhenCanceled_TheNextCommandDoesNotGetTheEndOfItsInput()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var marker = (temporaryDirectory.FullPath / "marker").Value;
        using var cts = new CancellationTokenSource();
        var pipeline = ProcessWrapper.Create("sh").WithArguments("-c", "echo data; exec sleep 60")
                .WithValidation(ProcessValidationMode.None)
            | ProcessWrapper.Create("sh").WithArguments("-c", "cat > /dev/null; echo COMPLETE > \"$1\"", "sh", marker)
                .WithValidation(ProcessValidationMode.None);

        var execution = pipeline.ExecuteAsync(cts.Token);
        await Task.Delay(500, XunitCancellationToken);
        await cts.CancelAsync();

        // Every command has exited once the pipeline completes
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution.WaitAsync(TimeSpan.FromMinutes(2), CancellationToken.None));
        Assert.False(File.Exists(marker));
    }

    [Theory]
    [InlineData("ProcessPipe")]
    [InlineData("Stream")]
    [InlineData("TextReader")]
    public async Task WithInputStream_IdleSource_CompletesWhenTheProcessExits(string sourceType)
    {
        // The reader of the TextReader source blocks and ignores the cancellation, as Console.In does
        using var canRead = new ManualResetEventSlim();
        using var reader = new BlockingTextReader(canRead);
        var pipe = new System.IO.Pipelines.Pipe();
        InputSource source = sourceType switch
        {
            "ProcessPipe" => new ProcessPipe(),
            "Stream" => pipe.Reader.AsStream(),
            "TextReader" => reader,
            _ => throw new ArgumentOutOfRangeException(nameof(sourceType), sourceType, message: null),
        };

        try
        {
            var instance = CreateExitImmediatelyCommand()
                .WithInputStream(source)
                .ExecuteAsync();

            var result = await WaitWithTimeoutAsync(instance);
            Assert.Equal(0, (int)result.ExitCode);
            Assert.Null(instance.UnsafeGetProcessHandle());
        }
        finally
        {
            canRead.Set();
            await pipe.Writer.CompleteAsync();
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WithOutputStream_ConcurrentExecutions_DeliverEachLineWhole()
    {
        var lines = new List<string>();
        var wrapper = ProcessWrapper.Create("sh").WithArguments("-c", "printf abc; sleep 1; printf 'def\\n'")
            .WithOutputStream(OutputTarget.ToTextDelegate(line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }
            }));

        var first = wrapper.ExecuteAsync();
        await Task.Delay(400, XunitCancellationToken);
        var second = wrapper.ExecuteAsync();
        await first;
        await second;

        Assert.Equal(["abcdef", "abcdef"], lines);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WithOutputStream_SameTargetOnOutputAndError_DeliversEachLineWhole()
    {
        var lines = new List<string>();
        var target = OutputTarget.ToTextDelegate(line =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        });

        // The standard error is written while the line of the standard output is incomplete
        await ProcessWrapper.Create("sh").WithArguments("-c", "printf out-; sleep 0.2; echo err >&2; sleep 0.2; echo end")
            .WithOutputStream(target)
            .WithErrorStream(target)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync();

        Assert.Equal(["err", "out-end"], lines.Order(StringComparer.Ordinal));
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task ExecuteAsync_ProcessExitedWhileAChildKeepsTheOutputOpen_ReleasesTheHandle()
    {
        // The background child keeps the standard output open until the test creates the file
        using var temporaryDirectory = TemporaryDirectory.Create();
        var release = (temporaryDirectory.FullPath / "release").Value;
        var instance = ProcessWrapper.Create("sh")
            .WithArguments("-c", "(while [ ! -f \"$1\" ]; do sleep 0.05; done) & exit 0", "sh", release)
            .ExecuteBufferedAsync();

        try
        {
            var stopwatch = Stopwatch.StartNew();
            while (instance.UnsafeGetProcessHandle() is not null)
            {
                Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), "The handle of the process is not released");
                await Task.Delay(10, XunitCancellationToken);
            }

            Assert.False(instance.ConfigureAwait(false).GetAwaiter().IsCompleted);
#if NET11_0_OR_GREATER
            Assert.Throws<InvalidOperationException>(() => instance.Signal(System.Runtime.InteropServices.PosixSignal.SIGTERM));
#endif
        }
        finally
        {
            await File.WriteAllTextAsync(release, "", XunitCancellationToken);
        }

        await WaitWithTimeoutAsync(instance);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task ProcessPipe_OnOutputAndError_TheReaderGetsBothStreams()
    {
        for (var i = 0; i < 10; i++)
        {
            var pipe = new ProcessPipe();
            var reader = ProcessWrapper.Create("cat").WithInputStream(pipe).ExecuteBufferedAsync();

            // The standard output ends before the standard error is written
            await ProcessWrapper.Create("sh").WithArguments("-c", "echo out; exec 1>&-; sleep 0.1; echo err >&2")
                .WithOutputStream(pipe)
                .WithErrorStream(pipe)
                .ExecuteAsync();

            var result = await reader;
            Assert.Equal(["err", "out"], result.Output.StandardOutput.Select(line => line.Text).Order(StringComparer.Ordinal));
        }
    }

    [Fact]
    public void ExecuteAsync_InterceptorDisablesTheRedirectionOfTheInput_ThrowsBeforeStartingTheProcess()
    {
        var createdProcesses = 0;
        var wrapper = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(_ =>
            {
                Interlocked.Increment(ref createdProcesses);
                return FakeProcess.CreatePending(0);
            }))
            .WithInputStream(InputSource.FromText("x"))
            .WithInterceptor(new DisableInputRedirectionInterceptor());

        Assert.Throws<InvalidOperationException>(() => { _ = wrapper.ExecuteAsync(); });
        Assert.Equal(0, createdProcesses);
    }

    // Registers a process-wide activity listener that throws, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteAsync_ActivityListenerThrows_KillsTheProcessAndReleasesTheSource()
    {
        using var fakeProcess = FakeProcess.CreatePending(0);
        using var source = new PendingReadStream();
        var throwInListener = new AsyncLocal<bool> { Value = true };
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Meziantou.Framework.ProcessWrapper",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStarted = _ =>
            {
                if (throwInListener.Value)
                {
                    // The activity starts after the copy of the input: wait for its read, which the failure must end
                    source.ReadStarted.Task.Wait(TimeSpan.FromMinutes(1));
                    throw new InvalidOperationException("listener failure");
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        var exception = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = ProcessWrapper.Create("dummy")
                .WithProcessFactory(new FakeProcessFactory(fakeProcess))
                .WithInputStream(source)
                .ExecuteAsync();
        });

        Assert.Equal("listener failure", exception.Message);
        Assert.True(((IProcessHandle)fakeProcess).HasExited);

        // The copy of the idle input stops: disposing the process does not end the read of the source
        await source.ReadEnded.Task.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_CanceledAfterTheProcessCompleted_ReturnsTheResult()
    {
        using var listener = CreateProcessWrapperActivityListener();
        using var cts = new CancellationTokenSource();
        var instance = CreateEchoCommand("hello").ExecuteBufferedAsync(cts.Token);

        // The activity stops once the execution has completed
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        await foreach (var activity in listener.GetActivitiesAsync(timeout.Token))
        {
            break;
        }

        await cts.CancelAsync();
        var result = await instance;

        Assert.Equal(0, (int)result.ExitCode);
        Assert.Equal("hello", result.Output.StandardOutput.Single().Text.Trim());
    }

    [Fact]
    public async Task ExecuteAsync_StartInfoInterceptorChangesTheValidation_TheExecutionUsesTheModeItStartedWith()
    {
        var redirectedStandardErrors = new List<bool>();
        var wrapper = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(startInfo =>
            {
                redirectedStandardErrors.Add(startInfo.RedirectStandardError);
                return FakeProcess.Create(0, outputText: "", errorText: "boom");
            }))
            .WithValidation(ProcessValidationMode.None)
            .WithInterceptor(new ValidationStartInfoInterceptor(ProcessValidationMode.FailIfStdError));

        // The interceptor changes the wrapper, so the change applies from the next execution
        await wrapper.ExecuteAsync();
        await Assert.ThrowsAsync<ProcessExecutionException>(async () => await wrapper.ExecuteAsync());

        Assert.Equal([false, true], redirectedStandardErrors);
    }

    [Fact]
    public async Task ExecuteAsync_CancellationRacesATargetException_DoesNotLeaveTheExceptionUnobserved()
    {
        var message = "target failure " + Guid.NewGuid().ToString("N");
        var unobservedExceptions = 0;
        void OnUnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            if (e.Exception.Flatten().InnerExceptions.Any(ex => ex.Message == message))
            {
                Interlocked.Increment(ref unobservedExceptions);
            }
        }

        TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
        try
        {
            for (var i = 0; i < 200; i++)
            {
                await RunAsync();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.Equal(0, Volatile.Read(ref unobservedExceptions));
        }
        finally
        {
            TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
        }

        async Task RunAsync()
        {
            using var cts = new CancellationTokenSource();
            var output = new System.IO.Pipelines.Pipe();
            var fakeProcess = FakeProcess.CreatePending(0, output.Reader.AsStream(), Stream.Null);
            var instance = ProcessWrapper.Create("dummy")
                .WithProcessFactory(new FakeProcessFactory(fakeProcess))
                .WithValidation(ProcessValidationMode.None)
                .WithOutputStream(OutputTarget.ToTextDelegate(_ => throw new InvalidOperationException(message)))
                .ExecuteAsync(cts.Token);

            // The target throws right after the token is canceled
            await cts.CancelAsync();
            await output.Writer.WriteAsync("line\n"u8.ToArray(), XunitCancellationToken);
            await output.Writer.CompleteAsync();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await instance);
        }
    }

    [Fact]
    public async Task WithInputStream_TextReaderSharedByConcurrentExecutions_Throws()
    {
        using var canRead = new ManualResetEventSlim();
        using var reader = new BlockingTextReader(canRead);
        var fakeProcess = FakeProcess.CreatePending(0);
        using var secondFakeProcess = FakeProcess.CreatePending(0);
        var wrapper = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(fakeProcess, secondFakeProcess))
            .WithInputStream(InputSource.FromTextReader(reader));

        var first = wrapper.ExecuteAsync();
        try
        {
            var exception = Assert.Throws<InvalidOperationException>(() => { _ = wrapper.ExecuteAsync(); });
            Assert.Contains("already read by an execution", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            canRead.Set();
            fakeProcess.Complete();
        }

        await first;
    }

    [Fact]
    public async Task WithInputStream_SourcesCreatedFromTheSameReaderByConcurrentExecutions_Throws()
    {
        using var canRead = new ManualResetEventSlim();
        using var reader = new BlockingTextReader(canRead);
        var fakeProcess = FakeProcess.CreatePending(0);
        using var secondFakeProcess = FakeProcess.CreatePending(0);
        var first = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(fakeProcess))
            .WithInputStream(reader)
            .ExecuteAsync();

        try
        {
            var second = ProcessWrapper.Create("dummy")
                .WithProcessFactory(new FakeProcessFactory(secondFakeProcess))
                .WithInputStream(reader);
            Assert.Throws<InvalidOperationException>(() => { _ = second.ExecuteAsync(); });
        }
        finally
        {
            canRead.Set();
            fakeProcess.Complete();
        }

        await first;
    }

    [Fact]
    public async Task ExecuteAsync_InterceptorDisablesARedirection_ClosesTheProcessPipeTarget()
    {
        var pipe = new ProcessPipe();
        // findstr exits with code 1 when its input is empty
        var reader = CreatePassthroughCommand()
            .WithInputStream(pipe)
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync();

        var writer = ProcessWrapper.Create("dummy")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.CreatePending(0)))
            .WithInputStream(InputSource.FromText("x"))
            .WithOutputStream(pipe)
            .WithInterceptor(new DisableInputRedirectionInterceptor());
        Assert.Throws<InvalidOperationException>(() => { _ = writer.ExecuteAsync(); });

        // The writer cannot start, so the reader gets the end of its input
        var result = await WaitWithTimeoutAsync(reader);
        Assert.Empty(result.Output);
    }

    [Fact]
    public async Task WithInputStream_StreamNullSharedByConcurrentExecutions_DoesNotThrow()
    {
        // Stream.Null has no content and no state, so sharing it is safe
        using var firstProcess = FakeProcess.CreatePending(0);
        using var secondProcess = FakeProcess.CreatePending(0);
        var first = ProcessWrapper.Create("dummy").WithProcessFactory(new FakeProcessFactory(firstProcess)).WithInputStream(Stream.Null).ExecuteAsync();
        var second = ProcessWrapper.Create("dummy").WithProcessFactory(new FakeProcessFactory(secondProcess)).WithInputStream(Stream.Null).ExecuteAsync();
        firstProcess.Complete();
        secondProcess.Complete();
        await first;
        await second;
    }

    [Fact]
    public async Task WithInputStream_IdleStreamReadBySequentialExecutions_TheNextExecutionCanStart()
    {
        // The process exits while the source waits for data: the source is released before awaiting the instance completes
        using var stream = new PendingReadStream();
        var wrapper = CreateExitImmediatelyCommand().WithInputStream(stream);
        for (var i = 0; i < 20; i++)
        {
            await wrapper.ExecuteAsync();
        }
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task WithInputStream_SourceFails_TheProcessGetsTheEndOfItsInputAndAwaitingThrows()
    {
        var lines = new List<string>();
        var instance = ProcessWrapper.Create("sh")
            .WithArguments("-c", "wc -c; echo COMPLETE")
            .WithInputStream(new FailingStream("12345678"u8.ToArray()))
            .WithOutputStream(OutputTarget.ToTextDelegate(line =>
            {
                lock (lines)
                {
                    lines.Add(line.Trim());
                }
            }))
            .ExecuteAsync();

        var exception = await Assert.ThrowsAsync<IOException>(async () => await instance);
        Assert.Equal("source failure", exception.Message);

        // The process read the data written before the failure, then the end of its input
        Assert.Equal(["8", "COMPLETE"], lines);
    }

    [Fact, RunIf(TestOperatingSystems.Linux | TestOperatingSystems.MacOS)]
    public async Task ExecuteAsync_WhenCanceled_TheOutputOfABackgroundChildIsNotDelivered()
    {
        var lines = new List<string>();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var cts = new CancellationTokenSource();
        using var temporaryDirectory = TemporaryDirectory.Create();
        var release = (temporaryDirectory.FullPath / "release").Value;
        var written = (temporaryDirectory.FullPath / "written").Value;

        // The background child writes its lines only once the test creates the first file, then creates the second one. It
        // ignores SIGPIPE, so it still creates the file when the output is closed.
        var instance = ProcessWrapper.Create("sh")
            .WithArguments("-c", "(trap '' PIPE; while [ ! -f \"$1\" ]; do sleep 0.05; done; echo late1 2>/dev/null; echo late2 2>/dev/null; touch \"$2\") & echo started", "sh", release, written)
            .WithOutputStream(OutputTarget.ToTextDelegate(line =>
            {
                lock (lines)
                {
                    lines.Add(line);
                }

                started.TrySetResult();
            }))
            .ExecuteAsync(cts.Token);

        await started.Task.WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await instance);

        await File.WriteAllTextAsync(release, "", XunitCancellationToken);
        var stopwatch = Stopwatch.StartNew();
        while (!File.Exists(written))
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(1), "The background child did not write its lines");
            await Task.Delay(10, XunitCancellationToken);
        }

        // Leave the time to deliver the lines, which must not happen
        await Task.Delay(200, XunitCancellationToken);
        lock (lines)
        {
            Assert.Equal(["started"], lines);
        }
    }

    private static Task<ProcessResult> WaitWithTimeoutAsync(ProcessInstance instance)
    {
        return WaitAsync().WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);

        async Task<ProcessResult> WaitAsync() => await instance;
    }

    private static Task<BufferedProcessResult> WaitWithTimeoutAsync(BufferedProcessInstance instance)
    {
        return WaitAsync().WaitAsync(TimeSpan.FromMinutes(2), XunitCancellationToken);

        async Task<BufferedProcessResult> WaitAsync() => await instance;
    }

    [Fact]
    public void ToTextDelegate_HandlerWritesToTheTarget_CarriageReturnPendingAfterTheLine()
    {
        var lines = new List<string>();
        OutputTarget target = null!;
        target = OutputTarget.ToTextDelegate(line =>
        {
            lines.Add(line);
            if (line == "a")
            {
                target.Write("x\r"u8);
            }
        });

        target.Write("a\n\nb\n"u8);
        target.NotifyProcessCompleted();

        // The line feed that follows the line "a" ends the carriage return written by the handler
        Assert.Equal(["a", "x", "b"], lines);
    }

    [Fact]
    public void ToTextDelegate_HandlerWritesToTheTarget_PartialLine()
    {
        var lines = new List<string>();
        OutputTarget target = null!;
        target = OutputTarget.ToTextDelegate(line =>
        {
            lines.Add(line);
            if (line == "a")
            {
                target.Write("y"u8);
            }
        });

        target.Write("a\r\nb\rc"u8);
        target.NotifyProcessCompleted();

        Assert.Equal(["a", "yb", "c"], lines);
    }

    private static async Task AssertPipeGetsBrokenAsync(ProcessPipe pipe)
    {
        var target = OutputTarget.ToProcessPipe(pipe);
        var write = Task.Run(() =>
        {
            // The pipe is closed after the execution completes, so the first writes can succeed
            while (true)
            {
                target.Write(new byte[100]);
            }
        });

        await Assert.ThrowsAnyAsync<IOException>(() => write.WaitAsync(TimeSpan.FromMinutes(2)));
    }

    [Fact]
    public async Task WithInputStream_ProcessPipe()
    {
        var pipe = new ProcessPipe();

        var destinationProcess = CreatePassthroughCommand()
            .WithInputStream(pipe)
            .ExecuteBufferedAsync();

        var sourceProcess = CreateEchoCommand("hello from pipe")
            .AddOutputStream(pipe)
            .ExecuteAsync();

        await sourceProcess;
        var processResult = await destinationProcess;

        Assert.Contains("hello from pipe", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteAsync_WithInputStream_WhenProcessExitsWithoutReadingItsInput_ReturnsResult()
    {
        // The process closes its standard input immediately, so the remaining writes hit a broken pipe.
        // That is expected for commands that stop reading early and must not fail the execution.
        var result = await CreateExitImmediatelyCommand()
            .WithInputStream(InputSource.FromText(new string('a', 10 * 1024 * 1024)))
            .ExecuteAsync();

        Assert.True(result.ExitCode.IsSuccess);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_PipesCommandOutput()
    {
        var processResult = await (CreateEchoCommand("hello from operator") | CreatePassthroughCommand())
            .ExecuteBufferedAsync();

        Assert.Contains("hello from operator", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_MultipleCommands()
    {
        var processResult = await (CreateEchoCommand("hello from operator") | CreatePassthroughCommand() | CreatePassthroughCommand())
            .ExecuteBufferedAsync();

        Assert.Contains("hello from operator", processResult.Output.StandardOutput.First().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_FailsIfAnyCommandFails()
    {
        var exception = await Assert.ThrowsAsync<ProcessExecutionException>(async () =>
        {
            _ = await (CreateOutputThenFailCommand("hello from failing command") | CreatePassthroughCommand())
                .ExecuteBufferedAsync();
        });

        Assert.Equal(42, exception.ExitCode);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_WhenIntermediateCommandHasInputStream_Throws()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            _ = await (CreateEchoCommand("hello from operator") | CreatePassthroughCommand().WithInputStream("overridden"))
                .ExecuteBufferedAsync();
        });
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_WhenDownstreamExitsWithoutReadingItsInput_DoesNotHang()
    {
        // The upstream command writes far more than the pipe's pause threshold while the downstream
        // command exits without draining it, which used to deadlock the pipe's writer against DisposeReader.
        // The upstream command then writes to a broken pipe, so it may exit with a non-zero exit code.
        var pipeline = CreateLargeOutputCommand(1024 * 1024).WithValidation(ProcessValidationMode.None)
            | CreateExitImmediatelyCommand().WithValidation(ProcessValidationMode.None);

        // The budget only exists to turn a deadlock into a failure instead of a run that never ends, so it has
        // to be far larger than the pipeline ever legitimately takes: every test in this class spawns processes
        // in parallel, and starting the upstream powershell.exe on a saturated CI agent has already taken more
        // than 30 seconds.
        var execution = pipeline.ExecuteBufferedAsync();
        var completed = await Task.WhenAny(execution, Task.Delay(TimeSpan.FromMinutes(2)));

        Assert.Same(execution, completed);
        await execution;
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_WhenDownstreamStopsReading_StopsUpstream()
    {
        if (OperatingSystem.IsWindows())
            return;

        var execution = Run();
        var completed = await Task.WhenAny(execution, Task.Delay(TimeSpan.FromMinutes(2)));

        Assert.Same(execution, completed);
        await execution;

        static async Task Run()
        {
            #region ProcessWrapper_PipeOperatorBrokenPipe
            // yes never ends by itself: it stops when head exits and closes the pipe.
            // It then exits with a non-zero exit code, so its validation is disabled.
            var result = await (ProcessWrapper.Create("yes").WithValidation(ProcessValidationMode.None)
                | ProcessWrapper.Create("head").WithArguments("-n", "1"))
                .ExecuteBufferedAsync();

            Assert.Equal("y", result.Output.StandardOutput.Single().Text);
            #endregion
        }
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_WhenDownstreamStopsReading_StopsEveryUpstreamCommand()
    {
        if (OperatingSystem.IsWindows())
            return;

        var pipeline = ProcessWrapper.Create("yes").WithValidation(ProcessValidationMode.None)
            | ProcessWrapper.Create("cat").WithValidation(ProcessValidationMode.None)
            | ProcessWrapper.Create("cat").WithValidation(ProcessValidationMode.None)
            | ProcessWrapper.Create("head").WithArguments("-n", "1");

        var execution = pipeline.ExecuteBufferedAsync();
        var completed = await Task.WhenAny(execution, Task.Delay(TimeSpan.FromMinutes(2)));

        Assert.Same(execution, completed);
        var result = await execution;
        Assert.Equal("y", result.Output.StandardOutput.Single().Text);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithPipeOperator_WhenDownstreamStopsReading_UpstreamFailsValidation()
    {
        if (OperatingSystem.IsWindows())
            return;

        // The upstream command ends with a broken pipe, which is a non-zero exit code.
        var pipeline = ProcessWrapper.Create("yes")
            | ProcessWrapper.Create("head").WithArguments("-n", "1");

        var execution = pipeline.ExecuteBufferedAsync();
        var completed = await Task.WhenAny(execution, Task.Delay(TimeSpan.FromMinutes(2)));

        Assert.Same(execution, completed);
        var exception = await Assert.ThrowsAsync<ProcessExecutionException>(async () => await execution);
        Assert.False(exception.ExitCode.IsSuccess);
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WhenCanceledWhileOrphanedChildHoldsTheOutput_ThrowsPromptly()
    {
        if (OperatingSystem.IsWindows())
            return;

        // sh exits immediately, but the background sleep inherits its standard output and keeps it open.
        // Killing the process tree does not reach sleep once it is reparented.
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var stopwatch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            _ = await ProcessWrapper.Create("/bin/sh")
                .WithArguments("-c", "sleep 60 & echo started")
                .ExecuteBufferedAsync(cts.Token);
        });

        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(30), $"Cancellation took {stopwatch.Elapsed}");
    }

    [Fact]
    public async Task ReusableConfiguration()
    {
        var baseCommand = CreateEchoBase();

        var process1 = baseCommand
            .WithArguments(GetEchoArguments("first"))
            .ExecuteBufferedAsync();

        var processResult1 = await process1;

        var process2 = baseCommand
            .WithArguments(GetEchoArguments("second"))
            .ExecuteBufferedAsync();

        var processResult2 = await process2;

        Assert.Equal("first", processResult1.Output.StandardOutput.First().Text);
        Assert.Equal("second", processResult2.Output.StandardOutput.First().Text);
    }

    [Fact]
    public void FluentMethods_ReturnCurrentInstance()
    {
        var command = ProcessWrapper.Create("dotnet");
        var processPipe = new ProcessPipe();
        using var stream = new MemoryStream();
        using var stream2 = new MemoryStream();
        using var textWriter = new StringWriter();
        using var textReader = new StringReader("stdin");
        var processWrapperInterceptor = new WrapperEnvironmentVariableInterceptor("TEST_VAR_46", "value");
        var processStartInfoInterceptor = new StartInfoEnvironmentVariableInterceptor("TEST_VAR_47", "value");

        Assert.Same(command, command.WithArguments("--version"));
        Assert.Same(command, command.WithWorkingDirectory(Path.GetTempPath()));
        Assert.Same(command, command.WithEnvironmentVariables(env => env.Set("TEST_VAR_45", "value")));
        Assert.Same(command, command.WithEnvironmentVariables(new Dictionary<string, string?>(StringComparer.Ordinal) { ["TEST_VAR_45"] = "updated" }));
        Assert.Same(command, command.WithValidation(ProcessValidationMode.None));
        Assert.Same(command, command.WithLogVerbosity(ProcessLogVerbosity.IncludeProcessPath));
        Assert.Same(command, command.WithProcessFactory(SystemProcessFactory.Instance));
        Assert.Same(command, command.WithInterceptor(processWrapperInterceptor));
        Assert.Same(command, command.WithInterceptor(processStartInfoInterceptor));
        Assert.Same(command, command.WithOutputEncoding(Encoding.UTF8));
        Assert.Same(command, command.WithErrorEncoding(Encoding.UTF8));
        Assert.Same(command, command.WithOutputStream(OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.WithOutputStream(OutputTarget.ToTextDelegate(_ => { }), OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.WithOutputStream(stream));
        Assert.Same(command, command.WithOutputStream(textWriter));
        Assert.Same(command, command.WithOutputStream(stream, stream2));
        Assert.Same(command, command.AddOutputStream(OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.AddOutputStream(OutputTarget.ToTextDelegate(_ => { }), OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.AddOutputStream(stream));
        Assert.Same(command, command.AddOutputStream(textWriter));
        Assert.Same(command, command.AddOutputStream(stream, stream2));
        Assert.Same(command, command.AddOutputStream(processPipe));
        Assert.Same(command, command.WithErrorStream(OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.WithErrorStream(OutputTarget.ToTextDelegate(_ => { }), OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.WithErrorStream(stream));
        Assert.Same(command, command.WithErrorStream(textWriter));
        Assert.Same(command, command.WithErrorStream(stream, stream2));
        Assert.Same(command, command.AddErrorStream(OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.AddErrorStream(OutputTarget.ToTextDelegate(_ => { }), OutputTarget.ToTextDelegate(_ => { })));
        Assert.Same(command, command.AddErrorStream(stream));
        Assert.Same(command, command.AddErrorStream(textWriter));
        Assert.Same(command, command.AddErrorStream(stream, stream2));
        Assert.Same(command, command.WithInputStream("stdin"));
        Assert.Same(command, command.WithInputStream(textReader));
        Assert.Same(command, command.WithInputStream(processPipe));
        Assert.Same(command, command.WithLimits(new ProcessLimits()));
        Assert.Same(command, command.WithLimits(limits => limits.CpuPercentage = 50));
        Assert.Same(command, command.WithWindowsJobObject(_ => { }));
        Assert.Same(command, command.WithLinuxControlGroup(_ => { }));
#if NET11_0_OR_GREATER
        if (OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsAndroid())
        {
            Assert.Same(command, command.WithKillOnParentExit());
        }

        Assert.Same(command, command.WithStartDetached());

        if (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS())
        {
            Assert.Same(command, command.WithStartSuspended());
        }
#endif
    }

#if NET11_0_OR_GREATER
    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithKillOnParentExit_PropagatesToProcessStartInfo()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux() && !OperatingSystem.IsAndroid())
            return;

        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return FakeProcess.Create(0, outputText: "", errorText: "");
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await ProcessWrapper.Create("dotnet")
                .WithKillOnParentExit()
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.True(capturedStartInfo.KillOnParentExit);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithStartDetached_PropagatesToProcessStartInfo()
    {
        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return FakeProcess.Create(0, outputText: "", errorText: "");
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await ProcessWrapper.Create("dotnet")
                .WithStartDetached()
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.True(capturedStartInfo.StartDetached);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithStartSuspended_PropagatesToProcessStartInfo()
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsMacOS())
            return;

        ProcessStartInfo? capturedStartInfo = null;
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfo = startInfo;
            return FakeProcess.Create(0, outputText: "", errorText: "");
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await ProcessWrapper.Create("dotnet")
                .WithStartSuspended()
                .ExecuteBufferedAsync();
        });

        Assert.NotNull(capturedStartInfo);
        Assert.True(capturedStartInfo.StartSuspended);
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithPipeOperator_PreservesNet11StartInfoOptions()
    {
        var capturedStartInfos = new List<ProcessStartInfo>();
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            capturedStartInfos.Add(startInfo);
            return FakeProcess.Create(0, outputText: "", errorText: "");
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            _ = await (ProcessWrapper.Create("first").WithStartDetached() | ProcessWrapper.Create("second").WithStartDetached())
                .ExecuteBufferedAsync();
        });

        Assert.Collection(
            capturedStartInfos,
            startInfo => Assert.True(startInfo.StartDetached),
            startInfo => Assert.True(startInfo.StartDetached));
    }

    // Registers process-wide interceptors, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task StartAndForget_AppliesConfigurationAndInterceptors()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var temporaryDirectoryPath = temporaryDirectory.FullPath.Value;
        var outputPath = Path.Combine(temporaryDirectoryPath, "start-and-forget-output.txt");

        string executableName;
        if (OperatingSystem.IsWindows())
        {
            executableName = "start-and-forget.cmd";
            _ = temporaryDirectory.CreateTextFile(executableName, "@echo off\r\necho %TEST_VAR_52% %TEST_VAR_53% %1>\"%OUTPUT_FILE%\"\r\n");
        }
        else
        {
            executableName = "start-and-forget.sh";
            var scriptPath = temporaryDirectory.CreateTextFile(executableName, "#!/bin/sh\nprintf '%s %s %s' \"$TEST_VAR_52\" \"$TEST_VAR_53\" \"$1\" > \"$OUTPUT_FILE\"\n");
            File.SetUnixFileMode(scriptPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        using var processWrapperInterceptorRegistration = ProcessWrapper.AddInterceptor(new WrapperEnvironmentVariableInterceptor("TEST_VAR_52", "wrapper"));
        using var processStartInfoInterceptorRegistration = ProcessWrapper.AddInterceptor(new StartInfoEnvironmentVariableInterceptor("TEST_VAR_53", "start-info"));

        var processId = ProcessWrapper.Create(executableName)
            .WithWorkingDirectory(temporaryDirectoryPath)
            .WithSearchWorkingDirectory()
            .WithArguments("argument")
            .WithEnvironmentVariables(env => env.Set("OUTPUT_FILE", outputPath))
            .StartAndForget();

        Assert.True(processId > 0);

        var output = await WaitForFileTextAsync(outputPath);
        Assert.Equal("wrapper start-info argument", output.Trim());
    }

    // Registers a process-wide interceptor that turns validation on for every wrapper created while it is
    // alive, which makes StartAndForget throw in any test running beside it
    [Fact(DisableParallelization = true)]
    public void StartAndForget_WithUnsupportedConfiguration_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithOutputStream(OutputTarget.ToTextDelegate(_ => { })).StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithErrorStream(OutputTarget.ToTextDelegate(_ => { })).StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithInputStream("stdin").StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithLimits(new ProcessLimits()).StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithWindowsJobObject(_ => { }).StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithLinuxControlGroup(_ => { }).StartAndForget());
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").WithValidation(ProcessValidationMode.FailIfNonZeroExitCode).StartAndForget());

        using var processWrapperInterceptorRegistration = ProcessWrapper.AddInterceptor(new ValidationProcessWrapperInterceptor(ProcessValidationMode.FailIfStdError));
        Assert.Throws<InvalidOperationException>(() => ProcessWrapper.Create("dotnet").StartAndForget());
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ProcessInstance_Signal_WhenSafeHandleIsUnavailable_Throws()
    {
        var fakeProcess = FakeProcess.CreatePending(0);
        var fakeFactory = new FakeProcessFactory(fakeProcess);

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var process = ProcessWrapper.Create("dotnet")
                .WithValidation(ProcessValidationMode.None)
                .ExecuteAsync();

            _ = Assert.Throws<InvalidOperationException>(() => process.Signal(System.Runtime.InteropServices.PosixSignal.SIGTERM));

            fakeProcess.Complete();
            _ = await process;
        });
    }
#endif

    [Fact]
    public async Task Documentation_MaxLineLength()
    {
        #region ProcessWrapper_MaxLineLength
        // A process that writes 10 characters without a line break
        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.Create(0, "0123456789", "")))
            .WithMaxLineLength(4)
            .ExecuteBufferedAsync();

        // The line targets receive lines of at most 4 characters
        Assert.Equal(new[] { "0123", "4567", "89" }, result.Output.StandardOutput.Select(line => line.Text));
        #endregion
    }

    [Theory]
    [InlineData("0123456789", 4, new[] { "0123", "4567", "89" })]
    [InlineData("abcd\nef", 4, new[] { "abcd", "ef" })]
    [InlineData("abcd\r\nef\n", 4, new[] { "abcd", "ef" })]
    [InlineData("abcde\r\nf", 2, new[] { "ab", "cd", "e", "f" })]
    [InlineData("\n\nabc\n", 1, new[] { "", "", "a", "b", "c" })]
    [InlineData("a\ud83d\ude00b", 2, new[] { "a", "\ud83d\ude00", "b" })]
    [InlineData("ab\ud83d\ude00", 3, new[] { "ab", "\ud83d\ude00" })]
    [InlineData("abc", 3, new[] { "abc" })]
    public async Task WithMaxLineLength_SplitsLongerLines(string output, int maxLineLength, string[] expectedLines)
    {
        var lines = new List<string>();
        using var writer = new StringWriter { NewLine = "\n" };
        var builder = new StringBuilder();

        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.Create(0, output, output)))
            .WithMaxLineLength(maxLineLength)
            .WithOutputStream(OutputTarget.ToTextDelegate(lines.Add), OutputTarget.ToTextWriter(writer), OutputTarget.ToStringBuilder(builder))
            .WithValidation(ProcessValidationMode.None)
            .ExecuteBufferedAsync();

        Assert.Equal(expectedLines, lines);
        Assert.Equal(string.Concat(expectedLines.Select(line => line + "\n")), writer.ToString());
        Assert.Equal(expectedLines, result.Output.StandardOutput.Select(line => line.Text));
        Assert.Equal(expectedLines, result.Output.StandardError.Select(line => line.Text));

        // The other targets are not limited
        Assert.Equal(output, builder.ToString());
    }

    [Fact]
    public async Task WithMaxLineLength_One_SplitsSurrogatePairs()
    {
        // The halves of a surrogate pair cannot be in an attribute argument: attribute strings are stored as UTF-8
        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.Create(0, "a\ud83d\ude00", "")))
            .WithMaxLineLength(1)
            .ExecuteBufferedAsync();

        Assert.Equal(new[] { "a", "\ud83d", "\ude00" }, result.Output.StandardOutput.Select(line => line.Text));
    }

    [Fact]
    public async Task WithMaxLineLength_Null_RemovesTheLimit()
    {
        var output = new string('a', 100_000);

        var result = await ProcessWrapper.Create("my-command")
            .WithProcessFactory(new FakeProcessFactory(_ => FakeProcess.Create(0, output, "")))
            .WithMaxLineLength(10)
            .WithMaxLineLength(null)
            .ExecuteBufferedAsync();

        Assert.Equal(output, result.Output.StandardOutput.Single().Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void WithMaxLineLength_InvalidValue_Throws(int maxLineLength)
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(nameof(maxLineLength), () => ProcessWrapper.Create("my-command").WithMaxLineLength(maxLineLength));
    }

    [Fact]
    public async Task WithMaxLineLength_ProcessWritesWithoutLineBreak_ReceivesBoundedLines()
    {
        const int Length = 100_000;
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("powershell.exe")
                .WithArguments("-NoProfile", "-NonInteractive", "-Command", $"[Console]::Out.Write('a' * {Length})");
        }
        else
        {
            command = ProcessWrapper.Create("sh")
                .WithArguments("-c", $"head -c {Length} /dev/zero | tr '\\0' a");
        }

        var lines = new List<string>();
        _ = await command
            .WithMaxLineLength(1000)
            .WithOutputStream(OutputTarget.ToTextDelegate(lines.Add))
            .ExecuteAsync();

        Assert.HasCount(Length / 1000, lines);
        Assert.DoesNotContain(lines, line => line.Length != 1000);
        Assert.Equal(new string('a', Length), string.Concat(lines));
    }

    [Theory]
    [InlineData("run.bat", true)]
    [InlineData("run.cmd", true)]
    [InlineData("RUN.CMD", true)]
    [InlineData(@"C:\scripts\run.Bat", true)]
    [InlineData(@"""C:\my scripts\run.cmd""", true)]
    [InlineData("run.bat.", true)]
    [InlineData("run.cmd . .", true)]
    [InlineData(" run.bat ", true)]
    [InlineData(@"C:\PROGRA~1\RUNCMD~1.CMD", true)] // 8.3 name: Windows decides from the name it is given, even for run.cmdx
    [InlineData("run", false)]
    [InlineData("run.exe", false)]
    [InlineData("run.bat.exe", false)]
    [InlineData("run.batch", false)]
    [InlineData("run.cmd\\", false)]
    [InlineData("bat", false)]
    public void WindowsBatchFile_IsBatchFile(string fileName, bool expected)
    {
        Assert.Equal(expected, WindowsBatchFile.IsBatchFile(fileName));
    }

    [Theory]
    [InlineData(new string[] { }, "")]
    [InlineData(new[] { "install", "@scope/package", "--save-dev", "a.b:c?d#e$f*g+h_i\\j" }, @" install @scope/package --save-dev a.b:c?d#e$f*g+h_i\j")]
    [InlineData(new[] { "" }, @" """"")]
    [InlineData(new[] { "a b" }, @" ""a b""")]
    [InlineData(new[] { "x&calc.exe" }, @" ""x&calc.exe""")]
    [InlineData(new[] { "\"&calc.exe" }, @" """"""&calc.exe""")]
    [InlineData(new[] { "a|b", "a<b", "a>b", "a^b", "(a)" }, @" ""a|b"" ""a<b"" ""a>b"" ""a^b"" ""(a)""")]
    [InlineData(new[] { "!PATH!" }, @" ""!PATH!""")]
    [InlineData(new[] { "%PATH%" }, @" ""%%cd:~,%PATH%%cd:~,%""")]
    [InlineData(new[] { "100%" }, @" ""100%%cd:~,%""")]
    [InlineData(new[] { "a,b;c=d" }, @" ""a,b;c=d""")]
    [InlineData(new[] { @"C:\dir\" }, @" ""C:\dir\\""")]
    [InlineData(new[] { @"a\""b" }, @" ""a\\""""b""")]
    [InlineData(new[] { @"a\\b" }, @" a\\b")]
    [InlineData(new[] { "caf\u00e9" }, " \"caf\u00e9\"")]
    [InlineData(new[] { "a\tb" }, " \"a\tb\"")]
    public void WindowsBatchFile_GetCommandProcessorArguments(string[] arguments, string expectedArguments)
    {
        var result = WindowsBatchFile.GetCommandProcessorArguments(@"C:\scripts\run.cmd", arguments);

        Assert.Equal(@"/d /e:on /v:off /s /c """"C:\scripts\run.cmd""" + expectedArguments + @"""", result);
    }

    [Theory]
    [InlineData(@" ""C:\my scripts\run.cmd"" ", @"""C:\my scripts\run.cmd""")]
    [InlineData("run.cmd. . ", @"""run.cmd""")]
    [InlineData(@"C:\a&b^c!d(1)\run.cmd", @"""C:\a&b^c!d(1)\run.cmd""")]
    [InlineData(@"C:\100%\%USERNAME%\run.cmd", @"""C:\100%%cd:~,%\%%cd:~,%USERNAME%%cd:~,%\run.cmd""")]
    public void WindowsBatchFile_GetCommandProcessorArguments_Path(string path, string expectedPath)
    {
        var result = WindowsBatchFile.GetCommandProcessorArguments(path, ["a"]);

        Assert.Equal(@"/d /e:on /v:off /s /c """ + expectedPath + @" a""", result);
    }

    [Theory]
    [InlineData("a\nb")]
    [InlineData("a\rb")]
    [InlineData("a\r\nb")]
    [InlineData("a\0b")]
    public void WindowsBatchFile_GetCommandProcessorArguments_ArgumentCannotBeEscaped_Throws(string argument)
    {
        var exception = Assert.Throws<ArgumentException>("arguments", () => WindowsBatchFile.GetCommandProcessorArguments(@"C:\scripts\run.cmd", ["valid", argument]));

        Assert.Contains("index 1", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(@"C:\a""b\run.cmd")]
    [InlineData("C:\\a\nb\\run.cmd")]
    [InlineData(@"C:\scripts\")]
    [InlineData(@"C:\scripts\..")]
    [InlineData("")]
    [InlineData(@"""""")]
    public void WindowsBatchFile_GetCommandProcessorArguments_InvalidPath_Throws(string path)
    {
        _ = Assert.Throws<ArgumentException>("batchFilePath", () => WindowsBatchFile.GetCommandProcessorArguments(path, []));
    }

    [Fact]
    public void WindowsBatchFile_ApplyTo_DoesNotChangeOtherFiles()
    {
        var startInfo = new ProcessStartInfo("run.exe") { UseShellExecute = false };
        startInfo.ArgumentList.Add("a&b");

        WindowsBatchFile.ApplyTo(startInfo);

        Assert.Equal("run.exe", startInfo.FileName);
        Assert.Equal(new[] { "a&b" }, startInfo.ArgumentList);
    }

    [Fact]
    public void WindowsBatchFile_ApplyTo_BatchFile()
    {
        var startInfo = new ProcessStartInfo(@"C:\scripts\run.cmd") { UseShellExecute = false };
        startInfo.ArgumentList.Add("a&b");

        WindowsBatchFile.ApplyTo(startInfo);

        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), startInfo.FileName);
            Assert.Empty(startInfo.ArgumentList);
            Assert.Equal(@"/d /e:on /v:off /s /c """"C:\scripts\run.cmd"" ""a&b""""", startInfo.Arguments);
        }
        else
        {
            // Other operating systems do not run a .cmd file through cmd.exe
            Assert.Equal(@"C:\scripts\run.cmd", startInfo.FileName);
            Assert.Equal(new[] { "a&b" }, startInfo.ArgumentList);
        }
    }

    [Fact]
    public void WindowsBatchFile_ApplyTo_RawArguments_AreNotChanged()
    {
        var startInfo = new ProcessStartInfo(@"C:\scripts\run.cmd", "a&b") { UseShellExecute = false };

        WindowsBatchFile.ApplyTo(startInfo);

        Assert.Equal(@"C:\scripts\run.cmd", startInfo.FileName);
        Assert.Equal("a&b", startInfo.Arguments);
    }

    [Fact]
    public void WindowsBatchFile_ApplyTo_UseShellExecuteWithArguments_Throws()
    {
        var startInfo = new ProcessStartInfo(@"C:\scripts\run.cmd") { UseShellExecute = true };
        startInfo.ArgumentList.Add("a&b");

        if (OperatingSystem.IsWindows())
        {
            _ = Assert.Throws<InvalidOperationException>(() => WindowsBatchFile.ApplyTo(startInfo));
        }
        else
        {
            WindowsBatchFile.ApplyTo(startInfo);
            Assert.Equal(new[] { "a&b" }, startInfo.ArgumentList);
        }
    }

    [Fact]
    public void WindowsBatchFile_ApplyTo_UseShellExecuteWithoutArguments_IsNotChanged()
    {
        var startInfo = new ProcessStartInfo(@"C:\scripts\run.cmd") { UseShellExecute = true };

        WindowsBatchFile.ApplyTo(startInfo);

        Assert.Equal(@"C:\scripts\run.cmd", startInfo.FileName);
        Assert.Empty(startInfo.ArgumentList);
        Assert.Equal("", startInfo.Arguments);
    }

    public static TheoryData<string[]> BatchFileArguments => new()
    {
        { ["x&echo INJECTED"] },
        { ["\"&echo INJECTED"] },
        { ["\"&echo INJECTED&\""] },
        { ["x|echo INJECTED"] },
        { ["x>injected.txt"] },
        { ["x<injected.txt"] },
        { ["x^&echo INJECTED"] },
        { ["(echo INJECTED)"] },
        { ["%PATH%", "%TEST_BATCH_VAR%", "100%", "%%", "%"] },
        { ["!PATH!", "!TEST_BATCH_VAR!", "!"] },
        { ["a b", "", " ", "a\tb", "a,b;c=d"] },
        { ["@scope/package", "--option=value", "C:\\dir\\file.txt"] },
        { ["a\"b", "\"\"", "\\\"", "a\\\"b", "C:\\dir\\", "C:\\dir\\\\"] },
        { ["\u00e9\u20ac\ud83d\ude00", "%\u00e9%", "\u00a0", "\u0001\u001a&echo INJECTED"] },
        { ["\" \"&echo INJECTED&\" \""] },
        { ["%cd:~,%", "%cd%", "%~dp0", "%1", "%*"] },
    };

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [MemberData(nameof(BatchFileArguments))]
    public async Task ExecuteBufferedAsync_BatchFile_ArgumentsArriveUnchanged(string[] arguments)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = CreateArgumentsBatchFile(temporaryDirectory);

        var result = await ProcessWrapper.Create(batchFilePath)
            .WithArguments(arguments)
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .WithEnvironmentVariables(env => env.Set("TEST_BATCH_VAR", "expanded"))
            .ExecuteBufferedAsync();

        AssertBatchFileOutput(temporaryDirectory, arguments, result.Output.StandardOutput.Select(line => line.Text).ToArray());
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [MemberData(nameof(BatchFileArguments))]
    public async Task ExecuteBufferedAsync_BatchFileForwardsArgumentsToProgram_ProgramReceivesArgumentsUnchanged(string[] arguments)
    {
        // A batch file such as npm.cmd passes %* to a program, which splits its command line with the rules of the C runtime.
        // PowerShell 7 is a .NET program: its arguments come from the C runtime, and the script prints each of them.
        var pwsh = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(directory => Path.Combine(directory, "pwsh.exe"))
            .FirstOrDefault(File.Exists);
        global::Xunit.Assert.SkipWhen(pwsh is null, "PowerShell 7 (pwsh) is not installed.");

        using var temporaryDirectory = TemporaryDirectory.Create();
        _ = temporaryDirectory.CreateTextFile("print-arguments.ps1", "foreach ($argument in $args) { [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($argument)) }");
        var batchFilePath = temporaryDirectory.CreateTextFile("forward-arguments.cmd", $"""
            @echo off
            "{pwsh}" -NoLogo -NoProfile -NonInteractive -File "%~dp0print-arguments.ps1" %*
            """).Value;

        var result = await ProcessWrapper.Create(batchFilePath)
            .WithArguments(arguments)
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .WithEnvironmentVariables(env => env.Set("TEST_BATCH_VAR", "expanded"))
            .ExecuteBufferedAsync();

        var receivedArguments = result.Output.StandardOutput.Select(line => Encoding.UTF8.GetString(Convert.FromBase64String(line.Text))).ToArray();
        Assert.Equal(arguments, receivedArguments);
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("a&b^c!d(1)%TEST_BATCH_VAR%e")]
    [InlineData("a;b,c=d %%")]
    public async Task ExecuteBufferedAsync_BatchFileInDirectoryWithMetacharacters_ArgumentsArriveUnchanged(string directoryName)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = temporaryDirectory.CreateTextFile(Path.Combine(directoryName, "print-arguments.cmd"), CreateArgumentsBatchFileContent()).Value;
        string[] arguments = ["x&echo INJECTED", "%TEST_BATCH_VAR%"];

        var result = await ProcessWrapper.Create(batchFilePath)
            .WithArguments(arguments)
            .WithEnvironmentVariables(env => env.Set("TEST_BATCH_VAR", "expanded"))
            .ExecuteBufferedAsync();

        AssertBatchFileOutput(temporaryDirectory, arguments, result.Output.StandardOutput.Select(line => line.Text).ToArray());
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteBufferedAsync_BatchFileWithTrailingDot_ArgumentsArriveUnchanged()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = CreateArgumentsBatchFile(temporaryDirectory);
        string[] arguments = ["\"&echo INJECTED"];

        // Windows ignores the trailing dots and spaces, so it would run the file through cmd.exe too
        var result = await ProcessWrapper.Create(batchFilePath + ". ")
            .WithArguments(arguments)
            .ExecuteBufferedAsync();

        AssertBatchFileOutput(temporaryDirectory, arguments, result.Output.StandardOutput.Select(line => line.Text).ToArray());
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteBufferedAsync_BatchFileFoundFromPathExt_ArgumentsArriveUnchanged()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        _ = CreateArgumentsBatchFile(temporaryDirectory);
        string[] arguments = ["x&echo INJECTED", "\"&echo INJECTED", "%PATH%"];

        // The bare name resolves to print-arguments.cmd through PATHEXT, as "npm" resolves to "npm.cmd"
        var result = await ProcessWrapper.Create("print-arguments")
            .WithArguments(arguments)
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .WithSearchWorkingDirectory()
            .ExecuteBufferedAsync();

        AssertBatchFileOutput(temporaryDirectory, arguments, result.Output.StandardOutput.Select(line => line.Text).ToArray());
    }

    [Theory, RunIf(TestOperatingSystems.Windows)]
    [InlineData("a\nb")]
    [InlineData("a\r\nb")]
    [InlineData("a\0b")]
    public async Task ExecuteBufferedAsync_BatchFile_ArgumentCannotBeEscaped_Throws(string argument)
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = CreateArgumentsBatchFile(temporaryDirectory);

        _ = await Assert.ThrowsAsync<ArgumentException>("arguments", async () => await ProcessWrapper.Create(batchFilePath)
            .WithArguments(argument)
            .ExecuteBufferedAsync());
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteBufferedAsync_BatchFile_ReportsTheBatchFile()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = CreateArgumentsBatchFile(temporaryDirectory);

        var command = ProcessWrapper.Create(batchFilePath).WithArguments("a&b");
        var result = await command.ExecuteBufferedAsync();

        // The logs show the batch file and its arguments, not the command line of cmd.exe
        Assert.Equal(CommandLineBuilder.WindowsQuotedArgument(batchFilePath) + @" a&b", command.ToString());
        Assert.Contains(batchFilePath, result.ToString(), StringComparison.Ordinal);
    }

#if NET11_0_OR_GREATER
    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task StartAndForget_BatchFile_ArgumentsArriveUnchanged()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var outputPath = Path.Combine(temporaryDirectory.FullPath.Value, "output.txt");
        var batchFilePath = temporaryDirectory.CreateTextFile("start-and-forget.cmd", "@echo off\r\n>\"%~dp0output.tmp\" echo(%*\r\nmove /y \"%~dp0output.tmp\" \"%~dp0output.txt\" >nul\r\n").Value;
        string[] arguments = ["x&echo INJECTED>\"%~dp0injected.txt\"", "\"&echo INJECTED>\"%~dp0injected.txt\"", "%PATH%"];

        var processId = ProcessWrapper.Create(batchFilePath)
            .WithArguments(arguments)
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .StartAndForget();

        Assert.True(processId > 0);
        var output = await WaitForFileTextAsync(outputPath);
        Assert.Equal(arguments, ParseCommandLineArguments(output.TrimEnd('\r', '\n')));
        Assert.False(File.Exists(Path.Combine(temporaryDirectory.FullPath.Value, "injected.txt")));
    }
#endif

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteBufferedAsync_BatchFileShortName_ArgumentsArriveUnchanged()
    {
        const string FileName = "print-arguments-with-a-long-name.cmd";
        using var temporaryDirectory = TemporaryDirectory.Create();
        var shortPath = GetShortPath(temporaryDirectory.CreateTextFile(FileName, CreateArgumentsBatchFileContent()).Value);
        string[] arguments = ["x&echo INJECTED", "\"&echo INJECTED", "x>injected.txt", "%TEST_BATCH_VAR%"];

        var result = await ProcessWrapper.Create(shortPath)
            .WithArguments(arguments)
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .WithEnvironmentVariables(env => env.Set("TEST_BATCH_VAR", "expanded"))
            .ExecuteBufferedAsync();

        AssertBatchFileOutput(temporaryDirectory, arguments, result.Output.StandardOutput.Select(line => line.Text).ToArray(), FileName);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteAsync_BatchFileWithUseShellExecute_Throws()
    {
        using var temporaryDirectory = TemporaryDirectory.Create();
        var batchFilePath = CreateArgumentsBatchFile(temporaryDirectory);

        // The shell would run the batch file through cmd.exe with the command line as it is. Process.Start also refuses
        // UseShellExecute because ProcessWrapper sets the environment variables, so the message tells which check failed.
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await ProcessWrapper.Create(batchFilePath)
            .WithArguments("x>injected.txt")
            .WithWorkingDirectory(temporaryDirectory.FullPath.Value)
            .WithInterceptor(new UseShellExecuteInterceptor())
            .ExecuteAsync());

        Assert.Contains("cannot be started with UseShellExecute and an argument list", exception.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(temporaryDirectory.FullPath.Value, "injected.txt")));
    }

    // cmd.exe gives the 8.3 name of a file with %~s, or the long name when the volume does not create 8.3 names
    private static string GetShortPath(string path)
    {
        var shortPath = GetShortPathCore(path);
        global::Xunit.Assert.SkipWhen(string.Equals(shortPath, path, StringComparison.OrdinalIgnoreCase), "The volume of the temporary directory does not create 8.3 names.");
        return shortPath;
    }

    private static string GetShortPathCore(string path)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /c for %I in (\"{path}\") do @echo %~sI")
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };

        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output.Trim();
    }

    // Prints %~1 when there is one argument, then %*. They are copied to variables and printed with the delayed expansion, so
    // that the batch file itself does not run the metacharacters they contain.
    private static string CreateArgumentsBatchFile(TemporaryDirectory temporaryDirectory)
    {
        return temporaryDirectory.CreateTextFile("print-arguments.cmd", CreateArgumentsBatchFileContent()).Value;
    }

    private static string CreateArgumentsBatchFileContent()
    {
        return """
            @echo off
            setlocal DisableDelayedExpansion
            set "FIRST_ARGUMENT=%~1"
            set ALL_ARGUMENTS=%*
            setlocal EnableDelayedExpansion
            echo(first=!FIRST_ARGUMENT!
            echo(all=!ALL_ARGUMENTS!

            """.ReplaceLineEndings("\r\n");
    }

    private static void AssertBatchFileOutput(TemporaryDirectory temporaryDirectory, string[] arguments, string[] output, string batchFileName = "print-arguments.cmd")
    {
        // An injected command would print more lines or create a file
        Assert.HasCount(2, output);
        Assert.DoesNotContain(Directory.GetFiles(temporaryDirectory.FullPath.Value, "*", SearchOption.AllDirectories).Select(Path.GetFileName), name => name != batchFileName);

        // %~1 removes the quotes around the argument. A quote stays doubled, as do the backslashes before it or at the end.
        Assert.StartsWith("first=", output[0], StringComparison.Ordinal);
        if (arguments[0].IndexOfAny(['"', '\\']) < 0)
        {
            Assert.Equal(arguments[0], output[0]["first=".Length..]);
        }

        // A program that receives %* reads the original arguments
        Assert.StartsWith("all=", output[1], StringComparison.Ordinal);
        Assert.Equal(arguments, ParseCommandLineArguments(output[1]["all=".Length..]));
    }

    // Splits a command line as the C runtime of Windows (UCRT) does for the arguments of main
    private static List<string> ParseCommandLineArguments(string commandLine)
    {
        var result = new List<string>();
        var index = 0;
        while (true)
        {
            while (index < commandLine.Length && commandLine[index] is ' ' or '\t')
            {
                index++;
            }

            if (index == commandLine.Length)
                return result;

            var argument = new StringBuilder();
            var inQuotes = false;
            while (true)
            {
                var backslashes = 0;
                while (index < commandLine.Length && commandLine[index] is '\\')
                {
                    index++;
                    backslashes++;
                }

                var copyCharacter = true;
                if (index < commandLine.Length && commandLine[index] is '"')
                {
                    if (backslashes % 2 == 0)
                    {
                        if (inQuotes && index + 1 < commandLine.Length && commandLine[index + 1] is '"')
                        {
                            index++;
                        }
                        else
                        {
                            copyCharacter = false;
                            inQuotes = !inQuotes;
                        }
                    }

                    backslashes /= 2;
                }

                argument.Append('\\', backslashes);
                if (index == commandLine.Length || (!inQuotes && commandLine[index] is ' ' or '\t'))
                    break;

                if (copyCharacter)
                {
                    argument.Append(commandLine[index]);
                }

                index++;
            }

            result.Add(argument.ToString());
        }
    }

    [Fact]
    public void ProcessPipe_WithInvalidMaxBufferSize_Throws()
    {
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessPipe(0));
        _ = Assert.Throws<ArgumentOutOfRangeException>(() => new ProcessPipe(-1));
    }

    [Fact]
    public void ExecuteAsync_WithInvalidCpuLimit_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = CreateEchoCommand("test")
                .WithLimits(new ProcessLimits { CpuPercentage = 0 })
                .ExecuteAsync();
        });
    }

    [Fact]
    public void ExecuteAsync_WithInvalidMemoryLimit_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = CreateEchoCommand("test")
                .WithLimits(new ProcessLimits { MemoryLimitInBytes = -1 })
                .ExecuteAsync();
        });
    }

    [Fact]
    public void ExecuteAsync_WithInvalidProcessCountLimit_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            _ = CreateEchoCommand("test")
                .WithLimits(new ProcessLimits { ProcessCountLimit = 0 })
                .ExecuteAsync();
        });
    }

    [Fact]
    public void ExecuteAsync_WithUnsupportedPlatformSpecificConfiguration_Throws()
    {
        if (OperatingSystem.IsWindows())
        {
            Assert.Throws<PlatformNotSupportedException>(() =>
            {
                _ = CreateEchoCommand("test")
                    .WithLinuxControlGroup(_ => { })
                    .ExecuteAsync();
            });

            return;
        }

        if (OperatingSystem.IsLinux())
        {
            Assert.Throws<PlatformNotSupportedException>(() =>
            {
                _ = CreateEchoCommand("test")
                    .WithWindowsJobObject(_ => { })
                    .ExecuteAsync();
            });

            return;
        }

        Assert.Throws<PlatformNotSupportedException>(() =>
        {
            _ = CreateEchoCommand("test")
                .WithLimits(new ProcessLimits { CpuPercentage = 10 })
                .ExecuteAsync();
        });
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteAsync_WindowsJobObjectSetLimits_KeepsProcessLimits()
    {
        var (limits, cpuRate) = await GetWindowsJobObjectLimits(
            limits =>
            {
                limits.CpuPercentage = 50;
                limits.MemoryLimitInBytes = 512L * 1024 * 1024;
                limits.ProcessCountLimit = 20;
            },
            job => job.SetLimits(new JobObjectLimits { Flags = JobObjectLimitFlags.KillOnJobClose }));

        Assert.Equal(JobObjectLimitFlags.KillOnJobClose, limits.Flags);
        Assert.Equal((nuint)(512L * 1024 * 1024), limits.JobMemoryLimit);
        Assert.Equal(20u, limits.ActiveProcessLimit);
        Assert.Equal(JobObjectCpuRateControlMode.HardCap, cpuRate.Mode);
        Assert.Equal(5_000, cpuRate.Rate);
    }

    [Fact, RunIf(TestOperatingSystems.Windows)]
    public async Task ExecuteAsync_WindowsJobObjectSetsSameLimits_KeepsJobObjectLimits()
    {
        var (limits, cpuRate) = await GetWindowsJobObjectLimits(
            limits =>
            {
                limits.CpuPercentage = 50;
                limits.MemoryLimitInBytes = 512L * 1024 * 1024;
                limits.ProcessCountLimit = 20;
            },
            job =>
            {
                job.SetLimits(new JobObjectLimits
                {
                    ActiveProcessLimit = 10,
                    JobMemoryLimit = 256 * 1024 * 1024,
                    ProcessMemoryLimit = 128 * 1024 * 1024,
                });
                job.SetCpuRateHardCap(2_000);
            });

        Assert.Equal((JobObjectLimitFlags)0, limits.Flags);
        Assert.Equal((nuint)(256 * 1024 * 1024), limits.JobMemoryLimit);
        Assert.Equal((nuint)(128 * 1024 * 1024), limits.ProcessMemoryLimit);
        Assert.Equal(10u, limits.ActiveProcessLimit);
        Assert.Equal(JobObjectCpuRateControlMode.HardCap, cpuRate.Mode);
        Assert.Equal(2_000, cpuRate.Rate);
    }

    // Reads the limits of the job object while the process runs: the job object is disposed once the process exits
    [SupportedOSPlatform("windows5.1.2600")]
    private static async Task<(JobObjectLimits Limits, JobObjectCpuHardCap CpuRate)> GetWindowsJobObjectLimits(Action<ProcessLimits> configureLimits, Action<JobObject> configureJobObject)
    {
        JobObject? jobObject = null;
        var process = ProcessWrapper.Create("ping.exe")
            .WithArguments("127.0.0.1", "-n", "100")
            .WithValidation(ProcessValidationMode.None)
            .WithLimits(configureLimits)
            .WithWindowsJobObject(job =>
            {
                configureJobObject(job);
                jobObject = job;
            })
            .ExecuteAsync();

        try
        {
            Assert.NotNull(jobObject);
            return (jobObject.GetLimits(), jobObject.GetCpuRateHardCap());
        }
        finally
        {
            process.Kill();
            _ = await process;
        }
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsProcessId()
    {
        var process = CreateEchoCommand("test")
            .ExecuteAsync();

        await process;

        Assert.True(process.ProcessId > 0);
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentAwait_ReturnsSameResultInstance()
    {
        var process = CreateEchoCommand("test")
            .ExecuteAsync();

        using var gate = new ManualResetEventSlim(initialState: false);
        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(async () =>
            {
                gate.Wait();
                return await process;
            }))
            .ToArray();

        gate.Set();
        var results = await Task.WhenAll(tasks);

        var firstResult = results[0];
        Assert.All(results, result => Assert.Same(firstResult, result));
    }

    [Fact]
    public async Task ExecuteAsync_ReleasesHandleAfterExitWithoutAwait()
    {
        var process = CreateEchoCommand("test")
            .ExecuteAsync();

        var stopwatch = Stopwatch.StartNew();
        while (process.UnsafeGetProcessHandle() is not null)
        {
            await Task.Delay(50);
            Assert.False(stopwatch.Elapsed > TimeSpan.FromSeconds(10));
        }

        Assert.Null(process.UnsafeGetProcessHandle());
    }

    [Fact]
    public async Task ExecuteAsync_Kill()
    {
        ProcessWrapper command;
        if (OperatingSystem.IsWindows())
        {
            command = ProcessWrapper.Create("ping.exe")
                .WithArguments("127.0.0.1", "-n", "100");
        }
        else
        {
            command = ProcessWrapper.Create("ping")
                .WithArguments("127.0.0.1", "-c", "100");
        }

        var process = command
            .WithValidation(ProcessValidationMode.None)
            .ExecuteAsync();

        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            var processes = Process.GetProcesses();
            if (processes.Any(p => p.ProcessName.Contains("ping", StringComparison.OrdinalIgnoreCase)))
                break;

            await Task.Delay(100);
            Assert.False(stopwatch.Elapsed > TimeSpan.FromSeconds(10));
        }

        process.Kill(entireProcessTree: false);
        process.Kill();

        var processResult = await process;
        Assert.True(processResult.ProcessId > 0);
    }

    [Fact]
    public void DefaultProcessFactory_SetNull_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProcessWrapper.DefaultProcessFactory = null!);
    }

    [Fact]
    public void WithProcessFactory_SetNull_Throws()
    {
        var command = ProcessWrapper.Create("dotnet");
        _ = Assert.Throws<ArgumentNullException>(() => command.WithProcessFactory(null!));
    }

    [Fact]
    public void AddInterceptor_SetNull_Throws()
    {
        _ = Assert.Throws<ArgumentNullException>(() => ProcessWrapper.AddInterceptor((IProcessWrapperInterceptor)null!));
        _ = Assert.Throws<ArgumentNullException>(() => ProcessWrapper.AddInterceptor((IProcessStartInfoInterceptor)null!));
    }

    [Fact]
    public void WithInterceptor_SetNull_Throws()
    {
        var command = ProcessWrapper.Create("dotnet");
        _ = Assert.Throws<ArgumentNullException>(() => command.WithInterceptor((IProcessWrapperInterceptor)null!));
        _ = Assert.Throws<ArgumentNullException>(() => command.WithInterceptor((IProcessStartInfoInterceptor)null!));
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_UsesCustomProcessFactory()
    {
        using var fakeProcess = FakeProcess.Create(0, outputText: "intercepted output\n", errorText: "");
        var createdProcesses = new List<CreatedProcessInfo>();
        var fakeFactory = new FakeProcessFactory(startInfo =>
        {
            createdProcesses.Add(new CreatedProcessInfo(startInfo.FileName, startInfo.WorkingDirectory, [.. startInfo.ArgumentList]));
            return fakeProcess;
        });

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var processResult = await CreateEchoCommand("ignored")
                .ExecuteBufferedAsync();

            Assert.Equal("intercepted output", processResult.Output.StandardOutput.First().Text);
            Assert.Single(createdProcesses);
            var expectedCommandLine = ProcessWrapper.Create(createdProcesses[0].FileName).ToString();
            Assert.Equal($"{expectedCommandLine} (ExitCode: {processResult.ExitCode})", processResult.ToString());
            Assert.DoesNotContain("ignored", processResult.ToString());
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteAsync_WithCustomProcessFactory_CancellationKillsProcess()
    {
        var fakeProcess = FakeProcess.CreatePending(0);
        var fakeFactory = new FakeProcessFactory(fakeProcess);

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            using var cts = new CancellationTokenSource();
            var process = CreateEchoCommand("ignored")
                .WithValidation(ProcessValidationMode.None)
                .ExecuteAsync(cts.Token);

            cts.Cancel();

            _ = await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await process);
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithPipeOperator_UsesCustomProcessFactory()
    {
        var downstreamProcess = FakeProcess.Create(0, outputText: "final output\n", errorText: "");
        var upstreamProcess = FakeProcess.Create(0, outputText: "hello from custom pipe\n", errorText: "");
        var fakeFactory = new FakeProcessFactory(downstreamProcess, upstreamProcess);

        await RunWithDefaultProcessFactoryAsync(fakeFactory, async () =>
        {
            var processResult = await (CreateEchoCommand("ignored") | CreatePassthroughCommand())
                .ExecuteBufferedAsync();

            Assert.Equal("final output", processResult.Output.StandardOutput.First().Text);
            Assert.Contains("hello from custom pipe", downstreamProcess.ReadInputAsText());
        });
    }

    // Swaps the process-wide ProcessWrapper.DefaultProcessFactory, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithInstanceProcessFactory_OverridesGlobalFactory()
    {
        var globalProcess = FakeProcess.Create(0, outputText: "global output\n", errorText: "");
        var instanceProcess = FakeProcess.Create(0, outputText: "instance output\n", errorText: "");
        var globalFactory = new FakeProcessFactory(globalProcess);
        var instanceFactory = new FakeProcessFactory(instanceProcess);

        await RunWithDefaultProcessFactoryAsync(globalFactory, async () =>
        {
            var processResult = await CreateEchoCommand("ignored")
                .WithProcessFactory(instanceFactory)
                .ExecuteBufferedAsync();

            Assert.Equal("instance output", processResult.Output.StandardOutput.First().Text);
        });
    }

    // Registers process-wide ProcessWrapper interceptors, which observe the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithGlobalProcessWrapperInterceptor_Applies()
    {
        await RunWithGlobalInterceptorsAsync(
            callback: async () =>
            {
                var processResult = await CreatePrintEnvironmentVariableCommand("TEST_VAR_48")
                    .ExecuteBufferedAsync();

                Assert.Equal("global-wrapper", processResult.Output.StandardOutput.First().Text);
            },
            processWrapperInterceptor: new WrapperEnvironmentVariableInterceptor("TEST_VAR_48", "global-wrapper"));
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithInstanceProcessWrapperInterceptor_Applies()
    {
        var processResult = await CreatePrintEnvironmentVariableCommand("TEST_VAR_49")
            .WithInterceptor(new WrapperEnvironmentVariableInterceptor("TEST_VAR_49", "instance-wrapper"))
            .ExecuteBufferedAsync();

        Assert.Equal("instance-wrapper", processResult.Output.StandardOutput.First().Text);
    }

    // Registers process-wide ProcessWrapper interceptors, which observe the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithGlobalProcessStartInfoInterceptor_Applies()
    {
        await RunWithGlobalInterceptorsAsync(
            callback: async () =>
            {
                var processResult = await CreatePrintEnvironmentVariableCommand("TEST_VAR_50")
                    .ExecuteBufferedAsync();

                Assert.Equal("global-startinfo", processResult.Output.StandardOutput.First().Text);
            },
            processStartInfoInterceptor: new StartInfoEnvironmentVariableInterceptor("TEST_VAR_50", "global-startinfo"));
    }

    [Fact]
    public async Task ExecuteBufferedAsync_WithInstanceProcessStartInfoInterceptor_Applies()
    {
        var processResult = await CreatePrintEnvironmentVariableCommand("TEST_VAR_51")
            .WithInterceptor(new StartInfoEnvironmentVariableInterceptor("TEST_VAR_51", "instance-startinfo"))
            .ExecuteBufferedAsync();

        Assert.Equal("instance-startinfo", processResult.Output.StandardOutput.First().Text);
    }

    // Registers process-wide ProcessWrapper interceptors, which observe the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_Interceptors_RunInExpectedOrder()
    {
        var events = new List<string>();

        await RunWithGlobalInterceptorsAsync(
            callback: async () =>
            {
                _ = await CreateEchoCommand("test")
                    .WithInterceptor(new RecordingProcessWrapperInterceptor(events, "instance-wrapper"))
                    .WithInterceptor(new RecordingProcessStartInfoInterceptor(events, "instance-startinfo"))
                    .ExecuteBufferedAsync();
            },
            processWrapperInterceptor: new RecordingProcessWrapperInterceptor(events, "global-wrapper"),
            processStartInfoInterceptor: new RecordingProcessStartInfoInterceptor(events, "global-startinfo"));

        Assert.Equal(["global-wrapper", "instance-wrapper", "global-startinfo", "instance-startinfo"], events);
    }

    // Registers process-wide ProcessWrapper interceptors, which observe the processes started by every other test, so it must not run beside any other test
    [Fact(DisableParallelization = true)]
    public async Task ExecuteBufferedAsync_WithPipeOperator_AppliesGlobalProcessStartInfoInterceptorsToEachStage()
    {
        var interceptor = new CountingProcessStartInfoInterceptor();

        await RunWithGlobalInterceptorsAsync(
            callback: async () =>
            {
                _ = await (CreateEchoCommand("hello from operator") | CreatePassthroughCommand())
                    .ExecuteBufferedAsync();
            },
            processStartInfoInterceptor: interceptor);

        Assert.Equal(2, interceptor.Count);
    }

    private static async Task RunWithDefaultProcessFactoryAsync(IProcessFactory processFactory, Func<Task> callback)
    {
        ArgumentNullException.ThrowIfNull(processFactory);
        ArgumentNullException.ThrowIfNull(callback);

        var previousProcessFactory = ProcessWrapper.DefaultProcessFactory;
        ProcessWrapper.DefaultProcessFactory = processFactory;

        try
        {
            await callback();
        }
        finally
        {
            ProcessWrapper.DefaultProcessFactory = previousProcessFactory;
        }
    }

    private static async Task<T> RunWithDefaultProcessFactoryAsync<T>(IProcessFactory processFactory, Func<Task<T>> callback)
    {
        ArgumentNullException.ThrowIfNull(processFactory);
        ArgumentNullException.ThrowIfNull(callback);

        var previousProcessFactory = ProcessWrapper.DefaultProcessFactory;
        ProcessWrapper.DefaultProcessFactory = processFactory;

        try
        {
            return await callback();
        }
        finally
        {
            ProcessWrapper.DefaultProcessFactory = previousProcessFactory;
        }
    }

    private static async Task RunWithGlobalInterceptorsAsync(Func<Task> callback, IProcessWrapperInterceptor? processWrapperInterceptor = null, IProcessStartInfoInterceptor? processStartInfoInterceptor = null)
    {
        ArgumentNullException.ThrowIfNull(callback);

        using var processWrapperInterceptorRegistration = processWrapperInterceptor is null ? null : ProcessWrapper.AddInterceptor(processWrapperInterceptor);
        using var processStartInfoInterceptorRegistration = processStartInfoInterceptor is null ? null : ProcessWrapper.AddInterceptor(processStartInfoInterceptor);
        await callback();
    }

    private static async Task RunWithDefaultLogVerbosityAsync(ProcessLogVerbosity verbosity, Func<Task> callback)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var previousLogVerbosity = ProcessWrapper.DefaultLogVerbosity;
        ProcessWrapper.DefaultLogVerbosity = verbosity;

        try
        {
            await callback();
        }
        finally
        {
            ProcessWrapper.DefaultLogVerbosity = previousLogVerbosity;
        }
    }

    // The scope only reports the activities started by the current test
    private static ScopedActivityListener CreateProcessWrapperActivityListener()
        => new(new ScopedActivityListenerOptions
        {
            SourceNames = ["Meziantou.Framework.ProcessWrapper"],
            SamplingResult = ActivitySamplingResult.AllDataAndRecorded,
        });

    private static ProcessWrapper CreateEchoBase()
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe");
        }

        return ProcessWrapper.Create("echo");
    }

    private static (InputSource Source, string ExpectedOutput) CreateReusableInputSource(TemporaryDirectory temporaryDirectory, string sourceType)
    {
        // Larger than the chunks the input is copied in, so executions that share a reader would split the lines
        var lines = Enumerable.Range(0, 1000).Select(index => "line " + index.ToString("D4", CultureInfo.InvariantCulture)).ToArray();
        var content = string.Join('\n', lines) + "\n";
        var source = sourceType switch
        {
            nameof(InputSource.FromText) => InputSource.FromText(content),
            nameof(InputSource.FromBytes) => InputSource.FromBytes(Encoding.UTF8.GetBytes(content)),
            nameof(InputSource.FromFile) => InputSource.FromFile(temporaryDirectory.CreateTextFile("input.txt", content)),
            _ => throw new ArgumentOutOfRangeException(nameof(sourceType), sourceType, message: null),
        };

        return (source, string.Join('\n', lines));
    }

    private static string GetStandardOutputText(BufferedProcessResult result)
    {
        return string.Join('\n', result.Output.StandardOutput.Select(line => line.Text));
    }

    private static ProcessWrapper CreatePassthroughCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("findstr")
                .WithArguments(".*");
        }

        return ProcessWrapper.Create("cat");
    }

    private static ProcessWrapper CreateEchoCommand(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", $"echo {text}");
        }

        return ProcessWrapper.Create("echo")
            .WithArguments(text);
    }

    private static ProcessWrapper CreateOutputThenFailCommand(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", $"echo {text} & exit /b 42");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"printf '%s\\n' \"{text}\"; exit 42");
    }

    private static ProcessWrapper CreateNoNewlineOutputCommand(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", $"set /p ={text}<nul&exit /b 0");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"printf '%s' \"{text}\"");
    }

    private static ProcessWrapper CreatePrintEnvironmentVariableCommand(string variableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(variableName);

        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", $"echo %{variableName}%");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"echo ${variableName}");
    }

    private static ProcessWrapper CreateLargeOutputCommand(int byteCount)
    {
        var count = byteCount.ToString(CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("powershell.exe")
                .WithArguments(
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-Command",
                    $"[Console]::Out.Write('a' * {count})");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"yes aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa | head -c {count}");
    }

    private static ProcessWrapper CreateExitImmediatelyCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("cmd.exe")
                .WithArguments("/C", "exit /b 0");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", "exit 0");
    }

    /// <summary>Returns a stream that yields a single byte per read, so multi-byte characters are split across reads.</summary>
    private static RestrictedStream CreateSingleByteReadStream(byte[] bytes)
    {
        return new RestrictedStream(new MemoryStream(bytes), new RestrictedStreamOptions
        {
            AllowReading = true,
            AllowSynchronousCalls = true,
            AllowAsynchronousCalls = true,
            MaxReadLength = 1,
        });
    }

    private static ProcessWrapper CreateSingleByteOutputCommand(byte value, bool standardError = false)
    {
        if (OperatingSystem.IsWindows())
        {
            var streamAccessor = standardError ? "StandardError" : "StandardOutput";
            return ProcessWrapper.Create("powershell.exe")
                .WithArguments(
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-Command",
                    $"[Console]::Open{streamAccessor}().Write([byte[]]({value}), 0, 1)");
        }

        var octalValue = Convert.ToString(value, 8).PadLeft(3, '0');
        var redirection = standardError ? " >&2" : "";
        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"printf '\\{octalValue}'{redirection}");
    }

    private static ProcessWrapper CreateInterleavedChunkCommand(int iterations, string outputChunk, string errorChunk)
    {
        var count = iterations.ToString(CultureInfo.InvariantCulture);
        if (OperatingSystem.IsWindows())
        {
            return ProcessWrapper.Create("powershell.exe")
                .WithArguments(
                    "-NoProfile",
                    "-NonInteractive",
                    "-ExecutionPolicy",
                    "Bypass",
                    "-Command",
                    $"for ($i = 0; $i -lt {count}; $i++) {{ [Console]::Out.Write('{outputChunk}'); [Console]::Error.Write('{errorChunk}') }}");
        }

        return ProcessWrapper.Create("sh")
            .WithArguments("-c", $"i=0; while [ $i -lt {count} ]; do printf '{outputChunk}'; printf '{errorChunk}' >&2; i=$((i+1)); done");
    }

    private static string[] GetEchoArguments(string text)
    {
        if (OperatingSystem.IsWindows())
        {
            return ["/C", $"echo {text}"];
        }

        return [text];
    }

    // Executing a file right after writing it races with every process started in parallel: a child forked while the
    // file is still open for writing inherits that handle until it execs its own image, and execve refuses to run a
    // file any process holds open for writing (ETXTBSY, "Text file busy"). Waiting for those children to exec is the
    // only way to close the window, so retry while the file is busy. Any other failure, such as the executable not
    // being found at all, is reported immediately.
    private static async Task<T> ExecuteRetryingOnTextFileBusyAsync<T>(Func<Task<T>> execute)
    {
        const int TextFileBusy = 26;

        var stopwatch = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                return await execute();
            }
            catch (System.ComponentModel.Win32Exception ex) when (!OperatingSystem.IsWindows() && ex.NativeErrorCode is TextFileBusy && stopwatch.Elapsed <= TimeSpan.FromSeconds(30))
            {
                await Task.Delay(50);
            }
        }
    }

    private static string NormalizeWorkingDirectoryPath(string path)
    {
        if (!OperatingSystem.IsWindows() && path.StartsWith("/private/", StringComparison.Ordinal))
        {
            return path["/private".Length..];
        }

        return path;
    }

#if NET11_0_OR_GREATER
    private static async Task<string> WaitForFileTextAsync(string path)
    {
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed <= TimeSpan.FromSeconds(10))
        {
            try
            {
                // The shell creates the file when it opens the redirection, before the command writes to it
                if (File.Exists(path) && await File.ReadAllTextAsync(path) is { Length: > 0 } text)
                {
                    return text;
                }
            }
            catch (IOException)
            {
            }

            await Task.Delay(50);
        }

        throw new TimeoutException($"The file '{path}' was not written.");
    }
#endif

    private sealed class WrapperEnvironmentVariableInterceptor(string variableName, string variableValue) : IProcessWrapperInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            processWrapper.WithEnvironmentVariables(env => env.Set(variableName, variableValue));
        }
    }

    private sealed class UseShellExecuteInterceptor : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            ArgumentNullException.ThrowIfNull(processStartInfo);
            processStartInfo.UseShellExecute = true;
            processStartInfo.RedirectStandardOutput = false;
            processStartInfo.RedirectStandardError = false;
            processStartInfo.RedirectStandardInput = false;
            processStartInfo.WindowStyle = ProcessWindowStyle.Hidden;
        }
    }

    private sealed class StartInfoEnvironmentVariableInterceptor(string variableName, string variableValue) : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            ArgumentNullException.ThrowIfNull(processStartInfo);
            processStartInfo.Environment[variableName] = variableValue;
        }
    }

    private sealed class RecordingProcessWrapperInterceptor(List<string> events, string eventName) : IProcessWrapperInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            events.Add(eventName);
        }
    }

#if NET11_0_OR_GREATER
    private sealed class ValidationProcessWrapperInterceptor(ProcessValidationMode validationMode) : IProcessWrapperInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            processWrapper.WithValidation(validationMode);
        }
    }
#endif

    private sealed class RecordingProcessStartInfoInterceptor(List<string> events, string eventName) : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            ArgumentNullException.ThrowIfNull(processStartInfo);
            events.Add(eventName);
        }
    }

    private sealed class CountingProcessStartInfoInterceptor : IProcessStartInfoInterceptor
    {
        public int Count { get; private set; }

        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            ArgumentNullException.ThrowIfNull(processWrapper);
            ArgumentNullException.ThrowIfNull(processStartInfo);
            Count++;
        }
    }

    /// <summary>A reader that returns one chunk per read, even if the buffer can contain more characters.</summary>
    private sealed class ChunkedTextReader(params string[] chunks) : TextReader
    {
        private int _index;
        private int _position;

        public int ReadCount { get; private set; }

        public override int Read(char[] buffer, int index, int count)
        {
            ReadCount++;
            if (_index == chunks.Length)
                return 0;

            var length = Math.Min(count, chunks[_index].Length - _position);
            chunks[_index].CopyTo(_position, buffer, index, length);
            _position += length;
            if (_position == chunks[_index].Length)
            {
                _index++;
                _position = 0;
            }

            return length;
        }

        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            var chars = new char[buffer.Length];
            var count = Read(chars, 0, chars.Length);
            chars.AsMemory(0, count).CopyTo(buffer);
            return ValueTask.FromResult(count);
        }

        public override string ReadToEnd() => throw new NotSupportedException();

        public override Task<string> ReadToEndAsync() => throw new NotSupportedException();
    }

    /// <summary>A reader that blocks in its asynchronous methods, as the reader of the console does.</summary>
    private sealed class BlockingTextReader(ManualResetEventSlim canRead) : TextReader
    {
        public override ValueTask<int> ReadAsync(Memory<char> buffer, CancellationToken cancellationToken = default)
        {
            canRead.Wait(CancellationToken.None);
            return ValueTask.FromResult(0);
        }
    }

    /// <summary>A stream whose reads complete only when they are canceled.</summary>
    private sealed class PendingReadStream : MemoryStream
    {
        public TaskCompletionSource ReadStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource ReadEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            ReadStarted.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
            finally
            {
                ReadEnded.TrySetResult();
            }
        }
    }

    private sealed class CloseTrackingStream : MemoryStream
    {
        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override void Dispose(bool disposing)
        {
            Closed.TrySetResult();
            base.Dispose(disposing);
        }
    }

    /// <summary>A stream that returns its data, then throws an <see cref="IOException"/>.</summary>
    private sealed class FailingStream(byte[] data) : MemoryStream(data)
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var bytesRead = await base.ReadAsync(buffer, cancellationToken);
            if (bytesRead == 0)
                throw new IOException("source failure");

            return bytesRead;
        }
    }

    private sealed class DisableInputRedirectionInterceptor : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            processStartInfo.RedirectStandardInput = false;
        }
    }

    private sealed class ValidationStartInfoInterceptor(ProcessValidationMode validationMode) : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            processWrapper.WithValidation(validationMode);
        }
    }

    private sealed class SingleProcessFactory(IProcessHandle handle) : IProcessFactory
    {
        public IProcessHandle Create(ProcessStartInfo startInfo) => handle;
    }

    /// <summary>A process that runs until it is killed.</summary>
    private sealed class InputTrackingProcessHandle : IProcessHandle
    {
        private readonly TaskCompletionSource _exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CloseTrackingStream Input { get; } = new();

        public bool WasInputClosedWhenKilled { get; private set; }

        public int Id => 1;

        public bool HasExited => _exited.Task.IsCompleted;

        public int ExitCode => -1;

        public Stream InputStream => Input;

        public Stream OutputStream => Stream.Null;

        public Stream ErrorStream => Stream.Null;

        public Microsoft.Win32.SafeHandles.SafeProcessHandle? SafeProcessHandle => null;

        public bool Start() => true;

        public Task WaitForExitAsync(CancellationToken cancellationToken) => _exited.Task.WaitAsync(cancellationToken);

        public void Kill(bool entireProcessTree = true)
        {
            WasInputClosedWhenKilled = Input.Closed.Task.IsCompleted;
            _exited.TrySetResult();
        }

        public void Dispose()
        {
        }
    }

    private sealed record CreatedProcessInfo(string FileName, string WorkingDirectory, IReadOnlyList<string> Arguments);

    #region ProcessWrapper_InterceptorTypes
    public sealed class SampleProcessWrapperInterceptor : IProcessWrapperInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper)
        {
            // You can inspect/mutate the wrapper instance
            processWrapper.WithEnvironmentVariables(env => env.Set("TRACE_ID", Guid.NewGuid().ToString("N")));
        }
    }

    public sealed class SampleProcessStartInfoInterceptor : IProcessStartInfoInterceptor
    {
        public void Intercept(ProcessWrapper processWrapper, ProcessStartInfo processStartInfo)
        {
            // You can inspect/mutate ProcessStartInfo right before process creation
            Console.WriteLine($"Executing: {processStartInfo.FileName}");
        }
    }
    #endregion
}
