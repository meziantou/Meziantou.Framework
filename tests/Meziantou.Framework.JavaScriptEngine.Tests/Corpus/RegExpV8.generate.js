// Generates random patterns and subjects, runs them in V8, and writes the results as JSON lines (RegExpV8.md).
// Usage: node --regexp-interpret-all RegExpV8.generate.js <seed> <count> <output>
'use strict';
const fs = require('fs');
const { regExpCorpusEncode, regExpCorpusDeviates, regExpCorpusIsInsidePair, runRegExpCorpusSubject } = require('./RegExpV8.run.js');

let seed = Number(process.argv[2] || 1) >>> 0;
const count = Number(process.argv[3] || 1000);
const output = process.argv[4] || 'corpus.jsonl';

function random() {
  // mulberry32
  seed = (seed + 0x6D2B79F5) >>> 0;
  let t = seed;
  t = Math.imul(t ^ (t >>> 15), t | 1);
  t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
  return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
}

function pick(items) { return items[Math.floor(random() * items.length)]; }
function chance(p) { return random() < p; }
function between(min, max) { return min + Math.floor(random() * (max - min + 1)); }

// The characters that have case-insensitive equivalents outside ASCII (Kelvin sign, long s, sharp s, sigma, dotted and
// dotless i), the supplementary characters (with a case pair in the Deseret block) and the lone surrogates
const literalChars = ['a', 'a', 'b', 'b', 'c', 'A', 'B', 'C', '0', '1', '_', ' ', '-', 'k', 's', 'S', 'K',
  '\u017F', '\u212A', '\u00DF', '\u1E9E', '\u03C3', '\u03C2', '\u03A3', '\u00E9', '\u00C9', '\u{1F600}', '\u0130', 'i', 'I', '\u0131',
  '\u{10400}', '\u{10428}'];

// [source, a string it matches]
const escapes = [['\\d', '7'], ['\\D', 'x'], ['\\w', 'w'], ['\\W', '!'], ['\\s', ' '], ['\\S', 'q'], ['.', 'z'], ['\\n', '\n'], ['\\t', '\t'],
  ['\\x41', 'A'], ['\\u0062', 'b'], ['\\u{1F600}', '\u{1F600}'], ['\\uD83D', '\uD83D'], ['\\uDE00', '\uDE00'], ['\\0', '\0'], ['\\cA', '\u0001'],
  ['\\-', '-'], ['\\.', '.'], ['\\*', '*'], ['\\/', '/'], ['\\u{10428}', '\u{10428}'], ['[^]', '\u2028'], ['[\\s\\S]', 'Q']];

// The escapes of Annex B (a SyntaxError under "u" and "v")
const legacyEscapes = [['\\8', '8'], ['\\c', '\\c'], ['\\k', 'k'], ['\\a', 'a'], ['\\u{12}', 'uu'], ['\\q', 'q']];

const assertions = ['^', '$', '\\b', '\\B'];

const classItems = [['a', 'a'], ['b', 'b'], ['c', 'c'], ['a-c', 'b'], ['A-C', 'C'], ['a-z', 'm'], ['0-9', '5'], ['\\d', '3'], ['\\w', '_'], ['\\s', '\n'],
  ['\\W', '%'], ['\\D', 'D'], ['-', '-'], ['\\-', '-'], ['\u017F', '\u017F'], ['\u212A', '\u212A'], ['k', 'k'], ['K', 'K'], ['\u00DF', '\u00DF'],
  ['\u03C3', '\u03C3'], ['\u{1F600}', '\u{1F600}'], ['\\u{1F600}', '\u{1F600}'], ['\\uD83D', '\uD83D'], ['\\b', '\b'], ['_', '_'], [' ', ' '], ['.', '.'],
  ['^', '^'], ['\\c1', '\u0011'], ['\\d-z', 'z'], ['x-\\d', 'x'], ['\\u{10400}-\\u{10410}', '\u{10405}'], ['\\x00-\\x1F', '\u0010'], ['\u00C0-\u00FF', '\u00E9'],
  ['\u0100-\u017F', '\u0131']];

// The class items of the "v" flag: string literals, nested classes, set operations and properties of strings
const unicodeSetsItems = [['\\q{ab|c}', 'ab'], ['\\q{abc|}', 'abc'], ['\\q{a|bc}', 'bc'], ['[a-c]', 'a'], ['[^a]', 'z'], ['[\\w--\\d]', 'w'],
  ['[a-z&&[aeiou]]', 'e'], ['\\p{Lu}', 'Q'], ['\\p{ASCII}', '~'], ['\\p{RGI_Emoji_Flag_Sequence}', '\u{1F1EB}\u{1F1F7}'], ['\\q{\\u{1F600}a}', '\u{1F600}a']];

