# RegExpPcre.jsonl

The patterns and the subjects of the test suite of PCRE, as V8 ported them to JavaScript
(`test/mjsunit/third_party/regexp-pcre/regexp-pcre.js`), with the results V8 (node 24) gives for them.
`RegExpMatcherTests.Exec_MatchesV8OnPcreTests` replays them against the regular expression engine with the runner of
`RegExpV8.md`, and compares the same results: `exec`, the groups, lastIndex, `split` and `replace`. The test suite of
PCRE was written by hand: it has 1,189 patterns (most without flags, the others with `i`, `m` and `g`) and 3,312
subjects, which the random patterns of `RegExpV8.jsonl` do not cover, such as the long alternations, the nested
groups and the classes of the Perl tests.

The port is BSD-licensed (`RegExpPcre.LICENSE.txt`). The generator downloads it at a pinned commit, checks its SHA-256,
and reads its `res[N] = /pattern/flags;` and `res[N].exec("subject")` lines as text: it does not run the file. The
results come from V8, not from the assertions of the port, which were written for the V8 of 2009. Regenerate with:

```
node --regexp-interpret-all RegExpPcre.generate.js RegExpPcre.jsonl
```

The generator also writes `RegExpPcre.LICENSE.txt` from the header of the port. Each line has the format of
`RegExpV8.md`, with one line per pattern (the subjects of the tests of the same pattern are merged, without the
duplicates), and the generator leaves out the same subjects where V8 does not do as the specification says. The
patterns that have no subject still check that the pattern is valid.
