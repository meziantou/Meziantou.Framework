using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.Dom;
using Meziantou.Framework.WebPlatform.JavaScript;

namespace Meziantou.AspNetCore.Testing.Components.Internals;

/// <summary>A script engine whose windows can call the JavaScript interop of .NET (<c>__mfBlazorHost</c>).</summary>
internal sealed class ComponentScriptEngine(JavaScriptScriptEngineOptions? options) : JavaScriptScriptEngine(options)
{
    public PageJSRuntime? Runtime { get; set; }

    protected override void OnRealmCreated(GlobalScope global, JsObject globalObject)
    {
        var realm = Engine.CurrentRealm!;
        var host = realm.CreateObject();
        host.SetProperty("endInvokeJS", realm.CreateFunction("endInvokeJS", 1, (_, arguments) =>
        {
            Runtime?.OnEndInvokeJS(arguments[0].AsString());
            return JsValue.Undefined;
        }));
        host.SetProperty("beginInvokeDotNet", realm.CreateFunction("beginInvokeDotNet", 5, (_, arguments) =>
        {
            Runtime?.OnBeginInvokeDotNet(
                callId: arguments[0].AsString(),
                assemblyName: arguments[1].IsString ? arguments[1].AsString() : null,
                methodIdentifier: arguments[2].AsString(),
                dotNetObjectId: (long)arguments[3].AsNumber(),
                argsJson: arguments[4].AsString());
            return JsValue.Undefined;
        }));
        host.SetProperty("createCallId", realm.CreateFunction("createCallId", 0, (_, _) => Runtime is null ? JsValue.Undefined : Runtime.CreateCallId()));
        host.SetProperty("sendByteArray", realm.CreateFunction("sendByteArray", 2, (_, arguments) =>
        {
            if (JsBinaryData.TryGetBufferSource(arguments[1], out var _, out var _, out var bytes))
            {
                Runtime?.OnReceiveByteArray((int)arguments[0].AsNumber(), bytes.ToArray());
            }

            return JsValue.Undefined;
        }));
        host.SetProperty("takeByteArray", realm.CreateFunction("takeByteArray", 1, (_, arguments) =>
        {
            if (Runtime?.TakeByteArray((int)arguments[0].AsNumber()) is not { } bytes)
                return JsValue.Undefined;

            return realm.CreateBufferView(JsBufferKind.Uint8Array, realm.CreateArrayBuffer(bytes.AsSpan()), 0, bytes.Length);
        }));
        globalObject.SetProperty("__mfBlazorHost", host);
    }
}
