using System.Runtime.Versioning;
using System.Security.Principal;
using Meziantou.Framework;

namespace Meziantou.Xunit;

/// <summary>
/// Reads the operating system, the globalization mode, the environment variables and the Windows user of the current process.
/// The tests derive from this class to evaluate the conditions as if they were running in another environment.
/// </summary>
internal class HostEnvironment
{
    public static HostEnvironment Current { get; } = new();

    public virtual bool IsWindows => OperatingSystem.IsWindows();

    public virtual bool IsLinux => OperatingSystem.IsLinux();

    public virtual bool IsMacOS => OperatingSystem.IsMacOS();

    public virtual bool IsGlobalizationInvariant => GlobalizationHelper.IsGlobalizationInvariant();

    /// <summary>
    /// Gets a value indicating whether the current user is a member of the built-in <c>Users</c> group. Elevated administrators are members of this group too.
    /// </summary>
    public virtual bool IsInWindowsUsersGroup => OperatingSystem.IsWindows() && IsInRole(WindowsBuiltInRole.User);

    /// <summary>
    /// Gets a value indicating whether the process runs elevated as a member of the built-in <c>Administrators</c> group.
    /// </summary>
    public virtual bool IsInWindowsAdministratorsGroup => OperatingSystem.IsWindows() && IsInRole(WindowsBuiltInRole.Administrator);

    public virtual string? GetEnvironmentVariable(string name) => Environment.GetEnvironmentVariable(name);

    public bool IsOnGitHubActions() => !string.IsNullOrEmpty(GetEnvironmentVariable("GITHUB_ACTIONS"));

    public bool IsOnContinuousIntegration(ContinuousIntegrationEnvironments environment)
    {
        return environment.HasFlag(ContinuousIntegrationEnvironments.GitHubActions) && IsOnGitHubActions();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsInRole(WindowsBuiltInRole role)
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(role);
    }
}