const properties = [['\\p{L}', '\u00E9'], ['\\p{Lu}', 'Z'], ['\\P{Ll}', 'Z'], ['\\p{Script=Latin}', 'a'], ['\\p{sc=Grek}', '\u03C3'], ['\\p{scx=Grek}', '\u03A3'],
  ['\\p{ASCII}', 'a'], ['\\p{Any}', '\u{1F600}'], ['\\p{Alphabetic}', 'k'], ['\\P{White_Space}', 'x'], ['\\p{Emoji_Presentation}', '\u{1F600}'], ['\\p{Nd}', '9'],
  ['\\p{Lowercase}', '\u017F'], ['\\p{Changes_When_Casefolded}', 'K']];

// The state of the pattern being generated
let mode = '';
let groupCount = 0;
let names = [];
let nestedQuantifier = false;

// A node is { source, sample(env) }: sample returns a string the node is likely to match (env.captures holds the text the
// sampled groups matched, for the backreferences)
function literal(source, text) {
  return { source, sample: () => text };
}

function genAtom(depth, backward) {
  const r = random();
  if (r < 0.32) {
    const c = pick(literalChars);
    return literal(c, c);
  }

  if (r < 0.46) {
    const [source, text] = mode === '' && chance(0.1) ? pick(legacyEscapes) : pick(escapes);
    return literal(source, text);
  }

  if (r < 0.52) return literal(pick(assertions), '');
  if (r < 0.64) return genClass();
  if (r < 0.69 && mode !== '') {
    const [source, text] = pick(properties);
    return literal(source, text);
  }

  if (depth > 3) {
    const c = pick(literalChars);
    return literal(c, c);
  }

  const g = random();
  if (g < 0.38) {
    const index = ++groupCount;
    let prefix = '(';
    if (g >= 0.25) {
      const name = 'n' + (names.length + 1);
      names.push({ name, index });
      prefix = '(?<' + name + '>';
    }

    const body = genDisjunction(depth + 1, backward);
    return {
      source: prefix + body.source + ')',
      sample: env => {
        const text = body.sample(env);
        env.captures[index] = text;
        return text;
      },
    };
  }

  if (g < 0.5) {
    const body = genDisjunction(depth + 1, backward);
    return { source: '(?:' + body.source + ')', sample: env => body.sample(env) };
  }

  if (g < 0.62) {
    // The lookbehinds run the backward instructions of the matchers: they are half of the lookarounds. A positive
    // lookbehind samples its body: it matches when it is at the start of the pattern
    const kind = pick(['(?=', '(?!', '(?<=', '(?<=', '(?<!', '(?<=']);
    const body = genDisjunction(depth + 1, kind.startsWith('(?<'));
    return { source: kind + body.source + ')', sample: env => kind === '(?<=' ? body.sample(env) : '' };
  }

  if (g < 0.72 && mode === '') {
    // Modifiers groups: see RegExpV8.md for the cases left out
    const modifiers = pick(['i', '-i', 'm', 's', 'i-s', '-m', 'is', 'm-i', 's-im']);
    const body = genDisjunction(depth + 1, backward);
    return { source: '(?' + modifiers + ':' + body.source + ')', sample: env => body.sample(env) };
  }

  if (g < 0.86 && groupCount > 0) {
    // A backreference to a group, or sometimes to a group that does not exist yet (forward reference, or an octal
    // escape of Annex B)
    const n = 1 + Math.floor(random() * (groupCount + (chance(0.1) ? 1 : 0)));
    return { source: '\\' + n, sample: env => env.captures[n] ?? '' };
  }

  if (names.length > 0) {
    const { name, index } = pick(names);
    return { source: '\\k<' + name + '>', sample: env => env.captures[index] ?? '' };
  }

  const c = pick(literalChars);
  return literal(c, c);
}

function genClass() {
  if (mode === 'v' && chance(0.2)) {
    const [left] = pick(unicodeSetsItems);
    const [right] = pick(unicodeSetsItems);
    return literal('[' + left + pick(['--', '&&']) + right + ']', pick(literalChars));
  }

  const negate = chance(0.25);
  const n = Math.floor(random() * 4);
  let source = '[' + (negate ? '^' : '');
  const texts = [];
  for (let i = 0; i < n; i++) {
    const [item, text] = mode === 'v' && chance(0.3) ? pick(unicodeSetsItems) : pick(classItems);
    source += item;
    texts.push(text);
  }

  return { source: source + ']', sample: () => negate || texts.length === 0 ? pick(literalChars) : pick(texts) };
}

