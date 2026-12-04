try { document.createElement('1'); } catch (e) { document.title = e.name; }
try { document.querySelector('##'); } catch (e) { document.title += e.name; }
const deep = n => n === 0 ? 0 : 1 + deep(n - 1);
try { deep(100000); } catch (e) { document.title += e.name; }
new Promise((_, reject) => reject(new Error('unhandled')));
throw new TypeError('uncaught');
