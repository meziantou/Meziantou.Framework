using System.Reflection;
using Xunit.v3;

namespace Meziantou.Xunit.Tests;

public sealed class ConditionalTestAttributeTests
{
    private const string SkipIfPrefix = "Skip due to matching condition: ";

    [Theory]
    [InlineData(TestOperatingSystems.Windows, TestOperatingSystems.Windows, true)]
    [InlineData(TestOperatingSystems.Windows, TestOperatingSystems.Linux, false)]
    [InlineData(TestOperatingSystems.Windows, TestOperatingSystems.MacOS, false)]
    [InlineData(TestOperatingSystems.Linux, TestOperatingSystems.Windows, false)]
    [InlineData(TestOperatingSystems.Linux, TestOperatingSystems.Linux, true)]
    [InlineData(TestOperatingSystems.Linux, TestOperatingSystems.MacOS, false)]
    [InlineData(TestOperatingSystems.MacOS, TestOperatingSystems.Windows, false)]
    [InlineData(TestOperatingSystems.MacOS, TestOperatingSystems.Linux, false)]
    [InlineData(TestOperatingSystems.MacOS, TestOperatingSystems.MacOS, true)]
    [InlineData(TestOperatingSystems.Windows | TestOperatingSystems.Linux, TestOperatingSystems.Linux, true)]
    [InlineData(TestOperatingSystems.Windows | TestOperatingSystems.Linux, TestOperatingSystems.MacOS, false)]
    [InlineData(TestOperatingSystems.All, TestOperatingSystems.Windows, true)]
    [InlineData(TestOperatingSystems.All, TestOperatingSystems.Linux, true)]
    [InlineData(TestOperatingSystems.All, TestOperatingSystems.MacOS, true)]
    [InlineData(TestOperatingSystems.All, TestOperatingSystems.None, false)] // Another operating system
    public void OperatingSystemCondition(TestOperatingSystems condition, TestOperatingSystems current, bool isMatch)
    {
        var environment = new FakeHostEnvironment(current);

        AssertCondition(new RunIfAttribute(condition), new SkipIfAttribute(condition), environment, isMatch,
            runIfReason: "Run only on " + condition,
            skipIfReason: SkipIfPrefix + "OperatingSystem = " + condition);
    }

    [Theory]
    [InlineData(TestGlobalizationMode.Invariant, true, true, "Run only in invariant globalization mode")]
    [InlineData(TestGlobalizationMode.Invariant, false, false, "Run only in invariant globalization mode")]
    [InlineData(TestGlobalizationMode.NotInvariant, true, false, "Run only in non-invariant globalization mode")]
    [InlineData(TestGlobalizationMode.NotInvariant, false, true, "Run only in non-invariant globalization mode")]
    public void GlobalizationModeCondition(TestGlobalizationMode condition, bool isInvariant, bool isMatch, string runIfReason)
    {
        var environment = new FakeHostEnvironment { Invariant = isInvariant };

        AssertCondition(new RunIfAttribute(condition), new SkipIfAttribute(condition), environment, isMatch,
            runIfReason,
            skipIfReason: SkipIfPrefix + "GlobalizationMode = " + condition);
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("true", true)]
    public void ContinuousIntegrationCondition(string? variable, bool isMatch)
    {
        const ContinuousIntegrationEnvironments Condition = ContinuousIntegrationEnvironments.GitHubActions;
        var environment = new FakeHostEnvironment { GitHubActions = variable };

        AssertCondition(new RunIfAttribute { ContinuousIntegration = Condition }, new SkipIfAttribute { ContinuousIntegration = Condition }, environment, isMatch,
            runIfReason: "Run only on GitHubActions",
            skipIfReason: SkipIfPrefix + "ContinuousIntegration = GitHubActions");
    }

    [Theory]
    [InlineData(WindowsGroups.Administrator, true, true, true)]
    [InlineData(WindowsGroups.Administrator, true, false, false)]
    [InlineData(WindowsGroups.Administrator, false, false, false)]
    [InlineData(WindowsGroups.User, true, true, false)] // Elevated administrators are members of the Users group too
    [InlineData(WindowsGroups.User, true, false, true)]
    [InlineData(WindowsGroups.User, false, false, false)]
    public void WindowsGroupCondition(WindowsGroups condition, bool isUser, bool isAdministrator, bool isMatch)
    {
        var environment = new FakeHostEnvironment(TestOperatingSystems.Windows) { UsersGroup = isUser, AdministratorsGroup = isAdministrator };

        AssertCondition(new RunIfAttribute(condition), new SkipIfAttribute(condition), environment, isMatch,
            runIfReason: condition is WindowsGroups.User
                ? "Run only when the current user is a standard user that is not elevated as an administrator"
                : "Run only when the current user is elevated as an administrator",
            skipIfReason: SkipIfPrefix + "WindowsGroup = " + condition);
    }

