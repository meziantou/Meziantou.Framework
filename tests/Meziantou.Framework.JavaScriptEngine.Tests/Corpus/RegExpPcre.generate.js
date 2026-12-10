// Extracts the patterns and the subjects of the test suite of PCRE, as V8 ported them to JavaScript, runs them in V8,
// and writes the results as JSON lines (RegExpPcre.md). The port is downloaded at a pinned commit and read as text: it
// is not executed.
// Usage: node --regexp-interpret-all RegExpPcre.generate.js <output>
// It also writes RegExpPcre.LICENSE.txt next to the output, from the license in the header of the port.
'use strict';
const crypto = require('crypto');
const fs = require('fs');
const path = require('path');
const { regExpCorpusEncode, regExpCorpusDeviates, runRegExpCorpusSubject } = require('./RegExpV8.run.js');

const commit = '721f94ad99815e40a5989628273996a61b122747';
const url = 'https://raw.githubusercontent.com/v8/v8/' + commit + '/test/mjsunit/third_party/regexp-pcre/regexp-pcre.js';
const sha256 = 'ef8e3b495c191bdacfa1e67ef7bb7b70f7ac713c932a008960d83c9d35ed8dbc';
const output = process.argv[2] || 'RegExpPcre.jsonl';

// The escapes of the string literals of the port: \xHH, \uHHHH, the octal escapes and the single-character escapes
function decodeStringLiteral(text) {
  return text.replace(/\\(x[0-9a-fA-F]{2}|u[0-9a-fA-F]{4}|[0-7]{1,3}|.)/g, (_, escape) => {
    if (escape[0] === 'x' || escape[0] === 'u') return String.fromCharCode(parseInt(escape.slice(1), 16));
    if (/^[0-7]+$/.test(escape)) return String.fromCharCode(parseInt(escape, 8));
    return { n: '\n', r: '\r', t: '\t', b: '\b', f: '\f', v: '\v' }[escape] ?? escape;
  });
}

async function main() {
  const response = await fetch(url);
  if (!response.ok) throw new Error('Cannot download ' + url + ': ' + response.status);
  const bytes = Buffer.from(await response.arrayBuffer());
  const hash = crypto.createHash('sha256').update(bytes).digest('hex');
  if (hash !== sha256) throw new Error('Unexpected SHA-256 of ' + url + ': ' + hash);

  const source = bytes.toString('utf8');
  writeLicense(source);

  // res[N] = /pattern/flags; then res[N].exec("subject") in the assertions
  const patterns = new Map();
  for (const m of source.matchAll(/^res\[(\d+)\] = \/(.*)\/([a-z]*);$/gm)) {
    patterns.set(m[1], { pattern: m[2], flags: m[3], subjects: [] });
  }

  for (const m of source.matchAll(/res\[(\d+)\]\.exec\("((?:[^"\\]|\\.)*)"/g)) {
    patterns.get(m[1]).subjects.push(decodeStringLiteral(m[2]));
  }

  // The same pattern can be tested several times: one line per pattern, with the subjects of all its tests
  const merged = new Map();
  for (const { pattern, flags, subjects } of patterns.values()) {
    const key = pattern + '/' + flags;
    const entry = merged.get(key) ?? { pattern, flags, subjects: [] };
    for (const subject of subjects) {
      if (!entry.subjects.includes(subject)) entry.subjects.push(subject);
    }

    merged.set(key, entry);
  }

  const lines = [];
  let leftOutSubjects = 0;
  for (const { pattern, flags, subjects } of merged.values()) {
    try {
      new RegExp(pattern, flags);
    } catch (e) {
      lines.push(JSON.stringify({ p: regExpCorpusEncode(pattern), f: flags, e: true }));
      continue;
    }

    const tests = [];
    for (const subject of subjects) {
      if (regExpCorpusDeviates(pattern, flags, subject, 0)) {
        leftOutSubjects++;
        continue;
      }

      tests.push({ s: regExpCorpusEncode(subject), i: 0, r: runRegExpCorpusSubject(pattern, flags, subject, 0) });
    }

    lines.push(JSON.stringify({ p: regExpCorpusEncode(pattern), f: flags, t: tests }));
  }

  const text = lines.join('\n') + '\n';
  fs.writeFileSync(output, text);
  console.log('wrote ' + lines.length + ' lines to ' + output + ' (left out: ' + leftOutSubjects + ' subjects)');
}

function writeLicense(source) {
  const start = source.indexOf('// PCRE LICENCE');
  const end = source.indexOf('// End', start);
  if (start < 0 || end < 0) throw new Error('Cannot find the license in the header of ' + url);
  const license = source.slice(start, end).trimEnd().split('\n').map(line => line.replace(/^\/\/ ?/, '').trimEnd()).join('\n').trimEnd();
  const text = 'The file `RegExpPcre.jsonl` in this directory holds the patterns and the subjects of the test suite of PCRE, as\n' +
    'V8 ported them to JavaScript, at commit ' + commit + ':\n\n' +
    '  https://github.com/v8/v8/blob/' + commit + '/test/mjsunit/third_party/regexp-pcre/regexp-pcre.js\n\n' +
    'RegExpPcre.generate.js extracts them; the results come from V8 (RegExpPcre.md). The port is covered by the following\n' +
    'license, reproduced from its header:\n\n---\n\n' + license + '\n';
  fs.writeFileSync(path.join(path.dirname(path.resolve(output)), 'RegExpPcre.LICENSE.txt'), text);
}

main().catch(e => {
  console.error(e);
  process.exitCode = 1;
});
