// Runs the cases of the regular expression corpora (RegExpV8.md). The generators run it in node to record the results,
// and RegExpMatcherTests runs it in the engine to compare them: both sides compute the results with the same code.
'use strict';

// The printable ASCII characters but %, then %XXXX for the other UTF-16 code units (lone surrogates included): the
// JSON readers of .NET reject the lone surrogates
function regExpCorpusEncode(value) {
  let result = '';
  for (let i = 0; i < value.length; i++) {
    const c = value.charCodeAt(i);
    result += c >= 0x20 && c < 0x7F && c !== 0x25 ? value[i] : '%' + c.toString(16).toUpperCase().padStart(4, '0');
  }

  return result;
}

function regExpCorpusDecode(value) {
  return value.replace(/%([0-9A-F]{4})/g, (_, hex) => String.fromCharCode(parseInt(hex, 16)));
}

function regExpCorpusEncodeValue(value) {
  return value === undefined ? null : regExpCorpusEncode(value);
}

// The results of a subject: exec from lastIndex (the index, the captures, the groups, the indices with the "d" flag, and
// lastIndex after the call), split (which runs the matcher in sticky mode at each position) and replace with the "g" flag
// (which advances over the empty matches)
function runRegExpCorpusSubject(pattern, flags, subject, lastIndex) {
  const result = {};
  try {
    const re = new RegExp(pattern, flags);
    re.lastIndex = lastIndex;
    const match = re.exec(subject);
    if (match === null) {
      result.m = null;
    } else {
      result.m = [match.index, ...Array.from(match, regExpCorpusEncodeValue)];
      if (match.groups !== undefined) {
        result.g = Object.keys(match.groups).map(name => [name, regExpCorpusEncodeValue(match.groups[name])]);
      }

      if (match.indices !== undefined) {
        result.d = Array.from(match.indices, pair => pair === undefined ? null : [pair[0], pair[1]]);
      }
    }

    result.li = re.lastIndex;
    result.sp = subject.split(new RegExp(pattern, flags), 20).map(regExpCorpusEncodeValue);
    result.rp = regExpCorpusEncode(subject.replace(new RegExp(pattern, flags.includes('g') ? flags : flags + 'g'), '<$&>'));
  } catch (e) {
    result.x = String(e.name);
  }

  return result;
}

// Compares the results of the corpus (JSON lines) with the results of this engine: returns the number of patterns and
// subjects it checked, and the differences
function checkRegExpCorpus(text) {
  const failures = [];
  let patterns = 0;
  let subjects = 0;
  for (const line of text.split('\n')) {
    if (line.length === 0) {
      continue;
    }

    const expected = JSON.parse(line);
    patterns++;
    const pattern = regExpCorpusDecode(expected.p);
    const description = '/' + expected.p + '/' + expected.f;
    let error = null;
    try {
      new RegExp(pattern, expected.f);
    } catch (e) {
      error = e;
    }

    if (expected.e) {
      if (!(error instanceof SyntaxError)) {
        failures.push(description + ': expected a SyntaxError, got ' + (error === null ? 'no error' : error.name));
      }

      continue;
    }

    if (error !== null) {
      failures.push(description + ': unexpected ' + error.name + ': ' + error.message);
      continue;
    }

    for (const test of expected.t) {
      subjects++;
      const actual = JSON.stringify(runRegExpCorpusSubject(pattern, expected.f, regExpCorpusDecode(test.s), test.i));
      const wanted = JSON.stringify(test.r);
      if (actual !== wanted) {
        failures.push(description + ' on "' + test.s + '" (lastIndex ' + test.i + '): expected ' + wanted + ', got ' + actual);
      }
    }
  }

  return { patterns, subjects, failures };
}

function regExpCorpusIsHighSurrogate(c) { return c >= 0xD800 && c <= 0xDBFF; }
function regExpCorpusIsLowSurrogate(c) { return c >= 0xDC00 && c <= 0xDFFF; }

