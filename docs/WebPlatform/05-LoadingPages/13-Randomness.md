---
title: Randomness
description: Give the pages a seeded random number generator so that CSS random(), Math.random() and the WebAssembly modules that use it give the same results on every run.
---

A page that uses random values renders differently each time it is loaded: a CSS `random()` gives another size, a script
that calls `Math.random()` takes another path. Set
[BrowsingContextOptions.Random](cref:Meziantou.Framework.WebPlatform.Dom.BrowsingContextOptions.Random) to a seeded
generator to get the same values on every run, for instance to compare screenshots in tests:

<!-- ref:../../../tests/Meziantou.Framework.WebPlatform.Tests/JavaScript/JavaScriptScriptEngineTests.cs;region=WebPlatform_Random;format=md-fenced-code-block;dedent=true -->
```csharp
static string GetRandomValues(int seed)
{
    using var engine = new JavaScriptScriptEngine();
    using var context = new BrowsingContext(new BrowsingContextOptions
    {
        ScriptEngine = engine,
        Random = new Random(seed), // CSS random(), Math.random()... but not the cryptography APIs
    });

    var document = context.Navigate("https://example.com/", _ => """
        <style>#box { width: random(10px, 100px) }</style>
        <div id=box></div>
        <script>document.title = Math.random();</script>
        """);
    context.EventLoop.RunUntilIdle();
    return document.Title + " " + context.Window.GetComputedStyle(document.GetElementById("box")!).Width;
}

// The same seed gives the same values on every run
Assert.Equal(GetRandomValues(42), GetRandomValues(42));
```
<!-- endref -->

The default is null: the pages use `Random.Shared`.

## What the generator controls

| Random values | Source |
| --- | --- |
| The CSS `random()` and `random-item()` functions | The random base value of each caching key, drawn when a style first needs it |
| `Math.random()` | The windows and the workers of the browsing context, with [JavaScriptScriptEngine](cref:Meziantou.Framework.WebPlatform.JavaScript.JavaScriptScriptEngine) |
| WebAssembly | A module has no random source of its own: it imports one from JavaScript, such as `Math.random` |
| `performance.measureUserAgentSpecificMemory()` | The order of the entries of the result |
| The Event Timing API | The first `interactionId` of a window |
| Network Error Logging | The sampling of the reports (`success_fraction`, `failure_fraction`) |

The values are drawn in the order the page asks for them: the same page, loaded with a generator of the same seed, gets
the same values. The generator is called under a lock on the instance, as the workers run on their own threads: a page
whose workers call `Math.random()` at the same time as the window gets the values of one sequence, in an order that
depends on the threads. Give each browsing context its own generator; a generator shared by several browsing contexts
gives values that depend on the order in which they are loaded.

## What it does not control

The cryptography APIs always use a cryptographically secure generator, whatever the options:
`crypto.getRandomValues()`, `crypto.randomUUID()` and the keys, initialization vectors and salts of `crypto.subtle`. So do
the values that protect the user or the connections: the keys of the WebSocket handshakes, the boundaries of the
`multipart/form-data` bodies, the identifiers of the WebRTC connections, the identifiers of the media devices and the
credentials of WebAuthn.

A WebAssembly module that gets its randomness from `crypto.getRandomValues()`, as most compilers do (Emscripten, .NET),
is not controlled either. Give it a JavaScript import that calls `Math.random()` instead when its results must be
reproducible.

The clock of the pages is another source of variation: see [Time and the event loop](07-TimeAndTheEventLoop.md) to
control it with a fake time provider.