    [Theory]
    [InlineData(WindowsGroups.User, TestOperatingSystems.Linux)]
    [InlineData(WindowsGroups.User, TestOperatingSystems.MacOS)]
    [InlineData(WindowsGroups.Administrator, TestOperatingSystems.Linux)]
    [InlineData(WindowsGroups.Administrator, TestOperatingSystems.MacOS)]
    public void WindowsGroupCondition_DoesNotMatchOnOtherOperatingSystems(WindowsGroups condition, TestOperatingSystems current)
    {
        AssertCondition(new RunIfAttribute(condition), new SkipIfAttribute(condition), new FakeHostEnvironment(current), isMatch: false,
            runIfReason: "Run only on Windows",
            skipIfReason: "");
    }

    [Theory]
    [InlineData(TestOperatingSystems.Linux, true, "true", true, "")]
    [InlineData(TestOperatingSystems.Windows, true, "true", false, "Run only on Linux")]
    [InlineData(TestOperatingSystems.Linux, false, "true", false, "Run only in invariant globalization mode")]
    [InlineData(TestOperatingSystems.Linux, true, null, false, "Run only on GitHubActions")]
    public void SeveralConditions_MatchOnlyWhenEveryConditionMatches(TestOperatingSystems current, bool isInvariant, string? gitHubActions, bool isMatch, string runIfReason)
    {
        var environment = new FakeHostEnvironment(current) { Invariant = isInvariant, GitHubActions = gitHubActions };

        AssertCondition(
            new RunIfAttribute(TestOperatingSystems.Linux, TestGlobalizationMode.Invariant) { ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions },
            new SkipIfAttribute(TestOperatingSystems.Linux, TestGlobalizationMode.Invariant) { ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions },
            environment,
            isMatch,
            runIfReason,
            skipIfReason: SkipIfPrefix + "OperatingSystem = Linux, GlobalizationMode = Invariant, ContinuousIntegration = GitHubActions");
    }

