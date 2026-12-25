# Fuzzing

The fuzz projects live apart from `tests/` because their campaigns run at a different cadence.

- `*.Fuzz`: coverage-guided fuzzing with [Meziantou.FuzzTesting](https://github.com/meziantou/Meziantou.fuzztesting)
  (`dotnet fuzz`), one project per library.
- `Meziantou.Framework.Fuzzing`: the helpers of the `*.Fuzz` projects. `Meziantou.Framework.Fuzzing.Tests` tests them, and
  checks the weekly workflows.

They run weekly, on x64 and on arm64. `.github/workflows/fuzz-coverage-guided.yml` fuzzes the `*.Fuzz` projects:
`fuzz/fuzz-projects.json` gives the component label of each project and the night of its campaign, and a manual run fuzzes
the projects of one component or all of them. The projects of a group of libraries share a component (`pdf` for
`Meziantou.Framework.Pdf` and `Meziantou.Framework.Pdf.TrustedLists`): the component is the one that
`eng/component-labels.json` gives to the library.
Several campaigns run each night at 3:00 (Toronto time): a new project gets a row on a night with the fewest, and its
component is an option of the `component` input of the workflow (`Meziantou.Framework.Fuzzing.Tests` checks both).
A project with more than 30 targets sets `shards` in its row, so that each job fits in its time limit (a test of the
project checks it).
`eng/run-fuzz.ps1` writes a `result.json` and a `failure.md` file for each target under `artifacts/fuzz/results`, and
`eng/report-fuzz-failures.ps1` opens an issue for each failed target, labeled with the component of the project. A failed
target is a finding, not an error: the run succeeds once its issues are open. It fails only on an error of the campaign
itself (a build error, an error of the fuzzer, a job timeout) or of the report.

## Fuzz projects

Each library has its own project, `fuzz/<Library>.Fuzz`, that references only the library and
`Meziantou.Framework.Fuzzing`. The same project has two uses:

- `dotnet test` runs each target once on the inputs of the repository: its seeds and its regressions. It does not fuzz. CI
  runs it on the pull requests that change the library, so that a fixed failure does not come back.
- `dotnet fuzz` fuzzes a target: it generates new inputs, guided by the code they cover, to find unknown failures.

```bash
dotnet test --project fuzz/Meziantou.Framework.Yaml.Fuzz
dotnet tool restore
dotnet fuzz run --project fuzz/Meziantou.Framework.Yaml.Fuzz --framework net10.0 --target yaml-parser --max-time 1m
```

No project references the fuzz projects: a project that references all of them would be built and tested on almost every
change.

The project is a test project (`Meziantou.NET.Sdk.Test`) that sets `IncludeDefaultTestReferences` to `false`, so that it
does not depend on the test libraries of the repository. `fuzz/Directory.Build.targets` adds the tests
(`fuzz/Shared/FuzzReplayTests.cs`), which find the targets: the static methods marked with `[FuzzTarget]`.

```csharp
[FuzzTarget("yaml-parser", MaxLength = 8 * 1024)]
[FuzzSeedSource(nameof(GetSeeds))]
[FuzzDictionary(nameof(Tokens))]
internal static void Parser(byte options, string yaml)
{
    // Call the library, catch the exceptions it documents for invalid input, check properties with FuzzAssert
}

private static IEnumerable<(string Name, byte[] Data)> GetSeeds()
{
    yield return FuzzSeed.FromText("mapping", [0], "a: b");
}

private static readonly string[] Tokens = [":", "- ", "---"];
```

- A target receives the bytes the fuzzer generates. Any exception that escapes it is a failure: catch the exceptions the
  library documents for invalid input, and check the properties of the results with `FuzzAssert` (round trips, agreement
  between two implementations, bounds of the reported positions, ...). `FuzzAssert.True` and `FuzzAssert.False` only
  format an interpolated message when the assertion fails, so a message can hold the input and the output even in a
  loop over the elements of the output. A message built before the call (a `string` variable, `Equal`) costs its length
  on every call: in a loop, that makes the target quadratic.
- The [parameters](https://github.com/meziantou/Meziantou.fuzztesting/blob/main/docs/writing-fuzz-targets.md#parameters) are
  read from the input, in order: option bytes (a dialect, a set of options), then a `string` or a `ReadOnlySpan<byte>` that takes
  the rest. A missing byte reads as 0, so every input is valid. The strings can hold unpaired surrogates
  (`[assembly: LosslessStrings]`, set by `fuzz/Directory.Build.targets`). Use a `ReadOnlySpan<byte>` for a binary format, or
  for a structure the parameters cannot describe, read with `FuzzReader` and `FuzzText.Decode` (which decodes a text the same
  way): several texts with a separator between them, values read in a loop, or a text whose bytes the target also reads.
- The methods are `internal`: the analyzers report the private ones as unused.
- The seeds are the inputs the corpus starts from, usually the conformance suites of the unit tests, embedded in the fuzz
  project. `[FuzzSeedSource]` names the static member that returns them, with the name of each one, shown when it fails.
  Every target has seeds, and every seed must pass.
- The dictionary lists the tokens of the format (keywords, punctuation, magic numbers), which the fuzzer inserts into the
  inputs. `[FuzzDictionary]` names the static member that returns them, and several attributes combine several members. The
  strings are written as UTF-8, which is what a target that reads a text expects: `"é"` is the two bytes `C3 A9`. A target
  that reads a binary format uses `FuzzDictionary.Binary(tokens)`: each character of a token is then one byte, so `"ÿØ"` is
  the JPEG marker `FF D8` and `"\u0089PNG"` starts the PNG signature. It throws when a token has a character above `U+00FF`.
  `FuzzDictionary.Bytes(bytes)` makes one of its tokens from bytes. Pick the encoding from how the target reads its input,
  not from the tokens: in a binary target, write a UTF-8 text token as its bytes (`FuzzDictionary.Bytes("é"u8)`). Do not build
  byte tokens with `FuzzText.Decode`: it turns the bytes from `0x80` up into unpaired surrogates, which a dictionary writes
  as three bytes each.
- `MaxLength` is the maximum length of the inputs, 4096 bytes by default. The fuzzer truncates the longer inputs without an
  error, the seeds and the regressions included: set it when one is longer (a test checks it). Set a
  lower one when the cost of the target grows with its input, instead of truncating the input in the target.
- A format that random mutations rarely keep valid (checksums, compressed data, nested containers with offsets and sizes)
  gets a structure-aware mutator: a class that implements `IFuzzMutator`, which `[FuzzMutator(typeof(...))]` attaches to the
  target. The fuzzer calls it on half of the mutations (`Probability`), and makes the others itself. `Mutate` changes the
  input as the format sees it (units of a stream, chunks with their checksums recomputed, fields of a container) and
  returns the new length; `CrossOver` combines two inputs, or returns -1 to leave it to the fuzzer. Use the `Random` it is
  given for every choice, so that a run is reproducible. `Meziantou.Framework.Imaging.Fuzz` has examples (`PngMutator`,
  `HeifFileMutator`, `Av1StreamMutator`, `HevcStreamMutator`).
- Target names are unique in the project: they name the directories of the corpus, and the issues. The directories of the
  regressions have the names of the type and of the method: renaming the method means renaming its directory (a test checks
  that each one matches a target).
- A target that measures a time has a name that ends with `-cpu-time`: `eng/run-fuzz.ps1` runs it without the hooks of the
  comparisons (`--no-cmplog --no-solver`), whose cost depends on the length of the text that is compared, so that a linear
  search looks quadratic with them. Measure the CPU time of the thread (`common/ThreadCpuStopwatch.cs`), compare two sizes of
  the input, and measure again before failing.
- A campaign runs a target millions of times in the same process: do not call an API that keeps something for each distinct
  input, or the campaign runs out of memory, on an input that has nothing to do with it. The runtime keeps every culture
  created from a name, for instance: give `CultureInfo.GetCultureInfo` and `new CultureInfo` the names of a fixed list, not
  the input.
- The memory limit of an execution also counts what the hooks of the comparisons allocate: they copy the whole text of both
  sides of a comparison of spans. `text.AsSpan(i).StartsWith("//")` in a loop then copies the rest of the text each time, and
  a linear parser fails with `large-alloc`, which `dotnet fuzz repro` does not reproduce because it does not enable these
  hooks. To check it, fuzz with the input as the only seed, with and without `--no-cmplog`. Compare only the characters that
  matter (`text.AsSpan(i) is ['/', '/', ..]`, or a slice of the length of the prefix).
- A process-wide setting of the application (such as the default timeout of the regular expressions) goes in a
  `[ModuleInitializer]`: `dotnet fuzz` and the test runner load the assembly, and call no entry point.

### Checked builds

The fuzz projects build the libraries they fuzz as checked builds: an optimized `Release` build that defines `DEBUG`, so
`Debug.Assert` and the `[Conditional("DEBUG")]` methods are compiled in. An internal invariant that only an assertion
checks then fails the fuzz run instead of passing silently, as it would in the `Release` build of the package.

- `fuzz/Directory.Build.props` sets `CheckedBuild=true` in the projects of `fuzz/`, and `fuzz/Directory.Build.targets` passes it to the projects they reference outside `fuzz/` (except the analyzers and
  source generators, which run in the compiler). The root `Directory.Build.props` defines `DEBUG` and writes the output
  to its own directory, `artifacts/bin/<project>/release-checked_<framework>`, so the build of a library without the
  property is not overwritten. `/p:CheckedBuild=false` builds the fuzz projects without the assertions. The checked
  builds of the libraries do not run the analyzers: the build without the property analyzes the same sources, and running
  them twice would double the duration of the CI job that builds every project.
- Meziantou.FuzzTesting replaces the trace listeners, in the tests and in the campaigns: a failed assertion throws instead of
  ending the process, and it fails the target even when the library catches the exception.
- The `LibrariesAreCheckedBuilds` test checks that every `Meziantou.*` assembly the project references is a checked build
  (`[assembly: AssemblyMetadata("CheckedBuild", "true")]`).
  A source-only library (`Meziantou.Framework.Roslyn`) has no assembly to reference: its fuzz project compiles its
  sources, which are then checked as the project itself is, and declares it with an `AssemblyMetadata` item named
  `SourceOnlyLibrary`.

### Running a campaign

`eng/run-fuzz.ps1` fuzzes each target of a project for a fixed time, as the weekly workflow does, on any OS. It builds the
project (a checked build, see above), then runs `dotnet fuzz`, a local tool of the repository (`dotnet-tools.json`), which
instruments the library and the targets:

```bash
pwsh eng/run-fuzz.ps1 -Project fuzz/Meziantou.Framework.Yaml.Fuzz -DurationSeconds 60
pwsh eng/run-fuzz.ps1 -Project fuzz/Meziantou.Framework.Yaml.Fuzz -Targets yaml-parser,yaml-emitter -Jobs 4
```

By default, it uses every core (`-Jobs 0`): one process per core, which can use 2 GB of memory each. The weekly workflow
fuzzes on x64 and on arm64, so that the hardware intrinsics paths of both (SSE/AVX and AdvSimd) run.

A target does not stop at its first failure: each distinct failure is reported once. Each target gets
`artifacts/fuzz/results/<target>`: the log of the fuzzer, the failing inputs and their reports
(`crashes/<kind>-<hash>` and `.txt`), and `failure.md`, the body of the issue the weekly workflow opens.

To reproduce a failure, run the target on its input:

```bash
dotnet fuzz repro --project fuzz/Meziantou.Framework.Yaml.Fuzz --framework net10.0 --target yaml-parser artifacts/fuzz/results/yaml-parser/crashes/exception-1ad427114a7b521f
```

The [documentation of `dotnet fuzz`](https://github.com/meziantou/Meziantou.fuzztesting/blob/main/docs/cli.md) describes
its other commands, such as `minimize` and `coverage`.

### Running a long local campaign

`eng/run-fuzz-campaign.ps1` fuzzes the projects of the weekly workflow for a fixed time (7 hours by default) on this
machine, and opens an issue for each failed target, as the workflow does (labeled `fuzzing` and `component:<name>`, or a
comment on the open issue with the same title). The Claude Code skill `fuzz-campaign` (`.claude/skills/fuzz-campaign`)
runs it.

```bash
pwsh eng/run-fuzz-campaign.ps1 -Duration 7h
pwsh eng/run-fuzz-campaign.ps1 -Duration 90m -Projects yaml,csv -DryRun
```

It fuzzes the targets fuzzed the longest ago first, and keeps when each one was last fuzzed in
`artifacts/fuzz-campaign/state.json` of the main checkout, so that each campaign continues where the previous one
stopped. Each target starts from its local corpus (`artifacts/fuzz-campaign/corpus`), plus the corpus of the weekly
campaigns (`-NoRestoreCorpus` skips it). The summary of the campaign, the log of each batch and its results are in
`artifacts/fuzz-campaign/campaigns/<id>`. `-DryRun` writes the issues there instead of opening them.

### Corpus

The corpus of each target is kept in `artifacts/fuzz-corpus/<target>`: the fuzzer adds the inputs that reach new
coverage, and `eng/run-fuzz.ps1` minimizes it after the campaign (the inputs that fail are not kept). The hidden file
`.fuzzer-state.json` has what the fuzzer learned besides the inputs (their maximum length, its dictionaries). Each weekly campaign starts from the corpus
the previous one reached:

- Every run of `fuzz-coverage-guided.yml` uploads the corpus of every project as its `fuzz-corpus` artifact, laid out as
  `<project>/<arch>/<target>.tar.gz` (`eng/archive-fuzz-corpus.ps1`): hundreds of thousands of separate files take too
  long to upload. Its `save-corpus` job takes the `fuzz-corpus` artifact of the previous run and replaces
  the corpus of the projects the run fuzzed.
- Before fuzzing, `eng/restore-fuzz-corpus.ps1` downloads the most recent `fuzz-corpus` artifact, from the runs of the
  current branch, else from the runs of `main`, and extracts the corpus of the project: the corpus of the same
  architecture, else the corpus of the other one (the inputs do not depend on it). Without any, the campaign starts from
  the seeds.

The corpus is an artifact, not a cache. The other caches of the repository fill its 10 GB cache storage in about a
day, and GitHub evicts the least recently used caches first, so a corpus cache was evicted long before the next weekly
campaign. Artifacts are not evicted, but they expire after 30 days (the retention of the repository). Carrying the
corpus of every project over to every run, one run each night, keeps it alive: it is lost only when the workflow does not
complete a run for 30 days.

To fuzz locally from the corpus of the weekly campaigns (needs an authenticated GitHub CLI):

```bash
pwsh eng/restore-fuzz-corpus.ps1 -Path artifacts/fuzz-corpus -Project Meziantou.Framework.Yaml.Fuzz -Architecture x64 -Repository meziantou/Meziantou.Framework -Branch main
```

### Regressions

Once a failure is fixed, commit its input under `fuzz/<Library>.Fuzz/Regressions/<type>.<method>/`, the folder that
`dotnet fuzz` also starts from:

```bash
dotnet fuzz promote --project fuzz/Meziantou.Framework.Yaml.Fuzz --target yaml-parser artifacts/fuzz/results/yaml-parser/crashes/exception-1ad427114a7b521f
dotnet test --project fuzz/Meziantou.Framework.Yaml.Fuzz
```

The tests of the project run every target on its seeds and on its regressions, in the CI build of every pull request that
affects the library. A campaign does not report the regressions that still fail: these tests do.
