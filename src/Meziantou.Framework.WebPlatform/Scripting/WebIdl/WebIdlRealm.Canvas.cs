using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.Scripting.Generated;

namespace Meziantou.Framework.WebPlatform.Scripting;

// The options of getContext are an any value, which the canvas converts itself depending on the type of the context. As in
// the browsers, a value that is not an object (a number, a string, a symbol...) gives the default settings.
public sealed partial class WebIdlRealm<TAdapter, TValue>
{
    CanvasRenderingContext2DSettings IScriptValueOperations.ToCanvasRenderingContext2DSettings(object? value)
    {
        if (!TryGetScriptValue(value, out var jsValue))
            return DotNetScriptValueOperations.Instance.ToCanvasRenderingContext2DSettings(value);

        return Adapter.IsObject(jsValue) ? WebIdlHelpers<TAdapter, TValue>.ToDictionary_Dom_CanvasRenderingContext2DSettings(this, jsValue) : new CanvasRenderingContext2DSettings();
    }

    WebGLContextAttributes IScriptValueOperations.ToWebGLContextAttributes(object? value)
    {
        if (!TryGetScriptValue(value, out var jsValue))
            return DotNetScriptValueOperations.Instance.ToWebGLContextAttributes(value);

        return Adapter.IsObject(jsValue) ? WebIdlHelpers<TAdapter, TValue>.ToDictionary_Dom_WebGLContextAttributes(this, jsValue) : new WebGLContextAttributes();
    }
}
