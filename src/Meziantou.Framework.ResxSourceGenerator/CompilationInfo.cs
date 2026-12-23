namespace Meziantou.Framework.ResxSourceGenerator;

/// <param name="SupportNullableReferenceTypes">Whether the framework has the attributes of the nullable reference types.</param>
/// <param name="SupportCompositeFormat">Whether <c>string.Format</c> supports the parsed formats.</param>
/// <param name="IsNetFramework">Whether the project targets .NET Framework, whose <c>string.Format</c> has other rules.</param>
internal sealed record CompilationInfo(string? AssemblyName, bool SupportNullableReferenceTypes, bool SupportCompositeFormat, bool IsNetFramework);
