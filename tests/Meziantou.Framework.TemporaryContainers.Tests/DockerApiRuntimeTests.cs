using System.Formats.Tar;
using System.Buffers.Binary;
using System.Text;
using System.Net;
using System.Net.Sockets;
using Meziantou.Framework.TemporaryContainers.Internals;

namespace Meziantou.Framework.TemporaryContainers.Tests;

public sealed class DockerApiRuntimeTests
{
    [Fact]
    public async Task ReadMultiplexedLogsAsync_SplitsFramesIntoLines()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "first\nsecond\n"),
            (LogStream.Stderr, "boom\n"));

        Assert.Equal(["first", "second", "boom"], entries.Select(entry => entry.Message));
        Assert.Equal([LogStream.Stdout, LogStream.Stdout, LogStream.Stderr], entries.Select(entry => entry.Stream));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_JoinsALineSplitAcrossFrames()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "SERVER "),
            (LogStream.Stdout, "READY\n"));

        Assert.Equal("SERVER READY", Assert.Single(entries).Message);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_YieldsTheTrailingLineWithoutANewline()
    {
        // A container that writes its readiness marker with 'printf' and no '\n' still has to be reported, otherwise
        // Wait.ForLogMessage waits out the whole StartupTimeout for a message that was actually printed.
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "starting\n"),
            (LogStream.Stdout, "SERVER READY"));

        Assert.Equal(["starting", "SERVER READY"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_DoesNotEndTheTrailingLineWithACarriageReturn()
    {
        // A container writing CRLF endings that is killed between the CR and the LF. TryReadLine already drops the CR
        // from every complete line, so the trailing one must not be the only line that keeps it.
        var entries = await ReadAllAsync((LogStream.Stdout, "starting\r\nSERVER READY\r"));

        Assert.Equal(["starting", "SERVER READY"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_KeepsTheTimestampOfTheTrailingLine()
    {
        var entries = await ReadAllAsync((LogStream.Stdout, "2026-08-27T10:11:12.0000000Z SERVER READY"));

        var entry = Assert.Single(entries);
        Assert.Equal("SERVER READY", entry.Message);
        Assert.Equal(DateTimeOffset.Parse("2026-08-27T10:11:12.0000000Z", CultureInfo.InvariantCulture), entry.Timestamp);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_JoinsALongLineDeliveredInManyFrames()
    {
        // A long JSON or base64 line arrives in many frames, each of them cut anywhere, even inside a character or
        // between the CR and the LF.
        var line = string.Concat(Enumerable.Repeat("é0123456789🎉", 2000));
        var bytes = Encoding.UTF8.GetBytes("2026-08-27T10:11:12.123456789Z " + line + "\r\nnext\n");
        var frames = new List<(LogStream Stream, byte[] Payload)>();
        for (var offset = 0; offset < bytes.Length; offset += 7)
            frames.Add((LogStream.Stdout, bytes[offset..Math.Min(bytes.Length, offset + 7)]));

        using var stream = new MemoryStream(BuildRawFrames(frames));
        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal([line, "next"], entries.Select(entry => entry.Message));
        Assert.Equal(DateTimeOffset.Parse("2026-08-27T10:11:12.1234568Z", CultureInfo.InvariantCulture), entries[0].Timestamp); // rounded to 100 ns
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_KeepsTheLinesOfEachStreamApart()
    {
        var entries = await ReadAllAsync(
            (LogStream.Stdout, "out-"),
            (LogStream.Stderr, "err-"),
            (LogStream.Stdout, "line\nlast-out"),
            (LogStream.Stderr, "line\n\nlast-err"));

        Assert.Equal(["out-line", "err-line", "last-out", "last-err"], entries.Select(entry => entry.Message));
        Assert.Equal([LogStream.Stdout, LogStream.Stderr, LogStream.Stdout, LogStream.Stderr], entries.Select(entry => entry.Stream));
    }

    [Fact]
    public async Task ReadMultiplexedTextAsync_ReadsPayloadsLargerThanTheBuffers()
    {
        var text = new string('a', 100_000) + "é";
        using var stream = new MemoryStream(BuildFrames([(LogStream.Stdout, "start "), (LogStream.Stdout, text), (LogStream.Stderr, text)]));

        var (standardOutput, standardError) = await DockerApiRuntime.ReadMultiplexedTextAsync(stream, XunitCancellationToken);

        Assert.Equal("start " + text, standardOutput);
        Assert.Equal(text, standardError);
    }

    [Fact]
    public void BuildLogsEndpoint_MapsTheOptions()
    {
        var options = new ContainerLogsOptions
        {
            Since = DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_000).AddTicks(1234567),
            Until = DateTimeOffset.UnixEpoch.AddSeconds(1_700_000_060),
            Tail = 0,
            Follow = false,
            IncludeStandardOutput = false,
        };

        Assert.Equal("/containers/a%2Fb/logs?timestamps=1&stdout=0&stderr=1&follow=0&since=1700000000.123456700&until=1700000060.000000000&tail=0", DockerApiRuntime.BuildLogsEndpoint("a/b", options));
        Assert.Equal("/containers/abc/logs?timestamps=1&stdout=1&stderr=1&follow=1", DockerApiRuntime.BuildLogsEndpoint("abc", new ContainerLogsOptions()));
    }

    [Fact]
    public async Task ReadMultiplexedTextAsync_DecodesACharacterSplitAcrossFrames()
    {
        // The daemon cuts frames wherever its reads end, which can be in the middle of a character.
        var bytes = Encoding.UTF8.GetBytes("héllo 🎉 wörld");
        var frames = new List<(LogStream Stream, byte[] Payload)>();
        for (var i = 0; i < bytes.Length; i++)
            frames.Add((LogStream.Stdout, [bytes[i]]));

        frames.Add((LogStream.Stderr, Encoding.UTF8.GetBytes("é")[..1]));
        frames.Add((LogStream.Stderr, Encoding.UTF8.GetBytes("é")[1..]));

        using var stream = new OneByteAtATimeStream(BuildRawFrames(frames));
        var (standardOutput, standardError) = await DockerApiRuntime.ReadMultiplexedTextAsync(stream, XunitCancellationToken);

        Assert.Equal("héllo 🎉 wörld", standardOutput);
        Assert.Equal("é", standardError);
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReadsAStreamThatReturnsOneByteAtATime()
    {
        using var stream = new OneByteAtATimeStream(BuildFrames([(LogStream.Stdout, "first\nsecond\n")]));

        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
            entries.Add(entry);

        Assert.Equal(["first", "second"], entries.Select(entry => entry.Message));
    }

    [Fact]
    public async Task ReadMultiplexedLogsAsync_ReportsAStreamThatEndsInTheMiddleOfAFrame()
    {
        var bytes = BuildFrames([(LogStream.Stdout, "truncated\n")]);
        using var stream = new MemoryStream(bytes[..^3]);

        await Assert.ThrowsAsync<EndOfStreamException>(async () =>
        {
            await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, XunitCancellationToken))
                _ = entry;
        });
    }

    [Fact]
    public async Task ReadSingleFileAsync_ReadsAnEmptyFile()
    {
        // The tar reader has no data stream at all for an entry of size 0.
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "empty.txt")));

        await using var content = await DockerApiTarArchive.OpenSingleFileAsync(archive, "/app/empty.txt", owner: null, XunitCancellationToken);

        Assert.Equal(0, content.Length);
        Assert.Equal(0, await content.ReadAsync(new byte[16], XunitCancellationToken));
    }

    [Fact]
    public async Task ReadSingleFileAsync_RejectsADirectory()
    {
        // A directory comes with the files below it: the content of the first one is not the content of the path.
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "etc/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "etc/hostname") { DataStream = new MemoryStream("host"u8.ToArray()) });
        });

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc", owner: null, XunitCancellationToken));
    }

    [Fact]
    public async Task ReadSingleFileAsync_RejectsALinkThatWasNotResolved()
    {
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "os-release") { LinkName = "../usr/lib/os-release" }));

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc/os-release", owner: null, XunitCancellationToken));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_RecreatesEmptyFilesAndLinks()
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "data/"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/empty.txt"));
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "data/content.txt") { DataStream = new MemoryStream("content"u8.ToArray()) });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/hardlink.txt") { LinkName = "data/content.txt" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "data/symlink.txt") { LinkName = "content.txt" });
        });

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: true, XunitCancellationToken);

        Assert.Equal("", await File.ReadAllTextAsync(destination.FullPath / "empty.txt", XunitCancellationToken));
        Assert.Equal("content", await File.ReadAllTextAsync(destination.FullPath / "hardlink.txt", XunitCancellationToken));
        Assert.Equal("content.txt", new FileInfo(destination.FullPath / "symlink.txt").LinkTarget);
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_AcceptsADestinationWithATrailingSeparator()
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "a.txt") { DataStream = new MemoryStream("a"u8.ToArray()) }));

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath.Value + Path.DirectorySeparatorChar, stripFirstSegment: false, XunitCancellationToken);

        Assert.Equal("a", await File.ReadAllTextAsync(destination.FullPath / "a.txt", XunitCancellationToken));
    }

    [Theory]
    [InlineData("../escaped.txt")]
    [InlineData("data/../../escaped.txt")]
    public async Task ExtractToDirectoryAsync_RejectsAnEntryOutsideOfTheDestination(string entryName)
    {
        using var destination = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, entryName) { DataStream = new MemoryStream("x"u8.ToArray()) }));

        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath / "out", stripFirstSegment: false, XunitCancellationToken));
        Assert.False(File.Exists(destination.FullPath / "escaped.txt"));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_DoesNotWriteThroughALinkOfTheArchive()
    {
        // A link to a directory outside of the destination, then a file below the link: writing it would land outside.
        using var destination = TemporaryDirectory.Create();
        using var outside = TemporaryDirectory.Create();
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = outside.FullPath });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "link/escaped.txt") { DataStream = new MemoryStream("x"u8.ToArray()) });
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: false, XunitCancellationToken));
        Assert.False(File.Exists(outside.FullPath / "escaped.txt"));
    }

    [Fact]
    public async Task ExtractToDirectoryAsync_DoesNotReadThroughALinkOfTheArchiveForAHardLink()
    {
        // A link to a file outside of the destination, then a hard link to the link, as 'ln -s ... link; ln -P link
        // hardlink' produces: copying the target of the hard link would copy the host file into the destination.
        using var destination = TemporaryDirectory.Create();
        using var outside = TemporaryDirectory.Create();
        var secret = outside.FullPath / "secret.txt";
        await File.WriteAllTextAsync(secret, "secret", XunitCancellationToken);
        using var archive = await CreateArchiveAsync(writer =>
        {
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "link") { LinkName = secret });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/hardlink") { LinkName = "link" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "relative") { LinkName = "data/hardlink" });
            writer.WriteEntry(new PaxTarEntry(TarEntryType.HardLink, "data/relative") { LinkName = "relative" });
        });

        await DockerApiTarArchive.ExtractToDirectoryAsync(archive, destination.FullPath, stripFirstSegment: false, XunitCancellationToken);

        // The hard links are the links themselves, with the same target, like 'docker cp' extracts them.
        Assert.Equal(secret.Value, new FileInfo(destination.FullPath / "data" / "hardlink").LinkTarget);
        Assert.Equal("data/hardlink", new FileInfo(destination.FullPath / "data" / "relative").LinkTarget);
        foreach (var file in Directory.EnumerateFiles(destination.FullPath, "*", SearchOption.AllDirectories))
        {
            if (new FileInfo(file).LinkTarget is null)
                Assert.NotEqual("secret", await File.ReadAllTextAsync(file, XunitCancellationToken));
        }
    }

    [Fact]
    public async Task CreateForDirectoryAsync_KeepsTheExecutableBitAndTheLinks()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows files have no executable bit.");

        using var context = TemporaryDirectory.Create();
        var script = context.FullPath / "entrypoint.sh";
        await File.WriteAllTextAsync(script, "#!/bin/sh\n", XunitCancellationToken);
        File.SetUnixFileMode(script, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        await File.WriteAllTextAsync(context.FullPath / "empty.txt", "", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "sub");
        File.CreateSymbolicLink(context.FullPath / "link", "entrypoint.sh");

        using var archive = new MemoryStream();
        using var destination = new NonSeekableStream(archive);
        await DockerApiTarArchive.WriteDirectoryAsync(destination, context.FullPath, entryPrefix: "", additionalFile: null, ignore: null, XunitCancellationToken);
        archive.Position = 0;

        var entries = new Dictionary<string, TarEntry>(StringComparer.Ordinal);
        using var reader = new TarReader(archive);
        while (await reader.GetNextEntryAsync(copyData: false, XunitCancellationToken) is { } entry)
            entries[entry.Name] = entry;

        Assert.True(entries["entrypoint.sh"].Mode.HasFlag(UnixFileMode.UserExecute));
        Assert.Equal(TarEntryType.RegularFile, entries["empty.txt"].EntryType);
        Assert.Equal(TarEntryType.Directory, entries["sub/"].EntryType);
        Assert.Equal(TarEntryType.SymbolicLink, entries["link"].EntryType);
        Assert.Equal("entrypoint.sh", entries["link"].LinkName);
    }

    [Fact]
    public async Task EnsureSeekableAsync_CopiesAStreamOfUnknownLengthToAFileOnlyTheCurrentUserCanRead()
    {
        using var seekable = new MemoryStream("content"u8.ToArray());
        Assert.Same(seekable, await DockerApiTarArchive.EnsureSeekableAsync(seekable, XunitCancellationToken));

        string path;
        using var source = new NonSeekableStream(new MemoryStream("content"u8.ToArray()));
        await using (var copy = await DockerApiTarArchive.EnsureSeekableAsync(source, XunitCancellationToken))
        {
            path = Assert.IsType<TemporaryFileStream>(copy).FilePath;
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            Assert.Equal(7, copy.Length);
            using var reader = new StreamReader(copy);
            Assert.Equal("content", await reader.ReadToEndAsync(XunitCancellationToken));
        }

        Assert.False(File.Exists(path), "The temporary copy was not deleted.");
    }

    [Fact]
    public async Task WriteFileAsync_StreamsTheArchiveThatOpenSingleFileAsyncReadsBack()
    {
        var content = new byte[1024 * 1024 + 17];
        System.Security.Cryptography.RandomNumberGenerator.Fill(content);

        // Neither side can seek: the archive goes to the body of a request, and comes back from the body of a response.
        using var archive = new MemoryStream();
        using var destination = new NonSeekableStream(archive);
        using (var source = new MemoryStream(content))
            await DockerApiTarArchive.WriteFileAsync(destination, "data.bin", source, DockerApiTarArchive.RegularFileMode, XunitCancellationToken);

        using var owner = new DisposeTracker();
        await using (var file = await DockerApiTarArchive.OpenSingleFileAsync(new OneByteAtATimeStream(archive.ToArray()), "/data.bin", owner, XunitCancellationToken))
        {
            Assert.False(file.CanSeek);
            Assert.Equal(content.Length, file.Length);

            using var result = new MemoryStream();
            await file.CopyToAsync(result, XunitCancellationToken);
            Assert.Equal(content, result.ToArray());
            Assert.False(owner.IsDisposed);
        }

        Assert.True(owner.IsDisposed, "Disposing the stream did not dispose the response it reads from.");
    }

    [Fact]
    public async Task OpenSingleFileAsync_DisposesTheOwnerWhenThePathIsNotAFile()
    {
        using var archive = await CreateArchiveAsync(writer => writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, "etc/")));
        using var owner = new DisposeTracker();

        await Assert.ThrowsAsync<FileNotFoundException>(() => DockerApiTarArchive.OpenSingleFileAsync(archive, "/etc", owner, XunitCancellationToken));

        Assert.True(owner.IsDisposed);
    }

    [Fact]
    public void Reaper_FormatsDurationsTheWayGoParsesThem()
    {
        Assert.Equal("10s", ContainerReaper.FormatDuration(TimeSpan.FromSeconds(10)));
        Assert.Equal("60s", ContainerReaper.FormatDuration(TimeSpan.FromMinutes(1)));
        Assert.Equal("1500ms", ContainerReaper.FormatDuration(TimeSpan.FromMilliseconds(1500)));
    }

    [Fact]
    public void Reaper_FiltersOnTheSessionLabel()
    {
        Assert.Equal("label=meziantou.tc.session%3Dabc\n", ContainerReaper.BuildFilter("abc"));
    }

    [Fact]
    public async Task Reaper_ReadsTheAcknowledgementOneByteAtATime()
    {
        // Every read returns a single byte, so an answer is only accepted when it is read to the end of its line. The
        // byte after the line belongs to the monitor of the connection, and must still be there.
        using var stream = new OneByteAtATimeStream(Encoding.UTF8.GetBytes("ACK\nX"));

        await ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken);

        Assert.Equal(4L, stream.Position);
    }

    [Fact]
    public async Task Reaper_ReportsAConnectionClosedWithoutAnAnswer()
    {
        using var stream = new OneByteAtATimeStream([]);

        await Assert.ThrowsAsync<IOException>(() => ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken));
    }

    [Theory]
    [InlineData("NOPE\n")]
    [InlineData("AC")]
    [InlineData("ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK ACK\n")]
    public async Task Reaper_RejectsAnAnswerThatIsNotAnAcknowledgement(string answer)
    {
        using var stream = new OneByteAtATimeStream(Encoding.UTF8.GetBytes(answer));

        await Assert.ThrowsAsync<InvalidOperationException>(() => ContainerReaper.ReadAcknowledgementAsync(stream, XunitCancellationToken));
    }

    [Fact]
    public async Task Reaper_AcceptsAnAcknowledgementSplitAcrossReads()
    {
        // A port forwarder (the proxy of Docker Desktop, an SSH tunnel) can deliver the answer of the watchdog in pieces.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var watchdog = Task.Run(async () =>
        {
            using var connection = await listener.AcceptTcpClientAsync(XunitCancellationToken);
            var stream = connection.GetStream();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            var filter = await reader.ReadLineAsync(XunitCancellationToken);

            await stream.WriteAsync("AC"u8.ToArray(), XunitCancellationToken);
            await stream.FlushAsync(XunitCancellationToken);
            await Task.Delay(TimeSpan.FromMilliseconds(100), XunitCancellationToken);
            await stream.WriteAsync("K\n"u8.ToArray(), XunitCancellationToken);
            return filter;
        }, XunitCancellationToken);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port, XunitCancellationToken);
        await ContainerReaper.SendFilterAsync(client, "abc", XunitCancellationToken);

        Assert.Equal("label=meziantou.tc.session%3Dabc", await watchdog);

        // The newline is consumed with the acknowledgement, so the connection has nothing left once the watchdog closes it.
        Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], XunitCancellationToken));
    }

    [Fact]
    public async Task ReadExecOutputAsync_CopiesTheBytesOfAStreamAndDecodesTheOther()
    {
        using var stream = new OneByteAtATimeStream(BuildRawFrames(
        [
            (LogStream.Stdout, [0xFF, 0x00]),
            (LogStream.Stderr, Encoding.UTF8.GetBytes("bo")),
            (LogStream.Stdout, [0x81]),
            (LogStream.Stderr, Encoding.UTF8.GetBytes("om")),
        ]));
        using var standardOutput = new MemoryStream();

        var (text, error) = await DockerApiRuntime.ReadExecOutputAsync(stream, new ExecOptions { StandardOutput = standardOutput }, CancellationToken.None);

        Assert.Equal([0xFF, 0x00, 0x81], standardOutput.ToArray());
        Assert.Equal("", text);
        Assert.Equal("boom", error);
    }

    [Fact]
    public async Task ReadExecOutputAsync_ReadsTheRawOutputOfATerminal()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("héllo\r\n"));

        var (text, error) = await DockerApiRuntime.ReadExecOutputAsync(stream, new ExecOptions { Tty = true }, CancellationToken.None);

        Assert.Equal("héllo\r\n", text);
        Assert.Equal("", error);
    }

    [Theory]
    [InlineData("secret.txt", "secret.txt", true)]
    [InlineData("secret.txt", "sub/secret.txt", false)]
    [InlineData("*.log", "app.log", true)]
    [InlineData("*.log", "logs/app.log", false)]
    [InlineData("*/*.log", "logs/app.log", true)]
    [InlineData("**/*.log", "app.log", true)]
    [InlineData("**/*.log", "a/b/c/app.log", true)]
    [InlineData("bin", "bin/Debug/app.dll", true)]
    [InlineData("/bin/", "bin/Debug/app.dll", true)]
    [InlineData("./obj", "obj/project.assets.json", true)]
    [InlineData("src/**", "src/a/b.cs", true)]
    [InlineData("src/**", "srcfile", false)]
    [InlineData("**", "anything/at/all", true)]
    [InlineData("file?.txt", "file1.txt", true)]
    [InlineData("file?.txt", "file10.txt", false)]
    [InlineData("file[0-9].txt", "file5.txt", true)]
    [InlineData("file[^0-9].txt", "file5.txt", false)]
    [InlineData("file[^0-9].txt", "filea.txt", true)]
    [InlineData("a[/]b", "a/b", false)]
    [InlineData("data.json", "data_json", false)]
    [InlineData("  spaced.txt  ", "spaced.txt", true)]
    [InlineData("../outside", "outside", false)]
    public void DockerIgnore_MatchesLikeTheDockerCli(string pattern, string path, bool excluded)
    {
        var ignore = DockerIgnore.Parse(pattern, alwaysIncludedPaths: []);

        Assert.Equal(excluded, ignore.IsExcluded(path));
    }

    [Fact]
    public void DockerIgnore_ABackslashEscapesAWildcard()
    {
        global::Xunit.Assert.SkipWhen(OperatingSystem.IsWindows(), "A backslash is a path separator on Windows.");

        var ignore = DockerIgnore.Parse("file\\*.txt", alwaysIncludedPaths: []);

        Assert.True(ignore.IsExcluded("file*.txt"));
        Assert.False(ignore.IsExcluded("file1.txt"));
    }

    [Fact]
    public void DockerIgnore_TheLastMatchingPatternWins()
    {
        var ignore = DockerIgnore.Parse("""
            # Build outputs
            *.md
            !README.md
            docs
            !docs/keep.txt
            README-secret.md
            """, alwaysIncludedPaths: []);

        Assert.True(ignore.IsExcluded("CHANGELOG.md"));
        Assert.False(ignore.IsExcluded("README.md"));
        Assert.True(ignore.IsExcluded("README-secret.md"));
        Assert.True(ignore.IsExcluded("docs/guide.txt"));
        Assert.False(ignore.IsExcluded("docs/keep.txt"));
        Assert.True(ignore.HasExceptions);
    }

    [Fact]
    public void DockerIgnore_NeverExcludesTheDockerfileAndTheIgnoreFile()
    {
        var ignore = DockerIgnore.Parse("*\n", alwaysIncludedPaths: ["build/Dockerfile", ".dockerignore"]);

        Assert.True(ignore.IsExcluded("src/app.cs"));
        Assert.False(ignore.IsExcluded("build/Dockerfile"));
        Assert.False(ignore.IsExcluded(".dockerignore"));
        Assert.True(ignore.CanIncludeBelow("build"));
        Assert.False(ignore.CanIncludeBelow("node_modules"));
    }

    [Theory]
    [InlineData("!src/keep.txt", "src", true)]
    [InlineData("!src/keep.txt", "src/sub", false)]
    [InlineData("!src/keep.txt", "other", false)]
    [InlineData("!*.txt", "anything", true)]
    [InlineData("!src/*/keep.txt", "src/sub", true)]
    [InlineData("!**/keep.txt", "a/b", true)]
    public void DockerIgnore_WalksAnExcludedDirectoryOnlyWhenAnExceptionCanMatchBelowIt(string exception, string directory, bool expected)
    {
        var ignore = DockerIgnore.Parse("*\n" + exception, alwaysIncludedPaths: []);

        Assert.Equal(expected, ignore.CanIncludeBelow(directory));
    }

    [Fact]
    public async Task WriteDirectoryAsync_AppliesTheIgnoreFile()
    {
        using var context = TemporaryDirectory.Create();
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", "FROM scratch", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", "*\n!src\nsrc/**/*.secret\n", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".env", "SECRET=1", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "src" / "nested");
        await File.WriteAllTextAsync(context.FullPath / "src" / "app.cs", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "src" / "nested" / "key.secret", "", XunitCancellationToken);
        Directory.CreateDirectory(context.FullPath / "node_modules" / "package");
        await File.WriteAllTextAsync(context.FullPath / "node_modules" / "package" / "index.js", "", XunitCancellationToken);

        var ignore = await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken);
        using var archive = new MemoryStream();
        await DockerApiTarArchive.WriteDirectoryAsync(archive, context.FullPath, entryPrefix: "", additionalFile: null, ignore, XunitCancellationToken);
        archive.Position = 0;

        Assert.Equal([".dockerignore", "Dockerfile", "src/", "src/app.cs", "src/nested/"], await ReadEntryNamesAsync(archive));
    }

    [Fact]
    public async Task WriteDirectoryAsync_KeepsAFileAnExceptionBringsBackFromAnExcludedDirectory()
    {
        using var context = TemporaryDirectory.Create();
        Directory.CreateDirectory(context.FullPath / "config");
        await File.WriteAllTextAsync(context.FullPath / "config" / "appsettings.json", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "config" / "secrets.json", "", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile", "FROM scratch", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / "Dockerfile.dockerignore", "config\n!config/appsettings.json\n", XunitCancellationToken);
        await File.WriteAllTextAsync(context.FullPath / ".dockerignore", "Dockerfile.dockerignore\n", XunitCancellationToken);

        // The ignore file named after the Dockerfile takes precedence over the one of the context.
        var ignore = await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken);
        using var archive = new MemoryStream();
        await DockerApiTarArchive.WriteDirectoryAsync(archive, context.FullPath, entryPrefix: "", additionalFile: null, ignore, XunitCancellationToken);
        archive.Position = 0;

        Assert.Equal([".dockerignore", "Dockerfile", "Dockerfile.dockerignore", "config/appsettings.json"], await ReadEntryNamesAsync(archive));
    }

    [Fact]
    public async Task DockerIgnore_LoadAsync_ReturnsNullWithoutAnIgnoreFile()
    {
        using var context = TemporaryDirectory.Create();

        Assert.Null(await DockerIgnore.LoadAsync(context.FullPath, context.FullPath / "Dockerfile", "Dockerfile", XunitCancellationToken));
    }

    [Fact]
    public void DockerfileBaseImages_ListsTheImagesTheBuildPulls()
    {
        var images = DockerfileBaseImages.Parse("""
            # syntax=docker/dockerfile:1
            ARG REGISTRY=registry.example.com
            ARG VERSION
            FROM --platform=linux/amd64 ${REGISTRY}/sdk:10.0 AS build
            RUN dotnet publish
            FROM build AS test
            FROM $REGISTRY/runtime:$VERSION
            FROM scratch
            FROM ghcr.io/owner/tool:1 \
                AS tool
            COPY --from=build /app /app
            COPY --from=docker.io/library/busybox:1.38 /bin/sh /bin/sh
            COPY --from=0 /app /app
            FROM mcr.microsoft.com/dotnet/runtime:10.0
            """, [new("VERSION", "10.0")]);

        Assert.Equal(["registry.example.com/sdk:10.0", "registry.example.com/runtime:10.0", "ghcr.io/owner/tool:1", "docker.io/library/busybox:1.38", "mcr.microsoft.com/dotnet/runtime:10.0"], images);
    }

    [Fact]
    public void DockerfileBaseImages_SkipsAnImageWhoseArgumentHasNoValue()
    {
        var images = DockerfileBaseImages.Parse("ARG BASE\nFROM ${BASE}\nFROM alpine:3\n", []);

        Assert.Equal(["alpine:3"], images);
    }

    [Theory]
    [InlineData("linux", """{"os":"linux"}""")]
    [InlineData("linux/amd64", """{"os":"linux","architecture":"amd64"}""")]
    [InlineData("linux/arm64/v8", """{"os":"linux","architecture":"arm64","variant":"v8"}""")]
    public void FormatPlatformAsJson_WritesTheObjectTheImageEndpointsExpect(string platform, string expected)
    {
        Assert.Equal(expected, DockerApiRuntime.FormatPlatformAsJson(platform));
    }

    private static async Task<List<string>> ReadEntryNamesAsync(Stream archive)
    {
        var names = new List<string>();
        using var reader = new TarReader(archive);
        while (await reader.GetNextEntryAsync(copyData: false, XunitCancellationToken) is { } entry)
            names.Add(entry.Name);

        names.Sort(StringComparer.Ordinal);
        return names;
    }

    private static async Task<MemoryStream> CreateArchiveAsync(Action<TarWriter> write)
    {
        var archive = new MemoryStream();
        await using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            write(writer);
        }

        archive.Position = 0;
        return archive;
    }

    private static async Task<List<LogEntry>> ReadAllAsync(params (LogStream Stream, string Text)[] frames)
    {
        using var stream = new MemoryStream(BuildFrames(frames));

        var entries = new List<LogEntry>();
        await foreach (var entry in DockerApiRuntime.ReadMultiplexedLogsAsync(stream, CancellationToken.None))
            entries.Add(entry);

        return entries;
    }

    /// <summary>Builds the stream the Docker API returns for a container without a TTY: each payload is prefixed by an 8-byte header whose first byte is the stream and whose last four bytes are the big-endian payload length.</summary>
    private static byte[] BuildFrames((LogStream Stream, string Text)[] frames)
        => BuildRawFrames([.. frames.Select(frame => (frame.Stream, Encoding.UTF8.GetBytes(frame.Text)))]);

    private static byte[] BuildRawFrames(List<(LogStream Stream, byte[] Payload)> frames)
    {
        var result = new List<byte>();
        foreach (var (logStream, payload) in frames)
        {
            var header = new byte[8];
            header[0] = logStream is LogStream.Stderr ? (byte)2 : (byte)1;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), payload.Length);

            result.AddRange(header);
            result.AddRange(payload);
        }

        return [.. result];
    }

    private sealed class DisposeTracker : IDisposable
    {
        public bool IsDisposed { get; private set; }

        public void Dispose() => IsDisposed = true;
    }

    /// <summary>A stream that cannot seek, like the body of a request or a response.</summary>
    private sealed class NonSeekableStream(Stream inner) : Stream
    {
        public override bool CanRead => inner.CanRead;

        public override bool CanSeek => false;

        public override bool CanWrite => inner.CanWrite;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    /// <summary>A stream that returns one byte per read, as a socket under load can.</summary>
    private sealed class OneByteAtATimeStream(byte[] content) : MemoryStream(content)
    {
        public override int Read(byte[] buffer, int offset, int count) => base.Read(buffer, offset, Math.Min(count, 1));

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => base.ReadAsync(buffer[..Math.Min(buffer.Length, 1)], cancellationToken);
    }
}
