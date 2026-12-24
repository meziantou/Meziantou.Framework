---
title: JavaScript interop
description: Set up the results of the JavaScript calls of the components, or run the scripts of the page.
---

By default, the page runs no JavaScript: set up the calls of the components with [JSInterop](cref:Meziantou.AspNetCore.Testing.Components.ComponentTestHost.JSInterop), and check the calls they made:

<!-- ref:../../../tests/Meziantou.AspNetCore.Testing.Tests/ComponentTestHostTests.cs;region=ComponentTestHost_JSInterop;format=md-fenced-code-block;dedent=true -->
```csharp
await using var host = new ComponentTestHost();
host.JSInterop.Setup("getGreeting", invocation => "Hello " + invocation.Arguments[1]);
var component = await host.RenderAsync<FocusInput>();

await component.GetByRole("button", "Focus").ClickAsync();
Assert.Same(component.Find("#focus-target"), host.Document.ActiveElement);

await component.GetByRole("button", "Call JS").ClickAsync();
Assert.Equal("Hello Ada", component.Find("#result").TextContent);

var invocation = Assert.Single(host.JSInterop.GetInvocations("getGreeting"));
Assert.Same(component.Find("#focus-target"), host.GetElement((ElementReference)invocation.Arguments[0]!));
```
<!-- endref -->

A call that is not set up returns the default value of its type, or throws an [UnplannedJSInvocationException](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.UnplannedJSInvocationException) in [JSInteropMode.Strict](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.JSInteropMode.Strict).

The invocations have the function they call ([Identifier](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.JSInvocation.Identifier)), and [CallType](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.JSInvocation.CallType) tells whether it is a function call, a constructor (`InvokeConstructorAsync`), or a property that is read or set (`GetValueAsync`, `SetValueAsync`). [Setup](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.ComponentJSInterop.Setup) sets the results of all of them. For a function of an `IJSObjectReference`, [Target](cref:Meziantou.AspNetCore.Testing.Components.JSInterop.JSInvocation.Target) is the object.

## Built-in components of Blazor

The components of Blazor that need JavaScript work without set up, whether the page runs JavaScript or not:

| Component | Behavior in the test |
| --- | --- |
| `ElementReference.FocusAsync()`, `FocusOnNavigate` | Focus the element. As in a browser, the call fails for an element that cannot have the focus method |
| `InputFile` | Gives the selected files to the component: see [Select files](04-UserInput.md#select-files) |
| `Virtualize` | Renders the items of the viewport, computed by the layout of the page, and the next ones when the page scrolls |
| `NavigationLock` | Prevents the navigations, and confirms the external ones |
| `PageTitle`, `HeadContent` | Change the `head` of the page. Render `HeadOutlet` too |

`Virtualize` renders the items in the next frames of the page. `RenderAsync` waits for the first items, unless the host has its own `TimeProvider`: the next frame then comes when the test advances the clock. The host does not wait for the next items or for the `ItemsProvider`: after a scroll, wait for the items with an assertion of `Expect`.

## Run the scripts of the page

With [EnableJavaScript](cref:Meziantou.AspNetCore.Testing.Components.ComponentTestHostOptions.EnableJavaScript), the page runs its scripts, and the calls that are not set up call its functions. The element references are the elements of the page, the `IJSObjectReference` results and the `import()` of the JavaScript modules work, and the scripts call the .NET methods of a `DotNetObjectReference` with `invokeMethodAsync()`. The byte arrays, the streams (`IJSStreamReference`, `DotNetStreamReference`), the constructors and the properties work too:

<!-- ref:../../../tests/Meziantou.AspNetCore.Testing.Tests/ComponentTestHostTests.cs;region=ComponentTestHost_PageJavaScript;format=md-fenced-code-block;dedent=true -->
```csharp
await using var host = new ComponentTestHost(new ComponentTestHostOptions
{
    EnableJavaScript = true,
    HostPage = """
        <!DOCTYPE html>
        <html>
        <head>
        <script>
          window.getGreeting = async (element, name) => element.id + ': Hello ' + name;
        </script>
        </head>
        <body></body>
        </html>
        """,
});
var component = await host.RenderAsync<FocusInput>();

await component.GetByRole("button", "Call JS").ClickAsync();
Assert.Equal("focus-target: Hello Ada", component.Find("#result").TextContent);
```
<!-- endref -->

The actions do not wait for the .NET methods that the scripts call: wait for their result with an assertion of `Expect`. An exception of a script is a `JSException` in the component.

The synchronous interop (`IJSInProcessRuntime`, `invokeMethod()`) and the functions of the `Blazor` object that applications call (`Blazor.start()`, `Blazor.navigateTo()`...) are not available: test these with the pages of the application, as in [Blazor applications](09-BlazorApplications.md).

The scripts run in the process of the tests: only load scripts you trust.