    [Theory]
    [InlineData(TestOperatingSystems.None)]
    [InlineData(TestOperatingSystems.Windows)]
    [InlineData(TestOperatingSystems.Linux)]
    [InlineData(TestOperatingSystems.MacOS)]
    public void NoCondition_HasNoEffect(TestOperatingSystems current)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = "true", Invariant = true, UsersGroup = true, AdministratorsGroup = true };

        Assert.Null(new RunIfAttribute().GetSkipReason(environment));
        Assert.Null(new SkipIfAttribute().GetSkipReason(environment));
    }

    [Fact]
    public void Before_NoCondition_DoesNotThrow()
    {
        InvokeBefore(new RunIfAttribute());
        InvokeBefore(new SkipIfAttribute());
    }

    [Theory]
    [InlineData(TestOperatingSystems.Windows)]
    [InlineData(TestOperatingSystems.Linux)]
    [InlineData(TestOperatingSystems.MacOS)]
    public void Before_ThrowsTheSkipExceptionInTheCurrentEnvironment(TestOperatingSystems operatingSystem)
    {
        var isMatch = operatingSystem switch
        {
            TestOperatingSystems.Windows => OperatingSystem.IsWindows(),
            TestOperatingSystems.Linux => OperatingSystem.IsLinux(),
            _ => OperatingSystem.IsMacOS(),
        };

        var (skipped, executed, reason) = isMatch
            ? ((ConditionalTestAttributeBase)new SkipIfAttribute(operatingSystem), (ConditionalTestAttributeBase)new RunIfAttribute(operatingSystem), SkipIfPrefix + "OperatingSystem = " + operatingSystem)
            : (new RunIfAttribute(operatingSystem), new SkipIfAttribute(operatingSystem), "Run only on " + operatingSystem);

        InvokeBefore(executed);
        var exception = Assert.Throws<InvalidOperationException>(() => InvokeBefore(skipped));
        Assert.Equal(DynamicSkipToken.Value + reason, exception.Message);
    }

    [Theory]
    [InlineData(TestOperatingSystems.Windows, null, true)]
    [InlineData(TestOperatingSystems.Windows, "true", false)]
    [InlineData(TestOperatingSystems.Linux, null, false)]
    [InlineData(TestOperatingSystems.Linux, "true", false)]
    public void ClassAndMethod_BothApply(TestOperatingSystems current, string? gitHubActions, bool runs)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(runs, GetSkipReasons(typeof(ClassAndMethodSample), nameof(ClassAndMethodSample.WithSkipIf), environment) is []);
        Assert.Equal(runs, GetSkipReasons(typeof(ClassAndMethodSample), nameof(ClassAndMethodSample.WithRunIf), environment) is []);
    }

    [Theory]
    [InlineData(TestOperatingSystems.Windows, "true", new string[0])]
    [InlineData(TestOperatingSystems.Windows, null, new[] { "Run only on GitHubActions" })]
    [InlineData(TestOperatingSystems.Linux, "true", new[] { "Run only on Windows" })]
    [InlineData(TestOperatingSystems.Linux, null, new[] { "Run only on GitHubActions", "Run only on Windows" })]
    public void RunIf_BaseAndDerivedClasses_BothApply(TestOperatingSystems current, string? gitHubActions, string[] reasons)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(reasons, GetSkipReasons(typeof(RegistryUploadTests), nameof(RegistryUploadTests.Uploads_the_values), environment));
        Assert.Equal(reasons, GetSkipReasons(typeof(RegistryUploadTests), nameof(RegistryUploadTests.Opens_the_registry), environment));
    }

    [Theory]
    [InlineData(TestOperatingSystems.Windows, null, new string[0])]
    [InlineData(TestOperatingSystems.Windows, "true", new[] { SkipIfPrefix + "ContinuousIntegration = GitHubActions" })]
    [InlineData(TestOperatingSystems.Linux, null, new[] { SkipIfPrefix + "OperatingSystem = Linux" })]
    public void SkipIf_BaseAndDerivedClasses_BothApply(TestOperatingSystems current, string? gitHubActions, string[] reasons)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(reasons, GetSkipReasons(typeof(SkipIfDerivedSample), nameof(SkipIfDerivedSample.Own), environment));
        Assert.Equal(reasons, GetSkipReasons(typeof(SkipIfDerivedSample), nameof(SkipIfDerivedSample.FromBase), environment));
    }

    [Theory]
    [InlineData(false, false, new string[0])]
    [InlineData(true, false, new[] { SkipIfPrefix + "GlobalizationMode = Invariant" })]
    [InlineData(false, true, new[] { SkipIfPrefix + "WindowsGroup = Administrator" })]
    public void SkipIf_OverriddenMethod_BothApply(bool isInvariant, bool isAdministrator, string[] reasons)
    {
        var environment = new FakeHostEnvironment(TestOperatingSystems.Windows) { Invariant = isInvariant, AdministratorsGroup = isAdministrator };

        Assert.Equal(reasons, GetSkipReasons(typeof(SkipIfDerivedSample), nameof(SkipIfDerivedSample.Overridden), environment));
    }

    [Fact]
    public void DerivedClassWithoutAttribute_InheritsTheAttributesOfItsBaseClass()
    {
        var environment = new FakeHostEnvironment(TestOperatingSystems.Linux);

        Assert.Equal([SkipIfPrefix + "OperatingSystem = Linux"], GetSkipReasons(typeof(SkipIfInheritedSample), nameof(SkipIfInheritedSample.FromBase), environment));
    }

    [Theory]
    [InlineData(TestOperatingSystems.Windows, null, true)]
    [InlineData(TestOperatingSystems.Windows, "true", false)]
    [InlineData(TestOperatingSystems.Linux, null, false)]
    [InlineData(TestOperatingSystems.MacOS, null, true)]
    public void SameAttributeSeveralTimes_AllApply(TestOperatingSystems current, string? gitHubActions, bool runs)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(runs, GetSkipReasons(typeof(RepeatedSample), nameof(RepeatedSample.SkippedInTwoEnvironments), environment) is []);
    }

    [Theory]
    [InlineData(TestOperatingSystems.Linux, "true", null)]
    [InlineData(TestOperatingSystems.Windows, "true", "Run only on Linux")]
    [InlineData(TestOperatingSystems.Linux, null, "Run only on GitHubActions")]
    public void CustomAttribute_RunsWhenTheConditionsMatch(TestOperatingSystems current, string? gitHubActions, string? reason)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(reason, new LinuxCIAttribute(skip: false).GetSkipReason(environment));
    }

    [Theory]
    [InlineData(TestOperatingSystems.Linux, "true", SkipIfPrefix + "OperatingSystem = Linux, ContinuousIntegration = GitHubActions")]
    [InlineData(TestOperatingSystems.Windows, "true", null)]
    [InlineData(TestOperatingSystems.Linux, null, null)]
    public void CustomAttribute_InvertCondition_SkipsWhenTheConditionsMatch(TestOperatingSystems current, string? gitHubActions, string? reason)
    {
        var environment = new FakeHostEnvironment(current) { GitHubActions = gitHubActions };

        Assert.Equal(reason, new LinuxCIAttribute(skip: true).GetSkipReason(environment));
    }

    private static void AssertCondition(RunIfAttribute runIf, SkipIfAttribute skipIf, HostEnvironment environment, bool isMatch, string runIfReason, string skipIfReason)
    {
        Assert.Equal(isMatch ? null : runIfReason, runIf.GetSkipReason(environment));
        Assert.Equal(isMatch ? skipIfReason : null, skipIf.GetSkipReason(environment));
    }

    /// <summary>Evaluates the attributes that xUnit finds for a test, and returns the reasons sorted by ordinal order.</summary>
    private static string[] GetSkipReasons(Type testClass, string methodName, HostEnvironment environment)
    {
        var method = testClass.GetMethod(methodName)!;
        var classAttributes = ExtensibilityPointFactory.GetClassBeforeAfterTestAttributes(testClass, []);
        var attributes = ExtensibilityPointFactory.GetMethodBeforeAfterTestAttributes(method, classAttributes);

        return attributes
            .OfType<ConditionalTestAttributeBase>()
            .Select(attribute => attribute.GetSkipReason(environment))
            .OfType<string>()
            .Order(StringComparer.Ordinal)
            .ToArray();
    }

    // The attributes use neither the method nor the test
    private static void InvokeBefore(ConditionalTestAttributeBase attribute)
        => attribute.Before((MethodInfo)MethodBase.GetCurrentMethod()!, test: null!);

