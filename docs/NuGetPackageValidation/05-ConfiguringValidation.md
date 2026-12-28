---
title: Configuring the validation
description: Choose the rules, ignore some error codes, change the symbol servers and configure the HTTP requests.
---

[NuGetPackageValidator.ValidateAsync](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidator.ValidateAsync) has three overloads: the default rules, a list of rules, or a [NuGetPackageValidationOptions](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions) for everything else.

## Choose the rules

Pass the rules to apply. The other rules do not run:

<!-- ref:../../tests/Meziantou.Framework.NuGetPackageValidation.Tests/NuGetPackageValidatorTests.cs;region=NuGetPackageValidator_CustomRules;format=md-fenced-code-block;dedent=true -->
```csharp
var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Release_Author.1.0.0.nupkg";

// Validate with specific rules only
var result = await NuGetPackageValidator.ValidateAsync(
    packagePath,
    [
        NuGetPackageValidationRules.AuthorMustBeSet,
        NuGetPackageValidationRules.LicenseMustBeSet,
        NuGetPackageValidationRules.IconMustBeSet,
    ]);

Assert.False(result.IsValid);
Assert.Equal([21, 32], result.Errors.Select(error => error.ErrorCode).Order()); // LicenseNotSet, IconNotSet
```
<!-- endref -->

To add a rule to the default ones, such as [PackageIdAvailableOnNuGetOrg](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationRules.PackageIdAvailableOnNuGetOrg) before the first release of a package, add [NuGetPackageValidationRules.Default](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationRules.Default) and the rule to [NuGetPackageValidationOptions.Rules](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.Rules). A new [NuGetPackageValidationOptions](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions) has no rules: [NuGetPackageValidationOptions.Default](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.Default) returns new options that have the default rules. [Rules](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.Rules) is a set, so adding a rule twice runs it once.

## Ignore some errors

A rule can report several errors. To keep a rule but ignore one of its errors, add the [error code](04-ErrorCodes.md) to [ExcludedRuleIds](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.ExcludedRuleIds):

<!-- ref:../../tests/Meziantou.Framework.NuGetPackageValidation.Tests/NuGetPackageValidatorTests.cs;region=NuGetPackageValidation_ExcludeErrorCodes;format=md-fenced-code-block;dedent=true -->
```csharp
var packagePath = FullPath.FromPath(AppContext.BaseDirectory) / "Packages" / "Release_Author.1.0.0.nupkg";

var options = new NuGetPackageValidationOptions();
options.Rules.Add(NuGetPackageValidationRules.LicenseMustBeSet);
options.Rules.Add(NuGetPackageValidationRules.IconMustBeSet);

// The rule still runs, but it does not report this error
options.ExcludedRuleIds.Add(32); // IconNotSet

var result = await NuGetPackageValidator.ValidateAsync(packagePath, options);
Assert.Equal(21, Assert.Single(result.Errors).ErrorCode); // LicenseNotSet
```
<!-- endref -->

- An excluded code is never reported, including codes `1` and `2` for a missing or unreadable package.
- The rule still runs. To skip its work, remove the rule instead. The exception is the [Symbols](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationRules.Symbols) rule: excluding `119` (UrlIsNotAccessible) or `120` (FileHashIsNotValid) skips the download of the source files.

## Download fewer source files

The [Symbols](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationRules.Symbols) rule downloads every source file of each assembly, which takes many requests for a large package. The files of an assembly usually come from the same commit of the same repository, so when one is accessible, the others usually are too. Set [MaxSourceFilesPerAssembly](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.MaxSourceFilesPerAssembly) to limit the downloads to the first files of each assembly that Source Link maps to a valid URL: `1` checks a single file, `0` downloads nothing, and `null`, the default value, downloads all the files.

With a limit, the rule can miss a problem that affects only some files, such as a generated file that is not committed. The checks that do not need the network, such as the deterministic paths, still apply to every file.

## Limit the size of the files

The rules read the assemblies and the symbol files in memory. [MaxFileSize](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.MaxFileSize) is the maximum size, in bytes, of each file they read. The default value is 256 MB (268,435,456 bytes); for comparison, nuget.org only accepts packages of 250 MB or less. The limit applies to:

- an assembly or a symbol file of the package, once it is decompressed. The error is `2` (InvalidPackage), and the rule that reads the file stops.
- the answer of a symbol server. The next server is used.
- a source file. The error is `119` (UrlIsNotAccessible).

The native libraries of a package can be larger than the limit: the rules only read their headers. Set a lower limit when you validate the packages of other people.

## Symbol servers

When the symbols of an assembly are neither in the package nor in the `.snupkg` file next to it, the [Symbols](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationRules.Symbols) rule asks the symbol servers of [SymbolServers](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.SymbolServers), in order. The default servers are the Microsoft and the nuget.org symbol servers. Clear the list to only accept the symbols that the packages contain, or add the server where you publish your symbols:

<!-- ref:../../samples/Meziantou.Framework.NuGetPackageValidation.Samples/ReadmeExamples.cs;region=NuGetPackageValidator_CustomOptions;format=md-fenced-code-block;dedent=true -->
```csharp
var options = new NuGetPackageValidationOptions();

// Add default rules
foreach (var rule in NuGetPackageValidationRules.Default)
{
    options.Rules.Add(rule);
}

// Exclude specific error codes
options.ExcludedRuleIds.Add(32); // IconNotSet

// Configure symbol servers
options.SymbolServers.Clear();
options.SymbolServers.Add("https://msdl.microsoft.com/download/symbols/");
options.SymbolServers.Add("https://symbols.nuget.org/download/symbols/");

// Configure HTTP requests (e.g., add authentication)
options.ConfigureRequest = request =>
{
    request.Headers.Add("X-Custom-Header", "value");
};

var result = await NuGetPackageValidator.ValidateAsync(FullPath.FromPath("MyPackage.1.0.0.nupkg"), options);
```
<!-- endref -->

A trailing `/` is added to a server URL that has none, and empty entries are ignored.

## Configure the HTTP requests

[ConfigureRequest](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidationOptions.ConfigureRequest) is called for every HTTP request that the rules send: the project and repository URLs, the source files of the symbols, the symbol servers, and nuget.org. Use it to authenticate the requests, as in the example above. The callback receives every request, so check `RequestUri` before adding a credential, so that a token is only sent to the host it is for, over `https`: the URLs of the source files come from the package.

During the validation of a package, the callback is never called by two threads at the same time. When you validate several packages in parallel with the same options, it can be.

The command-line tool authenticates the requests with `--github-token`: it adds the token to the requests to `raw.githubusercontent.com` only, over `https`. See [Command-line tool](07-CommandLineTool.md#authenticate-the-requests).

## Cancel a validation

Each [ValidateAsync](cref:Meziantou.Framework.NuGetPackageValidation.NuGetPackageValidator.ValidateAsync) overload takes a `CancellationToken`, which the rules pass to their HTTP requests. Use it to stop a validation that waits on a slow server: a canceled validation throws an `OperationCanceledException` rather than reporting errors.
