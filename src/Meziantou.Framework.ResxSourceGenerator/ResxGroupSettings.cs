namespace Meziantou.Framework.ResxSourceGenerator;

/// <param name="Namespace">The namespace, with its keywords escaped, or <see langword="null"/> for the global namespace.</param>
/// <param name="ClassName">The name of the resource class, which can be a keyword.</param>
/// <param name="Files">The paths of the files, relative to the project.</param>
internal sealed record ResxGroupSettings(
    string RootNamespace,
    string? Namespace,
    string ClassName,
    string? DefaultResourceName,
    string? ResourceName,
    string Visibility,
    bool GenerateKeyNamesType,
    bool GenerateResourcesType,
    string Files);