#pragma warning disable CA1822 // Mark members as static: the samples have the shape of test methods
    [RunIf(TestOperatingSystems.Windows)]
    private sealed class ClassAndMethodSample
    {
        [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
        public void WithSkipIf()
        {
        }

        [RunIf(OperatingSystem = TestOperatingSystems.All)]
        [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
        public void WithRunIf()
        {
        }
    }

    [SkipIf(TestOperatingSystems.Linux)]
    private abstract class SkipIfBaseSample
    {
        public void FromBase()
        {
        }

        [SkipIf(TestGlobalizationMode.Invariant)]
        public virtual void Overridden()
        {
        }
    }

    [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    private sealed class SkipIfDerivedSample : SkipIfBaseSample
    {
        public void Own()
        {
        }

        [SkipIf(WindowsGroups.Administrator)]
        public override void Overridden()
        {
        }
    }

    private sealed class SkipIfInheritedSample : SkipIfBaseSample;

    private sealed class RepeatedSample
    {
        [SkipIf(TestOperatingSystems.Linux)]
        [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
        public void SkippedInTwoEnvironments()
        {
        }
    }
#pragma warning restore CA1822

    private sealed class LinuxCIAttribute : ConditionalTestAttributeBase
    {
        private readonly bool _skip;

        public LinuxCIAttribute(bool skip)
            : base(TestOperatingSystems.Linux)
        {
            _skip = skip;
            ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions;
        }

        protected override bool InvertCondition => _skip;
    }

    #region RunIf_BaseClass
    // The tests of the derived classes need Windows too
    [RunIf(TestOperatingSystems.Windows)]
    public abstract class RegistryTests
    {
        [Fact]
        public void Opens_the_registry()
        {
        }
    }

    // Both tests run only on Windows, on GitHub Actions
    [RunIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public sealed class RegistryUploadTests : RegistryTests
    {
        [Fact]
        public void Uploads_the_values()
        {
        }
    }
    #endregion
}
