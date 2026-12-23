namespace Meziantou.Framework.FastEnumGenerator;

/// <summary>The static members the generator writes for the language version and the target framework of a project.</summary>
/// <param name="ExtensionMembers">C# 14 extension members, which declare all the static members.</param>
/// <param name="SpanResults"><c>ReadOnlySpan&lt;T&gt;</c>, the return type of <c>GetNames</c> and <c>GetValues</c>.</param>
/// <param name="SpanParse">The generic <c>Enum.TryParse</c> overloads that take a <c>ReadOnlySpan&lt;char&gt;</c>, which the generated parser calls for numbers.</param>
internal readonly record struct FastEnumFeatures(bool ExtensionMembers, bool SpanResults, bool SpanParse)
{
    public bool IsGenerated(FastEnumMethodKind methodKind)
    {
        return methodKind switch
        {
            FastEnumMethodKind.Parse or FastEnumMethodKind.TryParse => ExtensionMembers && SpanParse,
            FastEnumMethodKind.GetNames or FastEnumMethodKind.GetValues => ExtensionMembers && SpanResults,
            FastEnumMethodKind.IsDefined => ExtensionMembers,
            _ => true,
        };
    }
}