// Whether the index is between the two code units of a surrogate pair
function regExpCorpusIsInsidePair(text, index) {
  return index > 0 && index < text.length && regExpCorpusIsHighSurrogate(text.charCodeAt(index - 1)) && regExpCorpusIsLowSurrogate(text.charCodeAt(index));
}

// AdvanceStringIndex
function regExpCorpusAdvance(text, index, unicode) {
  return unicode && regExpCorpusIsInsidePair(text, index + 1) ? index + 2 : index + 1;
}

// RegExp.prototype[Symbol.split] and [Symbol.replace] of the specification, on the exec of V8: when V8's split or replace
// differ, V8 tried a position inside a surrogate pair (RegExpV8.md)
function regExpCorpusSplit(pattern, flags, subject, limit) {
  const unicode = /[uv]/.test(flags);
  const splitter = new RegExp(pattern, flags.includes('y') ? flags : flags + 'y');
  const parts = [];
  if (subject.length === 0) {
    splitter.lastIndex = 0;
    return splitter.exec(subject) === null ? [subject] : parts;
  }

  let p = 0;
  let q = 0;
  while (q < subject.length) {
    splitter.lastIndex = q;
    const z = splitter.exec(subject);
    const e = z === null ? -1 : Math.min(splitter.lastIndex, subject.length);
    if (z === null || e === p) {
      q = regExpCorpusAdvance(subject, q, unicode);
      continue;
    }

    parts.push(subject.substring(p, q));
    if (parts.length === limit) return parts;
    p = e;
    for (let i = 1; i < z.length; i++) {
      parts.push(z[i]);
      if (parts.length === limit) return parts;
    }

    q = p;
  }

  parts.push(subject.substring(p));
  return parts;
}

function regExpCorpusReplace(pattern, flags, subject) {
  const unicode = /[uv]/.test(flags);
  const re = new RegExp(pattern, flags.includes('g') ? flags : flags + 'g');
  const matches = [];
  let match;
  while ((match = re.exec(subject)) !== null) {
    matches.push(match);
    if (match[0] === '') re.lastIndex = regExpCorpusAdvance(subject, re.lastIndex, unicode);
  }

  let result = '';
  let next = 0;
  for (const m of matches) {
    if (m.index >= next) {
      result += subject.substring(next, m.index) + '<' + m[0] + '>';
      next = m.index + m[0].length;
    }
  }

  return result + subject.substring(next);
}

// Whether V8 gives a result the specification does not (RegExpV8.md): the generators leave these subjects out
function regExpCorpusDeviates(pattern, flags, subject, lastIndex) {
  const unicode = /[uv]/.test(flags);
  if (unicode) {
    // The matches that start or end inside a surrogate pair, from exec and from the global matches
    const re = new RegExp(pattern, flags);
    re.lastIndex = lastIndex;
    const first = re.exec(subject);
    if (first !== null && (regExpCorpusIsInsidePair(subject, first.index) || regExpCorpusIsInsidePair(subject, first.index + first[0].length))) return true;

    const global = new RegExp(pattern, flags.includes('g') ? flags : flags + 'g');
    for (const m of subject.matchAll(global)) {
      if (regExpCorpusIsInsidePair(subject, m.index) || regExpCorpusIsInsidePair(subject, m.index + m[0].length)) return true;
    }
  }

  const split = JSON.stringify(subject.split(new RegExp(pattern, flags), 20));
  if (split !== JSON.stringify(regExpCorpusSplit(pattern, flags, subject, 20))) return true;

  const replaced = subject.replace(new RegExp(pattern, flags.includes('g') ? flags : flags + 'g'), '<$&>');
  return replaced !== regExpCorpusReplace(pattern, flags, subject);
}

if (typeof module === 'object') {
  module.exports = { regExpCorpusEncode, regExpCorpusDecode, regExpCorpusDeviates, regExpCorpusIsInsidePair, runRegExpCorpusSubject, checkRegExpCorpus };
}
