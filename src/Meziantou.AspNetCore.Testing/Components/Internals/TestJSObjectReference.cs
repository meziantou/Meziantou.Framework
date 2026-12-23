using System.Diagnostics.CodeAnalysis;
using Meziantou.AspNetCore.Testing.Components.JSInterop;
using Microsoft.JSInterop;
using Microsoft.JSInterop.Implementation;
using Microsoft.JSInterop.Infrastructure;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>An object of the page, whose calls are recorded in <see cref="ComponentJSInterop.Invocations"/>.</summary>
internal sealed class TestJSObjectReference(JSRuntime runtime, long id, ComponentJSInterop interop) : JSObjectReference(runtime, id), IJSObjectReference
{
    private const DynamicallyAccessedMemberTypes JsonSerialized = DynamicallyAccessedMemberTypes.PublicConstructors | DynamicallyAccessedMemberTypes.PublicFields | DynamicallyAccessedMemberTypes.PublicProperties;

    internal long ObjectId => Id;

    ValueTask<TValue> IJSObjectReference.InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, object?[]? args)
    {
        Record(identifier, args, typeof(TValue), JSCallType.FunctionCall);
        return InvokeAsync<TValue>(identifier, args);
    }

    ValueTask<TValue> IJSObjectReference.InvokeAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        Record(identifier, args, typeof(TValue), JSCallType.FunctionCall);
        return InvokeAsync<TValue>(identifier, cancellationToken, args);
    }

    ValueTask<IJSObjectReference> IJSObjectReference.InvokeConstructorAsync(string identifier, object?[]? args)
    {
        Record(identifier, args, typeof(IJSObjectReference), JSCallType.ConstructorCall);
        return InvokeConstructorAsync(identifier, args);
    }

    ValueTask<IJSObjectReference> IJSObjectReference.InvokeConstructorAsync(string identifier, CancellationToken cancellationToken, object?[]? args)
    {
        Record(identifier, args, typeof(IJSObjectReference), JSCallType.ConstructorCall);
        return InvokeConstructorAsync(identifier, cancellationToken, args);
    }

    ValueTask<TValue> IJSObjectReference.GetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier)
    {
        Record(identifier, arguments: null, typeof(TValue), JSCallType.GetValue);
        return GetValueAsync<TValue>(identifier);
    }

    ValueTask<TValue> IJSObjectReference.GetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, CancellationToken cancellationToken)
    {
        Record(identifier, arguments: null, typeof(TValue), JSCallType.GetValue);
        return GetValueAsync<TValue>(identifier, cancellationToken);
    }

    ValueTask IJSObjectReference.SetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, TValue value)
    {
        Record(identifier, [value], typeof(TValue), JSCallType.SetValue);
        return SetValueAsync(identifier, value);
    }

    ValueTask IJSObjectReference.SetValueAsync<[DynamicallyAccessedMembers(JsonSerialized)] TValue>(string identifier, TValue value, CancellationToken cancellationToken)
    {
        Record(identifier, [value], typeof(TValue), JSCallType.SetValue);
        return SetValueAsync(identifier, value, cancellationToken);
    }

    private void Record(string identifier, object?[]? arguments, Type resultType, JSCallType callType)
        => interop.Record(new JSInvocation(identifier, arguments ?? [], resultType) { CallType = callType, Target = this });
}
