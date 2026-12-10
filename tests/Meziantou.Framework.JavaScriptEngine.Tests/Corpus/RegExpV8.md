# RegExpV8.jsonl

Random patterns, flags and subjects, with the results V8 (node 24) gives for them. `RegExpMatcherTests.Exec_MatchesV8`
replays them against the regular expression engine: 6,000 patterns (about 1,000 of them SyntaxErrors) and 29,000 subjects,
in all the modes (no flag, `u`, `v`) and with all the flags (`d`, `g`, `i`, `m`, `s`, `y`).

Regenerate with:

```
node --regexp-interpret-all RegExpV8.generate.js 1 6000 RegExpV8.jsonl
```

`--regexp-interpret-all` keeps V8 on its bytecode interpreter: its native code gives other results for some patterns
with modifiers groups once it tiers up. The output depends only on the seed and the count: the generator uses its own
pseudo-random generator, and it does not leave out the slow patterns, it stops (see below).

## The runner

`RegExpV8.run.js` computes the results: node runs it to record them, and the test runs the same script in the engine to
compare them, so both sides compute the results the same way. For each subject, it runs:

- `exec` from the lastIndex of the subject: the index, the captures, the groups, the indices (with the `d` flag), and
  the lastIndex after the call (which `g` and `y` update, and which a failed match resets);
- `split`, limited to 20 items: it runs the matcher in sticky mode at each position;
- `replace` with the `g` flag and `<$&>`: it advances over the empty matches.

The test runs the corpus in chunks of 200 lines, in parallel, with a timeout of 10 seconds per match.

## The patterns and the subjects

The generator builds each pattern as a tree, and samples strings the tree matches: a backreference repeats the text its
group sampled, and the case of the sampled strings is swapped when the pattern ignores the case. Each pattern gets up
to 6 subjects: two samples, a mutated sample, a sample in random text, a sample after a run of 17 to 80 characters (the
matchers scan the runs with vector instructions past 16 code units), and random text. More than half of the subjects match.

The patterns use the characters that have case-insensitive equivalents outside ASCII (the Kelvin sign, the long s, the
sharp s, the sigmas, the dotted and dotless i), supplementary characters, lone surrogates, the escapes of Annex B (in
the legacy mode), the classes, the properties, the set operations and the string literals of `v`, the lookaheads and
the lookbehinds, the backreferences (including the forward ones), the named groups (including the duplicate ones in
two alternatives) and the modifiers groups.

The nested quantifiers can backtrack exponentially in the length of the subject: their subjects are cut to 12 code
units. The slowest patterns take tens of milliseconds in V8 (54 ms over five seeds of 6,000 patterns); the generator
stops with an error on a pattern that takes more than 5 seconds, instead of leaving it out, which would make the output
depend on the speed of the machine. Change the seed, or make the generator avoid the pattern.

## The format

Each line is a pattern (`p`) and its flags (`f`), then either `"e":true` (the constructor throws a SyntaxError) or the
subjects (`t`): the string (`s`), the lastIndex (`i`) and the results (`r`):

- `m`: `null`, or the index and the captures (`null` for undefined);
- `g`: the groups, as `[name, value]` pairs in the order of the groups object, when the pattern has named groups;
- `d`: the indices, as `[start, end]` pairs (`null` for undefined), with the `d` flag;
- `li`: the lastIndex after `exec`;
- `sp`: the result of `split`;
- `rp`: the result of `replace`;
- `x`: the name of the error a call threw instead.

In the strings, `%XXXX` is a UTF-16 code unit (and `%0025` is `%`): the JSON readers reject the lone surrogates.

## What V8 does not do as the specification says

The generator leaves these cases out:

- Under `u` or `v`, a lastIndex inside a surrogate pair, and the subjects where a match starts or ends inside a pair:
  V8 tries some positions inside a pair (`/\B/gu` matches between the two halves of an emoji, in `exec`, `split` and
  `replace`), and the index it reports for a lastIndex inside a pair depends on the pattern. The engine starts at the
  pair, and reports the index of the pair. The generator also leaves out the subjects where the `split` or the
  `replace` of V8 differ from the algorithms of the specification run on the `exec` of V8.
- Under `v` and `i`, the property escapes and `\q{...}`: V8 applies MaybeSimpleCaseFolding to a lone General_Category
  value (the specification does not), does not fold `\p{ASCII}`, and does not fold the one-character strings of a
  `\q{...}` that also has longer strings.
- Under `u` or `v`, the modifiers groups: V8 applies the `i` of `(?i:...)` to the rest of the pattern (`\w` matches the
  Kelvin sign in `/\w|(?i:)/u`), or ignores it (`/(?is:\u1E9E)/u` does not match `\u00DF`).
- Without `u` and `v`, the patterns with `\b` or `\B` and a modifiers group that removes `i`: V8 matches the letters
  after the assertion case-sensitively when the group follows them in an alternative and has two characters or more
  (`/-|\bk(?-i:0+)/i` does not match `K0`; it does without the `-|` alternative, or with `(?-i:0)`).
- The duplicate group names V8 accepts but the specification rejects, such as `(?<a>x)(?:(?<a>y))`: the generator
  only duplicates a name in two alternatives of a group.

See also `RegExpPcre.md`, the subjects of the test suite of PCRE, replayed by the same runner.
