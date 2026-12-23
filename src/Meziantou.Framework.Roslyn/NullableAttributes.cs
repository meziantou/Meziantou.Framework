#if !MEZIANTOU_FRAMEWORK_ROSLYN_ENABLE_WARNINGS
#pragma warning disable
#endif
#nullable enable
#if !NETSTANDARD2_1_OR_GREATER && !NETCOREAPP3_0_OR_GREATER && !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_NULLABLE_ATTRIBUTES
// The other files use these attributes, which .NET Standard 2.0 and .NET Framework do not have
namespace System.Diagnostics.CodeAnalysis;

#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
[global::System.AttributeUsage(global::System.AttributeTargets.Parameter, Inherited = false)]
internal sealed class NotNullWhenAttribute(bool returnValue) : global::System.Attribute
{
    public bool ReturnValue { get; } = returnValue;
}

#if !MEZIANTOU_FRAMEWORK_ROSLYN_DISABLE_EMBEDDEDATTRIBUTE
[Microsoft.CodeAnalysis.Embedded]
#endif
[global::System.AttributeUsage(global::System.AttributeTargets.Property | global::System.AttributeTargets.Parameter | global::System.AttributeTargets.ReturnValue, AllowMultiple = true, Inherited = false)]
internal sealed class NotNullIfNotNullAttribute(string parameterName) : global::System.Attribute
{
    public string ParameterName { get; } = parameterName;
}
#endif
