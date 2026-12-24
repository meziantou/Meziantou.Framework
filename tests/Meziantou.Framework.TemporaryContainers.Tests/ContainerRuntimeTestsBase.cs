using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Meziantou.Extensions.Logging.Xunit.v3;
using Meziantou.Framework.TemporaryContainers.Internals;
using Meziantou.Xunit;
using Microsoft.Extensions.Logging;

namespace Meziantou.Framework.TemporaryContainers.Tests;

/// <summary>Integration tests shared by every runtime. One concrete subclass per runtime supplies the runtime to exercise; the whole class is skipped when that runtime is not available.</summary>
public abstract class ContainerRuntimeTestsBase : IAsyncLifetime
{
    private const string LinuxImage = "busybox:1.37";
    private const string PlatformTestImage = "busybox:1.36";
    private const string WindowsImage = "mcr.microsoft.com/windows/servercore:ltsc2022";
    private const string LinuxIndexFilePath = "/www/index.html";
    private const string LinuxTempDirectory = "/tmp";
    private const string WindowsIndexFilePath = "C:/www/index.html";
    private const string WindowsTempDirectory = "C:/Windows/Temp";
    private const string LinuxHttpServerCommand = "mkdir -p /www; printf 'hello from container' > /www/index.html; echo SERVER READY; exec httpd -f -p 8080 -h /www";
    private const string WindowsHttpServerCommand = "$content='hello from container'; New-Item -ItemType Directory -Path C:/www -Force | Out-Null; Set-Content -Path C:/www/index.html -Value $content -NoNewline; $listener=[System.Net.HttpListener]::new(); $listener.Prefixes.Add('http://+:8080/'); $listener.Start(); Write-Output 'SERVER READY'; while ($true) { $context=$listener.GetContext(); $bytes=[System.Text.Encoding]::UTF8.GetBytes($content); $context.Response.ContentLength64=$bytes.Length; $context.Response.OutputStream.Write($bytes, 0, $bytes.Length); $context.Response.OutputStream.Close(); }";

    // A runtime that boots on demand needs a few probes before it answers, but a genuinely missing one must still fail fast enough to be readable.
    private static readonly TimeSpan RuntimeStartupTimeout = TimeSpan.FromMinutes(2);

    // Whether a runtime answers is decided once: waiting for a runtime that never comes up (wslc boots a virtual machine,
    // and the runners sometimes never finish installing it) would otherwise cost that wait in every test of the class.
    private static readonly ConcurrentDictionary<ContainerRuntime, Task<RuntimeAvailabilityResult>> RuntimeAvailability = new();

    private bool _useWindowsContainerImages;

    private bool UseWindowsContainerImages => _useWindowsContainerImages;

    private string ContainerImage => UseWindowsContainerImages ? WindowsImage : LinuxImage;

    private string IndexFilePath => UseWindowsContainerImages ? WindowsIndexFilePath : LinuxIndexFilePath;

    private string TempDirectory => UseWindowsContainerImages ? WindowsTempDirectory : LinuxTempDirectory;

    private string DockerfileName => UseWindowsContainerImages ? "Dockerfile.windows" : "Dockerfile";

    protected ContainerRuntimeTestsBase(ContainerRuntime runtime)
    {
        Runtime = runtime;
    }

    protected ContainerRuntime Runtime { get; }

    /// <summary>Gets a value indicating whether the runtime must be available in the current environment. When it is, an unavailable runtime fails the tests instead of skipping them, so a broken setup cannot silently turn the suite into a no-op.</summary>
    protected virtual bool IsRuntimeRequired => false;

    /// <summary>Checking that the runtime answers is asynchronous, so the skip gate cannot live in the constructor.</summary>
    public async ValueTask InitializeAsync()
    {
        var availability = await RuntimeAvailability.GetOrAdd(Runtime, runtime => IsRuntimeRequired
            ? WaitUntilRuntimeAnswersAsync(runtime)
            : ProbeOnceAsync(runtime));

        if (IsRuntimeRequired)
        {
            global::Xunit.Assert.True(availability.IsAvailable, $"The '{Runtime}' container runtime must be available in this environment, but it did not answer. {availability.Details}");
        }
        else
        {
            global::Xunit.Assert.SkipUnless(availability.IsAvailable, $"The '{Runtime}' container runtime is not available on this system. {availability.Details}");
        }

        _useWindowsContainerImages = DetectUseWindowsContainerImages(Runtime);
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Waits for a required runtime to answer. It can still be starting when the first test of the class runs: wslc boots its WSL virtual machine on demand and the probe fails until it is up, so a single failed probe would report a broken setup for what is only a cold start. The answer is shared by every test of the runtime, so a runtime that never comes up is waited for once.</summary>
    private static async Task<RuntimeAvailabilityResult> WaitUntilRuntimeAnswersAsync(ContainerRuntime runtime)
    {
        var stopwatch = Stopwatch.StartNew();
        var attempts = 0;
        string? firstReason = null;
        while (true)
        {
            attempts++;
            if (await runtime.IsSupportedAsync(CancellationToken.None))
                return new RuntimeAvailabilityResult(IsAvailable: true, Details: null);

            // The first and the last reasons both matter: a runtime can fail differently while it boots and once it is stuck.
            firstReason ??= runtime.UnavailableReason;
            if (stopwatch.Elapsed >= RuntimeStartupTimeout)
            {
                return new RuntimeAvailabilityResult(
                    IsAvailable: false,
                    Details: string.Create(CultureInfo.InvariantCulture, $"{attempts} probes failed in {stopwatch.Elapsed.TotalSeconds:F0} seconds. First failure: {firstReason ?? "unknown"} Last failure: {runtime.UnavailableReason ?? "unknown"}"));
            }

            await Task.Delay(TimeSpan.FromSeconds(1), CancellationToken.None);
        }
    }

    private static async Task<RuntimeAvailabilityResult> ProbeOnceAsync(ContainerRuntime runtime)
    {
        var available = await runtime.IsSupportedAsync(CancellationToken.None);
        return new RuntimeAvailabilityResult(available, available ? null : runtime.UnavailableReason);
    }

    private sealed record RuntimeAvailabilityResult(bool IsAvailable, string? Details);

    private static bool DetectUseWindowsContainerImages(ContainerRuntime runtime)
    {
        if (runtime == ContainerRuntime.AppleContainer || runtime == ContainerRuntime.Wslc)
            return false;

        if (TryGetRuntimeContainerOs(runtime, out var containerOs))
            return string.Equals(containerOs, "windows", StringComparison.OrdinalIgnoreCase);

        return OperatingSystem.IsWindows();
    }

    private static bool TryGetRuntimeContainerOs(ContainerRuntime runtime, out string? os)
    {
        os = null;

        if (!TryGetRuntimeExecutable(runtime, out var executable))
            return false;

        if (!TryRunProbe(executable, ["info", "--format", "json"], out var result) || result.ExitCode != 0)
            return false;

        return TryGetContainerOsFromJson(result.StandardOutput, out os);
    }

    private static bool TryGetRuntimeExecutable(ContainerRuntime runtime, out string executable)
    {
        string? commandName;
        // The Docker API runtime talks to the daemon the docker CLI talks to, so the CLI is what reports its OS.
        if (runtime == ContainerRuntime.Docker || runtime == ContainerRuntime.DockerApi)
        {
            commandName = "docker";
        }
        else if (runtime == ContainerRuntime.Podman)
        {
            commandName = "podman";
        }
        else if (runtime == ContainerRuntime.Wslc)
        {
            commandName = "wslc";
        }
        else
        {
            commandName = null;
        }

        if (commandName is null)
        {
            executable = string.Empty;
            return false;
        }

        return TryFindExecutable(commandName, out executable);
    }

    private static bool TryFindExecutable(string name, out string executable)
    {
        if (Path.IsPathRooted(name) && File.Exists(name))
        {
            executable = string.Empty;
            return false;
        }

        var pathEntries = (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        IEnumerable<string> candidates = [name];

        if (OperatingSystem.IsWindows())
        {
            var extensions = (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE;.CMD;.BAT")
                .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(extension => extension.StartsWith('.', StringComparison.Ordinal) ? extension : "." + extension);

            candidates = [.. candidates, .. extensions.Select(extension => name + extension)];
        }

        foreach (var entry in pathEntries)
        {
            foreach (var candidate in candidates)
            {
                var fullPath = Path.Combine(entry, candidate);
                if (File.Exists(fullPath))
                {
                    executable = fullPath;
                    return true;
                }
            }
        }

        executable = name;
        return true;
    }

    private static bool TryRunProbe(string executable, string[] arguments, out (int ExitCode, string StandardOutput) result)
    {
        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = executable,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            foreach (var argument in arguments)
                process.StartInfo.ArgumentList.Add(argument);

            if (!process.Start())
            {
                result = default;
                return false;
            }

            var standardOutputTask = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(5000))
            {
                process.Kill(entireProcessTree: true);
                result = default;
                return false;
            }

            result = (process.ExitCode, standardOutputTask.GetAwaiter().GetResult());
            return true;
        }
        catch
        {
            result = default;
            return false;
        }
    }

    private static bool TryGetContainerOsFromJson(string json, out string? os)
    {
        try
        {
            using var document = JsonDocument.Parse(json);

            if (TryGetStringProperty(document.RootElement, "OSType", out os))
                return true;

            if (TryGetStringProperty(document.RootElement, "os", out os))
                return true;

            if (document.RootElement.TryGetProperty("host", out var hostElement) && TryGetStringProperty(hostElement, "os", out os))
                return true;
        }
        catch
        {
        }

        os = null;
        return false;
    }

    private static bool TryGetStringProperty(JsonElement element, string propertyName, out string? value)
    {
        if (element.ValueKind is JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind is JsonValueKind.String)
                {
                    value = property.Value.GetString();
                    return !string.IsNullOrEmpty(value);
                }
            }
        }

