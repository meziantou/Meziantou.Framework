using Meziantou.Framework.Collections;

namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>The files of a resource: the neutral file, then the localized ones.</summary>
/// <param name="ResourcePath">The path of the neutral file, without its extension.</param>
/// <param name="HintName">The name of the generated file.</param>
internal sealed record ResxGroup(string ResourcePath, string HintName, ResxGlobalOptions GlobalOptions, ImmutableEquatableArray<ResxInput> Files);
