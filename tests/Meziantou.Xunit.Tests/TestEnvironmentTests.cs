using System.Globalization;

namespace Meziantou.Xunit.Tests;

public sealed class TestEnvironmentTests
{
    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("true", true)]
    [InlineData("1", true)]
    public void IsOnGitHubActions_ReadsTheEnvironmentVariable(string? value, bool expected)
    {
        var environment = new FakeHostEnvironment { GitHubActions = value };

        Assert.Equal(expected, environment.IsOnGitHubActions());
        Assert.Equal(expected, environment.IsOnContinuousIntegration(ContinuousIntegrationEnvironments.GitHubActions));
        Assert.False(environment.IsOnContinuousIntegration(ContinuousIntegrationEnvironments.None));
    }

    [Fact]
    public void IsOnGitHubActions_CurrentProcess()
    {
        var expected = Environment.GetEnvironmentVariable("GITHUB_ACTIONS") is { Length: > 0 };

        Assert.Equal(expected, TestEnvironment.IsOnGitHubActions());
        Assert.Equal(expected, TestEnvironment.IsOnContinuousIntegration(ContinuousIntegrationEnvironments.GitHubActions));
        Assert.False(TestEnvironment.IsOnContinuousIntegration(ContinuousIntegrationEnvironments.None));
    }

    [Fact]
    public void IsGlobalizationInvariant_CurrentProcess()
    {
        // The invariant culture is the only one in invariant globalization mode
        var expected = CultureInfo.GetCultures(CultureTypes.AllCultures).Length is 1;

        Assert.Equal(expected, TestEnvironment.IsGlobalizationInvariant());
    }

    [Fact]
    public void WindowsGroups_CurrentProcess()
    {
        var environment = HostEnvironment.Current;
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal(Environment.IsPrivilegedProcess, environment.IsInWindowsAdministratorsGroup);
        }
        else
        {
            Assert.False(environment.IsInWindowsAdministratorsGroup);
            Assert.False(environment.IsInWindowsUsersGroup);
        }
    }
}
