using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Meziantou.Framework.Diagnostics;

public static partial class MemoryDump
{
    private const int PR_SET_PTRACER = 0x59616d61;
    private const nint PR_SET_PTRACER_ANY = -1;
    private const nint PR_SET_PTRACER_NONE = 0;

    private const int LinuxAtFdCwd = -100;
    private const int LinuxAtSymlinkNoFollow = 0x100;
    private const uint StatxTypeAndUid = 0x1 | 0x8;

    private const int FileTypeMask = 0xF000;
    private const int NamedPipeType = 0x1000;
    private const int CharacterDeviceType = 0x2000;
    private const int BlockDeviceType = 0x6000;

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static void WriteUnix(string filePath, MemoryDumpType dumpType)
    {
        using var process = new Process { StartInfo = CreateDumpStartInfo(filePath, dumpType) };
        var output = new StringBuilder();
        AllowPtraceFromAnyProcess();
        try
        {
            StartCreateDump(process, output);
            process.WaitForExit();
        }
        finally
        {
            RevokePtraceFromAnyProcess();
        }

        EnsureSuccess(process, filePath, output);
    }

    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static async Task WriteUnixAsync(string filePath, MemoryDumpType dumpType, CancellationToken cancellationToken)
    {
        using var process = new Process { StartInfo = CreateDumpStartInfo(filePath, dumpType) };
        var output = new StringBuilder();
        AllowPtraceFromAnyProcess();
        try
        {
            StartCreateDump(process, output);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                KillCreateDump(process);
                throw;
            }
        }
        finally
        {
            RevokePtraceFromAnyProcess();
        }

