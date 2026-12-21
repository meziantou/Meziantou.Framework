using System.Runtime.InteropServices;
using System.Text;

namespace Meziantou.Framework.MsQuic.Interop;

// Loads MsQuic and opens its API table (MsQuicOpenVersion) and the registration of the process. Both stay open for
// the lifetime of the process, as System.Net.Quic does.
internal sealed class MsQuicApi
{
    private const uint ApiVersion = 2;

    private static readonly Lazy<MsQuicApi?> LazyInstance = new(Create);
    private static string? s_notSupportedReason;

    internal MsQuicApi(QuicApiTable* table, nint registration, Version version, bool usesSchannel)
    {
        Table = table;
        Registration = registration;
        Version = version;
        UsesSchannel = usesSchannel;
    }

    public QuicApiTable* Table { get; }

    public nint Registration { get; }

    public Version Version { get; }

    public bool UsesSchannel { get; }

    public static MsQuicApi? Instance => LazyInstance.Value;

    public static string? NotSupportedReason
    {
        get
        {
            _ = LazyInstance.Value;
            return s_notSupportedReason;
        }
    }

    public static MsQuicApi Get()
    {
        var instance = Instance;
        if (instance is null)
            throw new PlatformNotSupportedException("MsQuic is not available: " + NotSupportedReason);

        return instance;
    }

    public static void ThrowIfFailure(int status, string operation)
    {
        if (MsQuicStatus.IsFailure(status))
        {
            throw new MsQuicException(MsQuicStatus.ToError(status), applicationErrorCode: null, transportErrorCode: null, $"{operation} failed with status 0x{status:X8}.") { NativeErrorCode = status };
        }
    }

    private static MsQuicApi? Create()
    {
        if (OperatingSystem.IsBrowser())
        {
            s_notSupportedReason = "MsQuic does not run in the browser.";
            return null;
        }

        if (!Environment.Is64BitProcess)
        {
            s_notSupportedReason = "MsQuic is only supported in 64-bit processes.";
            return null;
        }

        if (!TryLoadLibrary(out var library))
        {
            s_notSupportedReason = OperatingSystem.IsWindows()
                ? "msquic.dll was not found."
                : "libmsquic was not found. Install the libmsquic package (https://learn.microsoft.com/dotnet/fundamentals/networking/quic/quic-overview#platform-dependencies).";
            return null;
        }

        if (!NativeLibrary.TryGetExport(library, "MsQuicOpenVersion", out var openExport))
        {
            s_notSupportedReason = "The MsQuic library does not export MsQuicOpenVersion.";
            return null;
        }

        unsafe
        {
            var open = (delegate* unmanaged[Cdecl]<uint, QuicApiTable**, int>)openExport;
            QuicApiTable* table;
            var status = open(ApiVersion, &table);
            if (MsQuicStatus.IsFailure(status))
            {
                s_notSupportedReason = $"MsQuicOpenVersion({ApiVersion}) failed with status 0x{status:X8}.";
                return null;
            }

            var versionParts = stackalloc uint[4];
            var length = (uint)(sizeof(uint) * 4);
            var version = MsQuicStatus.IsFailure(table->GetParam(0, QuicParameters.GlobalLibraryVersion, &length, versionParts))
                ? new Version(0, 0)
                : new Version((int)versionParts[0], (int)versionParts[1], (int)versionParts[2]);

            int tlsProvider;
            length = sizeof(int);
            var usesSchannel = !MsQuicStatus.IsFailure(table->GetParam(0, QuicParameters.GlobalTlsProvider, &length, &tlsProvider)) && tlsProvider == QuicFlags.TlsProviderSchannel;

            var appName = "Meziantou.Framework.MsQuic\0"u8;
            nint registration;
            fixed (byte* appNamePointer = appName)
            {
                var registrationConfig = new QuicRegistrationConfig { AppName = appNamePointer, ExecutionProfile = 0 }; // QUIC_EXECUTION_PROFILE_LOW_LATENCY
                status = table->RegistrationOpen(&registrationConfig, &registration);
            }

            if (MsQuicStatus.IsFailure(status))
            {
                s_notSupportedReason = $"RegistrationOpen failed with status 0x{status:X8}.";
                return null;
            }

            return new MsQuicApi(table, registration, version, usesSchannel);
        }
    }

    private static bool TryLoadLibrary(out nint library)
    {
        foreach (var (name, searchPath) in GetLibraryCandidates(OperatingSystem.IsWindows(), OperatingSystem.IsMacOS(), RuntimeEnvironment.GetRuntimeDirectory(), AppContext.BaseDirectory))
        {
            var loaded = searchPath is { } path
                ? NativeLibrary.TryLoad(name, typeof(MsQuicApi).Assembly, path, out library)
                : NativeLibrary.TryLoad(name, out library);
            if (loaded)
                return true;
        }

        library = 0;
        return false;
    }

    // The paths MsQuic is loaded from, in order. A file name alone (no search path) is never loaded: LoadLibrary on Windows
    // and dlopen on macOS look for it in the current directory, where anyone who can write a file would choose the code
    // the process runs. The file names come with a search path that excludes it: the folder of the application, the
    // folder of the assembly, System32 on Windows, and the default paths of the dynamic linker on Linux (which does not
    // search the current directory).
    internal static IEnumerable<(string Name, DllImportSearchPath? SearchPath)> GetLibraryCandidates(bool isWindows, bool isMacOS, string runtimeDirectory, string applicationDirectory)
    {
        if (isWindows)
        {
            // .NET ships msquic.dll in the shared framework, next to System.Net.Quic.dll. A self-contained application
            // has it in its own folder.
            yield return (Path.Combine(runtimeDirectory, "msquic.dll"), null);
            yield return (Path.Combine(applicationDirectory, "msquic.dll"), null);
            yield return ("msquic.dll", DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.System32);
        }
        else if (isMacOS)
        {
            // An application can ship its own build; "brew install libmsquic" installs it in /opt/homebrew/lib (Apple
            // silicon) or /usr/local/lib (Intel)
            string[] directories = [applicationDirectory, "/opt/homebrew/lib", "/usr/local/lib"];
            foreach (var directory in directories)
            {
                yield return (Path.Combine(directory, "libmsquic.2.dylib"), null);
                yield return (Path.Combine(directory, "libmsquic.dylib"), null);
            }
        }
        else
        {
            // AssemblyDirectory alone searches only the folder of the assembly: SafeDirectories adds the default paths of
            // the dynamic linker, where the libmsquic package installs the library
            const DllImportSearchPath SearchPath = DllImportSearchPath.AssemblyDirectory | DllImportSearchPath.SafeDirectories;
            yield return ("libmsquic.so.2", SearchPath);
            yield return ("libmsquic.so", SearchPath);
        }
    }

    public static string GetAsciiString(byte* value, int length)
    {
        if (length == 0)
            return "";

        unsafe
        {
            return Encoding.ASCII.GetString(value, length);
        }
    }
}
