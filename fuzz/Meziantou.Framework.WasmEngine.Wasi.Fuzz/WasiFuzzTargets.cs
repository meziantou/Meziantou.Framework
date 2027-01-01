using System.Buffers.Binary;
using System.Text;
using Meziantou.Framework.Fuzzing;
using Meziantou.Framework.WasmEngine.Wasi.Internal;

namespace Meziantou.Framework.WasmEngine.Wasi.Fuzz;

/// <summary>
/// The targets of WASI Preview 1 (and of WASI 0.2 and 0.3: <see cref="WasiComponentFuzzTargets"/>):
/// <list type="bullet">
/// <item>The resolution of the paths of the module, with the symbolic links of the input, gives a canonical path inside
/// the directory of the descriptor, or fails with an error code of WASI.</item>
/// <item>The functions called with the arguments of the input, on a memory and a file system of the input, return an
/// error code of WASI or end the program (<c>proc_exit</c>): they never throw another exception, never give the file
/// system a path that is not canonical, never change the files outside of the preopened directory, and report sizes
/// that fit the buffers of the module. An in-memory file system never holds more bytes or entries than its limits,
/// and holds none once the files are deleted and closed.</item>
/// </list>
/// </summary>
public static class WasiFuzzTargets
{
    private const int MemorySize = 64 * 1024;
    private const int MaxCalls = 256;
    private const int MaxOpenFiles = 32;
    private const int MaxOutputSize = 1000;
    private const int MaxTransferSize = 500;

    // The segments of the paths: the separators, the parents, the names of the files and links of the targets, and the names reserved by Windows
    /// <summary>The runtime of the stores whose interruption the sleeps check.</summary>
    internal static readonly WasmRuntime Runtime = new();

    private static readonly string[] PathTokens = ["/", "..", ".", "//", "../", "./", "\\", ":", "\0", "dir", "file.txt", "link", "loop", "escape", "parent", "secret.txt", "jail", "CON", "NUL", "COM1", "a.", "=", "\n", "é", "�"];

    // ------------------------------------------------------------------------------------------------------------
    // wasi-path
    // ------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The input is a byte of options (bit 0: follow the last link; bit 1: resolve from the directory <c>dir</c>) and
    /// lines: <c>name=target</c> adds a link, <c>name/</c> a directory, <c>name</c> a file, and the last line is the path.
    /// </summary>
    [FuzzTarget("wasi-path")]
    [FuzzSeedSource(nameof(GetPathSeeds))]
    [FuzzDictionary(nameof(PathTokens))]
    internal static void PathTarget(byte options, string text)
    {
        var lines = text.Split('\n');
        var fileSystem = CreateFileSystem();
        for (var i = 0; i < lines.Length - 1; i++)
        {
            AddEntry(fileSystem, lines[i]);
        }

        var directoryPath = (options & 2) != 0 ? "dir" : "";
        if (directoryPath.Length > 0 && fileSystem.GetStat(directoryPath) is not { Type: WasiFileType.Directory })
            return;

        var path = lines[^1];
        var followFinalLink = (options & 1) != 0;
        var (errno, resolved, stat) = Resolve(fileSystem, directoryPath, path, followFinalLink);
        FuzzAssert.True(Enum.IsDefined(errno), "The resolution failed with an unknown code: " + FuzzAssert.Format(errno));

        // The in-memory file system keeps its directories open, and the checked one gives them by their paths: the result is
        // the same, but the path is relative to the directory of the descriptor in the first case
        var (openErrno, openResolved, openStat) = Resolve(fileSystem.Inner, directoryPath.Length == 0 ? CheckedFileSystem.Jail : WasiPaths.Combine(CheckedFileSystem.Jail, directoryPath), path, followFinalLink);
        FuzzAssert.True(errno == openErrno, "The resolution gives " + FuzzAssert.Format(errno) + " with the paths, and " + FuzzAssert.Format(openErrno) + " with the open directories");
        if (errno != WasiErrno.Success)
            return;

        FuzzAssert.True(string.Equals(resolved, openResolved.Length == 0 ? directoryPath : WasiPaths.Combine(directoryPath, openResolved), StringComparison.Ordinal), "The path " + FuzzAssert.Format(resolved) + " is " + FuzzAssert.Format(openResolved) + " with the open directories");
        FuzzAssert.True(stat == openStat, "The two resolutions give different entries for " + FuzzAssert.Format(resolved));
        FuzzAssert.True(stat == fileSystem.GetStat(resolved), "The resolution gives another entry than the path " + FuzzAssert.Format(resolved));
        FuzzAssert.True(WasiPaths.IsCanonical(resolved), "The resolved path is not canonical: " + FuzzAssert.Format(resolved));
        FuzzAssert.True(WasiPaths.IsSameOrInside(resolved, directoryPath), "The resolved path " + FuzzAssert.Format(resolved) + " is outside of the directory " + FuzzAssert.Format(directoryPath));
        if (resolved.Length > 0)
        {
            FuzzAssert.True(fileSystem.GetStat(WasiPaths.GetParent(resolved)) is { Type: WasiFileType.Directory }, "The parent of the resolved path " + FuzzAssert.Format(resolved) + " is not a directory");
        }
    }

