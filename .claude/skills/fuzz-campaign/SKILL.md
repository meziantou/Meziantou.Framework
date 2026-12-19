---
name: fuzz-campaign
description: Run a coverage-guided fuzzing campaign of the fuzz projects (fuzz/*.Fuzz) on this machine for a given time (7 hours by default), and open a GitHub issue labeled "fuzzing" for each defect found, as the fuzz-coverage-guided workflow does. Use when asked to "run the fuzzer for X hours", "fuzz overnight", "run a fuzz campaign", or to fuzz some projects for a while and report what it finds.
argument-hint: "[duration, e.g. 7h, 90m] [projects or components, e.g. yaml,csv]"
---

# Fuzzing campaign

`eng/run-fuzz-campaign.ps1` does the campaign: it fuzzes the targets with `eng/run-fuzz.ps1` until the time is up, and
reports each failed target with `eng/report-fuzz-failures.ps1`, the scripts of the weekly workflow
(`.github/workflows/fuzz-coverage-guided.yml`):

- The projects, and the `component:<name>` label of their issues, are those of `fuzz/fuzz-projects.json`, which the
  workflow reads too.
- The targets fuzzed the longest ago go first; `artifacts/fuzz-campaign/state.json` of the main checkout keeps when each
  target was last fuzzed, so each campaign continues where the previous one stopped. There are about 800 targets: at
  300 s each, a 7-hour campaign fuzzes about 70 of them.
- Each target starts from its local corpus, plus the corpus of the weekly campaigns (the `fuzz-corpus` artifact).
- Each failed target gets an issue titled `Fuzzing: <target> failed`, labeled `fuzzing` and `component:<component>`,
  with the stack trace, the failing input and the commands that reproduce it. When an open issue with the same title
  exists, it gets a comment instead. A target is reported once per campaign.
- A batch that cannot run (a build error, an error of `dotnet fuzz`) opens no issue: it is listed in the summary.

## Arguments

- Duration: the first argument (`7h`, `90m`, `1h30m`, `02:00:00`). Default: `7h`.
- Projects: the other arguments, as project names (`Meziantou.Framework.Yaml.Fuzz`) or components (`yaml`). Default:
  every project.
- "Do not open issues", "dry run": add `-DryRun`, which writes the issues to the campaign directory instead.

## Steps

1. Check that `gh auth status` succeeds, and that the account can open issues in `meziantou/Meziantou.Framework`. Stop
   if it does not.
2. Fuzz the latest `main`, whatever the session's own branch is. Every campaign fetches `origin/main` and runs from
   `artifacts/fuzz-campaign/checkout` in the main checkout. This worktree is kept between campaigns, so each one
   rebuilds only what changed. The session's own checkout and its changes are left as they are.

   ```powershell
   $main = Split-Path -Parent (git rev-parse --path-format=absolute --git-common-dir)
   $checkout = Join-Path $main 'artifacts/fuzz-campaign/checkout'
   git fetch origin main
   if (Test-Path $checkout) { git -C $checkout checkout --force --detach origin/main } else { git worktree add --detach $checkout origin/main }
   git -C $checkout log -1 --format='%h %s (%cr)'
   ```

   - First check that no campaign is running: if `artifacts/fuzz-campaign/campaign.lock` exists and names a running
     process, stop and tell the user. Switching the checkout would change the code under the running campaign.
   - Stop if a command fails, for example a fetch without network access. Do not fuzz an older commit without the
     user's yes.
   - Tell the user which commit the campaign fuzzes (the last command prints it). The issues name this commit, which
     GitHub has because it is on `origin/main`.
3. Keep the computer awake for the duration, with `mcp__ccd_host__request_keep_awake` when it is available.
4. Start the campaign in the background (the Bash or PowerShell tool with `run_in_background: true`), with the script
   of that checkout:

   ```powershell
   pwsh -NoProfile -File "$checkout/eng/run-fuzz-campaign.ps1" -Duration 7h
   pwsh -NoProfile -File "$checkout/eng/run-fuzz-campaign.ps1" -Duration 2h -Projects yaml,csv
   ```

   The script ends about a minute or two after the deadline: it stops starting new batches, and lets the running batch
   finish. Do not poll it: you are notified when it exits. Tell the user it started, when it ends, and the campaign
   directory it printed (`artifacts/fuzz-campaign/campaigns/<id>` of the main checkout).
5. When it exits, read `summary.md` in the campaign directory, and report to the user:
   - The number of targets fuzzed, and the failures, with a link to each issue opened or commented on (the output of
     `eng/report-fuzz-failures.ps1` is in the summary; `gh issue list --label fuzzing --state open` finds them).
   - The errors, with the end of the log of their batch (`<batch>-<project>.log`). A build error of `main` or an error
     of `dotnet fuzz` is a defect too: offer to open an issue for it, but do not open one without the user's yes.
6. If the script failed (an exception, not a failed target), show its error. The batches it ran are already saved in
   `state.json`.

## Notes

- Only one campaign can use a work directory at a time (`campaign.lock`). To run two at once, pass a different
  `-WorkDirectory` to the second one.
- A campaign fuzzes the architecture of this machine only, while the workflow fuzzes x64 and arm64.
- Other options: `-TargetSeconds` (default 300, as the workflow), `-Jobs` (processes per target, default one per core),
  `-NoRestoreCorpus` (offline).
- To fix a failure, follow the issue: reproduce it with `dotnet fuzz repro`, fix it, then add the input to the
  regressions with `dotnet fuzz promote` (see `fuzz/README.md`).
