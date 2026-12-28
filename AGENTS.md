**Any code you commit SHOULD compile, and new and existing tests related to the change SHOULD pass.**

You MUST make your best effort to ensure your changes satisfy those criteria before committing. If for any reason you were unable to build or test the changes, you MUST report that. You MUST NOT claim success unless all builds and tests pass as described above.

Do not complete without checking the relevant code builds and relevant tests still pass after the last edits you make. Do not simply assume that your changes fix test failures you see, actually build and run those tests again to confirm.
When building and running tests, use `/p:TreatWarningsAsErrors=true`.
Also, do not assume that tests pass just because you did not see any failures in your last test run; verify that all relevant tests were actually run.
When running tests, you can ignore the warning about "Blame" data collector errors.

A Debug build and `dotnet test` do not report all the diagnostics that CI reports. The code-style rules (`IDExxxx`, such as the naming rules of `IDE1006`) run only in Release or on CI (`EnforceCodeStyleInBuild`), and `dotnet test` turns off all the analyzers (`RunAnalyzers=false`). Before committing, build every project you changed or added in Release, as CI does: the libraries, and also their test, fuzz, sample and benchmark projects. For example:

```shell
dotnet build fuzz/Meziantou.Framework.Csv.Fuzz/Meziantou.Framework.Csv.Fuzz.csproj --configuration Release
```

The build must report no errors and no warnings.

In addition to building and testing your changes, you MUST run the following scripts:
- `dotnet run ./eng/update-all.cs`

You MUST follow all code-formatting and naming conventions defined in [`.editorconfig`](/.editorconfig).

In addition to the rules enforced by `.editorconfig`, you SHOULD:

- Prefer file-scoped namespace declarations and single-line using directives.
- Ensure that the final return statement of a method is on its own line.
- Use pattern matching and switch expressions wherever possible.
- Use `nameof` instead of string literals when referring to member names.
- Always use `is null` or `is not null` instead of `== null` or `!= null`.
- Trust the C# null annotations and don't add null checks when the type system says a value cannot be null.
- Prefer `?.` if applicable (e.g. `scope?.Dispose()`).
- Use `ObjectDisposedException.ThrowIf` where applicable.
- When adding new unit tests, strongly prefer to add them to existing test code files rather than creating new code files.
- When running tests, if possible use filters and check test run counts, or look at test logs, to ensure they actually ran.
- Do not finish work with any tests commented out or disabled that were not previously commented out or disabled.
- Do not update `global.json` file
- When writing tests, do not emit "Act", "Arrange" or "Assert" comments.
- There should be no trailing whitespace in any lines.
- Add a blank line before XML documentation comments (`///`) when they follow other code (methods, properties, fields, etc.).

Do not manually update files under the `ref/` folder. Their content is generated when building the solution, and any resulting changes must be committed to git. The build never deletes a file there: `dotnet run ./eng/update-all.cs` deletes the files of assemblies that no project of `src/` builds anymore (renamed or removed projects).

