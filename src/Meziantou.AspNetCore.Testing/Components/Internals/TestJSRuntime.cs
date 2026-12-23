using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Meziantou.Framework.WebPlatform.Dom;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>
/// The <see cref="IJSRuntime"/> of the components: the calls set up in <see cref="ComponentJSInterop"/>, then the functions
/// of Blazor implemented by the test host, then the functions of the page when it runs JavaScript.
/// </summary>
internal sealed class TestJSRuntime(ComponentJSInterop interop, PageJSRuntime page, BlazorScriptFunctions blazorFunctions, EventLoopDispatcher dispatcher) : IJSRuntime
{
    private const DynamicallyAccessedMemberTypes JsonSerialized = DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties;

    public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, object?[]? args)
        => InvokeAsync<TValue>(identifier, CancellationToken.None, args);

    public ValueTask<TValue> InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        var invocation = new JSInvocation(identifier, args ?? [], typeof(TValue));
        if (!interop.HasHandler(identifier) && blazorFunctions.IsSupported(identifier))
        {
            interop.Record(invocation);

            // As the runtimes of ASP.NET Core, do not call the function when the call is already cancelled
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<TValue>(cancellationToken);

            return InvokeBlazorFunctionAsync<TValue>(invocation, cancellationToken);
        }

        return InvokeCoreAsync(invocation, () => page.InvokeAsync<TValue>(identifier, cancellationToken, args));
    }

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, object?[]? args)
        => InvokeConstructorAsync(identifier, CancellationToken.None, args);

    public ValueTask<IJSObjectReference> InvokeConstructorAsync(string identifier, CancellationToken cancellationToken, object?[]? args)
        => InvokeCoreAsync(new JSInvocation(identifier, args ?? [], typeof(IJSObjectReference)) { CallType = JSCallType.ConstructorCall }, () => page.InvokeConstructorAsync(identifier, cancellationToken, args));

    public ValueTask<TValue> GetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier)
        => GetValueAsync<TValue>(identifier, CancellationToken.None);

    public ValueTask<TValue> GetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, CancellationToken cancellationToken)
        => InvokeCoreAsync(new JSInvocation(identifier, [], typeof(TValue)) { CallType = JSCallType.GetValue }, () => page.GetValueAsync<TValue>(identifier, cancellationToken));

    public ValueTask SetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, TValue value)
        => SetValueAsync(identifier, value, CancellationToken.None);

    public async ValueTask SetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, TValue value, CancellationToken cancellationToken)
    {
        // The result of a handler is ignored: the type of the result is the type of the value for the interop only
        await InvokeCoreAsync<object?>(new JSInvocation(identifier, [value], typeof(object)) { CallType = JSCallType.SetValue }, async () =>
        {
            await page.SetValueAsync(identifier, value, cancellationToken).ConfigureAwait(true);
            return null;
        }).ConfigureAwait(true);
    }

    public Element? GetElement(ElementReference reference) => blazorFunctions.GetElement(reference);

    private ValueTask<TValue> InvokeCoreAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(JSInvocation invocation, Func<ValueTask<TValue>> invokePage)
    {
        interop.Record(invocation);
        if (interop.TryGetHandler(invocation.Identifier, out var handler))
            return ValueTask.FromResult(ConvertResult<TValue>(handler(invocation)));

        if (page.IsJavaScriptEnabled)
            return invokePage();

        if (interop.Mode is JSInteropMode.Strict)
            return ValueTask.FromException<TValue>(new UnplannedJSInvocationException(invocation));

        return ValueTask.FromResult(default(TValue)!);
    }

    private async ValueTask<TValue> InvokeBlazorFunctionAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(JSInvocation invocation, CancellationToken cancellationToken)
    {
        // The functions use the DOM
        var result = await dispatcher.InvokeAsync(() => blazorFunctions.InvokeAsync(invocation)).WaitAsync(cancellationToken).ConfigureAwait(true);
        return ConvertResult<TValue>(result);
    }

    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The results are converted to the types the components expect")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The results are converted to the types the components expect")]
    private static TValue ConvertResult<TValue>(object? result)
    {
        if (result is null)
            return default!;

        if (result is TValue value)
            return value;

        // Convert the result as the JSON interop does
        return JsonSerializer.Deserialize<TValue>(JsonSerializer.Serialize(result, result.GetType(), JsonSerializerOptions.Web), JsonSerializerOptions.Web)!;
    }
}