    private static (WasiErrno Errno, string Path, WasiFileStat? Stat) Resolve(WasiFileSystem fileSystem, string directoryPath, string path, bool followFinalLink)
    {
        var directory = new WasiDirectoryFd(fileSystem, directoryPath, preopenName: null, WasiRights.Directory, WasiRights.DirectoryInheriting);
        try
        {
            using var entry = WasiPathResolver.Resolve(directory, path, followFinalLink, store: null);
            return (WasiErrno.Success, entry.GetPath(), entry.Stat);
        }
        catch (WasiException ex)
        {
            FuzzAssert.True(ex.Errno != WasiErrno.Success, "The resolution failed with the code of the success");
            return (ex.Errno, "", null);
        }
        finally
        {
            directory.Close();
        }
    }

    private static CheckedFileSystem CreateFileSystem()
    {
        var fileSystem = new CheckedFileSystem();
        fileSystem.Add("dir", linkTarget: null, isDirectory: true);
        fileSystem.Add("dir/file.txt", linkTarget: null, isDirectory: false);
        fileSystem.Add("file.txt", linkTarget: null, isDirectory: false);
        return fileSystem;
    }

    private static void AddEntry(CheckedFileSystem fileSystem, string line)
    {
        var index = line.IndexOf('=', StringComparison.Ordinal);
        if (index > 0)
        {
            fileSystem.Add(line[..index], line[(index + 1)..], isDirectory: false);
        }
        else if (line.EndsWith('/', StringComparison.Ordinal))
        {
            fileSystem.Add(line.TrimEnd('/'), linkTarget: null, isDirectory: true);
        }
        else if (line.Length > 0)
        {
            fileSystem.Add(line, linkTarget: null, isDirectory: false);
        }
    }

    private static IEnumerable<(string Name, byte[] Data)> GetPathSeeds()
    {
        // The paths of the unit tests of the resolution
        (byte Options, string Text)[] seeds =
        [
            (1, "file.txt"),
            (1, "dir/../dir/./file.txt"),
            (1, "../secret.txt"),
            (1, "dir/../../secret.txt"),
            (1, "/secret.txt"),
            (3, "../file.txt"),
            (0, "file.txt/"),
            (1, "link=dir/file.txt\nlink"),
            (0, "link=dir/file.txt\nlink"),
            (1, "dirlink=dir\ndirlink/file.txt"),
            (0, "dirlink=dir\ndirlink/"),
            (1, "escape=../secret.txt\nescape"),
            (3, "escape=../../secret.txt\ndir/escape\nescape"),
            (1, "dir/parent=..\ndir/parent/dir/file.txt"),
            (1, "dir/parent=..\ndir/parent/../secret.txt"),
            (1, "absolute=/dir/file.txt\nabsolute"),
            (1, "loop1=loop2\nloop2=loop1\nloop1"),
            (1, "dangling=missing\ndangling"),
            (1, "new/\nnew/./"),
            (1, "self=.\nself/../secret.txt"),
            (3, "dir/self=.\nself/../file.txt"),
            (1, "missing/../file.txt"),
            (1, "file.txt/../file.txt"),
            (0, "dir/link=../file.txt\ndir/link"),
            (1, string.Concat(Enumerable.Repeat("d/", 70)) + "\n" + string.Concat(Enumerable.Repeat("d/", 70)) + string.Concat(Enumerable.Repeat("../", 69)) + "d"),
        ];

        foreach (var (options, text) in seeds)
        {
            yield return (text.Length > 100 ? "many-directories" : text.Replace('\n', '_').Replace('/', '-'), [options, .. FuzzText.Encode(text)]);
        }
    }

    // ------------------------------------------------------------------------------------------------------------
    // wasi-calls
    // ------------------------------------------------------------------------------------------------------------

