---
title: Combining conditions
description: Combine conditions in one attribute, on a class and its tests, or in an attribute of your own.
---

## Several conditions in one attribute

The conditions of one attribute are combined with a logical AND:

- `RunIf` runs the test only when **every** condition matches;
- `SkipIf` skips the test only when **every** condition matches.

<!-- ref:../../samples/Meziantou.Xunit.Samples/ConditionSamples.cs;region=RunIf_SeveralConditions;format=md-fenced-code-block;dedent=true -->
```csharp
public sealed class FormattingTests
{
    // Runs only when every condition matches: on Linux, with the culture data available
    [Fact]
    [RunIf(TestOperatingSystems.Linux, TestGlobalizationMode.NotInvariant)]
    public void Runs_on_linux_with_culture_data()
    {
    }

    // Skipped only when every condition matches: on GitHub Actions, in invariant globalization mode
    [Fact]
    [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions, GlobalizationMode = TestGlobalizationMode.Invariant)]
    public void Skipped_on_github_actions_in_invariant_mode()
    {
    }
}
```
<!-- endref -->

## Several attributes on one test

Each attribute decides on its own, and one attribute is enough to skip the test:

- with several `RunIf`, the test runs only when all of them match;
- with several `SkipIf`, the test is skipped when any of them matches. Use this to skip a test in two unrelated environments.

To run a test on several operating systems, combine the values in one condition with `|`. Two attributes, `[RunIf(TestOperatingSystems.Windows)]` and `[RunIf(TestOperatingSystems.Linux)]`, never match together: the test is always skipped.

## Attributes on the class and on its tests

Both attributes can be applied to a test class, where they apply to every test of the class. A test is affected by the attributes of its class and by its own:

- with `RunIf` on both, the test runs only when both match;
- with `SkipIf` on both, the test is skipped when either matches;
- with `RunIf` on one and `SkipIf` on the other, the test runs when the `RunIf` matches and the `SkipIf` does not.

<!-- ref:../../samples/Meziantou.Xunit.Samples/ConditionSamples.cs;region=RunIf_ClassAndMethod;format=md-fenced-code-block;dedent=true -->
```csharp
[RunIf(TestOperatingSystems.Windows | TestOperatingSystems.MacOS)]
public sealed class DesktopTests
{
    [Fact]
    public void Runs_on_windows_or_macos()
    {
    }

    // The attributes of the class and of the method both apply
    [Fact]
    [SkipIf(ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions)]
    public void Runs_on_windows_or_macos_except_on_github_actions()
    {
    }
}
```
<!-- endref -->

## Attributes on a base class

A test class inherits the attributes of its base classes. They apply to all its tests: the ones it declares, and the ones it inherits. An attribute on the derived class adds a condition to the ones of the base class, and does not replace them. They combine like the attributes of a class and of its tests.

<!-- ref:../../tests/Meziantou.Xunit.Tests/ConditionalTestAttributeTests.cs;region=RunIf_BaseClass;format=md-fenced-code-block;dedent=true -->
```csharp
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
```
<!-- endref -->

A derived class therefore cannot remove a condition of its base class. Put the condition on the classes or the tests that need it when some derived classes must run elsewhere.

A test method that overrides another one follows the same rule: the attributes of the two methods apply.

## Write your own attribute

`RunIf` and `SkipIf` derive from [ConditionalTestAttributeBase](cref:Meziantou.Xunit.ConditionalTestAttributeBase). Derive from it to give a name to a condition you use in many places: set the conditions in the constructor, and override [InvertCondition](cref:Meziantou.Xunit.ConditionalTestAttributeBase.InvertCondition). `false` runs the test when the conditions match, like `RunIf`; `true` skips it when they match, like `SkipIf`.

<!-- ref:../../samples/Meziantou.Xunit.Samples/ConditionSamples.cs;region=ConditionalTestAttributeBase_CustomAttribute;format=md-fenced-code-block;dedent=true -->
```csharp
// A condition you use in many places, under a name of your own
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RunOnLinuxCIAttribute : ConditionalTestAttributeBase
{
    public RunOnLinuxCIAttribute()
        : base(TestOperatingSystems.Linux)
    {
        ContinuousIntegration = ContinuousIntegrationEnvironments.GitHubActions;
    }

    // false: the test runs when the conditions match, like RunIf; true: it is skipped, like SkipIf
    protected override bool InvertCondition => false;
}

public sealed class DeploymentTests
{
    [Fact]
    [RunOnLinuxCI]
    public void Publishes_the_container_image()
    {
    }
}
```
<!-- endref -->

The base class has the constructors of `RunIf` and `SkipIf`, as protected constructors, and their four condition properties. It evaluates the conditions the same way, and reports the same skip reasons.

Set `AllowMultiple = true` on an attribute that applies to classes. Without it, .NET ignores the attribute of a base class when the derived class has the same attribute, so the condition of the base class is lost.
