namespace Meziantou.Framework.ResxSourceGenerator;

/// <summary>The metadata of an <c>AdditionalFiles</c> item. A metadata that is not set, or empty, is <see langword="null"/>.</summary>
/// <param name="WithCulture">Whether MSBuild considers the file as a localized one, or <see langword="null"/> when it is not known.</param>
/// <param name="Culture">The culture of the file, when <paramref name="WithCulture"/> is <c>true</c>.</param>
internal sealed record ResxFileOptions(
    string? RootNamespace,
    string? ProjectDir,
    string? Namespace,
    string? DefaultResourceName,
    string? ResourceName,
    string? ClassName,
    string? Visibility,
    string? GenerateKeyNamesType,
    string? GenerateResourcesType,
    string? WithCulture,
    string? Culture);
