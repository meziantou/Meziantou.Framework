using System.Diagnostics.CodeAnalysis;

namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The error that a built-in function returns instead of throwing a <see cref="JsException"/> (see
/// <see cref="ThrowHelper.ReturnTypeError"/>). It is never visible to the code: <see cref="JsObject.Call"/> and
/// <see cref="JsObject.Construct"/> throw it, and the interpreter, which calls <see cref="JsObject.CallCompletion"/> and
/// <see cref="JsObject.ConstructCompletion"/>, handles it as a throw statement, without the cost of a .NET exception.
/// </summary>
internal sealed class ThrowCompletion(JsValue error, JsSourceLocation? location) : JsCell(JsValueKind.Undefined)
{
    /// <summary>Gets the thrown value.</summary>
    public JsValue Error { get; } = error;

    /// <summary>Gets the position of the code that was running when the error was created.</summary>
    public JsSourceLocation? Location { get; } = location;

    /// <summary>Throws the error of a completion; does nothing for the other values.</summary>
    public static void ThrowIfError(JsValue result)
    {
        if (result.Cell is ThrowCompletion completion)
        {
            Throw(completion);
        }
    }

    [DoesNotReturn]
    private static void Throw(ThrowCompletion completion) => throw new JsException(completion.Error, completion.Location);
}
