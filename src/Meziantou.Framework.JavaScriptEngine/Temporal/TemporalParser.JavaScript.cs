using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Temporal.Core;

// The limits of the engine: TemporalParser is shared with Meziantou.Framework.Temporal, which has none
internal static partial class TemporalParser
{
    static partial void CountStep(ref int steps) => JsEngine.CountCurrentStep(ref steps);

    static partial void EnsureCanAllocate(long byteCount) => JsEngine.EnsureCurrentCanAllocate(byteCount);
}
