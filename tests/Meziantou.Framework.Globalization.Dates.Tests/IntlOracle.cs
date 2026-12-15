using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Globalization.Tests;

/// <summary>Evaluates the Intl objects of Meziantou.Framework.JavaScriptEngine, which use the same CLDR data and pass test262.</summary>
internal static class IntlOracle
{
    public static string Evaluate(string code)
    {
        using var engine = new JsEngine();
        var realm = engine.CreateRealm();
        return realm.Execute(code).AsString();
    }
}
