using System.Net;
using System.Net.Sockets;

namespace TestUtilities;

internal static class QuicTestHelpers
{
    private const string OptInVariable = "MEZIANTOU_QUIC_SERVER_TESTS";

    // MsQuic binds its UDP sockets to the wildcard addresses even when the listener uses a loopback endpoint, so Windows
    // asks to approve each copy of the test executable (one per worktree, configuration and framework) in the firewall.
    // The tests run on CI; set the environment variable to run them on a Windows developer machine.
    public static void SkipIfServerTriggersFirewallPrompt()
    {
        var promptsFirewall = OperatingSystem.IsWindows()
            && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
            && Environment.GetEnvironmentVariable(OptInVariable) is not "1";
        global::Xunit.Assert.SkipWhen(promptsFirewall, "The QUIC server would trigger a Windows firewall prompt. Set " + OptInVariable + "=1 to run this test.");
    }

    // A QUIC listener that uses the port 0 can share its port with another process on Linux: MsQuic sets SO_REUSEPORT on
    // the sockets of the servers, and the system can give a port that has this option to several processes of the same user.
    // The clients then reach the server of the other process, such as the same tests on another framework. The socket used
    // here does not set the option, so the system gives it a port that no process uses.
    public static IPEndPoint GetUnusedLoopbackEndPoint()
    {
        // MsQuic binds its sockets to the wildcard addresses
        using var socket = new Socket(AddressFamily.InterNetworkV6, SocketType.Dgram, ProtocolType.Udp) { DualMode = true };
        socket.Bind(new IPEndPoint(IPAddress.IPv6Any, 0));
        return new IPEndPoint(IPAddress.Loopback, ((IPEndPoint)socket.LocalEndPoint!).Port);
    }
}
