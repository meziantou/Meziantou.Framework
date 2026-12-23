using Meziantou.AspNetCore.Testing.TestApp;

// A small application: HTML pages, a form that sets a cookie and redirects, a JSON endpoint called by a script
var builder = WebApplication.CreateBuilder(args);
builder.Services.AddSingleton<GreetingService>();
var app = builder.Build();

app.MapGet("/", () => Html("Home", """
    <h1>Home</h1>
    <a href="/sign-in">Sign in</a>
    """));
app.MapGet("/sign-in", () => Html("Sign in", """
    <form method="post" action="/sign-in">
      <label for="name">Name</label>
      <input id="name" name="name">
      <button type="submit">Sign in</button>
    </form>
    """));
app.MapPost("/sign-in", async (HttpContext context) =>
{
    var form = await context.Request.ReadFormAsync();
    context.Response.Cookies.Append("user", form["name"].ToString());
    return Results.Redirect("/profile");
});
app.MapGet("/profile", (HttpContext context, GreetingService greeting) => Html("Profile", $"<p id=greeting>{System.Net.WebUtility.HtmlEncode(greeting.Greet(context.Request.Cookies["user"] ?? ""))}</p>"));
app.MapGet("/api/count", () => Results.Json(new { value = 42 }));
app.MapGet("/client", () => Html("Client", """
    <button id="load">Load</button>
    <output></output>
    <script>
      document.getElementById('load').addEventListener('click', async () => {
        const response = await fetch('/api/count');
        const data = await response.json();
        document.querySelector('output').textContent = 'Count: ' + data.value;
      });
    </script>
    """));
app.MapGet("/clock", () => Html("Clock", """
    <output></output>
    <script>
      const now = new Date();
      document.querySelector('output').textContent = now.toISOString() + ' ' + now.getTimezoneOffset();
    </script>
    """));
app.MapGet("/wasm", () => Html("WebAssembly", """
    <output></output>
    <script>
      const output = document.querySelector('output');
      if (typeof WebAssembly === 'undefined') {
        output.textContent = 'WebAssembly is not defined';
      } else {
        // (module (func (export "add") (param i32 i32) (result i32) local.get 0 local.get 1 i32.add))
        const bytes = new Uint8Array([0, 97, 115, 109, 1, 0, 0, 0, 1, 7, 1, 96, 2, 127, 127, 1, 127, 3, 2, 1, 0, 7, 7, 1, 3, 97, 100, 100, 0, 0, 10, 9, 1, 7, 0, 32, 0, 32, 1, 106, 11]);
        WebAssembly.instantiate(bytes).then(({ instance }) => output.textContent = '2 + 3 = ' + instance.exports.add(2, 3));
      }
    </script>
    """));
app.MapGet("/secure", (HttpContext context) =>
{
    // The policy blocks the inline script; the script of the application copies and pastes a text
    context.Response.Headers.ContentSecurityPolicy = "script-src 'self'";
    return Html("Secure", """
        <button id="copy">Copy</button>
        <button id="paste">Paste</button>
        <output></output>
        <script>document.title = 'Inline';</script>
        <script src="/secure.js"></script>
        """);
});
app.MapGet("/secure.js", () => Results.Text("""
    document.getElementById('copy').addEventListener('click', () => navigator.clipboard.writeText('Copied text'));
    document.getElementById('paste').addEventListener('click', async () => document.querySelector('output').textContent = await navigator.clipboard.readText());
    """, "text/javascript"));
app.MapGet("/dialogs", () => Html("Dialogs", """
    <ul><li id="item">Report.pdf</li></ul>
    <button id="delete">Delete</button>
    <button id="rename">Rename</button>
    <button id="save">Save</button>
    <a href="/">Home</a>
    <output></output>
    <script>
      const item = document.getElementById('item');
      const output = document.querySelector('output');
      document.getElementById('delete').addEventListener('click', () => {
        if (confirm('Delete ' + item.textContent + '?')) {
          item.remove();
          alert('Deleted');
        } else {
          output.textContent = 'Kept';
        }
      });
      document.getElementById('rename').addEventListener('click', () => {
        const name = prompt('New name', item.textContent);
        if (name !== null)
          item.textContent = name;
      });

      document.getElementById('save').addEventListener('click', () => setTimeout(() => alert('Saved'), 100));

      // Unsaved changes: leaving the page asks for a confirmation (once the user interacted with the page)
      addEventListener('beforeunload', e => e.preventDefault());
    </script>
    """));

app.MapGet("/throw", string () => throw new InvalidOperationException("The application failed"));
app.MapGet("/server-error", () => Results.Content("<!DOCTYPE html><h1>Server error</h1>", "text/html", statusCode: 500));
app.MapGet("/external", () => Html("External", """
    <output></output>
    <script>
      const load = src => new Promise(resolve => {
        const script = document.createElement('script');
        script.onload = () => resolve('script loaded');
        script.onerror = () => resolve('script failed');
        script.src = src;
        document.head.append(script);
      });
      Promise.all([
        fetch('https://external.example/api/count').then(() => 'fetch succeeded', () => 'fetch failed'),
        load('https://cdn.example/secure.js'),
      ]).then(results => document.querySelector('output').textContent = results.join(', '));
    </script>
    """));

app.Run();

static IResult Html(string title, string body)
    => Results.Content($"<!DOCTYPE html><html><head><title>{title}</title></head><body>{body}</body></html>", "text/html; charset=utf-8");
