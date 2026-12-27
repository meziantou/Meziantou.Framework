# Meziantou.Framework.SnapshotTesting

`Meziantou.Framework.SnapshotTesting` validates serialized values against snapshot files stored on disk.

## Basic usage

Call `Snapshot.Validate` in a test:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_BasicUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new { Name = "John", Age = 42 };
Snapshot.Validate(value);
```
<!-- endref -->

For typed snapshots:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_TypedSnapshots;format=md-fenced-code-block;dedent=true -->
```csharp
var imageBytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC"); // A 1x1 PNG image
var svgText = """<svg xmlns="http://www.w3.org/2000/svg" width="10" height="10"><rect width="10" height="10" fill="red" /></svg>""";

Snapshot.Validate(imageBytes, SnapshotType.Png);
Snapshot.Validate(svgText, SnapshotType.Svg);
```
<!-- endref -->

Typed binary snapshots, such as images, are compared byte for byte. To compare images by their pixels, exactly or by
similarity, and to validate image objects, use
[`Meziantou.Framework.SnapshotTesting.Imaging`](https://www.nuget.org/packages/Meziantou.Framework.SnapshotTesting.Imaging).
To compare PDF documents (`SnapshotType.Pdf`) page by page as images, with a JSON file of their metadata, use
[`Meziantou.Framework.SnapshotTesting.Pdf`](https://www.nuget.org/packages/Meziantou.Framework.SnapshotTesting.Pdf).

## File naming convention

Snapshots are stored in a `__snapshots__` directory next to the test source file:

- expected snapshots: `*.verified.<extension>`
- mismatch output: `*.actual.<extension>`

Example:

- `__snapshots__/SampleTests_ValidateUser.verified.txt`
- `__snapshots__/SampleTests_ValidateUser.actual.txt`

Notes:

- By default, snapshot names include class name and test name to avoid collisions across test classes.
- The extension may contain dots (`Name.verified.g.cs`, `Name.actual.d.ts`): the `.verified.` and `.actual.` markers,
  not the last dot, separate the name from the extension.
- `.actual` files are always written when a snapshot does not match.
- The failure message shows a short unified diff of the text snapshots. Set `SnapshotSettings.ShowTextDiff` to `false`
  when the snapshots contain data that must not be in the test log.
- `.actual` files are deleted once they are no longer relevant: when the snapshot matches again, when the assertion no
  longer produces that snapshot, and after `Overwrite` or `OverwriteWithoutFailure` updated the verified file. A stale
  `.actual` file left by an earlier failed run can therefore never be approved over a correct snapshot.
- A test project that targets several frameworks runs one test process per framework, and their output may differ. So
  an `.actual` file is only deleted as stale when it was written before the current test process started (with a
  margin of a few seconds), or when the current process wrote it itself: a process whose snapshot matches does not
  delete the `.actual` file that the other framework's process just wrote.
- If a single assertion serializes multiple files, an index suffix (`_0`, `_1`, ...) is appended.
- If a test calls `Snapshot.Validate` several times, the first call keeps the name and the next ones get an
  ordinal suffix (`~2`, `~3`, ...), see [Several assertions in one test](#several-assertions-in-one-test).
- Only letters, digits, `-`, `_` and `.` are kept in a name. Any other character - a space, a parenthesis,
  a quote, a `/` - is replaced with `_` and a stable hash of the original name is added: removing those
  characters would let two test names - `Case_a/b` and `Case_a?b`, say - claim the same snapshot file, and
  the hash keeps them apart. A hash is also added when the name is too long (more than
  `MaxSnapshotFileNameLength` characters, or more than the 255 UTF-8 bytes most file systems accept), when it
  ends with `.verified` / `.actual`, and when the part before its first `.` is a Windows device name (`CON`, `PRN`,
  `AUX`, `NUL`, `COM0`-`COM9`, `LPT0`-`LPT9`, in any case): `NUL.verified.txt` cannot be created on the Windows versions
  that map a device name followed by an extension. A device name followed by a dot also gets a `_`, as Windows only
  looks at the part before the first dot (`NUL.report` is stored as `NUL_.report_<hash>.verified.txt`). The hash does
  not depend on where the repository is checked out.
- A long name is shortened so the whole file name, with its hash, index and extension, stays within these limits. When
  the hash, index and extension alone leave no room for the name, the assertion throws a `SnapshotException` instead
  of creating a longer file.
- A name never contains `.verified.` or `.actual.`, in any case: the dot that starts such a sequence is replaced with
  `_` and a hash is added (a test called `Parse.actual.value` is stored as `Parse_actual.value_<hash>.verified.txt`).
  Otherwise the approval tool would take its verified file for an actual file.
- A file whose name only differs from the snapshot name by case - the test `ValidateUrl` was renamed `ValidateURL` - is
  still found on a case-insensitive file system (the default on Windows and macOS), but not on Linux. The assertion
  reports it, even when the content matches, and renames the file when the update strategy allows updates
  (`Overwrite`, `OverwriteWithoutFailure`, or a merge tool strategy).

### Several assertions in one test

Each call to `Snapshot.Validate` in a test gets its own snapshot file:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_SeveralAssertions;format=md-fenced-code-block;dedent=true -->
```csharp
var html = "<p>Hello</p>";
var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAIAAACQd1PeAAAADElEQVR4nGP4z8AAAAMBAQDJ/pLvAAAAAElFTkSuQmCC");

