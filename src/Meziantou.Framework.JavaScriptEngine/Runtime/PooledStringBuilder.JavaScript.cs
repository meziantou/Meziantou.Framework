using Meziantou.Framework.JavaScriptEngine;

namespace Meziantou.Framework;

/// <summary>A script that builds a text that is too long gets a RangeError, as for the other strings.</summary>
internal sealed partial class PooledStringBuilder
{
    static partial void OnTextTooLong() => ThrowHelper.ThrowRangeError("Invalid string length");
}
