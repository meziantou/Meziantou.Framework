namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>
/// The built-in functions whose last step is the call of a function they receive. The interpreter runs this call itself, so
/// that a recursion through them does not use the .NET stack (JsInterpreter.ForwardCall).
/// </summary>
internal enum CallForwarding : byte
{
    None,

    /// <summary>Function.prototype.call</summary>
    FunctionCall,

    /// <summary>Function.prototype.apply</summary>
    FunctionApply,

    /// <summary>Reflect.apply</summary>
    ReflectApply,
}
