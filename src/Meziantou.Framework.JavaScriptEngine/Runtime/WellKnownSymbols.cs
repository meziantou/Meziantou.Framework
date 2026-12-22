namespace Meziantou.Framework.JavaScriptEngine;

/// <summary>The well-known symbols (https://tc39.es/ecma262/#sec-well-known-symbols), shared by all the realms.</summary>
internal static class WellKnownSymbols
{
    public static readonly JsSymbol AsyncDispose = Create("Symbol.asyncDispose");
    public static readonly JsSymbol AsyncIterator = Create("Symbol.asyncIterator");
    public static readonly JsSymbol Dispose = Create("Symbol.dispose");
    public static readonly JsSymbol HasInstance = Create("Symbol.hasInstance");
    public static readonly JsSymbol IsConcatSpreadable = Create("Symbol.isConcatSpreadable");
    public static readonly JsSymbol Iterator = Create("Symbol.iterator");
    public static readonly JsSymbol Match = Create("Symbol.match");
    public static readonly JsSymbol Metadata = Create("Symbol.metadata");
    public static readonly JsSymbol MatchAll = Create("Symbol.matchAll");
    public static readonly JsSymbol Replace = Create("Symbol.replace");
    public static readonly JsSymbol Search = Create("Symbol.search");
    public static readonly JsSymbol Species = Create("Symbol.species");
    public static readonly JsSymbol Split = Create("Symbol.split");
    public static readonly JsSymbol ToPrimitive = Create("Symbol.toPrimitive");
    public static readonly JsSymbol ToStringTag = Create("Symbol.toStringTag");
    public static readonly JsSymbol Unscopables = Create("Symbol.unscopables");

    private static JsSymbol Create(string description) => new(description) { IsWellKnown = true };
}