The workflows run the actions at the commits recorded in `.github/workflows/actions.lock` (a [workflow lockfile](https://gh.io/actions-lockfile)). Reference actions by their full version tag (`actions/checkout@v7.0.1`), and same-repository actions as `uses: $/.github/actions/<name>`, not `./`. After adding, removing or updating an action in `.github/workflows/` or `.github/actions/`, run `gh actions-lock` (install it with `gh extension install github/gh-actions-lock`) and commit the lockfile. Do not edit the lockfile by hand. CI runs `gh actions-lock --verify`.

CI only runs the tests of a project in invariant globalization mode (`/p:InvariantGlobalization=true`) when the test project sets `<GlobalizationSensitive>true</GlobalizationSensitive>`. The `MFGS0001` diagnostic reports code that depends on ICU (named cultures, linguistic comparisons, string normalization, time zone names and ID conversion, `IdnMapping`). Either suppress it with a justification explaining why the result does not depend on ICU, or set the property in the project. A library that sets the property makes `MFGS0002` require it in every test project that tests the library, or tests a library that references it. The tested library is the referenced assembly whose name is the longest prefix of the test project name; set `GlobalizationSensitiveTestedAssemblies` to a comma-separated list of assembly names when the names do not match. The references a test project adds itself, such as test helpers, do not count. Set the property by hand when the ICU dependency is inside a package, such as a database client.

The libraries of `src/` declare the browser (WebAssembly) as a supported platform, so the platform compatibility analyzer (`CA1416`) reports the calls to the APIs that do not work there (processes, threads, console input, sockets, ...). When only some members of a library need such an API, mark them `[UnsupportedOSPlatform("browser")]`, or guard the call with `OperatingSystem.IsBrowser()` when there is a fallback. Set `<IsBrowserCompatible>false</IsBrowserCompatible>` in the project only when the library as a whole cannot work on the browser (Windows APIs, WPF, ASP.NET Core server, ...). The analyzers, the source generators and the command-line tools are excluded automatically.

The versions of the NuGet packages are in [`Directory.Packages.props`](/Directory.Packages.props) (Central Package Management), and the project files reference the packages without a version (`<PackageReference Include="Newtonsoft.Json" />`):

- The versions also apply to the transitive dependencies (`CentralPackageTransitivePinningEnabled`). To use a later version of a transitive dependency, for example because of a vulnerability, only declare it in `Directory.Packages.props`. Do not reference a package that another reference of the project already brings, unless the project needs its build assets or its analyzers (`Grpc.Tools`, `Microsoft.CodeAnalysis.Analyzers`).
- A pinned transitive dependency becomes a dependency of the NuGet packages of `src/`, so a new `PackageVersion` can change the dependencies of packages that do not reference it.
- An analyzer or a source generator sets `RoslynPackageVersion` to the oldest version of Roslyn it supports. This selects the versions of `Microsoft.CodeAnalysis.*` and turns off the transitive pinning, because the compiler provides the dependencies.
- Write the versions in the `PackageVersion` items, not in properties: DeltaBuild builds only the projects that use a changed package when nothing else changes in the file.

The `component:*` labels of the GitHub issues are listed in `eng/component-labels.json`, with the projects of `src/` that each one covers. Use only these labels when you open or label an issue, and never create one on GitHub: a workflow creates the missing labels when the list changes on `main`. When you add, rename or remove a project of `src/`, update the list: a project that belongs to an existing group (`Meziantou.Framework.Pdf.TrustedLists` and `Meziantou.Framework.Pdf`) goes to the label of the group, and only a new library that stands alone gets a new label. `Meziantou.Framework.Fuzzing.Tests` checks the list.

New features MUST be documented in the `docs/` folder, in the same change: add or update the pages of the library's section (`docs/<Library>/`), and create the section when the library has none. When a change modifies the behavior of a library, update its pages too. Follow the instructions in [`docs/AGENTS.md`](/docs/AGENTS.md) for the layout, front matter, writing style, code examples and images.

New code MUST be covered by fuzz tests, in the same change, unless there is nothing to fuzz (code that takes no input it does not control, such as constants or thin wrappers over the BCL). This matters most for code that reads input: parsers, decoders, readers, protocol handlers, query languages, file formats. Follow [`fuzz/README.md`](/fuzz/README.md):

- Add targets to the library's fuzz project, `fuzz/<Library>.Fuzz`, or create it when the library has none. A target catches the exceptions the library documents for invalid input and checks properties of the results with `FuzzAssert` (round trips, agreement between two code paths, bounds of reported positions, ...): not throwing is not enough when a property can be checked.
- Seed the targets with the inputs of the unit tests, and give them a dictionary of the format's tokens.
- A fuzz project references only its library and `fuzz/Meziantou.Framework.Fuzzing`, and no project references it, so that CI builds only the fuzz projects of the changed libraries. For a new project, add a row to `fuzz/fuzz-projects.json`, on a night with the fewest campaigns, with the component that `eng/component-labels.json` gives to its library. When no other project has this component, add it to the options of the `component` input in `.github/workflows/fuzz-coverage-guided.yml`. Then run `Meziantou.Framework.Fuzzing.Tests`, which checks them.
- Run the tests of the fuzz project (`dotnet test --project fuzz/<Library>.Fuzz`) to check that every seed of the new targets passes, and fuzz the new targets for a few minutes (`eng/run-fuzz.ps1`). When a fuzz failure is fixed, commit its input under `fuzz/<Library>.Fuzz/Regressions/<type>.<method>/`.

When you fix a defect of the printing or of the paged layout of `Meziantou.Framework.WebPlatform` (a fuzz failure, an issue), also add a document that shows it to the print corpus of the Chromium comparison, `tools/Meziantou.Framework.WebPlatform.ChromiumDiff/print-corpus/`, in the same change:

- Model it on a document that applications print (a letter, minutes, slides...), with real text and the conditions of the defect. A comment in its stylesheet says what it checks and links the issue or the pull request.
- Run `dotnet run --project tools/Meziantou.Framework.WebPlatform.ChromiumDiff -- --print` with the fix: the document must match Chromium. Run it on the code without the fix too (`--corpus` with a folder that holds only the new document): it must differ. A document that matches both checks nothing.
- The comparison reads lines of text, so make the defect change them: give the pages very different widths (`@page :first`, `:left`, `:right` margins of 100px or more apart), and set the sizes in px (page size, `line-height`, margins) when the defect depends on where a page ends. Reword a line that just fits its width: the two browsers measure the text a little differently, and its last word moves.
- When Chromium itself does not match the behavior of the library (for example, it lays out the rest of a column flex item in the width of its first page), do not add the document with a known difference: a known difference hides every later change of the document. The unit tests and the fuzz regression cover the fix.

Code examples in XML documentation (`<example>`, `<code>`) and in the `readme.md` files of the projects under `src/` MUST NOT be written by hand. They are copied from code that compiles, using [Meziantou.FileReferencer](/src/Meziantou.FileReferencer):

- Write the example in a `#region <Type>_<Scenario>` of a test, in an existing test file of the library's test project. Replace `Console.WriteLine(x); // value` with assertions such as `Assert.Equal(value, x);`, so the documented behavior is tested. When the code cannot run in a test (Windows-only APIs, UI, network, user folders, etc.), put the region in a project under `samples/` instead: CI compiles these projects but does not run them. Reuse the library's sample project, or create `samples/<Library>.Samples`.
- Keep the region self-contained: it is read as a standalone snippet, so it must not use members of the test class.
- Reference the region from the documentation. The path is relative to the file containing the reference. In XML documentation:
  ```csharp
  /// <example>
  /// <code xmlns:ref="urn:meziantou:file-referencer" ref:source="../../tests/Meziantou.Framework.Sample.Tests/SampleTests.cs" ref:region="Sample_Usage" ref:dedent="true">
  /// </code>
  /// </example>
  ```
  In a readme file, write `<!-- ref:../../tests/Meziantou.Framework.Sample.Tests/SampleTests.cs;region=Sample_Usage;format=md-fenced-code-block;dedent=true -->` and `<!-- endref -->` on two lines, each alone on its line: the tool generates the fenced code block between them. (They are inline code here so that the tool does not process this file.)
- Run `dotnet run ./eng/update-all.cs` (or `dotnet run ./eng/update-all.cs -- --step snippets`) to fill or refresh the content. Do not edit the generated content. CI fails when the content is out of date or when a reference is invalid. When you add vendored files (copies of upstream data or test suites), add them to `eng/file-references-exclusions.txt`: their comments can look like file references.
