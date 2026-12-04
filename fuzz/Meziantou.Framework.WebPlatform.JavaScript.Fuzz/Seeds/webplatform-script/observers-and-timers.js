const log = [];
new MutationObserver(records => log.push(records.length)).observe(document.body, { childList: true, subtree: true, attributes: true });
queueMicrotask(() => log.push('microtask'));
Promise.resolve().then(() => log.push('promise'));
setTimeout(() => { document.body.append('timeout'); log.push('timeout'); }, 5);
const interval = setInterval(() => { log.push('interval'); if (log.length > 6) clearInterval(interval); }, 1);
requestAnimationFrame(t => log.push('raf'));
document.body.setAttribute('data-a', '1');
(async () => { await null; log.push('async'); document.title = log.join(); })();