Snapshot.Validate(html);                   // __snapshots__/SnapshotTests_ReadmeExample_SeveralAssertions.verified.txt
Snapshot.Validate(png, SnapshotType.Png);  // __snapshots__/SnapshotTests_ReadmeExample_SeveralAssertions~2.verified.png
```
<!-- endref -->

The calls are numbered by the line they are made from, in the order they first run, so the calls must run in
a deterministic order. Calls made from the same line - in a loop, or through a helper that does not forward
the caller information - share a name: set `Snapshot.TestContext` to give each of them a distinct name. The
suffix is only added by the built-in naming strategies, as a custom `SnapshotNamingStrategy` may already tell
the calls apart.

Some consequences of numbering the calls in the order they run:

- A call that is skipped renumbers the calls after it. With `if (OperatingSystem.IsWindows()) Snapshot.Validate(png);`
  followed by `Snapshot.Validate(text);`, the text snapshot is `Name~2.verified.txt` on Windows and `Name.verified.txt`
  elsewhere. Give such calls a distinct name with `Snapshot.TestContext` instead.
- A snapshot file named after the assertion but with another extension is normally a file the assertion left behind when
  its type changed, and it is deleted (or reported). When the test has other calls - files with a `~2`, `~3`, ... suffix
  exist - such a file may be the snapshot of a skipped call, as `Name.verified.png` above, so it is neither reported nor
  deleted: remove it yourself when the type of a call really changed.
- The numbers are kept for the lifetime of the process, so that a test that runs again in the same process - a repeated
  or retried test, the cases of an NUnit parameterized fixture - gets the same names. Nothing tells a new run of a test
  apart from those reruns under every test framework, so in a long-lived host (continuous testing in a single process),
  a call added above an existing one, or a call that moved to another line, gets the next number until the process
  restarts.

### Name collisions

Two tests that get the same snapshot name would overwrite each other's snapshot. When they run in the same
process, the second one fails with a `SnapshotException` that names both tests. This happens, for instance,
with two tests that have the same display name, test cases whose arguments do not override `ToString`,
test cases whose arguments only differ by type (`1`, `1L` and `"1"` passed to an `object` parameter),
test contexts that only differ by `Metadata` (it is not part of the name), or names that only differ by case
(`Case_A` and `Case_a` are the same file on Windows and macOS). Give one of the tests a distinct name, for
example by setting `Snapshot.TestContext`. Tests that explicitly set the same `SnapshotTestContext.TestName`
may share a snapshot. Collisions are only detected with the default `SnapshotPathStrategy` and a built-in
naming strategy.

An assertion that produces several files (`Name_0`, `Name_1`) cannot tell whether a `Name_2` file is one it
produced in an earlier run or the snapshot of a test named `Name_2`. Such a file is reported as unexpected
but never deleted automatically, and neither is its `.actual` file. Its files are also claimed one by one, so a
test named `Name_0` that runs in the same process is reported as a collision.

An assertion that produces a single file (`Name`) only treats `Name_0`, `Name_1`, ... as files it left behind while
its own `Name.verified.*` file does not exist yet, which is the run where it went from several snapshots to one. Once
that file exists, the indexed files may be the snapshots of tests named `Name_0`, `Name_1`, ... (for example
`Render()` next to `[TestCase(0)] Render(int)`), which may not run in the same process, so they are neither reported
nor deleted.

### Parameterized tests

The name of a parameterized test is the method name followed by the arguments: `SampleTests_Render_1.5_True`.
`null` is written as `null`, the string `"null"` is quoted (so its name gets a hash and differs from the name
of `null`), and arrays and lists are written element by element (`SampleTests_Render_1_2_<hash>` for
`new[] { 1, 2 }`). `DateTime`, `DateTimeOffset` and `TimeOnly` use the round-trip format (`O`), so values that
only differ by a fraction of a second or by their kind get distinct names. The arguments, including the members of
records and tuples, are formatted with the invariant culture, so the name is the same on every machine. A custom display name (`DisplayName`,
`TestName`) is used as-is, including its `.` characters.

The arguments of a parameterized NUnit fixture (`[TestFixture("en-US")]`) or of a TUnit test class
(`[Arguments]` on the class) are appended to the name, formatted the same way, so each instance of the class
gets its own snapshot: `FormatTests_Format_en-US`. With NUnit 3, which does not expose them, the instances
are reported as a name collision instead.

Earlier versions truncated a display name at its last `.` (`[InlineData(1.5)]` was named `5)_1.5`), named
arrays after their type, formatted dates without their fraction of a second, formatted records and tuples with the
current culture, and ignored the arguments of the test class. The snapshot files created with those names keep being used as long as they exist
and no other test uses the name; delete them to switch to the new names.

## Storing snapshots in git

Snapshots are often binary: images, the PNG frames of the GIF/ICO serializers of
`Meziantou.Framework.SnapshotTesting.Imaging`, and `.bin` for any value whose extension is unknown. Add an entry to your
`.gitattributes` so git never applies line-ending conversion to them:

```gitattributes
**/__snapshots__/** -text
```

Without it, a repository using the default `core.autocrlf=true` on Windows rewrites the line endings
of every binary snapshot on checkout. The symptom is snapshots that pass for whoever approved them
and fail for everyone else. PNG files fail to decode outright rather than mis-comparing, because the
PNG signature contains a `CR LF` pair specifically to catch this, but the reported error
("Unsupported image format") does not point at the cause.

## Line endings

The default serializer writes `\n` line endings on every platform, so a snapshot produced on Windows is
identical to one produced on Linux or macOS. Use `HumanReadableSerializerOptions.NewLine` to write `\r\n`
instead:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_LineEndings;format=md-fenced-code-block;dedent=true -->
```csharp
var settings = SnapshotSettings.Default with { };
settings.ConfigureHumanReadableSerializer(options => options.NewLine = "\r\n");
```
<!-- endref -->

Text snapshots are compared without regard to line endings: `\r\n`, `\r` and `\n` are equivalent, and a leading
UTF-8 byte order mark is ignored. A verified file whose line endings were changed by an editor, a merge tool or git's
`core.autocrlf`, or that an editor saved with a byte order mark, still matches. This applies to every known text format
(`txt`, `svg`, `json`, `yaml`, `xml`, `html`, `md`, `csv`, `cs`, `vb`, `razor`, `sql`, ... and their common variants):
a format without its own comparer uses the comparer registered for `SnapshotType.Default`. Other formats, such as
`png` or `bin`, are compared byte for byte.

## Snapshot naming

You can choose how snapshot names are generated using `SnapshotSettings.SnapshotNamingStrategy`:

- `SnapshotNamingStrategies.TestName`
- `SnapshotNamingStrategies.ClassName_TestName` (default)
- `SnapshotNamingStrategies.FullName`

## Calling `Snapshot.Validate` from a helper method

Wrapping `Snapshot.Validate` in a helper method is supported. The snapshot is still named after the test,
not after the helper: the test method is read from the test framework context (Xunit v3, TUnit, and NUnit)
and, under a framework that exposes no context (Xunit v2, MSTest), by walking the stack until a method
carrying a test attribute (`[Fact]`, `[Theory]`, `[Test]`, `[TestMethod]`, or an attribute deriving from one of
them such as `[DataTestMethod]` or `[SkippableFact]`) is found.

The snapshot directory, however, comes from `[CallerFilePath]`, which points at the file declaring the
helper. Forward the caller information so the snapshots are created next to the test file:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_HelperMethod;format=md-fenced-code-block;dedent=true -->
```csharp
public static class ApiSnapshot
{
    public static void ValidateOpenApiSpec(
        string spec,
        [CallerFilePath] string? filePath = null,
        [CallerLineNumber] int lineNumber = -1)
    {
        var settings = SnapshotSettings.Default with { /* shared configuration */ };
        Snapshot.Validate(spec, "yaml", settings, filePath, lineNumber);
    }
}
```
<!-- endref -->

In a test:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_HelperMethodUsage;format=md-fenced-code-block;dedent=true -->
```csharp
var spec = """
    openapi: 3.1.0
    info:
      title: Sample API
    """;

