using System.Runtime.Versioning;

namespace Meziantou.Framework.Diagnostics;

/// <summary>Creates memory dumps of the current process.</summary>
/// <remarks>
/// <para>On Windows, the dump is written from a snapshot of the process (<c>PssCaptureSnapshot</c>) using <c>MiniDumpWriteDump</c> from <c>dbghelp.dll</c>. On Linux and macOS, the dump is written by the <c>createdump</c> tool shipped with the .NET runtime.</para>
/// <para>A memory dump may contain sensitive data such as credentials, tokens, or connection strings. Store and share it accordingly.</para>
/// <para>On Linux and macOS, only the user that runs the process can read the file (mode <c>0600</c>). On Windows, the file inherits the permissions of its directory.</para>
/// <para>The dump is written to a temporary file (<c>MemoryDump-&lt;id&gt;.tmp</c>) of the same directory, then moved to its path. When the process ends before the dump is complete, the temporary file stays in the directory, and no other dump deletes it. On Linux and macOS, a dump to a named pipe or to a device that belongs to the current user or to root is written directly to it.</para>
/// </remarks>
/// <example>
/// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../samples/Meziantou.Framework.Diagnostics.MemoryDump.Samples/MemoryDumpExamples.cs" ref:region="MemoryDump_Write" ref:dedent="true">
/// MemoryDump.Write("app.dmp");
/// await MemoryDump.WriteAsync("app.dmp", MemoryDumpType.WithHeap);
/// </code>
/// </example>
public static partial class MemoryDump
{
    // Dumps are serialized: concurrent dumps of the same process are useless, and on Linux the ptracer
    // permission is granted then revoked around each createdump invocation
    private static readonly SemaphoreSlim Lock = new(initialCount: 1, maxCount: 1);

    /// <summary>Writes a memory dump of the current process to the specified file.</summary>
    /// <param name="filePath">The path of the dump file. The file is replaced if it already exists, once the new dump is complete.</param>
    /// <param name="dumpType">The content of the dump.</param>
    /// <exception cref="PlatformNotSupportedException">The current operating system is not Windows, Linux, or macOS.</exception>
    /// <exception cref="InvalidOperationException">On Linux and macOS, <c>createdump</c> failed, for instance because it cannot create the file. The message contains its output.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">On Windows, the dump failed.</exception>
    /// <exception cref="IOException">The dump cannot replace what exists at the path, for instance a mounted file, or the file cannot be created on Windows. On Linux and macOS, a missing <c>createdump</c> throws a <see cref="FileNotFoundException"/>.</exception>
    /// <exception cref="UnauthorizedAccessException">The process is not allowed to replace what exists at the path, or the path is a directory. On Windows, also when it is not allowed to create the file.</exception>
    [SupportedOSPlatform("windows8.1")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public static void Write(string filePath, MemoryDumpType dumpType = MemoryDumpType.Full)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        ValidateDumpType(dumpType);
        filePath = Path.GetFullPath(filePath);
        string? temporaryFilePath = null;

        Lock.Wait();
        try
        {
            temporaryFilePath = GetTemporaryFilePath(filePath);
            if (OperatingSystem.IsWindowsVersionAtLeast(8, 1))
            {
                WriteWindows(temporaryFilePath ?? filePath, dumpType);
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                WriteUnix(temporaryFilePath ?? filePath, dumpType);
            }
            else
            {
                throw new PlatformNotSupportedException("Memory dumps are only supported on Windows, Linux, and macOS");
            }

            if (temporaryFilePath is not null)
            {
                File.Move(temporaryFilePath, filePath, overwrite: true);
            }
        }
        catch
        {
            if (temporaryFilePath is not null)
            {
                TryDeleteFile(temporaryFilePath);
            }

            throw;
        }
        finally
        {
            Lock.Release();
        }
    }

    /// <summary>Writes a memory dump of the current process to the specified file.</summary>
    /// <param name="filePath">The path of the dump file. The file is replaced if it already exists, once the new dump is complete.</param>
    /// <param name="dumpType">The content of the dump.</param>
    /// <param name="cancellationToken">A token to cancel the operation.</param>
    /// <exception cref="PlatformNotSupportedException">The current operating system is not Windows, Linux, or macOS.</exception>
    /// <exception cref="InvalidOperationException">On Linux and macOS, <c>createdump</c> failed, for instance because it cannot create the file. The message contains its output.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">On Windows, the dump failed.</exception>
    /// <exception cref="IOException">The dump cannot replace what exists at the path, for instance a mounted file, or the file cannot be created on Windows. On Linux and macOS, a missing <c>createdump</c> throws a <see cref="FileNotFoundException"/>.</exception>
    /// <exception cref="UnauthorizedAccessException">The process is not allowed to replace what exists at the path, or the path is a directory. On Windows, also when it is not allowed to create the file.</exception>
    [SupportedOSPlatform("windows8.1")]
    [SupportedOSPlatform("linux")]
    [SupportedOSPlatform("macos")]
    public static async Task WriteAsync(string filePath, MemoryDumpType dumpType = MemoryDumpType.Full, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(filePath);
        ValidateDumpType(dumpType);
        filePath = Path.GetFullPath(filePath);
        string? temporaryFilePath = null;

        await Lock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            temporaryFilePath = GetTemporaryFilePath(filePath);
            if (OperatingSystem.IsWindowsVersionAtLeast(8, 1))
            {
                // MiniDumpWriteDump has no asynchronous version
                WriteWindows(temporaryFilePath ?? filePath, dumpType);
            }
            else if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                await WriteUnixAsync(temporaryFilePath ?? filePath, dumpType, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                throw new PlatformNotSupportedException("Memory dumps are only supported on Windows, Linux, and macOS");
            }

            if (temporaryFilePath is not null)
            {
                File.Move(temporaryFilePath, filePath, overwrite: true);
            }
        }
        catch
        {
            if (temporaryFilePath is not null)
            {
                TryDeleteFile(temporaryFilePath);
            }

            throw;
        }
        finally
        {
            Lock.Release();
        }
    }

    private static void ValidateDumpType(MemoryDumpType dumpType)
    {
        if (dumpType is not (MemoryDumpType.Normal or MemoryDumpType.WithHeap or MemoryDumpType.Triage or MemoryDumpType.Full))
            throw new ArgumentOutOfRangeException(nameof(dumpType), dumpType, message: null);
    }

    // The dump is written to a new file of the same directory, then moved to its path. So a dump that fails does not lose the
    // previous one, and the dump never gets the permissions of a file that exists, or goes to the target of a symbolic link.
    // A named pipe or a device has no temporary file: the dump goes to the program that reads the pipe, or to the device.
    private static string? GetTemporaryFilePath(string filePath)
    {
        if ((OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && IsTrustedPipeOrDevice(filePath))
            return null;

        return Path.Combine(Path.GetDirectoryName(filePath) ?? filePath, $"MemoryDump-{Guid.NewGuid():N}.tmp");
    }

    private static void TryDeleteFile(string filePath)
    {
        try
        {
            File.Delete(filePath);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
