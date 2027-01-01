using System.Buffers.Binary;
using System.IO.Pipelines;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Meziantou.Framework.WasmEngine.Wasi.Internal;
using Microsoft.Extensions.Time.Testing;
using Microsoft.Win32.SafeHandles;

namespace Meziantou.Framework.WasmEngine.Wasi.Tests;

public sealed partial class WasiImplementationTests
{
    private const ushort Create = WasiRights.OpenCreate;
    private const ushort Directory = WasiRights.OpenDirectory;
    private const ushort Exclusive = WasiRights.OpenExclusive;
    private const ushort Truncate = WasiRights.OpenTruncate;

    public static TheoryData<string> FileSystems => ["memory", "host", "host-path"];

    public static TheoryData<string> HostFileSystems => ["host", "host-path"];

    /// <summary>
    /// A file system for a test, with the directory of a host file system inside a parent that holds a secret file:
    /// <c>host</c> uses the backend of the platform, <c>host-path</c> the backend of the full paths (the browser, FreeBSD).
    /// </summary>
    private sealed class TestFileSystem : IDisposable
    {
        private readonly TemporaryDirectory? _directory;

        public TestFileSystem(string kind, bool isReadOnly = false, bool allowSymbolicLinkCreation = true)
        {
            if (kind == "memory")
            {
                FileSystem = new WasiInMemoryFileSystem(isReadOnly);
                return;
            }

            _directory = TemporaryDirectory.Create();
            _directory.CreateTextFile("secret.txt", "secret");
            var root = _directory.CreateDirectory("root");
            var backend = kind == "host-path" ? PathHostFileSystemBackend.Instance : HostFileSystemBackend.Default;
            FileSystem = new WasiHostFileSystem(root, isReadOnly, backend) { AllowSymbolicLinkCreation = allowSymbolicLinkCreation };
        }

        public WasiFileSystem FileSystem { get; }

        public bool IsHost => _directory is not null;

        public bool SupportsSymbolicLinks => !IsHost || CanCreateSymbolicLinks.Value;

        public void Dispose() => _directory?.Dispose();
    }

