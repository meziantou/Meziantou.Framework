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
}
