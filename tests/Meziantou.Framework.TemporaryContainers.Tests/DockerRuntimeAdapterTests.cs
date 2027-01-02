using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Tests;

public sealed class DockerRuntimeAdapterTests
{
    [Fact]
    public void FormatCommand_QuotesArgumentsContainingSpaces()
    {
        var command = ContainerCli.FormatCommand("docker", ["create", "--name", "my container", "busybox:1.37"]);

        Assert.Equal("""docker create --name "my container" busybox:1.37""", command);
    }

    [Fact]
    public void FormatCommand_EscapesQuotesInsideArguments()
    {
        var command = ContainerCli.FormatCommand("docker", ["exec", "-c", "echo \"hi\"", "busybox"]);

        Assert.Equal("""docker exec -c "echo \"hi\"" busybox""", command);
    }

    [Theory]
    [InlineData("C:\\data\\file.txt", "C:\\data\\file.txt")]
    [InlineData("C:\\it's\\file.txt", "C:\\it''s\\file.txt")]
    [InlineData("x\u2018; calc; \u2018", "x\u2018\u2018; calc; \u2018\u2018")]
    [InlineData("x\u2019; calc; \u2019", "x\u2019\u2019; calc; \u2019\u2019")]
    [InlineData("x\u201A; calc; \u201A", "x\u201A\u201A; calc; \u201A\u201A")]
    [InlineData("x\u201B; calc; \u201B", "x\u201B\u201B; calc; \u201B\u201B")]
    [InlineData("\u201Cdouble\u201D", "\u201Cdouble\u201D")]
    public void EscapePowerShellSingleQuotedString_DoublesEverySingleQuote(string value, string expected)
    {
        // PowerShell ends a single-quoted string at the typographic single quotes too, not only at the apostrophe.
        Assert.Equal(expected, ExecutableContainerRuntime.EscapePowerShellSingleQuotedString(value));
    }

    [Fact]
    public void FormatCommand_RedactsEnvironmentVariableValues()
    {
        var command = ContainerCli.FormatCommand("docker", ["create", "--env", "POSTGRES_PASSWORD=hunter2", "-e", "TOKEN=abc", "postgres:16"]);

        Assert.Equal("docker create --env POSTGRES_PASSWORD=*** -e TOKEN=*** postgres:16", command);
        Assert.DoesNotContain("hunter2", command);
        Assert.DoesNotContain("abc", command);
    }

    [Fact]
    public void FormatCommand_RedactsEnvironmentVariableWithoutValue()
    {
        var command = ContainerCli.FormatCommand("docker", ["create", "--env", "PATH_FROM_HOST", "busybox:1.37"]);

        Assert.Equal("docker create --env *** busybox:1.37", command);
    }

    [Fact]
    public void FormatCommand_RedactsBuildArgumentValues()
    {
        var command = ContainerCli.FormatCommand("docker", ["build", "--build-arg", "NUGET_TOKEN=hunter2", "."]);

        Assert.Equal("docker build --build-arg NUGET_TOKEN=*** .", command);
    }

    [Fact]
    public void FormatCommand_RedactsVolumeDriverOptionValues()
    {
        var command = ContainerCli.FormatCommand("docker", ["volume", "create", "--opt", "password=hunter2", "-o", "o=addr=10.0.0.1", "data"]);

        Assert.Equal("docker volume create --opt password=*** -o o=*** data", command);
    }

    [Fact]
    public void FormatCommand_KeepsArgumentsThatOnlyLookLikeEnvironmentVariables()
    {
        var command = ContainerCli.FormatCommand("docker", ["create", "--label", "owner=meziantou", "busybox:1.37"]);

        Assert.Equal("docker create --label owner=meziantou busybox:1.37", command);
    }

