using System.Net;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Meziantou.Framework.MsQuic.Interop;

namespace Meziantou.Framework.MsQuic.Tests;

public sealed class MsQuicInteropTests
{
    // The sizes msquic.h gives on 64-bit platforms (sizeof, compiled against the header of MsQuic 2.6)
    [Fact]
    public void StructureSizes()
    {
        Assert.Equal(16, Unsafe.SizeOf<QuicBuffer>());
        Assert.Equal(16, Unsafe.SizeOf<QuicRegistrationConfig>());
        Assert.Equal(24, Unsafe.SizeOf<QuicCertificatePkcs12>());
        Assert.Equal(56, Unsafe.SizeOf<QuicCredentialConfig>());
        Assert.Equal(72, Unsafe.SizeOf<QuicNewConnectionInfo>());
        Assert.Equal(144, Unsafe.SizeOf<QuicSettings>());
        Assert.Equal(208, Unsafe.SizeOf<QuicStatisticsV2>());
        Assert.Equal(24, Unsafe.SizeOf<QuicListenerEvent>());
        Assert.Equal(32, Unsafe.SizeOf<QuicConnectionEvent>());
        Assert.Equal(40, Unsafe.SizeOf<QuicStreamEvent>());
        Assert.Equal(29 * IntPtr.Size, Unsafe.SizeOf<QuicApiTable>());
    }

    [Theory]
    [InlineData("127.0.0.1", 443)]
    [InlineData("192.168.1.20", 65535)]
    [InlineData("::1", 4433)]
    [InlineData("2001:db8::1", 1)]
    public void Address_RoundTrip(string address, int port)
    {
        var endPoint = new IPEndPoint(IPAddress.Parse(address), port);
        Span<byte> buffer = stackalloc byte[MsQuicAddress.Size];
        MsQuicAddress.Write(endPoint, buffer, dualMode: false);
        Assert.Equal(endPoint, MsQuicAddress.Read(buffer));

        // The port is in network order at offset 2 on every platform
        Assert.Equal((byte)(port >> 8), buffer[2]);
        Assert.Equal((byte)port, buffer[3]);
    }

    // LoadLibrary (Windows) and dlopen (macOS) look for a file name alone in the current directory
    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void LibraryCandidates_AreNotLoadedFromTheCurrentDirectory(bool isWindows, bool isMacOS)
    {
        var candidates = MsQuicApi.GetLibraryCandidates(isWindows, isMacOS, runtimeDirectory: "/runtime", applicationDirectory: "/app").ToList();
        Assert.NotEmpty(candidates);
        foreach (var (name, searchPath) in candidates)
        {
            var isFileName = Path.GetFileName(name) == name;
            Assert.True(!isFileName || (isWindows && searchPath is { } path && path.HasFlag(DllImportSearchPath.System32)), name);
        }
    }

    // The libmsquic package installs the library in a default path of the dynamic linker, which AssemblyDirectory alone
    // does not search
    [Fact]
    public void LibraryCandidates_LinuxSearchesTheDynamicLinkerPaths()
    {
        var candidates = MsQuicApi.GetLibraryCandidates(isWindows: false, isMacOS: false, runtimeDirectory: "/runtime", applicationDirectory: "/app").ToList();
        Assert.Contains(candidates, candidate => candidate.Name == "libmsquic.so.2");
        foreach (var (name, searchPath) in candidates)
        {
            Assert.True(searchPath is { } path && path.HasFlag(DllImportSearchPath.SafeDirectories), name);
        }

        // libc.so.6 is in a default path of the dynamic linker, as the libmsquic package installs libmsquic.so.2
        global::Xunit.Assert.SkipUnless(OperatingSystem.IsLinux() && NativeLibrary.TryLoad("libc.so.6", out _), "The test loads libc.so.6 from the default paths of the dynamic linker");
        foreach (var (_, searchPath) in candidates)
        {
            Assert.True(NativeLibrary.TryLoad("libc.so.6", typeof(MsQuicApi).Assembly, searchPath, out _), searchPath.ToString());
        }
    }

    [Fact]
    public void LibraryCandidates_MacOSLoadsTheHomebrewLibrary()
    {
        var candidates = MsQuicApi.GetLibraryCandidates(isWindows: false, isMacOS: true, runtimeDirectory: "/runtime", applicationDirectory: "/app").Select(candidate => candidate.Name.Replace('\\', '/')).ToList();
        Assert.Contains("/opt/homebrew/lib/libmsquic.2.dylib", candidates);
        Assert.Contains("/usr/local/lib/libmsquic.2.dylib", candidates);
    }

    [Fact]
    public void Address_DualModeListensOnAllFamilies()
    {
        Span<byte> buffer = stackalloc byte[MsQuicAddress.Size];
        MsQuicAddress.Write(new IPEndPoint(IPAddress.IPv6Any, 1234), buffer, dualMode: true);
        Assert.Null(MsQuicAddress.Read(buffer));
    }
}
