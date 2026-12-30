using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework;

/// <summary>A script that builds a text that is too long gets a RangeError, as for the other strings, and its memory limit is checked before the text grows.</summary>
internal sealed partial class PooledStringBuilder
{
    static partial void OnTextTooLong() => ThrowHelper.ThrowRangeError("Invalid string length");

    static partial void OnAllocating(long byteCount) => JsEngine.EnsureCurrentCanAllocate(byteCount);
}
