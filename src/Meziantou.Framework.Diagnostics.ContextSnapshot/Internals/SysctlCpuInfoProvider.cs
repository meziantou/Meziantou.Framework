namespace Meziantou.Framework.Diagnostics.ContextSnapshot.Internals;

/// <summary>
/// CPU information from output of the `sysctl -a` command.
/// MacOSX only.
/// </summary>
internal static class SysctlCpuInfoProvider
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    internal static readonly Lazy<CpuInfo?> SysctlCpuInfo = new(Load);

    internal static CpuInfo? Load()
    {
        if (OperatingSystem.IsMacOS())
        {
            // The full path is required: Process.Start looks for a bare name in the application directory and in the current
            // directory before PATH, so it could run a file that is not the tool of the system
            var content = ProcessHelper.RunAndReadOutput("/usr/sbin/sysctl", "-a", Timeout);
            return SysctlCpuInfoParser.ParseOutput(content);
        }

        return null;
    }
}