        EnsureSuccess(process, filePath, output);
    }

    private static ProcessStartInfo CreateDumpStartInfo(string filePath, MemoryDumpType dumpType)
    {
        var startInfo = new ProcessStartInfo(GetCreateDumpPath())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };

        startInfo.ArgumentList.Add(dumpType switch
        {
            MemoryDumpType.Normal => "--normal",
            MemoryDumpType.WithHeap => "--withheap",
            MemoryDumpType.Triage => "--triage",
            MemoryDumpType.Full => "--full",
            _ => throw new ArgumentOutOfRangeException(nameof(dumpType), dumpType, message: null),
        });

        // createdump expands templates such as %p or %e in the file name, and %% is a literal %
        startInfo.ArgumentList.Add("--name");
        startInfo.ArgumentList.Add(filePath.Replace("%", "%%", StringComparison.Ordinal));
        startInfo.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        return startInfo;
    }

    private static string GetCreateDumpPath()
    {
        // Framework-dependent apps use the tool from the shared runtime. Self-contained and single-file apps have it next to the application.
        var runtimeDirectory = RuntimeEnvironment.GetRuntimeDirectory();
        if (!string.IsNullOrEmpty(runtimeDirectory))
        {
            var path = Path.Combine(runtimeDirectory, "createdump");
            if (File.Exists(path))
                return path;
        }

        var appPath = Path.Combine(AppContext.BaseDirectory, "createdump");
        if (File.Exists(appPath))
            return appPath;

        throw new FileNotFoundException("Cannot find the createdump tool in the .NET runtime directory or the application directory", "createdump");
    }

    private static void StartCreateDump(Process process, StringBuilder output)
    {
        process.OutputDataReceived += (_, e) => AppendLine(output, e.Data);
        process.ErrorDataReceived += (_, e) => AppendLine(output, e.Data);
        process.Start();
        process.StandardInput.Close();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        static void AppendLine(StringBuilder output, string? line)
        {
            if (line is null)
                return;

            lock (output)
            {
                output.AppendLine(line);
            }
        }
    }

    private static void EnsureSuccess(Process process, string filePath, StringBuilder output)
    {
        if (process.ExitCode is 0 && File.Exists(filePath))
            return;

        string message;
        lock (output)
        {
            message = output.ToString().Trim();
        }

        throw new InvalidOperationException($"createdump failed with exit code {process.ExitCode.ToString(CultureInfo.InvariantCulture)}: {message}");
    }

    private static void KillCreateDump(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        catch (InvalidOperationException)
        {
            // The process has already exited
        }
    }

    // createdump writes the dump from its start to its end, so it can write it to a pipe. Another user could create a pipe at the
    // path to read the dump: only the ones of the current user and of root are trusted. A symbolic link is not followed.
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    private static bool IsTrustedPipeOrDevice(string filePath)
    {
        var path = new byte[Encoding.UTF8.GetByteCount(filePath) + 1];
        Encoding.UTF8.GetBytes(filePath, path);

        // The largest structure is the one of statx (256 bytes)
        Span<byte> buffer = stackalloc byte[256];
        int mode;
        uint owner;
        try
        {
            int result;
            unsafe
            {
                fixed (byte* pathPointer = path)
                fixed (byte* bufferPointer = buffer)
                {
                    // The x64 C library of macOS keeps lstat for the 32-bit inodes: the 64-bit version is lstat$INODE64
                    result = OperatingSystem.IsLinux() ? UnixInterop.statx(LinuxAtFdCwd, pathPointer, LinuxAtSymlinkNoFollow, StatxTypeAndUid, bufferPointer)
                        : RuntimeInformation.ProcessArchitecture is Architecture.X64 ? UnixInterop.lstatInode64(pathPointer, bufferPointer)
                        : UnixInterop.lstat(pathPointer, bufferPointer);
                }
            }

            // The path does not exist, or its type is unknown
            if (result != 0)
                return false;
        }
        catch (EntryPointNotFoundException)
        {
            // The C library has no statx: glibc before 2.28
            return false;
        }

        if (OperatingSystem.IsLinux())
        {
            // statx has the same layout on every architecture: stx_mask at 0, stx_uid at 20 and stx_mode at 28
            if ((BitConverter.ToUInt32(buffer) & StatxTypeAndUid) != StatxTypeAndUid)
                return false;

            mode = BitConverter.ToUInt16(buffer[28..]);
            owner = BitConverter.ToUInt32(buffer[20..]);
        }
        else
        {
            // struct stat with 64-bit inodes: st_mode at 4 and st_uid at 16
            mode = BitConverter.ToUInt16(buffer[4..]);
            owner = BitConverter.ToUInt32(buffer[16..]);
        }

        return (mode & FileTypeMask) is NamedPipeType or CharacterDeviceType or BlockDeviceType && (owner is 0 || owner == unsafe(UnixInterop.geteuid()));
    }

    // Linux Yama (kernel.yama.ptrace_scope = 1) only lets a process trace its descendants.
    // createdump is a child of the current process, so the current process must explicitly allow it to attach.
    private static void AllowPtraceFromAnyProcess()
    {
        if (OperatingSystem.IsLinux())
        {
            // Fails with EINVAL when Yama is not enabled, in which case no permission is needed
            _ = unsafe(UnixInterop.prctl(PR_SET_PTRACER, PR_SET_PTRACER_ANY, 0, 0, 0));
        }
    }

    private static void RevokePtraceFromAnyProcess()
    {
        if (OperatingSystem.IsLinux())
        {
            _ = unsafe(UnixInterop.prctl(PR_SET_PTRACER, PR_SET_PTRACER_NONE, 0, 0, 0));
        }
    }

    private static partial class UnixInterop
    {
#if NET11_0_OR_GREATER
        [LibraryImport("libc", EntryPoint = "prctl", SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        internal static unsafe partial int prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

        [LibraryImport("libc", EntryPoint = "statx")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        internal static unsafe partial int statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [LibraryImport("libc", EntryPoint = "lstat")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        internal static unsafe partial int lstat(byte* path, byte* buffer);

        [LibraryImport("libc", EntryPoint = "lstat$INODE64")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        internal static unsafe partial int lstatInode64(byte* path, byte* buffer);

        [LibraryImport("libc", EntryPoint = "geteuid")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        internal static unsafe partial uint geteuid();
#else
        [DllImport("libc", EntryPoint = "prctl", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern int prctl(int option, nint arg2, nint arg3, nint arg4, nint arg5);

        [DllImport("libc", EntryPoint = "statx", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern int statx(int directory, byte* path, int flags, uint mask, byte* buffer);

        [DllImport("libc", EntryPoint = "lstat", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern int lstat(byte* path, byte* buffer);

        [DllImport("libc", EntryPoint = "lstat$INODE64", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern int lstatInode64(byte* path, byte* buffer);

        [DllImport("libc", EntryPoint = "geteuid", ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
        [SuppressMessage("Style", "IDE1006:Naming Styles", Justification = "Native method name")]
        [SuppressMessage("Interoperability", "SYSLIB1054:Use 'LibraryImportAttribute' instead of 'DllImportAttribute' to generate P/Invoke marshalling code at compile time", Justification = "The code generated by the LibraryImport generator of .NET 10 does not compile under the updated memory safety rules")]
        internal static unsafe extern uint geteuid();
#endif
    }
}