    private enum Call : byte
    {
        ArgsGet,
        ArgsSizesGet,
        EnvironGet,
        EnvironSizesGet,
        ClockResGet,
        ClockTimeGet,
        FdAdvise,
        FdAllocate,
        FdClose,
        FdDatasync,
        FdFdstatGet,
        FdFdstatSetFlags,
        FdFdstatSetRights,
        FdFilestatGet,
        FdFilestatSetSize,
        FdFilestatSetTimes,
        FdPread,
        FdPrestatGet,
        FdPrestatDirName,
        FdPwrite,
        FdRead,
        FdReaddir,
        FdRenumber,
        FdSeek,
        FdSync,
        FdTell,
        FdWrite,
        PathCreateDirectory,
        PathFilestatGet,
        PathFilestatSetTimes,
        PathLink,
        PathOpen,
        PathReadlink,
        PathRemoveDirectory,
        PathRename,
        PathSymlink,
        PathUnlinkFile,
        PollOneoff,
        RandomGet,
        SchedYield,
        ProcExit,
        SockShutdown,
    }

    private const int CallCount = (int)Call.SockShutdown + 1;

    /// <summary>
    /// The input is the initial bytes of the memory (a 16-bit length and the bytes), then calls: the function (a byte),
    /// and its arguments. The descriptors are bytes (-1 to 18), the pointers 16-bit, the lengths 8-bit, the 64-bit values 64-bit.
    /// </summary>
    [FuzzTarget("wasi-calls")]
    [FuzzSeedSource(nameof(GetCallSeeds))]
    [FuzzDictionary(nameof(PathTokens))]
    internal static void CallsTarget(ReadOnlySpan<byte> data)
    {
        var reader = new CallReader(data);
        var memory = new byte[MemorySize];
        var length = Math.Min(reader.U16(), MemorySize);
        reader.Bytes(length).CopyTo(memory);

        var fileSystem = CreateFileSystem();
        var other = new WasiInMemoryFileSystem { MaxFileSize = 4096, MaxSize = 16 * 1024, MaxEntryCount = 32 };
        var time = new InstantTimeProvider();
        var interruptionChecks = 0;
        using var store = Runtime.CreateStore(new WasmStoreOptions { CheckInterrupt = () => interruptionChecks++ });
        using var output = new MemoryStream();
        using var input = new MemoryStream("input"u8.ToArray());
        using var wasi = new WasiImplementation(new WasiOptions
        {
            Arguments = ["program", "argument"],
            EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal) { ["KEY"] = "value" },
            StandardInput = input,
            StandardOutput = output,
            PreopenedDirectories = [new WasiPreopenedDirectory("/", fileSystem), new WasiPreopenedDirectory("/other", other)],
            TimeProvider = time,
            RandomSource = buffer => buffer.Fill(1),
            MaxOpenFiles = MaxOpenFiles,
            MaxOutputSize = MaxOutputSize,
            MaxTransferSize = MaxTransferSize,
        });
        wasi.CurrentStore = store;

        for (var i = 0; i < MaxCalls && !reader.End; i++)
        {
            var call = (Call)(reader.U8() % CallCount);
            WasiErrno errno;
            try
            {
                errno = Invoke(wasi, store, memory, call, ref reader);
            }
            catch (WasiExitException)
            {
                FuzzAssert.True(call == Call.ProcExit, "A function other than proc_exit ended the program: " + call.ToString());
                break;
            }
            catch (WasiException ex)
            {
                errno = ex.Errno;
            }

            FuzzAssert.True(Enum.IsDefined(errno), call.ToString() + " returned an unknown code: " + FuzzAssert.Format(errno));
            FuzzAssert.True(wasi.FileDescriptorCount <= MaxOpenFiles, "There are too many file descriptors");
            FuzzAssert.True(output.Length <= MaxOutputSize, call.ToString() + " wrote more bytes than the limit to the standard output");
            FuzzAssert.True(other.Size >= 0 && other.Size <= other.MaxSize, call.ToString() + " left the files holding " + other.Size.ToString(System.Globalization.CultureInfo.InvariantCulture) + " bytes");
            FuzzAssert.True(other.EntryCount >= 0 && other.EntryCount <= other.MaxEntryCount, call.ToString() + " left " + other.EntryCount.ToString(System.Globalization.CultureInfo.InvariantCulture) + " entries");
            FuzzAssert.True(interruptionChecks >= time.TimerCount, "A sleep did not check the interruption of the store");
        }

        fileSystem.CheckSecret();