ApiSnapshot.ValidateOpenApiSpec(spec);
// => __snapshots__/SnapshotTests_ReadmeExample_HelperMethod.verified.yaml
```
<!-- endref -->

No custom `SnapshotNamingStrategy` or `SnapshotPathStrategy` is needed for this scenario.

This also works when the helper is `async` and awaits before asserting, as long as the test framework exposes
a context. Under a test framework that exposes no context (Xunit v2, MSTest), the test method must still be on
the call stack, so await inside the helper *after* the call to `Snapshot.Validate` rather than before it.

If the same test calls the helper several times, forward the caller line number as above: each call then gets
its own snapshot (see [Several assertions in one test](#several-assertions-in-one-test)). Otherwise, set
`Snapshot.TestContext` to give each call a distinct name (see [Test context](#test-context)).

## Snapshots stored as source files

Some snapshots are source files (for example the output of a source generator, see [`Meziantou.Framework.SnapshotTesting.Roslyn`](https://www.nuget.org/packages/Meziantou.Framework.SnapshotTesting.Roslyn)),
and many snapshot extensions mean something to the build: `.razor` and `.cshtml` files are compiled, `.resx` files are embedded,
`.xaml` files are compiled as pages, and the Web SDK copies `.json` files to the output and publish directories.
The package ships MSBuild targets that remove every file under `**/__snapshots__/**` from the default `Compile`, `EmbeddedResource`,
`Content`, `Page`, `ApplicationDefinition`, `MauiXaml` and `AvaloniaXaml` items and add them as `None` items, so they still show up
in the IDE but are not part of the build output.

Set `SnapshotTestingExcludeSnapshotFilesFromCompilation` to `false` to opt out:

```xml
<PropertyGroup>
  <SnapshotTestingExcludeSnapshotFilesFromCompilation>false</SnapshotTestingExcludeSnapshotFilesFromCompilation>
</PropertyGroup>
```

## Approving snapshots

To approve generated `*.actual.*` files, you can use the dedicated tool package:

```bash
dotnet tool install --global Meziantou.Framework.SnapshotTesting.Tool
Meziantou.Framework.SnapshotTesting.Tool approve
```

Use `--interactive` to approve or reject snapshots one by one.

Each `Name.actual.ext` file replaces `Name.verified.ext`. A file whose name contains `.verified.` is never approved, even
when it also matches `*.actual.*`: it is the verified file of a test whose name contains `.actual.`, as earlier
versions named them.

## Continuous integration and LLM environments

Snapshots are never updated on a continuous integration server, in a continuous testing runner (NCrunch, ReSharper), or
when the tests are run by an LLM agent (Claude Code, Codex, GitHub Copilot, Cursor, ...), even when the update strategy
is `Overwrite` or is set using `SNAPSHOTTESTING_STRATEGY`. The failure message says which environment was detected.

- A continuous integration server is detected by the variables the major build servers set (`CI`, `TF_BUILD`,
  `GITHUB_ACTION`, `GITLAB_CI`, `JENKINS_URL`, `TEAMCITY_VERSION`, etc.). Containers (`DOTNET_RUNNING_IN_CONTAINER`) and
  WSL (`WSL_DISTRO_NAME`) are treated the same way, as no diff tool is expected to show up there.
- LLM agents are detected by [`Meziantou.Framework.LLMContext`](https://www.nuget.org/packages/Meziantou.Framework.LLMContext).

To allow updates in such an environment, set the `SNAPSHOTTESTING_AUTODETECT_CONTINUOUS_ENVIRONMENT` environment variable
to `false` (or `0`, `no`, `off`), or set `AutoDetectContinuousEnvironment` to `false`:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_AutoDetectContinuousEnvironment;format=md-fenced-code-block;dedent=true -->
```csharp
var settings = SnapshotSettings.Default with
{
    AutoDetectContinuousEnvironment = false,
};
```
<!-- endref -->

## Snapshot types

`SnapshotType` controls extension and optional metadata (`MimeType`, `DisplayName`). This can also affect the serializer.

## Test context

Snapshot naming uses test context when available:

- `Snapshot.TestContext` (`AsyncLocal<SnapshotTestContext?>`) can be set explicitly.
- Xunit v3, TUnit, and NUnit display names are auto-detected to improve generated file names.
- The test class and method names are auto-detected from the same frameworks and are used as-is. The call
  stack is only walked for a name the context does not provide: under Xunit v2, MSTest, or no test framework,
  or when `Snapshot.TestContext` is set to a context that carries no `ClassName` or `MethodName`.
- A test declared in a base class is named after the class it ran in, as reported by the test framework.

## Customization

Use `SnapshotSettings` to customize behavior:

- `Serializers` (`SnapshotSerializerCollection`)
- `Comparers` (`SnapshotComparerCollection`)
- `SnapshotUpdateStrategy` (`Disallow`, `Overwrite`, `OverwriteWithoutFailure`, `MergeTool`, `MergeToolSync`)
- `SnapshotPathStrategy` for full path generation

A custom `SnapshotNamingStrategy` or `SnapshotPathStrategy` receives a `SnapshotPathContext`. Its `ClassName`
and `MethodName` come from the test framework context when it exposes them, and from the call stack otherwise.
The walk is the most expensive part of an assertion and only runs when a strategy reads a name the context did
not provide: a strategy that uses neither name never pays for it. Use `MemberName` when the name of the method
that called the assertion - captured by the compiler, always available - is enough.

You can also set the default strategy using the `SNAPSHOTTESTING_STRATEGY` environment variable.
The value is case-insensitive and must match one of the `SnapshotUpdateStrategy` static property names (for example: `DISALLOW`, `MergeTool`, `overwritewithoutfailure`).

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_Customization;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new { Name = "John", Age = 42 };
var settings = SnapshotSettings.Default with
{
    SnapshotUpdateStrategy = SnapshotUpdateStrategy.Disallow,
};

Snapshot.Validate(value, SnapshotType.Default, settings);
```
<!-- endref -->

The default serializers handle human-readable objects, `byte[]`, and `Stream`.
`Snapshot.ValidateAsync` reads a `Stream` or enumerates an `IAsyncEnumerable<T>` asynchronously, with a
`CancellationToken`, so these values can be validated without blocking the test.
Image snapshots (`SnapshotType.Png`, `SnapshotType.Jpeg`, ...) are compared byte for byte unless a comparer is
registered for their type. A custom `ISnapshotComparer` can explain a mismatch, shown under the changed file in the
assertion message, by implementing `Equals(SnapshotData expected, SnapshotData actual, out string? mismatchReason)`.
[`Meziantou.Framework.SnapshotTesting.Imaging`](https://www.nuget.org/packages/Meziantou.Framework.SnapshotTesting.Imaging)
provides an image comparer (exact pixels, SSIM, dHash and pHash), a serializer for its images, and serializers that
store the frames of a GIF or ICO file as PNG snapshots.
[`Meziantou.Framework.SnapshotTesting.Pdf`](https://www.nuget.org/packages/Meziantou.Framework.SnapshotTesting.Pdf)
provides a serializer that stores a PDF document as one PNG snapshot per page and a JSON file of its metadata.

## Scrubbing

Scrubbing helps make snapshots deterministic by removing unstable values or lines. Scrubbers are applied to text
snapshots only: snapshots stored in a binary format (`png`, `bmp`, `jpeg`, `bin`, ...) are left untouched. A snapshot
without a format (`SnapshotType.None`) is stored as a `bin` file, and is binary too. A leading UTF-8 byte order mark is
removed before the scrubbers run, so a pattern anchored at the start of the first line matches it.

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_Scrubbing;format=md-fenced-code-block;dedent=true -->
```csharp
var value = new { Id = Guid.NewGuid(), Name = "John", GeneratedAt = DateTime.UtcNow };

var settings = SnapshotSettings.Default with { };
settings.ConfigureHumanReadableSerializer(options => options.ScrubGuid());
settings.ScrubLinesContaining("GeneratedAt:");

Snapshot.Validate(value, SnapshotType.Default, settings);
```
<!-- endref -->

The line scrubbers (`ScrubLines*`) split the text on `\r\n`, `\r` and `\n` only and keep the line endings. A text
that ends with a line break has no empty last line, so `ScrubLinesWithReplace(line => "// " + line)` turns
`"a\nb\n"` into `"// a\n// b\n"`.

`ScrubUserName` and `ScrubMachineName` replace the user and machine names only where they form a whole word,
ignoring case: with the user `runner`, `/home/runner/work` is scrubbed but `xunit.runner.visualstudio` is not.

You can also scrub relative temporal values: dates are written as their difference with `now` (`CreatedAt: -00:05:00`):

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_RelativeDateTime;format=md-fenced-code-block;dedent=true -->
```csharp
var now = DateTime.UtcNow;
var settings = SnapshotSettings.Default with { };
settings.ConfigureHumanReadableSerializer(options => options.UseRelativeDateTime(now));

Snapshot.Validate(new { CreatedAt = now.AddMinutes(-5), ExpiresAt = now.AddHours(1) }, settings);
```
<!-- endref -->

## Invisible characters

When spaces, tabs, or line endings matter, a snapshot that looks correct can still hide a difference.
Set `ShowInvisibleCharactersInValues` to write them as Unicode control pictures (`␉` for a tab, `␍` and `␊` for
line endings, `␀` for U+0000, and so on):

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/SnapshotTests.cs;region=Snapshot_InvisibleCharacters;format=md-fenced-code-block;dedent=true -->
```csharp
var settings = SnapshotSettings.Default with { };
settings.ConfigureHumanReadableSerializer(options => options.ShowInvisibleCharactersInValues = true);

Snapshot.Validate("line 1 \r\nline\t2", settings);
```
<!-- endref -->

The verified snapshot contains:

<!-- ref:../../tests/Meziantou.Framework.SnapshotTesting.Tests/__snapshots__/SnapshotTests_ReadmeExample_InvisibleCharacters.verified.txt;format=md-fenced-code-block;language=text -->
```text
line 1␠␍␊
line␉2
```
<!-- endref -->

Notes:

- A space is kept between other characters, but written as `␠` at the start or the end of a line, where it would be
  invisible (and where editors often remove it).
- The other space characters have no control picture and are written as their code point, for example `<U+00A0>`
  for a no-break space. This also applies to the zero-width characters U+200B, U+200C, U+2060 and U+FEFF, and to
  U+200D (zero-width joiner), except when it joins emoji into a single one (for example a family emoji).
- The control pictures of a line ending are followed by a real line break, written with `NewLine` (`\n` by default,
  see [Line endings](#line-endings)), so each value keeps its lines.
- Every value and property name is converted, including single-line ones.
- `ConfigureHumanReadableSerializer` only affects the settings instance it is called on. Use
  `SnapshotSettings.Default with { }` to get a copy, or call it on `SnapshotSettings.Default` to enable the option
  for every snapshot.

## Merge tools

With `SnapshotUpdateStrategy.MergeTool` or `SnapshotUpdateStrategy.MergeToolSync`, a merge tool is started to compare each verified file with its actual file. The tools listed in `SnapshotSettings.MergeTools` are tried in order. By default:

- The tool named by the `DiffEngine_Tool` environment variable
- The merge tool from the git configuration (`merge.tool` and `mergetool.<tool>.cmd`)
- The diff tool from the git configuration (`diff.tool` and `difftool.<tool>.cmd`)
- The current IDE (Visual Studio, VS Code, Rider). This relies on inspecting the ancestor processes, which is only supported on Windows.
- The first available GUI diff tool (rely on [Meziantou.Framework.DiffEngine](../Meziantou.Framework.DiffEngine/readme.md)). Terminal tools such as Vim and Neovim are skipped, as they cannot run without a terminal; they are still used when named explicitly, for example with `MergeTool.Vim` or `DiffEngine_Tool=Vim`.

When `SnapshotSettings.MergeTools` is `null` or empty, no merge tool is started and the snapshot difference is reported as a regular assertion failure.

Merge tools are not started when the `DiffEngine_Disabled` environment variable is `true` or `1`, nor, while `AutoDetectContinuousEnvironment` is enabled, in a non-interactive environment (build server, container, WSL), under a test runner (NCrunch, ReSharper, Visual Studio Live Unit Testing), or in an LLM agent. The snapshot difference is then reported as a regular assertion failure. When merge tools are enabled but none of them can be started, the assertion fails with the paths to compare and the reason each tool could not start. A tool that fails to start does not prevent the next ones from being tried.

`DiffEngine_Tool` is the case-insensitive name of a `MergeTool` property, for example `VisualStudioCode` or `rider`.

The `cmd` of a git `mergetool.<tool>` or `difftool.<tool>` is run like git runs it: verbatim, through `sh -c`, with the `LOCAL`, `REMOTE`, `BASE` and `MERGED` environment variables set, so `"$LOCAL"`, `${REMOTE}`, `~` or `&&` work as they do with git, and paths may contain spaces or quotes. On Windows, the `sh.exe` of Git for Windows is used. When it cannot be found, each placeholder is replaced by its value, quoted as a single argument. For a merge tool, `LOCAL` and `BASE` are a temporary copy of the verified file as it was before the merge, `REMOTE` is the actual file, and `MERGED` is the verified file the tool writes the result to. For a diff tool, `LOCAL`, `MERGED` and `BASE` are the verified file and `REMOTE` is the actual file. A git tool command must not return before the merge is done (for VS Code, use `code --wait`): the temporary copy is deleted as soon as the command exits.

`SnapshotUpdateStrategy.MergeToolSync` waits for the merge tool process to exit. Visual Studio Code and Cursor are started with `--wait` so they block until the diff is closed. Other launchers, such as the ones of Rider, Visual Studio or Kaleidoscope, may hand the files over to a running instance and exit immediately, so the test continues while the diff is still open. In that case, an empty verified file created for the merge is only removed when the test process exits, if it is still empty. The verified files that the assertion no longer produces are never deleted by the merge tool strategies; the assertion failure lists them. With `MergeToolSync`, the actual file is deleted once the merge tool saved it as the verified file.
