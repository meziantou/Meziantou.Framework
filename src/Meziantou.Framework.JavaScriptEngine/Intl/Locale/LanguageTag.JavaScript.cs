using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Globalization.Cldr;

// The limits of the engine: LanguageTag is shared with the Meziantou.Framework.Globalization.* packages, which have none
internal sealed partial class LanguageTag
{
    static partial void CountStep(ref int steps) => JsEngine.CountCurrentStep(ref steps);

    static partial void EnsureCanAllocate(long byteCount) => JsEngine.EnsureCurrentCanAllocate(byteCount);
}