    private static readonly Lazy<bool> CanCreateSymbolicLinks = new(() =>
    {
        using var directory = TemporaryDirectory.Create();
        try
        {
            File.CreateSymbolicLink(directory.GetFullPath("link"), "target");
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    });

    [Fact]
    public void Arguments_AreNullTerminatedStrings()
    {
        using var harness = new WasiHarness(new WasiOptions { Arguments = ["program", "é"], EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["KEY"] = "value" } });
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ArgsSizesGet(harness.Memory, 0, 4)));
        Assert.Equal(2u, harness.ReadUInt32(0));
        Assert.Equal(8u + 3u, harness.ReadUInt32(4));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ArgsGet(harness.Memory, 16, 100)));
        Assert.Equal(100u, harness.ReadUInt32(16));
        Assert.Equal(108u, harness.ReadUInt32(20));
        Assert.Equal("program\0é\0", Encoding.UTF8.GetString(harness.Memory, 100, 11));

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.EnvironSizesGet(harness.Memory, 0, 4)));
        Assert.Equal(1u, harness.ReadUInt32(0));
        Assert.Equal(10u, harness.ReadUInt32(4));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.EnvironGet(harness.Memory, 16, 200)));
        Assert.Equal("KEY=value\0", Encoding.UTF8.GetString(harness.Memory, 200, 10));

        // The strings must fit in the memory
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.ArgsGet(harness.Memory, 16, 65530)));
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.ArgsGet(harness.Memory, uint.MaxValue - 3, 100)));
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.ArgsSizesGet(harness.Memory, 65535, 0)));
    }

    [Fact]
    public void Clocks_UseTheTimeProvider()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero));
        using var harness = new WasiHarness(new WasiOptions { TimeProvider = time });
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 0, 0, 0)));
        Assert.Equal((ulong)(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero) - DateTimeOffset.UnixEpoch).Ticks * 100, harness.ReadUInt64(0));

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 1, 0, 0)));
        var monotonic = harness.ReadUInt64(0);
        time.Advance(TimeSpan.FromMilliseconds(5));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 1, 0, 0)));
        Assert.Equal(5_000_000UL, harness.ReadUInt64(0) - monotonic);

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 2, 0, 0)));
        Assert.Equal(5_000_000UL, harness.ReadUInt64(0));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.ClockResGet(harness.Memory, 1, 0)));
        Assert.True(harness.ReadUInt64(0) > 0);

        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 4, 0, 0)));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.ClockResGet(harness.Memory, 4, 0)));
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.ClockTimeGet(harness.Memory, 0, 0, 65532)));
    }

    [Fact]
    public void RandomGet_FillsTheBuffer()
    {
        using var harness = new WasiHarness(new WasiOptions { RandomSource = buffer => buffer.Fill(42) });
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.RandomGet(harness.Memory, 10, 5)));
        Assert.Equal([0, 42, 42, 42, 42, 42, 0], harness.Memory[9..16]);
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.RandomGet(harness.Memory, 65535, 2)));

        using var system = new WasiHarness(new WasiOptions());
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => system.Wasi.RandomGet(system.Memory, 0, 0)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => system.Wasi.RandomGet(system.Memory, 0, 64)));
    }

    [Fact]
    public void StandardStreams_ReadAndWriteTheStreams()
    {
        using var input = new MemoryStream("input"u8.ToArray());
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = input, StandardOutput = output, StandardError = error });
        Assert.Equal(6u, harness.Write(1, "output"));
        Assert.Equal(5u, harness.Write(2, "error"));
        Assert.Equal("input", harness.Read(0));
        Assert.Equal("", harness.Read(0));
        Assert.Equal("output", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal("error", Encoding.UTF8.GetString(error.ToArray()));

        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryWrite(0, "x", out _));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryRead(1, 1, out _));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryWrite(3, "x", out _));
        Assert.Equal(WasiErrno.NotCapable, WasiHarness.Call(() => harness.Wasi.FdTell(harness.Memory, 1, 0)));

        // A terminal has the type of a character device, and cannot seek
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatGet(harness.Memory, 1, 0)));
        Assert.Equal((byte)WasiFileType.CharacterDevice, harness.Memory[0]);
        Assert.Equal(0UL, harness.ReadUInt64(8) & (WasiRights.FdSeek | WasiRights.FdTell));

        // The output of a stream that is not given is discarded
        using var discarded = new WasiHarness(new WasiOptions());
        Assert.Equal(3u, discarded.Write(1, "abc"));
        Assert.Equal("", discarded.Read(0));
    }

    [Fact]
    public async Task StandardInput_APollIsReadyOnceBytesAreAvailable()
    {
        var pipe = new Pipe();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = pipe.Reader.AsStream() });
        Assert.Equal((7UL, 0UL), Poll(1_000_000));

        // The bytes arrive after the poll asked for them: none of them is lost, and a read does not wait for more bytes
        await pipe.Writer.WriteAsync("hello"u8.ToArray());
        Assert.Equal((2UL, 5UL), Poll(ulong.MaxValue / 2));
        Assert.Equal((2UL, 5UL), Poll(ulong.MaxValue / 2));
        Assert.Equal("he", harness.Read(0, 2));
        Assert.Equal((2UL, 3UL), Poll(ulong.MaxValue / 2));
        Assert.Equal("llo", harness.Read(0, 100));
        Assert.Equal((7UL, 0UL), Poll(1_000_000));

        // The end of the input is ready too
        await pipe.Writer.CompleteAsync();
        Assert.Equal((2UL, 0UL), Poll(ulong.MaxValue / 2));
        Assert.Equal("", harness.Read(0));

        // Returns the first event: the timeout (7), or the standard input (2) and its number of bytes
        (ulong UserData, ulong Bytes) Poll(ulong timeout)
        {
            WriteClockSubscription(harness.Memory, 0, userData: 7, timeout);
            WriteFdSubscription(harness.Memory, 48, userData: 2, type: 1, fd: 0);
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 0, 512, 2, 1000)));
            Assert.Equal(1u, harness.ReadUInt32(1000));
            return (harness.ReadUInt64(512), harness.ReadUInt64(512 + 16));
        }
    }

    /// <summary>A stream whose first read fails.</summary>
    private sealed class FailingInput : Stream
    {
        private int _reads;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_reads++ == 0)
                throw new IOException("The first read fails");

            buffer[offset] = (byte)'a';
            return 1;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public void StandardInput_AnErrorIsReportedOnce()
    {
        using var input = new FailingInput();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = input });
        Assert.Equal(WasiErrno.IOError, harness.TryRead(0, 1, out _));
        Assert.Equal("a", harness.Read(0, 1));
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The host owns the streams")]
    public async Task StandardInput_TheBytesThatAreGivenBackAreReadFirst()
    {
        var pipe = new Pipe();
        var input = WasiStandardInput.Create(pipe.Reader.AsStream())!;
        Assert.Same(input, WasiStandardInput.Create(input));
        var buffer = new byte[10];
        await pipe.Writer.WriteAsync("abcdef"u8.ToArray());
        Assert.Equal(6, await input.ReadAsync(buffer));

        // The next read of the host is already running when the bytes are given back
        var read = ((WasiStandardInput)input).IsReady();
        Assert.False(read);
        WasiStandardInput.Unread(input, "def"u8);
        Assert.Equal(3, ((WasiStandardInput)input).AvailableBytes);
        await pipe.Writer.WriteAsync("ghi"u8.ToArray());
        await pipe.Writer.CompleteAsync();
        using var output = new MemoryStream();
        await input.CopyToAsync(output);
        Assert.Equal("defghi", Encoding.UTF8.GetString(output.ToArray()));

        // A stream in memory is read directly
        using var memory = new MemoryStream("abc"u8.ToArray());
        Assert.Same(memory, WasiStandardInput.Create(memory));
        Assert.Equal(3, memory.Read(buffer));
        WasiStandardInput.Unread(memory, "c"u8);
        Assert.Equal(2, memory.Position);
    }

    [Fact]
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The host owns the stream")]
    public async Task StandardInput_TheBytesThatAreGivenBackWakeTheOtherReaders()
    {
        // The host sends nothing more: the bytes that a reader gives back are the only ones
        var pipe = new Pipe();
        var input = WasiStandardInput.Create(pipe.Reader.AsStream())!;
        var buffer = new byte[10];
        var pending = input.ReadAsync(buffer).AsTask();
        Assert.False(pending.IsCompleted);
        WasiStandardInput.Unread(input, "abc"u8);
        Assert.Equal(3, await pending.WaitAsync(TimeSpan.FromMinutes(1)));
        Assert.Equal("abc", Encoding.UTF8.GetString(buffer, 0, 3));
        await pipe.Writer.CompleteAsync();
        Assert.Equal(0, await input.ReadAsync(buffer));
    }

    /// <summary>Reads the standard input on another thread: a read that waits for bytes that never come fails the test instead of blocking it.</summary>
    private static Task<(WasiErrno Errno, string Text)> ReadInputAsync(WasiHarness harness, params int[] counts)
    {
        return Task.Run(() => (harness.TryRead(0, counts, out var text), text)).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Theory]
    [InlineData("a", "a", 1, 1)]
    [InlineData("a", "a", 1, 100)]
    [InlineData("hello", "hello", 0, 2, 100)]
    [InlineData("hello", "hello", 2, 0, 3, 0, 100)]
    [InlineData("hello", "hell", 0, 1, 0, 3)]
    public async Task StandardInput_AReadOfSeveralVectorsDoesNotWaitForMoreBytes(string written, string expected, params int[] counts)
    {
        var pipe = new Pipe();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = pipe.Reader.AsStream() });
        try
        {
            await pipe.Writer.WriteAsync(Encoding.UTF8.GetBytes(written));
            Assert.Equal((WasiErrno.Success, expected), await ReadInputAsync(harness, counts));

            // The bytes that do not fit in the vectors are for the next read
            if (expected.Length < written.Length)
            {
                Assert.Equal((WasiErrno.Success, written[expected.Length..]), await ReadInputAsync(harness, 100, 100));
            }
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
        }

        Assert.Equal((WasiErrno.Success, ""), await ReadInputAsync(harness, counts));
    }

    [Fact]
    public async Task StandardInput_AReadOfSeveralVectorsWaitsForTheFirstByte()
    {
        var pipe = new Pipe();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = pipe.Reader.AsStream() });
        try
        {
            // Vectors without bytes have nothing to read, whatever the input
            Assert.Equal((WasiErrno.Success, ""), await ReadInputAsync(harness, 0, 0));

            var read = ReadInputAsync(harness, 0, 1, 100);
            await Task.Delay(100);
            Assert.False(read.IsCompleted);
            await pipe.Writer.WriteAsync("a"u8.ToArray());
            Assert.Equal((WasiErrno.Success, "a"), await read);
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
        }
    }

    [Theory]
    [InlineData(100)]
    [InlineData(0, 2, 100)]
    public async Task StandardInput_ANonBlockingReadDoesNotWait(params int[] counts)
    {
        var pipe = new Pipe();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = pipe.Reader.AsStream() });
        try
        {
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(0, WasiRights.FdFlagNonblock)));
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatGet(harness.Memory, 0, 0)));
            Assert.Equal((byte)WasiRights.FdFlagNonblock, harness.Memory[2]);

            // No byte yet is not the end of the input
            Assert.Equal((WasiErrno.Again, ""), await ReadInputAsync(harness, counts));
            Assert.Equal((WasiErrno.Again, ""), await ReadInputAsync(harness, counts));
            Assert.Equal((WasiErrno.Success, ""), await ReadInputAsync(harness, 0));

            await pipe.Writer.WriteAsync("hello"u8.ToArray());
            WaitForInput(expectedBytes: 5);
            Assert.Equal((WasiErrno.Success, "hello"), await ReadInputAsync(harness, counts));
            Assert.Equal((WasiErrno.Again, ""), await ReadInputAsync(harness, counts));

            // Without the flag, a read waits again
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(0, 0)));
            var read = ReadInputAsync(harness, counts);
            await Task.Delay(100);
            Assert.False(read.IsCompleted);
            await pipe.Writer.WriteAsync("world"u8.ToArray());
            Assert.Equal((WasiErrno.Success, "world"), await read);
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(0, WasiRights.FdFlagNonblock)));
            Assert.Equal((WasiErrno.Again, ""), await ReadInputAsync(harness, counts));
        }
        finally
        {
            await pipe.Writer.CompleteAsync();
        }

        WaitForInput(expectedBytes: 0);
        Assert.Equal((WasiErrno.Success, ""), await ReadInputAsync(harness, counts));
        Assert.Equal((WasiErrno.Success, ""), await ReadInputAsync(harness, counts));

        void WaitForInput(ulong expectedBytes)
        {
            WriteFdSubscription(harness.Memory, 0, userData: 2, type: 1, fd: 0);
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 0, 512, 1, 1000)));
            Assert.Equal(expectedBytes, harness.ReadUInt64(512 + 16));
        }
    }

    [Fact]
    public async Task StandardInput_ANonBlockingReadReportsAnErrorOnce()
    {
        using var input = new FailingInput();
        using var harness = new WasiHarness(new WasiOptions { StandardInput = input });
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(0, WasiRights.FdFlagNonblock)));
        Assert.Equal((WasiErrno.IOError, ""), await ReadWhenReadyAsync());
        Assert.Equal((WasiErrno.Success, "a"), await ReadWhenReadyAsync());

        async Task<(WasiErrno Errno, string Text)> ReadWhenReadyAsync()
        {
            var start = Stopwatch.GetTimestamp();
            while (true)
            {
                var result = await ReadInputAsync(harness, 1, 1);
                if (result.Errno != WasiErrno.Again || Stopwatch.GetElapsedTime(start) > TimeSpan.FromSeconds(30))
                    return result;

                await Task.Delay(1);
            }
        }
    }

    [Fact]
    public void StandardInput_ANonBlockingReadOfAStreamInMemoryReadsIt()
    {
        using var input = new MemoryStream("input"u8.ToArray());
        using var harness = new WasiHarness(new WasiOptions { StandardInput = input });
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(0, WasiRights.FdFlagNonblock)));
        Assert.Equal(WasiErrno.Success, harness.TryRead(0, [0, 2, 100], out var text));
        Assert.Equal("input", text);
        Assert.Equal("", harness.Read(0));
    }

    [Fact]
    public void Prestat_DescribesThePreopenedDirectories()
    {
        using var harness = new WasiHarness(new WasiOptions
        {
            PreopenedDirectories = [new WasiPreopenedDirectory("/", new WasiInMemoryFileSystem()), new WasiPreopenedDirectory("/data", new WasiInMemoryFileSystem())],
        });

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPrestatGet(harness.Memory, 4, 0)));
        Assert.Equal(0, harness.Memory[0]);
        Assert.Equal(5u, harness.ReadUInt32(4));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPrestatDirName(harness.Memory, 4, 100, 5)));
        Assert.Equal("/data", Encoding.UTF8.GetString(harness.Memory, 100, 5));
        Assert.Equal(WasiErrno.NameTooLong, WasiHarness.Call(() => harness.Wasi.FdPrestatDirName(harness.Memory, 4, 100, 4)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdPrestatGet(harness.Memory, 5, 0)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdPrestatGet(harness.Memory, 1, 0)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdPrestatGet(harness.Memory, -1, 0)));

        // A directory opened from a preopened directory is not preopened
        var fd = harness.Open(".", Directory);
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdPrestatGet(harness.Memory, fd, 0)));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Files_ReadWriteSeekAndStat(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        var fd = harness.Create("file.txt", "Hello, world");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 0, 0)));
        Assert.Equal(0UL, harness.ReadUInt64(0));
        Assert.Equal("Hello", harness.Read(fd, 5));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdTell(harness.Memory, fd, 0)));
        Assert.Equal(5UL, harness.ReadUInt64(0));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, -5, 2, 0)));
        Assert.Equal(7UL, harness.ReadUInt64(0));
        Assert.Equal("world", harness.Read(fd));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, -100, 1, 0)));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 3, 0)));

        // pwrite and pread do not move the position
        var (text, length) = harness.String("HELLO");
        BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(16), text);
        BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(20), length);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPwrite(harness.Memory, fd, 16, 1, 0, 24)));
        Assert.Equal(5u, harness.ReadUInt32(24));
        BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(16), 512);
        BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(20), 7);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPread(harness.Memory, fd, 16, 1, 0, 24)));
        Assert.Equal("HELLO, ", Encoding.UTF8.GetString(harness.Memory, 512, (int)harness.ReadUInt32(24)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdTell(harness.Memory, fd, 0)));
        Assert.Equal(12UL, harness.ReadUInt64(0));

        // The status of the file
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 64)));
        Assert.Equal((byte)WasiFileType.RegularFile, harness.Memory[64 + 16]);
        Assert.Equal(12UL, harness.ReadUInt64(64 + 32));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 4)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 64)));
        Assert.Equal(4UL, harness.ReadUInt64(64 + 32));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 10)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 64)));
        Assert.Equal(10UL, harness.ReadUInt64(64 + 32));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSync(fd)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdDatasync(fd)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdAdvise(fd, 0, 0, 1)));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdAdvise(fd, 0, 0, 6)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(fd)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdClose(fd)));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryRead(fd, 1, out _));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Files_OpenFlags(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal(WasiErrno.NoEntry, harness.TryOpen("missing.txt", out _));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("file.txt", "content"))));
        Assert.Equal(WasiErrno.Exists, harness.TryOpen("file.txt", out _, Create | Exclusive));
        Assert.Equal(WasiErrno.NotDirectory, harness.TryOpen("file.txt", out _, Directory));
        Assert.Equal(WasiErrno.NotDirectory, harness.TryOpen("file.txt/", out _));
        Assert.Equal(WasiErrno.IsDirectory, harness.TryOpen("new/", out _, Create));
        Assert.Equal(WasiErrno.InvalidArgument, harness.TryOpen("file.txt", out _, 16));

        // Truncate, and append
        var fd = harness.Open("file.txt", Truncate);
        Assert.Equal("", harness.Read(fd));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(fd)));
        fd = harness.Open("file.txt", fdFlags: WasiRights.FdFlagAppend);
        harness.Write(fd, "a");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 0, 0)));
        harness.Write(fd, "b");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatGet(harness.Memory, fd, 0)));
        Assert.Equal(WasiRights.FdFlagAppend, BinaryPrimitives.ReadUInt16LittleEndian(harness.Memory.AsSpan(2)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(fd, 0)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 0, 0)));
        harness.Write(fd, "c");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 0, 0)));
        Assert.Equal("cb", harness.Read(fd));
        Assert.Equal(WasiErrno.NotSupported, WasiHarness.Call(() => harness.Wasi.FdFdstatSetFlags(fd, WasiRights.FdFlagSync)));

        // A directory cannot be opened to write it
        Assert.Equal(WasiErrno.IsDirectory, harness.TryOpen(".", out _, rights: WasiRights.FdWrite));
        Assert.Equal(WasiErrno.IsDirectory, harness.TryOpen(".", out _, Truncate));
        Assert.Equal(WasiErrno.Exists, harness.TryOpen(".", out _, Create | Exclusive));

        // The file is created with no rights: it is open for reading, but the module cannot read it, nor write it
        fd = harness.Open("empty.txt", Create, rights: 0);
        Assert.Equal(WasiErrno.NotCapable, harness.TryRead(fd, 1, out _));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryWrite(fd, "x", out _));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Directories_CreateListRenameAndRemove(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal(WasiErrno.Success, harness.PathCall("dir", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Exists, harness.PathCall("dir", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NoEntry, harness.PathCall("missing/dir", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("dir/b.txt", "b"))));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("dir/a.txt", "a"))));

        // The entries are sorted, after "." and "..", whatever the size of the buffer
        var dir = harness.Open("dir", Directory);
        Assert.Equal([".", "..", "a.txt", "b.txt"], harness.ReadDirectory(dir));
        Assert.Equal([".", "..", "a.txt", "b.txt"], harness.ReadDirectory(dir, bufferSize: 30));
        var file = harness.Open("dir/a.txt");
        Assert.Equal(WasiErrno.NotDirectory, WasiHarness.Call(() => harness.Wasi.FdReaddir(harness.Memory, file, 0, 100, 0, 200)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdReaddir(harness.Memory, dir, 0, 100, 1000, 200)));
        Assert.Equal(0u, harness.ReadUInt32(200));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(file)));

        // Paths relative to the opened directory
        file = harness.Open("a.txt", directory: dir);
        Assert.Equal("a", harness.Read(file));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(file)));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("../dir/a.txt", out _, directory: dir));
        Assert.Equal(WasiErrno.Success, harness.TryOpen("dir/../dir/a.txt", out file));

        // Windows cannot rename a directory whose files are open
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(file)));

        Assert.Equal(WasiErrno.NotEmpty, harness.PathCall("dir", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.IsDirectory, harness.PathCall("dir", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NotDirectory, harness.PathCall("dir/a.txt", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NotDirectory, harness.PathCall("dir/a.txt/", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Busy, harness.PathCall(".", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));

        // Rename a file over another file, a directory into another place, and a directory into itself
        Assert.Equal(WasiErrno.Success, Rename(harness, "dir/a.txt", "dir/b.txt"));
        file = harness.Open("dir/b.txt");
        Assert.Equal("a", harness.Read(file));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(file)));
        Assert.Equal(WasiErrno.NoEntry, harness.TryOpen("dir/a.txt", out _));
        Assert.Equal(WasiErrno.Success, Rename(harness, "dir", "renamed"));
        Assert.Equal(WasiErrno.InvalidArgument, Rename(harness, "renamed", "renamed/inside"));
        Assert.Equal(WasiErrno.IsDirectory, Rename(harness, "renamed/b.txt", "renamed"));
        Assert.Equal(WasiErrno.InvalidArgument, Rename(harness, "renamed", "renamed/b.txt"));
        Assert.Equal(WasiErrno.NoEntry, Rename(harness, "missing", "other"));
        Assert.Equal(WasiErrno.Success, harness.PathCall("empty", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NotEmpty, Rename(harness, "empty", "renamed"));
        Assert.Equal(WasiErrno.Success, Rename(harness, "renamed", "empty"));
        Assert.Equal(WasiFileType.Directory, harness.GetFileType("empty"));

        Assert.Equal(WasiErrno.Success, harness.PathCall("empty/b.txt", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Success, harness.PathCall("empty", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NoEntry, harness.PathCall("empty", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
    }

    private static WasiErrno Rename(WasiHarness harness, string source, string destination)
    {
        var (sourceAddress, sourceLength) = harness.String(source);
        var (destinationAddress, destinationLength) = harness.String(destination);
        return WasiHarness.Call(() => harness.Wasi.PathRename(harness.Memory, WasiHarness.Root, sourceAddress, sourceLength, WasiHarness.Root, destinationAddress, destinationLength));
    }

    private static WasiErrno Symlink(WasiHarness harness, string target, string path)
    {
        var (targetAddress, targetLength) = harness.String(target);
        var (pathAddress, pathLength) = harness.String(path);
        return WasiHarness.Call(() => harness.Wasi.PathSymlink(harness.Memory, targetAddress, targetLength, WasiHarness.Root, pathAddress, pathLength));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void SymbolicLinks_AreFollowedInsideTheDirectory(string kind)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("dir");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("dir/file.txt", "content"))));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "dir/file.txt", "link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "dir", "dirlink"));
        Assert.Equal(WasiErrno.Exists, Symlink(harness, "dir", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "/etc/passwd", "absolute"));

        Assert.Equal("content", harness.Read(harness.Open("link")));
        Assert.Equal("content", harness.Read(harness.Open("dirlink/file.txt", lookupFlags: 0)));
        Assert.Equal(WasiFileType.SymbolicLink, harness.GetFileType("link"));
        Assert.Equal(WasiFileType.RegularFile, harness.GetFileType("link", follow: true));
        Assert.Equal(WasiFileType.Directory, harness.GetFileType("dirlink/", follow: false));

        // The last link is not followed without LOOKUP_SYMLINK_FOLLOW
        Assert.Equal(WasiErrno.Loop, harness.TryOpen("link", out _, lookupFlags: 0));

        // The target of a link
        var (path, length) = harness.String("link");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PathReadlink(harness.Memory, WasiHarness.Root, path, length, 100, 50, 200)));
        Assert.Equal("dir/file.txt", Encoding.UTF8.GetString(harness.Memory, 100, (int)harness.ReadUInt32(200)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PathReadlink(harness.Memory, WasiHarness.Root, path, length, 100, 3, 200)));
        Assert.Equal(3u, harness.ReadUInt32(200));
        (path, length) = harness.String("dir");
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.PathReadlink(harness.Memory, WasiHarness.Root, path, length, 100, 50, 200)));

        // Unlinking a link does not delete its target
        Assert.Equal(WasiErrno.Success, harness.PathCall("dirlink", (address, pathLength) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, pathLength)));
        Assert.Equal(WasiFileType.Directory, harness.GetFileType("dir"));

        // A loop, and a dangling link
        Assert.Equal(WasiErrno.Success, Symlink(harness, "loop2", "loop1"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "loop1", "loop2"));
        Assert.Equal(WasiErrno.Loop, harness.TryOpen("loop1", out _));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "missing", "dangling"));
        Assert.Equal(WasiErrno.NoEntry, harness.TryOpen("dangling", out _));
        Assert.Equal(WasiErrno.Success, harness.TryOpen("dangling", out _, Create));
        Assert.Equal(WasiFileType.RegularFile, harness.GetFileType("missing"));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Paths_CannotLeaveTheDirectory(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("dir");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("dir/file.txt", "content"))));

        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("../secret.txt", out _));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("dir/../../secret.txt", out _));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("/secret.txt", out _));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("..", out _, Directory));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("../root/dir/file.txt", out _));
        Assert.Equal(WasiErrno.Success, harness.TryOpen("dir/../dir/./file.txt", out _));
        Assert.Equal(WasiErrno.NoEntry, harness.TryOpen("", out _));
        Assert.Equal(WasiErrno.IllegalByteSequence, harness.PathCall("x", (address, length) =>
        {
            harness.Memory[address] = 0xFF;
            return harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length);
        }));
        Assert.Equal(WasiErrno.InvalidArgument, harness.TryOpen("dir\0/file.txt", out _));
        Assert.Equal(WasiErrno.NameTooLong, harness.PathCall(new string('a', 5000), (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NotCapable, Rename(harness, "dir/file.txt", "../moved.txt"));

        // The links cannot leave the directory either
        if (files.SupportsSymbolicLinks)
        {
            // The host file system does not create them, as the programs of the host would follow them
            var created = files.IsHost ? WasiErrno.NotPermitted : WasiErrno.Success;
            Assert.Equal(created, Symlink(harness, "../secret.txt", "escape"));
            Assert.Equal(created, Symlink(harness, "../../secret.txt", "dir/escape"));
            if (files.IsHost)
            {
                var root = ((WasiHostFileSystem)files.FileSystem).RootDirectory;
                File.CreateSymbolicLink(Path.Join(root, "escape"), Path.Join("..", "secret.txt"));
                File.CreateSymbolicLink(Path.Join(root, "dir", "escape"), Path.Join("..", "..", "secret.txt"));
            }

            Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("escape", out _));
            Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("dir/escape", out _));
            Assert.Equal(WasiErrno.Success, Symlink(harness, "..", "dir/parent"));
            Assert.Equal(WasiErrno.Success, harness.TryOpen("dir/parent/dir/file.txt", out _));
            Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("dir/parent/../secret.txt", out _));
        }

        if (files.FileSystem is WasiInMemoryFileSystem memory)
        {
            memory.AddSymbolicLink("absolute", "/dir/file.txt");
            Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("absolute", out _));
        }
    }

    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("COM1")]
    [InlineData("a:b")]
    [InlineData("a\\b")]
    [InlineData("a*")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    public void HostFileSystem_RejectsTheNamesThatAreNotPortableOnWindows(string name)
    {
        if (!OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("The names are checked on Windows");
        }

        using var files = new TestFileSystem("host");
        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal(WasiErrno.InvalidArgument, harness.TryOpen(name, out _, Create));
        Assert.Equal(WasiErrno.InvalidArgument, harness.PathCall(name, (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
    }

    [Fact]
    public void HostFileSystem_CanBeTheRootOfTheVolume()
    {
        using var directory = TemporaryDirectory.Create();
        var file = directory.CreateTextFile("file.txt", "content");

        // The file system never follows a link of a path (the temporary directory of macOS is in /var, a link to
        // /private/var): the path of the file is the path without links
        Assert.True(file.TryGetCanonicalPath(out var canonicalFile));
        var root = Path.GetPathRoot(canonicalFile.Value.Value)!;
        var fileSystem = new WasiHostFileSystem(root, isReadOnly: true);
        var path = Path.GetRelativePath(root, canonicalFile.Value.Value).Replace('\\', '/');
        Assert.Equal(WasiFileType.RegularFile, fileSystem.GetStat(path)?.Type);

        // On Windows, the paths differ only by the short names (8.3) of the directories, which are not links
        if (OperatingSystem.IsMacOS())
        {
            var original = Path.GetRelativePath(root, file.Value).Replace('\\', '/');
            Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => fileSystem.GetStat(original)).Errno);
        }
    }

    [Fact]
    public void HostFileSystem_RejectsTheAbsoluteLinksOfWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("The drives and the shares are paths of Windows");
        }

        using var directory = TemporaryDirectory.Create();
        var fileSystem = new WasiHostFileSystem(directory.CreateDirectory("root"));
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => fileSystem.CreateSymbolicLink("drive", "C:/Windows")).Errno);
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => fileSystem.CreateSymbolicLink("share", "\\\\server\\share")).Errno);
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => fileSystem.CreateSymbolicLink("relative-drive", "C:file")).Errno);
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Rename_ReplacesTheDestination(string kind)
    {
        using var files = new TestFileSystem(kind);
        using (var source = files.FileSystem.OpenFile("source.txt", FileMode.CreateNew, FileAccess.Write))
        {
            source.Write("new"u8);
        }

        using (var destination = files.FileSystem.OpenFile("destination.txt", FileMode.CreateNew, FileAccess.Write))
        {
            destination.Write("old"u8);
        }

        files.FileSystem.Replace("source.txt", "destination.txt");
        Assert.Null(files.FileSystem.GetStat("source.txt"));
        using var replaced = files.FileSystem.OpenFile("destination.txt", FileMode.Open, FileAccess.Read);
        using var reader = new StreamReader(replaced);
        Assert.Equal("new", reader.ReadToEnd());
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Rename_ChangesTheCaseOfTheName(string kind)
    {
        // On a file system that ignores the case (Windows, macOS), the destination is the source itself
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("foo");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("foo/a.txt", "a"))));
        Assert.Equal(WasiErrno.Success, Rename(harness, "foo", "Foo"));
        Assert.Equal("Foo", Assert.Single(files.FileSystem.EnumerateDirectory("")).Name);
        Assert.Equal("a.txt", Assert.Single(files.FileSystem.EnumerateDirectory("Foo")).Name);
        Assert.Equal(WasiErrno.Success, Rename(harness, "Foo/a.txt", "Foo/A.txt"));
        Assert.Equal("A.txt", Assert.Single(files.FileSystem.EnumerateDirectory("Foo")).Name);
        Assert.Equal("a", harness.Read(harness.Open("Foo/A.txt")));

        // An empty directory is not removed either
        harness.CreateDirectory("Foo/empty");
        Assert.Equal(WasiErrno.Success, Rename(harness, "Foo/empty", "Foo/EMPTY"));
        Assert.Equal(["A.txt", "EMPTY"], files.FileSystem.EnumerateDirectory("Foo").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(WasiErrno.Success, Rename(harness, "Foo", "Foo"));
        Assert.Equal(WasiErrno.Success, Rename(harness, "Foo/A.txt", "Foo/../Foo/A.txt"));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Rename_HardLinksOfTheSameFile_DoesNothing(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("a.txt", "content"))));
        harness.CreateDirectory("d");
        files.FileSystem.CreateHardLink("b.txt", "a.txt");
        files.FileSystem.CreateHardLink("d/a.txt", "a.txt");

        // POSIX: rename does nothing, and the two names stay
        Assert.Equal(WasiErrno.Success, Rename(harness, "a.txt", "b.txt"));
        Assert.Equal(WasiErrno.Success, Rename(harness, "a.txt", "d/a.txt"));
        Assert.Equal(3UL, files.FileSystem.GetStat("a.txt")!.Value.LinkCount);
        Assert.Equal(["a.txt", "b.txt", "d"], files.FileSystem.EnumerateDirectory("").Select(entry => entry.Name).Order(StringComparer.Ordinal));

        // The name of a file that has several links can still change its case
        Assert.Equal(WasiErrno.Success, Rename(harness, "b.txt", "B.txt"));
        Assert.Equal(["B.txt", "a.txt", "d"], files.FileSystem.EnumerateDirectory("").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(3UL, files.FileSystem.GetStat("a.txt")!.Value.LinkCount);
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Rename_DirectoryReplacesAnEmptyDirectory(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("source");
        harness.CreateDirectory("source/sub");
        harness.CreateDirectory("full");
        harness.CreateDirectory("full/file");
        harness.CreateDirectory("empty");
        Assert.Equal(WasiErrno.NotEmpty, Rename(harness, "source", "full"));
        Assert.Equal(WasiErrno.InvalidArgument, Rename(harness, "source", "source/sub"));
        Assert.Equal(WasiErrno.Busy, Rename(harness, "source", "."));
        Assert.Equal(WasiErrno.Success, Rename(harness, "source", "empty"));
        Assert.Equal(["empty", "full"], files.FileSystem.EnumerateDirectory("").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal("sub", Assert.Single(files.FileSystem.EnumerateDirectory("empty")).Name);
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void ReadDirectory_WhileTheFilesAreDeleted_ReturnsEachFileOnce(string kind)
    {
        const int Count = 300;
        using var files = new TestFileSystem(kind);
        for (var i = 0; i < Count; i++)
        {
            files.FileSystem.OpenFile($"file{i:D4}", FileMode.CreateNew, FileAccess.Write).Dispose();
        }

        using var harness = new WasiHarness(files.FileSystem);
        var directory = harness.Open(".", Directory);
        var cookie = 0UL;
        var deleted = 0;
        while (true)
        {
            // A buffer of a few entries, as 'rm -r' whose files are deleted between two calls
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdReaddir(harness.Memory, directory, 100, 200, cookie, 400)));
            var used = harness.ReadUInt32(400);
            var names = new List<string>();
            for (var offset = 100u; offset + 24 <= 100 + used; offset += 24 + harness.ReadUInt32(offset + 16))
            {
                var length = harness.ReadUInt32(offset + 16);
                if (offset + 24 + length > 100 + used)
                    break;

                cookie = harness.ReadUInt64(offset);
                names.Add(Encoding.UTF8.GetString(harness.Memory, (int)offset + 24, (int)length));
            }

            foreach (var name in names.Where(name => name is not ("." or "..")))
            {
                Assert.Equal(WasiErrno.Success, harness.PathCall(name, (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
                deleted++;
            }

            if (used < 200)
                break;
        }

        Assert.Equal(Count, deleted);
        Assert.Empty(files.FileSystem.EnumerateDirectory(""));

        // The cookie 0 lists the directory again
        Assert.Equal([".", ".."], harness.ReadDirectory(directory));
        harness.CreateDirectory("new");
        Assert.Equal([".", "..", "new"], harness.ReadDirectory(directory));

        // A cookie of another descriptor designates the entries of the directory
        var other = harness.Open(".", Directory);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdReaddir(harness.Memory, other, 100, 200, 2, 400)));
        Assert.Equal(27u, harness.ReadUInt32(400));
    }

    [Fact]
    public void DirectorySnapshots_LimitTheirMemory()
    {
        var snapshots = new WasiDirectorySnapshots();
        var name = new string('n', 1024 * 1024);
        var first = snapshots.Add([.. Enumerable.Repeat(new WasiDirectoryEntry(name, WasiFileType.RegularFile, 0), 20)]);
        var second = snapshots.Add([new WasiDirectoryEntry("a", WasiFileType.RegularFile, 0)]);
        Assert.NotNull(first.Entries);

        // The oldest snapshot is released for the new one, and the last one is kept whatever its size
        var third = snapshots.Add([.. Enumerable.Repeat(new WasiDirectoryEntry(name, WasiFileType.RegularFile, 0), 20)]);
        Assert.Null(first.Entries);
        Assert.NotNull(second.Entries);
        var large = snapshots.Add([.. Enumerable.Repeat(new WasiDirectoryEntry(name, WasiFileType.RegularFile, 0), 40)]);
        Assert.Null(second.Entries);
        Assert.Null(third.Entries);
        Assert.HasCount(40, large.Entries!);
        large.Release();
        Assert.Equal(0, snapshots.Size);

        // The snapshot of a descriptor is released with it
        using var files = new TestFileSystem("memory");
        var directory = new WasiDirectoryFd(files.FileSystem, "", preopenName: null, WasiRights.Directory, WasiRights.DirectoryInheriting);
        Assert.HasCount(2, directory.GetSnapshot(snapshots, restart: true, store: null));
        Assert.NotEqual(0, snapshots.Size);
        directory.Close();
        Assert.Equal(0, snapshots.Size);
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Paths_ManyDirectories(string kind)
    {
        // More directories than those that stay open during a resolution, followed by as many '..'
        const int Depth = WasiPathResolver.MaxOpenDirectories * 2;
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        var path = "";
        for (var i = 0; i < Depth; i++)
        {
            path += "d/";
            harness.CreateDirectory(path);
        }

        harness.CreateDirectory("d/d/target");
        var parents = string.Concat(Enumerable.Repeat("../", Depth - 2));
        Assert.Equal(WasiFileType.Directory, harness.GetFileType(path + parents + "target"));
        Assert.Equal(WasiFileType.Directory, harness.GetFileType(path + parents + path["d/d/".Length..]));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen(path + parents + "../../..", out _, Directory));

        var directory = harness.Open(path, Directory);
        Assert.Equal([".", ".."], harness.ReadDirectory(directory));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("..", out _, Directory, directory: directory));
    }

    [Fact]
    public void Paths_TheDepthIsLimited()
    {
        using var harness = new WasiHarness(new WasiInMemoryFileSystem());
        var path = string.Concat(Enumerable.Repeat("d/", WasiPathResolver.MaxDepth));
        for (var i = 1; i <= WasiPathResolver.MaxDepth; i++)
        {
            harness.CreateDirectory(path[..(i * 2)]);
        }

        Assert.Equal(WasiFileType.Directory, harness.GetFileType(path));
        Assert.Equal(WasiErrno.Success, harness.TryOpen(path, out var directory, Directory));

        // Nor can a descriptor reach a deeper directory
        Assert.Equal(WasiErrno.Success, harness.PathCall("d", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, directory, address, length)));
        Assert.Equal(WasiErrno.NameTooLong, harness.TryOpen("d", out _, Directory, directory: directory));
        Assert.Equal(WasiErrno.NameTooLong, harness.TryOpen("d/file", out _, Create, directory: directory));
        Assert.Equal(WasiErrno.NameTooLong, harness.TryOpen(path + "d/file", out _, Create));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Paths_TheResolutionChecksTheInterruption(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("d");
        var path = string.Concat(Enumerable.Repeat("d/../", 100)) + "d";

        var checks = 0;
        using var runtime = new WasmRuntime();
        using var store = runtime.CreateStore(new WasmStoreOptions
        {
            CheckInterrupt = () =>
            {
                if (++checks == 50)
                    throw new IOException("Interrupted");
            },
        });
        harness.Wasi.CurrentStore = store;
        Assert.Throws<WasiSleep.InterruptedException>(() => harness.GetFileType(path));
        Assert.Equal(50, checks);
        Assert.Equal(WasiFileType.Directory, harness.GetFileType(path));
        Assert.Equal(50 + 201, checks);

        checks = 0;
        var root = Components.WasiFileDescriptor.CreatePreopened(files.FileSystem, new Components.WasiComponentFileLimits(10, 10), store);
        Assert.Throws<WasiSleep.InterruptedException>(() => Components.WasiComponentFiles.StatAt(root, follow: false, path));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void Directories_DescriptorKeepsItsDirectoryWhenItIsMoved(string kind)
    {
        using var files = new TestFileSystem(kind);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("d");
        harness.CreateDirectory("d/e");
        var directory = harness.Open("d/e", Directory);
        Assert.Equal(WasiErrno.Success, Rename(harness, "d", "moved"));
        harness.CreateDirectory("d");
        harness.CreateDirectory("d/e");

        // The descriptor never designates the directory that replaced its own
        var kept = files.FileSystem.KeepsOpenDirectories;
        Assert.Equal(kept ? WasiErrno.Success : WasiErrno.NoEntry, harness.TryOpen("file.txt", out _, Create, directory: directory));
        Assert.Empty(files.FileSystem.EnumerateDirectory("d/e"));
        Assert.HasCount(kept ? 1 : 0, files.FileSystem.EnumerateDirectory("moved/e"));
        Assert.Equal(kept ? WasiErrno.Success : WasiErrno.NoEntry, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, directory, 0)));
    }

    [Theory]
    [MemberData(nameof(FileSystems))]
    public void ReadOnlyFileSystem_CannotBeChanged(string kind)
    {
        using var files = new TestFileSystem(kind, isReadOnly: true);
        switch (files.FileSystem)
        {
            case WasiInMemoryFileSystem memory:
                memory.AddFile("file.txt", "content"u8);
                break;

            case WasiHostFileSystem host:
                File.WriteAllText(Path.Combine(host.RootDirectory, "file.txt"), "content");
                break;
        }

        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal("content", harness.Read(harness.Open("file.txt", rights: WasiRights.FdRead)));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, harness.TryOpen("file.txt", out _, rights: WasiRights.FdWrite));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, harness.TryOpen("new.txt", out _, Create));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, harness.TryOpen("file.txt", out _, Truncate));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, harness.PathCall("dir", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, harness.PathCall("file.txt", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.ReadOnlyFileSystem, Rename(harness, "file.txt", "other.txt"));

        // A file opened only to read it has no right to write
        var fd = harness.Open("file.txt", rights: WasiRights.FdRead | WasiRights.FdSeek);
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryWrite(fd, "x", out _));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatGet(harness.Memory, fd, 0)));
        Assert.Equal(0UL, harness.ReadUInt64(8) & WasiRights.FdWrite);
    }

    [Fact]
    public void Rights_CanOnlyBeRemoved()
    {
        var files = new WasiInMemoryFileSystem();
        files.AddFile("file.txt", "content"u8);
        using var harness = new WasiHarness(files);
        var fd = harness.Open("file.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetRights(fd, WasiRights.FdWrite, 0)));
        Assert.Equal(WasiErrno.NotCapable, harness.TryRead(fd, 1, out _));
        Assert.Equal(WasiErrno.NotCapable, WasiHarness.Call(() => harness.Wasi.FdFdstatSetRights(fd, WasiRights.FdWrite | WasiRights.FdRead, 0)));

        // The directory gives its inheriting rights to the files opened from it
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetRights(WasiHarness.Root, WasiRights.Directory, WasiRights.FdRead)));
        fd = harness.Open("file.txt");
        Assert.Equal("content", harness.Read(fd));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryWrite(fd, "x", out _));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatGet(harness.Memory, fd, 0)));
        Assert.Equal(WasiRights.FdRead, harness.ReadUInt64(8));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFdstatSetRights(WasiHarness.Root, WasiRights.Directory & ~WasiRights.PathOpen, 0)));
        Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("file.txt", out _));
    }

    [Fact]
    public void FileDescriptors_RenumberAndLimit()
    {
        var files = new WasiInMemoryFileSystem();
        files.AddFile("a.txt", "a"u8);
        files.AddFile("b.txt", "b"u8);
        using var harness = new WasiHarness(files);
        var a = harness.Open("a.txt");
        var b = harness.Open("b.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdRenumber(a, b)));
        Assert.Equal("a", harness.Read(b));
        Assert.Equal(WasiErrno.BadFileDescriptor, harness.TryRead(a, 1, out _));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdRenumber(a, b)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.FdRenumber(b, 100)));

        // The lowest free descriptor is reused
        Assert.Equal(a, harness.Open("a.txt"));

        while (harness.TryOpen(".", out _, Directory) == WasiErrno.Success)
        {
        }

        Assert.Equal(WasiOptions.DefaultMaxOpenFiles, harness.Wasi.FileDescriptorCount);
        Assert.Equal(WasiErrno.TooManyOpenFiles, harness.TryOpen(".", out _, Directory));
    }

    [Fact]
    public void FileDescriptors_TheLimitIsAnOption()
    {
        var files = new WasiInMemoryFileSystem();
        using var harness = new WasiHarness(new WasiOptions { PreopenedDirectories = [new WasiPreopenedDirectory("/", files)], MaxOpenFiles = 6 });
        var a = harness.Create("a.txt", "a");
        _ = harness.Open(".", Directory);

        // The file is neither created nor truncated
        Assert.Equal(WasiErrno.TooManyOpenFiles, harness.TryOpen("b.txt", out _, Create));
        Assert.Equal(WasiErrno.TooManyOpenFiles, harness.TryOpen("a.txt", out _, Truncate));
        Assert.Null(files.GetStat("b.txt"));
        Assert.Equal(1UL, files.GetStat("a.txt")!.Value.Size);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(a)));
        Assert.Equal(a, harness.Open("b.txt", Create));
    }

    [Fact]
    public void Output_IsLimited()
    {
        using var output = new MemoryStream();
        using var error = new MemoryStream();
        var options = new WasiOptions { StandardOutput = output, StandardError = error, MaxOutputSize = 10 };
        using (var harness = new WasiHarness(options))
        {
            // The two streams share the limit: the write that reaches it is short, and the next one fails
            Assert.Equal(6u, harness.Write(1, "abcdef"));
            Assert.Equal(4u, harness.Write(2, "ghijkl"));
            Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(1, "m", out _));
            Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(2, "m", out _));
            Assert.Equal(0u, harness.Write(1, ""));
        }

        Assert.Equal("abcdef", Encoding.UTF8.GetString(output.ToArray()));
        Assert.Equal("ghij", Encoding.UTF8.GetString(error.ToArray()));

        // A component writes to the same streams
        var state = new Components.WasiComponentState(options);
        state.StandardOutput!.Write("12345"u8);
        Assert.Equal(WasiErrno.NoSpace, Assert.Throws<WasiException>(() => state.StandardError!.Write("6789AB"u8)).Errno);
        Assert.Equal("ghij6789A", Encoding.UTF8.GetString(error.ToArray()));

        // Without a stream, the bytes are discarded: they do not count
        using var discarding = new WasiHarness(new WasiOptions { MaxOutputSize = 1 });
        Assert.Equal(6u, discarding.Write(1, "abcdef"));
    }

    [Fact]
    public void ReadAndWrite_TheBytesOfACallAreLimited()
    {
        var files = new WasiInMemoryFileSystem();
        files.AddFile("source.txt", new byte[1000]);
        using var output = new MemoryStream();
        using var harness = new WasiHarness(new WasiOptions { PreopenedDirectories = [new WasiPreopenedDirectory("/", files)], StandardOutput = output, MaxTransferSize = 250 });

        // The vectors designate the same 100 bytes 8 times: the call transfers the bytes that the limit allows
        for (var i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(i * 8), 512);
            BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan((i * 8) + 4), 100);
        }

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdWrite(harness.Memory, 1, 0, 8, 100)));
        Assert.Equal(250u, harness.ReadUInt32(100));
        Assert.Equal(250, output.Length);

        var file = harness.Open("file.txt", Create);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPwrite(harness.Memory, file, 0, 8, 0, 100)));
        Assert.Equal(250u, harness.ReadUInt32(100));
        Assert.Equal(250UL, files.GetStat("file.txt")!.Value.Size);

        var source = harness.Open("source.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdRead(harness.Memory, source, 0, 8, 100)));
        Assert.Equal(250u, harness.ReadUInt32(100));

        // The components have the same limit
        var root = Components.WasiFileDescriptor.CreatePreopened(files, new Components.WasiComponentFileLimits(10, 250), store: null);
        var descriptor = Components.WasiComponentFiles.OpenAt(root, follow: false, "file.txt", create: false, mustBeDirectory: false, exclusive: false, truncate: false, read: true, write: true, mutate: false);
        Assert.Equal(250UL, Components.WasiComponentFiles.Write(descriptor, new byte[1000], 0));
        Assert.HasCount(250, Components.WasiComponentFiles.Read(descriptor, 1000, 0).Bytes);
    }

    [Fact]
    public void Write_ErrorAfterSomeBytes_ReturnsTheirNumber()
    {
        var files = new WasiInMemoryFileSystem { MaxFileSize = 150 };
        using var harness = new WasiHarness(files);
        var file = harness.Open("file.txt", Create);
        for (var i = 0; i < 2; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan(i * 8), 512);
            BinaryPrimitives.WriteUInt32LittleEndian(harness.Memory.AsSpan((i * 8) + 4), 100);
        }

        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdWrite(harness.Memory, file, 0, 2, 100)));
        Assert.Equal(100u, harness.ReadUInt32(100));
        Assert.Equal(100UL, files.GetStat("file.txt")!.Value.Size);
        Assert.Equal(WasiErrno.FileTooLarge, WasiHarness.Call(() => harness.Wasi.FdWrite(harness.Memory, file, 0, 2, 100)));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(WasiRights.FdFlagSync, 3)]
    [InlineData(WasiRights.FdFlagDsync, 3)]
    [InlineData(WasiRights.FdFlagRsync, 3)]
    public void Write_WithASynchronizedDescriptor_FlushesTheFile(int flags, int expectedFlushes)
    {
        var files = new FlushCountingFileSystem();
        using var harness = new WasiHarness(files);
        var fd = harness.Open("file.txt", Create, fdFlags: (ushort)flags);
        harness.Write(fd, "a");
        harness.Write(fd, "b");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdPwrite(harness.Memory, fd, 0, 0, 0, 100)));
        Assert.Equal(expectedFlushes, files.FlushCount);

        // The flags of the components
        files.FlushCount = 0;
        var root = new Components.WasiFileDescriptor(files, "", isDirectory: true, stream: null, canRead: true, canWrite: false, canMutate: true);
        var descriptor = Components.WasiComponentFiles.OpenAt(root, follow: false, "file.txt", create: false, mustBeDirectory: false, exclusive: false, truncate: false, read: true, write: true, mutate: false, (ushort)flags);
        for (var i = 0; i < 3; i++)
        {
            Components.WasiComponentFiles.Write(descriptor, [1], 0);
        }

        Assert.Equal(expectedFlushes, files.FlushCount);
        var names = Components.WasiComponentFiles.GetFlags(descriptor);
        Assert.HasCount(flags == 0 ? 2 : 3, names);
        Assert.Equal((ushort)flags, Components.WasiComponentFiles.GetSyncFlags(names));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Rename_CaseOfTheNameInAFileSystemThatIgnoresTheCase(bool hasInodes)
    {
        var files = new CaseInsensitiveFileSystem(hasInodes);
        using var harness = new WasiHarness(files);
        harness.CreateDirectory("Foo");
        harness.Create("Foo/a.txt", "content");
        harness.Create("B.txt", "content");
        if (hasInodes)
        {
            // The destination is the source: it is not deleted
            Assert.Equal(WasiErrno.Success, Rename(harness, "Foo", "foo"));
            Assert.Equal(WasiErrno.Success, Rename(harness, "B.txt", "b.txt"));
            Assert.Equal(["b.txt", "foo"], files.EnumerateDirectory("").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        }
        else
        {
            Assert.Equal(WasiErrno.NotEmpty, Rename(harness, "Foo", "foo"));
        }

        Assert.Equal("a.txt", Assert.Single(files.EnumerateDirectory("foo")).Name);
        Assert.Equal(7UL, files.GetStat("foo/a.txt")!.Value.Size);
    }

    /// <summary>A file system of an application, whose names ignore the case. Its operations trust their preconditions: the deletion of a directory deletes its files.</summary>
    private sealed class CaseInsensitiveFileSystem(bool hasInodes) : WasiFileSystem
    {
        private readonly WasiInMemoryFileSystem _files = new();

        /// <summary>Returns a path with the names of the existing entries.</summary>
        private string Find(string path)
        {
            var result = "";
            foreach (var name in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                var existing = _files.GetStat(result) is { Type: WasiFileType.Directory } ? _files.EnumerateDirectory(result).FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase)).Name : null;
                result = WasiPaths.Combine(result, existing ?? name);
            }

            return result;
        }

        /// <summary>Returns the path of a new name in an existing directory.</summary>
        private string FindParent(string path) => WasiPaths.Combine(Find(WasiPaths.GetParent(path)), WasiPaths.GetName(path));

        public override WasiFileStat? GetStat(string path) => _files.GetStat(Find(path)) is { } stat ? stat with { Inode = hasInodes ? stat.Inode : 0 } : null;

        public override string ReadSymbolicLink(string path) => _files.ReadSymbolicLink(Find(path));

        public override Stream OpenFile(string path, FileMode mode, FileAccess access) => _files.OpenFile(Find(path), mode, access);

        public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path) => _files.EnumerateDirectory(Find(path)).Select(entry => entry with { Inode = hasInodes ? entry.Inode : 0 });

        public override void CreateDirectory(string path) => _files.CreateDirectory(FindParent(path));

        public override void DeleteDirectory(string path)
        {
            foreach (var entry in _files.EnumerateDirectory(Find(path)).ToArray())
            {
                _files.DeleteFile(WasiPaths.Combine(Find(path), entry.Name));
            }

            _files.DeleteDirectory(Find(path));
        }

        public override void DeleteFile(string path) => _files.DeleteFile(Find(path));

        public override void Move(string sourcePath, string destinationPath) => _files.Move(Find(sourcePath), FindParent(destinationPath));

        public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => _files.SetTimes(Find(path), lastAccessTime, lastWriteTime);
    }

    /// <summary>A file system of an application, which gives its files by their paths and counts the flushes of their streams.</summary>
    private sealed class FlushCountingFileSystem : WasiFileSystem
    {
        private readonly WasiInMemoryFileSystem _files = new();

        public int FlushCount { get; set; }

        public override WasiFileStat? GetStat(string path) => _files.GetStat(path);

        public override string ReadSymbolicLink(string path) => _files.ReadSymbolicLink(path);

        public override Stream OpenFile(string path, FileMode mode, FileAccess access)
        {
            _files.OpenFile(path, mode, access).Dispose();
            return new FlushCountingStream(this);
        }

        public override IEnumerable<WasiDirectoryEntry> EnumerateDirectory(string path) => _files.EnumerateDirectory(path);

        public override void CreateDirectory(string path) => _files.CreateDirectory(path);

        public override void DeleteDirectory(string path) => _files.DeleteDirectory(path);

        public override void DeleteFile(string path) => _files.DeleteFile(path);

        public override void Move(string sourcePath, string destinationPath) => _files.Move(sourcePath, destinationPath);

        public override void SetTimes(string path, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => _files.SetTimes(path, lastAccessTime, lastWriteTime);

        private sealed class FlushCountingStream(FlushCountingFileSystem fileSystem) : MemoryStream
        {
            public override void Flush() => fileSystem.FlushCount++;
        }
    }

    [Fact]
    public void Times_AreSetAndValidated()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 5, 6, 7, 8, 9, TimeSpan.Zero));
        var files = new WasiInMemoryFileSystem();
        files.AddFile("file.txt", "content"u8);
        using var harness = new WasiHarness(new WasiOptions { TimeProvider = time, PreopenedDirectories = [new WasiPreopenedDirectory("/", files)] });
        var fd = harness.Open("file.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatSetTimes(fd, 1_000_000_000, 0, WasiRights.SetAccessTime | WasiRights.SetWriteTimeNow)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 0)));
        Assert.Equal(1_000_000_000UL, harness.ReadUInt64(40));
        Assert.Equal(WasiImplementation.ToTimestamp(time.GetUtcNow()), harness.ReadUInt64(48));

        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdFilestatSetTimes(fd, 0, 0, WasiRights.SetAccessTime | WasiRights.SetAccessTimeNow)));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdFilestatSetTimes(fd, 0, 0, WasiRights.SetWriteTime | WasiRights.SetWriteTimeNow)));
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.FdFilestatSetTimes(fd, 0, 0, 16)));
        Assert.Equal(WasiErrno.Success, harness.PathCall("file.txt", (address, length) => harness.Wasi.PathFilestatSetTimes(harness.Memory, WasiHarness.Root, 0, address, length, 0, 2_000_000_000, WasiRights.SetWriteTime)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 0)));
        Assert.Equal(2_000_000_000UL, harness.ReadUInt64(48));

        // The descriptor keeps its file: once the file is moved, the file at its old path is another file, whose times do not change
        files.Move("file.txt", "moved.txt");
        files.AddFile("file.txt", "another file"u8);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatSetTimes(fd, 0, 3_000_000_000, WasiRights.SetWriteTime)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 0)));
        Assert.Equal(7UL, harness.ReadUInt64(32));
        Assert.Equal(3_000_000_000UL, harness.ReadUInt64(48));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(3), files.GetStat("moved.txt")!.Value.LastWriteTime);
        Assert.NotEqual(3_000_000_000UL, files.GetStat("file.txt")!.Value.LastWriteTime.ToUnixTimeMilliseconds() * 1_000_000);
    }

    [Fact]
    public void RandomBytes_HaveTheRequestedLength()
    {
        var state = new Meziantou.Framework.WasmEngine.Wasi.Components.WasiComponentState(new WasiOptions());
        Assert.HasCount(2 * 1024 * 1024, state.GetRandomBytes(2 * 1024 * 1024));
        Assert.Throws<WasmTrapException>(() => state.GetRandomBytes((ulong)Meziantou.Framework.WasmEngine.Wasi.Components.WasiComponentState.MaxRandomBytes + 1));
    }

    [Fact]
    public void HardLinks_ShareTheFile()
    {
        var files = new WasiInMemoryFileSystem();
        files.AddFile("file.txt", "content"u8);
        using var harness = new WasiHarness(files);
        var (source, sourceLength) = harness.String("file.txt");
        var (link, linkLength) = harness.String("link.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PathLink(harness.Memory, WasiHarness.Root, 0, source, sourceLength, WasiHarness.Root, link, linkLength)));
        Assert.Equal(WasiErrno.Exists, WasiHarness.Call(() => harness.Wasi.PathLink(harness.Memory, WasiHarness.Root, 0, source, sourceLength, WasiHarness.Root, link, linkLength)));
        harness.Write(harness.Open("link.txt", Truncate), "changed");
        Assert.Equal("changed", Encoding.UTF8.GetString(files.ReadAllBytes("file.txt")));
        Assert.Equal(WasiErrno.Success, harness.PathCall("file.txt", (address, length) => harness.Wasi.PathFilestatGet(harness.Memory, WasiHarness.Root, 0, address, length, 0)));
        Assert.Equal(2UL, harness.ReadUInt64(24));

        using var temporaryDirectory = TemporaryDirectory.Create();
        temporaryDirectory.CreateTextFile("file.txt", "content");
        var hostFiles = new WasiHostFileSystem(temporaryDirectory.FullPath);
        using var host = new WasiHarness(hostFiles);
        (source, sourceLength) = host.String("file.txt");
        (link, linkLength) = host.String("link.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => host.Wasi.PathLink(host.Memory, WasiHarness.Root, 0, source, sourceLength, WasiHarness.Root, link, linkLength)));
        Assert.Equal(WasiErrno.Exists, WasiHarness.Call(() => host.Wasi.PathLink(host.Memory, WasiHarness.Root, 0, source, sourceLength, WasiHarness.Root, link, linkLength)));
        File.WriteAllText(temporaryDirectory.GetFullPath("link.txt"), "changed");
        Assert.Equal("changed", File.ReadAllText(temporaryDirectory.GetFullPath("file.txt")));

        // The two names are the same file: the same serial number, and two links
        var fileStat = hostFiles.GetStat("file.txt")!.Value;
        var linkStat = hostFiles.GetStat("link.txt")!.Value;
        Assert.Equal(fileStat.Inode, linkStat.Inode);
        Assert.Equal(2UL, fileStat.LinkCount);
        Assert.NotEqual(fileStat.Inode, hostFiles.GetStat("")!.Value.Inode);
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => hostFiles.CreateHardLink("directory-link", "")).Errno);
    }

    [Fact]
    public void HardLinks_DoNotFollowTheSymbolicLinks()
    {
        // A hard link of a symbolic link to a file outside of the directory is a link to the symbolic link, not to the file
        using var outside = TemporaryDirectory.Create();
        outside.CreateTextFile("secret.txt", "secret");
        using var temporaryDirectory = TemporaryDirectory.Create();
        try
        {
            File.CreateSymbolicLink(temporaryDirectory.GetFullPath("escape"), outside.GetFullPath("secret.txt"));
        }
        catch (IOException)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }
        catch (UnauthorizedAccessException)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        var files = new WasiHostFileSystem(temporaryDirectory.FullPath);
        files.CreateHardLink("link", "escape");

        Assert.Equal(WasiFileType.SymbolicLink, files.GetStat("link")!.Value.Type);
        Assert.Equal(1UL, new WasiHostFileSystem(outside.FullPath).GetStat("secret.txt")!.Value.LinkCount);
    }

    [Theory]
    [InlineData("host", false)]
    [InlineData("host", true)]
    [InlineData("host-path", false)]
    [InlineData("host-path", true)]
    public void HostFileSystem_OpenDirectoryReplacedByASymbolicLinkCannotLeaveTheDirectory(string kind, bool rename)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        var outside = Path.GetDirectoryName(((WasiHostFileSystem)files.FileSystem).RootDirectory)!;
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("w");
        harness.CreateDirectory("w/a");
        var fd = harness.Open("w/a", Directory);
        if (rename)
        {
            Assert.Equal(WasiErrno.Success, Rename(harness, "w/a", "moved"));
        }
        else
        {
            Assert.Equal(WasiErrno.Success, harness.PathCall("w/a", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
        }

        Assert.Equal(WasiErrno.Success, harness.PathCall("w", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));

        // The module puts a link to the parent of the root at the path of the directory it holds open: the link is
        // created in a deeper directory, where its target is inside the root, then its directory is moved up
        harness.CreateDirectory("deep");
        harness.CreateDirectory("deep/w");
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "../../..", "deep/w/a"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "../..", "deep/w/a"));
        Assert.Equal(WasiErrno.Success, Rename(harness, "deep/w", "w"));
        Assert.Equal(WasiFileType.SymbolicLink, files.FileSystem.GetStat("w/a")?.Type);

        // The descriptor holds the directory itself, which was moved or removed, or its path, which is a link
        var keepsDirectory = files.FileSystem.KeepsOpenDirectories;
        var openErrno = keepsDirectory ? WasiErrno.NoEntry : WasiErrno.NotCapable;
        var createErrno = keepsDirectory && rename ? WasiErrno.Success : openErrno;
        Assert.Equal(openErrno, harness.TryOpen("secret.txt", out _, directory: fd));
        Assert.Equal(createErrno, harness.TryOpen("created.txt", out _, Create | Truncate, directory: fd));
        Assert.False(File.Exists(Path.Join(outside, "created.txt")));
        Assert.Equal(createErrno, harness.PathCall("created", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, fd, address, length)));
        Assert.False(System.IO.Directory.Exists(Path.Join(outside, "created")));
        if (keepsDirectory)
        {
            Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 100)));
            Assert.Equal(WasiErrno.NotCapable, harness.TryOpen("../w/a/secret.txt", out _, directory: fd));
            if (rename)
            {
                Assert.Equal([".", "..", "created", "created.txt"], harness.ReadDirectory(fd));
                Assert.Equal(WasiFileType.RegularFile, files.FileSystem.GetStat("moved/created.txt")?.Type);
            }
        }
        else
        {
            Assert.Equal(WasiErrno.NotCapable, WasiHarness.Call(() => harness.Wasi.FdReaddir(harness.Memory, fd, 100, 1000, 0, 2000)));
            Assert.Equal(WasiErrno.NotCapable, WasiHarness.Call(() => harness.Wasi.FdFilestatGet(harness.Memory, fd, 100)));
        }

        // The file system does not follow a link before the last name either
        Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => files.FileSystem.GetStat("w/a/secret.txt")).Errno);
        Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => files.FileSystem.OpenFile("w/a/secret.txt", FileMode.Open, FileAccess.Read)).Errno);
        Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => files.FileSystem.EnumerateDirectory("w/a")).Errno);
        Assert.Equal("secret", File.ReadAllText(Path.Join(outside, "secret.txt")));
    }

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_RejectsTheLinksThatLeaveTheDirectory(string kind)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("d");
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "..", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "../../../../../../../../..", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "d/../..", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "../..", "d/link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "d/../d", "link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "..", "d/parent"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "../d/./x", "d/sibling"));

        // A link that is moved alone must stay inside the directory from its new place
        Assert.Equal(WasiErrno.NotPermitted, Rename(harness, "d/parent", "parent"));
        Assert.Equal(WasiFileType.SymbolicLink, files.FileSystem.GetStat("d/parent")?.Type);
        Assert.Equal(WasiErrno.Success, Rename(harness, "d/parent", "d/renamed"));
        Assert.Equal("..", files.FileSystem.ReadSymbolicLink("d/renamed"));

        // From 'd', the target 'd/../d' goes through 'd/d', which the module could create as a link to '..'
        Assert.Equal(WasiErrno.NotPermitted, Rename(harness, "link", "d/link"));
        harness.CreateDirectory("d/d");
        Assert.Equal(WasiErrno.Success, Rename(harness, "link", "d/link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "d/file.txt", "file"));
        Assert.Equal(WasiErrno.Success, Rename(harness, "file", "d/file"));
    }

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_RejectsTheLinksWhoseParentsAreNotTheirDirectories(string kind)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("d");
        harness.CreateDirectory("d/sub");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("file.txt", "file"))));

        // 'self/..' is the parent of the root for the operating system, and not the root
        Assert.Equal(WasiErrno.Success, Symlink(harness, ".", "self"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "self/../secret.txt", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "d/../self/../secret.txt", "link"));

        // A missing entry can be created later as a link, and the parent of a file does not exist
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "missing/../file.txt", "link"));
        Assert.Equal(WasiErrno.NotPermitted, Symlink(harness, "file.txt/../file.txt", "link"));

        // The targets that stay inside the root are accepted, including through a link
        Assert.Equal(WasiErrno.Success, Symlink(harness, "d/sub/../../file.txt", "link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, ".", "d/self"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "self/../file.txt", "d/link"));
        Assert.Equal(WasiErrno.Success, Symlink(harness, "missing/file.txt", "dangling"));

        // A hard link gives a link another directory, as a move does
        Assert.Equal(WasiErrno.Success, Symlink(harness, "../../file.txt", "d/sub/link"));
        Assert.Equal(WasiErrno.NotPermitted, HardLink(harness, "d/sub/link", "hard"));
        Assert.Equal(WasiErrno.NotPermitted, HardLink(harness, "d/sub/link", "d/hard"));
        Assert.Null(files.FileSystem.GetStat("hard"));
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => files.FileSystem.CreateHardLink("hard", "d/sub/link")).Errno);
        var root = new Components.WasiFileDescriptor(files.FileSystem, "", isDirectory: true, stream: null, canRead: true, canWrite: false, canMutate: true);
        Assert.Equal(WasiErrno.NotPermitted, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.LinkAt(root, follow: false, "d/sub/link", root, "hard")).Errno);
    }

    private static WasiErrno HardLink(WasiHarness harness, string existing, string path)
    {
        var (existingAddress, existingLength) = harness.String(existing);
        var (address, length) = harness.String(path);
        return WasiHarness.Call(() => harness.Wasi.PathLink(harness.Memory, WasiHarness.Root, 0, existingAddress, existingLength, WasiHarness.Root, address, length));
    }

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_LimitsTheBytesAndTheEntriesOfTheModule(string kind)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiHostFileSystem(Path.GetTempPath()) { MaxSize = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiHostFileSystem(Path.GetTempPath()) { MaxEntryCount = -1 });

        // The files that the directory already has do not count
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("root/host.txt", "0123456789");
        var backend = kind == "host-path" ? PathHostFileSystemBackend.Instance : HostFileSystemBackend.Default;
        var files = new WasiHostFileSystem(directory.GetFullPath("root"), isReadOnly: false, backend) { MaxSize = 100, MaxEntryCount = 3 };
        using var harness = new WasiHarness(files);
        var fd = harness.Create("a.txt", new string('a', 60));
        Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(fd, new string('a', 41), out _));
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 101)));
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 101)));
        Assert.Equal(40u, harness.Write(fd, new string('a', 40)));
        Assert.Equal(100UL, files.GetStat("a.txt")!.Value.Size);

        // The bytes that are written again do not count, nor do those of a truncated file
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 0, 0)));
        Assert.Equal(50u, harness.Write(fd, new string('b', 50)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 80)));
        var second = harness.Create("b.txt", new string('b', 20));
        Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(second, "b", out _));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(second)));
        second = harness.Create("b.txt", new string('c', 20));
        Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(second, "c", out _));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(second)));

        // The entries are limited, and an entry that cannot be created does not count
        Assert.Equal(WasiErrno.Exists, harness.PathCall("b.txt", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        harness.CreateDirectory("d");
        Assert.Equal(WasiErrno.NoSpace, harness.PathCall("e", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NoSpace, harness.TryOpen("c.txt", out _, Create));
        Assert.Equal(WasiErrno.NoSpace, HardLink(harness, "b.txt", "hard.txt"));
        Assert.Equal(WasiErrno.Success, harness.PathCall("d", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));

        // The bytes of a deleted file are given back, once with its last link
        Assert.Equal(WasiErrno.Success, HardLink(harness, "b.txt", "hard.txt"));
        Assert.Equal(WasiErrno.Success, harness.PathCall("b.txt", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 81)));
        Assert.Equal(WasiErrno.Success, harness.PathCall("hard.txt", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 100)));
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 101)));

        // A replaced file is given back too
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(fd)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(harness.Create("empty.txt", ""))));
        Assert.Equal(WasiErrno.Success, Rename(harness, "empty.txt", "a.txt"));
        fd = harness.Create("c.txt", new string('c', 100));
        Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(fd, "c", out _));
    }

    [Fact]
    [UnsupportedOSPlatform("windows")]
    public async Task HostFileSystem_RefusesToOpenAFifo()
    {
        if (OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("Windows has no FIFO in its directories");
        }

        using var directory = TemporaryDirectory.Create();
        using (var process = Process.Start("mkfifo", [directory.GetFullPath("fifo")]))
        {
            await process.WaitForExitAsync(CancellationToken.None);
            Assert.Equal(0, process.ExitCode);
        }

        // Without O_NONBLOCK, the opening waits for a program that opens the other end: another thread checks that it does not
        var files = new WasiHostFileSystem(directory.FullPath);
        var open = Task.Run(() =>
        {
            using var harness = new WasiHarness(files);
            return (harness.TryOpen("fifo", out _, rights: WasiRights.FdRead), harness.GetFileType("fifo"));
        });
        var (errno, type) = await open.WaitAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(WasiErrno.NotSupported, errno);
        Assert.Equal(WasiFileType.Unknown, type);
    }

    [Theory]
    [InlineData(4, WasiErrno.Interrupted, WasiErrno.Interrupted)]
    [InlineData(6, WasiErrno.NoDeviceOrAddress, WasiErrno.NoDeviceOrAddress)]
    [InlineData(11, WasiErrno.Again, WasiErrno.Deadlock)]
    [InlineData(12, WasiErrno.NoMemory, WasiErrno.NoMemory)]
    [InlineData(23, WasiErrno.TooManyOpenFilesInSystem, WasiErrno.TooManyOpenFilesInSystem)]
    [InlineData(24, WasiErrno.TooManyOpenFiles, WasiErrno.TooManyOpenFiles)]
    [InlineData(26, WasiErrno.TextFileBusy, WasiErrno.TextFileBusy)]
    [InlineData(28, WasiErrno.NoSpace, WasiErrno.NoSpace)]
    [InlineData(32, WasiErrno.BrokenPipe, WasiErrno.BrokenPipe)]
    [InlineData(35, WasiErrno.Deadlock, WasiErrno.Again)]
    [InlineData(39, WasiErrno.NotEmpty, WasiErrno.IOError)]
    [InlineData(66, WasiErrno.IOError, WasiErrno.NotEmpty)]
    [InlineData(69, WasiErrno.IOError, WasiErrno.DiskQuota)]
    [InlineData(122, WasiErrno.DiskQuota, WasiErrno.IOError)]
    public void Errors_OfThePlatform(int errno, WasiErrno linux, WasiErrno bsd)
    {
        Assert.Equal(linux, WasiErrors.FromLinuxErrno(errno));
        Assert.Equal(bsd, WasiErrors.FromBsdErrno(errno));
    }

    [Theory]
    [InlineData(4, WasiErrno.TooManyOpenFiles)]
    [InlineData(8, WasiErrno.NoMemory)]
    [InlineData(19, WasiErrno.ReadOnlyFileSystem)]
    [InlineData(112, WasiErrno.NoSpace)]
    [InlineData(1295, WasiErrno.DiskQuota)]
    public void Errors_OfWindows(int error, WasiErrno expected) => Assert.Equal(expected, WasiErrors.FromWin32Error(error));

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_SymbolicLinkCreationCanBeDisabled(string kind)
    {
        using var files = new TestFileSystem(kind, allowSymbolicLinkCreation: false);
        using var harness = new WasiHarness(files.FileSystem);
        harness.CreateDirectory("d");
        Assert.Equal(WasiErrno.NotSupported, Symlink(harness, "d", "link"));
        Assert.Null(files.FileSystem.GetStat("link"));
        var root = new Components.WasiFileDescriptor(files.FileSystem, "", isDirectory: true, stream: null, canRead: true, canWrite: false, canMutate: true);
        Assert.Equal(WasiErrno.NotSupported, Assert.Throws<WasiException>(() => Components.WasiComponentFiles.SymlinkAt(root, "d", "link")).Errno);

        // The other operations still work
        Assert.Equal(WasiErrno.Success, Rename(harness, "d", "e"));
        Assert.Equal(WasiFileType.Directory, files.FileSystem.GetStat("e")?.Type);
    }

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_SetTimesDoesNotFollowTheLink(string kind)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        var root = ((WasiHostFileSystem)files.FileSystem).RootDirectory;
        File.WriteAllText(Path.Join(root, "file.txt"), "content");
        var originalTime = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Path.Join(root, "file.txt"), originalTime);
        using var harness = new WasiHarness(files.FileSystem);
        Assert.Equal(WasiErrno.Success, Symlink(harness, "file.txt", "link"));

        // Without the flag to follow the link, the times of the link change, not the times of its target
        Assert.Equal(WasiErrno.Success, harness.PathCall("link", (address, length) => harness.Wasi.PathFilestatSetTimes(harness.Memory, WasiHarness.Root, 0, address, length, 0, 2_000_000_000, WasiRights.SetWriteTime)));
        Assert.Equal(originalTime, File.GetLastWriteTimeUtc(Path.Join(root, "file.txt")));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(2), files.FileSystem.GetStat("link")!.Value.LastWriteTime);
    }

    [Theory]
    [MemberData(nameof(HostFileSystems))]
    public void HostFileSystem_MoveMovesTheSymbolicLinkNotItsTarget(string kind)
    {
        using var files = new TestFileSystem(kind);
        if (!files.SupportsSymbolicLinks)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        // An absolute link of the host to a file outside of the directory: a move must never copy the file it points to
        var root = ((WasiHostFileSystem)files.FileSystem).RootDirectory;
        var secret = Path.Join(Path.GetDirectoryName(root)!, "secret.txt");
        File.CreateSymbolicLink(Path.Join(root, "escape"), secret);
        File.WriteAllText(Path.Join(root, "existing.txt"), "existing");
        System.IO.Directory.CreateDirectory(Path.Join(root, "d"));

        Assert.Equal(WasiErrno.Exists, Assert.Throws<WasiException>(() => files.FileSystem.Move("escape", "existing.txt")).Errno);
        files.FileSystem.Move("escape", "d/moved");
        Assert.Null(files.FileSystem.GetStat("escape"));
        Assert.Equal(WasiFileType.SymbolicLink, files.FileSystem.GetStat("d/moved")?.Type);
        Assert.Equal(secret, new FileInfo(Path.Join(root, "d", "moved")).LinkTarget);

        files.FileSystem.Replace("d/moved", "existing.txt");
        Assert.Null(files.FileSystem.GetStat("d/moved"));
        Assert.Equal(WasiFileType.SymbolicLink, files.FileSystem.GetStat("existing.txt")?.Type);
        Assert.Equal(secret, new FileInfo(Path.Join(root, "existing.txt")).LinkTarget);
        Assert.Equal("secret", File.ReadAllText(secret));
        Assert.Equal(1UL, new WasiHostFileSystem(Path.GetDirectoryName(root)!).GetStat("secret.txt")!.Value.LinkCount);
    }

    [Fact]
    public void HostFileSystemBackend_DirectoryReplacementThatFailsRestoresTheDirectories()
    {
        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("root/parent/new/a.txt", "content");
        directory.CreateDirectory("root/current");

        // Another process adds a file to the directory that is replaced, before its deletion
        var backend = new InterferingBackend(name => File.WriteAllText(directory.GetFullPath("root") / name / "added.txt", ""));
        using var harness = new WasiHarness(new WasiHostFileSystem(directory.GetFullPath("root"), isReadOnly: false, backend));
        Assert.Equal(WasiErrno.NotEmpty, Rename(harness, "parent/new", "current"));
        Assert.Equal(["added.txt"], System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root/current")).Select(Path.GetFileName));
        Assert.Equal(["a.txt"], System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root/parent/new")).Select(Path.GetFileName));
        Assert.HasCount(2, System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root")));

        File.Delete(directory.GetFullPath("root/current/added.txt"));
        backend.BeforeDirectoryDeletion = null;
        Assert.Equal(WasiErrno.Success, Rename(harness, "parent/new", "current"));
        Assert.Equal(["a.txt"], System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root/current")).Select(Path.GetFileName));
        Assert.Empty(System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root/parent")));
        Assert.HasCount(2, System.IO.Directory.GetFileSystemEntries(directory.GetFullPath("root")));
    }

    /// <summary>A backend without a rename that replaces a directory, whose directories are changed by another process.</summary>
    private sealed class InterferingBackend(Action<string>? beforeDirectoryDeletion) : HostFileSystemBackend
    {
        private readonly PathHostFileSystemBackend _backend = PathHostFileSystemBackend.Instance;

        public Action<string>? BeforeDirectoryDeletion { get; set; } = beforeDirectoryDeletion;

        public override bool IsRelativeToOpenDirectories => _backend.IsRelativeToOpenDirectories;

        public override HostDirectory OpenRoot(string fullPath) => _backend.OpenRoot(fullPath);

        public override HostDirectory? TryOpenDirectory(HostDirectory parent, string name, out WasiErrno errno) => _backend.TryOpenDirectory(parent, name, out errno);

        public override WasiFileStat? GetStat(HostDirectory directory, string? name) => _backend.GetStat(directory, name);

        public override string ReadSymbolicLink(HostDirectory directory, string name) => _backend.ReadSymbolicLink(directory, name);

        public override Stream OpenFile(HostDirectory directory, string name, FileMode mode, FileAccess access) => _backend.OpenFile(directory, name, mode, access);

        public override List<WasiDirectoryEntry> EnumerateDirectory(HostDirectory directory, string? name) => _backend.EnumerateDirectory(directory, name);

        public override bool IsEmptyDirectory(HostDirectory directory, string name) => _backend.IsEmptyDirectory(directory, name);

        public override void CreateDirectory(HostDirectory directory, string name) => _backend.CreateDirectory(directory, name);

        public override void DeleteDirectory(HostDirectory directory, string name)
        {
            BeforeDirectoryDeletion?.Invoke(name);
            _backend.DeleteDirectory(directory, name);
        }

        public override void DeleteFile(HostDirectory directory, string name) => _backend.DeleteFile(directory, name);

        public override void Move(HostDirectory sourceDirectory, string sourceName, HostDirectory destinationDirectory, string destinationName, bool replace) => _backend.Move(sourceDirectory, sourceName, destinationDirectory, destinationName, replace);

        public override void SetTimes(HostDirectory directory, string? name, DateTimeOffset? lastAccessTime, DateTimeOffset? lastWriteTime) => _backend.SetTimes(directory, name, lastAccessTime, lastWriteTime);

        public override void CreateSymbolicLink(HostDirectory directory, string name, string target, bool isDirectory) => _backend.CreateSymbolicLink(directory, name, target, isDirectory);

        public override void CreateHardLink(HostDirectory directory, string name, HostDirectory existingDirectory, string existingName) => _backend.CreateHardLink(directory, name, existingDirectory, existingName);
    }

    [Fact]
    public void HostFileSystemBackend_OpenDirectoryKeepsItsDirectoryWhenAnotherProcessReplacesIt()
    {
        var backend = HostFileSystemBackend.Default;
        if (!backend.IsRelativeToOpenDirectories)
        {
            global::Xunit.Assert.Skip("The operations of this platform are not relative to open directories");
        }

        if (!CanCreateSymbolicLinks.Value)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        using var directory = TemporaryDirectory.Create();
        directory.CreateTextFile("secret.txt", "secret");
        var rootPath = directory.CreateDirectory("root");
        System.IO.Directory.CreateDirectory(Path.Join(rootPath, "a"));
        File.WriteAllText(Path.Join(rootPath, "a", "inside.txt"), "inside");
        using var root = backend.OpenRoot(rootPath);
        using var held = backend.OpenDirectory(root, "a");

        // Another process moves the directory, and puts a link to the parent of the root at its path, between the
        // resolution of a path and its operation: the operation stays in the directory that was opened
        System.IO.Directory.Move(Path.Join(rootPath, "a"), Path.Join(rootPath, "moved"));
        System.IO.Directory.CreateSymbolicLink(Path.Join(rootPath, "a"), directory.FullPath);

        Assert.Null(backend.GetStat(held, "secret.txt"));
        Assert.Equal(WasiFileType.RegularFile, backend.GetStat(held, "inside.txt")?.Type);
        Assert.DoesNotContain(backend.EnumerateDirectory(held, name: null), entry => entry.Name == "secret.txt");
        using (var stream = backend.OpenFile(held, "created.txt", FileMode.CreateNew, FileAccess.Write))
        {
            stream.Write("created"u8);
        }

        Assert.True(File.Exists(Path.Join(rootPath, "moved", "created.txt")));
        Assert.False(File.Exists(directory.GetFullPath("created.txt")));

        // The link itself is never opened as a directory, nor followed to open a file
        Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => backend.OpenDirectory(root, "a")).Errno);
        Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => backend.OpenFile(root, "a", FileMode.Open, FileAccess.Read)).Errno);
        Assert.Equal(WasiFileType.SymbolicLink, backend.GetStat(root, "a")?.Type);
    }

    [Theory]
    [InlineData(FileMode.Open, "hard-link")]
    [InlineData(FileMode.OpenOrCreate, "hard-link")]
    [InlineData(FileMode.Create, "hard-link")]
    [InlineData(FileMode.Truncate, "hard-link")]
    [InlineData(FileMode.Create, "symbolic-link")]
    [InlineData(FileMode.Truncate, "symbolic-link")]
    [InlineData(FileMode.OpenOrCreate, "missing-target")]
    [InlineData(FileMode.Create, "missing-target")]
    public void WindowsHostFileSystemBackend_ReparsePointReplacedBetweenTheOpeningsIsNotChanged(FileMode mode, string replacement)
    {
        if (!OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("The reparse points of the files are a feature of Windows");
        }

        if (replacement != "hard-link" && !CanCreateSymbolicLinks.Value)
        {
            global::Xunit.Assert.Skip("This machine does not allow creating symbolic links");
        }

        using var directory = TemporaryDirectory.Create();
        var secret = directory.CreateTextFile("secret.txt", "secret");
        var rootPath = directory.CreateDirectory("root");
        var file = Path.Join(rootPath, "file.txt");
        CreateReparsePointThatIsNotALink(file);

        // The file is a reparse point that is not a link (a deduplicated file, a file of OneDrive): the backend opens it
        // through its file system filter. Another process replaces it with a link to a file outside of the directory
        // between the check and the opening
        var backend = new WindowsHostFileSystemBackend
        {
            BetweenOpenings = name =>
            {
                File.Delete(file);
                switch (replacement)
                {
                    case "hard-link":
                        new WasiHostFileSystem(directory.FullPath).CreateHardLink("root/file.txt", "secret.txt");
                        break;
                    case "symbolic-link":
                        File.CreateSymbolicLink(file, secret);
                        break;
                    default:
                        File.CreateSymbolicLink(file, directory.GetFullPath("created.txt"));
                        break;
                }
            },
        };

        using var root = backend.OpenRoot(rootPath);
        if (mode == FileMode.Create && replacement == "missing-target")
        {
            // The link to a missing file is opened without following it: overwriting it replaces the link with an empty
            // file of the directory
            using var stream = backend.OpenFile(root, "file.txt", mode, FileAccess.Write);
            Assert.Equal(WasiFileType.RegularFile, backend.GetStat(root, "file.txt")?.Type);
        }
        else
        {
            Assert.Equal(WasiErrno.NotCapable, Assert.Throws<WasiException>(() => backend.OpenFile(root, "file.txt", mode, mode == FileMode.Open ? FileAccess.Read : FileAccess.Write)).Errno);
        }

        Assert.Equal("secret", File.ReadAllText(secret));
        Assert.False(File.Exists(directory.GetFullPath("created.txt")));
    }

    [Theory]
    [InlineData(FileMode.Open)]
    [InlineData(FileMode.OpenOrCreate)]
    [InlineData(FileMode.Create)]
    [InlineData(FileMode.Truncate)]
    [InlineData(FileMode.Append)]
    public void WindowsHostFileSystemBackend_OpensTheReparsePointsThatAreNotLinksThroughTheirFilter(FileMode mode)
    {
        if (!OperatingSystem.IsWindows())
        {
            global::Xunit.Assert.Skip("The reparse points of the files are a feature of Windows");
        }

        using var directory = TemporaryDirectory.Create();
        var rootPath = directory.CreateDirectory("root");
        var file = Path.Join(rootPath, "file.txt");
        CreateReparsePointThatIsNotALink(file);
        CreateReparsePointThatIsNotALink(Path.Join(rootPath, "other.txt"));

        // The file system filter of the reparse point is not installed: the test removes the reparse point between the
        // check and the opening, so that the second opening, which follows the reparse point, opens the same file
        var backend = new WindowsHostFileSystemBackend
        {
            BetweenOpenings = name =>
            {
                if (name != "file.txt")
                    return;

                using var process = Process.Start(new ProcessStartInfo("fsutil.exe", ["reparsepoint", "delete", file]) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true })!;
                process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
            },
        };

        using var root = backend.OpenRoot(rootPath);
        Assert.Equal(WasiErrno.Exists, Assert.Throws<WasiException>(() => backend.OpenFile(root, "other.txt", FileMode.CreateNew, FileAccess.Write)).Errno);
        using (var stream = backend.OpenFile(root, "file.txt", mode, mode == FileMode.Open ? FileAccess.Read : FileAccess.Write))
        {
            Assert.Equal(mode is FileMode.Create or FileMode.Truncate ? 0L : 7L, stream.Length);
            if (stream.CanWrite)
            {
                stream.Write("new"u8);
            }
        }

        Assert.Equal(mode switch { FileMode.Open => "content", FileMode.OpenOrCreate => "newtent", FileMode.Append => "contentnew", _ => "new" }, File.ReadAllText(file));
    }

    /// <summary>Creates a file with the reparse point of a deduplicated file (<c>IO_REPARSE_TAG_DEDUP</c>), which is not a name surrogate.</summary>
    [SupportedOSPlatform("windows")]
    private static void CreateReparsePointThatIsNotALink(string path)
    {
        File.WriteAllText(path, "content");
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite);

        // REPARSE_DATA_BUFFER: ReparseTag, ReparseDataLength, Reserved, then 8 bytes of data
        var buffer = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(buffer, 0x80000013);
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(4), 8);
        Assert.True(NativeMethods.DeviceIoControl(handle, 0x000900A4, buffer, buffer.Length, 0, 0, out _, 0), "FSCTL_SET_REPARSE_POINT failed: " + Marshal.GetLastPInvokeError());
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint));
    }

    [SupportedOSPlatform("windows")]
    private static partial class NativeMethods
    {
#if NET11_0_OR_GREATER
        [LibraryImport("kernel32.dll", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static safe partial bool DeviceIoControl(SafeFileHandle handle, uint controlCode, byte[] input, int inputSize, nint output, int outputSize, out int bytesReturned, nint overlapped);
#else
        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static safe extern bool DeviceIoControl(SafeFileHandle handle, uint controlCode, byte[] input, int inputSize, nint output, int outputSize, out int bytesReturned, nint overlapped);
#endif
    }

    [Fact]
    public void PollOneoff_ReportsTheFilesAndTheClocks()
    {
        using var harness = new WasiHarness(new WasiOptions());

        // A clock of 1 ms and the standard output: the output is ready, the clock did not expire
        WriteClockSubscription(harness.Memory, 0, userData: 1, timeout: 1_000_000);
        WriteFdSubscription(harness.Memory, 48, userData: 2, type: 2, fd: 1);
        WriteFdSubscription(harness.Memory, 96, userData: 3, type: 1, fd: 42);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 0, 1000, 3, 2000)));
        Assert.Equal(2u, harness.ReadUInt32(2000));
        Assert.Equal(2UL, harness.ReadUInt64(1000));
        Assert.Equal(WasiErrno.Success, (WasiErrno)BinaryPrimitives.ReadUInt16LittleEndian(harness.Memory.AsSpan(1008)));
        Assert.Equal(3UL, harness.ReadUInt64(1032));
        Assert.Equal(WasiErrno.BadFileDescriptor, (WasiErrno)BinaryPrimitives.ReadUInt16LittleEndian(harness.Memory.AsSpan(1040)));

        // Only a clock: the function waits for it
        WriteClockSubscription(harness.Memory, 0, userData: 7, timeout: 1_000_000);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 0, 1000, 1, 2000)));
        Assert.Equal(1u, harness.ReadUInt32(2000));
        Assert.Equal(7UL, harness.ReadUInt64(1000));
        Assert.Equal(0, harness.Memory[1010]);

        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 0, 1000, 0, 2000)));
        Assert.Equal(WasiErrno.Fault, WasiHarness.Call(() => harness.Wasi.PollOneoff(harness.Memory, 65000, 1000, 100, 2000)));

        // The number of subscriptions is limited, even when the memory has them
        var memory = new byte[(WasiImplementation.MaxSubscriptions + 1) * 48];
        Assert.Equal(WasiErrno.InvalidArgument, WasiHarness.Call(() => harness.Wasi.PollOneoff(memory, 0, 0, WasiImplementation.MaxSubscriptions + 1, 0)));
    }

    private static void WriteClockSubscription(byte[] memory, int address, ulong userData, ulong timeout)
    {
        memory.AsSpan(address, 48).Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(address), userData);
        memory[address + 8] = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(address + 16), 1);
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(address + 24), timeout);
    }

    private static void WriteFdSubscription(byte[] memory, int address, ulong userData, byte type, uint fd)
    {
        memory.AsSpan(address, 48).Clear();
        BinaryPrimitives.WriteUInt64LittleEndian(memory.AsSpan(address), userData);
        memory[address + 8] = type;
        BinaryPrimitives.WriteUInt32LittleEndian(memory.AsSpan(address + 16), fd);
    }

    [Fact]
    public void Sockets_AreNotSupported()
    {
        using var harness = new WasiHarness(new WasiOptions());
        Assert.Equal(WasiErrno.NotSocket, WasiHarness.Call(() => harness.Wasi.SockShutdown(1)));
        Assert.Equal(WasiErrno.BadFileDescriptor, WasiHarness.Call(() => harness.Wasi.SockShutdown(42)));
        Assert.Equal(WasiErrno.NotSocket, WasiHarness.Call(() => harness.Wasi.SockAccept(0)));
        Assert.Equal(WasiErrno.NotSocket, WasiHarness.Call(() => harness.Wasi.SockRecv(0)));
        Assert.Equal(WasiErrno.NotSocket, WasiHarness.Call(() => harness.Wasi.SockSend(0)));
        Assert.Equal(WasiErrno.NotImplemented, WasiHarness.Call(() => harness.Wasi.ProcRaise(9)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.SchedYield()));
        Assert.Equal(5, Assert.Throws<WasiExitException>(() => harness.Wasi.ProcExit(5)).ExitCode);
    }

    [Fact]
    public void InMemoryFileSystem_HostApi()
    {
        var files = new WasiInMemoryFileSystem { MaxFileSize = 8 };
        files.AddFile("dir/file.txt", "content"u8);
        files.AddDirectory("other/nested");
        files.AddSymbolicLink("link", "dir/file.txt");
        Assert.True(files.Exists("dir"));
        Assert.True(files.Exists("other\\nested"));
        Assert.True(files.Exists("link"));
        Assert.False(files.Exists("missing"));
        Assert.Equal("content"u8.ToArray(), files.ReadAllBytes("/dir/file.txt"));
        Assert.Throws<FileNotFoundException>(() => files.ReadAllBytes("dir"));
        Assert.Throws<ArgumentException>(() => files.AddFile("dir/file.txt/child", "x"u8));
        Assert.Throws<ArgumentException>(() => files.AddFile("../x", "x"u8));
        Assert.Throws<ArgumentException>(() => files.AddSymbolicLink("link", "x"));

        // The files cannot grow beyond the maximum size
        using var harness = new WasiHarness(files);
        var fd = harness.Open("dir/file.txt", fdFlags: WasiRights.FdFlagAppend);
        Assert.Equal(1u, harness.Write(fd, "1"));
        Assert.Equal(WasiErrno.FileTooLarge, harness.TryWrite(fd, "2", out _));
        Assert.Equal(WasiErrno.FileTooLarge, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 9)));
    }

    [Fact]
    public void InMemoryFileSystem_AppendsNearTheLimitDoNotCopyTheFileEachTime()
    {
        const int Size = 8 * 1024 * 1024;
        var files = new WasiInMemoryFileSystem { MaxSize = Size + (1024 * 1024) };
        using var stream = files.OpenFile("file.txt", FileMode.CreateNew, FileAccess.Write);
        stream.SetLength(Size);
        stream.Position = Size;
        var chunk = new byte[100];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
        {
            stream.Write(chunk);
        }

        // One copy per write would allocate 8 GB
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - allocated < 10L * Size);
        Assert.True(files.Size <= files.MaxSize);
        Assert.Equal(Size + 100_000, stream.Length);
    }

    [Fact]
    public void InMemoryFileSystem_LimitsTheMemoryOfTheModule()
    {
        Assert.Equal(256L * 1024 * 1024, new WasiInMemoryFileSystem().MaxSize);
        Assert.Equal(100_000, new WasiInMemoryFileSystem().MaxEntryCount);
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiInMemoryFileSystem { MaxSize = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new WasiInMemoryFileSystem { MaxEntryCount = -1 });

        // The files of the host count, but the host can add them beyond the limits
        var files = new WasiInMemoryFileSystem { MaxSize = 100, MaxEntryCount = 5 };
        files.AddFile("host.txt", new byte[30]);
        Assert.Equal(30, files.Size);
        Assert.Equal(1, files.EntryCount);

        // A file of the module cannot grow beyond the space left, even a sparse file: the bytes are in memory
        using var harness = new WasiHarness(files);
        var fd = harness.Create("a.txt", "0123456789");
        Assert.Equal(40, files.Size);
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 0x7FFF_FFC7)));
        Assert.Equal(WasiErrno.NoSpace, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 71)));
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdAllocate(fd, 0, 70)));
        Assert.Equal(100, files.Size);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdSeek(harness.Memory, fd, 0, 2, 0)));
        Assert.Equal(WasiErrno.NoSpace, harness.TryWrite(fd, "x", out _));

        // A file that shrinks releases its bytes
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdFilestatSetSize(fd, 0)));
        Assert.Equal(30, files.Size);

        // The bytes of a deleted file are released once it is closed
        var deleted = harness.Create("b.txt", "hello");
        Assert.Equal(35, files.Size);
        Assert.Equal(WasiErrno.Success, harness.PathCall("b.txt", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(35, files.Size);
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.FdClose(deleted)));
        Assert.Equal(30, files.Size);

        // The targets of the symbolic links count, and so do the entries, including the hard links
        Assert.Equal(WasiErrno.Success, Symlink(harness, "0123456789", "link"));
        Assert.Equal(40, files.Size);
        Assert.Equal(3, files.EntryCount);
        harness.CreateDirectory("d");
        var (oldAddress, oldLength) = harness.String("host.txt");
        var (newAddress, newLength) = harness.String("hard.txt");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => harness.Wasi.PathLink(harness.Memory, WasiHarness.Root, 0, oldAddress, oldLength, WasiHarness.Root, newAddress, newLength)));
        Assert.Equal(5, files.EntryCount);
        Assert.Equal(WasiErrno.NoSpace, harness.PathCall("e", (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NoSpace, harness.TryOpen("c.txt", out _, WasiRights.OpenCreate));
        Assert.Equal(WasiErrno.Success, harness.PathCall("link", (address, length) => harness.Wasi.PathUnlinkFile(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(30, files.Size);
        Assert.Equal(4, files.EntryCount);
        harness.CreateDirectory("e");

        // A name has 255 characters at most, as in a directory of the host
        Assert.Equal(WasiErrno.Success, harness.PathCall("e", (address, length) => harness.Wasi.PathRemoveDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.NameTooLong, harness.PathCall(new string('n', 256), (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(WasiErrno.Success, harness.PathCall(new string('é', 255), (address, length) => harness.Wasi.PathCreateDirectory(harness.Memory, WasiHarness.Root, address, length)));

        // A hard link to a symbolic link shares its node: the target counts once, and is released with the last name
        var links = new WasiInMemoryFileSystem();
        using var linksHarness = new WasiHarness(links);
        Assert.Equal(WasiErrno.Success, Symlink(linksHarness, "0123456789", "link"));
        var (linkAddress, linkLength) = linksHarness.String("link");
        var (secondAddress, secondLength) = linksHarness.String("second");
        Assert.Equal(WasiErrno.Success, WasiHarness.Call(() => linksHarness.Wasi.PathLink(linksHarness.Memory, WasiHarness.Root, 0, linkAddress, linkLength, WasiHarness.Root, secondAddress, secondLength)));
        Assert.Equal(10, links.Size);
        Assert.Equal(2, links.EntryCount);
        Assert.Equal(WasiErrno.Success, linksHarness.PathCall("link", (address, length) => linksHarness.Wasi.PathUnlinkFile(linksHarness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(10, links.Size);
        Assert.Equal(WasiErrno.Success, linksHarness.PathCall("second", (address, length) => linksHarness.Wasi.PathUnlinkFile(linksHarness.Memory, WasiHarness.Root, address, length)));
        Assert.Equal(0, links.Size);
        Assert.Equal(0, links.EntryCount);
    }
}
