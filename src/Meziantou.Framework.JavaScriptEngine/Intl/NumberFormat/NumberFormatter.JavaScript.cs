using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework.Globalization.Cldr;

// The memory limit of the engine: NumberFormatter is shared with the Meziantou.Framework.Globalization.* packages, which have none
internal static partial class NumberFormatter
{
    static partial void EnsureCanAllocate(long byteCount) => JsEngine.EnsureCurrentCanAllocate(byteCount);
}