        // Once the descriptors are closed and the entries deleted, the file system holds no bytes
        wasi.Dispose();
        DeleteAll(other, "");
        FuzzAssert.Equal(0L, other.Size, "The bytes held by an empty file system");
        FuzzAssert.Equal(0, other.EntryCount, "The entries of an empty file system");
    }

    private static void DeleteAll(WasiInMemoryFileSystem fileSystem, string path)
    {
        foreach (var entry in fileSystem.EnumerateDirectory(path).ToList())
        {
            var entryPath = path.Length == 0 ? entry.Name : path + "/" + entry.Name;
            if (entry.Type == WasiFileType.Directory)
            {
                DeleteAll(fileSystem, entryPath);
                fileSystem.DeleteDirectory(entryPath);
            }
            else
            {
                fileSystem.DeleteFile(entryPath);
            }
        }
    }

    private static WasiErrno CheckTransfer(byte[] memory, WasiErrno errno, uint result)
    {
        if (errno == WasiErrno.Success)
        {
            FuzzAssert.True(BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan((int)result)) <= MaxTransferSize, "A call transferred more bytes than the limit");
        }

        return errno;
    }

    private static WasiErrno Invoke(WasiImplementation wasi, WasmStore store, byte[] memory, Call call, ref CallReader reader)
    {
        uint result;
        switch (call)
        {
            case Call.ArgsGet:
                return wasi.ArgsGet(memory, reader.Pointer(), reader.Pointer());

            case Call.ArgsSizesGet:
                return wasi.ArgsSizesGet(memory, reader.Pointer(), reader.Pointer());

            case Call.EnvironGet:
                return wasi.EnvironGet(memory, reader.Pointer(), reader.Pointer());

            case Call.EnvironSizesGet:
                return wasi.EnvironSizesGet(memory, reader.Pointer(), reader.Pointer());

            case Call.ClockResGet:
                return wasi.ClockResGet(memory, reader.U8(), reader.Pointer());

            case Call.ClockTimeGet:
                return wasi.ClockTimeGet(memory, reader.U8(), reader.U64(), reader.Pointer());

            case Call.FdAdvise:
                return wasi.FdAdvise(reader.Fd(), reader.U64(), reader.U64(), reader.U8());

            case Call.FdAllocate:
                return wasi.FdAllocate(reader.Fd(), reader.U32(), reader.U32());

            case Call.FdClose:
                return wasi.FdClose(reader.Fd());

            case Call.FdDatasync:
                return wasi.FdDatasync(reader.Fd());

            case Call.FdFdstatGet:
                return wasi.FdFdstatGet(memory, reader.Fd(), reader.Pointer());

            case Call.FdFdstatSetFlags:
                return wasi.FdFdstatSetFlags(reader.Fd(), reader.U16());

            case Call.FdFdstatSetRights:
                return wasi.FdFdstatSetRights(reader.Fd(), reader.U64(), reader.U64());

            case Call.FdFilestatGet:
                return wasi.FdFilestatGet(memory, reader.Fd(), reader.Pointer());

            case Call.FdFilestatSetSize:
                return wasi.FdFilestatSetSize(reader.Fd(), reader.U32());

            case Call.FdFilestatSetTimes:
                return wasi.FdFilestatSetTimes(reader.Fd(), reader.U64(), reader.U64(), reader.U16());

            case Call.FdPread:
                return CheckTransfer(memory, wasi.FdPread(memory, reader.Fd(), reader.Pointer(), reader.Length(), reader.U32(), result = reader.Pointer()), result);

            case Call.FdPrestatGet:
                return wasi.FdPrestatGet(memory, reader.Fd(), reader.Pointer());

            case Call.FdPrestatDirName:
                return wasi.FdPrestatDirName(memory, reader.Fd(), reader.Pointer(), reader.Length());

            case Call.FdPwrite:
                return CheckTransfer(memory, wasi.FdPwrite(memory, reader.Fd(), reader.Pointer(), reader.Length(), reader.U32(), result = reader.Pointer()), result);

            case Call.FdRead:
                return CheckTransfer(memory, wasi.FdRead(memory, reader.Fd(), reader.Pointer(), reader.Length(), result = reader.Pointer()), result);

            case Call.FdReaddir:
            {
                var buffer = reader.Pointer();
                var bufferLength = (uint)reader.U16();
                var used = reader.Pointer();
                var errno = wasi.FdReaddir(memory, reader.Fd(), buffer, bufferLength, reader.U8(), used);
                if (errno == WasiErrno.Success)
                {
                    FuzzAssert.True(BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan((int)used)) <= bufferLength || OverlapsResult(buffer, bufferLength, used), "fd_readdir used more than the buffer");
                }

                return errno;
            }

            case Call.FdRenumber:
                return wasi.FdRenumber(reader.Fd(), reader.Fd());

            case Call.FdSeek:
            {
                var fd = reader.Fd();
                var position = reader.Pointer();
                var errno = wasi.FdSeek(memory, fd, (int)reader.U32(), reader.U8(), position);
                if (errno == WasiErrno.Success)
                {
                    var expected = BinaryPrimitives.ReadUInt64LittleEndian(memory.AsSpan((int)position));
                    FuzzAssert.Equal(WasiErrno.Success, wasi.FdTell(memory, fd, position), "fd_tell after fd_seek");
                    FuzzAssert.Equal(expected, BinaryPrimitives.ReadUInt64LittleEndian(memory.AsSpan((int)position)), "fd_tell after fd_seek");
                }

                return errno;
            }

            case Call.FdSync:
                return wasi.FdSync(reader.Fd());

            case Call.FdTell:
                return wasi.FdTell(memory, reader.Fd(), reader.Pointer());

            case Call.FdWrite:
                return CheckTransfer(memory, wasi.FdWrite(memory, reader.Fd(), reader.Pointer(), reader.Length(), result = reader.Pointer()), result);

            case Call.PathCreateDirectory:
                return wasi.PathCreateDirectory(memory, reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PathFilestatGet:
                return wasi.PathFilestatGet(memory, reader.Fd(), reader.U8(), reader.Pointer(), reader.Length(), reader.Pointer());

            case Call.PathFilestatSetTimes:
                return wasi.PathFilestatSetTimes(memory, reader.Fd(), reader.U8(), reader.Pointer(), reader.Length(), reader.U64(), reader.U64(), reader.U16());

            case Call.PathLink:
                return wasi.PathLink(memory, reader.Fd(), reader.U8(), reader.Pointer(), reader.Length(), reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PathOpen:
                return wasi.PathOpen(memory, reader.Fd(), reader.U8(), reader.Pointer(), reader.Length(), reader.U16(), reader.U64(), reader.U64(), reader.U16(), reader.Pointer());

            case Call.PathReadlink:
            {
                var fd = reader.Fd();
                var path = reader.Pointer();
                var pathLength = reader.Length();
                var buffer = reader.Pointer();
                var bufferLength = reader.Length();
                var used = reader.Pointer();
                var errno = wasi.PathReadlink(memory, fd, path, pathLength, buffer, bufferLength, used);
                if (errno == WasiErrno.Success)
                {
                    FuzzAssert.True(BinaryPrimitives.ReadUInt32LittleEndian(memory.AsSpan((int)used)) <= bufferLength || OverlapsResult(buffer, bufferLength, used), "path_readlink used more than the buffer");
                }

                return errno;
            }

            case Call.PathRemoveDirectory:
                return wasi.PathRemoveDirectory(memory, reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PathRename:
                return wasi.PathRename(memory, reader.Fd(), reader.Pointer(), reader.Length(), reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PathSymlink:
                return wasi.PathSymlink(memory, reader.Pointer(), reader.Length(), reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PathUnlinkFile:
                return wasi.PathUnlinkFile(memory, reader.Fd(), reader.Pointer(), reader.Length());

            case Call.PollOneoff:
                return wasi.PollOneoff(memory, reader.Pointer(), reader.Pointer(), (uint)(reader.U8() % 8), reader.Pointer(), store);

            case Call.RandomGet:
                return wasi.RandomGet(memory, reader.Pointer(), reader.Length());

            case Call.SchedYield:
                return wasi.SchedYield();

            case Call.ProcExit:
                wasi.ProcExit(reader.U8());
                return WasiErrno.Success;

            default:
                return wasi.SockShutdown(reader.Fd());
        }
    }

    // The buffer can contain the address of the result: the result is written after the buffer
    private static bool OverlapsResult(uint buffer, uint length, uint result) => result + 4 > buffer && result < buffer + length;

    private ref struct CallReader(ReadOnlySpan<byte> data)
    {
        private ReadOnlySpan<byte> _data = data;

        public readonly bool End => _data.IsEmpty;

        public ReadOnlySpan<byte> Bytes(int count)
        {
            var bytes = _data[..Math.Min(count, _data.Length)];
            _data = _data[bytes.Length..];
            return bytes;
        }

        public byte U8() => Bytes(1) is [var value] ? value : (byte)0;

        public ushort U16() => Bytes(2) is { Length: 2 } bytes ? BinaryPrimitives.ReadUInt16LittleEndian(bytes) : (ushort)0;

        public uint U32() => Bytes(4) is { Length: 4 } bytes ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : 0;

        public ulong U64() => Bytes(8) is { Length: 8 } bytes ? BinaryPrimitives.ReadUInt64LittleEndian(bytes) : 0;

        public int Fd() => (U8() % 20) - 1;

        public uint Pointer() => U16();

        public uint Length() => U8();
    }

    /// <summary>Writes the inputs of <see cref="CallsTarget"/>.</summary>
    private sealed class CallWriter
    {
        private readonly List<byte> _calls = [];
        private readonly byte[] _memory = new byte[2048];
        private int _next = 1024;

        public (ushort Address, byte Length) String(string value)
        {
            var bytes = Encoding.UTF8.GetBytes(value);
            var address = _next;
            bytes.CopyTo(_memory, address);
            _next += bytes.Length + 1;
            return ((ushort)address, (byte)bytes.Length);
        }

        /// <summary>Writes an iovec at <paramref name="address"/> for the buffer.</summary>
        public ushort Iovec(ushort address, ushort buffer, uint length)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(_memory.AsSpan(address), buffer);
            BinaryPrimitives.WriteUInt32LittleEndian(_memory.AsSpan(address + 4), length);
            return address;
        }

        /// <summary>Writes a subscription of <c>poll_oneoff</c> at <paramref name="address"/>: a relative timeout on a clock.</summary>
        public void Subscription(ushort address, ulong userData, uint clockId, ulong timeout)
        {
            BinaryPrimitives.WriteUInt64LittleEndian(_memory.AsSpan(address), userData);
            BinaryPrimitives.WriteUInt32LittleEndian(_memory.AsSpan(address + 16), clockId);
            BinaryPrimitives.WriteUInt64LittleEndian(_memory.AsSpan(address + 24), timeout);
        }

        public CallWriter Call(Call call, params object[] arguments)
        {
            _calls.Add((byte)call);
            foreach (var argument in arguments)
            {
                switch (argument)
                {
                    case Fd fd:
                        _calls.Add((byte)(fd.Value + 1));
                        break;

                    case byte value:
                        _calls.Add(value);
                        break;

                    case ushort value:
                        _calls.Add((byte)value);
                        _calls.Add((byte)(value >> 8));
                        break;

                    case uint value:
                        var u32 = new byte[4];
                        BinaryPrimitives.WriteUInt32LittleEndian(u32, value);
                        _calls.AddRange(u32);
                        break;

                    case ulong value:
                        var u64 = new byte[8];
                        BinaryPrimitives.WriteUInt64LittleEndian(u64, value);
                        _calls.AddRange(u64);
                        break;

                    default:
                        throw new ArgumentException("Unsupported argument " + argument, nameof(arguments));
                }
            }

            return this;
        }

        public byte[] ToArray() => [(byte)_memory.Length, (byte)(_memory.Length >> 8), .. _memory, .. _calls];
    }

    private readonly record struct Fd(int Value);

    private static IEnumerable<(string Name, byte[] Data)> GetCallSeeds()
    {
        const ulong AllRights = (1UL << 30) - 1;
        var root = new Fd(3);

        // Write a file, read it back, seek, tell, stat (as the tests of the files)
        var files = new CallWriter();
        var (name, nameLength) = files.String("dir/new.txt");
        var (text, textLength) = files.String("Hello, world");
        files.Iovec(16, text, textLength);
        files.Iovec(32, 512, 64);
        files
            .Call(Call.PathOpen, root, (byte)1, name, nameLength, (ushort)(WasiRights.OpenCreate | WasiRights.OpenTruncate), AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdWrite, new Fd(5), (ushort)16, (byte)1, (ushort)80)
            .Call(Call.FdSeek, new Fd(5), 0u, (byte)0, (ushort)88)
            .Call(Call.FdRead, new Fd(5), (ushort)32, (byte)1, (ushort)80)
            .Call(Call.FdTell, new Fd(5), (ushort)88)
            .Call(Call.FdFilestatGet, new Fd(5), (ushort)128)
            .Call(Call.FdPwrite, new Fd(5), (ushort)16, (byte)1, 3u, (ushort)80)
            .Call(Call.FdPread, new Fd(5), (ushort)32, (byte)1, 0u, (ushort)80)
            .Call(Call.FdFilestatSetSize, new Fd(5), 4u)
            .Call(Call.FdAllocate, new Fd(5), 0u, 100u)
            .Call(Call.FdClose, new Fd(5));
        yield return ("files", files.ToArray());

        // Directories: create, list, rename, remove
        var directories = new CallWriter();
        var (directory, directoryLength) = directories.String("new");
        var (renamed, renamedLength) = directories.String("renamed");
        var (dot, dotLength) = directories.String(".");
        directories
            .Call(Call.PathCreateDirectory, root, directory, directoryLength)
            .Call(Call.PathOpen, root, (byte)1, dot, dotLength, (ushort)WasiRights.OpenDirectory, WasiRights.Directory, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdReaddir, (ushort)256, (ushort)512, (ushort)68, new Fd(5), (byte)0)
            .Call(Call.PathRename, root, directory, directoryLength, root, renamed, renamedLength)
            .Call(Call.PathRemoveDirectory, root, renamed, renamedLength)
            .Call(Call.PathRemoveDirectory, root, dot, dotLength);
        yield return ("directories", directories.ToArray());

        // The limits of the in-memory file system of /other (16 KiB): files that fill it, a link that does not fit, a file
        // that stays in memory while it is open after its names are deleted, a file that shrinks, files left open
        var other = new Fd(4);
        var limits = new CallWriter();
        var (a, aLength) = limits.String("a.txt");
        var (b, bLength) = limits.String("b.txt");
        var (c, cLength) = limits.String("c.txt");
        var (d, dLength) = limits.String("d.txt");
        var (e, eLength) = limits.String("e.txt");
        var (renamedFile, renamedFileLength) = limits.String("renamed.txt");
        var (content, contentLength) = limits.String("Hello, world");
        limits.Iovec(16, content, contentLength);
        limits
            .Call(Call.PathOpen, other, (byte)1, a, aLength, (ushort)WasiRights.OpenCreate, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdAllocate, new Fd(5), 0u, 4096u)
            .Call(Call.PathOpen, other, (byte)1, b, bLength, (ushort)WasiRights.OpenCreate, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdAllocate, new Fd(6), 0u, 4096u)
            .Call(Call.PathOpen, other, (byte)1, c, cLength, (ushort)WasiRights.OpenCreate, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdAllocate, new Fd(7), 0u, 4096u)
            .Call(Call.PathOpen, other, (byte)1, d, dLength, (ushort)WasiRights.OpenCreate, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.FdAllocate, new Fd(8), 0u, 4096u)
            .Call(Call.FdAllocate, new Fd(8), 0u, 4097u)
            .Call(Call.PathSymlink, content, contentLength, other, e, eLength)
            .Call(Call.PathLink, other, (byte)0, a, aLength, other, e, eLength)
            .Call(Call.PathUnlinkFile, other, a, aLength)
            .Call(Call.PathUnlinkFile, other, e, eLength)
            .Call(Call.FdClose, new Fd(5))
            .Call(Call.PathSymlink, content, contentLength, other, e, eLength)
            .Call(Call.FdWrite, new Fd(6), (ushort)16, (byte)1, (ushort)80)
            .Call(Call.FdFilestatSetSize, new Fd(6), 0u)
            .Call(Call.PathRename, other, b, bLength, other, renamedFile, renamedFileLength)
            .Call(Call.PathRename, other, c, cLength, other, renamedFile, renamedFileLength);
        yield return ("memory-limits", limits.ToArray());

        // Links that escape the directory, a loop, and the links of the tests of the links
        var links = new CallWriter();
        var (escape, escapeLength) = links.String("../secret.txt");
        var (link, linkLength) = links.String("link");
        var (loop, loopLength) = links.String("loop");
        var (target, targetLength) = links.String("dir/file.txt");
        var (hardLink, hardLinkLength) = links.String("hard.txt");
        links
            .Call(Call.PathSymlink, escape, escapeLength, root, link, linkLength)
            .Call(Call.PathOpen, root, (byte)1, link, linkLength, (ushort)0, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.PathOpen, root, (byte)1, escape, escapeLength, (ushort)0, AllRights, AllRights, (ushort)0, (ushort)64)
            .Call(Call.PathReadlink, root, link, linkLength, (ushort)256, (byte)64, (ushort)80)
            .Call(Call.PathUnlinkFile, root, link, linkLength)
            .Call(Call.PathSymlink, loop, loopLength, root, loop, loopLength)
            .Call(Call.PathFilestatGet, root, (byte)1, loop, loopLength, (ushort)128)
            .Call(Call.PathSymlink, target, targetLength, root, link, linkLength)
            .Call(Call.PathFilestatGet, root, (byte)1, link, linkLength, (ushort)128)
            .Call(Call.PathLink, root, (byte)0, target, targetLength, root, hardLink, hardLinkLength)
            .Call(Call.PathRename, root, hardLink, hardLinkLength, root, escape, escapeLength);
        yield return ("links", links.ToArray());

        // A directory held open, removed or renamed, then replaced with a link to the parent of the root: the link is
        // created deeper, where its target is inside the root, then its directory is moved up (a link moved alone is
        // checked again)
        foreach (var rename in new[] { false, true })
        {
            var replaced = new CallWriter();
            var (outer, outerLength) = replaced.String("w");
            var (held, heldLength) = replaced.String("w/a");
            var (moved, movedLength) = replaced.String("moved");
            var (deep, deepLength) = replaced.String("deep");
            var (deepOuter, deepOuterLength) = replaced.String("deep/w");
            var (deepHeld, deepHeldLength) = replaced.String("deep/w/a");
            var (up, upLength) = replaced.String("../..");
            var (parentLink, parentLinkLength) = replaced.String("deep/link");
            var (movedLink, movedLinkLength) = replaced.String("link");
            var (secret, secretLength) = replaced.String("secret.txt");
            replaced
                .Call(Call.PathCreateDirectory, root, outer, outerLength)
                .Call(Call.PathCreateDirectory, root, held, heldLength)
                .Call(Call.PathOpen, root, (byte)1, held, heldLength, (ushort)WasiRights.OpenDirectory, WasiRights.Directory, AllRights, (ushort)0, (ushort)64);
            if (rename)
            {
                replaced.Call(Call.PathRename, root, held, heldLength, root, moved, movedLength);
            }
            else
            {
                replaced.Call(Call.PathRemoveDirectory, root, held, heldLength);
            }

            replaced
                .Call(Call.PathRemoveDirectory, root, outer, outerLength)
                .Call(Call.PathCreateDirectory, root, deep, deepLength)
                .Call(Call.PathCreateDirectory, root, deepOuter, deepOuterLength)
                .Call(Call.PathSymlink, up, upLength, root, deepHeld, deepHeldLength)
                .Call(Call.PathRename, root, deepOuter, deepOuterLength, root, outer, outerLength)
                .Call(Call.PathSymlink, up, upLength, root, parentLink, parentLinkLength)
                .Call(Call.PathRename, root, parentLink, parentLinkLength, root, movedLink, movedLinkLength)
                .Call(Call.PathOpen, new Fd(5), (byte)1, secret, secretLength, (ushort)0, AllRights, AllRights, (ushort)0, (ushort)64)
                .Call(Call.PathOpen, new Fd(5), (byte)1, secret, secretLength, (ushort)(WasiRights.OpenCreate | WasiRights.OpenTruncate), AllRights, AllRights, (ushort)0, (ushort)64)
                .Call(Call.FdReaddir, (ushort)256, (ushort)512, (ushort)68, new Fd(5), (byte)0)
                .Call(Call.FdFilestatGet, new Fd(5), (ushort)128);
            yield return (rename ? "replaced-directory-rename" : "replaced-directory-remove", replaced.ToArray());
        }

        // The standard streams, the arguments, the clocks, the random numbers, the rights, poll_oneoff and the exit
        var process = new CallWriter();
        var (message, messageLength) = process.String("output");
        process.Iovec(16, message, messageLength);
        process.Iovec(32, 512, 16);
        process
            .Call(Call.FdWrite, new Fd(1), (ushort)16, (byte)1, (ushort)80)
            .Call(Call.FdRead, new Fd(0), (ushort)32, (byte)1, (ushort)80)
            .Call(Call.FdWrite, new Fd(0), (ushort)16, (byte)1, (ushort)80)
            .Call(Call.ArgsSizesGet, (ushort)64, (ushort)68)
            .Call(Call.ArgsGet, (ushort)128, (ushort)256)
            .Call(Call.EnvironGet, (ushort)128, (ushort)256)
            .Call(Call.ClockTimeGet, (byte)1, 0UL, (ushort)64)
            .Call(Call.ClockResGet, (byte)0, (ushort)64)
            .Call(Call.RandomGet, (ushort)512, (byte)32)
            .Call(Call.FdPrestatGet, root, (ushort)64)
            .Call(Call.FdPrestatDirName, new Fd(4), (ushort)512, (byte)6)
            .Call(Call.FdFdstatGet, root, (ushort)64)
            .Call(Call.FdFdstatSetRights, root, WasiRights.Directory, 0UL)
            .Call(Call.PollOneoff, (ushort)640, (ushort)768, (byte)2, (ushort)80)
            .Call(Call.FdRenumber, new Fd(4), root)
            .Call(Call.SockShutdown, new Fd(1))
            .Call(Call.ProcExit, (byte)3);
        yield return ("process", process.ToArray());

        // poll_oneoff sleeps until the first of two clocks: the sleep checks the interruption of the store
        var sleep = new CallWriter();
        sleep.Subscription(640, userData: 1, clockId: 1, timeout: 1_000_000);
        sleep.Subscription(688, userData: 2, clockId: 0, timeout: 5_000_000);
        sleep.Call(Call.PollOneoff, (ushort)640, (ushort)768, (byte)2, (ushort)80);
        yield return ("sleep", sleep.ToArray());
    }
}
