document.open();
document.write('<p id=w>written</p><script>document.title = document.getElementById("w").textContent<\/script>');
document.close();
history.pushState({ a: 1 }, '', '?x');
location.hash = '#y';
navigation.navigate('#z').finished.catch(() => {});