        value = null;
        return false;
    }

    [Fact]
    public async Task StartAsync_ServesHttpAndReportsReady()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var content = await GetIndexContentAsync(container);
        Assert.Equal("hello from container", content);

        var info = await container.InspectAsync(XunitCancellationToken);
        Assert.Equal(ContainerState.Running, info.State);
        Assert.True(await container.ExistsAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task DockerfileImage_BuildsAndServesHttp()
    {
        var imageDirectory = Path.Combine(AppContext.BaseDirectory, "TestImage");
        var definition = new ContainerDefinition(new DockerfileImage(Path.Combine(imageDirectory, DockerfileName), imageDirectory, DockerfileBuildSettings.Default))
        {
            Runtime = Runtime,
        };
        AddHttpPortBinding(definition);
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
        definition.WaitStrategies.Add(Wait.ForPort(8080));
        definition.Logging.Logger = XUnitLogger.CreateLogger();


        // A session of its own tells the image of this test from the ones the other tests build at the same time.
        var sessionId = Guid.NewGuid().ToString("N");
        definition.Identity = SessionIdentity.Current with { SessionId = sessionId };

        var runtime = await Runtime.GetEffectiveRuntimeAsync(XunitCancellationToken);
        await using (var container = await StartWithRetryAsync(definition))
        {
            var content = await GetIndexContentAsync(container);
            Assert.Equal("hello from container", content);

            if (runtime.SupportsImageCleanup)
                Assert.Contains(await runtime.ListManagedImagesAsync(XunitCancellationToken), image => IsOfSession(image, sessionId));
        }

        // The image was built for the container, so it goes with it rather than piling up after every run.
        if (runtime.SupportsImageCleanup)
            Assert.DoesNotContain(await runtime.ListManagedImagesAsync(XunitCancellationToken), image => IsOfSession(image, sessionId));

        static bool IsOfSession(ManagedResource resource, string sessionId)
            => resource.Labels.TryGetValue(ResourceLabels.SessionId, out var value) && value == sessionId;
    }

    [Fact]
    public async Task DockerfileImage_AppliesTheBuildOptionsAndTheIgnoreFile()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The Dockerfile uses a POSIX shell.");

        using var context = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", """
            FROM busybox:1.38@sha256:fd7dc98638c8e305f4dc34e979f1c0fdfdcaeb0fbf8fcff77ae834b6da3d7e6e AS base
            ARG GREETING=default
            RUN printf '%s' "$GREETING" > /greeting.txt
            COPY . /context/

            FROM base AS broken
            RUN exit 1
            """, XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", "secret.txt\nlogs\n!logs/keep.log\n", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "app.txt", "app", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "secret.txt", "secret", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "logs");
        await File.WriteAllTextAsync(context.FullPath / "logs" / "keep.log", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "logs" / "drop.log", "", XunitCancellationToken);

        var options = new DockerfileBuildOptions { Target = "base" };
        options.BuildArguments.Add("GREETING", "hello from build args");
        var definition = new ContainerDefinition(ImageSource.FromDockerfile(context.FullPath / "Dockerfile", context.FullPath, options))
        {
            Runtime = Runtime,
        };
        definition.Command.AddRange(["sh", "-c", "echo SERVER READY; exec sleep 3600"]);
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
        definition.Logging.Logger = XUnitLogger.CreateLogger();

        await using var container = await StartWithRetryAsync(definition);
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("cat /greeting.txt; echo; cd /context && find . -type f | sort");
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        var lines = exec.StandardOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Assert.Equal("hello from build args", lines[0]);
        Assert.Equal(["./.dockerignore", "./Dockerfile", "./app.txt", "./logs/keep.log"], lines.Skip(1));
    }

    [Fact]
    public async Task Platform_RunsTheVariantOfTheRequestedPlatform()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "Windows images have a single platform.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.Wslc, "wslc cannot choose the platform of a container.");

        // The other variant is the one the machine does not run natively, so the image may already be there for the
        // native platform only. Pulling it points the tag at that variant, so the image is not the one the other tests,
        // which run at the same time on the same daemon, use.
        var (platform, machine) = RuntimeInformation.OSArchitecture is Architecture.Arm64 ? ("linux/amd64", "x86_64") : ("linux/arm64", "aarch64");
        var definition = new ContainerDefinition(PlatformTestImage)
        {
            Runtime = Runtime,
            Platform = platform,
        };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        definition.Command.Add("echo SERVER READY; exec sleep 3600");
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
        definition.Logging.Logger = XUnitLogger.CreateLogger();

        ExecResult exec;
        try
        {
            await using var container = await StartWithRetryAsync(definition);
            exec = await container.ExecAsync(options =>
            {
                options.Command.Add("uname");
                options.Command.Add("-m");
            }, XunitCancellationToken);
        }
        catch (Exception ex) when (ex.ToString().Contains("exec format error", StringComparison.OrdinalIgnoreCase))
        {
            // The image is the right one, but the machine has no emulator (QEMU, Rosetta) to run it.
            global::Xunit.Assert.Skip($"The machine cannot run '{platform}' images.");
            return;
        }

        Assert.Equal(0, exec.ExitCode);
        Assert.Equal(machine, exec.StandardOutput.Trim());
    }

    [Fact]
    public async Task ExecAsync_RunsCommandInContainer()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var exec = await container.ExecAsync(options =>
        {
            if (UseWindowsContainerImages)
            {
                options.Command.Add("powershell");
                options.Command.Add("-NoProfile");
                options.Command.Add("-Command");
                options.Command.Add("Get-Content -Raw C:/www/index.html");
            }
            else
            {
                options.Command.Add("cat");
                options.Command.Add("/www/index.html");
            }
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        Assert.Contains("hello from container", exec.StandardOutput);
    }

    [Fact]
    public async Task GetLogsAsync_StreamsReadyMessage()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var readyLineFound = false;
        var logs = new List<string>();
        using var logsCts = CancellationTokenSource.CreateLinkedTokenSource(XunitCancellationToken);
        logsCts.CancelAfter(TimeSpan.FromSeconds(60));
        try
        {
            await foreach (var log in container.GetLogsAsync(logsCts.Token))
            {
                logs.Add(log.Message);
                if (log.Message.Contains("SERVER READY", StringComparison.Ordinal))
                {
                    readyLineFound = true;
                    break;
                }
            }
        }
        catch (OperationCanceledException) when (!XunitCancellationToken.IsCancellationRequested)
        {
            // The timeout expired. The assertion below reports the logs received so far.
        }

        Assert.True(readyLineFound, "The logs do not contain 'SERVER READY':\n" + string.Join('\n', logs));
    }

    [Fact]
    public async Task GetLogsAsync_SelectsTheEntries()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The test writes to the standard error with a POSIX shell.");

        var definition = new ContainerDefinition(new RegistryImage(ContainerImage))
        {
            Runtime = Runtime,
        };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        // The runtime reads the two streams from two pipes, so an entry of one stream can be recorded after a later entry
        // of the other: the pause keeps the order of the entries known.
        definition.Command.Add("echo err-1 >&2; sleep 1; echo out-1; echo out-2; echo LOGS DONE; exec sleep 3600");
        definition.WaitStrategies.Add(Wait.ForLogMessage("LOGS DONE"));
        await using var container = await StartWithRetryAsync(definition);

        Assert.Equal(["out-2", "LOGS DONE"], await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, Tail = 2 }));
        if (Runtime.LogsSeparateStreams)
        {
            Assert.Equal(["out-1", "out-2", "LOGS DONE"], await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, IncludeStandardError = false }));
            Assert.Equal(["err-1"], await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, IncludeStandardOutput = false }));
        }
        else
        {
            // Returning the entries of the other stream too would silently ignore the option
            Assert.Equal(["err-1", "out-1", "out-2", "LOGS DONE"], await ReadMessagesAsync(new ContainerLogsOptions { Follow = false }));
            await Assert.ThrowsAsync<NotSupportedException>(async () => await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, IncludeStandardError = false }));
            await Assert.ThrowsAsync<NotSupportedException>(async () => await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, IncludeStandardOutput = false }));
        }

        var all = new List<LogEntry>();
        await foreach (var entry in container.GetLogsAsync(new ContainerLogsOptions { Follow = false }, XunitCancellationToken))
            all.Add(entry);

        if (!Runtime.LogsIncludeTimestamps)
        {
            await Assert.ThrowsAsync<NotSupportedException>(async () => await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, Since = DateTimeOffset.UtcNow }));
            return;
        }

        // The runtimes record nanoseconds and the timestamps are rounded to 100 ns, so the bounds are widened by one tick.
        var first = all.Single(entry => entry.Message is "out-1").Timestamp!.Value;
        var last = all.Single(entry => entry.Message is "LOGS DONE").Timestamp!.Value;
        Assert.Equal(["LOGS DONE"], await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, Since = last.AddTicks(-1) }));
        Assert.DoesNotContain("LOGS DONE", await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, Until = first.AddTicks(1) }));
        Assert.Contains("out-1", await ReadMessagesAsync(new ContainerLogsOptions { Follow = false, Until = first.AddTicks(1) }));

        async Task<List<string>> ReadMessagesAsync(ContainerLogsOptions options)
        {
            var messages = new List<string>();
            await foreach (var entry in container.GetLogsAsync(options, XunitCancellationToken))
                messages.Add(entry.Message);

            return messages;
        }
    }

    [Fact]
    public async Task StartAsync_TheWaitDoesNotMatchTheReadyMessageOfTheEarlierRun()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The test uses a POSIX shell.");

        // The container keeps its file system, and its logs, from one run to the next: only the first run is ready.
        var definition = new ContainerDefinition(new RegistryImage(ContainerImage))
        {
            Runtime = Runtime,
            StartupTimeout = TimeSpan.FromSeconds(30),
        };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        definition.Command.Add("if [ -f /tmp/started ]; then echo second run; else touch /tmp/started; echo SERVER READY; fi; exec sleep 3600");
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
        await using var container = await StartWithRetryAsync(definition);

        await container.StopAsync(XunitCancellationToken);
        var exception = await Assert.ThrowsAsync<TimeoutException>(async () => await container.StartAsync(XunitCancellationToken));

        // The timeout reports the logs of the current run only.
        Assert.Contains("second run", exception.Message);
        Assert.DoesNotContain("SERVER READY", exception.Message.Split("did not complete.")[1]);
    }

    [Fact]
    public async Task Files_OpenReadWriteAndCopy()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        await using (var stream = await container.OpenReadAsync(IndexFilePath, XunitCancellationToken))
        using (var reader = new StreamReader(stream))
        {
            Assert.Equal("hello from container", await reader.ReadToEndAsync(XunitCancellationToken));
        }

        var writtenPath = TempDirectory + "/written.txt";
        using (var payload = new MemoryStream(Encoding.UTF8.GetBytes("written content")))
        {
            await container.WriteFileAsync(writtenPath, payload, XunitCancellationToken);
        }

        var writtenExec = await container.ExecAsync(options =>
        {
            if (UseWindowsContainerImages)
            {
                options.Command.Add("powershell");
                options.Command.Add("-NoProfile");
                options.Command.Add("-Command");
                options.Command.Add("Get-Content -Raw " + writtenPath);
            }
            else
            {
                options.Command.Add("cat");
                options.Command.Add("/tmp/written.txt");
            }
        }, XunitCancellationToken);
        Assert.Contains("written content", writtenExec.StandardOutput);

        var localFile = Path.Combine(Path.GetTempPath(), "MezTC-copy-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(localFile, "copied content", XunitCancellationToken);
        try
        {
            var copiedPath = TempDirectory + "/copied.txt";
            await container.CopyToContainerAsync(localFile, copiedPath, XunitCancellationToken);
            var copiedExec = await container.ExecAsync(options =>
            {
                if (UseWindowsContainerImages)
                {
                    options.Command.Add("powershell");
                    options.Command.Add("-NoProfile");
                    options.Command.Add("-Command");
                    options.Command.Add("Get-Content -Raw " + copiedPath);
                }
                else
                {
                    options.Command.Add("cat");
                    options.Command.Add("/tmp/copied.txt");
                }
            }, XunitCancellationToken);
            Assert.Contains("copied content", copiedExec.StandardOutput);
        }
        finally
        {
            File.Delete(localFile);
        }

        var downloaded = Path.Combine(Path.GetTempPath(), "MezTC-download-" + Guid.NewGuid().ToString("N"));
        try
        {
            await container.CopyFromContainerAsync(IndexFilePath, downloaded, XunitCancellationToken);
            Assert.Equal("hello from container", await File.ReadAllTextAsync(downloaded, XunitCancellationToken));
        }
        finally
        {
            File.Delete(downloaded);
        }
    }

    [Fact]
    public async Task Files_WriteAndReadALargeFileFromAStreamOfUnknownLength()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var content = new byte[8 * 1024 * 1024 + 3];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);
        var path = TempDirectory + "/large.bin";

        // A pipe has no length, which the tar archive of the Docker Engine API needs up front.
        var pipe = new System.IO.Pipelines.Pipe();
        var writer = Task.Run(async () =>
        {
            await pipe.Writer.WriteAsync(content, XunitCancellationToken);
            await pipe.Writer.CompleteAsync();
        }, XunitCancellationToken);
        await container.WriteFileAsync(path, pipe.Reader.AsStream(), XunitCancellationToken);
        await writer;

        await using var stream = await container.OpenReadAsync(path, XunitCancellationToken);
        using var result = new MemoryStream();
        await stream.CopyToAsync(result, XunitCancellationToken);
        Assert.Equal(content.Length, result.Length);
        Assert.True(content.AsSpan().SequenceEqual(result.ToArray()), "The content read back differs from the content written.");
    }

    [Fact]
    public async Task Files_ReadAnEmptyFileAndASymbolicLink()
    {
        // The Docker API archives an empty file without content and a link without its target, where 'cat' reads both.
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The files are created with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await ExecShellAsync(container, "mkdir -p /data/sub && : > /data/empty.txt && printf linked > /data/target.txt && ln -s target.txt /data/link.txt && printf nested > /data/sub/nested.txt");

        await using (var empty = await container.OpenReadAsync("/data/empty.txt", XunitCancellationToken))
        {
            Assert.Equal(0, empty.Length);
        }

        await using (var link = await container.OpenReadAsync("/data/link.txt", XunitCancellationToken))
        using (var reader = new StreamReader(link))
        {
            Assert.Equal("linked", await reader.ReadToEndAsync(XunitCancellationToken));
        }

        // apple/container hangs on a copy it cannot complete, and wslc has no copy command at all (the adapter streams a
        // single file), so a directory copy is only exercised elsewhere.
        if (Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc)
            return;

        var downloaded = Path.Combine(Path.GetTempPath(), "MezTC-download-" + Guid.NewGuid().ToString("N"));
        try
        {
            await container.CopyFromContainerAsync("/data", downloaded, XunitCancellationToken);

            Assert.Equal("", await File.ReadAllTextAsync(Path.Combine(downloaded, "empty.txt"), XunitCancellationToken));
            Assert.Equal("nested", await File.ReadAllTextAsync(Path.Combine(downloaded, "sub", "nested.txt"), XunitCancellationToken));
            Assert.Equal("linked", await File.ReadAllTextAsync(Path.Combine(downloaded, "link.txt"), XunitCancellationToken));
        }
        finally
        {
            if (Directory.Exists(downloaded))
                Directory.Delete(downloaded, recursive: true);
        }
    }

    [Fact]
    public async Task Files_CopyToContainerKeepsTheExecutableBit()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The script is run with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files have no executable bit to keep.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var script = Path.Combine(Path.GetTempPath(), "MezTC-script-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(script, "#!/bin/sh\necho executed\n", XunitCancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        try
        {
            await container.CopyToContainerAsync(script, "/tmp/script.sh", XunitCancellationToken);
        }
        finally
        {
            File.Delete(script);
        }

        var exec = await container.ExecAsync(options => options.Command.Add("/tmp/script.sh"), XunitCancellationToken);
        Assert.Equal(0, exec.ExitCode);
        Assert.Contains("executed", exec.StandardOutput);
    }

    [Fact]
    public async Task Environment_ValuesWithSeparatorsReachTheContainer()
    {
        // The values are passed through a file rather than on the command line, and every runtime reads that file its own
        // way: a password holding a separator, a quote or a comment marker must still arrive as it was set.
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The variables are read with a POSIX shell.");

        var definition = CreateHttpServerDefinition();
        definition.Environment.Add("PASSWORD", "Pa;ss=w0rd!");
        definition.Environment.Add("SPACED", " leading and trailing ");
        definition.Environment.Add("HASH", "a#b");
        definition.Environment.Add("QUOTED", "\"quoted\"");
        definition.Environment.Add("MULTILINE", "first\nsecond");

        await using var container = await StartWithRetryAsync(definition);

        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("printf '[%s][%s][%s][%s][%s]' \"$PASSWORD\" \"$SPACED\" \"$HASH\" \"$QUOTED\" \"$MULTILINE\"");
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        Assert.Equal("[Pa;ss=w0rd!][ leading and trailing ][a#b][\"quoted\"][first\nsecond]", exec.StandardOutput.ReplaceLineEndings("\n"));
    }

    [Fact]
    public async Task ExecAsync_SendsTheStandardInputAndKeepsTheCharactersOfTheOutput()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.DockerApi && OperatingSystem.IsWindows(), "A named pipe cannot close the input of the command.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        // Enough text for the daemon to split it into several frames, wherever its reads end.
        var input = string.Concat(Enumerable.Repeat("héllo wörld 🎉\n", 5000));
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("cat");
            options.StandardInput = InputSource.FromText(input);
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        Assert.Equal(input, exec.StandardOutput.ReplaceLineEndings("\n").TrimEnd('\n') + "\n");
    }

    [Fact]
    public async Task ExecAsync_ReportsTheExitCodeOfACommandThatOutlivesItsOutput()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        // The output ends as soon as the command closes it, long before the command exits.
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("exec >&- 2>&-; sleep 1; exit 3");
        }, XunitCancellationToken);

        Assert.Equal(3, exec.ExitCode);
    }

    [Fact]
    public async Task ExecAsync_EnsureSuccessReportsTheStandardError()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("echo boom >&2; exit 3");
        }, XunitCancellationToken);

        var exception = Assert.Throws<ContainerExecException>(() => exec.EnsureSuccess());
        Assert.Equal(3, exception.ExitCode);
        Assert.Contains("boom", exception.Message, StringComparison.Ordinal);
        Assert.Contains("exit 3", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExecAsync_CopiesTheOutputsToStreamsByteForByte()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        // Bytes that are not valid UTF-8, which decoding the output as text would replace.
        using var standardOutput = new MemoryStream();
        using var standardError = new MemoryStream();
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("printf '\\377\\000\\201'; printf '\\376' >&2");
            options.StandardOutput = standardOutput;
            options.StandardError = standardError;
        }, XunitCancellationToken);

        exec.EnsureSuccess();
        Assert.Equal([0xFF, 0x00, 0x81], standardOutput.ToArray());
        Assert.Equal([0xFE], standardError.ToArray());
        Assert.Equal("", exec.StandardOutput);
        Assert.Equal("", exec.StandardError);
    }

    [Fact]
    public async Task ExecAsync_TimesOut()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        await Assert.ThrowsAsync<TimeoutException>(() => container.ExecAsync(options =>
        {
            options.Command.Add("sleep");
            options.Command.Add("60");
            options.Timeout = TimeSpan.FromSeconds(1);
        }, XunitCancellationToken));
    }

    [Fact]
    public async Task ExecAsync_DetachedCommandKeepsRunning()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        if (Runtime == ContainerRuntime.Wslc)
        {
            await Assert.ThrowsAsync<NotSupportedException>(() => container.ExecAsync(options =>
            {
                options.Command.Add("true");
                options.Detach = true;
            }, XunitCancellationToken));
            return;
        }

        // The command runs for a minute: had ExecAsync waited for it, /tmp/done would exist when it returns.
        // No timing threshold, since starting an exec takes seconds on some runtimes.
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("touch /tmp/started; sleep 60; touch /tmp/done");
            options.Detach = true;
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);

        var check = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("for i in $(seq 1 100); do [ -f /tmp/started ] && break; sleep 0.2; done; [ -f /tmp/started ] && [ ! -f /tmp/done ]");
        }, XunitCancellationToken);
        Assert.Equal(0, check.ExitCode);
    }

    [Fact]
    public async Task ExecAsync_RunsInATerminal()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("[ -t 1 ] && echo terminal");
            options.Tty = true;
        }, XunitCancellationToken);

        exec.EnsureSuccess();
        Assert.Contains("terminal", exec.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WaitForPort_WaitsForTheServiceRatherThanThePortForwarder()
    {
        // The port forwarders of the runtimes accept a connection before anything listens in the container.
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer, "The published port is not reachable from the host with apple/container.");
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The server is started with a POSIX shell.");

        var definition = new ContainerDefinition(new RegistryImage(ContainerImage)) { Runtime = Runtime };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        definition.Command.Add("sleep 3; mkdir -p /www; printf 'hello from container' > /www/index.html; exec httpd -f -p 8080 -h /www");
        AddHttpPortBinding(definition);
        definition.WaitStrategies.Add(Wait.ForPort(8080));
        definition.Logging.Logger = XUnitLogger.CreateLogger();

        await using var container = await StartWithRetryAsync(definition);

        Assert.Equal("127.0.0.1", container.GetHostAddress(8080));
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Assert.Equal("hello from container", await client.GetStringAsync(new UriBuilder("http", container.GetHostAddress(8080), container.GetMappedPort(8080)).Uri, XunitCancellationToken));
    }

    [Fact]
    public async Task WaitForCommand_WaitsUntilTheCommandSucceeds()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        var definition = new ContainerDefinition(new RegistryImage(ContainerImage)) { Runtime = Runtime };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        definition.Command.Add("sleep 2; touch /tmp/ready; exec sleep 3600");
        definition.WaitStrategies.Add(Wait.ForCommand("test", "-f", "/tmp/ready"));
        definition.Logging.Logger = XUnitLogger.CreateLogger();

        await using var container = await StartWithRetryAsync(definition);

        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("test");
            options.Command.Add("-f");
            options.Command.Add("/tmp/ready");
        }, XunitCancellationToken);
        Assert.Equal(0, exec.ExitCode);
    }

    [Fact]
    public async Task WaitForHttp_WaitsForTheExpectedResponse()
    {
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer, "The published port is not reachable from the host with apple/container.");
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The server is started with a POSIX shell.");

        // The server answers with an empty page first: the body predicate must keep the wait going until the content is there.
        var definition = new ContainerDefinition(new RegistryImage(ContainerImage)) { Runtime = Runtime };
        definition.Command.Add("sh");
        definition.Command.Add("-c");
        definition.Command.Add("mkdir -p /www; touch /www/index.html; (sleep 3; printf 'hello from container' > /www/index.html) & exec httpd -f -p 8080 -h /www");
        AddHttpPortBinding(definition);
        definition.WaitStrategies.Add(Wait.ForAll(
            Wait.ForHttp(8080, "/index.html", options => options.ResponseBodyPredicate = body => body == "hello from container"),
            Wait.ForCommand("test", "-s", "/www/index.html")).WithTimeout(TimeSpan.FromMinutes(2)));
        definition.Logging.Logger = XUnitLogger.CreateLogger();

        await using var container = await StartWithRetryAsync(definition);

        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        Assert.Equal("hello from container", await client.GetStringAsync(new Uri($"http://127.0.0.1:{container.GetMappedPort(8080)}/index.html"), XunitCancellationToken));
    }

    [Fact]
    public async Task WaitForHealthcheck_FailsAtOnceWhenTheImageHasNoHealthcheck()
    {
        var definition = CreateHttpServerDefinition();
        definition.WaitStrategies.Add(Wait.ForHealthcheck());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartWithRetryAsync(definition));
        Assert.Contains("HEALTHCHECK", exception.Message);
    }

    /// <summary>Shared health check assertion for the runtimes that run the <c>HEALTHCHECK</c> of an image (called from the relevant subclasses). podman is left out: it runs health checks from systemd timers, which the CI agents do not have.</summary>
    protected async Task AssertWaitForHealthcheckAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The image is built from a Linux base image.");

        using (var directory = TemporaryDirectory.Create())
        {
            await using var container = await StartWithRetryAsync(CreateHealthcheckDefinition(directory, "wget -qO- http://127.0.0.1:8080/ || exit 1"));
            var info = await container.InspectAsync(XunitCancellationToken);
            Assert.Equal(ContainerHealthStatus.Healthy, info.Health);
        }

        using (var directory = TemporaryDirectory.Create())
        {
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => StartWithRetryAsync(CreateHealthcheckDefinition(directory, "echo probe failed; exit 1")));
            Assert.Contains("probe failed", exception.Message);
        }

        ContainerDefinition CreateHealthcheckDefinition(TemporaryDirectory directory, string healthcheck)
        {
            var dockerfilePath = directory.FullPath / "Dockerfile";
            File.WriteAllText(dockerfilePath, $"""
                FROM {LinuxImage}
                HEALTHCHECK --interval=1s --timeout=5s --retries=2 CMD sh -c '{healthcheck}'
                CMD ["sh", "-c", "mkdir -p /www; printf 'hello from container' > /www/index.html; exec httpd -f -p 8080 -h /www"]
                """);

            var definition = new ContainerDefinition(new DockerfileImage(dockerfilePath, directory.FullPath, DockerfileBuildSettings.Default)) { Runtime = Runtime };
            definition.WaitStrategies.Add(Wait.ForHealthcheck(options => options.PollInterval = TimeSpan.FromMilliseconds(100)));
            definition.Logging.Logger = XUnitLogger.CreateLogger();
            return definition;
        }
    }

    private static async Task ExecShellAsync(TemporaryContainer container, string command)
    {
        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add(command);
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
    }

    [Fact]
    public Task Lifecycle_RestartStopAndDelete()
    {
        // Restarting a container makes the runtime rebuild its port forwarding, which fails transiently on CI agents
        // (rootless podman reports 'pasta failed with exit code 1: netlink: Unexpected sequence number'), so the whole
        // test is retried. Only container runtime failures are retried: an assertion failure still fails immediately.
        return ContainerTestHelper.RunWithRuntimeRetryAsync(async () =>
        {
            await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

            await container.RestartAsync(XunitCancellationToken);

            // A restart can publish the port on another host port: the mapping must be the one the runtime reports now.
            var info = await container.InspectAsync(XunitCancellationToken);
            if (info.Ports.TryGetValue(8080, out var reportedPort))
                Assert.Equal(reportedPort, container.GetMappedPort(8080));

            Assert.Equal("hello from container", await GetIndexContentAsync(container));

            await container.StopAsync(XunitCancellationToken);
            Assert.Equal(ContainerState.Exited, (await container.InspectAsync(XunitCancellationToken)).State);

            await container.DeleteAsync(XunitCancellationToken);
            Assert.False(await container.ExistsAsync(XunitCancellationToken));
        }, XunitCancellationToken);
    }

    [Fact]
    public async Task DisposeAsync_RemovesTheContainerWhenTheLoggerThrows()
    {
        var definition = CreateHttpServerDefinition();
        definition.Logging.Logger = new ThrowingLogger();

        var container = await StartWithRetryAsync(definition);
        var id = container.Id;

        // Let the forwarding pump reach the logger, so the failure is in flight when the container is disposed.
        await Task.Delay(TimeSpan.FromSeconds(1), XunitCancellationToken);

        await container.DisposeAsync();

        Assert.False(await Runtime.ExistsAsync(id, XunitCancellationToken));
    }

    /// <summary>Mimics a logger backed by xunit's test output helper, which throws once the test that owns it has completed.</summary>
    private sealed class ThrowingLogger : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => throw new InvalidOperationException("There is no currently active test.");
    }

    [Fact]
    public async Task Reuse_AdoptsExistingContainer()
    {
        var reuseId = "meziantou-tc-test-" + Guid.NewGuid().ToString("N");
        string firstId;
        int firstPort;

        var firstDefinition = CreateHttpServerDefinition();
        firstDefinition.ReuseId = reuseId;
        await using (var first = await StartWithRetryAsync(firstDefinition))
        {
            firstId = first.Id;
            firstPort = first.GetMappedPort(8080);
        }

        try
        {
            var secondDefinition = CreateHttpServerDefinition();
            secondDefinition.ReuseId = reuseId;
            await using var second = secondDefinition.CreateContainer();
            await second.EnsureCreatedAsync(XunitCancellationToken);

            Assert.Equal(firstId, second.Id);

            // The adopted container keeps the host ports it was created with, so the second run has to report those
            // and not a freshly picked mapping.
            await second.StartAsync(XunitCancellationToken);
            Assert.Equal(firstPort, second.GetMappedPort(8080));
        }
        finally
        {
            await DeleteReusedContainerAsync(reuseId);
        }
    }

    [Fact]
    public async Task Reuse_ConcurrentProcessesAdoptTheSameContainer()
    {
        var reuseId = "meziantou-tc-test-" + Guid.NewGuid().ToString("N");
        try
        {
            var definition = CreateHttpServerDefinition();
            definition.ReuseId = reuseId;
            await using var first = definition.CreateContainer();
            await using var second = definition.CreateContainer();

            // Both find nothing and both create: the runtime rejects the second name, and that one adopts the first.
            await Task.WhenAll(first.EnsureCreatedAsync(XunitCancellationToken), second.EnsureCreatedAsync(XunitCancellationToken));

            Assert.Equal(first.Id, second.Id);
        }
        finally
        {
            await DeleteReusedContainerAsync(reuseId);
        }
    }

    [Fact]
    public async Task Reuse_RefusesAContainerCreatedFromAnotherDefinition()
    {
        var reuseId = "meziantou-tc-test-" + Guid.NewGuid().ToString("N");
        try
        {
            var definition = CreateHttpServerDefinition();
            definition.ReuseId = reuseId;
            await using (var first = definition.CreateContainer())
            {
                await first.EnsureCreatedAsync(XunitCancellationToken);
            }

            var changed = CreateHttpServerDefinition();
            changed.ReuseId = reuseId;
            changed.Environment.Add("MODE", "changed");
            await using var second = changed.CreateContainer();

            await Assert.ThrowsAsync<InvalidOperationException>(() => second.EnsureCreatedAsync(XunitCancellationToken));
        }
        finally
        {
            await DeleteReusedContainerAsync(reuseId);
        }
    }

    /// <summary>Removes the container kept alive by <see cref="ContainerDefinition.ReuseId"/>. Failures are reported but never thrown, so the cleanup cannot hide the failure under test.</summary>
    private async Task DeleteReusedContainerAsync(string reuseId)
    {
        try
        {
            var cleanupDefinition = CreateHttpServerDefinition();
            cleanupDefinition.ReuseId = reuseId;
            var cleanup = cleanupDefinition.CreateContainer();
            await cleanup.EnsureCreatedAsync(XunitCancellationToken);
            await cleanup.DeleteAsync(XunitCancellationToken);
            await cleanup.DisposeAsync();
        }
        catch (Exception ex)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"Failed to delete the container reused by '{reuseId}': {ex}");
        }
    }

    /// <summary>Shared assertion that a failing runtime command reports what the runtime printed (called from the
    /// relevant subclasses). It is not run for every runtime: wslc has no copy command, so the adapter streams the
    /// file itself and a missing source fails as a <see cref="FileNotFoundException"/> before any command runs.</summary>
    protected async Task AssertFailedCommandReportsWhatTheRuntimeComplainedAboutAsync()
    {
        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        // The source is missing on the host, so the runtime rejects the copy before it touches the container.
        // Asking for a missing path *inside* the container is not equivalent: 'container copy' never returns for
        // apple/container, which hangs the test host rather than failing.
        var missingSource = Path.Combine(Path.GetTempPath(), "MezTC-missing-" + Guid.NewGuid().ToString("N"));
        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(async () =>
            await container.CopyToContainerAsync(missingSource, TempDirectory + "/copied.txt", XunitCancellationToken));

        Assert.Equal(Runtime, exception.Runtime);
        Assert.NotEqual(0, exception.ExitCode);
        Assert.NotNull(exception.Command);

        // The point of the exception: whatever the runtime printed has to reach the message, otherwise a CI failure
        // is nothing but an exit code.
        var reported = string.IsNullOrWhiteSpace(exception.StandardError) ? exception.StandardOutput : exception.StandardError;
        Assert.False(string.IsNullOrWhiteSpace(reported), "The runtime reported neither a standard error nor a standard output.");
        Assert.Contains(reported.Trim(), exception.Message);
        Assert.Contains(exception.Command, exception.Message);
    }

    /// <summary>Shared assertion that a container dying before its ready message fails with what it printed (called
    /// from the relevant subclasses). It is not run for every runtime: apple/container keeps the log stream open after
    /// the container exits, so the wait times out instead of ending.</summary>
    protected async Task AssertStartFailureReportsContainerOutputAsync()
    {
        var definition = new ContainerDefinition(new RegistryImage(ContainerImage))
        {
            Runtime = Runtime,
        };
        if (UseWindowsContainerImages)
        {
            definition.Command.Add("powershell");
            definition.Command.Add("-NoProfile");
            definition.Command.Add("-Command");
            definition.Command.Add("Write-Output 'the entrypoint gave up'; exit 3");
        }
        else
        {
            definition.Command.Add("sh");
            definition.Command.Add("-c");
            definition.Command.Add("echo 'the entrypoint gave up'; exit 3");
        }

        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));

        await using var container = definition.CreateContainer();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(async () => await container.StartAsync(XunitCancellationToken));

        // A container that dies during startup is the common case, and what it printed on the way out is the only
        // thing that explains why. Reporting nothing but the missing pattern leaves a CI failure undiagnosable.
        Assert.Contains("the entrypoint gave up", exception.Message);
        Assert.Contains(ContainerState.Exited.ToString(), exception.Message);
        Assert.Contains("exit code 3", exception.Message);
    }

    /// <summary>Shared pause/unpause assertion for runtimes that support it (called from the relevant subclasses).</summary>
    protected async Task AssertPauseUnpauseAsync()
    {
        global::Xunit.Assert.SkipUnless(!UseWindowsContainerImages || (Runtime != ContainerRuntime.Docker && Runtime != ContainerRuntime.DockerApi), "docker pause is not implemented for Windows process-isolated containers");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        await container.PauseAsync(XunitCancellationToken);
        Assert.Equal(ContainerState.Paused, (await container.InspectAsync(XunitCancellationToken)).State);

        await container.UnpauseAsync(XunitCancellationToken);
        Assert.Equal(ContainerState.Running, (await container.InspectAsync(XunitCancellationToken)).State);
    }

    /// <summary>Shared assertion that the library creates the volume a container mounts, that the volume outlives the
    /// container, and that it is removed on demand (called from the runtimes that support volumes).</summary>
    protected Task AssertVolumeLifecycleAsync()
    {
        return ContainerTestHelper.RunWithRuntimeRetryAsync(async () =>
        {
            var mountPath = UseWindowsContainerImages ? "C:/data" : "/data";
            var filePath = mountPath + "/payload.txt";

            // The volume is declared first so it is disposed last: a runtime refuses to remove a volume a container
            // still references, and that failure would be swallowed by the best-effort cleanup.
            await using var volume = new VolumeDefinition { Runtime = Runtime }.CreateVolume();
            Assert.False(await volume.ExistsAsync(XunitCancellationToken));

            var definition = CreateHttpServerDefinition();
            definition.Mounts.AddVolume(volume, mountPath);
            await using (var container = await StartWithRetryAsync(definition))
            {
                // Starting the container is what creates the volume: nothing called EnsureCreatedAsync.
                Assert.True(await volume.ExistsAsync(XunitCancellationToken), "Starting the container did not create the volume it mounts.");

                await WriteThroughMountAsync(container, filePath, "content written through the mount");
                Assert.Equal("content written through the mount", await ReadThroughMountAsync(container, filePath));
            }

            Assert.True(await volume.ExistsAsync(XunitCancellationToken), "The volume did not survive the container that mounted it.");

            await volume.DeleteAsync(XunitCancellationToken);
            Assert.False(await volume.ExistsAsync(XunitCancellationToken), "The volume was not removed.");
        }, XunitCancellationToken);
    }

    /// <summary>Shared assertion that a volume carries its content from one container to the next (called from the
    /// runtimes that support it). Apple's <c>container</c> 1.1.0 hangs on any operation against a container that
    /// mounts a volume a deleted container used, so this is not run for every runtime.</summary>
    protected Task AssertVolumeSharedBetweenContainersAsync()
    {
        return ContainerTestHelper.RunWithRuntimeRetryAsync(async () =>
        {
            var mountPath = UseWindowsContainerImages ? "C:/data" : "/data";
            var filePath = mountPath + "/payload.txt";

            await using var volume = new VolumeDefinition { Runtime = Runtime }.CreateVolume();

            var writerDefinition = CreateHttpServerDefinition();
            writerDefinition.Mounts.AddVolume(volume, mountPath);
            await using (var writer = await StartWithRetryAsync(writerDefinition))
            {
                await WriteThroughMountAsync(writer, filePath, "content from the first container");
            }

            var readerDefinition = CreateHttpServerDefinition();
            readerDefinition.Mounts.AddVolume(volume, mountPath);
            await using (var reader = await StartWithRetryAsync(readerDefinition))
            {
                Assert.Equal("content from the first container", await ReadThroughMountAsync(reader, filePath));
            }
        }, XunitCancellationToken);
    }

    /// <summary>Writes a file inside a mount from within the container. The copy commands cannot be used for this:
    /// on Windows containers <c>docker cp</c> writes into the container's own layer instead of the mounted volume, so
    /// the content never reaches the volume.</summary>
    private async Task WriteThroughMountAsync(TemporaryContainer container, string path, string content)
    {
        var exec = await container.ExecAsync(options =>
        {
            if (UseWindowsContainerImages)
            {
                options.Command.Add("powershell");
                options.Command.Add("-NoProfile");
                options.Command.Add("-Command");
                options.Command.Add($"Set-Content -Path {path} -Value '{content}' -NoNewline");
            }
            else
            {
                options.Command.Add("sh");
                options.Command.Add("-c");
                options.Command.Add($"printf %s '{content}' > {path}");
            }
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
    }

    /// <summary>Reads a file inside a mount from within the container. See <see cref="WriteThroughMountAsync"/> for why the copy commands are not used.</summary>
    private async Task<string> ReadThroughMountAsync(TemporaryContainer container, string path)
    {
        var exec = await container.ExecAsync(options =>
        {
            if (UseWindowsContainerImages)
            {
                options.Command.Add("powershell");
                options.Command.Add("-NoProfile");
                options.Command.Add("-Command");
                options.Command.Add($"Get-Content -Raw {path}");
            }
            else
            {
                options.Command.Add("cat");
                options.Command.Add(path);
            }
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        return exec.StandardOutput.Trim();
    }

    /// <summary>Shared assertion that a read-only volume mount rejects writes (called from the runtimes that support volumes).</summary>
    protected Task AssertReadOnlyVolumeMountAsync()
    {
        return ContainerTestHelper.RunWithRuntimeRetryAsync(async () =>
        {
            var mountPath = UseWindowsContainerImages ? "C:/data" : "/data";

            await using var volume = new VolumeDefinition { Runtime = Runtime }.CreateVolume();

            var definition = CreateHttpServerDefinition();
            definition.Mounts.AddVolume(volume, mountPath, readOnly: true);
            await using var container = await StartWithRetryAsync(definition);

            var exec = await container.ExecAsync(options =>
            {
                if (UseWindowsContainerImages)
                {
                    options.Command.Add("powershell");
                    options.Command.Add("-NoProfile");
                    options.Command.Add("-Command");
                    options.Command.Add($"Set-Content -Path {mountPath}/denied.txt -Value 'nope'");
                }
                else
                {
                    options.Command.Add("sh");
                    options.Command.Add("-c");
                    options.Command.Add($"echo nope > {mountPath}/denied.txt");
                }
            }, XunitCancellationToken);

            Assert.NotEqual(0, exec.ExitCode);
        }, XunitCancellationToken);
    }

    [Fact]
    public async Task Cleanup_RemovesTheContainerOfARunThatIsOver()
    {
        await using var container = CreateOrphanedDefinition().CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        await Runtime.CleanupAsync(XunitCancellationToken);

        Assert.False(await container.ExistsAsync(XunitCancellationToken), "The cleanup left behind the container of a run that is over.");
    }

    // The scope is deliberately left to its default: a ContainerCleanupScope.All sweep removes the resources of every
    // other run against this daemon, and the test hosts of the two target frameworks run at the same time. That the
    // current run is spared whatever the scope is asserted by ContainerCleanupTests instead.
    [Fact]
    public async Task Cleanup_KeepsTheContainersOfTheCurrentRun()
    {
        await using var container = CreateHttpServerDefinition().CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        await Runtime.CleanupAsync(XunitCancellationToken);

        Assert.True(await container.ExistsAsync(XunitCancellationToken), "The cleanup removed a container the current run is using.");
    }

    /// <summary>Shared assertion that a file that does not accept permissions can be written (called from the runtimes that support privileged containers).</summary>
    protected async Task AssertWritesAKernelSettingAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "Windows containers have no /proc.");

        var definition = CreateHttpServerDefinition();
        definition.Privileged = true;
        await using var container = await StartWithRetryAsync(definition);

        await container.WriteFileAsync("/proc/sys/net/core/somaxconn", new MemoryStream("1024"u8.ToArray()), XunitCancellationToken);
        await container.WriteFileAsync("/dev/null", new MemoryStream("1024"u8.ToArray()), XunitCancellationToken);

        var exec = await container.ExecAsync(options => options.Command.AddRange(["sh", "-c", "cat /proc/sys/net/core/somaxconn; stat -c %a /dev/null"]), XunitCancellationToken);
        Assert.Equal("1024\n666\n", exec.StandardOutput);
    }

    /// <summary>Shared assertion that a privileged command gets more capabilities than a regular one (called from the runtimes that support privileged commands).</summary>
    protected async Task AssertPrivilegedExecAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The capabilities are read from /proc.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());

        async Task<string> ReadCapabilitiesAsync(bool privileged)
        {
            var exec = await container.ExecAsync(options =>
            {
                options.Command.Add("grep");
                options.Command.Add("CapEff");
                options.Command.Add("/proc/self/status");
                options.Privileged = privileged;
            }, XunitCancellationToken);

            return exec.EnsureSuccess().StandardOutput.Trim();
        }

        Assert.NotEqual(await ReadCapabilitiesAsync(privileged: false), await ReadCapabilitiesAsync(privileged: true));
    }

    // A cleanup sweeps the whole daemon, and other tests clean up at the same time: the tests of the other runtime classes
    // of this process, and the test host of the other target framework. One of them can remove the resource of a dead run
    // before this cleanup lists it, and this cleanup then has nothing to report. The resource must be gone whoever removed
    // it, and an attempt that lost the race is repeated with a new resource, so that the report is still checked.
    // For the same reason, the resource can be gone before this cleanup starts, so the tests do not assert that it exists
    // first: the report proves that it did.
    private const int MaxCleanupAttempts = 5;

    /// <summary>Shared assertion that the cleanup removes the volume of a run that is over (called from the runtimes that support volumes).</summary>
    protected async Task AssertCleanupRemovesOrphanedVolumeAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var volume = new VolumeDefinition { Runtime = Runtime, Identity = CreateDeadRunIdentity() }.CreateVolume();
            await volume.EnsureCreatedAsync(XunitCancellationToken);

            var result = await Runtime.CleanupAsync(XunitCancellationToken);

            Assert.False(await volume.ExistsAsync(XunitCancellationToken), "The cleanup left behind the volume of a run that is over.");
            if (result.RemovedVolumes.Contains(volume.Name, StringComparer.Ordinal))
                return;

            Assert.True(attempt < MaxCleanupAttempts, $"The cleanup did not report the volume it removed in any of the {MaxCleanupAttempts} attempts.");
            TestContext.Current.TestOutputHelper?.WriteLine($"Another cleanup removed the volume '{volume.Name}' first (attempt {attempt}), retrying.");
        }
    }

    protected async Task AssertCleanupRemovesOrphanedNetworkAsync()
    {
        for (var attempt = 1; ; attempt++)
        {
            await using var network = new NetworkDefinition { Runtime = Runtime, Identity = CreateDeadRunIdentity() }.CreateNetwork();
            await network.EnsureCreatedAsync(XunitCancellationToken);

            var result = await Runtime.CleanupAsync(XunitCancellationToken);

            Assert.False(await network.ExistsAsync(XunitCancellationToken), "The cleanup left behind the network of a run that is over.");
            if (result.RemovedNetworks.Contains(network.Name, StringComparer.Ordinal))
                return;

            Assert.True(attempt < MaxCleanupAttempts, $"The cleanup did not report the network it removed in any of the {MaxCleanupAttempts} attempts.");
            TestContext.Current.TestOutputHelper?.WriteLine($"Another cleanup removed the network '{network.Name}' first (attempt {attempt}), retrying.");
        }
    }

    /// <summary>Shared assertion that containers reach each other by alias on a <see cref="TemporaryNetwork"/>, including on a network the container joins after its creation, and that the network is removed on dispose.</summary>
    protected Task AssertNetworkConnectsContainersByAliasAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The client runs a POSIX shell.");

        return ContainerTestHelper.RunWithRuntimeRetryAsync(async () =>
        {
            string firstNetworkName;
            string secondNetworkName;
            await using (var firstNetwork = new NetworkDefinition { Runtime = Runtime }.CreateNetwork())
            await using (var secondNetwork = new NetworkDefinition { Runtime = Runtime }.CreateNetwork())
            {
                firstNetworkName = firstNetwork.Name;
                secondNetworkName = secondNetwork.Name;

                var serverDefinition = CreateHttpServerDefinition();
                serverDefinition.Network.Add(firstNetwork, "web");
                serverDefinition.Network.Add(secondNetwork, "web-second", "web-other");
                await using var server = await StartWithRetryAsync(serverDefinition);

                // The client only joins the second network, which the server joined once it was created.
                var clientDefinition = CreateHttpServerDefinition();
                clientDefinition.Network.Add(secondNetwork);
                await using var client = await StartWithRetryAsync(clientDefinition);

                foreach (var alias in new[] { "web-second", "web-other" })
                {
                    var exec = await client.ExecAsync(options =>
                    {
                        options.Command.Add("wget");
                        options.Command.Add("-qO-");
                        options.Command.Add("http://" + alias + ":8080/");
                    }, XunitCancellationToken);

                    Assert.Equal(0, exec.ExitCode);
                    Assert.Equal("hello from container", exec.StandardOutput.Trim());
                }

                var unreachable = await client.ExecAsync(options =>
                {
                    options.Command.Add("wget");
                    options.Command.Add("-qO-");
                    options.Command.Add("-T");
                    options.Command.Add("2");
                    options.Command.Add("http://web:8080/");
                }, XunitCancellationToken);
                Assert.NotEqual(0, unreachable.ExitCode);
            }

            Assert.False(await Runtime.NetworkExistsAsync(firstNetworkName, XunitCancellationToken), "Disposing the network left it behind.");
            Assert.False(await Runtime.NetworkExistsAsync(secondNetworkName, XunitCancellationToken), "Disposing the network left it behind.");
        }, XunitCancellationToken);
    }

    /// <summary>Shared assertion that the creation options reach the container (called from the docker-compatible runtimes).</summary>
    protected async Task AssertCreationOptionsReachTheContainerAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The options are read with a POSIX shell.");

        var definition = CreateHttpServerDefinition();
        definition.ExtraHosts.Add(ContainerExtraHost.ForHostGateway());
        definition.ExtraHosts.Add(new ContainerExtraHost("custom.test", "10.1.2.3"));
        definition.Resources.SharedMemorySize = 128 * 1024 * 1024;
        definition.Resources.Ulimits.Add(new ContainerUlimit("nofile", 1234, 2345));
        definition.Mounts.AddTmpfs("/scratch", size: 32 * 1024 * 1024, mode: (UnixFileMode)Convert.ToInt32("1777", 8));
        definition.CapDrop.Add("NET_RAW");
        definition.ExposedPorts.Add(new ContainerExposedPort(9090, ContainerPortProtocol.Udp));
        definition.StopTimeout = TimeSpan.FromSeconds(3);
        definition.StopSignal = "SIGINT";
        definition.Healthcheck = new ContainerHealthcheck(["true"]) { Interval = TimeSpan.FromSeconds(1), Retries = 3 };
        definition.Ports.Add(new ContainerPort(5353) { Protocol = ContainerPortProtocol.Udp });
        if (Runtime == ContainerRuntime.DockerApi)
            definition.DockerApiCreateRequestCustomizer = request => request["Env"]!.AsArray().Add("CUSTOMIZED=1");
        else
            definition.AdditionalCreateArguments.Add("--env=CUSTOMIZED=1");

        await using var container = await StartWithRetryAsync(definition);

        var exec = await container.ExecAsync(options =>
        {
            options.Command.Add("sh");
            options.Command.Add("-c");
            options.Command.Add("cat /etc/hosts; echo; ulimit -Sn; ulimit -Hn; df -k /dev/shm /scratch; stat -c %a /scratch; echo CUSTOMIZED=$CUSTOMIZED");
        }, XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        Assert.Contains("host.docker.internal", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("10.1.2.3", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("1234\n2345\n", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("131072", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("32768", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("\n1777\n", exec.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("CUSTOMIZED=1", exec.StandardOutput, StringComparison.Ordinal);
        Assert.True(container.GetMappedPort(5353) > 0);
    }

    /// <summary>Shared assertion that the reaper starts, acknowledges the session, and removes nothing when it is stopped cleanly (called from the runtimes driven by a docker-compatible socket).</summary>
    protected async Task AssertReaperLifecycleAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The reaper image only runs on Linux containers.");

        await using var container = CreateHttpServerDefinition().CreateContainer();
        await container.EnsureCreatedAsync(XunitCancellationToken);

        string reaperContainerId;
        await using (var reaper = await StartReaperOrSkipAsync(new ContainerReaperOptions()))
        {
            reaperContainerId = reaper.ContainerId;
            Assert.NotEmpty(reaperContainerId);
            Assert.True(await Runtime.ExistsAsync(reaperContainerId, XunitCancellationToken), "The reaper container is not running.");
        }

        Assert.False(await Runtime.ExistsAsync(reaperContainerId, XunitCancellationToken), "Disposing the reaper left its container behind.");

        // A reaper that is stopped cleanly must not remove what the run still owns.
        Assert.True(await container.ExistsAsync(XunitCancellationToken), "Disposing the reaper removed a container of the current run.");
    }

    /// <summary>Shared assertion that the reaper removes the resources of the session once the process is gone, and only those (called from the runtimes driven by a docker-compatible socket).</summary>
    protected async Task AssertReaperRemovesTheSessionWhenTheProcessIsGoneAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The reaper image only runs on Linux containers.");

        // The watchdog watches a session of its own: watching the session of the test run would have it remove the
        // containers of every other test running against this daemon.
        var watchedSessionId = Guid.NewGuid().ToString("N");
        var watched = CreateHttpServerDefinition();
        watched.Identity = SessionIdentity.Current with { SessionId = watchedSessionId };
        await using var sessionContainer = watched.CreateContainer();
        await sessionContainer.EnsureCreatedAsync(XunitCancellationToken);

        // A container of the test run itself, which the watchdog must leave alone.
        await using var otherContainer = CreateHttpServerDefinition().CreateContainer();
        await otherContainer.EnsureCreatedAsync(XunitCancellationToken);

        var options = new ContainerReaperOptions { ReconnectionTimeout = TimeSpan.FromSeconds(1), SessionId = watchedSessionId };
        await using var reaper = await StartReaperOrSkipAsync(options);

        // What the watchdog sees when this process is killed: the connection goes away and never comes back.
        await reaper.AbandonConnectionAsync();

        var stopwatch = Stopwatch.StartNew();
        while (await sessionContainer.ExistsAsync(XunitCancellationToken))
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(2), "The reaper did not remove the container of the session.");
            await Task.Delay(TimeSpan.FromMilliseconds(500), XunitCancellationToken);
        }

        Assert.True(await otherContainer.ExistsAsync(XunitCancellationToken), "The reaper removed a container of another session.");

        // Nobody is left to remove the watchdog once the process is gone
        while (await Runtime.ExistsAsync(reaper.ContainerId, XunitCancellationToken))
        {
            Assert.True(stopwatch.Elapsed < TimeSpan.FromMinutes(2), "The container of the reaper is still there.");
            await Task.Delay(TimeSpan.FromMilliseconds(200), XunitCancellationToken);
        }
    }

    /// <summary>Shared assertion that a reaper that stops at once is reported with what it wrote, although its container removes itself (called from the runtimes driven by a docker-compatible socket).</summary>
    protected async Task AssertReaperReportsWhyItStoppedAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The image runs on Linux containers.");

        using var directory = TemporaryDirectory.Create();
        var dockerfile = directory.FullPath / "Dockerfile";
        await File.WriteAllTextAsync(dockerfile, $"FROM {LinuxImage}\nCMD [\"sh\", \"-c\", \"echo no socket >&2; exit 4\"]\n", XunitCancellationToken);

        var exception = await Assert.ThrowsAnyAsync<Exception>(() => Runtime.StartReaperAsync(new ContainerReaperOptions { Image = ImageSource.FromDockerfile(dockerfile, directory.FullPath) }, XunitCancellationToken));

        // The podman service is not running on every machine
        global::Xunit.Assert.SkipWhen(exception is NotSupportedException, "The reaper cannot run with this runtime: " + exception.Message);
        Assert.IsType<InvalidOperationException>(exception);
        Assert.Contains("no socket", exception.Message);
        Assert.Contains("exit code 4", exception.Message);
    }

    /// <summary>Shared assertion that a paused container can be adopted (called from the runtimes that can pause a container).</summary>
    protected async Task AssertReusedPausedContainerIsResumedAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The pause is not implemented for Windows process-isolated containers.");

        var reuseId = "tests-" + Guid.NewGuid().ToString("N");
        try
        {
            await using var first = Create();
            await first.StartAsync(XunitCancellationToken);
            await first.PauseAsync(XunitCancellationToken);

            await using var second = Create();
            await second.StartAsync(XunitCancellationToken);
            Assert.Equal(ContainerState.Running, (await second.InspectAsync(XunitCancellationToken)).State);
        }
        finally
        {
            await DeleteReusedContainerAsync(reuseId);
        }

        TemporaryContainer Create()
        {
            var definition = CreateHttpServerDefinition();
            definition.ReuseId = reuseId;
            return definition.CreateContainer();
        }
    }

    /// <summary>Shared assertion that a failed creation does not leave the image it built (called from the runtimes that label images).</summary>
    protected async Task AssertFailedCreationRemovesTheBuiltImageAsync()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The image runs on Linux containers.");

        using var directory = TemporaryDirectory.Create();
        var dockerfile = directory.FullPath / "Dockerfile";
        var marker = Guid.NewGuid().ToString("N");
        await File.WriteAllTextAsync(dockerfile, $"FROM {LinuxImage}\nLABEL test.marker={marker}\n", XunitCancellationToken);

        var definition = new ContainerDefinition(ImageSource.FromDockerfile(dockerfile, directory.FullPath)) { Runtime = Runtime };
        definition.Network.Network = "meziantou-tc-missing-network";
        await using (var container = definition.CreateContainer())
        {
            var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.StartAsync(XunitCancellationToken));
            Assert.Contains("meziantou-tc-missing-network", exception.Message);
        }

        var images = await Runtime.ListManagedImagesAsync(XunitCancellationToken);
        Assert.DoesNotContain(images, image => image.Labels.TryGetValue("test.marker", out var value) && value == marker);
    }

    /// <summary>Shared assertion that a volume and a network whose creation is canceled are not left behind (called from the runtimes that support both).</summary>
    protected async Task AssertCanceledVolumeAndNetworkAreRemovedAsync()
    {
        for (var i = 0; i < 10; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(i * 3));
            var volume = new VolumeDefinition { Runtime = Runtime }.CreateVolume();
            var network = new NetworkDefinition { Runtime = Runtime }.CreateNetwork();
            foreach (var create in new Func<Task>[] { () => volume.EnsureCreatedAsync(cts.Token), () => network.EnsureCreatedAsync(cts.Token) })
            {
                try
                {
                    await create();
                }
                catch (OperationCanceledException)
                {
                }
            }

            // The second call finds what the first one may have created
            if (i % 2 == 0)
            {
                await volume.EnsureCreatedAsync(XunitCancellationToken);
                await network.EnsureCreatedAsync(XunitCancellationToken);
            }

            await volume.DisposeAsync();
            await network.DisposeAsync();
            Assert.False(await Runtime.VolumeExistsAsync(volume.Name, XunitCancellationToken), "The volume was left behind.");
            Assert.False(await Runtime.NetworkExistsAsync(network.Name, XunitCancellationToken), "The network was left behind.");
        }
    }

    /// <summary>Starts the watchdog, skipping the test when the runtime has no socket to drive it with: the podman service is not running on every machine.</summary>
    private async Task<ContainerReaper> StartReaperOrSkipAsync(ContainerReaperOptions options)
    {
        try
        {
            return await Runtime.StartReaperAsync(options, XunitCancellationToken);
        }
        catch (NotSupportedException ex)
        {
            global::Xunit.Assert.Skip("The reaper cannot run with this runtime: " + ex.Message);
            throw;
        }
    }

    /// <summary>A definition whose container looks like the leftover of a run that is over: the process id is the one of this process, but the start time is not, which is exactly what a reused process id looks like.</summary>
    private ContainerDefinition CreateOrphanedDefinition()
    {
        var definition = CreateHttpServerDefinition();
        definition.Identity = CreateDeadRunIdentity();
        return definition;
    }

    private static SessionIdentity CreateDeadRunIdentity()
        => SessionIdentity.Current with
        {
            SessionId = Guid.NewGuid().ToString("N"),
            ProcessStartTime = "0",
            ProcessStartTicks = OperatingSystem.IsLinux() ? "0" : "",
        };

    protected ContainerDefinition CreateHttpServerDefinition()
    {
        var definition = new ContainerDefinition(new RegistryImage(ContainerImage))
        {
            Runtime = Runtime,
        };
        if (UseWindowsContainerImages)
        {
            definition.Command.Add("powershell");
            definition.Command.Add("-NoProfile");
            definition.Command.Add("-Command");
            definition.Command.Add(WindowsHttpServerCommand);
        }
        else
        {
            definition.Command.Add("sh");
            definition.Command.Add("-c");
            definition.Command.Add(LinuxHttpServerCommand);
        }
        AddHttpPortBinding(definition);
        definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
        definition.WaitStrategies.Add(Wait.ForPort(8080));
        definition.Logging.Logger = XUnitLogger.CreateLogger();
        return definition;
    }

    private static void AddHttpPortBinding(ContainerDefinition definition)
    {
        definition.Ports.Add(8080);
    }

    /// <summary>Polls the container until it serves a response. A container that just reported readiness may still refuse connections for a short while, and the connection itself may be reset while the runtime sets up the port forwarding.</summary>
    private static async Task<string> GetStringWithRetryAsync(Uri uri, CancellationToken cancellationToken)
    {
        var timeout = TimeSpan.FromSeconds(60);
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout);

        Exception? lastFailure = null;
        while (!cts.IsCancellationRequested)
        {
            try
            {
                return await client.GetStringAsync(uri, cts.Token);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or SocketException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                lastFailure = ex;

                // The test cancellation token is used on purpose: the delay must not be interrupted when the timeout expires.
                await Task.Delay(TimeSpan.FromMilliseconds(250), cancellationToken);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        throw new TimeoutException($"'{uri}' did not serve a response within {timeout}.", lastFailure);
    }

    [Fact]
    public async Task Files_WrittenFileCanBeReadByEveryUserOfTheContainer()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The permissions are read with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await container.WriteFileAsync("/tmp/config.json", new MemoryStream("content"u8.ToArray()), XunitCancellationToken);

        var exec = await container.ExecAsync(options =>
        {
            options.Command.AddRange(["sh", "-c", "stat -c %a /tmp/config.json; cat /tmp/config.json"]);
            options.User = "nobody";
        }, XunitCancellationToken);

        Assert.Equal("644\ncontent", exec.StandardOutput);
    }

    [Fact]
    public async Task Files_FollowTheLinksOfTheDestination()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The links are created with a POSIX shell.");

        // apple/container hangs on a copy it cannot complete, and wslc writes the files one by one.
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc, "The runtime does not copy like docker does.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await ExecShellAsync(container, "mkdir -p /real/dir && printf old > /real/file && ln -s /real/dir /dirlink && ln -s real/file /filelink && ln -s /real/new /dangling");

        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "tool", "tool", XunitCancellationToken);
        Directory.CreateDirectory(directory.FullPath / "folder");
        await File.WriteAllTextAsync(directory.FullPath / "folder" / "nested", "nested", XunitCancellationToken);

        await container.CopyToContainerAsync(directory.FullPath / "tool", "/dirlink", XunitCancellationToken);
        await container.CopyToContainerAsync(directory.FullPath / "folder", "/dirlink", XunitCancellationToken);
        await container.WriteFileAsync("/filelink", new MemoryStream("new"u8.ToArray()), XunitCancellationToken);
        await container.WriteFileAsync("/dangling", new MemoryStream("created"u8.ToArray()), XunitCancellationToken);
        await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.CopyToContainerAsync(directory.FullPath / "tool", "/missing/", XunitCancellationToken));

        var exec = await container.ExecAsync(options => options.Command.AddRange(["sh", "-c", "readlink /dirlink; readlink /filelink; readlink /dangling; cat /real/dir/tool /real/dir/folder/nested /real/file /real/new; [ -e /missing ] || echo ' none'"]), XunitCancellationToken);
        Assert.Equal("/real/dir\nreal/file\n/real/new\ntoolnestednewcreated none\n", exec.StandardOutput);
    }

    [Fact]
    public async Task Files_CopyFromContainerKeepsThePermissionsAndTheNames()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The files are created with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files have no permissions to keep.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc, "The runtime does not copy like docker does.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await ExecShellAsync(container, """
            mkdir -p /m/s /m/private && printf run > /m/s/run.sh && chmod 755 /m/s/run.sh && printf key > /m/key && chmod 600 /m/key && touch -t 200101020304 /m/key
            printf suid > /m/suid && chmod 4755 /m/suid && printf x > '/m/a\x2db.txt' && printf y > /m/private/file && chmod 444 /m/private/file && chmod 700 /m/private
            """);

        using var directory = TemporaryDirectory.Create();
        var target = directory.FullPath / "copy";
        await container.CopyFromContainerAsync("/m", target, XunitCancellationToken);
        await container.CopyFromContainerAsync("/m/s/run.sh", directory.FullPath / "log-10:00.sh", XunitCancellationToken);
        await container.CopyFromContainerAsync("/m/key", directory.FullPath / "key", XunitCancellationToken);

        Assert.Equal("755", GetMode(target / "s" / "run.sh"));
        Assert.Equal("600", GetMode(target / "key"));
        Assert.Equal("700", GetMode(target / "private"));
        Assert.Equal("444", GetMode(target / "private" / "file"));
        Assert.Equal("x", await File.ReadAllTextAsync(Path.Combine(target, "a\\x2db.txt"), XunitCancellationToken));
        Assert.Equal("755", GetMode(directory.FullPath / "log-10:00.sh"));
        Assert.Equal("600", GetMode(directory.FullPath / "key"));
        Assert.Equal(new DateTime(2001, 1, 2, 3, 4, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(target / "key"));
        Assert.Equal(new DateTime(2001, 1, 2, 3, 4, 0, DateTimeKind.Utc), File.GetLastWriteTimeUtc(directory.FullPath / "key"));

        // The docker CLI keeps the special bits
        if (Runtime == ContainerRuntime.DockerApi)
            Assert.Equal("755", GetMode(target / "suid"));

        [System.Runtime.Versioning.UnsupportedOSPlatform("windows")]
        static string GetMode(string path) => Convert.ToString((int)File.GetUnixFileMode(path), 8);
    }

    [Fact]
    public async Task Files_CopyFromContainerReplacesAReadOnlyFile()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The file is created with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc, "The runtime does not copy like docker does.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        await ExecShellAsync(container, "printf first > /readonly && chmod 444 /readonly");

        using var directory = TemporaryDirectory.Create();
        await container.CopyFromContainerAsync("/readonly", directory.FullPath / "copy", XunitCancellationToken);
        await ExecShellAsync(container, "printf second > /readonly");
        await container.CopyFromContainerAsync("/readonly", directory.FullPath / "copy", XunitCancellationToken);

        Assert.Equal("second", await File.ReadAllTextAsync(directory.FullPath / "copy", XunitCancellationToken));
    }

    [Fact]
    public async Task Files_CopyToContainerCreatesTheDirectoryOfTheDestination()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The content is read with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc, "The runtime does not copy like docker does.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "file.txt", "content", XunitCancellationToken);
        await container.CopyToContainerAsync(directory.FullPath, "/created/", XunitCancellationToken);

        var exec = await container.ExecAsync(options => options.Command.AddRange(["cat", "/created/file.txt"]), XunitCancellationToken);
        Assert.Equal("content", exec.StandardOutput);
        await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.CopyToContainerAsync(directory.FullPath / "file.txt", "/missing/", XunitCancellationToken));
    }

    [Fact]
    public async Task Files_CopyToContainerAcceptsARelativePathWithAColon()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages || OperatingSystem.IsWindows(), "Windows does not accept a colon in the name of a file.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer, "apple/container refuses every path that contains a colon.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "log-10:00.txt", "colon", XunitCancellationToken);
        await container.CopyToContainerAsync(Path.GetRelativePath(Environment.CurrentDirectory, directory.FullPath / "log-10:00.txt"), "/tmp/colon", XunitCancellationToken);

        var exec = await container.ExecAsync(options => options.Command.AddRange(["cat", "/tmp/colon"]), XunitCancellationToken);
        Assert.Equal("colon", exec.StandardOutput);
    }

    [Fact]
    public async Task Files_ReadAndWriteOnATmpfs()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "Windows containers have no tmpfs.");

        var definition = CreateHttpServerDefinition();
        definition.Mounts.AddTmpfs("/scratch");
        await using var container = await StartWithRetryAsync(definition);

        using var directory = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(directory.FullPath / "copied.txt", "copied", XunitCancellationToken);

        await container.WriteFileAsync("/scratch/written.txt", new MemoryStream("written"u8.ToArray()), XunitCancellationToken);
        await container.CopyToContainerAsync(directory.FullPath / "copied.txt", "/scratch", XunitCancellationToken);
        await Assert.ThrowsAsync<NotSupportedException>(() => container.CopyToContainerAsync(directory.FullPath, "/scratch", XunitCancellationToken));
        await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.WriteFileAsync("/scratch/missing/file", new MemoryStream("x"u8.ToArray()), XunitCancellationToken));

        var exec = await container.ExecAsync(options => options.Command.AddRange(["cat", "/scratch/written.txt", "/scratch/copied.txt"]), XunitCancellationToken);
        Assert.Equal("writtencopied", exec.StandardOutput);

        await container.CopyFromContainerAsync("/scratch/written.txt", directory.FullPath / "new" / "downloaded.txt", XunitCancellationToken);
        Assert.Equal("written", await File.ReadAllTextAsync(directory.FullPath / "new" / "downloaded.txt", XunitCancellationToken));

        await using var status = await container.OpenReadAsync("/proc/1/status", XunitCancellationToken);
        using var reader = new StreamReader(status);
        Assert.Contains("Name:", await reader.ReadToEndAsync(XunitCancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Files_WriteALargeFileToAMissingDirectoryReportsTheDirectory()
    {
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer, "apple/container hangs on a copy it cannot complete.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => container.WriteFileAsync("/nope/file.bin", new MemoryStream(new byte[20 * 1024 * 1024]), XunitCancellationToken));
        Assert.Contains("nope", exception.Message, StringComparison.Ordinal);
        if (Runtime == ContainerRuntime.DockerApi)
            Assert.Equal(System.Net.HttpStatusCode.NotFound, exception.StatusCode);
    }

    [Fact]
    public async Task ExecAsync_KeepsTheExactTextOfTheOutput()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        foreach (var (command, expected) in new[] { ("printf 'a\\n'", "a\n"), ("printf 'a'", "a"), ("printf 'a\\r\\nb\\rc\\n\\n'", "a\r\nb\rc\n\n") })
        {
            var exec = await container.ExecAsync(options => options.Command.AddRange(["sh", "-c", command]), XunitCancellationToken);
            Assert.Equal(expected, exec.StandardOutput);
        }
    }

    [Fact]
    public async Task ExecAsync_ReturnsWhenTheCommandExitsBeforeTheEndOfItsInput()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        var pipe = new System.IO.Pipelines.Pipe();
        await pipe.Writer.WriteAsync("one\n"u8.ToArray(), XunitCancellationToken);

        // The writer is never completed
        var exec = await container.ExecAsync(options =>
        {
            options.Command.AddRange(["head", "-n1"]);
            options.StandardInput = InputSource.FromStream(pipe.Reader.AsStream());
        }, XunitCancellationToken).WaitAsync(TimeSpan.FromSeconds(60), XunitCancellationToken);

        Assert.Equal(0, exec.ExitCode);
        Assert.Equal("one\n", exec.StandardOutput);
    }

    [Fact]
    public async Task Environment_ALongValueReachesTheContainer()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The variables are read with a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.Wslc, "The values are on the command line, whose length is limited.");

        var definition = CreateHttpServerDefinition();
        definition.Environment.Add("LONG_VALUE", new string('x', 70_000));
        await using var container = await StartWithRetryAsync(definition);

        var exec = await container.ExecAsync(options =>
        {
            options.Command.AddRange(["sh", "-c", "echo ${#LONG_VALUE} ${#EXEC_VALUE}"]);
            options.Environment.Add("EXEC_VALUE", new string('y', 80_000));
        }, XunitCancellationToken);
        Assert.Equal("70000 80000\n", exec.StandardOutput);
    }

    [Fact]
    public async Task GetLogsAsync_ReturnsALongLineUnchanged()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The command is run with a POSIX shell.");

        const string FakeTimestamp = "2026-12-22T12:18:40.175710838Z ";
        var definition = CreateHttpServerDefinition();
        definition.Command.Clear();
        definition.Command.AddRange(["sh", "-c", $"head -c 300000 /dev/zero | tr '\\0' x; echo; head -c 20000 /dev/zero | tr '\\0' '~' | sed 's/~/{FakeTimestamp}/g'; echo; echo SERVER READY; exec httpd -f -p 8080"]);
        await using var container = await StartWithRetryAsync(definition);

        var messages = new List<string>();
        await foreach (var entry in container.GetLogsAsync(new ContainerLogsOptions { Follow = false }, XunitCancellationToken))
            messages.Add(entry.Message);

        Assert.Equal(new string('x', 300_000), messages[0]);
        Assert.Equal(string.Concat(Enumerable.Repeat(FakeTimestamp, 20_000)), messages[1]);
    }

    [Fact]
    public async Task InspectAsync_ReportsTheAddressOfTheContainer()
    {
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.Podman, "A rootless container has no address.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.Wslc, "The address is not documented.");

        await using var container = await StartWithRetryAsync(CreateHttpServerDefinition());
        var info = await container.InspectAsync(XunitCancellationToken);
        Assert.True(System.Net.IPAddress.TryParse(info.IPAddress, out _), $"'{info.IPAddress}' is not an address.");
    }

    [Fact]
    public async Task DockerfileImage_SupportsHeredocsAndReportsTheOutputOfAFailure()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The Dockerfile uses a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.Wslc, "The builder of wslc is not documented.");

        using var context = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", """
            FROM --platform=$BUILDPLATFORM busybox:1.37 AS base
            COPY <<EOF /heredoc.txt
            from heredoc
            EOF
            RUN --mount=type=cache,target=/cache touch /cache/x

            FROM base AS broken
            RUN echo reason-of-the-failure && exit 7
            """, XunitCancellationToken);

        await using (var container = await StartWithRetryAsync(CreateDefinition("base")))
        {
            var exec = await container.ExecAsync(options => options.Command.AddRange(["cat", "/heredoc.txt"]), XunitCancellationToken);
            Assert.Equal("from heredoc\n", exec.StandardOutput);
        }

        await using var broken = CreateDefinition("broken").CreateContainer();
        var exception = await Assert.ThrowsAsync<ContainerRuntimeException>(() => broken.EnsureCreatedAsync(XunitCancellationToken));
        Assert.Contains("reason-of-the-failure\n", exception.Message + "\n", StringComparison.Ordinal);

        ContainerDefinition CreateDefinition(string target)
        {
            var definition = new ContainerDefinition(ImageSource.FromDockerfile(context.FullPath / "Dockerfile", context.FullPath, new DockerfileBuildOptions { Target = target })) { Runtime = Runtime };
            definition.Command.AddRange(["sh", "-c", "echo SERVER READY; exec sleep 3600"]);
            definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
            definition.Logging.Logger = XUnitLogger.CreateLogger();
            return definition;
        }
    }

    protected ContainerDefinition CreateShellDefinition(string script)
    {
        var definition = new ContainerDefinition(new RegistryImage(ContainerImage)) { Runtime = Runtime };
        definition.Command.AddRange(["sh", "-c", script]);
        definition.Logging.Logger = XUnitLogger.CreateLogger();
        return definition;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnsureCreatedAsync_LeavesNoContainerWhenItIsCanceledOrDisposed(bool dispose)
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The container runs a POSIX shell.");

        // The runtime does not stop a creation when its client leaves. The delays cover the moments of a creation.
        await using (var container = await StartWithRetryAsync(CreateShellDefinition("sleep 300")))
        {
        }

        var names = new List<string>();
        for (var i = 0; i < 10; i++)
        {
            var definition = CreateShellDefinition("sleep 300");
            definition.Name = "meziantou-tc-test-canceled-" + Guid.NewGuid().ToString("N");
            names.Add(definition.Name);

            var delay = TimeSpan.FromMilliseconds(i * (Runtime == ContainerRuntime.DockerApi ? 3 : 20));
            var container = definition.CreateContainer();
            if (dispose)
            {
                var creation = container.EnsureCreatedAsync(XunitCancellationToken);
                await Task.Delay(delay, XunitCancellationToken);
                await container.DisposeAsync();
                try
                {
                    await creation;
                }
                catch (ObjectDisposedException)
                {
                }
            }
            else
            {
                using var cts = new CancellationTokenSource(delay);
                try
                {
                    await container.EnsureCreatedAsync(cts.Token);
                }
                catch (OperationCanceledException)
                {
                }

                await container.DisposeAsync();
            }
        }

        await Task.Delay(TimeSpan.FromMilliseconds(500), XunitCancellationToken);
        foreach (var name in names)
            Assert.False(await Runtime.ExistsAsync(name, XunitCancellationToken), $"The container '{name}' was left behind.");
    }

    [Fact]
    public async Task StartAsync_ConcurrentCallsShareTheContainer()
    {
        await using var container = CreateHttpServerDefinition().CreateContainer();

        await Task.WhenAll(container.StartAsync(XunitCancellationToken), container.StartAsync(XunitCancellationToken));

        Assert.Equal(ContainerState.Running, (await container.InspectAsync(XunitCancellationToken)).State);
    }

    [Theory]
    [InlineData("port", "sleep 1; echo boom >&2; exit 3")]
    [InlineData("port", "echo boom >&2; exit 3")]
    [InlineData("http", "sleep 1; echo boom >&2; exit 3")]
    [InlineData("command", "sleep 1; echo boom >&2; exit 3")]
    [InlineData("log", "sleep 1; echo boom >&2; exit 3")]
    public async Task Wait_FailsWhenTheContainerExits(string strategy, string script)
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The container runs a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer && strategy is "port", "apple/container accepts the connections to a published port before the container listens.");

        var definition = CreateShellDefinition(script);
        AddHttpPortBinding(definition);
        definition.WaitStrategies.Add(strategy switch
        {
            "port" => Wait.ForPort(8080),
            "http" => Wait.ForHttp(8080, "/"),
            "command" => Wait.ForCommand("false"),
            _ => Wait.ForLogMessage("ready"),
        });

        await using var container = definition.CreateContainer();
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => container.StartAsync(XunitCancellationToken));

        Assert.Contains("boom", exception.Message);

        // apple/container does not report the exit code of a container that is not attached
        if (Runtime != ContainerRuntime.AppleContainer)
            Assert.Contains("exit code 3", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Logging_ForwardsTheLinesWrittenUntilTheContainerExits(bool stop)
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The container runs a POSIX shell.");

        var logger = new CollectingLogger();
        var definition = CreateShellDefinition(stop
            ? "trap 'echo shutting down; echo bye; exit 0' TERM; echo started; while true; do sleep 0.1; done"
            : "i=0; while [ $i -lt 200 ]; do echo line $i; i=$((i+1)); done; echo bye; exit 1");
        definition.Logging.Logger = logger;
        if (stop)
            definition.WaitStrategies.Add(Wait.ForLogMessage("started"));

        await using (var container = definition.CreateContainer())
        {
            await container.StartAsync(XunitCancellationToken);
            if (stop)
            {
                await container.StopAsync(XunitCancellationToken);
                Assert.Contains("bye", logger.Messages);
            }
            else
            {
                while ((await container.InspectAsync(XunitCancellationToken)).State is ContainerState.Running)
                    await Task.Delay(50, XunitCancellationToken);
            }
        }

        if (stop)
        {
            Assert.Equal(["started", "shutting down", "bye"], logger.Messages);
        }
        else
        {
            Assert.HasCount(201, logger.Messages);
            Assert.Equal("bye", logger.Messages.Last());
        }
    }

    private sealed class CollectingLogger : ILogger
    {
        private readonly ConcurrentQueue<string> _messages = new();

        /// <summary>Gets the lines of the container. The runtime also logs which daemon it uses.</summary>
        public string[] Messages => _messages.Where(static message => !message.StartsWith("Using the Docker Engine API", StringComparison.Ordinal)).ToArray();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => _messages.Enqueue(formatter(state, exception));
    }

    [Fact]
    public async Task Reuse_WaitsForTheCurrentRunOfAContainerThatIsStarting()
    {
        global::Xunit.Assert.SkipWhen(UseWindowsContainerImages, "The container runs a POSIX shell.");
        global::Xunit.Assert.SkipWhen(Runtime == ContainerRuntime.AppleContainer || Runtime == ContainerRuntime.Wslc, "The runtime does not report when the container exited with the clock of the logs.");

        var reuseId = "tests-" + Guid.NewGuid().ToString("N");
        try
        {
            var first = Create(XUnitLogger.CreateLogger());
            await first.StartAsync(XunitCancellationToken);
            await first.StopAsync(XunitCancellationToken);

            var restart = first.StartAsync(XunitCancellationToken);
            while ((await first.InspectAsync(XunitCancellationToken)).State is not ContainerState.Running)
                await Task.Delay(50, XunitCancellationToken);

            var logger = new CollectingLogger();
            await using var second = Create(logger);
            await second.StartAsync(XunitCancellationToken);
            var messages = new List<string>();
            await foreach (var entry in second.GetLogsAsync(new ContainerLogsOptions { Follow = false }, XunitCancellationToken))
                messages.Add(entry.Message);

            Assert.Contains("SERVER READY run 2", messages);
            await restart;

            // The lines are forwarded by another stream than the one of the wait
            while (!logger.Messages.Contains("SERVER READY run 2", StringComparer.Ordinal))
                await Task.Delay(50, XunitCancellationToken);

            Assert.Equal(["SERVER READY run 2"], logger.Messages.Where(static message => message.Contains("SERVER", StringComparison.Ordinal)));
            await first.DisposeAsync();
        }
        finally
        {
            await Runtime.DeleteAsync(ResourceNaming.GetReuseName(reuseId), CancellationToken.None);
        }

        TemporaryContainer Create(ILogger logger)
        {
            var definition = CreateShellDefinition("trap 'exit 0' TERM; if [ -e /ran ]; then sleep 3; echo SERVER READY run 2; else touch /ran; echo SERVER READY run 1; fi; while true; do sleep 0.1; done");
            definition.ReuseId = reuseId;
            definition.WaitStrategies.Add(Wait.ForLogMessage("SERVER READY"));
            definition.Logging.Logger = logger;
            return definition.CreateContainer();
        }
    }

    [Fact]
    public async Task TwoContainers_SameExposedPort_GetDifferentMappedPorts()
    {
        await using var container1 = await StartWithRetryAsync(CreateHttpServerDefinition());
        await using var container2 = await StartWithRetryAsync(CreateHttpServerDefinition());

        var port1 = container1.GetMappedPort(8080);
        var port2 = container2.GetMappedPort(8080);

        Assert.True(port1 > 0);
        Assert.True(port2 > 0);
        Assert.NotEqual(port1, port2);
    }

    private async Task<string> GetIndexContentAsync(TemporaryContainer container)
    {
        if (Runtime == ContainerRuntime.AppleContainer)
        {
            var exec = await container.ExecAsync(options =>
            {
                options.Command.Add("sh");
                options.Command.Add("-c");
                options.Command.Add("wget -qO- http://127.0.0.1:8080/");
            }, XunitCancellationToken);

            Assert.Equal(0, exec.ExitCode);
            return exec.StandardOutput.Trim();
        }

        var port = container.GetMappedPort(8080);
        return await GetStringWithRetryAsync(new Uri($"http://127.0.0.1:{port}/"), XunitCancellationToken);
    }

    protected static Task<TemporaryContainer> StartWithRetryAsync(ContainerDefinition definition)
    {
        return ContainerTestHelper.StartWithRetryAsync(definition, XunitCancellationToken);
    }
}
