using Meziantou.Framework.JavaScriptEngine;
using Meziantou.Framework.WebPlatform.JavaScript;

namespace Meziantou.Framework.WebPlatform.DevTools.Runtime;

/// <summary>
/// The scripts evaluated by the clients, parsed once for the process: the clients evaluate the same scripts in each new
/// document (e.g. the injected scripts of Playwright, hundreds of kilobytes), and the same functions in each context. The
/// least recently used scripts are removed when the total length of the source texts exceeds the capacity: a client can put
/// its data in its expressions, that are all different.
/// </summary>
internal static class ScriptCache
{
    internal static JavaScriptScriptCache Scripts { get; } = new();

    /// <summary>Returns the parsed script of a source text, or null when it is not valid (the caller evaluates the text to get the error).</summary>
    public static JsPreparedScript? GetOrParse(string code)
    {
        if (Scripts.TryGet(code, url: null, line: 0, column: 0, unboundNameFunctionStart: -1, out var script))
            return script;

        if (!JsPreparedScript.TryParse(code, url: null, 0, 0, out script, out _))
            return null;

        Scripts.Add(code, url: null, line: 0, column: 0, unboundNameFunctionStart: -1, script);
        return script;
    }
}
