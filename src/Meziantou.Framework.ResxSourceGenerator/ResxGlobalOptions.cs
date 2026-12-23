namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>The properties of the project. A property that is not set, or empty, is <see langword="null"/>.</summary>
internal sealed record ResxGlobalOptions(string? RootNamespace, string? ProjectDir, string? DefaultResourcesNamespace, string? DefaultResourcesVisibility);
