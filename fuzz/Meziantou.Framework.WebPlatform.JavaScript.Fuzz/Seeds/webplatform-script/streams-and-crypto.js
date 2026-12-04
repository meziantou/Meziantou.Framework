const data = new Uint8Array(1000).fill(97);
const compressed = new Blob([data]).stream().pipeThrough(new CompressionStream('gzip'));
new Response(compressed.pipeThrough(new DecompressionStream('gzip'))).arrayBuffer().then(buffer => { document.title = buffer.byteLength; });
const random = crypto.getRandomValues(new Uint8Array(16));
crypto.subtle.digest('SHA-256', random).then(hash => { document.title += ':' + hash.byteLength; });
crypto.subtle.generateKey({ name: 'AES-CTR', length: 128 }, false, ['encrypt']).then(key =>
  crypto.subtle.encrypt({ name: 'AES-CTR', counter: new Uint8Array(16), length: 4 }, key, new Uint8Array(32)));