    [Fact]
    public void BuildLogsArgumentsMapsTheOptions()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Podman);
        var options = new ContainerLogsOptions
        {
            Since = new DateTimeOffset(2026, 1, 2, 4, 4, 5, TimeSpan.FromHours(1)).AddTicks(1234567),
            Until = new DateTimeOffset(2026, 1, 2, 3, 5, 0, TimeSpan.Zero),
            Tail = 10,
        };

        Assert.Equal("logs -f --timestamps --since 2026-01-02T03:04:05.1234567Z --until 2026-01-02T03:05:00.0000000Z --tail 10 abc", string.Join(' ', runtime.BuildLogsArguments("abc", options)));
    }

    [Fact]
    public void BuildLogsArgumentsDoesNotGiveWslcTheSelectionOptions()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);

        Assert.False(runtime.SupportsLogsSelection);
        Assert.Equal("logs --timestamps abc", string.Join(' ', runtime.BuildLogsArguments("abc", new ContainerLogsOptions { Follow = false, Since = DateTimeOffset.UnixEpoch, Tail = 1 })));
    }

    [Fact]
    public async Task PrepareImageAsyncRefusesAPlatformOnWslc()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);
        var definition = new ContainerDefinition("busybox:1.37") { Platform = "linux/arm64" };

        await Assert.ThrowsAsync<NotSupportedException>(() => runtime.PrepareImageAsync(definition, XunitCancellationToken));
    }

    [Fact]
    public async Task GetLogsAsyncRefusesToFollowTheTailOnWslc()
    {
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await foreach (var entry in ContainerRuntime.Wslc.GetLogsAsync("abc", new ContainerLogsOptions { Tail = 1 }, XunitCancellationToken))
                _ = entry;
        });
    }

    [Fact]
    public async Task GetLogsAsyncSplitsTheLinesThatAreTooLong()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "cmd.exe cannot write a line of this length.");

        const int MaximumLength = DockerStreamTextBuffer.DefaultMaximumLineLength;
        var executable = CreateScriptCli(
            posix: $$"""
                printf '2026-01-02T03:04:06.000000000Z '
                head -c {{(MaximumLength * 2).ToString(CultureInfo.InvariantCulture)}} /dev/zero | tr '\0' a
                printf '\n2026-01-02T03:04:07.000000000Z end\n'
                """,
            windows: "");
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            var entries = new List<(int Length, DateTimeOffset? Timestamp)>();
            await foreach (var entry in runtime.GetLogsAsync("abc", new ContainerLogsOptions { Follow = false }, XunitCancellationToken))
                entries.Add((entry.Message.Length, entry.Timestamp));

            var timestamp = new DateTimeOffset(2026, 1, 2, 3, 4, 6, TimeSpan.Zero);
            const int TimestampLength = 31;
            Assert.Equal([(MaximumLength - TimestampLength, timestamp), (MaximumLength, null), (TimestampLength, null), (3, timestamp.AddSeconds(1))], entries);
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task GetLogsAsyncSelectsTheNewestEntriesOnWslc()
    {
        // The oldest entry is written last, to the other stream: the last entries are the newest, not the last to arrive.
        var executable = CreateScriptCli(
            posix: """
                echo '2026-01-02T03:04:06.000000000Z out-1'
                echo '2026-01-02T03:04:07.000000000Z out-2'
                echo '2026-01-02T03:04:05.000000000Z err-1' >&2
                """,
            windows: """
                @echo 2026-01-02T03:04:06.000000000Z out-1
                @echo 2026-01-02T03:04:07.000000000Z out-2
                @echo 2026-01-02T03:04:05.000000000Z err-1 1>&2
                """);
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Wslc), DockerContainerRuntime.Flavor.Wslc, executable);

            var messages = new List<string>();
            await foreach (var entry in runtime.GetLogsAsync("abc", new ContainerLogsOptions { Follow = false, Tail = 2 }, XunitCancellationToken))
                messages.Add(entry.Message);

            Assert.Equal(["out-1", "out-2"], messages);
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public void DockerUsesDockerDialect()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);

        Assert.True(runtime.SupportsPause);
        Assert.True(runtime.SupportsRestart);
        Assert.True(runtime.LogsIncludeTimestamps);
        Assert.Equal("rm -f -v abc", string.Join(' ', runtime.BuildRemoveArguments("abc")));
        Assert.Equal("cp src abc:/dst", string.Join(' ', runtime.BuildCopyToContainerArguments("abc", "src", "/dst")));
        Assert.Equal("cp abc:/src dst", string.Join(' ', runtime.BuildCopyFromContainerArguments("abc", "/src", "dst")));
        Assert.Contains("--timestamps", runtime.BuildLogsArguments("abc", new ContainerLogsOptions()));
        Assert.Equal("version --format {{.Server.Os}}", string.Join(' ', runtime.BuildProbeArguments()));
        Assert.Equal("logs --timestamps abc", string.Join(' ', runtime.BuildLogsArguments("abc", new ContainerLogsOptions { Follow = false })));
        Assert.Equal("image rm meziantou-tc/abc:latest", string.Join(' ', runtime.BuildDeleteImageArguments("meziantou-tc/abc:latest")));
    }

    [Fact]
    public void PodmanUsesDockerDialect()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Podman);

        Assert.Equal("version", string.Join(' ', runtime.BuildProbeArguments()));
        Assert.Equal("rm -f -v abc", string.Join(' ', runtime.BuildRemoveArguments("abc")));
    }

    [Fact]
    public void WslcUsesDockerDialect()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);

        Assert.Equal("list -q", string.Join(' ', runtime.BuildProbeArguments()));

        // wslc has no '-v' flag on 'rm', and no volume commands at all.
        Assert.Equal("rm -f abc", string.Join(' ', runtime.BuildRemoveArguments("abc")));
        Assert.Throws<NotSupportedException>(() => runtime.BuildCreateVolumeArguments(new VolumeDefinition(), "vol"));
        Assert.Throws<NotSupportedException>(() => runtime.BuildDeleteVolumeArguments("vol"));
        Assert.Throws<NotSupportedException>(() => runtime.BuildVolumeExistsArguments("vol"));
    }

    [Fact]
    public void BuildsListArgumentsForTheCleanup()
    {
        var docker = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);
        var wslc = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);

        Assert.Equal($"ps -a --no-trunc --filter label={ResourceLabels.Managed} --format {{{{.ID}}}}", string.Join(' ', docker.BuildListManagedContainersArguments()));
        Assert.Equal($"volume ls --filter label={ResourceLabels.Managed} --format {{{{.Name}}}}", string.Join(' ', docker.BuildListManagedVolumesArguments()));

        // wslc has no '--format' for its listing and no volume commands at all.
        Assert.Equal($"list -a -q --filter label={ResourceLabels.Managed}", string.Join(' ', wslc.BuildListManagedContainersArguments()));
        Assert.Throws<NotSupportedException>(() => wslc.BuildListManagedVolumesArguments());
    }

    [Fact]
    public void BuildsVolumeArguments()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);
        var definition = new VolumeDefinition { Driver = "local" };
        definition.Labels.Add("owner", "meziantou");
        definition.DriverOptions.Add("size", "10m");

        // The library also stamps the labels that identify the run, whose values change from one run to the next.
        var createArguments = string.Join(' ', runtime.BuildCreateVolumeArguments(definition, "my-volume"));
        Assert.StartsWith("volume create --driver local --label owner=meziantou --label ", createArguments);
        Assert.Contains($"--label {ResourceLabels.Managed}=1", createArguments);
        Assert.EndsWith("--opt size=10m my-volume", createArguments);

        // '--force' is not used: podman would remove the containers still using the volume.
        Assert.Equal("volume rm my-volume", string.Join(' ', runtime.BuildDeleteVolumeArguments("my-volume")));
        Assert.Equal("volume inspect my-volume", string.Join(' ', runtime.BuildVolumeExistsArguments("my-volume")));
    }

    [Fact]
    public async Task IsSupportedAsync_ReturnsTrueWhenTheProbeCommandSucceeds()
    {
        var executable = CreateStubCli(exitCode: 0);
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            Assert.True(await runtime.IsSupportedAsync(XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task IsSupportedAsync_ReturnsFalseWhenTheProbeCommandFails()
    {
        // The daemon is not reachable: the CLI is there, but every command it runs fails.
        var executable = CreateStubCli(exitCode: 1);
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            Assert.False(await runtime.IsSupportedAsync(XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Theory]
    [InlineData("Podman", true, "/created/", "/created")]
    [InlineData("Podman", true, "/created", "/created")]
    [InlineData("Podman", true, "/", "/")]
    [InlineData("Podman", true, "//", "/")]
    [InlineData("Podman", false, "/missing/", "/missing/")]
    [InlineData("Docker", true, "/created/", "/created/")]
    public async Task CopyToContainerAsync_PodmanCreatesTheDirectoryOfTheDestination(string flavor, bool isDirectory, string destination, string expected)
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "The CLI is replaced by a POSIX shell script.");

        // podman does not create a destination that ends with a slash. A file must still fail when the directory is missing.
        var executable = CreateScriptCli(posix: "echo \"$3\" > \"$0.out\"", windows: "");
        try
        {
            using var directory = TemporaryDirectory.Create();
            var file = directory.FullPath / "file.txt";
            await File.WriteAllTextAsync(file, "", XunitCancellationToken);

            var runtime = new DockerContainerRuntime(flavor, Enum.Parse<DockerContainerRuntime.Flavor>(flavor), executable);
            await runtime.CopyToContainerAsync("abc", isDirectory ? directory.FullPath : file, destination, XunitCancellationToken);

            Assert.Equal("abc:" + expected, (await File.ReadAllTextAsync(executable + ".out", XunitCancellationToken)).Trim());
        }
        finally
        {
            File.Delete(executable);
            File.Delete(executable + ".out");
        }
    }

    [Fact]
    public async Task IsSupportedAsync_ReportsWhyTheProbeCommandFailed()
    {
        var executable = CreateScriptCli(
            posix: "echo 'the daemon is down' >&2\nexit 3",
            windows: "@echo the daemon is down 1>&2\r\n@exit /b 3");
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Wslc), DockerContainerRuntime.Flavor.Wslc, executable);

            Assert.False(await runtime.IsSupportedAsync(XunitCancellationToken));
            Assert.Equal("The command 'wslc list -q' exited with code 3. Output: the daemon is down", runtime.UnavailableReason);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => runtime.EnsureSupportedAsync(XunitCancellationToken));
            Assert.Equal("The 'Wslc' runtime is not available. The command 'wslc list -q' exited with code 3. Output: the daemon is down", exception.Message);
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task IsSupportedAsync_ReturnsFalseWhenTheExecutableCannotBeStarted()
    {
        var missing = Path.Combine(Path.GetTempPath(), "MezTC-missing-" + Guid.NewGuid().ToString("N"));
        var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, missing);

        Assert.False(await runtime.IsSupportedAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task IsSupportedAsync_CachesTheSuccessfulProbe()
    {
        var executable = CreateStubCli(exitCode: 0);
        var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);
        try
        {
            Assert.True(await runtime.IsSupportedAsync(XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }

        // The CLI is gone, so a second probe would fail: the runtime must answer from what it already knows.
        Assert.True(await runtime.IsSupportedAsync(XunitCancellationToken));
    }

    [Fact]
    public async Task ExistsAsync_ReportsAMissingContainerWhenTheDaemonAnswers()
    {
        var executable = CreateStubCli(exitCode: 0, failingCommand: "container");
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            Assert.False(await runtime.ExistsAsync("abc", XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task ExistsAsync_ThrowsWhenTheDaemonDoesNotAnswer()
    {
        // Every command fails, the probe included: that is a daemon that does not answer, not a missing container, and a
        // cleanup must not report the container as removed.
        var executable = CreateStubCli(exitCode: 1);
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            await Assert.ThrowsAsync<ContainerRuntimeException>(() => runtime.ExistsAsync("abc", XunitCancellationToken));
            await Assert.ThrowsAsync<ContainerRuntimeException>(() => runtime.DeleteAsync("abc", XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public async Task DeleteAsync_ReportsAContainerThatIsStillThere()
    {
        // 'rm' fails while 'inspect' still finds the container: the runtime could not remove it.
        var executable = CreateStubCli(exitCode: 0, failingCommand: "rm");
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);

            await Assert.ThrowsAsync<ContainerRuntimeException>(() => runtime.DeleteAsync("abc", XunitCancellationToken));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public void DockerCreateArguments_PullNothingSinceTheImageIsAlreadyPrepared()
    {
        var definition = new ContainerDefinition(new RegistryImage("busybox:1.37"));
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);

        var args = runtime.BuildCreateArguments(definition, "busybox:1.37");

        Assert.Equal("never", args[args.ToList().IndexOf("--pull") + 1]);
    }

    [Fact]
    public void CreateArguments_PassTheEnvironmentThroughAFile()
    {
        var definition = new ContainerDefinition(new RegistryImage("busybox:1.37"));
        definition.Environment.Add("PASSWORD", "hunter2");
        definition.Environment.Add("MULTILINE", "first\nsecond");
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);

        using var environmentFile = EnvironmentFile.Create(definition.Environment);
        var args = runtime.BuildCreateArguments(definition, "busybox:1.37", environmentFile);

        // The values of a command line can be read by every user of the machine; the file only by the current one.
        Assert.NotNull(environmentFile);
        Assert.Equal(environmentFile.Path, args[args.ToList().IndexOf("--env-file") + 1]);
        Assert.DoesNotContain(args, arg => arg.Contains("hunter2", StringComparison.Ordinal));
        Assert.Equal("PASSWORD=hunter2\n", File.ReadAllText(environmentFile.Path!));
        if (!OperatingSystem.IsWindows())
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(environmentFile.Path!));

        // A value that spans lines cannot be written to the file, so docker finds it in its own environment.
        Assert.Contains("MULTILINE", args);
        Assert.DoesNotContain(args, arg => arg.Contains("second", StringComparison.Ordinal));
        Assert.Equal("first\nsecond", environmentFile.ProcessVariables["MULTILINE"]);
    }

    [Fact]
    public void EnvironmentFile_PassesTheNamesThatOnlyDifferByTheirCaseSeparatelyOnWindows()
    {
        KeyValuePair<string, string>[] variables = [new("Multiline", "first\nvalue"), new("MULTILINE", "second\nvalue")];

        using var windows = EnvironmentFile.Create(variables, StringComparer.OrdinalIgnoreCase);
        var args = new List<string>();
        EnvironmentFile.AddArguments(args, variables, windows);
        Assert.Equal(["--env", "Multiline", "--env", "MULTILINE=second\nvalue"], args);
        Assert.Equal("first\nvalue", Assert.Single(windows!.ProcessVariables).Value);

        using var unix = EnvironmentFile.Create(variables, StringComparer.Ordinal);
        args.Clear();
        EnvironmentFile.AddArguments(args, variables, unix);
        Assert.Equal(["--env", "Multiline", "--env", "MULTILINE"], args);
        Assert.HasCount(2, unix!.ProcessVariables);
    }

    [Theory]
    [InlineData("tcp://docker.example.com:2376", "tcp://docker.example.com:2376")]
    [InlineData("tcp://docker.example.com", "tcp://docker.example.com:2375")]
    [InlineData("unix:///var/run/docker.sock", "unix:///var/run/docker.sock")]
    [InlineData("npipe:////./pipe/docker_engine", "npipe:////./pipe/docker_engine")]
    public void TryParseDockerHost_KeepsTheAddressTheDockerCliUses(string dockerHost, string expected)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(expected, endpoint.DockerHost);
    }

    [Fact]
    public void NamedPipeEndpoint_HasTheAddressTheDockerCliUses()
    {
        Assert.Equal("npipe:////./pipe/docker_engine", DockerApiTransport.Endpoint.ForNamedPipe(".", "docker_engine").DockerHost);
    }

    [Theory]
    [InlineData("value", true)]
    [InlineData("va lue=with spaces", true)]
    [InlineData("multi\nline", false)]
    [InlineData("carriage\rreturn", false)]
    [InlineData("\"quoted\"", false)]
    [InlineData("'quoted'", false)]
    [InlineData("with # comment", false)]
    public void EnvironmentFile_OnlyHoldsTheValuesEveryRuntimeReadsTheSameWay(string value, bool expected)
    {
        Assert.Equal(expected, EnvironmentFile.CanBeWritten("NAME", value));
    }

    [Theory]
    [InlineData(null, 8080, true, "127.0.0.1::8080")]
    [InlineData(9090, 8080, true, "127.0.0.1:9090:8080")]
    [InlineData(null, 8080, false, "8080")]
    [InlineData(9090, 8080, false, "9090:8080")]
    public void FormatPort_PublishesOnTheLoopbackAddress(int? hostPort, int port, bool hostIpSupported, string expected)
    {
        Assert.Equal(expected, DockerCreateArgumentBuilder.FormatPort(new ContainerPort(hostPort, port), hostIpSupported));
    }

    [Fact]
    public void FormatPort_EnclosesAnIPv6AddressInBrackets()
    {
        Assert.Equal("[::1]::8080", DockerCreateArgumentBuilder.FormatPort(new ContainerPort(8080) with { HostIp = "::1" }, hostIpSupported: true));
    }

    [Theory]
    [InlineData("alpine", "alpine:latest")]
    [InlineData("library/alpine", "library/alpine:latest")]
    [InlineData("alpine:3.20", "alpine:3.20")]
    [InlineData("localhost:5000/app", "localhost:5000/app:latest")]
    [InlineData("localhost:5000/app:1", "localhost:5000/app:1")]
    [InlineData("alpine@sha256:abcd", "alpine@sha256:abcd")]
    public void WithDefaultTag_AddsLatestToAnUntaggedReference(string reference, string expected)
    {
        // The Engine API pulls every tag of an untagged reference.
        Assert.Equal(expected, ImageReference.WithDefaultTag(reference));
    }

    [Theory]
    [InlineData("tcp://10.0.0.1:2375", "http://10.0.0.1:2375/")]
    [InlineData("http://10.0.0.1:2375", "http://10.0.0.1:2375/")]
    [InlineData("tcp://docker.example.com", "http://docker.example.com:2375/")]
    [InlineData("tcp://[2001:db8::1]", "http://[2001:db8::1]:2375/")]
    public void TryParseDockerHost_ResolvesTheEndpoint(string dockerHost, string expectedDisplayName)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(expectedDisplayName, endpoint.DisplayName);
    }

    [Theory]
    [InlineData("tcp://docker.example.com", "docker.example.com", 2375)]
    [InlineData("tcp://docker.example.com:", "docker.example.com", 2375)]
    [InlineData("tcp://docker.example.com/", "docker.example.com", 2375)]
    [InlineData("tcp://user@docker.example.com", "docker.example.com", 2375)]
    [InlineData("tcp://docker.example.com:80", "docker.example.com", 80)]
    [InlineData("tcp://[2001:db8::1]", "[2001:db8::1]", 2375)]
    [InlineData("tcp://[2001:db8::1]:", "[2001:db8::1]", 2375)]
    [InlineData("tcp://[2001:db8::1]:80", "[2001:db8::1]", 80)]
    [InlineData("tcp://:2376", "localhost", 2376)]
    [InlineData("tcp://", "localhost", 2375)]
    [InlineData(" tcp://docker.example.com\t", "docker.example.com", 2375)]
    [InlineData("tcp://[2001:db8::1]\n", "[2001:db8::1]", 2375)]
    public void TryParseDockerHost_CompletesATcpAddressLikeTheDockerCli(string dockerHost, string expectedHost, int expectedPort)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(expectedHost, endpoint.BaseAddress.Host);
        Assert.Equal(expectedPort, endpoint.BaseAddress.Port);
    }

    [Theory]
    [InlineData("tcp://docker.example.com", "https://docker.example.com:2375/")]
    [InlineData("tcp://[2001:db8::1]", "https://[2001:db8::1]:2375/")]
    public void TryParseDockerHost_UsesTheDefaultPortOfTheCliWithTls(string dockerHost, string expectedDisplayName)
    {
        // The docker CLI completes a missing port with 2375 even with TLS: 2376 is only the port of its default host
        var tls = new DockerApiTransport.TlsSettings(FullPath.FromPath("/certs"));

        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls, out var endpoint));

        Assert.Equal(expectedDisplayName, endpoint.DisplayName);
        Assert.Same(tls, endpoint.Tls);
    }

    [Fact]
    public void TryParseDockerHost_KeepsAnExplicitDefaultPortWithTls()
    {
        var tls = new DockerApiTransport.TlsSettings(FullPath.FromPath("/certs"));

        Assert.True(DockerApiTransport.TryParseDockerHost("tcp://docker.example.com:443", tls, out var endpoint));

        Assert.Equal(443, endpoint.BaseAddress.Port);
    }

    [Theory]
    [InlineData("tcp://docker.example.com", false, 80)]
    [InlineData("tcp://docker.example.com", true, 443)]
    [InlineData("tcp://docker.example.com:2376", true, 2376)]
    public void TryParseDockerHost_KeepsTheHostOfAContextAsWritten(string dockerHost, bool useTls, int expectedPort)
    {
        // The docker CLI does not complete the host of a context: its HTTP client connects to the default port of the scheme
        var tls = useTls ? new DockerApiTransport.TlsSettings(FullPath.FromPath("/certs")) : null;

        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls, out var endpoint, isContextHost: true));

        Assert.Equal(expectedPort, endpoint.BaseAddress.Port);
    }

    [Theory]
    [InlineData("unix:///var/run/docker.sock", "/var/run/docker.sock")]
    [InlineData("unix:///run/user/1000/docker%20sock", "/run/user/1000/docker sock")]
    public void TryParseDockerHost_ResolvesAUnixSocket(string dockerHost, string expectedPath)
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(FullPath.FromPath(expectedPath), endpoint.UnixSocketPath);
    }

    [Fact]
    public void TryParseDockerHost_UsesTlsWhenTheCliIsConfiguredForIt()
    {
        var tls = new DockerApiTransport.TlsSettings(FullPath.FromPath("/certs"));

        Assert.True(DockerApiTransport.TryParseDockerHost("tcp://docker.example.com:2376", tls, out var endpoint));

        Assert.Equal("https://docker.example.com:2376/", endpoint.DisplayName);
        Assert.Same(tls, endpoint.Tls);
    }

    [Theory]
    [InlineData(@"npipe:////./pipe/docker_engine", ".", "docker_engine")]
    [InlineData(@"npipe://server/pipe/custom", "server", "custom")]
    public void TryParseDockerHost_ResolvesANamedPipe(string dockerHost, string expectedServer, string expectedName)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(expectedServer, endpoint.NamedPipeServer);
        Assert.Equal(expectedName, endpoint.NamedPipeName);
    }

    [Theory]
    [InlineData("ssh://user@host")]
    [InlineData("unix://")]
    [InlineData("not a uri")]
    public void TryParseDockerHost_RejectsAnUnsupportedValue(string dockerHost)
    {
        Assert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out _));
    }

    [Theory]
    [InlineData("tcp://[::1:1:4:4:1:4:1:/1]:80")]
    [InlineData("tcp://[::1/64]")]
    [InlineData("tcp://[2001:db8::1][2001:db8::1]")]
    [InlineData("tcp://[2001:db8::1]x:2375")]
    [InlineData("http://[::1/64]:2375")]
    [InlineData("https://[2001:db8::1][2001:db8::1]")]
    public void TryParseDockerHost_RejectsAnIPv6AddressThatIsNotClosedBeforeThePort(string dockerHost)
    {
        // The docker CLI (Go's url.Parse) rejects them, while Uri accepts them on .NET 10, and can throw when it reads their host
        Assert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out _));
        Assert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out _, isContextHost: true));
    }

    [Theory]
    [InlineData("tcp://\u202E:80")]
    [InlineData("tcp://docker\u200E.example.com:2375")]
    [InlineData("http://\u202Adocker.example.com:2375")]
    [InlineData("tcp://:116535:@[::85]@80")]
    [InlineData("tcp://user@name@docker.example.com:2375")]
    [InlineData("tcp://us[er@docker.example.com:2375")]
    [InlineData("https://us er@docker.example.com:2376")]
    public void TryParseDockerHost_RejectsAnAddressThatTheDockerCliReadsDifferently(string dockerHost)
    {
        // Uri removes the bidirectional control characters, which the docker CLI keeps in a host that never resolves.
        // Uri ends the user information at the first '@', and the docker CLI at the last one, which it then validates.
        Assert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out _));
        Assert.False(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out _, isContextHost: true));
    }

    [Theory]
    [InlineData("tcp://10.0.0.1:2375", "10.0.0.1")]
    [InlineData("tcp://docker.example.com:2376", "docker.example.com")]
    [InlineData("ssh://user@docker.example.com", "docker.example.com")]
    [InlineData("ssh://user@docker.example.com:2222", "docker.example.com")]
    [InlineData("https://docker.example.com:2376", "docker.example.com")]
    [InlineData("tcp://[2001:db8::1]:2375", "2001:db8::1")]
    [InlineData(@"npipe://server/pipe/docker_engine", "server")]
    [InlineData("tcp://127.0.0.1:2375", null)]
    [InlineData("tcp://localhost:2375", null)]
    [InlineData("tcp://[::1]:2375", null)]
    [InlineData("ssh://core@127.0.0.1:50123", null)]
    [InlineData("unix:///var/run/docker.sock", null)]
    [InlineData(@"npipe:////./pipe/docker_engine", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void GetRemoteHost_ReadsTheHostOfARemoteDaemon(string? daemonAddress, string? expected)
    {
        Assert.Equal(expected, HostAddress.GetRemoteHost(daemonAddress));
    }

    [Theory]
    [InlineData("tcp://10.0.0.1:2375", "10.0.0.1")]
    [InlineData("tcp://localhost:2375", null)]
    [InlineData(@"npipe://server/pipe/custom", "server")]
    [InlineData(@"npipe:////./pipe/docker_engine", null)]
    public void GetRemoteHost_ReadsTheHostOfAnEngineApiEndpoint(string dockerHost, string? expected)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));
        Assert.Equal(expected, HostAddress.GetRemoteHost(endpoint));
    }

    [Fact]
    public void GetRemoteHost_AUnixSocketIsLocal()
    {
        Assert.Null(HostAddress.GetRemoteHost(DockerApiTransport.Endpoint.ForUnixSocket(FullPath.FromPath(OperatingSystem.IsWindows() ? @"C:\docker.sock" : "/var/run/docker.sock"))));
    }

    [Theory]
    [InlineData(null, null, "127.0.0.1")]
    [InlineData("", null, "127.0.0.1")]
    [InlineData("0.0.0.0", null, "127.0.0.1")]
    [InlineData("::", null, "::1")]
    [InlineData("127.0.0.1", null, "127.0.0.1")]
    [InlineData("::1", null, "::1")]
    [InlineData("192.168.1.10", null, "192.168.1.10")]
    [InlineData(null, "docker.example.com", "docker.example.com")]
    [InlineData("0.0.0.0", "docker.example.com", "docker.example.com")]
    [InlineData("::", "docker.example.com", "docker.example.com")]
    [InlineData("127.0.0.1", "docker.example.com", "docker.example.com")]
    [InlineData("10.0.0.5", "docker.example.com", "10.0.0.5")]
    public void ResolveHostAddress_UsesTheBindingOrTheDaemonHost(string? bindingAddress, string? daemonHost, string expected)
    {
        Assert.Equal(expected, HostAddress.Resolve(bindingAddress, daemonHost));
    }

    [Theory]
    [InlineData("127.0.0.1", "127.0.0.1")]
    [InlineData("docker.example.com", "docker.example.com")]
    [InlineData("::1", "[::1]")]
    public void FormatHostForUri_EnclosesAnIPv6AddressInBrackets(string host, string expected)
    {
        Assert.Equal(expected, HostAddress.FormatForUri(host));
    }

    [Fact]
    public async Task IsListeningAsync_ProbesTheSpecifiedAddress()
    {
        global::Xunit.Assert.SkipUnless(Socket.OSSupportsIPv6, "IPv6 is not supported on this machine.");

        // A service published on the IPv6 loopback address only is not reachable on 127.0.0.1.
        using var listener = new TcpListener(IPAddress.IPv6Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        Assert.True(await Strategies.PortWaitStrategy.IsListeningAsync("::1", port, TimeSpan.FromMilliseconds(200), XunitCancellationToken));
    }

    [Fact]
    public void Endpoint_ExposesTheAddressOfTheDaemon()
    {
        Assert.True(DockerApiTransport.TryParseDockerHost("tcp://docker.example.com:2375", tls: null, out var tcp));
        Assert.Equal("docker.example.com", tcp.TcpHost);
        Assert.Equal(new Uri("http://docker.example.com:2375/"), tcp.Address);

        Assert.True(DockerApiTransport.TryParseDockerHost(@"npipe:////./pipe/docker_engine", tls: null, out var pipe));
        Assert.Null(pipe.TcpHost);
        Assert.Equal("npipe", pipe.Address.Scheme);
    }

    [Fact]
    public void Endpoint_ExposesTheAddressOfAUnixSocket()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        Assert.True(DockerApiTransport.TryParseDockerHost("unix:///var/run/docker.sock", tls: null, out var endpoint));
        Assert.Null(endpoint.TcpHost);
        Assert.Equal(new Uri("unix:///var/run/docker.sock"), endpoint.Address);
    }

    [Fact]
    public void Discover_DockerHostTakesPrecedenceOverTheContext()
    {
        using var home = TemporaryDirectory.Create();
        CreateContext(home, "remote", "tcp://remote:2375");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_HOST"] = "tcp://docker-host:2375", ["DOCKER_CONTEXT"] = "remote" });

        var result = discovery.Discover();

        var endpoint = Assert.Single(result.Endpoints);
        Assert.Equal("http://docker-host:2375/", endpoint.DisplayName);
        Assert.Equal("DOCKER_HOST", endpoint.Source);
    }

    [Fact]
    public void Discover_CompletesTheTcpAddressOfDockerHost()
    {
        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, new() { ["DOCKER_HOST"] = "tcp://docker-host", ["DOCKER_TLS_VERIFY"] = "1" });

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("https://docker-host:2375/", endpoint.DisplayName);
    }

    [Fact]
    public void Discover_KeepsTheTcpAddressOfAContextAsWritten()
    {
        using var home = TemporaryDirectory.Create();
        CreateContext(home, "remote", "tcp://remote");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_CONTEXT"] = "remote" });

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal(80, endpoint.BaseAddress.Port);
        Assert.Equal("docker context 'remote'", endpoint.Source);
    }

    [Fact]
    public void Discover_ReportsAnUnsupportedDockerHost()
    {
        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, new() { ["DOCKER_HOST"] = "ssh://user@host" }, sockets: [FullPath.FromPath("/var/run/docker.sock")]);

        var result = discovery.Discover();

        Assert.Empty(result.Endpoints);
        Assert.Contains("ssh://user@host", Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void Discover_UsesTheContextOfDockerContext()
    {
        using var home = TemporaryDirectory.Create();
        CreateConfig(home, "other");
        CreateContext(home, "remote", "tcp://remote:2375");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_CONTEXT"] = "remote" });

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("http://remote:2375/", endpoint.DisplayName);
        Assert.Equal("docker context 'remote'", endpoint.Source);
        Assert.Null(endpoint.Tls);
    }

    [Fact]
    public void Discover_UsesTheCurrentContextOfConfigJson()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        using var home = TemporaryDirectory.Create();
        CreateConfig(home, "desktop-linux");
        CreateContext(home, "desktop-linux", "unix:///Users/me/.docker/run/docker.sock");
        var discovery = CreateDiscovery(home, [], sockets: [FullPath.FromPath("/var/run/docker.sock")]);

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal(FullPath.FromPath("/Users/me/.docker/run/docker.sock"), endpoint.UnixSocketPath);
        Assert.Equal("docker context 'desktop-linux'", endpoint.Source);
    }

    [Fact]
    public void Discover_ReadsTheConfigurationFromDockerConfig()
    {
        using var home = TemporaryDirectory.Create();
        using var configuration = TemporaryDirectory.Create();
        CreateConfig(home, "ignored");
        configuration.CreateTextFile("config.json", """{ "currentContext": "remote" }""");
        configuration.CreateTextFile("contexts/meta/" + DockerEndpointDiscovery.GetContextDirectoryName("remote") + "/meta.json", """{ "Name": "remote", "Endpoints": { "docker": { "Host": "tcp://remote:2375" } } }""");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_CONFIG"] = configuration.FullPath.Value });

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("http://remote:2375/", endpoint.DisplayName);
    }

    [Fact]
    public void Discover_UsesTheTlsMaterialOfTheContext()
    {
        using var home = TemporaryDirectory.Create();
        CreateConfig(home, "secure");
        CreateContext(home, "secure", "tcp://secure:2376");
        home.CreateTextFile(".docker/contexts/tls/" + DockerEndpointDiscovery.GetContextDirectoryName("secure") + "/docker/ca.pem", "");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_TLS_VERIFY"] = "1", ["DOCKER_CERT_PATH"] = "/ignored" });

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("https://secure:2376/", endpoint.DisplayName);
        Assert.NotNull(endpoint.Tls);
        Assert.Equal(home.FullPath / ".docker" / "contexts" / "tls" / DockerEndpointDiscovery.GetContextDirectoryName("secure") / "docker", endpoint.Tls.CertificateDirectory);
        Assert.True(endpoint.Tls.VerifyServerCertificate);
    }

    [Fact]
    public void Discover_HonorsSkipTlsVerifyOfTheContext()
    {
        using var home = TemporaryDirectory.Create();
        CreateConfig(home, "insecure");
        CreateContext(home, "insecure", "tcp://insecure:2376", skipTlsVerify: true);
        var discovery = CreateDiscovery(home, []);

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("https://insecure:2376/", endpoint.DisplayName);
        Assert.NotNull(endpoint.Tls);
        Assert.False(endpoint.Tls.VerifyServerCertificate);
    }

    [Fact]
    public void Discover_ReportsAMissingContext()
    {
        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, new() { ["DOCKER_CONTEXT"] = "missing" }, sockets: [FullPath.FromPath("/var/run/docker.sock")]);

        var result = discovery.Discover();

        Assert.Empty(result.Endpoints);
        Assert.Contains("'missing'", Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void Discover_ReportsAnSshContext()
    {
        using var home = TemporaryDirectory.Create();
        CreateContext(home, "ssh", "ssh://user@remote");
        var discovery = CreateDiscovery(home, new() { ["DOCKER_CONTEXT"] = "ssh" });

        var result = discovery.Discover();

        Assert.Empty(result.Endpoints);
        Assert.Contains("ssh://user@remote", Assert.Single(result.Diagnostics));
    }

    [Fact]
    public void Discover_TheDefaultContextUsesTheWellKnownSockets()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        using var home = TemporaryDirectory.Create();
        CreateConfig(home, "default");
        var discovery = CreateDiscovery(home, [], sockets: [home.FullPath / ".orbstack" / "run" / "docker.sock", home.FullPath / ".colima" / "default" / "docker.sock"]);

        var result = discovery.Discover();

        Assert.Equal(["Colima", "OrbStack"], result.Endpoints.Select(endpoint => endpoint.Source).ToArray());
        Assert.Equal(home.FullPath / ".colima" / "default" / "docker.sock", result.Endpoints[0].UnixSocketPath);
        Assert.Empty(result.Diagnostics);
    }

    [Theory]
    [InlineData(".docker/run/docker.sock", "Docker Desktop")]
    [InlineData(".colima/default/docker.sock", "Colima")]
    [InlineData(".orbstack/run/docker.sock", "OrbStack")]
    [InlineData(".rd/docker.sock", "Rancher Desktop")]
    public void Discover_FindsTheSocketOfADistribution(string relativePath, string expectedSource)
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, [], sockets: [home.FullPath / relativePath]);

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal(home.FullPath / relativePath, endpoint.UnixSocketPath);
        Assert.Equal(expectedSource, endpoint.Source);
    }

    [Fact]
    public void Discover_FindsTheRootlessSockets()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, new() { ["XDG_RUNTIME_DIR"] = "/run/user/1000" }, sockets: [FullPath.FromPath("/run/user/1000/docker.sock"), FullPath.FromPath("/run/user/1000/podman/podman.sock")]);

        var result = discovery.Discover();

        Assert.Equal(["rootless Docker", "Podman"], result.Endpoints.Select(endpoint => endpoint.Source).ToArray());
        Assert.Equal(FullPath.FromPath("/run/user/1000/podman/podman.sock"), result.Endpoints[1].UnixSocketPath);
    }

    [Fact]
    public void Discover_ReportsTheSearchedSocketsWhenNoneExists()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A unix socket path is not a Windows path.");

        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, []);

        var result = discovery.Discover();

        Assert.Empty(result.Endpoints);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Contains("/var/run/docker.sock", diagnostic);
        Assert.Contains((home.FullPath / ".orbstack" / "run" / "docker.sock").Value, diagnostic);
    }

    [Fact]
    public void Discover_UsesTheNamedPipeOnWindows()
    {
        using var home = TemporaryDirectory.Create();
        var discovery = CreateDiscovery(home, [], platform: DockerHostPlatform.Windows);

        var endpoint = Assert.Single(discovery.Discover().Endpoints);

        Assert.Equal("docker_engine", endpoint.NamedPipeName);
    }

    [Theory]
    [InlineData("1", null, true)]
    [InlineData(null, "1", false)]
    [InlineData("1", "1", true)]
    public void Discover_HonorsDockerTlsAndDockerTlsVerify(string? tlsVerify, string? tls, bool expectedVerify)
    {
        using var home = TemporaryDirectory.Create();
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["DOCKER_HOST"] = "tcp://docker:2376" };
        if (tlsVerify is not null)
            environment["DOCKER_TLS_VERIFY"] = tlsVerify;

        if (tls is not null)
            environment["DOCKER_TLS"] = tls;

        var endpoint = Assert.Single(CreateDiscovery(home, environment).Discover().Endpoints);

        Assert.Equal("https://docker:2376/", endpoint.DisplayName);
        Assert.NotNull(endpoint.Tls);
        Assert.Equal(expectedVerify, endpoint.Tls.VerifyServerCertificate);
        Assert.Equal(home.FullPath / ".docker", endpoint.Tls.CertificateDirectory);
    }

    [Fact]
    public void Discover_UsesPlainHttpWithoutTlsVariables()
    {
        using var home = TemporaryDirectory.Create();
        var endpoint = Assert.Single(CreateDiscovery(home, new() { ["DOCKER_HOST"] = "tcp://docker:2375", ["DOCKER_CERT_PATH"] = "/certs" }).Discover().Endpoints);

        Assert.Equal("http://docker:2375/", endpoint.DisplayName);
        Assert.Null(endpoint.Tls);
    }

    [Fact]
    public void TlsCredentials_TrustsAChainThroughTheIntermediateOfTheBundle()
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var intermediate = CreateAuthority("CN=Intermediate", root);
        using var server = CreateServerCertificate(intermediate);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", intermediate.ExportCertificatePem() + "\n" + root.ExportCertificatePem());

        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath));

        Assert.HasCount(2, credentials.Authorities);
        Assert.True(credentials.IsTrusted(new Uri("https://docker:2376"), server, chain: null, SslPolicyErrors.RemoteCertificateChainErrors));
        Assert.False(credentials.IsTrusted(new Uri("https://docker:2376"), server, chain: null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    [Fact]
    public void TlsCredentials_RejectsAChainWithoutItsIntermediate()
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var intermediate = CreateAuthority("CN=Intermediate", root);
        using var server = CreateServerCertificate(intermediate);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());

        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath));

        Assert.False(credentials.IsTrusted(new Uri("https://docker:2376"), server, chain: null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void TlsCredentials_DoesNotVerifyTheServerWithDockerTlsAlone()
    {
        using var directory = TemporaryDirectory.Create();
        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath, VerifyServerCertificate: false));

        Assert.True(credentials.IsTrusted(new Uri("https://docker:2376"), certificate: null, chain: null, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.NotNull(credentials.CreateSslOptions(new Uri("https://docker:2376")).RemoteCertificateValidationCallback);
    }

    [Fact]
    public void TlsCredentials_DisposesTheCertificates()
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());
        var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath));
        var authority = Assert.Single(credentials.Authorities);

        credentials.Dispose();

        Assert.Equal(IntPtr.Zero, authority.Handle);
    }

    [Theory]
    [InlineData("1.3.6.1.5.5.7.3.1", true)]
    [InlineData("1.3.6.1.5.5.7.3.2", false)]
    [InlineData(null, true)]
    public void TlsCredentials_OnlyTrustsTheCertificateOfAServer(string? purpose, bool expected)
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var server = CreateServerCertificate(root, purpose);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());

        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath));

        Assert.Equal(expected, credentials.IsTrusted(new Uri("https://docker:2376"), server, chain: null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Theory]
    // The alternative names of the certificate, separated by commas
    [InlineData("tcp://docker.test:2376", "CN=x", "docker.test", true)]
    [InlineData("tcp://DOCKER.test:2376", "CN=x", "other.test,docker.test", true)]
    [InlineData("tcp://docker.test.:2376", "CN=x", "docker.test", true)]
    [InlineData("tcp://my_docker:2376", "CN=x", "my_docker", true)]
    [InlineData("tcp://other.test:2376", "CN=x", "docker.test", false)]
    [InlineData("tcp://sub.docker.test:2376", "CN=x", "docker.test", false)]
    // The common name only counts without an alternative name of the same kind
    [InlineData("tcp://docker.test:2376", "CN=docker.test", null, true)]
    [InlineData("tcp://other.test:2376", "CN=docker.test", null, false)]
    [InlineData("tcp://docker.test:2376", "CN=docker.test", "other.test", false)]
    [InlineData("tcp://docker.test:2376", "CN=docker.test", "10.0.0.1", true)]
    // Wildcards
    [InlineData("tcp://a.docker.test:2376", "CN=x", "*.docker.test", true)]
    [InlineData("tcp://docker.test:2376", "CN=x", "*.docker.test", false)]
    [InlineData("tcp://a.b.docker.test:2376", "CN=x", "*.docker.test", false)]
    [InlineData("tcp://abc.docker.test:2376", "CN=x", "a*.docker.test", false)]
    [InlineData("tcp://a.docker.test:2376", "CN=*.docker.test", null, false)]
    // IP addresses
    [InlineData("tcp://10.0.0.1:2376", "CN=x", "10.0.0.1", true)]
    [InlineData("tcp://10.0.0.1:2376", "CN=10.0.0.1", null, true)]
    [InlineData("tcp://10.0.0.2:2376", "CN=x", "10.0.0.1", false)]
    [InlineData("tcp://10.0.0.1:2376", "CN=x", "docker.test", false)]
    [InlineData("tcp://[2001:db8::1]:2376", "CN=x", "2001:db8::1", true)]
    [InlineData("tcp://[2001:db8::2]:2376", "CN=x", "2001:db8::1", false)]
    [InlineData("tcp://[fe80::1%251]:2376", "CN=x", "fe80::1", true)]
    // Internationalized names
    [InlineData("tcp://b\u00FCcher.test:2376", "CN=x", "xn--bcher-kva.test", true)]
    [InlineData("tcp://xn--bcher-kva.test:2376", "CN=x", "xn--bcher-kva.test", true)]
    [InlineData("tcp://b\u00FCcher.test:2376", "CN=x", "bucher.test", false)]
    // Uri accepts this name, which is not a valid DNS name
    [InlineData("tcp://-docker:2376", "CN=-docker", null, false)]
    public void TlsCredentials_ChecksTheNameOfTheServer(string dockerHost, string subject, string? alternativeNames, bool expected)
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var server = CreateServerCertificate(root, subject: subject, alternativeNames: alternativeNames);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());
        var settings = new DockerApiTransport.TlsSettings(directory.FullPath);
        using var credentials = DockerApiTransport.TlsCredentials.Load(settings);
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, settings, out var endpoint));

        // Windows can report the errors of the chain without the name that does not match
        Assert.Equal(expected, credentials.IsTrusted(endpoint.BaseAddress, server, chain: null, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Theory]
    [InlineData("localhost", "localhost", true)]
    [InlineData("localhost", "other.test", false)]
    [InlineData("127.0.0.1", "127.0.0.1", true)]
    [InlineData("127.0.0.1", "127.0.0.2", false)]
    public async Task SendUpgradeRequestAsync_ChecksTheNameOfTheServer(string host, string alternativeName, bool expected)
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var server = CreateServerCertificate(root, subject: "CN=x", alternativeNames: alternativeName);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());
        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath));

        if (expected)
        {
            var (statusCode, _) = await SendUpgradeRequestToTlsServerAsync(server, credentials, onClientChain: null, host);
            Assert.Equal(HttpStatusCode.SwitchingProtocols, statusCode);
        }
        else
        {
            await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() => SendUpgradeRequestToTlsServerAsync(server, credentials, onClientChain: null, host));
        }
    }

    [Fact]
    public async Task SendUpgradeRequestAsync_SendsTheIntermediateCertificatesOfTheClient()
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var intermediate = CreateAuthority("CN=Intermediate", root);
        using var client = CreateServerCertificate(intermediate, "1.3.6.1.5.5.7.3.2");
        using var server = CreateServerCertificate(root);
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("ca.pem", root.ExportCertificatePem());
        directory.CreateTextFile("cert.pem", client.ExportCertificatePem() + "\n" + intermediate.ExportCertificatePem());
        directory.CreateTextFile("key.pem", client.GetECDsaPrivateKey()!.ExportPkcs8PrivateKeyPem());
        using var credentials = DockerApiTransport.TlsCredentials.Load(new DockerApiTransport.TlsSettings(directory.FullPath, VerifyServerCertificate: false));

        var received = new List<string>();
        var (statusCode, request) = await SendUpgradeRequestToTlsServerAsync(server, credentials, chain => received.AddRange(chain.ChainPolicy.ExtraStore.Select(certificate => certificate.Subject)));

        Assert.Equal(HttpStatusCode.SwitchingProtocols, statusCode);
        Assert.Equal("POST /exec/x/start HTTP/1.1", request);
        Assert.Contains("CN=Intermediate", received);
    }

    [Fact]
    public async Task SendUpgradeRequestAsync_UsesTlsForAnHttpsAddressWithoutCredentials()
    {
        using var root = CreateAuthority("CN=Root", issuer: null);
        using var server = CreateServerCertificate(root);

        // The machine does not trust the certificate: what matters is that the client starts a TLS connection
        await Assert.ThrowsAsync<System.Security.Authentication.AuthenticationException>(() => SendUpgradeRequestToTlsServerAsync(server, credentials: null, onClientChain: null));
    }

    [SuppressMessage("Security", "CA5359:Do Not Disable Certificate Validation", Justification = "The server only records the certificates of the client")]
    private static async Task<(HttpStatusCode StatusCode, string? RequestLine)> SendUpgradeRequestToTlsServerAsync(X509Certificate2 certificate, DockerApiTransport.TlsCredentials? credentials, Action<X509Chain>? onClientChain, string host = "localhost")
    {
        const string RequestBody = "{}";

        // SChannel cannot use an ephemeral key
        using var serverCertificate = X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), password: null);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync(XunitCancellationToken);
            await using var stream = new SslStream(client.GetStream());
            await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = serverCertificate,
                ClientCertificateRequired = onClientChain is not null,
                RemoteCertificateValidationCallback = (_, _, chain, _) =>
                {
                    if (chain is not null)
                        onClientChain?.Invoke(chain);

                    return true;
                },
            }, XunitCancellationToken);
            using var reader = new StreamReader(stream, leaveOpen: true);
            var requestLine = await reader.ReadLineAsync(XunitCancellationToken);
            while (await reader.ReadLineAsync(XunitCancellationToken) is { Length: > 0 })
            {
            }

            // The client sends the body on its own. Closing a socket that has unread data resets the connection, and the client may lose the response.
            _ = await reader.ReadBlockAsync(new char[RequestBody.Length], XunitCancellationToken);
            await stream.WriteAsync("HTTP/1.1 101 UPGRADED\r\n\r\n"u8.ToArray(), XunitCancellationToken);
            return requestLine;
        }, XunitCancellationToken);

        Assert.True(DockerApiTransport.TryParseDockerHost($"https://{host}:{((IPEndPoint)listener.LocalEndpoint).Port}", tls: null, out var endpoint));
        try
        {
            var (connection, statusCode, _) = await DockerApiTransport.SendUpgradeRequestAsync(endpoint, credentials, "/exec/x/start", RequestBody, XunitCancellationToken);
            await using (connection)
                return (statusCode, await server);
        }
        catch
        {
            // The handshake can be complete for the server when the client rejects its certificate
            await ((Task)server).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            throw;
        }
    }

    [Theory]
    [InlineData("tcp://localhost:2375", false)]
    [InlineData("tcp://127.0.0.1:2375", false)]
    [InlineData("tcp://[::1]:2375", false)]
    [InlineData("unix:///var/run/docker.sock", false)]
    [InlineData("tcp://docker.example.com:2375", true)]
    public void UsesProxy_OnlyForARemoteDaemon(string dockerHost, bool expected)
    {
        Assert.True(DockerApiTransport.TryParseDockerHost(dockerHost, tls: null, out var endpoint));

        Assert.Equal(expected, DockerApiTransport.UsesProxy(endpoint));
    }

    [Fact]
    public void GetAbsoluteHostPath_KeepsTheContentOfADirectory()
    {
        var directory = Directory.GetCurrentDirectory();

        // On Windows, this is a file of the drive 'a:'
        if (!OperatingSystem.IsWindows())
            Assert.Equal(Path.Combine(directory, "a:b.txt"), ExecutableContainerRuntime.GetAbsoluteHostPath("a:b.txt"));

        Assert.Equal(Path.Combine(directory, "dir") + Path.DirectorySeparatorChar + ".", ExecutableContainerRuntime.GetAbsoluteHostPath("dir/."));
        Assert.Equal(directory + Path.DirectorySeparatorChar + ".", ExecutableContainerRuntime.GetAbsoluteHostPath("./."));
        Assert.Equal(directory + Path.DirectorySeparatorChar + ".", ExecutableContainerRuntime.GetAbsoluteHostPath("."));
    }

    private static DockerEndpointDiscovery CreateDiscovery(TemporaryDirectory home, Dictionary<string, string> environment, IEnumerable<FullPath>? sockets = null, DockerHostPlatform platform = DockerHostPlatform.Linux)
    {
        var existingSockets = new HashSet<FullPath>(sockets ?? []);
        return new DockerEndpointDiscovery
        {
            GetEnvironmentVariable = name => environment.TryGetValue(name, out var value) ? value : null,
            HomeDirectory = home.FullPath,
            Platform = platform,
            SocketExists = existingSockets.Contains,
        };
    }

    private static void CreateConfig(TemporaryDirectory home, string currentContext)
    {
        home.CreateTextFile(".docker/config.json", $$"""{ "auths": {}, "currentContext": "{{currentContext}}" }""");
    }

    private static void CreateContext(TemporaryDirectory home, string name, string host, bool skipTlsVerify = false)
    {
        var skip = skipTlsVerify ? "true" : "false";
        home.CreateTextFile(".docker/contexts/meta/" + DockerEndpointDiscovery.GetContextDirectoryName(name) + "/meta.json", $$"""{ "Name": "{{name}}", "Metadata": {}, "Endpoints": { "docker": { "Host": "{{host}}", "SkipTLSVerify": {{skip}} } } }""");
    }

    private static X509Certificate2 CreateAuthority(string subject, X509Certificate2? issuer)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: true, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, critical: true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, critical: false));
        // Each certificate is valid within the validity of its issuer.
        var notBefore = issuer is null ? DateTimeOffset.UtcNow.AddDays(-2) : DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = issuer is null ? DateTimeOffset.UtcNow.AddDays(2) : DateTimeOffset.UtcNow.AddDays(1);
        if (issuer is null)
            return request.CreateSelfSigned(notBefore, notAfter);

        using var certificate = request.Create(issuer, notBefore, notAfter, RandomNumberGenerator.GetBytes(8));
        return certificate.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 CreateServerCertificate(X509Certificate2 issuer, string? purpose = "1.3.6.1.5.5.7.3.1", string subject = "CN=docker", string? alternativeNames = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(certificateAuthority: false, hasPathLengthConstraint: false, pathLengthConstraint: 0, critical: false));
        if (purpose is not null)
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(purpose)], critical: false));

        if (alternativeNames is not null)
        {
            var builder = new SubjectAlternativeNameBuilder();
            foreach (var name in alternativeNames.Split(','))
            {
                if (IPAddress.TryParse(name, out var address))
                    builder.AddIpAddress(address);
                else
                    builder.AddDnsName(name);
            }

            request.CertificateExtensions.Add(builder.Build());
        }

        using var certificate = request.Create(issuer, DateTimeOffset.UtcNow.AddHours(-1), DateTimeOffset.UtcNow.AddHours(12), RandomNumberGenerator.GetBytes(8));
        return certificate.CopyWithPrivateKey(key);
    }

    [Fact]
    public void ParseInspect_ReadsTheBindingsUnderNetworkSettings()
    {
        // docker and podman report one binding per address family for a port published on every interface, and podman
        // leaves HostIp empty.
        var inspectOutput =
                """
                [
                    {
                        "Id": "container-id",
                        "Name": "/test",
                        "Ports": {},
                        "Config": { "Env": ["PATH=/bin", "PASSWORD=a=b"] },
                        "NetworkSettings": {
                            "Ports": {
                                "8080/tcp": [ { "HostIp": "0.0.0.0", "HostPort": "50809" }, { "HostIp": "::", "HostPort": "50809" } ],
                                "5432/tcp": [ { "HostIp": "", "HostPort": "50810" } ],
                                "9090/tcp": null
                            }
                        }
                    }
                ]
                """;

        var container = DockerContainerInfoParser.ParseInspectOutput(inspectOutput);

        Assert.Equal(50809, container.Ports[8080]);
        Assert.Equal(50810, container.Ports[5432]);
        Assert.DoesNotContain(9090, container.Ports);
        Assert.Equal("0.0.0.0", container.PortHostIps[8080]);
        Assert.DoesNotContain(5432, container.PortHostIps);
        Assert.Equal("a=b", container.Environment["PASSWORD"]);
    }

    [Theory]
    [InlineData("""{ "Status": "running", "Health": { "Status": "unhealthy", "FailingStreak": 3, "Log": [ { "ExitCode": 1, "Output": "first" }, { "ExitCode": 1, "Output": "last" } ] } }""", ContainerHealthStatus.Unhealthy, "last")]
    [InlineData("""{ "Status": "running", "Health": { "Status": "healthy", "FailingStreak": 0, "Log": [] } }""", ContainerHealthStatus.Healthy, null)]
    [InlineData("""{ "Status": "running", "Healthcheck": { "Status": "starting", "FailingStreak": 0, "Log": null } }""", ContainerHealthStatus.Starting, null)]
    [InlineData("""{ "Status": "running", "Health": { "Status": "", "FailingStreak": 0, "Log": null } }""", ContainerHealthStatus.None, null)]
    [InlineData("""{ "Status": "running" }""", ContainerHealthStatus.None, null)]
    public void ParseInspect_ReadsTheHealth(string state, ContainerHealthStatus expectedHealth, string? expectedOutput)
    {
        // podman reports the health under 'Healthcheck' before version 4.3.
        var container = DockerContainerInfoParser.ParseInspectOutput($$"""[ { "Id": "container-id", "State": {{state}} } ]""");

        Assert.Equal(expectedHealth, container.Health);
        Assert.Equal(expectedOutput, container.HealthCheckOutput);
    }

    [Fact]
    public void ParseInspect_AnEmptyNetworkSettingsDoesNotHideTheTopLevelBindings()
    {
        var inspectOutput =
                """
                [
                    {
                        "Id": "container-id",
                        "Ports": { "8080/tcp": [ { "HostIp": "127.0.0.1", "HostPort": "50809" } ] },
                        "NetworkSettings": { "Ports": {} }
                    }
                ]
                """;

        Assert.Equal(50809, DockerContainerInfoParser.ParseInspectOutput(inspectOutput).Ports[8080]);
    }

    [Theory]
    [InlineData("1234 (dotnet) S 1 1234 1234 0 -1 4194560 100 0 0 0 1 2 0 0 20 0 21 0 98765 12345 678", "98765")]
    [InlineData("1234 (my (weird) name) R 1 1234 1234 0 -1 4194560 100 0 0 0 1 2 0 0 20 0 21 0 98765 12345 678", "98765")]
    [InlineData("1234 (dotnet) Z 1 1234 1234 0 -1 4194560 100 0 0 0 1 2 0 0 20 0 21 0 98765 12345 678", null)]
    [InlineData("1234 (dotnet) S 1", null)]
    public void ParseStartTicks_ReadsTheStartTimeOfTheProcess(string stat, string? expected)
    {
        Assert.Equal(expected, SessionIdentity.ParseStartTicks(stat));
    }

    [Fact]
    public void WslcCreateArguments_DoNotUsePullOption()
    {
        var definition = new ContainerDefinition(new RegistryImage("busybox:1.37"));

        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);
        var args = runtime.BuildCreateArguments(definition, "busybox:1.37");

        Assert.DoesNotContain("--pull", args);
    }

    [Fact]
    public void ParseInspect_UsesTopLevelPorts()
    {
        var inspectOutput =
                """
                [
                    {
                        "Id": "container-id",
                        "Name": "test",
                        "Image": "busybox:1.37",
                        "Ports": {
                            "8080/tcp": [
                                {
                                    "HostIp": "127.0.0.1",
                                    "HostPort": "50809"
                                }
                            ]
                        },
                        "State": {
                            "Status": "running",
                            "StartedAt": "2026-01-01T00:00:00Z",
                            "FinishedAt": "0001-01-01T00:00:00Z",
                            "ExitCode": 0
                        },
                        "Labels": {
                            "k": "v"
                        }
                    }
                ]
                """;

        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);
        var container = runtime.ParseInspect(inspectOutput);

        Assert.Equal(50809, container.Ports[8080]);
        Assert.Equal("v", container.Labels["k"]);
    }

    [Fact]
    public void ParseInspect_ConvertsLargeUnsignedExitCodeToSignedInt()
    {
        var inspectOutput =
                """
                [
                    {
                        "Id": "container-id",
                        "Name": "test",
                        "Image": "windows/servercore:ltsc2022",
                        "State": {
                            "Status": "exited",
                            "StartedAt": "2026-01-01T00:00:00Z",
                            "FinishedAt": "2026-01-01T00:00:10Z",
                            "ExitCode": 3221225786
                        }
                    }
                ]
                """;

        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);
        var container = runtime.ParseInspect(inspectOutput);

        Assert.Equal(unchecked((int)3221225786u), container.ExitCode);
    }

    [Fact]
    public void ParseInspect_AcceptsNullsInTheLists()
    {
        var container = Assert.Single(DockerContainerInfoParser.ParseInspectOutputs("""
            [null, { "Id": "id", "Config": { "Env": [null, "A=1"] }, "State": { "Health": { "Status": "healthy", "Log": [null] } }, "Ports": { "80/tcp": [null, { "HostPort": "8080" }] } }]
            """));

        Assert.Equal("1", container.Environment["A"]);
        Assert.Equal(8080, container.Ports[80]);
        Assert.Null(container.HealthCheckOutput);
        Assert.Throws<InvalidOperationException>(() => DockerContainerInfoParser.ParseInspectOutput("[null]"));
    }

    [Fact]
    public void ParseInspect_ReadsANegativeExitCode()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);

        Assert.Equal(-1, runtime.ParseInspect("""[{ "Id": "id", "Name": "test", "State": { "Status": "exited", "ExitCode": -1 } }]""").ExitCode);
    }

    [Theory]
    [InlineData("Loaded image: repo/app:1.2", "repo/app:1.2")]
    [InlineData("Loaded image ID: sha256:abc123", "sha256:abc123")]
    [InlineData("some noise\nLoaded image: repo/app:latest\nmore noise", "repo/app:latest")]
    [InlineData("  Loaded image: repo/app:latest  ", "repo/app:latest")]
    public void TryParseLoadedImage_ReadsTheImageReference(string output, string expected)
    {
        Assert.Equal(expected, ContainerImageOutputParser.TryParseLoadedImage(output));
    }

    [Theory]
    [InlineData("")]
    [InlineData("something went wrong")]
    public void TryParseLoadedImage_ReturnsNullWithoutAMarker(string output)
    {
        Assert.Null(ContainerImageOutputParser.TryParseLoadedImage(output));
    }

    [Fact]
    public void IsTransient_DockerApiResponse_ServerErrorIsTransient()
    {
        Assert.True(TransientError.IsTransient(ApiFailure(HttpStatusCode.ServiceUnavailable)));
        Assert.True(TransientError.IsTransient(ApiFailure(HttpStatusCode.InternalServerError)));
        Assert.True(TransientError.IsTransient(ApiFailure(HttpStatusCode.TooManyRequests)));
        Assert.True(TransientError.IsTransient(ApiFailure(HttpStatusCode.RequestTimeout)));
    }

    [Fact]
    public void IsTransient_DockerApiResponse_ClientErrorIsPermanent()
    {
        Assert.False(TransientError.IsTransient(ApiFailure(HttpStatusCode.NotFound)));
        Assert.False(TransientError.IsTransient(ApiFailure(HttpStatusCode.Unauthorized)));
        Assert.False(TransientError.IsTransient(ApiFailure(HttpStatusCode.Conflict)));
    }

    [Fact]
    public void IsTransient_InBandPullFailure_IsClassifiedFromItsMessage()
    {
        // The daemon reports a failed pull in the body of a response whose status is a success, so there is no status
        // code to classify: these are the messages the pull stream actually carries.
        Assert.True(TransientError.IsTransient(NoStatusCode("net/http: TLS handshake timeout")));
        Assert.True(TransientError.IsTransient(NoStatusCode("toomanyrequests: You have reached your pull rate limit.")));
        Assert.True(TransientError.IsTransient(NoStatusCode("received unexpected HTTP status: 503 Service Unavailable")));
        Assert.True(TransientError.IsTransient(NoStatusCode("unexpected EOF")));

        Assert.False(TransientError.IsTransient(NoStatusCode("manifest for busybox:nope not found: manifest unknown")));
        Assert.False(TransientError.IsTransient(NoStatusCode("pull access denied, repository does not exist")));

        static ContainerRuntimeException NoStatusCode(string message)
            => new("Unable to pull image 'busybox:1.37': " + message, ContainerRuntime.DockerApi, statusCode: null);
    }

    [Fact]
    public void IsTransient_CliFailure_IsClassifiedFromItsStandardError()
    {
        // Every CLI exits with the same code whatever the registry answered, so the standard error is the only clue.
        Assert.True(TransientError.IsTransient(CliFailure("Error response from daemon: toomanyrequests: too many requests")));
        Assert.True(TransientError.IsTransient(CliFailure("Error response from daemon: net/http: TLS handshake timeout")));

        Assert.False(TransientError.IsTransient(CliFailure("Error response from daemon: unauthorized: authentication required")));
        Assert.False(TransientError.IsTransient(CliFailure("Error response from daemon: manifest unknown")));

        static ContainerRuntimeException CliFailure(string standardError)
            => new("The command failed.", ContainerRuntime.Docker, "docker pull busybox:1.37", exitCode: 1, standardOutput: "", standardError);
    }

    [Fact]
    public void IsTransient_TransportFailures()
    {
        Assert.True(TransientError.IsTransient(new HttpRequestException("connection closed")));
        Assert.True(TransientError.IsTransient(new IOException("the socket was closed")));
        Assert.True(TransientError.IsTransient(new SocketException()));
        Assert.True(TransientError.IsTransient(new TimeoutException()));

        Assert.False(TransientError.IsTransient(new InvalidOperationException("boom")));
        Assert.False(TransientError.IsTransient(new NotSupportedException("boom")));
    }

    [Fact]
    public async Task RetryStrategy_ReturnsWithoutRetryingWhenTheFirstAttemptSucceeds()
    {
        var attempts = 0;
        var result = await RetryStrategy.ExecuteAsync(_ =>
        {
            attempts++;
            return Task.FromResult("ok");
        }, TransientError.IsTransient, onRetry: null, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal("ok", result);
        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RetryStrategy_RetriesATransientFailureUntilItSucceeds()
    {
        var attempts = 0;
        var result = await RetryStrategy.ExecuteAsync(_ =>
        {
            attempts++;
            return attempts < 2 ? throw new IOException("boom") : Task.FromResult("ok");
        }, TransientError.IsTransient, onRetry: null, TimeSpan.Zero, CancellationToken.None);

        Assert.Equal("ok", result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task RetryStrategy_GivesUpAfterMaxAttemptsAndRethrowsTheLastFailure()
    {
        var attempts = 0;
        var exception = await Assert.ThrowsAsync<IOException>(() => RetryStrategy.ExecuteAsync(_ =>
        {
            attempts++;
            throw new IOException("boom " + attempts);
        }, TransientError.IsTransient, onRetry: null, TimeSpan.Zero, CancellationToken.None));

        Assert.Equal(RetryStrategy.MaxAttempts, attempts);
        Assert.Equal("boom 3", exception.Message);
    }

    [Fact]
    public async Task RetryStrategy_DoesNotRetryAPermanentFailure()
    {
        var attempts = 0;
        await Assert.ThrowsAsync<ContainerRuntimeException>(() => RetryStrategy.ExecuteAsync(_ =>
        {
            attempts++;
            throw ApiFailure(HttpStatusCode.NotFound);
        }, TransientError.IsTransient, onRetry: null, TimeSpan.Zero, CancellationToken.None));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RetryStrategy_DoesNotRetryWhenTheCallerCancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        var attempts = 0;
        await Assert.ThrowsAsync<IOException>(() => RetryStrategy.ExecuteAsync(_ =>
        {
            attempts++;
            throw new IOException("boom");
        }, TransientError.IsTransient, onRetry: null, TimeSpan.Zero, cts.Token));

        Assert.Equal(1, attempts);
    }

    [Fact]
    public async Task RetryStrategy_ReportsEveryRetry()
    {
        var reported = new List<int>();
        await Assert.ThrowsAsync<IOException>(() => RetryStrategy.ExecuteAsync(_ => throw new IOException("boom"),
            TransientError.IsTransient,
            (_, attempt, _) => reported.Add(attempt),
            TimeSpan.Zero,
            CancellationToken.None));

        Assert.Equal([1, 2], reported);
    }

    [Fact]
    public void RetryStrategy_DelayGrowsExponentiallyAndCarriesAJitter()
    {
        var baseDelay = TimeSpan.FromSeconds(1);
        foreach (var attempt in Enumerable.Range(1, RetryStrategy.MaxAttempts))
        {
            var backoff = baseDelay * Math.Pow(2, attempt - 1);
            var delay = RetryStrategy.GetDelay(attempt, baseDelay);

            Assert.InRange(delay, backoff, backoff * 1.25);
        }
    }

    /// <summary>Writes a CLI that exits with <paramref name="exitCode"/> whatever it is asked to do, so the outcome of the probe can be forced.</summary>
    /// <param name="exitCode">The exit code of every command.</param>
    /// <param name="failingCommand">A first argument for which the CLI fails with the exit code 1 instead.</param>
    private static string CreateStubCli(int exitCode, string? failingCommand = null)
    {
        var path = Path.Combine(Path.GetTempPath(), "MezTC-stub-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            path += ".cmd";
            var failing = failingCommand is null ? "" : $"@if \"%1\"==\"{failingCommand}\" exit /b 1\r\n";
            File.WriteAllText(path, $"{failing}@exit /b {exitCode}\r\n");
        }
        else
        {
            path += ".sh";
            var failing = failingCommand is null ? "" : $"if [ \"$1\" = \"{failingCommand}\" ]; then exit 1; fi\n";
            File.WriteAllText(path, $"#!/bin/sh\n{failing}exit {exitCode}\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            WaitUntilExecutable(path);
        }

        return path;
    }

    private const string StubProbeVariable = "MEZTC_STUB_PROBE";

    internal static string CreateScriptCli(string posix, string windows)
    {
        var path = Path.Combine(Path.GetTempPath(), "MezTC-stub-" + Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
        {
            path += ".cmd";
            File.WriteAllText(path, windows.ReplaceLineEndings("\r\n") + "\r\n@exit /b 0\r\n");
        }
        else
        {
            path += ".sh";
            File.WriteAllText(path, "#!/bin/sh\n[ -n \"$" + StubProbeVariable + "\" ] && exit 0\n" + posix.ReplaceLineEndings("\n") + "\nexit 0\n");
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            WaitUntilExecutable(path);
        }

        return path;
    }

    // Linux refuses to run a file that a process has open for writing (ETXTBSY), and a process that another test starts
    // while the stub is written inherits the handle until it runs its own program. Once the stub has run, no process can
    // hold that handle any more, so the runtime under test starts it reliably. This run stops before the commands of the
    // stub: their output would go to the output of the tests, where a line of millions of characters blocks the CI.
    private static void WaitUntilExecutable(string path)
    {
        const int TextFileBusy = 26;

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try
            {
                var startInfo = new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = false };
                startInfo.Environment[StubProbeVariable] = "1";
                using var process = System.Diagnostics.Process.Start(startInfo)!;
                process.WaitForExit();
                return;
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is TextFileBusy && stopwatch.Elapsed <= TimeSpan.FromSeconds(30))
            {
                Thread.Sleep(10);
            }
        }
    }

    private static ContainerRuntimeException ApiFailure(HttpStatusCode statusCode)
        => new("boom", ContainerRuntime.DockerApi, statusCode);

    [Fact]
    public void BuildsTheExecOptions()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);
        var options = new ExecOptions { Tty = true, Detach = true, Privileged = true };
        options.Command.Add("ls");

        Assert.Equal("exec -t -d --privileged abc ls", string.Join(' ', runtime.BuildExecArguments("abc", options)));
    }

    [Fact]
    public void BuildsTheExecOptions_WslcRejectsDetach()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);
        var options = new ExecOptions { Detach = true };
        options.Command.Add("ls");

        Assert.Throws<NotSupportedException>(() => runtime.BuildExecArguments("abc", options));
    }

    [Fact]
    public void ExecResult_EnsureSuccessReportsTheCommandAndTheStandardError()
    {
        var success = new ExecResult(0, "out", "");
        Assert.Same(success, success.EnsureSuccess());

        var failure = new ExecResult(2, "out", "boom\n") { Command = ["sh", "-c", "exit 2"] };
        var exception = Assert.Throws<ContainerExecException>(() => failure.EnsureSuccess());
        Assert.Equal("The command exited with code 2.\nCommand: sh -c \"exit 2\"\nStandard error:\nboom", exception.Message);
        Assert.Equal("out", exception.StandardOutput);
        Assert.Equal("boom\n", exception.StandardError);
        Assert.Equal(["sh", "-c", "exit 2"], exception.Command);

        // Without a standard error, the standard output is the only clue left.
        Assert.Equal("The command exited with code 1.\nStandard output:\nout", Assert.Throws<ContainerExecException>(() => new ExecResult(1, "out", " ").EnsureSuccess()).Message);
    }

    [Fact]
    public void BuildsNetworkArguments()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);
        var definition = new NetworkDefinition { Driver = "bridge", Internal = true };
        definition.Labels.Add("owner", "meziantou");

        var createArguments = string.Join(' ', runtime.BuildCreateNetworkArguments(definition, "my-network", "instance"));
        Assert.StartsWith("network create --driver bridge --internal --label owner=meziantou --label ", createArguments);
        Assert.Contains($"--label {ResourceLabels.Managed}=1", createArguments);
        Assert.Contains($"--label {ResourceLabels.Instance}=instance", createArguments);
        Assert.EndsWith(" my-network", createArguments);
        Assert.Equal("network rm my-network", string.Join(' ', runtime.BuildDeleteNetworkArguments("my-network")));
        Assert.Equal("network inspect my-network", string.Join(' ', runtime.BuildNetworkInspectArguments("my-network")));
        Assert.Equal($"network ls --filter label={ResourceLabels.Managed} --format {{{{.Name}}}}", string.Join(' ', runtime.BuildListManagedNetworksArguments()));

        var container = new ContainerDefinition(new RegistryImage("redis:8"));
        container.Network.Add("first");
        container.Network.Add("second", "a", "b");
        var connect = Assert.Single(runtime.GetNetworksToConnectAfterCreate(container));
        Assert.Equal("network connect --alias a --alias b second abc", string.Join(' ', runtime.BuildConnectNetworkArguments("abc", connect)));
    }

    [Theory]
    [InlineData("windows", "network create --driver nat --label ")]
    [InlineData("linux", "network create --label ")]
    public async Task BuildsNetworkArguments_UsesTheNatDriverOnAWindowsDaemon(string serverOs, string expectedPrefix)
    {
        var executable = CreateScriptCli(posix: "echo " + serverOs, windows: "@echo " + serverOs);
        try
        {
            var runtime = new DockerContainerRuntime(nameof(ContainerRuntime.Docker), DockerContainerRuntime.Flavor.Docker, executable);
            Assert.True(await runtime.IsSupportedAsync(XunitCancellationToken));

            Assert.StartsWith(expectedPrefix, string.Join(' ', runtime.BuildCreateNetworkArguments(new NetworkDefinition(), "my-network")));
            Assert.StartsWith("network create --driver transparent ", string.Join(' ', runtime.BuildCreateNetworkArguments(new NetworkDefinition { Driver = "transparent" }, "my-network")));
        }
        finally
        {
            File.Delete(executable);
        }
    }

    [Fact]
    public void ParsesTheLabelsOfANetworkWhateverTheCaseOfTheOutput()
    {
        var runtime = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Docker);

        Assert.Equal("1", runtime.ParseNetworkLabels("""[{"Name":"net","Labels":{"a":"1"}}]""")!["a"]);
        Assert.Equal("1", runtime.ParseNetworkLabels("""[{"name":"net","labels":{"a":"1"}}]""")!["a"]);
        Assert.Null(runtime.ParseNetworkLabels("[]"));
    }

    [Fact]
    public void WslcRejectsSeveralNetworks()
    {
        var wslc = Assert.IsAssignableTo<DockerContainerRuntime>(ContainerRuntime.Wslc);
        var definition = new ContainerDefinition(new RegistryImage("redis:8"));
        definition.Network.Add("first");
        definition.Network.Add("second");

        Assert.False(wslc.SupportsNetworks);
        Assert.Throws<NotSupportedException>(() => wslc.GetNetworksToConnectAfterCreate(definition));
        Assert.Throws<NotSupportedException>(() => wslc.BuildCreateNetworkArguments(new NetworkDefinition(), "my-network"));
    }
}
