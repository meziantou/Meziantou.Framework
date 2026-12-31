using System.Runtime.CompilerServices;

namespace Meziantou.Framework.WebPlatform.Infra;

/// <summary>32 consecutive values, as the types of the base class library that end at 16 values.</summary>
[InlineArray(32)]
internal struct InlineArray32<T>
{
    private T _element0;
}
