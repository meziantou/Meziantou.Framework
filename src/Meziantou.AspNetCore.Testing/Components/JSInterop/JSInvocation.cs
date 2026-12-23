using Microsoft.JSInterop;
using Microsoft.JSInterop.Infrastructure;

namespace Meziantou.AspNetCore.Testing.Components.JSInterop;

/// <summary>A call of a JavaScript function by a component, or the use of a property (<see cref="CallType"/>).</summary>
/// <param name="Identifier">The identifier of the function, the constructor or the property.</param>
/// <param name="Arguments">The arguments, as the component passed them (an <c>ElementReference</c> is resolved with <see cref="ComponentTestHost.GetElement"/>).</param>
/// <param name="ResultType">The type of the result the component expects (<see cref="object"/> for a call without result).</param>
public sealed record JSInvocation(string Identifier, IReadOnlyList<object?> Arguments, Type ResultType)
{
    /// <summary>Gets what the component does: call a function, call a constructor, or get or set a property.</summary>
    public JSCallType CallType { get; init; } = JSCallType.FunctionCall;

    /// <summary>Gets the object whose member is used, or null for a member of the global object.</summary>
    public IJSObjectReference? Target { get; init; }
}