function genTerm(depth, backward) {
  const atom = genAtom(depth, backward);
  if (!chance(0.3)) return atom;

  // Under "u" and "v", the lookarounds and the assertions cannot be quantified (the generator still makes some of these
  // SyntaxErrors in the other alternatives)
  if (mode !== '' && chance(0.8) && (/^\(\?<?[=!]/.test(atom.source) || /^(?:[\^$]|\\[bB])$/.test(atom.source))) return atom;

  const [quantifier, min, max] = pick([['*', 0, 3], ['+', 1, 3], ['?', 0, 1], ['{2}', 2, 2], ['{0,2}', 0, 2], ['{1,}', 1, 4], ['{0}', 0, 0], ['{1,3}', 1, 3],
    ['{2,}', 2, 5], ['{3,5}', 3, 5]]);

  // A quantified atom that contains a quantifier or a backreference can backtrack exponentially in the length of the subject
  if (/[*+?]|\{\d/.test(atom.source.replace(/\\./g, '')) || /\\[1-9]|\\k</.test(atom.source)) {
    nestedQuantifier = true;
  }

  return {
    source: atom.source + quantifier + (chance(0.3) ? '?' : ''),
    sample: env => {
      let text = '';
      const n = between(min, max);
      for (let i = 0; i < n; i++) text += atom.sample(env);
      return text;
    },
  };
}

function genAlternative(depth, backward) {
  const n = Math.floor(random() * 4) + (depth === 0 ? 1 : 0);
  const terms = [];
  for (let i = 0; i < n; i++) terms.push(genTerm(depth, backward));
  return {
    source: terms.map(term => term.source).join(''),
    sample: env => {
      // A lookbehind matches its terms from right to left: sample them in that order, so that a backreference sees the
      // text of its group
      const ordered = backward ? [...terms].reverse() : terms;
      const texts = ordered.map(term => term.sample(env));
      return (backward ? texts.reverse() : texts).join('');
    },
  };
}

function genDisjunction(depth, backward) {
  const alternatives = [genAlternative(depth, backward)];
  while (chance(0.25)) alternatives.push(genAlternative(depth, backward));
  return { source: alternatives.map(a => a.source).join('|'), sample: env => pick(alternatives).sample(env) };
}

const subjectChars = ['a', 'a', 'a', 'b', 'b', 'c', 'A', 'B', 'C', '0', '1', '_', ' ', '-', '\n', 'k', 'K', 's', 'S',
  '\u017F', '\u212A', '\u00DF', '\u1E9E', '\u03C3', '\u03C2', '\u03A3', '\u00E9', '\u00C9', '\u{1F600}', '\uD83D', '\uDE00',
  '\u{1F1EB}\u{1F1F7}', '\u0130', 'i', 'I', '\u0131', '.', '*', '\u2028', '\u0001', '\u00A0', '\u{10400}', '\u{10428}'];

// The runs of one character that the matchers skip with vectorized searches
const fillers = ['a', 'b', ' ', 'x', '0', 'K', '\u00E9', '\u{1F600}', '\n', '-', '_'];

function randomText(length) {
  let text = '';
  for (let i = 0; i < length; i++) text += pick(subjectChars);
  return text;
}

function padding(length) {
  const filler = pick(fillers);
  let text = '';
  while (text.length < length) text += chance(0.9) ? filler : pick(subjectChars);
  return text;
}

function swapCase(text) {
  let result = '';
  for (const c of text) {
    const upper = c.toUpperCase();
    const lower = c.toLowerCase();
    if (!chance(0.5)) result += c;
    else if (c === upper) result += lower.length === c.length ? lower : c;
    else result += upper.length === c.length ? upper : c;
  }

  return result;
}

function mutate(text) {
  const chars = [...text];
  for (let n = between(1, 2); n > 0; n--) {
    const op = random();
    const at = Math.floor(random() * (chars.length + 1));
    if (op < 0.33 && chars.length > 0) chars.splice(Math.min(at, chars.length - 1), 1);
    else if (op < 0.66) chars.splice(at, 0, pick(subjectChars));
    else if (chars.length > 0) chars[Math.min(at, chars.length - 1)] = pick(subjectChars);
  }

  return chars.join('');
}

// Subjects sampled from the pattern (most of them match), mutated, surrounded by text, and after a run longer than the
// scalar part of the scans of the matcher (16 code units) and the vector widths; and a random subject
function genSubjects(root, flags) {
  const ignoreCase = flags.includes('i') || root.source.includes('(?i');
  const sample = () => {
    const text = root.sample({ captures: [] });
    return ignoreCase && chance(0.6) ? swapCase(text) : text;
  };

  const first = sample();
  const subjects = [first, sample(), mutate(first), randomText(between(0, 4)) + sample() + randomText(between(0, 4))];
  if (!nestedQuantifier) {
    subjects.push(padding(between(17, 80)) + sample() + (chance(0.5) ? padding(between(0, 40)) : ''));
  }

  subjects.push(randomText(between(0, 9)));

  // The backtracking of the nested quantifiers can be exponential in the length of the subject
  return nestedQuantifier ? subjects.map(s => s.slice(0, 12)) : subjects;
}

// The patterns where V8 does not do what the specification says (RegExpV8.md)
function isLeftOut(pattern, flags) {
  // Under "v" and "i", V8 applies MaybeSimpleCaseFolding to a lone General_Category value, does not fold \p{ASCII} nor
  // the one-character strings of a \q{} that has longer strings, and an empty modifiers group changes the flags after it
  if (flags.includes('v') && flags.includes('i') && /\\[pPq]\{|\(\?-?[ims]*-?[ims]*:\)/.test(pattern)) return true;

  // Under "u" or "v", V8 applies the "i" of a modifiers group to the rest of the pattern, or ignores it
  if (/[uv]/.test(flags) && /\(\?-?[ims]+-?[ims]*:/.test(pattern)) return true;

  // V8 matches the case-insensitive characters after \b or \B case-sensitively when a modifiers group that removes "i"
  // follows them in an alternative (/-|\bk(?-i:00)/i does not match "K00")
  if (/\(\?[ms]*-[ms]*i[ms]*:/.test(pattern) && /\\[bB]/.test(pattern)) return true;

  return false;
}

const lines = [];
const seen = new Set();
let leftOutPatterns = 0;
let leftOutSubjects = 0;
while (lines.length < count) {
  mode = pick(['', '', 'u', 'v']);
  groupCount = 0;
  names = [];
  nestedQuantifier = false;
  let flags = '';
  for (const f of ['d', 'g', 'i', 'm', 's']) {
    if (chance(f === 'i' ? 0.45 : 0.2)) flags += f;
  }

  flags += mode;
  if (chance(0.2)) flags += 'y';
  const root = genDisjunction(0, false);
  let pattern = root.source;
  let sampler = root;
  if (chance(0.05)) {
    // Duplicate named groups, in two alternatives of a group
    const left = genAlternative(2, false);
    const right = genAlternative(2, false);
    const reference = chance(0.5) ? '\\k<d>' : '';
    pattern = '(?:(?<d>' + left.source + ')|(?<d>' + right.source + '))' + pattern + reference;
    sampler = {
      source: pattern,
      sample: env => {
        const text = pick([left, right]).sample(env);
        return text + root.sample(env) + (reference === '' ? '' : text);
      },
    };
  }

  const key = pattern + '/' + flags;
  if (seen.has(key)) continue;
  seen.add(key);
  if (isLeftOut(pattern, flags)) {
    leftOutPatterns++;
    continue;
  }

  try {
    new RegExp(pattern, flags);
  } catch (e) {
    lines.push(JSON.stringify({ p: regExpCorpusEncode(pattern), f: flags, e: true }));
    continue;
  }

  const start = Date.now();
  const tests = [];
  for (const subject of genSubjects(sampler, flags)) {
    let lastIndex = (flags.includes('g') || flags.includes('y')) && chance(0.3) ? Math.floor(random() * (subject.length + 2)) : 0;

    // V8 is not consistent when lastIndex is inside a surrogate pair under "u" or "v"
    if (mode !== '' && regExpCorpusIsInsidePair(subject, lastIndex)) lastIndex = 0;
    if (regExpCorpusDeviates(pattern, flags, subject, lastIndex)) {
      leftOutSubjects++;
      continue;
    }

    tests.push({ s: regExpCorpusEncode(subject), i: lastIndex, r: runRegExpCorpusSubject(pattern, flags, subject, lastIndex) });
  }

  // A pattern that is slow in V8 would make the test slow in the engine too. The slowest patterns take tens of
  // milliseconds: stop on one that takes seconds instead of leaving it out, so that the output depends only on the seed
  // and the count, not on the speed of the machine
  const elapsed = Date.now() - start;
  if (elapsed > 5000) {
    throw new Error('/' + pattern + '/' + flags + ' takes ' + elapsed + ' ms in V8 with the seed ' + (process.argv[2] || 1) + ': change the seed, or make the generator avoid this pattern');
  }

  if (tests.length === 0) continue;
  lines.push(JSON.stringify({ p: regExpCorpusEncode(pattern), f: flags, t: tests }));
}

const text = lines.join('\n') + '\n';
fs.writeFileSync(output, text);
console.log('wrote ' + lines.length + ' lines to ' + output + ' (left out: ' + leftOutPatterns + ' patterns, ' + leftOutSubjects + ' subjects)');
