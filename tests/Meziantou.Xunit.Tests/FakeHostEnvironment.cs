namespace Meziantou.Xunit.Tests;

/// <summary>Describes an environment without reading anything from the current process.</summary>
internal sealed class FakeHostEnvironment(TestOperatingSystems operatingSystem = TestOperatingSystems.None) : HostEnvironment
{
    /// <summary>Gets the GitHub Actions variable. <see langword="null"/> when the variable is not defined.</summary>
    public string? GitHubActions { get; init; }

    public bool Invariant { get; init; }

    public bool UsersGroup { get; init; }

    public bool AdministratorsGroup { get; init; }

    public override bool IsWindows => operatingSystem is TestOperatingSystems.Windows;

    public override bool IsLinux => operatingSystem is TestOperatingSystems.Linux;

    public override bool IsMacOS => operatingSystem is TestOperatingSystems.MacOS;

    public override bool IsGlobalizationInvariant => Invariant;

    public override bool IsInWindowsUsersGroup => IsWindows && UsersGroup;

    public override bool IsInWindowsAdministratorsGroup => IsWindows && AdministratorsGroup;

    public override string? GetEnvironmentVariable(string name) => name is "GITHUB_ACTIONS" ? GitHubActions : null;
}
